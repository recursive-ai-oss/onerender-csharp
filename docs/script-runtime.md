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

## Web Animations (`InteractivePage`)

The object model of Web Animations 1 over the engine's own animation controller, so script animations, CSS animations and CSS transitions share one timing model, one effect stack and one display-list path.

- **Timeline.** `DocumentTimeline.CurrentTime` is `AnimationTime`, the clock the host drives with `Advance`. `CreateTimeline(originTime)` makes a timeline that starts later. There are no scroll or view timelines.
- **Making an animation.** `Animate(node, keyframes, timing, composite, timeline, play)` is `element.animate()`. Keyframes are `AnimationKeyframe` values in the property/value form of §6.5 (CSS property names, CSS text values; shorthands expand; unknown properties and values that do not parse are ignored). Offsets must lie in 0 to 1 and not decrease, missing ones are spread evenly (the first is 0, the last 1), easings must parse; otherwise `ArgumentException` (the `TypeError` of the IDL). `AnimationTiming` carries delay, endDelay, fill, iterationStart, iterations, duration (NaN is `auto`, which is 0 here), direction and easing, with the specification's defaults. `play: false` is `new Animation(effect)`: idle until `Play()`.
- **Operations.** `Play`, `Pause`, `Reverse`, `Finish`, `Cancel`, `UpdatePlaybackRate`, `Persist`, and the properties `CurrentTime`, `StartTime`, `PlaybackRate`, `PlayState`, `Pending`, `ReplaceState`. Each runs the procedure of §4.4 literally, and the page is brought up to date at once: the element is restyled, laid out if the animated property needs it, and the next `Advance` or `Repaint` shows it. Unresolved times are `NaN`. The spec's `InvalidStateError` cases (finish with rate 0 or an infinite end, play or reverse a negative-rate animation whose end is infinite, pause an unresolved one in that state) throw `AnimationStateException`; setting `CurrentTime` to NaN while it has a value throws `ArgumentException`.
- **Pending tasks and ready.** `Play` and `Pause` leave a pending task that completes at the next `Advance` (the first frame after the call), which sets the start time from that frame's time (§4.4.8, §4.4.9). `ReadyGeneration` changes whenever a new `ready` promise replaces the old one; the `Ready` and `ReadyRejected` notifications settle it. `FinishedGeneration` and the `Finish` and `Cancel` notifications do the same for `finished`.
- **Notifications.** `TryDequeueAnimationEvent` returns `AnimationPlaybackEvent`s (`Ready`, `ReadyRejected`, `Finish`, `Cancel`, `Remove`) sorted by scheduled time, ties in creation order (§4.4.18.1). The scheduled time of `finish` is the effect end on the timeline (not the frame that noticed it); `cancel` and `remove` use the clock at the call or frame. `currentTime` and `timelineTime` are those of the event (NaN for cancel's current time). The call first runs the microtask checkpoint: a finish that the page noticed in a frame (not by `Finish()`, which notifies at once) is deferred until then, so a script that moves the animation out of the finished state in the same task sees no event (§4.4.12). A runtime calls it in a loop as a task after `Advance`, and dispatches DOM `finish`, `cancel` and `remove` events at `AnimationPlaybackEvent.Animation`. Only animations whose handle exists queue notifications.
- **Enumeration.** `GetAnimations()` and `GetAnimations(node, subtree)` return the relevant animations (§4.5.6: current or in effect, replace state not removed) in composite order: CSS transitions, CSS animations (by element, then `animation-name` order), then script animations in creation order (§5.4.1). Handles are stable objects. `Origin`, `AnimationName` and `TransitionProperty` say what an animation is, and `Target` where it is.
- **Composite order and replace.** Per property, effects apply bottom to top: the cascaded value, transitions, CSS animations, script animations in creation order. A keyframe's `composite` (or the effect's) is `replace`, `add` or `accumulate`; add and accumulate sum numbers, same-unit lengths (a mix becomes `calc()`), premultiplied colors and append transform lists, and take the effect value where the property has no addition. After a frame, a finished filling script animation whose every property is also filled by a finished animation above it moves to `ReplaceState.Removed`, queues `Remove`, and stops applying; `Persist()` keeps it (and brings a removed one back). CSS animations and transitions are never replaced.
- **CSS animations and transitions as handles.** The handle is made the first time script enumerates the animation. Script `Pause` and `Play` act on the same state `animation-play-state` drives, and after one of them (or a `Reverse` or `StartTime` change that moves the animation to or from paused) the style no longer plays or pauses that animation (CSS Animations 2 §2); `SetTiming` likewise stops the style sheet's timing from reaching the animation. Until then the style acts when the computed `animation-play-state` changes (§4.5). `Cancel` fires `animationcancel` or `transitioncancel` through the shared dispatcher and leaves the animation idle until `animation-name` changes (a cancelled CSS animation does not restart); a cancelled transition shows the after-change style at once. `Finish` runs the animation to its end and fires the usual `animationend` or `transitionend` at the next frame. `GetKeyframes` of a CSS animation returns the keyframes of its rule, of a transition the two it runs between.
- **Timing read-back.** `GetTiming()` is `getTiming()`; `GetComputedTiming()` resolves the defaults (`Fill` auto becomes none, duration auto is 0) and adds `EndTime`, `ActiveDuration`, `LocalTime`, `Progress`, `CurrentIteration` and `Phase`; `Progress` and `CurrentIteration` are NaN when the effect has no effect value (before or after without fill, or idle).
- **Frame path.** A script animation of only `transform` or `opacity` takes the same path as the CSS one: `Advance` reports `InputOutcome.Animated`, `PatchAnimations` replaces matrices and group opacities in place, nothing is laid out, 0 B per frame. An operation (play, seek, cancel, attach) may allocate, and for anything but transform and opacity relays out, as any style change does.
- **Limits.** 65,536 script animations per page, 512 per element, 1,024 keyframes and 256 values per keyframe, 65,536 queued notifications. Past a limit the operation is refused (an `AnimationStateException` for the page limit), the element stays unanimated with a diagnostic, or notifications are dropped.
- **Not implemented.** `commitStyles()`, pseudo-element targets, `composite: accumulate` for types other than those above (they add), keyframe `offset` as an array, iteration composite, `animation-composition` in CSS, and scroll timelines.

