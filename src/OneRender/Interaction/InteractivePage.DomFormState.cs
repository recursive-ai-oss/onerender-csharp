using OneRender.Forms;
using OneRender.Tree;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Css;
using RecursiveAI.OneHtml.Mutation;
using RecursiveAI.OneHtml.Selectors;

namespace OneRender.Interaction;

// Form state that lives on the DOM node (HTML §4.10.5.4 checkedness, §4.10.11 value, and the state a host feeds: validity,
// user interaction, popover and modal). A script runtime or a host changes it through the MutableDocument without touching the
// attributes, so no change set names it; the page takes it from the document's form-state feed at each flush and restyles only
// what the state reaches.
public sealed partial class InteractivePage
{
    private readonly List<FormStateChange> _domForm = [];
    private FormStateChange[] _domFormApply = new FormStateChange[16];

    // The elements in the top layer, the first one added first (HTML §6.12.1: a modal dialog or a showing popover is appended to its document's
    // top layer and removed from it when it closes). Held as mutable nodes, which survive the renumbering of a commit.
    private readonly List<MutableNode> _topLayer = [];

    // The place of an element in the top layer, 1 for the first; 0 when it is not in it. The front end asks while it builds the styled tree.
    private int TopLayerOrderOf(Node node)
    {
        WorkingSnapshot snap = _bridge.Snap;
        if (_topLayer.Count == 0 || (node = TwinNode(node, snap)).IsNull)
        {
            return 0;
        }

        MutableNode m = snap.ToMutable(node);
        for (int i = 0; i < _topLayer.Count; i++)
        {
            if (_topLayer[i] == m)
            {
                return i + 1;
            }
        }

        return 0;
    }

    // The node in the document the top layer is kept for. A page made from markup is edited through snapshots of its own, which number the
    // nodes as the twin does (a parsed page never changes structure); a live page's styled tree is built from the snapshot itself.
    private Node TwinNode(Node node, WorkingSnapshot snap)
    {
        if (ReferenceEquals(node.Document, snap.Document))
        {
            return node;
        }

        return _mutable is null && !node.IsNull && node.Index < snap.Document.NodeCount ? snap.Document.GetNode(node.Index) : default;
    }

    // The modal dialogs, the one added first first. The topmost makes the rest of the document inert (HTML "blocked by a modal dialog").
    private readonly List<MutableNode> _modals = [];

    // The elements in full screen, the one that entered first first; the root element is not among them.
    private readonly List<MutableNode> _fullscreen = [];

    // The elements that entered full screen since the last drain.
    private readonly List<MutableNode> _entered = [];

    // The viewport's scroll position when the first element entered full screen, to go back to when the last one leaves.
    private (double X, double Y) _scrollBeforeFullscreen;
    private bool _restoreScroll;
    private bool _fullscreenMoved;

    // Whether a modal dialog or a full screen element blocks the node: there is one, and the node is not a flat-tree inclusive descendant
    // of it, so light children slotted into a dialog in a shadow tree are inside it (HTML "blocked by a modal dialog"). The topmost modal
    // dialog decides, also over an element that entered full screen after it opened; else the topmost full screen element does, and unlike
    // a dialog it blocks what was added to the top layer above it too (as Chrome does).
    private bool BlockedByModal(Node node)
    {
        WorkingSnapshot snap = _bridge.Snap;
        List<MutableNode> blockers = _modals.Count > 0 ? _modals : _fullscreen;
        if (blockers.Count == 0 || (node = TwinNode(node, snap)).IsNull)
        {
            return false;
        }

        MutableNode top = blockers[^1];
        for (Node n = node; !n.IsNull; n = n.FlatParent)
        {
            if (snap.ToMutable(n) == top)
            {
                return false;
            }
        }

        return true;
    }

    private readonly List<MutableNode> _leftTopLayer = [];

    // Set when a removal or a move changed what the top layer holds or blocks and the page does not show that yet.
    private bool _topLayerLeft;

