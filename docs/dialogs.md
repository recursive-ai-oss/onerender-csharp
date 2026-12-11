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
- Escape (a close request) queues `close` before `toggle`; every other way to close queues `toggle` before `close`.
- Setting or removing the `open` attribute directly fires nothing. `show()` on an open non-modal dialog does nothing; the events do not bubble.

A non-modal dialog opened with `ShowDialog` is not on the stack Escape closes (Chrome closes it too; not done).
