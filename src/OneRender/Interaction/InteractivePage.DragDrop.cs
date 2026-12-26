using OneRender.Forms;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;

namespace OneRender.Interaction;

// HTML §6.11 drag and drop, driven by the host's pointer input. A press on a draggable element or on a selection waits for the pointer to
// travel DragStartDistance; then dragstart asks the page, and if it is not canceled the operation runs: every pointer move (and every 350 ms
// of host time) fires drag at the source and dragenter, dragover and dragleave at what the pointer is over; releasing the button fires drop
// and then dragend. The default action of a drop into a text control or an editing host inserts the dragged text (insertFromDrop), and a move
// takes the dragged selection out afterwards (deleteByDrag). There is no OS drag session: whatever the host feeds in is the whole drag.
public sealed partial class InteractivePage
{
    private const double DragIterationInterval = 350;

    private enum DragSourceKind : byte
    {
        Element,
        DocumentSelection,
        ControlSelection,

        // A drag the host brought in from outside the page: no source element, no dragstart, no dragend.
        External,
    }

    // A node of the page that survives edits: the mutable node on a page that follows a mutable document (its snapshot is replaced on every
    // flush), the page's own node otherwise.
    private readonly record struct DragRef(Node Node, MutableNode Mutable)
    {
        public bool IsNull => Node.IsNull && Mutable.IsNull;
    }

    private DragRef RefOf(Node n) => n.IsNull ? default : _mutable is null ? new DragRef(n, default) : new DragRef(default, _snap!.ToMutable(n));

    private bool Resolve(DragRef r, out Node n)
    {
        n = default;
        if (r.IsNull)
        {
            return false;
        }

        if (_mutable is null)
        {
            n = r.Node;
            return true;
        }

        return TryNodeOf(r.Mutable, out n) && !n.IsNull;
    }

    private sealed class DragSession
    {
        public DragDataStore Store = new();
        public DragSourceKind Kind;
        public bool External => Kind == DragSourceKind.External;
        public DragRef Source;
        public bool SourceIsLink;

        // A selection in a text control, as offsets into the value; kept in step with edits the drop makes to the same control.
        public int ControlStart, ControlEnd;

        // A selection in the document, kept live through the edits of the drop; the host it lies in, when it lies entirely in one.
        public LiveRange? Range;
        public DragRef Host;

        public DragRef Current;
        public DragRef PreviousImmediate;
        public bool HaveIteration;
        public string Operation = "none";
        public bool Inserted;
        public PointerInput Last;
        public double LastIterationTime;
        public InputOutcome Outcome;
    }

    private DragEvent? _dragEvent;
    private DragSession? _drag;
    private bool _dragPending;
    private bool _dragPendingDeferred;
    private DragSourceKind _pendingKind;
    private DragRef _pendingSource;
    private PointerInput _pendingDown;

    /// <summary>True from a <c>dragstart</c> that was not canceled until <c>dragend</c>. While it is true the page takes pointer input as the drag and ignores keys except Escape, which cancels it.</summary>
    public bool IsDragging => _drag is not null;

    /// <summary>
    /// The operation the drag would perform if the button were released now, for the host's cursor: <c>none</c>, <c>copy</c>, <c>link</c> or
    /// <c>move</c>. <c>none</c> when no drag is running.
    /// </summary>
    public string DragOperation => _drag?.Operation ?? "none";

    /// <summary>The element and offset a <c>dragstart</c> listener gave to <c>setDragImage</c> during the drag that is running; false when there is none.</summary>
    /// <param name="element">The element.</param>
    /// <param name="x">Pointer offset from the element's left edge in CSS px.</param>
    /// <param name="y">Pointer offset from the element's top edge in CSS px.</param>
    /// <returns>True when a drag image was set.</returns>
    public bool GetDragImage(out MutableNode element, out int x, out int y)
    {
        DragDataStore? s = _drag?.Store;
        element = s?.DragImage ?? default;
        x = s?.HotX ?? 0;
        y = s?.HotY ?? 0;
        return !element.IsNull;
    }