    // Takes out of the top layer what the document's removals took out of it.
    private void ForgetRemovedFromTopLayer()
    {
        if (_feed is null)
        {
            return;
        }

        _feed.TakeLeft(_leftTopLayer);
        if (_leftTopLayer.Count == 0)
        {
            return;
        }

        foreach (MutableNode m in _leftTopLayer)
        {
            // Not ||: both lists let go of the element.
            bool blocked = _modals.Remove(m) | LeaveFullscreen(m);
            _topLayerLeft |= _topLayer.Remove(m) | blocked;

            // A dialog that was removed gives focus back to nobody when it is closed later.
            _previousFocus.Remove(m);
        }

        _leftTopLayer.Clear();
        _page.Form.TopLayerCount = _topLayer.Count;
        HookTopLayer();
    }

    private readonly List<int> _memberSources = [];

    // Tells the page which of its elements are in the top layer now.
    private void NoteTopLayerMembers()
    {
        _memberSources.Clear();
        WorkingSnapshot snap = _bridge.Snap;
        foreach (MutableNode m in _topLayer)
        {
            Node n = snap.ToNode(m);
            if (!n.IsNull)
            {
                _memberSources.Add(n.Index);
            }
        }

        _page.NoteTopLayerChange(_memberSources);
    }

    private void HookTopLayer()
    {
        _page.Form.TopLayerOrderOf = TopLayerOrderOf;
        _page.Form.BlockedByModal = BlockedByModal;
        _page.Form.ModalCount = _modals.Count + _fullscreen.Count;
    }

    // Records a modal change. Returns whether the set of modal dialogs changed.
    private bool NoteModal(Node element, bool modal)
    {
        MutableNode m = _bridge.Snap.ToMutable(element);
        int at = m.IsNull ? -1 : _modals.IndexOf(m);
        if (m.IsNull || modal == (at >= 0))
        {
            return false;
        }

        if (modal)
        {
            _modals.Add(m);
        }
        else
        {
            _modals.RemoveAt(at);
        }

        return true;
    }

    private bool InTopLayer(Node element)
    {
        MutableNode m = _bridge.Snap.ToMutable(element);
        return !m.IsNull && (_bridge.Doc.GetFormState(m, FormStateKind.PopoverOpen) == true || _bridge.Doc.GetFormState(m, FormStateKind.Modal) == true
            || IsFullscreenInLayer(m));
    }

    // The root element fills the viewport as it is: it is not lifted above anything and blocks nothing.
    private bool IsFullscreenInLayer(MutableNode m) =>
        _bridge.Doc.GetFormState(m, FormStateKind.Fullscreen) == true && m.Parent.Kind != NodeKind.Document;

    // Records a full screen change. An element that enters goes to the top of the top layer, also when it was in it already (Fullscreen
    // Standard, "add to the top layer"). Returns whether anything moved.
    private bool NoteFullscreen(Node element)
    {
        MutableNode m = _bridge.Snap.ToMutable(element);
        bool on = !m.IsNull && IsFullscreenInLayer(m);
        if (m.IsNull || on == _fullscreen.Contains(m))
        {
            return false;
        }

        if (on)
        {
            if (_fullscreen.Count == 0)
            {
                ViewportOffset(out double x, out double y);
                _scrollBeforeFullscreen = (x, y);
                _restoreScroll = false;
            }

            _fullscreen.Add(m);
            _topLayer.Remove(m);
            _topLayer.Add(m);
            _entered.Add(m);
        }
        else
        {
            LeaveFullscreen(m);
            if (!InTopLayer(element))
            {
                _topLayer.Remove(m);
            }
        }

        _fullscreenMoved = true;
        return true;
    }

    private bool LeaveFullscreen(MutableNode m)
    {
        if (!_fullscreen.Remove(m))
        {
            return false;
        }

        _restoreScroll = _fullscreen.Count == 0;
        _fullscreenMoved = true;
        return true;
    }

