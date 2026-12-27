using System.Globalization;
using OneRender.Forms;
using OneRender.Tree;
using RecursiveAI.OneHtml;

namespace OneRender.Interaction;

// Keys and pointer presses for date and time inputs, the popups, number inputs and datalist suggestions.
public sealed partial class InteractivePage
{
    private const KeyModifiers NoShift = KeyModifiers.Control | KeyModifiers.Alt | KeyModifiers.Meta;

    // ------------------------------------------------------------------ keys

    // Keys the controls of this file take before text editing sees them. Returns true when the key was used.
    private bool TryPickerKey(in KeyInput input, CancellationToken ct, out InputOutcome outcome)
    {
        outcome = InputOutcome.None;
        Node f = _focused;
        if (!input.Down || f.IsNull || !f.IsElement || !FocusRules.IsHtml(f, "input") || IsDisabledControl(f))
        {
            return false;
        }

        string key = input.Key ?? string.Empty;
        KeyModifiers mods = input.Modifiers;
        if (_page.Form.Picker is { } pk && pk.Index == f.Index && HandleOpenPickerKey(f, pk, key, mods, ct, out outcome))
        {
            return true;
        }

        TemporalType t = TemporalInputs.TypeOf(f);
        if (t != TemporalType.None)
        {
            return HandleTemporalKey(f, t, key, mods, ct, out outcome);
        }

        if (IsNumberInput(f) && (mods & NoShift) == 0 && key is "ArrowUp" or "ArrowDown")
        {
            outcome = StepNumber(f, key == "ArrowUp" ? 1 : -1, ct);
            return true;
        }

        if ((mods & NoShift) == 0 && key is "ArrowDown" or "ArrowUp" && DataLists.SupportsList(f) && !IsNumberInput(f) && !FocusRules.HasAttribute(f, "readonly"))
        {
            return HandleDataListArrow(f, key == "ArrowDown", ct, out outcome);
        }

        return false;
    }

    // ---- date and time fields

    private bool HandleTemporalKey(Node f, TemporalType t, string key, KeyModifiers mods, CancellationToken ct, out InputOutcome outcome)
    {
        outcome = InputOutcome.None;
        bool alt = (mods & KeyModifiers.Alt) != 0;
        if ((mods & (KeyModifiers.Control | KeyModifiers.Meta)) != 0)
        {
            return false;
        }

        bool readOnly = FocusRules.HasAttribute(f, "readonly");
        TemporalEditor ed = TemporalFor(f, create: true)!;
        string before = ed.Value;
        if (key == "F4" || (alt && key == "ArrowDown") || (key == " " && !alt))
        {
            outcome = readOnly ? InputOutcome.None : OpenPicker(f, ct);
            return true;
        }

        if (alt)
        {
            return false;
        }

        if (ed.OnIndicator)
        {
            // The picker indicator takes no field edits; Enter opens the picker like Space does.
            if (key == "Enter" && !readOnly)
            {
                outcome = OpenPicker(f, ct);
            }

            return key is "ArrowUp" or "ArrowDown" or "ArrowLeft" or "ArrowRight" or "Backspace" or "Delete" || key.Length == 1 || key == "Enter";
        }

        switch (key)
        {
            case "ArrowLeft":
            case "ArrowRight":
                if (ed.Move(key == "ArrowRight" ? 1 : -1))
                {
                    _page.Form.SetTemporal(f, ed);
                    outcome = Rebuild(ct);
                }

                return true;
            case "ArrowUp":
            case "ArrowDown":
                if (!readOnly)
                {
                    ed.Step(key == "ArrowUp" ? 1 : -1);
                    outcome = AfterTemporalEdit(f, ed, before, ct);
                }

                return true;
            case "Backspace":
            case "Delete":
                if (!readOnly)
                {
                    ed.Clear();
                    outcome = AfterTemporalEdit(f, ed, before, ct);
                }

                return true;
        }

        if (key.Length == 1)
        {
            char c = key[0];
            if (readOnly)
            {
                return true;
            }

            if (char.IsAsciiDigit(c))
            {
                ed.TypeDigit(c - '0');
                outcome = AfterTemporalEdit(f, ed, before, ct);
            }
            else if (char.IsAsciiLetter(c) && ed.TypeLetter(c))
            {
                outcome = AfterTemporalEdit(f, ed, before, ct);
            }

            return true;
        }

        return false;
    }

