# Selected page text

CSS Pseudo-Elements 4 §3 (highlight pseudo-elements), CSS UI 4 §6.1 (`user-select`). The engine draws the page's selection (`InteractivePage.DocumentSelection`) the way a browser does; a host that hands over the selection no longer draws a highlight of its own.

## What a host does

1. Set the selection through the Selection API (`SetBaseAndExtent`, `ExtendSelection`, `SelectAllChildren`, `CollapseSelection`), as before.
2. Paint again after `SelectionChanged` (`InteractivePage.Repaint`). The retained list is patched for the text whose state changed; the first selection after none, and the last cleared, are patched too.
3. Set `InteractivePage.HighlightSelection = false` while the host draws a selection of its own over some content (a find's active match), and back to true after.

A page that follows no mutable document draws its selection too.

## Pointer selection (opt-in)

By default the page does not select text under the pointer: the host does, through the Selection API as above. A host that wants the browser's behaviour sets `InteractivePage.PointerSelectsText = true` (UI Events, Selection API):

- A press of the primary button on non-editable text, inside an editing host or outside one, places a collapsed selection there and focuses nothing. A press inside an editing host's own editable text is the host's, as before.
- A drag extends the selection from the press; Shift with a press extends the existing selection.
- A double press selects the word under the pointer by UAX #29 word boundaries (inside one text node); a triple press selects the paragraph, the contents of the nearest block. Dragging after either extends by words or paragraphs.
- A press on empty page area (the root element), or on text `user-select: none` keeps out of a selection, removes the selection. A press on a form control leaves the selection to the control.

OneApp's page screen selects host-side, so the switch stays off there.

## Before a selection starts

`InteractivePage.BeforeSelectionStart` (Selection API, `selectstart`) is asked with a node and offset just before input starts a selection; returning false cancels the start. It is null by default, and then nothing changes. A host that runs script fires `selectstart` at the node here; the node may be in a shadow tree (the event does not cross the boundary), and the handler may change the document. Set it on frames' pages too.

Asked, as Chrome 156 fires the event:

- a press of the primary button, after `mousedown` and after the focus moved: single, double and triple press and Shift+press; a tap. In editing hosts, and with `PointerSelectsText` in other text;
- a press on empty page area (the node is the element pressed when there is no text to name);
- Shift with a movement key, when it would start a selection from a caret in an editing host;
- Ctrl+A in an editing host (the host, offset 0) and in a text field (the field, offset 0).

Not asked: a press or drag in a text field; a press on a form control or on text `user-select: none` excludes; a press inside the selection that may become a drag (`InteractionOptions.DragAndDrop`); extending a selection by drag or key; `SelectAll()` and the other methods.

A cancelled press leaves the selection as it was, and nothing is selected until the next press. Focus moves as usual: a pressed editing host is focused, and gets a caret at its start only when there was no selection anywhere.

Where this differs from Chrome: Chrome asks again at each pointer move of a cancelled drag (and in an editing host moves the caret with the pointer); here a press is asked about once. The engine does not select the whole page on Ctrl+A outside editing hosts and text fields; a host that does so asks its page's script itself.

## What is drawn

For each text fragment the selection covers:

- The element's `::selection` style gives the fill (`background-color`) and the color of the glyphs (`color`). Properties no rule sets come from the parent element's `::selection` (highlight inheritance), even `background-color`. The glyphs of the selected stretch are drawn once, in the highlight's color; text outside it is drawn as usual.
- With no `::selection` rule on the element or an ancestor: fill `rgb(51 103 209)`, glyphs white (Chrome 155 on Linux, focused window).
- With a rule that sets only `color`, there is no fill (the default blue belongs to the unstyled case); with one that sets only `background-color`, the glyphs keep their own color.
- Text that `user-select` keeps out of a selection is not drawn selected, though a range runs through it.
- The fill is as tall as the line. When the selection runs past the end of a line (a wrap, a `<br>`, the end of a block that is not the last), the fill reaches past the last character by the width of a space of that font.
- A selected `img` is covered by the highlight: an opaque fill at four fifths, a translucent one at its alpha; with no rule, a darker blue (`rgb(0 65 197)`).

## Known differences from Chrome

- The tint over images matches Chrome for a saturated fill and for the default; for a light fill (`#fde68a`) Chrome's tint is darker than ours.
- `::selection` `text-shadow`, `text-decoration` and `-webkit-text-stroke` are not applied; decorations keep the text's own color.
- An inactive (unfocused) window paints a grey highlight in Chrome; the engine always paints the active one.
- Vertical writing modes are not drawn selected.
- Selected text inside an editing host is drawn the same way (the `::selection` rules, else the default highlight under white glyphs); the plain blue segments are only used when `HighlightSelection` is off.
