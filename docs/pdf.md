# PDF output (`RecursiveAI.OneRender.Pdf`)

The backend turns the retained display list (`display-list.md`, format 1.2) into a PDF with OnePdf core's writer. It never reaches back into layout: everything it knows is in the list. Fonts, images and the structure tree come from the list items and their ids.

## API

| Layer | Entry point | Use |
|---|---|---|
| Low level | `DisplayListPdfWriter(Stream, PdfOutputOptions?, IImageResolver?)`, `AddPage(list, PdfPageSetup[, RectF region])`, `Finish()`, `Diagnostics`, `PageCount` | one list, any number of pages, each page a region of the list in CSS px |
| Happy path | `HtmlPdf.ToPdf(html, Stream, HtmlPdfOptions?, ct)` returns `HtmlPdfResult(PageCount, Diagnostics)`; `HtmlPdf.ToPdf(html, options)` returns the bytes | HTML to PDF in one call; the happy path uses only the public low-level pieces (`HtmlPage`, `PageFragmentation`, `Painter`, `DisplayListPdfWriter`) |

`PdfPageSetup` is in CSS px (96 per inch; `A4` and `Letter` have 48 px margins); each edge is at most 14,400 px. `PdfOutputOptions` carries title, author, language, creation date (none by default, so output is deterministic), `Tagged` (default true), `Profile`, `Compress`, `DocumentId`, `RasterDpi` (default 192), `MaxPages` (default 100,000), `MaxDecodedImageBytes` (default 384 MiB).

With `Profile = None` the file streams: bytes are written as each page is committed and memory does not grow with the page count (the display list and layout of the whole document are of course in memory). With `PdfUA1`, `PdfA2a` or both, OnePdf can only write the XMP metadata when it re-saves a finished document, so the file is built in memory first, then re-saved with the identification; the write fails with `PdfRenderException` listing the rules it breaks if the file is not conforming.

## Pages

`HtmlPdf.ToPdf` builds a `PagedDocument` (see the paged media section of `architecture.md`), so print style sheets apply: `@page` size and margins (the page setup in the options is only the default), margin boxes, named pages, forced breaks with blank pages, running strings, `counter(page)`/`counter(pages)`, tables of contents with `target-counter()` and `leader()`, and repeated `thead`/`tfoot` (within the limits given there). Break opportunities are those of CSS Fragmentation 3 §4.1: between block siblings, between line boxes, and between the rows of a table. A row stays whole where it fits on a page; a row taller than a page goes on to the next one, its cells breaking side by side. Page *i* of the tree occupies the region at x = i · stride, so the pages sit side by side in one display list and each page is written from its own region, together with its page layer.

The page layer (page background and margin boxes) is drawn first, as artifacts, so the running headers and page numbers are not in the structure tree and do not split the structure elements of the content. A repeated table header is also an artifact inside its table. In-document links (`href="#id"`) are link annotations to named destinations the writer adds at the position of each target; `target-counter()` and `target-text()` make no link by themselves. A document that would need more than `MaxPages` pages makes `ToPdf` throw `PdfRenderException`.

For a long document, `ToPdf` asks for a background collection between building, painting and writing (at 40 pages or more) and does not keep the cascade alive after the trees are built; the 10,000-row table (213 pages) peaks at about 340 MB instead of 440 MB. Layout and the display list of the whole document are still in memory; paging them out would need a layout that can be resumed page by page.

## Outline and links

`HtmlPdfOptions.Outline` (a `PdfOutlineOptions`) writes bookmarks: one per rendered `h1` to `h6` in document order, titled with the heading's text and going to the place where it starts. A level that skips nests one step below the entry before it, because an outline cannot skip a level. Headings that are not rendered or have no text make no entry. The low-level `DisplayListPdfWriter.AddBookmark` takes the same data.