    // The document does not say in which order states set before one flush were set, so elements that entered full screen together are
    // stacked in tree order: an ancestor below its descendant.
    private void OrderEntered()
    {
        if (_entered.Count > 1)
        {
            WorkingSnapshot snap = _bridge.Snap;
            _entered.Sort((a, b) => snap.ToNode(a).Index.CompareTo(snap.ToNode(b).Index));
            foreach (MutableNode m in _entered)
            {
                _fullscreen.Remove(m);
                _fullscreen.Add(m);
                _topLayer.Remove(m);
                _topLayer.Add(m);
            }
        }

        _entered.Clear();
    }

    // After the page shows a change of what is in full screen: focus that is now outside is dropped, and when the last element has left,
    // the viewport scrolls back.
    private InputOutcome SettleFullscreen()
    {
        if (!_fullscreenMoved)
        {
            return InputOutcome.None;
        }

        _fullscreenMoved = false;
        InputOutcome outcome = InputOutcome.None;
        if (!_focused.IsNull && !IsFocusableNode(_focused))
        {
            outcome |= SetFocus(default, FocusReason.Script, false);
        }

        if (_restoreScroll)
        {
            _restoreScroll = false;
            if (ScrollViewportTo(_scrollBeforeFullscreen.X, _scrollBeforeFullscreen.Y))
            {
                outcome |= InputOutcome.Scrolled;
            }
        }

        return outcome;
    }

    // Records a modal or popover change. Returns whether the top layer's membership changed.
    private bool NoteTopLayer(Node element, bool inLayer)
    {
        MutableNode m = _bridge.Snap.ToMutable(element);
        if (m.IsNull)
        {
            return false;
        }

        int at = _topLayer.IndexOf(m);
        if (inLayer == (at >= 0))
        {
            return false;
        }

        if (inLayer)
        {
            _topLayer.Add(m);
        }
        else
        {
            _topLayer.RemoveAt(at);
        }

        return true;
    }

    /// <summary>
    /// Sets whether a popover is showing, as <c>showPopover()</c> and <c>hidePopover()</c> do. The page has no top layer of its own for
    /// popovers: this feeds <c>:popover-open</c>, so the user-agent rule that hides an element with a <c>popover</c> attribute stops matching.
    /// </summary>
    /// <param name="element">An element with a <c>popover</c> attribute, or a <c>dialog</c> shown as a popover.</param>
    /// <param name="open">True to show it, false to hide it.</param>
    /// <param name="cancellationToken">Cancels the restyle and relayout.</param>
    /// <returns>What changed on the page; nothing when the state was already that.</returns>
    public InputOutcome SetPopoverOpen(Node element, bool open, CancellationToken cancellationToken = default) =>
        SetHostFormState(element, FormStateKind.PopoverOpen, open, cancellationToken);

    /// <summary>
    /// Sets whether an element is in the top layer as a modal (<c>dialog.showModal()</c>, fullscreen). It feeds <c>:modal</c>; the page does
    /// makes the rest of the document inert, as a modal dialog does (HTML "blocked by a modal dialog"): the page outside the topmost modal
    /// is not hit, cannot take focus and its text cannot be selected, and its <c>::backdrop</c> covers the viewport and is hit in its place.
    /// </summary>
    /// <param name="element">The element.</param>
    /// <param name="modal">True when it is modal.</param>
    /// <param name="cancellationToken">Cancels the restyle and relayout.</param>
    /// <returns>What changed on the page; nothing when the state was already that.</returns>
    public InputOutcome SetModal(Node element, bool modal, CancellationToken cancellationToken = default) =>
        SetHostFormState(element, FormStateKind.Modal, modal, cancellationToken);

    /// <summary>
    /// Puts an element in full screen or takes it out, as the Fullscreen Standard's flag does: it feeds <c>:fullscreen</c>, paints and is
    /// hit above the whole page with its <c>::backdrop</c>, and makes the rest of the document inert. The page keeps no full screen rules
    /// of its own: the host decides what may enter, sizes the viewport and fires <c>fullscreenchange</c>. See <c>docs/fullscreen.md</c>.
    /// </summary>
    /// <param name="element">The element. The root element matches <c>:fullscreen</c> but stays where it is and blocks nothing.</param>
    /// <param name="fullscreen">True to enter, false to leave.</param>
    /// <param name="cancellationToken">Cancels the restyle and relayout.</param>
    /// <returns>What changed on the page; nothing when the state was already that.</returns>
    public InputOutcome SetFullscreen(Node element, bool fullscreen, CancellationToken cancellationToken = default) =>
        SetHostFormState(element, FormStateKind.Fullscreen, fullscreen ? true : null, cancellationToken);

