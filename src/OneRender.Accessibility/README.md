# RecursiveAI.OneRender.Accessibility

Facts about a rendered page for accessibility checks: each element's box, paint order, text boxes, and the colour behind the text, which is what a contrast check needs. They come from OneRender's own layout and paint, in the shape `RecursiveAI.OneHtml.Accessibility` reads.

```csharp
RenderedPage rendered = AccessibilityFacts.Render(html, new HtmlPageOptions(fonts) { ViewportWidth = 1280, ViewportHeight = 800 });
```

`AccessibilityFacts.FromLayout`, `FromPage` and `FromInteractive` build facts from pages you already have. Details: <https://github.com/recursive-ai-oss/onerender-csharp/blob/main/docs/accessibility-facts.md>.

Part of OneRender, a pure .NET HTML and CSS rendering engine that turns HTML into images, PDFs and interactive native UI without a browser: <https://github.com/recursive-ai-oss/onerender-csharp>. Licence `MIT OR Apache-2.0`; see `THIRD-PARTY-NOTICES.md` in the package for bundled third-party material.
