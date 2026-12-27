# Multi-column fragmentation

How the engine cuts a multi-column container's content (CSS Multi-column Layout 1 and 2, CSS Fragmentation 3). The container's content is laid out once as one tall strip at the column width and then cut into columns; these are the rules the cut follows where the specifications leave room or the strip needs a convention. A port can reproduce the results from this text.

## Spanners inside blocks

A `column-span: all` box is a spanner when every block between it and the container is an in-flow block container that starts no formatting context of its own: not a float, flex or grid item, table part, scroll container, multi-column container, absolutely positioned or fixed box, or a box with layout or paint containment, a transform or filter, a query container, a non-normal `align-content`, a `block-step-size`, or another writing mode. Anything else keeps the span inside it.

- **Width.** A spanner is laid out as wide as the container's content box and starts at its edge, whatever margins, borders and padding the blocks around it have.
- **Lifting.** Before the columns are planned, each such spanner becomes a child of the container, between two pieces of every block that held it: the part before it, which ends at the spanner's top margin edge, and a continuation that starts below its bottom margin edge and takes what followed the spanner. The pieces are fragments of one box (`NextOfBox` chain), the first keeps the block's top border and padding, the continuation its bottom border and padding (both keep them with `box-decoration-break: clone`). A part with no height, border or padding is dropped.
- **Given heights.** A block with a `height` shares it among its pieces; the spanner takes none of it. What follows the outermost block with a given height moves down by the spanner's room (its height and margins), and the container's strip grows by the same amount. An auto block is as tall as the content the strip counted around the spanner.
- **Overflow before a spanner.** Content that overflows a block of a set height before a spanner belongs to the row before it: the row reaches to the spanner's top margin edge, the spanner starts below the overflow, and what comes after moves down by as much as the overflow reaches past the flow.
- **Rows.** Rows before a spanner are balanced like the last one, but no taller than what is left of the container's height; columns that do not fit make overflow columns beside the row. The container overflows sideways by its widest row, not by all rows together.

## Leading margins

The first child's top margin is inside the first column. A margin longer than that column is cut where the column ends and truncated (CSS Break 3 §5.2): the first column stays empty and the content starts at the top of the second.

## Floats

A float taller than the column it starts in is cut across columns like a block (it is a filler the cut may use only when it does not fit a column whole); a float that fits is moved whole to the next column when it does not fit the one it starts in. Content that follows a pushed float is still laid out beside the float's strip position, so it does not flow on in the earlier column beside the float (known difference from Chrome; see the css-break `tall-float-pushed-to-next-fragmentainer` tests).

## Nested containers

A container inside another multi-column container whose column height is known, reached through plain in-flow blocks, is cut by the outer columns into rows of its own columns. The first row is as tall as the room left in the outer column where the container starts (estimated from the strip offsets, so earlier early breaks in the outer container are not seen), later rows as tall as the outer columns. A column that would only hold content that cannot be cut where it stands stays empty so that content starts the next, taller row; a container whose first row cannot be cut without breaking an avoid rule moves to the next outer column when the next full column can. With a definite height, rows past it become overflow columns beside the last row. Nested containers with spanners are not cut this way yet.

**Balanced outer columns.** Their height is known only when the outer container is planned, after the nested one was laid out, so the layout is repeated (at most three times, from scratch). The first pass leaves the nested container uncut; the second cuts it into rows of an even share of the outer content per column (no more than a set height); later passes use the height that balancing then chose. When content that cannot break does not fit the share, the height the first pass found is used instead. An outer container with spanners has no single column height and is not cut this way.

A nested container whose content overflows its own definite height is not balanced in its last row: its columns keep the row height and the rest goes into overflow columns.

## Overflow of fixed-height parents

An in-flow block that overflows a fixed-height parent continues in the columns that follow (CSS Break 3 §5.1; Multicol 1 §7.1). A `break-inside: avoid` box taller than a fragmentainer is cut anyway (Break 3 §3.3).

## Balancing with positioned content

A balanced container with an auto height makes its columns tall enough for the positioned boxes whose containing block is inside it (Break 3 §5.1, Multicol 1 §7.1): such a box that starts where the flow ends and reaches past it would otherwise open further columns. Positioned boxes are only placed after the columns are planned, so the first layout pass records where each one lies in the strip, and the layout is repeated (at most three times, from scratch) with those intervals as an extra condition of the balancing search. A candidate height fits only if every interval ends within the columns, after the content pushed by breaks moved the static positions that follow it, and a box that cannot break (a replaced box, a scroll container, a size-contained box) does not cross a column's end.

## Nested containers with positioned content

Absolutely positioned content of a nested container may need more rows of inner columns than its flow does. A nested container with no in-flow content has columns as tall as the room in the outer column, which add nothing to its height. Rows past the container's end continue in the outer columns that follow (CSS Break 3 §5.1).

## Grid containers

A grid breaks between its rows. When a break pushes down content inside an item, the row grows to hold it, unless the grid has a set height (Grid 2 §13). This is done only for grids whose rows can be told apart by where their items lie: not with an item spanning rows, a positioned child, `break-before` or `break-after: avoid` on an item, gap decorations, or content too tall for any column. Those keep the plain cut.

In a grid-lanes container whose lanes are columns, each lane breaks on its own, like a line of a wrapping column flex container. It keeps the plain cut when an item spans lanes or is itself a grid-lanes container, when a child is positioned, with gap decorations, or with `fill-reverse`.

In balanced columns the unfolding starts from the column height of the plan before it. Content it pushes down can make balancing choose taller columns. When the result then has more columns than the container asks for, a later layout pass (the same repeat as for nested containers) unfolds for the height balancing ended with, and the columns are not balanced lower than that. When an item holds content taller than the first balanced height, the container's set height is used.

## Flex items at a break

The items of a row line break independently (CSS Flexbox 1 §12). A monolithic item that cannot start where its line stands moves to the next fragmentainer alone while its neighbours stay; an item aligned to the line's end does not follow a line made taller only by such a move. When nothing in the line can start there, or an item asks to avoid breaks inside, the whole line moves. In a column container an item keeps its block-start margin when its margin box starts after the boundary.

## Pages

Printed pages use the same unfolding of flex and grid containers as columns, when every page has the same size. A container that clips its overflow, or lies in a box that does, is cut like any other content on pages. With pages of different sizes (named or first pages) the containers are cut like any other content.
