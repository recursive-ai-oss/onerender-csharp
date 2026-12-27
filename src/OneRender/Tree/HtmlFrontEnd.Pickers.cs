using System.Runtime.CompilerServices;
using OneRender.Forms;
using OneRender.Style;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Css;

namespace OneRender.Tree;

// Date, time, color and datalist controls (HTML §4.10.5.1.7 to §4.10.5.1.16 and §4.10.8): the boxes a date or time input is made of, and the popups
// that pick a value. Chrome 156 measurements are in docs/forms.md ("Date and time inputs").
public sealed partial class HtmlFrontEnd
{
    // The picker indicator's drawn box is 20 px wide (2 px of padding round a 15 px icon).
    private const double IndicatorWidth = 20;

    private const double FieldPadding = 1;

    // What a date or time input is as wide as, measured in Chrome 156 (bundled fonts, 12 to 20 px, two families, docs/forms.md):
    // - the edit area is the widest text of its fields and separators rounded up to a whole pixel; for the calendar types the year is
    //   reserved room for six digits, which is two more than the four it shows, unless both min and max are valid, which bound it;
    // - the indicator is the font size plus 4 px wide for the calendar types, and 1.05 times the font size plus 6 px for a time;
    // - the input adds 1 px of padding before the fields, and a time keeps 8 px between its edit area and its clock.
    private static double TemporalContentWidth(TemporalType type, double fields, double digits, double fontSize, double zoom, bool bounded)
    {
        if (type == TemporalType.Time)
        {
            double indicator = Math.Floor(((1.05 * fontSize) + (6 * zoom)) * 64) / 64;
            return ((1 + 8) * zoom) + RoundUp(fields) + indicator;
        }

        return zoom + RoundUp(fields + (bounded ? 0 : digits)) + fontSize + (4 * zoom);
    }

    // An edit area is the sum of its runs of text, each held in layout units (Units), rounded up to a whole pixel.
    private static double RoundUp(double width) => Math.Ceiling(width - 1e-6);

    // A width of text held in layout units (1/64 px), rounded up.
    private static double Units(double width) => Math.Ceiling((width * 64) - 1e-6) / 64;

    // The text between two fields as drawn and measured. Before AM or PM the locale's pattern holds a narrow no-break space (U+202F), not a space.
    private static string SeparatorText(TemporalEditor ed, int index)
    {
        string sep = ed.Separator(index);
        return index >= 0 && sep == " " && index + 1 < ed.FieldCount && ed.FieldAt(index + 1) == TemporalField.Meridiem ? "\u202F" : sep;
    }

    private static ColorValue Rgba(int r, int g, int b, float a = 1f) => new(r / 255f, g / 255f, b / 255f, a);

    private TemporalEditor EditorForRender(Node element, TemporalType type)
    {
        if (Form is not null && Form.TryGetTemporal(element, out TemporalEditor? ed))
        {
            return ed;
        }

        return TemporalInputs.NewEditor(element, type, TemporalInputs.AttributeValue(element, type));
    }

    private static double Measure(Layout.IFontProvider? fonts, string text, in ComputedValues v)
    {
        if (text.Length == 0)
        {
            return 0;
        }

        return fonts is null ? text.Length * v.FontSize * 0.55 : fonts.Shape(text, in v).Width;
    }

    // The height of the clock icon: the line of a time input is taller than the text's by what the icon needs. The clock box is 1.05 times the font
    // size plus 6 px on a side and carries 2 px of the field's padding, so the icon is that less 2 px (Chrome 156: 4 sizes of two families, the
    // row is the same 22.59, 23.98, 26.80 and 31 px at 12, 13.33, 16 and 20 px whatever the font).
    private static double ClockHeight(in ComputedValues v) => Math.Floor(((1.05 * v.FontSize) + (6 * v.Zoom)) * 64) / 64 - (2 * v.Zoom);

    // The height the picker icon needs inside the row: a time input's clock (above), and for the calendar types the indicator, a square of the font
    // size plus 4 px, less the row's 2 px of padding, where that is more than the text line, in layout units (Chrome 156: the row of a 10 px date
    // input is as high as its 14 px indicator though its text line is 13, and 17.328 px at 13.33 px; at 20 px the 25 px line is higher than the indicator).
    private static double IconHeight(TemporalType type, double line, in ComputedValues v) => type == TemporalType.Time
        ? Math.Max(line, ClockHeight(in v))
        : Math.Max(line, (Math.Floor(v.FontSize * 64) / 64) + (2 * v.Zoom));

