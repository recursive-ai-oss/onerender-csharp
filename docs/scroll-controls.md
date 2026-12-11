# Scroll buttons and scroll markers

CSS Overflow 5, section 3. OneHtml matches `::scroll-button()`, `::scroll-marker-group`, `::scroll-marker` and `:target-current`; OneRender generates the boxes and
keeps the state.

## Boxes

- `::scroll-button(<direction>)`: one box per direction whose rule gives it `content`, in the order block-start, inline-start, inline-end, block-end, as
  siblings that follow the container (a root element's are its last children). The direction may be written physically or logically.
- `::scroll-marker-group`: a sibling of the container, in front of it for `scroll-marker-group: before` and after its buttons for `after`. It inherits from
  the container. Only a scroll container has one.
- `::scroll-marker`: one box in the group for every element under the container (not inside another container that has a group) whose `::scroll-marker` has
  content, in tree order. It inherits from its element. (`scroll-target-group: auto` anchors are not made into markers yet.)
- Buttons have the look of a native button unless the author sets a border, background or other appearance-disabling property, as `input type=color` does.
- A hit on a button, group or marker reports the element it was made for (`HitResult.Element`), so `:hover` on the container holds while the pointer is on its
  buttons.

## State

`InteractivePage` reads the scroll positions before each `Repaint` and tells the cascade: a button is `:disabled` when its container cannot scroll that way (or is
not a scroll container), and the elements that are the current scroll target of their group match `:target-current`. The current target is the first target, in
tree order, of which at least half of the smaller of its own size and the scrollport shows along the scrolling axis; failing that the most visible one. Chrome 156
changes the current marker at offsets 40, 120 and 200 with 80 px targets in a 100 px port, and at 15, 185, 255, 355 and 435 with targets of 30, 200, 50, 120 and 60 px.
A change builds the page again (the boxes are not inside their elements), so a page with many scroll positions changing state pays for that once per change, not per scroll.

## Activation and focus

- A click on an enabled button scrolls the container by `floor(scrollport size x PageScrollFraction)` in its direction (Chrome: 87 px for a 100 px port). A click on a
  marker scrolls its element to the start of the container (nearest container only). A disabled button does nothing.
- A scroll container that has buttons or a group is focusable. Tab and Shift+Tab step through, in tree order, the markers of a group placed before it, the container,
  its enabled buttons, and the markers of a group placed after it. Enter, or Space on release, activates the focused part; the focused element is the container
  (`InteractivePage.FocusedElement`). No focus ring is drawn for a part.

## Not done

- The accessibility tree does not describe buttons and markers.
- Markers for `scroll-target-group: auto` anchors and for `::column`.
