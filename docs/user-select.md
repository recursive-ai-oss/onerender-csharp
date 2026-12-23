# user-select

CSS Basic User Interface 4 §6.1. The engine computes the property and answers the used value; it selects text itself only when `InteractivePage.PointerSelectsText` is on (see [selection.md](selection.md)); otherwise a host that implements selection and copy reads the value per element.

## Computed value

- Not inherited, initial `auto`, the computed value is the specified keyword (`auto`, `text`, `none`, `contain`, `all`). `inherit` takes the parent's computed keyword.
- `-webkit-user-select` is a legacy alias (CSS Compatibility §3). The two spellings compete as one property: `!important` first, then origin, then the later declaration of the same rule or style attribute; across different rules the standard spelling wins.
- The user agent style sheet gives `select` the value `none`.
- `getComputedStyle().userSelect` and `ComputedStyleSerializer` return the keyword; `::before` and `::after` compute `auto` unless an author sets them.
- `ComputedValues.UserSelect` is the typed value.

## Used value: `LayoutQueries.GetUsedUserSelect`

For an element, or a text node through its parent. The result is never `auto`.

1. A written keyword other than `auto` is used as written (including `contain` on a non-editable element).
2. For `auto`:
   - on `::before` and `::after` the used value is `none`;
   - on an editable element it is `contain`: an editing host (an element with `contenteditable` true or `plaintext-only` whose parent is not editable, or the document element in design mode), or a `text`/`password`/`search`/`email`/`url`/`tel`/`number` input or `textarea` that is neither disabled nor read-only;
   - otherwise the parent's used value when that is `all` or `none`, else `text`.
3. `::first-letter` and text read their parent; `none` is returned for a node no page shows.

## Where this differs from Chrome 156 (black-box probe)

- Chrome drops `user-select: contain` as invalid (`CSS.supports` is false, the computed value stays `auto`); the specification and WPT `user-select-computed-contain` accept it, and so do we.
- Chrome reports a child of a `none` or `all` element as `none` or `all` in `getComputedStyle`; the specification and WPT `user-select-inheritance` require `auto`, and we report `auto` (the used value carries the pass-through).
- Chrome's user agent sheet has no `select { user-select: none }`; the rendering sheet we use does.
- Chrome computes `auto` on contenteditable elements and text controls; so do we (`contain` is the used value).
