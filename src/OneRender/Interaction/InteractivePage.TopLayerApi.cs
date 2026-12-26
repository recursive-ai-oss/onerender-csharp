using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Css;
using RecursiveAI.OneHtml.Mutation;
using RecursiveAI.OneHtml.Selectors;

namespace OneRender.Interaction;

// The dialog element's show/showModal/close steps, the popover API and the close requests (Escape, a host's back button) and light
// dismissals (a click outside) that end them, which a script runtime reaches through these calls (HTML §4.11.4 "the dialog element",
// §6.12 "the popover attribute", "close requests and close watchers").
public sealed partial class InteractivePage
{
    private enum PopoverKind : byte { None, Auto, Hint, Manual }

    // The closedby attribute of a dialog (HTML §4.11.4): what may close it besides its own buttons.
    private enum ClosedBy : byte { None, CloseRequest, Any }

    // What is open and may answer a close request or a light dismissal, oldest first: dialogs (modal or not) and auto and hint popovers.
    // One stack for all of them, so the newest thing is the one Escape closes whichever kind it is. A dialog whose closedby says it
    // takes no close request stays on it (it is still open) and is skipped when one arrives.
    private readonly List<MutableNode> _closeStack = [];

    // Where focus was when a modal dialog or popover opened, so closing puts it back.
    private readonly Dictionary<MutableNode, MutableNode> _previousFocus = [];

    // The element a popover was opened from (an invoker), so a click on it is part of the popover for light dismissal.
    private readonly Dictionary<MutableNode, MutableNode> _popoverInvoker = [];

    private readonly Dictionary<MutableNode, string> _returnValues = [];

    // Events that browsers queue as tasks: toggle after a popover changes state, close after a dialog closes.
    private readonly List<QueuedEvent> _queued = [];

    // The topmost popover under the last pointer press (null node when none), compared with the one under the release for light dismissal.
    private MutableNode _popoverDownTarget;

    private readonly record struct QueuedEvent(MutableNode Node, bool IsClose, string OldState, string NewState);

    /// <summary>
    /// Runs the events a browser would queue as tasks since the last call: <c>toggle</c> for each popover whose state changed (one event per
    /// element, from the state it had before the first change to the state it has now), <c>close</c> for each dialog that closed and
    /// <c>select</c> for a text control that took focus from the keyboard. A host
    /// calls it when it has finished handling an input; <see cref="Advance"/> calls it too.
    /// </summary>
    /// <returns>What changed on the page.</returns>
    public InputOutcome DispatchQueuedEvents()
    {
        if (_queued.Count == 0 && !_topLayerMoved && !_selectionEventQueued && !_hoverPending && _deferredSelect.IsNull)
        {
            return InputOutcome.None;
        }

        FlushPending();
        InputOutcome moved = InputOutcome.None;
        if (_topLayerMoved)
        {
            // What lies under a pointer that did not move has changed: the boundary events follow, as in a browser's next frame.
            _topLayerMoved = false;
            moved = RefreshHover();
        }

        if (_hoverPending)
        {
            _hoverPending = false;
            moved |= RefreshHover(boundaryOnly: true);
        }

        if (!_deferredSelect.IsNull)
        {
            FireDeferredSelect();
        }

        QueuedEvent[] batch = [.. _queued];
        _queued.Clear();
        foreach (QueuedEvent q in batch)
        {
            Node n = _bridge.ToNode(q.Node);
            if (n.IsNull)
            {
                continue;
            }

            DomEvent e = q.IsClose ? new DomEvent("close") : new ToggleEvent("toggle", q.OldState, q.NewState);
            _events.Dispatch(e, TargetOf(n));
        }

        if (_selectionEventQueued)
        {
            _selectionEventQueued = false;
            FireSimple("selectionchange", false, false, _page.Document.Root, _lastTime);
        }

        return moved | FlushStates(default);
    }

    private bool _topLayerMoved;

    private void QueueToggle(MutableNode m, string oldState, string newState)
    {
        // HTML "queue a popover toggle event task": a task still waiting for the element is replaced, keeping the state it started from.
        for (int i = 0; i < _queued.Count; i++)
        {
            if (!_queued[i].IsClose && _queued[i].Node == m)
            {
                oldState = _queued[i].OldState;
                _queued.RemoveAt(i);
                break;
            }
        }

        _queued.Add(new QueuedEvent(m, false, oldState, newState));
    }

    // The toggle of a dialog that opens goes before those of the popovers it hid while opening (Chrome's order).
    private void QueueToggleBefore(MutableNode m, string oldState, string newState, int index)
    {
        QueueToggle(m, oldState, newState);
        QueuedEvent last = _queued[^1];
        _queued.RemoveAt(_queued.Count - 1);
        _queued.Insert(Math.Min(index, _queued.Count), last);
    }

    // ------------------------------------------------------------------ dialog

