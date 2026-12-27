# Events and focus

How the page raises DOM events and moves focus. Spec references: DOM Standard §2.9 (dispatch), §4.8 (retarget); UI Events §3 and §5; HTML Standard §4.10 (forms, activation), §6.6 (focus).

## One dispatcher

Every event the page raises (pointer, mouse, click, wheel, key, input, composition, focus, scroll, select, transition and animation events) is dispatched by OneHtml's event system on the mutable twin of the document. `EventDispatcher` and the `DomEvent` classes in `OneRender.Interaction` are adapters over it: a listener added through `InteractivePage.Events` is a listener of the node's mutable twin, and a listener added to `InteractivePage.EventDocument` sees the page's events. There is one path computation, one retargeting and one set of activation behaviours.

- A page made from a `MutableDocument` uses it. Any other page makes the twin the first time a listener is added or a click needs its activation behaviour; version 0 of the twin is the page's own document, so node indices are the same. Until then no event is built for types nobody listens to.
- Events are views of OneHtml events (`DomEvent.Inner`). Their fields are the OneHtml fields, so the page reuses one event object per kind with no per-event allocation. `Target`, `CurrentTarget`, `RelatedTarget` and `ComposedPath()` are what the running listener sees (retargeted, with closed-root contents hidden from listeners outside the root).
- `composed` follows UI Events per type: true for pointer, mouse, wheel, key, composition, focus, input and clipboard events except `*enter` and `*leave`.
- A listener that throws is reported to `ListenerExceptionHandler` and dispatch goes on. An `OperationCanceledException` leaves the dispatch call after the event has finished.
- Dispatch skips the whole path for a type with no listener anywhere in the document, except `click`, which has activation behaviour.

## Activation

