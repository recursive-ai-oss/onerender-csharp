# Editing hosts

An element with `contenteditable` (true, empty, or `plaintext-only`), or a document with `InteractivePage.DesignMode` on, is an editing host (HTML §6.8). Text controls (`input`, `textarea`) keep their own editing session ([forms.md](forms.md)); everything below is about text that belongs to the document. A page must follow a `MutableDocument` for a host to be edited, because the edits are DOM mutations that the page commits like any script edit; on a page made from a parsed string, hosts are focusable and `:read-write` matches, but keys do not edit.

## What is editable

- The state of an element is the nearest ancestor-or-self `contenteditable` attribute with a valid value (`""`/`true` = rich text, `plaintext-only`, `false` = not editable); an invalid value inherits. `GetEditingHost(node)` returns the topmost element of the editable chain that contains the node, so a `contenteditable="false"` island splits a chain and an editable element inside an island is its own host.
- Design mode makes the document element the host of every node not inside a `false` island.
- `input` and `textarea` are never part of a host. `:read-write` and `:read-only` follow the attribute chain (design mode does not change them).

## Focus and caret

- A host is focusable and sequentially focusable. Focusing a host that holds no selection puts the caret at its start. A press inside a host places the caret at the text position under the point (`CaretPositionFromPoint`); beside or below the text it goes to the start or end of the host, whichever half of the host's box the press is in. Shift+press extends; double press selects a word; triple press selects the block; moving with the primary button held extends from the press (words stay whole after a double press).
- Keys go to the host while the focused element is the host or inside it (in design mode, while no text control has focus). The selection is the page's document selection (`DocumentSelection`, `CollapseSelection`, `SetBaseAndExtent`, `selectionchange`), so a script that moves it moves the caret.
- The caret is drawn in the host's text at the selection when it is collapsed, in `caret-color` (the text colour for `auto`), and blinks with a 500 ms half period on the host clock exactly as in a text field (`IsCaretVisible`, `NextCaretBlinkTime`, `Advance`). A selection that is not collapsed is highlighted in the selection blue behind the text of at most 256 text nodes. `TryGetCaretRect` and `TryGetCompositionRect` answer for hosts too. An empty line (`<div><br></div>`) draws the caret at the start of its content box. A caret between two elements that holds no text is drawn at the start of the containing element's content box, which is exact only for empty lines.
- Arrow keys step by grapheme cluster (logically; the host's `direction: rtl` swaps Left and Right), Ctrl/Alt+arrow by word, Up and Down by line with the column of the first vertical move kept, Home and End to the line's edges (the host's with Ctrl), Shift extends. With a selection, Left and Right (no Shift) collapse to its start or end. Ctrl+A selects the host's contents; Ctrl+C, X and V use `InteractivePage.Clipboard` and fire `copy`, `cut` and `paste` at the host first.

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

## Composition

`CompositionStart`, `CompositionUpdate` and `CompositionEnd` work on a host as on a text field. The first update replaces the selection and writes the preedit into the document as text (`insertCompositionText`, `isComposing` true, `beforeinput` not cancelable); later updates replace it in place; the end commits the final string and fires `compositionend`. A press or blur during a composition commits what is shown. The preedit is underlined by the painter.

## Not done

`getTargetRanges()` on `beforeinput`; undo and redo (`historyUndo`, `historyRedo`; editors keep their own history); `execCommand`; drag and drop of text; formatting commands (bold, lists); `input` events for edits scripts make; hosts on pages without a mutable document.