    // Sizes the input: padding 0 (the fields carry their own), the width of the widest content plus the indicator, the height of one line.
    private void AdjustTemporal(Node element, ref ComputedValues v, Layout.IFontProvider? fonts, bool borderBox, TemporalType type)
    {
        ComputedStyle? authored = _current.IsNull ? null : _current.GetStyle(element);
        if (FormTheme == FormTheme.Android)
        {
            AdjustPhoneTemporal(element, ref v, fonts, borderBox, type);
            return;
        }

        if (FormTheme == FormTheme.Ios)
        {
            AdjustIosTemporal(element, ref v, fonts, borderBox, type);
            return;
        }

        if (authored is null || !AppearanceDisabling.IsAuthorDeclared(authored, "padding-top"))
        {
            v.PaddingTop = Length.Zero;
        }

        if (authored is null || !AppearanceDisabling.IsAuthorDeclared(authored, "padding-bottom"))
        {
            v.PaddingBottom = Length.Zero;
        }

        // Chrome 156 computes one pixel of padding at the inline start of these inputs (on the right in a right-to-left page).
        bool rtl = v.Direction == DirectionKind.Rtl;
        if (authored is null || !AppearanceDisabling.IsAuthorDeclared(authored, "padding-left"))
        {
            v.PaddingLeft = rtl ? Length.Zero : Length.FromPx(v.Zoom);
        }

        if (authored is null || !AppearanceDisabling.IsAuthorDeclared(authored, "padding-right"))
        {
            v.PaddingRight = rtl ? Length.FromPx(v.Zoom) : Length.Zero;
        }

        if (!v.DarkScheme && element.Matches(DisabledSelector) && (authored is null || !AppearanceDisabling.IsAuthorDeclared(authored, "color")))
        {
            // Chrome 156 shows the text of a disabled date or time field in #545454, not faded.
            v.Color = Rgba(84, 84, 84);
        }

        if (v.Cursor == CursorKind.Text && (authored is null || !AppearanceDisabling.IsAuthorDeclared(authored, "cursor")))
        {
            // Chrome 156 shows the arrow over a date or time field, not the text beam.
            v.Cursor = CursorKind.Default;
        }

        TemporalEditor ed = EditorForRender(element, type);
        // The fields are measured at the font size in layout units, and each run of text is rounded up to one (Chrome 156: the 26.0156 px month
        // field of a 20 px date input is two 12.002 px digits and 2 px of padding, and at 13.33 px, which layout holds as 13.328, it is 18 px).
        ComputedValues measured = v;
        measured.FontSize = Math.Floor(v.FontSize * 64) / 64;
        double width = Units(Measure(fonts, SeparatorText(ed, -1), in measured));
        for (int i = 0; i < ed.FieldCount; i++)
        {
            double widest = 0;
            foreach (string candidate in ed.FieldCandidates(i))
            {
                widest = Math.Max(widest, Units(Measure(fonts, candidate, in measured)));
            }

            width += widest + (2 * FieldPadding * v.Zoom) + Units(Measure(fonts, SeparatorText(ed, i), in measured));
        }

        double digits = Units(Measure(fonts, "00", in measured));

        bool bounded = type != TemporalType.Time
            && TemporalValues.TryToNumber(type, element.GetAttribute("min"), out _) && TemporalValues.TryToNumber(type, element.GetAttribute("max"), out _);
        width = TemporalContentWidth(type, width, digits, v.FontSize, v.Zoom, bounded);

        double line = FormMetrics.UsedLineHeight(fonts, in v);
        double inner = IconHeight(type, line, in v);
        // The measured width counts the pixel of padding.
        SetContentWidth(ref v, Math.Floor((width - v.Zoom) * 64) / 64, borderBox);
        SetContentHeight(ref v, inner + (2 * v.Zoom), borderBox, stretchable: true);
        // An author height taller than the row centers the row in it, as Chrome does.
        CenterVertically(ref v, inner + (2 * v.Zoom), borderBox);
        SingleLine(ref v);
        if (Form?.Picker is { } pk && pk.Index == element.Index)
        {
            OpenPopupOwner(ref v);
            // Chrome 156 draws no focus ring on a date field while its popup is open.
            v.OutlineStyle = BorderStyleKind.None;
            v.OutlineAuto = false;
        }
    }

    // Chrome for Android (measured in an API 35 emulator): a date, time, month, week or datetime-local input is a field with the style sheet's
    // padding (1 px, 2 px) and a 1 px border, 10 em wide (15 em for datetime-local) and one line plus 2 px high, whatever the value or the font.
    // It shows its value as plain text and a drop-down chevron, and a tap opens the system picker, so no editable fields are laid out.
    private void AdjustPhoneTemporal(Node element, ref ComputedValues v, Layout.IFontProvider? fonts, bool borderBox, TemporalType type)
    {
        ComputedStyle? authored = _current.IsNull ? null : _current.GetStyle(element);
        if (v.Cursor == CursorKind.Text && (authored is null || !AppearanceDisabling.IsAuthorDeclared(authored, "cursor")))
        {
            v.Cursor = CursorKind.Default;
        }

        double line = FormMetrics.UsedLineHeight(fonts, in v);
        double width = Math.Floor((type == TemporalType.DateTimeLocal ? 15 : 10) * v.FontSize * 64) / 64;
        SetContentWidth(ref v, width, borderBox);
        SetContentHeight(ref v, line + (2 * v.Zoom), borderBox, stretchable: true);
        CenterVertically(ref v, line + (2 * v.Zoom), borderBox);
        SingleLine(ref v);
        if (Form?.Picker is { } pk && pk.Index == element.Index)
        {
            OpenPopupOwner(ref v);
            v.OutlineStyle = BorderStyleKind.None;
            v.OutlineAuto = false;
        }
    }

    // Safari on iOS (iOS simulator): a date, time, month, week or datetime-local input is a grey pill as wide as its text plus 5 px each side, with
    // the value as plain text (an empty one is as wide as a date would be) and no chevron; a tap opens the system picker.
    private void AdjustIosTemporal(Node element, ref ComputedValues v, Layout.IFontProvider? fonts, bool borderBox, TemporalType type)
    {
        ComputedStyle? authored = _current.IsNull ? null : _current.GetStyle(element);
        if (v.Cursor == CursorKind.Text && (authored is null || !AppearanceDisabling.IsAuthorDeclared(authored, "cursor")))
        {
            v.Cursor = CursorKind.Default;
        }

        double line = FormMetrics.UsedLineHeight(fonts, in v);
        SetContentWidth(ref v, Math.Ceiling(IosTemporalWidth(fonts, in v, type)), borderBox);
        SetContentHeight(ref v, line, borderBox, stretchable: true);
        CenterVertically(ref v, line, borderBox);
        SingleLine(ref v);
        if (Form?.Picker is { } pk && pk.Index == element.Index)
        {
            OpenPopupOwner(ref v);
            v.OutlineStyle = BorderStyleKind.None;
            v.OutlineAuto = false;
        }
    }

    private static readonly string[] ShortMonthNames = ["Jan", "Feb", "Mar", "Apr", "May", "Jun", "Jul", "Aug", "Sep", "Oct", "Nov", "Dec"];

    // Safari sizes the pill for the widest text its kind can show, whatever the value (86, 61, 102, 94 and 151 px at 11 px for date, time, month,
    // week and datetime-local, the same filled or empty): the widest month name or day-first date with the widest digits, a two-digit hour
    // with the wider of AM and PM.
    private static double IosTemporalWidth(Layout.IFontProvider? fonts, in ComputedValues v, TemporalType type)
    {
        double date = 0, time = Math.Max(Measure(fonts, "00:00\u202fAM", in v), Measure(fonts, "00:00\u202fPM", in v));
        int dateChars = 0;
        switch (type)
        {
            case TemporalType.Time:
                return time + (8 * Spacing(in v));
            case TemporalType.Month:
                foreach (string m in MonthNames)
                {
                    date = Math.Max(date, Measure(fonts, m + " 0000", in v) + ((m.Length + 5) * Spacing(in v)));
                }

                return date;
            case TemporalType.Week:
                return Measure(fonts, "Week 00, 0000", in v) + (13 * Spacing(in v));
            default:
                foreach (string m in ShortMonthNames)
                {
                    date = Math.Max(date, Measure(fonts, m + " 00, 0000", in v));
                }

                dateChars = 12;
                date += dateChars * Spacing(in v);
                return type == TemporalType.DateTimeLocal ? date + Measure(fonts, " at ", in v) + (4 * Spacing(in v)) + time + (8 * Spacing(in v)) : date;
        }
    }

