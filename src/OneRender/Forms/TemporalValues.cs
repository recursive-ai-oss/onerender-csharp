using System.Globalization;

namespace OneRender.Forms;

/// <summary>The input types that hold a date, a time or both (HTML §4.10.5.1.7 to §4.10.5.1.11).</summary>
internal enum TemporalType : byte
{
    /// <summary>Not one of the five.</summary>
    None,

    /// <summary><c>type=date</c>: year, month and day.</summary>
    Date,

    /// <summary><c>type=month</c>: year and month.</summary>
    Month,

    /// <summary><c>type=week</c>: a week-year and a week number.</summary>
    Week,

    /// <summary><c>type=time</c>: hour, minute and optionally second and millisecond.</summary>
    Time,

    /// <summary><c>type=datetime-local</c>: a date and a time with no zone.</summary>
    DateTimeLocal,
}

/// <summary>
/// Parsing, normalizing and comparing the values of date and time inputs: the proleptic Gregorian calendar of HTML §2.3.5, the value
/// sanitization algorithms, and the numbers <c>min</c>, <c>max</c> and <c>step</c> are compared in (HTML §4.10.5.1.7 and following).
/// Everything is integer arithmetic, so results do not depend on the platform or its culture.
/// </summary>
internal static class TemporalValues
{
    /// <summary>The largest year a date input accepts: the year of the last instant a script Date can hold (September 13, 275760).</summary>
    public const int MaxYear = 275760;

    private const long MsPerDay = 86_400_000L;

    /// <summary>The type an input's <c>type</c> attribute names, or <see cref="TemporalType.None"/>.</summary>
    public static TemporalType TypeOf(ReadOnlySpan<char> type)
    {
        if (type.Length is < 4 or > 14)
        {
            return TemporalType.None;
        }

        if (type.Equals("date", StringComparison.OrdinalIgnoreCase))
        {
            return TemporalType.Date;
        }

        if (type.Equals("month", StringComparison.OrdinalIgnoreCase))
        {
            return TemporalType.Month;
        }

        if (type.Equals("week", StringComparison.OrdinalIgnoreCase))
        {
            return TemporalType.Week;
        }

        if (type.Equals("time", StringComparison.OrdinalIgnoreCase))
        {
            return TemporalType.Time;
        }

        return type.Equals("datetime-local", StringComparison.OrdinalIgnoreCase) ? TemporalType.DateTimeLocal : TemporalType.None;
    }

    // ------------------------------------------------------------------ calendar

    /// <summary>Whether <paramref name="year"/> is a leap year (HTML §2.3.5.1).</summary>
    public static bool IsLeap(long year) => (year % 4 == 0 && year % 100 != 0) || year % 400 == 0;

    /// <summary>The number of days in a month of a year.</summary>
    public static int DaysInMonth(long year, int month) => month switch
    {
        2 => IsLeap(year) ? 29 : 28,
        4 or 6 or 9 or 11 => 30,
        _ => 31,
    };

    /// <summary>Days since 1970-01-01 of a proleptic Gregorian date; months and days are not checked.</summary>
    public static long DaysFromCivil(long year, int month, int day)
    {
        long y = month <= 2 ? year - 1 : year;
        long era = (y >= 0 ? y : y - 399) / 400;
        long yoe = y - (era * 400);
        long doy = ((153 * (month + (month > 2 ? -3 : 9))) + 2) / 5 + day - 1;
        long doe = (yoe * 365) + (yoe / 4) - (yoe / 100) + doy;
        return (era * 146097) + doe - 719468;
    }

    /// <summary>The date of a day count since 1970-01-01.</summary>
    public static void CivilFromDays(long days, out long year, out int month, out int day)
    {
        long z = days + 719468;
        long era = (z >= 0 ? z : z - 146096) / 146097;
        long doe = z - (era * 146097);
        long yoe = (doe - (doe / 1460) + (doe / 36524) - (doe / 146096)) / 365;
        long y = yoe + (era * 400);
        long doy = doe - ((365 * yoe) + (yoe / 4) - (yoe / 100));
        long mp = ((5 * doy) + 2) / 153;
        day = (int)(doy - (((153 * mp) + 2) / 5) + 1);
        month = (int)(mp < 10 ? mp + 3 : mp - 9);
        year = month <= 2 ? y + 1 : y;
    }