    // The fields changed: draw them, and when the value they make changed, fire input and change (a field edit commits at once).
    private InputOutcome AfterTemporalEdit(Node f, TemporalEditor ed, string before, CancellationToken ct)
    {
        _page.Form.SetTemporal(f, ed);
        InputOutcome o = Rebuild(ct) | InputOutcome.EditChanged;
        f = Renode(f);
        if (!f.IsNull && !string.Equals(before, ed.Value, StringComparison.Ordinal))
        {
            FireInputThenChange(f);
        }

        return o;
    }

    // Tab and Shift+Tab move between the fields of a date or time input before they leave it.
    private bool TryPickerTab(bool forward, CancellationToken ct, out InputOutcome outcome)
    {
        outcome = InputOutcome.None;
        Node f = _focused;
        if (f.IsNull || TemporalInputs.TypeOf(f) == TemporalType.None || IsDisabledControl(f))
        {
            return false;
        }

        TemporalEditor ed = TemporalFor(f, create: true)!;
        if (!ed.Tab(forward))
        {
            return false;
        }

        _page.Form.SetTemporal(f, ed);
        outcome = Rebuild(ct);
        return true;
    }

    // ---- an open popup

    private bool HandleOpenPickerKey(Node f, PickerState pk, string key, KeyModifiers mods, CancellationToken ct, out InputOutcome outcome)
    {
        outcome = InputOutcome.None;
        if ((mods & (KeyModifiers.Control | KeyModifiers.Meta | KeyModifiers.Alt)) != 0)
        {
            return false;
        }

        switch (pk.Kind)
        {
            case PickerKind.DateTime:
                return HandleCalendarKey(f, pk, key, ct, out outcome);
            case PickerKind.Color:
                return HandleColorPopupKey(f, pk, key, ct, out outcome);
            case PickerKind.Validation:
                // The bubble goes away on the next key and the key goes on to its own behaviour.
                _page.Form.ClosePicker();
                outcome = Rebuild(ct);
                return false;
            default:
                return HandleDataListKey(f, pk, key, ct, out outcome);
        }
    }

    private Node _deferredChange;

    private void FireDeferredChange()
    {
        Node n = Renode(_deferredChange);
        _deferredChange = default;
        if (!n.IsNull)
        {
            FireSimple("change", true, false, n, _lastTime);
        }
    }

    // While a date or color popup is open it holds the keyboard: the page sees neither the press nor the release of the keys the popup takes.
    private bool TryPopupHoldsKey(in KeyInput input, CancellationToken ct, out InputOutcome outcome)
    {
        outcome = InputOutcome.None;
        if (_page.Form.Picker is not { Kind: PickerKind.DateTime or PickerKind.Color } open)
        {
            return false;
        }

        // The popup is the keyboard's whether or not its input has the focus: a host that opened it with OpenPicker leaves the focus where it was.
        Node owner = _page.Document.GetNode(open.Index);
        if (owner.IsNull)
        {
            return false;
        }

        if (!input.Down)
        {
            return true;
        }

        return HandleOpenPickerKey(owner, open, input.Key ?? string.Empty, input.Modifiers, ct, out outcome);
    }

    // A text input with a datalist: the arrow keys and Escape belong to the suggestion list, which the page never sees press or release.
    private string? _heldKey;
    private bool _nonCancelableUp;

