using OneRender.Forms;
using OneRender.Layout;
using OneRender.Style;
using OneRender.Tree;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;
using RecursiveAI.OneHtml.Selectors;
using RecursiveAI.OneHtml.Css;

namespace OneRender.Interaction;

// Text editing in text fields and textareas (HTML §4.10.5.1, §4.10.11, §4.10.18.6; UI Events; Input Events Level 2). The page owns one
// TextEditSession per edited control (kept in the form state so it survives restyles); the focused control's session is the active one.
// Keys, pointer presses, host text input, clipboard commands and IME composition all go through the session, which calls back into
// PageEditHost to fire events and put the new text on screen.
public sealed partial class InteractivePage
{
    private TextEditSession? _edit;
    private Node _editElement;
    private PageEditHost? _editHost;
    private InputEvent _ie = null!;
    private CompositionEvent _cev = null!;
    private ClipboardEvent _clipEvent = null!;
    private InputOutcome _editOutcome;
    private CancellationToken _editToken;
    private bool _dragEdit;
    private double _dragDx, _dragDy, _dragScroll0;

    /// <summary>Where Ctrl/Cmd+C, X and V and <see cref="Copy"/>, <see cref="Cut"/> and <see cref="Paste"/> read and write text. Null (the default) makes copy do nothing and paste insert nothing.</summary>
    public ITextClipboard? Clipboard { get; set; }

    private sealed class PageEditHost(InteractivePage page) : EditHost
    {
        public override TextGeometry Geometry => page.EditGeometry();

        public override ITextClipboard? Clipboard => page.Clipboard;

        public override bool BeforeInput(string inputType, string? data, bool composing, double time)
        {
            InputEvent e = page._ie.IsDispatching ? new InputEvent("input") : page._ie;
            e.Reset("beforeinput", true, !composing, time);
            e.Detail = 0;
            e.InputType = inputType;
            e.Data = data;
            e.IsComposing = composing;
            bool proceed = page._events.Dispatch(e, page.TargetOf(page._editElement)) || composing;
            if (proceed)
            {
                // A value a listener set is shown first, so the edit goes into it, at the caret the script left.
                page._carriedOutcome |= page.DrainDomFormState(page._editToken);
            }

            return proceed;
        }

        public override void Input(string inputType, string? data, bool composing, double time)
        {
            InputEvent e = page._ie.IsDispatching ? new InputEvent("input") : page._ie;
            e.Reset("input", true, false, time);
            e.Detail = 0;
            e.InputType = inputType;
            e.Data = data;
            e.IsComposing = composing;
            if (page._page.Form.TryGetText(page._editElement, out TextEditSession? typed))
            {
                typed.NoteUserEdit();
            }

            page.PublishValue(page._editElement);
            page._events.Dispatch(e, page.TargetOf(page._editElement));
            page.OnTextEdited(page._editElement);
        }

        public override void SelectionChanged(bool select, double time)
        {
            page._editOutcome |= InputOutcome.EditChanged;
            page.SpellCaretMoved();
            if (select)
            {
                page.FireSimple("select", true, false, page._editElement, time);
            }

            page.FireSimple("selectionchange", true, false, page._editElement, time);
        }

        public override void Composition(string type, string data, double time)
        {
            CompositionEvent e = page._cev.IsDispatching ? new CompositionEvent("compositionstart") : page._cev;
            e.Reset(type, true, true, time);
            e.Detail = 0;
            e.Data = data;
            page._events.Dispatch(e, page.TargetOf(page._editElement));
        }

        public override bool ClipboardEvent(string type, double time)
        {
            return page.FireClipboard(type, page._editElement, time);
        }

        public override void Sync()
        {
            if (page._page.Form.TryGetText(page._editElement, out TextEditSession? edited))
            {
                page.ShowEmptiness(page._editElement, edited);
            }

            // The control being written is the focused one while the user edits it, but SetValue also writes controls that were never
            // focused: their session is the one the form state holds.
            if (!page._page.Form.TryGetText(page._editElement, out TextEditSession? session)
                || !page._page.ApplyTextEdit(page._editElement, session, page._editToken))
            {
                page.Rebuild(page._editToken);
            }
            else
            {
                page._hits.RebuildAfterSplice();
                page._generation++;
            }

            page._editOutcome |= InputOutcome.Relaid | InputOutcome.EditChanged;
            page.SpellSyncControl(page._editElement, create: page.Active() is not null);
        }
    }

    private void InitEditing()
    {
        _ie = new InputEvent("input");
        _cev = new CompositionEvent("compositionstart");
        _clipEvent = new ClipboardEvent("copy");
        _editHost = new PageEditHost(this);
    }

    // ------------------------------------------------------------------ sessions

    private static bool IsEditableText(Node n)
    {
        if (!n.IsElement || n.Namespace != ElementNamespace.Html)
        {
            return false;
        }

        ControlKind k = HtmlFrontEnd.Classify(n);
        return k is ControlKind.TextField or ControlKind.Password or ControlKind.TextArea;
    }

    // :placeholder-shown follows what the control holds (HTML §4.16.3), so the cascade is told when it becomes empty or stops being so.
    private void ShowEmptiness(Node control, TextEditSession s)
    {
        bool empty = s.Editor.Length == 0;
        if (empty == s.CascadeEmpty || !IsEditableText(control))
        {
            return;
        }

        s.CascadeEmpty = empty;
        s.FedCascade = true;
        LiveDocumentStyles live = EnsureLive();
        live.ApplyFormState([FormStateChange.InputValue(InSnapshot(control), s.Editor.Text.ToString())]);
        _viewStale = true;
        if (live.ChangedElementIndices.Length > 0)
        {
            int n = 0;
            AddScratch(ref n, control);
            ApplyFormChangeStyled(n, _editToken);
        }
    }

