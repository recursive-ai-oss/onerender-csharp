using System.Globalization;
using System.Text;
using OneRender.Painting;
using OneRender.Style;
using RecursiveAI.OneHtml;

namespace OneRender.Tree;

// Masking 1 §5.1: clip-path accepts CSS basic shapes on SVG elements as well. The SVG renderer reads only url() references, so a shape on
// a basic shape element is resolved against the element's reference box (here, in the element's own user space) and written out as a
// <clipPath> placed just before the element.
internal static class SvgShapeClips
{
    /// <summary>The value of the clip-path of <paramref name="clip"/> when it is a shape this can lower, with the markup of its clip path.</summary>
    public static bool TryLower(Node element, string clip, int serial, StringBuilder defs, out string id)
    {
        id = string.Empty;
        ReadOnlySpan<char> t = clip.AsSpan().Trim();
        if (t.IsEmpty || t.StartsWith("url(", StringComparison.OrdinalIgnoreCase) || t.StartsWith("none", StringComparison.OrdinalIgnoreCase) || t.IndexOf('(') < 0)
        {
            return false;
        }

        if (!BoundingBox(element, out double x, out double y, out double w, out double h))
        {
            return false;
        }

        if (!new StyleComputer().TryParseClipPath(clip, out ClipPathSpec spec) || spec.Kind != ClipPathKind.Shape)
        {
            return false;
        }

        // Masking 1 §5.1: without a CSS layout box, content-box and padding-box mean fill-box; border-box and margin-box mean stroke-box.
        RectF r;
        switch (spec.Box)
        {
            case GeometryBox.FillBox:
            case GeometryBox.ContentBox:
            case GeometryBox.PaddingBox:
                r = new RectF((float)x, (float)y, (float)w, (float)h);
                break;
            case GeometryBox.ViewBox:
                if (!ViewBox(element, out _, out _, out double vw, out double vh))
                {
                    return false;
                }

                // With a viewBox the box starts at the origin of the coordinates it establishes, not at its min-x and min-y.
                r = new RectF(0, 0, (float)vw, (float)vh);
                break;
            default:
                double sw = StrokeWidth(element);
                r = new RectF((float)(x - (sw / 2)), (float)(y - (sw / 2)), (float)(w + sw), (float)(h + sw));
                break;
        }

        var d = new StringBuilder();
        if (!Painter.TryShapePathData(spec, r, d))
        {
            return false;
        }

        id = "or-shape-clip-" + serial.ToString(CultureInfo.InvariantCulture);
        defs.Append("<clipPath id=\"").Append(id).Append("\" clipPathUnits=\"userSpaceOnUse\"><path");
        if (spec.EvenOdd)
        {
            defs.Append(" clip-rule=\"evenodd\"");
        }

        defs.Append(" d=\"").Append(d).Append("\"/></clipPath>");
        return true;
    }

    internal static double StrokeWidth(Node e)
    {
        string? stroke = e.GetAttribute("stroke");
        if (stroke is null || stroke.Trim().Equals("none", StringComparison.Ordinal))
        {
            return 0;
        }

        return Number(e.GetAttribute("stroke-width"), 1);
    }

