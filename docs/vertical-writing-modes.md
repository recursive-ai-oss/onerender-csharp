# Vertical writing modes

How the engine lays out and paints `writing-mode: vertical-rl`, `vertical-lr`, `sideways-rl` and `sideways-lr` (CSS Writing Modes 4). Where the specifications leave room, the choices are listed.

## Flow frames

Layout always works in a frame where lines run left to right and blocks stack top to bottom. A box in a vertical writing mode is laid out in such a frame and then turned into the page's axes.

| Mode | Frame | Physical mapping |
|---|---|---|
| `horizontal-tb` | the page itself | none |
| `vertical-rl`, `sideways-rl` | frame top = page right, frame right = page bottom | blocks stack from the right, lines run down |
| `vertical-lr` | frame top = page left, frame right = page bottom | blocks stack from the left, lines run down |
| `sideways-lr` | frame top = page left, frame right = page top | blocks stack from the left, lines run up |

- During a layout pass every box's style is read through a view whose physical sides, sizes, aspect ratio, overflow axes and border colours are renamed (border spacing is not: its first value stays the inline-axis spacing) for the frame its parent lays it out in. A box laying out its own content uses the view for its own frame. A document with no vertical box never builds views.
- Lines of `vertical-lr` text have their over side to the right even though blocks stack to the right (Writing Modes 4 section 7.5), so inline-level boxes inside them use the `vertical-rl` frame.
- A box whose own frame differs from its parent's frame is a flow root (an orthogonal or opposed flow, section 7.3). Its parent treats it like a replaced box. Its content is laid out by a nested run in its own frame, at a line length the containing block's block axis gives it when that is definite, then mapped to page coordinates. Otherwise the lines are bounded by the containing block's maximum height, the nearest ancestor scroll container's height and the initial containing block; an ancestor with a definite height that does not scroll does not count (section 7.3.1).
- Intrinsic sizes of a flow root are kept twice: the width it presents to its parent (the block size of its content) and the inline sizes its content sees from inside.
- A grid item that is a flow root takes the line length from the fixed rows it spans when they are plain lengths.
- Absolutely positioned boxes are laid out against their containing block's frame, or the initial containing block's, which takes the root element's writing mode (section 8.1); the root's mode and direction come from `body` when the root leaves them at their initial values.
- Replaced boxes in a vertical frame turn their natural size with it: the width of the box is the page's height.
- Scroll bars are recorded in the box's own frame and read in page terms (`ScrollbarBits.Physical`): `overflow-x: scroll` on a vertical box puts a bar on the page's bottom.

## Text

- Text in a vertical frame is painted rotated inside a transform scope.
- The baseline of a vertical box with `text-orientation` other than `sideways` is central (section 7.3.2): half way across the line.
- Default-ignorable format characters take no room and draw nothing.

## Choices

- A table's used width is never below its columns' minimum, also under `max-width`/`max-inline-size` (Tables 3 section 3.4).
- Tables in a vertical frame are laid out like horizontal ones in the frame: columns run along the inline axis, rows stack along the block axis. `direction: rtl` puts column 0 at the inline-end side (a table's rtl mirrors its columns and the left and right collapsed-border edges). `writing-mode` and `direction` do not apply to rows, row groups, columns and column groups, so they take the table's. With `text-orientation: upright` the used direction is ltr (Writing Modes 3 section 5.1).
- A table cell whose mode is orthogonal to the table aligns its content with `vertical-align` along the cell's own block axis (the table's inline axis): `top`, `middle` and `bottom` act only when the cell has a block size of its own, and baseline alignment behaves as `top`. Evidence: the css-writing-modes table-cell-valign and table-cell-align tests.
- Collapsed borders: the winners are resolved in the frame the table is laid out in and turned to the page's sides when the frame is mapped. A collapsing table that is a flow root keeps the half outer borders its content recorded.
- An inline-block among vertical text sits on the baseline of its last line box (the central baseline), like a horizontal one; replaced and flow-root boxes are centred on it.
- An inline box whose block flow direction differs from its parent's is an inline-block (Writing Modes 3 section 3.1); one that is a multicol container is left alone until columns work in vertical flows.
- The scrollable overflow of an orthogonal flow root is turned from the root's own axes, not the parent's, which is why such a root no longer makes its container scroll sideways.
- A background clipped to the border box stops at the inner edge of opaque solid borders (no bleed into the antialiased corner pixels of the borders).
- A range input in a vertical mode is 129 px high and as wide as its track; it is drawn as a horizontal slider in a frame laid along the page, the lowest value at the inline-start side (the top, or the bottom in `sideways-lr` and with the opposite direction). A progress or meter bar with `appearance: none` draws its plain track and value part.
- `text-underline-position: left | right` places the underline of vertical text (not sideways text, which is set on the alphabetic baseline and treats both as `auto`) on that side of the text, aligned to its edge; an overline then takes the other side. With neither keyword the underline is on the left, and on the right for Japanese, Korean and Mongolian text (Text Decoration 4 section 3.3; the css-text-decor tests ask for these).
- Raster glyph outlines: points lying exactly on the font's ascent or descent line are placed on the whole-pixel distance from the baseline that line boxes use, so a face whose glyphs fill the em box covers its line box without a fractional fringe.
- `text-combine-upright` sets the combined text in a one-em horizontal cell that is an inline-block of the vertical line; text of two, three or four characters wider than the cell is first shaped with `hwid`, `twid` or `qwid` (CSS Writing Modes 4 section 9.1.3); text still wider than the cell is squeezed horizontally so its first character lands on the cell's start edge (a `bidi-override` on the element keeps its direction inside the cell, and the squeeze then maps the overflowing start side into the cell). Next to combined text a break is not taken after an opening bracket or before a closing one (UAX 14 LB13/LB14).
- An over-wide horizontal root with `direction: rtl` overflows to the left: the initial containing block takes the root's direction (Writing Modes 4 section 8.1).
- Raster glyph fitting applies only to glyphs whose outline spans exactly from the ascent line to the descent line, on a baseline that falls on a pixel row.
- Not done yet: layout-aware fragmentation of vertical flows (table paint across column breaks in vertical rtl), logical properties under a used direction that differs from the computed one (`text-orientation: upright` forces ltr; the cascade maps logical sides by the computed direction).
