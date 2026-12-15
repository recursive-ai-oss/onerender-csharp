using OneRender.Forms;
using OneRender.Layout;
using OneRender.Style;
using OneRender.Tree;
using RecursiveAI.OneHtml;

namespace OneRender.Interaction;

public sealed partial class LayoutQueries
{
    // The parts of a date or time input (HTML rendering, the input type states), a color input and a file input, read from the boxes the engine builds
    // inside them. The sizes follow what Chrome 156 reports for the same parts (docs/forms.md, "Date and time inputs").
    private bool TryGetInputPartRect(Node element, StyledNode input, ControlPart part, out Rect rect)
    {
        rect = default;
        StyledNode first = FirstElementChild(input);
        if (first.IsNull)
        {
            return false;
        }

        if (part < ControlPart.ColorSwatchWrapper)
        {
            return input.Values.Control == ControlKind.Temporal && TemporalPart(element, input, first, part, out rect);
        }

        if (part is ControlPart.FileButton or ControlPart.FileLabel)
        {
            // The button is the first child; the label is the text after it.
            if (part == ControlPart.FileButton)
            {
                rect = GetBoundingClientRect(first);
                return true;
            }

            for (StyledNode c = first.NextSibling; !c.IsNull; c = c.NextSibling)
            {
                if (c.Kind == StyledNodeKind.Text)
                {
                    return TextBox(c, out rect);
                }
            }

            return false;
        }

        if (part is ControlPart.ColorSwatchWrapper or ControlPart.ColorSwatch)
        {
            // The wrapper is the input's only child, the swatch its only child.
            StyledNode wrap = first;
            if (part == ControlPart.ColorSwatchWrapper)
            {
                rect = GetBoundingClientRect(wrap);
                return true;
            }

            StyledNode swatch = FirstElementChild(wrap);
            if (!swatch.IsNull)
            {
                rect = GetBoundingClientRect(swatch);
                return true;
            }
        }

        return false;
    }

    // The union of the text fragments of an engine-made text node (it has no source node to ask a range about).
    private bool TextBox(StyledNode text, out Rect rect)
    {
        rect = default;
        Sync();
        int tb = BoxIndex(text);
        bool any = false;
        for (int i = 0; i < _fragments.Count; i++)
        {
            Fragment f = new(_fragments, i);
            if (f.Kind == FragmentKind.Text && f.Box.Index == tb)
            {
                Rect r = WholeOf(f);
                rect = any ? rect.Union(r) : r;
                any = true;
            }
        }

        return any;
    }

    private static double RightOf(Rect r) => r.X + r.Width;

    private static StyledNode FirstElementChild(StyledNode n)
    {
        for (StyledNode c = n.FirstChild; !c.IsNull; c = c.NextSibling)
        {
            if (c.Kind == StyledNodeKind.Element)
            {
                return c;
            }
        }

        return default;
    }

    private bool TemporalPart(Node element, StyledNode input, StyledNode row, ControlPart part, out Rect rect)
    {
        rect = default;
        StyledNode fields = FirstElementChild(row);
        StyledNode indicator = default;
        for (StyledNode c = fields.IsNull ? default : fields.NextSibling; !c.IsNull; c = c.NextSibling)
        {
            if (c.Kind == StyledNodeKind.Element)
            {
                indicator = c;
                break;
            }
        }

        if (fields.IsNull || indicator.IsNull)
        {
            return false;
        }

        Rect w = GetBoundingClientRect(row);
        Rect f = GetBoundingClientRect(fields);
        double line = f.Height;
        // A time input's clock fills the row; the indicator of the calendar types is a square of the font size plus 4 px, centered in the row.
        bool time = TemporalInputs.TypeOf(element) == TemporalType.Time;
        double side = time ? w.Height : Math.Min(w.Height, (Math.Floor(input.Values.FontSize * 64) / 64) + (4 * input.Values.Zoom));
        var ind = new Rect(w.X + w.Width - side, w.Y + (Math.Floor((w.Height - side) / 2 * 64) / 64), side, side);
        double editH = line + 2;
        double editY = w.Y + (Math.Floor((w.Height - editH) / 2 * 64) / 64);
        // The edit area runs to the indicator, except for a time input, whose edit area is as wide as its fields.
        var edit = new Rect(f.X, editY, ind.X - f.X, editH);
        if (TemporalInputs.TypeOf(element) == TemporalType.Time)
        {
            // A time input keeps 8 px between its edit area and the clock.
            edit = new Rect(edit.X, edit.Y, Math.Max(0, edit.Width - 8), editH);
        }

        switch (part)
        {
            case ControlPart.PickerIndicator:
                rect = ind;
                return true;
            case ControlPart.DateTimeEdit:
                rect = edit;
                return true;
            case ControlPart.DateTimeFieldsWrapper:
            {
                StyledNode last = fields.LastChild;
                double right = last.IsNull ? edit.X : RightOf(GetBoundingClientRect(last));
                rect = new Rect(edit.X, edit.Y, Math.Max(0, right - edit.X), editH);
                return true;
            }
        }

        TemporalField? want = part switch
        {
            ControlPart.DateTimeMonthField => TemporalField.Month,
            ControlPart.DateTimeDayField => TemporalField.Day,
            ControlPart.DateTimeYearField => TemporalField.Year,
            ControlPart.DateTimeWeekField => TemporalField.Week,
            ControlPart.DateTimeHourField => TemporalField.Hour,
            ControlPart.DateTimeMinuteField => TemporalField.Minute,
            ControlPart.DateTimeSecondField => TemporalField.Second,
            ControlPart.DateTimeMillisecondField => TemporalField.Millisecond,
            ControlPart.DateTimeAmPmField => TemporalField.Meridiem,
            _ => null,
        };
        if (want is null)
        {
            return false;
        }

        TemporalEditor ed;
        if (_html is null || !_html.Form.TryGetTemporal(element, out ed!))
        {
            TemporalType type = TemporalInputs.TypeOf(element);
            ed = TemporalInputs.NewEditor(element, type, TemporalInputs.AttributeValue(element, type));
        }

        for (StyledNode c = fields.FirstChild; !c.IsNull; c = c.NextSibling)
        {
            if (c.Kind == StyledNodeKind.Element && c.Values.Control == ControlKind.TemporalField)
            {
                int i = (int)c.Values.ControlFraction;
                if (i >= 0 && i < ed.FieldCount && ed.FieldAt(i) == want)
                {
                    Rect r = GetBoundingClientRect(c);
                    rect = new Rect(r.X, editY, r.Width, line + 1);
                    return true;
                }
            }
        }

        return false;
    }
}
