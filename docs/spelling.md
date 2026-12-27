# Spellchecking

The page checks the spelling of editable text through a host, and draws what the host reports. The engine has no dictionary: the host brings one (an operating system service, a word list) and answers on the page's thread. Without a host nothing is requested, kept or drawn.

```csharp
page.SpellingHost = new MyHost(); // an ISpellingHost
```

## What is checked

- A `textarea`, an `input` with no `type`, `type=text` or `type=search`, and an editing host (`contenteditable`, design mode).
- The `spellcheck` attribute (HTML §6.8.8) of the element or its nearest ancestor that has a valid one decides: `true` or the empty string checks, `false` does not. An element inside a host with `spellcheck=false` is skipped.
- With no attribute a disabled or read-only field is not checked, nor is a password or any other `input` type. An explicit `spellcheck=true` checks a read-only field and an `input` of any type but `password`.
- A field or host is read when it gets focus (or when the host is set while it has focus) and after each edit. Fields that were never focused are not asked about.

## What the host is asked

`ISpellingHost.RequestCheck(SpellCheckRequest)`: one paragraph. A paragraph is the text of one block of an editing host (a `br`, an image or control, or an element with `spellcheck=false` also ends one), or one line of a `textarea`; a single-line field is one paragraph. The request carries the text, the language from `lang`, and the paragraph's words by UAX #29 word boundaries (segments with a letter and no digit; Han, kana and bopomofo letters do not count, since UAX #29 cuts those scripts at every character and no segment is a word); a host that segments for itself can ignore them, but a range it reports is cut down to the parts that lie on listed words, so such text is never marked. A paragraph with no listed word is not sent.

Return true to take the request and answer, now or later, with `InteractivePage.CompleteSpellCheck(request, ranges)` on the page's thread. Return false to decline: the paragraph is not asked about again until its text changes or `InvalidateSpelling()` is called. An answer for a paragraph that changed meanwhile is ignored (the page asked again), ranges outside the text are dropped, and so are overlapping ones.

An edit asks again only for the paragraphs whose text changed. Marks outside the changed part of an edited paragraph stay while the new answer is awaited. A word the caret is in while the user types is left unmarked, and checked once the caret leaves it.

## What is drawn

A misspelled range gets the user agent's squiggle: a red line at three quarters opacity, one device pixel thick, stepping through three rows over six pixel columns, starting at the first pixel of the word, its top two pixels under the baseline (measured from Chrome 149 captures of a text area, a field and an editing host; `testdata/spelling`). Above 1x the wave is Chrome's scaled zigzag: one device pixel per column, a triangle 6 CSS px wide and half that high, opaque red about 1.5 CSS px thick, no fringe (captures at 1.5 and 2, `testdata/spelling/chrome-dpr-*.png`; it lines up to a pixel, Chrome anti-aliases its stroke and ours is whole pixels). A single-line field clips it to its content box, as Chrome does.

`::spelling-error` (CSS Pseudo-Elements 4 §3) changes it: `background-color` fills behind the glyphs, and `text-decoration-line`, `-style` and `-color` draw the author's decoration instead of the squiggle. `color` and `text-shadow` on the highlight apply to the marked glyphs only (drawn over the text from the range's own glyphs), and `text-decoration-thickness` sets the thickness of the author's decoration lines. `::grammar-error` is computed by the cascade but nothing draws it: the host seam reports spelling only. Text in vertical writing modes is not marked.

While a page has marks, `InteractivePage.Repaint` paints the whole list rather than patching it.

## Suggestions and replacement

For a context menu: `TryGetMisspellingAt(x, y, out misspelling)` finds the marked word under a viewport point (the `contextmenu` event's `clientX` and `clientY`), `RequestSuggestions(misspelling, done)` asks `ISpellingHost.RequestSuggestions`, and `ReplaceMisspelling(misspelling, text)` puts the text in: `beforeinput` and `input` fire with `inputType` `insertReplacementText` and the text as `data`, the edit is one undo step. If the text there is no longer the word, nothing happens. After the user adds or ignores a word, `InvalidateSpelling()` checks everything again.

## Not done

Grammar checking, per-word language, and the spell checker's own context-menu items (the host draws the menu).
