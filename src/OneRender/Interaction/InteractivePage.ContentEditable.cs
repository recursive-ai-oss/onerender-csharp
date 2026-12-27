using OneRender.Forms;
using OneRender.Layout;
using OneRender.Painting;
using OneRender.Style;
using OneRender.Tree;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Css;
using RecursiveAI.OneHtml.Mutation;

namespace OneRender.Interaction;

// Editing hosts (HTML §6.8): an element with contenteditable, or a document in design mode. The text is the document's own, so a key, a click
// or an IME composition edits the mutable document the page follows, and the page commits it like any other edit. Typing runs the Input Events
// Level 2 sequence: a cancelable beforeinput at the host, the edit unless it was canceled, then input. The selection is the page's document
// selection (Selection API); the caret is drawn from it.
public sealed partial class InteractivePage
{
    private const double HostBlinkHalfPeriod = 500;

    private bool _designMode;
    private readonly HostEditView _hostView = new();
    private double _hostActivity;
    private bool _hostVisible;
    private bool _selectionSinceFocus;
    private bool _hostDrag;
    private bool _pressMayBeCancelled;
    private MutableNode _hostDragAnchor;
    private int _hostDragAnchorOffset;
    private int _hostDragUnit;
    private int _hostDragUnitStart, _hostDragUnitEnd;
    private double _goalX = double.NaN;
    private InputOutcome _hostMoveScrolled;

    private bool _hostComposing;
    private MutableNode _compHost, _compNode;
    private int _compStart, _compLen;

    private enum EditState : byte
    {
        No,
        Rich,
        Plain,
    }

    /// <summary>
    /// <c>document.designMode</c> (HTML §6.8.1): when true, the whole document is an editing host except where <c>contenteditable="false"</c>
    /// says otherwise. Default false. Setting it moves no focus and restyles nothing.
    /// </summary>
    public bool DesignMode
    {
        get => _designMode;
        set
        {
            if (_designMode == value)
            {
                return;
            }

            FlushPending();
            _designMode = value;
            if (value)
            {
                EnsureMutableLayer();
            }

            RefreshHostView(_lastTime, restart: true);
        }
    }

    /// <summary>
    /// The editing host a node is editable in (HTML §6.8: the nearest ancestor whose <c>contenteditable</c> state is true or plaintext-only
    /// and whose parent is not editable; the document element in design mode).
    /// </summary>
    /// <param name="node">Any node of the page.</param>
    /// <returns>The host element; the null node when the node is not editable. Text controls are edited by their own session and are not hosts.</returns>
    public Node GetEditingHost(Node node)
    {
        FlushPending();
        return HostOf(node);
    }

    /// <summary><c>HTMLElement.isContentEditable</c>: whether the element is editable, as an editing host or inside one.</summary>
    /// <param name="element">The element.</param>
    /// <returns>True when it is editable.</returns>
    public bool IsContentEditable(Node element)
    {
        FlushPending();
        return !HostOf(element).IsNull;
    }

    // ------------------------------------------------------------------ what is editable

    private static EditState StateOf(Node e)
    {
        string? v = e.GetAttribute("contenteditable");
        if (v is null)
        {
            return EditState.No;
        }

        if (v.Length == 0 || v.Equals("true", StringComparison.OrdinalIgnoreCase))
        {
            return EditState.Rich;
        }

        return v.Equals("plaintext-only", StringComparison.OrdinalIgnoreCase) ? EditState.Plain : EditState.No;
    }

    private static bool IsFalse(Node e) => string.Equals(e.GetAttribute("contenteditable"), "false", StringComparison.OrdinalIgnoreCase);

    private Node HostOf(Node node)
    {
        if (node.IsNull)
        {
            return default;
        }

        Node host = default;
        bool open = true;
        int guard = 0;
        for (Node e = node.IsElement ? node : node.Parent; !e.IsNull && guard++ < 1_000_000; e = e.Parent)
        {
            if (!e.IsElement)
            {
                continue;
            }

            if (FocusRules.IsHtml(e, "input") || FocusRules.IsHtml(e, "textarea"))
            {
                return default;
            }

            if (IsFalse(e))
            {
                open = false;
                break;
            }

            if (StateOf(e) != EditState.No)
            {
                host = e;
            }
        }

        // HTML §6.8.1: design mode makes the document's children editable, not the content of shadow trees.
        if (_designMode && open && !InShadowTree(node))
        {
            return _page.Document.DocumentElement;
        }

        return host;
    }

    private static bool InShadowTree(Node n)
    {
        while (!n.Parent.IsNull)
        {
            n = n.Parent;
        }

        return n.IsShadowRoot;
    }

    private static bool HostIsPlain(Node host) => StateOf(host) == EditState.Plain;

    private bool HostAcceptsKeys(Node host)
    {
        if (_designMode && host.Equals(_page.Document.DocumentElement))
        {
            return _focused.IsNull || !FocusRules.IsTextEntry(_focused);
        }

        if (!_focused.IsNull && IsInclusiveAncestor(host, _focused))
        {
            return true;
        }

        // A command acts on the selection whether or not its host has focus (execCommand draft, "active range"),
        // unless the focus is in a text control, which the command is then about.
        return _scriptCommand > 0 && (_focused.IsNull || !FocusRules.IsTextEntry(_focused));
    }

    // Above zero while execCommand or one of its queries is running.
    private int _scriptCommand;

    // Chrome 156 draws the caret of a selection that was put into an editing host without focusing it (the Selection API moves no focus),
    // until the focus next changes.
    private bool ShowsCaret(Node host) => HostAcceptsKeys(host) || (_selectionSinceFocus && (_focused.IsNull || !FocusRules.IsTextEntry(_focused)));

    private Node SnapNode(MutableNode m) => !m.IsNull && _snap is not null && _snap.Contains(m) ? _snap.ToNode(m) : default;

    private static bool IsBlockTag(string name) => name is "div" or "p" or "li" or "ul" or "ol" or "blockquote" or "pre" or "section" or "article"
        or "header" or "footer" or "main" or "nav" or "aside" or "h1" or "h2" or "h3" or "h4" or "h5" or "h6" or "table" or "tr" or "td" or "th"
        or "dl" or "dt" or "dd" or "form" or "fieldset" or "figure" or "address" or "details" or "summary" or "hr";

    private StyledNode StyledOfMutable(MutableNode m)
    {
        // A node made since the last flush is not in the snapshot yet: its parent's style is the nearest one known.
        for (MutableNode x = m; !x.IsNull; x = x.Parent)
        {
            Node n = SnapNode(x);
            if (!n.IsNull)
            {
                StyledNode s = _page.Styled.FindBySource(n.Index);
                if (!s.IsNull)
                {
                    return s;
                }
            }
        }

        return default;
    }

    private bool IsBlockMutable(MutableNode m)
    {
        Node n = SnapNode(m);
        if (!n.IsNull)
        {
            StyledNode s = _page.Styled.FindBySource(n.Index);
            if (!s.IsNull)
            {
                return !s.Values.Display.IsInlineLevel && !s.Values.Display.IsNone && !s.Values.Display.IsContents;
            }
        }

        return IsBlockTag(m.LocalName);
    }

