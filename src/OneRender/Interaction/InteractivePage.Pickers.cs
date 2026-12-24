using OneRender.Forms;
using OneRender.Layout;
using OneRender.Tree;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Events;
using RecursiveAI.OneHtml.Selectors;

namespace OneRender.Interaction;

// Date and time inputs, color and file inputs, datalist suggestions and the popups that pick a value (HTML §4.10.5.1.7 to §4.10.5.1.18, §4.10.8).
// A popup is part of the page while it is open: the front end builds it into the control's subtree (in the top layer, like an open drop-down), so
// it is painted, hit-tested and read through the same fragment tree as everything else. Judging it is by :open, the value and the events.
public sealed partial class InteractivePage
{
    private bool _focusBackward;

    /// <summary>
    /// What the page asks of its host for form controls that need the operating system: the file chooser of <c>input type=file</c>, and optionally
    /// a native color or date picker. Null (the default): choosing files is unavailable and the page shows its own color and date popups.
    /// </summary>
    public IFormHost? FormHost { get; set; }

    /// <summary>
    /// The kind of host request that last found no host to take it (a click on a file input while <see cref="FormHost"/> is null or declined it), or
    /// <see cref="HostRequestKind.None"/>. The same call also returns <see cref="InputOutcome.HostUnavailable"/>.
    /// </summary>
    public HostRequestKind UnavailableRequest { get; private set; }

    // ------------------------------------------------------------------ values of the controls this file owns

    private static bool IsFileInput(Node n) => FocusRules.IsHtml(n, "input") && TypeOf(n) == "file";

    private static bool IsColorInput(Node n) => FocusRules.IsHtml(n, "input") && TypeOf(n) == "color";

    private static bool IsNumberInput(Node n) => FocusRules.IsHtml(n, "input") && TypeOf(n) == "number";

    private TemporalEditor? TemporalFor(Node input, bool create)
    {
        TemporalType t = TemporalInputs.TypeOf(input);
        if (t == TemporalType.None)
        {
            return null;
        }

        if (_page.Form.TryGetTemporal(input, out TemporalEditor? ed))
        {
            Node cur = DocumentSnapshots.Current(input);
            ed.Min = cur.GetAttribute("min");
            ed.Max = cur.GetAttribute("max");
            return ed;
        }

        if (!create)
        {
            return null;
        }

        ed = TemporalInputs.NewEditor(input, t, TemporalInputs.AttributeValue(input, t));
        _page.Form.SetTemporal(input, ed);
        return ed;
    }

    private string TemporalValueOf(Node input)
    {
        TemporalEditor? ed = TemporalFor(input, create: false);
        return ed is not null ? ed.Value : TemporalInputs.AttributeValue(input, TemporalInputs.TypeOf(input));
    }

    // A new editor for a value given from outside: the seconds and millisecond fields of a time follow the value. The field being edited stays.
    private TemporalEditor ReplaceTemporal(Node input, TemporalType type, string value)
    {
        TemporalEditor ed = TemporalInputs.NewEditor(input, type, value);
        if (_page.Form.TryGetTemporal(input, out TemporalEditor? old))
        {
            ed.Active = Math.Min(old.Active, ed.FieldCount - 1);
        }

        _page.Form.SetTemporal(input, ed);
        return ed;
    }

    private bool TemporalIsBad(Node input) => TemporalFor(input, create: false) is { IsBad: true };

    private string ColorValueOf(Node input) => _page.Form.TryGetColor(input, out string v) ? v : ColorValues.Sanitize(DocumentSnapshots.Attr(input, "value"));

    private Interaction.HostFile[] FilesOf(Node input) => _page.Form.TryGetFiles(input, out Interaction.HostFile[] f) ? f : [];

    // The value property of the controls that have no text session: a date or time, a color, the fake path of a chosen file.
    private bool TryGetPickerValue(Node control, out string value)
    {
        value = string.Empty;
        if (!FocusRules.IsHtml(control, "input"))
        {
            return false;
        }

        if (TemporalInputs.TypeOf(control) != TemporalType.None)
        {
            value = TemporalValueOf(control);
            return true;
        }

        if (IsColorInput(control))
        {
            value = ColorValueOf(control);
            return true;
        }

        if (IsFileInput(control))
        {
            Interaction.HostFile[] files = FilesOf(control);
            value = files.Length > 0 ? "C:\\fakepath\\" + files[0].Name : string.Empty;
            return true;
        }

        return false;
    }

