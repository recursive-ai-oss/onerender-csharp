using System.Globalization;
using System.Text;
using OneRender.Forms;
using RecursiveAI.OneHtml;

namespace OneRender.Interaction;

// Chrome 156's English wording of the problems that depend on what is wrong with the value: e-mail addresses, limits and steps.
public sealed partial class InteractivePage
{
    private const string InvalidValue = "Please enter a valid value.";

    // What is wrong with the first address that fails (HTML §4.10.5.1.5: a local part of atext and dots, "@", then labels of letters,
    // digits and inner hyphens).
    private static string EmailMessage(string value, bool multiple)
    {
        string address = value;
        if (multiple)
        {
            foreach (string part in value.Split(','))
            {
                address = part.Trim(' ', '\t', '\n', '\f', '\r');
                if (!IsEmail(address))
                {
                    break;
                }
            }

            if (address.Length == 0)
            {
                return "Please enter a non-empty email address.";
            }
        }

        int at = address.IndexOf('@', StringComparison.Ordinal);
        if (at < 0)
        {
            return "Please include an '@' in the email address. '" + address + "' is missing an '@'.";
        }

        if (at == 0)
        {
            return "Please enter a part followed by '@'. '" + address + "' is incomplete.";
        }

        if (at == address.Length - 1)
        {
            return "Please enter a part following '@'. '" + address + "' is incomplete.";
        }

        for (int i = 0; i < at; i++)
        {
            if (!(char.IsAsciiLetterOrDigit(address[i]) || ".!#$%&'*+/=?^_`{|}~-".Contains(address[i], StringComparison.Ordinal)))
            {
                return "A part followed by '@' should not contain the symbol '" + SymbolAt(address, i) + "'.";
            }
        }

        for (int i = at + 1; i < address.Length; i++)
        {
            if (!(char.IsAsciiLetterOrDigit(address[i]) || address[i] is '-' or '.'))
            {
                return "A part following '@' should not contain the symbol '" + SymbolAt(address, i) + "'.";
            }
        }

        string domain = address[(at + 1)..];
        return domain.StartsWith('.') || domain.EndsWith('.') || domain.Contains("..", StringComparison.Ordinal)
            ? "'.' is used at a wrong position in '" + domain + "'."
            : "Please enter an email address.";
    }

    private static string SymbolAt(string text, int index) =>
        Rune.TryGetRuneAt(text, index, out Rune rune) ? rune.ToString() : "\uFFFD";

    private string NumberLimitMessage(Node control, ValidityState v)
    {
        bool hasMin = TryDecimal((control.GetAttribute("min") ?? string.Empty).Trim(), out decimal min);
        bool hasMax = TryDecimal((control.GetAttribute("max") ?? string.Empty).Trim(), out decimal max);
        if (v.RangeUnderflow && hasMin)
        {
            return "Value must be greater than or equal to " + Shown(min) + ".";
        }

        if (v.RangeOverflow && hasMax)
        {
            return "Value must be less than or equal to " + Shown(max) + ".";
        }

        if (!v.StepMismatch || !TryDecimal(GetValue(control), out decimal value))
        {
            return InvalidValue;
        }

        decimal step = TryDecimal((control.GetAttribute("step") ?? string.Empty).Trim(), out decimal s) && s > 0 ? s : 1;
        decimal origin = hasMin ? min : TryDecimal(control.GetAttribute("value") ?? string.Empty, out decimal initial) ? initial : 0;
        try
        {
            decimal remainder = (value - origin) % step;
            decimal below = value - (remainder < 0 ? remainder + step : remainder);
            decimal above = below + step;
            return NearestMessage(
                (!hasMin || below >= min) && (!hasMax || below <= max) ? Shown(below) : null,
                (!hasMin || above >= min) && (!hasMax || above <= max) ? Shown(above) : null);
        }
        catch (OverflowException)
        {
            return InvalidValue;
        }
    }

    private static string Shown(decimal value) => value.ToString("0.############################", CultureInfo.InvariantCulture);