    private bool TryDataListHoldsKey(in KeyInput input, CancellationToken ct, out InputOutcome outcome)
    {
        outcome = InputOutcome.None;
        string key = input.Key ?? string.Empty;
        if (!input.Down)
        {
            if (_heldKey is not null && key == _heldKey)
            {
                _heldKey = null;
                return true;
            }

            return false;
        }

        Node f = _focused;
        if (f.IsNull || !f.IsElement || !FocusRules.IsHtml(f, "input") || IsDisabledControl(f) || key is not ("ArrowDown" or "ArrowUp" or "Escape")
            || (input.Modifiers & (KeyModifiers.Control | KeyModifiers.Meta | KeyModifiers.Alt | KeyModifiers.Shift)) != 0
            || TemporalInputs.TypeOf(f) != TemporalType.None || IsNumberInput(f) || !DataLists.SupportsList(f) || FocusRules.HasAttribute(f, "readonly"))
        {
            return false;
        }

        if (_page.Form.Picker is not { Kind: PickerKind.DataList } pk || pk.Index != f.Index)
        {
            return false;
        }

        bool handled = HandleDataListKey(f, pk, key, ct, out outcome);
        if (handled)
        {
            _heldKey = key;
        }

        return handled;
    }

    // Enter that takes the highlighted suggestion reaches the page as a key press nobody can cancel.
    private bool DataListPickPending(in KeyInput input)
    {
        return input.Down && input.Key == "Enter" && !_focused.IsNull && _page.Form.Picker is { Kind: PickerKind.DataList, Highlight: >= 0 } pk && pk.Index == _focused.Index;
    }

    private bool HandleCalendarKey(Node f, PickerState pk, string key, CancellationToken ct, out InputOutcome outcome)
    {
        outcome = InputOutcome.None;
        TemporalType t = TemporalInputs.TypeOf(f);
        TemporalEditor ed = TemporalFor(f, create: true)!;
        if (key == "Escape")
        {
            if (!string.Equals(ed.Value, pk.Original, StringComparison.Ordinal))
            {
                // Chrome puts the value back and keeps the popup up; a second Escape closes it.
                ed.Load(pk.Original);
                pk.Previewed = false;
                InitCalendar(t, ed, pk);
                _page.Form.SetTemporal(f, ed);
                outcome = Rebuild(ct);
                FireSimple("input", true, false, Renode(f), _lastTime);
            }
            else
            {
                _page.Form.ClosePicker();
                outcome = Rebuild(ct);
            }

            return true;
        }

        if (key == "Enter" || key == " ")
        {
            // Taking the highlighted entry of an empty control, or of one whose value is out of range, gives it that entry.
            string held = ed.Value;
            if (t == TemporalType.Time)
            {
                if (held.Length == 0 && pk.NowSeconds >= 0)
                {
                    ed.FillEmptyTime(pk.NowSeconds);
                }
            }
            else if (held.Length == 0 || !WithinBounds(t, held, ed))
            {
                string picked = ValueOfCursor(t, ed, pk.Cursor, pk.NowSeconds);
                if (picked.Length > 0 && WithinBounds(t, picked, ed))
                {
                    ed.Load(picked);
                }
            }

            bool changed = !string.Equals(ed.Value, pk.Original, StringComparison.Ordinal);
            bool taken = !string.Equals(ed.Value, held, StringComparison.Ordinal);
            _page.Form.ClosePicker();
            if (taken)
            {
                _page.Form.SetTemporal(f, ed);
            }

            outcome = Rebuild(ct);
            if (taken)
            {
                FireSimple("input", true, false, Renode(f), _lastTime);
            }

            if (changed)
            {
                // The popup closes on the key press and reports its choice after the key's release.
                _deferredChange = Renode(f);
            }

            return true;
        }

        if (key == "Tab")
        {
            return false;
        }

        long cursor = pk.Cursor;
        if (t == TemporalType.Time)
        {
            if (key is "ArrowUp" or "ArrowDown")
            {
                string before = ed.Value;
                ed.Step(key == "ArrowUp" ? 1 : -1);
                outcome = AfterPreview(f, ed, pk, before, ct);
                return true;
            }

            return key is "ArrowLeft" or "ArrowRight" && TryMoveField(f, ed, key == "ArrowRight", ct, out outcome);
        }

        long next;
        if (t == TemporalType.Month)
        {
            next = key switch
            {
                "ArrowLeft" => cursor - 1,
                "ArrowRight" => cursor + 1,
                "ArrowUp" => cursor - 4,
                "ArrowDown" => cursor + 4,
                "PageUp" => cursor - 12,
                "PageDown" => cursor + 12,
                _ => long.MinValue,
            };
        }
        else if (t == TemporalType.Week)
        {
            next = key switch
            {
                "ArrowLeft" or "ArrowUp" => cursor - 7,
                "ArrowRight" or "ArrowDown" => cursor + 7,
                "PageUp" => AddMonths(cursor, -1),
                "PageDown" => AddMonths(cursor, 1),
                _ => long.MinValue,
            };
        }
        else
        {
            next = key switch
            {
                "ArrowLeft" => cursor - 1,
                "ArrowRight" => cursor + 1,
                "ArrowUp" => cursor - 7,
                "ArrowDown" => cursor + 7,
                "PageUp" => AddMonths(cursor, -1),
                "PageDown" => AddMonths(cursor, 1),
                _ => long.MinValue,
            };
        }

        if (next == long.MinValue)
        {
            return false;
        }

        string v = ValueOfCursor(t, ed, next, pk.NowSeconds);
        if (v.Length == 0 || !WithinBounds(t, v, ed))
        {
            return true;
        }

        string was = ed.Value;
        pk.Cursor = next;
        SetViewOf(t, pk);
        ed.Load(v);
        outcome = AfterPreview(f, ed, pk, was, ct);
        return true;
    }

