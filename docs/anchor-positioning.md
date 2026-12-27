# Anchor positioning

CSS Anchor Positioning 1, for absolutely positioned boxes. A box whose containing block lays its content out in a vertical flow frame is placed in that frame (see below); a box that sits inside an orthogonal flow root of its own, between itself and its containing block, takes the ordinary path.

## Style

The properties live in one immutable-style side record (`AnchorStyle`), held by the computed values and `null` when every anchor property has its initial value. A length-like property that contains `anchor()` or `anchor-size()` (insets, sizes, margins; `anchor()` only in insets) keeps its initial length and stores the expression in the record, because the value is unknown until layout has placed the anchor. Expressions may sit inside `calc()`, `min()`, `max()` and `clamp()`, with fallbacks, and are limited to 256 nodes and a nesting depth of 16.

## Layout

An absolutely positioned box with anchor data is resolved by a fallback loop (§6.5): the first option is the box's own style, then each `position-try-fallbacks` option (a `@position-try` rule, a position-area, or the flip tactics) is tried. Each trial is rolled back like a flex trial run. The first option whose margin box fits the inset-modified containing block wins; if none fits, the box keeps its own style. `position-try-order` sorts the options by the space they leave.

For one option:

1. The default anchor is `position-anchor`, an implicit anchor (pseudo-elements) or the `anchor-name` an `anchor()` names. The anchor must be acceptable (§2.3): earlier in tree order and not inside the box, laid out before it, and visible to the box's anchor scope.
2. A `position-area` replaces the containing block with the selected tracks of the 3 by 3 grid around the anchor and sets the default alignment toward the anchor (§3.1.3, §4).
3. Expressions are evaluated against that containing block and written into a local copy of the style; an `anchor()` that cannot resolve and has no fallback makes the inset `auto`.
4. The ordinary absolute-position algorithm runs on the copy; an auto-sized box that is aligned toward the anchor shrinks to fit.

`position-visibility` marks the placeholder fragment with `FragmentTraits.Hidden`; painting and hit testing skip it. `anchors-valid` hides a box without its anchor, `no-overflow` hides a box that overflows after fallbacks, and `anchors-visible` (the default) hides it when the anchor is invisible or clipped away.

Boxes without fallbacks allocate nothing in steady state. Options with fallbacks are built once per style and option and cached.

## Vertical flow frames

Fragments of a vertical containing block are in that block's own frame (docs/vertical-writing-modes.md), so the anchor rectangle, the position-area grid and the alignment all work in frame coordinates, and everything the author wrote in the page's terms is turned into the frame's:

- The physical keywords of `position-area` (`left`, `top`, `x-start`, `y-end`, ...) and the sides of `anchor()` pick the frame axis the page's horizontal or vertical axis becomes, and which end of it (vertical-rl: page left is the frame's far end of its vertical axis; sideways-lr: page top is the far end of the frame's horizontal axis).
- Logical keywords (`block-start`, `inline-end`, `start`, `self-end`, ...) take the writing mode and direction of the containing block, or of the box itself for the `self-` forms, and are mapped to the page first and then to the frame, so a box in an orthogonal mode gets its own start edges.
- `anchor-size(width)` is the anchor's extent along the page's horizontal axis (the frame's vertical one in a vertical frame); `block`, `inline` and the `self-` forms follow the same mapping.
- The expressions stay stored under the property as written. When a box is resolved they are moved to the frame's view of that property (page `left` becomes the frame's top or bottom side in a vertical frame), and the try tactics (`flip-x`, `flip-y`, `flip-block`, `flip-inline`) swap the matching sides. The keywords inside an expression are not rewritten for `flip-start` in a vertical frame.
- The overflow of a right-to-left or vertical frame opens at the ends a scroll container can reach: the block end, and the inline end of a left-to-right container (the inline start of a right-to-left one).

## Self-alignment and fallbacks

An absolutely positioned box with both insets given on an axis and an auto size is stretched by `normal` and `stretch`; any other `align-self` or `justify-self` makes the auto size fit-content (Position 3 §5.3), so there is room to align in. This holds with or without anchors.

A `@position-try` rule is applied to the box's own physical style and the frame view is made again, so a rule that names `left` or `margin-top` means the page's side in a vertical frame. A declared `unset` counts as a declaration (it removes the inset or size the base style set). The layout of an auto-height box reads the option's `min-height` and `max-height`, so a fallback with a smaller minimum lets the box shrink into the room it has.

## Where anchors are found

`position-anchor: match-parent` is the parent's default anchor element when `position-anchor` applies to the parent (an absolutely positioned box), it is an acceptable anchor for this box too, and a chain of `match-parent` boxes passes it down. A parent that is relatively positioned or static has none.

An inline box that blocks split into pieces is one anchor: its rectangle covers every piece and, for each block between two pieces, the full content width of the container (the anonymous block around it). Continuation pieces are not separate anchors. A positioned box whose containing block is an inline can anchor to anything inside that inline's element, including blocks the split moved beside its box.

