# Media environment and system colors

What a host tells a page about the device and the user's preferences, when the page is created and while it runs, and how system colors and forced colors mode follow.

## Creation

`HtmlPageOptions.Media` is OneHtml's `MediaFeatures`. It carries every Media Queries 5 user-preference and interaction feature the cascade evaluates: `prefers-color-scheme`, `prefers-reduced-motion`, `prefers-reduced-transparency`, `prefers-reduced-data`, `prefers-contrast`, `forced-colors`, `hover`, `any-hover`, `pointer`, `any-pointer` and `color`. When it is set it replaces `PrefersDarkColorScheme` and `PrefersReducedMotion`; when null those two options and OneHtml's defaults (light, no preferences, a fine pointer that can hover) apply. The width, height, resolution and media type in it are ignored: the viewport options, `DevicePixelRatio` and `PrintMedia` own them.

`HtmlPageOptions.SystemColors` is a `SystemColorPalette`: the host's values for the CSS system colors (CSS Color 4 §6.2), laid over the engine's defaults. Null uses the defaults.

## Runtime

`InteractivePage.SetMedia(MediaFeatures, SystemColorPalette?, CancellationToken)` swaps the environment in place, the way `SetViewport` swaps the viewport. The object, listeners, focus, hover and active state, form state (values, selection, caret, composition), scroll positions, node identity and running animations stay.

- Equal features and an equal palette: nothing is restyled, nothing is raised, `Generation` does not move.
- A change that no style sheet condition, color scheme or color depends on (`prefers-reduced-data` when no rule asks) records the new features, evaluates watches and raises `MediaChanged`, and restyles nothing.
- Otherwise the cascade is rebuilt if a media condition gating a rule or sheet answers differently, every node is restyled and the boxes are patched (as for a resize), and the page is laid out again. A restyle that changes which elements exist builds a new `Page` object, as for a viewport change.
- The result of `SetMedia` followed by a paint equals a page created with the same environment (tested for three environments by comparing style, box and fragment dumps and display lists).

`InteractivePage.MatchMedia(query)` returns a `MediaQueryWatch` (CSSOM View §4.2, `matchMedia()`): `Matches`, and a `Changed` event raised once when the answer flips, after the page has restyled. Watches are re-evaluated after `SetMedia` and after a viewport or ratio change. A script runtime wraps a watch in its `MediaQueryList` and queues the DOM `change` event from the handler; the engine has no JavaScript `EventTarget` of its own for it. At most `MaxMediaQueryWatches` (4096) are open per page; `Close()` releases one. `MediaChanged(page, previous, current)` reports the features as a whole.

`MediaEnvironment` returns the features the page is evaluated against now (viewport included).

## System colors

`SystemColorPalette` is immutable: `With(name, argb)` (both schemes) or `With(name, lightArgb, darkArgb)` returns a new palette; colors are `0xAARRGGBB` in sRGB. Names are the CSS Color 4 §6.2 keywords, ASCII case-insensitive; an unknown name throws `ArgumentException`. A deprecated keyword (`Window`, `WindowText`, `Menu`, …) follows the current keyword it stands for unless it is set itself.

The palette is read wherever a keyword is computed: author and user agent styles, the initial `color` (`CanvasText`), and the page canvas. A host-set `Canvas` is always painted as the canvas, since the host's surface is then not the engine's white. Native controls take the colors that have a keyword:

| Keyword | Control color |
|---|---|
| `Field` | face of fields, checkboxes, radios, drop-downs |
| `ButtonBorder` | their border |
| `AccentColor` | `accent-color: auto` (checked fills, range and progress fills) |
| `AccentColorText` | the mark on an accent fill |
| `GrayText` | disabled fills and borders |
| `ButtonFace` | a meter's track |

Other control colors keep Chrome's measured values (`docs/forms.md`). Inline SVG keeps resolving system colors with the engine defaults.

`SystemColorPalette.ForcedLight` and `ForcedDark` are the forced colors mode palettes of CSS Color Adjust 1 §5.2.

## Forced colors mode

`MediaFeatures.ForcedColors` true turns it on (CSS Color Adjust 1 §3). The host chooses the palette (`SystemColors`) and the matching `ColorScheme`; the spec asks a user agent to derive the scheme from the palette's `Canvas`, which here is the host's job. For every element, unless the value is `currentcolor` or a system color keyword the winning declaration wrote (the cascade says how it was written, `ComputedStyle.GetSpecified`; `!important` makes no difference, and a hex or `rgb()` color that equals a palette color is still replaced). A color that arrived by `inherit`, `initial`, `unset` or inheritance is kept when it is one of the palette's, because it was forced where it came from:

- `color` computes to `CanvasText`; `background-color` to the system color opposite the text color (`Canvas`, or `ButtonFace`, `Field`, `Highlight` for `ButtonText`, `FieldText`, `HighlightText`) with the author's alpha, so transparent stays transparent;
- border, outline, text-decoration, text-emphasis, column-rule and (non-auto) caret colors compute to the text color;
- `box-shadow` and `text-shadow` compute to `none`; `background-image` to `none` for every layer that is not a `url()`; `color-scheme` to `light dark`; `accent-color` and `scrollbar-color` to `auto`;
- native controls draw with the computed system colors instead of Chrome's light and dark probe colors.

Checked against Chrome 149 (headless, `Emulation.setEmulatedMedia` with `forced-colors: active`; computed styles of a paragraph, gradient, translucent background, link, system-colored element and controls, under both schemes): the values above agree.

