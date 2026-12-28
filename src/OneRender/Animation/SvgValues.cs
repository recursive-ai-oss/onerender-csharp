using System.Globalization;
using System.Text;
using OneRender.Style;
using OneRender.Tree;
using RecursiveAI.OneHtml.Css;

namespace OneRender.Animation;

// The properties of SVG elements that CSS boxes do not have (SVG 2 sections 10 and 13, and the geometry properties): how their computed
// values are written and how two of them interpolate (CSS Values 4 section 4: colours, numbers, lengths and lists of them).
internal static class SvgValues
{
    // In ordinal order.
    public static readonly string[] Names =
    [
        "cx", "cy", "fill", "fill-opacity", "height", "r", "rx", "ry", "stroke", "stroke-dasharray", "stroke-dashoffset", "stroke-opacity",
        "stroke-width", "width", "x", "y",
    ];

    // Longest list a repeated dash array may reach.
    private const int MaxList = 256;

    public static bool IsName(string name) => Array.IndexOf(Names, name) >= 0;

    public static bool IsInherited(string name) => name is "fill" or "stroke" or "fill-opacity" or "stroke-opacity" or "stroke-width" or "stroke-dasharray" or "stroke-dashoffset";

    public static bool IsGeometry(string name) => name is "cx" or "cy" or "r" or "rx" or "ry" or "x" or "y" or "width" or "height";

    public static string Initial(string name) => name switch
    {
        "fill" => "rgb(0, 0, 0)",
        "stroke" or "stroke-dasharray" => "none",
        "fill-opacity" or "stroke-opacity" or "stroke-width" => "1",
        "stroke-dashoffset" or "cx" or "cy" or "r" or "x" or "y" => "0",
        _ => string.Empty, // auto
    };