    // A value, min or max of a calendar input in the units of the popup's cursor.
    public static bool TryCursorOf(TemporalType t, string? text, out long cursor)
    {
        cursor = 0;
        if (t == TemporalType.Time || text is not { Length: > 0 })
        {
            return false;
        }

        string value = Sanitize(t, text);
        if (value.Length == 0 || !TryToNumber(t, value, out long n))
        {
            return false;
        }

        cursor = t == TemporalType.Month ? n : (n / MsPerDay) - (n % MsPerDay < 0 ? 1 : 0);
        return true;
    }

    /// <summary>The day of the week of a day count: 0 for Sunday.</summary>
    public static int DayOfWeek(long days)
    {
        long r = (days + 4) % 7;
        return (int)(r < 0 ? r + 7 : r);
    }

    /// <summary>The number of weeks of a week-year: 53 when January 1 is a Thursday, or in a leap year when it is a Wednesday (HTML §2.3.5.8).</summary>
    public static int WeeksInYear(long year)
    {
        int jan1 = DayOfWeek(DaysFromCivil(year, 1, 1));
        return jan1 == 4 || (jan1 == 3 && IsLeap(year)) ? 53 : 52;
    }

    /// <summary>The day count of the Monday that starts a week.</summary>
    public static long WeekStartDays(long year, int week)
    {
        long jan1 = DaysFromCivil(year, 1, 1);
        int dow = DayOfWeek(jan1); // 0 Sunday
        int mondayBased = (dow + 6) % 7; // 0 Monday
        long firstMonday = mondayBased <= 3 ? jan1 - mondayBased : jan1 + (7 - mondayBased);
        return firstMonday + ((week - 1) * 7L);
    }

    /// <summary>The week-year and week number a day count falls in.</summary>
    public static void WeekOfDays(long days, out long weekYear, out int week)
    {
        CivilFromDays(days, out long y, out _, out _);
        long start = WeekStartDays(y + 1, 1);
        if (days >= start)
        {
            weekYear = y + 1;
        }
        else if (days >= WeekStartDays(y, 1))
        {
            weekYear = y;
        }
        else
        {
            weekYear = y - 1;
        }

        week = (int)((days - WeekStartDays(weekYear, 1)) / 7) + 1;
    }

    // ------------------------------------------------------------------ strings

    private static bool Digits(ReadOnlySpan<char> s, int start, int count, out int value)
    {
        value = 0;
        if (start + count > s.Length)
        {
            return false;
        }

        for (int i = 0; i < count; i++)
        {
            char c = s[start + i];
            if (!char.IsAsciiDigit(c))
            {
                return false;
            }

            value = (value * 10) + (c - '0');
        }

        return true;
    }

    // A year: four or more digits, at least 1 (HTML §2.3.5.1), at most MaxYear for the controls. Returns the length of the digits.
    private static int YearAt(ReadOnlySpan<char> s, int start, out int year)
    {
        year = 0;
        int i = start;
        while (i < s.Length && char.IsAsciiDigit(s[i]))
        {
            if (i - start >= 7)
            {
                return -1;
            }

            year = (year * 10) + (s[i] - '0');
            i++;
        }

        int n = i - start;
        return n >= 4 && year >= 1 && year <= MaxYear ? n : -1;
    }

    /// <summary>Parses <c>YYYY-MM-DD</c> (HTML §2.3.5.2).</summary>
    public static bool TryParseDate(ReadOnlySpan<char> s, out int year, out int month, out int day) => TryParseDate(s, out year, out month, out day, out int _);

    private static bool TryParseDate(ReadOnlySpan<char> s, out int year, out int month, out int day, out int end)
    {
        month = day = end = 0;
        int n = YearAt(s, 0, out year);
        if (n < 0 || s.Length < n + 6 || s[n] != '-' || !Digits(s, n + 1, 2, out month) || s[n + 3] != '-' || !Digits(s, n + 4, 2, out day))
        {
            return false;
        }

        end = n + 6;
        return month is >= 1 and <= 12 && day >= 1 && day <= DaysInMonth(year, month);
    }