    private bool TryMoveField(Node f, TemporalEditor ed, bool forward, CancellationToken ct, out InputOutcome outcome)
    {
        outcome = InputOutcome.None;
        if (ed.Move(forward ? 1 : -1))
        {
            _page.Form.SetTemporal(f, ed);
            outcome = Rebuild(ct);
        }

        return true;
    }

    private static long AddMonths(long days, int delta)
    {
        TemporalValues.CivilFromDays(days, out long y, out int m, out int d);
        long total = (y * 12) + (m - 1) + delta;
        long ny = FloorDiv(total, 12);
        int nm = (int)(total - (ny * 12)) + 1;
        return TemporalValues.DaysFromCivil(ny, nm, Math.Min(d, TemporalValues.DaysInMonth(ny, nm)));
    }

    // The value a calendar cursor stands for.
    private static string ValueOfCursor(TemporalType t, TemporalEditor ed, long cursor, int nowSeconds)
    {
        switch (t)
        {
            case TemporalType.Month:
            {
                long y = 1970 + FloorDiv(cursor, 12);
                int m = (int)(cursor - (FloorDiv(cursor, 12) * 12)) + 1;
                return y is >= 1 and <= TemporalValues.MaxYear ? TemporalValues.FormatMonth((int)y, m) : string.Empty;
            }

            case TemporalType.Week:
                TemporalValues.WeekOfDays(cursor - ((TemporalValues.DayOfWeek(cursor) + 6) % 7), out long wy, out int w);
                return wy is >= 1 and <= TemporalValues.MaxYear ? TemporalValues.FormatWeek((int)wy, w) : string.Empty;
            default:
            {
                TemporalValues.CivilFromDays(cursor, out long y, out int m, out int d);
                if (y is < 1 or > TemporalValues.MaxYear)
                {
                    return string.Empty;
                }

                string date = TemporalValues.FormatDate((int)y, m, d);
                if (t == TemporalType.Date)
                {
                    return date;
                }

                string current = ed.Value;
                int tpos = current.IndexOf('T', StringComparison.Ordinal);
                if (tpos >= 0)
                {
                    return date + "T" + current[(tpos + 1)..];
                }

                int now = Math.Max(0, nowSeconds);
                return date + "T" + (now / 3600).ToString("00", System.Globalization.CultureInfo.InvariantCulture) + ":" + (now / 60 % 60).ToString("00", System.Globalization.CultureInfo.InvariantCulture);
            }
        }
    }

