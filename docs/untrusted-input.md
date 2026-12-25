# Rendering pages from strangers

A small page can ask for a very large amount of work. The engine bounds many things (below), but not the total time or
memory of one render, so **render pages you don't trust in a separate process that has a memory limit and a wall-time
limit, and treat its death as a refused page**. A cancellation token alone is not enough.

## What to set

1. **A separate process**, one page at a time, without network access or secrets.
2. **A memory limit on that process**: a container or cgroup limit (Linux), a job object (Windows). `DOTNET_GCHeapHardLimit`
   (a hexadecimal byte count, so `0x40000000` is 1 GiB) makes .NET throw `OutOfMemoryException` instead, which may arrive
   wrapped in `RasterizationException`. After either, end the process rather than render the next page in it.
3. **A wall-time limit enforced from outside**: kill the process.
4. **A `CancellationToken` with a deadline**, so that most slow pages end cleanly before the process is killed.
5. **A cap on the input's length** before you hand it over. The parser accepts up to 64 MiB; pages that people write are
   far smaller.
6. **`PdfOutputOptions.MaxPages`** as low as your documents allow (default and ceiling 100,000). A document that needs more
   throws `PdfRenderException`. A low value also stops the layout early.
7. **`MaxDecodedImageBytes`** (`HtmlRenderOptions`, `PdfOutputOptions`; `ImageStore.MaxDecodedBytes`) where 384 MiB of
   decoded image pixels is more than the process has to spare. A lower value draws large images at a lower resolution.
8. **`MaxEffectWork`** (`RasterOptions`, `HtmlRenderOptions`, `PdfOutputOptions`) bounds the work of filters, shadows,
   masks, layers and deeply stacked fills (below). The default ends hostile pages in seconds; lower it where renders must
   be quicker still.
9. **`MaxSvgPathWork`** (`HtmlRenderOptions`, `PdfOutputOptions`, `RasterOptions`; default 16,000,000) if your pages need little SVG.
10. **A resource resolver that only returns what you chose.** The engine never fetches anything itself; every stylesheet,
   image and font it reads beyond `data:` addresses comes from your code, so limit their number and size there.

```csharp
using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(20));
var options = new HtmlPdfOptions { Output = new PdfOutputOptions { MaxPages = 500 } };
HtmlPdf.ToPdf(html, output, options, deadline.Token);
```

## The token

Every call that parses, lays out, paints, rasterizes or writes takes a `CancellationToken`, and ends with
`OperationCanceledException`. It is checked between elements, boxes, lines, pages and drawn items, so it is usually seen
within a second. Inside an SVG picture it is checked between bands of 128 pixel rows.

Some calls can do a lot of work and take no token. A layout query on an `InteractivePage` (`Layout.GetBoundingClientRect`
and the like) first brings the page up to date if the document has changed; call `Flush(token)` yourself after changes and
before queries. A token given to an update of a page already shown does not interrupt the work on its animations.

## Limits that always apply

| What | Limit | Beyond it |
|---|---|---|
| HTML input | 64 MiB, 4,096 open elements, 1,024 attributes on a tag, 4,194,304 nodes | `HtmlLimitExceededException` |
| Styled nodes | 2,000,000 | the rest are dropped, with a `LimitExceeded` diagnostic |
| Image output | 16,384 px a side, 67,108,864 px in all | `SurfaceTooLargeException` |
| Decoded image pixels held | `MaxDecodedImageBytes`, 384 MiB by default | an image over two thirds of it is reduced, others are dropped and decoded again (`guide.md`, "Image memory") |
| One image | 2^28 pixels; 2^27 if it can only be decoded whole (interlaced PNG, progressive JPEG, GIF, WebP, animations) | not drawn |
| Decoding in one drawing to pixels | 8 times `MaxDecodedImageBytes`, counting images at full size | further images are not drawn, with a `LimitExceeded` diagnostic |
| Effect work | `MaxEffectWork`, 2,147,483,648 by default, for one picture or one PDF document (more for large pictures and long documents) | the effect is not applied or its content left out, with a `LimitExceeded` diagnostic |
| Keyframe blocks on animated elements | 200,000, counted for each element that runs them (a missing `from` or `to` counts as a block) | further CSS animations do not run, with a `LimitExceeded` diagnostic |
| Generated text (`::before`, `::after`, `::marker`) | 4,194,304 characters (`TreeLimits.MaxGeneratedTextLength`) | further generated text is left out, with a `LimitExceeded` diagnostic |
| PDF pages | `MaxPages`, at most 100,000 | `PdfRenderException` |
| Font size | 10,000 px | larger sizes are used as 10,000 px |
| Copies of fixed boxes on later pages | layout fragments a document, each copy of a fixed box counting 5 more than it has: 200,000, plus 4,000 for each page on which content of the document's own starts (not the fixed boxes, and not the later pages of one tall box), at most 2,000,000 (a header of 2,000 on 1,000 pages, or of 100 on 20,000) | later pages lack some fixed boxes, with a `LimitExceeded` diagnostic |
| Layers when drawing to pixels | 32 nested groups, filters and masks; 2^27 px of layers at once | the effect is not applied, with a `LimitExceeded` diagnostic |
| Dashes or dots round one box | 100,000 when drawing to pixels | the border is drawn solid, with a `LimitExceeded` diagnostic |
| One SVG document | 8,388,608 characters | not drawn, with a `LimitExceeded` diagnostic |
| SVG paths in one picture or PDF | `MaxSvgPathWork`: an estimate from the markup, one for each pixel row a path segment crosses, eight in a document that strokes, sixteen a dash, in CSS px; documents of at most 20,000 are not counted; in a PDF every page has the whole allowance and an SVG that repeats is drawn once | the SVG that does not fit is drawn without dashes, else without strokes, else not at all, with a `LimitExceeded` diagnostic |
| Background and `border-image` tiles | 524,288 gradient fills and `border-image` pieces a paint, of them at most 258,048 gradient tiles (a list holds 262,144 gradients); in a PDF 262,144 image tiles, plus 1,024 for each page and 8,192 more for each page on which content of the document's own starts (none more for pages written from your own display lists) | average colour, stretched or left out, with a `LimitExceeded` diagnostic |
| One display list | 1,048,576 items, and limits on glyphs, text and paths | `DisplayListLimitException` from the low-level API; `RasterizationException` from `HtmlRender`, `PdfRenderException` from `HtmlPdf` |

