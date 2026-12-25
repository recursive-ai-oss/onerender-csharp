# Transitions and animations: matching choices and deviations

Normative notes for the behavior in `Animation/` where the specifications leave room or the engine differs. The tests and the WPT replay are named in `architecture.md`.

## Choices

- **Before-change style.** The style a transition starts from is the previous tree's style of the same element as the page last showed it, so a running transition or animation counts at its current value (Transitions 1 §3 says the same for transitions, and for animations in the "before-change style" definition).
- **Reversal.** A transition whose end value equals the start of a running one reverses with the shortening factor and reversing-adjusted start of Transitions 1 §3.2.
- **Discrete transitions.** `allow-discrete` transitions flip at the midpoint, except `display`: a transition with `none` at one end keeps the other value for the whole interval, and a transition of `display` from `block` to `none` keeps the element displayed until it ends. An element whose after-change `display` is `none` starts no other transition and runs no animation (Transitions 2 §3.1).
- **Inheritance.** A descendant inherits the value an ancestor shows now, however it was last styled (CSS Cascade 5, inheritance from the computed value), also with transitions or animations of its own for other properties, and `inherit` does the same for a property that does not inherit. As Chrome does it, an ancestor's animation is no change of style for a descendant's transitions, while its removal is one; while an ancestor *transitions* a property a descendant also has a transition for, the descendant runs its own.
- **Keyframes.** `unset` in a keyframe means `inherit` or `initial` by property. Declarations marked `!important` in a keyframe are ignored. A custom property in a keyframe animates (see Custom properties). The implicit 0% and 100% keyframes take the element's underlying value. Animation names compare case-sensitively; `"none"` as a string is an animation named none.
- **Computed text.** `animation-name` keeps names that read as keywords quoted; identifiers are escaped (CSSOM "serialize an identifier"). `steps(n, start)` and `steps(n, jump-start)` serialize as written. `animation-duration: auto` computes to `0s` (no scroll timelines). `transition-property` keeps the case of unknown names. Times and the iteration count accept `calc()` and the other math functions that need no layout context.
- **Ends of a length mix.** Interpolating a px length with a percentage gives `calc()`; at the end of the range the result is the end value itself, at the start it stays a sum such as `calc(0% + 40px)` (matches Chrome 156, and the WPT interpolation tests expect it).
- **`vertical-align`.** `baseline` takes part in interpolation as the zero offset.
- **Colors.** Two legacy sRGB colors (hex, names, `rgb()`/`hsl()` without `none`) interpolate premultiplied in sRGB. Any other pair (`color()`, `lab()`, `oklch()`, `none` components and so on) interpolates premultiplied in Oklab (CSS Color 4 §12) and the result keeps its Oklab components, so it reads as `oklab()`; its lightness is limited to 0..1 and out-of-gamut results are clipped per channel for painting. A `none` component takes the other color's value when the spaces share an analogous component (§12.2); both missing stays `none`. Colors in spaces other than sRGB and Oklab take a general conversion that allocates, so animating them is not a zero-allocation path. `currentcolor` in a shadow or filter resolves against the element's cascaded `color`.
- **Serialization of channels.** Color channels round half away from zero when serialized (`rgb(178.5)` is 179).
- **Events.** `animationiteration` is dispatched for the iteration boundary a frame lands in; an iteration boundary skipped by a late frame is not repeated. `transitionend` and `animationend` carry the elapsed time of the whole effect. A cancelled effect that never started a run (a transition cancelled before its first tick) fires nothing.
- **Order of effects.** Base style, then transitions, then animations in the order of `animation-name`; a later animation of the same property wins.

## Script control

The controller keeps every animation as the timing state of Web Animations 1 §4.4 (start time, hold time, playback rate, pending task) shared by CSS animations, CSS transitions and script animations, so the same procedures serve all three; `script-runtime.md` lists the public operations. Order of effects within a property: base style, transitions, CSS animations by `animation-name`, script animations by creation. An animation is sampled with its local time = current time, so a CSS animation paused by `animation-play-state` is an animation with a hold time and no start time.

## Scheduling frames

`IsAnimating` is true while anything changes over time, seen or not. `NextAnimationFrameTime` says when a frame is needed, in the clock of `Advance`:

| value | meaning | what the host does |
|---|---|---|
| no later than `AnimationTime` | something that can show is changing | draw every frame |
| a later time | nothing visible changes before it; an animation starts, repeats, ends or sends an event then | call `Advance` at that time |
| positive infinity | only a change of the page can make a frame necessary | wait for input, an edit, a scroll or a resize |

Ask again after every `Advance`, input, edit, scroll, resize and change to an animation from script. After frames were left out, call `Advance` with the current time first, before passing input, editing, asking for styles or geometry, or painting: an animation is then at the position the clock gives it, and starts and transitions are timed from now. Events that fell due are sent in order of their times; several repeats in one step send one `animationiteration`.

