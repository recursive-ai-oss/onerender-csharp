using System.Globalization;

namespace OneRender.Forms;

/// <summary>
/// The numbers behind <c>range</c>, <c>progress</c> and <c>meter</c> controls (HTML §4.10.5.1.13, §4.10.13 and §4.10.14): parsing
/// the attributes, clamping the value, and turning it into how far along the track the bar is drawn.
/// </summary>
public static class FormValues
{
    /// <summary>Parses a floating-point number as the HTML attribute rules accept it (§2.3.4.3): no leading plus, no exponent without digits, finite.</summary>
    /// <param name="text">The attribute value; null or empty fails.</param>
    /// <param name="value">The number.</param>
    /// <returns>True when the text is a valid floating-point number.</returns>
    public static bool TryParseNumber(string? text, out double value)
    {
        value = 0;
        if (string.IsNullOrEmpty(text) || text.Length > 64)
        {
            return false;
        }

        if (!IsValidFloatingPoint(text))
        {
            return false;
        }

        if (!double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double d) || double.IsNaN(d) || double.IsInfinity(d))
        {
            return false;
        }

        value = d;
        return true;
    }

    /// <summary>
    /// How many characters wide a number input is when it has both <c>min</c> and <c>max</c>: the longer of the two written with as many decimals as
    /// the most precise of <c>min</c>, <c>max</c> and <c>step</c> (a minus sign counts). Zero when the input keeps the default width of a text field:
    /// either bound missing or not a number, or <c>step="any"</c>. Measured from Chrome (the specifications leave the width to the user agent).
    /// </summary>
    /// <param name="min">The <c>min</c> attribute.</param>
    /// <param name="max">The <c>max</c> attribute.</param>
    /// <param name="step">The <c>step</c> attribute, or null.</param>
    /// <returns>The character count, or 0.</returns>
    internal static int NumberFieldCharacters(string? min, string? max, string? step)
    {
        if (!TryParseNumber(min, out double lo) || !TryParseNumber(max, out double hi) || min!.Contains('e', StringComparison.OrdinalIgnoreCase) || max!.Contains('e', StringComparison.OrdinalIgnoreCase)
            || (step is not null && string.Equals(step.Trim(), "any", StringComparison.OrdinalIgnoreCase)))
        {
            return 0;
        }

        int decimals = Math.Max(Decimals(min), Decimals(max));
        if (step is not null && TryParseNumber(step, out double st) && st > 0 && !step.Contains('e', StringComparison.OrdinalIgnoreCase))
        {
            decimals = Math.Max(decimals, Decimals(step));
        }

        return Math.Max(Written(lo, decimals), Written(hi, decimals));
    }

    private static int Decimals(string text)
    {
        int dot = text.IndexOf('.', StringComparison.Ordinal);
        return dot < 0 ? 0 : text.Length - dot - 1;
    }

    private static int Written(double v, int decimals)
    {
        double a = Math.Abs(v);
        int digits = 1;
        while (a >= 10 && digits < 400)
        {
            a /= 10;
            digits++;
        }

        return (v < 0 ? 1 : 0) + digits + (decimals > 0 ? 1 + decimals : 0);
    }

    // HTML §2.3.4.3: an optional minus, digits with an optional fraction (or a fraction alone), then an optional exponent.
    private static bool IsValidFloatingPoint(string t)
    {
        int i = 0;
        if (i < t.Length && t[i] == '-')
        {
            i++;
        }

        int digits = 0;
        while (i < t.Length && char.IsAsciiDigit(t[i]))
        {
            i++;
            digits++;
        }

        if (i < t.Length && t[i] == '.')
        {
            i++;
            int fraction = 0;
            while (i < t.Length && char.IsAsciiDigit(t[i]))
            {
                i++;
                fraction++;
            }

            if (fraction == 0)
            {
                return false;
            }
        }
        else if (digits == 0)
        {
            return false;
        }

        if (i < t.Length && t[i] is 'e' or 'E')
        {
            i++;
            if (i < t.Length && t[i] is '-' or '+')
            {
                i++;
            }

            int exp = 0;
            while (i < t.Length && char.IsAsciiDigit(t[i]))
            {
                i++;
                exp++;
            }

            if (exp == 0)
            {
                return false;
            }
        }

        return i == t.Length;
    }

    /// <summary>
    /// The numbers of a range control (HTML §4.10.5.1.13): the minimum defaults to 0, the maximum to 100 (and is at least the minimum), the
    /// default value is the midpoint, and a value snaps to the step counted from the minimum and is clamped to the range.
    /// </summary>
    public readonly struct RangeSpec
    {
        internal RangeSpec(double min, double max, double step)
        {
            Min = min;
            Max = max;
            Step = step;
        }

        /// <summary>The smallest value.</summary>
        public double Min { get; }

        /// <summary>The largest value, at least <see cref="Min"/>.</summary>
        public double Max { get; }

        /// <summary>The step, or 0 when the step attribute is <c>any</c>.</summary>
        public double Step { get; }

        /// <summary>Reads the <c>min</c>, <c>max</c> and <c>step</c> attributes.</summary>
        /// <param name="min">The <c>min</c> attribute, or null.</param>
        /// <param name="max">The <c>max</c> attribute, or null.</param>
        /// <param name="step">The <c>step</c> attribute, or null (1; <c>any</c> means no snapping).</param>
        /// <returns>The spec.</returns>
        public static RangeSpec From(string? min, string? max, string? step)
        {
            double mn = TryParseNumber(min, out double a) ? a : 0;
            double mx = TryParseNumber(max, out double b) ? b : 100;
            if (mx < mn)
            {
                mx = mn;
            }

            double st = 1;
            if (step is not null && step.Trim().Equals("any", StringComparison.OrdinalIgnoreCase))
            {
                st = 0;
            }
            else if (TryParseNumber(step, out double c) && c > 0)
            {
                st = c;
            }

            return new RangeSpec(mn, mx, st);
        }

        /// <summary>The value a range has when its value attribute is missing or invalid: the midpoint, snapped.</summary>
        public double Default => Snap(Min + ((Max - Min) / 2));

        /// <summary>The nearest value the step allows, within the range.</summary>
        /// <param name="value">Any number.</param>
        /// <returns>The snapped value.</returns>
        public double Snap(double value)
        {
            if (Step > 0)
            {
                value = Min + (Math.Round((value - Min) / Step, MidpointRounding.AwayFromZero) * Step);
                if (value > Max)
                {
                    value = Min + (Math.Floor((Max - Min) / Step) * Step);
                }
            }

            return Math.Clamp(value, Min, Max);
        }

        /// <summary>Where a value sits on the track.</summary>
        /// <param name="value">A value.</param>
        /// <returns>0 at the minimum to 1 at the maximum.</returns>
        public double Fraction(double value) => Max > Min ? Math.Clamp((value - Min) / (Max - Min), 0, 1) : 0;

        /// <summary>The value at a place on the track.</summary>
        /// <param name="fraction">0 to 1.</param>
        /// <returns>The snapped value.</returns>
        public double FromFraction(double fraction) => Snap(Min + (Math.Clamp(fraction, 0, 1) * (Max - Min)));
    }

    /// <summary>The thumb position of a range control from its attributes (see <see cref="RangeSpec"/>).</summary>
    /// <param name="valueAttribute">The <c>value</c> attribute, or null.</param>
    /// <param name="minAttribute">The <c>min</c> attribute, or null.</param>
    /// <param name="maxAttribute">The <c>max</c> attribute, or null.</param>
    /// <param name="stepAttribute">The <c>step</c> attribute, or null.</param>
    /// <returns>0 (minimum) to 1 (maximum).</returns>
    public static double RangeFraction(string? valueAttribute, string? minAttribute, string? maxAttribute, string? stepAttribute)
    {
        RangeSpec spec = RangeSpec.From(minAttribute, maxAttribute, stepAttribute);
        return spec.Fraction(TryParseNumber(valueAttribute, out double v) ? spec.Snap(v) : spec.Default);
    }

    /// <summary>The fraction a <c>progress</c> bar is filled (§4.10.13): value over max (default 1); NaN when there is no valid value (an indeterminate bar).</summary>
    /// <param name="valueAttribute">The <c>value</c> attribute, or null.</param>
    /// <param name="maxAttribute">The <c>max</c> attribute, or null.</param>
    /// <returns>0 to 1, or NaN.</returns>
    public static double ProgressFraction(string? valueAttribute, string? maxAttribute)
    {
        double max = TryParseNumber(maxAttribute, out double m) && m > 0 ? m : 1;
        if (valueAttribute is null)
        {
            return double.NaN;
        }

        // HTML §4.10.13: a value that is specified but does not parse counts as 0 (lenient rules: a leading plus is read), and the
        // value is clamped to 0..max.
        double v = ParseLenient(valueAttribute);
        return Math.Clamp(v, 0, max) / max;
    }

    // HTML §2.3.4.3 rules for parsing floating-point number values: leading whitespace, an optional sign, the longest numeric prefix; 0 on failure.
    private static double ParseLenient(string text)
    {
        int i = 0;
        while (i < text.Length && text[i] is ' ' or '\t' or '\n' or '\f' or '\r')
        {
            i++;
        }

        int start = i;
        if (i < text.Length && text[i] is '+' or '-')
        {
            i++;
        }

        int digits = 0;
        while (i < text.Length && char.IsAsciiDigit(text[i]))
        {
            i++;
            digits++;
        }

        if (i + 1 < text.Length && text[i] == '.' && char.IsAsciiDigit(text[i + 1]))
        {
            i++;
            while (i < text.Length && char.IsAsciiDigit(text[i]))
            {
                i++;
                digits++;
            }
        }

        if (digits == 0)
        {
            return 0;
        }

        int mantissaEnd = i;
        if (i < text.Length && text[i] is 'e' or 'E')
        {
            int j = i + 1;
            if (j < text.Length && text[j] is '+' or '-')
            {
                j++;
            }

            if (j < text.Length && char.IsAsciiDigit(text[j]))
            {
                while (j < text.Length && char.IsAsciiDigit(text[j]))
                {
                    j++;
                }

                mantissaEnd = j;
            }
        }

        string slice = text.Substring(start, mantissaEnd - start);
        return double.TryParse(slice, NumberStyles.Float, CultureInfo.InvariantCulture, out double d) && double.IsFinite(d) ? d : 0;
    }

    /// <summary>The gauge region a meter's value is in (§4.10.14).</summary>
    public enum MeterRegion
    {
        /// <summary>The optimum region: drawn green.</summary>
        Optimum,

        /// <summary>The suboptimal region: drawn yellow.</summary>
        Suboptimum,

        /// <summary>The even less good region: drawn red.</summary>
        EvenLessGood,
    }

    /// <summary>Resolves a meter's attributes into the fraction it is filled and the region its value falls in (HTML §4.10.14 "meter"; the algorithm for the gauge regions).</summary>
    /// <param name="value">The <c>value</c> attribute, or null (0).</param>
    /// <param name="min">The <c>min</c> attribute, or null (0).</param>
    /// <param name="max">The <c>max</c> attribute, or null (1).</param>
    /// <param name="low">The <c>low</c> attribute, or null (the minimum).</param>
    /// <param name="high">The <c>high</c> attribute, or null (the maximum).</param>
    /// <param name="optimum">The <c>optimum</c> attribute, or null (the midpoint).</param>
    /// <param name="region">Which region the value is in.</param>
    /// <returns>The fraction of the bar that is filled, 0 to 1.</returns>
    public static double MeterFraction(string? value, string? min, string? max, string? low, string? high, string? optimum, out MeterRegion region)
    {
        double mn = TryParseNumber(min, out double a) ? a : 0;
        double mx = TryParseNumber(max, out double b) ? Math.Max(b, mn) : Math.Max(1, mn);
        double v = Math.Clamp(TryParseNumber(value, out double c) ? c : 0, mn, mx);
        double lo = Math.Clamp(TryParseNumber(low, out double d) ? d : mn, mn, mx);
        double hi = Math.Clamp(TryParseNumber(high, out double e) ? e : mx, lo, mx);
        double opt = Math.Clamp(TryParseNumber(optimum, out double f) ? f : mn + ((mx - mn) / 2), mn, mx);

        if (opt < lo)
        {
            region = v < lo ? MeterRegion.Optimum : v <= hi ? MeterRegion.Suboptimum : MeterRegion.EvenLessGood;
        }
        else if (opt > hi)
        {
            region = v > hi ? MeterRegion.Optimum : v >= lo ? MeterRegion.Suboptimum : MeterRegion.EvenLessGood;
        }
        else
        {
            region = v >= lo && v <= hi ? MeterRegion.Optimum : MeterRegion.Suboptimum;
        }

        return mx > mn ? (v - mn) / (mx - mn) : 0;
    }
}