    private readonly struct HostCtx(HostDom dom, Node hostNode, DomPoint start, DomPoint end, DomPoint focus, bool backward)
    {
        public HostDom Dom { get; } = dom;

        public Node HostNode { get; } = hostNode;

        public MutableNode Host => Dom.Host;

        public DomPoint Start { get; } = start;

        public DomPoint End { get; } = end;

        public DomPoint Focus { get; } = focus;

        public bool Backward { get; } = backward;

        public bool Collapsed => Start.Node.Equals(End.Node) && Start.Offset == End.Offset;
    }

    // The selection, when it lies inside one editing host the keyboard is aimed at.
    private bool TryHostContext(out HostCtx ctx)
    {
        ctx = default;
        if (_mutable is null)
        {
            return false;
        }

        FlushPending();
        if (_selAnchor.IsNull)
        {
            return false;
        }

        Node host = HostOf(_selFocus);
        if (host.IsNull || !HostOf(_selAnchor).Equals(host) || !HostAcceptsKeys(host))
        {
            return false;
        }

        // A selection that reaches into a select's options edits nothing: they are not editable content.
        if (_scriptCommand > 0 && (InSelect(_selAnchor) || InSelect(_selFocus)))
        {
            return false;
        }

        MutableNode hm = _snap!.ToMutable(host);
        var dom = NewHostDom(host, hm);
        var anchor = new DomPoint(_snap.ToMutable(_selAnchor), _selAnchorOffset);
        var focus = new DomPoint(_snap.ToMutable(_selFocus), _selFocusOffset);
        bool backward = ComparePoints(_selFocus, _selFocusOffset, _selAnchor, _selAnchorOffset) < 0;
        ctx = backward ? new HostCtx(dom, host, focus, anchor, focus, true) : new HostCtx(dom, host, anchor, focus, focus, false);
        return true;
    }

    // ------------------------------------------------------------------ the editing operations

    private bool FireHostInput(string type, bool cancelable, string inputType, string? data, bool composing, Node target, double time, IReadOnlyList<StaticRange>? ranges = null, string? transferText = null)
    {
        InputEvent e = _ie.IsDispatching ? new InputEvent("input") : _ie;
        e.Reset(type, true, cancelable, time);
        e.TargetRanges = ranges;
        e.Detail = 0;
        e.InputType = inputType;
        e.Data = data;
        e.IsComposing = composing;
        DataTransfer? transfer = null;
        if (transferText is not null)
        {
            var store = new DragDataStore { Mode = DragDataMode.ReadOnly, AllowedEffects = "none" };
            store.Put("text/plain", transferText);
            transfer = new DataTransfer(store, "none");
        }

        e.DataTransfer = transfer;
        try
        {
            return _events.Dispatch(e, TargetOf(target));
        }
        finally
        {
            e.DataTransfer = null;
            transfer?.Detach();
        }
    }

    private void FireHostComposition(string type, string data, Node target, double time)
    {
        CompositionEvent e = _cev.IsDispatching ? new CompositionEvent("compositionstart") : _cev;
        e.Reset(type, true, true, time);
        e.Detail = 0;
        e.Data = data;
        _events.Dispatch(e, TargetOf(target));
    }

    // Clipboard events go to the element that holds the selection's focus, which is inside the host when the caret is (Clipboard API and
    // events: the event target is the focus node's element).
    private Node ClipboardTarget(in HostCtx c)
    {
        Node n = _selFocus;
        while (!n.IsNull && !n.IsElement)
        {
            n = n.Parent;
        }

        return n.IsNull ? c.HostNode : n;
    }

    private bool FireHostClipboard(string type, Node target, double time) => FireClipboard(type, target, time);

    private InputOutcome HostEdit(string inputType, string? data, double time, Func<HostDom, DomPoint, DomPoint, DomPoint> edit, CancellationToken ct, string? transferText = null, bool atSelection = false)
    {
        _upstreamOffset = -1;
        _hostEditDepth++;
        try
        {
            return HostEditCore(inputType, data, time, edit, ct, transferText, atSelection);
        }
        finally
        {
            _hostEditDepth--;
        }
    }

    private InputOutcome HostEditCore(string inputType, string? data, double time, Func<HostDom, DomPoint, DomPoint, DomPoint> edit, CancellationToken ct, string? transferText = null, bool atSelection = false)
    {
        if (!TryHostContext(out HostCtx c))
        {
            return InputOutcome.None;
        }

        _lastTime = Math.Max(_lastTime, time);
        _goalX = double.NaN;
        MutableNode host = c.Host;
        // Input Events §5.1: beforeinput first; a listener that cancels it stops the edit, which is how an editor that keeps its own model works.
        if (!FireHostInput("beforeinput", true, inputType, data, false, atSelection ? ClipboardTarget(c) : c.HostNode, time, TargetRangesFor(inputType, in c), transferText))
        {
            return InputOutcome.DefaultPrevented | FlushStates(ct);
        }

        // A listener may have moved the selection or changed the page; the edit goes where the selection is now.
        if (!TryHostContext(out c) || !c.Host.Equals(host))
        {
            return Flush(ct);
        }

        DropStaleOverrides();
        HostHistoryEntry? history = BeginHostHistory(host, inputType);
        _editedSinceLayout = true;
        DomPoint caret = edit(c.Dom, c.Start, c.End);
        if (inputType == "insertText" && data is { Length: > 0 } && _editing.Any && !c.Dom.Plain)
        {
            caret = ApplyTypingOverrides(host, caret, data.Length, ct);
        }
        if (!caret.Node.IsNull && caret.Node.Parent is { IsNull: false })
        {
            c.Dom.NormalizeSpacesAround(caret);
        }

        InputOutcome outcome = InputOutcome.EditChanged;
        if (!caret.Node.IsNull && caret.Node.Parent is { IsNull: false })
        {
            CollapseSelection(caret.Node, caret.Offset);
        }

        _hostActivity = time;
        outcome |= Flush(ct);
        EndHostHistory(history);
        if (TryNodeOf(host, out Node hostNode) && !hostNode.IsNull)
        {
            FireHostInput("input", false, inputType, data, false, hostNode, time);
        }

        RefreshHostView(time, restart: true);
        return outcome | InputOutcome.Relaid | RevealHostCaret() | FlushStates(ct);
    }

    // Input Events 2 §4: the ranges a beforeinput carries are the content the edit will replace or remove. An insertion replaces the selection
    // (a collapsed range at the caret when there is none); a deletion with a caret removes what one step (a character, or a word) covers.
    private static StaticRange[]? TargetRangesFor(string inputType, in HostCtx c)
    {
        // Browsers report no ranges for a plaintext-only host: its text is edited as a value, not as DOM content.
        if (c.Dom.Plain)
        {
            return null;
        }

        DomPoint from = c.Start, to = c.End;
        if (c.Collapsed && inputType.StartsWith("delete", StringComparison.Ordinal) && inputType != "deleteByCut")
        {
            bool forward = inputType.EndsWith("Forward", StringComparison.Ordinal);
            bool word = inputType.StartsWith("deleteWord", StringComparison.Ordinal);
            DomPoint step = word ? c.Dom.StepWord(c.Focus, forward) : c.Dom.Step(c.Focus, forward);
            if (forward)
            {
                to = step;
            }
            else
            {
                from = step;
            }
        }

        if (from.Node.IsNull || to.Node.IsNull)
        {
            return null;
        }

        if (c.Collapsed && inputType.StartsWith("delete", StringComparison.Ordinal))
        {
            c.Dom.ShapeDeleteRange(ref from, ref to);
        }

        return new StaticRange[] { new(new BoundaryPoint(from.Node, from.Offset), new BoundaryPoint(to.Node, to.Offset)) };
    }