    private TextEditSession? SessionFor(Node element, bool create)
    {
        if (!IsEditableText(element))
        {
            return null;
        }

        if (_page.Form.TryGetText(element, out TextEditSession? s))
        {
            return s;
        }

        if (!create)
        {
            return null;
        }

        ControlKind kind = HtmlFrontEnd.Classify(element);
        s = new TextEditSession(kind, _options.FormTheme == Forms.FormTheme.Ios ? '\u25CF' : '\u2022');
        s.Editor.SetValue(HtmlFrontEnd.InitialValue(element, kind));
        s.Initial = s.Editor.Text.ToString();
        s.CascadeEmpty = s.Editor.Length == 0;
        s.Editor.Select(0, 0);
        s.Placeholder = HtmlFrontEnd.PlaceholderOf(element, kind);
        s.RebuildDisplay();
        _page.Form.SetText(element, s);
        return s;
    }

    private int _editColorsAt;

    // Attributes that decide what the control accepts, read when editing starts and again for each session use.
    private void ReadControlAttributes(Node element, TextEditSession s)
    {
        s.ReadOnly = FocusRules.HasAttribute(element, "readonly");
        s.Disabled = IsDisabledControl(element);
        string? type = DocumentSnapshots.Attr(element, "type");
        s.Numeric = type is not null && type.Equals("number", StringComparison.OrdinalIgnoreCase);
        string? max = DocumentSnapshots.Attr(element, "maxlength");
        s.Editor.MaxLength = !s.Numeric && max is not null && int.TryParse(max, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int m) ? m : -1;
        TextEditView v = s.View;
        v.SourceElement = element.Index;
        ReadSelectionColors(element, v);
        StyledNode n = _page.Styled.FindBySource(element.Index);
        if (!n.IsNull)
        {
            int box = _page.Boxes.PrincipalBox(n).Index;
            if (box >= 0)
            {
                ref readonly ComputedValues cv = ref _page.Boxes.Make(box).Values;
                v.LineHeight = Forms.FormMetrics.LineSpacing(_page.Options.Fonts, in cv, withGap: false);
                ColorValue r = cv.CaretColor.Resolve(cv.Color);
                v.CaretColor = cv.CaretColorAuto ? default : new Painting.PaintColor(r.R, r.G, r.B, r.A);
                Node inSnapshot = InSnapshot(element);
                v.Caret = CaretLook.Read(_live is not null ? _live.GetStyle(inSnapshot) : _view.GetStyle(inSnapshot), in cv);
            }
        }
    }

    // CSS Pseudo-Elements 4 §3 (highlight pseudo-elements): the colors of the control's `::selection`. Without a rule the highlight is the
    // browser default (or what the host put on the view); a rule that sets only `color` keeps the background, and one that sets only the
    // background keeps the text color.
    private void ReadSelectionColors(Node element, TextEditView v)
    {
        Node inSnapshot = InSnapshot(element);
        ComputedStyle? selection = _live is not null ? _live.GetPseudoStyle(inSnapshot, PseudoElementKind.Selection) : _view.GetPseudoStyle(inSnapshot, PseudoElementKind.Selection);
        if (selection is null)
        {
            // Without a rule the selected glyphs are white on the highlight, as in browsers.
            v.SelectionForeground = new Painting.PaintColor(1f, 1f, 1f, 1f);
            return;
        }

        v.SelectionForeground = default;
        if (selection.GetValue("background-color") is { IsInitial: false })
        {
            (double r, double g, double b, double a) = selection.BackgroundColor.Resolve(selection.Color).ToSrgb();
            v.SelectionBackground = new Painting.PaintColor((float)r, (float)g, (float)b, (float)a);
        }

        ComputedStyle own = _live is not null ? _live.GetStyle(inSnapshot) : _view.GetStyle(inSnapshot);
        if (!selection.Color.Equals(own.Color))
        {
            (double r, double g, double b, double a) = selection.Color.ToSrgb();
            v.SelectionForeground = new Painting.PaintColor((float)r, (float)g, (float)b, (float)a);
        }
    }

    private TextEditSession? Active()
    {
        if (_edit is null || _focused.IsNull || !_focused.Equals(_editElement))
        {
            return null;
        }

        return _edit;
    }

    // HTML §15.5.1: a single-line field scrolls horizontally so the caret stays inside its content box. The window is kept on the view, and
    // brought up to date here as well as at paint time, so a layout query made before the next paint sees the scroll the user sees.
    private void SyncFieldScroll(TextEditSession s)
    {
        if (s.Multiline)
        {
            return;
        }

        StyledNode control = _page.Styled.FindBySource(_editElement.Index);
        if (control.IsNull)
        {
            return;
        }

        TextGeometry g = EditGeometry();
        if (!g.IsValid || !g.TryContentRect(out Rect content))
        {
            return;
        }

        if (!g.TryCaret(s.View.CaretOffset, out double cx, out _, out _) || !g.TryCaret(s.Display.Length, out double endX, out _, out _))
        {
            return;
        }

        double local = cx - content.X, total = endX - content.X, w = content.Width, sx = s.View.ScrollX;
        if (local - sx > w + 1)
        {
            sx = Math.Ceiling(local - w - 1);
        }

        if (local < sx)
        {
            sx = local;
        }

        s.View.ScrollX = Math.Clamp(sx, 0, Math.Max(0, Math.Ceiling(total - w - 1)));
    }

