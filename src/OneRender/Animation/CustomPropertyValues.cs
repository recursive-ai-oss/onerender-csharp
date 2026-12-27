using System.Globalization;
using System.Numerics;
using System.Text;
using OneRender.Style;

namespace OneRender.Animation;

/// <summary>The component names a registered custom property's syntax can hold (CSS Properties and Values API 1 §5.1).</summary>
internal enum CustomKind : byte
{
    /// <summary>A keyword written in the syntax string (<c>auto</c>, <c>none</c>); never interpolated.</summary>
    Keyword,
    Length,
    Number,
    Integer,
    Percentage,
    LengthPercentage,
    Color,
    Image,
    Url,
    Angle,
    Time,
    Resolution,
    TransformFunction,
    TransformList,
    CustomIdent,
}

/// <summary>How a syntax component repeats: not at all, space-separated (<c>+</c>) or comma-separated (<c>#</c>).</summary>
internal enum CustomListKind : byte
{
    None,
    Space,
    Comma,
}

/// <summary>A parsed syntax string: the alternatives of a registered custom property, or the universal syntax.</summary>
internal sealed class CustomSyntax
{
    private CustomSyntax(CustomKind[] kinds, string?[] keywords, CustomListKind[] lists, bool universal)
    {
        Kinds = kinds;
        Keywords = keywords;
        Lists = lists;
        IsUniversal = universal;
    }

    /// <summary>The universal syntax <c>*</c>: any value, never interpolated.</summary>
    public static CustomSyntax Universal { get; } = new([], [], [], true);

    /// <summary>True for <c>*</c>.</summary>
    public bool IsUniversal { get; }

    /// <summary>The kind of each alternative, in order.</summary>
    public CustomKind[] Kinds { get; }

    /// <summary>The keyword of each <see cref="CustomKind.Keyword"/> alternative; null for the others.</summary>
    public string?[] Keywords { get; }

    /// <summary>The multiplier of each alternative.</summary>
    public CustomListKind[] Lists { get; }

    /// <summary>
    /// Parses a syntax string (Properties and Values API 1 §5.1). Returns null for a string this reader does not know, which then
    /// behaves like the universal syntax: it never interpolates.
    /// </summary>
    /// <param name="text">The syntax, without the quotes of an <c>@property</c> descriptor.</param>
    public static CustomSyntax? Parse(string text)
    {
        string t = text.Trim();
        if (t == "*")
        {
            return Universal;
        }

        string[] parts = t.Split('|');
        if (parts.Length == 0 || parts.Length > 64)
        {
            return null;
        }

        var kinds = new CustomKind[parts.Length];
        var keywords = new string?[parts.Length];
        var lists = new CustomListKind[parts.Length];
        for (int i = 0; i < parts.Length; i++)
        {
            string p = parts[i].Trim();
            if (p.Length == 0)
            {
                return null;
            }

            if (p[0] != '<')
            {
                for (int k = 0; k < p.Length; k++)
                {
                    char c = p[k];
                    if (!(char.IsAsciiLetterOrDigit(c) || c is '-' or '_' || c >= '\u0080'))
                    {
                        return null;
                    }
                }

                kinds[i] = CustomKind.Keyword;
                keywords[i] = p;
                continue;
            }

            int close = p.IndexOf('>', StringComparison.Ordinal);
            if (close < 0)
            {
                return null;
            }

            string name = p.Substring(1, close - 1);
            string rest = p.Substring(close + 1).Trim();
            lists[i] = rest switch { "" => CustomListKind.None, "+" => CustomListKind.Space, "#" => CustomListKind.Comma, _ => (CustomListKind)255 };
            if (lists[i] == (CustomListKind)255)
            {
                return null;
            }

            switch (name)
            {
                case "length": kinds[i] = CustomKind.Length; break;
                case "number": kinds[i] = CustomKind.Number; break;
                case "integer": kinds[i] = CustomKind.Integer; break;
                case "percentage": kinds[i] = CustomKind.Percentage; break;
                case "length-percentage": kinds[i] = CustomKind.LengthPercentage; break;
                case "color": kinds[i] = CustomKind.Color; break;
                case "image": kinds[i] = CustomKind.Image; break;
                case "url": kinds[i] = CustomKind.Url; break;
                case "angle": kinds[i] = CustomKind.Angle; break;
                case "time": kinds[i] = CustomKind.Time; break;
                case "resolution": kinds[i] = CustomKind.Resolution; break;
                case "transform-function": kinds[i] = CustomKind.TransformFunction; break;
                case "transform-list": kinds[i] = CustomKind.TransformList; break;
                case "custom-ident": kinds[i] = CustomKind.CustomIdent; break;
                default: return null;
            }
        }

        return new CustomSyntax(kinds, keywords, lists, false);
    }
}

/// <summary>One transform function of a registered custom property's value, with its arguments in canonical units.</summary>
internal sealed class CustomTransformFunction
{
    /// <summary>The function name in lower case (<c>translatex</c> is stored as written in <see cref="Written"/>).</summary>
    public string Name = string.Empty;

    /// <summary>The name as written, kept so a result that matches function by function reads like its inputs.</summary>
    public string Written = string.Empty;

    /// <summary>Arguments: px, a number or degrees. For a length-percentage argument this is the px part.</summary>
    public double[] Px = [];

    /// <summary>The percentage part of each length-percentage argument (0 for the other arguments).</summary>
    public double[] Pct = [];

    public bool HasPercent
    {
        get
        {
            foreach (double p in Pct)
            {
                if (p != 0)
                {
                    return true;
                }
            }

            return false;
        }
    }
}

/// <summary>
/// A computed value of a registered custom property, parsed against its syntax: which alternative it matched, and its items (one, or the
/// entries of a list). The values are those OneHtml computes: absolute px, deg, s, dppx and sRGB colours.
/// </summary>
internal sealed class CustomValue
{
    /// <summary>The value as text, as the cascade computed it.</summary>
    public string Text = string.Empty;

    /// <summary>The index of the matched alternative in the syntax.</summary>
    public int Component;

