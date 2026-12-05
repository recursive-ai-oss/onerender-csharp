using System.Globalization;
using System.Text;
using RecursiveAI.OneHtml;

namespace OneRender.Tree;

/// <summary>
/// The basic shapes and paths of an inline svg that <c>offset-path: url(#id)</c> may name, each written as SVG path data in the
/// element's user units (CSS Motion Path 1 §2.1: the referenced SVG shape element supplies the path). The walk is iterative and
/// bounded. A <c>transform</c> attribute on the shape is not applied.
/// </summary>
internal static class SvgOffsetShapes
{
    /// <summary>The most shapes kept per document.</summary>
    public const int MaxDefs = 1024;

    private const int MaxNodes = SvgSerializer.MaxNodes;
    private const int MaxPathChars = 1 << 16;

    /// <summary>Adds every shape with an <c>id</c> under <paramref name="root"/> to <paramref name="defs"/>; the first definition of an id wins.</summary>
    public static void Collect(Node root, Dictionary<string, string> defs, StringBuilder sb)
    {
        int nodes = 0;
        Node n = root;
        while (!n.IsNull)
        {
            if (++nodes > MaxNodes)
            {
                return;
            }

            if (n.Kind == NodeKind.Element && defs.Count < MaxDefs)
            {
                string? id = Attribute(n, "id");
                if (id is { Length: > 0 } && !defs.ContainsKey(id))
                {
                    sb.Clear();
                    if (Shape(n, sb))
                    {
                        defs[id] = sb.ToString();
                    }
                }
            }

            Node first = n.FirstChild;
            if (!first.IsNull)
            {
                n = first;
                continue;
            }

            while (true)
            {
                if (n.Index == root.Index)
                {
                    return;
                }

                Node next = n.NextSibling;
                if (!next.IsNull)
                {
                    n = next;
                    break;
                }

                n = n.Parent;
                if (n.IsNull || n.Index == root.Index)
                {
                    return;
                }
            }
        }
    }

    /// <summary>
    /// The fill box of an element (CSS Transforms 1 §6 <c>transform-box: fill-box</c>): the bounds of its own shape, or of the shapes
    /// below it for a container, in user units. Curves are bounded by their control points. A <c>transform</c> inside is not applied.
    /// </summary>
    public static bool TryFillBox(Node root, StringBuilder sb, OneRender.Painting.PathBuffer scratch, out double x, out double y, out double w, out double h)
    {
        double x0 = double.MaxValue, y0 = double.MaxValue, x1 = double.MinValue, y1 = double.MinValue;
        int nodes = 0;
        Node n = root;
        while (!n.IsNull && ++nodes <= MaxNodes)
        {
            if (n.Kind == NodeKind.Element)
            {
                sb.Clear();
                scratch.Clear();
                if (Shape(n, sb) && OneRender.Painting.PathDataParser.Parse(sb.ToString(), scratch, 0, 0, out _))
                {
                    ReadOnlySpan<float> c = scratch.Coords;
                    for (int i = 0; i + 1 < c.Length; i += 2)
                    {
                        x0 = Math.Min(x0, c[i]);
                        x1 = Math.Max(x1, c[i]);
                        y0 = Math.Min(y0, c[i + 1]);
                        y1 = Math.Max(y1, c[i + 1]);
                    }
                }
            }

            Node first = n.FirstChild;
            if (!first.IsNull)
            {
                n = first;
                continue;
            }

            while (true)
            {
                if (n.Index == root.Index)
                {
                    n = default;
                    break;
                }

                Node next = n.NextSibling;
                if (!next.IsNull)
                {
                    n = next;
                    break;
                }

                n = n.Parent;
                if (n.IsNull || n.Index == root.Index)
                {
                    n = default;
                    break;
                }
            }
        }

        x = x0;
        y = y0;
        w = x1 - x0;
        h = y1 - y0;
        return x1 >= x0 && y1 >= y0;
    }