    private static bool WithinBounds(TemporalType t, string value, TemporalEditor ed)
    {
        if (!TemporalValues.TryToNumber(t, value, out long n))
        {
            return false;
        }

        TemporalValues.RangeFlags(t, n, ed.Min, ed.Max, out bool under, out bool over);
        return !under && !over;
    }

    // A pick changed the fields: draw them and fire input when the value changed (the commit, change, comes with Enter or a click).
    private InputOutcome AfterPreview(Node f, TemporalEditor ed, PickerState pk, string before, CancellationToken ct)
    {
        _page.Form.SetTemporal(f, ed);
        pk.Previewed = !string.Equals(ed.Value, pk.Original, StringComparison.Ordinal);
        InputOutcome o = Rebuild(ct) | InputOutcome.EditChanged;
        f = Renode(f);
        if (!f.IsNull && !string.Equals(before, ed.Value, StringComparison.Ordinal))
        {
            FireSimple("input", true, false, f, _lastTime);
        }

        return o;
    }

    // ---- color popup

    private bool HandleColorPopupKey(Node f, PickerState pk, string key, CancellationToken ct, out InputOutcome outcome)
    {
        outcome = InputOutcome.None;
        switch (key)
        {
            case "Escape":
                _page.Form.ClosePicker();
                outcome = Rebuild(ct);
                return true;
            case "Enter":
            case " ":
                if (pk.Highlight >= 0)
                {
                    outcome = ChooseColor(f, "#" + HtmlFrontEnd.PaletteColor(pk.Highlight).ToString("x6", CultureInfo.InvariantCulture), ct);
                }
                else
                {
                    _page.Form.ClosePicker();
                    outcome = Rebuild(ct);
                }

                return true;
            case "ArrowLeft": return MoveSwatch(pk, -1, ct, out outcome);
            case "ArrowRight": return MoveSwatch(pk, 1, ct, out outcome);
            case "ArrowUp": return MoveSwatch(pk, -12, ct, out outcome);
            case "ArrowDown": return MoveSwatch(pk, 12, ct, out outcome);
        }

        return false;
    }

    private bool MoveSwatch(PickerState pk, int delta, CancellationToken ct, out InputOutcome outcome)
    {
        int next = pk.Highlight < 0 ? 0 : Math.Clamp(pk.Highlight + delta, 0, 71);
        pk.Highlight = next;
        _page.Form.TouchPicker();
        outcome = Rebuild(ct);
        return true;
    }

    // ---- datalist

    // ArrowDown on a field with suggestions opens the list with the first one highlighted; ArrowUp does nothing while it is closed.
    private bool HandleDataListArrow(Node f, bool down, CancellationToken ct, out InputOutcome outcome)
    {
        outcome = InputOutcome.None;
        if (!down)
        {
            return false;
        }

        outcome = OpenDataList(f, 0, ct);
        return outcome != InputOutcome.None;
    }

    private bool HandleDataListKey(Node f, PickerState pk, string key, CancellationToken ct, out InputOutcome outcome)
    {
        outcome = InputOutcome.None;
        List<DataListItem> items = DataLists.Items(f, GetValue(f));
        switch (key)
        {
            case "ArrowDown":
                pk.Highlight = Math.Min(pk.Highlight + 1, items.Count - 1);
                _page.Form.TouchPicker();
                outcome = Rebuild(ct);
                return true;
            case "ArrowUp":
                pk.Highlight = pk.Highlight <= 0 ? -1 : pk.Highlight - 1;
                _page.Form.TouchPicker();
                outcome = Rebuild(ct);
                return true;
            case "Escape":
                _page.Form.ClosePicker();
                outcome = Rebuild(ct);
                return true;
            case "Enter":
                if (pk.Highlight >= 0 && pk.Highlight < items.Count)
                {
                    outcome = PickSuggestion(f, items[pk.Highlight].Value, ct);
                    return true;
                }

                return false;
        }

        return false;
    }

