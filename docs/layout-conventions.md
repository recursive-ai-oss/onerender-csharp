# Layout conventions

Places where the specifications leave room, or where the engine follows what Chrome does and the specification text is looser. Each entry says what is done, the spec text it rests on, and the evidence. A port can reproduce flow layout from these notes and the specifications.

Evidence is Chrome 156 (headless, fonts as in `geometry-differential.md`) measured through the geometry differential or a one-page probe; `testdata/text-block/` holds the pages.

## User-agent defaults the shared sheet lacks

**Body margin.** `body { margin: 8px }`, applied as a user-origin rule so author rules and presentational hints override it. HTML §15.3.2 (The page): when no `marginwidth`/`leftmargin`/`marginheight`/`topmargin` attribute gives the body's margins "a default value of 8px is expected to be used". Pages that do not reset it shift every box by 8 px.

**List items keep the inherited `text-align`.** HTML §15.3.7 asks for `li { text-align: match-parent }`; the reference browser does not apply it. An item's computed value is its parent's (`start` stays `start`), so under `start` a left-to-right item in a right-to-left list, or a `unicode-bidi: plaintext` item with Latin text there, starts on the left. The supplement gives `li { text-align: inherit }`. One WPT test, `css-lists/list-marker-symbol-bidi`, fails in both engines for this reason.

**`sub` and `sup` keep the inherited line height.** The shared sheet gives them `line-height: normal` (HTML §15.3.4 sample sheet); the user-origin supplement overrides it with `line-height: inherit`. The reference browser sizes the line around raised and lowered text with the paragraph's own line height (a 20px paragraph with `t<sub>s</sub>t<sup>u</sup>` is 30.52 px tall, the `sup` content area starts 2 px below the line top). Evidence: reference pages `inline/vertical-align`, `inline/line-height-mixed-fonts`, `hit/nested-inline`.

## Inline boxes, static positions and hit testing

**Edges of a split inline box sit on the physical side its direction starts from.** The start edge (margin, border, padding) of a `direction: rtl` box is at its right, the end edge at its left, also where the box holds a left-to-right run (Latin text in an Arabic paragraph). The bidi order alone would put the start edge at the left of such a run, so box edges that land on the wrong side move to the other end of their box's contiguous pieces on the line. A first fragment ends with the start edge and its margin; a last fragment begins with the end edge and its margin. CSS2 §8.1 and §9.4.2 say the margins, borders and padding of a split box have no visual effect where it splits, and CSS Writing Modes 3 §2 ties the sides to the box's direction. Evidence: reference page `inline/inline-boxes-wrapping` and a probe with unequal sides (`margin: 0 20px 0 4px; padding: 2px 6px 2px 10px; border-right-width: 3px`): fragments `(23.77, 216.23)` and `(128.81, 100.05)` on a 260px line.

**Static position in a left-to-right run of a right-to-left block.** An absolutely positioned box in the middle of a line has its static position at the inline position the line has reached. In a `direction: rtl` block the box is right-aligned there when it sits in a right-to-left run, and left-aligned (its left edge at the point) when it sits in a left-to-right run of the line. CSS2 §10.3.7 only fixes the edge by the direction of the containing block; the run is what the reference browser follows. Evidence: reference page `positioning/absolute-in-inline-and-rtl` (left edge 172.83 after `rtl `).

**Containing block of a split inline.** CSS2 §10.1 item 4: for a positioned inline box split over lines, the top and left padding edges are those of its first fragment and the bottom and right ones those of its last (top and right of the first, bottom and left of the last for `direction: rtl`). When the last fragment ends left of where the first begins the block has no width and sits at the first fragment's left edge, so `right: 0` puts a 40px box at `first.left - 40`. Evidence: the same page, `(181.44, 1)`.

**Phantom lines hold a box of no size for each inline.** A block whose inline content is only inline boxes without inline-axis margins, borders or padding and white space that collapses away has no line boxes (CSS Inline 3 §2.2); its margins collapse through it (CSS2 §8.3.1). Each such inline still has a box, of no width and no height, at the start of the block's content box. Evidence: reference page `inline/white-space-collapsing-edges` (`<p><span>  </span></p>`: span `[0, 124, 0, 0]`, body height 118).

**Caret positions at the outer edges of a left-to-right run in a right-to-left line.** In a `direction: rtl` line that ends in Latin text, the point nearest the Latin run's left edge reads as the line's logical end and the point nearest its right edge as the logical start of that run (the end of the right-to-left text beside it); the boundaries between its letters read as usual. Where another left-to-right run touches that edge (an inline box splitting one run) the ordinary reading stays. Evidence: Chrome 156 `caretPositionFromPoint` along a 200 px rtl paragraph of Hebrew words and `abc`: offsets 13, 11, 12, 10 across the run from the left.

**`elementFromPoint` rounds the point.** The point is taken to whole CSS pixels, halves away from zero, before the viewport test: `x` in `[-0.5, width - 0.5)` and `y` likewise are inside; `1279.5` in a 1280px viewport and `-0.5` are outside and give no element. Evidence: reference pages `hit/outside-viewport` and `-mobile`.

**Hit-test stacking contexts are the painter's.** An element forms a stacking context for hit testing exactly when it does for painting: `isolation: isolate`, filters, `clip-path`, masks and blend modes included, not only opacity, transforms and positioned elements with a `z-index`. Evidence: reference page `hit/z-index-negative` (a negative `z-index` child of an `isolation: isolate` parent is painted over the parent's background).

**An item with no line of its own is one marker line tall.** A list item with an outside marker whose content makes no line box (nothing, empty inline elements, floats, empty blocks) is at least as tall as the marker's line (CSS Lists 3 section 3.1 puts the marker in the item's first line box). Evidence: Chrome 156 probes, `<li></li>` and `<li><div></div></li>` are 18 px at 16 px Liberation Serif; with `list-style: none` they are 0.

**An empty editing host keeps one line.** A block, inline-block, flex, grid or table-cell box of an element whose `contenteditable` is true or plaintext-only, holding no line and no in-flow child box (nothing, a comment, collapsible white space, only floated or positioned content), has the content height of one line of its own `line-height`, so that it can be clicked into; a larger specified height wins. A host with an empty block child, a `display: table` host and an inline host get nothing. The specifications do not say this. Evidence: Chrome 156 probes (16 px Liberation Serif): `<div contenteditable></div>` is 18 px, `<div contenteditable><div></div></div>` 0. One difference: Chrome gives nothing to an empty host nested inside another editable element, where we keep the line.

**A `wbr` makes a line.** A line holding only a `wbr` exists and is as tall as the strut; the element is a zero width space (HTML rendering). Evidence: `<div><wbr></div>` is 18 px.

**SVG elements that are not drawn still have a box.** `defs`, `symbol`, `clipPath`, `mask`, `marker`, `pattern`, gradients and filters report an empty box at the document origin; a graphics element that draws nothing (a `use` with a missing target, an empty `g` or `path`) reports an empty box at the origin of its `svg`. The specifications define no geometry for them.

## Fonts

**Generic `monospace` size.** A `font-family` list that is exactly the generic keyword `monospace` takes a size 13/16 of what the other lists take, wherever the size comes from a keyword (the default `medium` included). `monospace, monospace` and `"Courier New", monospace` are lists and keep the full size. CSS Fonts 4 §2.5 leaves the keyword table to the user agent.

