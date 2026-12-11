# RecursiveAI.OneRender.Image

Renders HTML or a OneRender display list to pixels, in process, with no browser. The default fonts come with it, so output is the same on every machine.

```csharp
using OneRender.Image;

RgbaImage image = HtmlRender.ToImage(html, new HtmlRenderOptions { Width = 800, Height = 600, DevicePixelRatio = 2 });
File.WriteAllBytes("page.png", image.ToPng());
```

Stylesheets, images and fonts the page references are passed in through `HtmlRenderOptions.Resources`; nothing is fetched. `DisplayListRasterizer` renders any display list, or a region of it, which is what a viewer with damage regions wants. A side-by-side with Chrome is in the README: <https://github.com/recursive-ai-oss/onerender-csharp/blob/main/README.md>.

Part of OneRender, a pure .NET HTML and CSS rendering engine that turns HTML into images, PDFs and interactive native UI without a browser: <https://github.com/recursive-ai-oss/onerender-csharp>. Licence `MIT OR Apache-2.0`; see `THIRD-PARTY-NOTICES.md` in the package for bundled third-party material.