    // The scroll offset of the field being edited, for <c>scrollLeft</c>; negative when the node is not the field being edited.
    internal double EditScrollLeft(Node element)
    {
        TextEditSession? s = Active();
        if (s is null || s.Multiline || !_editElement.Equals(element))
        {
            return -1;
        }

        SyncFieldScroll(s);
        return s.View.ScrollX;
    }

    private void BeginEditing(Node target, FocusReason reason, double time)
    {
        TextEditSession? s = SessionFor(target, create: true);
        if (s is null)
        {
            return;
        }

        _edit = s;
        _editElement = target;
        ReadControlAttributes(target, s);
        s.ValueAtFocus = s.Editor.Text.ToString();
        if (reason == FocusReason.Keyboard && !s.Multiline)
        {
            s.Editor.Select(0, s.Editor.Length);
        }

        s.Touch(time);
        s.UpdateView(time);
        _page.Form.ActiveView = s.View;
        SpellFocusChanged();
    }

    private void EndEditing(Node old, double time)
    {
        if (_edit is null || !old.Equals(_editElement))
        {
            return;
        }

        TextEditSession s = _edit;
        if (s.Composing)
        {
            _editToken = default;
            s.CompositionConfirm(_editHost!, time);
        }

        FireChangeIfNeeded(s, time);
        _page.Form.ActiveView = null;
        s.View.CaretVisible = false;
        _edit = null;
        _editElement = default;
        _dragEdit = false;
        SpellCaretMoved();
    }

    private void FireChangeIfNeeded(TextEditSession s, double time)
    {
        if (s.ValueAtFocus is null || s.Editor.Text.SequenceEqual(s.ValueAtFocus))
        {
            return;
        }

        s.ValueAtFocus = s.Editor.Text.ToString();
        FireSimple("change", true, false, _editElement, time);
    }

    private TextGeometry EditGeometry()
    {
        StyledNode control = _page.Styled.FindBySource(_editElement.Index);
        if (control.IsNull || _edit is null)
        {
            return default;
        }

        return new TextGeometry(_page.Fragments, control, TextControls.ValueNode(control), _edit.View.LineHeight, _edit.Multiline);
    }

    // ------------------------------------------------------------------ public API

    /// <summary>The value of a text field or textarea now: what the user typed, else the <c>value</c> attribute (or the textarea's text).</summary>
    /// <param name="control">An <c>input</c> (text, password, email, number, search, url, tel) or <c>textarea</c>.</param>
    /// <returns>The value, with line breaks as <c>\n</c>; empty for anything else, and for a number field whose text is not a number (<c>1e</c>,
    /// <c>-</c>): the field keeps showing the text and reports <c>badInput</c> (HTML §4.10.5.1.12).</returns>
    public string GetValue(Node control) => SanitizedNumber(control, TextOf(control));

    // A number field's value is its text only while that is a valid floating-point number.
    private static string SanitizedNumber(Node control, string text) =>
        text.Length > 0 && !control.IsNull && IsNumberInput(control) && !Forms.FormValues.TryParseNumber(text, out _) ? string.Empty : text;

    // The value as the field holds it, a number that is not one yet included.
    private string TextOf(Node control)
    {
        if (TryGetPickerValue(control, out string pickerValue))
        {
            return pickerValue;
        }

        TextEditSession? s = SessionFor(control, create: false);
        if (s is not null)
        {
            // HTML §4.10.5: while an IME composes, the field's value already holds the preedit text.
            return s.Composing ? s.Display.ToString() : s.Editor.Text.ToString();
        }

        return IsEditableText(control) ? HtmlFrontEnd.InitialValue(control, HtmlFrontEnd.Classify(control)) : string.Empty;
    }

    /// <summary>
    /// The value of a text field or textarea without the preedit of an IME composition in progress: the text that is committed. Outside a
    /// composition it equals <see cref="GetValue"/>.
    /// </summary>
    /// <param name="control">A text field or textarea.</param>
    /// <returns>The committed value; empty for anything else. A password field gives its text, not bullets.</returns>
    public string GetCommittedValue(Node control)
    {
        TextEditSession? s = SessionFor(control, create: false);
        return s is not null ? SanitizedNumber(control, s.Editor.Text.ToString()) : GetValue(control);
    }

    /// <summary>Where the preedit of an IME composition sits inside the string <see cref="GetValue"/> returns.</summary>
    /// <param name="control">A text field or textarea.</param>
    /// <param name="start">The UTF-16 offset of the preedit's first character in the displayed value.</param>
    /// <param name="length">The preedit's length in UTF-16 units; 0 for an empty preedit.</param>
    /// <returns>False, with both 0, when no composition is in progress in the control.</returns>
    public bool TryGetPreeditRange(Node control, out int start, out int length)
    {
        TextEditSession? s = SessionFor(control, create: false);
        if (s is { Composing: true })
        {
            start = s.ReplaceStart;
            length = s.PreeditLength;
            return true;
        }

        start = length = 0;
        return false;
    }