- A size written as a length (`font-size: 20px`, `1.2em` of one) is never scaled, and keeps its value when the family changes. A size that is still relative to a keyword (percentages and `em` only, down from `medium` or another keyword) is converted when it crosses into or out of the bare list, both when inherited and before `em` or `%` resolves against it: `<code>` in an `h5` (`.83em`) is 10.79 px, and `font-size: 1em` on `<code>` under `80%` is 10.4 px.
- An inherited keyword size is recomputed in the child's own family, so a proportional `span` inside a monospace block returns to the full size.
- Keyword sizes inside a bare monospace list scale by the same 13/16 (the table is 9, 10, 13, 16, 18, 24, 32, 48 px at medium 16 px).
- Evidence: `<code>` and `<pre>` heights on `essay`; `<span style="font-family:monospace">` inside `font-size:20px` is 20 px (no scaling), inside a keyword size it is scaled.

**Minimum logical font size.** A font size that derives from a keyword (the initial `medium` included) only through keywords, percentages and plain `em` is reported as 6 px by its computed value when it is below that and above 0 (em, rem and percentage lengths resolved against it keep using the unraised size, as Chrome does: `:root{font-size:25%}` reports 6px and a `25rem` box is 100px): `font-size: 30%` and `0.3em` on a child of the default-size body compute to 6px. A size written in an absolute length (`px`, `pt`, `rem`, `vw`, a `calc()` or `min()` that holds a length term) ends that chain, so `20%` of `20px` is 4px and `0.3em` under `1rem` is 4.8px; `calc(1em / 3)`, `calc(0.3em + 0px)` and `min(30%, 20px)` are not raised; 0 stays 0. A raised size passes the flag on to its children. Evidence: Chrome 156 `getComputedStyle().fontSize` probes (the user agent's default minimum logical size).

**Relative sizes and weights do not compound.** `font-size` given as `em`, `%`, `larger` or `smaller`, and `font-weight: bolder`/`lighter`, are resolved once, against the parent, on the element that declares them. A descendant that only inherits takes the parent's computed value (CSS Values 4 §7.1, CSS Cascade 4 §7.3). Evidence: `field-notes` (`blockquote { font-size: 1.05em }` around a paragraph).

## Text

**`white-space` through ancestors.** The `white-space` shorthand on an ancestor sets `white-space-collapse` and `text-wrap-mode` on it; both inherit, so inline elements and anonymous boxes inside keep preserved newlines, tabs and no-wrap (CSS Text 4 §3, CSS Text 3 §4.1.1). Evidence: `preformatted`, `<pre><code>`.

**Preserved newlines.** A preserved segment break always ends a line, and one on a line of its own leaves an empty line as tall as the strut (the same as `<br>`). A trailing newline does not add a line (CSS Text 3 §4.1.3). Evidence: `preformatted` (`pre-line` with a blank line).
**Collapsed segment breaks.** CSS Text 4 leaves the choice between a space and nothing to the user agent. A break is removed when a neighbour is U+200B, when both neighbours are East Asian fullwidth, wide or halfwidth and neither is Hangul, and when either neighbour is such a character that is not a letter, mark or number (punctuation, symbols and spaces such as U+3002, U+FF5E, U+3000, U+FF61) and neither is Hangul; the other neighbour may be a Latin letter. A break between Latin letters, digits or currency signs and CJK letters stays a space. Evidence: the segment-break-transformation-punctuation and -currency reftests.

**`text-transform`.** `none`, `capitalize`, `uppercase`, `lowercase`, by simple one-to-one case mapping per UTF-16 unit with the invariant culture, plus `ß` to `SS` for `uppercase`; every output character keeps the source index of the character it came from. `capitalize` puts the first letter of a word in upper case; a word continues over letters, digits and an apostrophe between letters, and across inline-element boundaries. Not implemented: `full-width`, `full-size-kana`, special casing beyond `ß`, language-specific mappings. Evidence: `terms` (uppercase headings and a `text-transform: uppercase` paragraph change where lines wrap).

## Flow

**Empty block with `clear`.** CSS2 §9.5.2 says clearance "potentially" arises. For a block with no content and `height: auto` or `0` whose `clear` names a side that has floats in its formatting context, margins do not collapse through it, whether or not the floats reach it (CSS2 §8.3.1 requires "no clearance" for collapsing through; Chrome applies the rule whenever floats are present on that side). With the box placed at its hypothetical position or just below the floats (§9.5.2), the margins after it run from its top margin edge:

    next.y = box.y − margin-top + max(margin-top, margin-bottom, next.margin-top)

With `margin-top: 0` that is the familiar margin before plus the larger of the margin after and the next box's margin. As the last child of its parent the plain rule holds (the parent reaches the box's border edge).

Evidence: thirteen probe pages (float above, float reaching, margins 0/1/10/40, no float, no clear, adjacent float, new formatting context after it) all agree to the pixel; four are committed as `testdata/text-block/clear-*`. WPT `clear-clearance-calculation-003` and `margin-collapse-018`/`-027` hold under the same rule.

## Geometry grid

**A number line height scales the font size on the grid, in single precision.** For `line-height: <number>` the used font size is first rounded to the nearest 1/64 px. The number times 100 is taken as a single-precision percentage, multiplied with that size and divided by 100 in single precision, then cut: at 11.9 px, `1.5` gives 1143/64 px while `17.85px`, `150%` and `1.5em` give 1142/64 px, the nearest step; `1.4736842105` of 19 px gives 28 px, although the exact product is a hair under it (measured in the reference browser with single lines and 64 to 100-line blocks). A list of fifty entries in such a size is more than 1 px off without it.

**Line heights lie on a 1/64 px grid.** A used `line-height` that is not a whole number of 1/64 px is put on the grid before the line box is built. A number is cut down (1.6 × 16 px = 25.6 px gives 25.59375 px). A length or percentage, `em`, `ex` and `calc()` included, goes to the nearest step, halves up (`22.4px`, `1.6em` and `160%` of 14 px give 22.40625 px, while the number `1.6` gives 22.390625 px). Three lines of 25.59375 px are 76.78125 px; without the rule they are 76.8 px, and over a long page the 0.02 px per paragraph adds up to whole pixels. `LayoutUnits` is the one place the grid is written.

Evidence: `testdata/templates/report` (Carlito 16 px / 1.6 inside `p`: browser heights 76.78 for three lines, 25.59 per `li`), `testdata/templates/statement`; Chrome 156 heights of 10 and 64 line blocks with each kind of value.

**Top and bottom margins and padding are cut to 1/64 px.** They are cut toward zero before use: `margin-bottom: 0.666rem` (10.656 px) is 10.640625 px and `-0.3px` is -19/64 px. A list of 300 items with such a margin is 4.6 px off without it. The reference browser cuts the other sides, gaps, widths and heights too; the engine does not yet, because text advances are not on the grid and cutting a length set from the font (`12ex`, `2ch`) beside them moves boxes apart from text. Evidence: Chrome 156 heights of 100 boxes of each kind.

**100% is not cut.** A percentage width is cut to the grid, except when the result equals its containing width: text advances are not on the grid, and cutting `width: 100%` or `max-width: 100%` of a box that shrink-wrapped its text made the child up to 1/64 px narrower than the text, which wrapped it. Evidence: Chrome 156 makes `<div style="display:inline-block"><div style="max-width:100%">Go now</div></div>` one line tall.

