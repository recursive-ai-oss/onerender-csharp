using OneRender.Layout;
using OneRender.Style;
using OneRender.Tree;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Css;
using RecursiveAI.OneHtml.Mutation;
using RecursiveAI.OneHtml.Selectors;
using H = RecursiveAI.OneHtml.Events;

namespace OneRender.Interaction;

public sealed partial class InteractivePage
{
    private Node _navigationStart;
    private int _focusToken;

    private Node[] _order = new Node[64];
    private int[] _orderOrdinal = new int[64];
    private int[] _orderTab = new int[64];
    private readonly List<Node> _tabScratch = [];
    private Func<Node, bool>? _isFocusableFn;
    private int _orderCount;
    private int _positiveCount;
    private int _startOrdinal;

    /// <summary>Gives focus to an element, firing <c>blur</c>, <c>focusout</c>, <c>focus</c> and <c>focusin</c> in that order (UI Events §3.3.2).</summary>
    /// <param name="element">A focusable element (HTML §6.6.3: a rendered element with a valid <c>tabindex</c>, a link, a non-disabled form control and so on), or the null node to clear focus.</param>
    /// <param name="reason">How focus was requested; it decides <c>:focus-visible</c> (Selectors 4 §11). Default <see cref="FocusReason.Script"/>.</param>
    /// <param name="scrollIntoView">Whether to scroll the element into view (nearest) when it is not fully visible. Default true.</param>
    /// <param name="cancellationToken">Cancels a restyle that follows.</param>
    /// <returns>What happened; <see cref="InputOutcome.None"/> when the element is not focusable or already focused.</returns>
    /// <exception cref="OperationCanceledException">Cancelled while restyling.</exception>
    public InputOutcome Focus(Node element, FocusReason reason = FocusReason.Script, bool scrollIntoView = true, CancellationToken cancellationToken = default)
    {
        FlushPending();
        if (!element.IsNull)
        {
            if (!ReferenceEquals(element.Document, _page.Document))
            {
                return InputOutcome.None;
            }

            // HTML §6.6.4 the focusing steps: a shadow host whose root delegates focus gives it to its focus delegate.
            element = ResolveFocusTarget(element, H.FocusTrigger.Other);
            if (element.IsNull)
            {
                return InputOutcome.None;
            }
        }

        InputOutcome outcome = LeaveFrameFocus(cancellationToken);
        outcome |= SetFocus(element, reason, scrollIntoView);
        return outcome | FlushStates(cancellationToken);
    }

    /// <summary>
    /// <c>element.focus(options)</c> (HTML §6.6.3 focusing steps): focuses an element that is focusable, firing <c>blur</c>, <c>focusout</c>,
    /// <c>focus</c> and <c>focusin</c>, and scrolls it into view unless <paramref name="preventScroll"/> is set.
    /// </summary>
    /// <param name="element">A focusable element, or the null node to clear focus.</param>
    /// <param name="preventScroll">True to leave the scroll positions alone.</param>
    /// <param name="focusVisible">True or false forces whether the element matches <c>:focus-visible</c>; null lets the HTML heuristics decide
    /// (a script's focus shows it unless the last user input was a pointer and the previously focused element did not show it).</param>
    /// <param name="cancellationToken">Cancels a restyle that follows.</param>
    /// <returns>What happened; <see cref="InputOutcome.None"/> when the element is not focusable or already focused.</returns>
    /// <exception cref="OperationCanceledException">Cancelled while restyling.</exception>
    public InputOutcome Focus(Node element, bool preventScroll, bool? focusVisible, CancellationToken cancellationToken = default)
    {
        _focusVisibleOverride = focusVisible;
        try
        {
            return Focus(element, FocusReason.Script, !preventScroll, cancellationToken);
        }
        finally
        {
            _focusVisibleOverride = null;
        }
    }

    private bool? _focusVisibleOverride;
    private bool _autofocusDone;