    /// <summary>Parses <c>YYYY-MM</c> (HTML §2.3.5.1).</summary>
    public static bool TryParseMonth(ReadOnlySpan<char> s, out int year, out int month)
    {
        month = 0;
        int n = YearAt(s, 0, out year);
        return n >= 0 && s.Length == n + 3 && s[n] == '-' && Digits(s, n + 1, 2, out month) && month is >= 1 and <= 12;
    }

    /// <summary>Parses <c>YYYY-Www</c> (HTML §2.3.5.8).</summary>
    public static bool TryParseWeek(ReadOnlySpan<char> s, out int year, out int week)
    {
        week = 0;
        int n = YearAt(s, 0, out year);
        return n >= 0 && s.Length == n + 4 && s[n] == '-' && s[n + 1] == 'W' && Digits(s, n + 2, 2, out week) && week >= 1 && week <= WeeksInYear(year);
    }

    /// <summary>Parses <c>HH:MM</c>, <c>HH:MM:SS</c> or <c>HH:MM:SS.fff</c> (HTML §2.3.5.4).</summary>
    public static bool TryParseTime(ReadOnlySpan<char> s, out int hour, out int minute, out int second, out int millisecond) =>
        TryParseTime(s, out hour, out minute, out second, out millisecond, exact: true);

    private static bool TryParseTime(ReadOnlySpan<char> s, out int hour, out int minute, out int second, out int millisecond, bool exact)
    {
        second = millisecond = 0;
        minute = 0;
        if (!Digits(s, 0, 2, out hour) || s.Length < 5 || s[2] != ':' || !Digits(s, 3, 2, out minute) || hour > 23 || minute > 59)
        {
            return false;
        }

        int i = 5;
        if (s.Length > i && s[i] == ':')
        {
            if (!Digits(s, i + 1, 2, out second) || second > 59)
            {
                return false;
            }

            i += 3;
            if (s.Length > i && s[i] == '.')
            {
                int digits = 0;
                int scale = 100;
                for (i++; i < s.Length && char.IsAsciiDigit(s[i]); i++)
                {
                    if (++digits > 3)
                    {
                        return false;
                    }

                    millisecond += (s[i] - '0') * scale;
                    scale /= 10;
                }

                if (digits == 0)
                {
                    return false;
                }
            }
        }

        return !exact || i == s.Length;
    }

    /// <summary>Parses <c>date T time</c>; a space may stand for the <c>T</c> (HTML §2.3.5.5).</summary>
    public static bool TryParseDateTimeLocal(ReadOnlySpan<char> s, out int year, out int month, out int day, out int hour, out int minute, out int second, out int millisecond)
    {
        hour = minute = second = millisecond = 0;
        if (!TryParseDate(s, out year, out month, out day, out int end) || s.Length <= end || (s[end] != 'T' && s[end] != ' '))
        {
            return false;
        }

        return TryParseTime(s[(end + 1)..], out hour, out minute, out second, out millisecond, exact: true);
    }

    /// <summary>The year as four or more digits.</summary>
    private static void AppendYear(System.Text.StringBuilder sb, int year)
    {
        if (year < 1000)
        {
            sb.Append('0');
        }

        if (year < 100)
        {
            sb.Append('0');
        }

        if (year < 10)
        {
            sb.Append('0');
        }

        sb.Append(year.ToString(CultureInfo.InvariantCulture));
    }

    private static void Two(System.Text.StringBuilder sb, int v)
    {
        sb.Append((char)('0' + (v / 10 % 10))).Append((char)('0' + (v % 10)));
    }

    /// <summary>The valid normalized string of a date.</summary>
    public static string FormatDate(int year, int month, int day)
    {
        var sb = new System.Text.StringBuilder(12);
        AppendYear(sb, year);
        sb.Append('-');
        Two(sb, month);
        sb.Append('-');
        Two(sb, day);
        return sb.ToString();
    }

    /// <summary>The valid normalized string of a month.</summary>
    public static string FormatMonth(int year, int month)
    {
        var sb = new System.Text.StringBuilder(10);
        AppendYear(sb, year);
        sb.Append('-');
        Two(sb, month);
        return sb.ToString();
    }

