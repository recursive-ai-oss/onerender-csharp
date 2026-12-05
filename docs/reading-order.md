# Reading order

`reading-flow` and `reading-order` (CSS Display 4 section 5) set the order in which sequential focus navigation visits elements. They change neither layout nor painting. The engine applies them in `InteractivePage` Tab and Shift+Tab (`GetTabOrder`) through `ReadingFlowOrder`.

## Which elements are items

A reading flow container is a block, flex or grid (or grid-lanes) container with `reading-flow` other than `normal`. `flex-visual` and `flex-flow` apply to flex containers only, the `grid-*` keywords to grid containers only; `source-order` to any. Anything else behaves as `normal`.

The items are the element children of the container in the flat tree that have a box. A slot without a box, and a `display: contents` element, contribute their children. Elements with `display: none` are left out with their contents. Absolutely and fixed positioned children are not placed by the flow: they come after the in-flow items, ordered by `reading-order` then tree order.

## Order

1. `reading-order` ascending (ordinal groups; ties go to the keyword).
2. The keyword: `source-order` none; `flex-flow` and `grid-order` the `order` property; `flex-visual`, `grid-rows` and `grid-columns` the visual position (inline position in the reading direction, block position in block progression, from the container's `writing-mode` and `direction`). Flex lines are read line by line; grid rows and columns are the distinct start positions. A container split across columns or pages reads its fragments one after the other (positions are relative to the container fragment that holds the item).
3. Tree order.

A `display: contents` element that is not a slot is visited as a unit before its own children, placed at the key of its first item after sorting. Slots are flattened: slotted nodes sort among the container's own items.

**Grid lanes.** The lanes are the tracks of the grid axis. Reading along the lanes is lane by lane, down each stack. Reading across them starts a reading row at the first unread item of every lane; the row is the range those items cover and takes every item with at least two thirds of its stacking-axis length inside it. Within a row: lane by lane, then down. [Chrome-matching, from the focus-navigation tests.]

## Scope

A reading flow container is a focus scope: a positive `tabindex` does not lift one of its items out of the reading order; positive values only reorder what is inside one item (positive first, ascending, then the rest). Elements outside any container keep the order HTML gives. The elements inside a container are placed after the last tab stop that precedes the container in reading order.

## Known gaps

Items are not reordered by a popover's position after its invoker; scrollers are not keyboard-focusable; iframes are not followed; lanes with `fill-reverse` can differ from the reference browser (layout of the lanes decides); the accessibility order is not yet exposed.