    // HTML §6.6.4 (autofocus): the first rendering opportunity "flushes the autofocus candidates": the first element, in tree order, that has
    // the autofocus attribute and can take focus is focused, unless something already has focus. Done once per page, lazily, so a host that
    // sets its handlers right after Create sees the focus change.
    private void RunAutofocus()
    {
        if (_autofocusDone)
        {
            return;
        }

        _autofocusDone = true;
        if (!_focused.IsNull)
        {
            return;
        }

        foreach (Node e in Snapshot.Root.DescendantElements)
        {
            if (FocusRules.HasAttribute(e, "autofocus") && IsFocusableNode(e))
            {
                SetFocus(e, FocusReason.Script, scroll: true);
                FlushStates();
                return;
            }
        }
    }

    /// <summary>
    /// Sets the sequential focus navigation starting point (HTML §6.6.5): where <see cref="MoveFocus"/> begins when no element is focused, and
    /// where keyboard scrolling starts. A pointer press sets it to the node pressed; a host moves it after it scrolls to a fragment, so Tab
    /// continues from the target. Focusing an element makes the focused element the start instead, and moving focus with Tab clears this point.
    /// The point follows its node through edits and is cleared when the node leaves the document.
    /// </summary>
    /// <param name="node">Any node of this page, focusable or not; the null node clears the starting point.</param>
    /// <exception cref="ArgumentException"><paramref name="node"/> belongs to another document.</exception>
    public void SetNavigationStart(Node node)
    {
        FlushPending();
        if (!node.IsNull && !ReferenceEquals(node.Document, _page.Document))
        {
            throw new ArgumentException("The node belongs to another document.", nameof(node));
        }

        _navigationStart = node;
    }

    /// <summary>Removes focus from the focused element (<c>blur()</c>).</summary>
    /// <param name="cancellationToken">Cancels a restyle that follows.</param>
    /// <returns>What happened.</returns>
    public InputOutcome Blur(CancellationToken cancellationToken = default) => Focus(default(Node), FocusReason.Script, false, cancellationToken);

    /// <summary>
    /// Moves focus along the sequential focus navigation order (HTML §6.6.5): elements with a positive <c>tabindex</c> in ascending order,
    /// then the others with <c>tabindex</c> 0 or none in tree order; negative values are skipped.
    /// </summary>
    /// <param name="forward">True for Tab, false for Shift+Tab.</param>
    /// <param name="cancellationToken">Cancels a restyle that follows.</param>
    /// <returns>What happened.</returns>
    public InputOutcome MoveFocus(bool forward, CancellationToken cancellationToken = default)
    {
        FlushPending();
        _lastInputWasPointer = false;
        if (_focused.IsNull && FocusedFrame() is { } inner)
        {
            // Sequential navigation goes on inside the frame that has focus, and comes back out past its first or last stop.
            inner._inFrameTab = true;
            inner._leftByTab = false;
            InputOutcome within;
            try
            {
                within = FromFrame(inner.MoveFocus(forward, cancellationToken));
            }
            finally
            {
                inner._inFrameTab = false;
            }

            return inner._leftByTab ? within | LeaveFrameByTab(forward, cancellationToken) : within;
        }

        return MoveFocusFrom(default, forward, cancellationToken);
    }

    // Tab left the focused frame: navigation goes on from the frame's element.
    private InputOutcome LeaveFrameByTab(bool forward, CancellationToken cancellationToken)
    {
        Node holder = Renode(_focusHolder);
        // The next stop may be another frame, so whether this window gets focus again is decided there.
        bool away = _windowLeftForFrame;
        _windowLeftForFrame = false;
        InputOutcome left = LeaveFrameFocus(cancellationToken);
        _windowLeftForFrame = away;
        return left | MoveFocusFrom(holder, forward, cancellationToken);
    }

