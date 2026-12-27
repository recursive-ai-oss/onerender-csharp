# Phone captures

Compares how the engine draws unstyled form controls with how Chrome for Android draws them, at the same size and device pixel ratio.

- `emulator.sh [seconds]` boots a Pixel 6 emulator (API 35, Google Play image, so Chrome is installed) with a private AVD, adb key and adb server, and keeps it up; run it in the foreground. `ANDROID_HOME` names the SDK.
- `capture.sh <page.html>...` and `capture-all.sh` serve this folder to the emulator, open each page in Chrome, and write the page's screen shots (one viewport each, `<page>-<n>.png` with the scroll offset in `<page>-<n>.y`) and every control's box and computed style (`<page>.json`) to `.cache/out/`. `FOCUS=#id TAG=-name` focuses an element first.
- `ours.sh <page.html>...` renders the pages with the engine (`THEME=android` or `desktop`) at 412 x 1164 CSS px, ratio 2.625, into `.cache/ours/`.
- `side.py <page> <n> <out.png>` puts an emulator screen shot beside the same rows of the engine's render.
- `ios.sh <page.html>...` opens the pages in Safari in an iOS simulator (needs Xcode) and screenshots them in both appearances; `controls-low*.html` are the lower half of the controls pages.
- `devtest.sh <test class>...` builds the test project and runs the named classes.

`controls.html` and `controls-dark.html` hold one of every control in the states that matter (value, placeholder, disabled, checked, indeterminate).