    /// <summary>The valid normalized string of a week.</summary>
    public static string FormatWeek(int year, int week)
    {
        var sb = new System.Text.StringBuilder(10);
        AppendYear(sb, year);
        sb.Append("-W");
        Two(sb, week);
        return sb.ToString();
    }

    /// <summary>The shortest valid string of a time: seconds and milliseconds only when they are not zero (HTML §2.3.5.4).</summary>
    public static string FormatTime(int hour, int minute, int second, int millisecond)
    {
        var sb = new System.Text.StringBuilder(12);
        AppendTime(sb, hour, minute, second, millisecond);
        return sb.ToString();
    }

    private static void AppendTime(System.Text.StringBuilder sb, int hour, int minute, int second, int millisecond)
    {
        Two(sb, hour);
        sb.Append(':');
        Two(sb, minute);
        if (second == 0 && millisecond == 0)
        {
            return;
        }

        sb.Append(':');
        Two(sb, second);
        if (millisecond != 0)
        {
            sb.Append('.');
            sb.Append((char)('0' + (millisecond / 100)));
            if (millisecond % 100 != 0)
            {
                sb.Append((char)('0' + (millisecond / 10 % 10)));
                if (millisecond % 10 != 0)
                {
                    sb.Append((char)('0' + (millisecond % 10)));
                }
            }
        }
    }

    /// <summary>The valid normalized string of a local date and time.</summary>
    public static string FormatDateTimeLocal(int year, int month, int day, int hour, int minute, int second, int millisecond)
    {
        var sb = new System.Text.StringBuilder(24);
        AppendYear(sb, year);
        sb.Append('-');
        Two(sb, month);
        sb.Append('-');
        Two(sb, day);
        sb.Append('T');
        AppendTime(sb, hour, minute, second, millisecond);
        return sb.ToString();
    }

    /// <summary>
    /// The value sanitization algorithm (HTML §4.10.5.1.7 and following): a valid string stays or becomes its normalized form, any other becomes the empty string.
    /// </summary>
    public static string Sanitize(TemporalType type, string? text)
    {
        if (string.IsNullOrEmpty(text))
        {
            return string.Empty;
        }

        ReadOnlySpan<char> s = text;
        switch (type)
        {
            case TemporalType.Date:
                return TryParseDate(s, out int y, out int m, out int d) ? FormatDate(y, m, d) : string.Empty;
            case TemporalType.Month:
                return TryParseMonth(s, out y, out m) ? FormatMonth(y, m) : string.Empty;
            case TemporalType.Week:
                return TryParseWeek(s, out y, out int w) ? FormatWeek(y, w) : string.Empty;
            case TemporalType.Time:
                // Chrome keeps a valid time as the author wrote it ("10:30:00" stays), unlike a local date and time.
                return TryParseTime(s, out int h, out int mi, out int se, out int ms) ? text : string.Empty;
            case TemporalType.DateTimeLocal:
                return TryParseDateTimeLocal(s, out y, out m, out d, out h, out mi, out se, out ms) ? FormatDateTimeLocal(y, m, d, h, mi, se, ms) : string.Empty;
            default:
                return text;
        }
    }

    /// <summary>
    /// The number a valid value stands for (HTML "convert a string to a number"): milliseconds since 1970-01-01T00:00 for a date, a local date and
    /// time and a week (its Monday), months since January 1970 for a month, milliseconds since midnight for a time. False for an invalid string.
    /// </summary>
    public static bool TryToNumber(TemporalType type, string? text, out long number)
    {
        number = 0;
        if (string.IsNullOrEmpty(text))
        {
            return false;
        }

        ReadOnlySpan<char> s = text;
        switch (type)
        {
            case TemporalType.Date:
                if (!TryParseDate(s, out int y, out int m, out int d))
                {
                    return false;
                }

                number = DaysFromCivil(y, m, d) * MsPerDay;
                return true;
            case TemporalType.Month:
                if (!TryParseMonth(s, out y, out m))
                {
                    return false;
                }

                number = ((y - 1970L) * 12) + (m - 1);
                return true;
            case TemporalType.Week:
                if (!TryParseWeek(s, out y, out int w))
                {
                    return false;
                }

                number = WeekStartDays(y, w) * MsPerDay;
                return true;
            case TemporalType.Time:
                if (!TryParseTime(s, out int h, out int mi, out int se, out int ms))
                {
                    return false;
                }

                number = ((((h * 60L) + mi) * 60 + se) * 1000) + ms;
                return true;
            case TemporalType.DateTimeLocal:
                if (!TryParseDateTimeLocal(s, out y, out m, out d, out h, out mi, out se, out ms))
                {
                    return false;
                }

                number = (DaysFromCivil(y, m, d) * MsPerDay) + (((((h * 60L) + mi) * 60 + se) * 1000) + ms);
                return true;
            default:
                return false;
        }
    }

