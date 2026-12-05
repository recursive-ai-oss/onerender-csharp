# Page APIs for a script runtime

Synchronous, public C# APIs that answer what DOM scripting asks of a page: observers, scrolling, computed style, the viewport and the selection. Nothing here needs a script engine, and none of it adds a private event model: events go through the shared DOM dispatcher. Two layers, as everywhere else: the low level is on `LayoutQueries` and `LivePage`; the happy path is on `InteractivePage`. A missing page, box or node is a legal state and returns `false`, `null` or an empty result, never throws.

## Frame order

A host turns one task into one frame in this order. Each API below says where it belongs.

1. Run tasks and microtasks; mutations commit to the page (`InteractivePage.Flush`).
2. `Advance(now)`: animations and smooth scrolls tick on the host's clock; `scroll`/`scrollend` are raised (or queued, see below).
3. `DispatchPendingScrollEvents()` when `DeferScrollEvents` is on.
4. Update the rendering: gather resize observations, then intersection observations (Resize Observer §3.3 and Intersection Observer §3.2 run after layout, repeating deeper-first for resize until no shallower box changes).
5. Paint (display list), present.

## Observers (`LayoutQueries`)

- `GetResizeObservation(target, out ResizeObservation)`: content, border and device-pixel-content boxes (Resize Observer §3). A non-replaced inline box has no box and reports 0×0. The device-pixel box snaps each content edge from its layout position, half away from zero.
- `GatherResizeObservations(targets, boxes, lastReported, results)`: the "gather active observations" step over caller-owned spans; an entry is active when the observed box differs from `lastReported` (initially (-1, -1), so the first read always reports).
- `ComputeIntersection(target, root, rootMargin, scrollMargin, out IntersectionResult)`: the intersection rectangle, ratio and `isIntersecting`, with the target clipped by every ancestor scroll container and by the root across shadow boundaries. `IntersectionMargin.TryParse` reads `rootMargin`/`scrollMargin` strings; `ThresholdIndex` maps a ratio to the threshold list. `isIntersecting` is true when the clipped rectangle is non-empty or the target touches the root edge, so a target wholly clipped by an ancestor is not intersecting.
- Overloads for `Node`, `MutableNode` and `StyledNode`. Steady-state reads allocate nothing.

## Scrolling (`InteractivePage`)

- `ScrollViewport`, `ScrollViewportBy`, `ScrollTo(element, ScrollToOptions)`, `ScrollBy`: absolute and relative; a missing axis stays, NaN counts as 0, positions clamp to the scrolling area (CSSOM View §7).
- `ScrollIntoView(element, ScrollIntoViewOptions)`: `block`/`inline` of start, center, end, nearest, for every scrolling ancestor.
- `behavior`: `auto` follows the `scroll-behavior` property; `smooth` animates on the host clock. The duration is clamp(25·√distance, 100, 750) ms with a smoothstep curve, starting at the first `Advance` after the call; the specification leaves both to the user agent. `IsScrollAnimating`, `CancelScrollAnimations()`.
- Snapping (CSS Scroll Snap 1): a programmatic scroll snaps on the axes the caller set; `proximity` uses a threshold of a third of the snapport. `scroll-snap-*`, `scroll-margin-*`, `scroll-padding-*` are parsed and computed.
- `ScrollingElement` / `ScrollingMutableElement`: the root element in standards mode, the body in quirks mode, when it scrolls.
- Events: `scroll` per change and `scrollend` when the scroll finishes, dispatched through the shared dispatcher. By default they fire inside the operation. With `DeferScrollEvents = true` they wait, one per target and kind (at most 1,024), until `DispatchPendingScrollEvents()` runs them in queue order; a runtime calls it as a task. A scroll frame allocates nothing.
- Every source goes through the same path, so the queue covers them all: `ScrollTo`/`ScrollBy`/`ScrollViewport*`/`ScrollIntoView`, `ScrollElementTo`, smooth-scroll steps in `Advance`, wheel and keyboard scrolling, scrollbar thumb drags and arrow clicks, focus and `Focus(...)` scrolling the element into view, a text control scrolling to keep its caret in view, and the clamp that follows a resize or relayout. To learn which scroll positions moved during an input call (`HandleWheel`, `HandleKey`, `HandlePointer`, `Focus`), read the queue afterwards: `PendingScrollEventCount` and `TryGetPendingScrollEvent(index, out target, out end)` list the document node (viewport) or element for each `scroll` and `scrollend`, then `DispatchPendingScrollEvents()` raises them. An entry names where a scroll happened, not how far; read `LayoutQueries.ScrollTop/ScrollLeft` for the position.
- Scroll offsets are whole device pixels, half away from zero, held as a 32-bit float, as in Chrome 156 (measured with `--force-device-scale-factor` 1, 1.5 and 2): `scrollTop = 10.5` reads 11 at a ratio of 1, 10.667 at 1.5 (16 device pixels) and 10.5 at 2. The snap applies to the positions a script asks for (the scroll APIs, `ScrollElementTo`, `ScrollViewportTo`, and each step of a smooth scroll), then the position clamps to the scrolling area; `scrollTop`/`scrollLeft` read back what was stored. Wheel, keyboard and scrollbar input move by exact amounts: that was not probed in the reference browser, so it is left as it was. A request that snaps to the current position moves nothing and raises no event.

