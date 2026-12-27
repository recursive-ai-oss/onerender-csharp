# Text service (`OneRender.Text`)

The service inline layout calls to turn computed font properties and text into shaped glyphs. It is independent of the box and
fragment trees; layout reaches it through `IFontProvider` (`OneRender.Layout`), and `TextFontProvider` is the engine's
implementation. OneFont does the shaping, bidi, line-break opportunities and grapheme segmentation; this layer adds CSS font
matching, `@font-face`, per-character fallback, a shaped-run cache and metrics.

```
ComputedValues ─▶ TextFontProvider ─▶ FontRequest ─▶ FontCatalog.Resolve ─▶ ResolvedFontList (per-char fallback)
                        │                                                        │
                        └──────── Shape(text) ─▶ TextShaper (bounded cache) ◀────┘ ─▶ ShapedText
```

## What layout calls

| Call | Does | Frame cost |
|---|---|---|
| `IFontProvider.Resolve(in style)` | Font matching (CSS Fonts 4 §5.2) for the style's family list, weight, style and stretch. | 0 B after first use of the style |
| `IFontProvider.Shape(text, in style, rtl)` | Shapes one bidi-level run with fallback; returns a cached `ShapedText`. | 0 B on a cache hit |
| `IFontProvider.GetMetrics(in style)` | `FontMetricsInfo` of the primary face at `font-size`. | 0 B |
| `TextFontProvider.Shaper.ShapeInto(run, text, request, rtl)` | Reshapes into a retained `ShapedText` buffer (no cache). | 0 B once the buffer has grown |
| `TextAnalysis` | `GetBidiRuns` (UAX #9), `GetVisualOrder`, `GetLineBreakOpportunities` (UAX #14), `GetGraphemeStarts`. | caller-provided buffers |
| `IFontProvider.Catalog` | Add fonts (`AddFont`), `@font-face` rules (`AddFontFace`), generic mapping, resolver, system-font provider, diagnostics. | document path |

Providers, catalogs and shapers are single-thread objects. The happy path is `OneRender.Image.FontProviders`:
`CreateDefault(resolver, systemFonts)` builds a `TextFontProvider` with the packaged faces and their aliases
(`DefaultFonts.TryResolveFamily`) registered, and `ForCurrentThread()` returns one cached per thread. `HtmlRender.ToImage`,
`HtmlPage` callers, `GeometryProbe` and the WPT and geometry tools use it. Page `@font-face` rules are added to
`provider.Catalog` via `FontFaceRule.FromNode` or `FontFaceRule.Create`. Adding a face invalidates resolved lists
(`FontCatalog.Version` increments), and cached runs for stale lists are no longer returned.

## Matching

- Family list in order. A generic keyword resolves through `SetGenericFamily` if the host set one, otherwise through the aliases
  (with `DefaultFonts`: `sans-serif`, `system-ui` and `ui-sans-serif` → Liberation Sans, `serif` → Liberation Serif,
  `monospace` → Liberation Mono). Names are compared ASCII case-insensitively and go through the aliases first (Arial,
  Helvetica, Times New Roman, Courier New, Calibri, Cambria).
- Within a family, CSS Fonts 4 §5.2: stretch first, then style, then weight, using the spec's search directions
  (weight 400/500 special cases, lighter below / heavier above the target).
- After the request's list come the default faces: sans-serif, serif, monospace, then other registered families.
- Synthetic bold applies when the request weight is at least 600 and the chosen face's heaviest weight is under 600; synthetic
  italic slants by 14° (or the requested oblique angle) when the chosen face is upright. Both obey `font-synthesis` and are
  reported as flags on `ResolvedFace` for paint; the text service never alters glyph outlines or advances.
- `local()` consults only the host's `ISystemFontProvider` (off by default); it never sees the registered faces.
- Installed faces may sit in a font collection (`.ttc`/`.otc`): `SystemFontFace.FaceIndex` selects the face, and the same index applies when `local()` finds the face. The size and table limits are the ones a single font gets. Collections stay invalid as `url()` web fonts.
- Fallback for a character no listed family covers asks `ISystemFontProvider.FindFallback(codePoint, language, weight, style)` with the request's language tag (null when none), weight and style. Its default calls the two-argument method, whose default calls the one-argument one. The face gets synthetic bold or italic and variation axis values as a listed face would, unless it is a colour font. The "no face" memo is keyed by (code point, language, weight, style).
- SVG text is matched by the SVG engine, which sees only the files it is given. For characters outside ASCII that the packaged fonts lack, and for emoji, the backend asks the same provider (`FindColorEmojiFace`, `FindFallback`) and adds up to 6 files; the painter passes the provider on with the display list and the image store. Inline SVG with such characters also gets the opt-in packages.
- A generic keyword or well-known name maps through `IFontFamilyAliases` to a target family; the target is looked up as an `@font-face` family, then a registered family, then an installed family.
- Computed-value conversion (`TextFontProvider.GetRequest`): a `font-size` of 0 or less becomes 0.001 px, weight is clamped to
  1–1000. The request cache holds 4096 distinct font property sets and is cleared when full.

## First available font, `ex`, `ch`, `ic`

The first available font of a style (CSS Fonts 4 §5.1) is the first listed family with a usable face whose `unicode-range`
includes U+0020; a family limited to other characters is skipped even when listed first. The default faces after the author's list
do not count in this pass. If no listed family qualifies, the old rule applies: the first family with a space glyph, else with any
usable face. `PrimaryFace` and the strut metrics use it.

The style computer asks the font provider for that face's metrics once per computed style, right after `font-family`, `font-size`,
`font-weight`, `font-style` and `font-stretch` are known, and resolves `ex` (x-height), `ch` (advance of "0") and `ic` (advance of
U+6C34) from them (CSS Values 4 §6.1.1). Where the face lacks the measure, the spec's fallbacks apply: 0.5 em for `ex` and `ch`, 1 em
for `ic`. `font-size` itself is computed in the parent's font, so its `ex` and `ch` use the parent's face. The font set must be
complete before styles are computed (the page registers `@font-face` rules first); when faces change later, every style is
computed again. A page built without a font provider uses the fallbacks.

`rex`, `rcap`, `rch` and `ric` (CSS Values 4 §6.1.2) use the root element's font, not the element's: after the root's style is computed
its face gives the four ratios, which every later style receives (`LengthContext.RootExRatio`, `RootCapRatio`, `RootChRatio`,
`RootIcRatio`), so `10rch` is the same length in a monospace span as in the root. The root's own `rex` uses its own font. A style cached
under a different root x-height ratio is recomputed.

`white-space` is a shorthand of `white-space-collapse` and `text-wrap-mode` (CSS Text 4 §3.1, with `white-space-trim` accepted and
ignored); OneHtml expands it, and both longhands inherit, so a child of `white-space: pre` keeps preserved newlines and no wrapping.

## Variable fonts

A face with variation axes (`fvar`) is shaped, measured, drawn and embedded at the **instance** the used font properties choose
(CSS Fonts 4 §2.2 to §2.4, §7.1, §7.2). `ResolvedFace.At(size)` returns it; a shaped segment's `Face` is already the instance, so
`ShapedText`, glyph runs and the display list carry the instance's `FontFace` and every consumer sees its outlines and advances.
The axis values, in order, each applied only where the face has the axis (an unknown tag is ignored, a value is clamped to the axis range):

1. `wght` = `font-weight`, clamped first to the `@font-face` `font-weight` range, then to the axis. A rule with no range is one weight (400), so such a face stays at 400 and bold is synthesized as for a static face.
2. `wdth` = `font-stretch` (a percentage), clamped to the rule's `font-stretch` range.
3. `ital` = 1 for `font-style: italic` on a rule that says `font-style: normal`. When the face has no `ital` axis but has `slnt`, italic sets `slnt` = -14. `oblique <angle>` sets `slnt` = -angle (a CSS angle leans right, the axis stores it negated), clamped to the rule's `oblique` range. A rule that itself says `italic` or `oblique` is already that face and keeps its default slant. Synthetic italic is dropped when an axis provided the slant.
4. `opsz` = the used font size in CSS px when `font-optical-sizing` is `auto` (the initial value), clamped to the axis; `none` leaves the axis at its default.
5. `font-variation-settings` last: each `"tag" value` pair sets that axis, later pairs win, and a value for `opsz` stops the automatic size. Invalid values (a tag that is not four printable ASCII characters, a missing or non-numeric value, more than 64 pairs) drop the declaration.

Synthetic bold stays tied to the rule's `font-weight` range: bold is faked only when the request is at least 600 and the range ends below 600, so a face with a range up to 900 never gets synthetic bold on top of its real 900 instance.

Instances are made once per distinct axis values (shared by every request that lands on them) and looked up afterwards without allocating; a size that maps to an `opsz` already seen reuses its instance, and sizes beyond the axis range share one. Matching ignores size, so the resolved list is shared across sizes and the instance is picked per size when the run is shaped. `FaceKey` (display list 1.3) includes the axis coordinates of a non-default instance, so a host's glyph atlas keeps the instances apart; the key of a static face and of a default instance is unchanged. `.Pdf` embeds each instance as its own static TrueType font program (glyphs, advances and header written from the instance; no `fvar`/`gvar`), so extracted text and `/ToUnicode` are unchanged; CFF2 instances are not embeddable and raise the "no embeddable outlines" diagnostic. A font the host registers through `AddFont` keeps the single weight it was registered with, so only `@font-face` rules open a face's weight range. COLR v1 and `avar` 2 are not supported.

## `@font-face`

`FontFaceRule` carries `font-family`, `src`, `font-weight`/`-style`/`-stretch` (ranges, with `auto` = 400 / normal / 100%;
reversed ranges are swapped), `unicode-range` and `font-display` (recorded only: there is no clock-driven swap).
`src` entries are tried in order: `url()` through the host's `IFontResourceResolver` (the engine never fetches; `data:` URLs
are decoded in place), `local()` through the system provider, `format()`/`tech()` filtering (unknown formats, colour, AAT and
palette tech are skipped; `variations` is accepted, see Variable fonts). Faces load lazily the first time a
character needs them. A face outside its `unicode-range` is skipped for that character. Failures become diagnostics, never
exceptions.