    private InputOutcome MoveFocusFrom(Node exited, bool forward, CancellationToken cancellationToken)
    {
        Node from = !exited.IsNull ? exited : _focused.IsNull ? _navigationStart : _focused;
        bool wasBlurred = _pageBlurred && _focused.IsNull;
        Node next = NextTabStop(from, forward);
        InputOutcome o;
        if (next.IsNull && _inFrameTab)
        {
            // Past the end of a frame's document: the embedding page takes over.
            _leftByTab = true;
            _navigationStart = default;
            return SetFocus(default, FocusReason.Keyboard, scroll: false) | FlushStates(cancellationToken);
        }

        Node current = exited.IsNull ? _focused : exited;
        if (next.IsNull && !current.IsNull && _orderCount > 0 && !_io.WrapTabNavigation)
        {
            // HTML §6.6.5 "sequential focus navigation": past the last (or before the first) stop focus leaves the document for the user
            // agent's own interface, so the element blurs and so does the window. A page with no interface of its own (the default host) gets
            // the focus straight back when going backwards, at the last stop; going forwards the page stays unfocused until the next Tab.
            Node leaving = current;
            _navigationStart = default;
            o = SetFocus(default, FocusReason.Keyboard, scroll: false);
            if (!_windowLeftForFrame)
            {
                FireWindowFocus("blur", _lastTime);
            }

            _windowLeftForFrame = false;
            _pageBlurred = true;

            // The only stop of the page is the control just left: going back around would land on it again, so the focus stays out of the page.
            if (!forward && !_order[_orderCount - 1].Equals(leaving))
            {
                FireWindowFocus("focus", _lastTime);
                _pageBlurred = false;
                next = _order[_orderCount - 1];
                if (TryTabIntoFrame(next, forward, cancellationToken, out InputOutcome entered))
                {
                    return o | entered;
                }

                o |= SetFocus(next, FocusReason.Keyboard, scroll: true);
                EnterScrollParts(next, forward);
            }

            return o | FlushStates(cancellationToken);
        }

        if (wasBlurred && !next.IsNull)
        {
            FireWindowFocus("focus", _lastTime);
        }

        _pageBlurred = false;
        if (!IsFrameStop(next))
        {
            ReturnToWindow();
        }

        if (TryTabIntoFrame(next, forward, cancellationToken, out InputOutcome into))
        {
            return into;
        }

        o = SetFocus(next, FocusReason.Keyboard, scroll: true);
        if (!next.IsNull)
        {
            _navigationStart = default;
            EnterScrollParts(next, forward);
        }

        return o | FlushStates(cancellationToken);
    }

    private bool _pageBlurred;

    private bool IsFrameStop(Node stop)
    {
        StyledNode node = stop.IsNull ? default : _page.Styled.FindBySource(stop.Index);
        return !node.IsNull && TryLiveFrameOf(node, out _);
    }

    // True when some listener of the type sits on the event's path (a node up to the root, the document or the window), so nothing is built for
    // an event nobody hears.
    private bool IsListenedAt(Node target, string type)
    {
        if (_events.HasListeners(EventTarget.Window, type))
        {
            return true;
        }

        for (Node n = target; !n.IsNull; n = n.Parent)
        {
            if (_events.HasListeners(EventTarget.Of(n), type))
            {
                return true;
            }
        }

        return false;
    }

    private void FireWindowFocus(string type, double time)
    {
        FocusEvent e = _fe.IsDispatching ? new FocusEvent(type) : _fe;
        e.Ctx ??= _bridge;
        e.Reset(type, false, false, time);
        e.RelatedTarget = default;
        _events.Dispatch(e, EventTarget.Window);
    }

    /// <summary>The elements in sequential navigation order right now (copying; for tools and tests, not for frames). Pending edits are shown first.</summary>
    /// <returns>The tab stops.</returns>
    public Node[] GetTabOrder()
    {
        FlushPending();
        BuildTabOrder(default, true);
        return _order.AsSpan(0, _orderCount).ToArray();
    }

    private bool IsFocusableNode(Node n) => FocusRules.IsFocusable(n, _page.Styled, _fallbackHidden ??= FallbackHidden);

    private Func<Node, bool, bool>? _fallbackHidden;

    // What a canvas keeps as fallback content has no box, so the cascade is asked directly whether author styles hide it (display: none,
    // visibility: hidden), the way they would on a rendered element.
    private bool FallbackHidden(Node n, bool self)
    {
        Node inSnapshot = InSnapshot(n);
        ComputedStyle s = _live is not null ? _live.GetStyle(inSnapshot) : _view.GetStyle(inSnapshot);
        // display: none hides the whole subtree; visibility inherits, so the element's own computed value already has its ancestors in it.
        return !s.Display.IsRendered || (self && s.Visibility != VisibilityValue.Visible);
    }