    /// <summary>
    /// Reports the constraint validity of a control, <c>form</c> or <c>fieldset</c> as the host computed it (HTML §4.10.20). It feeds
    /// <c>:valid</c>, <c>:invalid</c>, <c>:user-valid</c> and <c>:user-invalid</c>; without a report the page uses the attribute-based approximation.
    /// </summary>
    /// <param name="element">The element.</param>
    /// <param name="valid">True for valid, false for invalid, null to go back to the approximation.</param>
    /// <param name="cancellationToken">Cancels the restyle and relayout.</param>
    /// <returns>What changed on the page.</returns>
    public InputOutcome SetValidity(Node element, bool? valid, CancellationToken cancellationToken = default) =>
        SetHostFormState(element, FormStateKind.Valid, valid, cancellationToken);

    /// <summary>
    /// Marks a control as edited by the user, or its form as submitted (Selectors 4 §6.3). <c>:user-valid</c> and <c>:user-invalid</c> match
    /// a control only after this.
    /// </summary>
    /// <param name="element">The control.</param>
    /// <param name="interacted">True when the user interacted with it, null to clear the flag.</param>
    /// <param name="cancellationToken">Cancels the restyle and relayout.</param>
    /// <returns>What changed on the page.</returns>
    public InputOutcome SetUserInteracted(Node element, bool? interacted, CancellationToken cancellationToken = default) =>
        SetHostFormState(element, FormStateKind.UserInteracted, interacted, cancellationToken);

    private InputOutcome SetHostFormState(Node element, FormStateKind kind, bool? value, CancellationToken ct)
    {
        if (element.IsNull || !element.IsElement)
        {
            return InputOutcome.None;
        }

        FlushPending();
        MutableNode m = _bridge.ToMutable(element);
        if (m.IsNull)
        {
            return InputOutcome.None;
        }

        MutableDocument doc = _bridge.Doc;
        if (doc.GetFormState(m, kind) == value)
        {
            return InputOutcome.None;
        }

        doc.SetFormState(m, kind, value);
        return DrainDomFormState(ct);
    }

    // The document's form state changes go to every page that follows it, not to whichever flushes first.
    private FormStateFeed.Subscription? _feed;

    private FormStateFeed.Subscription Feed
    {
        get
        {
            if (_feed is null)
            {
                _feed = FormStateFeed.For(_bridge.Doc).Join(_bridge.Doc, _bridge.Snap);
                _feed.NotesRemovals = () => _page.Scroll.Used || _page.Styled.Frames is not null;
            }

            return _feed;
        }
    }