    private static DomPoint ReplaceSelection(HostDom d, DomPoint s, DomPoint e) => s.Node.Equals(e.Node) && s.Offset == e.Offset ? s : d.DeleteRange(s, e);

    // Where the last typed text ended: typing goes on from there, also at the end of a link.
    private DomPoint _typedEnd;

    private InputOutcome HostInsertText(string text, string inputType, double time, CancellationToken ct) =>
        HostEdit(inputType, text, time, (d, s, e) =>
        {
            DomPoint after;
            if (d.Plain)
            {
                return d.InsertText(ReplaceSelection(d, s, e), text);
            }

            if (s.Node.Equals(e.Node) && s.Offset == e.Offset)
            {
                after = d.InsertText(s.Node.Equals(_typedEnd.Node) && s.Offset == _typedEnd.Offset ? s : d.OutOfLink(s), text);
            }
            else if (!d.TryTypeOverInLink(s, e, text, out after))
            {
                after = d.InsertText(ReplaceSelection(d, s, e), text);
            }

            _typedEnd = after;
            return after;
        }, ct);

    // A plaintext-only host has no paragraphs: Enter is a line break there, as browsers report it.
    private InputOutcome HostInsertParagraph(double time, CancellationToken ct) =>
        HostEdit(TryHostContext(out HostCtx hc) && hc.Dom.Plain ? "insertLineBreak" : "insertParagraph", null, time, (d, s, e) => d.InsertParagraph(ReplaceSelection(d, s, e)), ct);

    private InputOutcome HostInsertLineBreak(double time, CancellationToken ct) =>
        HostEdit("insertLineBreak", null, time, (d, s, e) => d.InsertLineBreak(ReplaceSelection(d, s, e)), ct);

    private InputOutcome HostDelete(bool forward, bool word, double time, CancellationToken ct)
    {
        if (!TryHostContext(out HostCtx c))
        {
            return InputOutcome.None;
        }

        string type = (forward ? "deleteContent" : "deleteContent") + (forward ? "Forward" : "Backward");
        if (word)
        {
            type = forward ? "deleteWordForward" : "deleteWordBackward";
        }

        if (c.Collapsed)
        {
            DomPoint to = word ? c.Dom.StepWord(c.Focus, forward) : c.Dom.Step(c.Focus, forward);
            if (to.Node.Equals(c.Focus.Node) && to.Offset == c.Focus.Offset)
            {
                // Nothing lies that way (the edge of the host): browsers still ask with a beforeinput over an empty range, and no input follows.
                _lastTime = Math.Max(_lastTime, time);
                var none = new StaticRange[] { new(new BoundaryPoint(c.Focus.Node, c.Focus.Offset), new BoundaryPoint(c.Focus.Node, c.Focus.Offset)) };
                return FireHostInput("beforeinput", true, type, null, false, c.HostNode, time, c.Dom.Plain ? null : none) ? FlushStates(ct) : InputOutcome.DefaultPrevented | FlushStates(ct);
            }
        }

        return HostEdit(type, null, time, (d, s, e) =>
        {
            if (!s.Node.Equals(e.Node) || s.Offset != e.Offset)
            {
                return d.DeleteRange(s, e);
            }

            DomPoint to = word ? d.StepWord(s, forward) : d.Step(s, forward);
            return d.DropCollapsedLead(forward ? d.DeleteRange(s, to) : d.DeleteRange(to, s));
        }, ct);
    }

    // ------------------------------------------------------------------ keys

    private bool TryHostKey(in KeyInput input, CancellationToken ct, out InputOutcome outcome)
    {
        outcome = InputOutcome.None;
        if (!input.Down || _mutable is null || Active() is not null || !TryHostContext(out HostCtx c))
        {
            return false;
        }

        string key = input.Key ?? string.Empty;
        bool ctrl = (input.Modifiers & (KeyModifiers.Control | KeyModifiers.Meta)) != 0;
        bool alt = (input.Modifiers & KeyModifiers.Alt) != 0;
        bool shift = (input.Modifiers & KeyModifiers.Shift) != 0;
        double t = input.Time;
        if (_hostComposing)
        {
            return false;
        }

        // Paste as plain text is Ctrl+Shift+V, with Alt as well where a page follows another platform's chord; all that is pasted here is text.
        if (ctrl && alt && shift && input.ShortcutKey.Equals("v", StringComparison.OrdinalIgnoreCase))
        {
            outcome = HostPaste(t, ct, asPlainText: true);
            return true;
        }

        if (ctrl && !alt)
        {
            string shortcut = input.ShortcutKey;
            switch (shortcut.ToLowerInvariant())
            {
                case "a":
                    outcome = BeforeSelectionStart is null || MaySelectionStart(SnapNode(c.Host), 0) ? SelectAllInHost(c) : InputOutcome.None;
                    return true;
                case "c":
                    outcome = HostCopy(false, t, ct);
                    return true;
                case "x":
                    outcome = HostCopy(true, t, ct);
                    return true;
                case "v":
                    outcome = HostPaste(t, ct);
                    return true;
                case "b" or "i" or "u" when !shift:
                    TryFormatKey(shortcut, out TextFormat format);
                    outcome = HostCommand(format.ToString().ToLowerInvariant(), string.Empty, t, out _, ct);
                    return true;
                case "z":
                    outcome = HostHistoryStep(shift, t, ct);
                    return true;
                case "y" when !shift:
                    outcome = HostHistoryStep(true, t, ct);
                    return true;
                case "backspace":
                    outcome = HostDelete(false, true, t, ct);
                    return true;
                case "delete":
                    outcome = HostDelete(true, true, t, ct);
                    return true;
                case "arrowleft" or "arrowright" or "home" or "end":
                    break;
                default:
                    return false;
            }
        }

        if (alt && !ctrl && key is not ("ArrowLeft" or "ArrowRight" or "ArrowUp" or "ArrowDown"))
        {
            return false;
        }

        switch (key)
        {
            case "Enter":
                outcome = shift ? HostInsertLineBreak(t, ct) : HostInsertParagraph(t, ct);
                return true;
            case "Backspace":
                outcome = HostDelete(false, false, t, ct);
                return true;
            case "Delete":
                outcome = HostDelete(true, false, t, ct);
                return true;
            case "ArrowLeft":
            case "ArrowRight":
            case "ArrowUp":
            case "ArrowDown":
            case "Home":
            case "End":
            case "PageUp":
            case "PageDown":
                outcome = MoveHostCaret(c, key, ctrl || alt, shift, t, ct);
                return true;
        }

        if (!ctrl && !alt && IsTypedCharacter(key))
        {
            outcome = HostInsertText(key, "insertText", t, ct);
            return true;
        }

        return false;
    }

