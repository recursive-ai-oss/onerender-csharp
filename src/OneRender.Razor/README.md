# RecursiveAI.OneRender.Razor

Renders a Razor component to a PDF or an image in one call, in an ASP.NET Core app, with no browser. Stylesheets, images and fonts are served from `wwwroot` and static web assets; nothing is fetched over the network.

```csharp
builder.Services.AddOneRender();

RazorPdfResult pdf = await renderer.RenderPdfAsync<Invoice>(parameters);
RazorImageResult img = await renderer.RenderImageAsync<Invoice>(parameters);
byte[] png = img.ToPng();
```

The output is the same as calling `HtmlPdf` and `HtmlRender` with the same markup. The package references the ASP.NET Core shared framework. Details: <https://github.com/recursive-ai-oss/onerender-csharp/blob/main/docs/razor.md>.

Part of OneRender, a pure .NET HTML and CSS rendering engine that turns HTML into images, PDFs and interactive native UI without a browser: <https://github.com/recursive-ai-oss/onerender-csharp>. Licence `MIT OR Apache-2.0`; see `THIRD-PARTY-NOTICES.md` in the package for bundled third-party material.