**In a document.** `HtmlPage.Create` removes the `@font-face` faces left by an earlier document from the provider's catalog, then walks the document's style sheets (top level, `@media`, `@supports` and `@layer` blocks that apply) and adds every rule. Font files are fetched through the page's `StylesheetBytes` lookup, the same host callback as style sheets, so a relative `src` resolves against the sheet's address. `HtmlRender`, `HtmlRenderSeam` and the WPT runner get this through `HtmlPage`. Faces load lazily during layout, so a font that first appears in a later incremental change is not loaded by it.

**A change to the rules.** When a script adds, edits or removes rules, the faces of the rules that did not change are kept, loaded files and all. The text set in a family whose faces changed is laid out and painted again; other layout is kept. A family that stands behind every list (a registered family or a generic default) reaches all text.

**A file that is not there yet.** When the lookup returns null, the host may answer true from `HtmlPageOptions.FontPending` (or `IFontResourceResolver.IsPending`): the face then has the status loading, its remaining sources wait with it, and text is set in the next family of the list. `InteractivePage.FontArrived` asks every waiting face again.

**Block period** (CSS Fonts 4 section 4.9). By default a waiting face's text is painted in the fallback at once. A host that shows pages can
hold it back: it sets `HtmlPageOptions.FontBlocking` (or implements `IFontResourceResolver.IsBlocking`), which is given the file's address
and the rule's `font-display` and answers true while the block period lasts. The engine has no clock, so the host does the timing, from when
it began the download:

| `font-display` | Block period to use |
|---|---|
| `block`, `auto` | 3 s |
| `fallback`, `optional` | 100 ms or less |
| `swap` | none; the engine does not ask |

When an answer turns false, the host calls `InteractivePage.FontBlockEnded` (one call for any number of fonts) and paints again. It lays
nothing out. When the file arrives, during the period or after it, the host calls `FontArrived` as before.

While a period lasts:

- the text is laid out in the fallback, so it takes its space, can be selected, hit and measured, and is in copied text and accessibility;
- its glyphs, their shadows, emphasis marks and ellipsis are not painted; text decorations, backgrounds, borders and highlights are;
- only characters that the waiting face would draw are held back: those in its `unicode-range` that no earlier face in `font-family` draws.
  Browsers differ here: some hold back the whole of a text whose font list is waiting;
- in inline SVG, all the text of a picture that names a waiting family is hidden, decorations included.

Only `InteractivePage` (and the documents nested in it) asks. PDF and image rendering of documents paints all text. Paint with the page's own
font provider (`Page.Options.Fonts`) in `PaintOptions.Fonts`.

`FontLoader.Load(bytes, limits)` reads TrueType/OpenType, WOFF (zlib) and WOFF2 (Brotli, with the glyf/loca and hmtx
transforms). `FontLimits` bounds input size (32 MiB), decoded size (64 MiB) and table count (256) before anything is
allocated. Runtimes without a native Brotli (browser WebAssembly) report WOFF2 as `UnsupportedFormat` with a message.