    // A key value that is the character it types: one grapheme cluster and not a control character. The named keys (Tab, Escape, F5) are longer.
    private static bool IsTypedCharacter(string key) =>
        key.Length > 0 && key[0] >= ' ' && key[0] != '\u007f' && System.Globalization.StringInfo.GetNextTextElementLength(key) == key.Length;

    // Selects what an element holds, with both ends in its first and last text where it has any, as browsers report a select-all or a block selection.
    private void SelectContents(MutableNode n)
    {
        DomPoint a = HostDom.Canonical(new DomPoint(n, 0)), b = HostDom.Canonical(new DomPoint(n, HostDom.ChildCount(n)));
        SetBaseAndExtent(a.Node, a.Offset, b.Node, b.Offset);
    }

    private InputOutcome SelectAllInHost(HostCtx c)
    {
        SelectContents(c.Host);
        RefreshHostView(_lastTime, restart: true);
        return InputOutcome.EditChanged;
    }

    private InputOutcome HostCopy(bool cut, double time, CancellationToken ct)
    {
        if (!TryHostContext(out HostCtx c))
        {
            return InputOutcome.None;
        }

        if (!FireHostClipboard(cut ? "cut" : "copy", ClipboardTarget(c), time))
        {
            return InputOutcome.DefaultPrevented;
        }

        if (c.Collapsed)
        {
            return InputOutcome.None;
        }

        string text = GetDocumentSelectionText();
        Clipboard?.SetText(text);
        return cut ? HostEdit("deleteByCut", null, time, (d, s, e) => d.DeleteRange(s, e), ct) : InputOutcome.None;
    }

    // Ctrl or Cmd with C over text that no field or editing host holds copies the page's selection (Clipboard API, the copy action).
    private bool TryCopyPageSelection(in KeyInput input, out InputOutcome outcome)
    {
        outcome = InputOutcome.None;
        if ((input.Modifiers & (KeyModifiers.Control | KeyModifiers.Meta)) == 0 || (input.Modifiers & (KeyModifiers.Alt | KeyModifiers.Shift)) != 0
            || !input.ShortcutKey.Equals("c", StringComparison.OrdinalIgnoreCase) || Active() is not null || _selFocus.IsNull)
        {
            return false;
        }

        Node target = _selFocus;
        while (!target.IsNull && !target.IsElement)
        {
            target = target.Parent;
        }

        if (target.IsNull)
        {
            return false;
        }

        if (!FireHostClipboard("copy", target, input.Time))
        {
            outcome = InputOutcome.DefaultPrevented;
        }
        else if (GetDocumentSelectionText() is { Length: > 0 } text)
        {
            Clipboard?.SetText(text);
        }

        return true;
    }

    private InputOutcome HostPaste(double time, CancellationToken ct, bool asPlainText = false)
    {
        if (!TryHostContext(out HostCtx c))
        {
            return InputOutcome.None;
        }

        // What a listener writes to the clipboard while the paste is under way is not pasted, and neither is what it replaced.
        string? text = Clipboard?.GetText();
        if (!FireHostClipboard("paste", ClipboardTarget(c), time))
        {
            return InputOutcome.DefaultPrevented;
        }

        if (string.IsNullOrEmpty(text))
        {
            return InputOutcome.None;
        }

        string pasted = text;
        text = text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        // The pasted data travels as dataTransfer and the event's data is null (Input Events 2, insertFromPaste in an editing host).
        bool plain = c.Dom.Plain;
        return HostEdit("insertFromPaste", plain ? text : null, time, (d, s, e) =>
        {
            if (Clipboard?.GetText() != pasted)
            {
                return e;
            }

            DomPoint at = ReplaceSelection(d, s, e);
            if (d.Plain || (asPlainText && d.PreservesBreaks(at.Node)))
            {
                // Where line feeds show as line breaks the pasted text stays one string, as pages that read it back expect.
                return d.InsertText(at, text, raw: true);
            }

            int from = 0;
            while (true)
            {
                int nl = text.IndexOf('\n', from);
                string line = nl < 0 ? text[from..] : text[from..nl];
                at = d.InsertText(at, line);
                if (nl < 0)
                {
                    return at;
                }

                at = d.InsertParagraph(at);
                from = nl + 1;
            }
        }, ct, plain ? null : pasted, atSelection: true);
    }

    // ------------------------------------------------------------------ moving the caret

    private InputOutcome MoveHostCaret(HostCtx c, string key, bool big, bool shift, double time, CancellationToken ct)
    {
        _lastTime = Math.Max(_lastTime, time);
        _upstreamSetNow = false;
        bool rtl = false;
        StyledNode hs = _page.Styled.FindBySource(c.HostNode.Index);
        if (!hs.IsNull)
        {
            rtl = hs.Values.Direction == DirectionKind.Rtl;
        }

        DomPoint target = c.Focus;
        _hostMoveScrolled = InputOutcome.None;
        bool keepGoal = false;
        switch (key)
        {
            case "ArrowLeft":
            case "ArrowRight":
            {
                bool forward = (key == "ArrowRight") ^ rtl;
                if (!c.Collapsed && !shift && !big)
                {
                    target = forward ? c.End : c.Start;
                }
                else
                {
                    target = big ? c.Dom.StepWord(c.Focus, forward) : c.Dom.Step(c.Focus, forward);
                }

                break;
            }

            case "ArrowUp":
            case "ArrowDown":
                target = MoveByLine(c, key == "ArrowDown");
                keepGoal = true;
                break;
            case "PageUp":
            case "PageDown":
                target = MoveByPage(c, key == "PageDown");
                keepGoal = true;
                break;
            case "Home":
            case "End":
                target = big ? (key == "End" ? c.Dom.End() : c.Dom.Start()) : MoveToLineEdge(c, key == "End");
                break;
        }

        if (!keepGoal)
        {
            _goalX = double.NaN;
        }

        if (!_upstreamSetNow)
        {
            _upstreamOffset = -1;
        }

        target = HostDom.Canonical(target);
        _hostActivity = time;

        // Extending from a caret starts a selection; extending one that is there does not, nor does a key that cannot move.
        if (shift && c.Collapsed && BeforeSelectionStart is not null && !target.Equals(HostDom.Canonical(c.Focus))
            && !MaySelectionStart(SnapNode(c.Focus.Node), c.Focus.Offset))
        {
            return _hostMoveScrolled | FlushStates(ct);
        }

        if (shift)
        {
            ExtendSelection(target.Node, target.Offset);
        }
        else
        {
            CollapseSelection(target.Node, target.Offset);
        }

        RefreshHostView(time, restart: true);
        return InputOutcome.EditChanged | _hostMoveScrolled | RevealHostCaret() | FlushStates(ct);
    }

    // After End on a wrapped line the caret stands at the end of that line, though its offset is also the start of the next one (upstream affinity).
    // It holds until the caret moves by anything else.
    private MutableNode _upstreamNode;
    private int _upstreamOffset = -1;
    private bool _upstreamSetNow;