**A broken image that lacks a dimension is an ordinary box.** HTML rendering §15.4.1 has an image that represents nothing behave as an empty inline element. Outside quirks mode, an `img` that names a source the host cannot supply and does not have both a width and a height is not replaced content. With no `alt` attribute it holds the 16 px icon (min-width and min-height 16 px); with `alt=""` it is empty. So a `display: block` one fills its container and takes a given height, an inline-block one takes whichever dimension is given, and an inline one takes neither; no aspect ratio is kept. With both dimensions it is a box of that size. Evidence: Chrome 156 boxes of `<img src=x.png>` with each dimension, minimum and maximum, as inline, inline-block and block.

**Letter-spacing follows every character.** CSS Text 4 section 8.2 adds no spacing at the start or end of a line, and gives the spacing between two characters in different boxes to their closest common ancestor. The reference browser does neither, and pages are laid out against it, so the engine does as it does: each typographic character is followed by its own element's `letter-spacing`, at the end of a line and of an inline box too. The spacing counts when a line is filled, in shrink-to-fit widths and in alignment (a right-aligned line ends one spacing short of the edge), and it lies on the right of the glyph in right-to-left text as well. Letters of cursive scripts take none. An emphasis mark stays centred on its character, not on the spacing. Evidence: Chrome 156 boxes of letter-spaced spans, shrink-wrapped, right-aligned, centred, justified and wrapped, left-to-right and Hebrew, and screenshots of where the glyphs land.

This knowingly fails seven tests of the specification's rule, which the reference browser fails too: `css-text/letter-spacing/letter-spacing-200`, `-203`, `-206`, `-end-of-line-001` (a line's last character gets no spacing), `-nesting-001`, `-nesting-002` (the common ancestor's spacing at a box boundary) and `css-text-decor/text-decoration-skip-spaces-005` (a trailing space's spacing is not underlined).

## Line breaking where the browser differs from UAX #14

OneFont follows UAX #14. The browser breaks at a few more places and at a few fewer; the engine adjusts the opportunities after OneFont returns them (`InlineWorker.AdjustOpportunities`). Each row was measured as the width of `width: min-content` text in Chrome 156 (`testdata/chrome-probes/breaks`, `slash`).

| Text | Browser | UAX #14 | Engine |
|---|---|---|---|
| `INV-2026-0418`, `1-2`, `Q1-2026`, `Net-30` (hyphen after a letter or digit, digits next) | breaks after each hyphen | no break (LB25 HY × NU) | breaks after the hyphen when the character before it is a letter or digit |
| `-5` (a hyphen before a digit at the start of a word or after `%`, `$`, `£`) | no break | no break | no break |

**Between two printable ASCII characters** (U+0021 to U+007E, apart from a hyphen before a digit, above) the browser does not follow UAX #14. It breaks only here, and the engine does the same (not under `word-break: break-all`):

- after `-`, before a letter or one of `" # % & ' ( * + - < = > @ [ \ ^ _ ` { | ~` (so `-ab` breaks after the hyphen);
- after `?`, before a letter, digit or one of `# $ % & ( * + - < = > @ [ \ ^ _ ` { | ~`;
- before `( < [ {`, after one of `! " # % & ) * + , . : ; = > \ ] | } ~` (and `-`, `?`).

So `c++`, `a}b`, `a/b`, `and/or`, `a|b` and `http://x.test/a/b` stay whole: a URL wraps after a `?` or a hyphen and nowhere else, and a long path overflows its box instead of breaking (CSS Text 3 §5.5 `overflow-wrap` still applies). Evidence: the `width: min-content` width and height in Chrome 156 of every pair of a letter, a digit and the ASCII punctuation characters.

**`line-break: auto`** breaks before small kana and the prolonged sound mark (U+30FC, U+FF70) as `normal` does, and before U+301C and U+30A0 in Chinese text only. CSS Text 3 §5.3 leaves `auto` to the user agent.

**`line-break` and the writing system.** Under `normal` and `loose` the breaks before U+301C and U+30A0, and under `loose` those before the centered punctuation marks and wide postfixes and after wide prefixes, are taken only in Chinese and Japanese text (CSS Text 3 §5.3): the script subtag of the language tag decides where there is one, else the primary language (`zh`, `ja`, `yue`). Evidence: the same probe with each character after a hiragana letter, under `lang` empty, `ja`, `zh` and `en`.

**A line that does not fit beside a float** moves below it (CSS 2 §9.5) only where the block container wraps (`text-wrap-mode: wrap`); in a `nowrap` or `pre` container it stays beside the float and overflows, whatever its inline boxes say. Evidence: Chrome 156 with a word, two words and an inline-block too wide for the room beside a float, under each `white-space` value.

## Tables and cells

**Alignment that places blocks.** `<center>`, `text-align: -webkit-center | -webkit-left | -webkit-right` and `align` on `div`, row groups, rows and cells also place a block-level child, tables included, that has no auto margin: it takes the space its margin box leaves in the containing block. A plain `text-align: center` moves no block, and a descendant that sets a plain value stops the placing. A table does not take such an alignment (it computes `start`), so text in its cells is not aligned by it; in quirks mode a table starts over with every alignment. Email templates and old table layouts rely on this: a `td align=center` wrapping a left-aligned content table. Evidence: Chrome 156 (`<center><table width="85%">` is centred, the same table under `div style="text-align:center"` is not), and `testdata/templates/email`.

**Baseline of a table among text.** An inline-table sits on the bottom edge of its first row's cell content boxes (below the cell padding and border) when no cell of that row is aligned to the baseline, which is the case for `td` and `th` because the user agent sheet makes rows `vertical-align: middle` and cells inherit it. When a cell of the row is on the baseline (`vertical-align: baseline`, as `display: table-cell` elements are by default), the table sits on the first line's baseline of that row. An inline-block takes the baseline of its last line box and a block-level table has no line box, so an inline-block that holds only a table sits on its bottom margin edge. Evidence: Chrome 156 probes of an inline-table beside a zero-height inline-block marker, with one- and two-line cells, padding, spacing, a caption and middle- and baseline-aligned cells.

**Collapsed row groups and column group borders.** A row group with `visibility: collapse` is one empty row of no height that keeps its place in the sequence of rows and so one border-spacing slot, however many rows it holds; a single collapsed row has no height and drops the spacing before it. A collapsed group's box keeps the width of the rows and has no height. In the collapsing border model the side borders of a column group lie on the outer edges of its columns only; the edges between the columns take part with their own borders. Evidence: Chrome 156 probes with a collapsed thead holding one and two rows, a collapsed middle tbody, and a colgroup with a 4 px border over two columns.

## Box sizing

**An over-wide box has no negative auto margin.** When a box with `margin-left: auto` (or right) is wider than its container, the auto margin is 0, not negative (CSS2 §10.3.3: if the width plus margins exceed the container, auto margins count as zero). A right-aligned table 320 px wide in a 278 px container starts at the container's left edge. Evidence: `templates/invoice` at 390 px.

**Aspect ratio on flex containers.** A flex container with `aspect-ratio`, a definite width and an auto height takes its height from the ratio; its content height is the automatic minimum unless the box scrolls or has an explicit `min-height` (`min-height: 0` included), which turns that minimum off (CSS Sizing 4 §5). Block containers follow the same rule. Evidence: `chrome-probes/aspect` (an `avatar` of a 36 px wide flex box with a one-line label: 36 px tall, not 20 px).

**Baseline of an inline flex or grid container.** It sits on the baseline of its first item (Flexbox §8.5, Grid §11.6) whatever its `overflow`, and an item without a baseline contributes the bottom edge of its border box. The line box around such a container is then no taller than the container when the first item's baseline lies above the strut's descender. This also holds when the container is only measured, as the content of a flex item. Evidence: `chrome-probes/ifx`, `ifx2`, `menu` (a menu `ul` of `display: inline-flex` in a navbar: 49 px, not 56 px; a stepper `display: inline-grid; overflow: auto` followed by a block: no 7 px descender).

## Columns

**Balanced columns start from an equal share.** The balanced column height is the larger of the smallest height at which the content fits and an equal share of everything in the multicol container, trailing margin included; nothing trails the columns after that. Two columns of 9 items of 25.59 px with 4 px margins are 266.34 px high (the share, margin included); 18 items split 9/9 over 390 px columns where the second column is the taller one end at the last item's border edge, 4 px less than a content-plus-margin measure. Evidence: `templates/report`, the contents list at 1280 px and 390 px.

## Custom properties

**`@property` registrations.** The cascade library applies `@property` rules (CSS Properties and Values API 1 §2): an unset registered property has its `initial-value`, one with `inherits: false` does not inherit, and a value that does not match the syntax is invalid at computed-value time. A style sheet that adds, changes or removes a rule restyles the page in place. Animation reads the same rules for the syntax and inheritance it interpolates by. Evidence: `tailwind/flowbite-components` (Tailwind 4 declares `--tw-border-style: solid` this way, so without it every `border` utility draws no border).

## HTML presentation

**`details` and `::details-content`.** A `details` element's first `summary` is its own child; every other child, text included, goes into an anonymous block box that is the `::details-content` pseudo-element (HTML §15.5.5: the second slot of the internal shadow tree). The box is `display: block` and has `content-visibility: hidden` while the details has no `open` attribute. Both are user-agent values: an author rule for `::details-content` (including `::slotted(*)::details-content` and `::part()::details-content`) overrides them, so `display: contents` removes the box and `content-visibility: visible` shows a closed details' content. What the box holds inherits from it, not from the `details`. The first summary comes first wherever it is written. A `details` that is itself a shadow host has the author's shadow tree and no such box. The previous rule `details:not([open]) > :not(summary:first-of-type) { display: none !important }` is gone; hidden content now has styled nodes but no boxes. Evidence: `tailwind/daisy-showcase` (a menu's dropdown `ul`) and WPT `css-display/display-contents-details`, `css-shadow/slotted-details-content`.