    private bool TrySetPickerValue(Node control, string value, CancellationToken ct, out InputOutcome outcome)
    {
        outcome = InputOutcome.None;
        if (!FocusRules.IsHtml(control, "input"))
        {
            return false;
        }

        TemporalType t = TemporalInputs.TypeOf(control);
        if (t != TemporalType.None)
        {
            ReplaceTemporal(control, t, TemporalValues.Sanitize(t, value));
            PublishValue(control);
            outcome = Rebuild(ct);
            return true;
        }

        if (IsColorInput(control))
        {
            _page.Form.SetColor(control, ColorValues.Sanitize(value));
            PublishValue(control);
            outcome = Rebuild(ct);
            return true;
        }

        if (IsFileInput(control))
        {
            // HTML §4.10.5.1.18: only the empty string may be set; it empties the list.
            if (value.Length == 0 && FilesOf(control).Length > 0)
            {
                _page.Form.SetFiles(control, []);
                outcome = Rebuild(ct);
            }

            return true;
        }

        return false;
    }

    // ------------------------------------------------------------------ file input

    /// <summary>The files chosen for a file input.</summary>
    /// <param name="input">An <c>input type=file</c>.</param>
    /// <returns>The files in the order chosen; empty for anything else.</returns>
    public IReadOnlyList<HostFile> GetFiles(Node input) => IsFileInput(input) ? FilesOf(input) : [];

    /// <summary>
    /// Gives a file input the files the user chose (the answer to <see cref="IFormHost.RequestFiles"/>, or a host's drop): the list is replaced (an input
    /// without <c>multiple</c> and <c>webkitdirectory</c> keeps only the first file), the label shows the name, and <c>input</c> then <c>change</c> fire. Choosing exactly the files the
    /// input already holds changes nothing and fires nothing; an empty list is a cancel (see <see cref="CancelFileChooser"/>).
    /// </summary>
    /// <param name="input">An <c>input type=file</c>.</param>
    /// <param name="files">The files.</param>
    /// <param name="cancellationToken">Cancels the relayout.</param>
    /// <returns>What changed on the page.</returns>
    public InputOutcome ChooseFiles(Node input, IReadOnlyList<HostFile> files, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(files);
        if (input.IsNull || !IsFileInput(input) || IsDisabledControl(input))
        {
            return InputOutcome.None;
        }

        if (files.Count == 0)
        {
            return CancelFileChooser(input, cancellationToken);
        }

        bool multiple = FocusRules.HasAttribute(input, "multiple") || FocusRules.HasAttribute(input, "webkitdirectory");
        int n = multiple ? files.Count : 1;
        var list = new HostFile[n];
        for (int i = 0; i < n; i++)
        {
            list[i] = files[i];
        }

        HostFile[] old = FilesOf(input);
        bool same = old.Length == list.Length;
        for (int i = 0; same && i < list.Length; i++)
        {
            same = old[i].Name == list[i].Name && old[i].Size == list[i].Size && old[i].Type == list[i].Type && old[i].LastModified == list[i].LastModified && old[i].RelativePath == list[i].RelativePath;
        }

        _page.Form.SetFiles(input, list);
        if (same)
        {
            return InputOutcome.None;
        }

        InputOutcome o = Rebuild(cancellationToken);
        FireInputThenChange(input);
        return o;
    }

    /// <summary>Tells a file input that the user closed the file chooser without choosing: a <c>cancel</c> event fires on it (HTML §4.10.5.1.18) and nothing changes.</summary>
    /// <param name="input">An <c>input type=file</c>.</param>
    /// <param name="cancellationToken">Reserved.</param>
    /// <returns>What changed on the page.</returns>
    public InputOutcome CancelFileChooser(Node input, CancellationToken cancellationToken = default)
    {
        _ = cancellationToken;
        if (input.IsNull || !IsFileInput(input))
        {
            return InputOutcome.None;
        }

        FireSimple("cancel", true, false, input, _lastTime);
        return InputOutcome.None;
    }

    private InputOutcome RequestFiles(Node input)
    {
        if (IsDisabledControl(input))
        {
            return InputOutcome.None;
        }

        var request = new FileChooserRequest(input, FocusRules.HasAttribute(input, "multiple"), DocumentSnapshots.Attr(input, "accept") ?? string.Empty,
            FocusRules.HasAttribute(input, "webkitdirectory"));
        if (FormHost is { } host && host.RequestFiles(request))
        {
            return InputOutcome.None;
        }

        UnavailableRequest = HostRequestKind.FileChooser;
        return InputOutcome.HostUnavailable;
    }