    /// <summary>Cancels the drag that is running as the Escape key does: <c>dragleave</c> at the current target and <c>dragend</c> with <c>dropEffect</c> <c>none</c>, and nothing is dropped.</summary>
    /// <param name="cancellationToken">Cancels the relayout.</param>
    /// <returns>What changed on the page; <see cref="InputOutcome.None"/> when no drag is running.</returns>
    public InputOutcome CancelDrag(CancellationToken cancellationToken = default)
    {
        if (_drag is not { } s)
        {
            return InputOutcome.None;
        }

        FlushPending();
        return EndDrag(s, s.Last, cancel: true, cancellationToken) | FlushStates(cancellationToken);
    }

    // ------------------------------------------------------------------ what can be dragged

    // HTML §6.11.5 step 1: the first element up the chain whose draggable state is true; img and a[href] are draggable unless draggable="false".
    private static bool FindDraggable(Node target, out Node element)
    {
        for (Node e = target; !e.IsNull; e = e.FlatParent)
        {
            if (!e.IsElement)
            {
                continue;
            }

            if (IsEditableText(e))
            {
                break;
            }

            string? d = e.GetAttribute("draggable");
            if (d is not null && d.Equals("true", StringComparison.OrdinalIgnoreCase))
            {
                element = e;
                return true;
            }

            if ((d is null || !d.Equals("false", StringComparison.OrdinalIgnoreCase))
                && (FocusRules.IsHtml(e, "img") || (FocusRules.IsHtml(e, "a") && e.GetAttribute("href") is not null)))
            {
                element = e;
                return true;
            }
        }

        element = default;
        return false;
    }

    // The press is on the selection that is shown: inside the selected range of the document, or inside the selected text of the focused field.
    private bool PressIsInSelection(Node target, in PointerInput p, out DragSourceKind kind, out Node source)
    {
        kind = DragSourceKind.DocumentSelection;
        source = default;
        if (Active() is { } s && !s.Password && !s.Editor.IsCollapsed && IsInclusiveAncestor(_editElement, target) && EditDocPoint(in p, out double x, out double y))
        {
            TextGeometry g = EditGeometry();
            if (g.IsValid)
            {
                int off = Math.Min(g.OffsetAt(x, y), s.Display.Length);
                if (off > s.Editor.Start && off < s.Editor.End)
                {
                    kind = DragSourceKind.ControlSelection;
                    source = _editElement;
                    return true;
                }
            }

            return false;
        }

        if (!TryGetSelectionRange(out Node sn, out int so, out Node en, out int eo) || (sn.Equals(en) && so == eo)
            || !CaretPositionFromPoint(p.X, p.Y, out Node tn, out int to))
        {
            return false;
        }

        if (!SameTree(tn, sn) || ComparePoints(tn, to, sn, so) < 0 || ComparePoints(tn, to, en, eo) >= 0)
        {
            return false;
        }

        source = tn.IsElement ? tn : tn.Parent;
        return source.IsElement;
    }

    // Called after mousedown reached the page. True when the press may start a drag, in which case the default actions that would change the
    // selection wait until it is clear whether the pointer travels (a press on the selection that ends where it began places the caret).
    private bool BeginDragCandidate(Node target, in PointerInput p, out bool deferSelection)
    {
        deferSelection = false;
        _dragPending = false;
        if (!_io.DragAndDrop || _drag is not null || _clickCount != 1 || (p.Modifiers & KeyModifiers.Shift) != 0 || IsTouch(in p) || p.NotPrimary)
        {
            return false;
        }

        DragSourceKind kind;
        Node source;
        if (PressIsInSelection(target, in p, out kind, out source))
        {
            deferSelection = true;
        }
        else if (FindDraggable(target, out source))
        {
            kind = DragSourceKind.Element;
        }
        else
        {
            return false;
        }

        _dragPending = true;
        _dragPendingDeferred = deferSelection;
        _pendingKind = kind;
        _pendingSource = RefOf(source);
        _pendingDown = p;
        return true;
    }

    // ------------------------------------------------------------------ pointer input while a press may become a drag

