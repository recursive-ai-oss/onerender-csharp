# RecursiveAI.OneRender.Razor

Renders a Razor component to a PDF or an image in one call, in an ASP.NET Core app, with no browser. Stylesheets, images and fonts are served from `wwwroot` and static web assets; nothing is fetched over the network.

Register it with `builder.Services.AddOneRender()`, then ask the `RazorRenderer` service for a PDF or an image of a component (`RenderPdfAsync<T>`, `RenderImageAsync<T>`). A complete worked example is in <https://github.com/recursive-ai-oss/onerender-csharp/blob/main/docs/razor.md>.

The output is the same as calling `HtmlPdf` and `HtmlRender` with the same markup. The package references the ASP.NET Core shared framework. Details: <https://github.com/recursive-ai-oss/onerender-csharp/blob/main/docs/razor.md>.

Part of OneRender, a pure .NET HTML and CSS rendering engine that turns HTML into images, PDFs and interactive native UI without a browser: <https://github.com/recursive-ai-oss/onerender-csharp>. Licence `MIT OR Apache-2.0`; see `THIRD-PARTY-NOTICES.md` in the package for bundled third-party material.