    // ------------------------------------------------------------------ color input

    /// <summary>
    /// Gives a color input the color the user picked (the answer to <see cref="IFormHost.RequestColor"/>): the value becomes the sanitized color, the swatch
    /// follows, and <c>input</c> then <c>change</c> fire, even when the color is the one the input already has, as a picker's commit does.
    /// </summary>
    /// <param name="input">An <c>input type=color</c>.</param>
    /// <param name="value">A CSS color; it is sanitized to <c>#rrggbb</c>, anything unusable becomes <c>#000000</c>.</param>
    /// <param name="cancellationToken">Cancels the relayout.</param>
    /// <returns>What changed on the page.</returns>
    public InputOutcome ChooseColor(Node input, string value, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (input.IsNull || !IsColorInput(input) || IsDisabledControl(input))
        {
            return InputOutcome.None;
        }

        _page.Form.SetColor(input, ColorValues.Sanitize(value));
        _page.Form.ClosePicker();
        InputOutcome o = Rebuild(cancellationToken);
        FireInputThenChange(input);
        return o;
    }

    /// <summary>
    /// Gives a color input the color a still open picker shows right now (HTML §4.10.5.1.8: <c>input</c> fires as the user changes the color, <c>change</c>
    /// when the picker commits). The value becomes the sanitized color and the swatch follows; <c>input</c> fires, and only when the color differs
    /// from the current one. The picker stays open; commit with <see cref="ChooseColor"/>.
    /// </summary>
    /// <param name="input">An <c>input type=color</c>.</param>
    /// <param name="value">A CSS color; it is sanitized to <c>#rrggbb</c>, anything unusable becomes <c>#000000</c>.</param>
    /// <param name="cancellationToken">Cancels the relayout.</param>
    /// <returns>What changed on the page.</returns>
    public InputOutcome InputColor(Node input, string value, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(value);
        if (input.IsNull || !IsColorInput(input) || IsDisabledControl(input))
        {
            return InputOutcome.None;
        }

        string sanitized = ColorValues.Sanitize(value);
        if (string.Equals(GetValue(input), sanitized, StringComparison.OrdinalIgnoreCase))
        {
            return InputOutcome.None;
        }

        _page.Form.SetColor(input, sanitized);
        InputOutcome o = Rebuild(cancellationToken);
        PublishValue(input);
        FireSimple("input", true, false, input, _lastTime);
        return o;
    }

    // ------------------------------------------------------------------ date and time inputs: the host's answer

    /// <summary>
    /// Gives a date or time input the value the user picked (the answer to <see cref="IFormHost.RequestDateTime"/>): the value is sanitized for the input's
    /// type, the fields follow, and <c>input</c> then <c>change</c> fire when it differs from the current value. An empty string clears the input.
    /// </summary>
    /// <param name="input">A date, time, datetime-local, month or week input.</param>
    /// <param name="value">The valid value string for the type.</param>
    /// <param name="cancellationToken">Cancels the relayout.</param>
    /// <returns>What changed on the page.</returns>
    public InputOutcome ChooseDateTime(Node input, string value, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(value);
        TemporalType t = TemporalInputs.TypeOf(input);
        if (t == TemporalType.None || IsDisabledControl(input) || FocusRules.HasAttribute(input, "readonly"))
        {
            return InputOutcome.None;
        }

        string before = TemporalValueOf(input);
        // A new editor, since the seconds and millisecond fields of a time or a local date and time follow the value: a picked value that has
        // them must keep them (HTML Standard, value sanitization of the time and local date and time states).
        TemporalEditor ed = TemporalInputs.NewEditor(input, t, TemporalValues.Sanitize(t, value));
        _page.Form.SetTemporal(input, ed);
        _page.Form.ClosePicker();
        InputOutcome o = Rebuild(cancellationToken);
        if (!string.Equals(before, ed.Value, StringComparison.Ordinal))
        {
            FireInputThenChange(input);
        }

        return o;
    }

    // ------------------------------------------------------------------ opening and closing popups

    /// <summary>Whether a control's picker popup is open: the calendar of a date input, the color chooser, the suggestion list of a text input. What <c>:open</c> reports for these controls.</summary>
    /// <param name="input">An input.</param>
    /// <returns>True while its popup is open.</returns>
    public bool IsPickerOpen(Node input) => !input.IsNull && _page.Form.Picker is { } pk && pk.Kind != PickerKind.Validation && pk.Index == input.Index;