    // Takes what the document's form-state feed holds and shows it. Checkedness and selectedness go to the page's form state, the state a
    // host feeds goes to the live cascade, and values go to the text sessions. Costs one empty check when nothing is pending.
    private InputOutcome DrainDomFormState(CancellationToken ct)
    {
        if (!_bridge.IsLive || _flushing || _disposed)
        {
            return InputOutcome.None;
        }

        _domForm.Clear();
        FormStateFeed.Subscription feed = Feed;
        ForgetRemovedFromTopLayer();
        if (feed.Drain(_bridge.Doc, _bridge.Snap, _domForm) == 0 && !_topLayerLeft)
        {
            return InputOutcome.None;
        }

        int scratch = 0, apply = 0;
        bool topLayerChanged = _topLayerLeft, rebuild = false, onlyRemovals = true;
        _topLayerLeft = false;
        for (int i = 0; i < _domForm.Count; i++)
        {
            FormStateChange c = _domForm[i];
            Node page = _page.Document.GetNode(c.Element.Index);
            switch (c.Kind)
            {
                case FormStateKind.Checked:
                    if (_mutable is null)
                    {
                        // A parsed page is edited through snapshots, so its twin's attributes can lag behind the page's (a fieldset disabled
                        // after parsing still looks enabled to the twin's click). The page's own state is the truth there.
                        break;
                    }

                    if (IsCheckable(page))
                    {
                        bool on = c.Value ?? FocusRules.HasAttribute(page, "checked");
                        if (IsChecked(page) != on)
                        {
                            _page.Form.SetChecked(page, on);
                            AddScratch(ref scratch, page);
                        }
                    }
                    else if (FocusRules.IsHtml(page, "option"))
                    {
                        bool now = IsOptionSelectedCore(page);
                        if (c.Value is { } chosen)
                        {
                            _page.Form.SetSelected(page, chosen);
                        }
                        else
                        {
                            _page.Form.ClearSelected(page);
                        }

                        if (now != IsOptionSelectedCore(page))
                        {
                            AddScratch(ref scratch, page);
                            Node owner = page.Parent;
                            if (!owner.IsNull && FocusRules.IsHtml(owner, "optgroup"))
                            {
                                owner = owner.Parent;
                            }

                            if (!owner.IsNull && FocusRules.IsHtml(owner, "select"))
                            {
                                AddScratch(ref scratch, owner);
                            }
                        }
                    }

                    break;
                case FormStateKind.Disabled:
                case FormStateKind.Valid:
                case FormStateKind.UserInteracted:
                case FormStateKind.PopoverOpen:
                case FormStateKind.Modal:
                case FormStateKind.Fullscreen:
                    AddApply(ref apply, new FormStateChange(InSnapshot(page), c.Kind, c.Value));

                    // The document reports every kind of an element that changed; only one with a value can set something new.
                    onlyRemovals &= c.Value is null;
                    if (c.Kind == FormStateKind.Fullscreen)
                    {
                        topLayerChanged |= NoteFullscreen(c.Element);
                    }
                    else if (c.Kind is FormStateKind.PopoverOpen or FormStateKind.Modal)
                    {
                        // An element is in the top layer while it is a showing popover or a modal; a report about one of the two says nothing of the other.
                        topLayerChanged |= NoteTopLayer(c.Element, InTopLayer(c.Element));
                        if (c.Kind == FormStateKind.Modal)
                        {
                            // What the document says now: a change taken before the element was removed is out of date.
                            topLayerChanged |= NoteModal(c.Element, _bridge.Snap.ToMutable(c.Element) is { IsNull: false } held
                                && _bridge.Doc.GetFormState(held, FormStateKind.Modal) == true);
                        }
                    }

                    break;
                case FormStateKind.Indeterminate:
                    if (_mutable is not null && c.Value is { } mixed && IsCheckable(page) && _page.Form.IsIndeterminate(page) != mixed)
                    {
                        _page.Form.SetIndeterminate(page, mixed);
                        AddScratch(ref scratch, page);
                    }

                    break;
                case FormStateKind.Value:
                    if (IsEditableText(page) ? TakeDocumentValue(page, c.Text, ref scratch) : TakeHeldValue(page, c.Text, ref scratch, ref rebuild))
                    {
                        // The cascade hears of it too, for :placeholder-shown, :valid and the rest that read the value.
                        AddApply(ref apply, FormStateChange.InputValue(InSnapshot(page), c.Text));
                    }

                    break;
            }
        }

        OrderEntered();
        if (scratch == 0 && apply == 0 && !rebuild && !topLayerChanged)
        {
            return InputOutcome.None;
        }

        if (topLayerChanged)
        {
            _page.Form.TopLayerCount = _topLayer.Count;
            HookTopLayer();
        }

        if (scratch > 0)
        {
            StyleFormState(scratch, new ReadOnlySpan<FormStateChange>(_domFormApply, 0, apply));
        }
        else if (apply > 0)
        {
            LiveDocumentStyles live = EnsureLive();
            live.ApplyFormState(new ReadOnlySpan<FormStateChange>(_domFormApply, 0, apply));
            _viewStale = true;
            if (onlyRemovals && !rebuild && !topLayerChanged && live.ChangedElementIndices.Length == 0)
            {
                // What the user typed, coming back from the document: the page shows it already.
                return InputOutcome.None;
            }
        }

        if (topLayerChanged)
        {
            NoteTopLayerMembers();
            EnsureLive();
        }

        rebuild |= DisableInPlaceRestyle;
        InputOutcome outcome = ApplyFormChangeStyled(scratch, ct, rebuild, topLayerChanged ? -1 : apply);
        if (topLayerChanged)
        {
            outcome |= SettleFullscreen();
        }

        for (int i = 0; i < scratch; i++)
        {
            if (IsEditableText(_formScratch[i]))
            {
                SpellSyncControl(_formScratch[i], create: Active() is not null);
            }
        }

        return outcome;
    }

