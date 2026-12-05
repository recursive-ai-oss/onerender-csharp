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

## Fragments, scrolling and paint order

- A `src` with a fragment (`page.html#target`) opens the document scrolled to the element that has that id: aligned to the top of the scrollport with the element's `scroll-margin` and the container's `scroll-padding`, snapped where `scroll-snap-align` asks (the same code as `InteractivePage.ScrollIntoView`).
- CSS2 Appendix E: the content of a block-level frame is painted with the foreground (step 7), after the backgrounds of later in-flow blocks; its own background and border stay with step 4. (Other replaced elements still paint their content with their box.)
- `<meta name="color-scheme">` in the head of a document sets its root `color-scheme` below author rules.
- Interactive pages: `InteractivePage.Repaint` and `LivePage` paint nested documents (a list that holds one is painted in full each time; pages without frames keep their patch paths and 0 B). `InteractivePage.TryElementFromPointInFrame` returns the deepest element of the nested documents under a point. A `LivePage` has no markup, so it shows documents only for a `src` its tree's resolver answers.

## Known gaps

- `frame-sizing: content-height` (CSS Sizing 4 section 6) is done for documents with a `<meta name=responsive-embedded-sizing>` in the head: the frame is as tall as the document laid out at the frame's used width (the root's scrollable overflow, rounded up), within min and max height, unless `height` is set. The origin check of `allow-origins` is not made, and changes to the meta made by script are out of scope.
- Pointer, keyboard and wheel input are not delivered into a nested document, and a nested document's own animations do not run.
- An absolutely positioned box whose static position lies just before a forced page break is placed on the next page (fragmentation).
