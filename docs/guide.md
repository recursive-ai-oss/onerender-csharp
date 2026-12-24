# Using OneRender

The layers under `HtmlRender.ToImage` and `HtmlPdf.ToPdf`, and the interactive APIs for hosts that draw their own UI.

## The low level

`HtmlRender.ToImage` and `HtmlPdf.ToPdf` are built on public types you can use directly:

```csharp
using OneRender;
using OneRender.Image;
using OneRender.Painting;

var options = new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 800, ViewportHeight = 600 };
HtmlPage page = HtmlPage.Create(html, options);   // OneHtml parse + cascade -> styled tree -> boxes -> fragments
// page.Styled, page.Boxes, page.Fragments are struct-of-arrays trees with readonly struct handles.

var list = new DisplayList();
page.Paint(list);                                 // stacking contexts and paint order -> display list
RgbaImage pixels = DisplayListRasterizer.Render(list, 800, 600);
```

Without HTML, build a `StyledTree` (`AddRoot`, `AddElement`, `AddText`, `StyleDeclaration`) and give it to a `LivePage`. The display list is a documented, versioned format ([docs/display-list.md](display-list.md)): items have stable ids, glyph runs carry the face, glyph ids, positions and source text, and semantic tags are bracketed begin/end items. Backends read only the list.

Layout queries (`LayoutQueries`: offsets, bounding rects, `elementFromPoint`) answer synchronously after flushing pending changes. Layout explanation and box-to-source mapping are off by default and cost nothing when off.

## Interactive pages and game UIs

`InteractivePage` wraps a page with hit testing, DOM-standard events (capture, target, bubble, `preventDefault`, one listener model), focus and `:focus-visible`, `:hover`/`:active`, scrolling with scroll snap, form controls with text editing and IME composition, and the animation clock. The host owns time:

```csharp
InteractivePage ui = InteractivePage.Create(html, options, new InteractionOptions { AnimationStartTime = 0 });
var painter = new Painter();
var retained = new RetainedDisplayList();
var paint = new PaintOptions(800, 600) { Scroll = ui.Page.Scroll };
painter.Paint(ui.Page.Fragments, retained, paint);

// every frame, with the host's clock in milliseconds:
InputOutcome outcome = ui.Advance(nowMs);                       // transitions and animations
outcome |= ui.HandlePointer(new PointerInput { Action = PointerAction.Move, X = x, Y = y, Time = nowMs });
if ((outcome & InputOutcome.Relaid) != 0)
{
    painter.Paint(ui.Page.Fragments, retained, paint);          // new layout: paint again
}
else
{
    ui.PatchAnimations(painter, retained);                      // transform and opacity patched in place, no relayout
}

for (int i = 0; i < retained.Damage.Count; i++)
{
    RectF area = retained.Damage[i];                            // redraw only this area from retained.Current
}
retained.ClearDamage();
```

`LivePage` is the same machinery over a `StyledTree` you edit: edits are logged as change sets, `Flush()` restyles and relays out only what changed and repaints into a `RetainedDisplayList`, and the result equals a full rebuild (checked by randomized edit-sequence tests and a fuzz target). Steady-state frames and the common incremental changes (hover restyle, text change, transform/opacity animation) allocate nothing; the allocation tests are in `tests/OneRender.Tests`. See [docs/animations.md](animations.md), [docs/forms.md](forms.md) and [docs/benchmarks.md](benchmarks.md).

For an HTML page that changes, create the `InteractivePage` from OneHtml's `MutableDocument`. Edits committed to the document (inserts, removals, attributes, text, style sheets) are restyled and laid out from the change set at the next `Flush`, and listeners, focus, hover, scroll positions and form state stay with their nodes. `GetBoundingClientRect`, `OffsetWidth` and `OffsetHeight` take a `MutableNode` and answer mid-transaction, as a script's layout query would (the pending edits are committed first). A listener may commit edits; the rest of the dispatch and its default action follow the committed document. `Resize`, `SetDevicePixelRatio` and `SetViewport` lay the page out again in place. Scroll containers get classic scrollbars (`HtmlPageOptions.Scrollbars`; `scrollbar-width`, `scrollbar-color`, `scrollbar-gutter`), and `GetCursor(x, y)` reports the used `cursor` for the host to show.

## Image memory

