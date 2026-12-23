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

    // Whether a modal dialog blocks the node: there is one, and the node is not a flat-tree inclusive descendant of the topmost, so light
    // children slotted into a dialog in a shadow tree are inside it (HTML "blocked by a modal dialog").
    private bool BlockedByModal(Node node)
    {
        WorkingSnapshot snap = _bridge.Snap;
        if (_modals.Count == 0 || (node = TwinNode(node, snap)).IsNull)
        {
            return false;
        }

        MutableNode top = _modals[^1];
        for (Node n = node; !n.IsNull; n = n.FlatParent)
        {
            if (snap.ToMutable(n) == top)
            {
                return false;
            }
        }

        return true;
    }

    private void HookTopLayer()
    {
        _page.Form.TopLayerOrderOf = TopLayerOrderOf;
        _page.Form.BlockedByModal = BlockedByModal;
        _page.Form.ModalCount = _modals.Count;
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
        return !m.IsNull && (_bridge.Doc.GetFormState(m, FormStateKind.PopoverOpen) == true || _bridge.Doc.GetFormState(m, FormStateKind.Modal) == true);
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
    private FormStateFeed? _feed;

    private FormStateFeed Feed
    {
        get
        {
            if (_feed is null)
            {
                _feed = FormStateFeed.For(_bridge.Doc);
                _feed.Join(this, _bridge.Doc, _bridge.Snap);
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
        if (Feed.Drain(this, _bridge.Doc, _bridge.Snap, _domForm) == 0)
        {
            return InputOutcome.None;
        }

        int scratch = 0, apply = 0;
        bool topLayerChanged = false, onlyValues = true;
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
                        bool on = c.Value ?? FocusRules.HasAttribute(page, "selected");
                        bool now = _page.Form.TryGetSelected(page, out bool s) ? s : FocusRules.HasAttribute(page, "selected");
                        if (c.Value is null)
                        {
                            _page.Form.ClearSelected(page);
                        }
                        else
                        {
                            _page.Form.SetSelected(page, on);
                        }

                        if (now != on)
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
                    AddApply(ref apply, new FormStateChange(InSnapshot(page), c.Kind, c.Value));
                    onlyValues = false;
                    if (c.Kind is FormStateKind.PopoverOpen or FormStateKind.Modal)
                    {
                        // An element is in the top layer while it is a showing popover or a modal; a report about one of the two says nothing of the other.
                        topLayerChanged |= NoteTopLayer(c.Element, InTopLayer(c.Element));
                        if (c.Kind == FormStateKind.Modal)
                        {
                            topLayerChanged |= NoteModal(c.Element, c.Value == true);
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
                    if (IsEditableText(page) && TakeDocumentValue(page, c.Text, ref scratch))
                    {
                        // The cascade hears of it too, for :placeholder-shown, :valid and the rest that read the value.
                        AddApply(ref apply, FormStateChange.InputValue(InSnapshot(page), c.Text));
                    }

                    break;
            }
        }

        if (scratch == 0 && apply == 0)
        {
            return InputOutcome.None;
        }

        if (topLayerChanged)
        {
            // The top layer adds and removes boxes (a ::backdrop) and moves elements out of their ancestors' clips, so the page is built again.
            _page.Form.TopLayerCount = _topLayer.Count;
            HookTopLayer();
        }

        if (apply > 0)
        {
            LiveDocumentStyles live = EnsureLive();
            live.ApplyFormState(new ReadOnlySpan<FormStateChange>(_domFormApply, 0, apply));
            _viewStale = true;
            if (onlyValues && scratch == 0 && !topLayerChanged && live.ChangedElementIndices.Length == 0)
            {
                // What the user typed, coming back from the document: the page shows it already.
                return InputOutcome.None;
            }
        }

        if (scratch > 0)
        {
            StyleFormState(scratch);
        }

        InputOutcome outcome = ApplyFormChangeStyled(scratch, ct, topLayerChanged);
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
        if (_mutable is null || !IsEditableText(control) || !_page.Form.TryGetText(control, out TextEditSession? s))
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

    private static void WriteValue(MutableNode m, TextEditSession s)
    {
        try
        {
            m.Value = s.Editor.Text.ToString();
        }
        catch (DomException e) when (e.Kind == DomExceptionKind.LimitExceeded)
        {
            // The document takes no more text than its limits allow; the control still shows what was typed.
            return;
        }

        s.DocumentValue = m.ValueIsDirty ? m.Value : null;
    }
}
