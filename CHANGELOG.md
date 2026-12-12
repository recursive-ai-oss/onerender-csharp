# Changelog

All notable changes are listed here. The format follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/) and versions follow [Semantic Versioning](https://semver.org/).

## [Unreleased]

### Added

- A full paint of text costs less per glyph: a glyph run is checked, copied and hashed in single passes over the glyph arrays (two mixing steps' worth of work per glyph instead of four, text hashed four units at a time), and a glyph's advance for the bounds comes from a small table instead of the font's lookup. A full repaint of a 15000-line textarea (750,000 glyphs) takes about two thirds of the time it did. Item content hashes have new values; they are only compared with each other, and every run still hashes its glyphs, positions, clusters and text.
- Needs OneFont 1.10.0-preview.1 (short strings shape 2.5 to 5 times faster once warm) and OneHtml 1.10.0-preview.11.
- A full paint of text no longer tests every glyph of a run for a control character to draw: a run whose text has none (almost every run) skips that loop. `tests/OneRender.Tests/FlexNowrapItemTests` and `testdata/flex-nowrap` pin a `white-space: nowrap` flex item beside a growing control (ten shapes, with Chrome's capture of the page): the item keeps one line and its max-content width, as in Chrome.
- A keystroke in a long preformatted textarea no longer reads the whole text: the box's text is compared with the one laid out last time, and only the hard lines around the change are collected, shaped and laid out (`pre`, `pre-wrap`, `pre-line`, `break-spaces`), the fragments of the others being copied. A keystroke at 15000 lines falls from about 10 ms to about 4 ms and at 3000 lines from 3.2 ms to 0.9 ms (Enter and paste of lines too; their repaint is still a full one).
- A long text run (over 1024 characters, as in a long `<input>` value) is shaped in pieces that end where the text says (after a break opportunity, or after a space where nothing breaks), not at fixed distances, so an edit leaves the shaped pieces after it in the cache: a keystroke in a 20000-character input falls from about 10.5 ms to about 3.3 ms of layout. A run with no break opportunity and no space is still cut by distance.
- Folder picks (`webkitdirectory`; `docs/forms.md`): `FileChooserRequest.Directory` tells the host the input wants a folder, `InteractivePage.ChooseFiles` keeps every file given for such an input whether or not it has `multiple`, and `HostFile` takes a `relativePath` (`HostFile.RelativePath`, what `File.webkitRelativePath` reports; checked on construction) which a submitted form carries as the file's name. Ordinary picks are unchanged.
- Typing in a long `white-space: pre-line` textarea costs about the edited line like `pre` and `pre-wrap` do: the earlier layout is reused when the source offsets before the edit are the same and the ones after it are a constant distance away, which collapsed spaces no longer prevent.
- Typing in a long textarea costs about the edited line (a `pre` or `pre-wrap` paragraph of 48 or more hard lines in one text box): the layout keeps, per hard line, where its fragments are, and after an edit lays out only the hard lines that changed and copies the fragments before and after them (moved by the height and text-length difference), so a keystroke at 3000 lines falls from about 50 ms of layout to about 3 ms and at 15000 lines from about 270 ms to about 9 ms. A caret or character typed in the textarea rewrites only the edited line's items in the retained list (repaint 22 ms to under 1 ms at both sizes), and a page with buttons, inputs or a textarea no longer paints in full on every change: only changes to such a control's own box do. Pasting a line or pressing Enter changes the number of items and paints the list in full.
- Editing one paragraph of a long page costs about that paragraph: a block that is not a formatting context root and holds only inline content takes its lines from the earlier layout when its frame is the same and nothing floats beside or inside it, as a root's children already could. A keystroke in 8000 `contenteditable` paragraphs falls from 360-430 ms to about 25 ms of layout.
- A `contenteditable` host's caret blink, a typed letter and a caret move inside one line rewrite the retained list in place and damage only the caret or the edited line (a keystroke's repaint at 8000 paragraphs falls from 22 ms to under 1 ms); a move to another text, a selection that changes the lines it covers and a composition still paint in full. The caret is an item in both blink phases (transparent in the off one).
- `FragmentTree` keeps border, padding, scrollable overflow and out-of-flow containing blocks in side tables for the fragments that have them (text and line fragments mostly have none): the fragment tree of 20000 flex rows falls from 3950 to 2900 bytes per row.
- `InteractionOptions.IdleTrimMs` and `InteractivePage.NextIdleTrimTime`: a page that stays unchanged for that many milliseconds frees what only quickens its next update from inside `Advance` (default 0, off). On a 20,000-row list the steady state after a relayout falls from 24.1 KB to 13.0 KB per row, and on 8,000 paragraphs from 27.1 KB to 16.3 KB; the first change afterwards is laid out and painted in full.
- `InteractivePage.TrimMemory()` and `RetainedDisplayList.TrimMemory()`: free what the next update would reuse (the records, the spare fragment tree and the inline workers' tables of the reusing layout; the painter's working arrays; the hit-test index; the list the next frame is built into). Nothing shown changes; the next layout and paint are full ones. After a first relayout a 20000-row page held 24.7 KB per row, a third of it spare; trimming brings it to 16.7 KB per row. The layout records are also allocated 12% over the box count instead of 50%.
- Host-set `env()` values (`docs/media-environment.md`): `HtmlPageOptions.Environment` (also `HtmlRenderOptions` and `PagedOptions`) for the first style, layout and paint and for frames, `InteractivePage.SetEnvironment` and `InteractivePage.Environment` to change them in place (only the elements reading `env()` are restyled; no relayout for a page without it), for safe-area insets, keyboard insets and the title bar area. Boxes match Chrome 155 with emulated safe-area insets. Needs OneHtml 1.10.0-preview.7.
- Column scroll markers (CSS Multicol 2 `::column::scroll-marker`; `docs/scroll-controls.md`): a multicol scroll container with a marker group gets one marker per column fragment, which scrolls its column to the start, and `:target-current` marks the current column (nearest to the scroll position with the ends spread, as Chrome 155). A marker that was activated, or an element's marker that was focused, stays the current one until the container is scrolled any other way.
- Dialog `beforetoggle` and `toggle` (`docs/dialogs.md`): `ShowModal`, the new `ShowDialog` (`dialog.show()`), `CloseDialog`, `RequestCloseDialog`, Escape, `method=dialog` submissions and the dialog invoker commands fire them as Chrome 155 does, with `close` ordered after `toggle` (before it for Escape).
- Invoker commands (HTML §4.10.6; `docs/forms.md`): a `button` with `command` and `commandfor` runs `show-modal`, `close`, `request-close`, `show-popover`, `hide-popover`, `toggle-popover` or a custom `--name` command on the element it names, after a cancelable `CommandEvent` (`Command`, `Source`) at that element; the dialog commands need a dialog, `close` and `request-close` pass the button's `value` as the return value, and a button that submits or resets a form runs none, all as probed in Chrome 149. A press on a button whose command toggles a popover does not light-dismiss it. New: `CommandEvent`, `InteractivePage.RequestCloseDialog`.
- `InputDevices` (`PointerKinds`, `Mouse`, `Touch`, `MouseAndTouch`), `HtmlPageOptions.InputDevices` and `InteractivePage.SetInputDevices`: the host's pointing devices as a set for `any-pointer` and `any-hover` (Media Queries 4 §5.3, §5.4). The resize handle follows whether any device is fine. The cascade and `matchMedia` see the whole set (OneHtml 1.10 `MediaFeatures.AnyPointers`), so a mouse and a touchscreen match both `(any-pointer: fine)` and `(any-pointer: coarse)` (`docs/media-environment.md`).
- Scroll buttons and scroll markers (CSS Overflow 5 section 3; `docs/scroll-controls.md`): `::scroll-marker-group` is generated before or after its container as `scroll-marker-group` says and holds a `::scroll-marker` for every element under the container whose marker rule gives it content; `::scroll-button()` boxes take the native button look of an `input type=color`, and `:disabled` follows the scroll position (a button is disabled when its container cannot scroll that way), `:target-current` marks the marker of the first scroll target at least half visible (Chrome 156's choice, measured). A click on a button scrolls the container one page (87.5% of the scrollport, whole pixels) toward it, a click on a marker brings its element to the start; Tab visits a container's markers, the container and its enabled buttons in tree order, and Enter (or Space on release) activates the focused one. A hit on any of these reports the element it was made for. Pages with a marker group are built again for in-place edits. Matches Chrome 156's captures of the three scroll-controls cases pixel for pixel (one pixel apart when scrolled) and its 87, 174, 87, 80 offsets for the clicks.
- Scroll controls, finished (`docs/scroll-controls.md`): `InteractivePage.GetScrollControls(element)` lists a container's buttons (role `button`, named by their content, `Disabled` at the scroll limit), its marker group (`navigation`) and markers (`link`, named by their content, `Current`) for an accessibility tree, and `PerformScrollControl` presses one; a focused button draws the user agent's focus ring (and the container draws none while a part has focus, a marker draws none, as Chrome 155 shows); the links of an element with `scroll-target-group: auto` match `:target-current` when the element they name is the current target of its container. Tab order is Chrome's: markers, enabled buttons, then the container.
- A scroll that changes `:disabled` or `:target-current` (or a focus move between buttons) restyles just the affected parts in place instead of building the page again; a state that changes what a part generates still builds it. Every way of scrolling (a key, a click, the wheel, `ScrollTo` and the other scroll calls) brings the states up to date in the same call, and an input call reports `Relaid` when it did, so a host that repaints on the call's outcome sees them without waiting for the next input.
- `HtmlPageOptions.ResizeHandles` (default true): false draws no resize handle on a text area or a box with `resize` and starts no drag, for a host whose platform shows none. iOS Safari (iPhone simulator, iOS 27) draws none on either, where Chrome for Android draws a small one.
- `DisplayItem.GetFilterElementId(index)`: the `id` of the SVG `<filter>` element a `filter: url(#id)` step of a display list names, so a consumer can tell the element without parsing the markup.
- Dialogs and popovers as a script runtime drives them (HTML §4.11.4, §6.12): `InteractivePage.ShowModal` (focus moves to the `autofocus` element, else the first focusable descendant, else the dialog, and goes back when it closes), `CloseDialog` and `GetReturnValue`, `ShowPopover`, `HidePopover` and `TogglePopover` with `beforetoggle` (cancelable when it opens) and `toggle` (`ToggleEvent`), `IsPopoverShowing` and `IsModalElement`. Escape asks the newest modal dialog to `cancel` and then closes it, or hides the newest auto popover; a press and release outside the open auto popovers light-dismisses them (those the click is inside, or on the invoker of, stay); a `popovertarget` button shows, hides or toggles its popover on a click no listener canceled; a form with `method=dialog` (or a submitter's `formmethod`) closes its dialog with the submitter's value and fires no `formdata`. `toggle` and `close` are queued like a browser's tasks: `DispatchQueuedEvents` runs them (`Advance` does too), and moves the hover to what now lies under a still pointer.
- `ColorGlyphBitmaps.TryRasterize(face, glyphId, pixelsPerEm, foreground, paletteIndex)`: a colour glyph as pixels for every storage: `CBDT`, `sbix`, `SVG ` and now `COLR` layers (version 0) and paint graphs (version 1), so a host that draws glyphs on its own surface (a canvas, say) needs no second COLR renderer. A `COLR` glyph goes through the code that paints page text and the pixels match it at the same size. The three-argument overload is unchanged.
- The mouse wheel over an open playback speed list scrolls the list.
- `KeyInput.TextFollows`: a host that reports a typed letter as a key event and then a separate text event (Win32, Wayland, X11) marks the key. It fires `keydown` and `keypress` with `isComposing` false and the page's `preventDefault` honored, edits nothing itself, and the following `InsertText` inserts the character (one `beforeinput` and `input`); a cancelled key makes that text a no-op. A host no longer needs to mark ordinary typing as composing.
- Animated GIF and animated WebP play (`docs/animated-images.md`). `ImageStore` shows each frame under a handle of its own, with the delays as written (a delay of 20 ms or less shows for 100 ms, as in Chrome), the loop count of the NETSCAPE2.0 block or the ANIM chunk (a GIF without one plays once) and a finished animation resting on its last frame. `InteractivePage.Advance` moves them with the page clock and answers `Animated | Relaid` only when a frame changed, so a page repaints per frame change and never otherwise. An image that is not in the viewport waits, and picks up where it stopped. New: `IImageSource.AdvanceAnimatedImages` and `NoteImageVisibility` (default members), `InteractivePage.NextImageFrameTime`, `InteractivePage.AnimationsPaused`; `IsAnimating` is true while an animated image on screen is unfinished. `prefers-reduced-motion` does not stop images, as in browsers.
- What can take focus inside a `canvas`'s fallback content is focusable and in the tab order though nothing in it is rendered (HTML §4.12.5), so a script can focus it and the keyboard reaches it. Animated images inside `iframe`, `object` and `embed` documents play with the page clock; GIF disposal (restore to background, restore to previous) and transparent pixels are checked against Chrome frame by frame.
- Media controls of a video, measured on Chrome 156: Tab walks play, volume, mute, full screen, overflow and ends on the timeline (audio keeps the timeline second); the focus ring around a button is square, inset by a pixel from the button's cell and cut off by the row of buttons; the volume pill and the circle behind a hovered or focused button use Chrome's translucent dark, and the mute button on the open pill barely changes it; the speed list opens with the current rate as its first visible row.
- A descendant of a `canvas` that author styles hide (`display: none` on it or an ancestor, `visibility: hidden`) is not focusable, as for any element.
- The width of date, time, month, datetime-local and week inputs follows Chrome's within a pixel at 12, 13.33, 16 and 20 px in Liberation Sans and Carlito (it was up to 2.4 px wide in Carlito): the edit area is the widest text rounded up to a whole pixel, the year of the calendar types keeps room for six digits unless `min` and `max` both bound it, the indicator is the font size plus 4 px (a time's 1.05 times it plus 6), and the space before AM or PM is the narrow no-break space of the locale's pattern, as drawn. The old fit that grew with the font size is gone.
- A host with no fine pointer (`MediaFeatures.AnyPointer` is `Coarse` or `None`, as on a phone) keeps the resize handle of a `textarea` or a box with `resize`, and a finger drags it. Chrome for Android on an API 35 emulator paints a handle and resizes by touch (an earlier change that dropped both was checked against desktop Chrome with touch emulation, which keeps its desktop paint); its glyph is smaller than the desktop one (4 device pixels across at a device pixel ratio of 2.625), which this does not draw yet.
- A touch contact grabs a resize handle from a 31 CSS px square in the box's corner (a mouse still uses 15 px), as Chrome does with a touch screen next to a mouse, and the drag follows the finger without scrolling, selecting or reaching the page's pointer and touch listeners.
- Find in page: `InteractivePage.FindText(query, FindOptions)` finds text across inline elements (not across blocks or line breaks) and in `input` and `textarea` values, highlights every match yellow and the active one orange with black text as the browser's find does, selects the active match, and scrolls it to the middle of the viewport when it is out of view. `FindNext`, `FindCount`, `FindActiveIndex`, `FindMatches` (`FindMatch`) and `ClearFind` complete it; the highlights follow edits to the document. See `docs/find.md`.
- Hyphenation patterns for 24 more languages (`PatternHyphenator.BuiltIn`, the default of `hyphens: auto`): British English, Afrikaans, Albanian, Belarusian, Bulgarian, Danish, Dutch, Estonian, French, Galician, Georgian, German, Italian, Latin, Lithuanian, Polish, Portuguese, Slovak, Slovenian, Spanish, Turkmen, Ukrainian and Welsh, from the hyph-utf8 files whose licence is MIT, BSD or the Unlicense (`THIRD-PARTY-NOTICES.md`). The text's `lang` picks the patterns; a language without any is not hyphenated.
- `BorderShades.Of(color, out light, out dark)`: the two shades `groove`, `ridge`, `inset` and `outset` borders are drawn with.
- `font-variant-caps: unicase` draws capital letters as small capitals when the font has no unicase glyphs.
- `InteractivePage.InputColor(input, color)`: the color a still open picker shows right now. It sets the value and fires `input` only (and not when the color is unchanged); `ChooseColor` is the commit that fires `change`, so a host can report live changes from a color panel as HTML specifies.
- A modal dialog makes the rest of the page inert (HTML "blocked by a modal dialog"): `SetModal` (or the form-state feed's `Modal`) puts the page outside the topmost modal out of hit testing, focus and text selection, and its `::backdrop` stands in for it. The `inert` attribute does the same for its subtree; changing it restyles the subtree. Popovers stay in the top layer with their `::backdrop` and do not block the page.
- `formdata` (HTML §4.10.21.4): a submission that no `submit` listener canceled builds the entry list and fires `FormDataEvent` at the form; `InteractivePage.FormSubmitted` hands the final `FormEntries` to the host.
- `InteractivePage.RevealHiddenUntilFound`: fires `beforematch` at each `hidden="until-found"` ancestor of a match and removes the attribute; fragment navigation inside a nested frame calls it.
- `:visited` also gives `text-emphasis-color`, and `fill` and `stroke` of an inline svg inside a visited link, from the visited cascade (alpha from the unvisited paint; none, url() and currentcolor paints are left alone).
- `RevealHiddenUntilFound` also opens closed `details` ancestors of the match (not for its summary), outermost first, as the HTML ancestor revealing algorithm does.
- `InteractivePage.SetVisitedLinks`: the host's visited-link set. Visited links paint the color properties of their `:visited` rules (alpha from the unvisited style); layout, `GetResolvedValue`, selectors and hit testing answer as if nothing were visited. Needs OneHtml 1.10.
- In forced colors mode a link is `LinkText` (`VisitedText` when visited) even under an author `a { color: inherit }`, as in Chrome.
- Forced colors keep a system color the author wrote, on every property they adjust and however important, and replace every other color, by asking the cascade how each winning value was written (needs OneHtml 1.10 `GetSpecified`) instead of comparing it with the palette. An author `color: CanvasText` on a link stays `CanvasText`; a hex color that happens to equal a palette color is replaced; `text-emphasis-color` is forced like the other decoration colors. Measured in Chrome, light and dark.
- A right-to-left box's resize handle is at the bottom left, mirrored, and a leftward drag widens the box.
- `resize` (CSS UI 4 §5.1) is computed (`ComputedValues.Resize`, `ResizeKind`; `textarea` has `both` from the user agent style sheet). A scroll container with `resize` draws the handle above its content, and a press on the handle drags the element's inline `width` and `height` (the box's own min and max sizes cap them; `horizontal`, `vertical`, `block` and `inline` limit the axis). `InteractivePage.IsOverResizeHandle(x, y)` tells a host when to show a resize cursor; `GetCursor` answers `se-resize` there. The handle is drawn as Chrome draws it (whole-pixel strokes from the padding box corner; black and white at 60% in the light scheme) and compared with a captured reference.
- `::spelling-error` applies `color` and `text-shadow` to the marked glyphs and `text-decoration-thickness` to the decoration it draws.
- `WheelInput.HostConsumed`: the host took a wheel turn for itself (Ctrl+wheel as zoom, say); the `wheel` event still reaches the page's listeners, but nothing scrolls.
- `IFormHost.Now` (default null): the host's clock for the date popup, which then shows a "Today" button.
- A video's playback speed list rises above the element, up to the top of the page, and its rows take the pointer there; the audio list is unchanged.

- Spellchecking of editable text (`docs/spelling.md`): set `InteractivePage.SpellingHost` (`ISpellingHost`) and the page asks it to check one paragraph at a time (a block of a `contenteditable` host, a line of a `textarea`, the value of a text `input`), honoring the `spellcheck` attribute and re-asking only for paragraphs whose text changed. Answers (`CompleteSpellCheck`) are drawn as Chrome's red squiggle, or as the author's `::spelling-error` `background-color` and `text-decoration-*`. `TryGetMisspellingAt`, `RequestSuggestions` and `ReplaceMisspelling` serve a context menu: the replacement goes through the editing path as an undoable `insertReplacementText` edit. `InvalidateSpelling` checks everything again after a dictionary change.
- Host state in style rules, with OneHtml 1.10: `:playing`, `:paused`, `:seeking`, `:buffering`, `:stalled`, `:muted` and `:volume-locked` match from a media element's state, and `:open` matches a `select` while its drop-down shows and a date, time or color input or a datalist text field while its picker does. New `MediaSink.Stalled()`, `HtmlMediaElement.IsStalled`, `IsBuffering` and `VolumeLocked`.
- `forced-color-adjust` (`auto`, `none`, `preserve-parent-color`) is computed (`ComputedValues.ForcedColorAdjust`) and honored in forced colors mode: an element with `none`, and what inherits it, keeps its author colors.
- `app-region` is computed (`ComputedValues.AppRegion`) and `LayoutQueries.GetAppRegion(x, y)` answers `drag`, `no-drag` or `none` at a viewport point, for hosts that draw their own window frame.
- The overflow menu of the built-in media controls, as Chrome's: playback speed (with a list of rates) and picture in picture, offered according to the new `IMediaHost.Features` (`MediaHostFeatures`) and `IMediaHost.SetPictureInPicture`. See `docs/media.md`.

- `InteractivePage.ReloadFrames(address)`: the host makes `iframe`, `object` and `embed` frames ask the resolver again, for one address or all frames, so a document fetched asynchronously can appear without changing the element. See `docs/nested-documents.md`.
- `video` and `audio` in `InteractivePage`: the engine owns layout, the built-in controls, events and paint; the host (`IMediaHost`, set as `InteractivePage.MediaHost`) loads, decodes and keeps the clock through an `IMediaPlayer` and reports back through a `MediaSink` (metadata, ready state, time, buffered, frame image, ended, errors, fullscreen). `HtmlMediaElement` (`InteractivePage.GetMedia`) is the script-free element API (play, pause, currentTime, volume, muted, rate, loop, readyState, ...) and fires the HTMLMediaElement events in spec order. Controls are painted like Chrome's (play, time, timeline, volume, fullscreen, overflow; a pill for audio), operable by pointer and keyboard, and listed for accessibility by `GetMediaControls`/`PerformMediaControl`. A video is as large as its poster until a frame is known; a new frame damages only the video's box. See `docs/media.md`.
- A host can start a drag over the page: `InteractivePage.BeginExternalDrag`, `MoveExternalDrag`, `DropExternalDrag` (and `CancelDrag`, `IsExternalDrag`) run the HTML drag-and-drop processing model for a drag that began outside the page, so raw `dragenter`/`dragover`/`drop` listeners get the data and a dropped `text/plain` is inserted into a text control or editing host. `DataTransfer.Files`, `DataTransfer.AddFile` and `DataTransferFile` (name, type, size, `Open()`, host `Handle`) carry files; `Types` lists `Files`.
- `copy`, `cut` and `paste` events are `ClipboardEvent`s with `ClipboardData`: a `paste` listener reads the clipboard's formats and files, a `copy` or `cut` listener that cancels the event and calls `setData` changes what is copied. `IDataClipboard` lets a host's clipboard supply and receive more than text; `InteractivePage.Clipboard` is unchanged. See `docs/events.md`.
- `InteractivePage.SetNavigationStart(Node)` and `SetNavigationStart(MutableNode)` set the sequential focus navigation starting point, so a host can move it after a fragment scroll.

- The host's whole media environment: `HtmlPageOptions.Media` (OneHtml's `MediaFeatures`: `prefers-color-scheme`, `-reduced-motion`, `-reduced-transparency`, `-reduced-data`, `-contrast`, `forced-colors`, `hover`, `any-hover`, `pointer`, `any-pointer`, `color`) and `InteractivePage.SetMedia(media, systemColors)`, which restyles in place and keeps focus, caret, scroll, form values and node identity. `InteractivePage.MatchMedia` returns a `MediaQueryWatch` whose `Changed` event fires once per flipped query; `MediaChanged` reports the features. See `docs/media-environment.md`.
- `SystemColorPalette` and `HtmlPageOptions.SystemColors`: the host supplies the CSS system colors, including `AccentColor`, `AccentColorText` and `Canvas`, which native controls and the page canvas follow. Presets `ForcedLight` and `ForcedDark` are the forced colors palettes of CSS Color Adjust 1.
- Forced colors mode (`MediaFeatures.ForcedColors`): colors that are not system colors compute to system colors, shadows, gradients and `accent-color` compute to none or auto, and controls draw with the palette.
- Date, time, datetime-local, month and week inputs: fields with Chrome's editing rules (digits, arrows, Tab, Backspace, month names), the HTML value sanitization, `min`/`max`/`step` constraints and `badInput`, an indicator and a popup (calendar, month grid, time columns) that holds the keyboard like Chrome's. `color` inputs show their swatch and open a color popup; `file` inputs and `datalist` suggestions work; number and range inputs take the arrow, page, Home and End keys. A host answers file, color and date requests through the new `IFormHost` (`InteractivePage.FormHost`), `HostFile`, `FileChooserRequest`, `ColorPickerRequest`, `DateTimePickerRequest`, `InteractivePage.ChooseFiles`, `CancelFileChooser`, `ChooseColor`, `ChooseDateTime`, `GetFiles`, `IsPickerOpen`, `OpenPicker`, `ClosePicker` and `UnavailableRequest`; `InputOutcome.HostUnavailable` marks a request nobody took. See `docs/forms.md`.
- `InteractivePage.ReportValidity`, `GetValidationMessage` and the validation bubble: the first invalid control is focused and a bubble with Chrome's message shows under it, also on an interactive submit.
- `ControlPart` names the parts of date and time, color and file inputs (`PickerIndicator`, `DateTimeEdit`, `DateTimeFieldsWrapper`, one value per field, `ColorSwatchWrapper`, `ColorSwatch`, `FileButton`, `FileLabel`), and `LayoutQueries.TryGetControlPartRect` reports their boxes as Chrome 156 does. The page keeps `:focus-visible` and the value-dependent `:in-range` and `:out-of-range` after a date or time value is set from code.

- AAT `morx` shaping for faces that have it and no GSUB (Apple Color Emoji): rearrangement, contextual, ligature, noncontextual and insertion subtables, so flags, keycaps, skin tones and ZWJ families are one glyph each. See `docs/color-glyphs.md`.
- `ISystemFontProvider.FindColorEmojiFace()`, a default interface method (default null): the host names its installed colour emoji font, the engine asks for it the first time an emoji presentation cluster is shaped and loads the file only then. Clusters in emoji presentation (`Emoji_Presentation`, a following `U+FE0F`, emoji sequences) try the installed colour face, then a registered colour face, before any symbol face that covers the character as outlines.
- `InteractivePage.TextControlCaretFromPoint(x, y, out control, out offset)`: the `input` or `textarea` under a viewport point and the offset in its value where a click would put the caret, for hosts that place a caret or test the selection on a right click or a long press. `InteractivePage.CanUndo` and `CanRedo` say whether `Undo()` and `Redo()` have a step in the focused text control or the editing host that holds the selection; `Undo()` and `Redo()` now also act on an editing host.
- PageUp and PageDown in a `textarea` move the caret by a page of lines and scroll as Chrome does, and extend the selection with Shift (`docs/forms.md`).
- Colour glyphs of every kind system emoji fonts use. `COLR` version 0 layers and version 1 paint graphs (solid, linear, radial and sweep gradients, translate/scale/rotate/skew/matrix transforms, composite modes, clip boxes, `font-palette`) become ordinary display list items (clip paths, fills, gradients, groups), so every backend, `.Image` and `.Pdf` (as vectors) included, draws them with nothing new. `sbix` strikes (PNG and JPEG, `dupe` glyphs) and `SVG ` documents (plain or gzip) are drawn by `.Image` and as pictures by `.Pdf`; the strike that suits the device size is picked. Public readers and helpers: `ColorBitmapGlyphs.TryGet(face, glyph, pixelsPerEm, out glyph)` (and `ColorBitmapGlyph.Format`), `SvgGlyphs`, and in `.Image` `ColorGlyphBitmaps.TryRasterize` and `RenderSvgGlyph` with `ColorGlyphPicture`, for hosts that draw glyph runs themselves. See `docs/color-glyphs.md`.
- Emoji sequences stay in one face as one glyph: keycaps, ZWJ sequences, flags, skin-tone modifiers and tag sequences. `U+FE0E` and `U+FE0F` choose a text or an emoji face for a character that has both, and `font-variant-emoji: normal | text | emoji | unicode` does it for a whole run. A variation selector no glyph answers to takes no room and is not a missing glyph.
- `FontLimits.Installed` and `FontCatalog.InstalledLimits`: installed fonts (system provider faces and `local()`) load up to 512 MiB, so Apple Color Emoji (190 MB) and Noto CJK collections fit; web fonts keep `FontLimits.Default`. `SystemFontFace.FileKey` lets the faces of one collection share one read of the file.
- Fonts with no outline table (Noto Color Emoji as shipped by Linux distributions, `sbix`-only and `SVG `-only fonts) load and draw, with OneFont 1.9.0.
- `SystemFontFace` takes an optional face index (`FaceIndex`), so installed fonts in `.ttc`/`.otc` collections load through the system-font and `local()` paths under the usual limits. `url()` web fonts that are collections are still rejected.
- `ISystemFontProvider.FindFallback(int codePoint, string? language)`, a default interface method that calls the one-argument overload; the shaper passes the text's language and the negative-result memo is keyed by (code point, language).
- An `IFontFamilyAliases` target that is neither an `@font-face` nor a registered family is looked up among installed fonts.

### Changed

- `inset`, `outset`, `groove` and `ridge` borders use the shades a browser draws: the light side raises, and the dark side lowers, the brightest channel by a third (`#3b82f6` outset is `#3d87ff` and `#2655a2`), and a very dark color (black is the common one) gets two lighter shades instead, so a default button's black `ButtonBorder` outset border is grey (`#a8a8a8` top and left, `#545454` bottom and right) rather than a solid black frame, and a button with an author background no longer has a black border.
- `font-variant-caps: all-small-caps` and `all-petite-caps` draw every character of the run at the small size, spaces and punctuation too.
- `font-variant-position: sub | super` no longer synthesizes a smaller, shifted run when the font has no such glyphs; as in a browser the text is drawn as it is (a font with `subs` or `sups` still uses them).
- Moving selected text inside one `input` or `textarea` by dragging is one step of undo: `insertFromDrop` and `deleteByDrag` go back and come back together.


- The spelling squiggle scales with the device pixel ratio as Chrome's does (a zigzag above 1x).
- Audio controls: Tab visits play, timeline, volume, mute, overflow (Chrome's order); the focus rings of the timeline, volume slider, mute and more buttons have Chrome's size, and the element's own ring lies under the pill.
- An `audio` element with a width and no height is 54 px tall (it has no intrinsic ratio), as in Chrome.

- Dark audio controls follow Chrome (pill, track, played fill and volume pill), and a media element no longer draws its own focus ring while one of its controls has the focus.
- The month arrows of the date picker are drawn thin and wide, as Chrome's, instead of text arrows.
- Pins OneHtml 1.10.0 (host state, `forced-color-adjust`, `app-region`, forced-colors link colors).

### Fixed

- A sticky box whose containing block is the scroll container itself (a header at the top of a fixed-height scroller) keeps sticking through all of the container's scrollable overflow when the page is painted, as the hit tester and the layout queries already held it; before, the painter bounded it to the container's first screenful and the header vanished after a far scroll. The scrollport also starts inside the container's padding for the painter, as for the hit tester (CSS Positioned Layout 3 section 3.4).
- An `audio` element with controls and no resource matches Chrome 156's pixels: the time label has the faint white glow Chrome lays under it and the disabled timeline track is its lighter grey. The grey pixel count of a 300 px pill is 14005 as in Chrome (it was 14501).

- Moving the caret or changing the selection in a text field or text area no longer paints the page in full. The caret is always one display-list item (transparent while it is off or text is selected) and the highlight is a block of 256 slots before the text (unused ones transparent), so a move or a selection change rewrites those items in place and damages only their old and new rectangles. In a 25000-line text area a caret move went from about 40 ms of painting to under 0.1 ms. A selection of more than 256 lines, an IME composition, a `::selection` text color, a text change or a scroll of a single-line field still paint in full. An empty field's caret blinks the same way.
- A page with a focused text field no longer paints in full on every caret blink: while the selection is collapsed the caret is always an item of the display list (transparent in the off phase), and a blink rewrites that one item in place, adding only its rectangle to the damage. A 20000-row page that cost 30 ms of painting per blink now costs under 0.1 ms. Any other change since the last paint (text, selection, layout, styles, scroll of the field, paint options) still paints in full.
- Spell checking a long text no longer paints it once per paragraph: an answer that leaves a paragraph's marks as they were returns `InputOutcome.None`, and an answer that changes them marks the view of misspelled ranges stale so it is built once, when the page is painted or read, rather than once per answer. Answering no longer searches the paragraph list (cost per answer was linear in the number of paragraphs, so a document of N paragraphs cost N squared), and the caret of an editing host is read only for text the user is editing.
- Media controls of an element with no resource as Chrome 156 draws them: a wide audio box (215 px and up) is labelled "0:00 / 0:00", an audio element's overflow button is not dimmed, and a video box shorter than the 111 px scrim shows the bottom of the ramp instead of a squeezed one.
- Disc, circle and square list markers sit where Chrome 156 puts them at large sizes: an outside marker took its baseline from the placeholder line (1.2 em) rather than the font's line, which put it up to three pixels low at 120 px, and the symbol's top now follows the rounded ascent and its size, which also fixes an inside disc beside monospace text.
- Taking the focused element, or an element that holds it, out of a `MutableDocument` an `InteractivePage` follows fires `blur` and `focusout` with the page already showing no focused element (`FocusedElement` is null in the listeners), as Chrome does. The page now installs its event hooks on the document when it is made, not only when the event document is first asked for.
- A `method=dialog` submission that closes its dialog returns focus as blur, focus, focusout, focusin, as Chrome does; `CloseDialog`, Escape and close requests keep blur, focusout, focus, focusin. Uses OneHtml 1.10.0-preview.5 (`Focus.UpdateInOrder`).
- A host with no fine pointer draws the small resize handle phone browsers draw (ten device pixels, eight dark and two light, whatever the device pixel ratio, read off Chrome for Android's capture) instead of the desktop glyph. Layout does not depend on the pointer or hover features of the host (a test now covers it).
- A time input's row is as tall as Chrome's at 12, 13.33, 16 and 20 px in both families (22.59, 23.98, 26.80 and 31 px; it was one pixel short at 12 and too tall at 20): the clock box is 1.05 times the font size plus 6 px.
- `font-variant-caps: unicase` draws every character that is not a lowercase letter at the small size, digits, spaces and punctuation included, as Chrome does.
- Inset, outset, groove and ridge borders on a square box join at the corners as Chrome's do (the diagonal pixel blends the two shades, and is the shade itself where both sides share it, with no seam showing the page), and a colour counts as too dark to darken by Rec. 709 weighted squares (a pure blue of 120 is dark, a pure green of 40 is not).
- The page behind a modal dialog was inert only on pages made from a `MutableDocument`; a page made from markup now blocks hits, focus and selection outside the topmost modal too.
- The entries of a `formdata` event and of `FormSubmitted` keep line breaks as LF, as Chrome's `FormData` does; the CRLF form belongs to the request encoding, which the host applies.
- The overflow menu of an `audio` element's controls shows its rows as Chrome's does: the panel ends 15 px above the bottom of the pill and is as tall as its rows up to 250 px (it was cut to 46 px, one row short of a speed list's first row) and may rise above the page's top like Chrome's; the speed list opens with the current rate in the middle and scrolls by wheel and by arrow keys, so every rate can be picked. Video menus are unchanged.
- A longhand and the shorthand it belongs to in one rule or style attribute are ranked by their order, as CSS Cascade 4 says, for the shorthands the cascade hands to the engine whole (`text-emphasis`, `border-radius`, `overflow`, `columns` and the others): `text-emphasis: filled circle; text-emphasis-color: inherit` now inherits the colour instead of computing `currentcolor`, and a shorthand written after a longhand resets it.
- A page edited in place keeps the parts its controls generate (the swatch of `input type=color`, the segments of the date and time fields) when the viewport, the device pixel ratio or the color scheme changes: the style table drops its rows then, and the parts' styles named rows that were gone, so the swatch showed only its border. A restyle that meets such a part builds the page again instead.
- An installed variable font (one face listed at its default weight, as an operating system lists one) follows the requested weight on the first shaping: its weight axis serves every weight it covers, so bold text no longer draws regular until the catalog is rebuilt, and no bold is faked on top.
- Spelling: text in Han, kana and bopomofo is not listed in `SpellCheckRequest.Words` (UAX #29 cuts those scripts at every character, so no segment is a word), and `CompleteSpellCheck` keeps only the parts of a reported range that lie on listed words, so a host that checks the whole paragraph no longer marks them. A paragraph with no listed word is not sent.
- A listener that flushes the page no longer costs the page the handle it was working on: the `change` that follows an `input` (color and date pickers, selects, spin and range controls) is fired at the control found again in the new snapshot, every event target is followed into the current snapshot, `invalid` events reach every control when a listener flushes between them, and `ScrollToFragment` follows its element across the flush it starts, where it used to throw "belongs to another document".
- The language handed to the spelling host (`SpellCheckRequest.Language`, `Misspelling.Language`) is the nearest ancestor's `lang`, then the document's, also when elements without a box (`style`, `script`, `display: none`) come before the field; the lookup used a source node index where a styled index belongs.
- Dragging a resize handle works when a frame is drawn between the press and the moves; the drag held a snapshot node that the frame replaced.
- `zoom` on form controls: the built-in sizes of color, checkbox, radio, range, select, file, date and time inputs scale with the zoom as the lengths an author writes do (they stayed at their unzoomed size).
- An input inside a `datalist` reports its validity flags (`valueMissing` and the others) while still being left out of form validation, as browsers do.
- A range whose `list` names a datalist is 22 px high, not 16, as in Chrome.
- A date or time input with an author height taller than its row centers the row in it.
- The date and time picker popup follows Chrome: equal 28 px day columns, the month button's caret, a 2 px dark ring on the keyboard cursor day, the blue selected day, a light border, 12 px text and Chrome's spacing. The calendar and clock icons are drawn from the font size as Chrome draws them (they stayed small at large sizes). Not done: the thin arrow shapes of the month buttons and the Today link.
- A click on a file, color, date or any other labelable control inside a `<label>` did nothing: the label's activation won. Per HTML §4.10.4 a click on interactive content inside a label is that content's own click, so the file chooser, color picker and date popup open; a click on the label's text now opens the chooser of the file or color input it labels.
- A key held down over a color or date control no longer keeps a node of a replaced snapshot when the page is shown meanwhile.
- A tap on a page whose listeners change the document threw `The target belongs to another document` when the page was shown between the finger going down and lifting: the element a touch started on is now followed through every flush, as the mouse press target is.
- A form reset left the old text of text fields on screen; it now rebuilds the page and clears date, color, file and popup state.
- Controls whose box holds parts the engine adds (a file input's button and label, a color swatch) answered `ElementFromPoint` and pointer events with no element; they now answer the control.
- A disabled form control no longer receives `mousedown`, `mouseup` or `click` from a press (pointer events still fire), and an `input` with `value=red` of type color is `#ff0000`, as in Chrome.
- Shift+Tab out of a page whose only tab stop is the focused control leaves the page instead of coming back to the same control.
- A press whose pointer listener left edits pending kept a node of the old numbering across the flush of its own default actions (`BeginDragCandidate`, `SetFocus`), so the next flush threw "node belongs to another document" from the navigation starting point. The press now applies pending edits first and finds the nodes it holds again after every flush.
- The focus ring of a focused `textarea` (or any box that clips its overflow) whose content had scrolled enclosed the scrolled content and ran far below the control; it now follows the border box.

- A run of 17 to 32 clusters in a font that shapes with an AAT `morx` table and has no `GSUB` threw `IndexOutOfRangeException` from the shaper: the spare cluster buffer it swaps in was sized with the glyph buffer, not by its own length. Any page whose text reached such a font (`system-ui` on macOS: Menlo, Helvetica Neue, Geneva, Optima, Palatino and 25 other installed faces) crashed at its first layout.

- A default-ignorable character the font maps no longer takes room or draws: U+FE0F is 1.4 em wide in Segoe UI Emoji and left a gap after a heart. A keycap ligature that a font forms over `1 U+20E3` alone now forms when the text has U+FE0F too.
- A click in a scrolled `textarea` on its padding or below the last line placed the caret as if the textarea were not scrolled.
- `InteractivePage.FocusedElement` is the null node while `blur` and `focusout` run (HTML §6.6.4 focus update steps: nothing is focused until the new element is designated), as `document.activeElement` already was.
- A text control scrolls to its caret as Chrome's does: the caret rectangle is revealed inside the padding box, edge to edge (a textarea whose caret is at the end no longer scrolls to its bottom padding), a click never scrolls, and a single-line field scrolls the moment the caret moves rather than at the next paint, so a click in a field scrolled to its end puts the caret under the pointer and keeps the scroll.
- The native `meter` bar is half as high as the control, centered, with its edges on whole pixels (7 px in a 14 px control, 10 in 20, 15 in 30), instead of a fixed 8 px.
- A color bitmap or SVG glyph (emoji) takes the alpha of the text color, as Chrome fades emoji under `color: rgba(...)`.
- An underline, overline or line-through takes its thickness and position from the decorating box's primary font, so a run in a fallback face (an emoji among Latin text) continues one line across the whole line box instead of drawing its own. An automatic thickness is a tenth of the font size in whole pixels, as Chrome draws it (1, 2, 3 and 3 px at 15, 28, 30 and 32 px), where the font's own thickness gave 1, 2, 2 and 2; `from-font` keeps the font's.
- The fallback bar of a `meter` with `appearance: none` is half the content box high with its edges on whole pixels (7 px in a 14 px box), as the native bar's are; its gradients now fall on the same rows as Chrome's.
- Editing `contenteditable` text on a page made from HTML: the first editing host that takes focus (or `DesignMode` turned on) moves the page onto the mutable twin of its document, so typing, deletion, paste and the rest edit the text, fire `beforeinput` with its target range and `input`, as they do on a page that follows a `MutableDocument`. No node is renumbered by the switch.

## [1.7.1] - 2026-12-09

### Added

- `user-select` (CSS UI 4 section 6.1) and its `-webkit-user-select` alias are computed properties: not inherited, initial `auto`, the computed value is the specified keyword (`getComputedStyle` and `ComputedStyleSerializer` return it). `ComputedValues.UserSelect` and the `UserSelectKind` enum carry it; `LayoutQueries.GetUsedUserSelect` (for a `Node`, a `StyledNode` and a `MutableNode`) returns the used value a host honors when it selects text: `auto` becomes `none` on `::before` and `::after`, `contain` on an editing host or a mutable text control, otherwise the parent's `all` or `none`, else `text`. The engine's own selection, caret, hit testing and painting do not read it.

### Fixed

- A soft hyphen that opens a text node, after a break in the previous node, drew its hyphen with a text range counted in the previous node, so the range could lie outside the text of the box it belongs to; the range is now the soft hyphen's own offset (CSS Text 3 section 6.1).
- A positioned child of a grid container is placed among the container's item fragments by tree order. It used the box slot numbers, which edits reuse, so after an item was inserted before it the fragment order differed from a fresh build.
- An automatic hyphen that ends a text box in the middle of a word gets a text range inside that box's text.
- A filter chain (blur, drop shadow, colour functions) runs over the ink of its layer grown by the reach of its blurs and shadows, not over the whole layer. Inside a plane seen nearly edge on the layers are thousands of pixels tall and almost empty, and eight blurs of each took seconds; the pixels are the same.
- Removing a segment break between two wide characters (CSS Text 3 section 4.1.2) threw when the character after the break was a high surrogate not followed by a low one. An unpaired surrogate is now a character of its own; the same pair decode in case mapping and the font status check no longer assumes a valid pair.

## [1.7.0] - 2026-12-06

### Added

- `SurfaceTooLargeException` (an `ArgumentOutOfRangeException` carrying `Width` and `Height`): `DisplayListRasterizer.Render` and `RenderRegion` throw it before allocating when an edge exceeds 16384 px or the area exceeds 64 Mpx, and `HtmlRender.ToImage` checks the size up front. Failures inside the imaging library surface as `RasterizationException`. Draw large paged output one page window at a time.

### Fixed

- Engine-level HTML drag and drop (`InteractionOptions.DragAndDrop`) is opt-in and off by default, so a host that drives its own drag from pointer events keeps a readable `dataTransfer` and its `dragover` events.
- Element state updates (hover, active, focus) that name a node removed from the document, for example when a component replaces its shadow content under the pointer, are retargeted or dropped instead of throwing.
- A `meter` or `progress` with `appearance: none` draws its fallback bar again: the default track and fill parts the user agent style sheet now styles only make boxes when an author styles them (HTML rendering of meter and progress).
- `tab-size: 1` (one space, just under half a `ch`) no longer doubles each tab to the next stop (CSS Text 3 section 6).
- Layout and text conformance: fragmentation of floats, tables and paged media (parallel float flows, repeated table headers and footers, page-context counters, margin-box sizing), grid baselines in vertical writing modes, gap decorations, grid percentage sizes, text-autospace, ruby line height, letter-spacing and text-transform, text-overflow and block ellipsis, WOFF2 block validation, and SVG images with only a view box.

### Added

- `InteractivePage.GetCommittedValue(Node)` (the value without an IME preedit) and `TryGetPreeditRange(Node, out start, out length)` (where the preedit sits in `GetValue`). `SetValue` with exactly the displayed value during a composition changes nothing, so a host that reads and writes back the displayed value never commits the preedit.
- Editing hosts: elements with `contenteditable` (true, `plaintext-only`, `false` islands) and `InteractivePage.DesignMode`. A host takes the caret by click, the arrow, Home and End keys, typing, Enter, Backspace and Delete, paste and cut, and IME composition, all as DOM edits on the mutable document wrapped in `beforeinput` (cancelable) and `input`. `GetEditingHost`, `IsContentEditable`, the caret view `HostEditView` (`PaintOptions.HostEditing`) and the existing caret, composition and clipboard calls cover hosts. See `docs/editing-hosts.md`.
- Constraint validation on `InteractivePage` (HTML §4.10.20.3): `GetValidity(Node)` returns a `ValidityState` with every flag (`ValueMissing`, `TypeMismatch`, `PatternMismatch`, `TooLong`, `TooShort`, `RangeUnderflow`, `RangeOverflow`, `StepMismatch`, `BadInput`, `CustomError`, `Valid`); `CheckValidity(Node)` checks a control, form or fieldset and fires a non-bubbling, cancelable `invalid` event at each invalid control; `SetCustomValidity` and `GetCustomValidity` hold the custom message.
- A top layer for modal dialogs and popovers fed through `SetModal`, `SetPopoverOpen` or a `MutableDocument`'s form-state feed: they paint and hit-test above everything else, later ones above earlier ones, with their `::backdrop`. See `docs/forms.md`.
- CSS Anchor Positioning 1 for absolutely positioned boxes: `anchor-name`, `anchor-scope`, `position-anchor`, `anchor-size()` in sizes and margins, `position-area`, `anchor-center`, `position-try-fallbacks` with `@position-try` and the `position-try` shorthand, `position-try-order` and `position-visibility`. Insets written with `anchor()` need OneHtml to accept them at parse time. See `docs/anchor-positioning.md`.

### Changed

- Pins OneHtml and OneHtml.Accessibility 1.9.1 and OneFont 1.8.0 (stable releases); OneHtml 1.9.1 adds scroll markers, `:target-current`, the focus update order and the non-ASCII ident fix. From 1.9.0: explicit `inherit` takes the parent's computed value, and fonts gain vertical metrics and shaping, `BASE` table baselines and the Japanese and Korean language systems.
- Earlier pin: OneHtml and OneHtml.Accessibility 1.9.0-preview.1: insets and sizes written with `anchor()` and `anchor-size()` now reach the engine instead of being dropped at parse time, and computed shorthands serialize as Chrome 156 does.
- Earlier pin: OneHtml and OneHtml.Accessibility 1.8.0. `::details-content` author styling is served through `PseudoElementKind.DetailsContent`; registered `light-dark()` colours resolve correctly, `color-scheme: normal` means light and a dark scheme applies the dark system palette; popover contents follow their invoker in sequential focus order; form controls take the current Chrome user-agent style (font, borders, padding, background and cursor), and `textarea`, `meter` and `progress` are `inline-block`.

### Added

- `InteractivePage.IsComposingIn(Node)` tells whether an IME composition is in progress in a given field.

### Fixed
-- A host that paints through `InteractivePage.Repaint` (the retained display list) showed a focused text field or text area with no caret and no selection highlight: only `HtmlPage.Paint` passed the active control's edit view to the painter. `Repaint` now paints the focused control's caret, with its blink on the host clock, and its selection, as a full paint does; caret moves, blinks and selection changes update the retained list with damage. A host that sets `PaintOptions.Editing` itself still takes precedence.
 Several pages made from one `MutableDocument` each get its form state changes (checkedness, disabled, validity, popover, modal and value): the document hands each change to one caller, so the page that flushed first used to leave the others without it. A page made later starts with the state the document already holds.
- A custom property that a CSS animation or transition drives is followed by the descendants that inherit it: their `var()` uses restyle each tick (CSS Variables 1, CSS Animations 1, CSS Transitions 1).
- Hit testing and `elementFromPoint` follow `border-shape` (CSS Borders 4 section 7): the outer contour decides the box, the inner one clips overflowing descendants.
- `corner-start-start-shape`, `corner-start-end-shape`, `corner-end-start-shape`, `corner-end-end-shape` and the `corner-block-start-shape`, `corner-block-end-shape`, `corner-inline-start-shape` and `corner-inline-end-shape` shorthands follow the writing mode and direction.
- Three or more overlapping concave cut-outs (`scoop`, `notch`) of a bordered shaped box paint the exact region.
- `::slider-fill` on range inputs, an author-painted `::slider-thumb` when the input has `appearance: none`, `::file-selector-button` background, border and color, and a serif default font for a `font-family` list that names nothing available. `::marker` defaults to `font-variant-numeric: tabular-nums`.

- `::first-line { opacity }` makes the line one group (CSS Pseudo-Elements 4 section 2.1); `::first-letter` takes the typographic spaces between leading punctuation and the letter; a generated `display: table-column-group` adds no column.
- Pending `scroll` and `scrollend` events follow their element through commits, and are dropped when it left the document, instead of throwing "The target belongs to another document" from `DispatchPendingScrollEvents`.
- `@font-face` rules of a mutable document's `adoptedStyleSheets` (document level) are in the page's font faces when the page is made, and follow later changes of the adopted list; the style sheets a document adopts also style the page from the start.
- While `blur` and `focusout` run, `document.activeElement` and `:focus` no longer name the element losing focus. `MutableDocument.FocusVisible` follows the `:focus-visible` heuristics before the focus events fire.
- A `position: fixed` box under a clipping scroller and a `z-index` item is no longer clipped by that scroller.
- `Touch.Identifier` counts contacts from 0 within a touch sequence and starts again once all have lifted, as Chrome does, instead of echoing pointer ids (`PointerEvent.pointerId` is unchanged); `Touch.RotationAngle` follows the input's twist.
- IME documentation says the field's value includes the preedit during a composition, which is what `GetValue` returns.

- Enter in a single-line field fires `beforeinput` (`insertLineBreak`) first, then `change`, then the implicit submission; a canceled `beforeinput` stops both (the order was `change` first).
- `@counter-style` rules (through OneHtml 1.8.0-preview.5) define counter styles for `list-style-type`, `counter()` and `counters()`: `system` (including `extends`, with cycles and unknown bases falling back to `decimal`), `symbols`, `additive-symbols`, `negative`, `prefix`, `suffix`, `range` lists, `pad` and `fallback`; a rule may redefine a predefined style (found under every ASCII spelling of its name), `symbols()` is a valid `list-style-type`, padding goes inside the negative sign, and the disclosure styles follow `direction` and `writing-mode`. A table cell whose child has a percentage height keeps its specified height. `getComputedStyle()` reads `content: attr(name)` back as the attribute's value as a string, and `content: "x" / "alt"` keeps its alternative text.
- Counter styles: the predefined styles of CSS Counter Styles 3 (alphabetic, numeric, additive, fixed and the East Asian longhand styles with their extended range) are built from the rules in the specification, with `pad`, `range`, `suffix` and fallbacks; `contain: style` gives its subtree its own counters; a `content: url()` image the host cannot size generates nothing; `content: <image>` replaces elements and fills `::marker`, `::before` and `::after`; a content list may mix strings, counters and `url()` images; a close-quote at depth 0 draws nothing; `contain: style` also scopes quote depth; an item that resets `list-item` counts itself. A `counter-reset` over a counter inherited from an ancestor is scoped to its element (CSS Lists 3 section 4.4); a pseudo-element's counters end with it. `contain: style` lets its subtree read outside counters and make its own when it changes one (not under `display: contents`). An inside list marker stays an inline box of its item, so blocks after it start new lines. A table cell with a specified height grows to fit its content. Under `image-orientation: none` an image's natural size is the stored one. See `docs/lists-and-markers.md`.
- An outside list marker hangs before the first line of its item even when a float shortens that line, for an item with text and for an empty one (CSS Lists 3 section 3.1, CSS2 section 9.4.2); an image or other atomic box in an outside marker makes the first line as tall as it needs.
- `::before::marker` and `::after::marker` style the marker of a pseudo-element that is a list item (OneHtml 1.9.0). A float's overflow and an inline-block's visible overflow count as scrollable overflow of the container (CSS Overflow 3 section 2.2), so a right-to-left outside marker that runs past its item scrolls; a decoration on an inline box reaches the text of a block inside it (CSS Text Decoration 3 section 2).
- A drop-down's label stays stale after `SetSelectedIndex` or a script's selectedness change: the label text change was not recorded, so layout did not run again and the old glyphs stayed.
- A drop-down keeps its arrow and a resizable textarea its resize handle under an author border or background; `resize: none` hides the handle.
- `InteractivePage.Flush` reports changes that a layout query or an input call showed first since the previous flush, so a host that repaints on a non-None result no longer misses them (a script's option selectedness is the common case).
- Constraint validation runs before the `submit` event (`invalid` events, the first invalid control takes focus, no `submit` follows), and Enter in a single-line field fires a cancelable `beforeinput` of `insertLineBreak` before the implicit submission.
- A number input with `min` and `max` is as wide as its widest bound plus the spin button; a caret before a preserved line feed sits at the line end.
- The default direction of a linear gradient is `to bottom`; text of `font-size: 0` takes no width; emoji are downscaled with a box filter; nearest-neighbour sampling breaks ties toward the earlier texel.
- Grid containers nested in grid containers took time that doubled with every level: each item was laid out once to learn its height and again to place it, so 25 levels took about 20 seconds and a few dozen never finished. An item's measured height and baseline are now kept for the layout, so the time grows with the depth, not with 2 to the power of it.
- Transitions and animations (CSS Transitions 1 section 3, CSS Easing 1 section 2.2, Web Animations 1): no transition starts, and a running one is cancelled, on a property a CSS animation is applying; an element that was `display: none` at the previous style change starts no transitions; step easing honors the before flag in the delay phase; animated border widths snap to whole device pixels after interpolation and follow the border style; a finished border-width transition no longer leaves its last value behind; shorthands such as `border-radius` in keyframes expand to their longhands; `lh` in a keyframe uses the element's own line height.

- `InteractivePage.ElementFromPoint` retargets shadow content and slotted text to the shadow host (CSSOM View, `elementFromPoint`); a floated or absolutely positioned `legend` is not the fieldset's rendered legend (HTML §15.5.14).

- `shadowRoot.elementFromPoint` (CSSOM View 1 section 6.1): `InteractivePage.ElementFromPoint(x, y, root)` and `MutableElementFromPoint(x, y, root)` retarget the hit against the root the query is made on, so a shadow root's query reports the node inside it where the document's reports the host. The two-argument forms still answer for the document.
- A range input computes the field colour as its background and `#9d968e` as its colour (and border colour) under both schemes, as Chrome does.
- A disabled drop-down's chevron is grey at 70% opacity, the chevron sits on a whole pixel row with 45-degree arms, `getComputedStyle` reports `caret-color: auto` as the text colour (CSS UI 4 section 5.2), and `color-scheme` is written with `only` last (`light only`).

- `StyleDeclaration.SetPx` writes the plain number for properties that take one (`flex-grow`, `flex-shrink`, `opacity`, `z-index`, `order`, `column-count`, `orphans`, `widows`) instead of `1px`, which those properties ignore; a built range's track now grows and its thumb travels with the value.
- Outside `disc`, `circle` and `square` markers are sized from the font's ascent and placed as Chrome does (ring one pixel larger than the disc), and an image marker leaves 7 px before the item.
- With separate borders, column and column-group backgrounds show under their cells only, like row backgrounds; a column rule runs to the container's content bottom when the balanced columns are shorter than a container with a set height.
- Block and replaced-content fixes: the viewport's classic scrollbar gutters count in `clientWidth` and `clientHeight` and in `scrollbar-gutter` on the root; floats and right-to-left start-side overflow count in `scrollWidth`; `contain: layout` and `contain: paint` establish a block formatting context and contain absolute and fixed descendants, and `contain: inline-size` sizes intrinsically without content; a replaced flex item stretched across a definite cross size takes its main size from its natural ratio; a canvas without scripting shows its fallback content, `audio` without `controls` and `embed` without `src` are not rendered, `audio` with `controls` is 300 by 54, an `iframe` has no intrinsic ratio, and a broken `img` with alt text is a box holding the text; `details` without a `summary` shows "Details"; a percentage `width` or `height` on `svg`; painting past the scope depth limit and an oversized gradient pool report a diagnostic instead of failing.

### Changed

- Script-visible geometry: `clientWidth` and `clientLeft` of a single-line text field leave out its inline padding; a table's client size is its wrapper box; `scrollWidth` and `scrollHeight` count a child that a negative margin pulls into the border, a scroll container's end padding follows the in-flow margin edge (not a child's overflow), and a reversed flex container adds its start padding; a table with no rows keeps its specified height; a caption's definite width widens an absolutely positioned or shrink-to-fit table; an auto margin on the cross axis of a single-line row flex item resolves to its used value; a fixed box inside a transformed or `will-change` ancestor scrolls with the scroller that is that containing block.

### Fixed

- Collapsed table parts (CSS2 17.5.5, CSS Tables 3 3.6): row heights and column widths are worked out as if nothing were collapsed and the collapsed rows and columns are then taken out, so a collapsed column leaves the table height alone, a collapsed row takes its share of a specified table height with it, a cell that spans a collapsed column or row is cut to what remains, and a row group's collapse collapses its rows. A cell inside a collapsed column or row adds nothing to the scrollable overflow.
- Tables: a row group's `height` is a minimum for its rows; a column without a width takes its column group's; a table with no row ignores its column elements; an empty row group has a box at its place; `table-layout: fixed` applies to every table width except `auto` and `max-content`.
- A form control given a table display type or `display: inline` stays an atomic inline (or block for `table`) box; a text field in a vertical writing mode reports its inline padding outside `client*`; a layout-contained box and a flex container reach their end padding in `scrollWidth` and `scrollHeight` the way a scroll container does.

### Added
- `ScriptingEnabled` on `HtmlPageOptions`, `HtmlRenderOptions`, `PagedOptions` and `HtmlPdfOptions` (default true): false renders a `canvas` as with scripting disabled (HTML §15.4.2), as an unknown inline element that shows its fallback content. A broken `img` with alt text still reports the missing image as a diagnostic.
- `InteractivePage.IsCaretVisible`, `InteractivePage.IsOptionSelected` and `InteractivePage.SetOptionSelected`; `GetResolvedValue` answers for `::placeholder`, `::selection` and `::marker` (`PseudoElementTarget.Placeholder`, `Selection`, `Marker`).
- Interpolation of `tab-size`, `caret-color`, `accent-color`, `aspect-ratio` (geometric), `grid-template-columns` and `grid-template-rows` (same track shape), and the list values of `background-position-x`, `background-position-y`, `background-size`, `mask-position` and `mask-size`.
- `text-emphasis-style`, `text-emphasis-color` and `text-emphasis-position` (CSS Text Decoration 3 section 3): marks (dot, circle, double-circle, triangle, sesame or a string) over or under each character except spaces, controls and punctuation, drawn as outlines in the emphasis color, in a lane of half the font's content height that grows the line when the half-leading cannot hold it.
- Display list 1.5: a glyph run can carry `SyntheticBold` (with `BoldExtra`); `.Image` draws the outline twice offset by it and `.Pdf` strokes it in text render mode 2, so a synthetic bold run is one run with its text once. `RequiredMinor` is 5 only for a list that uses it.
- `image-set()` in image properties, a base element for relative addresses, `background-clip: text`, `background-attachment: local`, overline and line-through placement and wavy underline geometry measured against Chrome, device-pixel snapping of boxes, and edits of builder trees (clear, table spans, natural size, replaced source) that restyle and relayout.
- Presentational hints for `width` on `col` and `colgroup`, the `body` margin attributes (`marginwidth`, `leftmargin`, `marginheight`, `topmargin`), and `hspace`, `vspace`, `border` and `align` on `img`.
- Table model fixes: the excess of a spanning cell is shared once; percentage columns over 100% are cut off in column order; captions widen a table by their min-content width and wrap inside it; a cell's `max-width` caps its column and `min-height` is ignored; only the first `thead` and `tfoot` are moved; extra table height goes to body rows; `visibility: collapse` rows, row groups and columns keep zero-size boxes; column boxes cover the rows only; row and row group backgrounds show the table background between cells; floats directly in a table get an anonymous row and cell; absolutely positioned auto-width tables shrink to fit; inline-tables sit on their first row's baseline.

- `reading-flow` (`normal`, `source-order`, `flex-visual`, `flex-flow`, `grid-rows`, `grid-columns`, `grid-order`) and `reading-order` (CSS Display 4 section 5): sequential focus navigation visits the children of a reading flow container in the order the keyword asks for, through slots, shadow roots and `display: contents` elements; nothing about layout or painting changes. See `docs/reading-order.md`.
- `::details-content`: the content of a `details` element sits in its own box, styled by author rules and hidden while the details is closed through `content-visibility: hidden`. `content-visibility: hidden` now skips the contents of any element.
- Paint containment (`contain: paint`, and `content-visibility: hidden`) clips the box's contents to its padding box in paint and hit testing; `content-visibility: hidden` does not apply to non-atomic inline and ruby boxes (Containment 2 section 3).
- Nested documents: an `iframe` (`src`, `srcdoc`), `object` or `embed` with an HTML resource is laid out as a page of its own in its content box and painted, clipped, into the embedder's display list; hosts supply the source through the new default interface member `IResourceResolver.TryGetDocument` (answered by `ImageStore`). `frameborder="0"` removes the default frame border, and the default 300 by 150 size of a frame no longer acts as an aspect ratio. See `docs/nested-documents.md`.
- Form state on the DOM node: a script runtime or host that sets `MutableNode.Checked`, `MutableNode.Value` or a `FormStateKind` flag on a live page sees it at the next `Flush` or layout query, with no attribute edit and no rebuild (checkedness and selectedness go to the page's form state, values to the text control, validity, user-interacted, popover and modal state to the live cascade). New host calls `InteractivePage.SetPopoverOpen`, `SetModal`, `SetValidity` and `SetUserInteracted` feed `:popover-open`, `:modal`, `:valid`/`:invalid` and `:user-valid`/`:user-invalid`; see `docs/forms.md`.
- Script-runtime asks, third round (see `docs/script-runtime.md`): `InteractivePage.GetAnimatedValue` (the resolved value of a property an effect currently drives, null otherwise); `PageAnimation.ComputeCommitStyles()` for `commitStyles()`; settable `PageAnimation.Target` and `Timeline`, `SetTarget(node, pseudo)` and `PseudoElement`; `Animate(node, pseudo, ...)`; animations and transitions on `::before` and `::after` (events carry `PseudoElement`); and `PageFontFace.GetDescriptorText` / `FontFaceRule.GetDescriptorText` for descriptors as written.
- `::first-letter` and `::first-line` follow CSS Pseudo 4 (punctuation, digraphs, markers, floats, inline boxes on the first line, controls ending the letter), `quotes: auto` takes its marks from the language of the element, `font-kerning` and `font-synthesis-weight`/`-style` are computed, and kerning pairs across adjacent inline boxes apply. See `docs/lists-and-markers.md`.
- List markers: counting-style and string markers are text laid out with the item's first line (so `letter-spacing`, `text-transform`, `tab-size`, `line-height`, bidi and white-space rules apply to them), outside markers keep the item's start edge under `text-indent`, `ol reversed`, `li value`, `start` and `counter-*` properties on any element drive the `list-item` counter, and replaced list items count. The three symbols stay drawn shapes.
- Vertical writing modes: `writing-mode` (`vertical-rl`, `vertical-lr`, `sideways-rl`, `sideways-lr`), `text-orientation` and `text-combine-upright` are parsed and computed; block, inline, float, positioned, table, flex and grid layout work in vertical and orthogonal flows, and vertical text is painted rotated. Upright glyphs and `text-combine-upright` rendering are not done yet. See `docs/vertical-writing-modes.md`.
- A rendering update a script runtime can drive in HTML's order (HTML section 8.1.7.3): `LivePage.FlushLayout()` brings style and layout up to date without painting, `LivePage.Paint()` paints once for everything since the last paint, and `NeedsPaint` says whether one is due; `Flush()` still does both. Every `LayoutQueries` query also takes a `MutableNode`, committing pending edits and laying out first, so a read mid-task sees current geometry (CSSOM View sections 6 and 7); a node with no box, or a document with no page, gets the CSSOM View answers for no box. `InteractivePage` adds `CaretPositionFromPoint`, `MutableElementsFromPoint`, `MutableCaretPositionFromPoint` and `Focus(node, preventScroll, focusVisible)`. See "Frame order for a script runtime" in `docs/architecture.md`.
- Page APIs for a script runtime (see `docs/script-runtime.md`): Resize Observer and Intersection Observer inputs on `LayoutQueries` (`GetResizeObservation`, `GatherResizeObservations`, `ComputeIntersection`); `ScrollTo`/`ScrollBy`/`ScrollViewport`/`ScrollIntoView` with options, smooth scrolling on the host clock, scroll snapping on programmatic scrolls, `ScrollingElement`, `scrollend`, and optional deferral of `scroll`/`scrollend` (`DeferScrollEvents`, `DispatchPendingScrollEvents`); `InteractivePage.Viewport` and `ViewportChanged`; `GetResolvedValue` for resolved style values including `::before`/`::after`; and a document selection with `SelectionChanged`. New properties: `scroll-behavior`, `scroll-snap-*`, `scroll-margin-*`, `scroll-padding-*`.
- Script-runtime page APIs, second round: `scroll`/`scrollend` from wheel, keys, scrollbars, focus and caret scrolling also wait in the deferred list (`TryGetPendingScrollEvent` reads it); `LayoutQueries.GetClipRect` (the intersection of every clipping ancestor, shared with `ComputeIntersection`: `overflow` with `overflow-clip-margin`, `contain: paint`, `clip-path`, `clip`); `LayoutQueries.CheckVisibility` for `Element.checkVisibility()`; the `content-visibility` property; and scroll offsets snapped to device pixels, half away from zero (`scrollTop = 10.5` is 11 at a ratio of 1), as the reference browser does.
- CSS Motion Path 1: `offset-path` (`ray()`, `path()`, basic shapes, coord-boxes, `url(#id)` to inline SVG shapes), `offset-distance`, `offset-position`, `offset-anchor`, `offset-rotate` and the `offset` shorthand, applied in the Transforms 2 order, interpolated by computed value and patched into the display list without relayout. SVG children with an offset path are moved too. See `docs/motion-path.md`.
- A Web Animations object model on `InteractivePage` (see `docs/script-runtime.md`): `DocumentTimeline` and `CreateTimeline`, `Animate(node, keyframes, timing, composite, timeline, play)` returning a `PageAnimation`, and `GetAnimations()` / `GetAnimations(node, subtree)`. A handle plays, pauses, reverses, finishes, cancels, seeks (`CurrentTime`, `StartTime`), changes `PlaybackRate` or `UpdatePlaybackRate`, reports `PlayState`, `Pending` and `ReplaceState` (with `Persist()`), and reads back `GetTiming`, `GetComputedTiming` and `GetKeyframes`. CSS animations and transitions are the same handles, tagged with `AnimationName` or `TransitionProperty`. `TryDequeueAnimationEvent` hands out finish, cancel, remove and ready notifications in the order Web Animations schedules them. The effect `add` and `accumulate` composite operations and animation-wide `iterationStart`, `endDelay` and per-effect easing are supported.
- A page font status API: `GetFontFaces()` lists the `@font-face` faces with their descriptors and status (`PageFontFace`, `FontFaceStatus`), `LoadFontFaces` and `CheckFontFaces` load and test faces on demand, and `FontFacesChanged` with `TryDequeueFontFaceChange` report faces that were added or removed and faces that loaded or failed. `FontCatalog.StatusVersion` counts those changes.

- Input event fidelity, compared with a Chrome 156 trace (see "Input events" in `docs/events.md`): `PointerInput.ClickCount` for a host-supplied click count; `keypress` between `keydown` and `beforeinput`, with legacy `KeyboardEvent.KeyCode` and `CharCode`; `contextmenu` right after the secondary press and `auxclick` at its release; boundary events grouped as pointer then mouse, with the document included; `InteractivePage.ScreenOffsetX/Y`; pointer capture (`SetPointerCapture`, `ReleasePointerCapture`, `HasPointerCapture`, `PointerCaptureResult`, `gotpointercapture`/`lostpointercapture`, implicit release); and pen and touch input (`Width`, `Height`, `TiltX`, `TiltY`, `Twist`, `TangentialPressure`, `NotPrimary` on `PointerInput`, the same on `PointerEvent`; touch follows Pointer Events 11.3 with implicit capture).

### Changed

- A `touchstart`, `touchmove` or `wheel` listener on a window, document, document element or body is passive unless added with `EventListenerOptions.NonPassive`, so its `PreventDefault` is ignored (DOM Standard §2.7); it used to be cancelable.
- `InteractionOptions.WrapTabNavigation` now defaults to false: Tab past the last (or first) focusable element leaves the page (blur and `focusout` at the element, a window `blur`, and a window `focus` when Tab comes back), as in a browser. Set `WrapTabNavigation = true` for the old cycling.
- `InteractivePage.ScrollIntoView(Node)` is `element.scrollIntoView()`: it aligns the element's top to the top of the scrollport (block `start`). Use `ScrollIntoView(Node, in ScrollIntoViewOptions)` with `Block = Nearest` for the old "just reveal it" movement.
- The `scroll` events of a notched wheel (line or page units) wait for the next `Advance` frame instead of running with the wheel event, as in a browser; the position changes at once. A precise (pixel) wheel still reports them with the wheel event.
- A touch contact reports a pointer id other than 1 (the mouse's): a host id of 1 or none becomes 2. Compatibility mouse events of a touch come only after a tap, and the contact's end sends only pointer events out of the element.

### Fixed
- `InteractivePage.CaretPositionFromPoint` answers for points that are not on text, as `caretPositionFromPoint` does: beside a line it takes the nearest edge of the line's text, in the gap between blocks the start of the next block, below the last block the end of its text.
- Hit testing follows `clip-path` (CSS Masking 1 section 3): points outside a basic shape (`inset()`, `rect()`, `xywh()`, `circle()`, `ellipse()`, `polygon()`) or a box keyword reach whatever lies below; `path()`, `shape()` and `url()` clips are taken as their reference box.
- `pointercancel` reports where the contact last was (a cancel input without a position), has no buttons down and zero pressure; the compatibility `mousedown` after a tap has the primary button down; the `:hover` and `:active` states hold before the boundary and `mousedown` listeners run.
- When the element the pointer was last over is removed or moved, the pointer is over its nearest remaining ancestor: that element gets `pointerover` and `mouseover` (no `enter`, its ancestors stay entered), and the next move leaves it normally. A removal inside a shadow root no longer feeds the shadow root to the style state (an `ArgumentException`).
- `textContent`/`SetTextContent` with the characters an element already shows is a no-op only when the element holds just that text; child elements are still dropped.
- A sticky box that already lies past the end of its containing block (content overflowing a fixed-height scroller) follows the scrollport instead of stopping at the block's edge.

- A `display: contents` element with a `tabindex` (or any other focusable element with `display: contents`) can take focus and is in the Tab order (CSS Display 3 section 2.5).
- OneHtml 1.8.0-preview.5: a click toggles `MutableNode.Checked` instead of the `checked` attribute, and the cascade expands `flex`, `flex-flow`, `place-*`, `columns`, `grid-area`, `grid-row`, `grid-column` and `border-image` itself; the cascade front end no longer expands them again (the builder front end still does).
- Percentages in `rootMargin` and `scrollMargin` of an intersection observer resolve against the height for the top and bottom sides and the width for the left and right ones, and each side is truncated to whole pixels, as the reference browser does (the specification text says the width for every side).
- Page margin boxes follow Paged Media 3 section 5.3: margins, borders and padding take part in the sharing of an edge, `min-` and `max-` sizes apply, and a corner's size comes from the fixed-dimension rules. Media queries and viewport units in `@page` rules see the default page. Negative page margins and `page-orientation` (as `PageGeometry.Rotation`) work, and boxes with content but no height no longer force page-name breaks.
- Fragmentation: a float that does not fit moves whole to the next page or column, no break falls inside the border of an empty box, and an absolutely positioned box with a `top` against a multi-column container lands in the column at that offset. The static position of a block-level absolute box after text is the start edge of its container.
- `change` fired when a text control commits on blur, and the `change` of a select pick, are trusted events.
- A related target set on a reused pointer or mouse event was lost on the first dispatch that had listeners.

- A face of an `@font-face` rule that an edit needed after the page was made (an element gained a `font-family`) failed to load, because the host file lookup was only in place while the page was built. Edits flushed through the page now lay out with it.
- Inline boxes split over lines in right-to-left text: the start and end edges (margin, border, padding) sit on the physical sides of the box's direction, also around a left-to-right run, so the fragments of a wrapped `span` in an `rtl` paragraph match the reference browser. A position inside the split box takes its containing block from the first and last fragment (CSS2 section 10.1); an absolutely positioned box in a left-to-right run of a right-to-left block is left-aligned at its static position.
- `sub` and `sup` keep the line height they inherit, so a paragraph with a fixed `line-height` is as tall as in the reference browser and hit tests above raised text reach the paragraph. A block that holds only an inline with collapsed white space now collapses its margins through and still reports a box of no size for that inline.
- `elementFromPoint` and the hit tester treat a point that rounds to the far edge of the viewport as outside it, and `isolation: isolate` (with the other effects that paint as a stacking context) forms a stacking context for hit testing.
- At a device pixel ratio other than 1 the raster did not match a browser at the same ratio (SSIM 0.90 against Chrome at 1.5). Computed border widths are now whole device pixels, rounded down and at least one (CSS Backgrounds 4, line width snapping), so boxes are the size the browser gives them: a `1px` border at 1.5 is 0.667 CSS px, and `1.5px` is `1px` at a ratio of 1. Font ascent, descent and line gap are rounded in device pixels, with the one-pixel baseline adjustment the browser makes off a ratio of 1, so text sits on the browser's rows. A `double` border is drawn as whole device pixels (1+2+1 at four, not thirds spread over two rows). A page of boxes, borders and text at 1.5 now scores SSIM 0.9996 against Chrome, and borders of fractional widths match at ratios 1 to 2. Changing the ratio of an `InteractivePage` restyles the page, since border widths depend on it.

## [1.6.6] - 2026-12-06

### Fixed

- A host that paints through `InteractivePage.Repaint` (the retained display list) showed a focused text field or text area with no caret and no selection highlight: only `HtmlPage.Paint` passed the active control's edit view to the painter. `Repaint` now paints the focused control's caret, with its blink on the host clock, and its selection, as a full paint does; caret moves, blinks and selection changes update the retained list with damage. A host that sets `PaintOptions.Editing` itself still takes precedence.

## [1.6.5] - 2026-12-05

### Fixed

- Grid containers nested in grid containers took time that doubled with every level: each item was laid out once to learn its height and again to place it, so 25 levels took about 20 seconds and a few dozen never finished. An item's measured height and baseline are now kept for the layout, so the time grows with the depth, not with 2 to the power of it.

## [1.6.4] - 2026-12-04

Includes the fixes prepared as 1.6.3, which was not published.

### Fixed

- With classic scrollbars, `clientWidth` and `clientHeight` of a scroll container ignored the bars: a 150 by 100 `overflow: auto` box with a 400 by 500 child reported 150 by 100 while its scroll range already counted the bars. They now leave out the bars and the gutter `scrollbar-gutter: stable` keeps (135 by 85 for two 15 px bars, 140 by 90 with `scrollbar-width: thin`), as in Chrome and CSSOM View section 6, and `scrollWidth` and `scrollHeight` are at least that size. Pages without scrollbars (`ScrollbarMode.Hidden`, print, PDF) are unchanged.
- A scroll container that was a flex item (a list inside a flex column, for example) could be laid out without the gutter of its vertical scrollbar while it still had the bar: its rows ran the full width and were drawn under the bar. The trial layout flex makes to measure an item recorded that the content needed no bar and cleared the bar the real layout had found, so the real layout ran without room for it (and a list with an explicit width, as a flex item, grew by the bar instead of keeping its width). A trial layout no longer decides which bars a box has. An edited page (rows added or removed, so a bar appears or goes) now equals a fresh page, bars and gutters included.
- `text-overflow` set on a flex or grid container no longer puts an ellipsis on text in its anonymous items. The container is not a block container and the property is not inherited, so those items clip (CSS Overflow 3 §3).
- Activating a `<label>` (pointer press and release, `for=` or a control inside it) clicked the labeled control but left focus where it was, so `<label for=f>Branch</label><input id=f>` never focused the field. The labeled control is now focused first when it is focusable (HTML section 4.10.4; focusing steps in section 6.6.3), then clicked once, so a checkbox or radio still toggles once. A disabled control gets neither focus nor click, and a label click a listener cancels does neither.

## [1.6.2] - 2026-12-03

### Fixed

- `grid-template-columns: repeat(auto-fill, minmax(min(300px, 100%), 1fr))`, and the same with `max()`, `clamp()` or a percentage as the track minimum, made one track per item, so a card grid ran far past its container. A track minimum written with a math function or a percentage counted as zero when the repeats were counted. It now resolves against the grid container's content box when that size is definite (CSS Grid 2 section 7.2.3.2; CSS Values 4 section 10), for `auto-fill` and `auto-fit` and for rows with a definite height. A container with no definite size still makes one repeat.
- `scrollHeight` of a scroll container counted the end padding after the border edge of its last item, not after the item's margin edge. With a negative bottom margin on the last flex item, grid item or block child it was too large; and padding was also added after overflow that is not in-flow content (an overflowing descendant, a relative offset, a transform). The end padding now follows the bottom margin edge of the in-flow content, floats included, and the scrollable overflow reaches whichever is lower, as in Chrome (CSS Overflow 3 section 2.2).
- A table cell that spans rows and is taller than the rows it covers shared the missing height equally between them. It is now shared in proportion to the rows' heights, so an empty row stays empty and, when every covered row is empty, the last one takes it all. This is what Chrome does; CSS 2.2 section 17.5.3 leaves the split open.

## [1.6.1] - 2026-12-03

### Fixed

- With `border-collapse: collapse`, a box that is not a table part (a bordered `inline-flex` pill after a table row, for example) could lose its left and right borders and its radii, and show the row border on its top and bottom instead. The table cells' collapsed borders (CSS 2.2 section 17.6.2) were remembered by fragment slot, and a slot freed by a discarded trial layout (flex items, page fragmentation) kept the cell's entry when a later box took it. A new fragment now starts with no collapsed borders.

## [1.6.0] - 2026-12-03

### Changed

- Depends on RecursiveAI.OneImage and RecursiveAI.OneImage.Svg 1.11.3 (were 1.10.2). The two packages pin each other exactly, so a project that uses OneRender beside another library on OneImage 1.11 no longer fails restore with NU1608.

### Added

- `EventListenerOptions.NonPassive` asks for `passive: false`. `wheel`, `touchstart` and `touchmove` listeners on a window, document or body are passive by default (DOM Standard §2.7), and a non-passive wheel listener on window, document or body now holds the scroll back until it has run.
- Running elements (CSS GCPM 3 section 3): `position: running(name)` takes an element out of the flow, and `content: element(name)` in a page-margin box draws it there, with the keywords `first`, `start`, `last` and `first-except`. The element may hold any markup (images, flex or table layout, styled text) and is styled by the document's own sheets; `counter(page)` and `counter(pages)` inside it, for example in `::after`, give the number of the page it is drawn on. A running element belongs to the page of the first box that follows it in the document, and a page with none shows the one carried over from earlier pages. The margin boxes are page layers, so tagged PDF output draws them as artifacts. No public API changed.
- `.Pdf`: an outline (bookmarks) from headings. `HtmlPdfOptions.Outline` takes a `PdfOutlineOptions` (shallowest and deepest level, entry limit); each rendered `h1` to `h6` becomes an entry that goes to where the heading starts, nested by level. The low level has `DisplayListPdfWriter.AddBookmark`. Off by default.
- `.Pdf`: `PdfOutputOptions.Links` with `PdfLinkPolicy` (`All`, `Web`, `InternalOnly`, `None`) chooses which hyperlinks become link annotations. The default, `All`, writes what it wrote before.

### Fixed

- Painting no longer throws when a `text-shadow` blur radius is beyond the display list's range (for example `2555555px`); the blur is cut to the limit.

## [1.5.0] - 2026-12-02

The stable release of the 1.5.0 previews: live HTML pages from OneHtml's mutable document (structural edits, resize in place, synchronous layout queries, listeners that commit), classic scrollbars, `cursor`, `text-overflow`, variable fonts, and the arm64 fix. It depends on RecursiveAI.OneHtml 1.7.0 and RecursiveAI.OneFont 1.5.0. The changes since 1.4.0 are listed under this version and the previews below.

### Added

- Variable fonts (CSS Fonts 4 sections 2.2 to 2.4, 5, 7.1 and 7.2). A face with variation axes is shaped, measured, drawn and embedded at the instance the used properties choose: `font-weight` sets `wght` (clamped to the `@font-face` `font-weight` range, so one face with `font-weight: 400 900` serves every weight and no bold is faked), `font-stretch` sets `wdth`, `font-style: italic` sets `ital` (or `slnt` when that is all the face has) and `oblique <angle>` sets `slnt`, and `font-optical-sizing: auto` sets `opsz` to the font size in CSS px. The new properties `font-variation-settings` and `font-optical-sizing` are parsed, validated and inherited; `font-variation-settings` is applied last and wins. Static faces are unchanged. New public API: `FontVariationSettings`, `FontRequest.Variations` and `FontRequest.OpticalSizingAuto` with a constructor that takes them, `ResolvedFace.At(size)`, and `ComputedValues.FontVariationSettings` and `FontOpticalSizingNone`. `.Pdf` embeds each instance as its own font program; extracted text is unchanged. `GlyphRunView.FaceKey` now includes the axis coordinates of a non-default instance, so a host's glyph atlas keeps instances of one font apart (keys of other faces are unchanged).

### Changed

- Depends on RecursiveAI.OneFont 1.5.0, which reads the variation tables.

### Fixed

- Painting a page no longer throws "Coordinates must be finite and within ±1e9" when a `transform` produces a matrix the display list cannot store (for example `scale(5)` about the middle of a box a billion pixels wide, or a translation of 1e30px). Such a box and its descendants are not drawn, as for a transform that puts the box behind the viewer; an animated transform that reaches this state asks for a repaint instead of patching the list.

- A relative `url()` in a linked or `@import`ed style sheet now resolves against that sheet's own address, as CSS Values 4 section 4.5.1 says, not against the page. `background-image: url("../../img/red.png")` in `styles/deep/s.css` used to ask the resource resolver for a path under the page and draw nothing. This covers `background` and its longhands, `border-image-source`, `list-style-image`, `mask-image` and `cursor` (`CursorInfo.Url` is now absolute for a sheet's `url()`). Inline `<style>`, `style=""`, absolute and `data:` URLs, `#fragment` references and the builder front end are unchanged. A `url()` that reaches a property through `var()` resolves against the sheet that holds the declaration using the variable, not the one declaring the custom property; browsers use the latter, and the two differ only when a variable crosses sheets in different directories.

- A pointer move whose `mouseenter`, `mouseover`, `mouseleave` or `mouseout` listener commits edits to the mutable page (for example, one that opens a tooltip) no longer fails with "The target belongs to another document." The rest of the enter and leave events go to the same elements in the page as it is now, elements the listener removed are skipped, and the hovered element ends up in the current page.

## [1.5.0-preview.5] - 2026-11-30

A preview: it depends on RecursiveAI.OneHtml 1.7.0-preview.3.

### Fixed

- Depends on RecursiveAI.OneHtml 1.7.0-preview.3, whose node and value handles carry the same arm64 workaround (field order), so pages built through the mutable DOM no longer risk the same crash when fully optimized.
- A crash on Apple silicon and Linux arm64 (`AccessViolationException` in `StyledTree.SetReplacedSource`, and any other call that takes a `StyledNode` of a recycled slot) when the code is fully optimized, as it is once a method is hot or with `TieredCompilation` off. .NET 10.0.14's arm64 JIT addresses an array with the whole register that holds the handle's two ints instead of the index half, so a handle with a non-zero generation wrote far outside the column. `StyledNode` now stores the generation before the index, which makes the JIT shift the index out of the register first. The same runtime defect is not reachable through the other handle types, which hold a single int.

## [1.5.0-preview.4] - 2026-11-30

A preview: it depends on RecursiveAI.OneHtml 1.7.0-preview.2.

### Added

- Scrollbars. Scroll containers (`overflow: scroll`, or `auto` with content beyond the box) and the viewport get classic scrollbars: a gutter of 15 px (10 px thin) that takes room from the content box, and a track, arrow buttons and a thumb painted into the display list in Chrome's default look, light and dark. The thumb is a patched transform, so scrolling still needs no relayout and allocates nothing. `InteractivePage` handles presses on the buttons (a line), the track (a page towards the pointer) and the thumb (drag); a hit test over a bar answers the scroll container. New public enum `ScrollbarMode` (`Hidden`, `Classic`), `HtmlPageOptions.Scrollbars` (default Classic), `HtmlRenderOptions.Scrollbars` (default Hidden), `LayoutInput.Scrollbars` (default Hidden) and a `GeometryProbe.LayOut` overload that takes it. Paged output and PDF have none. `scrollbar-width` (`auto | thin | none`), `scrollbar-color` (`auto | <thumb> <track>`, inherited) and `scrollbar-gutter` (`auto | stable [both-edges]`), validated by `StyleValidation.Validator`. See `docs/layout-conventions.md`.
- `text-overflow: ellipsis` and `text-overflow: <string>` (CSS Overflow 3 §3) on block containers whose `overflow` is not `visible`. A line whose inline content passes its inline-end edge (the right edge, or the left with `direction: rtl`) keeps the whole grapheme clusters that leave room for the ellipsis, hides an atomic inline that crosses the cut, and draws U+2026 (three full stops when no font has it) or the string in the block's style, with the block's text decoration. The first character or atomic inline of a line is clipped, never replaced. Layout, `scrollWidth` and hit testing are unchanged; the cut text is neither drawn nor extracted from a PDF. `ComputedValues.TextOverflow` and `TextOverflowString` expose the value. The two-value form is not supported (the declaration is dropped), and the ellipsis does not follow scrolling of the box: it stays at the end of the unscrolled line.

### Changed

- Interactive pages now reserve classic scrollbar space by default. With `HtmlPageOptions` (and so `InteractivePage`), a box with `overflow: scroll`, or `overflow: auto` and content beyond its box, keeps a 15 px gutter at its inline-end (and bottom) edge that narrows its content box, and a document taller or wider than the viewport narrows the initial containing block by 15 px and paints a bar there, so layout, `clientWidth`, scroll ranges and pixels differ from earlier versions on pages that scroll. Pass `ScrollbarMode.Hidden` in `HtmlPageOptions.Scrollbars` for the earlier behavior, or `scrollbar-width: none` on an element. One-shot renders do not change: `HtmlRenderOptions.Scrollbars` (`HtmlRender.ToImage`, the Razor image path) defaults to Hidden, and so do `LayoutInput`, paged output and PDF output; set `ScrollbarMode.Classic` for a window-like picture. `GeometryProbe.LayOut` keeps the earlier layout.
- A box that is a scroll container with `overflow: auto` no longer gets a bar for content that ends inside its padding box.

### Fixed

- `InteractivePage.GetBoundingClientRect(MutableNode)`, `OffsetWidth` and `OffsetHeight` answered an empty box for an element inserted in the same transaction when showing the edits rebuilt the page (a style sheet added, or a box-read attribute changed): the query object was taken before the flush replaced it. They now flush first.
- A listener that commits edits and asks for layout no longer upsets the rest of the event. Nested dispatches (a focus change inside a listener) each get their own path, so the outer event's remaining listeners run on its own path; the event's `Target` and `CurrentTarget` follow the renumbering; and the default actions after a click or press (checkbox toggle with `input` and `change`, label forwarding, submit and reset, focus on press, blur and focus events) go on with the elements the event was dispatched at, found again in the new snapshot.

## [1.5.0-preview.3] - 2026-11-30

A preview: it depends on RecursiveAI.OneHtml 1.7.0-preview.2.

### Added

- The `cursor` property (CSS UI 4 section 5.1): `[ <url> [ <x> <y> ]?, ]* <keyword>` with every keyword, inherited, validated by `StyleValidation.Validator` (an invalid value is dropped). `InteractivePage.GetCursor(x, y)` returns the used cursor at a viewport point as a `CursorInfo` (keyword, first `url()` as written, hotspot): the `cursor` of the topmost element hit, with `auto` resolved to `text` over text and editable text controls and `default` elsewhere, and `default` outside the viewport. New public types `CursorKind` and `CursorInfo`; `ComputedValues` gains `Cursor`, `CursorUrl`, `CursorHasHotspot`, `CursorHotspotX` and `CursorHotspotY`. The engine draws nothing and never fetches the image. Buttons, selects, summaries, progress, meter and non-text inputs get `cursor: default` from the control defaults, as in Chrome.

### Fixed

- Inline `<svg>` painted with `currentColor`, `fill`, `stroke`, `stop-color`, `flood-color` or `lighting-color` took any colour the SVG renderer could not read (`oklch()`, `oklab()`, `lab()`, `color()`, `color-mix()`, `light-dark()`, relative colours, and `var()` holding them) as black. These properties now reach the renderer as the computed colour, in `rgb()`/`rgba()` with alpha kept, and `light-dark()` follows the element's used colour scheme. The svg's own `color`, including the light text colour of a dark scheme, is what `currentColor` means inside it.
- `flex: <number>` now expands to a `0%` flex basis, as Flexbox §7.2.3 says, not `0px`. In an auto-height column the percentage is indefinite and falls back to the content size, so `flex: 1; min-height: 0` sizes the item and the container to the content, as Chrome does, instead of giving the item no height. `flex: 1 1 0px` keeps its definite zero basis.

## [1.5.0-preview.2] - 2026-11-30

A preview: it depends on RecursiveAI.OneHtml 1.7.0-preview.2. Source note: with the new `InteractivePage.Focus(MutableNode, ...)` overload, a bare `Focus(default)` is ambiguous; write `default(Node)` or call `Blur()`.

### Added

- `InteractivePage.Focus(MutableNode, ...)` and `FocusedMutableNode`: focus an element of the mutable document the page follows, with the same steps and events as `Focus(Node, ...)`. Pending edits are shown first, so an element inserted in the same transaction can be focused. The null node clears focus; an unattached element or one of another document returns `InputOutcome.None`.

### Changed

- The OneHtml dependency is now 1.7.0-preview.2. A page that follows a mutable document carries its live styles across each flush (unchanged styles, hover, focus, active and form state move through the node map) instead of building them again, and releasing a removed node before the flush no longer builds the page again.

### Fixed

- A listener that changed the document and asked for layout while its pointer, mouse, wheel, key, focus, input, composition, clipboard or scroll event was being dispatched could lose the rest of its work: the page's hover refresh fired pointerover and pointerenter on the pooled event object that was still mid-dispatch, which threw "already being dispatched" and was swallowed. Events fired while their pooled object is in use now use a fresh one; steady-state dispatch still allocates nothing.
- An empty text field kept its placeholder colour (#757575, or the `::placeholder` rule) only until the first restyle: after a focus change, blur or hover the placeholder painted in the field's own text colour. Restyling now gives the placeholder text its colour again.
- The page's style rules and `style` attributes now style the shapes of an inline `<svg>`. Before, only presentation attributes reached them. Selectors (class, id, type, descendant, `:hover` on an ancestor), `fill`, `stroke`, `opacity`, `display`, `visibility` and the other presentation properties follow SVG 2 section 6: author rules and the `style` attribute beat presentation attributes, which beat inherited values, including `fill`, `color` and `font-*` passed down from HTML ancestors. A class, state or attribute change on a shape repaints it in place on an `InteractivePage`, including one that follows a mutable document. `.Pdf` gets the colours too, since it draws the same display item.
- A `<button>` with `display: flex`, `inline-flex`, `grid` or `inline-grid` lays out its children as a `div` with that display does (HTML 15.5.2). `align-items`, `align-content` and `justify-content` now place the children, instead of the button pushing them down by the block-centring padding or centring grid rows, and an inline-flex or inline-grid button sits on the line at the same height as the equivalent `div`. Buttons that are not flex or grid containers are unchanged.

## [1.5.0-preview.1] - 2026-11-30

A preview: it depends on RecursiveAI.OneHtml 1.7.0-preview.1, the first OneHtml release with the mutable document.

### Added

- `InteractivePage.Resize`, `SetDevicePixelRatio` and `SetViewport`, with `ViewportWidth`, `ViewportHeight`, `DevicePixelRatio`, `MaxViewportSize` and `MaxDevicePixelRatio`: the page lays out again in place for a new viewport size or device pixel ratio. Media queries (`width`, `height`, `aspect-ratio`, `orientation`, `resolution`) are evaluated again, viewport units and the initial containing block follow, and painting snaps to the new ratio. The page object, listeners, focus, hover, scroll positions (clamped to the new scrolling areas, with `scroll` events), form state including an IME composition, and running transitions and animations carry over. The element under the last pointer position is looked up again. A call that changes nothing does nothing and allocates nothing. See `docs/game-hosts.md`.

- `InteractivePage.Create(MutableDocument, ...)` and the members `MutableDocument`, `HasPendingChanges`, `Flush`, `NodeOf`, `MutableNodeOf`, `ReleaseState`, `GetBoundingClientRect(MutableNode)`, `OffsetWidth(MutableNode)`, `OffsetHeight(MutableNode)`, `MutableElementFromPoint`, `MutationFlushCount`, `MutationRebuildCount` and `LastMutationRebuildReason`: a page that follows OneHtml's mutable document. Inserting, removing and moving elements and text, attribute, class, inline-style and text changes and `SetInnerHtml` are shown in place at the next flush (an explicit `Flush`, the next input or `Advance`, or a layout query, which commits pending edits first), restyling only what the change reaches. Several commits between flushes merge. Listeners, focus, hover, scroll positions, form state and running transitions and animations of nodes that stay are kept; a removed focused element is blurred (HTML focus fixup); a removed node that is inserted again keeps its form state and listeners. The result equals a page created from the document as it is. A change to a style sheet, to content that is built specially (form controls, tables, fieldsets) or to attributes that boxes read directly builds the page again, keeping the same state. A query with nothing pending allocates nothing. See `docs/game-hosts.md`.

- `EventDispatcher.ListenerExceptionHandler`, `ListenerExceptionCount` and `LastListenerException`, the delegate `ListenerExceptionHandler` and `InteractionOptions.ListenerExceptionHandler`: a listener that throws is reported to the handler (HTML "report an exception") and dispatch goes on. With no handler the exception is counted and dropped.

### Fixed

- `InteractivePage.SetTextContent` follows the DOM `textContent` setter (string replace all): it works on an empty element, on elements with element children or several children, and with the empty string, and the result equals a page created from the equivalent HTML. An element with one text child that stays one text child is still updated in place with no allocation. Listeners, focus, hover, scroll and form state of the nodes that stay are kept; focus on a removed element is fixed up and the hover moves to the element now under the pointer. `style`, `script`, `textarea`, `title`, `option`, `optgroup`, `select`, `template` and non-HTML elements stay refused, as do content holding `style`, `link` or `script` elements and, under style sheets that use `:empty` or `:has()`, any change but one text child for another.
- An exception thrown by an event listener no longer aborts the dispatch or reaches the caller (DOM Standard inner invoke): the remaining listeners and phases run and `preventDefault` still decides the default action. `OperationCanceledException` still propagates.
- A page created with a `DevicePixelRatio` other than 1 now answers `resolution` media queries with that ratio (they saw 1).

## [1.4.0] - 2026-11-06

### Added

- `TagRole.Note`, `Reference`, `TOC`, `TOCI` and `Formula` (values 30 to 34; existing values unchanged), accepted by `DisplayList.BeginTag` and written by `.Pdf` as the structure types `Note`, `Reference`, `TOC`, `TOCI` and `Formula`. A formula keeps its alternative text.
- `ArtifactType` (`None`, `Pagination`, `Layout`, `Page`, `Background`), `ArtifactSubtype` (`None`, `Header`, `Footer`, `Watermark`), the overload `DisplayList.BeginTag(ItemId, ArtifactType, ArtifactSubtype)` and `DisplayItem.ArtifactType` / `ArtifactSubtype`. `.Pdf` writes the kind as `/Artifact <</Type … /Subtype …>> BDC`. The kind is part of the item's content hash. Output without a kind is unchanged, and the display-list format version is unchanged.
- Package validation against 1.3.3 on every package.

### Documentation

- `docs/display-list.md` states what `LocalBounds`, `RootBounds` and `LayerBounds` hold for each push item (a clip carries its shape's bounds; the other pushes have none). `docs/pdf.md` describes the new roles and artifact kinds and `DiagnosticKind.MissingGlyph`.

## [1.3.3] - 2026-11-04

### Fixed

- `.Pdf`: text after a colour emoji was invisible. The emoji's text layer is written in render mode 3, and the writer kept that mode for every later text object; each run now sets its own mode.
- `HtmlPdfResult.Diagnostics` now carries a `DiagnosticKind.MissingGlyph` diagnostic when a character has no glyph in any font, naming the fonts package that covers it (one per package, one per character no package covers).
- Text that overflows the page area sideways in a PDF (a table that cannot be narrower than its widest word, a long unbreakable word) is no longer cut at the content box: it is drawn into the side margins (at most `min(margin, 0.24 × content width)` per side, so it never reaches a neighbouring page), and stays extractable while it starts inside that region; text that starts beyond it (a whole table cell, say) is still cut and is not in the PDF. Rows cut at a page break were not the cause: they already continue on the next page.

### Added

- `DiagnosticKind.MissingGlyph`.

### Changed

- The build pins .NET SDK 10.0.403 or later (security fix in the SDK).

## [1.3.2] - 2026-10-31

### Fixed

- A character no font has is never drawn as the font's missing-glyph box in a PDF, whatever the profile (it was drawn under `PdfProfile.None`, and OnePDF's `PdfAConverter` refused such files under ISO 19005-2 6.2.11.8). The slot keeps its advance, draws nothing, and the text stays extractable. The raster backend skips the box too.
- The repeated `thead` and `tfoot` rows of a table that spans pages were placed one row height outside the page area, so they were clipped away on every continuation page of a PDF or image. The header now sits at the top of the page area and the footer follows the last row, both inside the page.

### Added

- `RecursiveAI.OneRender.Fonts` ships Noto Sans Symbols 2 (2.008, the release file byte for byte, with its OFL.txt) as a fallback-only face (`DefaultFonts.FallbackFaces`): stars, arrows, dingbats and similar symbols render with the default fonts alone. No family name or generic family selects it, and `RecursiveAI.OneRender.Fonts.Noto.Symbols` (the same file) does not register it twice.
- A test renders the eight document templates, converts them to PDF/A-2b with `PdfAConverter`, and `tools/pdf/run-verapdf-pdfa.sh` validates the converted files with veraPDF.

### Changed

- OnePdf 1.15.1 (was 1.11.1).

## [1.3.1] - 2026-10-28

### Changed

- OneHtml and OneHtml.Accessibility 1.5.1.

### Fixed

- A hover, focus or press change over a range styled by a state rule on its parts (`input:hover::-webkit-slider-thumb`) no longer allocates: it was about 800 bytes a pointer move in the cascade and is now 0 B in steady state.

## [1.3.0] - 2026-10-28

### Added

- An `input type=range` is styled through its parts. `::-webkit-slider-runnable-track`, `::-webkit-slider-thumb` and the standard and `-moz-` names for them (OneHtml 1.5.0) set the track's and thumb's size, background, border, radius, shadow and margin (the `margin-top: -4px` centring idiom too). The range is as high as its track, the track is centered in the input, and the thumb moves along the track's content box with the value. `appearance: none` on the input or the thumb switches from the native look to the author's boxes. The native look is unchanged: a native thumb is 16 px whatever its rule says, and the input's own border and background stay unpainted.
- A rule such as `input:hover::-webkit-slider-thumb` restyles the range in place. A page whose only rules that combine a state with a pseudo-element name range parts no longer builds the page again on every hover, focus or press.
- Dragging a range follows the thumb as laid out (a styled thumb's width and the track's border and padding), and mirrors in a right-to-left range.
- New styled-node kinds `SliderContainer`, `SliderTrack` and `SliderThumb`, and `ControlKind.RangeThumb`.
- A `range-parts` geometry and pixel set of six pages (custom sliders, native with styled parts, the parts' box model, states, ranges in flow, dark scheme).

### Changed

- OneHtml and OneHtml.Accessibility 1.5.0.
- A range with `appearance: none` is 129 px wide like a native one (it had no size), and its baseline is the bottom border edge under both appearances.

## [1.2.0] - 2026-10-27

### Added

- Form-state selectors follow live form state: `:checked`, `:indeterminate`, `:disabled`, `:enabled`, `:read-only` and `:read-write` (with `:checked + label`, `:has(:checked)`, disabled `fieldset` and radio groups) restyle when the user clicks or uses the keyboard, and after `SetChecked`, `SetIndeterminate`, a selected option, a form reset or a `disabled` attribute edit, and equal a page parsed with that state. A host can style `appearance: none` checkboxes and radios with these selectors.
- `InteractivePage.SetIndeterminate` and `IsIndeterminate`.
- A text control's selection highlight takes its `color` and `background-color` from `::selection` rules.
- `color-scheme` (`light`, `dark`, `light dark`, `only`) and the system colors under it (`Canvas`, `CanvasText`, `Field`, `ButtonFace`, `GrayText`, `Highlight`, `AccentColor` and the rest, with Chrome's light and dark values), `light-dark()` by the element's used scheme, and the dark canvas of a dark root. `ColorSchemes`, `ComputedValues.ColorScheme` and `DarkScheme`.
- `HtmlPageOptions.PrefersDarkColorScheme`, `HtmlRenderOptions.PrefersDarkColorScheme` and `StyleTable.PrefersDarkScheme`: the host's preferred scheme, used by `color-scheme: light dark` and `prefers-color-scheme`.
- Native form controls in Chrome's dark palette: fields, buttons, selects and list boxes, checkboxes and radios, range, progress and meter, disabled states, the focus ring and the select popup.
- `accent-color` follows Chrome's contrast rules: the check mark is white or dark by contrast, and a range or progress track turns dark under a light accent (and light under a dark accent in the dark scheme); the track border leaves a ring over the filled part.
- `::placeholder` rules set the `color` of a text control's placeholder; the default is `#757575` under both schemes.
- A `forms-themed` geometry set and pixel-similarity runs under a dark preferred scheme (`GEOMDIFF_PREFERS_DARK`).

### Changed

- OneHtml and OneHtml.Accessibility 1.4.0.
- Hover, active and focus on an HTML page, and form state changes, go through OneHtml's live cascade: restyling allocates nothing once warm (a hover on the 1,000-node HUD page was about 24 KB).
- `@keyframes` come from OneHtml's resolved keyframes: `@layer` and origin precedence, `var()` per element, merged offsets. Animations that are already running keep the keyframes they started with.
- `OneRender.Interaction.ElementStateChange` now has the same name as a type OneHtml 1.4.0 added to `RecursiveAI.OneHtml.Css`. Code that imports both namespaces needs a using alias or a qualified name.
- Light-scheme paint, measured from Chrome again: the track border of a range and progress is drawn over the filled part, the focus ring has a 1 px white outer ring, the selected option of an unfocused list box is `#cecece` (was `#cbcbcb`), a disabled list box is white with a `#e2e2e2` border, and the textarea resizer has a light second stroke.
- The range thumb is item part 6 and its ring part 8 of the control's ids (the parts of the track and the thumb are painted separately).

## [1.1.0] - 2026-10-27

### Added

- `InteractivePage.SetTextContent`, `SetClassName`, `AddClass`, `RemoveClass`, `ToggleClass`, `SetAttribute`, `RemoveAttribute`, `GetTextContent`, `GetClassName` and `GetAttribute`: change the text of an element with one text node, and classes and attributes (`disabled`, `hidden`, `style`, `checked`, `value`, `href`, `tabindex`, `name` ...) of HTML elements, after the page was created. The page restyles, lays out and paints incrementally where it can (otherwise it is built again from the edited document), keeps focus, hover, scroll and form state, moves focus off an element that stops being focusable, and equals a page created from the equivalent HTML. Text changes allocate nothing once warm; class and attribute changes make a new OneHtml document snapshot (about 0.8 MB on a 1,800-node page; attributes a control reads when its boxes are made, such as `value`, `checked` and `type`, rebuild the page, about 7 MB). Use text, `transform`, `opacity` or a hover rule for per-frame changes. See `docs/game-hosts.md`.

### Fixed

- A radio group whose checked radio is the page's first tab stop kept the wrong stop (the first or last radio instead of the checked one).
- `InteractivePage.SetValue` threw a `NullReferenceException` on a text control that had never been focused.

## [1.0.1] - 2026-10-27

### Fixed

- **WebAssembly:** `HtmlPage`, `InteractivePage` and `LivePage` crashed the Mono runtime (`Assertion: should not be reached at class-accessors.c`, or `memory access out of bounds`) on the first garbage collection after the first page, in Debug and Release builds alike. `ComputedValues.Initial` was a large `static readonly` struct, and Mono on 32-bit WebAssembly does not keep the references held by such a static alive across a collection. `ComputedValues.Initial` is now a `ref readonly` property over a heap object (source compatible; code compiled against 1.0.0 must be recompiled).
- A `LivePage` over a `StyledTree` with no nodes no longer loops until memory runs out.
- Sequential focus navigation treats a radio button group as one tab stop: Tab lands on the checked radio (first or last in the direction of travel when none is checked), including checkedness set after creation with `SetChecked` or by the user. Arrow keys move within the group and check the new radio.

### Changed

- The browser-wasm smoke app now runs in headless Chrome in CI, in Debug (interpreter, no native relink) and Release, instead of only being published.

## [1.0.0] - 2026-10-27

First release. All packages share one version.

### Added

- **RecursiveAI.OneRender** (the engine; depends on OneHtml and OneFont only)
  - Styled-node tree with typed computed values, fed by OneHtml's DOM and cascade or by a C# builder (`StyledTree`); box tree; incremental layout into a fragment tree.
  - Layout: block and inline formatting, margin collapsing, floats, positioning (relative, absolute, fixed, sticky), overflow and scrolling, flexbox, grid with subgrid, the CSS table model, multi-column, intrinsic sizing, aspect-ratio, bidi text with OneFont shaping and line breaking, `@font-face` (WOFF and WOFF2).
  - Paged media: fragmentation, `@page`, margin boxes, page counters, named pages, `string-set`, `target-counter`, leaders, repeated table headers and footers (until 1.3.2 the repeated rows were placed outside the page area and clipped away on continuation pages).
  - Paint into a retained, versioned display list with stable item IDs and damage regions: backgrounds, gradients, borders and radii, shadows, transforms, opacity, blend modes, clip paths, masks, filters, images, inline SVG, generated content and lists. Transform and opacity changes patch the list without relayout.
  - Interaction: hit testing, DOM-standard events (capture, target, bubble, `preventDefault`), focus, scrolling with scroll snap, text selection, CSS Transitions and Animations on the host's clock, synchronous layout queries.
  - Form controls with Chrome's default look, text editing with caret, selection, undo, clipboard hooks and IME composition, and the `select` dropdown as an overlay in the same display list.
  - Incremental restyle, relayout and repaint equal a full recompute; steady-state frames and the common incremental changes (hover, text change, one subtree relayout, transform and opacity animation) allocate nothing.
  - Layout explanation and box-to-source mapping, off by default.
  - NativeAOT-, trim- and WebAssembly-clean; no network, clock or process access.
- **RecursiveAI.OneRender.Image**: display list to pixels (`HtmlRender.ToImage`, `DisplayListRasterizer`) through OneImage; inline SVG; colour bitmap glyphs.
- **RecursiveAI.OneRender.Pdf**: display list to PDF (`HtmlPdf.ToPdf`, `DisplayListPdfWriter`) through OnePdf core: tagged by default from HTML semantics, `/ToUnicode` and `/ActualText`, font subsetting, PDF/UA-1 and PDF/A-2a profiles, rasterized islands where PDF cannot express an effect.
- **RecursiveAI.OneRender.Razor**: `RazorRenderer` renders a Razor component to HTML, PDF or an image in one call, with `wwwroot` and static web asset resolution and `AddOneRender()`.
- **RecursiveAI.OneRender.Accessibility**: rendered page facts (boxes, paint order, visibility, text boxes, background colours) in OneHtml's `RenderedFacts` shape.
- **RecursiveAI.OneRender.Fonts**: Liberation Sans, Serif and Mono, Carlito and Caladea, unmodified, with their OFL texts.
- **RecursiveAI.OneRender.Fonts.Noto.\*** (29 script packages), **.Fonts.Cjk** and **.Fonts.Emoji**: opt-in script coverage; the engine names the package that covers any missing glyph.

### Known limitations

- Tagged PDF/UA-1 output with full complex-script sentences (Arabic, Devanagari, Thai) can fail veraPDF rule 7.21.7, because glyphs inside multi-glyph clusters have no `ToUnicode` mapping. Extracted text is still correct.
- Vertical writing modes, date/time/color pickers, file input, `datalist`, CSS footnotes, scroll-driven animations and view transitions are not implemented.
- `<img>` of an SVG file is not drawn; inline `<svg>` is.
- Container queries and `@scope` depend on OneHtml support that is not yet available.
- WOFF2 fonts on browser WebAssembly need decoded bytes from the host (the platform has no Brotli).

[1.7.0]: https://github.com/recursive-ai-oss/onerender-csharp/releases/tag/v1.7.0
[1.6.6]: https://github.com/recursive-ai-oss/onerender-csharp/releases/tag/v1.6.6
[1.6.5]: https://github.com/recursive-ai-oss/onerender-csharp/releases/tag/v1.6.5
[1.6.4]: https://github.com/recursive-ai-oss/onerender-csharp/releases/tag/v1.6.4
[1.6.2]: https://github.com/recursive-ai-oss/onerender-csharp/releases/tag/v1.6.2
[1.6.1]: https://github.com/recursive-ai-oss/onerender-csharp/releases/tag/v1.6.1
[1.6.0]: https://github.com/recursive-ai-oss/onerender-csharp/releases/tag/v1.6.0
[1.5.0]: https://github.com/recursive-ai-oss/onerender-csharp/releases/tag/v1.5.0
[1.4.0]: https://github.com/recursive-ai-oss/onerender-csharp/releases/tag/v1.4.0
[1.3.3]: https://github.com/recursive-ai-oss/onerender-csharp/releases/tag/v1.3.3
[1.3.2]: https://github.com/recursive-ai-oss/onerender-csharp/releases/tag/v1.3.2
[1.3.1]: https://github.com/recursive-ai-oss/onerender-csharp/releases/tag/v1.3.1
[1.3.0]: https://github.com/recursive-ai-oss/onerender-csharp/releases/tag/v1.3.0
[1.2.0]: https://github.com/recursive-ai-oss/onerender-csharp/releases/tag/v1.2.0
[1.1.0]: https://github.com/recursive-ai-oss/onerender-csharp/releases/tag/v1.1.0
[1.0.1]: https://github.com/recursive-ai-oss/onerender-csharp/releases/tag/v1.0.1
[1.0.0]: https://github.com/recursive-ai-oss/onerender-csharp/releases/tag/v1.0.0