`PdfOutputOptions.Links` chooses which hyperlinks become link annotations: `All` (default, every external address and every declared in-document anchor), `Web` (anchors, and `http`, `https`, `mailto` and `tel` addresses), `InternalOnly`, `None`. The link text stays marked as `Link` in the structure tree either way.

## Vector or island

Everything PDF can express is written as vector content:

| Display list | PDF |
|---|---|
| rectangles, rounded rectangles, paths | fills (even-odd and non-zero), curves |
| borders: every style, radii, per-side colors | side quads and rings clipped to the corner diagonals, dashes as stroked lines |
| box shadows without blur | filled shapes (inset via clip); blurred shadows are islands |
| linear and radial gradients (and repeating ones) | axial and radial shadings; stops with alpha add a luminosity soft mask |
| conic gradients | 180 wedge fills (a documented approximation; PDF has no conic shading) |
| images | Flate-compressed RGB with a separate soft-mask for alpha; tiled and cropped placements. An SVG file used as an image (`background-image`, `img`, `embed`, `object`, `video poster`) is drawn as vectors by `.Image`; the PDF backend places it as a bitmap rendered at the file's own size |
| glyph runs | text with the subsetted font, advances from the run's positions, vertical offsets from the run's y |
| clips, transforms | `W n`, `cm`; 3D transforms are flattened to their affine part, with a diagnostic |
| opacity, blend groups | `ca`/`CA`, `/BM`, or a transparency-group form when the group has more than one leaf |
| opacity-only filters | as opacity |
| masks whose layers are all `add` and of one mode | soft masks |

Islands: anything with `PdfNative == false` or that PDF cannot express (filters other than opacity, backdrop filters, inline SVG, blurred shadows and text shadows, masks with other composites) is rasterized by the reference rasterizer (`.Image`) at `RasterDpi`, at most 16 million pixels per island and 400 million per document, and placed as an image. Each island adds a diagnostic that names the item and the resolution. An island over the cap is drawn at reduced resolution (per island) or skipped with a diagnostic (per document).

A blurred box shadow is an island at a lower resolution than `RasterDpi`: a blur has no detail finer than its standard deviation (half the blur radius, CSS Backgrounds 3 §7.2), so the picture is sampled at 3 samples per deviation at most, and a wide shadow is a small image. The picture is clipped in the page content by the border box (outside it removed for an outer shadow, inside it kept for an inset one), so the box edge stays exact whatever the picture resolution. The picture is computed directly rather than drawn by the reference rasterizer: the coverage of the shadow shape (the signed distance of each sample to the rounded outline, as a one-pixel ramp), blurred by a separable Gaussian of standard deviation half the blur radius reaching three deviations, with edges extended, the colour's channels constant and its opacity times the coverage as the alpha channel. The Gaussian's exponential is computed from field operations only, so the bytes are the same on every platform. Shadows with equal geometry, colour and resolution (the same rectangle relative to its picture, radii, offset, spread, blur, in 1/64 px) share one embedded image.

Known gaps, each with a diagnostic where it changes the picture: blend modes `hue`, `saturation`, `color` and `luminosity` have no operator in the writer and draw as normal; graphics-state nesting beyond 28 levels is flattened; pixelated image sampling is not requested (PDF viewers interpolate).

## Text