    /// <summary>
    /// <c>dialog.showModal()</c> (HTML §4.11.4): opens the dialog as a modal, which makes the rest of the page inert, remembers the focused
    /// element and runs the dialog focusing steps: the first element with <c>autofocus</c>, else the first focusable descendant, else the
    /// dialog itself, takes focus. The previously focused element gets focus back when the dialog closes.
    /// </summary>
    /// <param name="dialog">A <c>dialog</c> element of this page.</param>
    /// <param name="cancellationToken">Cancels a relayout.</param>
    /// <returns>What changed on the page; nothing when the dialog is already modal.</returns>
    /// <exception cref="ArgumentException"><paramref name="dialog"/> is not a <c>dialog</c> element of this page.</exception>
    /// <exception cref="InvalidOperationException">The dialog is open and not modal, or is not in the document.</exception>
    public InputOutcome ShowModal(Node dialog, CancellationToken cancellationToken = default)
    {
        FlushPending();
        if (dialog.IsNull || !FocusRules.IsHtml(dialog, "dialog") || !_bridge.Knows(dialog))
        {
            throw new ArgumentException("The element is not a dialog of this page.", nameof(dialog));
        }

        MutableNode m = _bridge.ToMutable(dialog);
        if (m.IsNull || _page.IsRemoved(dialog))
        {
            throw new InvalidOperationException("The dialog is not in the document.");
        }

        bool modal = _bridge.Doc.GetFormState(m, FormStateKind.Modal) == true;
        if (FocusRules.HasAttribute(dialog, "open"))
        {
            return modal ? InputOutcome.None : throw new InvalidOperationException("The dialog is already open and not modal.");
        }

        // HTML "show a modal dialog": a cancelable beforetoggle first; a listener that cancels it, removes the dialog or opens it itself ends the call.
        if (!_events.Dispatch(new ToggleEvent("beforetoggle", "closed", "open", cancelable: true), TargetOf(dialog)))
        {
            return FlushStates(cancellationToken);
        }

        dialog = _bridge.ToNode(m);
        if (dialog.IsNull || _page.IsRemoved(dialog) || FocusRules.HasAttribute(dialog, "open"))
        {
            return FlushStates(cancellationToken);
        }

        // Opening a dialog hides the auto and hint popovers that are not its ancestors (Chrome does it for show() as well as showModal()).
        int mark = _queued.Count;
        InputOutcome outcome = HidePopoversForDialog(dialog, cancellationToken);
        dialog = _bridge.ToNode(m);
        if (dialog.IsNull || _page.IsRemoved(dialog) || FocusRules.HasAttribute(dialog, "open"))
        {
            return outcome | FlushStates(cancellationToken);
        }

        MutableNode previous = _focused.IsNull ? default : _bridge.ToMutable(_focused);
        outcome |= SetAttribute(dialog, "open", string.Empty, cancellationToken);
        outcome |= SetModal(_bridge.ToNode(m), true, cancellationToken);
        _closeStack.Add(m);
        _topLayerMoved = true;
        _previousFocus[m] = previous;
        QueueToggleBefore(m, "closed", "open", mark);
        outcome |= RunDialogFocusingSteps(m, cancellationToken);
        return outcome | FlushStates(cancellationToken);
    }

    /// <summary>
    /// <c>dialog.show()</c> (HTML §4.11.4): opens the dialog without making it modal, so the page behind it stays usable, and runs the dialog focusing steps.
    /// A cancelable <c>beforetoggle</c> comes first and <c>toggle</c> follows (see <see cref="DispatchQueuedEvents"/>). An open non-modal dialog is left as it is.
    /// </summary>
    /// <param name="dialog">A <c>dialog</c> element of this page.</param>
    /// <param name="cancellationToken">Cancels a relayout.</param>
    /// <returns>What changed on the page; nothing when the dialog is already open.</returns>
    /// <exception cref="ArgumentException"><paramref name="dialog"/> is not a <c>dialog</c> element of this page.</exception>
    /// <exception cref="InvalidOperationException">The dialog is open as a modal, or is not in the document.</exception>
    public InputOutcome ShowDialog(Node dialog, CancellationToken cancellationToken = default)
    {
        FlushPending();
        if (dialog.IsNull || !FocusRules.IsHtml(dialog, "dialog") || !_bridge.Knows(dialog))
        {
            throw new ArgumentException("The element is not a dialog of this page.", nameof(dialog));
        }

        MutableNode m = _bridge.ToMutable(dialog);
        if (m.IsNull || _page.IsRemoved(dialog))
        {
            throw new InvalidOperationException("The dialog is not in the document.");
        }

        if (FocusRules.HasAttribute(dialog, "open"))
        {
            return _bridge.Doc.GetFormState(m, FormStateKind.Modal) == true ? throw new InvalidOperationException("The dialog is already open as a modal.") : InputOutcome.None;
        }

        if (!_events.Dispatch(new ToggleEvent("beforetoggle", "closed", "open", cancelable: true), TargetOf(dialog)))
        {
            return FlushStates(cancellationToken);
        }

        dialog = _bridge.ToNode(m);
        if (dialog.IsNull || _page.IsRemoved(dialog) || FocusRules.HasAttribute(dialog, "open"))
        {
            return FlushStates(cancellationToken);
        }

        int mark = _queued.Count;
        InputOutcome outcome = HidePopoversForDialog(dialog, cancellationToken);
        dialog = _bridge.ToNode(m);
        if (dialog.IsNull || _page.IsRemoved(dialog) || FocusRules.HasAttribute(dialog, "open"))
        {
            return outcome | FlushStates(cancellationToken);
        }

        MutableNode previous = _focused.IsNull ? default : _bridge.ToMutable(_focused);
        outcome |= SetAttribute(dialog, "open", string.Empty, cancellationToken);
        _closeStack.Add(m);
        _topLayerMoved = true;
        _previousFocus[m] = previous;
        QueueToggleBefore(m, "closed", "open", mark);
        outcome |= RunDialogFocusingSteps(m, cancellationToken);
        return outcome | FlushStates(cancellationToken);
    }

    // The first autofocus element, else the first focusable descendant, else the dialog itself.
    private InputOutcome RunDialogFocusingSteps(MutableNode m, CancellationToken ct)
    {
        Node dialog = _bridge.ToNode(m);
        if (dialog.IsNull)
        {
            return InputOutcome.None;
        }

        Node control = FocusDelegate(dialog);
        if (control.IsNull)
        {
            // HTML "dialog focusing steps": the dialog itself, unless it cannot take focus. A non-modal dialog opened behind a modal one is
            // inert (HTML §6.6.3), so focus stays where it was.
            OneRender.Tree.StyledNode styled = _page.Styled.FindBySource(dialog.Index);
            if (!styled.IsNull && styled.Values.Inert)
            {
                return InputOutcome.None;
            }

            control = dialog;
        }

        return SetFocus(control, FocusReason.Script, scroll: false) | FlushStates(ct);
    }

    private Node FocusDelegate(Node root)
    {
        Node first = default;
        foreach (Node e in root.DescendantElements)
        {
            if (!IsFocusableNode(e))
            {
                continue;
            }

            if (FocusRules.HasAttribute(e, "autofocus"))
            {
                return e;
            }

            if (first.IsNull)
            {
                first = e;
            }
        }

        return first;
    }