    private void AddApply(ref int count, FormStateChange change)
    {
        if (count == _domFormApply.Length)
        {
            Array.Resize(ref _domFormApply, count * 2);
        }

        _domFormApply[count++] = change;
    }

    // The document's value of a text control (HTML §4.10.5.4 and §4.10.11): what a script or a reset did to it. A null value is the dirty value
    // flag cleared, so the control shows its default again. No event fires for it. Returns false when the document never held a value here.
    private bool TakeDocumentValue(Node control, string? value, ref int scratch)
    {
        TextEditSession? s = SessionFor(control, create: false);
        if (value is null && s?.DocumentValue is null)
        {
            return false;
        }

        s ??= SessionFor(control, create: true)!;
        if (string.Equals(value, s.DocumentValue, StringComparison.Ordinal))
        {
            // The page put it there, or has taken it already.
            return true;
        }

        s.DocumentValue = value;
        string shown = value ?? HtmlFrontEnd.InitialValue(control, HtmlFrontEnd.Classify(control));
        s.CascadeEmpty = shown.Length == 0;
        if (s.Editor.Text.SequenceEqual(shown))
        {
            return true;
        }

        // HTML's value setter moves the caret to the end only when the value changes, which is when this runs; the history of the old text
        // goes with it. A control the user has not edited since it got focus fires no change event later for a script's value.
        bool untouched = s.ValueAtFocus is not null && s.Editor.Text.SequenceEqual(s.ValueAtFocus);
        s.DropComposition();
        s.Editor.SetValue(shown);
        if (value is null)
        {
            s.Initial = s.Editor.Text.ToString();
        }

        if (untouched)
        {
            s.ValueAtFocus = s.Editor.Text.ToString();
        }

        s.RebuildDisplay();
        s.UpdateView(_lastTime);
        AddScratch(ref scratch, control);
        return true;
    }

    // Puts the text the user left in a control on the mutable document, where scripts read it and where a later value is compared with it
    // (HTML §4.10.5.5: the value changes, and the dirty value flag is set, before the input event).
    private void PublishValue(Node control)
    {
        if (_mutable is null || control.IsNull)
        {
            return;
        }

        if (!IsEditableText(control))
        {
            if (HeldValueOf(control) is { } held && _bridge.ToMutable(control) is { IsNull: false } target)
            {
                WriteHeld(target, control, held);
            }

            return;
        }

        if (!_page.Form.TryGetText(control, out TextEditSession? s))
        {
            return;
        }

        MutableNode m = _bridge.ToMutable(control);
        if (m.IsNull || !string.Equals(m.ValueIsDirty ? m.Value : null, s.DocumentValue, StringComparison.Ordinal))
        {
            // A value the page has not taken yet wins over the keystroke: the next flush shows it.
            return;
        }

        WriteValue(m, s);
    }

    // Writes what the user chose in the options and ranges of the scratch list to the mutable document, as PublishValue does for text.
    private void PublishChoices(int count)
    {
        if (_mutable is null)
        {
            return;
        }

        // Deselections first: selecting an option of a drop-down deselects the others on the document by itself.
        for (int pass = 0; pass < 2; pass++)
        {
            for (int i = 0; i < count; i++)
            {
                Node n = _formScratch[i];
                if (FocusRules.IsHtml(n, "option"))
                {
                    bool want = IsOptionSelectedCore(n);
                    if (want == (pass == 1) && _bridge.ToMutable(n) is { IsNull: false } m && m.Checked != want)
                    {
                        m.Checked = want;
                    }
                }
                else if (pass == 0 && IsRange(n))
                {
                    PublishValue(n);
                }
            }
        }
    }