## Fallback and diagnostics

`ResolvedFontList.Select(codePoint)` walks the list (cluster-aware: a base character and its combining marks stay in one face
where one face covers the cluster). Private-use characters skip the generic and default faces. A character no face covers
is shaped as the primary face's `.notdef` (glyph 0, so its advance is kept) and records a `TextDiagnostic` of kind missing glyph whose `Package` names the opt-in
package that would cover it (`RecursiveAI.OneRender.Fonts.Noto.<Script>`, `.Fonts.Cjk`, `.Fonts.Emoji`; the table is
`FontPackages`). Backends never draw glyph 0: the raster and the PDF writer skip it, and the PDF keeps the text in `/ToUnicode` and
`/ActualText`. The PDF writer also reports it as `DiagnosticKind.MissingGlyph` in the result's `Diagnostics`, once per covering package and once per uncovered character. `TextDiagnostics` keeps 512 entries and counts the rest in `Dropped`. Canonical-equivalence matching
(Fonts 4 §5.4's normalization step) is not done.

## Opt-in fonts packages

The default fonts cover Latin, Greek, Cyrillic and (through Liberation) most of Hebrew. Every other script comes from a package
that ships unmodified upstream release files; `FontPackages` names the package for a missing character, and the table below is
kept equal to it by a test (`OneRender.FontPackageTests`).

| Package | Fonts (release) | Covers |
|---|---|---|
| `RecursiveAI.OneRender.Fonts.Noto.<Script>` | Noto Sans `<Script>` Regular and Bold where the release has a Bold (`unhinted/ttf` files; Noto Serif Tibetan, the only Tibetan family published) | Armenian, Hebrew, Arabic, Syriac, Thaana, Nko, Devanagari, Bengali, Gurmukhi, Gujarati, Oriya, Tamil, Telugu, Kannada, Malayalam, Sinhala, Thai, Lao, Tibetan, Myanmar, Georgian, Ethiopic, Cherokee, Khmer, Mongolian, Balinese, Javanese; `Symbols` (Noto Sans Symbols and Symbols 2), `Math` (Noto Sans Math) |
| `RecursiveAI.OneRender.Fonts.Cjk` | Noto Sans CJK 2.004, the Regular and Bold `.ttc` collections | Chinese, Japanese, Korean; families `Noto Sans CJK JP`, `KR`, `SC`, `TC`, `HK` (collection faces 0 to 4) |
| `RecursiveAI.OneRender.Fonts.Emoji` | Noto Color Emoji 2.051, `NotoColorEmoji_WindowsCompatible.ttf` | color emoji, ZWJ sequences, flags |

Source URLs, release tags and SHA-256 hashes are in each package's `fonts/MANIFEST.tsv`; `tools/fonts/optional_fonts.py`
fetches, lays out and verifies them. The Sans families are shipped in the two weights `font-weight` matching needs (400 and 700);
the other weights of a release, the hinted and variable builds, the UI and Serif variants and the Mono CJK faces are left out to keep
each package small (the largest, CJK, is about 40 MB; Noto Serif CJK would add more than 100 MB and is not shipped). The CJK
collections are used as published: all five regional faces are registered from the same bytes, so `font-family: "Noto Sans CJK SC"`
selects the Simplified Chinese forms. The engine does not choose a region from `lang`; without a family name the Japanese face is the
fallback. The emoji file is the upstream build with color bitmaps (`CBDT`/`CBLC`, PNG) and an empty `glyf` table, which every
TrueType reader accepts; the `NotoColorEmoji.ttf` build without `glyf` is refused by OneFont, and the COLRv1 build needs vector paint
graphs that no backend draws.

**Registration.** Each package has a static class (`NotoArabicFonts`, `CjkFonts`, `EmojiFonts`) with `Package` (the faces,
`FaceIndex` for collections, the licence and manifest streams) and `Register()`. An application that references the package registers
it at start-up: the package's build files add a module initializer to the application that calls `Register()` (no reflection, safe
for NativeAOT and trimming). `OptionalFonts.Packages` lists the registered packages in a fixed order (text scripts by package id,
then emoji), whatever the registration order. `FontProviders.CreateDefault` registers their faces after the default fonts, so they are
fallback faces: they supply only characters the listed families and the default fonts lack, and a missing-glyph diagnostic for their
script goes away. After the opt-in faces, `CreateDefault` registers the fallback-only faces of the base package
(`DefaultFonts.FallbackFaces`: Noto Sans Symbols 2, which covers stars, arrows, dingbats and similar symbols). No family name,
alias or generic family selects them, and they are not added again when `RecursiveAI.OneRender.Fonts.Noto.Symbols` (which ships the
same file) is referenced. `ForCurrentThread()` starts a new provider when a package is registered later. A host with its own
`FontCatalog` reads `OptionalFonts.Packages` (or one `Package`) and adds the faces itself.

