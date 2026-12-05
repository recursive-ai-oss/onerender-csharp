# Nested documents

An `iframe`, `object` or `embed` whose resource is an HTML document shows that document inside its content box (HTML Standard §4.8.5 to §4.8.7, rendering §15.4.1). This page describes what the engine does and where it chooses.

## Supplying the document

The engine never fetches. The host answers `IResourceResolver.TryGetDocument(address, out html)` with the source text of the document at an absolute address (the element's `src`, or `data` for `object`, resolved against the address of the containing document, fragment removed). The default implementation returns false, so a host that does not implement it gets no nested documents. `ImageStore` (in `.Image`) answers from the same byte lookup it uses for images, and refuses anything that is an image, an SVG document or contains NUL bytes, so a frame whose resource is an image keeps drawing it as an image.

- `iframe srcdoc` is the document's source; its base address is the embedder's. It wins over `src`.
- `data:` addresses show a document only for the media types `text/html` and `application/xhtml+xml`; other `data:` resources are images.
- `about:` addresses and empty sources show nothing.

## Layout and paint

- The nested page is a page of its own: viewport and media-query size are the element's content box (clamped to 1 to 100,000 px per axis), it has its own initial containing block, root scroll state and viewport scroll bars (`ScrollbarMode` of the embedder; none when the iframe has `scrolling="no"`).
- It is laid out when the embedding page is first painted at a given size and kept while the element's address, size and color scheme do not change. A document that embeds itself stops at a depth of 4; one page holds at most 64 frames.
- Paint: a clip to the content box (rounded when the element has radii), a translation to the content origin, then the nested page's own items. Item ids of a nested page are mixed with a salt per frame (`DisplayList` keeps a frame serial), so they cannot clash with the embedder's; the display list format is unchanged (no new item kinds).
- The embedder's incremental paint paths (patching) are off while a nested document is in the list.

## Defaults

- The 300 by 150 of an `iframe`, or of an `embed`/`object` whose resource has no size of its own, is a default size, not an aspect ratio: with a specified height and `width: auto` the width stays 300 (CSS2 §10.3.2), and `aspect-ratio: auto <ratio>` uses its ratio.
- `frameborder="0"` removes the user agent sheet's inset border (an author border is left alone).
- Color scheme (CSS Color Adjust 1 §2.2): the nested document prefers the scheme of the embedding element; when the element's `color-scheme` is `normal`, the embedding document's root decides. A nested document whose root scheme equals that has a transparent canvas; with another scheme its canvas is opaque in its own scheme.

## Known gaps

- Fragment navigation (`#target`) and the scroll-snap scroll-target features inside a frame; the experimental `frame-sizing` property; `<meta name=color-scheme>` on the embedding document.
- A block-level frame's content paints with its background (CSS2 Appendix E step 4) instead of in the foreground phase, so a later in-flow block with a negative margin paints over it.
- Interactive pages (`InteractivePage`, `LivePage`) do not paint nested documents yet, and hit testing does not enter them; PDF and image output through `HtmlPage` and `PagedDocument` do.