    // The letter spacing of a control, in px (Safari's small text is tracked a little wider than the stand-in font).
    private static double Spacing(in ComputedValues v) => v.LetterSpacing.Kind == LengthKind.Px ? v.LetterSpacing.Value : 0;

    private static readonly string[] MonthNames = ["January", "February", "March", "April", "May", "June", "July", "August", "September", "October", "November", "December"];

    // The value the way Safari writes it ("Dec 12, 2026", "1:45 PM" with a narrow no-break space, "Dec 12, 2026 at 1:45 PM", "December 2026",
    // "Week 50, 2026"); a value still being typed, with a field unfilled, is shown as the fields have it.
    private static string IosValueText(TemporalEditor ed, TemporalType type)
    {
        if (ed.IsEmpty)
        {
            return string.Empty;
        }

        int year = -1, month = -1, day = -1, week = -1, hour = -1, minute = -1;
        string meridiem = "AM";
        for (int i = 0; i < ed.FieldCount; i++)
        {
            string t = ed.FieldText(i);
            switch (ed.FieldAt(i))
            {
                case TemporalField.Year when int.TryParse(t, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int y):
                    year = y;
                    break;
                case TemporalField.Month when int.TryParse(t, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int m):
                    month = m;
                    break;
                case TemporalField.Day when int.TryParse(t, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int d):
                    day = d;
                    break;
                case TemporalField.Week when int.TryParse(t, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int w):
                    week = w;
                    break;
                case TemporalField.Hour when int.TryParse(t, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int h):
                    hour = h;
                    break;
                case TemporalField.Minute when int.TryParse(t, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int n):
                    minute = n;
                    break;
                case TemporalField.Meridiem:
                    meridiem = t.StartsWith('P') || t.StartsWith('p') ? "PM" : "AM";
                    break;
            }
        }

        var inv = System.Globalization.CultureInfo.InvariantCulture;
        string time = hour >= 0 && minute >= 0 ? string.Create(inv, $"{hour}:{minute:00}\u202f{meridiem}") : string.Empty;
        bool monthOk = month is >= 1 and <= 12;
        string date = type switch
        {
            TemporalType.Month when monthOk && year >= 0 => string.Create(inv, $"{MonthNames[month - 1]} {year}"),
            TemporalType.Week when week >= 0 && year >= 0 => string.Create(inv, $"Week {week}, {year}"),
            TemporalType.Date or TemporalType.DateTimeLocal when monthOk && day >= 0 && year >= 0 => string.Create(inv, $"{MonthNames[month - 1].AsSpan(0, 3)} {day}, {year}"),
            _ => string.Empty,
        };
        return type switch
        {
            TemporalType.Time => time,
            TemporalType.DateTimeLocal => date.Length > 0 && time.Length > 0 ? date + " at " + time : string.Empty,
            _ => date,
        };
    }

    // The value inside an iOS pill, on one line; an empty field shows nothing.
    private void AddIosTemporalText(int idx, TemporalEditor ed, in ComputedValues owner)
    {
        double line = FormMetrics.UsedLineHeight(_tree.Styles.Fonts, in owner);
        (StyleId wrapBase, ComputedValues w) = Start(idx, DisplayType.Block);
        w.BoxSizing = BoxSizingKind.BorderBox;
        w.Direction = DirectionKind.Ltr;
        w.Width = Length.FromPercent(100);
        w.Height = Length.FromPx(line);
        w.OverflowX = w.OverflowY = OverflowKind.Hidden;
        w.LineHeight = Length.FromPx(line);
        SingleLine(ref w);
        int wrap = Finish(idx, wrapBase, in w);
        if (wrap >= 0)
        {
            string text = IosValueText(ed, ed.Type);
            AddText(wrap, text.Length > 0 ? text : PhoneTemporalText(ed));
        }
    }

    // The value as the phone's field shows it: the fields and the text between them without placeholders, and an hour with no leading zero.
    private static string PhoneTemporalText(TemporalEditor ed)
    {
        if (ed.IsEmpty)
        {
            return string.Empty;
        }

        var sb = new System.Text.StringBuilder(SeparatorText(ed, -1));
        for (int i = 0; i < ed.FieldCount; i++)
        {
            string text = ed.FieldText(i);
            if (ed.FieldAt(i) == TemporalField.Hour && text.Length == 2 && text[0] == '0')
            {
                text = text.Substring(1);
            }

            sb.Append(text).Append(SeparatorText(ed, i));
        }

        return sb.ToString();
    }

    // The popup is positioned against its input and must not be clipped by it.
    private static void OpenPopupOwner(ref ComputedValues v)
    {
        if (v.Position == PositionKind.Static)
        {
            v.Position = PositionKind.Relative;
        }

        v.OverflowX = OverflowKind.Visible;
        v.OverflowY = OverflowKind.Visible;
    }