OneHtml owns what only changes DOM state: checkbox and radio toggling with its revert when a listener cancels, label forwarding (the labeled control comes from the label's own tree, so a label in a shadow root finds a control of that root), `summary` toggling `details`, and submit and reset buttons reaching their form. The page adds what lies outside the DOM:

- Checkedness is page state (`FormState`). Before a click the twin's `checked` attributes are set from it; an activation behaviour on the control copies OneHtml's result back before the event travels and again after a cancel.
- A label click focuses a focusable labeled control before the forwarded click. A disabled control gets no click: a capturing listener drops the forwarded one.
- Constraint validation precedes the `submit` event: a capturing listener on the window fires `invalid` at the invalid controls and cancels the event before any other listener sees it.
- Reset clears the controls to their attributes; a submit request does nothing outside the page.
- The select popup, caret placement and `click` default actions of text controls run after a click that was not canceled.

## Input events

Order, presence and trust follow UI Events and Pointer Events and were compared with a Chrome 156 trace (`ChromeInputTraceTests` replays it: 93 events, line for line).

- **Click count.** `PointerInput.ClickCount` is the count an operating system reports for a press. It becomes `detail` of `mousedown`, `mouseup` and `click`; a count of 2 fires `dblclick`. With 0 the page counts presses of one button within `DoubleClickInterval` and `DoubleClickDistance` of the host clock.
- **Keys.** `keydown` and `keyup` carry the legacy `KeyboardEvent.KeyCode` (letters 65 to 90 whatever the case). `KeyInput.ShortcutLetter` settles it when set, else the character for letters, digits and punctuation typed without Shift or Alt, else `Code`; a key the input method takes reports 229, and the number pad has its own values. A key that produces a character, and Enter, fires `keypress` after `keydown` and before `beforeinput`, with `KeyCode` and `CharCode` both the character code; Control, Alt and Meta chords and non-character keys fire none. Canceling `keypress` cancels the typing, activation or submit it would lead to.
- **Secondary button.** `contextmenu` fires right after the secondary press's `mousedown`, with `buttons` 2; `auxclick` fires at the release for every button but the primary.
- **Trust.** Events the page fires for the user's action are trusted, including `change` after a text control commits on blur and the `change` of a select pick. The `input`/`change` pair of a checkbox or radio toggle is OneHtml's, and it marks them untrusted.
- **Boundary events** run grouped by device: `pointerout`, `pointerleave` (innermost first), `pointerover`, `pointerenter` (outermost first), then the same four mouse events. Enter and leave events include the document, so the first move into the page enters `#document`, `html`, `body` and so on down, and leaving the viewport leaves up to `#document`.
- **Screen position.** `InteractivePage.ScreenOffsetX/Y` is the window's place on the screen; `screenX/Y` are client plus offset (default 0).
- **Pen and touch.** `PointerInput.PointerType` `pen` or `touch` with `Width`, `Height`, `TiltX`, `TiltY`, `Twist`, `TangentialPressure`, `NotPrimary`. A pen hovers like a mouse. A touch cannot hover (Pointer Events §11.3): the press fires `pointerover`, `pointerenter`, `pointerdown` and `touchstart`; the release fires `pointerup`, `touchend`, `pointerout` and `pointerleave`, and then, for a tap, `mouseover`, `mouseenter`, `mousemove`, `mousedown`, `mouseup` and `click`. A pointer that is not primary fires pointer events only.

### Pointer capture

`SetPointerCapture(pointerId, node)`, `ReleasePointerCapture` and `HasPointerCapture` return a `PointerCaptureResult` where script throws (`InvalidPointerId` is `NotFoundError`, `NotConnected` is `InvalidStateError`); capture on a pointer with no button down has no effect. The mouse is pointer 1; other ids come from the host's inputs.

- Capture is pending until the pointer's next event: `lostpointercapture` at the old target, then `gotpointercapture` at the new, before that event (§4.1.3.2). `HasPointerCapture` is true from the call.
- While captured, the pointer's events and its compatibility mouse events go to the capturing element, and the boundary events treat the pointer as having moved onto it, so nothing fires at what is really under the pointer. The move onto the capture target fires over and enter once; no boundary events are held back beyond that.
- Release is implicit after `pointerup` and `pointercancel` (§9.5): `lostpointercapture` follows `pointerup` and `mouseup`, then the boundary events to the element really under the pointer, then `click`. A click goes to the common ancestor of the press target and the capture target.
- A touch press is captured by the element it lands on, as if `SetPointerCapture` ran before the `pointerdown` listeners (§9.4); a listener can release it.
- A captured element that left the document loses the capture at the document at the next event.

### Touch events, raw updates and style before listeners

- **Touch Events.** A touch contact fires `touchstart`, `touchmove`, `touchend` and `touchcancel` (`TouchEvent` with `Touches`, `TargetTouches`, `ChangedTouches`) at the element the contact started on. Each follows the pointer event of the same contact and precedes the legacy mouse events. A canceled `touchstart` or `touchend` suppresses the mouse events and the click; a canceled `touchstart` or `touchmove` stops the page from taking the contact over to scroll. Touch pointers have id 2 (the mouse is 1); pressure is what the host reports.
- **`touch-action`.** A contact that moves past `InteractionOptions.TouchSlop` in a direction that `touch-action` on the path to the scroll container allows, over content that can scroll that way, gets `pointercancel` (and `touchcancel`) and scrolls with the finger. Pinch-zoom and double-tap zoom are not modelled.
- **What a finger focuses.** The default action of `mousedown` comes with a tap's `mousedown`, after the finger has lifted: focus, `blur`, `:focus`, the caret in a text field or editing host, the text selection and the focus of a frame. A contact that scrolls, moves away or is canceled leaves them as they were, and so does a tap whose `pointerdown`, `touchstart`, `touchend` or `mousedown` a listener canceled. A slider follows the finger from the press and a tap on it does not focus it (as in Chrome). There is no long-press gesture: a host that selects by long press focuses the control and sets the selection itself.
- **Tap.** A touch contact that has been farther than `InteractionOptions.TouchSlop` from where it went down is no longer a tap, even if it comes back or nothing scrolls: it is followed by no legacy mouse events and no `click`. Mouse and pen are not affected.
- **`pointerrawupdate`** fires before each `pointermove` when a listener is on the path (it bubbles and is not cancelable).
- **Style before listeners.** `:hover` is updated before `mouseover`, `mouseenter` and the other boundary listeners run, and `:active` before `mousedown`, so a listener that reads a computed style sees the state it fires for. A restyle that the early update caused is still reported in the `InputOutcome` of the next flush.
- **Removed hover target.** When the element last under the pointer is removed or moved, the next boundary run fires `pointerover`/`mouseover` at the nearest surviving ancestor (Pointer Events §4.1.4).
- **Wheel.** A pixel wheel scrolls first and the wheel event reports the scrolled page, unless a non-passive wheel listener on the event's path could cancel it (listeners on window, document, the document element and body are passive unless added with `EventListenerOptions.NonPassive`); a line or page wheel scrolls at once and its scroll events wait for the next `Advance`.

## Drag data, host-started drags and the clipboard

- **`DataTransfer` files.** `DataTransfer.Files` lists `DataTransferFile` entries (name, media type, size, `Open()` for a new content stream, and the host's own `Handle`). `Types` lists `Files` after the formats when the store holds files. As HTML §6.11.3 says for the protected mode, `Files` and `GetData` are empty on every drag event but `drop`, while `Types` shows what is coming, so a page can tell a file drag from a text drag during `dragover`. A host builds the data with `new DataTransfer()`, `SetData` and `AddFile`.
- **Host-started drag.** `BeginExternalDrag(data, pointer)` starts a session for a drag that began outside the page (the window system hands over files, text or a link); `MoveExternalDrag` follows the pointer; `DropExternalDrag(pointer, out dropEffect)` ends it; `CancelDrag` cancels it. The page runs the same processing model as for its own drags (HTML §6.11.5): `dragenter` at the element under the pointer (the body when it does not accept), `dragover` on every move and every 350 ms of `Advance`, `dragleave` when the target changes, `drop` at the element that accepted, with the data readable. There is no `dragstart` and no `dragend`, those belong to a source in the page. The data's `EffectAllowed` is what the source allows (`uninitialized` allows everything); the effect starts from it and the modifier keys as for an in-page drag. A drop of `text/plain` that no listener cancels is inserted into a text control or editing host (`insertFromDrop`). `dropEffect` is what the host reports to the system; `none` means refused. `DragOperation` gives the cursor between events.
- **Clipboard events.** `copy`, `cut` and `paste` are `ClipboardEvent`s with `ClipboardData`, a `DataTransfer`. On `paste` it holds what the host's clipboard holds, readable and not changeable; the default action still inserts the clipboard's text. On `copy` and `cut` it starts empty and writable. A listener that cancels the event and sets data decides what is written (the selection is then not copied, and `cut` deletes nothing); a listener that does not cancel it leaves the selection to be copied, whatever it set. `InteractivePage.Clipboard` stays an `ITextClipboard`; a clipboard that also implements `IDataClipboard` fills `paste` data with other formats and files (`Read`) and receives what a canceled `copy` or `cut` set (`Write`); a text-only clipboard gets the `text/plain` item through `SetText`.

## Sequential focus navigation starting point

A pointer press sets the starting point to the pressed node (HTML §6.6.5). `SetNavigationStart(node)` moves it, for a host that scrolls to a fragment: Tab then continues from the target instead of the last click. It matters only while nothing is focused, and keyboard scrolling uses it the same way. The null node clears it, Tab clears it when focus moves, and it follows its node through edits.

## Focus

Focus moves through OneHtml's focus update steps (`blur`, `focusout`, `focus`, `focusin`, related targets retargeted per listener). The page decides when: pointer press, Tab, `Focus`. It sets its own state before the events run, so a `blur` listener already sees the new `FocusedElement`.

- While `blur` and `focusout` run the document has nothing focused (`document.activeElement` is the body, `:focus` matches nothing); the new element takes focus before its own `focus` and `focusin`. The page leaves the document that way itself, with a capturing listener on the document that runs first, because OneHtml records the new focus after the old element's events.
- `MutableDocument.FocusSource` and `FocusVisible` are written before any event of the move runs, from the `:focus-visible` heuristics (keyboard focus shows the ring, pointer focus only on text entry, script focus follows the last input and whether the previous focus showed it).

- Focusable means a rendered focusable area that is not inert; a shadow host whose root delegates focus is not one, its focus delegate is (HTML §6.6.4). Programmatic focus on a delegating host, and a press on any non-focusable part inside it, focus the delegate; a host that already holds the focus keeps it.
- Tab order is HTML §6.6.5 over the flattened scopes of the document: shadow hosts and slots own scopes, a positive `tabindex` orders only within its scope. A radio group is one stop.
- `:hover`, `:active`, `:focus-within`, the click target and the `mouseenter`/`mouseleave` chains use flat-tree ancestors.
