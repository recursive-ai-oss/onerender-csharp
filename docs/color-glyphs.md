# Colour glyphs and emoji sequences

How the engine draws glyphs that carry their own colours, and how emoji text is shaped. Normative for any port.

## Formats

| Format | Where | How it is drawn |
|---|---|---|
| `COLR` v0 + `CPAL` | colour layers of a base glyph | each layer is a glyph run in its palette colour; palette index `0xFFFF` is the text `color` |
| `COLR` v1 | paint graph of a base glyph | lowered by the painter to display list items: one `PushTransform` (font units to page), an optional `PushClipRect` for the glyph's clip box, then for every `PaintGlyph` a `PushClipPath` of the outline and the child's fill, gradients as `LinearGradient`/`RadialGradient`/`ConicGradient`, composite modes as `PushGroup` with a blend mode or as `PushMask` scopes |
| `CBDT`/`CBLC` | PNG strikes | decoded and scaled by the backend (existing) |
| `sbix` | PNG or JPEG strikes, `dupe` glyphs | as `CBDT`; the origin offset is the bottom left corner of the picture |
| `SVG ` | one document per glyph range, plain or gzip | the element `id="glyphN"` is drawn by OneImage.Svg in font units (y down, origin at the pen position) |

A face that has several (Noto Color Emoji ships `CBDT` and, in its COLRv1 build, `COLR`) draws a glyph from the first that has it: `COLR` (painter), then bitmaps, then `SVG `, then the outline.

### Strike choice

For a target of `fontSize x deviceScale` pixels per em the strike is the smallest one at least as large as the target; when none is, the largest. The `.Pdf` backend always takes the largest strike and renders SVG glyphs at 4 pixels per CSS pixel.

### COLR v1 details

- Limits: paint graph depth 24, 4,096 nodes per glyph, 256 colour stops per line; a reference outside the table reads as absent. A graph that exceeds a limit stops drawing at the limit.
- Radial gradients with two different centres are drawn as the concentric gradient of the outer circle (the display list has one centre); sweep angles follow COLR (counter-clockwise from +x, bias 1.0, 180 degrees per 1.0).
- `PaintComposite`: `clear`, `src`, `dest`, `src-over` and `dest-over` need only painting order; the blend modes (`screen` to `luminosity`) and `plus` are group blend modes. `src-in` and `dest-in` paint one side under a mask of the other side's alpha, `src-out` and `dest-out` under one minus that alpha, and `src-atop`, `dest-atop` and `xor` are the sum (`plus`) of two such halves. In PDF, `src-in` and `dest-in` are soft masks over vector content; the masks by one minus alpha have no vector form there and are drawn as pictures.
- Variable (`Var*`) paints use their default values; `ItemVariationStore` deltas are not applied.
- The base glyph is kept in the list as an opacity-0 glyph run holding its text, so extraction and tags still see the character.

## For hosts that draw glyph runs themselves

The display list stays the contract. `COLR` glyphs arrive as the items above and need nothing extra. A glyph run of a face that has `CBDT`/`sbix`/`SVG ` is the colour glyph itself; ask for its picture with

```csharp
ColorGlyphPicture? p = ColorGlyphBitmaps.TryRasterize(face, glyphId, fontSize * deviceScale);
// p.Image: straight-alpha RGBA. Draw it in the box (LeftEm, TopEm, WidthEm, HeightEm) x fontSize,
// measured from the glyph's pen position (x right, TopEm above the baseline).
```

For a host that draws every colour glyph the same way, `TryRasterize(face, glyphId, pixelsPerEm, foreground, paletteIndex)` also returns `COLR` glyphs (version 0 layers and version 1 paint graphs), lowered through the painter and rasterized, so they match page text at the same size; `foreground` is the text colour for layers and paints that use it, `paletteIndex` the `CPAL` palette (0 when out of range). The picture is transparent where nothing is painted.

Cache the picture per face, glyph and size (the pixel size rounded up). `ColorBitmapGlyphs.TryGet` gives the raw encoded strike and its metrics instead, `SvgGlyphs.TryGetDocument` the raw SVG document.

## Emoji sequences and variation selectors