    // The value of a control that has a value and no text editing session: a range, a date or time, a color. Null for anything else.
    private string? HeldValueOf(Node control)
    {
        if (!FocusRules.IsHtml(control, "input"))
        {
            return null;
        }

        if (IsRange(control))
        {
            return GetRangeValue(control).ToString(System.Globalization.CultureInfo.InvariantCulture);
        }

        if (TemporalInputs.TypeOf(control) != TemporalType.None)
        {
            return TemporalValueOf(control);
        }

        return IsColorInput(control) ? ColorValueOf(control) : null;
    }

    private void WriteHeld(MutableNode m, Node control, string value)
    {
        // A value the document holds already, perhaps written another way ("5.0" for 5), stays as it is.
        string current = m.Value;
        bool same = string.Equals(current, value, StringComparison.Ordinal)
            || (IsRange(control) && FormValues.TryParseNumber(current, out double a) && FormValues.TryParseNumber(value, out double b) && a.Equals(b));
        if (!same)
        {
            try
            {
                m.Value = value;
            }
            catch (DomException e) when (e.Kind == DomExceptionKind.LimitExceeded)
            {
                return;
            }
        }

        _page.Form.SetHeld(control, m.ValueIsDirty ? m.Value : null);
    }

    // The document's value of a range, date, time or color input. As TakeDocumentValue, for controls that keep no editing session.
    private bool TakeHeldValue(Node control, string? value, ref int scratch, ref bool rebuild)
    {
        if (!FocusRules.IsHtml(control, "input"))
        {
            return false;
        }

        bool range = IsRange(control), color = IsColorInput(control);
        TemporalType temporal = TemporalInputs.TypeOf(control);
        if (!range && !color && temporal == TemporalType.None)
        {
            return false;
        }

        string? held = _page.Form.GetHeld(control);
        if (value is null && held is null)
        {
            return false;
        }

        if (string.Equals(value, held, StringComparison.Ordinal))
        {
            return true;
        }

        _page.Form.SetHeld(control, value);
        if (range)
        {
            double before = GetRangeValue(control);
            if (value is not null && FormValues.TryParseNumber(value, out double number))
            {
                _page.Form.SetRangeValue(control, RangeOf(control).Snap(number));
            }
            else
            {
                _page.Form.ClearRangeValue(control);
            }

            if (!before.Equals(GetRangeValue(control)))
            {
                AddScratch(ref scratch, control);
            }
        }
        else if (color)
        {
            string before = ColorValueOf(control);
            if (value is null)
            {
                _page.Form.ClearColor(control);
            }
            else
            {
                _page.Form.SetColor(control, ColorValues.Sanitize(value));
            }

            rebuild |= !string.Equals(before, ColorValueOf(control), StringComparison.Ordinal);
        }
        else
        {
            string shown = value is null ? TemporalInputs.AttributeValue(control, temporal) : TemporalValues.Sanitize(temporal, value);
            TemporalEditor? editor = TemporalFor(control, create: false);
            if (editor is { IsBad: true } || !string.Equals(TemporalValueOf(control), shown, StringComparison.Ordinal))
            {
                ReplaceTemporal(control, temporal, shown);
                rebuild = true;
            }
        }

        return true;
    }

    private static void WriteValue(MutableNode m, TextEditSession s)
    {
        try
        {
            string text = s.Editor.Text.ToString();

            // The document holds the value: nothing while a number field's text is not a number.
            m.Value = s.Numeric && !FormValues.TryParseNumber(text, out _) ? string.Empty : text;
        }
        catch (DomException e) when (e.Kind == DomExceptionKind.LimitExceeded)
        {
            // The document takes no more text than its limits allow; the control still shows what was typed.
            return;
        }

        s.DocumentValue = m.ValueIsDirty ? m.Value : null;
    }
}