    // An input with an open popup (a color input, a datalist's text field) is its popup's positioning context.
    private StyleId ApplyOpenPicker(Node element, StyleId style)
    {
        if (Form?.Picker is not { } pk || pk.Index != element.Index)
        {
            return style;
        }

        ref readonly ComputedValues current = ref _tree.Styles[style];
        return current.Display.IsNone || (current.Position != PositionKind.Static && current.OverflowX == OverflowKind.Visible && current.OverflowY == OverflowKind.Visible)
            ? style
            : OpenPickerStyle(style);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private StyleId OpenPickerStyle(StyleId style)
    {
        ComputedValues v = _tree.Styles[style];
        OpenPopupOwner(ref v);
        return _tree.Styles.Derive(style, in v);
    }

    // ------------------------------------------------------------------ the fields of a date or time input

    private (StyleId Base, ComputedValues V) Start(int parent, DisplayType display)
    {
        StyleId s = _tree.Styles.GetAnonymous(_tree.StyleOf(parent), display);
        return (s, _tree.Styles[s]);
    }

    private int Finish(int parent, StyleId s, in ComputedValues v) => _tree.NewNode(StyledNodeKind.Element, parent, _tree.Styles.Derive(s, in v), -1);

    private void AddText(int parent, string text)
    {
        if (text.Length == 0)
        {
            return;
        }

        int t = _tree.NewNode(StyledNodeKind.Text, parent, _tree.Styles.GetAnonymous(_tree.StyleOf(parent), DisplayType.Inline), -1);
        if (t >= 0)
        {
            _tree.SetText(t, text);
        }
    }

    private void AddTemporalParts(Node element, int idx, TemporalType type)
    {
        StyleTable table = _tree.Styles;
        ComputedValues owner = table[_tree.StyleOf(idx)];
        TemporalEditor ed = EditorForRender(element, type);
        bool disabled = element.Matches(DisabledSelector);
        if (FormTheme == FormTheme.Android)
        {
            AddPhoneTemporalText(idx, ed, in owner);
            return;
        }

        if (FormTheme == FormTheme.Ios)
        {
            AddIosTemporalText(idx, ed, in owner);
            return;
        }

        bool focused = !disabled && Form is not null && Form.TemporalFocus == element.Index;
        double line = FormMetrics.UsedLineHeight(table.Fonts, in owner);
        double icon = IconHeight(type, line, in owner);

        (StyleId wrapBase, ComputedValues w) = Start(idx, new DisplayType(OuterDisplay.Block, InnerDisplay.Flex));
        w.BoxSizing = BoxSizingKind.BorderBox;
        // The fields of the en-US order and the picker indicator keep their left-to-right order in a right-to-left page (Chrome's capture).
        w.Direction = DirectionKind.Ltr;
        double zoom = owner.Zoom;
        w.PaddingTop = w.PaddingBottom = Length.FromPx(zoom);
        w.AlignItems = AlignKind.Center;
        w.Width = Length.FromPercent(100);
        w.Height = Length.FromPx(icon + (2 * zoom));
        int wrap = Finish(idx, wrapBase, in w);
        if (wrap < 0)
        {
            return;
        }

        (StyleId fieldsBase, ComputedValues fb) = Start(wrap, DisplayType.Block);
        fb.FlexGrow = 1;
        fb.FlexShrink = 1;
        fb.FlexBasis = Length.FromPercent(0);
        fb.MinWidth = Length.Zero;
        fb.OverflowX = fb.OverflowY = OverflowKind.Hidden;
        fb.LineHeight = Length.FromPx(line);
        SingleLine(ref fb);
        int fields = Finish(wrap, fieldsBase, in fb);
        if (fields < 0)
        {
            return;
        }

        AddText(fields, SeparatorText(ed, -1));
        for (int i = 0; i < ed.FieldCount; i++)
        {
            (StyleId fieldBase, ComputedValues f) = Start(fields, DisplayType.Inline);
            f.PaddingLeft = f.PaddingRight = Length.FromPx(FieldPadding * zoom);
            f.Control = ControlKind.TemporalField;
            f.ControlFraction = i;
            f.Cursor = CursorKind.Default;
            if (disabled)
            {
                f.Color = f.DarkScheme ? Rgba(255, 255, 255, 0.3f) : Rgba(84, 84, 84);
            }

            if (focused && ed.Active == i)
            {
                f.BackgroundColor = Rgba(51, 103, 209);
                f.Color = Rgba(255, 255, 255);
            }

            int field = Finish(fields, fieldBase, in f);
            if (field >= 0)
            {
                AddText(field, ed.FieldText(i));
            }

            AddText(fields, SeparatorText(ed, i));
        }

        (StyleId indBase, ComputedValues ind) = Start(wrap, DisplayType.Block);
        ind.BoxSizing = BoxSizingKind.BorderBox;
        double indWidth = type == TemporalType.Time ? icon + (2 * zoom) : owner.FontSize + (4 * zoom);
        ind.Width = Length.FromPx(indWidth);
        ind.Height = Length.FromPx(Math.Min(icon, type == TemporalType.Time ? icon : 15 * zoom));
        ind.FlexShrink = 0;
        ind.MarginLeft = Length.FromPx(type == TemporalType.Time ? 8 * zoom : 0);
        if (disabled || element.HasAttribute("readonly"))
        {
            // Chrome 156 draws no calendar or clock on a disabled or read-only field; the room stays.
            ind.Visibility = VisibilityKind.Hidden;
        }

        ind.Control = type == TemporalType.Time ? ControlKind.ClockIndicator : ControlKind.DateIndicator;
        ind.Appearance = AppearanceKind.Auto;
        ind.ControlState = disabled ? ControlStates.Disabled : ControlStates.None;
        if (focused && ed.OnIndicator)
        {
            ind.OutlineStyle = BorderStyleKind.Solid;
            ind.OutlineAuto = false;
            ind.OutlineWidth = 2;
            ind.OutlineColor = Rgba(16, 16, 16);
            ind.OutlineOffset = 0;
        }
        _ = Finish(wrap, indBase, in ind);
    }

    // The text of a phone's date field, inset 4 px from the field's padding edge and clear of the chevron the painter draws at the end.
    private void AddPhoneTemporalText(int idx, TemporalEditor ed, in ComputedValues owner)
    {
        double line = FormMetrics.UsedLineHeight(_tree.Styles.Fonts, in owner);
        double zoom = owner.Zoom;
        (StyleId wrapBase, ComputedValues w) = Start(idx, DisplayType.Block);
        w.BoxSizing = BoxSizingKind.BorderBox;
        w.Direction = DirectionKind.Ltr;
        w.PaddingTop = w.PaddingBottom = Length.FromPx(zoom);
        w.PaddingLeft = Length.FromPx(4 * zoom);
        w.PaddingRight = Length.FromPx(20 * zoom);
        w.Width = Length.FromPercent(100);
        w.Height = Length.FromPx(line + (2 * zoom));
        w.OverflowX = w.OverflowY = OverflowKind.Hidden;
        w.LineHeight = Length.FromPx(line);
        SingleLine(ref w);
        int wrap = Finish(idx, wrapBase, in w);
        if (wrap >= 0)
        {
            AddText(wrap, PhoneTemporalText(ed));
        }
    }

    // ------------------------------------------------------------------ popups

    private int PopupRoot(Node element, int idx, double width, bool full, bool bubble = false, bool calendar = false)
    {
        StyleTable table = _tree.Styles;
        (StyleId b, ComputedValues v) = Start(idx, new DisplayType(OuterDisplay.Block, InnerDisplay.Flow));
        bool dark = v.DarkScheme;
        v.Position = PositionKind.Absolute;
        // A date popup starts at its owner's border edge, as Chrome 156 puts it (a date input has a 2 px border).
        v.Left = Length.FromPx(full ? -1 : (Form?.Picker is { Kind: PickerKind.DateTime } ? -2 : 0));
        if (full)
        {
            v.Right = Length.FromPx(-1);
        }
        else
        {
            v.Width = Length.FromPx(width);
        }

        double shiftY = Form?.Picker?.ShiftY ?? 0;
        if (Form?.Picker is { Above: true })
        {
            v.Top = Length.Auto;
            v.Bottom = Length.FromPercent(100);
            v.MarginBottom = Length.FromPx(1 - shiftY);
        }
        else
        {
            v.Top = Length.FromPercent(100);
            v.MarginTop = Length.FromPx(1 + shiftY);
        }

        if (!full)
        {
            v.MarginLeft = Length.FromPx(Form?.Picker?.ShiftX ?? 0);
        }

        v.BoxSizing = BoxSizingKind.BorderBox;
        v.ZIndexAuto = false;
        v.ZIndex = int.MaxValue;
        v.BackgroundColor = dark ? Rgba(59, 59, 59) : Rgba(255, 255, 255);
        v.Color = dark ? Rgba(255, 255, 255) : Rgba(0, 0, 0);
        v.BorderTopWidth = v.BorderRightWidth = v.BorderBottomWidth = v.BorderLeftWidth = 1;
        v.BorderTopStyle = v.BorderRightStyle = v.BorderBottomStyle = v.BorderLeftStyle = BorderStyleKind.Solid;
        v.BorderTopColor = v.BorderRightColor = v.BorderBottomColor = v.BorderLeftColor = dark ? Rgba(133, 133, 133) : Rgba(118, 118, 118);
        v.FontSize = 13.333;
        v.FontWeight = 400;
        v.LineHeight = Length.Auto;
        v.WhiteSpaceCollapse = WhiteSpaceCollapseKind.Collapse;
        v.TextAlign = TextAlignKind.Left;
        v.Cursor = CursorKind.Default;
        v.PaddingTop = v.PaddingBottom = v.PaddingLeft = v.PaddingRight = Length.FromPx(full ? 0 : 8);
        if (calendar)
        {
            // Chrome's calendar: a light 1 px border, 10 px at the sides, 7 columns of 28 px.
            v.PaddingTop = Length.FromPx(8);
            v.PaddingBottom = Length.FromPx(5);
            v.PaddingLeft = v.PaddingRight = Length.FromPx(10);
            v.FontSize = 12 * v.Zoom;
            if (!dark)
            {
                v.BorderTopColor = v.BorderRightColor = v.BorderBottomColor = v.BorderLeftColor = Rgba(191, 191, 191);
            }
        }

        v.Control = ControlKind.SelectPopup;
        if (bubble)
        {
            v.Width = Length.Auto;
            v.MinWidth = Length.FromPx(160);
            v.MaxWidth = Length.FromPx(320);
            v.PaddingTop = v.PaddingBottom = Length.FromPx(6);
            v.PaddingLeft = v.PaddingRight = Length.FromPx(10);
            v.BorderTopLeftRadius = v.BorderTopRightRadius = v.BorderBottomLeftRadius = v.BorderBottomRightRadius = new CornerRadius(Length.FromPx(4), Length.FromPx(4));
            v.BorderTopColor = v.BorderRightColor = v.BorderBottomColor = v.BorderLeftColor = Rgba(255, 140, 0);
            v.WhiteSpaceCollapse = WhiteSpaceCollapseKind.Collapse;
            v.TextWrapMode = TextWrapModeKind.Wrap;
            v.PointerEvents = PointerEventsKind.None;
        }

        _ = table;
        return Finish(idx, b, in v);
    }

    private void AddPickerPopup(Node element, int idx, PickerState pk)
    {
        switch (pk.Kind)
        {
            case PickerKind.DateTime:
                AddCalendarPopup(element, idx, pk);
                break;
            case PickerKind.Color:
                AddColorPopup(element, idx, pk);
                break;
            case PickerKind.Validation:
                AddValidationBubble(element, idx, pk);
                break;
            default:
                AddDataListPopup(element, idx, pk);
                break;
        }
    }

    private int Cell(int parent, string text, ControlKind kind, double id, bool selected, bool cursor, bool dim, double width, double height, bool bold = false, AlignKind justify = AlignKind.Center, ColorValue? color = null, double padLeft = 0, bool shrinkToText = false, double padRight = 0)
    {
        (StyleId b, ComputedValues v) = Start(parent, new DisplayType(OuterDisplay.Block, InnerDisplay.Flex));
        v.BoxSizing = BoxSizingKind.BorderBox;
        v.Width = width > 0 ? Length.FromPx(width) : Length.Auto;
        v.Height = Length.FromPx(height);
        v.FlexGrow = width > 0 || shrinkToText ? 0 : 1;
        if (width <= 0 && !shrinkToText)
        {
            // Equal columns whatever the text: a flex basis of the content would make "7" and "10" differ.
            v.FlexBasis = Length.FromPx(0);
        }

        v.FlexShrink = 0;
        v.JustifyContent = justify;
        v.AlignItems = AlignKind.Center;
        v.TextAlign = TextAlignKind.Center;
        v.FontWeight = bold ? 700 : 400;
        if (padLeft > 0)
        {
            v.PaddingLeft = Length.FromPx(padLeft);
        }

        if (padRight > 0)
        {
            v.PaddingRight = Length.FromPx(padRight);
        }

        v.Control = kind;
        v.ControlFraction = id;
        v.Appearance = AppearanceKind.None;
        v.Cursor = CursorKind.Auto;
        if (dim)
        {
            v.Color = v.DarkScheme ? Rgba(150, 150, 150) : Rgba(118, 118, 118);
        }

        if (color is { } c0)
        {
            v.Color = c0;
        }

        if (selected)
        {
            v.BackgroundColor = Rgba(0, 117, 255);
            v.Color = Rgba(255, 255, 255);
            v.FontWeight = 700;
            v.BorderTopLeftRadius = v.BorderTopRightRadius = v.BorderBottomLeftRadius = v.BorderBottomRightRadius = new CornerRadius(Length.FromPx(3), Length.FromPx(3));
        }

        if (cursor)
        {
            // The keyboard cursor is a 2 px dark ring, as in Chrome.
            v.BorderTopWidth = v.BorderRightWidth = v.BorderBottomWidth = v.BorderLeftWidth = 2;
            v.BorderTopStyle = v.BorderRightStyle = v.BorderBottomStyle = v.BorderLeftStyle = BorderStyleKind.Solid;
            v.BorderTopColor = v.BorderRightColor = v.BorderBottomColor = v.BorderLeftColor = v.DarkScheme ? Rgba(255, 255, 255) : Rgba(16, 16, 16);
            v.BorderTopLeftRadius = v.BorderTopRightRadius = v.BorderBottomLeftRadius = v.BorderBottomRightRadius = new CornerRadius(Length.FromPx(3), Length.FromPx(3));
        }

        int c = Finish(parent, b, in v);
        if (c >= 0)
        {
            AddText(c, text);
        }

        return c;
    }

    // The month and year (or year) as a button with Chrome's small caret, and the space that pushes the arrows to the right.
    private void TitleWithCaret(int row, string title)
    {
        _ = Cell(row, title, ControlKind.PickerNav, 0, false, false, false, 0, 28, bold: true, justify: AlignKind.FlexStart, shrinkToText: true);
        (StyleId b, ComputedValues v) = Start(row, new DisplayType(OuterDisplay.Block, InnerDisplay.Flow));
        v.Width = Length.Zero;
        v.Height = Length.Zero;
        v.MarginLeft = Length.FromPx(5);
        v.BorderTopWidth = 4;
        v.BorderLeftWidth = v.BorderRightWidth = 4;
        v.BorderTopStyle = BorderStyleKind.Solid;
        v.BorderLeftStyle = v.BorderRightStyle = BorderStyleKind.Solid;
        v.BorderTopColor = v.DarkScheme ? Rgba(255, 255, 255) : Rgba(0, 0, 0);
        v.BorderLeftColor = v.BorderRightColor = Rgba(0, 0, 0, 0f);
        v.Control = ControlKind.PickerNav;
        v.ControlFraction = 0;
        v.Cursor = CursorKind.Auto;
        v.FlexShrink = 0;
        _ = Finish(row, b, in v);
        _ = Cell(row, string.Empty, ControlKind.PickerNav, 0, false, false, false, 0, 28);
    }

    private int Row(int parent, double height = 0, double marginTop = 0)
    {
        (StyleId b, ComputedValues v) = Start(parent, new DisplayType(OuterDisplay.Block, InnerDisplay.Flex));
        v.Width = Length.FromPercent(100);
        if (height > 0)
        {
            v.Height = Length.FromPx(height);
        }

        v.AlignItems = AlignKind.Center;
        if (marginTop > 0)
        {
            v.MarginTop = Length.FromPx(marginTop);
        }

        return Finish(parent, b, in v);
    }

    private static readonly string[] s_months =
        ["January", "February", "March", "April", "May", "June", "July", "August", "September", "October", "November", "December"];

    private static readonly string[] s_monthShort = ["Jan", "Feb", "Mar", "Apr", "May", "Jun", "Jul", "Aug", "Sep", "Oct", "Nov", "Dec"];

    private void AddCalendarPopup(Node element, int idx, PickerState pk)
    {
        TemporalType type = TemporalInputs.TypeOf(element);
        TemporalEditor ed = EditorForRender(element, type);
        string current = ed.Value;
        TemporalValues.TryToNumber(type, current, out long currentNumber);
        bool hasValue = current.Length > 0;
        // A time popup gets wider by each column its step or value adds.
        int extra = (ed.HasField(TemporalField.Second) ? 1 : 0) + (ed.HasField(TemporalField.Millisecond) ? 1 : 0);
        int root = PopupRoot(element, idx, type == TemporalType.Time ? 140 + (extra * 46) : 218, full: false, calendar: type != TemporalType.Time);
        if (root < 0)
        {
            return;
        }

        if (type != TemporalType.Time)
        {
            if (type == TemporalType.Month)
            {
                AddMonthGrid(root, ed, pk, currentNumber, hasValue);
            }
            else
            {
                AddDayGrid(root, ed, pk, type, current, hasValue);
            }
        }

        if (type is TemporalType.Time or TemporalType.DateTimeLocal)
        {
            AddTimeColumns(root, ed, pk);
        }
    }

    private void AddDayGrid(int root, TemporalEditor ed, PickerState pk, TemporalType type, string current, bool hasValue)
    {
        int row = Row(root, 28);
        if (row >= 0)
        {
            string title = s_months[Math.Clamp(pk.ViewMonth, 1, 12) - 1] + " " + pk.ViewYear.ToString(System.Globalization.CultureInfo.InvariantCulture);
            TitleWithCaret(row, title);
            CursorBounds(type, ed, out long low, out long high);
            long firstOfMonth = TemporalValues.DaysFromCivil(pk.ViewYear, pk.ViewMonth, 1);
            AddArrows(row, back: low < firstOfMonth, forward: high >= firstOfMonth + TemporalValues.DaysInMonth(pk.ViewYear, pk.ViewMonth));
        }

        int head = Row(root, 24, marginTop: 11);
        if (head >= 0)
        {
            string days = "SMTWTFS";
            if (type == TemporalType.Week)
            {
                _ = Cell(head, "Wk", ControlKind.PickerNav, 0, false, false, true, 28, 24);
            }

            for (int d = 0; d < 7; d++)
            {
                _ = Cell(head, days[d].ToString(), ControlKind.PickerNav, 0, false, false, false, 0, 24);
            }
        }

        CursorBounds(type, ed, out long min, out long max);

        // The first cell is the Sunday on or before the first of the month.
        long first = TemporalValues.DaysFromCivil(pk.ViewYear, pk.ViewMonth, 1);
        long start = first - TemporalValues.DayOfWeek(first);
        long selected = long.MinValue;
        long selectedWeek = long.MinValue;
        if (hasValue)
        {
            if (type == TemporalType.Week)
            {
                TemporalValues.TryToNumber(type, current, out long ms);
                selectedWeek = ms / 86_400_000L;
            }
            else
            {
                TemporalValues.TryToNumber(type == TemporalType.DateTimeLocal ? TemporalType.Date : type, type == TemporalType.DateTimeLocal ? current[..Math.Min(10, current.Length)] : current, out long ms);
                selected = ms / 86_400_000L;
            }
        }

        for (int w = 0; w < 6; w++)
        {
            int r = Row(root, 28, marginTop: w == 0 ? 3 : 0);
            if (r < 0)
            {
                continue;
            }

            long rowStart = start + (w * 7L);
            if (type == TemporalType.Week)
            {
                long monday = rowStart + 1;
                TemporalValues.WeekOfDays(monday, out _, out int wk);
                _ = Cell(r, wk.ToString(System.Globalization.CultureInfo.InvariantCulture), ControlKind.PickerItem, monday, false, false, true, 28, 28);
            }

            for (int d = 0; d < 7; d++)
            {
                long day = rowStart + d;
                TemporalValues.CivilFromDays(day, out _, out int month, out int dom);
                bool sel = type == TemporalType.Week ? selectedWeek == rowStart + 1 : selected == day;
                bool cur = type == TemporalType.Week ? pk.Cursor == rowStart + 1 : pk.Cursor == day;
                long at = type == TemporalType.Week ? rowStart + 1 : day;
                _ = Cell(r, dom.ToString(System.Globalization.CultureInfo.InvariantCulture), ControlKind.PickerItem, day, sel, cur, month != pk.ViewMonth, 0, 28, color: at < min || at > max ? s_outOfRange : null);
            }
        }

        int foot = Row(root, 28, marginTop: 3);
        if (foot >= 0)
        {
            _ = Cell(foot, "Clear", ControlKind.PickerNav, 2, false, false, false, 0, 28, justify: AlignKind.FlexStart, color: Rgba(0, 120, 212), padLeft: 11);
            AddTodayButton(foot, pk, type, min, max);
        }
    }

    private void AddMonthGrid(int root, TemporalEditor ed, PickerState pk, long currentMonths, bool hasValue)
    {
        int row = Row(root, 28);
        if (row >= 0)
        {
            TitleWithCaret(row, pk.ViewYear.ToString(System.Globalization.CultureInfo.InvariantCulture));
            CursorBounds(TemporalType.Month, ed, out long low, out long high);
            long january = (pk.ViewYear - 1970L) * 12;
            AddArrows(row, back: low < january, forward: high >= january + 12);
        }

        CursorBounds(TemporalType.Month, ed, out long min, out long max);
        for (int r = 0; r < 3; r++)
        {
            int rr = Row(root, 40);
            if (rr < 0)
            {
                continue;
            }

            for (int c = 0; c < 4; c++)
            {
                int m = (r * 4) + c;
                long months = ((pk.ViewYear - 1970L) * 12) + m;
                _ = Cell(rr, s_monthShort[m], ControlKind.PickerItem, months, hasValue && months == currentMonths, pk.Cursor == months && !(hasValue && months == currentMonths), false, 0, 40, color: months < min || months > max ? s_outOfRange : null);
            }
        }

        int foot = Row(root, 28, marginTop: 3);
        if (foot >= 0)
        {
            _ = Cell(foot, "Clear", ControlKind.PickerNav, 2, false, false, false, 0, 28, justify: AlignKind.FlexStart, color: Rgba(0, 120, 212), padLeft: 11);
            AddTodayButton(foot, pk, TemporalType.Month, min, max);
        }
    }

    // The arrows to the month (or year) before and after; one with nothing in range there is greyed, and marked by 1.5 in place of 1.
    private void AddArrows(int row, bool back, bool forward)
    {
        _ = Cell(row, string.Empty, ControlKind.PickerNav, back ? -1 : -1.5, false, false, false, 28, 28);
        _ = Cell(row, string.Empty, ControlKind.PickerNav, forward ? 1 : 1.5, false, false, false, 28, 28);
    }

    private static readonly ColorValue s_outOfRange = Rgba(189, 189, 189);

    // The first and last entry of the calendar that min and max allow, in the units of the popup's cursor.
    private static void CursorBounds(TemporalType type, TemporalEditor ed, out long min, out long max)
    {
        min = TemporalValues.TryCursorOf(type, ed.Min, out long lo) ? lo : long.MinValue;
        max = TemporalValues.TryCursorOf(type, ed.Max, out long hi) ? hi : long.MaxValue;
    }

    // "Today", "This week" or "This month", shown when the host gave a clock and greyed when today is out of range.
    private void AddTodayButton(int foot, PickerState pk, TemporalType type, long min, long max)
    {
        if (pk.Today == long.MinValue)
        {
            return;
        }

        string text = type == TemporalType.Month ? "This month" : type == TemporalType.Week ? "This week" : "Today";
        ColorValue color = pk.Today < min || pk.Today > max ? s_outOfRange : Rgba(0, 120, 212);
        _ = Cell(foot, text, ControlKind.PickerNav, 3, false, false, false, 0, 28, justify: AlignKind.FlexEnd, color: color, padRight: 11);
    }

    // The time columns: hours, minutes and AM/PM. An item's id is 1000 + hour (1 to 12), 2000 + minute, 3000 + 0 or 1.
    private void AddTimeColumns(int root, TemporalEditor ed, PickerState pk)
    {
        TemporalEditor.PickerTimeParts(ed, pk.NowSeconds, out int hour12, out int minute, out int meridiem);
        (StyleId b, ComputedValues v) = Start(root, new DisplayType(OuterDisplay.Block, InnerDisplay.Flex));
        v.Width = Length.FromPercent(100);
        v.Height = Length.FromPx(160);
        int cols = Finish(root, b, in v);
        if (cols < 0)
        {
            return;
        }

        int column = Column(cols);
        for (int h = 1; h <= 12; h++)
        {
            _ = Cell(column, h.ToString("00", System.Globalization.CultureInfo.InvariantCulture), ControlKind.PickerItem, 1000 + h, h == hour12, false, false, 0, 24);
        }

        column = Column(cols);
        for (int m = 0; m < 60; m++)
        {
            _ = Cell(column, m.ToString("00", System.Globalization.CultureInfo.InvariantCulture), ControlKind.PickerItem, 2000 + m, m == minute, false, false, 0, 24);
        }

        int now = pk.NowSeconds;
        if (ed.HasField(TemporalField.Second))
        {
            int second = ed.FieldValue(TemporalField.Second);
            second = second < 0 && now >= 0 ? now % 60 : second;
            column = Column(cols);
            for (int s = 0; s < 60; s++)
            {
                _ = Cell(column, s.ToString("00", System.Globalization.CultureInfo.InvariantCulture), ControlKind.PickerItem, 4000 + s, s == second, false, false, 0, 24);
            }
        }

        if (ed.HasField(TemporalField.Millisecond))
        {
            // Chrome 156 lists the hundreds only.
            int millisecond = ed.FieldValue(TemporalField.Millisecond);
            millisecond = millisecond < 0 && now >= 0 ? 0 : millisecond;
            column = Column(cols);
            for (int m = 0; m < 1000; m += 100)
            {
                _ = Cell(column, m.ToString("000", System.Globalization.CultureInfo.InvariantCulture), ControlKind.PickerItem, 5000 + m, m == millisecond, false, false, 0, 24);
            }
        }

        column = Column(cols);
        _ = Cell(column, "AM", ControlKind.PickerItem, 3000, meridiem == 0, false, false, 0, 24);
        _ = Cell(column, "PM", ControlKind.PickerItem, 3001, meridiem == 1, false, false, 0, 24);
    }

    private int Column(int parent)
    {
        (StyleId b, ComputedValues v) = Start(parent, DisplayType.Block);
        v.Width = Length.FromPx(0);
        v.FlexGrow = 1;
        v.FlexShrink = 1;
        v.FlexBasis = Length.FromPercent(0);
        v.Height = Length.FromPercent(100);
        v.OverflowY = OverflowKind.Auto;
        v.Control = ControlKind.PickerColumn;
        return Finish(parent, b, in v);
    }

    // ------------------------------------------------------------------ color popup

    /// <summary>The palette of the color popup: 5 rows of 12 hues from light to dark, then 12 grays; the id of a swatch is its 24-bit color.</summary>
    internal static int PaletteColor(int index)
    {
        if (index >= 60)
        {
            int g = (index - 60) * 255 / 11;
            return (g << 16) | (g << 8) | g;
        }

        int row = index / 12, hue = (index % 12) * 30;
        double l = 0.85 - (row * 0.15);
        const double S = 0.85;
        double c = (1 - Math.Abs((2 * l) - 1)) * S;
        double h6 = hue / 60.0;
        double x = c * (1 - Math.Abs((h6 % 2) - 1));
        double m = l - (c / 2);
        (double r, double g2, double b) = h6 switch
        {
            < 1 => (c, x, 0.0),
            < 2 => (x, c, 0.0),
            < 3 => (0.0, c, x),
            < 4 => (0.0, x, c),
            < 5 => (x, 0.0, c),
            _ => (c, 0.0, x),
        };
        int R = (int)Math.Round((r + m) * 255), G = (int)Math.Round((g2 + m) * 255), B = (int)Math.Round((b + m) * 255);
        return (R << 16) | (G << 8) | B;
    }

    private void AddColorPopup(Node element, int idx, PickerState pk)
    {
        string current = CurrentColor(element);
        int cur = Convert.ToInt32(current.AsSpan(1).ToString(), 16);
        int root = PopupRoot(element, idx, 12 * 22 + 16, full: false);
        if (root < 0)
        {
            return;
        }

        for (int r = 0; r < 6; r++)
        {
            int row = Row(root, 22);
            if (row < 0)
            {
                continue;
            }

            for (int c = 0; c < 12; c++)
            {
                int index = (r * 12) + c;
                int rgb = PaletteColor(index);
                (StyleId b, ComputedValues v) = Start(row, new DisplayType(OuterDisplay.Block, InnerDisplay.Flow));
                v.BoxSizing = BoxSizingKind.BorderBox;
                v.Width = Length.FromPx(22);
                v.Height = Length.FromPx(22);
                v.FlexShrink = 0;
                v.BackgroundColor = Rgba((rgb >> 16) & 255, (rgb >> 8) & 255, rgb & 255);
                v.BorderTopWidth = v.BorderRightWidth = v.BorderBottomWidth = v.BorderLeftWidth = 2;
                v.BorderTopStyle = v.BorderRightStyle = v.BorderBottomStyle = v.BorderLeftStyle = BorderStyleKind.Solid;
                ColorValue edge = rgb == cur ? Rgba(0, 0, 0) : (pk.Highlight == index ? Rgba(51, 103, 209) : v.BackgroundColor);
                v.BorderTopColor = v.BorderRightColor = v.BorderBottomColor = v.BorderLeftColor = edge;
                v.Control = ControlKind.PickerItem;
                v.ControlFraction = rgb;
                v.Appearance = AppearanceKind.None;
                v.Cursor = CursorKind.Default;
                _ = Finish(row, b, in v);
            }
        }
    }

    // ------------------------------------------------------------------ datalist popup

    private void AddDataListPopup(Node element, int idx, PickerState pk)
    {
        string text = Form is not null && Form.TryGetText(element, out TextEditSession? s) ? s.Editor.Text.ToString() : InitialValue(element, ControlKind.TextField);
        List<DataListItem> items = DataLists.Items(element, text);
        int root = PopupRoot(element, idx, 0, full: true);
        if (root < 0)
        {
            return;
        }

        ComputedValues rv = _tree.Styles[_tree.StyleOf(root)];
        _ = rv;
        for (int i = 0; i < items.Count; i++)
        {
            DataListItem item = items[i];
            (StyleId b, ComputedValues v) = Start(root, new DisplayType(OuterDisplay.Block, InnerDisplay.Flow));
            v.BoxSizing = BoxSizingKind.BorderBox;
            v.PaddingTop = v.PaddingBottom = Length.FromPx(2);
            v.PaddingLeft = v.PaddingRight = Length.FromPx(4);
            v.Control = ControlKind.PickerItem;
            v.ControlFraction = i;
            v.Appearance = AppearanceKind.None;
            v.Cursor = CursorKind.Auto;
            v.WhiteSpaceCollapse = WhiteSpaceCollapseKind.Preserve;
            v.TextWrapMode = TextWrapModeKind.NoWrap;
            if (pk.Highlight == i)
            {
                v.BackgroundColor = v.DarkScheme ? Rgba(153, 200, 255) : Rgba(0, 117, 255);
                v.Color = v.DarkScheme ? Rgba(59, 59, 59) : Rgba(255, 255, 255);
            }

            int row = Finish(root, b, in v);
            if (row >= 0)
            {
                AddText(row, item.Label.Length > 0 && !string.Equals(item.Label, item.Value, StringComparison.Ordinal) ? item.Value + "  " + item.Label : item.Value);
            }
        }
    }

    // The validation bubble (HTML §4.10.20.3 "report the problems"): a small box under the control with the message.
    private void AddValidationBubble(Node element, int idx, PickerState pk)
    {
        int root = PopupRoot(element, idx, 0, full: false, bubble: true);
        if (root >= 0)
        {
            if (pk.Detail.Length == 0)
            {
                AddText(root, pk.Message);
                return;
            }

            AddBubbleLine(root, pk.Message);
            AddBubbleLine(root, pk.Detail);
        }
    }

    private void AddBubbleLine(int parent, string text)
    {
        (StyleId b, ComputedValues v) = Start(parent, DisplayType.Block);
        int line = Finish(parent, b, in v);
        if (line >= 0)
        {
            AddText(line, text);
        }
    }

    // ------------------------------------------------------------------ color input value

    private string CurrentColor(Node element) =>
        Form is not null && Form.TryGetColor(element, out string v) ? v : ColorValues.Sanitize(element.GetAttribute("value"));
}