    // Runs for every pointer input before the ordinary handling; true when the input belongs to a drag and nothing else should handle it.
    private bool DragPointer(in PointerInput input, CancellationToken ct, ref InputOutcome outcome)
    {
        bool started = false;
        if (_dragPending)
        {
            if (input.Action == PointerAction.Move && (input.Buttons & MouseButtons.Primary) != 0)
            {
                double dx = input.X - _pendingDown.X, dy = input.Y - _pendingDown.Y;
                if ((dx * dx) + (dy * dy) >= _io.DragStartDistance * _io.DragStartDistance)
                {
                    outcome |= StartDrag(in input, ct);
                    started = _drag is not null;
                }
            }
            else if (input.Action is PointerAction.Up or PointerAction.Cancel)
            {
                bool placeCaret = _dragPendingDeferred && input.Action == PointerAction.Up;
                PointerInput down = _pendingDown;
                _dragPending = false;
                if (placeCaret && _hits.HitTest(down.X, down.Y, out HitResult hit))
                {
                    // The press never became a drag: do now what the press would have done to the selection.
                    outcome |= EditPointerDown(hit.Node, in down, ct);
                    // A press inside the selection starts none, so the host is not asked.
                    outcome |= HostPointerDown(hit.Node, in down, ask: false);
                    outcome |= PagePointerDown(hit.Node, in down, ask: false);
                }
            }
        }

        if (_drag is not { } s)
        {
            return false;
        }

        if (started)
        {
            outcome |= s.Outcome;
            s.Outcome = InputOutcome.None;
            return true;
        }

        switch (input.Action)
        {
            case PointerAction.Up when input.Button == 0 && !s.External:
                outcome |= EndDrag(s, in input, cancel: false, ct);
                break;
            case PointerAction.Cancel:
                outcome |= EndDrag(s, in input, cancel: true, ct);
                break;
            case PointerAction.Move or PointerAction.Leave:
                if ((input.Buttons & MouseButtons.Primary) == 0 && input.Action == PointerAction.Move && !s.External)
                {
                    // The button went up where the host could not tell us.
                    outcome |= EndDrag(s, in input, cancel: false, ct);
                }
                else
                {
                    s.LastIterationTime = input.Time;
                    outcome |= Iterate(s, in input, fireDrag: true, ct);
                }

                break;
        }

        outcome |= s.Outcome;
        s.Outcome = InputOutcome.None;
        return true;
    }

    // The host's clock moved with the pointer still: dragover repeats (HTML §6.11.5, "every 350ms").
    private InputOutcome DragTick(double now)
    {
        if (_drag is not { } s || double.IsNaN(now) || now - s.LastIterationTime < DragIterationInterval)
        {
            return InputOutcome.None;
        }

        s.LastIterationTime = now;
        PointerInput p = s.Last with { Time = now, Action = PointerAction.Move };
        InputOutcome o = Iterate(s, in p, fireDrag: true, default);
        return o | s.Outcome;
    }

    private InputOutcome StartDrag(in PointerInput p, CancellationToken ct)
    {
        _dragPending = false;
        DragRef source = _pendingSource;
        if (!Resolve(source, out _))
        {
            return InputOutcome.None;
        }

        var s = new DragSession { Kind = _pendingKind, Source = source, Last = p, LastIterationTime = p.Time };
        FillDefaultData(s, source);
        // The drag processing model starts the operation where the pointer went down; the move that crossed the start distance only
        // decides when. Chrome reports that press point in dragstart, and the rest of the operation follows the pointer from here.
        PointerInput atPress = p with { X = _pendingDown.X, Y = _pendingDown.Y };
        if (!FireDrag("dragstart", s, source, in atPress, DragDataMode.ReadWrite, "none", cancelable: true, default, out _))
        {
            return InputOutcome.DefaultPrevented | FlushStates(ct);
        }

        s.Store.Mode = DragDataMode.Protected;
        _drag = s;
        _dragEdit = false;
        _hostDrag = false;
        _active = default;
        _downTarget[0] = default;
        _suppressMouse = true;
        MarkDirty();

        // HTML §6.11.5: the drag takes the pointer over, so the page is told its contact is gone (Pointer Events §4.1.2, pointercancel).
        if (Resolve(source, out Node src))
        {
            FirePointerOnly("pointercancel", true, false, src, in p, default);
        }

        InputOutcome o = Iterate(s, in p, fireDrag: true, ct);
        return o | s.Outcome | InputOutcome.StatesChanged;
    }