    // ------------------------------------------------------------------ min, max, step

    /// <summary>The scale of a step in the type's number: a step of 1 is one day for a date, one month, one week, one second.</summary>
    private static long StepScale(TemporalType type) => type switch
    {
        TemporalType.Date => MsPerDay,
        TemporalType.Month => 1,
        TemporalType.Week => 7 * MsPerDay,
        _ => 1000,
    };

    private static long DefaultStep(TemporalType type) => type is TemporalType.Time or TemporalType.DateTimeLocal ? 60 : 1;

    /// <summary>
    /// The step in the type's number, from the <c>step</c> attribute; 0 means <c>any</c> (no step mismatch). An invalid value or one not above zero is the default
    /// step (HTML §4.10.5.3.8).
    /// </summary>
    public static decimal StepOf(TemporalType type, string? stepAttribute)
    {
        decimal scale = StepScale(type);
        if (stepAttribute is not null)
        {
            string t = stepAttribute.Trim();
            if (t.Equals("any", StringComparison.OrdinalIgnoreCase))
            {
                return 0;
            }

            if (t.Length > 0 && t.Length < 24 && decimal.TryParse(t, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out decimal step) && step > 0)
            {
                // A step beyond any value the types can hold behaves the same as a huge one, and must not overflow the scaling below.
                step = Math.Min(step, 1e18m);
                // The month type only takes whole steps (HTML §4.10.5.1.9: step scale factor 1, and a fractional step is not an integer of months).
                decimal v = step * scale;
                return type == TemporalType.Month ? Math.Max(1, Math.Round(v)) : v;
            }
        }

        return DefaultStep(type) * scale;
    }

    /// <summary>The step base: <c>min</c>, else the <c>value</c> attribute, else the type's default (HTML §4.10.5.3.8).</summary>
    public static long StepBase(TemporalType type, string? min, string? valueAttribute)
    {
        if (TryToNumber(type, min, out long b) || TryToNumber(type, valueAttribute, out b))
        {
            return b;
        }

        // The Monday of 1970-W01 is 1969-12-29.
        return type == TemporalType.Week ? -3 * MsPerDay : 0;
    }

    /// <summary>Whether a valid value is off the step lattice.</summary>
    public static bool IsStepMismatch(TemporalType type, long value, string? min, string? valueAttribute, string? step)
    {
        decimal st = StepOf(type, step);
        if (st == 0)
        {
            return false;
        }

        decimal diff = value - StepBase(type, min, valueAttribute);
        return diff % st != 0;
    }

    /// <summary>
    /// Range overflow and underflow of a valid value against <c>min</c> and <c>max</c>. A time whose minimum is after its maximum has a reversed range
    /// (HTML §4.10.5.1.10): it is out of range only between them.
    /// </summary>
    public static void RangeFlags(TemporalType type, long value, string? min, string? max, out bool underflow, out bool overflow)
    {
        underflow = overflow = false;
        bool hasMin = TryToNumber(type, min, out long lo);
        bool hasMax = TryToNumber(type, max, out long hi);
        if (type == TemporalType.Time && hasMin && hasMax && lo > hi)
        {
            bool out_ = value < lo && value > hi;
            underflow = overflow = out_;
            return;
        }

        underflow = hasMin && value < lo;
        overflow = hasMax && value > hi;
    }
}
