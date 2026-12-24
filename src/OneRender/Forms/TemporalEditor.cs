using System.Globalization;

namespace OneRender.Forms;

/// <summary>The parts a date or time input is divided into; the user edits one at a time.</summary>
internal enum TemporalField : byte
{
    /// <summary>1 to 12 (or a month name in a month input).</summary>
    Month,

    /// <summary>1 to 31.</summary>
    Day,

    /// <summary>The year, or the week-year of a week input.</summary>
    Year,

    /// <summary>The week number, 1 to 53.</summary>
    Week,

    /// <summary>1 to 12, with <see cref="Meridiem"/> (the clock the en-US locale shows).</summary>
    Hour,

    /// <summary>0 to 59.</summary>
    Minute,

    /// <summary>0 to 59.</summary>
    Second,

    /// <summary>0 to 999.</summary>
    Millisecond,

    /// <summary>AM (0) or PM (1).</summary>
    Meridiem,
}

/// <summary>
/// The editing state of one date or time input: its fields, which one is active and the digits typed into it. The rules for typing, stepping
/// and clearing reproduce what Chrome 156 does for the en-US locale (see <c>docs/forms.md</c>, "Date and time inputs").
/// </summary>
internal sealed class TemporalEditor
{
    private static readonly string[] s_monthNames =
    [
        "January", "February", "March", "April", "May", "June", "July", "August", "September", "October", "November", "December",
    ];

    private readonly TemporalField[] _fields;
    private readonly int[] _values;
    private int _active;
    private int _typed;

    /// <summary>The input type.</summary>
    public TemporalType Type { get; }

    /// <summary>The <c>min</c> attribute, the bounds the arrow keys keep to.</summary>
    public string? Min { get; set; }

    /// <summary>The <c>max</c> attribute.</summary>
    public string? Max { get; set; }

    /// <summary>Creates an editor for the type with the time fields that <paramref name="seconds"/> and <paramref name="milliseconds"/> ask for.</summary>
    public TemporalEditor(TemporalType type, bool seconds, bool milliseconds)
    {
        Type = type;
        _fields = FieldsOf(type, seconds, milliseconds);
        _values = new int[_fields.Length];
        Array.Fill(_values, -1);
    }

    private static TemporalField[] FieldsOf(TemporalType type, bool seconds, bool ms)
    {
        var list = new List<TemporalField>(8);
        switch (type)
        {
            case TemporalType.Date:
                list.AddRange([TemporalField.Month, TemporalField.Day, TemporalField.Year]);
                break;
            case TemporalType.Month:
                list.AddRange([TemporalField.Month, TemporalField.Year]);
                break;
            case TemporalType.Week:
                list.AddRange([TemporalField.Week, TemporalField.Year]);
                break;
            case TemporalType.DateTimeLocal:
                list.AddRange([TemporalField.Month, TemporalField.Day, TemporalField.Year]);
                AddTime(list, seconds, ms);
                break;
            default:
                AddTime(list, seconds, ms);
                break;
        }

        return list.ToArray();
    }

    private static void AddTime(List<TemporalField> list, bool seconds, bool ms)
    {
        list.Add(TemporalField.Hour);
        list.Add(TemporalField.Minute);
        if (seconds || ms)
        {
            list.Add(TemporalField.Second);
        }

        if (ms)
        {
            list.Add(TemporalField.Millisecond);
        }

        list.Add(TemporalField.Meridiem);
    }

    /// <summary>How many fields there are.</summary>
    public int FieldCount => _fields.Length;

    /// <summary>The kind of a field.</summary>
    public TemporalField FieldAt(int index) => _fields[index];

    /// <summary>The field being edited.</summary>
    public int Active
    {
        get => _active;
        set
        {
            _active = Math.Clamp(value, 0, _fields.Length - 1);
            _typed = 0;
        }
    }

    /// <summary>True while the picker indicator after the last field has the focus.</summary>
    public bool OnIndicator => _active >= _fields.Length;