    private bool IsUpstream(DomPoint p) => _upstreamOffset >= 0 && p.Offset == _upstreamOffset && p.Offset > 0 && p.Node.Equals(_upstreamNode) && HostDom.IsText(p.Node);

    private bool TryCaretViewportRect(DomPoint p, out Rect rect)
    {
        rect = default;
        Node n = SnapNode(p.Node);
        if (n.IsNull)
        {
            return false;
        }

        if (IsUpstream(p))
        {
            // The line it ends is the one the character before it is on.
            p = new DomPoint(p.Node, p.Offset - 1);
        }

        if (HostDom.IsText(p.Node))
        {
            Span<Rect> buf = stackalloc Rect[2];
            if (_queries.GetRangeClientRects(n, p.Offset, n, p.Offset, buf) > 0)
            {
                rect = buf[0];
                return true;
            }

            return false;
        }

        if (TryCaretReference(p, out Node refElement, out bool after))
        {
            Rect b = _queries.GetBoundingClientRect(refElement);
            StyledNode rs = _page.Styled.FindBySource(refElement.Index);
            double h = !rs.IsNull && rs.Values.Display.IsInlineLevel ? b.Height : LineHeightOf(n);
            rect = new Rect(after ? b.Right : b.X, b.Y, 0, h);
            return h > 0;
        }

        MutableNode child = HostDom.ChildAt(p.Node, p.Offset);
        Node cn = child.IsNull ? default : SnapNode(child);
        rect = _queries.GetBoundingClientRect(cn.IsNull || !cn.IsElement ? n : cn);
        return rect.Height > 0;
    }

    private double LineHeightOf(Node element)
    {
        StyledNode s = element.IsNull ? default : _page.Styled.FindBySource(element.Index);
        return s.IsNull ? 0 : FormMetrics.LineSpacing(_page.Options.Fonts, in s.Values, withGap: false);
    }

    // A caret at an element position with no text beside it touches an element: the one that follows it (any element with a box but a line
    // break) or, at the end of the content, the inline element that precedes it. False for an empty line, where the caret opens the container.
    private bool TryCaretReference(DomPoint p, out Node element, out bool after)
    {
        element = default;
        after = false;
        MutableNode next = HostDom.ChildAt(p.Node, p.Offset);
        if (UsableCaretReference(next, requireInline: false, out element))
        {
            return true;
        }

        MutableNode prev = p.Offset > 0 ? HostDom.ChildAt(p.Node, p.Offset - 1) : default;
        if (UsableCaretReference(prev, requireInline: true, out element))
        {
            after = true;
            return true;
        }

        return false;
    }

    private bool UsableCaretReference(MutableNode m, bool requireInline, out Node element)
    {
        element = default;
        if (m.IsNull || m.Kind != NodeKind.Element || m.LocalName == "br")
        {
            return false;
        }

        Node n = SnapNode(m);
        StyledNode s = n.IsNull ? default : _page.Styled.FindBySource(n.Index);
        if (s.IsNull || s.Values.Display.IsNone || s.Values.Display.IsContents || (requireInline && !s.Values.Display.IsInlineLevel))
        {
            return false;
        }

        element = n;
        return true;
    }

    private DomPoint MoveByLine(HostCtx c, bool down)
    {
        if (!TryCaretViewportRect(c.Focus, out Rect r))
        {
            return down ? c.Dom.End() : c.Dom.Start();
        }

        double x = double.IsNaN(_goalX) ? r.X : _goalX;
        _goalX = x;
        double h = Math.Max(r.Height, 1);
        // The next line may lie outside the scrollport (or the viewport), where nothing can be hit: show it first, then aim at it.
        InputOutcome moved = ScrollIntoViewCore(c.HostNode, new Rect(x, down ? r.Bottom : r.Y - h, 1, h));
        if (moved != InputOutcome.None)
        {
            _hostMoveScrolled |= moved;
            if (!TryCaretViewportRect(c.Focus, out r))
            {
                return down ? c.Dom.End() : c.Dom.Start();
            }

            h = Math.Max(r.Height, 1);
        }

        double y = down ? r.Bottom + (h / 2) : r.Y - (h / 2);
        if (PointInHost(c, x, y, out DomPoint p))
        {
            return p;
        }

        return down ? c.Dom.End() : c.Dom.Start();
    }

    // Page Up and Page Down scroll by a page, as the keys do outside a host, and move the caret down or up by the same distance, keeping its
    // column. A caret that has no further page of text to move into goes to the end or the start of the host.
    private DomPoint MoveByPage(HostCtx c, bool down)
    {
        if (!TryCaretViewportRect(c.Focus, out Rect r))
        {
            return down ? c.Dom.End() : c.Dom.Start();
        }

        double x = double.IsNaN(_goalX) ? r.X : _goalX;
        _goalX = x;
        double step = PageStep(_options.ViewportHeight);
        InputOutcome moved = ScrollByKey(down ? "PageDown" : "PageUp", false);
        if (moved != InputOutcome.None)
        {
            _hostMoveScrolled |= moved;
            if (!TryCaretViewportRect(c.Focus, out r))
            {
                return down ? c.Dom.End() : c.Dom.Start();
            }
        }

        double y = r.Y + (r.Height / 2) + (down ? step : -step);
        if (PointInHost(c, x, y, out DomPoint p) && !PastLastLine(c, y, down))
        {
            return p;
        }

        return down ? c.Dom.End() : c.Dom.Start();
    }

    // True when the viewport y lies beyond the last line of the host (below it) or before its first line (above it).
    private bool PastLastLine(HostCtx c, double y, bool down)
    {
        DomPoint edge = down ? c.Dom.End() : c.Dom.Start();
        return TryCaretViewportRect(edge, out Rect e) && (down ? y >= e.Bottom : y < e.Y);
    }

    // How far a line's box reaches below the caret that stands in it: the half-leading under the font's glyphs.
    private double CaretLineSlack(Node element, Rect caret)
    {
        StyledNode sn = element.IsNull ? default : _page.Styled.FindBySource(element.Index);
        if (sn.IsNull || _page.Options.Fonts is not { } fonts)
        {
            return 0;
        }

        ref readonly ComputedValues cv = ref sn.Values;
        OneRender.Text.FontMetricsInfo m = fonts.GetMetrics(in cv);
        double a = FormMetrics.Round(m.Ascent), d = FormMetrics.Round(m.Descent);
        double l = OneRender.Layout.InlineWorker.LineHeightOf(in cv, a, d, FormMetrics.Round(m.LineGap));
        double lead = Math.Floor((l - (a + d)) / 2);
        return Math.Max(0, l - lead - caret.Height);
    }

    private DomPoint MoveToLineEdge(HostCtx c, bool end)
    {
        if (!TryCaretViewportRect(c.Focus, out Rect r))
        {
            return end ? c.Dom.End() : c.Dom.Start();
        }

        Rect hb = _queries.GetBoundingClientRect(c.HostNode);
        double x = end ? Math.Min(hb.Right - 0.5, _options.ViewportWidth - 1) : Math.Max(hb.X + 0.5, 0);
        if (PointInHost(c, x, r.Y + (r.Height / 2), out DomPoint p))
        {
            return end ? PastHangingSpace(p) : p;
        }

        return c.Focus;
    }

