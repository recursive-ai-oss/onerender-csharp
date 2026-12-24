namespace OneRender.Forms;

/// <summary>What kind of popup is open.</summary>
internal enum PickerKind : byte
{
    /// <summary>The calendar of a date, month or week input, or the time list of a time input.</summary>
    DateTime,

    /// <summary>The color chooser of a color input.</summary>
    Color,

    /// <summary>The suggestion list of a text input with a <c>list</c>.</summary>
    DataList,

    /// <summary>The validation bubble under an invalid control.</summary>
    Validation,
}

/// <summary>
/// The state of the one popup that may be open: which control owns it, what it shows and which entry is highlighted. The popup is part of the
/// styled tree while it is open, in the top layer like an open drop-down.
/// </summary>
internal sealed class PickerState
{
    public PickerState(PickerKind kind, int index)
    {
        Kind = kind;
        Index = index;
    }

    /// <summary>The kind of popup.</summary>
    public PickerKind Kind { get; }

    /// <summary>The node index of the owning input.</summary>
    public int Index { get; set; }

    /// <summary>The value the input had when the popup opened; Escape goes back to it.</summary>
    public string Original { get; set; } = string.Empty;

    /// <summary>Today in the units of <see cref="Cursor"/> when the host gave a clock, else <see cref="long.MinValue"/> (the popup then has no Today button).</summary>
    public long Today { get; set; } = long.MinValue;

    /// <summary>The host's time of day in seconds when it gave a clock, else -1.</summary>
    public int NowSeconds { get; set; } = -1;

    /// <summary>The year of the month the calendar shows.</summary>
    public int ViewYear { get; set; }

    /// <summary>The month (1 to 12) the calendar shows.</summary>
    public int ViewMonth { get; set; }

    /// <summary>The day, as days since 1970-01-01 (week: its Monday; month: months since 1970), that has the keyboard cursor; the value the popup would pick.</summary>
    public long Cursor { get; set; }

    /// <summary>The highlighted entry of a datalist list or time list, or -1.</summary>
    public int Highlight { get; set; } = -1;

    /// <summary>True when a pick has been previewed (the input fired <c>input</c> for it) and not yet committed.</summary>
    public bool Previewed { get; set; }

    /// <summary>The text of a validation bubble.</summary>
    public string Message { get; set; } = string.Empty;

    /// <summary>A second line of the validation bubble: the <c>title</c> of a control whose pattern failed, else empty.</summary>
    public string Detail { get; set; } = string.Empty;

    /// <summary>How far the popup is moved from its place under (or over) the input to stay inside the viewport.</summary>
    public double ShiftX { get; set; }

    /// <summary>As <see cref="ShiftX"/>, downwards; negative moves up.</summary>
    public double ShiftY { get; set; }

    /// <summary>Whether the popup opens above its input because it does not fit below.</summary>
    public bool Above { get; set; }
}