    /// <summary>
    /// Opens the picker of an input as the indicator, Space, F4 or Alt+ArrowDown would: <see cref="IFormHost.RequestDateTime"/> or
    /// <see cref="IFormHost.RequestColor"/> first, then the page's own popup. A disabled or read-only control, and a control with no picker, do nothing.
    /// </summary>
    /// <param name="input">A date, time, datetime-local, month, week or color input, or a text input with a <c>list</c>.</param>
    /// <param name="cancellationToken">Cancels the relayout.</param>
    /// <returns>What changed on the page.</returns>
    public InputOutcome OpenPicker(Node input, CancellationToken cancellationToken = default)
    {
        if (input.IsNull || !input.IsElement || IsDisabledControl(input))
        {
            return InputOutcome.None;
        }

        TemporalType t = TemporalInputs.TypeOf(input);
        if (t != TemporalType.None)
        {
            return FocusRules.HasAttribute(input, "readonly") ? InputOutcome.None : OpenDatePicker(input, t, cancellationToken);
        }

        if (IsColorInput(input))
        {
            return OpenColorPicker(input, cancellationToken);
        }

        if (DataLists.SupportsList(input) && !IsNumberInput(input) && !FocusRules.HasAttribute(input, "readonly"))
        {
            return OpenDataList(input, 0, cancellationToken);
        }

        return InputOutcome.None;
    }

    /// <summary>Closes the open picker popup, if any, keeping the value. The page does this itself when focus leaves the control, on Escape, and on a press outside.</summary>
    /// <param name="cancellationToken">Cancels the relayout.</param>
    /// <returns>What changed on the page.</returns>
    public InputOutcome ClosePicker(CancellationToken cancellationToken = default)
    {
        if (_page.Form.Picker is null)
        {
            return InputOutcome.None;
        }

        _page.Form.ClosePicker();
        return Rebuild(cancellationToken);
    }

    private InputOutcome ShowPicker(PickerState pk, CancellationToken ct)
    {
        _page.Form.OpenPicker(pk);
        InputOutcome shown = Rebuild(ct);
        if (PlacePicker(pk))
        {
            _page.Form.TouchPicker();
            shown |= Rebuild(ct);
        }

        return shown;
    }

    // A popup that runs out of the viewport opens above its input when it fits there, and is else moved back inside, over the input if need be.
    private bool PlacePicker(PickerState pk)
    {
        StyledNode owner = _page.Styled.FindBySource(pk.Index);
        StyledNode popup = owner.IsNull ? default : owner.FirstChild;
        while (!popup.IsNull && popup.Values.Control != ControlKind.SelectPopup)
        {
            popup = popup.NextSibling;
        }

        if (popup.IsNull)
        {
            return false;
        }

        Layout.Rect list = _queries.GetBoundingClientRect(popup), input = _queries.GetBoundingClientRect(owner);
        if (list.Width <= 0 || list.Height <= 0)
        {
            return false;
        }

        double right = ViewportWidth - (list.X + list.Width), bottom = ViewportHeight - (list.Y + list.Height);
        if (pk.Kind != PickerKind.DataList && (right < 0 || list.X < 0))
        {
            pk.ShiftX = Math.Max(Math.Min(0, right), -list.X);
        }

        if (bottom < 0)
        {
            if (input.Y - 1 >= list.Height)
            {
                pk.Above = true;
            }
            else if (pk.Kind != PickerKind.DataList)
            {
                pk.ShiftY = Math.Max(bottom, -Math.Max(0, list.Y));
            }
        }

        return pk.Above || pk.ShiftX != 0 || pk.ShiftY != 0;
    }

    private InputOutcome OpenDatePicker(Node input, TemporalType t, CancellationToken ct)
    {
        TemporalEditor ed = TemporalFor(input, create: true)!;
        string value = ed.Value;
        Layout.Rect box = _queries.GetBoundingClientRect(input);
        if (FormHost is { } host && host.RequestDateTime(new DateTimePickerRequest(input, t switch
        {
            TemporalType.Date => "date",
            TemporalType.Month => "month",
            TemporalType.Week => "week",
            TemporalType.Time => "time",
            _ => "datetime-local",
        }, value, DocumentSnapshots.Attr(input, "min") ?? string.Empty, DocumentSnapshots.Attr(input, "max") ?? string.Empty, DocumentSnapshots.Attr(input, "step") ?? string.Empty, box)))
        {
            return InputOutcome.None;
        }

        var pk = new PickerState(PickerKind.DateTime, input.Index) { Original = value };
        if (FormHost?.Now is { } now)
        {
            pk.NowSeconds = (now.Hour * 3600) + (now.Minute * 60) + now.Second;
            long days = TemporalValues.DaysFromCivil(now.Year, now.Month, now.Day);
            pk.Today = t switch
            {
                TemporalType.Time => long.MinValue,
                TemporalType.Month => ((now.Year - 1970L) * 12) + now.Month - 1,
                TemporalType.Week => days - ((TemporalValues.DayOfWeek(days) + 6) % 7),
                _ => days,
            };
        }

        InitCalendar(t, ed, pk);

        InputOutcome shown = ShowPicker(pk, ct);
        if (t is TemporalType.Time or TemporalType.DateTimeLocal)
        {
            ScrollTimeColumns(input, ed);
        }

        return shown;
    }

