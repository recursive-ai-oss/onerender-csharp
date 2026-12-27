# Nested documents

An `iframe`, `object` or `embed` whose resource is an HTML document shows that document inside its content box (HTML Standard §4.8.5 to §4.8.7, rendering §15.4.1). This page describes what the engine does and where it chooses.

## Supplying the document

The engine never fetches. The host answers `IResourceResolver.TryGetDocument(address, out html)` with the source text of the document at an absolute address (the element's `src`, or `data` for `object`, resolved against the address of the containing document, fragment removed). The default implementation returns false, so a host that does not implement it gets no nested documents. `ImageStore` (in `.Image`) answers from the same byte lookup it uses for images, and refuses anything that is an image, an SVG document or contains NUL bytes, so a frame whose resource is an image keeps drawing it as an image.

- A frame whose document the resolver did not have stays empty while its address and size stay the same. A host that fetches asynchronously calls `InteractivePage.ReloadFrames(address)` when the document has arrived (the address as the resolver was asked for it, fragment ignored), or `ReloadFrames()` for every frame; the next paint asks the resolver again. Frames reloaded are made again, so listeners, focus and scroll state on their pages are lost.
- `iframe srcdoc` is the document's source; its base address is the embedder's. It wins over `src`.
- `data:` addresses show a document only for the media types `text/html` and `application/xhtml+xml`; other `data:` resources are images.
- `about:` addresses and empty sources show nothing.

## What a host may refuse

`IImageSource.AllowsEmbeddedResource(element, address)` is asked about the address an `iframe` (`src`), `object` (`data`) or `embed` (`src`) names, so that a host can apply its own rules, such as a content security policy or a sandbox. The same member of `IResourceResolver` lets a host without an image source answer; an object that is both is asked once, and with two objects either can refuse.

- It is asked when the element's box is made with a non-empty address, and again when the address changes or the box is made again. It is not asked at paint time, and `srcdoc` is not asked about. It is asked during building and restyling, so the answer must not depend on running script.
- Nested documents are asked too, with their own elements and absolute addresses.
- A refused address is not looked up at all for that element, as a picture, an SVG image or a document. Nothing of it is shown, and an `object` shows its fallback content. `IFrameHost.TryGetFrame` is still asked for the element.
- A class that wraps another image source or resolver has to forward this member: the default allows everything.

When `HtmlPageOptions.FrameHost` is set, the address of an `iframe` is never looked up as a picture, in the page and in the documents inside it, also when the frame host declines the element. `TryGetDocument` still applies to a declined frame. Without a frame host an `iframe` whose resource is an image shows it.

## Pages the host supplies

A host that loads and runs frame documents itself sets `HtmlPageOptions.FrameHost`. `IFrameHost.TryGetFrame(element, width, height, out page)` is asked first, for every `iframe`, `object` and `embed` (with or without `src`); when it returns false, `srcdoc` and `TryGetDocument` apply as above. The returned `InteractivePage` is painted, hit tested and given input like a frame of the engine's own.

- The host owns the page: the engine never disposes it, reloads it (`ReloadFrames`), changes its environment or advances its clock, and `IsAnimating` does not include it.
- The call happens while painting, hit testing, routing input and moving focus, so it returns a ready page without running script or changing the embedder. When the size differs, the host resizes the page in the call and fires `resize` later in the frame's own task.
- The host calls `InteractivePage.InvalidateFrame(element)` on the embedder after the frame's content changed or another page took its place. The next `Repaint` paints the whole list; nothing is laid out.
- The frame is painted into the embedder's display list, so both pages must use image handles and fonts that one renderer resolves.
- Layout does not ask the host, so `responsive-embedded-sizing` does not apply to these frames.
- A page that stops being shown, such as that of a removed frame a script still holds, keeps the pages painted inside it. `InteractivePage.ReleaseNestedPages` lets go of them (and `Dispose` does): documents the engine made end, host pages are only forgotten, and the next paint asks again.
- Host pages nest 10 deep, with no limit on their number. Documents the engine makes itself keep the limits below and do not ask the host.

## Fonts

`@font-face` faces belong to the document that declares them (CSS Fonts 4 section 4). A document the engine makes for a nested element has a collection of its own: it sees the fonts the host had registered when it was made and its own faces, not the embedder's, and its faces are not the embedder's. `InteractivePage.FontArrived` on the outer page reaches the nested documents. The nested document is shaped by a `TextFontProvider` with the hyphenator of the embedder's, also when the host's `IFontProvider` is another implementation.

Pages the host makes itself, those of `IFrameHost` included, use the provider the host gives them. Pages that share a provider share its `@font-face` faces, and the page built last decides them, so give each page its own.

Known gap: the image backend draws `<text>` of an inline SVG with the outer document's web fonts, so inside a nested document a web font in SVG text falls back.

## Layout and paint

- The nested page is a page of its own: viewport and media-query size are the element's content box (clamped to 1 to 100,000 px per axis), it has its own initial containing block, root scroll state and viewport scroll bars (`ScrollbarMode` of the embedder; none when the iframe has `scrolling="no"`).
- It is laid out when the embedding page is first painted at a given size and kept while the element's address, size and color scheme do not change. A document that embeds itself stops at a depth of 4; one page holds at most 64 frames.
- Paint: a clip to the content box (rounded when the element has radii), a translation to the content origin, then the nested page's own items. Item ids of a nested page are mixed with a salt per frame (`DisplayList` keeps a frame serial), so they cannot clash with the embedder's; the display list format is unchanged (no new item kinds).
- The embedder's incremental paint paths patch the page around a nested document and then paint each nested document again over its own items; a change to the box that shows one, and a layout that adds or removes fragments, paint the list in full.

## Defaults

- The 300 by 150 of an `iframe`, or of an `embed`/`object` whose resource has no size of its own, is a default size, not an aspect ratio: with a specified height and `width: auto` the width stays 300 (CSS2 §10.3.2), and `aspect-ratio: auto <ratio>` uses its ratio.
- `frameborder="0"` removes the user agent sheet's inset border (an author border is left alone).
- Color scheme (CSS Color Adjust 1 §2.2): the nested document prefers the scheme of the embedding element; when the element's `color-scheme` is `normal`, the embedding document's root decides. A nested document whose root scheme equals that has a transparent canvas; with another scheme its canvas is opaque in its own scheme.

## Fragments, scrolling and paint order

- A `src` with a fragment (`page.html#target`) opens the document scrolled to the element that has that id: aligned to the top of the scrollport with the element's `scroll-margin` and the container's `scroll-padding`, snapped where `scroll-snap-align` asks (the same code as `InteractivePage.ScrollIntoView`).
- CSS2 Appendix E: the content of a block-level frame is painted with the foreground (step 7), after the backgrounds of later in-flow blocks; its own background and border stay with step 4. (Other replaced elements still paint their content with their box.)
- `<meta name="color-scheme">` in the head of a document sets its root `color-scheme` below author rules.
- Interactive pages: `InteractivePage.Repaint` and `LivePage` paint nested documents (pages with and without frames keep their patch paths; a nested document that looks the same damages nothing). `InteractivePage.TryElementFromPointInFrame` returns the deepest element of the nested documents under a point. A `LivePage` has no markup, so it shows documents only for a `src` its tree's resolver answers.

## Input and animation (interactive pages)

- In an `InteractivePage` each frame's document is an interactive page of its own (`TryGetFramePage`), with its own listeners, hover, focus, scroll state and animations. It lives as long as the frame's address and size stay, and survives restyles of the embedder.
- A pointer inside a frame's content box is moved into the frame's viewport coordinates and handled by the frame's page; the embedder only marks the frame's element as hovered. A press that starts in a frame keeps routing to it until release. Leaving the frame sends it a `Leave`.
- A press in a frame gives that frame keyboard focus and clears focus in the embedder (and the reverse); key input and `InsertText` go to the focused frame. A frame that is removed, or whose page is replaced, loses that focus.
- A cancelled press (`preventDefault` on `pointerdown` or `mousedown`) moves no focus between documents, in either direction (HTML section 6.6, UI Events). The frame's page takes the focus after its `mousedown` listeners ran.
- Only the focused document's window gets `focus` and `blur`, at any depth: leaving a frame fires `blur` and `focusout` at its focused element and then `blur` at its window, before the window that takes the focus fires `focus`.
- A host whose script moved the focus to another document calls `DropFrameFocus(windowTakesFocus)` on the page that embeds the focused frame: true when the focus comes to that page's document (`window.focus()`), false when it goes elsewhere. `Focus` on an element of the embedder does this by itself.
- Tab and Shift+Tab (and `MoveFocus`) go from the embedder into a frame's document and out again at its ends; a document with nothing to focus is one stop itself.
- A wheel turn over a frame scrolls the frame; when it cannot scroll, the turn scrolls the embedder, which receives no `wheel` event.
- `Advance` moves every frame's animations on the same clock; `IsAnimating` includes them.
- A frame that changed reports `Relaid` (and `Animated` from `Advance`) on the embedder, because the frame is painted into the embedder's list.

## Known gaps

- Responsively sized frames (CSS Sizing 4 §5.3, §5.3.1). `frame-sizing` names the dimension an `iframe` takes from the document it shows instead of the default 300 by 150: `content-width`, `content-height`, `content-inline-size`, `content-block-size` (logical ones follow the element's writing mode), or `auto` (none). `width`, `height` and their attributes come first; `min-` and `max-` sizes apply.
  - A host that runs frames itself reads how far the frame page reaches with `InteractivePage.ContentExtent`, reports it with `InteractivePage.SetFrameContentSize` and locks the document's initial containing block with `InteractivePage.LockInitialContainingBlock` on the frame's page. The host checks the document's opt-in and reads the sizes when the specification says (after `DOMContentLoaded`, at `load`, on `requestResize()`), and forgets them on navigation.
  - For documents the engine shows itself (`srcdoc`, `IResourceResolver.TryGetDocument`) only the height is taken: the frame is as tall as the document laid out at the frame's used width (the root's scrollable overflow, rounded up). The document opts in with `<meta name="responsive-embedded-sizing" content="allow-origins=…">` in its head; the list must name the embedding document's origin with `*`, `'self'`, a scheme or a written-out origin (host wildcards match nothing). Changes to the meta made by script are out of scope.
- Copy, cut, paste, `SelectAll` and composition called on the embedder do not reach the focused frame, and `GetCursor` over a frame reports the embedder's cursor. A host calls these on the frame's page (`TryGetFramePage`).
- An absolutely positioned box whose static position lies just before a forced page break is placed on the next page (fragmentation).
