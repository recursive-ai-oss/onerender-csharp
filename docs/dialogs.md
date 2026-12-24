# Dialog events

`InteractivePage.ShowModal` (`dialog.showModal()`), `ShowDialog` (`dialog.show()`), `CloseDialog` (`dialog.close()`), `RequestCloseDialog`, Escape, a `method=dialog` form and the `show-modal`, `close` and `request-close` invoker commands fire the events of HTML §4.11.4, in the order and with the states Chrome 155 gives them (probed with real calls, clicks and the Escape key):

| Step | Events |
|---|---|
| open | `beforetoggle` (`closed` to `open`, cancelable) now; `toggle` (`closed` to `open`) when `DispatchQueuedEvents` runs |
| close | `beforetoggle` (`open` to `closed`, not cancelable), then `toggle` (`open` to `closed`), then `close` |
| `RequestCloseDialog`, Escape | a cancelable `cancel` first; nothing more when a listener cancels it |

Details that match Chrome:

- A listener that cancels the opening `beforetoggle` leaves the dialog closed and no `toggle` follows. The closing `beforetoggle` cannot be canceled. A dialog that a listener opened, closed or removed in the meantime ends the call.
- The `toggle` task is queued: changes before it runs make one event from the state the dialog started in to the state it has now (`show` then `close` gives `closed` to `closed`), and a later change moves the event behind a `close` already waiting (`close()` then `showModal()` gives `close`, then `toggle` from `closed` to `open`).
- A close request (Escape, `RequestClose`, a click outside a `closedby="any"` dialog) fires `close` before the `toggle` events of everything that closed with it; every other way to close queues `toggle` before `close`.
- Setting or removing the `open` attribute directly fires nothing. `show()` on an open non-modal dialog does nothing; the events do not bubble.

## Close requests and light dismissal

Dialogs and popovers share one stack in the order they opened, and a close request closes the newest entry that takes one. Escape sends one; a host with a back button or close gesture calls `InteractivePage.RequestClose()`, after `HasCloseWatcher` says there is something to close.

| What | Takes a close request | Closed by a click outside |
|---|---|---|
| modal dialog | unless `closedby="none"` (`auto`, the default, is `closerequest`) | only with `closedby="any"` (a click on the backdrop) |
| non-modal dialog (`ShowDialog`) | only with `closedby="closerequest"` or `"any"` (the default is `none`) | only with `closedby="any"` |
| popover `auto` (also the bare attribute) and `hint` | yes | yes |
| popover `manual` | no | no |

- A dialog gets a cancelable `cancel` event first and stays open when a listener cancels it (a canceled request returns `InputOutcome.DefaultPrevented`); a popover fires `beforetoggle` and `toggle`.
- A click outside closes the popovers it is outside of, newest first, and, apart from them, asks the newest `closedby="any"` dialog to close when the press and the release both landed outside it. One click can therefore close popovers and that dialog; two `any` dialogs need two clicks. A click on a popover above an `any` dialog is outside the dialog.
- Opening a dialog (`ShowDialog` or `ShowModal`) hides the open `auto` and `hint` popovers that are not its ancestors, and its `toggle` is queued before theirs. `manual` popovers stay. Opening an `auto` popover hides the open `hint` popovers; a `hint` hides the other hints and leaves the `auto` ones.
- A dialog whose `closedby` takes no close request stays on the stack, so the popovers above it still close first and Escape then does nothing.

`tests/OneRender.Tests/CloseRequestTests` replays about sixty scenarios against Chrome's recorded answers (`testdata/interaction/chrome/close-requests.json`, made by `tools/interaction/close-requests.mjs`).

## Top layer: hit testing, focus and inertness

Modal dialogs and showing popovers are in the top layer in the order they were added, and each paints, and takes pointer events, above everything added before it and above its own `::backdrop`. A popover opened inside a modal dialog, a dialog inside a dialog and a modal opened from a popover all follow that order. While a modal dialog is open, everything outside it and outside what lies above it in the top layer is inert: not hit, not focusable, and its `::backdrop` takes the clicks, reaching the dialog as the target. A press on an open dialog's own area (modal or not) focuses the dialog, and so does `Focus` on it, with or without focusable content; without a `tabindex` it is not a Tab stop.

An element that is removed, by itself or with an ancestor, leaves the top layer (HTML, the removing steps of `dialog` and of popover): a modal dialog is no longer modal and a showing popover is hidden. This holds for any edit of the `MutableDocument`, with or without scripts, moves that remove and insert included: a dialog put back is open and not modal, and nothing gives focus back to the element that had it before. `MoveBefore` preserves the state.

Known differences from Chrome: its `:hover` chain for a top-layer box stops at that box, while the cascade here also hovers the DOM ancestors, and its first Tab in a few shapes starts from a sequential focus starting point other than the focused element. `tests/OneRender.Tests/TopLayerHitTests` replays Chrome's answers for 19 page shapes (`testdata/interaction/chrome/top-layer-hits.json`, made by `tools/interaction/top-layer-hits.mjs`).
