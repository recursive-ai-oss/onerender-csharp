using System.Globalization;
using OneRender.Painting;

namespace OneRender.Image;

/// <summary>
/// An estimate of what drawing an SVG document's paths costs, made from the markup before the SVG engine sees it: filling and stroking a
/// path take time with every pixel row each segment crosses, and a dash pattern takes time and memory with every dash. A few kilobytes of
/// segments that each cross the whole drawing would otherwise take minutes. It is an estimate (nested transforms and <c>use</c> are not
/// followed), counted from the document alone, so the same page is treated the same on every run.
/// </summary>
internal sealed class SvgWork(long max)
{
    /// <summary>The default for the public <c>MaxSvgPathWork</c> options.</summary>
    public const long Default = 16_000_000;

    private const int StrokedRow = 8;
    private const int Dash = 16;

    // A document this cheap (a logo, an icon) is not counted, so one that repeats many times is never refused.
    private const long Small = 20_000;

    private long _used;

    /// <summary>A new page of a paged document has its own allowance.</summary>
    public void NextPage() => _used = 0;

    /// <summary>
    /// The markup to draw in what is left of the allowance: the document itself, else the document with its dash patterns off, else with
    /// its strokes off, else null. The width and height are the drawn size in CSS px, so every resolution treats a page alike.
    /// </summary>
    public string? Fit(string markup, double width, double height, DiagnosticBag? diagnostics)
    {
        (double rows, double dashes, bool stroked) = Estimate(markup, width, height);
        double plain = rows * (stroked ? StrokedRow : 1);
        if (TryTake(plain + (dashes * Dash)))
        {
            return markup;
        }

        // Renaming a property turns it off wherever it is set, as an attribute or in a style rule.
        if (dashes > 0 && TryTake(plain))
        {
            diagnostics?.Add(DiagnosticKind.LimitExceeded, "svg: drawing its dashes takes more work than the limit (MaxSvgPathWork), so its lines are drawn solid");
            return markup.Replace("stroke-dasharray", "x-dasharray", StringComparison.Ordinal);
        }

        if (stroked && TryTake(rows))
        {
            diagnostics?.Add(DiagnosticKind.LimitExceeded, "svg: drawing its strokes takes more work than the limit (MaxSvgPathWork), so only its fills are drawn");
            return markup.Replace("stroke", "x-stroke", StringComparison.Ordinal);
        }

        diagnostics?.Add(DiagnosticKind.LimitExceeded, "svg: drawing its paths takes more work than the limit (MaxSvgPathWork), so it is not drawn");
        return null;
    }

    private bool TryTake(double cost)
    {
        if (cost <= Small)
        {
            return true;
        }

        if (cost > max - _used)
        {
            return false;
        }

        _used += (long)cost;
        return true;
    }

    // The pixel rows the path segments cross, the number of dashes, and whether anything may be stroked.
    private static (double Rows, double Dashes, bool Stroked) Estimate(string markup, double width, double height)
    {
        double scale = UserScale(markup, width, height) * LargestTransformScale(markup);
        double rows = 0, length = 0;
        PathBuffer? path = null;
        for (int at = 0; (at = markup.IndexOf("d=", at, StringComparison.Ordinal)) >= 0; at += 2)
        {
            if (at > 0 && char.IsWhiteSpace(markup[at - 1]) && Quoted(markup, at + 2, out string data))
            {
                path ??= new PathBuffer();
                path.Clear();
                PathDataParser.Parse(data, path, 0, 0, 1 << 18, out _); // what was read before an error is drawn too
                Measure(path, scale, height, ref rows, ref length);
            }
        }

        for (int at = 0; (at = markup.IndexOf("points=", at, StringComparison.Ordinal)) >= 0; at += 7)
        {
            if (Quoted(markup, at + 7, out string points))
            {
                path ??= new PathBuffer();
                path.Clear();
                PathDataParser.Parse("M" + points, path, 0, 0, 1 << 18, out _);
                Measure(path, scale, height, ref rows, ref length);
            }
        }

        bool stroked = markup.Contains("stroke", StringComparison.Ordinal);
        double period = stroked ? DashPeriod(markup) : 0;
        return (rows, period > 0 ? length / period : 0, stroked);
    }