- Face selection is per grapheme cluster (CSS Fonts 4 section 5.3): a cluster the first face covering its base character covers whole stays in that face. For emoji sequences (UTS #51: keycap `[0-9#*] FE0F 20E3`, ZWJ, modifier, flag pair, tag sequences) the face that is a colour face and covers the whole sequence is preferred, so the sequence is one glyph and never split between a text face and the emoji face.
- Default-ignorable code points (`Default_Ignorable_Code_Point`: variation selectors, ZWJ/ZWNJ, bidi controls, tag characters) never advance and never draw, whatever the font maps for them (Unicode 15 section 5.21, CSS Text 3 section 4.1.2). A glyph that is the character's own glyph (the cmap glyph, or glyph 0) is set with zero advance and drawn as nothing. A glyph a ligature made from such a character and the ones after it is kept: Segoe UI Emoji's family figures are ligatures that start with the joiner.
- A font that has no glyph for `U+FE0F`, or has one but forms its keycap over `1 U+20E3` alone, still has the keycap ligature: when a run holds a selector that stays a glyph of its own, the run is shaped a second time with the selectors left out (their place kept in the cluster's text range), and that result is used when it has fewer glyphs than the first one without the selectors.
- Emoji presentation is a cluster with `Emoji_Presentation=Yes`, a following `U+FE0F`, an emoji sequence, or `font-variant-emoji: emoji`. The faces are tried in this order: a font the author named in `font-family` that covers the cluster (for a character that is an emoji only by default; for `U+FE0F`, a sequence or `font-variant-emoji: emoji` a named font must itself be a colour face), then the installed colour emoji face the host supplies, then a registered colour face, then any other face, so a symbol face that covers U+1F44D or U+2764 as outlines never beats a colour emoji font. Text presentation (`U+FE0E`, `font-variant-emoji: text`, a character with no emoji default such as `U+2714`) takes the first font that has the cluster as a text glyph, before any colour font, and then a text font the host's fallback names; a colour font draws it only where no such face has it, or where the author named that font in `font-family` and the text presentation is only the character's default. ASCII characters follow the font list.
- `U+FE0E` after an emoji-property character asks for a text face, `U+FE0F` for a colour face; a selector after a character without an emoji form is ignored (UTS #51 section 1.4.2). `font-variant-emoji` gives the same choice to characters that have an emoji form: `text`, `emoji`, `unicode` (the character's own default presentation), `normal` (the font list decides).

## The installed colour emoji face

`ISystemFontProvider.FindColorEmojiFace()` (default interface method, default null) names the host's colour emoji font: Segoe UI Emoji, Apple Color Emoji, Noto Color Emoji. The catalog asks once, the first time a cluster in emoji presentation is shaped, and loads the file only then (`SystemFontFace` reads lazily), so an app that never shows an emoji never reads the 190 MB Apple collection. When the face is missing, fails to load or lacks the cluster, shaping goes on with the registered faces as before.

## AAT `morx`

Apple Color Emoji has no GSUB; it forms flags, keycaps, skin tones and families with the extended glyph metamorphosis table (`morx`, Apple TrueType Reference Manual). For a face with `morx` and no GSUB, after OneFont has shaped a segment the engine runs the table over the segment's glyphs, then rebuilds the clusters:

- Subtables: rearrangement (0, all sixteen verbs), contextual (1), ligature (2), noncontextual (4) and insertion (5), in chain order, with the chain's default features. Subtables for vertical text only are skipped. Lookup table formats 0, 2, 4, 6, 8 and 10 are read.
- Characters OneFont leaves out of its glyphs (joiners and selectors) are put back from the face's cmap, because the table's states are written over the glyph of every character.
- A ligature takes the text position of its earliest component and swallows the others; a glyph the table makes from nothing (insertion) joins the cluster of the glyph it attaches to. A cluster starts at the text offset of its first glyph; a glyph the table moved to before text it does not stand for stays in the cluster it lands in, so clusters always tile the text.
- Where the manual leaves room: the component stack of a ligature subtable is emptied when the machine returns to a start state without pushing (components of an abandoned match are not left for a later action); the total index keeps adding across actions that store; glyphs inserted after the current glyph are not run through the machine again unless the entry says not to advance; processing direction follows the coverage bit for descending order only (no logical-order reversal).
- Bounds: 16 chains, 256 subtables, 4,096 classes, 64 stacked components, at most 65,536 glyphs; the machine stops after `16 x (glyphs + 1) + 256` transitions, so a table whose entries never advance ends. A table that does not hold together (an offset or index outside it) leaves the glyphs as they are for that subtable.
- Advances of glyphs the table made come from `hmtx`; there is no kerning or mark positioning for them (`kerx` and AAT positioning are not read).

## Installed fonts

`FontLimits.Installed` (512 MiB input, 1 GiB decoded) applies to installed fonts and `local()`; `FontLimits.Default` (32 MiB, 64 MiB) stays for web fonts. A host gives faces of one file the same `SystemFontFace.FileKey` and the catalog reads the file once while any of its faces lives.

## Known limits

`font-palette` and `@font-palette-values` apply to `COLR` v0 and v1 colours; `CPAL` labels are not read. SVG glyphs are rendered as OneImage.Svg renders documents (no scripts, no network). A blurred `text-shadow` of a colour glyph is not drawn.