    // The end of a wrapped line is after the space that hangs at its end, which is where the caret goes with End (the space takes no room on the
    // line, and the position after it is the start of the next one).
    private DomPoint PastHangingSpace(DomPoint p)
    {
        if (!HostDom.IsText(p.Node) || !TryCaretViewportRect(p, out Rect at))
        {
            return p;
        }

        string data = p.Node.Data;
        int o = p.Offset;
        while (o < data.Length && data[o] == ' ' && TryCaretViewportRect(new DomPoint(p.Node, o + 1), out Rect next) && next.Y > at.Y + 0.5)
        {
            o++;
        }

        if (o == p.Offset)
        {
            return p;
        }

        _upstreamNode = p.Node;
        _upstreamOffset = o;
        _upstreamSetNow = true;
        return new DomPoint(p.Node, o);
    }

    private bool PointInHost(HostCtx c, double x, double y, out DomPoint p)
    {
        p = default;
        if (!CaretPositionFromPoint(x, y, out Node tn, out int off) || !HostOf(tn).Equals(c.HostNode))
        {
            return false;
        }

        p = new DomPoint(_snap!.ToMutable(tn), off);
        return true;
    }

    // ------------------------------------------------------------------ pointer

    private InputOutcome HostPointerDown(Node target, in PointerInput p, bool ask = true)
    {
        if (p.Button != 0 || _mutable is null || target.IsNull)
        {
            return InputOutcome.None;
        }

        Node host = HostOf(target);
        if (host.IsNull)
        {
            return InputOutcome.None;
        }

        FlushPending();
        host = Renode(host);
        if (host.IsNull)
        {
            return InputOutcome.None;
        }

        EndHostComposition(p.Time);
        _lastTime = p.Time;
        _goalX = double.NaN;
        _upstreamOffset = -1;
        bool onText = CaretPositionFromPoint(p.X, p.Y, out Node tn, out int off) && HostOf(tn).Equals(host);
        bool belowText = false;
        if (onText)
        {
            // Below the last line of the host's text, inside its box, the caret goes to the end of the text, not to the column of the press.
            MutableNode bm = _snap!.ToMutable(host);
            var bdom = NewHostDom(host, bm);
            DomPoint end = HostDom.Canonical(bdom.End());
            belowText = HostDom.IsText(end.Node) && TryCaretViewportRect(end, out Rect er) && p.Y >= er.Bottom + CaretLineSlack(SnapNode(end.Node).Parent, er);
            onText = !belowText;
        }

        if (!onText)
        {
            // Beside or below the text: the caret goes to the nearest end of the host.
            Rect hb = _queries.GetBoundingClientRect(host);
            MutableNode hm = _snap!.ToMutable(host);
            var dom = NewHostDom(host, hm);
            DomPoint edge = belowText || p.Y >= hb.Y + (hb.Height / 2) ? dom.End() : dom.Start();
            tn = _snap.ToNode(edge.Node);
            off = edge.Offset;
        }

        if (ask && BeforeSelectionStart is not null)
        {
            if (!MaySelectionStart(tn, off) || (tn = Renode(tn)).IsNull || (host = Renode(host)).IsNull || !HostOf(tn).Equals(host))
            {
                return InputOutcome.None;
            }

            off = Math.Min(off, PointLength(tn));
        }

        bool shift = (p.Modifiers & KeyModifiers.Shift) != 0;
        MutableNode mt = _snap!.ToMutable(tn);
        _hostDragUnit = Math.Min(_clickCount, 3);
        if (shift && !_selAnchor.IsNull && HostOf(_selAnchor).Equals(host))
        {
            ExtendSelection(mt, off);
            _hostDragAnchor = _snap.ToMutable(_selAnchor);
            _hostDragAnchorOffset = _selAnchorOffset;
            _hostDragUnit = 1;
        }
        else if (_hostDragUnit == 2 && HostDom.IsText(mt))
        {
            HostDom.WordAt(mt.Data, off, out int ws, out int we);
            SetBaseAndExtent(mt, ws, mt, we);
            _hostDragUnitStart = ws;
            _hostDragUnitEnd = we;
            _hostDragAnchor = mt;
            _hostDragAnchorOffset = ws;
        }
        else if (_hostDragUnit >= 3)
        {
            MutableNode hm = _snap.ToMutable(host);
            var dom = NewHostDom(host, hm);
            MutableNode block = dom.BlockOf(mt);
            SelectContents(block);
            _hostDragAnchor = block;
            _hostDragAnchorOffset = 0;
        }
        else
        {
            CollapseSelection(mt, off);
            _hostDragAnchor = mt;
            _hostDragAnchorOffset = off;
        }

        _hostDrag = true;
        _hostActivity = p.Time;
        RefreshHostView(p.Time, restart: true);
        return InputOutcome.EditChanged;
    }

    private InputOutcome HostPointerDrag(in PointerInput p)
    {
        if (!_hostDrag || _mutable is null)
        {
            _hostDrag = false;
            return InputOutcome.None;
        }

        if (p.Action != PointerAction.Move)
        {
            _hostDrag = false;
            return InputOutcome.None;
        }

        if (!CaretPositionFromPoint(p.X, p.Y, out Node tn, out int off) || _hostDragAnchor.IsNull || !_snap!.Contains(_hostDragAnchor))
        {
            return InputOutcome.None;
        }

        MutableNode mt = _snap.ToMutable(tn);
        Node anchorNode = _snap.ToNode(_hostDragAnchor);
        if (!HostOf(tn).Equals(HostOf(anchorNode)))
        {
            return InputOutcome.None;
        }

        int ao = _hostDragAnchorOffset;
        if (_hostDragUnit == 2 && HostDom.IsText(mt))
        {
            HostDom.WordAt(mt.Data, off, out int ws, out int we);
            bool before = ComparePoints(tn, off, anchorNode, _hostDragUnitStart) < 0;
            off = before ? ws : we;
            ao = before ? _hostDragUnitEnd : _hostDragUnitStart;
        }

        SetBaseAndExtent(_hostDragAnchor, ao, mt, off);
        _goalX = double.NaN;
        RefreshHostView(p.Time, restart: true);
        return InputOutcome.EditChanged;
    }

    // ------------------------------------------------------------------ IME composition

    private InputOutcome HostCompositionStart(double time)
    {
        if (_hostComposing || !TryHostContext(out HostCtx c))
        {
            return InputOutcome.None;
        }

        _hostComposing = true;
        _compHost = c.Host;
        _compNode = default;
        _compStart = _compLen = 0;
        _compEntry = BeginHostHistory(c.Host, "insertCompositionText");
        _lastTime = Math.Max(_lastTime, time);
        FireHostComposition("compositionstart", GetDocumentSelectionText(), c.HostNode, time);
        return InputOutcome.EditChanged;
    }

