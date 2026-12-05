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

## Focus

Focus moves through OneHtml's focus update steps (`blur`, `focusout`, `focus`, `focusin`, related targets retargeted per listener). The page decides when: pointer press, Tab, `Focus`. It sets its own state before the events run, so a `blur` listener already sees the new `FocusedElement`.

- Focusable means a rendered focusable area that is not inert; a shadow host whose root delegates focus is not one, its focus delegate is (HTML §6.6.4). Programmatic focus on a delegating host, and a press on any non-focusable part inside it, focus the delegate; a host that already holds the focus keeps it.
- Tab order is HTML §6.6.5 over the flattened scopes of the document: shadow hosts and slots own scopes, a positive `tabindex` orders only within its scope. A radio group is one stop.
- `:hover`, `:active`, `:focus-within`, the click target and the `mouseenter`/`mouseleave` chains use flat-tree ancestors.
