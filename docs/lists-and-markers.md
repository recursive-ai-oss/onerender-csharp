# Lists, markers, first-line and quotes

Normative notes for behaviour the specifications leave open or that a port must reproduce.

## List item numbering

- Without counters, an item's number comes from its parent list: the `start` attribute of an `ol` gives the first number, an `li` `value` sets its own number and the items after it, and `reversed` counts down by one from the number of `li` children (or from `start`, or from the first `value` plus the items before it) (HTML Standard, `ol`).
- When the document has `ol reversed`, an `li` with `value`, or a `style` attribute that mentions `counter`, or the author sheets mention counters, the numbers come from the `list-item` counter (CSS Lists 3 section 4.4):
  - `ol`, `ul` and `menu` reset it (the user agent sheet's own `counter-reset: list-item` is refined by `start` and `reversed`; an author's `counter-reset` replaces it);
  - a reversed `ol` creates `reversed(list-item)`, whose initial value is `start + 1`, or the sum of the negated increments in its scope plus the last non-zero one, so that the first item shows the count; a `counter-set` that does not count itself stands in for one more item; an `li` `value` counts as a `counter-set` applied after the element's own `counter-increment`;
  - the scope of the initial value of a list's counter stops at the end of that list: items after the list belong to the list around it;
  - list items that are replaced elements (an `img` with `display: list-item`) have no marker but count.

## Markers as text

- A marker is a box of text when `list-style-type` is a string or a counting style, or when `::marker` declares a property that acts on a box or text (`content`, spacing, `text-transform`, `line-height`, `padding`, and so on). `disc`, `circle` and `square` stay drawn shapes unless `::marker` declares `content`, a box property, a text decoration, shadow or opacity; text-shaping and bidi properties do not turn them into text.
- The marker's `display` is always inline. Its `text-transform` is `none` unless `::marker` sets it; white space is preserved and wraps.
- An outside marker is placed against the list item's start edge, not at the indented start of the first line: its start edge is negative by its own width plus the first line's `text-indent`, and its end edge gives the indent back. Collapsible white space after it is at the start of the line. Tab stops inside it count from its own start.
- A marker image that loads is drawn as an image; one that does not load falls back to the list style type. A gradient image is always drawn.

## First line and first letter

The style of the first line is chosen at layout: the container and every inline box on its first-line path carry a second style that line layout uses for what falls on the first line. The first letter ends at a control or a non-collapsible space. Pages with split first-letter or first-line text are built again on edits instead of patched in place.

## `quotes: auto`

The marks come from a table of languages (the Unicode CLDR quotation marks) keyed by the `lang` of the quote's parent element, compared without case; the longest tag prefix found wins (`fr-CA`, then `fr`), and an unknown or empty language gets the root marks. `quotes` pairs may be separated by white space.

## Kerning across inline boxes

Adjacent inline boxes that use the same font are shaped separately; the kerning pair across the boundary is the difference between the two characters shaped together and apart, added to the first box's last advance, and only where no break can fall between the two.