    private InputOutcome HostCompositionUpdate(string preedit, int caret, double time, CancellationToken ct)
    {
        _hostEditDepth++;
        try
        {
            return HostCompositionUpdateCore(preedit, caret, time, ct);
        }
        finally
        {
            _hostEditDepth--;
        }
    }

    private InputOutcome HostCompositionUpdateCore(string preedit, int caret, double time, CancellationToken ct)
    {
        if (!_hostComposing && HostCompositionStart(time) == InputOutcome.None)
        {
            return InputOutcome.None;
        }

        if (!TryNodeOf(_compHost, out Node hostNode) || hostNode.IsNull)
        {
            _hostComposing = false;
            return InputOutcome.None;
        }

        FireHostComposition("compositionupdate", preedit, hostNode, time);
        FireHostInput("beforeinput", false, "insertCompositionText", preedit, true, hostNode, time);
        if (!_compNode.IsNull && _compNode.Parent.IsNull)
        {
            _compNode = default;
        }

        MutableNode at = default;
        int caretAt = 0;
        if (_compNode.IsNull)
        {
            if (TryHostContext(out HostCtx c))
            {
                DomPoint p = ReplaceSelection(c.Dom, c.Start, c.End);
                if (preedit.Length > 0)
                {
                    DomPoint after = c.Dom.InsertText(p, preedit, raw: true);
                    _compNode = after.Node;
                    _compStart = after.Offset - preedit.Length;
                }
                else
                {
                    CollapseSelection(p.Node, p.Offset);
                }
            }
        }
        else
        {
            _compNode.ReplaceData(_compStart, _compLen, preedit);
        }

        _compLen = preedit.Length;
        if (!_compNode.IsNull)
        {
            at = _compNode;
            caretAt = _compStart + (caret < 0 ? preedit.Length : Math.Min(caret, preedit.Length));
            CollapseSelection(at, caretAt);
        }

        _hostActivity = time;
        InputOutcome outcome = InputOutcome.EditChanged | Flush(ct);
        if (TryNodeOf(_compHost, out hostNode) && !hostNode.IsNull)
        {
            FireHostInput("input", false, "insertCompositionText", preedit, true, hostNode, time);
        }

        RefreshHostView(time, restart: true);
        return outcome | InputOutcome.Relaid | FlushStates(ct);
    }

    private InputOutcome HostCompositionEnd(string committed, double time, CancellationToken ct)
    {
        _hostEditDepth++;
        try
        {
            return HostCompositionEndCore(committed, time, ct);
        }
        finally
        {
            _hostEditDepth--;
        }
    }

    private InputOutcome HostCompositionEndCore(string committed, double time, CancellationToken ct)
    {
        if (!_hostComposing)
        {
            return InputOutcome.None;
        }

        if (!TryNodeOf(_compHost, out Node hostNode) || hostNode.IsNull)
        {
            _hostComposing = false;
            return InputOutcome.None;
        }

        FireHostComposition("compositionupdate", committed, hostNode, time);
        FireHostInput("beforeinput", false, "insertCompositionText", committed, true, hostNode, time);
        if (!_compNode.IsNull && _compNode.Parent.IsNull)
        {
            _compNode = default;
        }

        if (!_compNode.IsNull)
        {
            MutableNode node = _compNode;
            node.ReplaceData(_compStart, _compLen, committed);
            if (node.Data.Length == 0)
            {
                MutableNode parent = node.Parent;
                int idx = HostDom.IndexOf(node);
                parent.RemoveChild(node);
                CollapseSelection(parent, idx);
            }
            else
            {
                CollapseSelection(node, _compStart + committed.Length);
            }
        }
        else if (committed.Length > 0 && TryHostContext(out HostCtx c))
        {
            DomPoint after = c.Dom.InsertText(ReplaceSelection(c.Dom, c.Start, c.End), committed, raw: true);
            CollapseSelection(after.Node, after.Offset);
        }

        _hostComposing = false;
        _compNode = default;
        _compLen = 0;
        _hostActivity = time;
        InputOutcome outcome = InputOutcome.EditChanged | Flush(ct);
        EndHostHistory(_compEntry);
        _compEntry = null;
        if (TryNodeOf(_compHost, out hostNode) && !hostNode.IsNull)
        {
            FireHostInput("input", false, "insertCompositionText", committed.Length == 0 ? null : committed, true, hostNode, time);
            FireHostComposition("compositionend", committed, hostNode, time);
        }

        RefreshHostView(time, restart: true);
        return outcome | InputOutcome.Relaid | FlushStates(ct);
    }

    // A press or a blur ends a composition the way the platform's input method does: with what is shown so far.
    private void EndHostComposition(double time)
    {
        if (!_hostComposing)
        {
            return;
        }

        string shown = !_compNode.IsNull && !_compNode.Parent.IsNull && _compStart + _compLen <= _compNode.Data.Length ? _compNode.Data.Substring(_compStart, _compLen) : string.Empty;
        HostCompositionEnd(shown, time, default);
    }

    // ------------------------------------------------------------------ the view the painter draws

    private void DetachHostView()
    {
        if (_page.Form.HostView is not null)
        {
            _hostView.Clear();
            _page.Form.HostView = null;
            _hostVisible = false;
        }
    }

    // Brings the caret, the selection highlight and the preedit underline in line with the selection. Called whenever any of them can have changed.
    private void RefreshHostView(double time, bool restart)
    {
        RefreshHostViewCore(time, restart);
        if (_spellHost is not null)
        {
            SpellFocusChanged();
        }
    }

    private void RefreshHostViewCore(double time, bool restart)
    {
        if (restart)
        {
            _hostActivity = time;
        }

        if (_selAnchor.IsNull || Active() is not null)
        {
            DetachHostView();
            return;
        }

        Node host = _mutable is null || _snap is null ? default : HostOf(_selFocus);
        if (_mutable is null || _snap is null || host.IsNull || !HostOf(_selAnchor).Equals(host) || !ShowsCaret(host))
        {
            // Not an editing host: the selected page text is drawn selected, and there is no caret.
            ShowPageSelection();
            return;
        }

        HostEditView v = _hostView;
        v.Clear();
        MutableNode hm = _snap.ToMutable(host);
        var dom = NewHostDom(host, hm);
        bool collapsed = _selAnchor.Equals(_selFocus) && _selAnchorOffset == _selFocusOffset;
        if (collapsed)
        {
            DomPoint p = HostDom.Canonical(new DomPoint(_snap.ToMutable(_selFocus), _selFocusOffset));
            Node pn = SnapNode(p.Node);
            if (HostDom.IsText(p.Node) && !pn.IsNull)
            {
                v.CaretTextSource = pn.Index;
                v.CaretOffset = p.Offset;
                v.CaretUpstream = IsUpstream(p);
                ReadCaretStyle(pn.Parent, v);
            }
            else if (!pn.IsNull)
            {
                v.CaretElementSource = pn.Index;
                if (TryCaretReference(p, out Node refElement, out bool afterRef))
                {
                    v.CaretElementSource = refElement.Index;
                    v.CaretEdge = afterRef ? 2 : 1;
                }

                ReadCaretStyle(pn, v);
            }
        }
        else if (!SetPageSelectionRange(v))
        {
            // The selection is drawn like any selected page text, with the page's ::selection rules and the browser's default highlight; the
            // plain segments are the fallback when the page selection is not highlighted.
            AddSelectionSegments(v);
        }

        if (_hostComposing && !_compNode.IsNull && !_compNode.Parent.IsNull)
        {
            Node cn = SnapNode(_compNode);
            if (!cn.IsNull)
            {
                v.CompositionTextSource = cn.Index;
                v.CompositionStart = _compStart;
                v.CompositionEnd = _compStart + _compLen;
            }
        }

        _hostVisible = collapsed && (v.Caret.Manual || BlinkOn(time));
        v.CaretVisible = _hostVisible;
        _page.Form.HostView = v;
    }