    // Choosing a suggestion replaces the text, closes the list and commits: input then change.
    private InputOutcome PickSuggestion(Node input, string value, CancellationToken ct)
    {
        _page.Form.ClosePicker();
        InputOutcome o = SetValue(input, value, ct);
        o |= Rebuild(ct);
        if (_edit is { } s && _editElement.Equals(input))
        {
            s.ValueAtFocus = s.Editor.Text.ToString();
        }

        input = Renode(input);
        FireInputThenChange(input);
        return o;
    }

    // ---- number input

    // The arrow keys of a number input step the value by its step (HTML §4.10.5.1.12, stepUp and stepDown), snapping to the step lattice and keeping to min and max.
    private InputOutcome StepNumber(Node input, int direction, CancellationToken ct)
    {
        if (FocusRules.HasAttribute(input, "readonly"))
        {
            return InputOutcome.None;
        }

        string text = TextOf(input);
        string? stepAttr = DocumentSnapshots.Attr(input, "step");
        decimal step = 1;
        if (stepAttr is not null && !stepAttr.Trim().Equals("any", StringComparison.OrdinalIgnoreCase) && TryPickerDecimal(stepAttr, out decimal sa) && sa > 0)
        {
            step = sa;
        }

        bool hasMin = TryPickerDecimal(DocumentSnapshots.Attr(input, "min"), out decimal min);
        bool hasMax = TryPickerDecimal(DocumentSnapshots.Attr(input, "max"), out decimal max);
        decimal baseValue = hasMin ? min : TryPickerDecimal(DocumentSnapshots.Attr(input, "value"), out decimal va) ? va : 0;
        decimal value = TryPickerDecimal(text, out decimal cur) ? cur : 0;
        decimal rel = (value - baseValue) / step;
        decimal snapped = direction > 0 ? Math.Floor(rel) + 1 : Math.Ceiling(rel) - 1;
        decimal next = baseValue + (snapped * step);
        if (hasMax && next > max)
        {
            next = baseValue + (Math.Floor((max - baseValue) / step) * step);
        }

        if (hasMin && next < min)
        {
            next = min + (Math.Ceiling(0m) * step);
        }

        if (hasMax && hasMin && max < min)
        {
            return InputOutcome.None;
        }

        // A value already at or past the bound the key moves toward stays where it is.
        if ((direction > 0 && TryPickerDecimal(text, out decimal now) && next <= now && text.Length > 0) || (direction < 0 && TryPickerDecimal(text, out now) && next >= now && text.Length > 0))
        {
            return InputOutcome.None;
        }

        string result = next.ToString(CultureInfo.InvariantCulture);
        var e = new InputEvent("beforeinput", true, true);
        e.Reset("beforeinput", true, true, _lastTime);
        e.InputType = "insertText";
        e.Data = result;
        if (!_events.Dispatch(e, TargetOf(input)))
        {
            return InputOutcome.DefaultPrevented;
        }

        input = Renode(input);
        InputOutcome o = SetValue(input, result, ct);
        if (_edit is { } s && _editElement.Equals(input))
        {
            s.ValueAtFocus = s.Editor.Text.ToString();
        }

        input = Renode(input);
        FireInputThenChange(input);
        return o | InputOutcome.EditChanged;
    }

    private static bool TryPickerDecimal(string? text, out decimal value)
    {
        value = 0;
        if (string.IsNullOrWhiteSpace(text) || text.Length > 40)
        {
            return false;
        }

        return decimal.TryParse(text.Trim(), NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint | NumberStyles.AllowExponent, CultureInfo.InvariantCulture, out value);
    }

    // ------------------------------------------------------------------ pointer

