# Scroll buttons and scroll markers

CSS Overflow 5, section 3. OneHtml matches `::scroll-button()`, `::scroll-marker-group`, `::scroll-marker` and `:target-current`; OneRender generates the boxes and
keeps the state.

## Boxes

- `::scroll-button(<direction>)`: one box per direction whose rule gives it `content`, in the order block-start, inline-start, inline-end, block-end, as
  siblings that follow the container (a root element's are its last children). The direction may be written physically or logically.
- `::scroll-marker-group`: a sibling of the container, in front of it for `scroll-marker-group: before` and after its buttons for `after`. It inherits from
  the container. Only a scroll container has one.
- `::scroll-marker`: one box in the group for every element under the container (not inside another container that has a group) whose `::scroll-marker` has
  content, in tree order. It inherits from its element. (`scroll-target-group: auto` is described below.)
- Buttons have the look of a native button unless the author sets a border, background or other appearance-disabling property, as `input type=color` does.
- A hit on a button, group or marker reports the element it was made for (`HitResult.Element`), so `:hover` on the container holds while the pointer is on its
  buttons.

## State

`InteractivePage` reads the scroll positions before each `Repaint` and tells the cascade: a button is `:disabled` when its container cannot scroll that way (or is
not a scroll container), and the elements that are the current scroll target of their group match `:target-current`. The current target is the first target, in
tree order, of which at least half of the smaller of its own size and the scrollport shows along the scrolling axis; failing that the most visible one. Chrome 156
changes the current marker at offsets 40, 120 and 200 with 80 px targets in a 100 px port, and at 15, 185, 255, 355 and 435 with targets of 30, 200, 50, 120 and 60 px.
A change restyles only the buttons and markers whose state changed, in place (no page rebuild; the page object stays), unless the state changes what a part generates (its `content` or `display`), when the page is built again. The states are brought up to date in the same call as the scroll, whatever scrolled (a key, a click, the wheel, `ScrollTo`, `ScrollIntoView`), and an input call that changed them reports `Relaid`.

## scroll-target-group: auto

An element with `scroll-target-group: auto` is a marker group whose links are the markers: each `a` or `area` below it whose `href` is `#id` of an element of the page stands for that element, and generates no box. Of the links whose elements the same container scrolls, the one for the container's current target (the rule above) matches `:target-current`. Chrome 155 behaves the same way, and a click on the link is an ordinary link click.

## Activation and focus

- A click on an enabled button scrolls the container by `floor(scrollport size x PageScrollFraction)` in its direction (Chrome: 87 px for a 100 px port). A click on a
  marker scrolls its element to the start of the container (nearest container only). A disabled button does nothing.
- A scroll container that has buttons or a group is focusable. Tab and Shift+Tab step through its markers, its enabled buttons and then the container itself, whichever side of the container the group is on (the order Chrome 155 uses). Enter, or Space on release, activates the focused part; the focused element is the container (`InteractivePage.FocusedElement`).
- A focused button draws the user agent's focus ring (`outline: auto`, 1px, `#101010`, as a form button does) unless the author gave the part an outline. A focused marker draws no ring, and the container draws none while one of its parts has focus.

## For an accessibility tree

`InteractivePage.GetScrollControls(element)` returns the parts a container generates: buttons as `button` (named by their content, `Disabled` when the container cannot scroll that way), the group as `navigation`, markers as `link` (named by their content, `Current` for the current one), with their viewport bounds and focus. `PerformScrollControl` does what a client's press does.

## Not done

- `::column` scroll markers for multicolumn containers (Chrome 155 makes one marker per column).
- Chrome makes a marker the current one while it has keyboard focus, until the container scrolls; here the current marker follows the scroll position only.