## Anchors under transforms

An anchor is its transformed border box: the bounding rectangle of the four corners after the anchor's own transform and those of its ancestors, measured in the positioned box's containing block (Anchor Positioning 1 §2.2, Transforms 1). Transforms shared by both boxes cancel, so the chain stops at the lowest common ancestor and the containing block's own chain up to it is inverted. 3D transforms compose in 3D and are flattened only when the corners are mapped.

## Order of placement

An anchor must be laid out before the box that uses it (§2.3). The queue of positioned boxes is in discovery order, which differs from tree order when a positioned box sits inside another, so an anchored box first places every queued box that comes earlier in tree order (to a depth of 32 and 4,096 queue entries).

## Overflow of aligned boxes

A box aligned by a position area, `anchor-center` or a single inset stays inside its inset-modified containing block when it fits. When it does not, it covers that block and may overflow it only within the overflow limit rect (Box Alignment 3 §4.4.1.2): the bounding rectangle of that block and the original containing block, opened to infinity in the directions a scroll container can reach (right and down in a left-to-right root, left and down in a right-to-left one). For a grid child the original containing block is the grid container's padding box. A fixed box with default alignment is limited by the root's scrollable overflow area instead. `unsafe` keeps the alignment as written.

The initial containing block takes the root's direction, so an over-wide root of a right-to-left document overflows to the left.

## Tree-scoped names

Anchor names are tree-scoped (CSS Scoping 1 §3.1, Anchor Positioning 1 §2.1): a reference finds the names declared by elements in its own tree and in the trees that contain it, so a box inside a shadow tree can anchor to its host or to anything outside, and a box outside cannot see a name declared inside a shadow tree. The tree of a name is taken to be the tree of the element that carries it; a name set on a shadow element from an outer style sheet through `::part()` therefore stays invisible outside its shadow tree.

## Scrollable containing block

A box that has a default anchor and whose containing block is a scroll container (§2.4) is placed against the scrollable containing block instead of the padding box: the padding box grown to hold the in-flow content it overflows, plus the padding at the end of that content (Overflow 3 §2.2). Relative offsets are taken back out of the content's extent, so the area is the layout's own, not where a box was moved to afterwards; absolutely positioned boxes and what a nested clip or scroll container holds do not count. In a right-to-left container, or a reversed flex container, the area opens at the start edge.

## Default scroll shift

Layout measures a box's default anchor where scrolling and sticky positioning currently show it, so the position area, the fallback choice and `position-visibility` answer to the current scroll. The scroll offsets counted are those of scroll containers that move the anchor and not the box, the offsets of sticky boxes on the way, and for a fixed box the viewport's scroll (§3.5). The fragment records the anchor box, the axes the box is aligned to it in (a `position-area`, `anchor-center`, or an `anchor()` on that anchor in one of its insets there) and the displacement used.

Scrolling after layout translates the box in those axes by the change in displacement: painting patches it with `PatchScroll` and hit testing adds the same shift, without layout or allocation. An interactive page lays out the boxes whose displacement changed again at the next flush or layout query, so that what depends on the anchor's place is decided afresh.

## Descendants that inherit from an option

A descendant that sets a property to `inherit` takes the value of its parent (Cascade 5 §7.3), which under a fallback option is the option's value. While an option is tried, boxes below the anchored box that say `inherit` for a property the option's `@position-try` rule sets get styles carrying the option's value; the styles are put back when the trial ends.

## Animation

A length with `anchor()` or `anchor-size()` has no value before layout, so an animation between two such values (or one and a length or percentage) keeps both sides as one expression, (1 - p) of the first plus p of the second, which layout evaluates against the anchors. A side nested more than 32 deep by repeated interruptions changes discretely.

## Known gaps

- A positioned box whose anchor sits inside an orthogonal flow root between them is measured in the wrong frame; such boxes are not anchored.
- `flip-start` and the logical names inside `@position-try` rules (`inset-block-start`, ...) are written for horizontal-tb.
- Anchors inside multi-column content (§2): a box whose containing block is inside the container sees the anchor unfragmented, in the stacked layout the columns are cut from. A box whose containing block is the container itself or lies outside it sees the bounding rectangle of the anchor's fragments in the cut tree. The columns are only cut after the whole layout, so when such a reference is found the pass is repeated once with the anchors measured in the cut tree; a transformed anchor is transformed fragment by fragment about each fragment's own box. Nested containers are not handled: only the nearest container is considered. `anchor-name` on `::marker` is ignored.
- A transition starts when the written value changes; a change in what an unchanged `anchor()` resolves to (another anchor under the same name) starts none. The tree of a name comes from its element, not from the style sheet that declared it.
- Only the properties a `@position-try` rule sets are re-inherited; a position-area or flip option changes no such property.
