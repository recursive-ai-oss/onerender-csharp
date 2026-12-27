# Editing hosts

An element with `contenteditable` (true, empty, or `plaintext-only`), or a document with `InteractivePage.DesignMode` on, is an editing host (HTML §6.8). Text controls (`input`, `textarea`) keep their own editing session ([forms.md](forms.md)); everything below is about text that belongs to the document. A page must follow a `MutableDocument` for a host to be edited, because the edits are DOM mutations that the page commits like any script edit; on a page made from a parsed string, hosts are focusable and `:read-write` matches, but keys do not edit.

## What is editable

- The state of an element is the nearest ancestor-or-self `contenteditable` attribute with a valid value (`""`/`true` = rich text, `plaintext-only`, `false` = not editable); an invalid value inherits. `GetEditingHost(node)` returns the topmost element of the editable chain that contains the node, so a `contenteditable="false"` island splits a chain and an editable element inside an island is its own host.
- Design mode makes the document element the host of every node not inside a `false` island.
- `input` and `textarea` are never part of a host. `:read-write` and `:read-only` follow the attribute chain (design mode does not change them).

## Focus and caret

- A host is focusable and sequentially focusable. Focusing a host that holds no selection puts the caret at its start. A press inside a host places the caret at the text position under the point (`CaretPositionFromPoint`); beside or below the text it goes to the start or end of the host, whichever half of the host's box the press is in. Shift+press extends; double press selects a word; triple press selects the block; moving with the primary button held extends from the press (words stay whole after a double press).
- Keys go to the host while the focused element is the host or inside it (in design mode, while no text control has focus). The selection is the page's document selection (`DocumentSelection`, `CollapseSelection`, `SetBaseAndExtent`, `selectionchange`), so a script that moves it moves the caret.
- The caret is drawn in the host's text at the selection when it is collapsed, in `caret-color` (the text colour for `auto`) and the shape of `caret-shape`, and blinks with a 500 ms half period on the host clock exactly as in a text field (`IsCaretVisible`, `NextCaretBlinkTime`, `Advance`), unless `caret-animation` is `manual`.
- **Caret shapes** (CSS UI 4 §5.2; also in text fields). `auto` and `bar` are a 1 px bar. `block` covers the character after the caret, behind its glyph, in `caret-color`, or for `auto` in the text colour at half opacity. `underscore` is 1 px under the content area. Where no character follows (end of a line, an empty element, before an atomic inline) both are 1ch wide (Chrome 156). A caret that would lie wholly past the end of a clipping box is drawn 1 px inside it (Chrome 156).
- A selection put into a host that does not have focus (the Selection API moves none) shows its caret, as in Chrome 156, until the focus next changes. Keys still need focus. A selection that is not collapsed is highlighted in the selection blue behind the text of at most 256 text nodes. `TryGetCaretRect` and `TryGetCompositionRect` answer for hosts too. An empty line (`<div><br></div>`) draws the caret at the start of its content box. A caret between two elements that holds no text stands at the start edge of the element that follows it, or at the end edge of an inline element that ends the content; it is as tall as that inline element, or one line for a block (an inline element broken over lines is measured by its first fragment). `TryGetCaretRect` answers the same position.
- Arrow keys step by grapheme cluster (logically; the host's `direction: rtl` swaps Left and Right), Ctrl/Alt+arrow by word, Up and Down by line with the column of the first vertical move kept (the host's scroll containers and the viewport first scroll the least that shows the next line, so a long host can be walked to its end; every caret move and edit keeps the caret line in view), Home and End to the line's edges (the host's with Ctrl), Shift extends. With a selection, Left and Right (no Shift) collapse to its start or end. Ctrl+A selects the host's contents; Ctrl+C, X and V use `InteractivePage.Clipboard` and fire `copy`, `cut` and `paste` at the host first.

## Typing and deleting

Each edit runs the Input Events Level 2 sequence at the host: a cancelable `beforeinput` (bubbles, `inputType` and `data` set), then the DOM change, then `input`. A cancelled `beforeinput` changes nothing and the key reports `DefaultPrevented`; the listener is expected to edit the document itself. After `beforeinput` the selection is read again, so a listener that moved it is obeyed.

| Key | `inputType` | DOM change |
|---|---|---|
| a typed character | `insertText` | replaces the selection; joins the adjacent text node |
| Enter | `insertParagraph` | splits the block at the caret (rich text); `plaintext-only` inserts `\n` |
| Shift+Enter | `insertLineBreak` | inserts `<br>` (two when it would end its block) |
| Backspace, Delete | `deleteContentBackward`, `deleteContentForward` | the selection, else one grapheme or a line break or the block boundary |
| Ctrl+Backspace, Ctrl+Delete | `deleteWordBackward`, `deleteWordForward` | the selection, else to the word edge |
| Ctrl+V / Ctrl+X | `insertFromPaste` / `deleteByCut` | clipboard text (each `\n` is a paragraph in rich text) / the selection |

- **Spaces.** Where HTML would collapse a typed space (after a space, at the end of a block) a no-break space is inserted; a no-break space that ends up between two non-space characters becomes a plain space. Hosts with `white-space: pre*` or `break-spaces` get the character as typed.
- **Blocks.** A block is an element whose computed `display` is not inline. Enter in content directly inside the host moves the content after the caret into a new `div` appended to the host (the first line stays as it is); inside a block it splits the block and the inline elements around the caret, cloning the block without its `id`. An empty block or host holds a `<br>` so that it keeps its line. Deleting across blocks, or Backspace at the start of one, moves the rest of the later block into the earlier one.
- A range delete that ends up empty leaves one `<br>` in the block.

## Undo, redo and `execCommand`

Ctrl or Cmd+Z, Shift+Ctrl/Cmd+Z and Ctrl+Y run a cancelable `beforeinput` at the host with `inputType` `historyUndo` or `historyRedo`, even when there is nothing to undo, so that an editor with its own history can cancel it and do the work. Uncancelled, the host's own history is applied and `input` follows. The history keeps the host's markup and selection from before and after each edit (typing in a row is one step; a composition is one step; at most 100 steps; a host over 1 Mi characters of markup keeps none). Undo writes the markup back with `innerHTML`, so nodes of the host are new after it. When the host's markup is not what the step left (a script edited it), the history is dropped and nothing changes. A new edit drops the redo steps.

`InteractivePage.ExecCommand(name, value)` runs `insertText`, `delete`, `forwardDelete`, `insertParagraph`, `insertLineBreak`, `selectAll`, `undo` and `redo` (names without regard to case) on the host the selection is in, with the same `beforeinput` and `input` as the keys. It returns false for another command, outside a host (`selectAll` then selects the document), for a canceled `beforeinput`, and when there was nothing to do. An overload reports the `InputOutcome`.

## Composition

`CompositionStart`, `CompositionUpdate` and `CompositionEnd` work on a host as on a text field. The first update replaces the selection and writes the preedit into the document as text (`insertCompositionText`, `isComposing` true, `beforeinput` not cancelable); later updates replace it in place; the end commits the final string and fires `compositionend`. A press or blur during a composition commits what is shown. The preedit is underlined by the painter.

## Not done

`getTargetRanges()` on `beforeinput`; drag and drop of text; formatting commands (bold, lists, and the `execCommand` forms of them); `input` events for edits scripts make; hosts on pages without a mutable document.