    private static string NearestMessage(string? below, string? above) =>
        below is not null && above is not null ? "Please enter a valid value. The two nearest valid values are " + below + " and " + above + "."
        : below is not null || above is not null ? "Please enter a valid value. The nearest valid value is " + (below ?? above) + "."
        : InvalidValue;

    private string TemporalLimitMessage(Node control, TemporalType type, ValidityState v)
    {
        bool hasMin = TemporalValues.TryToNumber(type, control.GetAttribute("min"), out long min);
        bool hasMax = TemporalValues.TryToNumber(type, control.GetAttribute("max"), out long max);
        if (type == TemporalType.Time && hasMin && hasMax && min > max && (v.RangeUnderflow || v.RangeOverflow))
        {
            return "Value must be between " + Shown(type, min) + " and " + Shown(type, max) + ".";
        }

        if (v.RangeUnderflow && hasMin)
        {
            return "Value must be " + Shown(type, min) + " or later.";
        }

        if (v.RangeOverflow && hasMax)
        {
            return "Value must be " + Shown(type, max) + " or earlier.";
        }

        decimal stepped = TemporalValues.StepOf(type, control.GetAttribute("step"));
        if (!v.StepMismatch || stepped < 1 || stepped > long.MaxValue / 4 || !TemporalValues.TryToNumber(type, TemporalValueOf(control), out long value))
        {
            return InvalidValue;
        }

        long step = (long)stepped;
        long remainder = (value - TemporalValues.StepBase(type, control.GetAttribute("min"), control.GetAttribute("value"))) % step;
        long below = value - (remainder < 0 ? remainder + step : remainder);
        long above = below + step;
        return NearestMessage(
            (!hasMin || below >= min) && (!hasMax || below <= max) ? Shown(type, below) : null,
            (!hasMin || above >= min) && (!hasMax || above <= max) ? Shown(type, above) : null);
    }

    // A date or time in the number of its type (days, months or milliseconds) as Chrome writes it in en-US; null when out of the calendar.
    private static string Shown(TemporalType type, long number)
    {
        const long msPerDay = 86_400_000L;
        if (type == TemporalType.Month)
        {
            long year = 1970 + (number / 12) - (number % 12 < 0 ? 1 : 0);
            int month = (int)(((number % 12) + 12) % 12);
            return s_longMonths[month] + " " + year.ToString("0000", CultureInfo.InvariantCulture);
        }

        long days = (number / msPerDay) - (number % msPerDay < 0 ? 1 : 0);
        if (type == TemporalType.Week)
        {
            TemporalValues.WeekOfDays(days, out long weekYear, out int week);
            return "Week " + week.ToString("00", CultureInfo.InvariantCulture) + ", " + weekYear.ToString("0000", CultureInfo.InvariantCulture);
        }

        TemporalValues.CivilFromDays(days, out long y, out int m, out int d);
        string date = m.ToString("00", CultureInfo.InvariantCulture) + "/" + d.ToString("00", CultureInfo.InvariantCulture) + "/" + y.ToString("0000", CultureInfo.InvariantCulture);
        if (type == TemporalType.Date)
        {
            return date;
        }

        int ms = (int)(number - (days * msPerDay));
        int hour = ms / 3_600_000, minute = ms / 60_000 % 60, second = ms / 1000 % 60, fraction = ms % 1000;
        string time = (hour % 12 == 0 ? 12 : hour % 12).ToString(CultureInfo.InvariantCulture) + ":" + minute.ToString("00", CultureInfo.InvariantCulture)
            + (second != 0 || fraction != 0 ? ":" + second.ToString("00", CultureInfo.InvariantCulture) : string.Empty)
            + (fraction != 0 ? "." + fraction.ToString("000", CultureInfo.InvariantCulture) : string.Empty)
            + (hour >= 12 ? " PM" : " AM");
        return type == TemporalType.Time ? time : date + ", " + time;
    }

    private static readonly string[] s_longMonths =
        ["January", "February", "March", "April", "May", "June", "July", "August", "September", "October", "November", "December"];
}
