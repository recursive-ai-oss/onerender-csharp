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

## Viewport and device pixel ratio

- `InteractivePage.Viewport` (`ViewportInfo`: width, height, DPR) and the `ViewportChanged` event, raised when a resize changes any of the three, so a runtime can re-evaluate `matchMedia` lists. `MediaEnvironment` gives the media features the page evaluates against.

## Resolved values

- `GetResolvedValue(element, property, pseudo)` and `LayoutQueries.GetResolvedValue(node, property)`: CSSOM §9 "resolved value" — the used value for the layout-dependent properties (`width`, `height`, margins, paddings, border widths, insets of positioned boxes, `transform` as a matrix, logical names mapped to physical) and for `::before`/`::after`; everything else is OneHtml's computed value serialization. Grid track lists are not resolved yet and return the computed value. Returns `null` for an unknown property.

## Selection

- `DocumentSelection` (`PageSelection`: anchor and focus node and offset, `Type`, `IsCollapsed`, `IsBackward`), `CollapseSelection`, `SetBaseAndExtent`, `ExtendSelection`, `SelectAllChildren`, `CollapseSelectionToStart/End`, `RemoveSelection`, `TryGetSelectionRange`, `SelectionContainsNode`, `GetDocumentSelectionText`. The selection is remapped when the page flushes; offsets are not adjusted for child-list edits.
- `SelectionChanged` is raised when the selection changes, for the runtime to queue a `selectionchange` task.

Checked by `ScriptRuntimeApiTests`, with expectations taken from the sections cited above, and by the script-runtime fuzz target.