    // Row height of the time popup's lists and the height of the columns (HtmlFrontEnd.AddTimeColumns).
    private const double TimeRowHeight = 24, TimeColumnHeight = 160;

    // A time popup opens with the chosen hour and minute in view, centred as far as the lists allow, so a long list does not show only its first rows.
    private void ScrollTimeColumns(Node input, TemporalEditor ed)
    {
        int now = _page.Form.Picker?.NowSeconds ?? -1;
        TemporalEditor.PickerTimeParts(ed, now, out int hour12, out int minute, out _);
        int second = ed.FieldValue(TemporalField.Second), millisecond = ed.FieldValue(TemporalField.Millisecond);
        second = second < 0 && now >= 0 ? now % 60 : second;
        StyledNode owner = _page.Styled.FindBySource(input.Index);
        int column = 0;
        var stack = new Stack<StyledNode>();
        for (StyledNode c = owner.FirstChild; !c.IsNull; c = c.NextSibling)
        {
            stack.Push(c);
        }

        var found = new List<StyledNode>();
        while (stack.Count > 0 && found.Count < 5)
        {
            StyledNode n = stack.Pop();
            if (n.Kind == StyledNodeKind.Element && n.Values.Control == ControlKind.PickerColumn)
            {
                found.Add(n);
                continue;
            }

            var kids = new List<StyledNode>();
            for (StyledNode c = n.FirstChild; !c.IsNull; c = c.NextSibling)
            {
                kids.Add(c);
            }

            for (int i = kids.Count - 1; i >= 0; i--)
            {
                stack.Push(kids[i]);
            }
        }

        foreach (StyledNode col in found)
        {
            // Hours are 1 to 12 and minutes 0 to 59; the AM/PM list is shorter than its column.
            // The columns in order: hours, minutes, seconds and milliseconds where shown, AM/PM.
            double row = column switch
            {
                0 => hour12 - 1,
                1 => minute,
                2 when ed.HasField(TemporalField.Second) => second,
                3 when ed.HasField(TemporalField.Millisecond) => millisecond / 100,
                _ => 0,
            };
            column++;
            Box box = _page.Boxes.PrincipalBox(col);
            if (!box.IsNull && row > 0)
            {
                _page.Scroll.SetOffset(box, 0, Math.Max(0, (row * TimeRowHeight) - ((TimeColumnHeight - TimeRowHeight) / 2)));
            }
        }
    }

    // The month the calendar opens on and the day with the keyboard cursor: those of the value, else of today, else (no host clock) of min or
    // January 1970; never outside min and max, as in Chrome.
    private static void InitCalendar(TemporalType t, TemporalEditor ed, PickerState pk)
    {
        bool hasMin = TemporalValues.TryCursorOf(t, ed.Min, out long min);
        if (!TemporalValues.TryCursorOf(t, ed.Value, out long cursor))
        {
            cursor = pk.Today != long.MinValue ? pk.Today : hasMin ? min : 0;
        }

        if (hasMin)
        {
            cursor = Math.Max(cursor, min);
        }

        if (TemporalValues.TryCursorOf(t, ed.Max, out long max))
        {
            cursor = Math.Min(cursor, max);
        }

        pk.Cursor = cursor;
        SetViewOf(t, pk);
    }

    private static long FloorDiv(long a, long b) => (a / b) - (((a % b) != 0 && ((a < 0) != (b < 0))) ? 1 : 0);

    private static void SetViewOf(TemporalType t, PickerState pk)
    {
        if (t == TemporalType.Month)
        {
            pk.ViewYear = (int)(1970 + FloorDiv(pk.Cursor, 12));
            pk.ViewMonth = (int)(pk.Cursor - (FloorDiv(pk.Cursor, 12) * 12)) + 1;
            return;
        }

        TemporalValues.CivilFromDays(pk.Cursor, out long y, out int m, out _);
        pk.ViewYear = (int)y;
        pk.ViewMonth = m;
    }