A link (`a` or `area` with an `href`) is `LinkText`, and `VisitedText` when the host's visited set says so (`InteractivePage.SetVisitedLinks`), whatever the author's `color` says, so a reset such as `a { color: inherit }` does not turn links into plain text (Chrome 149 with `forced-colors: active` emulated, `tools/interaction/probes/forced-links.py`: link `rgb(0, 0, 159)`, text `rgb(0, 0, 0)` under `ForcedLight`, as here); a system color the author wrote for the link's `color` stays (`a { color: CanvasText }` is `CanvasText`), and every other way of giving it a color, `inherit`, `initial`, `revert`, a hex value, `color-mix()`, is `LinkText`.

Known differences: `forced-color-adjust: none` and `preserve-parent-color` are honoured (the element and its descendants keep their author colors; `preserve-parent-color` keeps the parent's forced text color); `fill`, `stroke` (Chrome leaves them alone too), gap-rule color lists and `-webkit-tap-highlight-color` are not adjusted; no text backplate is drawn.

## Visited links

`InteractivePage.SetVisitedLinks(Func<Node, bool>?)` tells the page which `a` and `area` links the user has visited; the function resolves the `href` against the page's base URL. `HtmlPageOptions.VisitedLinks` gives the same function at construction, so the first layout already paints it; frames are not asked. Call `SetVisitedLinks` again when the history changes: the page restyles, keeps focus, hover, form state and scroll, and repaints; it does not run autofocus. A visited link, and what is inside it, paints with the color properties of its `:visited` rules only (`DocumentStyles.VisitedColorProperties`: `color`, the background, border, outline, column-rule, text-decoration and caret colors) with the alpha of the unvisited style. Everything a script or layout can see (`GetResolvedValue`, selector matching, geometry, hit testing) answers as if no link were visited, so a page cannot read the history back (HTML Standard 4.16.3, Selectors 4 §8.3). `fill`, `stroke` and `text-emphasis-color` from `:visited` rules are not applied. The second cascade is made once per restyle for a live page; a page with very many elements inside visited links pays for it.

## Pointing devices as a set

`pointer` and `hover` describe the primary device; `any-pointer` and `any-hover` describe every device the host has (Media Queries 4 §5.3 and §5.4), so a laptop with a mouse and a touchscreen matches `(any-pointer: fine)` and `(any-pointer: coarse)`. `InputDevices` is that set (`Pointers` as `PointerKinds` flags, `AnyHover`; `Mouse`, `Touch` and `MouseAndTouch` are ready-made). Give it with `HtmlPageOptions.InputDevices` or, at runtime, `InteractivePage.SetInputDevices`; the other features stay as `Media` has them. With no fine device the page draws the small resize handle.

`MediaFeatures` holds `any-pointer` as a set (`AnyPointers`, OneHtml 1.10), so a set with both kinds matches `(any-pointer: fine)` and `(any-pointer: coarse)` both, in the cascade and in `matchMedia`; `(any-pointer: none)` matches only a host with no pointing device.

## Environment variables: `env()`

The host gives `env()` its values (CSS Environment Variables 1): the safe-area insets of a notch or rounded corners (`safe-area-inset-top|right|bottom|left` and the `safe-area-max-inset-*` forms), the inset of an on-screen keyboard (`keyboard-inset-*`) and the title bar area of a window whose controls overlay the page (`titlebar-area-x|y|width|height`, undefined until the host sets them, as in Chrome). A value is CSS text, so a host may pass any length or function.

```csharp
EnvironmentValues insets = EnvironmentValues.Default
    .With("safe-area-inset-top", "24px").With("safe-area-inset-bottom", "13px");

var page = InteractivePage.Create(html, new HtmlPageOptions(fonts) { Environment = insets });   // first style, layout and paint
page.SetEnvironment(insets.With("keyboard-inset-bottom", "280px"));                              // later, in place
```

- `HtmlPageOptions.Environment` (also `HtmlRenderOptions.Environment` and `PagedOptions.Environment`) sets the values for the first style, layout and paint, and for the frames of the page.
- `InteractivePage.SetEnvironment` restyles only the elements whose style read an `env()` and what inherits from them (a custom property holding `env()` reaches its `var()` users), then lays out, repaints and updates hit testing and the accessibility facts. Focus, hover, form state, scroll positions and node identity carry over. It returns `InputOutcome.Relaid` when something may look different, and `None`, with no relayout, for equal values or a page that wrote no `env()`; the values are kept either way, and `InteractivePage.Environment` and `StyleContext.Environment` read them back.
- Frames: an interactive frame takes the new values in place; the same call reports `Relaid` when a frame's content may have changed even if the embedding page has no `env()`.
- Not read, as in Chrome: media queries and container queries (`@media (min-width: env(...))` never matches differently), and `@keyframes` values.

Checked against Chrome 155 (headless, `Emulation.setSafeAreaInsetsOverride` with 24, 11, 13 and 5 px, and none): the boxes of `testdata/env/safe-area.html`, which uses `env()` in padding, `position: fixed` and absolute offsets, `calc()`, `max()`, fallbacks, an unknown name and a custom property, agree to half a pixel (`tools/env/probe.mjs` records them; the tests compare). Keyboard and title bar values cannot be emulated in headless Chrome; they take the path of the safe-area ones and are tested with our own values.
