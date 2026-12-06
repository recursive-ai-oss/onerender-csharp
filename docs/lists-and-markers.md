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
- Floats beside the item shorten its first line, and the marker hangs before the shortened line's start, not before the item's own edge (an item with no content still has that line). Text in an outside marker does not size the line, but an image or other atomic box in it does.
- A marker image that loads is drawn as an image; one that does not load falls back to the list style type. A gradient image is always drawn.

## First line and first letter

The style of the first line is chosen at layout: the container and every inline box on its first-line path carry a second style that line layout uses for what falls on the first line. The first letter ends at a control or a non-collapsible space. Pages with split first-letter or first-line text are built again on edits instead of patched in place.

## `quotes: auto`

The marks come from a table of languages (the Unicode CLDR quotation marks) keyed by the `lang` of the quote's parent element, compared without case; the longest tag prefix found wins (`fr-CA`, then `fr`), and an unknown or empty language gets the root marks. `quotes` pairs may be separated by white space.

## Kerning across inline boxes

Adjacent inline boxes that use the same font are shaped separately; the kerning pair across the boundary is the difference between the two characters shaped together and apart, added to the first box's last advance, and only where no break can fall between the two.

## Counter styles

The predefined styles are defined by the rules the specification gives for them (system, symbols or additive tuples, range, pad, fallback, suffix), parsed once from embedded text. The Chinese, Japanese and Korean longhand styles and the Ethiopic numeral follow the algorithms of sections 7.1 and 7.2; a Chinese number never starts with the zero digit. A value outside a style's range uses its fallback, and the end of the chain is `decimal`. A document's own `@counter-style` rules (as the cascade lists them) are read per document: names are case-sensitive, except that a rule redefining a predefined name answers to every ASCII spelling of it; a `range` is a list of bounds pairs; the padding of `pad` goes after the negative sign and the sign counts toward its length; a style whose `extends` chain loops back to itself, or names no style, extends `decimal`; `symbols()` is the anonymous style of section 8 with the suffix `" "`. The disclosure styles take their symbol from the `direction` and `writing-mode` of the element the counter is formatted for (section 7.3). Not done: `calc()` in descriptors, `speak-as`, image symbols.

## Style containment and counters

An element with `contain: style` (also `content` and `strict`) starts afresh for every counter in its subtree, including `list-item`: the counters made there go out of scope when the element ends, and a reversed list counting its items does not count the items inside the contained element (CSS Containment 2 section 4.5).

## Content images

A single `<image>` as `content` replaces an element (as if it were an `img`), or fills an anonymous inline replaced box inside `::before`, `::after` and `::marker`. A `url()` the host's resolver cannot size is a missing image and generates nothing; an image with no size of its own (a gradient) takes the size of the pseudo-element's content box.

## Counters made over an inherited counter

A `counter-reset` on an element that already inherits a counter of that name from an ancestor makes a second counter beside it. The new counter is in scope for the element, its descendants and its own `::before` and `::after`; the following siblings go on with the ancestor's counter. A reset on an element whose counter of that name came from an earlier sibling or from the element itself replaces it, so a run of `h2 { counter-reset: sub }` siblings restarts each time. A pseudo-element's counter ends with the pseudo-element. This follows the css-lists reftests; the CSS 2 `content-counter-006` to `-008` tests expect the older rule (the new counter is inherited by following siblings) and conflict with them.