**Image `align`, `hspace`, `vspace` and `border`.** HTML §15.4.3 hints apply to an image over the user agent sheet: `hspace` replaces the 3 px side margin the sheet gives an `align=left` or `align=right` image, and `align=bottom` leaves the image on the baseline (the sheet's `vertical-align: bottom` is undone), as Chrome 156 does; `align=middle` puts the middle of the image on the baseline, `absmiddle` and `abscenter` use `vertical-align: middle`.

**`content-visibility: hidden`.** The element's contents are skipped (CSS Containment 2 §3.2): boxes are made for the element and not for what is inside it, nothing inside is painted, hit or focusable, and its size is what an empty box of the same style has. The styled nodes of the contents stay, so a change of the property restores them. `content-visibility: auto` is treated as `visible`. `contain-intrinsic-size` is not applied to a skipped element.

## Replaced elements

**A ratio with nothing to share.** A replaced box with an aspect ratio, no natural size, no specified width or height and an indefinite available width (an image that has not loaded, in a shrink-to-fit or flex-item measurement) has a 0 by 0 starting size. CSS2 §10.4 then scales with the ratio, not with the starting size's own 0/0: `min-height: 120px` on a 7/3 box gives a width of 280px. The result is always finite; a box whose size would come out non-finite contributes 0 to the intrinsic sizes of its container. Before this, one such image turned the main size of every flex container around it into NaN and placed later grid items at a non-finite offset.

## Form controls

Sizes, colors and the paint of each control are in `forms.md`. The layout rules that reach beyond controls:

**Flex min-content contribution.** A flex item's min-content contribution is its own min-content size even when `flex: none` (an inflexible, auto-basis item): the spec's clamp to the flex base size is not applied. Chrome 160 px against 196 px in `testdata/forms-probes/avatar/b`.

**Fieldset content box and legend.** A grid or flex fieldset lays out only the content after its rendered legend, in an anonymous box inside its padding, with no gap between the legend and the first row. Evidence: `tailwind/daisy-app`, `forms-probes`.

**Relative positioning of atomic inlines.** An inline-block, inline-flex or replaced box with `position: relative` is drawn shifted by its insets without moving the line (CSS2 §9.4.3). Evidence: WPT `css-transforms/transform-input-*` references.

**Percentage heights of atomic inlines** resolve against the height of the block container the line is in, and stay `auto` when it is indefinite (CSS2 §10.5). Evidence: WPT `css-ui/widget-percentage-height-001`, `css-flexbox/flexitem-stretch-range`.

**Table cell alignment.** A cell's `height` is a minimum: `vertical-align: bottom | middle` aligns what the children fill plus the bottom padding and border, not the specified height (CSS2 §17.5.3). Evidence: WPT `CSS2/linebox/vertical-align-applies-to-007`.

## Scrollbars

Interactive pages get classic scrollbars by default (`HtmlPageOptions.Scrollbars` is `ScrollbarMode.Classic`); `ScrollbarMode.Hidden` turns them off. Hidden is the default of the low-level `LayoutInput`, of one-shot picture renders (`HtmlRenderOptions`, `HtmlRender.ToImage`, the Razor image path and the WPT seam: nobody scrolls them, so they show the page alone), of paged and printed output and of the geometry differential. The numbers below are Chrome 156's output on Linux with scrollbars shown, light scheme (dark in brackets), measured with probe pages.

**Space.** A bar takes room from the content box, not the border box: a box with a specified size keeps it. A vertical bar sits at the inline-end edge (the left for `direction: rtl`), a horizontal bar at the bottom. A 200 x 100 `overflow: auto` box with 300 px of content has a 185 px wide content box; with both bars, 185 x 85; `scrollbar-width: thin` gives 190 (10 px bars); `none` gives 200 and no bar. `overflow: scroll` always has its bars (no thumb when there is nothing to scroll), `overflow-x: scroll; overflow-y: hidden` only the horizontal one. `scrollbar-gutter: stable` keeps the vertical gutter without painting a bar, and `stable both-edges` mirrors it at the start edge. The root's bar narrows the initial containing block (a 900 px window with tall content lays out 885 px wide), so `position: fixed` boxes sit against the narrowed viewport. Text areas keep the 15 px their column count already reserves.

**Computed size and viewport units.** The computed `width` and `height` of a `content-box` scroll container leave the bar out. `vw`, `vh` and the units derived from them are reduced by the bars the root has whatever its content (`overflow: scroll`, or a `scrollbar-gutter: stable`), as CSS Values 4 §6.1.2 says; a root with `::-webkit-scrollbar` bars takes nothing off, and a `::-webkit-scrollbar` on `body` alone leaves the standard width coming off, both as in Chrome.

**Client box.** `clientWidth` and `clientHeight` are the padding box less the bars and the gutters a box keeps: a 150 x 100 `overflow: auto` box with 400 x 500 content gives 135 x 85, `thin` 140 x 90, `none` 150 x 100, `overflow: scroll` with nothing to scroll 135 x 85, `scrollbar-gutter: stable` 135 x 100 (`both-edges` 120 x 100), and a 4 px border with 3 px padding 127 x 92. `scrollWidth` and `scrollHeight` are at least that, the border box is unchanged, and the furthest scroll position is the scrollable size less the client size (265, 415 for the first box). Measured in Chrome 156 with `tools/scrollbars/client-sizes.html`.

**Which bars.** Layout decides at the close of each scroll container and runs again from scratch (at most four passes) when any box's bars changed. Only a real layout decides a box's bars; the trial layout of a flex item, which is undone, never does. Content that stays inside the padding box needs no bar even when it reaches into the padding. When the content fits the scrollport the box has without its automatic bars, no automatic bar stays, so an incremental layout gives what a fresh one gives; content that fits only without the room a bar takes is the one case where a bar the box already has can stay (a fresh layout of the same page would not have it). Positioned children size against the scrollport. Shrink-to-fit and flex or grid contributions include the gutters: `overflow: scroll` and `stable` always, an automatic bar from the pass before.

**Look.** A bar is 15 px thick (10 thin) with a button at each end (a stepped arrow: 5 rows 1, 3, 5, 7, 9 px wide; thin 3 rows 2, 4, 6), a track #fcfcfc [#2c2c2c], a thumb and arrows #8b8b8b [#9f9f9f], and a corner of track colour; no border line. The thumb is 8 px wide (thin 6), centred, with round caps. The thumb track runs from thickness + 3 px (thin: + 2) to length - thickness - 3 px (2). The thumb length is round(track length x client / content), at least 17 px (thin 11) and at most the track; its start is the track start + floor(fraction x (track length - thumb length)). `scrollbar-color: <thumb> <track>` sets thumb and arrows to the first colour and the track and corner to the second. The thumb is inside a transform, so scrolling patches it with no relayout and no allocation. Nothing is drawn for a box that is not `visibility: visible`, in paged output or in a PDF.

**Interaction.** A primary press on a button scrolls a line, on the track a page (`PageScrollFraction` of the client size, once per press, towards the pointer), on the thumb drags in proportion to the thumb's travel. Hit testing over a bar answers the scroll container.

**Differential.** The geometry differential keeps Chrome's `--hide-scrollbars` and lays the engine out Hidden; `GEOMDIFF_SCROLLBARS=classic` runs Chrome with its bars and the engine Classic. In-tolerance rates at 1280x800 and 390x844, Hidden against Classic: `text-block` 100% / 100% against 100% / 95.918%, `templates` 99.836% both against 99.836% both, `chrome-probes` 100% both against 100% both, `tailwind` 99.593% / 99.581% against 99.593% / 99.302%. The one `text-block` miss under Classic is a list item on `release-notes` at 390 px: the page width matches Chrome's (375 px under a bar), but the engine's text is about 0.01 px narrower per run, and at the narrower content width that crosses a wrap boundary, so one line stays on one line and everything below it shifts by a line. It is the text-advance difference that already exists, not a scrollbar rule.

**`::-webkit-scrollbar`.** Not specified anywhere; the rules below are Chrome's output on small pages (Chrome 149).

- A box has custom bars when a rule styles `::-webkit-scrollbar` itself and its `scrollbar-width` and `scrollbar-color` are both `auto`. A rule for the thumb, the track or `:vertical` alone turns nothing on.
- `width` sizes the bar at the side and `height` the bar at the bottom, 15 px for `auto`; fractions are dropped, percentages give no bar, `min-*` and `max-*` apply, `display: none` removes a bar. Borders, padding and margins on the bar change nothing.
- The viewport takes the body's custom bars when the body has any, else the root's.
- A custom bar has no buttons. The bar, then the track, are painted with their background colours (transparent by default); the corner is its own background, white by default.
- The thumb spans the bar. Its length is the share of the content in view, at least 17 px (or its `min-height`/`min-width`), or its own `height`/`width`; there is none when nothing scrolls. Its background colour, uniform solid border, `background-clip` (with a border) and radius are painted.
- Not followed: background images and shadows on the parts, `:hover` and `:active` looks, buttons, track pieces and `::-webkit-resizer`.

**Not done.** `scrollbar-gutter` on the viewport, overlay scrollbars, the hover and active looks of the thumb, scroll chaining on bar presses, a bar's rounded-corner clip, and content under a bar that is not painted (a `visibility: hidden` box shows its content under the gutter).

## Effects

**`will-change`.** Naming `opacity`, `filter`, `backdrop-filter`, `transform`, `perspective`, `mix-blend-mode`, `clip-path`, `mask` (or their longhands) has the effects the property itself would have on stacking and containing blocks (Will Change 1 §3): a stacking context, a backdrop root, and for `transform`, `filter` and `perspective` the containing block of absolute and fixed descendants. Nothing else is promoted.

**Filters and containing blocks.** A computed `filter` or `backdrop-filter` other than `none` makes the element the containing block of absolute and fixed descendants (Filter Effects 1 §4), except on the root element.

**Isolation.** A stacking context is an isolated group for the blending of its descendants (Compositing 1 §3.1): a descendant's `mix-blend-mode` sees only what is painted inside that stacking context. The root element's `opacity`, `mix-blend-mode` and `filter` also apply to the canvas background.

**Filter bounding box.** For `filter: url(#id)` with `filterUnits="objectBoundingBox"` (the default), the box the region's fractions and percentages refer to is the element's border box united with the border boxes of its descendants, each mapped through the transforms between it and the element (a filter sees the group it filters; Chrome 156 probes: a filtered parent with a transformed child, and a 0-height parent with positioned children). Descendants of a box that clips are left out. Region lengths accept `px`, `em`/`rem` (the filter element's `font-size`, default 16 px) and `calc()` sums of such terms; in bounding-box units a length is a fraction of the box.

**`data:` images.** A `data:` URL for an image is decoded by the image store itself (RFC 2397, base64 or percent-encoded, at most 64 MiB); the host's resource lookup is asked first, so a host can still override it. `HtmlRender.ToImage` and `HtmlPdf` create the store even without a host lookup.

**Hidden inline svg.** `visibility: hidden` on an inline `<svg>` paints no box decoration but the svg is still handed to the svg renderer, because a descendant can be visible again and a filter on a hidden element still produces its output (SVG 2 §13.4).

**Zero-size svg.** `width="0"` or `height="0"` on an `<svg>` is a size of 0, not the 300 × 150 default (SVG 2 §8.2).

## Gap decorations

Gap decorations (CSS Gaps 1) are resolved by layout and recorded on the container's fragment; the painter draws them. They take no space.

- **Gaps and segments.** A grid gap lies between two adjacent live tracks (collapsed `auto-fit` tracks merge into one gap). Every crossing gap is a junction, so a gap segment is the stretch of a gap beside one crossing track. A segment is *discontiguous* where an item's grid area spans the gap. A flex container has one gap per pair of adjacent items in a line, as tall as the line, and one gap per pair of lines, as wide as the main size; the lines' column gaps are numbered in flow order across all lines. A multi-column container's column gaps run through every row of columns of a run (a spanner ends the run); its row gaps lie between the rows that `column-wrap` makes.
- **Break.** `none` joins every segment of a gap. `normal` joins segments in a grid unless a segment is discontiguous, behaves as `none` in a flex container and for multicol row rules, and as `intersection` for multicol column rules. `intersection` also breaks at every junction that is not flanked by items spanning the crossing gap on both sides.
- **Visibility.** `normal` is `all` for grid and `between` for multicol column gaps (`all` for row gaps); `around` needs one occupied neighbour, `between` two. A hidden segment leaves a hole in the decoration that contains it.
- **Insets.** A start or end offset is a *cap* inset at the container edge, and a *junction* inset at an interior junction where the crossing rule paints. A percentage is of the crossing gap's width (0 at a container edge); `overlap-join` is minus half the sum of the crossing gap and its rule width at a junction, 0 at a cap.
- **Values.** Each gap takes its width, style and color from its list by position (Gaps 1 section 4.6). Lists are limited to 2048 items after `repeat()` expansion, and a longer list makes the declaration invalid.
- **Painting.** A rule is a border-style line centered in its gap, snapped as the box edges are. `inset` paints as `ridge` and `outset` as `groove`. Column rules are drawn first and row rules over them (`rule-overlap: row-over-column`). Decorations sit above the container's border and background and below its items, inside the clip and scroll transform of a scroll container so they scroll with the content. A lone dotted or dashed border side (and so a decoration) is stroked as a line from its start, top to bottom or left to right, so the pattern does not depend on which side of a box carries it.
- **Bounds.** A grid of more than 4 million cells, or items whose areas cover more than 40 million cells in all, gets no decorations and a `LimitExceeded` diagnostic.
- **Known gaps.** Fragmented containers (paged media, fragmented flex and grid), subgrid decorations, grid lanes containers, `column-wrap` and `column-height` in multi-column, vertical writing modes and `:visited` colors are not done.

## Known deviations kept

- **Initial quote and a space.** Chrome breaks after `« ` at the start of a text run; UAX #14 (LB15a, Unicode 15.1) does not, and OneFont follows the standard. A `float` whose text starts with `«` is wider in the engine in narrow containers. Pages avoid the pattern.
- **Generated content** (`::before`/`::after`, `q` quotes, `list-style-position: inside` markers, `::first-line`) is not laid out yet; pages in `text-block` avoid it.
- **Form controls** are laid out and painted as Chrome 156 does (`forms.md`). Known gaps: text editing, date, time, color and file inputs, and `datalist`; the select popup is not a true top layer; `:checked` and the other state selectors do not follow user changes.
- **Transforms in the differential.** The browser reports a transformed element's box after the transform; the engine reports the layout box. `templates/receipt` has one such element (`scaleY(1.6)`).

**End padding of a scroll container.** The scrollable overflow's block end is the lower of (a) the bottom margin edge of the in-flow content, floats included, plus the container's block-end padding, and (b) the lowest border edge of anything that overflows, including descendants' overflow, relative offsets and transforms, which get no padding of their own. Only content that reaches past the content box matters, because the padding box is always scrollable. A negative bottom margin on the last item pulls the margin edge in, so the padding can end above the item's border edge: a 200 px item with `margin-bottom: -30px` in a 100 px box with 10 px padding all round has `scrollHeight` 210, not 220. Flex and grid containers use the item margin boxes (a grid also its track end). Evidence: 180 flex, grid, block and inline-flex combinations of padding, border and negative margins, and ten float, offset, transform and descendant cases, all equal to Chrome 156's `scrollHeight`.

**Start-side margin in a right-to-left scroll container.** When an in-flow box overflows the start (left) edge of a `direction: rtl` scroll container, the scrollable area reaches its left margin edge, as it reaches the bottom margin edge of the last in-flow box (Chrome 156: a 300 px box with 5 px margins in a 100 px rtl container gives `scrollWidth` 310).

**Baseline of a layout containment box.** An inline-block with `contain: layout` has no baseline of its own and sits on its bottom margin edge. One with only `contain: size` keeps the baseline of its (overflowing) content (Chrome 156 places the two the same way in a shared line).

**Spanning cells and row heights.** A cell with `rowspan` taller than the rows it covers (plus the spacing between them) adds the shortfall to those rows in proportion to their current heights, summed over the rows that are not collapsed. When all of them are 0 the last one takes the whole shortfall. Evidence: Chrome 156 on a `rowspan=2` cell of height 100 over rows of 20/20 (50/50), 40/20 (66.67/33.33), 20/0 (100/0), 0/20 (0/100), 0/0 (0/100), three rows 10/30/20 (16.67/50/33.33), explicit row heights 20/50 (28.57/71.43).

**Repeat counts with math functions.** For `repeat(auto-fill | auto-fit, ...)` a track counts as its maximum if that is definite, else its minimum (Grid 2 section 7.2.3.2). A percentage, or `calc()`, `min()`, `max()` or `clamp()` holding one, is definite only when the container's size on that axis is, and resolves against it. `repeat(auto-fill, minmax(min(300px, 100%), 1fr))` in a 680 px container with an 8 px gap gives 2 columns; `minmax(max(200px, 20%), 1fr)` gives 3 (Chrome 156).

**Device pixels.** Chrome lays a page out at the scaled size: at a device scale factor of 1.5 a 14px font is a 21px font and a 1px border is 1.5 device pixels wide before it is cut down. The engine keeps CSS px, and applies the same rules where they change geometry:

- *Border widths are whole device pixels.* A computed border width (a side whose style is not `none` or `hidden`) is rounded down to whole device pixels, at least one (CSS Backgrounds 4, line width snapping): at 1.5, `1px` computes to 0.666667px, `3px` to 2.666667px, `0.4px` to 0.666667px. This is part of the computed value, so layout, `getBoundingClientRect` and paint all see it, at a ratio of 1 as well (`1.5px` is `1px`, `0.5px` is `1px`). Changing the ratio restyles the page. Evidence: `getComputedStyle` and `getBoundingClientRect` in Chrome 156 at 1.5 (a 50 by 20 box with a 1px border is 51.333 by 21.333 CSS px).
- *Font metrics are rounded in device pixels.* Ascent, descent and line gap are rounded to whole device pixels (at 1.5 a 14px font has ascent 19, descent 4, gap 1, a 24 device pixel line), the half-leading is floored to a whole device pixel, and the results are divided by the ratio again. Off a ratio of exactly 1, a descent that rounded down takes the pixel from the ascent (the line keeps its height, the baseline sits one device pixel higher): 14px Liberation Sans at 1.5 has its baseline 18 device pixels below the top of the line, not 19. Evidence: `testdata/raster/chrome-line-metrics.tsv`, 11 sizes at the ratios 1, 1.25, 1.5, 2 and 3 measured in Chrome 156 (line height and baseline distance), all reproduced by `FractionalDprTests.LineHeightAndBaselineMatchChromeAtEveryRatioMeasured`.
- *A `double` border is drawn in whole device pixels.* It is solid below 3 device pixels; from 3 each of the two lines is `floor((width + 1) / 3)` device pixels (3 draws 1+1+1, 4 draws 1+2+1, 6 draws 2+2+2), so neither is spread over two pixel rows. Evidence: a Chrome 156 capture at 1.5 of a box with a `3px double` bottom border (lines 1 pixel thick with a 2 pixel gap), kept as `testdata/raster/dpr-1.5-chrome.png`.

Edges of backgrounds, borders and clips snap to `round(x * dpr) / dpr` per edge (see the pixel snapping rules in `architecture.md`); with the rules above, that page scores SSIM 0.9996 against the capture (`FractionalDprTests.BoxesAndTextAtOnePointFiveMatchChrome`).

## Block step sizing (CSS Rhythm 1 section 2)

- `block-step-size` (a length, or none) rounds the outer height of a block-level box in a block flow to a multiple of the step, by `block-step-round` (up by default; an outer height of zero rounds up to one step). The outer height counts the box's own margins only, so margins that collapse are not merged first. A flex item, a grid item, a floated or positioned box is left alone. A step of `0` is treated as none.
- `block-step-insert: margin-box` adds the difference to the margins; `padding-box` and `content-box` both grow the border box (they look the same; the engine does not tell the added padding from added content height). `block-step-align`: auto and center split the extra, start puts it after the box, end before it. A block-level replaced box takes the margin-box form only.
- A box with a step other than none is an independent formatting context.
- An `embed` without `src` but with a `type` keeps its box (Chrome 156 gives it its width and height); one with neither renders nothing.

## Float shapes (CSS Shapes 1)

- `shape-outside` applies to floats and changes only how line boxes wrap. Float placement, the margin box, and boxes that avoid floats (block formatting context roots, replaced blocks) still use the margin box (§1.3, §3).
- A line meets a float's shape when the shape reaches the line's band (its top to its bottom, or the single line at its top for a band of height 0). A left float pushes the line start to the shape's rightmost point in the band; a right float pulls the line end to the shape's leftmost point (content wraps on one side only). The shape is clipped to the margin box, so it never takes a line further than the margin box edge, and a shape that misses the band changes nothing.
- The shape is held as rows a quarter pixel high (coarser, in powers of two, for very tall floats): each row has the leftmost and rightmost x of the shape inside it. Polygons, curves and rounded boxes are flattened first (curves to chords within about 0.02 px). A horizontal edge bounds nothing by itself, so a shape that is only a horizontal line has no effect (§3, Example 3) unless `shape-margin` is above zero.
- `shape-margin` grows each row by the width of the disc of that radius at the distance of the rows around it (§6.2). A percentage refers to the inline size of the containing block. The grown shape is still clipped to the margin box.
- A line that cannot fit its first unbreakable piece beside the shape retries one row lower, so an inline-block pushed along a curve lands where it first fits.
- Shape boxes: `border-box`, `padding-box`, `content-box` and `half-border-box` are the border box inset by the border (half of it), or by border and padding, with the border radii reduced by the same amounts; `margin-box` grows each rounded corner by the margin on its sides, eased below a ratio of one (`r + m(1 + (r/m − 1)³)`) as Backgrounds 3 §5.2 writes it. Without a box, basic shapes use the margin box.
- Images: the alpha grid comes from the host (`IResourceResolver.TryGetImageAlpha`; at most 16 million pixels), stretched over the float's content box. A pixel counts when its alpha is greater than `shape-image-threshold`. A host with no such image gets the effect of `none`. Gradients are sampled over the content box at one pixel per px (at most 2048 on a side) from the stop alphas; transition hints are ignored.
- Bounds: a shape of more than 65,536 edges, more than 32,768 rows or more than 40 million row visits, or 8 million shape rows in one layout, is dropped with a diagnostic and the float wraps by its margin box.
- Not covered: vertical writing modes (the shape is read in physical coordinates), `shape-outside` on initial letters, and `object-fit`/`object-position` on an image shape.

## Print resolution, computed contain and animated custom properties

- **Computed `contain`.** `container-type` applies containment to the used box only; the computed `contain` stays as written.
- **Print resolution.** Print media reports 300 dpi (3.125 dppx) to the `resolution` media feature, so `min-resolution: 2dppx` holds and `resolution: 1dppx` does not, as in the browsers' print output.
- **Custom properties that animate.** A standard property that reads `var(--x)` follows a transitioning or animating `--x` of the same element: each tick the element's declarations are substituted again with the running values (OneHtml's custom property overrides at the animation or transition origin) and every property no effect writes itself takes the result. Descendants that inherit the property (they declare no value of their own for it, and it is not registered with `inherits: false`) follow: each is resolved from its own declarations under the same running values, against its already updated parent, and text and markers take the inherited values of their parent. A descendant with transitions or animations of its own is not followed. A tick whose running values equal the previous tick's does no work. Pages with custom motion allocate per tick that changes a value; others are unaffected.

## Fixed boxes and the clip of a scroller above their stacking context

CSS Position 3 §3: the containing block of a fixed box is the viewport, so the overflow clip and scrolling of an ancestor that does not form it (no transform, perspective, filter, containment or will-change that implies one) do not apply to it. A fixed box inside a stacking context that lies under such a clipping or scrolling ancestor, and that has no effect of its own (opacity, filter, mask, clip-path, blend), is painted and hit-tested in the root stacking context at its own z-index, in tree order among equals. Boxes under an effect keep painting inside it, since the effect applies to them.

## Run-in boxes (CSS Display 3 section 7)

`display: run-in` computes to an inline-level box. When the box tree is built, a run-in sequence (consecutive run-in boxes with the white space and out-of-flow boxes between them) that is directly followed by a block-level box that does not start a new block formatting context is moved into that block, before its other content and after its marker, and again into the first such block inside it. Details the specification leaves open:

- White space between the last run-in and the block collapses away, as it did between block-level siblings; white space between two run-ins stays.
- A run-in that holds a block-level box (so the inline box is split around it) or another run-in does not run in. Out-of-flow boxes between the run-ins travel with them.
- A block that establishes an independent formatting context (overflow other than visible, float, containment, multi-column, flex, grid, table, flow-root) is not run into. A block whose children are all block-level is run into only through its first child; when that child is itself such a formatting-context root, the sequence becomes an anonymous block at the start of the outer block.
- A sequence that is not followed by a block stays inline content of its parent. Older drafts and CSS 2 turned it into a block; some WPT tests in `css-display/run-in` still expect that and are listed as exclusions.
- A tree that has a run-in is regenerated whole when its structure changes, because the boxes of a run-in sit under another box than its element's parent.

## Synthesized small capitals (CSS Fonts 4 section 6.5)

`font-variant-caps` with `small-caps`, `all-small-caps`, `petite-caps` or `all-petite-caps` asks the font for its small-capital glyphs first. When the font changes no glyph of the run for the feature (it has none), the engine makes them: each lowercase letter (and, with the `all-` keywords, each capital) is drawn as the capital letter at 0.7 of the font size, the others as they are. The scale is the engine's choice (the specification leaves it to the user agent; petite capitals use the same). The capital is the one-to-one uppercase mapping of the character, so a character whose capital is longer (the sharp s) stays lowercase. Right-to-left runs are not synthesized. `font-synthesis-small-caps: none` (or `font-synthesis: none`) turns the synthesis off. A font that has the feature for only some letters is used as it is.

## Collapsed borders along a table side

CSS 2 section 17.6.2: where the winning border changes along a side of the table (a border on one column, one cell), the table's own box draws nothing on that side and each outer cell draws the outer half of its own border instead, as far out as half its width reaches. This is only done when cells cover the whole side; otherwise the table draws its widest border along the side as before.

## `clear` on a line break

CSS 2 section 9.5.2 limits `clear` to block-level boxes, but browsers honour it on `<br>` (the `clear` attribute maps to it): the line after the break starts below the floats the break clears, `left`, `right` or `both`. The line holding the break keeps its own height; the next line starts at the lowest of that line's bottom and the bottom of the floats in the way.

## Words and the end edges of inline boxes

CSS Text 3 section 5: a word is tested against the line together with the end margin, border and padding of the inline boxes that close right after it, and the start edges of the boxes that open there, up to the next break opportunity. So a word followed by `</span>` with a wide `margin-right` moves to the next line when the margin does not fit.

## Table parts in inline boxes

CSS Tables 3 section 2.2.1 (generate missing parents): consecutive table parts whose parent is an inline box (or a run-in) get an anonymous inline-table around them, so they do not split the inline box. A fieldset given a table-internal display value is a regular block-level box, not a table part.

**`-webkit-line-clamp` keeps what it clamps.** CSS Overflow 4 section 5 suppresses the content after the clamp point. For `line-clamp` and `continue: collapse` that content is not laid out. For the legacy `-webkit-line-clamp` on a `-webkit-box`, Chrome 156 lays all of it out: every element keeps its client rectangles and offsets, and the box's scroll height reaches the last line. What the clamp changes is the height. A block that holds the clamp point ends there, without the margins of what it cuts off; each later block of the same formatting context ends after its own first line; lines go on past those heights. What comes after the clamp point is visually suppressed, as the specification says: it is neither painted nor hit, whatever `overflow` says. Chrome paints it where `overflow` does not clip it (with `overflow: visible`, and as a sliver inside bottom padding); the WPT tests expect it unseen. Where the ellipsis displaces words from the last shown line, the next line still begins where ordinary breaking puts it. Chrome instead cuts the last shown line between characters, so an element in that cut part can have a rectangle there and none here, and Chrome counts the ellipsis in the rectangle of the inline box that holds it, which is not done here.

## Quirks mode sizes

What the Quirks Mode Standard and the HTML rendering section leave open, or Chrome 156 does differently (quirks mode only):

- **The root and body fill the viewport** (Quirks Mode Standard 3.6, 3.7). `min-height` and `max-height` still apply. The margins taken off a block body are the ones it ends up with, collapsed ones included. A root that floats or is positioned absolutely does not fill; a body fills only as the child of a block root, and not when it is inline, floated, absolutely positioned or a table. A column flex body takes the height without justifying its items in it.
- **Percentage heights** resolve against what the root and body leave; a body `min-height` in pixels that is greater counts instead.
- **Table cells** size their border boxes by `height` (3.13). In every mode `min-height` and `max-height` on a cell count for nothing.
- **A table with no row group and no caption** has a height of 0 but keeps its border (3.10 also removes the border).
- **Line height** (3.3): an inline box with no text of its own and no left or right border or padding adds nothing to the line.
- **Unitless lengths** (CSS Values 4, appendix C) are read for `width`, `height`, their minima and maxima, margins and border widths. The properties the cascade parses itself (insets, `font-size`, the `margin` and `padding` shorthands, hashless colors) still need a unit.

## Margin collapsing quirks

The HTML rendering section states the quirks-mode margin rules in terms of the children of `body`, `td` and `th`. Chrome applies them to
margins instead of children, and so do we (quirks mode only, not limited quirks):

- A *default margin* is a block margin the user agent style sheet gave a `blockquote`, `dir`, `dl`, `h1` to `h6`, `listing`, `menu`,
  `ol`, `p`, `plaintext`, `pre`, `ul` or `xmp`. A margin an author or user declared is never one, whatever its value. The zero start
  margin of a `form` counts as one.
- A default start margin counts for nothing where it meets the start of the `body` or of a table cell, through any number of boxes that
  its margins collapse through. Other margins in the same run still count.
- At the end of a cell, and of a `body` that keeps its children's margins inside (a border or padding), the default end margin of a `p`,
  `pre`, `listing`, `xmp` or `plaintext` counts for nothing. Those of headings, lists and `blockquote` stay.
- A box its margins collapse through, with a default start margin, loses both margins at such a start or end, an authored end margin
  included.

Computed values are unchanged: only layout leaves the margins out.

## Table cells that skip their contents (CSS Containment 2 section 4)

Size containment does not apply to table cells, but a cell with `content-visibility: hidden` (or `hidden="until-found"`) is sized as empty, as the reference browser sizes it: a cell holding a 900 by 3000 pixel block is 2 by 2 pixels, its padding, in a table with no border spacing around it.

## Fullwidth punctuation (`text-spacing-trim`)

CSS Text 4 section 8.6, with these choices:

- The blank half is removed from the advance (and, for an opening mark, the glyph moves back by it; a centred mark moves by half of it).
  The font's `halt` and `chws` features are not needed. A glyph whose advance is less than 0.8 of the font size is proportional and keeps it.
- Colons, semicolons, commas and full stops are classed by language: `zh-Hant`, `zh-TW`, `zh-HK` and `zh-MO` centre all of them;
  other `zh` sets all of them to one side; every other language centres the colon and semicolon and sets the comma and full stop to one side.
- The curly closing quotation marks count as fullwidth closing punctuation for the mark after them only in Chinese text.
- `auto` is `trim-both`.
- In Chinese text a line may break before `‘` `“` and after `’` `”` beside an ideograph.

## Last remembered size (`contain-intrinsic-size: auto`)

CSS Sizing 4 section 5.2.1, with these choices:

- The size is the content box, recorded when the host runs a frame (`InteractivePage.Advance`). A page that is never advanced uses the length.
- A box under size containment that does not skip its contents records the size the containment gives it
  ([csswg-drafts 7807](https://github.com/w3c/csswg-drafts/issues/7807), WPT `contain-intrinsic-size/auto-007`).
- A box skips its contents under `content-visibility: hidden`, and under `auto` when it lay outside the viewport at its last recording.
  Contents under `auto` are still laid out, so this only decides the size of a box that also has size containment.

## Table baselines (CSS2 section 17.5.3)

- A row's baseline is that of its baseline-aligned cells' content. With none, it is the lowest content box edge of its cells, so the text of
  middle-aligned cells does not give it (observed in Chrome 156, as is a row with no cell having it at its top).
- A table gives its first row's baseline, and as a flex or grid item its last row's as its last baseline.

## A column break at the end of a box (CSS Fragmentation 3 section 4.1)

- A limit that falls among a box's bottom padding and border moves both to the next column, and the piece before ends at the content's end
  (observed in Chrome 156, for block and grid containers and empty boxes).
- A break between the box's own lines or children is preferred to this one.

## `stretch` sizes and block `align-content`

- A `stretch` cross size of a flex item fills its flex line, as `align-self: stretch` does with an auto size; while the line is measured it
  counts as the size against a definite container (observed in Chrome 156, CSS Sizing 4 section 4.2).
- `align-content` of a block container keeps content that is taller than the box at the start unless the value says `unsafe`. Inside
  columns it applies only to a box that `break-inside: avoid` keeps in one column (observed in Chrome 156).
- A table inside a cell does not pass what its percentage columns ask for on to the outer column, but its own width follows them.
