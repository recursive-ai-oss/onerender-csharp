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
within a second. It is not seen inside one call into an image library: filling one very complex inline SVG path can take
many seconds.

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
| PDF pages | `MaxPages`, at most 100,000 | `PdfRenderException` |
| One display list | 1,048,576 items, and limits on glyphs, text and paths | `DisplayListLimitException` |

`TreeLimits` applies to trees built with `StyledTree`; `HtmlRender` and `HtmlPdf` use its defaults.

A page just inside these limits can still take gigabytes: two million elements take several. That is why the process limit
comes first.