## Clip query and visibility (`LayoutQueries`)

- `GetClipRect(element, out ElementClip)`: the border box of the element cut by every clipping ancestor and then by the viewport, in viewport coordinates. `ElementClip.HasBox`, `IsEmpty` (nothing can show; touching edges still count), `IsClipped`, `Rect`. Ancestors are walked along the containing block chain for `overflow` (padding box less scrollbars, `overflow-clip-margin` on `clip` axes, a `visible` axis is not cut) and `contain: paint` (padding box); the box's own parents are walked for `clip-path` (bounding box: exact for `inset()`, `rect()`, `xywh()`, `circle()`, `ellipse()` and square-cornered `polygon()`; the control-point box for `path()` and `shape()`; the reference box for `url()` and rounded polygons) and, on positioned boxes, `clip`. The element's own `clip-path` and `clip` are not applied. `ComputeIntersection` uses this same chain (up to its root), so observers and this query agree. Allocates nothing once warm.
- `CheckVisibility(element, CheckVisibilityOptions)`: `Element.checkVisibility()`. False without a box (`display: none`, `display: contents`, detached) or inside `content-visibility: hidden`; with `CheckOpacity`/`OpacityProperty` false when the element or an ancestor has `opacity: 0`; with `CheckVisibilityCss`/`VisibilityProperty` false when `visibility` is not `visible`; with `ContentVisibilityAuto` false inside an `auto` ancestor whose box does not touch the viewport. `content-visibility` is a computed property now, but the engine still lays out and paints skipped contents; only this query reads it.

## Viewport and device pixel ratio

- `InteractivePage.Viewport` (`ViewportInfo`: width, height, DPR) and the `ViewportChanged` event, raised when a resize changes any of the three, so a runtime can re-evaluate `matchMedia` lists. `MediaEnvironment` gives the media features the page evaluates against.

## Resolved values

- `GetResolvedValue(element, property, pseudo)` and `LayoutQueries.GetResolvedValue(node, property)`: CSSOM §9 "resolved value" — the used value for the layout-dependent properties (`width`, `height`, margins, paddings, border widths, insets of positioned boxes, `transform` as a matrix, logical names mapped to physical) and for `::before`/`::after`; everything else is OneHtml's computed value serialization. Grid track lists are not resolved yet and return the computed value. Returns `null` for an unknown property.

## Selection

- `DocumentSelection` (`PageSelection`: anchor and focus node and offset, `Type`, `IsCollapsed`, `IsBackward`), `CollapseSelection`, `SetBaseAndExtent`, `ExtendSelection`, `SelectAllChildren`, `CollapseSelectionToStart/End`, `RemoveSelection`, `TryGetSelectionRange`, `SelectionContainsNode`, `GetDocumentSelectionText`. The selection is remapped when the page flushes; offsets are not adjusted for child-list edits.
- `SelectionChanged` is raised when the selection changes, for the runtime to queue a `selectionchange` task.

Checked by `ScriptRuntimeApiTests`, with expectations taken from the sections cited above, and by the script-runtime fuzz target.