Checked by `WebAnimationsTests`, with expectations taken from the sections cited above, by the replay floors of `wpt-motion`, and by the 0 B check of the script transform animation.

## Font faces (`InteractivePage`)

What a script runtime needs for `document.fonts` and `FontFaceSet` (CSS Font Loading 3 §2 to §4).

- `GetFontFaces()` lists the page's `@font-face` faces in the order of their rules as `PageFontFace`: `Family`, `Style`, `Weight`, `Stretch`, `UnicodeRange` (the descriptors as CSS text), `Display`, `Sources` and `Status` (`Unloaded`, `Loading`, `Loaded`, `Error`). `Index` is the position among the accepted rules.
- **Loading is synchronous.** A face loads through the host's resolver on the calling thread, the first time layout needs it, so a caller sees `Unloaded`, `Loaded` or `Error` and never `Loading`. A face with several `src` entries goes to `Error` only when none works (the diagnostics say why).
- `LoadFontFaces(family, text)` is `document.fonts.load()` / `FontFace.load()`: it loads the faces of the family whose `unicode-range` covers a character of the text (every face when the text is empty) and returns them with their new status. `CheckFontFaces(family, text)` is `document.fonts.check()`: true when none of those faces is still `Unloaded`; a family with no rule counts as loaded; nothing is loaded.
- **Notification.** `FontFacesChanged` is raised after the operation that caused a change, and `TryDequeueFontFaceChange` returns the changes: `Added` (a rule appeared, for example a sheet gained one or a media condition became true), `Removed`, and `StatusChanged` (a face loaded or failed). The page compares itself to the catalog at the end of `Advance`, `Flush`, a resize and every font face call; a face matched across a rebuild of the page by its descriptors and sources, not by identity, so a rebuild that changes nothing queues nothing.
- **When `ready` resolves.** `document.fonts.status` is always `loaded` and `document.fonts.ready` may be resolved at the first microtask checkpoint after the flush or frame that laid out the text: every face that layout needed has loaded or failed by then. Fire `loading`/`loadingdone` from the `StatusChanged` entries of one operation (and `loadingerror` for an `Error` one), then resolve the pending `ready` promise. A face added with no text using it stays `Unloaded` and does not hold `ready` back, as in a browser where unused faces are not fetched.
- Faces loaded lazily by a relayout during `Advance` (a font-family animation) are not covered by the page's resolver yet; loading through `LoadFontFaces` or an edit flush is.

Checked by `FontFaceStatusTests`.

Checked by `ScriptRuntimeApiTests`, with expectations taken from the sections cited above, and by the script-runtime fuzz target.
