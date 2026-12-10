using RecursiveAI.OneHtml;
using OneRender.Tree;

namespace OneRender.Forms;

/// <summary>Reading the attributes of a date or time input into the editing model.</summary>
internal static class TemporalInputs
{
    /// <summary>The type of an input element, or <see cref="TemporalType.None"/> for anything else.</summary>
    public static TemporalType TypeOf(Node element)
    {
        element = DocumentSnapshots.Current(element);
        if (!element.IsElement || element.Namespace != ElementNamespace.Html || !element.LocalName.Equals("input", StringComparison.Ordinal))
        {
            return TemporalType.None;
        }

        return element.GetAttribute("type") is { } t ? TemporalValues.TypeOf(t) : TemporalType.None;
    }

    /// <summary>The value the <c>value</c> attribute gives, sanitized for the type.</summary>
    public static string AttributeValue(Node element, TemporalType type) => TemporalValues.Sanitize(type, DocumentSnapshots.Current(element).GetAttribute("value"));

    /// <summary>Which time fields an input shows: seconds when the step is not a whole number of minutes (or the value has seconds), milliseconds when it is fractional.</summary>
    public static void TimeFields(TemporalType type, string? step, string value, out bool seconds, out bool milliseconds)
    {
        seconds = milliseconds = false;
        if (type is not (TemporalType.Time or TemporalType.DateTimeLocal))
        {
            return;
        }

        decimal st = TemporalValues.StepOf(type, step);
        if (st > 0)
        {
            // st is in milliseconds.
            milliseconds = st % 1000 != 0;
            seconds = st % 60000 != 0;
        }

        int t = value.IndexOfAny(['T', ' ']);
        string time = t >= 0 ? value[(t + 1)..] : value;
        if (time.Length >= 8)
        {
            // Chrome 156 shows the seconds field only for a value whose seconds or fraction are not zero ("10:30:00" measured as wide as "10:30").
            bool fraction = time.Length > 9 && time.AsSpan(9).IndexOfAnyExcept('0') >= 0;
            bool secondsSet = time[6] != '0' || time[7] != '0' || fraction;
            seconds |= secondsSet;
            milliseconds |= fraction;
        }
    }

    /// <summary>A new editor for an input, filled with <paramref name="value"/> (a sanitized value).</summary>
    public static TemporalEditor NewEditor(Node element, TemporalType type, string value)
    {
        element = DocumentSnapshots.Current(element);
        TimeFields(type, element.GetAttribute("step"), value, out bool s, out bool ms);
        var ed = new TemporalEditor(type, s, ms)
        {
            Min = element.GetAttribute("min"),
            Max = element.GetAttribute("max"),
        };
        ed.Load(value);
        return ed;
    }
}