    /// <summary>
    /// Moves the focus one stop with Tab (forward) or Shift+Tab: from field to field, then to the picker indicator after the last field.
    /// Returns false when the next stop lies outside the input.
    /// </summary>
    public bool Tab(bool forward)
    {
        int n = _active + (forward ? 1 : -1);
        if (n < 0 || n > _fields.Length)
        {
            return false;
        }

        _active = n;
        _typed = 0;
        _letters = string.Empty;
        return true;
    }

    /// <summary>Whether the input has a second field.</summary>
    public bool HasSeconds => Array.IndexOf(_fields, TemporalField.Second) >= 0;

    /// <summary>Whether the input has a millisecond field.</summary>
    public bool HasMilliseconds => Array.IndexOf(_fields, TemporalField.Millisecond) >= 0;

    private int IndexOf(TemporalField f) => Array.IndexOf(_fields, f);

    private int Get(TemporalField f)
    {
        int i = IndexOf(f);
        return i < 0 ? -1 : _values[i];
    }

    // ------------------------------------------------------------------ value

    /// <summary>Fills the fields from a sanitized value (the empty string clears them).</summary>
    public void Load(string value)
    {
        Array.Fill(_values, -1);
        _typed = 0;
        _authored = null;
        if (value.Length == 0)
        {
            return;
        }

        ReadOnlySpan<char> s = value;
        int y = 0, m = 0, d = 0, w = 0, h = 0, mi = 0, se = 0, ms = 0;
        switch (Type)
        {
            case TemporalType.Date when TemporalValues.TryParseDate(s, out y, out m, out d):
                Set(TemporalField.Year, y);
                Set(TemporalField.Month, m);
                Set(TemporalField.Day, d);
                break;
            case TemporalType.Month when TemporalValues.TryParseMonth(s, out y, out m):
                Set(TemporalField.Year, y);
                Set(TemporalField.Month, m);
                break;
            case TemporalType.Week when TemporalValues.TryParseWeek(s, out y, out w):
                Set(TemporalField.Year, y);
                Set(TemporalField.Week, w);
                break;
            case TemporalType.Time when TemporalValues.TryParseTime(s, out h, out mi, out se, out ms):
                SetTime(h, mi, se, ms);
                break;
            case TemporalType.DateTimeLocal when TemporalValues.TryParseDateTimeLocal(s, out y, out m, out d, out h, out mi, out se, out ms):
                Set(TemporalField.Year, y);
                Set(TemporalField.Month, m);
                Set(TemporalField.Day, d);
                SetTime(h, mi, se, ms);
                break;
        }

        if (Type == TemporalType.Time)
        {
            _authoredNormal = Normalized;
            _authored = _authoredNormal.Length > 0 ? value : null;
        }
    }

    private void Set(TemporalField f, int v)
    {
        int i = IndexOf(f);
        if (i >= 0)
        {
            _values[i] = v;
        }
    }

    private void SetTime(int h, int mi, int se, int ms)
    {
        Set(TemporalField.Hour, h % 12 == 0 ? 12 : h % 12);
        Set(TemporalField.Meridiem, h >= 12 ? 1 : 0);
        Set(TemporalField.Minute, mi);
        Set(TemporalField.Second, se);
        Set(TemporalField.Millisecond, ms);
    }

    /// <summary>True when no field holds anything.</summary>
    public bool IsEmpty
    {
        get
        {
            foreach (int v in _values)
            {
                if (v >= 0)
                {
                    return false;
                }
            }

            return true;
        }
    }

    /// <summary>The value the fields stand for: a valid normalized string, or empty when a field is empty or the combination is not a real date or time.</summary>
    public string Value
    {
        get
        {
            string normal = Normalized;

            // A time the author (or a script) wrote with seconds keeps its text while the fields still stand for it, as Chrome keeps it.
            return _authored is not null && string.Equals(normal, _authoredNormal, StringComparison.Ordinal) ? _authored : normal;
        }
    }

    private string? _authored;
    private string _authoredNormal = string.Empty;