    // The element a focus request lands on: the node itself when it is focusable, its focus delegate when it is a shadow host whose root
    // delegates focus (HTML §6.6.4), and nothing otherwise. A host that already contains the focus keeps it.
    private Node ResolveFocusTarget(Node n, H.FocusTrigger trigger)
    {
        if (n.IsElement && n.IsShadowHost && n.ShadowRoot.DelegatesFocus)
        {
            if (!_focused.IsNull && IsShadowIncludingAncestor(n, _focused))
            {
                return _focused;
            }

            Node d = H.ShadowDom.FocusDelegate(DocumentSnapshots.Current(n), trigger, _isFocusableFn ??= IsFocusableNode);
            return DocumentSnapshots.Original(d, _page.Document);
        }

        return IsFocusableNode(n) ? n : default;
    }

    private static bool IsShadowIncludingAncestor(Node ancestor, Node node)
    {
        for (Node n = node; !n.IsNull; n = UpTree(n))
        {
            if (n.Equals(ancestor))
            {
                return true;
            }
        }

        return false;
    }

    // The parent in the shadow-including tree: a shadow root's parent is its host.
    private static Node UpTree(Node n)
    {
        Node p = n.Parent;
        return p.IsNull && n.IsShadowRoot ? n.Host : p;
    }

    // The nearest element, from the node outward through slots and shadow hosts, that can take focus; a delegating host gives its delegate.
    private Node FocusableAncestorOrSelf(Node n)
    {
        for (Node e = n; !e.IsNull; e = e.FlatParent)
        {
            if (!e.IsElement)
            {
                continue;
            }

            Node target = ResolveFocusTarget(e, H.FocusTrigger.Click);
            if (!target.IsNull)
            {
                return target;
            }

            // A press on an open dialog outside its controls leaves focus on the dialog (the reference browser does so for modal and
            // non-modal ones alike), not on the page behind it.
            if (FocusRules.IsHtml(e, "dialog") && FocusRules.HasAttribute(e, "open"))
            {
                return e;
            }
        }

        return default;
    }

    private InputOutcome SetFocus(Node target, FocusReason reason, bool scroll)
    {
        Node old = _focused;
        if (old.Equals(target))
        {
            return InputOutcome.None;
        }

        // Selectors 4 §11 / HTML §6.6.4: keyboard focus shows the ring; pointer focus only on text entry; script focus follows the
        // last kind of user input and whether the previous focus showed.
        // HTML §6.6.4 ("focus-visible"): an element that supports keyboard text entry always matches, however it was focused.
        bool visible = _focusVisibleOverride is { } forced ? forced : (!target.IsNull && FocusRules.IsTextEntry(target)) || reason switch
        {
            FocusReason.Keyboard => true,
            FocusReason.PointingDevice => false,
            _ => !_lastInputWasPointer || _focusVisible,
        };

        int token = ++_focusToken;
        _focusPart = -1;
        if (!old.IsNull)
        {
            EndEditing(old, _lastTime);
            EndHostComposition(_lastTime);

            // The field's change event (and a committed host composition) ran listeners, which may have edited the document and committed (a layout query does). The page was
            // renumbered then, so the target is looked up again; keeping the old number would focus, and scroll into view, another element.
            target = Renode(target);
        }

        // The page's own state is final before the events run, so listeners that query the page see the new focus.
        _focused = target;
        if (_mutable is null && !target.IsNull && !HostOf(target).IsNull)
        {
            // Text in an editing host is edited as DOM mutations, which a page made from parsed HTML has no document for yet.
            EnsureMutableLayer();
        }

        MediaFocusMoved(old, target);
        _focusReason = reason;
        _focusVisible = !target.IsNull && visible;
        MarkDirty();
        _selectionSinceFocus = false;
        PlaceCaretOnFocus(target);
        RefreshHostView(_lastTime, restart: true);
        if (!target.IsNull)
        {
            BeginEditing(target, reason, _lastTime);
        }

        // HTML §6.6.4 focus update steps with the UI Events sequence (blur, focusout, focus, focusin): OneHtml fires them, retargets each
        // event's relatedTarget for the listener that sees it, and records the focused element in the document.
        MutableNode oldM = old.IsNull ? default : _bridge.ToMutable(old);
        MutableNode newM = target.IsNull ? default : _bridge.ToMutable(target);
        MutableDocument doc = _bridge.Doc;
        // The document fires blur and focusout itself when the focused element is removed from it, and then has no focused element: those
        // events are not fired a second time for the focus fixup.
        if (!oldM.IsNull && H.Focus.FocusedElement(doc).IsNull)
        {
            oldM = default;
        }


        // Script reads :focus-visible from the document (the host decides it, HTML §6.6.4 "focus-visible" heuristics), so it is written before
        // any event of this move runs.
        doc.FocusSource = _focusVisible || reason == FocusReason.Keyboard ? FocusSource.Keyboard : FocusSource.PointingDevice;
        doc.FocusVisible = _focusVisible;
        // HTML §6.6.4 focus update steps: the old element has lost the focus when blur and focusout run, and the new one is designated
        // after them, so their listeners see no focused element.
        bool pending = _focusPending;
        _focusPending = !newM.IsNull;
        try
        {
            H.Focus.UpdateInOrder(doc, oldM, newM, _focusInOutAfter ? H.FocusEventOrder.FocusInOutAfter : H.FocusEventOrder.Standard, null, _lastTime, _bridge);
        }
        finally
        {
            _focusLeaving = false;
            _focusPending = pending;
        }

        _bridge.ThrowPendingCancel();
        target = Renode(target);
        if (token != _focusToken)
        {
            return InputOutcome.FocusChanged;
        }

        if (!target.IsNull && _edit is not null && _editElement.Equals(target))
        {
            // HTML §4.10.5.2 / Selection API: focusing a text control selects its text when focus came from the keyboard (a select event), and
            // places a selection in it (selectionchange).
            if (reason == FocusReason.Keyboard && !_edit.Editor.IsCollapsed && IsListenedAt(target, "select"))
            {
                _deferredSelect = target;
            }

            if (IsListenedAt(target, "selectionchange"))
            {
                FireSimple("selectionchange", true, false, target, _lastTime);
            }

            target = Renode(target);
        }

        InputOutcome o = InputOutcome.FocusChanged;
        o |= RefreshPickerFocus(old, target, reason, default);
        if (scroll && !target.IsNull)
        {
            o |= ScrollIntoViewCore(target);
        }

        return o;
    }

