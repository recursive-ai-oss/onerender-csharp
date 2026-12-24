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
7. **`MaxSvgPathWork`** (`HtmlRenderOptions`, `PdfOutputOptions`, `RasterOptions`; default 16,000,000) if your pages need little SVG.
8. **A resource resolver that only returns what you chose.** The engine never fetches anything itself; every stylesheet,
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
| PDF pages | `MaxPages`, at most 100,000 | `PdfRenderException` |
| SVG paths in one picture or PDF | `MaxSvgPathWork`: an estimate from the markup, one for each pixel row a path segment crosses, eight in a document that strokes, sixteen a dash, in CSS px; documents of at most 20,000 are not counted; in a PDF every page has the whole allowance and an SVG that repeats is drawn once | the SVG that does not fit is drawn without dashes, else without strokes, else not at all, with a `LimitExceeded` diagnostic |
| Background and `border-image` tiles | 196,608 gradient fills a paint; 262,144 image tiles and 1,024 a page in a PDF | average colour, stretched or left out, with a `LimitExceeded` diagnostic |
| One display list | 1,048,576 items, and limits on glyphs, text and paths | `DisplayListLimitException` |

`TreeLimits` applies to trees built with `StyledTree`; `HtmlRender` and `HtmlPdf` use its defaults.

A page just inside these limits can still take gigabytes: two million elements take several. That is why the process limit
comes first.