    /// <summary>
    /// Sets the value of a text control as a script does: no events, the undo history is dropped, the caret goes to the end. A composition in
    /// progress is canceled, since the text it was editing is replaced, unless <paramref name="value"/> is exactly the displayed value
    /// <see cref="GetValue"/> returns during it: a host that writes back what it read changes nothing, so the preedit never becomes committed text.
    /// </summary>
    /// <param name="control">A text field or textarea.</param>
    /// <param name="value">The new value. As for a script's value, <c>maxlength</c> does not cut it: it limits typing.</param>
    /// <param name="cancellationToken">Cancels the relayout.</param>
    /// <returns>What changed on the page.</returns>
    public InputOutcome SetValue(Node control, string value, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (TrySetPickerValue(control, value, cancellationToken, out InputOutcome pickerOutcome))
        {
            return pickerOutcome;
        }

        TextEditSession? s = SessionFor(control, create: true);
        if (s is null)
        {
            return InputOutcome.None;
        }

        if (s.Composing && s.Display.SequenceEqual(value))
        {
            return InputOutcome.None;
        }

        Node saved = _editElement;
        _editElement = control;
        _editToken = cancellationToken;
        _editOutcome = InputOutcome.None;
        ReadControlAttributes(control, s);
        s.CancelComposition(_editHost!, _lastTime);
        bool untouched = s.ValueAtFocus is not null && s.Editor.Text.SequenceEqual(s.ValueAtFocus);
        s.Editor.SetValue(s.Multiline ? value.Replace("\r\n", "\n", StringComparison.Ordinal).Replace('\r', '\n') : value.Replace("\r", string.Empty, StringComparison.Ordinal).Replace("\n", string.Empty, StringComparison.Ordinal));
        if (s.Numeric && s.Editor.Length > 0 && !Forms.FormValues.TryParseNumber(s.Editor.Text.ToString(), out _))
        {
            // HTML §4.10.5.1.12: the value sanitization algorithm empties text that is not a valid floating-point number.
            s.Editor.SetValue(string.Empty);
        }

        s.RebuildDisplay();
        if (_mutable is not null && _bridge.ToMutable(control) is { IsNull: false } m)
        {
            // A host that mirrors a script's value passes what the document holds already, which may be longer than the control shows.
            if (!string.Equals(m.Value, value, StringComparison.Ordinal))
            {
                WriteValue(m, s);
            }
            else
            {
                // A script's value: a control the user has not edited fires no change event for it later.
                s.DocumentValue = m.ValueIsDirty ? m.Value : null;
                if (untouched)
                {
                    s.ValueAtFocus = s.Editor.Text.ToString();
                }
            }
        }

        _editHost!.Sync();
        s.UpdateView(_lastTime);
        _editElement = saved;
        return _editOutcome;
    }

    /// <summary>The selection of a text control as <c>selectionStart</c> and <c>selectionEnd</c> report it (UTF-16 offsets into the value).</summary>
    /// <param name="control">A text field or textarea.</param>
    /// <param name="start">The smaller offset.</param>
    /// <param name="end">The larger offset.</param>
    /// <returns>False when the control is not a text control.</returns>
    public bool GetSelection(Node control, out int start, out int end)
    {
        TextEditSession? s = SessionFor(control, create: false);
        start = end = 0;
        if (s is null)
        {
            return IsEditableText(control);
        }

        if (s.Composing)
        {
            // The caret sits inside the preedit (UI Events §5.7), which the value already contains.
            start = end = s.ReplaceStart + s.PreeditCaret;
            return true;
        }

        start = s.Editor.Start;
        end = s.Editor.End;
        return true;
    }

    /// <summary>
    /// Sets the selection of a text control as <c>setSelectionRange</c> does: no focus change, and a bubbling <c>select</c> event at the control when
    /// the selection or its direction changed (HTML "set the selection range"; the event fires at once, not from a queued task). Offsets are clamped.
    /// </summary>
    /// <param name="control">A text field or textarea.</param>
    /// <param name="start">The anchor offset.</param>
    /// <param name="end">The focus offset (before the anchor selects backward).</param>
    /// <returns>What changed on the page.</returns>
    public InputOutcome SetSelection(Node control, int start, int end) => SetSelection(control, start, end, fireSelectEvent: true);

    /// <summary>
    /// <see cref="SetSelection(Node, int, int)"/> for a host that fires the <c>select</c> event itself, for example from a queued task.
    /// </summary>
    /// <param name="control">A text field or textarea.</param>
    /// <param name="start">The anchor offset.</param>
    /// <param name="end">The focus offset (before the anchor selects backward).</param>
    /// <param name="fireSelectEvent">False to change the selection without firing <c>select</c>.</param>
    /// <returns>What changed on the page.</returns>
    public InputOutcome SetSelection(Node control, int start, int end, bool fireSelectEvent)
    {
        TextEditSession? s = SessionFor(control, create: true);
        if (s is null)
        {
            return InputOutcome.None;
        }

        int anchor = s.Editor.Anchor, focus = s.Editor.Focus;
        s.Editor.Select(start, end);
        s.UpdateView(_lastTime);
        s.View.KeepScroll = true;
        bool changed = anchor != s.Editor.Anchor || focus != s.Editor.Focus;
        InputOutcome outcome = control.Equals(_editElement) ? InputOutcome.EditChanged : InputOutcome.None;
        if (changed && fireSelectEvent)
        {
            FireSimple("select", true, false, control, _lastTime);
            outcome |= FlushStates(default);
        }

        return outcome;
    }

    /// <summary>The text of the focused control's selection; empty for a password field or an empty selection.</summary>
    /// <returns>The selected text.</returns>
    public string GetSelectedText() => Active()?.SelectedText() ?? string.Empty;

    /// <summary>The caret's rectangle in viewport CSS px.</summary>
    /// <param name="rect">The caret; one pixel wide.</param>
    /// <returns>False when no text control has focus or the caret is not laid out.</returns>
    public bool TryGetCaretRect(out Rect rect) => TryEditRect(composition: false, out rect);