    // ------------------------------------------------------------------ sequential navigation order

    private void BuildTabOrder(Node startPoint, bool forward)
    {
        _orderCount = 0;
        _positiveCount = 0;
        _startOrdinal = startPoint.IsNull ? -1 : startPoint.Index;

        // HTML §6.6.5: the flattened focus navigation scope of the document (shadow hosts and slots own scopes), positive tabindex values
        // first in ascending order, then the rest in tree order. OneHtml builds the order; the page says what is focusable in rendering.
        // (An edited parsed page keeps its edits in a second snapshot with the same node numbering; the order reads that one.)
        H.ShadowDom.SequentialFocusOrder(Snapshot.Root, _tabScratch, _isFocusableFn ??= IsFocusableNode);
        ApplyReadingFlow(_tabScratch);
        _tabScratch.RemoveAll(static n => FocusRules.IsHtml(n, "dialog") && !FocusRules.TryGetTabIndex(n, out _));
        int count = _tabScratch.Count;
        if (_order.Length < count)
        {
            int size = Math.Max(count, _order.Length * 2);
            _order = new Node[size];
            _orderOrdinal = new int[size];
            _orderTab = new int[size];
        }

        for (int i = 0; i < count; i++)
        {
            Node n = DocumentSnapshots.Original(_tabScratch[i], _page.Document);
            _order[i] = n;
            _orderOrdinal[i] = n.Index;
            _orderTab[i] = FocusRules.TryGetTabIndex(n, out int ti) ? ti : 0;
        }

        _tabScratch.Clear();
        count = CollapseRadioGroups(count, forward);
        _orderCount = count;
        int positive = 0;
        while (positive < count && _orderTab[positive] > 0)
        {
            positive++;
        }

        _positiveCount = positive;
    }

    // CSS Display 4 section 5: the children of a reading flow container are visited in the order reading-flow and reading-order ask for.
    // Pages without such a container keep the order HTML gives, at no cost.
    private void ApplyReadingFlow(List<Node> order)
    {
        if (order.Count < 2 || !ReadingFlowOrder.AnyContainer(_page.Styled))
        {
            return;
        }

        var flow = new ReadingFlowOrder(_page.Styled, ReadingRectOf);
        flow.Build(Snapshot.Root);
        flow.Reorder(order, static n => FocusRules.TryGetTabIndex(n, out int t) ? t : 0);
    }