    // The part of a popup or date input under a viewport point: the nearest styled ancestor that is a field, indicator or popup entry.
    private StyledNode PartAt(double x, double y)
    {
        if (!_hits.HitTest(x, y, out HitResult hit) || hit.Element.IsNull)
        {
            return default;
        }

        for (StyledNode n = hit.Element; !n.IsNull; n = n.Parent)
        {
            ControlKind k = n.Values.Control;
            if (k is ControlKind.TemporalField or ControlKind.DateIndicator or ControlKind.ClockIndicator or ControlKind.PickerItem or ControlKind.PickerNav)
            {
                return n;
            }

            if (k == ControlKind.Temporal)
            {
                return default;
            }
        }

        return default;
    }

    // After the press has focused a date or time input: the field under the pointer becomes the active one.
    private InputOutcome TemporalPointerDown(Node target, in PointerInput p, CancellationToken ct)
    {
        if (target.IsNull || TemporalInputs.TypeOf(target) == TemporalType.None || IsDisabledControl(target))
        {
            return InputOutcome.None;
        }

        StyledNode part = PartAt(p.X, p.Y);
        if (part.IsNull || part.Values.Control != ControlKind.TemporalField)
        {
            return InputOutcome.None;
        }

        TemporalEditor ed = TemporalFor(target, create: true)!;
        int field = (int)part.Values.ControlFraction;
        if (ed.Active == field)
        {
            return InputOutcome.None;
        }

        ed.Active = field;
        _page.Form.SetTemporal(target, ed);
        return Rebuild(ct);
    }

    // A press outside an open popup and its input closes it.
    private InputOutcome ClosePickerOnOutsidePress(Node target, in PointerInput p, CancellationToken ct)
    {
        if (_page.Form.Picker is not { } pk)
        {
            return InputOutcome.None;
        }

        if (!target.IsNull && target.Index == pk.Index)
        {
            return InputOutcome.None;
        }

        _page.Form.ClosePicker();
        return Rebuild(ct);
    }

    // The default action of a click that no listener canceled, for the controls of this file.
    private InputOutcome PickerActivation(Node target, DomEvent click, CancellationToken ct)
    {
        if (!target.IsElement || !FocusRules.IsHtml(target, "input") || IsDisabledControl(target))
        {
            return InputOutcome.None;
        }

        if (IsFileInput(target))
        {
            return RequestFiles(target);
        }

        if (IsColorInput(target))
        {
            if (_page.Form.Picker is { } open && open.Index == target.Index)
            {
                StyledNode swatch = click is MouseEvent cm ? PartAt(cm.ClientX, cm.ClientY) : default;
                return swatch.IsNull ? InputOutcome.None : PopupPick(target, swatch, ct);
            }

            return OpenPicker(target, ct);
        }

        if (click is not MouseEvent me)
        {
            return InputOutcome.None;
        }

        StyledNode part = PartAt(me.ClientX, me.ClientY);
        if (part.IsNull)
        {
            return InputOutcome.None;
        }

        ControlKind kind = part.Values.Control;
        if (kind is ControlKind.DateIndicator or ControlKind.ClockIndicator)
        {
            return IsPickerOpen(target) || FocusRules.HasAttribute(target, "readonly") ? InputOutcome.None : OpenPicker(target, ct);
        }

        if (kind is ControlKind.PickerItem or ControlKind.PickerNav && IsPickerOpen(target))
        {
            return PopupPick(target, part, ct);
        }

        return InputOutcome.None;
    }