    /// <summary>
    /// The rectangle of the IME preedit (or of the caret when no composition is in progress) in viewport CSS px, so the host can place
    /// its candidate window next to it.
    /// </summary>
    /// <param name="rect">The rectangle.</param>
    /// <returns>False when no text control has focus or the text is not laid out.</returns>
    public bool TryGetCompositionRect(out Rect rect) => TryEditRect(composition: true, out rect);

    private bool TryEditRect(bool composition, out Rect rect)
    {
        rect = default;
        TextEditSession? s = Active();
        if (s is null)
        {
            return TryHostCaretRect(composition, out rect);
        }

        if (!s.TryGetCompositionRect(_editHost!, out double x, out double y, out double w, out double h))
        {
            return false;
        }

        StyledNode control = _page.Styled.FindBySource(_editElement.Index);
        Fragment frag = _page.Fragments.FragmentOf(_page.Boxes.PrincipalBox(control));
        if (frag.IsNull)
        {
            return false;
        }

        SyncFieldScroll(s);
        double sx = s.Multiline ? 0 : s.View.ScrollX, sy = 0;
        if (s.Multiline)
        {
            (sx, sy) = _page.Scroll.GetOffset(_page.Fragments, _page.Boxes.PrincipalBox(control));
        }

        Rect v = _hits.ToViewport(frag, new Rect(x - sx, y - sy, composition ? w : 1, h));
        rect = v;
        return true;
    }

    /// <summary>Inserts text typed or produced by the host at the selection of the focused control, as one <c>insertText</c> edit (the engine also does this for printable keys).</summary>
    /// <param name="text">The text.</param>
    /// <param name="time">The host's time in milliseconds.</param>
    /// <param name="cancellationToken">Cancels the relayout.</param>
    /// <returns>What changed on the page.</returns>
    public InputOutcome InsertText(string text, double time = 0, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(text);
        FlushPending();
        if (_focused.IsNull && FocusedFrame() is { } frame)
        {
            return FromFrame(frame.InsertText(text, time, cancellationToken));
        }

        if (_suppressText)
        {
            _suppressText = false;
            return InputOutcome.DefaultPrevented;
        }

        if (Active() is null && TryHostContext(out _))
        {
            return HostInsertText(text, "insertText", time, cancellationToken);
        }

        return RunEdit(s => s.Insert(_editHost!, text, "insertText", text, TextEditor.EditKind.Typing, time), time, cancellationToken);
    }

    /// <summary>Copies the selection of the focused control to <see cref="Clipboard"/> (fires <c>copy</c>).</summary>
    /// <returns>What changed on the page.</returns>
    public InputOutcome Copy() => Active() is null && TryHostContext(out _) ? HostCopy(false, _lastTime, default) : RunEdit(s => { s.Copy(_editHost!, false, _lastTime); return true; }, _lastTime, default);

    /// <summary>Moves the selection of the focused control to <see cref="Clipboard"/> (fires <c>cut</c>, then edits).</summary>
    /// <returns>What changed on the page.</returns>
    public InputOutcome Cut() => Active() is null && TryHostContext(out _) ? HostCopy(true, _lastTime, default) : RunEdit(s => { s.Copy(_editHost!, true, _lastTime); return true; }, _lastTime, default);

    /// <summary>Inserts the text of <see cref="Clipboard"/> at the selection of the focused control (fires <c>paste</c>, then edits).</summary>
    /// <returns>What changed on the page.</returns>
    public InputOutcome Paste() => Active() is null && TryHostContext(out _) ? HostPaste(_lastTime, default) : RunEdit(s => { s.Paste(_editHost!, _lastTime); return true; }, _lastTime, default);

    /// <summary>Undoes the last edit of the focused control, or of the editing host that holds the selection. See <see cref="CanUndo"/>.</summary>
    /// <returns>What changed on the page.</returns>
    public InputOutcome Undo() => Active() is null && TryHostContext(out _) ? HostHistoryStep(false, _lastTime, default) : RunEdit(s => s.Undo(_editHost!, _lastTime), _lastTime, default);

    /// <summary>Redoes the edit that <see cref="Undo"/> took back. See <see cref="CanRedo"/>.</summary>
    /// <returns>What changed on the page.</returns>
    public InputOutcome Redo() => Active() is null && TryHostContext(out _) ? HostHistoryStep(true, _lastTime, default) : RunEdit(s => s.Redo(_editHost!, _lastTime), _lastTime, default);

    /// <summary>Selects all the text of the focused control.</summary>
    /// <returns>What changed on the page.</returns>
    public InputOutcome SelectAll() => Active() is null && TryHostContext(out HostCtx hc) ? SelectAllInHost(hc) : RunEdit(s => { s.SetSelection(_editHost!, 0, s.Editor.Length, true, _lastTime); return true; }, _lastTime, default);

    /// <summary>Starts an IME composition at the selection of the focused control (fires <c>compositionstart</c>). <see cref="CompositionUpdate"/> starts one by itself when needed.</summary>
    /// <param name="time">The host's time in milliseconds.</param>
    /// <returns>What changed on the page.</returns>
    public InputOutcome CompositionStart(double time = 0) => Active() is null && TryHostContext(out _) ? HostCompositionStart(time) : RunEdit(s => { s.CompositionBegin(_editHost!, time); return true; }, time, default);