    /// <summary>
    /// <c>dialog.close(returnValue)</c> (HTML §4.11.4): closes an open dialog, sets its return value when one is given, gives focus back to the
    /// element that had it before <see cref="ShowModal"/> when focus is inside the dialog, and queues the <c>close</c> event (see
    /// <see cref="DispatchQueuedEvents"/>).
    /// </summary>
    /// <param name="dialog">A <c>dialog</c> element of this page.</param>
    /// <param name="returnValue">The new return value, or null to keep the one it has.</param>
    /// <param name="cancellationToken">Cancels a relayout.</param>
    /// <returns>What changed on the page; nothing when the dialog is not open.</returns>
    /// <exception cref="ArgumentException"><paramref name="dialog"/> is not a <c>dialog</c> element of this page.</exception>
    public InputOutcome CloseDialog(Node dialog, string? returnValue = null, CancellationToken cancellationToken = default)
    {
        FlushPending();
        if (dialog.IsNull || !FocusRules.IsHtml(dialog, "dialog") || !_bridge.Knows(dialog))
        {
            throw new ArgumentException("The element is not a dialog of this page.", nameof(dialog));
        }

        return CloseDialogCore(_bridge.ToMutable(dialog), returnValue, cancellationToken);
    }

    // Chrome orders the focus events blur, focus, focusout, focusin only when a method=dialog submission closes the dialog and focus returns to
    // the opener; close(), Escape and a close request keep the standard order (blur, focusout, focus, focusin).
    private bool _focusInOutAfter;

    // Where the events queued by the close request being handled start; the close event of a dialog it closes goes there.
    private int _closeRequestMark;

    private InputOutcome CloseDialogCore(MutableNode m, string? returnValue, CancellationToken ct, bool fromSubmission = false, bool fromCloseRequest = false)
    {
        Node dialog = _bridge.ToNode(m);
        if (dialog.IsNull || !FocusRules.HasAttribute(dialog, "open"))
        {
            return InputOutcome.None;
        }

        // HTML "close the dialog": a beforetoggle that cannot be canceled, then the dialog closes whatever its listeners did, unless one of them already closed it.
        _events.Dispatch(new ToggleEvent("beforetoggle", "open", "closed"), TargetOf(dialog));
        dialog = _bridge.ToNode(m);
        if (dialog.IsNull || !FocusRules.HasAttribute(dialog, "open"))
        {
            return FlushStates(ct);
        }

        if (returnValue is not null)
        {
            _returnValues[m] = returnValue;
        }

        bool focusInside = !_focused.IsNull && IsInclusiveAncestor(dialog, _focused);
        _previousFocus.Remove(m, out MutableNode previous);
        _closeStack.Remove(m);
        // Focus goes back while the dialog is still rendered, so the events name the element it came from; the modal is lifted first, since
        // the page behind it takes no focus until then.
        InputOutcome outcome = InputOutcome.None;
        if (_bridge.Doc.GetFormState(m, FormStateKind.Modal) == true)
        {
            outcome |= SetModal(_bridge.ToNode(m), false, ct);
        }

        if (focusInside && !previous.IsNull)
        {
            Node back = _bridge.ToNode(previous);
            if (!back.IsNull && IsFocusableNode(back))
            {
                _focusInOutAfter = fromSubmission;
                try
                {
                    outcome |= SetFocus(back, FocusReason.Script, scroll: false);
                }
                finally
                {
                    _focusInOutAfter = false;
                }
            }
        }

        dialog = _bridge.ToNode(m);
        if (!dialog.IsNull)
        {
            outcome |= RemoveAttribute(dialog, "open", ct);
        }

        _topLayerMoved = true;
        // Chrome queues the toggle before the close event, except when the user's own close request (Escape) closed the dialog: the close event
        // comes first then. A toggle still waiting from an earlier change is replaced by this one, so it goes after a close already queued.
        if (fromCloseRequest)
        {
            // A close request's close event goes ahead of the toggle events of what closed with it (a popover above the dialog, say).
            _queued.Insert(Math.Clamp(_closeRequestMark, 0, _queued.Count), new QueuedEvent(m, true, string.Empty, string.Empty));
            QueueToggle(m, "open", "closed");
        }
        else
        {
            QueueToggle(m, "open", "closed");
            _queued.Add(new QueuedEvent(m, true, string.Empty, string.Empty));
        }

        return outcome | FlushStates(ct);
    }

    /// <summary>The <c>returnValue</c> of a dialog: what the last <see cref="CloseDialog"/> or <c>method=dialog</c> submission set, else empty.</summary>
    /// <param name="dialog">A <c>dialog</c> element of this page.</param>
    /// <returns>The value.</returns>
    public string GetReturnValue(Node dialog)
    {
        MutableNode m = dialog.IsNull || !_bridge.Knows(dialog) ? default : _bridge.ToMutable(dialog);
        return !m.IsNull && _returnValues.TryGetValue(m, out string? v) ? v : string.Empty;
    }

