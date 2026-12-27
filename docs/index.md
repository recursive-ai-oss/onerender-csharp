# Documentation

Normative descriptions of how the engine behaves where the specifications leave room, and of its public formats. Start with the [README](../README.md) for what the packages are and how to call them.

| Page | What it covers |
|---|---|
| [guide.md](guide.md) | Using the engine below `ToImage` and `ToPdf`: pages, display lists, interactive pages and game UIs, fonts, design rules. |
| [comparison.md](comparison.md) | OneRender against headless Chrome and wkhtmltopdf, with timings and the method. |
| [building.md](building.md) | Platforms, building from source, tests, smoke apps. |
| [architecture.md](architecture.md) | The pipeline: styled-node tree, computed values, box tree, layout algorithms (block, inline, float, positioned, flex, grid, table, multi-column, paged), paint, incremental updates, interaction, animations. Each section lists what checks it. |
| [layout-conventions.md](layout-conventions.md) | Choices made where the specifications allow several results, each with the browser evidence and the spec text, and the user agent style sheet. |
| [text.md](text.md) | The text service: font resolution and fallback, shaping, `@font-face`, limits on hostile font data. |
| [color-glyphs.md](color-glyphs.md) | Colour glyphs (COLR, sbix, SVG, CBDT), emoji sequences, variation selectors, installed-font limits. |
| [display-list.md](display-list.md) | The versioned display list format: items, ids, scopes, damage, in-place patching. What a backend or a GPU adapter consumes. |
| [memory.md](memory.md) | What is kept between drawings for the whole process, how to let it go or keep less of it. |
| [script-runtime.md](script-runtime.md) | The page APIs a script runtime needs: resize and intersection observer inputs, scroll APIs with smooth scrolling and snapping, viewport and DPR notification, resolved values, the document selection, and where each sits in the frame order. |
| [vertical-writing-modes.md](vertical-writing-modes.md) | `writing-mode` other than `horizontal-tb`: flow frames, orthogonal flow roots, positioned boxes, scroll bars and text in vertical flows, and what is not done yet. |
| [lists-and-markers.md](lists-and-markers.md) | List item numbering (`start`, `reversed`, `value`, counter properties), markers as text boxes, `::first-line`/`::first-letter` splitting, `quotes`, and kerning across inline boxes. |
| [reading-order.md](reading-order.md) | `reading-flow` and `reading-order`: which elements are items, the sort keys of each keyword, out-of-flow items, `display: contents` groups, slots, and how focus navigation uses the order. |
| [multicol-fragmentation.md](multicol-fragmentation.md) | How a multi-column container's content is cut into columns: spanners inside blocks, floats, nested containers, fixed-height overflow. |
| [nested-documents.md](nested-documents.md) | `iframe`, `object` and `embed` showing HTML documents: how the host supplies them, layout, paint, defaults and known gaps. |
| [svg-references.md](svg-references.md) | `use`, gradients and clip paths that name an element of another inline `svg` or a sprite file. |
| [media.md](media.md) | `video` and `audio`: the host seam, events, built-in controls and their measurements, accessibility, limits. |
| [animated-images.md](animated-images.md) | Animated GIF and WebP: frame handles, timing, loops, visibility. |
| [find.md](find.md) | Find in page: what is searched, the calls, the highlights. |
| [dialogs.md](dialogs.md) | Dialog `beforetoggle`, `toggle`, `cancel` and `close` events and their order. |
| [scroll-controls.md](scroll-controls.md) | Scroll buttons and markers: boxes, `:disabled` and `:target-current`, activation, focus. |
| [layout-changes.md](layout-changes.md) | Which boxes moved or came into sight since the last look. |
| [forms.md](forms.md) | Form controls, their metrics and states, text editing and IME composition. |
| [editing-hosts.md](editing-hosts.md) | `contenteditable` and design mode: what is editable, caret, typing and deleting with Input Events, composition, what is not done. |
| [fullscreen.md](fullscreen.md) | How a host does full screen, and what the page does with the elements. |
| [spelling.md](spelling.md) | Spellchecking of editable text: the host seam, the `spellcheck` attribute, what is asked and when, the squiggle and `::spelling-error`, suggestions and replacement. |
| [selection.md](selection.md) | The page's selection: what a host does to show it, `::selection`, defaults, `user-select`, images, line ends, known differences from Chrome. |
| [user-select.md](user-select.md) | `user-select`: computed and used values, what a host that selects and copies text reads per element. |
| [media-environment.md](media-environment.md) | The host's media features at creation and at runtime (`SetMedia`, `MatchMedia`), system colors, forced colors mode, and `env()` values (`SetEnvironment`). |
| [animations.md](animations.md) | CSS Transitions and Animations on the host's clock, and where they deviate from the specifications. |
| [anchor-positioning.md](anchor-positioning.md) | CSS Anchor Positioning 1: how anchors are found, how the area, alignment and fallbacks are applied, hiding, known gaps. |
| [corner-shape.md](corner-shape.md) | `corner-shape` and `border-shape`: how the contour is built, what draws with it, outside-of-spec choices, known gaps. |
| [paint-worklets.md](paint-worklets.md) | `paint()` images (CSS Painting API 1): what the engine does and what a host that runs paint worklets provides. |
| [motion-path.md](motion-path.md) | CSS Motion Path 1: values, the offset transform and its order, where path coordinates start, SVG shapes by `url()`, animation, known gaps. |
| [pdf.md](pdf.md) | PDF output: pages, vector or raster islands, tags, limits, known limitations, how it is validated. |
| [razor.md](razor.md) | Rendering a Razor component to a PDF or an image. |
| [untrusted-input.md](untrusted-input.md) | Rendering pages from strangers: process limits, options to set, the limits that always apply. |
| [accessibility-facts.md](accessibility-facts.md) | The rendered page facts produced for accessibility checks. |
| [geometry-differential.md](geometry-differential.md) | How layout is compared with Chrome, element by element: formats, tolerance, corpus sets. |
| [pixel-similarity.md](pixel-similarity.md) | Pixel comparison with Chrome screenshots (information only). |
| [wpt-results.md](wpt-results.md) | The Web Platform Tests reftest runner, how results are counted, and the floors. |
| [benchmarks.md](benchmarks.md) | The interactive and document benchmarks, how they are run and how to read them. |

Measured results are in [`results/`](../results). Fuzz targets are described in [`fuzz/README.md`](../fuzz/README.md), CI in [`.github/workflows/ci.yml`](../.github/workflows/ci.yml) and the package checks in [`tools/ci/`](../tools/ci).