    /// <summary>
    /// Replaces the preedit text of the composition in progress. It is shown in place, underlined, and <see cref="GetValue"/> includes it while
    /// the composition lasts (UI Events §5.7, as in Chrome); <see cref="CompositionEnd"/> replaces it with the committed text. Events: <c>beforeinput</c>, <c>compositionupdate</c>, <c>input</c> (all <c>insertCompositionText</c>).
    /// </summary>
    /// <param name="preedit">The preedit text (cut to the control's <c>maxlength</c>).</param>
    /// <param name="caret">The caret inside the preedit, or -1 for its end.</param>
    /// <param name="targetStart">Start of the clause the IME is converting (drawn with a thicker underline), or -1 for none.</param>
    /// <param name="targetEnd">End of that clause.</param>
    /// <param name="time">The host's time in milliseconds.</param>
    /// <param name="cancellationToken">Cancels the relayout.</param>
    /// <returns>What changed on the page.</returns>
    public InputOutcome CompositionUpdate(string preedit, int caret = -1, int targetStart = -1, int targetEnd = -1, double time = 0, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(preedit);
        if (Active() is null && (_hostComposing || TryHostContext(out _)))
        {
            return HostCompositionUpdate(preedit, caret, time, cancellationToken);
        }

        return RunEdit(s => s.CompositionUpdate(_editHost!, preedit, caret, targetStart, targetEnd, time), time, cancellationToken);
    }

    /// <summary>Ends the composition: <paramref name="committed"/> replaces the preedit in the value, or an empty string cancels it. Fires <c>compositionend</c> last.</summary>
    /// <param name="committed">The final text, or empty to cancel.</param>
    /// <param name="time">The host's time in milliseconds.</param>
    /// <param name="cancellationToken">Cancels the relayout.</param>
    /// <returns>What changed on the page.</returns>
    public InputOutcome CompositionEnd(string committed, double time = 0, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(committed);
        if (Active() is null && _hostComposing)
        {
            return HostCompositionEnd(committed, time, cancellationToken);
        }

        return RunEdit(s => s.CompositionFinish(_editHost!, committed, time), time, cancellationToken);
    }

    /// <summary>True while an IME composition is in progress in the focused control.</summary>
    public bool IsComposing => Active()?.Composing ?? _hostComposing;

    /// <summary>True while an IME composition is in progress in <paramref name="control"/>, focused or not.</summary>
    /// <param name="control">A text field or textarea.</param>
    /// <returns>False for any other node.</returns>
    public bool IsComposingIn(Node control) => SessionFor(control, create: false)?.Composing ?? false;

    private InputOutcome RunEdit(Func<TextEditSession, bool> action, double time, CancellationToken ct)
    {
        TextEditSession? s = Active();
        if (s is null)
        {
            return InputOutcome.None;
        }

        _lastTime = Math.Max(_lastTime, time);
        _editToken = ct;
        _editOutcome = InputOutcome.None;
        action(s);
        RevealCaret(s);
        return _editOutcome | FlushStates(ct);
    }

    // A textarea scrolls to keep the caret in view (a single-line field does it while painting, see Painter.Editing).
    // A page key scrolls by its own rule (TextEditSession.PageTarget); every other key just keeps the caret in view.
    private void ScrollAfterKey(TextEditSession s)
    {
        switch (s.TakePageScroll())
        {
            case TextEditSession.PageScrollKind.AlignCaretTop:
                RevealCaret(s, alignTop: true);
                break;
            case TextEditSession.PageScrollKind.By:
                ScrollControlBy(s.PageScrollDelta);
                break;
            default:
                RevealCaret(s);
                break;
        }
    }

    private void ScrollControlBy(double dy)
    {
        StyledNode control = _page.Styled.FindBySource(_editElement.Index);
        Box box = _page.Boxes.PrincipalBox(control);
        if (box.IsNull)
        {
            return;
        }

        (double ox, double oy) = _page.Scroll.GetOffset(_page.Fragments, box);
        _page.Scroll.SetOffset(box, ox, Math.Max(0, oy + dy));
        (double nx, double ny) = _page.Scroll.GetOffset(_page.Fragments, box);
        _ = nx;
        if (Math.Abs(ny - oy) > 0.001)
        {
            _editOutcome |= InputOutcome.Scrolled | InputOutcome.EditChanged;
            FireScroll(_editElement);
            FireScrollEnd(_editElement);
        }
    }

    private void RevealCaret(TextEditSession s, bool alignTop = false)
    {
        if (!s.Multiline)
        {
            // A single-line field scrolls the moment the caret moves, not at the next paint, so a click or a query between sees the scroll.
            TextGeometry line = EditGeometry();
            if (line.IsValid)
            {
                s.View.FollowCaret(line, s.Editor.Length);
            }

            return;
        }

        TextGeometry g = EditGeometry();
        StyledNode control = _page.Styled.FindBySource(_editElement.Index);
        Box box = _page.Boxes.PrincipalBox(control);
        if (!g.IsValid || box.IsNull || !g.TryClientRect(out Rect client) || !g.TryCaret(s.View.CaretOffset, out double x, out double y, out double h))
        {
            return;
        }

        (double ox, double oy) = _page.Scroll.GetOffset(_page.Fragments, box);
        double ny = oy;
        if (alignTop)
        {
            // The caret line's top at the top of the padding box, which is where Chrome's page keys leave it.
            ny = y - client.Y;
        }
        else if (y < client.Y + oy)
        {
            ny = y - client.Y;
        }
        else if (y + h > client.Y + oy + client.Height)
        {
            ny = y + h - client.Y - client.Height;
        }

        _ = x;
        if (Math.Abs(ny - oy) > 0.001)
        {
            _page.Scroll.SetOffset(box, ox, Math.Max(0, ny));
            _editOutcome |= InputOutcome.Scrolled | InputOutcome.EditChanged;

            // A caret kept in view scrolls the control, which is a scroll like any other (CSSOM View: scroll events at the element).
            FireScroll(_editElement);
            FireScrollEnd(_editElement);
        }
    }