    public CustomKind Kind;
    public CustomListKind List;

    /// <summary>Numbers (or the percentage and px parts, or r, g, b, alpha), four per item.</summary>
    public double[] Numbers = [];

    /// <summary>The items of a transform component: one function list per item.</summary>
    public CustomTransformFunction[][]? Transforms;

    /// <summary>The number of items (1 unless the component repeats).</summary>
    public int Count;
}

/// <summary>
/// Interpolation of the computed values of registered custom properties by their syntax (CSS Properties and Values API 1 §5.2 and CSS
/// Transitions 1 §3: a pair of values interpolates when both match the same component, and otherwise changes discretely).
/// </summary>
internal static class CustomPropertyValues
{
    private const int MaxItems = 4096;
    private const int MaxTextLength = 1 << 16;

    // ------------------------------------------------------------------------------------------------------------ parsing

    /// <summary>Matches a computed value against a syntax; null when no alternative matches or the syntax is universal.</summary>
    public static CustomValue? Parse(CustomSyntax syntax, string? text)
    {
        if (text is null || syntax.IsUniversal || text.Length > MaxTextLength)
        {
            return null;
        }

        string t = text.Trim();
        for (int c = 0; c < syntax.Kinds.Length; c++)
        {
            CustomValue? v = ParseComponent(syntax, c, t);
            if (v is not null)
            {
                v.Text = t;
                return v;
            }
        }

        return null;
    }

    private static CustomValue? ParseComponent(CustomSyntax syntax, int c, string t)
    {
        CustomKind kind = syntax.Kinds[c];
        CustomListKind list = syntax.Lists[c];
        if (kind == CustomKind.Keyword)
        {
            return string.Equals(t, syntax.Keywords[c], StringComparison.Ordinal) ? new CustomValue { Component = c, Kind = kind, List = list, Count = 1 } : null;
        }

        List<string> items = list == CustomListKind.None ? [t] : SplitTopLevel(t, list == CustomListKind.Comma);
        if (items.Count == 0 || items.Count > MaxItems)
        {
            return null;
        }

        var v = new CustomValue { Component = c, Kind = kind, List = list, Count = items.Count, Numbers = new double[items.Count * 4] };
        if (kind is CustomKind.TransformFunction or CustomKind.TransformList)
        {
            v.Transforms = new CustomTransformFunction[items.Count][];
        }

        for (int i = 0; i < items.Count; i++)
        {
            string s = items[i];
            int o = i * 4;
            switch (kind)
            {
                case CustomKind.Number:
                    if (!TryNumber(s, out v.Numbers[o]))
                    {
                        return null;
                    }

                    break;
                case CustomKind.Integer:
                    if (!TryNumber(s, out v.Numbers[o]) || v.Numbers[o] != Math.Floor(v.Numbers[o]) || s.Contains('.', StringComparison.Ordinal) || s.Contains('e', StringComparison.OrdinalIgnoreCase))
                    {
                        return null;
                    }

                    break;
                case CustomKind.Percentage:
                    if (!s.EndsWith('%') || !TryNumber(s.AsSpan(0, s.Length - 1).ToString(), out v.Numbers[o]))
                    {
                        return null;
                    }

                    break;
                case CustomKind.Length:
                    if (!TryLength(s, out v.Numbers[o + 1]))
                    {
                        return null;
                    }

                    break;
                case CustomKind.LengthPercentage:
                    if (!TryLengthPercentage(s, out v.Numbers[o], out v.Numbers[o + 1]))
                    {
                        return null;
                    }

                    break;
                case CustomKind.Angle:
                    if (!TryDimension(s, out v.Numbers[o], AngleUnit))
                    {
                        return null;
                    }

                    break;
                case CustomKind.Time:
                    if (!TryDimension(s, out v.Numbers[o], TimeUnit))
                    {
                        return null;
                    }

                    break;
                case CustomKind.Resolution:
                    if (!TryDimension(s, out v.Numbers[o], ResolutionUnit))
                    {
                        return null;
                    }

                    break;
                case CustomKind.Color:
                    if (!TryColor(s, out v.Numbers[o], out v.Numbers[o + 1], out v.Numbers[o + 2], out v.Numbers[o + 3]))
                    {
                        return null;
                    }

                    break;
                case CustomKind.Url:
                    if (!(s.StartsWith("url(", StringComparison.OrdinalIgnoreCase) && s.EndsWith(')')))
                    {
                        return null;
                    }

                    break;
                case CustomKind.Image:
                    if (!IsImage(s))
                    {
                        return null;
                    }

                    break;
                case CustomKind.CustomIdent:
                    if (!IsCustomIdent(s))
                    {
                        return null;
                    }

                    break;
                case CustomKind.TransformFunction:
                case CustomKind.TransformList:
                {
                    CustomTransformFunction[]? fns = ParseTransformList(s);
                    if (fns is null || (kind == CustomKind.TransformFunction && fns.Length != 1))
                    {
                        return null;
                    }

                    v.Transforms![i] = fns;
                    break;
                }
            }
        }

        return v;
    }

    private static List<string> SplitTopLevel(string t, bool comma)
    {
        var parts = new List<string>();
        int depth = 0, start = 0;
        for (int i = 0; i <= t.Length; i++)
        {
            char ch = i < t.Length ? t[i] : (comma ? ',' : ' ');
            if (i < t.Length)
            {
                if (ch is '(' or '[')
                {
                    depth++;
                }
                else if (ch is ')' or ']')
                {
                    depth = Math.Max(depth - 1, 0);
                }
            }

            bool split = depth == 0 && (comma ? ch == ',' : char.IsWhiteSpace(ch));
            if (!split)
            {
                continue;
            }

            string piece = t.Substring(start, i - start).Trim();
            if (piece.Length > 0)
            {
                parts.Add(piece);
            }
            else if (comma)
            {
                parts.Clear();
                parts.Add(string.Empty);
                return [];
            }

            start = i + 1;
            if (parts.Count > MaxItems)
            {
                return parts;
            }
        }

        return parts;
    }