    // The border box of an item relative to the fragment of its container that holds it, and that fragment's number among the container's.
    private ReadingFlowOrder.ItemRect? ReadingRectOf(StyledNode styled)
    {
        Layout.Fragment f = _page.Fragments.FragmentOf(_page.Boxes.PrincipalBox(styled));
        if (f.IsNull)
        {
            return null;
        }

        int number = 0;
        Layout.Fragment parent = f.Parent;
        if (!parent.IsNull)
        {
            for (Layout.Fragment q = _page.Fragments.FragmentOf(parent.Box); !q.IsNull && !q.Equals(parent) && number < 100_000; q = q.NextOfBox)
            {
                number++;
            }
        }

        return new ReadingFlowOrder.ItemRect(f.BorderBox, number);
    }

    // HTML "radio button group" and sequential focus navigation: a radio button group is one tab stop. When one of its buttons is checked
    // only that one is a stop; with none checked, the stop is the first button in the direction of travel. Checkedness is read live
    // (IsChecked), so it holds for state set after creation. Radio buttons without a name are their own group (HTML §4.10.5.1.17).
    private int CollapseRadioGroups(int count, bool forward)
    {
        Dictionary<(int Owner, string Name), (int First, int Last, int Checked)>? groups = null;
        for (int i = 0; i < count; i++)
        {
            if (!IsRadio(_order[i]) || !TryRadioKey(_order[i], out var key))
            {
                continue;
            }

            groups ??= [];
            if (!groups.TryGetValue(key, out var g))
            {
                g = (i, i, -1);
            }

            g.Last = i;
            if (g.Checked < 0 && IsChecked(_order[i]))
            {
                g.Checked = i;
            }

            groups[key] = g;
        }

        if (groups is null)
        {
            return count;
        }

        int w = 0;
        for (int i = 0; i < count; i++)
        {
            if (IsRadio(_order[i]) && TryRadioKey(_order[i], out var key))
            {
                var g = groups[key];
                int keep = g.Checked >= 0 ? g.Checked : (forward ? g.First : g.Last);
                if (keep != i)
                {
                    continue;
                }
            }

            _order[w] = _order[i];
            _orderOrdinal[w] = _orderOrdinal[i];
            _orderTab[w] = _orderTab[i];
            w++;
        }

        return w;
    }

    private bool TryRadioKey(Node radio, out (int Owner, string Name) key)
    {
        string? name = DocumentSnapshots.Attr(radio, "name");
        if (string.IsNullOrEmpty(name))
        {
            key = default;
            return false;
        }

        Node owner = FormOwner(radio);
        key = (owner.IsNull ? -1 : owner.Index, name);
        return true;
    }

    private Node NextTabStop(Node from, bool forward)
    {
        BuildTabOrder(from, forward);
        int count = _orderCount;
        if (count == 0)
        {
            return default;
        }

        int idx = -1;
        if (!from.IsNull)
        {
            for (int i = 0; i < count; i++)
            {
                if (_order[i].Equals(from))
                {
                    idx = i;
                    break;
                }
            }
        }

        int next;
        if (idx >= 0)
        {
            next = forward ? idx + 1 : idx - 1;
        }
        else if (from.IsNull || _startOrdinal < 0)
        {
            next = forward ? 0 : count - 1;
        }
        else if (forward)
        {
            // Not itself a tab stop: continue from its place in tree order within the group of tabindex 0 / default stops.
            next = count;
            for (int i = _positiveCount; i < count; i++)
            {
                if (_orderOrdinal[i] > _startOrdinal)
                {
                    next = i;
                    break;
                }
            }
        }
        else
        {
            next = -1;
            for (int i = count - 1; i >= _positiveCount; i--)
            {
                if (_orderOrdinal[i] < _startOrdinal)
                {
                    next = i;
                    break;
                }
            }
        }

        if (next >= 0 && next < count)
        {
            return _order[next];
        }

        if (!_io.WrapTabNavigation || _inFrameTab)
        {
            return default;
        }

        return _order[forward ? 0 : count - 1];
    }
}
