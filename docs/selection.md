# Selected page text

CSS Pseudo-Elements 4 §3 (highlight pseudo-elements), CSS UI 4 §6.1 (`user-select`). The engine draws the page's selection (`InteractivePage.DocumentSelection`) the way a browser does; a host that hands over the selection no longer draws a highlight of its own.

## What a host does

1. Set the selection through the Selection API (`SetBaseAndExtent`, `ExtendSelection`, `SelectAllChildren`, `CollapseSelection`), as before.
2. Paint again after `SelectionChanged` (`InteractivePage.Repaint`). The retained list is patched for the text whose state changed; the first selection after none, and the last cleared, are patched too.
3. Set `InteractivePage.HighlightSelection = false` while the host draws a selection of its own over some content (a find's active match), and back to true after.

A page that follows no mutable document draws its selection too.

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
