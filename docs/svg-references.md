# References between inline SVGs

An id names an element anywhere in its tree, so a `use`, gradient, clip path, mask, filter or marker of one inline `svg` can name an element of another (SVG 2 §5.6). Pages keep their icons as `<symbol>`s in one hidden `svg` and show them with `<use href="#name">` elsewhere.

- Each `svg` that names something it does not hold gets a copy of it in its own markup. This also works when the source is hidden (`display: none`, `hidden`, zero size, off-screen) and when it comes later in the document. A shadow tree looks up its own ids only.
- A copied `symbol` or shape carries only what is declared on its own elements, so it inherits from the `use` that shows it (`currentColor` is the icon's colour). Properties inherited from the sprite's ancestors are not carried. A copied paint server, clip path, mask, filter or marker takes `color` from where it stands.
- `use href="file.svg#name"` asks the host for the file with `IResourceResolver.TryGetSvg` when the page is built. Only files of the document's origin (scheme, host and port) are asked for, and never `data:` addresses. The engine never fetches. A file the host does not have yet is asked for again at `InteractivePage.ImageAvailable()`, and drawn from then on.
- References that form a cycle draw each element once. Limits: 64 copies and 262,144 characters per `svg`, 16,777,216 characters for all copies of a document, 64 files of at most 2,097,152 characters each and 8,388,608 together. Over a limit, the rest is not drawn and a diagnostic says so.
- Changing, adding or removing a copied element redraws the `svg`s that copy it.