## Effect work

`MaxEffectWork` counts work, not time, so a page draws the same on every run. The unit is about one device pixel through
one simple pass. An effect costs the pixels it processes times a weight, plus 4,096:

| Effect | Weight per pixel |
|---|---|
| Opacity or blend layer | 4 |
| Filter layer | 8, plus 12 for each blur, 16 for each drop shadow, 2 for each color function, 16 for each primitive of an SVG filter |
| Mask | 8, plus 8 for each mask layer |
| Blurred box or text shadow (its margin included) | 12 |
| Projected or separately transformed layer | 16 |
| Inline SVG with a filter | 16 for each filter primitive |
| Backdrop filter | 8 for each pixel and each layer flattened under it, 12 for each blurred pixel (the blur's reach included), 2 or 12 for each color function or drop shadow |
| Large fills and images beyond 64 layers of the picture | 1 (fills of up to a 64th of the picture never count) |
| PDF: a picture made for a filter or mask | 8, in addition to the effect |

Groups and masks that PDF expresses as vectors cost nothing. A picture of more than 33,554,432 pixels is allowed in
proportion to its size. A PDF document starts with the limit and gets a 128th of it back at each page, never holding more
than the limit. An effect that does not fit in what is left is not applied, though a smaller one later may still be:
filtered and masked content is drawn plain, content that is nearly invisible (opacity below 0.5) is left out, and
shadows, backdrop filters and 3D-projected content are left out. One `LimitExceeded` diagnostic says so.

Drawing a region of a picture again counts only the work of that region, so past the limit a partial redraw can apply an
effect that the full drawing left out.

## Nesting and the thread's stack

.NET ends the process when a thread runs out of stack, and nothing can catch it. Layout of nested formatting contexts
(inline-blocks, grids, tables, orthogonal flows) is recursive, and how much stack is left when it starts depends on the caller.
When less than the runtime's safety margin (about 128 KB) is left at a nesting level, the engine carries the layout on on a
further thread with a 16 MB stack, while the calling thread waits. The result is the same, exceptions and cancellation reach
the caller as they are, and one thread serves the whole layout. A thread with room starts none. Where threads cannot be
started (single-threaded WebAssembly), what does not fit is left out with a `LimitExceeded` diagnostic. Walks that follow the
depth of the document are loops.

Host code that layout calls (`IFontProvider`, the image, frame and resource interfaces, font resolvers, hyphenators, a host's
own `IInlineLayout`) can therefore run on that thread. It has the caller's culture and async locals but not its thread statics
or `SynchronizationContext`. It must not depend on which thread it is on, and must not wait for the calling thread: in
particular, do not hold a lock across a call into the engine that such code takes too, or the two threads wait for each other
for ever.

The margin covers the engine. A host's callbacks that need a lot of stack need their own check.

`TreeLimits` applies to trees built with `StyledTree`; `HtmlRender` and `HtmlPdf` use its defaults.

A page just inside these limits can still take gigabytes: two million elements take several. That is why the process limit
comes first.