    // The drag data store of HTML §6.11.5: the selected text, or the address of a link or image.
    private void FillDefaultData(DragSession s, DragRef source)
    {
        FlushPending();
        if (!Resolve(source, out Node n))
        {
            return;
        }

        switch (s.Kind)
        {
            case DragSourceKind.ControlSelection:
                if (Active() is { } es)
                {
                    s.ControlStart = es.Editor.Start;
                    s.ControlEnd = es.Editor.End;
                    s.Store.Put("text/plain", es.SelectedText());
                }

                break;
            case DragSourceKind.DocumentSelection:
                s.Store.Put("text/plain", GetDocumentSelectionText());
                RecordDocumentSelection(s);
                break;
            default:
                string? attr = FocusRules.IsHtml(n, "img") ? "src" : "href";
                string? url = n.GetAttribute(attr);
                if (url is not null)
                {
                    s.SourceIsLink = attr == "href";
                    string abs = ResourceAddress.Resolve(_page.Styled.DocumentBaseUrl, url);
                    s.Store.Put("text/uri-list", abs);
                    // Browsers also offer the address as text, which is how a link dropped on a text field lands there.
                    s.Store.Put("text/plain", abs);
                }

                break;
        }
    }

    private void RecordDocumentSelection(DragSession s)
    {
        if (_mutable is null || !TryGetSelectionRange(out Node sn, out int so, out Node en, out int eo))
        {
            return;
        }

        Node host = HostOf(sn);
        if (host.IsNull || !host.Equals(HostOf(en)))
        {
            return;
        }

        try
        {
            s.Range = _mutable.LiveRanges.Register(new BoundaryPoint(_snap!.ToMutable(sn), so), new BoundaryPoint(_snap.ToMutable(en), eo));
            s.Host = RefOf(host);
        }
        catch (DomException)
        {
            // The document is at its live range limit: the drag still works, a move just cannot take the source out.
        }
    }

    // ------------------------------------------------------------------ one iteration of the processing model

    private InputOutcome Iterate(DragSession s, in PointerInput p, bool fireDrag, CancellationToken ct)
    {
        FlushPending();
        if (fireDrag && !FireDrag("drag", s, s.Source, in p, DragDataMode.Protected, "none", cancelable: true, default, out _))
        {
            // The drag event was canceled: the operation ends here, without a drop (HTML §6.11.5).
            return EndDrag(s, in p, cancel: true, ct);
        }

        s.Last = p;
        DragRef immediate = ImmediateTarget(in p);
        bool changed = !s.HaveIteration || !immediate.Equals(s.PreviousImmediate);
        s.HaveIteration = true;
        s.PreviousImmediate = immediate;
        DragRef previous = s.Current;
        if (changed && !immediate.Equals(previous))
        {
            s.Current = ChooseTarget(s, immediate, previous, in p);
            if (!previous.IsNull && !previous.Equals(s.Current))
            {
                FireDrag("dragleave", s, previous, in p, DragDataMode.Protected, "none", cancelable: false, s.Current, out _);
            }
        }

        if (!Resolve(s.Current, out _))
        {
            s.Current = default;
            s.Operation = "none";
            return InputOutcome.None;
        }

        string initial = DefaultDropEffect(s, p.Modifiers);
        bool notCanceled = FireDrag("dragover", s, s.Current, in p, DragDataMode.Protected, initial, cancelable: true, default, out DataTransfer? dt);
        if (notCanceled)
        {
            // Not accepted by a listener: a text control or editing host takes dragged text anyway.
            s.Operation = AcceptsText(s, s.Current) ? initial : "none";
        }
        else
        {
            string drop = dt?.DropEffect ?? "none";
            s.Operation = drop != "none" && Allows(s.Store.AllowedEffects, drop) ? drop : "none";
        }

        return InputOutcome.None;
    }

