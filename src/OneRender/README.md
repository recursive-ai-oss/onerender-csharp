# RecursiveAI.OneRender

A pure .NET HTML and CSS rendering engine: style, layout, paint, hit testing, DOM events, form controls and media, with no browser and no native dependencies. Layout is checked against Chrome's.

HTML goes in (or a styled tree built in C#); the engine builds boxes, lays them out incrementally, and paints a retained display list with stable item ids and damage regions. It does not draw: use `RecursiveAI.OneRender.Image` for pixels, `RecursiveAI.OneRender.Pdf` for a tagged PDF, or draw the display list yourself, as a game or app host does. `InteractivePage` adds events, focus, scrolling, forms and animations on the host's clock, and updates only what changed.

```csharp
var options = new HtmlPageOptions(fonts) { ViewportWidth = 800, ViewportHeight = 600 };   // fonts: FontProviders.CreateDefault() from .Image
HtmlPage page = HtmlPage.Create(html, options);
var list = new DisplayList();
page.Paint(list);
```

The engine has no networking, no clock and no file access: the host supplies resources and time. For HTML to PNG or PDF in one call, start with the README: <https://github.com/recursive-ai-oss/onerender-csharp/blob/main/README.md>. The display list format is specified in <https://github.com/recursive-ai-oss/onerender-csharp/blob/main/docs/display-list.md>.

Part of OneRender, a pure .NET HTML and CSS rendering engine that turns HTML into images, PDFs and interactive native UI without a browser: <https://github.com/recursive-ai-oss/onerender-csharp>. Licence `MIT OR Apache-2.0`; see `THIRD-PARTY-NOTICES.md` in the package for bundled third-party material.
