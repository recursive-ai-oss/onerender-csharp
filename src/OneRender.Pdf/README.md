# RecursiveAI.OneRender.Pdf

Turns HTML into a tagged PDF, in process, with no browser. Print CSS works: `@page` size and margins, margin boxes, page counters, running headers, `target-counter()` and repeated table headers. Output is tagged by default, with the structure tree taken from the HTML (headings, paragraphs, tables, figures with alt text, links), text extraction data, font subsetting, bookmarks, and the PDF/UA-1 and PDF/A-2a profiles.

```csharp
using OneRender.Pdf;

byte[] pdf = HtmlPdf.ToPdf(html, new HtmlPdfOptions { Page = PdfPageSetup.A4 });
```

`HtmlPdf.ToPdf(html, stream, options)` writes page by page. `DisplayListPdfWriter` is the low level, one display list per page. Effects the PDF model cannot express (some filters, blend modes) are rasterized into images with a diagnostic. Details: <https://github.com/recursive-ai-oss/onerender-csharp/blob/main/docs/pdf.md>.

Known limitation: tagged PDF/UA-1 output with complex-script text (full Arabic, Devanagari or Thai sentences) can fail veraPDF rule 7.21.7, because glyphs inside multi-glyph clusters have no `ToUnicode` mapping. Extracted text is correct. Pages that mix scripts with short complex-script words pass.

Part of OneRender, a pure .NET HTML and CSS rendering engine that turns HTML into images, PDFs and interactive native UI without a browser: <https://github.com/recursive-ai-oss/onerender-csharp>. Licence `MIT OR Apache-2.0`; see `THIRD-PARTY-NOTICES.md` in the package for bundled third-party material.
