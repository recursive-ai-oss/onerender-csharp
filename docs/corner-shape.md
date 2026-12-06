# corner-shape and border-shape

CSS Borders 4 §3 (`corner-shape`) and §7 (`border-shape`). Both are drawn as paths, so every backend, the PDF writer included, gets vector shapes. **The display list has no new item kinds and its format version is unchanged**: a shaped box is `FillPath`, `PushClipPath` / `PopClip` and `DrawBorder` / `DrawBoxShadow` items that already existed.

## corner-shape

`corner-shape` and the four `corner-*-shape` longhands (physical corners) store one parameter `K` per corner: `round` 1, `bevel` 0, `scoop` -1, `notch` -infinity, `square` +infinity, `squircle` 2, `superellipse(<number>)`. The shorthand takes one to four values in the order top-left, top-right, bottom-right, bottom-left. The flow-relative longhands (`corner-start-start-shape`, `corner-start-end-shape`, `corner-end-start-shape`, `corner-end-end-shape`) and the two-corner shorthands `corner-block-start-shape`, `corner-block-end-shape`, `corner-inline-start-shape` and `corner-inline-end-shape` map onto the physical corners through the element's `writing-mode` and `direction` (CSS Writing Modes 4 §6.2); when a logical and a physical declaration name the same corner, the later one wins within one rule or style attribute, and the physical one wins across rules (the cascade does not order the two groups). The `corner` and `corner-<side>` sizing shorthands (`corner-top-left: notch 20px`) are not implemented.

A box whose corners are not all round, and whose `border-radius` is not zero, gets a contour built by `CornerContour` (§3.9.4.2): each corner is a superellipse arc between the radius's end points, sampled at 32 segments per corner and clipped to the target rectangle. Convex and concave corners use the constrained radii (Backgrounds 3 §5.5) and, where concave corners of opposite corners would meet, the common reduction of §3.9.5.

- The padding and content edges are the same contour inset by the border and padding widths. A positive inset moves a corner's end points along the corner's tangent until they meet the inset rectangle's edge (the mitre the specification applies only to outsets).
- Where the cut-outs of two concave corners overlap after an inset, the contour loops over itself. Loops wound the other way to the contour are removed so one boundary serves the border ring (filled even-odd between the border and padding contours), the background clip, the overflow clip and replaced content. The removal resolves the overlaps the reftests exercise (a scoop beside a notch); with three or more concave corners the traced figure is cut where it crosses itself and only the pieces that lie inside the contour of every corner taken alone are kept (`CornerContour.AppendResolved`), so mutually overlapping cut-outs give the exact region. That path allocates; it is reached only by a bordered or padded box with three or more scoops or notches.
- Border styles other than `solid` are drawn solid on a shaped box (diagnostic `Unsupported`). Each side's color fills its own wedge of the ring (the diagonals of the border-to-padding corners); a single color fills the ring in one piece.
- Outer shadows and outlines grow the contour (negative insets) and fill the ring. Shadows draw the grown contour inside a blur scope clipped to everything outside the box (inset: inside the padding contour); this is a `PushFilter` blur scope, so a PDF rasterizes a blurred shadow of a shaped box like any other filter island.
- Outsets follow the specification's offset contour. Chrome 156 draws a few cases differently (a true curve offset for elliptical corners and parallel chord offsets for bevels), so `corner-shape-box-shadow-spread-elliptical`, `corner-shape-outline-offset-bevel`, `corner-shape-outline-offset-elliptical` and `corner-shape-outline-auto-003` do not pass.
- Hit testing, `offset-path: border-box` (a coord-box path follows the contour, starting where the top edge begins and running clockwise), `overflow` clips, `object-fit` content clips, `background-clip`, and `backdrop-filter` use the contour.

## border-shape

`border-shape: <basic-shape>{1,2}` with an optional reference box per shape (`border-box`, `padding-box`, `content-box`, `margin-box` and `half-border-box`, the default, halfway between the border and padding edges). Shapes are `inset()`, `rect()`, `xywh()`, `circle()`, `ellipse()`, `polygon()` (up to 4096 points), `path()` and `shape()`.

- `border-radius` and `corner-shape` are ignored (§7.5.1).
- **One shape** is stroked along its path with the width and color of the first side, in the order block-start, inline-start, block-end, inline-end, whose border style is not `none` (block-start when all are; §7.6). The border edge is the shape moved outward by half that width and the padding edge the shape moved inward by half of it. A background is clipped to the shape itself (the middle of the stroke), so the stroke is not drawn over a second anti-aliased edge of the fill.
- **Two shapes** are the outer and inner edge: the border is the area between them, filled in the relevant side's color, and the background is clipped to the inner shape.
- Offsetting a shape joins corners with miters. A shape made only of straight lines allows miters up to 1000 times the offset; a shape with curves keeps SVG's default of 4. (Chrome 156 draws polygons with sharp tips this way; the reftests compare against SVG strokes with those limits.)
- A shape that is a rounded rectangle (`inset()`, `rect()` and `xywh()` with or without `round`, `circle()`, `ellipse()`) is drawn with the same rounded-rectangle items a box with `border-radius` uses: the stroke, shadow and outline are `DrawBorder` and `DrawBoxShadow` items, and the background is a `FillRoundedRect`. Other shapes use paths.
- A single path that crosses itself, or has a corner that turns by more than 100 degrees, is stroked from one quadrilateral per segment and a join wedge per vertex, filled non-zero, so the stroke is one shape. Other single paths fill the ring between the offset outer and inner contours even-odd.
- Outer shadows (`box-shadow`) are cast from the border edge, inset shadows from the padding edge. Outlines grow from the border edge; `outline-style: double` and the other styles apply when the shape is a rounded rectangle and are drawn solid otherwise.
- `overflow` clips to the padding edge (or to the contour moved to the `overflow-clip-margin` edge). Hit testing follows the shape: a point hits the box when it lies inside the outer contour (the outer shape, or the stroke's outer edge for a single shape; `Painter.BorderShapeContains`), and the inner contour clips the hits of descendants of a box with `overflow` other than `visible` (§7.5.3). A shape that reaches beyond the border box takes no hits outside it.

## Inline svg with overflow: visible

An outermost `svg` element with `overflow: visible` paints outside its viewport (CSS Overflow 3 §3). The raster backends draw an svg document into a bitmap of its viewport, so the painter wraps the markup in a larger outer svg that holds the original element as a nested, overflowing svg, and emits the `SvgImage` item over the larger area. The margin is the larger of the element's width and height, at least 32 and at most 256 CSS px on each side; content farther out is clipped, and an element so large that the wrapped bitmap would pass four million pixels is drawn without the wrapper.

## Allocation

Contours are built into the painter's reused `PathBuffer`s and thread-static scratch lists, so a restyle that repaints shaped boxes allocates nothing once those have grown (`CornerShapeTests.RepaintingShapedBoxesAllocatesNothing`).

## Checks

`tests/OneRender.Tests/CornerShapeTests.cs` (pixels with analytic colors, properties, hit test, allocation) and `tests/OneRender.Pdf.Tests/CornerShapePdfTests.cs` (vector path operators, no image). The WPT files `css/css-borders/corner-shape/` and `css/css-borders/border-shape/` are the conformance reference; the ones that cannot match exactly are those whose reference is inline SVG (its edge anti-aliasing differs from a path fill by a few levels), the script-driven tests and the canvas test.