**Color bitmap glyphs.** `ColorBitmapGlyphs.TryGet` reads a glyph's PNG and metrics from `CBLC`/`CBDT` (strike with the most pixels
per em that has the glyph; index formats 1 and 3, image formats 17 and 18; anything else is no glyph). `.Image` draws each glyph as
its bitmap, scaled by `font-size / ppem`, placed by the bearings, ignoring `color`; a blurred text shadow of such a run is not drawn.
`.Pdf` writes the run's text invisibly (so it stays selectable and extractable, with `/ToUnicode`/`/ActualText` as for any run) and
draws the bitmaps as images over it. COLR (v0 or v1), sbix and SVG-in-OpenType glyphs are not drawn.

**PDF/UA and complex scripts.** OnePdf writes the text of a cluster that shaping split into several glyphs (Arabic letters with dots,
Indic conjuncts, Thai marks) as `/ActualText` and gives each of its character codes a `/ToUnicode` entry (ISO 14289-1 7.21.7), so
extraction returns the source text and such pages pass veraPDF's PDF/UA-1 check (`tools/pdf/run-verapdf-fonts.sh`).

## `ShapedText`

Glyphs are in **visual (display) order**, in CSS px, **y down** from the baseline origin, advances unrounded (rounding policy is
decided against the Chrome differential).

- `GlyphIds`, `X`, `Y`, `Advances`, `GlyphClusters` (per glyph: UTF-16 offset of its cluster in `Text`), `Width`, `Size`,
  `RightToLeft`.
- `Clusters`: `GlyphCluster` records (text range, glyph range, advance, missing flag) that tile the text; line breaking cuts runs
  at cluster boundaries.
- `Segments`: maximal glyph ranges in one face (`ResolvedFace` with its synthetic bold/italic flags). The display list's glyph run
  item takes one segment: the OneFont `FontFace`, glyph ids, positions, source text and cluster map.
- `MissingGlyphCount`, `FirstMissingGlyph`.

Kerning and common ligatures are on by default; `FontFeatureSettings` carries `font-kerning`, `font-variant-*` subsets and
`font-feature-settings` tags. Text over `TextShaper.MaxRunLength` (1 Mi code units) throws `ArgumentException`.

**Cache.** `TextShaper` keeps a 4-way set-associative table (default 4096 entries, LRU within a set) keyed on text, matched
list, size and direction; texts up to 2048 code units are cached. A hit returns the same `ShapedText` object (do not modify it).
`ClearCache` empties it.

## Metrics

`FontMetricsInfo` (px at the requested size): ascent, descent, line gap (the horizontal header; the OS/2 typographic metrics when the font sets
USE_TYPO_METRICS or has no header values; the Windows metrics as the last resort), x-height, cap-height, underline and strikethrough position and thickness, zero advance, and the
`size-adjust`/`ascent-override`/`descent-override`/`line-gap-override` descriptors of an `@font-face` face applied. Values are
not rounded. `font-size-adjust` is computed by layout from `XHeight`, `CapHeight` and `ZeroAdvance`.

## text-overflow

`text-overflow: clip | ellipsis | <string>` (CSS Overflow 3 §3, one value) is applied by the painter, per line, so layout, scroll extents and
hit tests keep the full text. It acts on a line of a block container whose `overflow-x` is not `visible` (lines of an anonymous block
belong to the element that made it) when the line's items (text runs and atomic inlines, in flow) pass the content box's inline-end edge:

- The string is U+2026, or `...` when no face has the character, or the declared string. It is shaped in the block's style and
  drawn in the block's colour; the block's own text decoration runs under it.
- Room for it is made from the inline-end side: a text run keeps the glyph clusters that end before `edge - width` (a prefix going
  left to right, a suffix going right to left); an atomic inline that crosses that line is not painted. The ellipsis starts where the
  kept content ends.
- The first character (cluster) or atomic inline of a line is never removed: it stays and is clipped by the box, and the ellipsis
  follows it, outside the clip when there is no room (CSS Overflow 3 §3.1).
- The kept run's source text is the kept characters only, so a PDF extracts what is visible plus the ellipsis.
- The ellipsis is placed for the unscrolled line and moves with the content when the box scrolls. [Chrome 156 draws it at the box edge
  in the same place until the text end scrolls into view; not matched.]
- Chrome 156 (black-box probe) ignores a `<string>` value and keeps the previous value; the engine follows the specification. The
  two-value form is not supported (invalid, dropped).
- A page with such a box repaints in full (the incremental paint paths are not used), because the cut depends on the whole line.

## text-fit

`text-fit` (CSS Text 5 section 1.1) scales the text of a line after it is broken. The factor is (scalable width + remaining room) /
scalable width, where the scalable width is the text, its percentage spacing and `text-autospace`; atomic inlines, box edges, `text-indent`
and spacing given as a length keep their size, and so do font-relative lengths, including a percentage `line-height`. `line-height: normal`
or a number follows the used size, as do the strut and the inline boxes. With `consistent` all lines take the smallest factor of the lines
that hold something to scale. The specification leaves decorations open: a block's underline is placed and sized from the used size of the
text, except that with a factor per line a line of a given thickness stays where the computed size puts it. A block with a float beside it, or an initial letter, is not
fitted. The factor is at most 10000.

## Limits and determinism

Hostile font data fails with a status and detail, at the `FontLimits` above. A fuzz target (`fuzz/`, target `fontdata`) drives
the loader, descriptor parser, matching, fallback and shaping. Nothing in the service reads a clock, the file system or the
network; the same fonts and inputs give the same runs on every platform.

## Hyphenation, small capitals and positions

- **`hyphens: auto`** uses `PatternHyphenator.BuiltIn` unless the host sets `TextFontProvider.Hyphenator`. The text's language (the nearest `lang`) picks the patterns: American English for every `en` tag but `en-GB`, `en-AU`, `en-NZ`, `en-IE`, `en-IN` and `en-ZA` (British), and Afrikaans, Albanian, Belarusian, Bulgarian, Danish, Dutch, Estonian, French, Galician, Georgian, German (all `de` tags, 1996 spelling), Italian, Latin, Lithuanian, Polish, Portuguese, Slovak, Slovenian, Spanish, Turkmen, Ukrainian and Welsh. Text with no language, or in another one, is not hyphenated. The patterns are the hyph-utf8 files whose licence allows shipping them (MIT, BSD, Unlicense; see `THIRD-PARTY-NOTICES.md`), converted by `tools/gen/gen_hyphenation.py`. The fewest letters before and after a hyphen are those of the source file, raised for German, Spanish, Italian and Ukrainian (suffix 3, 3, 4, 3) where that makes the break points equal those a browser's dictionaries give for a list of test words. Not shipped, because their only licences are LPPL or GPL: Russian, Swedish, Czech, Greek, Hungarian, Turkish, Catalan, Croatian, Armenian, Indonesian, Irish, Serbian and Macedonian.
- **Small capitals** are drawn from the font's `smcp` glyphs when it has them, otherwise synthesized: lowercase letters as capitals at 0.7 of the size (`all-small-caps`: every character of the run, spaces and punctuation included, at 0.7). `unicase` draws the capitals at 0.7 and leaves lowercase alone. `font-synthesis-small-caps: none` stops the synthesis.
- **`font-variant-position`** applies the font's `subs` or `sups` glyphs. When the font lacks one for some character of the run, the whole run is synthesized from the ordinary glyphs at 0.7 of the size, raised 0.35 em or lowered 0.14 em (CSS Fonts 4, font-variant-position; `font-synthesis-position: none` turns it off). Chrome does not synthesize; this is a deliberate difference.