    // HTML §6.11.5: the element the pointer is over is the immediate user selection; null outside the viewport.
    private DragRef ImmediateTarget(in PointerInput p)
    {
        if (p.Action == PointerAction.Leave || !_hits.HitTest(p.X, p.Y, out HitResult hit))
        {
            return default;
        }

        Node n = hit.Node;
        while (!n.IsNull && !n.IsElement)
        {
            n = n.Parent;
        }

        return RefOf(n);
    }

    // HTML §6.11.5: dragenter at the element under the pointer decides whether it takes the drop; if not, the body does, unless a text target takes the text.
    private DragRef ChooseTarget(DragSession s, DragRef immediate, DragRef previous, in PointerInput p)
    {
        if (immediate.IsNull)
        {
            return default;
        }

        string initial = DefaultDropEffect(s, p.Modifiers);
        if (!FireDrag("dragenter", s, immediate, in p, DragDataMode.Protected, initial, cancelable: true, default, out _))
        {
            return immediate;
        }

        if (AcceptsText(s, immediate))
        {
            return immediate;
        }

        DragRef body = BodyElement();
        if (!body.IsNull && immediate.Equals(body))
        {
            return previous;
        }

        DragRef at = body.IsNull ? RefOf(_page.Document.DocumentElement) : body;
        FireDrag("dragenter", s, at, in p, DragDataMode.Protected, initial, cancelable: true, default, out _);
        return at;
    }

    private DragRef BodyElement()
    {
        for (Node c = _page.Document.DocumentElement.FirstChild; !c.IsNull; c = c.NextSibling)
        {
            if (c.IsElement && c.LocalName == "body")
            {
                return RefOf(c);
            }
        }

        return default;
    }

    // A text control or an editing host that can take the dragged text/plain item.
    private bool AcceptsText(DragSession s, DragRef target)
    {
        if (s.Store.IndexOf("text/plain") < 0 || !Resolve(target, out Node n))
        {
            return false;
        }

        return IsDropEditable(n);
    }

    private bool IsDropEditable(Node n)
    {
        if (IsEditableText(n))
        {
            return !FocusRules.HasAttribute(n, "readonly") && !IsDisabledControl(n);
        }

        return !HostOf(n).IsNull;
    }

    // HTML §6.11.4: the dropEffect a listener of dragenter or dragover starts from, by effectAllowed and the kind of drag; a held modifier
    // key asks for another operation when it is allowed (Shift moves, Control copies, Control+Shift or Alt links).
    private static string DefaultDropEffect(DragSession s, KeyModifiers mods)
    {
        string allowed = s.Store.AllowedEffects;
        string chosen = allowed switch
        {
            "none" => "none",
            "link" or "linkMove" => "link",
            "move" => "move",
            "uninitialized" => s.Kind switch
            {
                DragSourceKind.ControlSelection => "move",
                // Dragging text inside an editing host moves it, as editors do; anywhere else the spec's copy.
                DragSourceKind.DocumentSelection => s.Range is not null ? "move" : "copy",
                _ => s.SourceIsLink ? "link" : "copy",
            },
            _ => "copy",
        };
        bool ctrl = (mods & (KeyModifiers.Control | KeyModifiers.Meta)) != 0, shift = (mods & KeyModifiers.Shift) != 0, alt = (mods & KeyModifiers.Alt) != 0;
        string? wanted = ctrl && shift || alt ? "link" : shift ? "move" : ctrl ? "copy" : null;
        return wanted is not null && Allows(allowed, wanted) ? wanted : chosen;
    }

    private static bool Allows(string allowed, string effect) => allowed switch
    {
        "uninitialized" or "all" => true,
        "copy" => effect == "copy",
        "link" => effect == "link",
        "move" => effect == "move",
        "copyLink" => effect is "copy" or "link",
        "copyMove" => effect is "copy" or "move",
        "linkMove" => effect is "link" or "move",
        _ => false,
    };

    // ------------------------------------------------------------------ events

