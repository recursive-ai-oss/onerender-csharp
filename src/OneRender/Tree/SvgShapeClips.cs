using System.Globalization;
using System.Text;
using OneRender.Interaction;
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
    public static bool TryLower(Node element, string clip, int serial, StringBuilder defs, out string id, StyleSource styles = default)
    {
        id = string.Empty;
        ReadOnlySpan<char> t = clip.AsSpan().Trim();
        if (t.IsEmpty || t.StartsWith("url(", StringComparison.OrdinalIgnoreCase) || t.StartsWith("none", StringComparison.OrdinalIgnoreCase) || t.IndexOf('(') < 0)
        {
            return false;
        }

        if (!Boxes(element, styles, out RectF fill, out RectF outer))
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
                r = fill;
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
                r = outer;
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

    // The value of a property as CSS declares it, else the presentation attribute.
    private static string? Declared(Node e, StyleSource styles, string name)
    {
        if (!styles.IsNull && styles.GetStyle(e) is { } style && style.IsDeclared(name) && style.GetValue(name) is { IsInitial: false } v)
        {
            return v.Text;
        }

        return e.GetAttribute(name);
    }

    // stroke and stroke-width inherit (SVG 2 section 13.5): the nearest element that declares one.
    private static string? Inherited(Node e, StyleSource styles, string name)
    {
        for (Node a = e; !a.IsNull && a.Kind == NodeKind.Element && a.Namespace == ElementNamespace.Svg; a = a.Parent)
        {
            if (Declared(a, styles, name) is { } value)
            {
                return value;
            }
        }

        return null;
    }

    internal static double StrokeWidth(Node e, StyleSource styles = default)
    {
        string? stroke = Inherited(e, styles, "stroke");
        if (stroke is null || stroke.Trim().Equals("none", StringComparison.Ordinal))
        {
            return 0;
        }

        return Number(Inherited(e, styles, "stroke-width"), 1);
    }

    // The fill box and the stroke box of a shape or of a group of shapes, in the element's own user space.
    private static bool Boxes(Node e, StyleSource styles, out RectF fill, out RectF stroke)
    {
        fill = stroke = default;
        if (e.LocalName == "g")
        {
            return GroupBounds(e, styles, out fill, out stroke);
        }

        if (!BoundingBox(e, out double x, out double y, out double w, out double h, styles))
        {
            return false;
        }

        double sw = StrokeWidth(e, styles);
        fill = new RectF((float)x, (float)y, (float)w, (float)h);
        stroke = new RectF((float)(x - (sw / 2)), (float)(y - (sw / 2)), (float)(w + sw), (float)(h + sw));
        return true;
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
    internal static bool BoundingBox(Node e, out double x, out double y, out double w, out double h, StyleSource styles = default)
    {
        x = y = w = h = 0;
        switch (e.LocalName)
        {
            case "rect":
            case "image":
            case "foreignObject":
                x = Number(Declared(e, styles, "x"), 0);
                y = Number(Declared(e, styles, "y"), 0);
                w = Number(Declared(e, styles, "width"), 0);
                h = Number(Declared(e, styles, "height"), 0);
                return true;
            case "circle":
            {
                double r = Number(Declared(e, styles, "r"), 0);
                x = Number(Declared(e, styles, "cx"), 0) - r;
                y = Number(Declared(e, styles, "cy"), 0) - r;
                w = h = 2 * r;
                return true;
            }

            case "ellipse":
            {
                double rx = Number(Declared(e, styles, "rx"), 0), ry = Number(Declared(e, styles, "ry"), 0);
                x = Number(Declared(e, styles, "cx"), 0) - rx;
                y = Number(Declared(e, styles, "cy"), 0) - ry;
                w = 2 * rx;
                h = 2 * ry;
                return true;
            }

            case "line":
            {
                double x1 = Number(Declared(e, styles, "x1"), 0), y1 = Number(Declared(e, styles, "y1"), 0), x2 = Number(Declared(e, styles, "x2"), 0), y2 = Number(Declared(e, styles, "y2"), 0);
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
            {
                bool found = GroupBounds(e, styles, out RectF fill, out _);
                (x, y, w, h) = (fill.X, fill.Y, fill.Width, fill.Height);
                return found;
            }

            default:
                return false;
        }
    }

    // The union of the boxes of the shapes below a group (SVG 2 section 8.11), each through the transform attributes above it. A child
    // with a CSS transform is not computed.
    private static bool GroupBounds(Node g, StyleSource styles, out RectF fill, out RectF stroke)
    {
        fill = stroke = default;
        float x0 = float.MaxValue, y0 = float.MaxValue, x1 = float.MinValue, y1 = float.MinValue;
        float s0 = float.MaxValue, t0 = float.MaxValue, s1 = float.MinValue, t1 = float.MinValue;
        var stack = new Stack<(Node Node, SvgHitScene.M Transform)>();
        stack.Push((g.FirstChild, SvgHitScene.M.Identity));
        int visited = 0;
        while (stack.Count > 0 && visited++ < 4096)
        {
            (Node n, SvgHitScene.M above) = stack.Pop();
            if (n.IsNull)
            {
                continue;
            }

            stack.Push((n.NextSibling, above));
            if (n.Kind != NodeKind.Element)
            {
                continue;
            }

            if (n.GetAttribute("transform") is null && !styles.IsNull && styles.GetStyle(n) is { } style && style.IsDeclared("transform"))
            {
                return false;
            }

            SvgHitScene.M m = n.GetAttribute("transform") is { } t ? above.Then(SvgHitScene.ParseTransform(t)) : above;
            if (n.LocalName == "g")
            {
                stack.Push((n.FirstChild, m));
            }
            else if (Boxes(n, styles, out RectF own, out RectF outer))
            {
                Add(m, own, ref x0, ref y0, ref x1, ref y1);
                Add(m, outer, ref s0, ref t0, ref s1, ref t1);
            }
        }

        if (x0 > x1)
        {
            return false;
        }

        fill = new RectF(x0, y0, x1 - x0, y1 - y0);
        stroke = new RectF(s0, t0, s1 - s0, t1 - t0);
        return true;

        static void Add(SvgHitScene.M m, RectF r, ref float x0, ref float y0, ref float x1, ref float y1)
        {
            for (int k = 0; k < 4; k++)
            {
                m.Apply((k & 1) == 0 ? r.X : r.Right, (k & 2) == 0 ? r.Y : r.Bottom, out double x, out double y);
                x0 = Math.Min(x0, (float)x);
                y0 = Math.Min(y0, (float)y);
                x1 = Math.Max(x1, (float)x);
                y1 = Math.Max(y1, (float)y);
            }
        }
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
