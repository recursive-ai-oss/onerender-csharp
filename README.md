# OneRender

[Website](https://recursiveai.org/onerender/) · [Docs](https://recursiveai.org/onerender/docs/) · [Cookbook](https://recursiveai.org/onerender/cookbook/)

OneRender is a pure .NET HTML and CSS rendering engine, written from the web specifications. It turns HTML into PNG images and tagged PDFs inside your process, with no browser, no Chromium and no native dependencies, and its layout is checked against Chrome's.

Use it where you would otherwise launch headless Chrome (Puppeteer, PuppeteerSharp, Playwright) or shell out to wkhtmltopdf to make a PDF or a screenshot from HTML, or where you would buy a commercial HTML-to-PDF library. Output is byte-identical on every machine.

It is an engine, not a UI toolkit: it lays out and paints HTML and CSS and handles pointer, keyboard and focus events, and a host draws the result. [OneApp](https://github.com/recursive-ai-oss/oneapp-csharp), a .NET desktop app framework, and [OneGame](https://github.com/recursive-ai-oss/onegame), a game engine, use it to draw their UI.

The same page, rendered by OneRender (left) and Chrome 156 (right), both with the same font files at 640×460 ([the page](docs/img/page/hero.html)). Flexbox, grid, a table, gradients, shadows, web-style typography and inline SVG:

| OneRender | Chrome 156 |
|---|---|
| ![The page rendered by OneRender](docs/img/hero-onerender.png) | ![The page rendered by Chrome](docs/img/hero-chrome.png) |

The only visible difference is the width of the "Seats" column, by a fraction of a pixel.

## Install

```sh
dotnet add package RecursiveAI.OneRender.Image   # HTML to PNG
dotnet add package RecursiveAI.OneRender.Pdf     # HTML to a tagged PDF
```

Target framework `net10.0`. The default fonts ship in `RecursiveAI.OneRender.Fonts`, which the Image package brings with it.

## Quick start

```csharp
using OneRender.Image;
using OneRender.Pdf;

string html = File.ReadAllText("report.html");

RgbaImage image = HtmlRender.ToImage(html, new HtmlRenderOptions { Width = 640, Height = 460, DevicePixelRatio = 2 });
File.WriteAllBytes("report.png", image.ToPng());

byte[] pdf = HtmlPdf.ToPdf(html, new HtmlPdfOptions { Page = PdfPageSetup.A4 });
File.WriteAllBytes("report.pdf", pdf);
```

The engine never fetches anything: stylesheets, images and fonts the page references come from `HtmlRenderOptions.Resources` / `HtmlPdfOptions.Resources`, a function from address to bytes. Print CSS works in the PDF path: `@page`, margin boxes, page counters, running headers and `target-counter()`. The PDF is tagged for accessibility by default.

## What it does

- **HTML and CSS to pixels or PDF.** Block, inline, float, positioned, flex, grid, table, multi-column and paged layout; transforms, filters, gradients, SVG, colour emoji; fonts shaped for complex scripts.
- **Interactive pages.** The engine produces a display list (a retained list of draw commands: rectangles, text runs, images) that a host draws with any graphics API. Hit testing, DOM-standard events, focus, scrolling, form controls with text editing and IME, `contenteditable`, CSS transitions and animations on a clock the host drives, and `video`/`audio` elements the host feeds. A change to the page restyles and repaints only what it touched, and a frame with no change allocates nothing.
- **Razor.** `RecursiveAI.OneRender.Razor` renders a Razor component to PDF or an image in one call, for invoices and reports in ASP.NET Core.
- **Accessibility facts.** `RecursiveAI.OneRender.Accessibility` reports rendered boxes, paint order and the colours behind text, for contrast checks.
- **Deterministic and safe.** The same input, fonts and time give the same pixels and PDF bytes on every platform. Safe C#, no reflection, NativeAOT, trimming and WebAssembly clean.

## How it compares

|  | OneRender | Headless Chrome / Puppeteer / Playwright | wkhtmltopdf |
|---|---|---|---|
| Install | NuGet package | A full browser install, plus a driver | A native binary, no longer maintained |
| Runs | In your process | As a child process you manage | As a child process |
| JavaScript | No | Yes | Yes (old engine) |
| Same output on every machine | Yes, with the bundled fonts | Depends on the host's fonts and Chrome build | No |
| Chrome's layout | Checked against Chrome 156 (below) | It is Chrome | An old WebKit |

Chrome is the right choice when the page needs JavaScript or every modern feature. OneRender is the right choice when you generate the HTML yourself (reports, invoices, emails, receipts, thumbnails, UI) and want a library that does not bring a browser.

**Speed.** On an AMD Ryzen 9 7950X3D (four cores used), Linux, .NET 10, OneRender 1.7.1 and Chrome for Testing 156 (the pinned Chrome build used for comparisons), a warm in-process `HtmlPdf.ToPdf` of the 180-row statement template ([`testdata/templates/statement`](testdata/templates/statement)) took 117 ms (median of 7), and rendering the page above to PNG 31 ms (median of 30). Chrome 156's `--print-to-pdf` of the same statement took about 410 ms and its screenshot of the page above about 380 ms (wall time of five launches each, including starting the browser). The two are not the same kind of number: OneRender has no process to start, which is the point for a server making many documents. Method and caveats in [docs/comparison.md](docs/comparison.md).

**Fidelity.** Compared element by element with Chrome 156 on the same fonts, the six document templates (invoice, statement, receipt, certificate, email, report) match to within tolerance at 99.967% ([method and the Web Platform Tests results](docs/geometry-differential.md)).

## Packages

| Package | What it is |
|---|---|
| `RecursiveAI.OneRender.Image` | HTML or a display list to pixels: `HtmlRender.ToImage`. |
| `RecursiveAI.OneRender.Pdf` | HTML or a display list to a tagged PDF: `HtmlPdf.ToPdf`. |
| `RecursiveAI.OneRender.Razor` | A Razor component to PDF or an image. |
| `RecursiveAI.OneRender` | The engine: style, layout, paint to a display list, hit testing, events, forms. Use it directly to draw the display list yourself. |
| `RecursiveAI.OneRender.Accessibility` | Rendered page facts for accessibility checks. |
| `RecursiveAI.OneRender.Fonts` and the `.Fonts.Noto.*`, `.Fonts.Cjk`, `.Fonts.Emoji` packages | Default fonts, and opt-in coverage for other scripts, CJK and emoji. |

## Known limitations

- No JavaScript, networking or clock: the host supplies resources and time.
- Tagged PDF/UA-1 output (the PDF accessibility standard, checked with the veraPDF validator) with complex-script text (full Arabic, Devanagari or Thai sentences) can fail veraPDF rule 7.21.7, because glyphs inside multi-glyph clusters have no `ToUnicode` mapping. Extracted text is correct.
- CSS footnotes, scroll-driven animations and view transitions are not implemented. Date, time, colour and file controls work in the en-US locale; native pickers are the host's. The lists are in [docs/index.md](docs/index.md).

## Documentation

[docs/index.md](docs/index.md) lists every page. Start with [using the engine directly and interactively](docs/guide.md), [PDF output](docs/pdf.md), [Razor](docs/razor.md), [forms](docs/forms.md), [the display list format](docs/display-list.md), [platforms, building and testing](docs/building.md) and [benchmarks](docs/benchmarks.md).

## Licence

`MIT OR Apache-2.0`, copyright Recursive AI, LLC (`LICENSE-MIT`, `LICENSE-APACHE`). Font packages are `(MIT OR Apache-2.0) AND OFL-1.1`. Bundled third-party material is in `THIRD-PARTY-NOTICES.md`.