    // Rows each segment crosses (its control polygon's, for a curve), no more than the drawing has, and the path's length in user units.
    private static void Measure(PathBuffer path, double scale, double height, ref double rows, ref double length)
    {
        ReadOnlySpan<byte> verbs = path.Verbs;
        ReadOnlySpan<float> c = path.Coords;
        double x = 0, y = 0, startX = 0, startY = 0;
        int k = 0;
        foreach (byte b in verbs)
        {
            var verb = (PathVerb)b;
            int points = verb switch { PathVerb.Move or PathVerb.Line => 1, PathVerb.Quad => 2, PathVerb.Cubic => 3, _ => 0 };
            if (verb == PathVerb.Move)
            {
                x = startX = c[k];
                y = startY = c[k + 1];
                k += 2;
                continue;
            }

            for (int p = 0; p < Math.Max(points, 1); p++)
            {
                double nx = startX, ny = startY;
                if (points > 0)
                {
                    nx = c[k];
                    ny = c[k + 1];
                    k += 2;
                }

                double dx = nx - x, dy = ny - y;
                rows += Math.Min(Math.Abs(dy) * scale, height);
                length += Math.Sqrt((dx * dx) + (dy * dy));
                x = nx;
                y = ny;
            }
        }
    }

    private static bool Quoted(string markup, int at, out string value)
    {
        value = string.Empty;
        if (at >= markup.Length || markup[at] is not ('"' or '\''))
        {
            return false;
        }

        int end = markup.IndexOf(markup[at], at + 1);
        if (end < 0)
        {
            return false;
        }

        value = markup[(at + 1)..end];
        return true;
    }

    // Device-independent pixels per user unit of the root viewBox (SVG 2 section 8.6, "meet"); 1 without one.
    private static double UserScale(string markup, double width, double height)
    {
        int open = markup.IndexOf("<svg", StringComparison.Ordinal);
        int close = open < 0 ? -1 : markup.IndexOf('>', open);
        int at = close < 0 ? -1 : markup.IndexOf("viewBox=", open, close - open, StringComparison.Ordinal);
        if (at < 0 || !Quoted(markup, at + 8, out string box))
        {
            return 1;
        }

        Span<double> v = stackalloc double[4];
        return Numbers(box, v) == 4 && v[2] > 0 && v[3] > 0 ? Math.Min(width / v[2], height / v[3]) : 1;
    }

    // The largest factor any one scale() or matrix() in the document enlarges by.
    private static double LargestTransformScale(string markup)
    {
        double largest = 1;
        Span<double> v = stackalloc double[6];
        foreach (string function in (ReadOnlySpan<string>)["scale(", "matrix("])
        {
            for (int at = 0; (at = markup.IndexOf(function, at, StringComparison.Ordinal)) >= 0; at += function.Length)
            {
                int start = at + function.Length, end = markup.IndexOf(')', start);
                if (end < 0 || end - start > 256)
                {
                    continue;
                }

                int n = Numbers(markup.AsSpan(start, end - start), v);
                double s = function[0] == 's'
                    ? (n > 0 ? Math.Max(Math.Abs(v[0]), n > 1 ? Math.Abs(v[1]) : 0) : 1)
                    : (n == 6 ? Math.Max(Math.Abs(v[0]) + Math.Abs(v[2]), Math.Abs(v[1]) + Math.Abs(v[3])) : 1);
                largest = Math.Max(largest, s);
            }
        }

        return Math.Min(largest, 1e6);
    }

    // The shortest dash period any stroke-dasharray attribute or declaration gives, in user units; 0 when none dashes.
    private static double DashPeriod(string markup)
    {
        double shortest = 0;
        Span<double> v = stackalloc double[16];
        const string Name = "stroke-dasharray";
        for (int at = 0; (at = markup.IndexOf(Name, at, StringComparison.Ordinal)) >= 0; at += Name.Length)
        {
            int start = at + Name.Length;
            while (start < markup.Length && markup[start] is ' ' or '=' or ':' or '"' or '\'')
            {
                start++;
            }

            int end = start;
            while (end < markup.Length && end - start < 256 && markup[end] is not ('"' or '\'' or ';' or '}' or '<'))
            {
                end++;
            }

            int n = Numbers(markup.AsSpan(start, end - start), v);
            double sum = 0;
            for (int i = 0; i < n; i++)
            {
                sum += Math.Abs(v[i]);
            }

            // An odd number of values is repeated once (SVG 2 section 13.5.6).
            sum *= (n & 1) == 1 ? 2 : 1;
            if (sum > 0 && (shortest == 0 || sum < shortest))
            {
                shortest = sum;
            }
        }

        return shortest;
    }

    private static int Numbers(ReadOnlySpan<char> text, Span<double> into)
    {
        int n = 0, i = 0;
        while (i < text.Length && n < into.Length)
        {
            int start = i;
            while (i < text.Length && text[i] is not (' ' or ',' or '\t' or '\r' or '\n'))
            {
                i++;
            }

            if (i == start)
            {
                i++;
                continue;
            }

            if (!double.TryParse(text[start..i].TrimEnd("px"), NumberStyles.Float, CultureInfo.InvariantCulture, out double value) || !double.IsFinite(value))
            {
                break;
            }

            into[n++] = value;
        }

        return n;
    }
}
