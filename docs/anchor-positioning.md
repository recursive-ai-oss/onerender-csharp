# Anchor positioning

CSS Anchor Positioning 1, for absolutely positioned boxes whose containing block and own box are horizontal-tb. Other boxes take the ordinary path.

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

## Anchors under transforms

An anchor is its transformed border box: the bounding rectangle of the four corners after the anchor's own transform and those of its ancestors, measured in the positioned box's containing block (Anchor Positioning 1 §2.2, Transforms 1). Transforms shared by both boxes cancel, so the chain stops at the lowest common ancestor and the containing block's own chain up to it is inverted. 3D transforms compose in 3D and are flattened only when the corners are mapped.

## Order of placement

An anchor must be laid out before the box that uses it (§2.3). The queue of positioned boxes is in discovery order, which differs from tree order when a positioned box sits inside another, so an anchored box first places every queued box that comes earlier in tree order (to a depth of 32 and 4,096 queue entries).

## Overflow of aligned boxes

A box aligned by a position area, `anchor-center` or a single inset stays inside its inset-modified containing block when it fits. When it does not, it covers that block and may overflow it only within the overflow limit rect (Box Alignment 3 §4.4.1.2): the bounding rectangle of that block and the original containing block, opened to infinity in the directions a scroll container can reach (right and down in a left-to-right root, left and down in a right-to-left one). For a grid child the original containing block is the grid container's padding box. A fixed box with default alignment is limited by the root's scrollable overflow area instead. `unsafe` keeps the alignment as written.

The initial containing block takes the root's direction, so an over-wide root of a right-to-left document overflows to the left.

## Known gaps

- Insets written with `anchor()` are dropped by OneHtml's typed inset parser before the engine sees them, so only `position-area`, `anchor-size()`, `anchor-center`, margins and visibility work until OneHtml accepts them.
- Only horizontal-tb boxes in horizontal-tb containing blocks are anchored; vertical writing modes take the ordinary path.
- Anchors inside fragmented content (multi-column) are measured before the content is split into columns.
- Default scroll shift (§3.5), scrollable containing blocks, shadow-tree scoping of anchor names, animation of anchor-dependent lengths, and re-styling of a box's descendants that inherit a property a fallback option changed are not done.
- Under `transform-style: preserve-3d` the painter flattens each level, so a pair of cancelling 3D rotations still paints skewed (the anchor itself is measured correctly).