    // SVG 2 §10: each basic shape is equivalent to a path. The circle and ellipse start at the right-most point and run clockwise
    // (the shape's path starts at (cx + rx, cy)); a rect starts at its top-left corner and runs clockwise.
    private static bool Shape(Node e, StringBuilder sb)
    {
        switch (e.LocalName)
        {
            case "rect":
                {
                    double x = Num(e, "x"), y = Num(e, "y"), w = Num(e, "width"), h = Num(e, "height");
                    if (!(w > 0) || !(h > 0))
                    {
                        return false;
                    }

                    // §10.2: an auto rx takes ry and vice versa; both clamp to half the side.
                    string? rxa = Attribute(e, "rx"), rya = Attribute(e, "ry");
                    double rx = rxa is null ? -1 : Num(e, "rx"), ry = rya is null ? -1 : Num(e, "ry");
                    if (rx < 0 && ry >= 0)
                    {
                        rx = ry;
                    }
                    else if (ry < 0 && rx >= 0)
                    {
                        ry = rx;
                    }

                    rx = Math.Min(Math.Max(rx, 0), w / 2);
                    ry = Math.Min(Math.Max(ry, 0), h / 2);
                    if (rx <= 0 || ry <= 0)
                    {
                        sb.Append('M').Append(F(x)).Append(' ').Append(F(y)).Append('H').Append(F(x + w)).Append('V').Append(F(y + h)).Append('H').Append(F(x)).Append('Z');
                        return true;
                    }

                    sb.Append('M').Append(F(x + rx)).Append(' ').Append(F(y)).Append('H').Append(F(x + w - rx))
                        .Append('A').Append(F(rx)).Append(' ').Append(F(ry)).Append(" 0 0 1 ").Append(F(x + w)).Append(' ').Append(F(y + ry))
                        .Append('V').Append(F(y + h - ry))
                        .Append('A').Append(F(rx)).Append(' ').Append(F(ry)).Append(" 0 0 1 ").Append(F(x + w - rx)).Append(' ').Append(F(y + h))
                        .Append('H').Append(F(x + rx))
                        .Append('A').Append(F(rx)).Append(' ').Append(F(ry)).Append(" 0 0 1 ").Append(F(x)).Append(' ').Append(F(y + h - ry))
                        .Append('V').Append(F(y + ry))
                        .Append('A').Append(F(rx)).Append(' ').Append(F(ry)).Append(" 0 0 1 ").Append(F(x + rx)).Append(' ').Append(F(y)).Append('Z');
                    return true;
                }

            case "circle":
                {
                    double r = Num(e, "r");
                    return r > 0 && Ellipse(sb, Num(e, "cx"), Num(e, "cy"), r, r);
                }

            case "ellipse":
                {
                    double rx = Num(e, "rx"), ry = Num(e, "ry");
                    return rx > 0 && ry > 0 && Ellipse(sb, Num(e, "cx"), Num(e, "cy"), rx, ry);
                }

            case "line":
                sb.Append('M').Append(F(Num(e, "x1"))).Append(' ').Append(F(Num(e, "y1"))).Append('L').Append(F(Num(e, "x2"))).Append(' ').Append(F(Num(e, "y2")));
                return true;

            case "polygon":
            case "polyline":
                {
                    string? pts = Attribute(e, "points");
                    if (string.IsNullOrWhiteSpace(pts) || pts.Length > MaxPathChars)
                    {
                        return false;
                    }

                    sb.Append('M').Append(pts.Replace(',', ' '));
                    if (e.LocalName == "polygon")
                    {
                        sb.Append('Z');
                    }

                    return true;
                }

            case "path":
                {
                    string? d = Attribute(e, "d");
                    if (string.IsNullOrWhiteSpace(d) || d.Length > MaxPathChars)
                    {
                        return false;
                    }

                    sb.Append(d);
                    return true;
                }

            default:
                return false;
        }
    }

    private static bool Ellipse(StringBuilder sb, double cx, double cy, double rx, double ry)
    {
        sb.Append('M').Append(F(cx + rx)).Append(' ').Append(F(cy))
            .Append('A').Append(F(rx)).Append(' ').Append(F(ry)).Append(" 0 1 1 ").Append(F(cx - rx)).Append(' ').Append(F(cy))
            .Append('A').Append(F(rx)).Append(' ').Append(F(ry)).Append(" 0 1 1 ").Append(F(cx + rx)).Append(' ').Append(F(cy)).Append('Z');
        return true;
    }

    private static string F(double d) => d.ToString("R", CultureInfo.InvariantCulture);

    private static string? Attribute(Node e, string name)
    {
        foreach (Attr a in e.Attributes)
        {
            if (string.Equals(a.LocalName, name, StringComparison.Ordinal))
            {
                return a.Value.ToString();
            }
        }

        return null;
    }

    private static double Num(Node e, string name)
    {
        string? v = Attribute(e, name);
        if (v is null)
        {
            return 0;
        }

        ReadOnlySpan<char> s = v.AsSpan().Trim();
        while (s.Length > 0 && !(char.IsAsciiDigit(s[^1]) || s[^1] == '.'))
        {
            s = s[..^1];
        }

        return double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out double d) && double.IsFinite(d) ? d : 0;
    }
}
