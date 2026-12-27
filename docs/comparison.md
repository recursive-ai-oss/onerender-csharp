# How OneRender compares

## Against headless Chrome, Puppeteer and Playwright

Chrome is the reference: OneRender's layout is checked against it ([geometry-differential.md](geometry-differential.md), [wpt-results.md](wpt-results.md)). Choose Chrome when the page needs JavaScript, network access or the newest platform features. Choose OneRender when you produce the HTML yourself and want a library in your process: no browser install, no child process to start, supervise or restart, and the same pixels and PDF bytes on every machine because the fonts are bundled.

The page in the README is [`img/page/hero.html`](img/page/hero.html). `hero-onerender.png` came from `HtmlRender.ToImage`, `hero-chrome.png` from Chrome for Testing 156 with `--headless=new --screenshot`, both with the bundled font files (`tools/shot/run.sh` produces the pair).

## Timing

One Linux machine, four cores, .NET 10, Release build. Indicative, not a benchmark gate.

| | OneRender (warm, in process) | Chrome 156 (one launch) |
|---|---|---|
| Statement template to PDF (`testdata/templates/statement`) | 117 ms median of 7 | about 410 ms (five launches: 398 to 422 ms) |
| README page to PNG, 640×460 | 31 ms median of 30 | about 380 ms (five launches: 359 to 395 ms) |

The Chrome numbers are the wall time of a whole `chrome --headless` process, including start-up, which is what a program that shells out pays per document. A long-lived Puppeteer session avoids most of the start-up, so the gap there is smaller. The OneRender numbers exclude the first call, which pays JIT time. PDF sizes differ (OneRender 58 KB, Chrome 361 KB for the statement) because the two embed fonts differently.

## Against wkhtmltopdf and commercial HTML-to-PDF libraries

wkhtmltopdf wraps an old WebKit that has no CSS grid, and it is no longer maintained. Commercial libraries are in-process like OneRender; the differences to check are the licence, whether tagged PDF/UA output is included (it is here), and how well your own documents render. Render a few of them both ways before deciding.

## Known gap seen while comparing

An `<svg width="100%" height="56" viewBox="0 0 400 56" preserveAspectRatio="none">` is laid out at a different height than in Chrome. The README page uses fixed `width` and `height` instead.

## Web Platform Tests

The Web Platform Tests (WPT) are the suite browser vendors use to check CSS and HTML behaviour; its reftests render a page and a reference and compare the pixels. On the CSS tests, judged by one runner, OneRender passes 91.35% of the runnable tests against Chrome 156's 86.69%. The references are drawn by the engine under test, which favours it, and Chrome passes 1,356 tests the engine fails, mostly in fragmentation, flexbox, text and transforms. Per-module table: [wpt-results.md](wpt-results.md).