    private static bool TryNumber(string s, out double value)
    {
        value = 0;
        if (s.Length == 0 || !(char.IsAsciiDigit(s[0]) || s[0] is '+' or '-' or '.'))
        {
            return false;
        }

        return double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out value) && double.IsFinite(value);
    }

    // Splits "12.5px" into the number and the unit; the number may carry an exponent ("1e3px") but "em" is a unit, not an exponent.
    private static bool SplitDimension(string s, out double number, out string unit)
    {
        number = 0;
        unit = string.Empty;
        int i = 0;
        if (i < s.Length && s[i] is '+' or '-')
        {
            i++;
        }

        int digits = 0;
        while (i < s.Length && char.IsAsciiDigit(s[i]))
        {
            i++;
            digits++;
        }

        if (i < s.Length && s[i] == '.')
        {
            i++;
            while (i < s.Length && char.IsAsciiDigit(s[i]))
            {
                i++;
                digits++;
            }
        }

        if (digits == 0)
        {
            return false;
        }

        if (i + 1 < s.Length && s[i] is 'e' or 'E')
        {
            int j = i + 1;
            if (j < s.Length && s[j] is '+' or '-')
            {
                j++;
            }

            if (j < s.Length && char.IsAsciiDigit(s[j]))
            {
                while (j < s.Length && char.IsAsciiDigit(s[j]))
                {
                    j++;
                }

                i = j;
            }
        }

        unit = s.Substring(i);
        return double.TryParse(s.AsSpan(0, i), NumberStyles.Float, CultureInfo.InvariantCulture, out number) && double.IsFinite(number);
    }

    private static double AngleUnit(string unit) => unit.ToLowerInvariant() switch { "deg" => 1, "grad" => 0.9, "rad" => 180 / Math.PI, "turn" => 360, _ => double.NaN };

    private static double TimeUnit(string unit) => unit.ToLowerInvariant() switch { "s" => 1, "ms" => 0.001, _ => double.NaN };

    private static double ResolutionUnit(string unit) => unit.ToLowerInvariant() switch { "dppx" or "x" => 1, "dpi" => 1 / 96.0, "dpcm" => 2.54 / 96.0, _ => double.NaN };

    private static double LengthUnit(string unit) => unit.ToLowerInvariant() switch
    {
        "px" => 1,
        "cm" => 96 / 2.54,
        "mm" => 96 / 25.4,
        "q" => 96 / 101.6,
        "in" => 96,
        "pt" => 96 / 72.0,
        "pc" => 16,
        _ => double.NaN,
    };

    private static bool TryDimension(string s, out double value, Func<string, double> scale)
    {
        value = 0;
        if (!SplitDimension(s, out double n, out string unit))
        {
            return false;
        }

        double f = scale(unit);
        if (double.IsNaN(f))
        {
            return false;
        }

        value = n * f;
        return true;
    }

    private static bool TryLength(string s, out double px)
    {
        px = 0;
        if (!SplitDimension(s, out double n, out string unit))
        {
            return false;
        }

        if (unit.Length == 0)
        {
            return n == 0;
        }

        double f = LengthUnit(unit);
        if (double.IsNaN(f))
        {
            return false;
        }

        px = n * f;
        return true;
    }

    // A length-percentage as the cascade computes it: "12px", "50%", or calc() of one percentage and one length.
    private static bool TryLengthPercentage(string s, out double pct, out double px)
    {
        pct = 0;
        px = 0;
        if (s.StartsWith("calc(", StringComparison.OrdinalIgnoreCase) && s.EndsWith(')'))
        {
            string inner = s.Substring(5, s.Length - 6).Trim();
            // Terms are separated by " + " or " - ".
            int depth = 0;
            for (int i = 0; i < inner.Length; i++)
            {
                if (inner[i] == '(')
                {
                    return false;
                }

                if (i > 0 && i + 2 < inner.Length && inner[i] is '+' or '-' && inner[i - 1] == ' ' && inner[i + 1] == ' ' && depth == 0)
                {
                    string a = inner.Substring(0, i - 1).Trim();
                    string b = inner.Substring(i + 2).Trim();
                    if (!TryTerm(a, out double ap, out double ax) || !TryTerm(b, out double bp, out double bx))
                    {
                        return false;
                    }

                    double sign = inner[i] == '-' ? -1 : 1;
                    pct = ap + (sign * bp);
                    px = ax + (sign * bx);
                    return true;
                }
            }

            return TryTerm(inner, out pct, out px);
        }

        return TryTerm(s, out pct, out px);
    }

    private static bool TryTerm(string s, out double pct, out double px)
    {
        pct = 0;
        px = 0;
        if (s.EndsWith('%'))
        {
            return TryNumber(s.AsSpan(0, s.Length - 1).ToString(), out pct);
        }

        return TryLength(s, out px);
    }

    private static bool IsImage(string s)
    {
        if (!s.EndsWith(')'))
        {
            return false;
        }

        int open = s.IndexOf('(', StringComparison.Ordinal);
        if (open <= 0)
        {
            return false;
        }

        string name = s.Substring(0, open).ToLowerInvariant();
        return name is "url" or "image-set" or "-webkit-image-set" or "image" or "cross-fade" or "element" or "paint" || name.EndsWith("gradient", StringComparison.Ordinal);
    }

    private static bool IsCustomIdent(string s)
    {
        if (s.Length == 0 || s.Length > 256)
        {
            return false;
        }

        if (s.Equals("initial", StringComparison.OrdinalIgnoreCase) || s.Equals("inherit", StringComparison.OrdinalIgnoreCase) || s.Equals("unset", StringComparison.OrdinalIgnoreCase)
            || s.Equals("default", StringComparison.OrdinalIgnoreCase) || s.Equals("revert", StringComparison.OrdinalIgnoreCase) || s.Equals("revert-layer", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (char.IsAsciiDigit(s[0]))
        {
            return false;
        }

        foreach (char c in s)
        {
            if (!(char.IsAsciiLetterOrDigit(c) || c is '-' or '_' || c >= '\u0080'))
            {
                return false;
            }
        }

        return true;
    }

    // ------------------------------------------------------------------------------------------------------------ colors

    private static bool TryColor(string s, out double r, out double g, out double b, out double a)
    {
        r = g = b = 0;
        a = 1;
        if (s.Equals("transparent", StringComparison.OrdinalIgnoreCase))
        {
            a = 0;
            return true;
        }

        // Named colours and the colour functions of CSS Color 4 and 5 go through the cascade's own colour parser; what it leaves is read below.
        if (s.Length > 0 && s.Length < 512 && char.IsAsciiLetter(s[0])
            && RecursiveAI.OneHtml.Css.CssColor.TryParse(RecursiveAI.OneHtml.Css.CssTree.ParseComponentValueList(s).Values, out RecursiveAI.OneHtml.Css.CssColor parsed, RecursiveAI.OneHtml.Css.ColorParseOptions.Default)
            && !parsed.IsCurrentColor && parsed.SystemName is null)
        {
            (double pr, double pg, double pb, double pa) = parsed.ToSrgb();
            r = Math.Clamp(pr * 255, 0, 255);
            g = Math.Clamp(pg * 255, 0, 255);
            b = Math.Clamp(pb * 255, 0, 255);
            a = Math.Clamp(pa, 0, 1);
            return true;
        }

        if (s.Length > 0 && s[0] == '#')
        {
            return TryHex(s, out r, out g, out b, out a);
        }

        int open = s.IndexOf('(', StringComparison.Ordinal);
        if (open < 0 || !s.EndsWith(')'))
        {
            return false;
        }

        string name = s.Substring(0, open).Trim().ToLowerInvariant();
        if (name is not ("rgb" or "rgba"))
        {
            return false;
        }

        string inner = s.Substring(open + 1, s.Length - open - 2).Trim();
        string[] parts;
        if (inner.Contains(',', StringComparison.Ordinal))
        {
            parts = inner.Split(',');
        }
        else
        {
            int slash = inner.IndexOf('/', StringComparison.Ordinal);
            string head = slash >= 0 ? inner.Substring(0, slash) : inner;
            List<string> channels = SplitTopLevel(head.Trim(), false);
            if (slash >= 0)
            {
                channels.Add(inner.Substring(slash + 1).Trim());
            }

            parts = [.. channels];
        }

        if (parts.Length is not (3 or 4))
        {
            return false;
        }

        double[] c = new double[3];
        for (int i = 0; i < 3; i++)
        {
            string p = parts[i].Trim();
            if (p.EndsWith('%'))
            {
                if (!TryNumber(p.AsSpan(0, p.Length - 1).ToString(), out double pv))
                {
                    return false;
                }

                c[i] = pv * 2.55;
            }
            else if (!TryNumber(p, out c[i]))
            {
                return false;
            }
        }

        if (parts.Length == 4)
        {
            string p = parts[3].Trim();
            if (p.EndsWith('%'))
            {
                if (!TryNumber(p.AsSpan(0, p.Length - 1).ToString(), out double pv))
                {
                    return false;
                }

                a = pv / 100;
            }
            else if (!TryNumber(p, out a))
            {
                return false;
            }
        }

        r = Math.Clamp(c[0], 0, 255);
        g = Math.Clamp(c[1], 0, 255);
        b = Math.Clamp(c[2], 0, 255);
        a = Math.Clamp(a, 0, 1);
        return true;
    }

    private static bool TryHex(string s, out double r, out double g, out double b, out double a)
    {
        r = g = b = 0;
        a = 1;
        string h = s.Substring(1);
        foreach (char c in h)
        {
            if (!char.IsAsciiHexDigit(c))
            {
                return false;
            }
        }

        if (h.Length is 3 or 4)
        {
            h = string.Create(h.Length * 2, h, static (span, src) => { for (int i = 0; i < src.Length; i++) { span[i * 2] = src[i]; span[(i * 2) + 1] = src[i]; } });
        }

        if (h.Length is not (6 or 8))
        {
            return false;
        }

        r = int.Parse(h.AsSpan(0, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        g = int.Parse(h.AsSpan(2, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        b = int.Parse(h.AsSpan(4, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        if (h.Length == 8)
        {
            a = int.Parse(h.AsSpan(6, 2), NumberStyles.HexNumber, CultureInfo.InvariantCulture) / 255.0;
        }

        return true;
    }

    // ------------------------------------------------------------------------------------------------------------ transforms

    private static CustomTransformFunction[]? ParseTransformList(string s)
    {
        List<string> parts = SplitTopLevel(s, false);
        if (parts.Count == 0 || parts.Count > TransformSpec.MaxFunctions)
        {
            return null;
        }

        var list = new CustomTransformFunction[parts.Count];
        for (int i = 0; i < parts.Count; i++)
        {
            CustomTransformFunction? f = ParseFunction(parts[i]);
            if (f is null)
            {
                return null;
            }

            list[i] = f;
        }

        return list;
    }

    private static CustomTransformFunction? ParseFunction(string s)
    {
        int open = s.IndexOf('(', StringComparison.Ordinal);
        if (open <= 0 || !s.EndsWith(')'))
        {
            return null;
        }

        string written = s.Substring(0, open);
        string name = written.ToLowerInvariant();
        string[] args = s.Substring(open + 1, s.Length - open - 2).Split(',');
        int n = args.Length;
        var f = new CustomTransformFunction { Name = name, Written = written, Px = new double[n], Pct = new double[n] };
        for (int i = 0; i < n; i++)
        {
            args[i] = args[i].Trim();
        }

        bool Lp(int i) => TryLengthPercentage(args[i], out f.Pct[i], out f.Px[i]);
        bool Len(int i) => TryLength(args[i], out f.Px[i]);
        bool Num(int i) => TryNumber(args[i], out f.Px[i]);
        bool Ang(int i) => TryDimension(args[i], out f.Px[i], AngleUnit) || (TryNumber(args[i], out f.Px[i]) && f.Px[i] == 0);
        switch (name)
        {
            case "translate": return n is 1 or 2 && Lp(0) && (n == 1 || Lp(1)) ? f : null;
            case "translatex" or "translatey": return n == 1 && Lp(0) ? f : null;
            case "translatez": return n == 1 && Len(0) ? f : null;
            case "translate3d": return n == 3 && Lp(0) && Lp(1) && Len(2) ? f : null;
            case "scale": return n is 1 or 2 && Num(0) && (n == 1 || Num(1)) ? f : null;
            case "scalex" or "scaley" or "scalez": return n == 1 && Num(0) ? f : null;
            case "scale3d": return n == 3 && Num(0) && Num(1) && Num(2) ? f : null;
            case "rotate" or "rotatex" or "rotatey" or "rotatez": return n == 1 && Ang(0) ? f : null;
            case "rotate3d": return n == 4 && Num(0) && Num(1) && Num(2) && Ang(3) ? f : null;
            case "skew": return n is 1 or 2 && Ang(0) && (n == 1 || Ang(1)) ? f : null;
            case "skewx" or "skewy": return n == 1 && Ang(0) ? f : null;
            case "perspective":
                if (n != 1)
                {
                    return null;
                }

                if (args[0].Equals("none", StringComparison.OrdinalIgnoreCase))
                {
                    f.Px[0] = 0;
                    return f;
                }

                return Len(0) ? f : null;
            case "matrix": return n == 6 && AllNumbers(args, f) ? f : null;
            case "matrix3d": return n == 16 && AllNumbers(args, f) ? f : null;
            default: return null;
        }
    }

    private static bool AllNumbers(string[] args, CustomTransformFunction f)
    {
        for (int i = 0; i < args.Length; i++)
        {
            if (!TryNumber(args[i], out f.Px[i]))
            {
                return false;
            }
        }

        return true;
    }

    // ------------------------------------------------------------------------------------------------------------ interpolation

    /// <summary>
    /// True when the two values interpolate (CSS Properties and Values API 1 §5.2): both match the same component, a repeating component has the
    /// same number of items in both, and the component is a numeric, colour or transform type.
    /// </summary>
    public static bool CanInterpolate(CustomValue? a, CustomValue? b)
    {
        if (a is null || b is null || a.Component != b.Component || a.Count != b.Count)
        {
            return false;
        }

        return a.Kind is CustomKind.Length or CustomKind.Number or CustomKind.Integer or CustomKind.Percentage or CustomKind.LengthPercentage or CustomKind.Color
            or CustomKind.Angle or CustomKind.Time or CustomKind.Resolution or CustomKind.TransformFunction or CustomKind.TransformList;
    }

    /// <summary>
    /// <paramref name="b"/> added to, or accumulated on, <paramref name="a"/> (CSS Values 4 section "Combining values"): numbers and colour
    /// channels sum; transform lists are appended, and accumulate argument by argument when they name the same functions. Null when the
    /// values do not combine, and then <paramref name="b"/> replaces.
    /// </summary>
    public static string? Add(CustomValue? a, CustomValue? b, bool accumulate)
    {
        if (a is null || b is null || !CanInterpolate(a, b))
        {
            return null;
        }

        if (a.Kind is CustomKind.TransformFunction or CustomKind.TransformList)
        {
            var text = new StringBuilder();
            for (int i = 0; i < a.Count; i++)
            {
                if (i > 0)
                {
                    text.Append(a.List == CustomListKind.Comma ? ", " : " ");
                }

                // A <transform-function> holds one function, so adding it cannot append and accumulates instead.
                AddTransforms(text, a.Transforms![i], b.Transforms![i], accumulate || a.Kind == CustomKind.TransformFunction);
            }

            return text.Length > MaxTextLength ? null : text.ToString();
        }

        var sum = new double[a.Numbers.Length];
        for (int o = 0; o < sum.Length; o += 4)
        {
            if (a.Kind == CustomKind.Color)
            {
                double a0 = a.Numbers[o + 3], a1 = b.Numbers[o + 3];
                double alpha = Math.Clamp(a0 + a1, 0, 1);
                for (int k = 0; k < 3; k++)
                {
                    sum[o + k] = alpha > 0 ? Math.Clamp(((a.Numbers[o + k] * a0) + (b.Numbers[o + k] * a1)) / alpha, 0, 255) : 0;
                }

                sum[o + 3] = alpha;
            }
            else
            {
                for (int k = 0; k < 4; k++)
                {
                    sum[o + k] = a.Numbers[o + k] + b.Numbers[o + k];
                }
            }
        }

        var result = new CustomValue { Component = a.Component, Kind = a.Kind, List = a.List, Count = a.Count, Numbers = sum };
        return Interpolate(result, result, 0);
    }

    private static void AddTransforms(StringBuilder sb, CustomTransformFunction[] a, CustomTransformFunction[] b, bool accumulate)
    {
        bool merge = accumulate && a.Length == b.Length;
        for (int i = 0; i < a.Length && merge; i++)
        {
            merge = string.Equals(a[i].Name, b[i].Name, StringComparison.Ordinal) && a[i].Px.Length == b[i].Px.Length
                && a[i].Name is not ("matrix" or "matrix3d" or "perspective" or "rotate3d");
        }

        if (!merge)
        {
            for (int i = 0; i < a.Length + b.Length; i++)
            {
                if (i > 0)
                {
                    sb.Append(' ');
                }

                AppendFunction(sb, i < a.Length ? a[i] : b[i - a.Length]);
            }

            return;
        }

        for (int i = 0; i < a.Length; i++)
        {
            if (i > 0)
            {
                sb.Append(' ');
            }

            // A scale accumulates around its identity, 1; every other argument around 0.
            bool scale = a[i].Name.StartsWith("scale", StringComparison.Ordinal);
            var f = new CustomTransformFunction { Name = a[i].Name, Written = a[i].Written, Px = new double[a[i].Px.Length], Pct = new double[a[i].Pct.Length] };
            for (int k = 0; k < f.Px.Length; k++)
            {
                f.Px[k] = a[i].Px[k] + b[i].Px[k] - (scale ? 1 : 0);
            }

            for (int k = 0; k < f.Pct.Length; k++)
            {
                f.Pct[k] = a[i].Pct[k] + b[i].Pct[k];
            }

            AppendFunction(sb, f);
        }
    }

    /// <summary>The interpolated value as text. Both values must satisfy <see cref="CanInterpolate"/>.</summary>
    public static string Interpolate(CustomValue a, CustomValue b, double t)
    {
        var sb = new StringBuilder();
        for (int i = 0; i < a.Count; i++)
        {
            if (i > 0)
            {
                sb.Append(a.List == CustomListKind.Comma ? ", " : " ");
            }

            int o = i * 4;
            switch (a.Kind)
            {
                case CustomKind.Number:
                    sb.Append(Fmt(Lerp(a.Numbers[o], b.Numbers[o], t)));
                    break;
                case CustomKind.Integer:
                    sb.Append(Fmt(Math.Floor(Lerp(a.Numbers[o], b.Numbers[o], t) + 0.5)));
                    break;
                case CustomKind.Percentage:
                    sb.Append(Fmt(Lerp(a.Numbers[o], b.Numbers[o], t))).Append('%');
                    break;
                case CustomKind.Length:
                    sb.Append(Fmt(Lerp(a.Numbers[o + 1], b.Numbers[o + 1], t))).Append("px");
                    break;
                case CustomKind.LengthPercentage:
                    AppendLengthPercentage(sb, Lerp(a.Numbers[o], b.Numbers[o], t), Lerp(a.Numbers[o + 1], b.Numbers[o + 1], t));
                    break;
                case CustomKind.Angle:
                    sb.Append(Fmt(Lerp(a.Numbers[o], b.Numbers[o], t))).Append("deg");
                    break;
                case CustomKind.Time:
                    sb.Append(Fmt(Lerp(a.Numbers[o], b.Numbers[o], t))).Append('s');
                    break;
                case CustomKind.Resolution:
                    sb.Append(Fmt(Lerp(a.Numbers[o], b.Numbers[o], t))).Append("dppx");
                    break;
                case CustomKind.Color:
                    AppendColor(sb, a, b, o, t);
                    break;
                default:
                    sb.Append(InterpolateTransform(a.Transforms![i], b.Transforms![i], a.Text, b.Text, t, a.Kind == CustomKind.TransformFunction));
                    break;
            }
        }

        return sb.ToString();
    }

    private static double Lerp(double a, double b, double t) => a + ((b - a) * t);

    internal static string Fmt(double v)
    {
        if (!double.IsFinite(v))
        {
            return "0";
        }

        double r = Math.Round(v, 6, MidpointRounding.AwayFromZero);
        if (r == 0)
        {
            return "0";
        }

        return r.ToString("0.######", CultureInfo.InvariantCulture);
    }

    private static void AppendLengthPercentage(StringBuilder sb, double pct, double px)
    {
        double p = Math.Round(pct, 6), x = Math.Round(px, 6);
        if (p == 0)
        {
            sb.Append(Fmt(x)).Append("px");
        }
        else if (x == 0)
        {
            sb.Append(Fmt(p)).Append('%');
        }
        else
        {
            sb.Append("calc(").Append(Fmt(p)).Append("% ").Append(x < 0 ? "- " : "+ ").Append(Fmt(Math.Abs(x))).Append("px)");
        }
    }

    private static void AppendColor(StringBuilder sb, CustomValue a, CustomValue b, int o, double t)
    {
        // Colours interpolate premultiplied (CSS Color 4 §12.3).
        double a0 = a.Numbers[o + 3], a1 = b.Numbers[o + 3];
        double alpha = Math.Clamp(Lerp(a0, a1, t), 0, 1);
        double[] c = new double[3];
        for (int k = 0; k < 3; k++)
        {
            double pre = Lerp(a.Numbers[o + k] * a0, b.Numbers[o + k] * a1, t);
            c[k] = alpha > 0 ? Math.Clamp(pre / alpha, 0, 255) : 0;
        }

        int r = (int)Math.Round(c[0], MidpointRounding.AwayFromZero), g = (int)Math.Round(c[1], MidpointRounding.AwayFromZero), bl = (int)Math.Round(c[2], MidpointRounding.AwayFromZero);
        if (alpha >= 0.9995)
        {
            sb.Append("rgb(").Append(r).Append(", ").Append(g).Append(", ").Append(bl).Append(')');
        }
        else
        {
            sb.Append("rgba(").Append(r).Append(", ").Append(g).Append(", ").Append(bl).Append(", ").Append(Fmt(Math.Round(alpha, 3))).Append(')');
        }
    }

    // CSS Transforms 1 §9 and Transforms 2 §"Interpolation of transform functions": functions of the same kind interpolate by argument, a
    // shorter list is padded with identity functions, anything else goes through matrices. A matrix that would depend on the box size
    // (a percentage translation) is kept as mix() (the tentative serialization of an interpolation that needs layout).
    private static string InterpolateTransform(CustomTransformFunction[] a, CustomTransformFunction[] b, string aText, string bText, double t, bool single)
    {
        int n = Math.Max(a.Length, b.Length);
        var result = new CustomTransformFunction[n];
        bool ok = true;
        for (int i = 0; i < n && ok; i++)
        {
            CustomTransformFunction? x = i < a.Length ? a[i] : null;
            CustomTransformFunction? y = i < b.Length ? b[i] : null;
            ok = TryPair(x, y, t, out result[i]!);
        }

        if (ok)
        {
            var sb = new StringBuilder();
            for (int i = 0; i < n; i++)
            {
                if (i > 0)
                {
                    sb.Append(' ');
                }

                AppendFunction(sb, result[i]);
            }

            return sb.ToString();
        }

        if (HasPercent(a) || HasPercent(b))
        {
            return "mix(" + Fmt(t * 100) + "%; " + aText + "; " + bText + ")";
        }

        Span<double> ma = stackalloc double[16];
        Span<double> mb = stackalloc double[16];
        Span<double> mr = stackalloc double[16];
        TransformMath.Load(MatrixOf(a), ma);
        TransformMath.Load(MatrixOf(b), mb);
        if (!TransformMath.InterpolateMatrices(ma, mb, t, mr))
        {
            return t < 0.5 ? aText : bText;
        }

        return MatrixText(TransformMath.Store(mr));
    }

    private static bool HasPercent(CustomTransformFunction[] list)
    {
        foreach (CustomTransformFunction f in list)
        {
            if (f.HasPercent)
            {
                return true;
            }
        }

        return false;
    }

    private enum Family
    {
        None,
        Translate,
        Scale,
        Rotate,
        Skew,
        Perspective,
        Matrix,
    }

    private static Family FamilyOf(string name) => name switch
    {
        "translate" or "translatex" or "translatey" or "translatez" or "translate3d" => Family.Translate,
        "scale" or "scalex" or "scaley" or "scalez" or "scale3d" => Family.Scale,
        "rotate" or "rotatex" or "rotatey" or "rotatez" or "rotate3d" => Family.Rotate,
        "skew" or "skewx" or "skewy" => Family.Skew,
        "perspective" => Family.Perspective,
        _ => Family.Matrix,
    };

    private static CustomTransformFunction Make(string name, double[] px, double[] pct) => new() { Name = name, Written = name, Px = px, Pct = pct };

    // The function with its arguments spelled out, so two functions of one family can be compared argument by argument.
    private static CustomTransformFunction General(CustomTransformFunction f)
    {
        switch (f.Name)
        {
            case "translate": return Make("translate3d", [f.Px[0], f.Px.Length > 1 ? f.Px[1] : 0, 0], [f.Pct[0], f.Pct.Length > 1 ? f.Pct[1] : 0, 0]);
            case "translatex": return Make("translate3d", [f.Px[0], 0, 0], [f.Pct[0], 0, 0]);
            case "translatey": return Make("translate3d", [0, f.Px[0], 0], [0, f.Pct[0], 0]);
            case "translatez": return Make("translate3d", [0, 0, f.Px[0]], [0, 0, 0]);
            case "scale": return Make("scale3d", [f.Px[0], f.Px.Length > 1 ? f.Px[1] : f.Px[0], 1], [0, 0, 0]);
            case "scalex": return Make("scale3d", [f.Px[0], 1, 1], [0, 0, 0]);
            case "scaley": return Make("scale3d", [1, f.Px[0], 1], [0, 0, 0]);
            case "scalez": return Make("scale3d", [1, 1, f.Px[0]], [0, 0, 0]);
            case "rotate" or "rotatez": return Make("rotate3d", [0, 0, 1, f.Px[0]], [0, 0, 0, 0]);
            case "rotatex": return Make("rotate3d", [1, 0, 0, f.Px[0]], [0, 0, 0, 0]);
            case "rotatey": return Make("rotate3d", [0, 1, 0, f.Px[0]], [0, 0, 0, 0]);
            case "skew": return Make("skew", [f.Px[0], f.Px.Length > 1 ? f.Px[1] : 0], [0, 0]);
            case "skewx": return Make("skew", [f.Px[0], 0], [0, 0]);
            case "skewy": return Make("skew", [0, f.Px[0]], [0, 0]);
            default: return f;
        }
    }

    // The neutral function of the same kind (CSS Transforms 1 §9: a missing function interpolates against the identity).
    private static CustomTransformFunction? Identity(CustomTransformFunction f) => FamilyOf(f.Name) switch
    {
        Family.Translate => Make(f.Name, new double[f.Px.Length], new double[f.Px.Length]),
        Family.Scale => Make(f.Name, Ones(f.Px.Length), new double[f.Px.Length]),
        Family.Rotate => f.Name == "rotate3d" ? Make(f.Name, [f.Px[0], f.Px[1], f.Px[2], 0], new double[4]) : Make(f.Name, [0], [0]),
        Family.Skew => Make(f.Name, new double[f.Px.Length], new double[f.Px.Length]),
        _ => null,
    };

    private static double[] Ones(int n)
    {
        var r = new double[n];
        Array.Fill(r, 1.0);
        return r;
    }

    private static bool TryPair(CustomTransformFunction? x, CustomTransformFunction? y, double t, out CustomTransformFunction? result)
    {
        result = null;
        if (x is null && y is null)
        {
            return false;
        }

        if (x is null)
        {
            x = Identity(y!);
        }
        else if (y is null)
        {
            y = Identity(x);
        }

        if (x is null || y is null)
        {
            return false;
        }

        Family fx = FamilyOf(x.Name);
        if (fx != FamilyOf(y.Name) || fx == Family.Matrix)
        {
            return fx == Family.Matrix && FamilyOf(y.Name) == Family.Matrix && x.Name == y.Name && x.Px.Length == y.Px.Length ? Lerped(x, y, t, out result) : false;
        }

        if (fx == Family.Perspective)
        {
            double d0 = x.Px[0], d1 = y.Px[0];
            if (d0 <= 0 || d1 <= 0)
            {
                return false;
            }

            double inverse = Lerp(1 / d0, 1 / d1, t);
            result = Make("perspective", [inverse > 0 ? 1 / inverse : 0], [0]);
            return true;
        }

        if (x.Name == y.Name && x.Px.Length == y.Px.Length)
        {
            return Lerped(x, y, t, out result);
        }

        CustomTransformFunction gx = General(x), gy = General(y);
        if (fx == Family.Rotate && (gx.Px[0] != gy.Px[0] || gx.Px[1] != gy.Px[1] || gx.Px[2] != gy.Px[2]) && gx.Px[3] != 0 && gy.Px[3] != 0)
        {
            return false;
        }

        if (fx == Family.Rotate && gx.Px[3] == 0 && gy.Px[3] != 0)
        {
            gx.Px[0] = gy.Px[0];
            gx.Px[1] = gy.Px[1];
            gx.Px[2] = gy.Px[2];
        }
        else if (fx == Family.Rotate && gy.Px[3] == 0 && gx.Px[3] != 0)
        {
            gy.Px[0] = gx.Px[0];
            gy.Px[1] = gx.Px[1];
            gy.Px[2] = gx.Px[2];
        }

        return Lerped(gx, gy, t, out result);
    }

    private static bool Lerped(CustomTransformFunction x, CustomTransformFunction y, double t, out CustomTransformFunction? result)
    {
        result = null;
        if (x.Px.Length != y.Px.Length)
        {
            return false;
        }

        int n = x.Px.Length;
        var px = new double[n];
        var pct = new double[n];
        for (int i = 0; i < n; i++)
        {
            px[i] = Lerp(x.Px[i], y.Px[i], t);
            pct[i] = Lerp(x.Pct[i], y.Pct[i], t);
        }

        result = new CustomTransformFunction { Name = x.Name, Written = x.Written, Px = px, Pct = pct };
        return true;
    }

    private static void AppendFunction(StringBuilder sb, CustomTransformFunction f)
    {
        // Function names as CSSOM spells them; a computed value may hand them over in lower case.
        sb.Append(f.Written switch
        {
            "translatex" => "translateX",
            "translatey" => "translateY",
            "translatez" => "translateZ",
            "scalex" => "scaleX",
            "scaley" => "scaleY",
            "scalez" => "scaleZ",
            "rotatex" => "rotateX",
            "rotatey" => "rotateY",
            "rotatez" => "rotateZ",
            "skewx" => "skewX",
            "skewy" => "skewY",
            var written => written,
        }).Append('(');
        for (int i = 0; i < f.Px.Length; i++)
        {
            if (i > 0)
            {
                sb.Append(", ");
            }

            bool length = f.Name is "translate" or "translatex" or "translatey" or "translate3d" && i < (f.Name == "translate3d" ? 2 : 2) && f.Name != "translatez" || f.Name == "translate3d" && i == 2 || f.Name == "translatez";
            bool angle = f.Name is "rotate" or "rotatex" or "rotatey" or "rotatez" or "skew" or "skewx" or "skewy" || f.Name == "rotate3d" && i == 3;
            if (f.Name == "perspective")
            {
                sb.Append(f.Px[0] > 0 ? Fmt(f.Px[0]) + "px" : "none");
            }
            else if (length)
            {
                AppendLengthPercentage(sb, f.Pct[i], f.Px[i]);
            }
            else if (angle)
            {
                sb.Append(Fmt(f.Px[i])).Append("deg");
            }
            else
            {
                sb.Append(Fmt(f.Px[i]));
            }
        }

        sb.Append(')');
    }

    private static Matrix4x4 MatrixOf(CustomTransformFunction[] list)
    {
        var fns = new TransformFunction[list.Length];
        for (int i = 0; i < list.Length; i++)
        {
            fns[i] = ToEngineFunction(list[i]);
        }

        return new TransformSpec(fns, string.Empty).ToMatrix(0, 0);
    }

    private static TransformFunction ToEngineFunction(CustomTransformFunction f)
    {
        const double ToRad = Math.PI / 180;
        CustomTransformFunction g = General(f);
        switch (FamilyOf(f.Name))
        {
            case Family.Translate:
                return new TransformFunction { Kind = TransformKind.Translate, X = Length.FromPx(g.Px[0]), Y = Length.FromPx(g.Px[1]), Z = g.Px[2] };
            case Family.Scale:
                return new TransformFunction { Kind = TransformKind.Scale, A = g.Px[0], B = g.Px[1], C = g.Px[2] };
            case Family.Rotate:
                return new TransformFunction { Kind = TransformKind.Rotate, A = g.Px[0], B = g.Px[1], C = g.Px[2], Angle = g.Px[3] * ToRad };
            case Family.Skew:
                return new TransformFunction { Kind = TransformKind.Skew, C = 0, A = g.Px[0] * ToRad, B = g.Px[1] * ToRad };
            case Family.Perspective:
                return new TransformFunction { Kind = TransformKind.Perspective, Z = g.Px[0] };
            default:
            {
                double[] p = f.Px;
                Matrix4x4 m = p.Length == 6
                    ? new Matrix4x4((float)p[0], (float)p[1], 0, 0, (float)p[2], (float)p[3], 0, 0, 0, 0, 1, 0, (float)p[4], (float)p[5], 0, 1)
                    : new Matrix4x4((float)p[0], (float)p[1], (float)p[2], (float)p[3], (float)p[4], (float)p[5], (float)p[6], (float)p[7], (float)p[8], (float)p[9], (float)p[10], (float)p[11], (float)p[12], (float)p[13], (float)p[14], (float)p[15]);
                return new TransformFunction { Kind = TransformKind.Matrix, M = m };
            }
        }
    }

    private static string MatrixText(Matrix4x4 m)
    {
        bool flat = m.M13 == 0 && m.M14 == 0 && m.M23 == 0 && m.M24 == 0 && m.M31 == 0 && m.M32 == 0 && m.M33 == 1 && m.M34 == 0 && m.M43 == 0 && m.M44 == 1;
        if (flat)
        {
            return "matrix(" + Fmt(m.M11) + ", " + Fmt(m.M12) + ", " + Fmt(m.M21) + ", " + Fmt(m.M22) + ", " + Fmt(m.M41) + ", " + Fmt(m.M42) + ")";
        }

        Span<float> x = [m.M11, m.M12, m.M13, m.M14, m.M21, m.M22, m.M23, m.M24, m.M31, m.M32, m.M33, m.M34, m.M41, m.M42, m.M43, m.M44];
        var sb = new StringBuilder("matrix3d(");
        for (int i = 0; i < 16; i++)
        {
            if (i > 0)
            {
                sb.Append(", ");
            }

            sb.Append(Fmt(x[i]));
        }

        return sb.Append(')').ToString();
    }
}