    /// <summary>The computed text of a value: a plain colour, user units without <c>px</c>, list items separated by one space.</summary>
    public static string Normalize(string name, string text, SvgLengthEnv? lengths, double fontSize, ColorValue current, bool dark)
    {
        text = text.Trim();
        if (text.Length == 0)
        {
            return text;
        }

        if (name is "fill" or "stroke")
        {
            if (text.Equals("currentcolor", StringComparison.OrdinalIgnoreCase))
            {
                return SvgSerializer.Rgb(current);
            }

            if (TryColor(text, dark, out CssColor c) && !c.IsCurrentColor)
            {
                return SvgSerializer.Rgb(SvgSerializer.ToColorValue(in c, dark));
            }

            return text.Equals("none", StringComparison.OrdinalIgnoreCase) ? "none" : text;
        }

        if (lengths?.Lower(text, fontSize) is { } lowered)
        {
            text = lowered;
        }

        if (text.Length > 4096)
        {
            return text;
        }

        var sb = new StringBuilder(text.Length);
        foreach (string part in text.Split([' ', ',', '\t', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries))
        {
            ReadOnlySpan<char> p = part;
            if (p.EndsWith("px", StringComparison.OrdinalIgnoreCase))
            {
                p = p[..^2];
            }

            if (sb.Length > 0)
            {
                sb.Append(' ');
            }

            sb.Append(p);
        }

        return sb.ToString();
    }

    /// <summary>The element's own value as the start of a composed one: the cascaded text in computed form, else the initial value.</summary>
    public static string Underlying(string name, string? cascaded) =>
        string.IsNullOrWhiteSpace(cascaded) ? Initial(name) : Normalize(name, cascaded, null, 0, default, false);

    /// <summary>
    /// Web Animations 1 section 5.4.4: <paramref name="value"/> added to the underlying value, number by number (CSS Values 4 section 3).
    /// Accumulation is the same for these types. Values that do not add (colours, keywords, lists of other units) replace.
    /// </summary>
    public static string Add(string name, string underlying, string value)
    {
        if (name is "fill" or "stroke" || !TryPairs(name, underlying, value, out double[] a, out double[] b, out bool[] percent, out int n))
        {
            return value;
        }

        var sb = new StringBuilder(n * 8);
        for (int i = 0; i < n; i++)
        {
            if (i > 0)
            {
                sb.Append(' ');
            }

            sb.Append((a[i] + b[i]).ToString("0.#####", CultureInfo.InvariantCulture));
            if (percent[i])
            {
                sb.Append('%');
            }
        }

        return sb.ToString();
    }

    /// <summary>The value as <c>getComputedStyle</c> writes it: lengths with their unit (CSSOM section 9).</summary>
    public static string Resolved(string name, string value)
    {
        if (name is "fill" or "stroke" or "fill-opacity" or "stroke-opacity")
        {
            return value;
        }

        var sb = new StringBuilder(value.Length + 8);
        foreach (string part in value.Split(' ', StringSplitOptions.RemoveEmptyEntries))
        {
            if (sb.Length > 0)
            {
                sb.Append(", ");
            }

            sb.Append(part);
            if (double.TryParse(part, NumberStyles.Float, CultureInfo.InvariantCulture, out _))
            {
                sb.Append("px");
            }
        }

        return sb.ToString();
    }

    public static bool CanInterpolate(string name, string from, string to) =>
        name is "fill" or "stroke" ? TryColor(from, false, out _) && TryColor(to, false, out _) : TryPairs(name, from, to, out _, out _, out _, out _);

    /// <summary>The value between two computed values; values that do not interpolate swap half way (CSS Values 4 section 4).</summary>
    public static string Interpolate(string name, string from, string to, double t)
    {
        if (name is "fill" or "stroke")
        {
            if (TryColor(from, false, out CssColor a) && TryColor(to, false, out CssColor b))
            {
                return SvgSerializer.Rgb(Mix(SvgSerializer.ToColorValue(in a, false), SvgSerializer.ToColorValue(in b, false), t));
            }
        }
        else if (TryPairs(name, from, to, out double[] x, out double[] y, out bool[] percent, out int n))
        {
            var sb = new StringBuilder(n * 8);
            bool positive = name is not ("stroke-dashoffset" or "cx" or "cy" or "x" or "y");
            for (int i = 0; i < n; i++)
            {
                double v = x[i] + ((y[i] - x[i]) * t);
                if (positive && v < 0)
                {
                    v = 0;
                }

                if (name is "fill-opacity" or "stroke-opacity")
                {
                    v = Math.Min(v, 1);
                }

                if (i > 0)
                {
                    sb.Append(' ');
                }

                sb.Append((v + 0.0).ToString("0.#####", CultureInfo.InvariantCulture));
                if (percent[i])
                {
                    sb.Append('%');
                }
            }

            return sb.ToString();
        }

        return t < 0.5 ? from : to;
    }

    // Premultiplied, as CSS Color 4 section 12.3 interpolates.
    private static ColorValue Mix(ColorValue a, ColorValue b, double t)
    {
        float u = (float)t;
        float alpha = Math.Clamp(a.A + ((b.A - a.A) * u), 0f, 1f);
        if (!(alpha > 0))
        {
            return new ColorValue(0, 0, 0, 0);
        }

        float Channel(float x, float y) => ((x * a.A) + (((y * b.A) - (x * a.A)) * u)) / alpha;
        return new ColorValue(Channel(a.R, b.R), Channel(a.G, b.G), Channel(a.B, b.B), alpha);
    }

    private static bool TryColor(string text, bool dark, out CssColor color)
    {
        color = default;
        return text.Length is > 0 and <= 256 && !text.Equals("none", StringComparison.OrdinalIgnoreCase)
            && CssColor.TryParse(CssTree.ParseComponentValueList(text).Values, out color, dark ? SvgSerializer.DarkOptions : ColorParseOptions.Default) && !color.IsCurrentColor;
    }

    // The two lists as numbers of equal length. Dash lists of different lengths repeat up to their least common multiple (SVG 2 section 13.5.6).
    private static bool TryPairs(string name, string from, string to, out double[] a, out double[] b, out bool[] percent, out int count)
    {
        count = 0;
        percent = [];
        b = [];
        if (!TryNumbers(from, out a, out bool[] pa) || !TryNumbers(to, out double[] y, out bool[] pb))
        {
            return false;
        }

        int m = a.Length, n = y.Length;
        if (m != n)
        {
            if (name != "stroke-dasharray")
            {
                return false;
            }

            // An odd dash list stands for itself twice over.
            int p = m, q = n;
            while (q != 0)
            {
                (p, q) = (q, p % q);
            }

            long lcm = (long)m / p * n;
            if (lcm > MaxList)
            {
                return false;
            }

            count = (int)lcm;
        }
        else
        {
            count = m;
        }

        var x2 = new double[count];
        var y2 = new double[count];
        percent = new bool[count];
        for (int i = 0; i < count; i++)
        {
            x2[i] = a[i % m];
            y2[i] = y[i % n];
            bool l = pa[i % m], r = pb[i % n];
            if (l != r && x2[i] != 0 && y2[i] != 0)
            {
                return false;
            }

            percent[i] = (l && x2[i] != 0) || (r && y2[i] != 0) || (l && r);
        }

        a = x2;
        b = y2;
        return true;
    }

    private static bool TryNumbers(string text, out double[] values, out bool[] percent)
    {
        values = [];
        percent = [];
        if (text.Length is 0 or > 4096)
        {
            return false;
        }

        string[] parts = text.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length is 0 or > MaxList)
        {
            return false;
        }

        values = new double[parts.Length];
        percent = new bool[parts.Length];
        for (int i = 0; i < parts.Length; i++)
        {
            ReadOnlySpan<char> p = parts[i];
            if (p[^1] == '%')
            {
                percent[i] = true;
                p = p[..^1];
            }

            if (!double.TryParse(p, NumberStyles.Float, CultureInfo.InvariantCulture, out values[i]) || !double.IsFinite(values[i]))
            {
                return false;
            }
        }

        return true;
    }
}
