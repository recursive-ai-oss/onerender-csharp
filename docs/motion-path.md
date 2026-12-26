# Motion path

CSS Motion Path Module Level 1: `offset-path`, `offset-distance`, `offset-position`, `offset-anchor`, `offset-rotate` and the `offset` shorthand. This page records what the engine does where the specification leaves room, and the places where Chrome 156 shows a rule the text does not state. Each rule was checked against Chrome-rendered images of probe pages.

## Values

- `offset-path`: `none`, `ray(<angle> <size>? contain? [at <position>]?)`, `url(#id)`, `path()`, `rect()`, `xywh()`, `shape()`, `inset()`, `circle()`, `ellipse()`, `polygon()`, and a `<coord-box>` on its own or beside a shape. `margin-box` is not a valid coord-box and drops the declaration. A `ray()` without a size is `closest-side`. A malformed function is dropped, so the value is the inherited or initial one.
- `offset-position`: `normal`, `auto`, or a `<position>`. `offset-anchor`: `auto` or a `<position>`. `offset-rotate`: `auto`, `reverse`, an angle, or `auto`/`reverse` followed by an angle. `offset-distance`: a length or percentage.
- The `offset` shorthand is `[<offset-position>? [<offset-path> [<offset-distance> || <offset-rotate>]?]?]! [/ <offset-anchor>]?`. Longhands it does not name are reset to their initial values.
- Computed values serialize as the specification's canonical form: `auto 45deg`, `ray(45deg closest-side)`, `path("M 0 0 L 10 10")`. Angles keep their sign; the number part uses at most six decimals.
- Limits: a `shape()` holds at most 4,096 commands and path data at most 8,192 segments; a value over a limit is dropped. Hostile numbers (1e308) leave the element where it is rather than failing.

## The offset transform

The offset transform is the translation that puts the anchor point on the offset position, then the rotation about it (Motion Path 1 §2.7). It is applied in the order of CSS Transforms 2 §6: `translate`, `rotate`, `scale`, offset, `transform`, all about `transform-origin`. It does not change layout, and the element's scrollable overflow does not include it. It does move hit testing, painting and the damage region.

- **Anchor.** `auto` is the transform origin. A written position resolves against the transform reference box.
- **Rotation.** `auto` turns the element to the direction of the path at the offset position; 0° points right. `reverse` adds 180°. A written angle is added.
- **Distance.** On a closed path (ends with `Z`, or any closed basic shape) the distance wraps; on an open path it is clamped to the path. A percentage is of the path length. A zero-length path puts the element at its first point pointing right.
- **Ray.** The start is `at <position>` if written, else `offset-position` if it is a position, else the element's own origin (`auto`) or the centre of the containing block's box (`normal`). `sides` measures to where the ray leaves the coord-box; `contain` shortens the length by half the larger side of the element's border box, not below zero. A ray without `contain` is unbounded.

## Where coordinates start (Chrome-measured)

- `path()` and a `url()` that does not resolve: coordinates start at the element's own border-box top-left corner. `offset-position` is ignored.
- Every other shape, and a `url()` that resolves to an SVG shape: coordinates start at the top-left of the coord-box of the element that establishes the containing block (the border box when no coord-box is written). Basic shapes use the coord-box as their reference box. For an element whose containing block is the initial containing block the coord-box is the viewport.
- `circle()` and `ellipse()` are centred on `at <position>`, else `offset-position` if it is a position; `auto` is the element's top-left and `normal` the centre of the coord-box.
- A bare `<coord-box>` is the box's rounded outline (with its border radii), traversed from the left end of the top edge, clockwise.
- A `url()` that names an element that is not an SVG shape, or no element, behaves as `path("m 0 0")`.

## SVG shapes by `url(#id)`

An `id` on a `rect`, `circle`, `ellipse`, `line`, `polyline`, `polygon` or `path` of an inline `<svg>` in the same document can be named. Each shape becomes path data in its user units: a `rect` starts at its top-left corner and runs clockwise (with rounded corners when `rx`/`ry` are set, each clamped to half the side); `circle` and `ellipse` start at their right-most point and run clockwise; `line` and `polyline` are open, `polygon` is closed. A `transform` attribute on the shape is not applied.

## Motion on SVG elements

An SVG child with an offset path gets its offset transform as a `transform` matrix in user units. The element has no CSS box, so: a `path()` starts at the user-space origin; the containing block is the `<svg>` viewport; without a written `transform-origin` the origin is the user-space origin; with `transform-box: fill-box` or `stroke-box` the reference box is the bounds of the element's shape (for a container, the union of the shapes below it; curves are bounded by their control points). Any other `transform-box` uses the viewport. A CSS `transform` on the same element is not combined with the offset; the `transform` attribute is, after the offset.

## Animation

Each longhand interpolates by computed value (Motion Path 1 §2):

- `offset-distance`: as a length-percentage. Mixing pixels and percentages produces a `calc()`, which allocates per frame; a pure-percentage or pure-pixel animation does not.
- `offset-rotate`: angles interpolate when both values have `auto` (or both have none); otherwise the change is discrete.
- `offset-position` and `offset-anchor`: positions interpolate when both are positions with the same edge keywords (`auto` and `normal` are discrete).
- `offset-path`: functions of the same kind with matching arguments (same number and kind of commands, the same coord-box) interpolate by their coordinates. `path()` pairs interpolate when the commands match, and the result serializes in compact form (`M0 0L50 100`). Anything else is discrete.

Offset changes are compositor-level: a running animation patches the display list's transform without relayout, and steady-state frames allocate nothing for pure-unit values.

## Known gaps

- The offset transform does not contribute to scrollable overflow.
- A CSS `transform` property (as opposed to the attribute) on an SVG child that also has an offset path is not combined with it.
- The SVG renderer reads `transform-box` relative to the nearest viewBox only, so the engine writes the matrix about the origin itself and switches the renderer's own origin handling off for such an element (as it does for transforms without an offset path; see [architecture.md](architecture.md)).
- The individual `translate`, `rotate` and `scale` properties on an SVG child with an offset path are not combined with it.
