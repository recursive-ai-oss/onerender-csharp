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

- During a layout pass every box's style is read through a view whose physical sides, sizes, aspect ratio, overflow axes and border spacing are renamed for the frame its parent lays it out in. A box laying out its own content uses the view for its own frame. A document with no vertical box never builds views.
- Lines of `vertical-lr` text have their over side to the right even though blocks stack to the right (Writing Modes 4 section 7.5), so inline-level boxes inside them use the `vertical-rl` frame.
- A box whose own frame differs from its parent's frame is a flow root (an orthogonal or opposed flow, section 7.3). Its parent treats it like a replaced box. Its content is laid out by a nested run in its own frame, at a line length the containing block's block axis gives it (or the initial containing block's), then mapped to page coordinates.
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
- Upright glyphs, `text-combine-upright`, vertical form controls and fragmentation of vertical flows are not done yet.