An encoded image of a few kilobytes can decode to a gigabyte, so decoded pixels are counted, at 4 bytes a pixel, from the size in the file's header. `ImageStore.MaxDecodedBytes` (`HtmlRenderOptions.MaxDecodedImageBytes`, `PdfOutputOptions.MaxDecodedImageBytes`) is the limit, 384 MiB by default, for one store: in the one-call paths, one render. An address used many times counts once; each animation frame drawn counts.

- One image may take two thirds of the limit (64 million pixels by default). A larger one is decoded at a half, a third (and so on) of its size in each direction, averaging the pixels; layout keeps its real size and a `LimitExceeded` diagnostic says so.
- When the images together are over the limit, the pixels used least recently are dropped and decoded again when next drawn. This never changes what is drawn. Pixels of images the newest display list no longer draws are dropped too.
- The stores `HtmlRender` and `HtmlPdf` make for themselves decode the next images into the buffers of dropped ones, and after much garbage they ask for a background collection (`blocking: false`; none where the runtime has concurrent collection switched off or runs in a browser). A store a host makes never collects and never reuses a buffer it has handed out: `ImageStore.PixelsDropped` says how many bytes it left for the collector (dropped images, and what decoding each picture left behind), and the host collects when it chooses. No path asks for a blocking collection.
- One drawing decodes at most 8 times the limit (3 GiB by default, counting every picture at its full size); images beyond that are left out, with a diagnostic.
- An image of more than 2^28 pixels is not read. One of more than 2^27 (134 million) that can only be decoded whole, as interlaced PNG, progressive JPEG, GIF, WebP and animations are, is not drawn.

**A resolver of your own** (`RasterOptions.Images`, or the writer's `IImageResolver`) may hand on what a store resolved: the picture carries its `NaturalWidth` and `NaturalHeight`, so source rectangles fit one that was decoded smaller, and the store's limit holds. The rasterizer then keeps at most a third of the limit in hand for one drawing, asks again for a picture it has let go of, and applies the 8-times bound on decoding itself. A resolver that decodes by itself is not limited; if it hands out fewer pixels than an image has, it sets `NaturalWidth` and `NaturalHeight` to the image's size.

Pixels a host registers with `ImageStore.Add`, or serves through its own resolver, are the host's and are not counted. Images inside an SVG file are decoded by the SVG renderer and are bounded by its own limits, not by this one. SVG tiles drawn on screen have a separate cap of 128 MiB. The limit does not cover the surface drawn on, layout or the output file.

## Fonts

`RecursiveAI.OneRender.Fonts` embeds Liberation Sans, Serif and Mono (also answering to Arial, Helvetica, Times New Roman and Courier New), Carlito (Calibri) and Caladea (Cambria), plus Noto Sans Symbols 2 as a fallback-only face for stars, arrows, dingbats and similar symbols (no family name selects it), all unmodified, so output is the same on every machine. `.Image` references it, so the happy paths need no setup. Script coverage is opt-in: reference `RecursiveAI.OneRender.Fonts.Noto.<Script>` (Arabic, Hebrew, Devanagari, Thai and 25 more), `.Fonts.Cjk` (Noto Sans CJK, about 32 MB) or `.Fonts.Emoji` (Noto Color Emoji) and the package registers itself at start-up. When a glyph is missing, the engine records a diagnostic that names the package that covers it. System fonts are used only through a provider you pass in. WOFF and WOFF2 `@font-face` fonts work; on browser WebAssembly WOFF2 needs decoded bytes from the host because the platform has no Brotli. Details: [docs/text.md](text.md).

## Design

- **Deterministic.** The same input, fonts and host time give the same fragments, display list, pixels and PDF bytes on every platform. No culture-sensitive APIs, ordinal comparisons, defined iteration orders.
- **No network, no clock, no processes.** Resources come from the host's resolver; time comes from the host (`Advance(nowMs)`; renders default to time 0).
- **Safe code.** No `unsafe`, no reflection, no runtime codegen. Hostile input is bounded: depth, node, page, counter, grid-track and iteration limits are checked before the work they guard, and recursion never follows tree depth. Fuzz targets for the parsers, layout, paint, incremental edits, PDF output and font data are in `fuzz/`.
- **Two layers.** Every package exposes the low level; the happy-path APIs use only it.
- **Other producers.** OneDocument paints into onerender's display list and writes tagged PDF through `.Pdf`.