    // HTML §6.11.4 "fire a DND event". Returns false when a listener canceled it.
    private bool FireDrag(string type, DragSession s, DragRef target, in PointerInput p, DragDataMode mode, string dropEffect, bool cancelable, DragRef related, out DataTransfer? dt)
    {
        dt = null;
        if (!Resolve(target, out Node tn))
        {
            return true;
        }

        Node rn = default;
        if (Resolve(related, out Node r))
        {
            rn = r;
        }

        s.Store.Mode = mode;
        dt = new DataTransfer(s.Store, dropEffect);
        _dragEvent ??= new DragEvent("dragstart", true, true);
        DragEvent e = _dragEvent.IsDispatching ? new DragEvent("dragstart", true, true) : _dragEvent;
        e.Ctx ??= _bridge;
        e.Reset(type, true, cancelable, p.Time);
        FillMouse(e, in p, 0, rn);
        e.DataTransfer = dt;
        bool notCanceled;
        try
        {
            notCanceled = _events.Dispatch(e, TargetOf(tn));
        }
        finally
        {
            dt.Detach();
            s.Store.Mode = DragDataMode.Protected;
        }

        FlushPending();
        return notCanceled;
    }

    // ------------------------------------------------------------------ the end

    private InputOutcome EndDrag(DragSession s, in PointerInput p, bool cancel, CancellationToken ct)
    {
        _drag = null;
        _suppressMouse = false;
        bool dropped = false;
        try
        {
            if (!cancel && (p.X != s.Last.X || p.Y != s.Last.Y))
            {
                // The button went up somewhere the last iteration did not see.
                Iterate(s, in p, fireDrag: false, ct);
            }

            DragRef current = s.Current;
            if (cancel || s.Operation == "none" || current.IsNull)
            {
                if (!current.IsNull)
                {
                    FireDrag("dragleave", s, current, in p, DragDataMode.Protected, "none", cancelable: false, default, out _);
                }

                s.Operation = "none";
            }
            else
            {
                dropped = true;
                if (!FireDrag("drop", s, current, in p, DragDataMode.ReadOnly, s.Operation, cancelable: true, default, out DataTransfer? dt))
                {
                    // A listener took the drop; the operation it chose stands.
                    s.Operation = dt?.DropEffect ?? "none";
                }
                else if (!DropText(s, current, in p, ct))
                {
                    s.Operation = "none";
                }
            }

            FireDrag("dragend", s, s.Source, in p, DragDataMode.Protected, s.Operation, cancelable: false, default, out _);

            // Default action of dragend: a move takes the dragged selection out of where it was.
            if (dropped && s.Operation == "move" && s.Inserted)
            {
                RemoveDraggedSelection(s, in p, ct);
            }
        }
        finally
        {
            _drag = null;
            s.Range?.Unregister();
            s.Range = null;
        }

        _active = default;
        MarkDirty();
        return s.Outcome | InputOutcome.StatesChanged | Flush(ct);
    }

    // The default action of a drop that no listener canceled (HTML §6.11.5): dragged text goes into a text control or editing host.
    // False when the target takes none.
    private bool DropText(DragSession s, DragRef target, in PointerInput p, CancellationToken ct)
    {
        string? text = s.Store.Text("text/plain");
        if (text is null || !Resolve(target, out Node tn) || !IsDropEditable(tn))
        {
            return false;
        }

        _lastTime = Math.Max(_lastTime, p.Time);
        if (IsEditableText(tn))
        {
            s.Outcome |= DropIntoControl(s, tn, text, in p, ct);
        }
        else
        {
            s.Outcome |= DropIntoHost(s, HostOf(tn), text, in p, ct);
        }

        return true;
    }

    private InputOutcome DropIntoControl(DragSession s, Node control, string text, in PointerInput p, CancellationToken ct)
    {
        InputOutcome outcome = SetFocus(control, FocusReason.PointingDevice, scroll: false);
        control = Renode(control);
        if (Active() is not { } es || !_editElement.Equals(control) || !EditDocPoint(in p, out double x, out double y))
        {
            return outcome;
        }

        TextGeometry g = EditGeometry();
        int off = g.IsValid ? Math.Clamp(Math.Min(g.OffsetAt(x, y), es.Display.Length), 0, es.Editor.Length) : es.Editor.Length;
        bool sameControl = s.Kind == DragSourceKind.ControlSelection && Resolve(s.Source, out Node sourceControl) && sourceControl.Equals(control);
        if (sameControl && off >= s.ControlStart && off <= s.ControlEnd)
        {
            // Dropped on the text that is being dragged: nothing moves.
            return outcome;
        }

        int before = es.Editor.Length;
        double time = p.Time;
        outcome |= RunEdit(t =>
        {
            t.SetSelection(_editHost!, off, off, true, time);
            bool inserted = t.Insert(_editHost!, text, "insertFromDrop", text, TextEditor.EditKind.Other, time);
            t.NoteDrop();
            return inserted;
        }, time, ct);
        int delta = es.Editor.Length - before;
        if (delta > 0)
        {
            s.Inserted = true;
            if (sameControl && off <= s.ControlStart)
            {
                s.ControlStart += delta;
                s.ControlEnd += delta;
            }
        }

        return outcome;
    }