An animation or transition of an element is left out when its properties need no layout and one of these holds:

- the element has no box under `display: none`;
- it, or a box it stands in, has `opacity: 0` and it does not animate its own opacity;
- the element and everything in it is `visibility: hidden` and `visibility` is not animated;
- it only moves or sizes a background that has no image;
- everything its box and the boxes in it draw is outside the viewport or cut off by a clipping ancestor, an empty box drawing nothing;
- for `transform`, `translate`, `rotate` and `scale`: a disc about the transform origin that holds every position the values can give is outside. This needs translate, scale and rotate functions only, the same in every keyframe, easing that stays between 0 and 1, and `replace` composition.

Everything else counts as visible: in particular a property that needs layout on an element with a box, a custom property, shapes inside SVG, filters and the top layer. An `IntersectionObserver` sees an element that moves only while unseen at the frames that are drawn.

`VisualVersion` stays the same through an `Advance` that changed only animations nobody can see, by the same rules; the next repaint, whatever brings it, includes what they changed. `PatchAnimations` keeps such items up to date without adding damage.

`Advance` reports `Relaid` for every frame that needs a full repaint, whether or not anything was laid out. `LastAdvanceMovedBoxes` tells them apart: it is false when the frame changed only colors, shadows, filters, opacity and the like, so geometry queries and resize and intersection observers have nothing new to report. It is true after a layout, a scroll, or a change of a transform or clip path, and when in doubt.

## Custom properties

- **Transitions** (CSS Transitions 1 §2.1, Properties and Values API 1 §5.2). A custom property listed in `transition-property` (or covered by `all`, when registered) transitions when its computed value changes. A registered property interpolates when both values match the same component of its syntax (`<length>`, `<number>`, `<integer>`, `<percentage>`, `<length-percentage>`, `<angle>`, `<time>`, `<resolution>`, `<color>`, `<transform-function>`, `<transform-list>`, and lists of them with the same item count). Every other pair, and every unregistered property, changes discretely: the end value shows from 50% of the transition, and only with `transition-behavior: allow-discrete`. Unset reads as the empty string.
- **Animations.** The custom properties of an `@keyframes` rule animate by the same rules; the implicit 0% and 100% keyframes take the element's own value. An animation overrides a transition of the same property.
- **Reading.** The running value is what `getComputedStyle()` shows for the property and, for an inheriting registered property, for the descendants that inherit it. `ComputedStyleSerializer.Get` and `InteractivePage.GetResolvedValue` return it.
- **Not yet.** A standard property that uses `var(--x)` does not follow the animated value (width: var(--x) stays at its cascaded value). A keyframe value is matched against the syntax as written, so a relative unit (`2em`) in a registered `<length>` keyframe falls back to a discrete change.

## Known deviations

- Colors never interpolate in their own space other than Oklab (no `in <space>` for transitions and animations); polar hue methods apply to gradients only.
- `font-size` animation does not recompute `em` lengths of element descendants (text follows).
- Animated colors, shadows and filters repaint and are not patched in place; only transform and opacity are.
- `::marker`, `::first-line` and `::first-letter` do not animate; `::before` and `::after` do.
- `animation-timeline`, `animation-range` and `var()` inside `@keyframes` are not implemented. CSS `animation-composition` (and a keyframe's own value) combines each explicit keyframe value with the underlying value as Web Animations 1 §5.4.4 says, the same path script keyframes take through `composite`.
- A change that adds or removes elements from the styled tree (a `display: none` flip, generated content, list markers) builds the page again; transitions the same change started were already registered by then, and the second pass finds them running.
- A page parsed without `HtmlPageOptions.AnimationTime` and not wrapped in `InteractivePage` is static.

## Replay of the WPT helpers

`testdata/wpt-motion/` holds the css-transitions and css-animations testharness files that need no script: the `parsing/` files (replayed like the other parsing files, `WptStyleRunner`) and the files calling `test_interpolation`, `test_no_interpolation` and `test_not_animatable`. For the latter, `WptMotionRunner` rebuilds what the helper builds: a target and a reference element, the reference carrying the expected value as a plain declaration; the target gets a 100 s animation or transition with a -50 s delay and the helper's timing function, which yields the wanted progress at the midpoint. A transition starts from a style change (focusing the target). The comparison is the engine's own computed text on both sides. The Web Animations variant of the helper, composition tests and everything that needs promises, `getAnimations()`, event handlers or frames are excluded with a reason in `excluded.tsv`. `expected-failures.tsv` lists every replayed failure with its reason; `floors.tsv` holds each module's rate, which only rises.