    private InputOutcome OpenColorPicker(Node input, CancellationToken ct)
    {
        string value = ColorValueOf(input);
        Layout.Rect box = _queries.GetBoundingClientRect(input);
        if (FormHost is { } host && host.RequestColor(new ColorPickerRequest(input, value, box)))
        {
            return InputOutcome.None;
        }

        var pk = new PickerState(PickerKind.Color, input.Index) { Original = value };
        int cur = Convert.ToInt32(value.AsSpan(1).ToString(), 16);
        for (int i = 0; i < 72; i++)
        {
            if (HtmlFrontEnd.PaletteColor(i) == cur)
            {
                pk.Highlight = i;
                break;
            }
        }

        return ShowPicker(pk, ct);
    }

    private InputOutcome OpenDataList(Node input, int highlight, CancellationToken ct)
    {
        string text = GetValue(input);
        List<DataListItem> items = DataLists.Items(input, text);
        if (items.Count == 0)
        {
            return InputOutcome.None;
        }

        var pk = new PickerState(PickerKind.DataList, input.Index) { Original = text, Highlight = Math.Min(highlight, items.Count - 1) };
        return ShowPicker(pk, ct);
    }

    // Called after the text of a text control changed by the user: a control with a datalist shows the suggestions that match what is typed.
    private void OnTextEdited(Node control)
    {
        if (!control.IsNull && _page.Form.Picker is { Kind: PickerKind.Validation } bubble && bubble.Index == control.Index)
        {
            _page.Form.ClosePicker();
            Rebuild(_editToken);
        }

        if (control.IsNull || IsNumberInput(control) || !DataLists.SupportsList(control))
        {
            return;
        }

        string text = GetValue(control);
        bool owned = IsPickerOpen(control);
        List<DataListItem> items = DataLists.Items(control, text);
        if (items.Count == 0)
        {
            if (owned)
            {
                _page.Form.ClosePicker();
                Rebuild(_editToken);
            }

            return;
        }

        _page.Form.OpenPicker(new PickerState(PickerKind.DataList, control.Index) { Original = text, Highlight = -1 });
        Rebuild(_editToken);
    }

    // ------------------------------------------------------------------ focus

    // Keeps the page's state of the focused date or time input and the open popup in step with focus.
    private InputOutcome RefreshPickerFocus(Node old, Node target, FocusReason reason, CancellationToken ct)
    {
        InputOutcome o = InputOutcome.None;
        bool rebuild = false;
        if (_page.Form.Picker is { } pk && (target.IsNull || target.Index != pk.Index))
        {
            _page.Form.ClosePicker();
            rebuild = true;
        }

        int want = -1;
        if (!target.IsNull && TemporalInputs.TypeOf(target) != TemporalType.None && !IsDisabledControl(target))
        {
            want = target.Index;
            TemporalEditor ed = TemporalFor(target, create: true)!;
            if (!old.Equals(target))
            {
                ed.Active = _focusBackward && reason == FocusReason.Keyboard ? ed.FieldCount - 1 : 0;
            }
        }

        if (_page.Form.TemporalFocus != want)
        {
            _page.Form.TemporalFocus = want;
            rebuild = true;
        }

        if (rebuild)
        {
            o |= Rebuild(ct);
        }

        return o;
    }

    private FormStateChange[] _temporalFeed = [];

    // The values the date and time fields hold now, as the cascade's value overrides, so :in-range, :out-of-range and the rest follow what was
    // typed, picked or set and not the value attribute.
    private void FeedTemporalValues()
    {
        IReadOnlyDictionary<int, TemporalEditor> editors = _page.Form.Temporals;
        if (editors.Count == 0)
        {
            return;
        }

        if (_temporalFeed.Length < editors.Count)
        {
            _temporalFeed = new FormStateChange[editors.Count * 2];
        }

        int n = 0;
        foreach (KeyValuePair<int, TemporalEditor> kv in editors)
        {
            Node node = _page.Document.GetNode(kv.Key);
            if (!node.IsNull)
            {
                _temporalFeed[n++] = FormStateChange.InputValue(InSnapshot(node), kv.Value.Value);
            }
        }

        EnsureLive().ApplyFormState(new ReadOnlySpan<FormStateChange>(_temporalFeed, 0, n));
        _viewStale = true;
    }
}