    private string Normalized
    {
        get
        {
            int y = Get(TemporalField.Year), mo = Get(TemporalField.Month), d = Get(TemporalField.Day), w = Get(TemporalField.Week);
            int h12 = Get(TemporalField.Hour), mi = Get(TemporalField.Minute), se = Get(TemporalField.Second), ms = Get(TemporalField.Millisecond), pm = Get(TemporalField.Meridiem);
            bool seconds = HasSeconds, millis = HasMilliseconds;
            bool dateOk = y >= 1 && y <= TemporalValues.MaxYear;
            switch (Type)
            {
                case TemporalType.Date:
                    return dateOk && mo is >= 1 and <= 12 && d >= 1 && d <= TemporalValues.DaysInMonth(y, mo) ? TemporalValues.FormatDate(y, mo, d) : string.Empty;
                case TemporalType.Month:
                    return dateOk && mo is >= 1 and <= 12 ? TemporalValues.FormatMonth(y, mo) : string.Empty;
                case TemporalType.Week:
                    return dateOk && w >= 1 && w <= TemporalValues.WeeksInYear(y) ? TemporalValues.FormatWeek(y, w) : string.Empty;
            }

            bool timeOk = h12 is >= 1 and <= 12 && mi is >= 0 and <= 59 && pm >= 0 && (!seconds || se is >= 0 and <= 59) && (!millis || ms >= 0);
            if (!timeOk)
            {
                return string.Empty;
            }

            int h24 = (h12 % 12) + (pm == 1 ? 12 : 0);
            if (Type == TemporalType.Time)
            {
                return TemporalValues.FormatTime(h24, mi, seconds ? se : 0, millis ? ms : 0);
            }

            return dateOk && mo is >= 1 and <= 12 && d >= 1 && d <= TemporalValues.DaysInMonth(y, mo)
                ? TemporalValues.FormatDateTimeLocal(y, mo, d, h24, mi, seconds ? se : 0, millis ? ms : 0)
                : string.Empty;
        }
    }

    /// <summary>Whether some field is filled but the fields do not make a valid value (constraint validation's <c>badInput</c>).</summary>
    public bool IsBad => !IsEmpty && Value.Length == 0;

    /// <summary>The hour (1 to 12, or 0 when empty), minute (-1 when empty) and meridiem (-1, 0 or 1) the time fields hold.</summary>
    public static void TimeParts(TemporalEditor ed, out int hour12, out int minute, out int meridiem)
    {
        hour12 = Math.Max(0, ed.Get(TemporalField.Hour));
        minute = ed.Get(TemporalField.Minute);
        meridiem = ed.Get(TemporalField.Meridiem);
    }

    /// <summary>
    /// The hour, minute and half of day a time popup marks: each field's own value, and for an empty field the one of the given time of day
    /// (seconds since midnight, or -1 for none).
    /// </summary>
    public static void PickerTimeParts(TemporalEditor ed, int nowSeconds, out int hour12, out int minute, out int meridiem)
    {
        TimeParts(ed, out hour12, out minute, out meridiem);
        if (nowSeconds < 0)
        {
            return;
        }

        int hour = nowSeconds / 3600;
        hour12 = hour12 > 0 ? hour12 : hour % 12 == 0 ? 12 : hour % 12;
        minute = minute >= 0 ? minute : nowSeconds / 60 % 60;
        meridiem = meridiem >= 0 ? meridiem : hour >= 12 ? 1 : 0;
    }

    /// <summary>Gives every empty time field the part of the given time of day that <see cref="PickerTimeParts"/> marks.</summary>
    public void FillEmptyTime(int nowSeconds)
    {
        PickerTimeParts(this, nowSeconds, out int hour12, out int minute, out int meridiem);
        Set(TemporalField.Hour, hour12);
        Set(TemporalField.Minute, minute);
        Set(TemporalField.Meridiem, meridiem);
        if (Get(TemporalField.Second) < 0)
        {
            Set(TemporalField.Second, Math.Max(0, nowSeconds) % 60);
        }

        if (Get(TemporalField.Millisecond) < 0)
        {
            Set(TemporalField.Millisecond, 0);
        }
    }

