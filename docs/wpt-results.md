# WPT reftest runner and results

`tools/OneRender.WptRunner` runs the [web-platform-tests](https://github.com/web-platform-tests/wpt) reftests of the modules listed in `tools/wpt/modules.json` and records per-module pass rates. Layout and paint work is gated on those rates. The runner renders through `OneRender.Image.HtmlRender.ToImage` (the call `HtmlRenderSeam.Render(html, uri, width, height, resources)` wraps, which stays for other harnesses), which runs the whole pipeline: parse, cascade, box tree, layout, paint, rasterize.

## Results at 1.7.0

Measured on the 1.7.0 release line at WPT commit `ffc4686d117de150daf1287809302e3edea82dc6`, every test judged by this runner (`tools/OneRender.WptRunner`) under the environment below: 800x600, device scale factor 1, classic scrollbars, the package fonts plus Ahem (and the CJK package) for both renderers, the same comparator for both. Chrome for Testing 156.0.8078.47 was run headless through the same runner (`tools/wpt/run-full.sh chrome`, flags below, a private fontconfig limited to the same font files); it does not depend on the engine commit.

**Whole `css/` tree.** The 1.7.0 gate run passes **19,052** tests. In a side-by-side run of the same tree under the same judge (21,016 runnable tests, less the 109 documented WPT bugs in `testdata/wpt-results/exclusions.tsv`, so 20,907): OneRender **91.35%** (19,098), Chrome 156 **86.69%** (18,124). Counting the excluded tests as failures: 90.88% against 86.24%. The two engine counts (19,052 and 19,098) come from separate runs of the same engine; tests that time out under machine load account for the gap. Each test is judged against a reference drawn by the same engine, so a feature the pinned Chrome does not ship (for example grid-lanes, 933 tests, and line-clamp, 212) fails for Chrome and can pass for the engine; Chrome passes 1,356 tests the engine fails, mostly fragmentation (css-break 255), flexbox (144), css-text (111), transforms (101) and multicol (70).

**Runnable reftests of 30 core modules, print reftests included** (14,119 tests): OneRender **86.26%** (12,179), Chrome 156 **85.08%** (12,012). Screen reftests only (13,825): 86.48% against 85.23%. Chrome had 11 screenshot timeouts under load and the engine 1 rasterizer error; all count as failures.

Where Chrome leads: CSS2 as a whole (five parts pooled, 3,752 tests: 97.87% against 95.23%), and css2-flow, css2-floats, css2-positioning, css-animations, css-borders, css-break, css-color, css-flexbox, css-fonts, css-masking, css-multicol, css-position, css-tables, css-text, css-transforms, css-values and filter-effects. The engine leads in css2-tables, css2-generated, compositing, css-backgrounds, css-grid, css-images, css-inline, css-lists, css-overflow, css-page, css-text-decor and css-ui; css-transitions is level.

| Module | Runnable | OneRender 1.7.0 | Chrome 156 |
|---|---:|---:|---:|
| css2 (five parts pooled) | 3752 | 95.23% (3573) | 97.87% (3672) |
| css2-flow | 2211 | 95.84% (2119) | 98.15% (2170) |
| css2-floats | 311 | 88.75% (276) | 95.82% (298) |
| css2-positioning | 620 | 94.84% (588) | 99.68% (618) |
| css2-tables | 250 | 95.60% (239) | 94.80% (237) |
| css2-generated | 360 | 97.50% (351) | 96.94% (349) |
| compositing | 52 | 88.46% (46) | 82.69% (43) |
| css-animations | 16 | 87.50% (14) | 93.75% (15) |
| css-backgrounds | 615 | 85.37% (525) | 81.79% (503) |
| css-borders | 94 | 72.34% (68) | 88.30% (83) |
| css-break | 1104 | 70.20% (775) | 89.95% (993) |
| css-color | 296 | 84.46% (250) | 96.96% (287) |
| css-flexbox | 954 | 82.39% (786) | 95.60% (912) |
| css-fonts | 339 | 74.34% (252) | 82.89% (281) |
| css-grid | 1574 | 94.09% (1481) | 51.27% (807) |
| css-images | 411 | 86.62% (356) | 77.13% (317) |
| css-inline | 166 | 94.58% (157) | 81.93% (136) |
| css-lists | 147 | 98.64% (145) | 51.02% (75) |
| css-masking | 285 | 82.81% (236) | 95.44% (272) |
| css-multicol | 403 | 77.92% (314) | 98.26% (396) |
| css-overflow | 506 | 83.40% (422) | 46.25% (234) |
| css-page | 217 | 76.96% (167) | 74.65% (162) |
| css-position | 124 | 98.39% (122) | 99.19% (123) |
| css-tables | 138 | 81.88% (113) | 94.20% (130) |
| css-text | 1384 | 79.48% (1100) | 85.33% (1181) |
| css-text-decor | 284 | 78.52% (223) | 63.38% (180) |
| css-transforms | 708 | 84.46% (598) | 98.87% (700) |
| css-transitions | 1 | 100.00% (1) | 100.00% (1) |
| css-ui | 112 | 92.86% (104) | 90.18% (101) |
| css-values | 169 | 89.94% (152) | 95.27% (161) |
| filter-effects | 268 | 74.25% (199) | 92.16% (247) |
| **All 30 modules (pooled)** | 14119 | **86.26%** (12179) | **85.08%** (12012) |

## The environment both renderers are judged in

WPT's own assumptions (its "Test Assumptions" and "Reftests" pages) are reproduced for the engine and for the pinned Chrome alike:

- **Window:** 800 by 600 CSS px, device scale factor 1, scrollbars shown ("a window ... *including* scroll-bars if present"; "the device is interactive and uses scroll bars"). The engine runs `ScrollbarMode.Classic`; Chrome is told `Emulation.setScrollbarsHidden(false)`, because headless Chrome hides them by default. `--scrollbars hidden` gives the old behaviour for both.
- **Page:** opaque white canvas, initial `color` black, no user style sheet, no minimum font size, medium text 16 px.
- **Fonts:** WPT expects `fonts/Ahem.ttf` installed as a system font, so tests may write `font-family: Ahem` without an `@font-face`. The engine gets it through the public `ISystemFontProvider` (`tools/OneRender.WptRunner/WptSystemFonts.cs`: the package fonts plus Ahem, Ahem never a fallback); Chrome gets it through a private fontconfig file (`tools/wpt/wpt-fontconfig.sh`) listing exactly the package font files and Ahem, with the same generic-family mapping as the fonts package (`tools/geomdiff/scripts/fontconfig.sh`). Both therefore resolve every family from identical bytes. No other WPT font is an installed font: the rest of `fonts/` is loaded by tests as web fonts.
- **CJK fonts:** a WPT machine has CJK fonts installed, so tests with Japanese, Chinese or Korean text compare real glyphs. Both renderers get the Noto Sans CJK collections shipped by `RecursiveAI.OneRender.Fonts.Cjk` (the engine registers the package; Chrome's fontconfig file lists the same files). Without them both sides drew the same missing-glyph boxes, which passed by accident.
- **The suite's server rules** (`WptServerRules`, used by the Chrome file server and by the engine's resource loader): files named `*.sub.*` get `{{host}}`, `{{hosts[alt][]}}`, `{{ports[..][..]}}`, `{{domains[..]}}`, `{{location[..]}}` and `{{uuid()}}` replaced; `?pipe=header(name,value)|status(code)` sets response headers and status; a `<file>.headers` file supplies the response headers of `<file>` (for example a `Content-Type` charset). The alternate host `hosts[alt]` is `localhost`, a second origin that reaches the same files; `trickle`, `delay` and `slice` pipes are not implemented. The engine's loader serves every host from the same checkout and does no cross-origin checks, so tests that need `cross-origin()` or `integrity()` request modifiers to refuse a load fail until the engine implements them.
- **Print:** before Chrome prints a page, every `@font-face` declared in the document is loaded, because page margin boxes use fonts no element on the screen page names and the browser would otherwise print before they arrive.
- **Chrome flags:** `--headless=new --no-sandbox --disable-gpu --force-device-scale-factor=1 --font-render-hinting=none --disable-lcd-text --disable-extensions`, no experimental web platform features (the stable behaviour is what is judged). The screenshot waits for `load`, for web fonts, and for two identical consecutive frames. A failure is judged again one at a time (`run-full.sh rerun`), since a loaded machine now and then draws before a late font or image arrives; a pass on the rerun counts.
- **Not used by any CSS test** and therefore not implemented: the `viewport-size` and `device-pixel-ratio` metas (WPT supports them; no file under `css/` carries them).

## Which files are tests

Taken from WPT's own manifest rules (`tools/manifest/sourcefile.py` at the pinned commit), so the denominator is what WPT itself runs:

- Under `resources`, `support`, `tools`, `css/common` and `css/CSS2/archive`: never a test.
- A name with a `ref` or `notref` segment (`x-ref.html`, `ref-1.html`, `x_notref.xht`) or a `reference` directory marks a reference file, not a test, even when it links references of its own. A `-manual` or `-visual` type flag is not an automated test. A test whose `<meta name=flags>` contains `animated`, `font`, `history`, `interact`, `paged`, `speech` or `userstyle` is a CSS manual test. These are listed as skipped with a `WPT: ...` reason; `--include-manual` runs the flagged ones anyway.
- A reference may be `about:blank`, rendered as the empty white page; an `href` is stripped of surrounding whitespace first.
- **Script:** a test needs scripting, and is skipped, when it or any reference has a script element of a JavaScript type (data blocks such as `type=application/json` do not count), an inline event handler attribute (`onload=`), or the `reftest-wait` class on the root. `testharness.js` files are not reftests. The engine has no JavaScript, so a test whose scripts do not affect its rendering is still skipped. The skip buckets of the current run are in `testdata/wpt-results/<commit>/report/rates.md`.

## Reftest rules implemented

From the WPT reftest documentation:

- The page is rendered in an 800x600 viewport. A test and its reference are compared pixel for pixel.
- A test may link several references with `<link rel=match>` and `<link rel=mismatch>`. It passes when at least one match reference matches and every mismatch reference differs.
- A match reference that links references of its own continues a chain, which must also hold. Chains do not continue through a mismatch reference, and a reference already being checked up the chain counts as holding.
- `<meta name=fuzzy content="[ref:]maxDifference=a[-b];totalPixels=c[-d]">`, names optional. The maximum difference is the largest per-channel (R, G, B) absolute difference; the pixel count is the number of pixels differing in any of those channels. A single number n means exactly n, a range is inclusive, and a `ref:` prefix limits the allowance to that reference. Without fuzzy the images must be identical. Images of different sizes never match.

## Print reftests

A file whose name ends in `-print` right before the extension and any `.tentative`-style flags (`bar-print.html`, `bar-print.tentative.html`; not `bar-print-001.html`), or any file under a directory named `print`, is a print reftest (WPT's file-name rules). Both the test and its references are paginated and compared page by page:

- Page size 12.7 cm by 7.62 cm (480 by 288 CSS px) with 12.7 mm (48 px) margins, unless the document's own `@page` rules say otherwise.
- The comparison is the ordinary one (`match`/`mismatch`, chains, fuzzy), applied to each page separately; the fuzzy allowance is per page. A `match` needs the same number of pages and every page equal; a `mismatch` holds when the page counts differ or any page differs. Page images of different sizes never match.
- `<meta name=reftest-pages content="range">` limits the comparison to those pages (1-based, `-2,4,6,7,9-`). As in WPT, a range belongs to the document that declares it: an unprefixed range selects pages of the test itself, `ref.html:range` selects pages of that reference, and a document without an entry is compared on every page.
- A test is `blank` when every compared page of the test is blank.
- **onerender:** `PagedDocument.Create` with the print-reftest default page, each page drawn as its page layer (page background and margin boxes) under the page's slice of the content, over white. All pages' content is rasterized in one surface, so a document wider than 16,384 px of side-by-side pages (about 34 pages of this size) fails with an error.
- **Chrome:** `Page.printToPDF` with the same defaults (`preferCSSPageSize`, backgrounds on), then poppler's `pdftoppm -r 96 -aaVector no` to bitmaps (a PDF rasterizer, not a layout engine; it must be on the PATH). PDF rasterization puts a content edge that falls between device pixels on one side or the other, so Chrome sometimes fails a test whose geometry matches exactly (a 1 px row at a page top); that is the calibration's noise floor for print.

`ONERENDER_WPT_TRACE=1` writes the stack of a rendering error to stderr.

## Judging another renderer

The comparator can judge any renderer whose output is a set of PNG files, so two renderers are compared by the same rules:

```
dotnet run --project tools/OneRender.WptRunner -- list --wpt <checkout> [--module <ids>] [--screen-only] > files.txt
# the renderer draws every file in files.txt at 800x600 and writes <wpt-path>.png under a directory;
# on failure it writes <wpt-path>.err holding the reason instead
dotnet run --project tools/OneRender.WptRunner -- run --wpt <checkout> --renderer images --images <dir> --name <name> --renderer-version <text> --out <results>
```

`list` prints every runnable test and every reference reachable from it, one WPT-relative path per line; `--screen-only` leaves out print reftests. The `images` renderer applies the same match and mismatch rules, chains, fuzzy allowances and blank rule as the others; transparent pixels count as white. Pages of a print reftest are read from `<wpt-path>.p1.png`, `.p2.png`, and so on; a renderer that does not paginate leaves them out and the test fails with the reason from its `.err` file or "no pages". A missing image fails with "no image". The results go to `<results>/<commit>/<name>/` in the format below, with `<name>` as the renderer name.

## Outcomes

| Outcome | Meaning |
|---|---|
| `pass` | The comparison holds and the test image has painted content. |
| `fail` | The comparison does not hold, or rendering threw (reason `error: ...`). |
| `blank` | The comparison holds but the test image is a single flat colour of nothing: fully transparent or opaque white throughout. A renderer that draws nothing therefore never passes. Some real tests ("passes if nothing red is visible") also land here, for every renderer, Chrome included. |
| `skipped` | The runner cannot run the test; the reason is recorded. |

Skip reasons: `testharness.js test`, `script-dependent` (script in the test or any reference), `reftest-wait (needs script)`, `WPT: reference file, not a test`, `WPT: manual test (flag <f>)`, `WPT: manual|visual test`, `print reftest (paged output)` (only for a renderer that cannot paginate; both renderers here can), `reference file missing: <path>`.

Rate = pass / (total - skipped), or 0 when nothing was runnable. The module files and `summary.md` keep `blank` apart (as above). The `report` below counts a blank as a pass when the reference renderer (Chrome) is blank on that test too: WPT passes a test whose correct rendering is empty, and a renderer that draws nothing still cannot pass a test Chrome paints. Floors and the rates in this document are the `report` rates.

## Exclusions

`testdata/wpt-results/exclusions.tsv` lists the only tests that are left out of the rates: tests shown to be wrong against the specification. Columns, tab separated, `#` for comments: the WPT path, the spec and clause, and the reason in one line (the arithmetic or the reference value that contradicts the clause). `report` reads it (`--exclusions <file>`, that path by default), takes each listed test out of its module's total, passes and failures for every renderer, so it also leaves the denominator, and writes the rows that matched to `excluded.tsv` beside `rates.md`. A row with a missing column is an error. "Not implemented" and "hard" are never reasons; "the reference renderer fails it too" is not evidence either.

## Module list

`tools/wpt/modules.json` maps each module id to WPT directories, in two sets. **core** is the original thirty modules (their ids and directories never change, so old numbers stay comparable); **css** is every other directory under `css/` that holds a reftest, one module each (`css-writing-modes`, `css-sizing`, `motion`, `selectors`, `css2-fonts`, ...; `css/motion` and `css/css-motion-path` are both there: `motion` and `css-motion-path` is absent because the latter has no reftest at this commit), plus `css2-root` for the files directly in `css/CSS2` (a directory written `<dir>/.` means its own files only). `tools/wpt/gen-modules.py <checkout>` regenerates the css set. The core modules: module ids are the `css/` directory names, except CSS 2 which is split:

| Module | Directories under `css/` |
|---|---|
| css2-flow | CSS2/normal-flow, box-display, box, margin-padding-clear, linebox, visudet, visuren, text, bidi-text |
| css2-floats | CSS2/floats, floats-clear |
| css2-positioning | CSS2/positioning, abspos, zindex, stacking-context, zorder, visufx |
| css2-tables | CSS2/tables |
| css2-generated | CSS2/generate, generated-content, lists |
| css-flexbox, css-grid, css-tables, css-position, css-backgrounds, css-borders, css-values, css-color, css-fonts, css-text, css-inline, css-overflow, css-transforms, css-transitions, css-animations, css-break, css-page, css-multicol, css-ui, css-lists, css-images, css-text-decor | the directory of the same name |

A test is a `.html`, `.htm`, `.xht`, `.xhtml` or `.svg` file under those directories that links a reference or loads testharness.js, subject to the rules above.

## Running everything: `tools/wpt/run-full.sh`

One resumable script, run from a node job (the paths below are on the worker, under `$ONERENDER_HOME`, default `~/onerender`):

```
tools/wpt/run-full.sh setup        # fetch the pinned WPT and Chrome, build the runner
SET=core tools/wpt/run-full.sh onerender   # the engine over a set (core | css | all); stops starting modules after BUDGET_MIN (18) and exits 3
SET=core tools/wpt/run-full.sh chrome      # the same through Chrome (rarely rerun); exits 3 the same way
SET=core tools/wpt/run-full.sh rerun       # judge Chrome's failures again, one at a time (ONLY=<file of test ids> to narrow)
tools/wpt/run-full.sh report               # rates.md/.tsv and fail-<renderer>.tsv under <results>/<commit>/report/
```

A stage that exits 3 has modules left: run the same command again; finished modules are kept (a module's file is written only when it is complete). The engine over all 95 modules takes about two minutes on 8 cores; Chrome over the 30 core modules about 17 minutes, over the css set about 20 (`--parallel 6`). `TAG` names the results directory, `MODULES` picks modules, `EXTRA` passes more runner arguments.

Failure classification (`tools/wpt/classify.py`, `tools/wpt/chrome-rules.tsv`): the failures of the report are classed `harness`, `chrome-unshipped`, `wpt-bug`, `chrome-bug`, `rasterization noise` or `other`. `OneRender.WptRunner probe --decl-file <file>` asks the pinned Chrome `CSS.supports` for every declaration the failing tests use; a test whose own style uses a declaration Chrome rejects is `chrome-unshipped`, with that declaration as the evidence. Small anti-aliasing differences (largest channel difference 64 or less over at most 100 pixels, or a faint print edge) are noise. The rules file decides everything else it names, each with a spec clause; what no rule covers is `other` with the directory as the note.

## Fetching and running by hand

```
tools/wpt/fetch-wpt.sh            # pinned commit in tools/wpt/WPT_COMMIT -> $ONERENDER_CACHE/wpt/<commit>/ (default ~/onerender/cache)
tools/wpt/fetch-chrome.sh         # Chrome for Testing 156.0.8078.47, SHA-256 checked -> $ONERENDER_CACHE/chrome/156.0.8078.47/
dotnet build tools/OneRender.WptRunner -c Release
R=<artifacts>/bin/OneRender.WptRunner/release/OneRender.WptRunner.dll
W=~/onerender/cache/wpt/$(cat tools/wpt/WPT_COMMIT)

dotnet $R run --wpt $W --renderer onerender --out testdata/wpt-results                       # whole module list, engine seam (seconds)
dotnet $R run --wpt $W --renderer chrome --sample 400 --parallel 6 --out testdata/wpt-results   # Chrome calibration sample
dotnet $R run --wpt $W --renderer onerender --module css-flexbox                             # one module, console only
dotnet $R run --wpt $W --renderer onerender --module css-flexbox --filter /abspos/           # a subset by path
dotnet $R run --wpt $W --renderer onerender --test css/css-flexbox/abspos/abspos-autopos-htb-ltr.html --dump dumps   # one test, PNGs of every image
```

Run from the repository root (the default module file is `tools/wpt/modules.json`; `--modules` overrides). Without `--out` nothing is written. `--sample n` takes every Nth test in path order so a module has at most about n tests; the stride is recorded in the results.

Chrome mode serves the checkout over loopback HTTP, drives headless Chrome over the DevTools protocol (one tab per `--parallel`), waits for load and web fonts, and takes the first screenshot that equals the one before it. It is a black box used to check the runner, never an engine input. `--fonts <dir>` restricts Chrome to the fonts in a directory through a private fontconfig file.

## XHTML tests

Files ending in `.xht` or `.xhtml` are XML documents in the suite, and many of them (and most of the references of CSS2) write their stylesheet as `<style><![CDATA[ ... ]]></style>`. The engine's front end is an HTML parser, which reads that as a broken selector and drops the first rule, so those pages used to render without their style and tests compared two blank pages. The runner therefore rewrites these files before handing them to the engine (`tools/OneRender.WptRunner/XhtmlSource.cs`):

- CDATA sections become their character data (XML 1.0 §2.7): verbatim inside `style` and `script`, escaped text elsewhere.
- An empty-element tag on a non-void element (`<div/>`, `<td />`) becomes a start and an end tag (XML 1.0 §3.1), since HTML ignores the slash and would nest what follows.
- The XML declaration and other processing instructions are dropped.

This is **not a conforming XML parser**: nothing is checked for well-formedness, there is no namespace processing, no DTD entity declarations, and no XML tree building (an XML document gets no implicit `html`, `head`, `body` or `tbody`; the HTML parser still adds them). Documents that depend on those differences can still pass or fail for the wrong reason. The rewrite lives in the harness, not the engine; `HtmlRender` and `HtmlPage` take HTML only.

## Results layout

```
testdata/wpt-results/<wpt-commit>/<renderer>/<module>.json   one per module
testdata/wpt-results/<wpt-commit>/<renderer>/summary.json     table of all module files in the directory
testdata/wpt-results/<wpt-commit>/<renderer>/summary.md       the same as a table, plus the most common failure and skip reasons
```

`<renderer>` is `onerender` (the engine through the seam) or `chrome`. The directory `stub` holds the zero baseline from before the engine could draw. Re-running a subset into the same directory rewrites those module files and regenerates the summaries from all files present. Module files list tests in ordinal path order so runs diff cleanly.

Module file, `formatVersion` 1:

```json
{
  "formatVersion": 1,
  "wptCommit": "<40 hex>",
  "renderer": "onerender|chrome",
  "rendererVersion": "Chrome/156.0.8078.47",
  "module": "css-flexbox",
  "discovered": 1398,
  "sampleStride": 1,
  "counts": { "total": 1398, "pass": 0, "fail": 0, "blank": 952, "skipped": 446 },
  "rate": "0.0000",
  "pass": ["css/css-flexbox/a.html"],
  "blank": ["css/css-flexbox/b.html"],
  "fail": { "css/css-flexbox/c.html": "== c-ref.html differs (max 255, 733 px)" },
  "skipped": { "css/css-flexbox/d.html": "testharness.js test" }
}
```

- `discovered` is the module's test count before sampling; `total` is how many were run (equal unless `sampleStride` > 1).
- Test ids are WPT-relative paths.
- Failure reasons: `== <ref> differs (max <largest channel difference>, <n> px)`, `!= <ref> identical`, `error: <exception>: <message>`.
- `rate` is a string with four decimals.

Floors are set against `<module>.json` of the `onerender` renderer: a floor is a minimum `pass` count or `rate`. Changing `formatVersion` means a new number, never a silent change.

## Calibration against Chrome

Chrome for Testing 156.0.8078.47 in the environment above, the whole of every module (no sampling), is the comparator's calibration: where Chrome fails, the reason is Chrome, the test, or the machine, not the runner. Numbers are in `testdata/wpt-results/<commit>/report/rates.md`; the failures, one line each with a class, in `testdata/wpt-results/<commit>/chrome-failures.tsv`.

At the pinned commit: the 30 core modules have 20,445 discovered tests, 14,119 runnable; Chrome passes 11,832 (83.80%), the engine 8,317 (58.91%). The whole `css/` tree (95 modules) has 33,062 discovered, 21,016 runnable; Chrome 86.0%, the engine 54.7%. About a third of the discovered tests are not reftests at all (`testharness.js`), a further 2,500 need scripting, and a few dozen are references by name or CSS manual tests.

Chrome's 2,287 failures in the core modules (2,933 in the whole tree), by class: `chrome-unshipped` 1,272 (grid-lanes 842, line-clamp and block-ellipsis 223, `counter-reset: reversed()`, `text-decoration-inset`, `word-space-transform`, `cross-fade()` and other declarations the pinned Chrome rejects; the evidence is `chrome-css-supports.tsv`), `chrome-bug` 127 (control characters drawn invisibly; object-fit ignored for SVG in `embed` and `object`), `rasterization noise` 116 (anti-aliasing or PDF-rasterizer edge differences), `harness` 15 (hyphenation dictionaries Chrome for Testing does not have; not fixable), `wpt-bug` 1 (`css/CSS2/text/letter-spacing-080.xht`: its reference expects 96 px where 6em of a 20 px font is 120 px), and `other` 756 (not yet adjudicated; each row names its directory). A rerun of the failures other than `chrome-unshipped`, one at a time, passed 9 of 1,025: Chrome's noise under load is under 1%.

Chrome and the engine moved in two ways when the harness was corrected, so the new numbers are not comparable with the old ones test for test:

- **Chrome** previously ran with the worker's installed fonts and hidden scrollbars; it now runs with exactly the package fonts plus Ahem and visible scrollbars, and the denominator is WPT's (references and manual tests out, `about:blank` references and references with stray whitespace in, quirks and media files fetched).
- **The engine**, same commit (0ac06ef) with the old runner against the new runner, over the 28 floored core modules: 20 modules hold or rise and 8 fall; the changes are accounted for below. A test that WPT does not run as a reftest left the denominator (css2-flow 37, css2-floats 3, css-backgrounds 2, css-tables 2, css-transforms 4, css-flexbox 1, css-fonts 1, css-ui 1, filter-effects 1: all of them passing tests, so those rates fall a little). Classic scrollbars cost about 30 tests (css-grid 10, css-text 6, css-flexbox 4, css-multicol 4, css-values 3, css-break 1, css2-positioning 1; the same run with hidden bars loses none of them): they are engine gaps in `ScrollbarMode.Classic` that the old hidden-bars harness could not see; `SCROLLBARS=hidden` restores the old judgement for comparison. Ahem as an installed font and the other fixes gained 10.
- **Floors** (recorded at earlier engine states): under the corrected harness css2-floats 0.7814 (3 passing tests left the denominator), css2-positioning 0.7871 (1, scrollbars), css2-generated 0.8361 (an `about:blank` reference is now run and fails), css-multicol 0.4640 (4, scrollbars), css-grid 0.3380 (10, scrollbars), css-values 0.5917 (3, scrollbars) sit below their recorded floors; css-text-decor (0.2782 against 0.2947) and css-fonts (0.4395 against 0.4794) were already below at the measured commit with the old runner (0.2737 and 0.4412). Every other floored module holds or rises.

## Adjudicating Chrome's failures

`testdata/wpt-results/<commit>/chrome-adjudication.tsv` gives every test the pinned Chrome fails a verdict, written by `tools/wpt/adjudicate.py` from `chrome-failures.tsv`, a Chrome run with the runner fixes, the engine's failures and `tools/wpt/adjudication-rules.tsv`:

- `a`: the test or its reference is wrong against the spec (also a row of `exclusions.tsv`, with the clause and the arithmetic);
- `b`: Chrome has a bug or has not shipped the feature, so the engine still has to pass the test;
- `c`: the runner judged Chrome unfairly; the runner is fixed and Chrome now passes.

`basis` says how firm a row is: `rule` and `previous` were decided by looking at the test and Chrome's output (or by `CSS.supports`), `pixels` means Chrome paints the test's failure colour, `bulk` means grouped by module with the cause not established per test. `tools/wpt/dump-tests.sh` and `tools/wpt/contact-sheet.py` render a test list through both renderers and lay test, reference and both outputs side by side.