    // HTML §4.10.21.3 "submit" for a form whose method is dialog: the nearest ancestor dialog closes with the submitter's value.
    private bool TrySubmitToDialog(Node form, Node submitter)
    {
        string? method = !submitter.IsNull ? submitter.GetAttribute("formmethod") : null;
        method ??= form.GetAttribute("method");
        if (!string.Equals(method?.Trim(), "dialog", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        for (Node a = form.Parent; a.IsElement; a = a.Parent)
        {
            if (FocusRules.IsHtml(a, "dialog"))
            {
                // As Chrome does: a submission with no submitter empties the return value, a button without a value leaves it.
                string? result = submitter.IsNull ? string.Empty : submitter.GetAttribute("value");
                _dcOutcome |= CloseDialogCore(_bridge.ToMutable(a), result, _dcToken, fromSubmission: true);
                break;
            }
        }

        return true;
    }

    // ------------------------------------------------------------------ popover

    private static PopoverKind KindOf(Node e)
    {
        if (!e.IsElement || !FocusRules.TryGetAttribute(e, "popover", out ReadOnlySpan<char> v))
        {
            return PopoverKind.None;
        }

        if (v.IsEmpty || v.Equals("auto", StringComparison.OrdinalIgnoreCase))
        {
            return PopoverKind.Auto;
        }

        return v.Equals("hint", StringComparison.OrdinalIgnoreCase) ? PopoverKind.Hint : PopoverKind.Manual;
    }

    // closedby (HTML §4.11.4): none, closerequest and any; a missing or unknown value is auto, which a modal reads as closerequest and a
    // non-modal dialog as none.
    private static ClosedBy ClosedByOf(Node dialog, bool modal)
    {
        if (FocusRules.TryGetAttribute(dialog, "closedby", out ReadOnlySpan<char> v))
        {
            if (v.Equals("any", StringComparison.OrdinalIgnoreCase))
            {
                return ClosedBy.Any;
            }

            if (v.Equals("closerequest", StringComparison.OrdinalIgnoreCase))
            {
                return ClosedBy.CloseRequest;
            }

            if (v.Equals("none", StringComparison.OrdinalIgnoreCase))
            {
                return ClosedBy.None;
            }
        }

        return modal ? ClosedBy.CloseRequest : ClosedBy.None;
    }

    private ClosedBy ClosedByOf(MutableNode m, Node dialog) => ClosedByOf(dialog, _bridge.Doc.GetFormState(m, FormStateKind.Modal) == true);

    /// <summary>Whether a popover is showing, the state <c>:popover-open</c> matches: set by <see cref="ShowPopover"/>, <see cref="HidePopover"/>, <see cref="TogglePopover"/> or <see cref="SetPopoverOpen"/>.</summary>
    /// <param name="element">An element of this page.</param>
    /// <returns>True when it is showing.</returns>
    public bool IsPopoverShowing(Node element) => !element.IsNull && _bridge.Knows(element) && IsPopoverOpen(_bridge.ToMutable(element));

    /// <summary>Whether an element is a modal in the top layer, the state <c>:modal</c> matches: set by <see cref="ShowModal"/> or <see cref="SetModal"/>.</summary>
    /// <param name="element">An element of this page.</param>
    /// <returns>True when it is modal.</returns>
    public bool IsModalElement(Node element) =>
        !element.IsNull && _bridge.Knows(element) && _bridge.Doc.GetFormState(_bridge.ToMutable(element), FormStateKind.Modal) == true;

    private bool IsPopoverOpen(MutableNode m) => !m.IsNull && _bridge.Doc.GetFormState(m, FormStateKind.PopoverOpen) == true;

    /// <summary>
    /// <c>element.showPopover()</c> (HTML §6.12): fires <c>beforetoggle</c> (which a listener can cancel), closes the auto popovers that are not
    /// its ancestors, shows it in the top layer and queues <c>toggle</c>. An element with <c>autofocus</c> inside takes focus.
    /// </summary>
    /// <param name="element">An element with a <c>popover</c> attribute.</param>
    /// <param name="invoker">The element that opened it, such as a <c>popovertarget</c> button, or the null node; clicking it later is not an outside click.</param>
    /// <param name="cancellationToken">Cancels a relayout.</param>
    /// <returns>What changed on the page; nothing when it is already showing or a listener canceled it.</returns>
    /// <exception cref="ArgumentException"><paramref name="element"/> has no <c>popover</c> attribute or is not in this page.</exception>
    public InputOutcome ShowPopover(Node element, Node invoker = default, CancellationToken cancellationToken = default)
    {
        FlushPending();
        return ShowPopoverCore(PopoverOf(element), invoker.IsNull ? default : _bridge.ToMutable(invoker), cancellationToken);
    }

    /// <summary>
    /// <c>element.hidePopover()</c>: closes the popovers shown above it, fires <c>beforetoggle</c>, removes it from the top layer, gives focus back
    /// to the element focused before it opened when focus was inside it, and queues <c>toggle</c>.
    /// </summary>
    /// <param name="element">An element with a <c>popover</c> attribute.</param>
    /// <param name="cancellationToken">Cancels a relayout.</param>
    /// <returns>What changed on the page; nothing when it is not showing.</returns>
    /// <exception cref="ArgumentException"><paramref name="element"/> has no <c>popover</c> attribute or is not in this page.</exception>
    public InputOutcome HidePopover(Node element, CancellationToken cancellationToken = default)
    {
        FlushPending();
        return HidePopoverCore(PopoverOf(element), true, cancellationToken);
    }

    /// <summary>
    /// <c>element.togglePopover(force)</c>: shows a hidden popover and hides a showing one, or goes to the state <paramref name="force"/> names.
    /// </summary>
    /// <param name="element">An element with a <c>popover</c> attribute.</param>
    /// <param name="force">True to show, false to hide, null to switch.</param>
    /// <param name="cancellationToken">Cancels a relayout.</param>
    /// <returns>What changed on the page.</returns>
    /// <exception cref="ArgumentException"><paramref name="element"/> has no <c>popover</c> attribute or is not in this page.</exception>
    public InputOutcome TogglePopover(Node element, bool? force = null, CancellationToken cancellationToken = default)
    {
        FlushPending();
        MutableNode m = PopoverOf(element);
        bool open = IsPopoverOpen(m);
        return force ?? !open ? ShowPopoverCore(m, default, cancellationToken) : HidePopoverCore(m, true, cancellationToken);
    }

    private MutableNode PopoverOf(Node element)
    {
        if (element.IsNull || !_bridge.Knows(element) || KindOf(element) == PopoverKind.None)
        {
            throw new ArgumentException("The element has no popover attribute.", nameof(element));
        }

        return _bridge.ToMutable(element);
    }

    private InputOutcome ShowPopoverCore(MutableNode m, MutableNode invoker, CancellationToken ct)
    {
        Node e = _bridge.ToNode(m);
        if (e.IsNull || IsPopoverOpen(m) || _page.IsRemoved(e))
        {
            return InputOutcome.None;
        }

        var before = new ToggleEvent("beforetoggle", "closed", "open", cancelable: true);
        if (!_events.Dispatch(before, TargetOf(e)))
        {
            return FlushStates(ct);
        }

        e = _bridge.ToNode(m);
        if (e.IsNull || IsPopoverOpen(m) || KindOf(e) == PopoverKind.None)
        {
            return InputOutcome.None;
        }

        InputOutcome outcome = InputOutcome.None;
        MutableNode previous = _focused.IsNull ? default : _bridge.ToMutable(_focused);
        PopoverKind kind = KindOf(e);
        if (kind is PopoverKind.Auto or PopoverKind.Hint)
        {
            // Popovers shown before it stay when they are its ancestors (it sits inside one, or its invoker does). A hint closes the hints
            // before it and leaves the auto popovers; an auto popover closes the hints as well.
            MutableNode keep = TopmostAutoAncestor(e, _bridge.ToNode(invoker), includeSelf: false);
            if (kind == PopoverKind.Hint)
            {
                if (!keep.IsNull && KindOf(_bridge.ToNode(keep)) != PopoverKind.Hint)
                {
                    keep = default;
                }

                outcome |= HideAutoUntil(keep, ct, hintsOnly: true);
            }
            else
            {
                outcome |= HideAutoUntil(default, ct, hintsOnly: true);
                outcome |= HideAutoUntil(keep, ct);
            }

            e = _bridge.ToNode(m);
            if (e.IsNull)
            {
                return outcome;
            }

            _closeStack.Add(m);
        }

        if (!invoker.IsNull)
        {
            _popoverInvoker[m] = invoker;
        }

        _previousFocus[m] = previous;
        outcome |= SetPopoverOpen(e, true, ct);
        _topLayerMoved = true;
        QueueToggle(m, "closed", "open");
        e = _bridge.ToNode(m);
        if (!e.IsNull)
        {
            foreach (Node d in e.DescendantElements)
            {
                if (FocusRules.HasAttribute(d, "autofocus") && IsFocusableNode(d))
                {
                    outcome |= SetFocus(d, FocusReason.Script, scroll: false);
                    break;
                }
            }
        }

        return outcome | FlushStates(ct);
    }

    private InputOutcome HidePopoverCore(MutableNode m, bool focusPrevious, CancellationToken ct)
    {
        Node e = _bridge.ToNode(m);
        if (e.IsNull || !IsPopoverOpen(m))
        {
            return InputOutcome.None;
        }

        InputOutcome outcome = InputOutcome.None;
        if (KindOf(e) is PopoverKind.Auto or PopoverKind.Hint)
        {
            // What was shown on top of it closes first, newest first.
            outcome |= HideAutoUntil(m, ct);
        }

        e = _bridge.ToNode(m);
        if (e.IsNull || !IsPopoverOpen(m))
        {
            return outcome;
        }

        _events.Dispatch(new ToggleEvent("beforetoggle", "open", "closed"), TargetOf(e));
        e = _bridge.ToNode(m);
        if (e.IsNull || !IsPopoverOpen(m))
        {
            return outcome | FlushStates(ct);
        }

        bool focusInside = !_focused.IsNull && IsInclusiveAncestor(e, _focused);
        _closeStack.Remove(m);
        _popoverInvoker.Remove(m);
        _previousFocus.Remove(m, out MutableNode previous);
        outcome |= SetPopoverOpen(e, false, ct);
        _topLayerMoved = true;
        QueueToggle(m, "open", "closed");
        if (focusPrevious && focusInside && !previous.IsNull)
        {
            Node back = _bridge.ToNode(previous);
            if (!back.IsNull && IsFocusableNode(back))
            {
                outcome |= SetFocus(back, FocusReason.Script, scroll: false);
            }
        }

        return outcome | FlushStates(ct);
    }

    // Hides auto and hint popovers (only the hints when asked), newest first, until `keep` is the newest (all of them when it is null).
    private InputOutcome HideAutoUntil(MutableNode keep, CancellationToken ct, bool hintsOnly = false)
    {
        InputOutcome outcome = InputOutcome.None;
        for (int guard = 0; guard < 64; guard++)
        {
            MutableNode top = default;
            for (int i = _closeStack.Count - 1; i >= 0; i--)
            {
                Node n = _bridge.ToNode(_closeStack[i]);
                if (!n.IsNull && KindOf(n) is var k && (hintsOnly ? k == PopoverKind.Hint : k is PopoverKind.Auto or PopoverKind.Hint) && IsPopoverOpen(_closeStack[i]))
                {
                    top = _closeStack[i];
                    break;
                }
            }

            if (top.IsNull || top == keep)
            {
                break;
            }

            outcome |= HidePopoverCore(top, false, ct);
            if (IsPopoverOpen(top))
            {
                break;
            }
        }

        return outcome;
    }

    // Opening a dialog hides the open auto and hint popovers except those the dialog sits inside.
    private InputOutcome HidePopoversForDialog(Node dialog, CancellationToken ct) =>
        _closeStack.Count == 0 ? InputOutcome.None : HideAutoUntil(TopmostAutoAncestor(dialog, default, includeSelf: false), ct);

    // The newest open auto popover that contains the node, or is opened by an element that contains it (an invoker is part of its popover).
    private MutableNode TopmostAutoAncestor(Node from, Node alsoFrom, bool includeSelf)
    {
        int best = -1;
        for (int pass = 0; pass < 2; pass++)
        {
            Node start = pass == 0 ? from : alsoFrom;
            bool self = pass == 0 ? includeSelf : true;
            for (Node a = start; !a.IsNull && a.IsElement; a = a.FlatParent)
            {
                if (a.Equals(start) && !self)
                {
                    continue;
                }

                MutableNode m = _bridge.ToMutable(a);
                best = Math.Max(best, _closeStack.IndexOf(m) is var i && i >= 0 && IsPopoverOpen(m) ? i : -1);
                if (InvokerTarget(a) is { IsNull: false } target)
                {
                    MutableNode tm = _bridge.ToMutable(target);
                    best = Math.Max(best, _closeStack.IndexOf(tm) is var j && j >= 0 && IsPopoverOpen(tm) ? j : -1);
                }
            }
        }

        return best < 0 ? default : _closeStack[best];
    }

    // The element a button's popovertarget names, when it is an auto popover (the id is looked up in the button's tree).
    private static Node InvokerTarget(Node button)
    {
        // A button whose command acts on a popover is its invoker too: a press on it is not outside the popover it toggles.
        if (FocusRules.IsHtml(button, "button") && TryParseCommand(button, out string command, out Node commandTarget)
            && command.EndsWith("-popover", StringComparison.Ordinal))
        {
            return KindOf(commandTarget) == PopoverKind.None ? default : commandTarget;
        }

        if (!IsInvokerButton(button) || !FocusRules.TryGetAttribute(button, "popovertarget", out ReadOnlySpan<char> id) || id.IsEmpty)
        {
            return default;
        }

        string want = id.ToString();
        foreach (Node n in button.Document!.Root.DescendantElements)
        {
            if (string.Equals(n.GetAttribute("id"), want, StringComparison.Ordinal))
            {
                return KindOf(n) == PopoverKind.None ? default : n;
            }
        }

        return default;
    }

    private static bool IsInvokerButton(Node n)
    {
        if (FocusRules.IsHtml(n, "button"))
        {
            return true;
        }

        return FocusRules.IsHtml(n, "input") && FocusRules.TryGetAttribute(n, "type", out ReadOnlySpan<char> t)
            && (t.Equals("button", StringComparison.OrdinalIgnoreCase) || t.Equals("reset", StringComparison.OrdinalIgnoreCase)
                || t.Equals("submit", StringComparison.OrdinalIgnoreCase) || t.Equals("image", StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// True when the host runs the activation behavior of <c>popovertarget</c> and <c>commandfor</c> buttons itself: a click then dispatches as
    /// usual, and the page shows, hides and commands nothing for it. Default false.
    /// </summary>
    public bool HostRunsInvokers { get; set; }

    /// <summary>
    /// True when the host runs the page's scripts: <c>noscript</c> is then not rendered (HTML section 15.3.1). Starts as
    /// <see cref="HtmlPageOptions.HostRunsScripts"/> (default false). Setting another value builds the page's boxes again in place, keeping focus,
    /// hover, form state, scroll positions and node identity, so paint again afterwards. Frames of the page are not affected. Call on the thread
    /// that owns the page.
    /// </summary>
    public bool HostRunsScripts
    {
        get => _options.HostRunsScripts;
        set
        {
            if (value == _options.HostRunsScripts)
            {
                return;
            }

            FlushPending();
            FlushStates(default);
            _options = _options.WithEnvironmentValues(_options.Environment, value);
            _page.Options = _options;

            // The cascade moves with it: style sheets can ask whether scripting is enabled.
            MediaFeatures media = CurrentMedia with { Scripting = HtmlPage.Scripting(value) };
            if (media.Scripting != CurrentMedia.Scripting)
            {
                DocumentStyles before = CurrentView();
                _view = before.WithContext(before.Context with { Media = media }, default);
                _live = null;
                _viewStale = false;
                _hostMedia = _hostMedia is null ? null : media;
                _page.RefreshFontFaces(before, _view, default);
            }

            // Always built again, also with no noscript yet: one inserted later must follow the new value.
            HtmlPage old = _page;
            Rebuild(default);
            SettleContainers(default);
            ClampScrollPositions();
            RefreshHover();
            if (!_focused.IsNull && !IsFocusableNode(_focused))
            {
                SetFocus(default, FocusReason.Script, false);
            }

            NoteFontFaces();
            FlushStates(default);
        }
    }

    // HTML "popover target attribute activation behavior": a click that no listener canceled on a button with popovertarget shows, hides or
    // toggles the popover it names, as popovertargetaction says.
    private InputOutcome RunPopoverInvoker(Node clicked, CancellationToken ct)
    {
        // A click listener may just have changed the button or what it names, and activation reads them as they are now: the changes are
        // taken in first. Only a click inside something that can be an invoker needs that.
        InputOutcome flushed = InputOutcome.None;
        if (!HostRunsInvokers && HasPendingChanges && IsInButtonOrInput(clicked))
        {
            MutableNode live = _bridge.ToMutable(clicked);
            flushed = FlushMutation(ct);
            clicked = _bridge.Snap.Contains(live) ? _bridge.ToNode(live) : default;
        }

        return flushed | RunInvoker(clicked, ct);
    }

    private static bool IsInButtonOrInput(Node n)
    {
        for (; n.IsElement; n = n.Parent)
        {
            if (FocusRules.IsHtml(n, "button") || FocusRules.IsHtml(n, "input"))
            {
                return true;
            }
        }

        return false;
    }

    private InputOutcome RunInvoker(Node clicked, CancellationToken ct)
    {
        Node button = default;
        for (Node a = clicked; a.IsElement; a = a.Parent)
        {
            if (IsInvokerButton(a))
            {
                button = a;
                break;
            }
        }

        if (HostRunsInvokers || button.IsNull || SubmitsOrResets(button) || IsDisabledControl(button))
        {
            return InputOutcome.None;
        }

        // A button that names an element with commandfor and carries a command runs that command; popovertarget is not consulted then (as Chrome does).
        if (FocusRules.IsHtml(button, "button") && TryParseCommand(button, out string command, out Node commandTarget))
        {
            return RunCommand(button, command, commandTarget, ct);
        }

        if (InvokerTarget(button) is not { IsNull: false } target)
        {
            return InputOutcome.None;
        }

        string action = (button.GetAttribute("popovertargetaction") ?? string.Empty).ToLowerInvariant();
        MutableNode m = _bridge.ToMutable(target);
        bool open = IsPopoverOpen(m);
        MutableNode invoker = _bridge.ToMutable(button);
        return action switch
        {
            "show" => open ? InputOutcome.None : ShowPopoverCore(m, invoker, ct),
            "hide" => open ? HidePopoverCore(m, true, ct) : InputOutcome.None,
            _ => open ? HidePopoverCore(m, true, ct) : ShowPopoverCore(m, invoker, ct),
        };
    }

    // HTML §4.10.6: the button's commandfor names an element by id (the first in tree order), and its command is a built-in keyword (ASCII
    // case-insensitive, reported in lower case) or a custom one starting with "--" (kept as written). Anything else runs nothing and fires nothing.
    private static bool TryParseCommand(Node button, out string command, out Node target)
    {
        command = string.Empty;
        target = default;
        if (!FocusRules.TryGetAttribute(button, "commandfor", out ReadOnlySpan<char> id) || id.IsEmpty
            || !FocusRules.TryGetAttribute(button, "command", out ReadOnlySpan<char> raw))
        {
            return false;
        }

        if (raw.StartsWith("--", StringComparison.Ordinal))
        {
            command = raw.ToString();
        }
        else
        {
            string lower = raw.ToString().ToLowerInvariant();
            if (lower is not ("show-modal" or "close" or "request-close" or "show-popover" or "hide-popover" or "toggle-popover"))
            {
                return false;
            }

            command = lower;
        }

        string want = id.ToString();
        foreach (Node n in button.Document!.Root.DescendantElements)
        {
            if (string.Equals(n.GetAttribute("id"), want, StringComparison.Ordinal))
            {
                target = n;
                break;
            }
        }

        if (target.IsNull)
        {
            return false;
        }

        // The dialog commands need a dialog; for any other element Chrome fires no event at all.
        return !(command is "show-modal" or "close" or "request-close") || FocusRules.IsHtml(target, "dialog");
    }

    // The command steps: the command event goes to the target first, and a listener that cancels it ends the matter.
    private InputOutcome RunCommand(Node button, string command, Node target, CancellationToken ct)
    {
        var e = new CommandEvent(command, button);
        if (!_events.Dispatch(e, TargetOf(target)))
        {
            return InputOutcome.DefaultPrevented;
        }

        target = Renode(target);
        if (target.IsNull || command.StartsWith("--", StringComparison.Ordinal) || !_bridge.Knows(target))
        {
            return InputOutcome.None;
        }

        MutableNode m = _bridge.ToMutable(target);
        if (m.IsNull || _page.IsRemoved(target))
        {
            return InputOutcome.None;
        }

        MutableNode invoker = _bridge.ToMutable(Renode(button));
        string? value = button.GetAttribute("value");
        switch (command)
        {
            case "show-modal":
                // An open dialog, or one shown as a popover, stays as it is.
                return FocusRules.HasAttribute(target, "open") || IsPopoverOpen(m) ? InputOutcome.None : ShowModal(target, ct);
            case "close":
                return CloseDialogCore(m, value, ct);
            case "request-close":
                return RequestCloseCore(m, value, ct);
        }

        if (KindOf(target) == PopoverKind.None)
        {
            return InputOutcome.None;
        }

        bool open = IsPopoverOpen(m);
        return command switch
        {
            "show-popover" => open ? InputOutcome.None : ShowPopoverCore(m, invoker, ct),
            "hide-popover" => open ? HidePopoverCore(m, true, ct) : InputOutcome.None,
            _ => open ? HidePopoverCore(m, true, ct) : ShowPopoverCore(m, invoker, ct),
        };
    }

    /// <summary>
    /// <c>dialog.requestClose(returnValue)</c> (HTML §4.11.4): asks an open dialog to close as Escape does. It gets a cancelable <c>cancel</c> event, and unless
    /// a listener cancels it the dialog closes as <see cref="CloseDialog"/> does; <c>closedby</c> is not consulted.
    /// </summary>
    /// <param name="dialog">A <c>dialog</c> element of this page.</param>
    /// <param name="returnValue">The new return value, or null to keep the one it has.</param>
    /// <param name="cancellationToken">Cancels a relayout.</param>
    /// <returns>What changed on the page; nothing when the dialog is not open, <see cref="InputOutcome.DefaultPrevented"/> when a listener canceled the request.</returns>
    /// <exception cref="ArgumentException"><paramref name="dialog"/> is not a <c>dialog</c> element of this page.</exception>
    public InputOutcome RequestCloseDialog(Node dialog, string? returnValue = null, CancellationToken cancellationToken = default)
    {
        FlushPending();
        if (dialog.IsNull || !FocusRules.IsHtml(dialog, "dialog") || !_bridge.Knows(dialog))
        {
            throw new ArgumentException("The element is not a dialog of this page.", nameof(dialog));
        }

        return RequestCloseCore(_bridge.ToMutable(dialog), returnValue, cancellationToken);
    }

    private InputOutcome RequestCloseCore(MutableNode m, string? returnValue, CancellationToken ct)
    {
        Node dialog = _bridge.ToNode(m);
        if (dialog.IsNull || !FocusRules.HasAttribute(dialog, "open"))
        {
            return InputOutcome.None;
        }

        if (!_events.Dispatch(new DomEvent("cancel", false, true), TargetOf(dialog)))
        {
            return InputOutcome.DefaultPrevented | FlushStates(ct);
        }

        return CloseDialogCore(m, returnValue, ct);
    }

    // HTML §4.10.6: in a form, a button that submits or resets does that and nothing else, and one without a type keyword that does
    // neither (it has a command or commandfor) does nothing at all. Only type=button runs its command or popover there.
    private bool SubmitsOrResets(Node button) =>
        !FormOwner(button).IsNull && (FocusRules.IsHtml(button, "button")
            ? !(FocusRules.TryGetAttribute(button, "type", out ReadOnlySpan<char> t) && t.Equals("button", StringComparison.OrdinalIgnoreCase))
            : IsSubmitter(button) || IsResetter(button));

    // Light dismissal (HTML §6.12.4): a press and release that both land outside the open auto and hint popovers close them all; ones
    // that land in (or on the invoker of) a popover close only what was shown above it. The newest dialog with closedby=any gets a close
    // request when both land outside it, as Chrome does: a click in a popover above it counts as outside, and it is handled apart from the
    // popovers, so one click closes the popovers and that dialog.
    private void NotePopoverPress(Node target, in PointerInput p)
    {
        _popoverDownTarget = _closeStack.Count == 0 || target.IsNull ? default : TopmostAutoAncestor(target, default, includeSelf: true);
        _lightDialog = _closeStack.Count == 0 ? default : NewestAnyDialog();
        _lightDialogPressedInside = !_lightDialog.IsNull && InsideDialog(_lightDialog, target, in p);
    }

    private MutableNode _lightDialog;
    private bool _lightDialogPressedInside;

    private InputOutcome LightDismiss(Node target, in PointerInput p, CancellationToken ct)
    {
        if (_closeStack.Count == 0 || target.IsNull)
        {
            _lightDialog = default;
            return InputOutcome.None;
        }

        _closeRequestMark = _queued.Count;
        MutableNode up = TopmostAutoAncestor(target, default, includeSelf: true);
        MutableNode down = _popoverDownTarget;
        _popoverDownTarget = default;
        InputOutcome outcome = up == down ? HideAutoUntil(up, ct) : InputOutcome.None;
        MutableNode dialog = _lightDialog;
        bool pressedInside = _lightDialogPressedInside;
        _lightDialog = default;
        if (!dialog.IsNull && !pressedInside && _closeStack.Contains(dialog) && ClosedByOf(dialog) == ClosedBy.Any && !InsideDialog(dialog, target, in p))
        {
            outcome |= CloseRequestDialog(dialog, ct);
        }

        return outcome;
    }

    private ClosedBy ClosedByOf(MutableNode m)
    {
        Node d = _bridge.ToNode(m);
        return d.IsNull || !FocusRules.HasAttribute(d, "open") ? ClosedBy.None : ClosedByOf(m, d);
    }

    private MutableNode NewestAnyDialog()
    {
        for (int i = _closeStack.Count - 1; i >= 0; i--)
        {
            Node n = _bridge.ToNode(_closeStack[i]);
            if (!n.IsNull && FocusRules.IsHtml(n, "dialog") && ClosedByOf(_closeStack[i]) == ClosedBy.Any)
            {
                return _closeStack[i];
            }
        }

        return default;
    }

    // Whether a press or release at p, which hit target, is inside the dialog: in its subtree, and for a modal also within its box (a click
    // on the backdrop reaches the dialog element itself).
    private bool InsideDialog(MutableNode m, Node target, in PointerInput p)
    {
        Node dialog = _bridge.ToNode(m);
        if (dialog.IsNull || target.IsNull || !IsInclusiveAncestor(dialog, target))
        {
            return false;
        }

        if (!target.Equals(dialog) || _bridge.Doc.GetFormState(m, FormStateKind.Modal) != true)
        {
            return true;
        }

        var r = _queries.GetBoundingClientRect(dialog);
        return p.X >= r.X && p.X < r.X + r.Width && p.Y >= r.Y && p.Y < r.Y + r.Height;
    }

    // A dialog is asked to close as Escape would: a cancelable cancel event first, then it closes unless a listener canceled it.
    private InputOutcome CloseRequestDialog(MutableNode m, CancellationToken ct)
    {
        Node dialog = _bridge.ToNode(m);
        if (dialog.IsNull || !FocusRules.HasAttribute(dialog, "open"))
        {
            return InputOutcome.None;
        }

        if (!_events.Dispatch(new DomEvent("cancel", false, true), TargetOf(dialog)))
        {
            return InputOutcome.DefaultPrevented | FlushStates(ct);
        }

        return CloseDialogCore(m, null, ct, fromCloseRequest: true);
    }

    // Whether a close request has something to close: an open dialog that takes close requests or an auto or hint popover.
    private bool IsCloseWatcher(MutableNode m)
    {
        Node e = _bridge.ToNode(m);
        if (e.IsNull)
        {
            return false;
        }

        return FocusRules.IsHtml(e, "dialog")
            ? FocusRules.HasAttribute(e, "open") && ClosedByOf(m, e) != ClosedBy.None
            : IsPopoverOpen(m) && KindOf(e) is PopoverKind.Auto or PopoverKind.Hint;
    }

    private int NewestCloseWatcher()
    {
        for (int i = _closeStack.Count - 1; i >= 0; i--)
        {
            if (IsCloseWatcher(_closeStack[i]))
            {
                return i;
            }
        }

        return -1;
    }

    /// <summary>Whether a close request has something to close: an open dialog whose <c>closedby</c> lets it answer one, or an open auto or hint popover. A host with a back button asks this before <see cref="RequestClose"/>, to leave the button to the app when nothing would close.</summary>
    /// <value>True when <see cref="RequestClose"/> would close something or let a <c>cancel</c> listener decide.</value>
    public bool HasCloseWatcher => NewestCloseWatcher() >= 0;

    /// <summary>
    /// Sends a close request as Escape does and as a back button or close gesture of the host would (HTML "close requests"): the newest open
    /// dialog or popover that takes one closes. All kinds share one stack in the order they opened: a modal dialog and a non-modal one with
    /// <c>closedby</c> of <c>closerequest</c> or <c>any</c> (a modal's default is <c>closerequest</c>; a non-modal dialog's is <c>none</c>, which
    /// ignores it), and auto and hint popovers. A dialog gets a cancelable <c>cancel</c> event first and stays open when a listener cancels it,
    /// then <c>close</c> fires, followed by <c>toggle</c>; a popover fires <c>beforetoggle</c> and <c>toggle</c>. Manual popovers never take one.
    /// </summary>
    /// <param name="cancellationToken">Cancels a relayout.</param>
    /// <returns>What changed on the page; <see cref="InputOutcome.None"/> when nothing takes a close request, <see cref="InputOutcome.DefaultPrevented"/> when a listener canceled it.</returns>
    public InputOutcome RequestClose(CancellationToken cancellationToken = default)
    {
        FlushPending();
        int i = NewestCloseWatcher();
        return i < 0 ? InputOutcome.None : CloseWatcherAt(i, cancellationToken);
    }

    private InputOutcome CloseWatcherAt(int index, CancellationToken ct)
    {
        _closeRequestMark = _queued.Count;
        MutableNode top = _closeStack[index];
        return FocusRules.IsHtml(_bridge.ToNode(top), "dialog") ? CloseRequestDialog(top, ct) : HidePopoverCore(top, true, ct);
    }

    // The close request of a keyboard (Escape).
    private bool TryCloseRequest(in KeyInput input, CancellationToken ct, out InputOutcome outcome)
    {
        outcome = InputOutcome.None;
        if (!input.Down || input.Key != "Escape" || _closeStack.Count == 0 || (input.Modifiers & (KeyModifiers.Control | KeyModifiers.Alt | KeyModifiers.Meta | KeyModifiers.Shift)) != 0)
        {
            return false;
        }

        int i = NewestCloseWatcher();
        if (i < 0)
        {
            return false;
        }

        outcome = CloseWatcherAt(i, ct);
        return true;
    }
}
