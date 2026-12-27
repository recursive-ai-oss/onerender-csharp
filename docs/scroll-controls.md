# Scroll buttons and scroll markers

CSS Overflow 5, section 3. OneHtml matches `::scroll-button()`, `::scroll-marker-group`, `::scroll-marker` and `:target-current`; OneRender generates the boxes and
keeps the state.

## Boxes

- `::scroll-button(<direction>)`: one box per direction whose rule gives it `content`, in the order block-start, inline-start, inline-end, block-end, as
  siblings that follow the container (a root element's are its last children). The direction may be written physically or logically.
- `::scroll-marker-group`: a sibling of the container, in front of it for `scroll-marker-group: before` and after its buttons for `after`. It inherits from
  the container. Only a scroll container has one. It exists styled or not, is block level and layout
  contained, and is size contained unless it is absolutely or fixed positioned (section 3.1.4 recommends size containment; Chrome leaves it off an
  out-of-flow group, which then fits its markers).
- `::scroll-marker`: one box in the group for every element the container scrolls (not inside another container that has a group) whose `::scroll-marker`
  has content, in tree order. A positioned box whose containing block lies outside the container, and what it holds, has none. It looks like a link by
  default (`LinkText`, underlined, pointer cursor).
  It inherits from its element. (`scroll-target-group: auto` is described below.)
- Buttons have the look of a native button unless the author sets a border, background or other appearance-disabling property, as `input type=color` does.
- A hit on a button, group or marker reports the element it was made for (`HitResult.Element`), so `:hover` on the container holds while the pointer is on its
  buttons.

## State

`InteractivePage` reads the scroll positions before each `Repaint` and tells the cascade: a button is `:disabled` when its container cannot scroll that way (or is
not a scroll container), and the elements that are the current scroll target of their group match `:target-current`. The current target (CSS Overflow 5 section 3.1.8) is:

- The element a scroll was aimed at (a marker's activation, `scrollIntoView`, a fragment), or the nearest target before it in tree order (else the first), while the container stays where that scroll sends it.
- Else chosen from the scroll offset and each target's scroll-into-view position (its `scroll-snap-align`, else start; with `scroll-margin` and `scroll-padding`), the block axis first and the inline axis among the targets the block axis leaves equal. Positions within an eighth of the scrollport (at most half the scroll range) of either end, or beyond it, are first spread over that margin in proportion. The position chosen is the last at or before the offset, unless the next one is nearer than the last and less than half a scrollport ahead. Of several targets at it, the first in tree order. While a smooth scroll runs, the offset is where it is going.

Chrome 156 changes the current marker at offsets 40, 120 and 200 with 80 px targets in a 100 px port, and at 15, 185, 255, 355 and 435 with targets of 30, 200, 50, 120 and 60 px; the rule gives the same.

A change restyles only the buttons and markers whose state changed, in place (no page rebuild; the page object stays), unless the state changes what a part generates (its `content` or `display`), when the page is built again. The states are brought up to date in the same call as the scroll, whatever scrolled (a key, a click, the wheel, `ScrollTo`, `ScrollIntoView`), and an input call that changed them reports `Relaid`. A `Flush` that built or restyled a live page brings them up to date too.

## scroll-target-group: auto

An element with `scroll-target-group: auto` is a marker group whose links are the markers: each `a` or `area` below it whose `href` is `#id` of an element of the page stands for that element, and generates no box. Of the links whose elements the same container scrolls, the one for the container's current target (the rule above) matches `:target-current`. Chrome 155 behaves the same way, and a click on the link is an ordinary link click.

## Activation and focus

- A click on an enabled button scrolls the container by `floor(scrollport size x PageScrollFraction)` in its direction (Chrome: 87 px for a 100 px port). A click on a
  marker scrolls its element to the start of the container (nearest container only). A disabled button does nothing.
- A scroll container that has buttons or a group is focusable. Tab and Shift+Tab step through its markers, its enabled buttons and then the container itself, whichever side of the container the group is on (the order Chrome 155 uses). Enter, or Space on release, activates the focused part; the focused element is the container (`InteractivePage.FocusedElement`).
- A focused button draws the user agent's focus ring (`outline: auto`, 1px, `#101010`, as a form button does) unless the author gave the part an outline. A focused marker draws no ring, and the container draws none while one of its parts has focus.

## For an accessibility tree

`InteractivePage.GetScrollControls(element)` returns the parts a container generates, with the roles Chrome 155 exposes in each mode of `scroll-marker-group`: buttons as `button` (named by their content, `Disabled` when the container cannot scroll that way); with `links` (the default) the group as `navigation` and the markers as `link`, with no selected state; with `tabs` the group as `tablist`, the markers as `tab` (`Current` is the selected one) and each marker's scroll origin as a `tabpanel` (`ElementRole`), of which Chrome lists only the current one under the container (`ElementHidden` on the others). The parts come in the order Chrome lists them (the group first for `before`, last for `after`), with their viewport bounds and focus. `PerformScrollControl` does what a client's press does.

In `tabs` mode a marker that is clicked keeps the focus (the focused element is the container), the left, right, up and down arrow keys move to the next or previous marker of the group, around its ends, and activate it (forward follows the container's writing mode and direction), Tab stops only at the current marker (else the first), and when the current marker changes while the focus is on the old one the focus goes with it (CSS Overflow 5 sections 3.1.6 and 3.1.8). In `links` mode a click leaves nothing focused and sequential navigation goes on from the marker's element (section 3.1.9); a marker activated from the keyboard keeps the focus, as in Chrome. A press on a marker selects no text and clears the selection. A marker brings its element to the start of the container, except along an axis on which the element has a `scroll-snap-align`, which is then how it is aligned (Chrome; section 3.1.9 says start).

## Column markers (`::column::scroll-marker`)

A multicol scroll container whose `::column::scroll-marker` has content and that has a marker group gets one marker for each column fragment (overflow columns included) in its group, after the markers of the elements inside it; the group role, the markers' role and the tab stops are the same. Only the layout knows how many columns there are, so the page is laid out with the count it last measured (none the first time) and built again when the count differs; a container that is resized, or whose content changes, follows. The markers inherit from `::column` when a rule styles it, else from the container.

- Each marker scrolls its column to the start of the scrollport (a click, Enter or `PerformScrollControl`), and is then the current column until the container is scrolled any other way.
- The current column is chosen from the column positions by the same rule. Probed in Chrome 155 at 1 px steps on 18 columns of 93.3 px with a 10 px gap in a 300 px scrollport: the switch from column n to n+1 comes at half a column step (51.67 px), and the last three columns at 1530, 1545 and the end.
- `:target-current` per column is made by restyling the marker with the container counted as the current target (the cascade has one `::column::scroll-marker` style per container). A column marker's focus does not make it current (Chrome 155 does not).

## Current scroll target

A marker that is activated (click, Enter, `PerformScrollControl`) or, for an element's marker, focused, is the current marker of its group until its container is scrolled any other way (CSS Overflow 5 section 2.1), as Chrome shows after tabbing through the markers.
