# Colour glyphs and emoji sequences

How the engine draws glyphs that carry their own colours, and how emoji text is shaped. Normative for any port.

## Formats

| Format | Where | How it is drawn |
|---|---|---|
| `COLR` v0 + `CPAL` | colour layers of a base glyph | each layer is a glyph run in its palette colour; palette index `0xFFFF` is the text `color` |
| `COLR` v1 | paint graph of a base glyph | lowered by the painter to display list items: one `PushTransform` (font units to page), an optional `PushClipRect` for the glyph's clip box, then for every `PaintGlyph` a `PushClipPath` of the outline and the child's fill, gradients as `LinearGradient`/`RadialGradient`/`ConicGradient`, composite modes as `PushGroup` with a blend mode |
| `CBDT`/`CBLC` | PNG strikes | decoded and scaled by the backend (existing) |
| `sbix` | PNG or JPEG strikes, `dupe` glyphs | as `CBDT`; the origin offset is the bottom left corner of the picture |
| `SVG ` | one document per glyph range, plain or gzip | the element `id="glyphN"` is drawn by OneImage.Svg in font units (y down, origin at the pen position) |

A face that has several (Noto Color Emoji ships `CBDT` and, in its COLRv1 build, `COLR`) draws a glyph from the first that has it: `COLR` (painter), then bitmaps, then `SVG `, then the outline.

### Strike choice

For a target of `fontSize x deviceScale` pixels per em the strike is the smallest one at least as large as the target; when none is, the largest. The `.Pdf` backend always takes the largest strike and renders SVG glyphs at 4 pixels per CSS pixel.

### COLR v1 details

- Limits: paint graph depth 24, 4,096 nodes per glyph, 256 colour stops per line; a reference outside the table reads as absent. A graph that exceeds a limit stops drawing at the limit.
- Radial gradients with two different centres are drawn as the concentric gradient of the outer circle (the display list has one centre); sweep angles follow COLR (counter-clockwise from +x, bias 1.0, 180 degrees per 1.0).
- `PaintComposite` modes `clear`, `src`, `dest`, `src-over`, `dest-over` are exact; the blend modes (`screen` to `luminosity`, `plus`) map to group blend modes; `src-in`, `src-out`, `src-atop`, `dest-in`, `dest-out`, `dest-atop`, `xor` have no group equivalent and draw as `src-over`.
- Variable (`Var*`) paints use their default values; `ItemVariationStore` deltas are not applied.
- The base glyph is kept in the list as an opacity-0 glyph run holding its text, so extraction and tags still see the character.

## For hosts that draw glyph runs themselves

The display list stays the contract. `COLR` glyphs arrive as the items above and need nothing extra. A glyph run of a face that has `CBDT`/`sbix`/`SVG ` is the colour glyph itself; ask for its picture with

```csharp
ColorGlyphPicture? p = ColorGlyphBitmaps.TryRasterize(face, glyphId, fontSize * deviceScale);
// p.Image: straight-alpha RGBA. Draw it in the box (LeftEm, TopEm, WidthEm, HeightEm) x fontSize,
// measured from the glyph's pen position (x right, TopEm above the baseline).
```

Cache the picture per face, glyph and size (the pixel size rounded up). `ColorBitmapGlyphs.TryGet` gives the raw encoded strike and its metrics instead, `SvgGlyphs.TryGetDocument` the raw SVG document.

## Emoji sequences and variation selectors

- Face selection is per grapheme cluster (CSS Fonts 4 section 5.3): a cluster the first face covering its base character covers whole stays in that face. For emoji sequences (UTS #51: keycap `[0-9#*] FE0F 20E3`, ZWJ, modifier, flag pair, tag sequences) the face that is a colour face and covers the whole sequence is preferred, so the sequence is one glyph and never split between a text face and the emoji face.
- Default-ignorable code points (`Default_Ignorable_Code_Point`: variation selectors, ZWJ/ZWNJ, bidi controls, tag characters) never advance and never draw. A font that has no glyph for `U+FE0F` still has the keycap ligature; shaping leaves the selector out of what the font sees and keeps it in the cluster's text range.
- `U+FE0E` after an emoji-property character asks for a text face, `U+FE0F` for a colour face; a selector after a character without an emoji form is ignored (UTS #51 section 1.4.2). `font-variant-emoji` gives the same choice to characters that have an emoji form: `text`, `emoji`, `unicode` (the character's own default presentation), `normal` (the font list decides).

## Installed fonts

`FontLimits.Installed` (512 MiB input, 1 GiB decoded) applies to installed fonts and `local()`; `FontLimits.Default` (32 MiB, 64 MiB) stays for web fonts. A host gives faces of one file the same `SystemFontFace.FileKey` and the catalog reads the file once while any of its faces lives.

## Known limits

`font-palette` and `@font-palette-values` apply to `COLR` v0 and v1 colours; `CPAL` labels are not read. SVG glyphs are rendered as OneImage.Svg renders documents (no scripts, no network). A blurred `text-shadow` of a colour glyph is not drawn.