    private InputOutcome DropIntoHost(DragSession s, Node host, string text, in PointerInput p, CancellationToken ct)
    {
        InputOutcome outcome = InputOutcome.None;
        if (_mutable is null)
        {
            return outcome;
        }

        if (_focused.IsNull || !IsInclusiveAncestor(host, _focused))
        {
            outcome |= SetFocus(host, FocusReason.PointingDevice, scroll: false);
            host = Renode(host);
        }

        FlushPending();
        Node point;
        int offset;
        if (!CaretPositionFromPoint(p.X, p.Y, out point, out offset) || !HostOf(point).Equals(host))
        {
            MutableNode hm = _snap!.ToMutable(host);
            var dom = new HostDom(_mutable!, hm, HostIsPlain(host), IsBlockMutable, PreservesSpacesMutable);
            DomPoint end = dom.End();
            point = SnapNode(end.Node);
            offset = end.Offset;
            if (point.IsNull)
            {
                return outcome;
            }
        }

        if (s.Range is { } r && TryNodeOf(r.StartNode, out Node rs) && TryNodeOf(r.EndNode, out Node re) && SameTree(point, rs)
            && ComparePoints(point, offset, rs, r.StartOffset) >= 0 && ComparePoints(point, offset, re, r.EndOffset) <= 0)
        {
            // Dropped on the text that is being dragged: nothing moves.
            return outcome;
        }

        CollapseSelection(point, offset);
        double time = p.Time;
        string data = text.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n');
        InputOutcome edit = HostEdit("insertFromDrop", data, time, (d, sel, e) => InsertLines(d, ReplaceSelection(d, sel, e), data), ct);
        if ((edit & InputOutcome.EditChanged) != 0)
        {
            s.Inserted = true;
        }

        return outcome | edit;
    }

    private static DomPoint InsertLines(HostDom d, DomPoint at, string text)
    {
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
    }

    // HTML §6.11.5, the default action of dragend: a moved selection is deleted from its source (deleteByDrag).
    private void RemoveDraggedSelection(DragSession s, in PointerInput p, CancellationToken ct)
    {
        if (!Resolve(s.Source, out Node src))
        {
            return;
        }

        if (s.Kind == DragSourceKind.ControlSelection)
        {
            s.Outcome |= SetFocus(src, FocusReason.PointingDevice, scroll: false);
            if (Active() is { } es && _editElement.Equals(Renode(src)) && s.ControlEnd <= es.Editor.Length)
            {
                int a = s.ControlStart, b = s.ControlEnd;
                double time = p.Time;
                s.Outcome |= RunEdit(t => t.DeleteByDrag(_editHost!, a, b, time), time, ct);
            }

            return;
        }

        if (s.Kind != DragSourceKind.DocumentSelection || s.Range is not { } r || !Resolve(s.Host, out Node host))
        {
            return;
        }

        if (_focused.IsNull || !IsInclusiveAncestor(host, _focused))
        {
            s.Outcome |= SetFocus(host, FocusReason.PointingDevice, scroll: false);
        }

        if (!r.IsRegistered || !SetBaseAndExtent(r.StartNode, r.StartOffset, r.EndNode, r.EndOffset))
        {
            return;
        }

        s.Outcome |= HostEdit("deleteByDrag", null, p.Time, (d, sel, e) => d.DeleteRange(sel, e), ct);
    }
}