    // A click on an entry of the open popup.
    private InputOutcome PopupPick(Node input, StyledNode part, CancellationToken ct)
    {
        PickerState pk = _page.Form.Picker!;
        double id = part.Values.ControlFraction;
        bool nav = part.Values.Control == ControlKind.PickerNav;
        TemporalType t = TemporalInputs.TypeOf(input);
        if (pk.Kind == PickerKind.DataList)
        {
            if (nav)
            {
                return InputOutcome.None;
            }

            List<DataListItem> items = DataLists.Items(input, GetValue(input));
            int i = (int)id;
            return i >= 0 && i < items.Count ? PickSuggestion(input, items[i].Value, ct) : InputOutcome.None;
        }

        if (pk.Kind == PickerKind.Color)
        {
            return nav ? InputOutcome.None : ChooseColor(input, "#" + ((int)id).ToString("x6", CultureInfo.InvariantCulture), ct);
        }

        TemporalEditor ed = TemporalFor(input, create: true)!;
        if (nav && (int)id == 3 && pk.Today != long.MinValue)
        {
            // The Today button picks the host's current date like a day of the grid.
            id = pk.Today;
            nav = false;
        }

        if (nav)
        {
            int a = (int)id;
            if (a == 0 || id is -1.5 or 1.5)
            {
                return InputOutcome.None;
            }

            if (a == 2)
            {
                string was = ed.Value;
                ed.Load(string.Empty);
                _page.Form.SetTemporal(input, ed);
                _page.Form.ClosePicker();
                InputOutcome oc = Rebuild(ct);
                if (was.Length > 0)
                {
                    FireInputThenChange(input);
                }

                return oc;
            }

            if (t == TemporalType.Month)
            {
                pk.ViewYear = Math.Clamp(pk.ViewYear + a, 1, TemporalValues.MaxYear);
                pk.Cursor = ((pk.ViewYear - 1970L) * 12) + (pk.Cursor - (FloorDiv(pk.Cursor, 12) * 12));
            }
            else
            {
                int total = (pk.ViewYear * 12) + (pk.ViewMonth - 1) + a;
                pk.ViewYear = Math.Clamp(total / 12, 1, TemporalValues.MaxYear);
                pk.ViewMonth = (total % 12) + 1;
            }

            _page.Form.TouchPicker();
            return Rebuild(ct);
        }

        string before = ed.Value;
        if (id >= 1000 && t is TemporalType.Time or TemporalType.DateTimeLocal)
        {
            int kind = (int)(id / 1000), v = (int)(id % 1000);
            switch (kind)
            {
                case 1: ed.SetField(TemporalField.Hour, v); break;
                case 2: ed.SetField(TemporalField.Minute, v); break;
                case 4: ed.SetField(TemporalField.Second, v); break;
                case 5: ed.SetField(TemporalField.Millisecond, v); break;
                default: ed.SetField(TemporalField.Meridiem, v); break;
            }

            if (pk.NowSeconds >= 0)
            {
                ed.FillEmptyTime(pk.NowSeconds);
            }
            else
            {
                if (ed.FieldValue(TemporalField.Meridiem) < 0)
                {
                    ed.SetField(TemporalField.Meridiem, 0);
                }

                if (ed.FieldValue(TemporalField.Minute) < 0)
                {
                    ed.SetField(TemporalField.Minute, 0);
                }

                if (ed.FieldValue(TemporalField.Hour) < 1)
                {
                    ed.SetField(TemporalField.Hour, 12);
                }

                foreach (TemporalField unset in (ReadOnlySpan<TemporalField>)[TemporalField.Second, TemporalField.Millisecond])
                {
                    if (ed.FieldValue(unset) < 0)
                    {
                        ed.SetField(unset, 0);
                    }
                }
            }

            _page.Form.SetTemporal(input, ed);
            InputOutcome ot = Rebuild(ct);
            input = Renode(input);
            if (!string.Equals(before, ed.Value, StringComparison.Ordinal))
            {
                FireInputThenChange(input);
            }

            return ot;
        }

        long cursor = (long)id;
        string value = ValueOfCursor(t, ed, cursor, pk.NowSeconds);
        if (value.Length == 0 || !WithinBounds(t, value, ed))
        {
            return InputOutcome.None;
        }

        pk.Cursor = cursor;
        ed.Load(value);
        _page.Form.SetTemporal(input, ed);
        _page.Form.ClosePicker();
        InputOutcome o = Rebuild(ct);
        input = Renode(input);
        if (!string.Equals(before, value, StringComparison.Ordinal))
        {
            FireInputThenChange(input);
        }

        return o;
    }
}