    private InputOutcome TickCaret(double now)
    {
        TextEditSession? s = Active();
        if (s is null)
        {
            return TickHostCaret(now);
        }

        return s.UpdateBlink(now) ? InputOutcome.EditChanged : InputOutcome.None;
    }

    /// <summary>The host time at which the caret next turns on or off, or +infinity when no text control has focus. A host that redraws only on demand can sleep until then, then call <see cref="Advance"/>.</summary>
    /// <param name="now">The host's current time in milliseconds.</param>
    /// <returns>The time of the next blink phase change.</returns>
    public double NextCaretBlinkTime(double now) => Active() is { } s ? s.NextBlinkTime(now) : HostCaretActive ? NextHostBlinkTime(now) : double.PositiveInfinity;

    /// <summary>
    /// Shows the caret of the focused text field or editing host and starts its blink again, as a key press does, and does nothing else: no
    /// event is dispatched, nothing is laid out, and selection and scroll positions stay. The blink starts from the latest host time the page was
    /// given, by <see cref="Advance"/> or with input, so a host that has been idle calls <see cref="Advance"/> first.
    /// <see cref="IsCaretVisible"/>, <see cref="NextCaretBlinkTime"/> and <see cref="VisualVersion"/> follow at once; repaint to draw it.
    /// Without a focused field that has a caret it does nothing; a focused field inside a frame belongs to the frame's page. A read-only
    /// field and a selection that is not collapsed keep showing no caret. Allocates nothing.
    /// </summary>
    public void RestartCaretBlink()
    {
        if (Active() is { } s)
        {
            s.Touch(_lastTime);
            s.UpdateBlink(_lastTime);
        }
        else if (HostCaretActive)
        {
            _hostActivity = _lastTime;
            _hostVisible = true;
            _page.Form.HostView!.CaretVisible = true;
        }
    }

    /// <summary>
    /// Whether the caret of the focused text control is drawn right now: it is on after focus, a caret move or an edit and then blinks with
    /// a 500 ms half period as <see cref="Advance"/> moves host time. False when no text control has focus, when a selection is
    /// not collapsed, and during the off phase. Allocates nothing.
    /// </summary>
    public bool IsCaretVisible => Active() is { } s ? s.View.CaretVisible : HostCaretActive && _hostVisible;

    // ------------------------------------------------------------------ keys and pointer

    private bool TryEditKey(in KeyInput input, CancellationToken ct, out InputOutcome outcome)
    {
        outcome = InputOutcome.None;
        TextEditSession? s = Active();
        if (s is null || !input.Down)
        {
            return false;
        }

        if (BeforeSelectionStart is not null && !s.Composing && (input.Modifiers & (KeyModifiers.Control | KeyModifiers.Meta)) != 0
            && (input.Modifiers & KeyModifiers.Alt) == 0 && input.ShortcutKey is "a" or "A")
        {
            // Ctrl+A is the one way input in a text field asks before selecting; a press or a drag there does not.
            if (!MaySelectionStart(_editElement, 0) || (s = Active()) is null)
            {
                return true;
            }
        }

        _editToken = ct;
        _editOutcome = InputOutcome.None;
        ReadControlAttributes(_editElement, s);
        bool handled = s.HandleKey(_editHost!, in input);
        if (!handled && input.Key == "Enter" && !s.Multiline)
        {
            handled = true;

            // Input Events 2 §5: Enter in a single-line field is an insertLineBreak request, which the field does not act on; a listener that
            // cancels it also stops the change event and the implicit submission (HTML §4.10.21.2). Chrome's order, probed: beforeinput, change,
            // submit, and no beforeinput in a read-only field.
            if (FocusRules.HasAttribute(_editElement, "readonly") || _editHost!.BeforeInput("insertLineBreak", null, false, input.Time))
            {
                FireChangeIfNeeded(s, input.Time);
                outcome |= _edit is null ? InputOutcome.None : ImplicitSubmit(input.Time, input.Modifiers, ct);
            }
        }

        if (handled)
        {
            ScrollAfterKey(s);

            // A key the field acted on restarts the blink even when it changed nothing (Backspace at the start, Delete at the end):
            // the caret is drawn solid again, as after any edit.
            s.Touch(input.Time);
            if (s.UpdateBlink(input.Time))
            {
                _editOutcome |= InputOutcome.EditChanged;
            }
        }

        outcome |= _editOutcome;
        return handled;
    }

    // HTML §4.10.21.2 implicit submission: Enter in a text field presses the form's default button. A form with no submit button is
    // submitted from the form element itself, with no submitter, when at most one of its fields blocks that.
    private InputOutcome ImplicitSubmit(double time, KeyModifiers modifiers, CancellationToken ct)
    {
        Node form = FormOwner(_editElement);
        if (form.IsNull)
        {
            return InputOutcome.None;
        }

        Node button = DefaultButton(form, out int blocking);
        if (!button.IsNull)
        {
            return IsDisabledControl(button) ? InputOutcome.None : Activate(button, time, modifiers);
        }

        return blocking > 1 ? InputOutcome.None : SubmitFromForm(form, time, ct);
    }