A glyph run becomes real text. The writer embeds the face as a subset (OnePdf does the subsetting at output; the engine rebuilds an sfnt from the face's tables because it keeps no file bytes, and the shipped font files are never altered). `/ToUnicode` maps each used glyph to the source text of its cluster, and where a cluster of several glyphs or a reused glyph needs it, a marked-content `/ActualText` carries that cluster's text, so extraction returns the source, including ligatures. Right-to-left glyphs are written in drawing order and readers put them back in order from their positions (UAX #9). No `/ActualText` covers a whole run: a reader that orders text by position takes its characters to lie left to right and reverses them. A character no face has is never shown as `.notdef`, in any profile (ISO 14289-1 7.21.8, ISO 19005-2 6.2.11.8): the glyph slot keeps its advance and draws the font's space, and the text stays in the structure and in `/ToUnicode`. The default fonts include a symbol face for the common symbols, so most such characters never get that far.

## Tags

Tagging is on by default (`Tagged`). The painter adds `BeginTag`/`EndTag` items when `PaintOptions.Tags` is set; the happy path sets it from `Tagged`. The mapping follows HTML-AAM / the PDF 2.0 HTML mapping:

| HTML | Structure type |
|---|---|
| `h1`–`h6` | `H1`–`H6` |
| `p`, `pre`, `dt`, `dd` | `P` |
| `blockquote` | `BlockQuote` |
| `ul`, `ol`, `menu` | `L`; `li` → `LI` with the marker as `Lbl` (symbol markers, which are vector shapes, carry a transparent anchor so the label exists) and the content in a virtual `LBody` |
| `table` | `Table` only if it has a `th` (so layout tables stay untagged); `thead`/`tbody`/`tfoot`, `tr`, `th` (with `Scope` Column or Row: the `scope` attribute when present, otherwise Column in the first row or a head group and Row elsewhere), `td` |
| `caption`, `figcaption` | `Caption` |
| `a[href]` | `Link` with a link annotation (absolute URLs; the `aria-label` is the alternative description) |
| `code`, `kbd`, `samp` | `Code` |
| `img`, inline `svg` | `Figure` with `Alt`; an image with no or empty `alt`, or `role=presentation`, is an artifact |
| `section`, `article` | `Sect` |
| `div`, `main`, `nav`, `aside`, `header`, `footer`, `figure`, `form`, `fieldset`, `address`, `dl` | `Div` |

A display list built by hand (a document producer that is not HTML) may also use these roles, which the HTML painter never emits: `Note` → `Note`, `Reference` → `Reference`, `TOC` → `TOC`, `TOCI` → `TOCI`, `Formula` → `Formula` (ISO 32000-1 14.8.4). `Formula` takes its alternative text like `Figure` does (`/Alt`; PDF/UA-1 7.7 wants one on every formula), and `TOCI` and `Note` carry it too if given.

**Artifacts.** `BeginTag(id, TagRole.Artifact)` marks everything up to its `EndTag` as an artifact, written `/Artifact BMC`. The overload `BeginTag(id, ArtifactType, ArtifactSubtype)` gives the artifact a kind (ISO 32000-1 14.8.2.2): the content is written inside `/Artifact <</Type /Pagination/Subtype /Header>> BDC` … `EMC`. Types are `Pagination`, `Layout`, `Page` and `Background`; subtypes `Header`, `Footer` and `Watermark` (the standard defines subtypes for pagination only, and the writer passes whatever is given). Decoration drawn inside a typed scope (fills, borders) takes the scope's kind; the innermost typed scope wins and the kind ends with its `EndTag`. With both arguments `None` the output is exactly that of the plain artifact. Typed artifacts are not structure elements, so PDF/UA-1 checks see no change.

Everything painted outside a tagged element (page backgrounds, borders of untagged boxes, decoration) is marked as an artifact. The document root is `Document`; the document language and the title come from the options, or the `lang` attribute and `<title>` in the happy path; `DisplayDocumentTitle` is set when there is a title. Empty `td`/`th` get an invisible anchor fill so the cell exists in the structure (otherwise the table is irregular, Matterhorn 15-003). Nesting is capped: the painter emits at most 14 tags in a chain, and the structure writer folds anything deeper than 96 into its parent. Elements inside a transparency-group form XObject cannot be tagged separately; their content belongs to the enclosing element.

Identity: a tag item's element is `Id >> 16` (the box, the part, the occurrence in the low 16 bits). A pop of any other scope closes the tags open above it, so scopes always nest.

## Diagnostics

`HtmlPdfResult.Diagnostics` (and `DisplayListPdfWriter.Diagnostics`) hold `Diagnostic(Kind, Message)` entries. `DiagnosticKind.MissingGlyph` is raised when a character has no glyph in any registered font: one diagnostic per opt-in fonts package that would cover the character (the message names the package, for example `RecursiveAI.OneRender.Fonts.Cjk`) and one per character no package covers. The glyph is not drawn, its advance is kept, and the text stays extractable. `.Image` reports no diagnostics.

## Limits

`PdfPageSetup` edges are 1 to 14,400 px and the margins must leave content (`ArgumentOutOfRangeException`); `MaxPages` fails with `PdfRenderException`; island pixel caps as above; tag nesting as above; clip and transform nesting 21 `q` levels per page and 6 transparency-group forms deep, beyond which the inner ones are flattened with a diagnostic; a document draws at most 262,144 image tiles one by one, 1,024 more for every page and, when `HtmlPdf` lays the pages out, 8,192 more for every page on which content of the document's own starts (later ones are left out), and an image that repeats more than 4,096 times in one place with tiles under a pixel is stretched once over the area, both with a diagnostic. Only `PdfRenderException`, `ArgumentException` (and its subclasses), `DisplayListException` and `OperationCanceledException` leave the public methods. The `pdf` fuzz target (`fuzz/`) feeds hostile display lists, page sizes and profiles through the writer and checks the file reopens.

`MaxDecodedImageBytes` (default 384 MiB) bounds the decoded image pixels `HtmlPdf` holds; see "Image memory" in `guide.md`. An image too large for it is embedded at a lower resolution, with a `LimitExceeded` diagnostic. Every image is decoded and embedded from its pixels.

## Known limitation: complex-script text and PDF/UA-1

Tagged PDF/UA-1 output with complex-script text (full Arabic, Devanagari or Thai sentences) can fail veraPDF rule 7.21.7, because glyphs inside multi-glyph clusters have no `ToUnicode` mapping. Extracted text is still correct. Pages that mix scripts with short complex-script words pass.

## Checks

- `tools/pdf/fetch-verapdf.sh` fetches veraPDF 1.30.3 (from software.verapdf.org, SHA-256 pinned) and a user-local Eclipse Temurin 21 JRE; veraPDF is GPLv3+/MPLv2+ and is only run as a separate program, never linked, committed or shipped. `tools/pdf/run-verapdf.sh` writes the six templates and the paged sample (`testdata/templates/paged`: contents with leaders and links, running header, page X of Y, a 90-row table with a repeated header) and validates each against PDF/UA-1 (`--flavour ua1`): all seven pass with zero failed rules. `results/paged/weasyprint.md` compares page counts and break positions with WeasyPrint, run as a separate program (information only).
- `tests/OneRender.Pdf.Tests` run OnePdf's own PDF/UA-1 check on the same six, compare extracted text with the document text, pin table pagination and the limits.
- `tools/pdf/compare-pixels.py` compares the raster backend's picture of each page with poppler's rendering of the PDF (mean SSIM over 7×7 windows on luma). Information only: the two rasterizers anti-alias text differently, so the templates score 0.89 to 0.98 per page (the long text-only report pages are lowest, about 0.92 on average).
- `tools/pdf/OneRender.PdfRun` writes a generated 50-page report or a 10,000-row table and prints time and memory.

## Choices the specs leave open

- The page is laid out at the content width of the first page and each page region is clipped at the top and bottom to the content area, where the page break fell. Sideways the clip reaches the page's left and right margins, so content that overflows the page area (a table wider than its widest word, a long unbreakable word) is drawn in the margin (at most 24% of the content width per side), not cut off at the content box. The margins otherwise hold the page layer.
- A profile other than `None` buffers the file; `None` streams.
- Links are annotations only for non-fragment targets; in-document anchors need positions the list does not carry.
- Conic gradients are 180 wedges; at 192 dpi islands rasterize at twice the screen resolution.