    internal static double Number(string? s, double fallback)
    {
        if (s is null)
        {
            return fallback;
        }

        ReadOnlySpan<char> v = s.AsSpan().Trim();
        if (v.EndsWith("px", StringComparison.Ordinal))
        {
            v = v[..^2];
        }

        return double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out double d) && double.IsFinite(d) ? d : fallback;
    }

    // SVG 2 §8.2: the viewBox of the nearest svg, else its width and height.
    internal static bool ViewBox(Node e, out double x, out double y, out double w, out double h)
    {
        x = y = w = h = 0;
        for (Node a = e.Parent; !a.IsNull; a = a.Parent)
        {
            if (a.Kind != NodeKind.Element || a.LocalName != "svg")
            {
                continue;
            }

            if (a.GetAttribute("viewBox") is { } vb)
            {
                string[] parts = vb.Split([' ', ',', '\t', '\n', '\r'], 5, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length == 4 && double.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out x)
                    && double.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out y)
                    && double.TryParse(parts[2], NumberStyles.Float, CultureInfo.InvariantCulture, out w)
                    && double.TryParse(parts[3], NumberStyles.Float, CultureInfo.InvariantCulture, out h))
                {
                    return w > 0 && h > 0;
                }
            }

            w = Number(a.GetAttribute("width"), 300);
            h = Number(a.GetAttribute("height"), 150);
            x = y = 0;
            return true;
        }

        return false;
    }

    // SVG 2 §8.11: the fill box of the basic shapes; other elements have no box this computes, so their shapes stay unlowered.
    internal static bool BoundingBox(Node e, out double x, out double y, out double w, out double h)
    {
        x = y = w = h = 0;
        switch (e.LocalName)
        {
            case "rect":
            case "image":
            case "foreignObject":
                x = Number(e.GetAttribute("x"), 0);
                y = Number(e.GetAttribute("y"), 0);
                w = Number(e.GetAttribute("width"), 0);
                h = Number(e.GetAttribute("height"), 0);
                return true;
            case "circle":
            {
                double r = Number(e.GetAttribute("r"), 0);
                x = Number(e.GetAttribute("cx"), 0) - r;
                y = Number(e.GetAttribute("cy"), 0) - r;
                w = h = 2 * r;
                return true;
            }

            case "ellipse":
            {
                double rx = Number(e.GetAttribute("rx"), 0), ry = Number(e.GetAttribute("ry"), 0);
                x = Number(e.GetAttribute("cx"), 0) - rx;
                y = Number(e.GetAttribute("cy"), 0) - ry;
                w = 2 * rx;
                h = 2 * ry;
                return true;
            }

            case "line":
            {
                double x1 = Number(e.GetAttribute("x1"), 0), y1 = Number(e.GetAttribute("y1"), 0), x2 = Number(e.GetAttribute("x2"), 0), y2 = Number(e.GetAttribute("y2"), 0);
                x = Math.Min(x1, x2);
                y = Math.Min(y1, y2);
                w = Math.Abs(x2 - x1);
                h = Math.Abs(y2 - y1);
                return true;
            }

            case "polygon":
            case "polyline":
                return Points(e.GetAttribute("points"), out x, out y, out w, out h);
            case "path":
                return PathBounds(e.GetAttribute("d"), out x, out y, out w, out h);
            case "g":
                return GroupBounds(e, out x, out y, out w, out h);
            default:
                return false;
        }
    }

    // The union of the shapes below a group, when none of them is transformed (a transform would need a matrix this does not apply).
    private static bool GroupBounds(Node g, out double x, out double y, out double w, out double h)
    {
        x = y = w = h = 0;
        double x0 = double.MaxValue, y0 = double.MaxValue, x1 = double.MinValue, y1 = double.MinValue;
        var stack = new Stack<Node>();
        stack.Push(g.FirstChild);
        int visited = 0;
        while (stack.Count > 0 && ++visited <= 2048)
        {
            Node n = stack.Pop();
            if (n.IsNull)
            {
                continue;
            }

            stack.Push(n.NextSibling);
            if (n.Kind != NodeKind.Element)
            {
                continue;
            }

            if (n.HasAttribute("transform"))
            {
                return false;
            }

            if (n.LocalName == "g")
            {
                stack.Push(n.FirstChild);
            }
            else if (BoundingBox(n, out double bx, out double by, out double bw, out double bh))
            {
                x0 = Math.Min(x0, bx);
                y0 = Math.Min(y0, by);
                x1 = Math.Max(x1, bx + bw);
                y1 = Math.Max(y1, by + bh);
            }
        }

        if (x0 > x1)
        {
            return false;
        }

        x = x0;
        y = y0;
        w = x1 - x0;
        h = y1 - y0;
        return true;
    }

    private static bool Points(string? pts, out double x, out double y, out double w, out double h)
    {
        x = y = w = h = 0;
        if (pts is null)
        {
            return false;
        }

        string[] p = pts.Split([' ', ',', '\t', '\n', '\r'], 8193, StringSplitOptions.RemoveEmptyEntries);
        double minX = double.MaxValue, minY = double.MaxValue, maxX = double.MinValue, maxY = double.MinValue;
        int n = 0;
        for (int i = 0; i + 1 < p.Length && i < 8192; i += 2)
        {
            if (!double.TryParse(p[i], NumberStyles.Float, CultureInfo.InvariantCulture, out double px) || !double.TryParse(p[i + 1], NumberStyles.Float, CultureInfo.InvariantCulture, out double py))
            {
                return false;
            }

            minX = Math.Min(minX, px);
            maxX = Math.Max(maxX, px);
            minY = Math.Min(minY, py);
            maxY = Math.Max(maxY, py);
            n++;
        }

        if (n == 0)
        {
            return false;
        }

        x = minX;
        y = minY;
        w = maxX - minX;
        h = maxY - minY;
        return true;
    }

    // The bounds of the path's end points and control points: exact for straight segments, a slight overestimate for curves.
    private static bool PathBounds(string? d, out double x, out double y, out double w, out double h)
    {
        x = y = w = h = 0;
        var buf = new PathBuffer();
        if (d is null || !PathDataParser.Parse(d, buf, 0, 0, out _) || buf.CoordCount < 2)
        {
            return false;
        }

        ReadOnlySpan<float> c = buf.Coords;
        float minX = float.MaxValue, minY = float.MaxValue, maxX = float.MinValue, maxY = float.MinValue;
        for (int i = 0; i + 1 < c.Length; i += 2)
        {
            minX = Math.Min(minX, c[i]);
            maxX = Math.Max(maxX, c[i]);
            minY = Math.Min(minY, c[i + 1]);
            maxY = Math.Max(maxY, c[i + 1]);
        }

        x = minX;
        y = minY;
        w = maxX - minX;
        h = maxY - minY;
        return true;
    }
}
