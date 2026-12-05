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

## Known gaps

- Insets written with `anchor()` are dropped by OneHtml's typed inset parser before the engine sees them, so only `position-area`, `anchor-size()`, `anchor-center`, margins and visibility work until OneHtml accepts them.
- Anchors under transforms use no transform (the untransformed border box); scroll shift of the anchor's scroll container, scrollable containing blocks, popover invokers as implicit anchors and animation of anchor-dependent lengths are not done.