    /// <summary>Sets one field of the fields, as a picker does: the time columns and the calendar choose parts of the value.</summary>
    public void SetField(TemporalField field, int value) => Set(field, value);

    /// <summary>Whether the input shows the field at all.</summary>
    public bool HasField(TemporalField field) => IndexOf(field) >= 0;

    /// <summary>The number a field holds, or -1 when it is empty or the input has no such field.</summary>
    public int FieldValue(TemporalField field) => Get(field);

    // ------------------------------------------------------------------ display

    /// <summary>The text of a field: its digits, or the placeholder of an empty one.</summary>
    public string FieldText(int index)
    {
        int v = _values[index];
        switch (_fields[index])
        {
            case TemporalField.Month:
                if (Type == TemporalType.Month)
                {
                    return v is >= 1 and <= 12 ? s_monthNames[v - 1] : v >= 0 ? Pad(v, 2) : "---------";
                }

                return v >= 0 ? Pad(v, 2) : "mm";
            case TemporalField.Day: return v >= 0 ? Pad(v, 2) : "dd";
            case TemporalField.Year: return v >= 0 ? Pad(v, 4) : Type == TemporalType.Week || Type == TemporalType.Month ? "----" : "yyyy";
            case TemporalField.Week: return v >= 0 ? Pad(v, 2) : "--";
            case TemporalField.Hour:
            case TemporalField.Minute:
            case TemporalField.Second: return v >= 0 ? Pad(v, 2) : "--";
            case TemporalField.Millisecond: return v >= 0 ? Pad(v, 3) : "---";
            default: return v == 0 ? "AM" : v == 1 ? "PM" : "--";
        }
    }

    private static string Pad(int v, int width)
    {
        string s = v.ToString(CultureInfo.InvariantCulture);
        return s.Length >= width ? s : new string('0', width - s.Length) + s;
    }

    /// <summary>The text of the widest thing a field can show, for sizing the input.</summary>
    public IEnumerable<string> FieldCandidates(int index)
    {
        switch (_fields[index])
        {
            case TemporalField.Month:
                if (Type == TemporalType.Month)
                {
                    foreach (string n in s_monthNames)
                    {
                        yield return n;
                    }

                    yield break;
                }

                yield return "mm";
                yield return "00";
                break;
            case TemporalField.Day: yield return "dd"; yield return "00"; break;
            case TemporalField.Year: yield return "0000"; yield return "yyyy"; break;
            case TemporalField.Millisecond: yield return "000"; break;
            case TemporalField.Meridiem: yield return "AM"; yield return "PM"; break;
            default: yield return "00"; yield return "--"; break;
        }
    }

    /// <summary>The text before a field and after the last one: the literal pieces of the en-US pattern.</summary>
    public string Separator(int index)
    {
        // The text between field index and field index + 1; index -1 is what comes before the first field.
        if (index < 0)
        {
            return Type == TemporalType.Week ? "Week " : string.Empty;
        }

        if (index >= _fields.Length - 1)
        {
            return string.Empty;
        }

        TemporalField a = _fields[index], b = _fields[index + 1];
        return (a, b) switch
        {
            (TemporalField.Month, TemporalField.Day) => "/",
            (TemporalField.Day, TemporalField.Year) => "/",
            (TemporalField.Month, TemporalField.Year) => " ",
            (TemporalField.Week, TemporalField.Year) => ", ",
            (TemporalField.Year, TemporalField.Hour) => ", ",
            (TemporalField.Hour, TemporalField.Minute) => ":",
            (TemporalField.Minute, TemporalField.Second) => ":",
            (TemporalField.Second, TemporalField.Millisecond) => ".",
            (_, TemporalField.Meridiem) => " ",
            _ => string.Empty,
        };
    }

