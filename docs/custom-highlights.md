# Custom highlights

CSS Custom Highlight API 1 and the highlight overlays of CSS Pseudo-Elements 4 section 3. The host owns the highlight registry and hands the page
its contents with `InteractivePage.SetCustomHighlights`, again whenever a range or the registry changes.

- **Ranges.** Boundary points are compared in tree order. A range with a node outside the document, ends in different trees, or a start that is
  not before its end is not painted. Overlapping and touching ranges of one highlight are one stretch.
- **Order.** Higher priority paints on top; among equal priorities the one registered later. `::selection` is above every custom highlight.
- **Painting, per text fragment.** For each layer from the bottom: its background, then its text shadows. Then the text's and the layers'
  underlines and overlines, the glyphs once, each in the color of the topmost layer that declares one, then the line-throughs. A highlight that
  declares no `color`, or `currentcolor`, keeps the color of the layer below; a `currentcolor` background or shadow is the color in effect at
  its layer. The text's own decorations are redrawn in that color where a highlight changes it.
- **Area.** A custom highlight's background covers the text's own box (ascent to descent), as an element's background does, not the whole line
  box that `::selection` fills.
- **Images** in a range are painted over with the layer's background, which hides them when it is opaque; a layer with a text color and no background washes them with that color at alpha 0.8.
- A page with custom highlights is painted in full on each repaint.

Limits: 1024 highlights and 100000 ranges a page; 4096 highlighted stretches in one text fragment.
Not painted: `::target-text`, and highlights inside the value of a form control.