    // Controls that are not text fields press the default button on Enter and do nothing in a form without one, as Chrome does.
    private InputOutcome PressDefaultButton(Node control, double time, KeyModifiers modifiers)
    {
        Node form = FormOwner(control);
        Node button = form.IsNull ? default : DefaultButton(form, out _);
        return button.IsNull || IsDisabledControl(button) ? InputOutcome.None : Activate(button, time, modifiers);
    }

    private static bool PressesDefaultButtonOnEnter(Node n)
    {
        if (n.IsNull || IsDisabledControl(n))
        {
            return false;
        }

        if (IsCheckable(n) || IsRange(n) || (FocusRules.IsHtml(n, "select") && IsMultipleOrList(n)))
        {
            return true;
        }

        return FocusRules.IsHtml(n, "input") && FocusRules.TryGetAttribute(n, "type", out ReadOnlySpan<char> t) && TemporalValues.TypeOf(t) != TemporalType.None;
    }

    // The first submit button in tree order whose form owner is the form, which may stand outside it (the form attribute). When there
    // is none, the number of the form's fields that block implicit submission: the inputs that take typed text, a date or a number.
    private Node DefaultButton(Node form, out int blocking)
    {
        blocking = 0;
        Node root = form;
        while (!root.Parent.IsNull)
        {
            root = root.Parent;
        }

        foreach (Node n in root.Descendants)
        {
            if (!n.IsElement || _page.IsRemoved(n))
            {
                continue;
            }

            bool submit = IsSubmitter(n);
            if ((submit || (FocusRules.IsHtml(n, "input") && FocusRules.IsTextEntry(n))) && FormOwner(n).Equals(form))
            {
                if (submit)
                {
                    return n;
                }

                blocking++;
            }
        }

        return default;
    }

    // HTML §4.10.21.3 "submit" with the form as its own submitter, the steps requestSubmit() takes: validation, a submit event with
    // no submitter, then the entry list or the dialog.
    private InputOutcome SubmitFromForm(Node form, double time, CancellationToken ct)
    {
        MutableNode target = _bridge.ToMutable(form);
        if (target.IsNull || !target.IsConnected)
        {
            return InputOutcome.None;
        }

        _dcOutcome = InputOutcome.None;
        _dcToken = ct;
        InputOutcome outcome = InputOutcome.None;
        if (ValidateBeforeSubmit(target, default))
        {
            var submit = new SubmitEvent(default) { IsTrusted = true, TimeStamp = time };
            if (!_events.Dispatch(submit, TargetOf(_bridge.ToNode(target))))
            {
                outcome = InputOutcome.DefaultPrevented;
            }
            else if (target.IsConnected)
            {
                SubmitEntries(target, default);
            }
        }

        outcome |= _dcOutcome;
        _dcOutcome = InputOutcome.None;
        return outcome;
    }

    private bool EditDocPoint(in PointerInput p, out double x, out double y)
    {
        x = y = 0;
        if (!_hits.HitTest(p.X, p.Y, out HitResult hit) || hit.Fragment.IsNull)
        {
            return false;
        }

        (double ox, double oy) = _page.Fragments.AbsoluteOrigin(hit.Fragment);
        x = ox + hit.LocalX + (_edit!.Multiline ? 0 : _edit.View.ScrollX);
        y = oy + hit.LocalY + OwnBoxScrollY(hit.Fragment, _editElement);
        return true;
    }

    // A point on the control's own box (its padding, or the empty space below the last line) is local to the unscrolled box, while a point on
    // its text is already in the text's scrolled space; the first needs the control's vertical scroll added to land in the same space.
    private double OwnBoxScrollY(Fragment hit, Node control)
    {
        if (_edit is null || !_edit.Multiline)
        {
            return 0;
        }

        StyledNode styled = _page.Styled.FindBySource(control.Index);
        Box box = styled.IsNull ? default : _page.Boxes.PrincipalBox(styled);
        if (box.IsNull || _page.Fragments.FragmentOf(box).Index != hit.Index)
        {
            return 0;
        }

        return _page.Scroll.GetOffset(_page.Fragments, box).Y;
    }

    private InputOutcome EditPointerDown(Node target, in PointerInput p, CancellationToken ct)
    {
        TextEditSession? s = Active();
        if (s is null || p.Button != 0 || !IsInclusiveAncestor(_editElement, target) || !EditDocPoint(in p, out double x, out double y))
        {
            return InputOutcome.None;
        }

        _editToken = ct;
        _editOutcome = InputOutcome.None;
        _lastTime = p.Time;
        s.PointerDown(_editHost!, x, y, _clickCount, (p.Modifiers & KeyModifiers.Shift) != 0, p.Time);
        _dragEdit = true;
        _dragDx = x - p.X;
        _dragDy = y - p.Y;
        _dragScroll0 = s.Multiline ? 0 : s.View.ScrollX;
        _editOutcome |= InputOutcome.EditChanged;

        // A click never scrolls the control: the caret lands under the pointer, which is already in view. Only a drag past an edge does.
        return _editOutcome;
    }

    private InputOutcome EditPointerDrag(in PointerInput p)
    {
        TextEditSession? s = Active();
        if (s is null || !_dragEdit)
        {
            _dragEdit = false;
            return InputOutcome.None;
        }

        if (p.Action != PointerAction.Move)
        {
            _dragEdit = false;
            return InputOutcome.None;
        }

        _editOutcome = InputOutcome.None;
        double scroll = s.Multiline ? 0 : s.View.ScrollX - _dragScroll0;
        s.PointerDrag(_editHost!, p.X + _dragDx + scroll, p.Y + _dragDy, p.Time);
        RevealCaret(s);
        return _editOutcome;
    }
}