    // The view for a selection outside editing hosts: the selected range alone.
    private void ShowPageSelection()
    {
        HostEditView v = _hostView;
        v.Clear();
        _hostVisible = false;
        if (SetPageSelectionRange(v))
        {
            _page.Form.HostView = v;
        }
        else
        {
            _page.Form.HostView = null;
        }
    }

    private bool BlinkOn(double now) => Math.Floor(Math.Max(0, now - _hostActivity) / HostBlinkHalfPeriod) % 2 == 0;

    private void ReadCaretStyle(Node element, HostEditView v)
    {
        StyledNode sn = element.IsNull ? default : _page.Styled.FindBySource(element.Index);
        if (sn.IsNull)
        {
            return;
        }

        ref readonly ComputedValues cv = ref sn.Values;
        ColorValue r = cv.CaretColor.Resolve(cv.Color);
        v.CaretColor = cv.CaretColorAuto ? default : new PaintColor(r.R, r.G, r.B, r.A);
        Node inSnapshot = InSnapshot(element);
        v.Caret = CaretLook.Read(_live is not null ? _live.GetStyle(inSnapshot) : _view.GetStyle(inSnapshot), in cv, _page.Options.Fonts);
        v.LineHeight = FormMetrics.LineSpacing(_page.Options.Fonts, in cv, withGap: false);
        // The caret is as tall as the font's ascent and descent (each rounded) and sits on the baseline of the line, so inside a taller line
        // it starts after the half-leading, rounded down as line layout does (CSS Inline 3 section 4.2).
        v.CaretAscent = v.LineHeight * 0.8;
        v.CaretLeading = 0;
        if (_page.Options.Fonts is { } fonts && cv.FontSize > 0)
        {
            OneRender.Text.FontMetricsInfo m = fonts.GetMetrics(in cv);
            double a = FormMetrics.Round(m.Ascent), d = FormMetrics.Round(m.Descent);
            double l = OneRender.Layout.InlineWorker.LineHeightOf(in cv, a, d, FormMetrics.Round(m.LineGap));
            v.CaretAscent = a;
            v.CaretLeading = Math.Floor((l - (a + d)) / 2);
        }
    }

    private void AddSelectionSegments(HostEditView v)
    {
        if (!TryGetSelectionRange(out Node sn, out int so, out Node en, out int eo))
        {
            return;
        }

        int visited = 0;
        for (Node n = sn; !n.IsNull && visited++ < 200_000; n = NextInTree(n))
        {
            if (n.Kind != NodeKind.Text)
            {
                continue;
            }

            int from = 0, to = n.Data.Length;
            if (ComparePoints(n, to, sn, so) <= 0)
            {
                continue;
            }

            if (ComparePoints(n, 0, en, eo) >= 0)
            {
                break;
            }

            if (n.Equals(sn))
            {
                from = so;
            }

            if (n.Equals(en))
            {
                to = eo;
            }

            if (to > from && !v.AddSegment(n.Index, from, to))
            {
                break;
            }
        }
    }

    // The blink phase moves with host time; a change of phase asks the host to repaint.
    private InputOutcome TickHostCaret(double now)
    {
        if (_page.Form.HostView is not { } v || v.CaretTextSource < 0 && v.CaretElementSource < 0)
        {
            return InputOutcome.None;
        }

        bool on = v.Caret.Manual || BlinkOn(now);
        if (on == _hostVisible)
        {
            return InputOutcome.None;
        }

        _hostVisible = on;
        v.CaretVisible = on;
        return InputOutcome.EditChanged;
    }

    private bool HostCaretActive => _page.Form.HostView is { } v && (v.CaretTextSource >= 0 || v.CaretElementSource >= 0);

    private double NextHostBlinkTime(double now) =>
        _hostActivity + ((Math.Floor(Math.Max(0, now - _hostActivity) / HostBlinkHalfPeriod) + 1) * HostBlinkHalfPeriod);

    private bool TryHostCaretRect(bool composition, out Rect rect)
    {
        rect = default;
        if (!TryHostContext(out HostCtx c))
        {
            return false;
        }

        DomPoint p = HostDom.Canonical(c.Focus);
        if (composition && _hostComposing && !_compNode.IsNull && !_compNode.Parent.IsNull
            && TryCaretViewportRect(new DomPoint(_compNode, _compStart), out Rect a) && TryCaretViewportRect(new DomPoint(_compNode, _compStart + _compLen), out Rect b) && Math.Abs(a.Y - b.Y) < 1)
        {
            rect = new Rect(a.X, a.Y, Math.Max(0, b.X - a.X), a.Height);
            return true;
        }

        if (!TryCaretViewportRect(p, out Rect r))
        {
            return false;
        }

        rect = new Rect(r.X, r.Y, composition ? 0 : 1, r.Height);
        return true;
    }

    // After a flush the node numbers moved; the focus may also have taken the editing host's keys away.
    private void RefreshHostViewAfterFlush()
    {
        RefreshHighlightsAfterEdit();
        RefreshHostView(_lastTime, restart: false);
        SpellAfterFlush();
    }

    // Focusing a host that holds no selection puts the caret at its start (HTML §6.6.3 focusing steps, as browsers do).
    private void PlaceCaretOnFocus(Node target)
    {
        if (_mutable is null || target.IsNull || !target.IsElement)
        {
            return;
        }

        // A press whose selection the host may still cancel leaves a selection that is elsewhere where it is, as a browser does.
        bool keep = _pressMayBeCancelled && !_selAnchor.IsNull;
        _pressMayBeCancelled = false;
        Node host = HostOf(target);
        if (keep || host.IsNull || !host.Equals(target) || (!_selAnchor.IsNull && HostOf(_selAnchor).Equals(host) && HostOf(_selFocus).Equals(host)))
        {
            return;
        }

        var dom = NewHostDom(host, _snap!.ToMutable(host));
        DomPoint p = dom.Start();
        // The start of a host that opens with a line's block is inside that block, also where the line is empty.
        for (int guard = 0; p.Offset == 0 && p.Node.Kind == NodeKind.Element && p.Node.FirstChild is { IsNull: false, Kind: NodeKind.Element } block
            && block.LocalName is "div" or "p" && block.GetAttribute("contenteditable") is null && guard++ < 1000;)
        {
            p = new DomPoint(block, 0);
        }

        Node pn = SnapNode(p.Node);
        if (!pn.IsNull)
        {
            SetSelectionPoints(pn, p.Offset, pn, p.Offset);
        }
    }
}