    // ------------------------------------------------------------------ ranges

    private static bool Bounds(TemporalType type, string? text, out int year, out int month, out int day)
    {
        year = month = day = 0;
        if (string.IsNullOrEmpty(text))
        {
            return false;
        }

        ReadOnlySpan<char> s = text;
        switch (type)
        {
            case TemporalType.Date:
                return TemporalValues.TryParseDate(s, out year, out month, out day);
            case TemporalType.Month:
                day = 1;
                return TemporalValues.TryParseMonth(s, out year, out month);
            case TemporalType.Week:
                return TemporalValues.TryParseWeek(s, out year, out month);
            case TemporalType.DateTimeLocal:
                return TemporalValues.TryParseDateTimeLocal(s, out year, out month, out day, out _, out _, out _, out _);
            default:
                return false;
        }
    }

    // The smallest and largest value a field takes now, with min and max applied where the fields already chosen make them matter.
    private void RangeOf(int index, out int lo, out int hi)
    {
        TemporalField f = _fields[index];
        lo = 0;
        hi = 0;
        bool hasMin = Bounds(Type, Min, out int minY, out int minM, out int minD);
        bool hasMax = Bounds(Type, Max, out int maxY, out int maxM, out int maxD);
        int y = Get(TemporalField.Year);
        switch (f)
        {
            case TemporalField.Year:
                lo = hasMin ? minY : 1;
                hi = hasMax ? maxY : TemporalValues.MaxYear;
                break;
            case TemporalField.Month:
            {
                lo = 1;
                hi = 12;
                int ey = y >= 1 ? y : hasMin && hasMax && minY == maxY ? minY : -1;
                if (ey > 0 && hasMin && ey == minY)
                {
                    lo = minM;
                }

                if (ey > 0 && hasMax && ey == maxY)
                {
                    hi = maxM;
                }

                break;
            }

            case TemporalField.Day:
            {
                lo = 1;
                int m = Get(TemporalField.Month);
                hi = y >= 1 && m is >= 1 and <= 12 ? TemporalValues.DaysInMonth(y, m) : 31;
                if (y >= 1 && m is >= 1 and <= 12)
                {
                    if (hasMin && y == minY && m == minM)
                    {
                        lo = minD;
                    }

                    if (hasMax && y == maxY && m == maxM)
                    {
                        hi = maxD;
                    }
                }

                break;
            }

            case TemporalField.Week:
                lo = 1;
                hi = y >= 1 ? TemporalValues.WeeksInYear(y) : 53;
                if (y >= 1 && hasMin && y == minY)
                {
                    lo = minM;
                }

                if (y >= 1 && hasMax && y == maxY)
                {
                    hi = maxM;
                }

                break;
            case TemporalField.Hour:
                lo = 1;
                hi = 12;
                break;
            case TemporalField.Minute:
            case TemporalField.Second:
                hi = 59;
                break;
            case TemporalField.Millisecond:
                hi = 999;
                break;
            default:
                hi = 1;
                break;
        }

        if (lo > hi)
        {
            lo = hi;
        }
    }

    private static int MaxOf(TemporalField f) => f switch
    {
        TemporalField.Month => 12,
        TemporalField.Day => 31,
        TemporalField.Week => 53,
        TemporalField.Hour => 12,
        TemporalField.Minute or TemporalField.Second => 59,
        TemporalField.Millisecond => 999,
        _ => TemporalValues.MaxYear,
    };

    // ------------------------------------------------------------------ editing

