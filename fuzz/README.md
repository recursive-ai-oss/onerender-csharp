# Fuzzing

`fuzz/OneRender.Fuzz` holds the fuzz targets; SharpFuzz instruments `OneRender.dll` and libFuzzer drives it.

| Target | Input | Surface |
|---|---|---|
| `displaylist` | a mode byte and display list edit commands | the retained display list, patching and the raster backend |
| `grid` | random grid pages built from the bytes: templates, areas, placements, alignment, subgrids, absolutely positioned children | grid layout end to end; boxes stay finite and non-negative |
| `flow` | random flow pages: nested blocks, inline boxes and text with floats, clear, negative margins, sizes and limits, positioning, overflow, white space modes, text transforms, line breaks, font sizes and families | block and inline layout end to end; boxes stay finite and non-negative |
| `table` | random table pages built from the bytes: HTML tables and `display: table-*` boxes mixed (anonymous table objects), column groups and columns with huge spans, captions, header and footer groups, fixed, percentage and auto widths, separate and collapsing borders with conflicts, collapsed rows and columns, vertical alignment, nested tables | table layout end to end; boxes stay finite and non-negative |
| `effects` | random pages whose boxes carry transforms, perspective, filters, backdrop filters, clip paths, masks, blend modes and inline svg, with valid, extreme and malformed values (and raw bytes as a value) | the effect value parsers, scope nesting in the painter and the rasterizer's layers, masks and filters; the render must finish |
| `incremental` | the bytes choose a random styled-node page and up to 48 edits (declarations, states, text, inserts, removals, bursts of several inserts and removals before one flush, moves, viewport changes, including transforms, filters, clip paths, masks and blending); a bit of the first byte picks the profile that mostly inserts and removes, so freed node slots are reused all the time, another the profile that makes style values no row holds and sweeps the style table after every flush; after each flush the tree must hold exactly the reachable nodes and every removed node's handle must be stale | incremental restyle, box patching, subtree reuse in layout and the retained display list: after every edit the page must equal a page built from scratch |
| `paged` | random paged documents built from the bytes: `@page` rules with sizes, margins, selectors and margin boxes whose content uses counters, strings, targets and leaders, named pages, every kind of forced and avoided break, tables with repeated headers and footers, `box-decoration-break`, reversed counters, `display: contents` | pagination, page layers and generated content end to end; page count bounded, geometry finite, only typed exceptions |
| `svgref` | a page whose inline svg names elements of another svg and of a second file by use and url(), with references and the file built from the bytes, some of them forming cycles | the reference scan and the copying of named elements into a drawing; bounded work, the render must finish |
| `pdf` | the `displaylist` inputs, plus page size, margins and profile bytes | display list to PDF: pages of hostile sizes, every item kind, tags, islands; the file must reopen with OnePdf or the write must fail with the typed exception |
| `fontdata` | a mode byte, then a font file, `@font-face` descriptor text plus a font, CSS property text, or a `data:` URL payload | font loading (TrueType, OpenType, WOFF, WOFF2 with the glyf and hmtx transforms), `@font-face` and font property parsing, matching, fallback, shaping, the shaped-run cache; the clusters must tile the text and the segments the glyphs |
| `colorglyphs` | a u16 glyph id, a u16 length, that many bytes of `CBLC`, then the rest as `CBDT` (seeds: the emoji font real tables) | the color bitmap glyph reader (strikes, index subtables of formats 1 and 3, image formats 17 and 18): a returned bitmap lies inside the data table with positive sizes; nothing escapes |
| `colorsbix`, `colorsvg`, `colorcolr` | a u16 glyph id then an `sbix` or `SVG ` table; or a u16 length, a `COLR` table and a `CPAL` table spliced into a small font and drawn through the engine (seeds: the test colour fonts) | the sbix strike and image reader, the SVG document index, and the COLR v0/v1 reader and paint graph lowering: a returned bitmap or document lies inside its table; nothing escapes |
| `colormorx` | an AAT `morx` table (any bytes), spliced into a small font with no GSUB; text of flags, families, keycaps and skin tones is shaped through the engine (seeds: ligature, chain, noncontextual, rearrangement and insertion tables of the test font) | how the engine takes the shaped result of a `morx` face (OneFont reads the table): the clusters must tile the text and no table may make the run unbounded; nothing escapes |

Nothing may escape the library on hostile input except an `ArgumentException` for text over the shaper's limit. Any other exception, a failed invariant, a hang (`-timeout`) or a memory blow-up (`-rss_limit_mb`) is a finding.

## Running

    export ONERENDER_FUZZ_TOOLS=/path/to/tools   # holds fuzz/libfuzzer-dotnet and sharpfuzz/sharpfuzz
    export ONERENDER_FUZZ_WORK=/path/to/workdir  # builds, corpora, findings; must be outside the checkout
    fuzz/run.sh fontdata 600                     # fuzz for 10 minutes
    fuzz/run.sh replay fontdata some-input...    # run saved inputs once, without libFuzzer

`run.sh` builds the harness in release mode into `$ONERENDER_FUZZ_WORK/bin`, writes seeds (the committed web fonts and sample descriptors) into `$ONERENDER_FUZZ_WORK/corpus/fontdata/`, instruments `OneRender.dll` and runs libFuzzer. Findings land in `$ONERENDER_FUZZ_WORK/findings/fontdata/`.

The tools: `libfuzzer-dotnet` is the C++ host from the SharpFuzz project (`clang++ -fsanitize=fuzzer`); `sharpfuzz` is `dotnet tool install SharpFuzz.CommandLine --tool-path <dir>/sharpfuzz`. Run one fuzz process at a time.

## Other targets

`fuzz/OneRender.Fuzz.Values` holds the style value and layout targets: `values`, `tree`, `html`, `layout`, `inline`, `positioning`, `paint`, `flex`, `fragmentation` and `motion` (see its README). Its seeds, including the inputs that were once findings, are committed in `fuzz/OneRender.Fuzz.Values/seeds/<target>/`.

## In CI and on a worker

`fuzz/ci.sh <target> [seconds]` is the one entry for both harnesses (`fuzz/ci.sh --list` prints all 20 targets). It installs the tools once under `$ONERENDER_FUZZ_HOME` (default `~/onerender/fuzz`; Linux x64, because the libFuzzer driver is a Linux x64 binary), replays the committed inputs of the target without libFuzzer, runs libFuzzer on the seeds plus a growing corpus, and prints one line: target, seconds, replay and search times, new inputs tried, executions, coverage features, findings. The saved corpus is replayed first under its own limit (`FUZZ_REPLAY_LIMIT`, 300 s by default; over it the run fails) and the given time starts after it, so a large corpus does not use it up (`bounded.sh`). A finding or a non-zero exit fails the script and leaves the input under `$ONERENDER_FUZZ_HOME/work/`. The CI workflow runs every target for two minutes in its own job; a longer campaign is `fuzz/ci.sh <target> 900` under `nice` and `taskset`, one process at a time per core.

## Findings

Minimize the input, save it under `testdata/fuzz/` (under 1 MB, from our own or redistributable files) and add a test that feeds it and asserts a typed result. Name the file `<target>-<what>.bin` for the main harness (`ci.sh` replays it on every run), or put it in the target's `seeds/` folder for the values harness.
