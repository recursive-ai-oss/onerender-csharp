# Find in page

`InteractivePage.FindText(query, FindOptions)` does what the find bar of a browser does, without the bar: the host owns the bar and the keys, the engine owns the search, the highlights and the scrolling.

## What is searched

- The text nodes that have boxes, in tree order. Hidden text (`display: none`, `hidden`, what `content-visibility: hidden` skips), `script`, `style`, `template`, `noscript`, `head`, `select` and `option` are skipped.
- Text in `hidden="until-found"` content is searched. A match there reveals it when it becomes the active one: `beforematch` fires and the attribute is removed (`RevealHiddenUntilFound`). A listener may change the document: the page is searched again and the same match stays active; when the listener took it away, the one in its place is revealed instead.
- A run of white space in the page or the query matches one space. A match can span inline elements (`hel<b>lo</b>`) but not blocks (the nearest ancestor that is not inline-level) or a `br`.
- The values of `input` fields of the text types (not `password`) and of `textarea`, as separate runs. Their matches have `FindMatch.InControl` set; the offsets are into the value.
- Case is ignored unless `FindOptions.MatchCase`; `FindOptions.WholeWord` rejects a match that touches a letter or digit. Accents are not folded.
- At most 10,000 matches in 4,000,000 characters of text.

## Calls

| Call | Does |
|---|---|
| `FindText(query, options)` | Searches, highlights all matches, makes the first at or below the top of the viewport (else the first) active; returns the count. An empty query clears. |
| `FindNext(forward)` | Moves the active match, wrapping. |
| `FindCount`, `FindActiveIndex`, `FindMatches` | The state; read again after the document changed (they search again by themselves). |
| `ClearFind()` | Removes the highlights; the selection stays. |

The active match becomes the document selection (so a copy takes it; matches in a control do not select) and is scrolled to the middle of the viewport unless it is already inside it. Nested scroll containers are scrolled too.

## Painting

Highlights are part of the paint (the same path as misspelled text): every match has a `#ffff00` background, the active one `#ff9632`, with black text, as the find of the reference browser draws them. The host repaints (`Repaint`) after each call. While a search is active every paint is a full paint of the changed frame rather than a patch.

## Not done

`::search-text` (and `:current`) are not styled by author rules; diacritics are not folded; text inside closed `details` is not searched.