    /// <summary>Types one digit into the active field. Returns true when the field is complete and the next one is now active.</summary>
    public bool TypeDigit(int digit)
    {
        TemporalField f = _fields[_active];
        if (f is TemporalField.Meridiem)
        {
            return false;
        }

        int cur = _values[_active];
        if (f == TemporalField.Year)
        {
            int next = _typed > 0 && _typed < 6 && cur >= 0 ? (cur * 10) + digit : digit;
            if (next > TemporalValues.MaxYear)
            {
                next = digit;
                _typed = 0;
            }

            _values[_active] = next;
            _typed++;
            return false;
        }

        int max = MaxOf(f);
        int width = f == TemporalField.Millisecond ? 3 : 2;
        int value;
        bool complete;
        if (_typed == 0 || cur < 0)
        {
            value = digit;
            _typed = 1;
            complete = width == 2 ? digit * 10 > max : false;
        }
        else
        {
            value = Math.Min((cur * 10) + digit, max);
            _typed++;
            complete = _typed >= width;
        }

        _values[_active] = value;
        if (complete)
        {
            _typed = 0;

            // A month input names its month ("June 2026"): finishing the month does not move on to the year as it does in a date input.
            if (Type == TemporalType.Month && f == TemporalField.Month)
            {
                return false;
            }

            if (_active < _fields.Length - 1)
            {
                _active++;
                return true;
            }
        }

        return false;
    }

    // Typing the first letters of a month's name picks it; the letters typed so far narrow the match, and a letter that matches nothing starts over.
    private string _letters = string.Empty;

    private bool TypeMonthName(char c)
    {
        char l = char.ToLowerInvariant(c);
        if (!char.IsAsciiLetter(l))
        {
            return false;
        }

        for (int attempt = 0; attempt < 2; attempt++)
        {
            string probe = attempt == 0 ? _letters + l : l.ToString();
            for (int m = 0; m < 12; m++)
            {
                if (s_monthNames[m].StartsWith(probe, StringComparison.OrdinalIgnoreCase))
                {
                    _letters = probe;
                    _values[_active] = m + 1;
                    return true;
                }
            }
        }

        _letters = string.Empty;
        return false;
    }

    /// <summary>Types a letter: <c>a</c> and <c>p</c> choose AM and PM. Returns whether the letter did something.</summary>
    public bool TypeLetter(char c)
    {
        if (_fields[_active] == TemporalField.Month && Type == TemporalType.Month)
        {
            return TypeMonthName(c);
        }

        if (_fields[_active] != TemporalField.Meridiem)
        {
            return false;
        }

        char l = char.ToLowerInvariant(c);
        if (l != 'a' && l != 'p')
        {
            return false;
        }

        _values[_active] = l == 'p' ? 1 : 0;
        return true;
    }

    /// <summary>Empties the active field.</summary>
    public void Clear()
    {
        _values[_active] = -1;
        _typed = 0;
    }

    /// <summary>Moves the active field by <paramref name="delta"/> (+1 or −1); false when there is no such field (focus leaves the input).</summary>
    public bool Move(int delta)
    {
        int n = _active + delta;
        if (n < 0 || n >= _fields.Length)
        {
            return false;
        }

        _active = n;
        _typed = 0;
        _letters = string.Empty;
        return true;
    }

    /// <summary>Steps the active field up (+1) or down (−1), wrapping inside its range, except the year, which stops at its ends.</summary>
    public void Step(int direction)
    {
        _typed = 0;
        _letters = string.Empty;
        if (OnIndicator)
        {
            return;
        }

        TemporalField f = _fields[_active];
        RangeOf(_active, out int lo, out int hi);
        int cur = _values[_active];
        if (f == TemporalField.Meridiem)
        {
            _values[_active] = cur < 0 ? (direction > 0 ? 0 : 1) : 1 - cur;
            return;
        }

        if (cur < 0)
        {
            // Up from empty gives the lowest value, down the highest. With no year range given, an empty year starts from the epoch year.
            _values[_active] = direction > 0 ? (f == TemporalField.Year && lo == 1 ? 1970 : lo) : hi;
            return;
        }

        int next = cur + direction;
        if (f == TemporalField.Year)
        {
            _values[_active] = Math.Clamp(next, lo, hi);
            return;
        }

        if (cur < lo || cur > hi)
        {
            _values[_active] = Math.Clamp(next, lo, hi);
            return;
        }

        _values[_active] = next > hi ? lo : next < lo ? hi : next;
    }
}
