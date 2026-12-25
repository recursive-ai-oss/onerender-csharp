using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace OneRender.Image;

/// <summary>
/// SVG 2 section 13.6 (<c>vector-effect: non-scaling-stroke</c>): the stroke of a shape is measured in the host coordinate space, not in the
/// shape's own user space, so a <c>viewBox</c> that stretches the drawing or a <c>transform</c> that scales a group leaves the line as thick
/// as it was written. The SVG renderer draws strokes in user space only, so the document is rewritten before it is drawn: where the shape's
/// transform to the viewport only scales evenly (and rotates), its stroke width and dashes are divided by that scale; where it stretches
/// unevenly the shape is redrawn as a path already carried into the viewport and put under the inverse transform, which keeps the stroke
/// round and as wide as written. Every viewport on the way (the root's and nested <c>svg</c> elements') is part of the shape's transform, and a
/// <c>use</c> of such a shape is written out as the instance it stands for.
/// </summary>
internal static class SvgNonScalingStroke
{
    private const string Svg = "http://www.w3.org/2000/svg";

    private static readonly string[] Geometry = ["x1", "y1", "x2", "y2", "points", "x", "y", "width", "height", "rx", "ry", "cx", "cy", "r", "d", "transform", "vector-effect", "pathLength"];

    /// <summary>
    /// Rewrites <paramref name="markup"/> (an SVG document whose root <c>width</c> and <c>height</c> are the size it is drawn at) so strokes marked
    /// <c>non-scaling-stroke</c> keep their width. Returns the markup unchanged when no shape asks for it or the document is not understood.
    /// </summary>
    public static string Rewrite(string markup)
    {
        if (!markup.Contains("non-scaling-stroke", StringComparison.Ordinal))
        {
            return markup;
        }

        try
        {
            XDocument doc;
            var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 4 * 1024 * 1024 };
            using (var reader = XmlReader.Create(new StringReader(markup), settings))
            {
                doc = XDocument.Load(reader, LoadOptions.PreserveWhitespace);
            }

            XElement? root = doc.Root;
            if (root is null || root.Name.LocalName != "svg" || !TryNumber((string?)root.Attribute("width"), out double w) || !TryNumber((string?)root.Attribute("height"), out double h)
                || !(w > 0) || !(h > 0) || !TryViewport(root, 0, 0, w, h, out Matrix v, out Size size))
            {
                return markup;
            }

            // CSS zoom scales the whole drawing, stroke widths included, so the pixels the walk measures in are the unzoomed ones.
            if (TryNumber((string?)root.Attribute("data-or-zoom"), out double zoom) && zoom > 0)
            {
                v = new Matrix(1 / zoom, 0, 0, 1 / zoom, 0, 0).Times(v);
            }

            bool changed = false;
            new Rewriting(root).Walk(v, size, ref changed);
            return changed ? root.ToString(SaveOptions.DisableFormatting) : markup;
        }
        catch (Exception ex) when (ex is XmlException or InvalidOperationException or ArgumentException or FormatException)
        {
            return markup;
        }
    }

    // ------------------------------------------------------------------ matrices

    private readonly record struct Matrix(double A, double B, double C, double D, double E, double F)
    {
        public static Matrix Identity => new(1, 0, 0, 1, 0, 0);

        // this applied after other: (this * other) maps a point by other first.
        public Matrix Times(Matrix o) => new(
            (A * o.A) + (C * o.B), (B * o.A) + (D * o.B),
            (A * o.C) + (C * o.D), (B * o.C) + (D * o.D),
            (A * o.E) + (C * o.F) + E, (B * o.E) + (D * o.F) + F);

        public double Determinant => (A * D) - (B * C);

        public bool TryInvert(out Matrix inverse)
        {
            double det = Determinant;
            if (!double.IsFinite(det) || Math.Abs(det) < 1e-12)
            {
                inverse = default;
                return false;
            }

            inverse = new Matrix(D / det, -B / det, -C / det, A / det, ((C * F) - (D * E)) / det, ((B * E) - (A * F)) / det);
            return true;
        }

        public (double X, double Y) Apply(double x, double y) => ((A * x) + (C * y) + E, (B * x) + (D * y) + F);

        // Even scaling with rotation or mirroring only: the columns have one length and are at right angles.
        public bool IsSimilarity(out double scale)
        {
            double sx = Math.Sqrt((A * A) + (B * B)), sy = Math.Sqrt((C * C) + (D * D));
            scale = sx;
            double dot = (A * C) + (B * D);
            return sx > 1e-12 && Math.Abs(sx - sy) <= 1e-6 * sx && Math.Abs(dot) <= 1e-6 * sx * sy;
        }

        public string ToAttribute() => string.Create(CultureInfo.InvariantCulture, $"matrix({Fmt(A)} {Fmt(B)} {Fmt(C)} {Fmt(D)} {Fmt(E)} {Fmt(F)})");
    }

    private static string Fmt(double v) => v.ToString("0.######", CultureInfo.InvariantCulture);

    private static bool TryNumber(string? s, out double value)
    {
        value = 0;
        if (s is null)
        {
            return false;
        }

        s = s.Trim();
        if (s.EndsWith("px", StringComparison.Ordinal))
        {
            s = s[..^2];
        }

        return double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out value) && double.IsFinite(value);
    }

    // The size percentages of an element resolve against (SVG 2 section 8.9).
    private readonly record struct Size(double Width, double Height)
    {
        public double Diagonal => Math.Sqrt(((Width * Width) + (Height * Height)) / 2);
    }

    // A length in user units: a number, an absolute CSS unit or a percentage of the given extent. Font-relative units were lowered when the
    // markup was written.
    private static bool TryLength(string? s, double percentOf, out double value)
    {
        value = 0;
        if (s is null)
        {
            return false;
        }

        ReadOnlySpan<char> t = s.AsSpan().Trim();
        double factor = 1;
        if (t.EndsWith("%", StringComparison.Ordinal))
        {
            factor = percentOf / 100;
            t = t[..^1];
        }
        else if (t.Length > 2)
        {
            double unit = t[^2..] switch { "px" => 1, "pt" => 96.0 / 72, "pc" => 16, "in" => 96, "cm" => 96 / 2.54, "mm" => 96 / 25.4, _ => 0 };
            if (unit != 0)
            {
                factor = unit;
                t = t[..^2];
            }
        }

        if (!double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out value) || !double.IsFinite(value))
        {
            return false;
        }

        value *= factor;
        return true;
    }

    // The map from the user space inside an svg element to that outside it, as SVG 2 section 8.2 sets it from the element's rectangle, viewBox
    // and preserveAspectRatio, and the size percentages inside it resolve against. False when nothing inside is rendered.
    private static bool TryViewport(XElement svg, double x, double y, double w, double h, out Matrix v, out Size size)
    {
        v = new Matrix(1, 0, 0, 1, x, y);
        size = new Size(w, h);
        string? vb = (string?)svg.Attribute("viewBox");
        if (vb is null)
        {
            return true;
        }

        string[] p = vb.Split([' ', ',', '\t', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries);
        if (p.Length != 4 || !TryNumber(p[0], out double minX) || !TryNumber(p[1], out double minY) || !TryNumber(p[2], out double vw) || !TryNumber(p[3], out double vh) || !(vw > 0) || !(vh > 0))
        {
            return false;
        }

        size = new Size(vw, vh);
        string[] par = ((string?)svg.Attribute("preserveAspectRatio") ?? "xMidYMid meet").Split(' ', StringSplitOptions.RemoveEmptyEntries);
        string align = par.Length > 0 ? par[0] : "xMidYMid";
        if (align == "defer" && par.Length > 1)
        {
            align = par[1];
        }

        bool slice = par.Contains("slice");
        double sx = w / vw, sy = h / vh;
        if (align == "none")
        {
            v = new Matrix(sx, 0, 0, sy, x - (minX * sx), y - (minY * sy));
            return true;
        }

        double s = slice ? Math.Max(sx, sy) : Math.Min(sx, sy);
        double tx = align.Contains("xMid", StringComparison.Ordinal) ? (w - (vw * s)) / 2 : align.Contains("xMax", StringComparison.Ordinal) ? w - (vw * s) : 0;
        double ty = align.Contains("YMid", StringComparison.Ordinal) ? (h - (vh * s)) / 2 : align.Contains("YMax", StringComparison.Ordinal) ? h - (vh * s) : 0;
        v = new Matrix(s, 0, 0, s, x + tx - (minX * s), y + ty - (minY * s));
        return true;
    }

    // SVG 2 section 8.5 transform lists: matrix, translate, scale, rotate, skewX and skewY.
    private static bool TryTransform(string? text, out Matrix m)
    {
        m = Matrix.Identity;
        if (string.IsNullOrWhiteSpace(text))
        {
            return true;
        }

        int i = 0;
        while (i < text.Length)
        {
            while (i < text.Length && (char.IsWhiteSpace(text[i]) || text[i] == ','))
            {
                i++;
            }

            if (i >= text.Length)
            {
                break;
            }

            int open = text.IndexOf('(', i), close = open < 0 ? -1 : text.IndexOf(')', open);
            if (close < 0)
            {
                return false;
            }

            string name = text[i..open].Trim();
            string[] a = text[(open + 1)..close].Split([' ', ',', '\t', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries);
            var n = new double[a.Length];
            for (int k = 0; k < a.Length; k++)
            {
                if (!double.TryParse(a[k], NumberStyles.Float, CultureInfo.InvariantCulture, out n[k]) || !double.IsFinite(n[k]))
                {
                    return false;
                }
            }

            Matrix t;
            switch (name)
            {
                case "matrix" when n.Length == 6:
                    t = new Matrix(n[0], n[1], n[2], n[3], n[4], n[5]);
                    break;
                case "translate" when n.Length is 1 or 2:
                    t = new Matrix(1, 0, 0, 1, n[0], n.Length > 1 ? n[1] : 0);
                    break;
                case "scale" when n.Length is 1 or 2:
                    t = new Matrix(n[0], 0, 0, n.Length > 1 ? n[1] : n[0], 0, 0);
                    break;
                case "rotate" when n.Length is 1 or 3:
                {
                    double r = n[0] * Math.PI / 180, cs = Math.Cos(r), sn = Math.Sin(r);
                    t = new Matrix(cs, sn, -sn, cs, 0, 0);
                    if (n.Length == 3)
                    {
                        t = new Matrix(1, 0, 0, 1, n[1], n[2]).Times(t).Times(new Matrix(1, 0, 0, 1, -n[1], -n[2]));
                    }

                    break;
                }

                case "skewX" when n.Length == 1:
                    t = new Matrix(1, 0, Math.Tan(n[0] * Math.PI / 180), 1, 0, 0);
                    break;
                case "skewY" when n.Length == 1:
                    t = new Matrix(1, Math.Tan(n[0] * Math.PI / 180), 0, 1, 0, 0);
                    break;
                default:
                    return false;
            }

            m = m.Times(t);
            i = close + 1;
        }

        return true;
    }

    // ------------------------------------------------------------------ the walk

    private static bool IsShape(string name) => name is "path" or "line" or "polyline" or "polygon" or "rect" or "circle" or "ellipse";

    // Content that is not drawn where it is written: it is drawn through use, pattern, marker, clip-path and mask, in spaces of their own.
    private static bool IsDefinition(string name) => name is "defs" or "symbol" or "pattern" or "marker" or "clipPath" or "mask" or "style" or "script" or "title" or "desc" or "metadata" or "linearGradient" or "radialGradient" or "filter" or "text" or "foreignObject" or "image";

    // One document being rewritten. What it adds (use instances, gradients moved with a redrawn shape) is bounded for the whole document.
    private sealed class Rewriting(XElement root)
    {
        private const int MaxAddedElements = 1 << 13;
        private const int MaxInstanceDepth = 128;

        private readonly Dictionary<(string Id, string Transform), string> _paints = [];
        private Dictionary<string, XElement>? _ids;
        private int _added;

        // A stack of its own, in document order: groups can nest as deep as the document.
        private readonly Stack<(XElement Element, Matrix ParentToRoot, Size Viewport)> _pending = new();

        private void Push(XElement parent, Matrix toRoot, Size viewport)
        {
            foreach (XElement child in parent.Elements().Reverse().ToList())
            {
                _pending.Push((child, toRoot, viewport));
            }
        }

        public void Walk(Matrix toRoot, Size size, ref bool changed)
        {
            Push(root, toRoot, size);
            while (_pending.Count > 0)
            {
                (XElement child, Matrix parentMatrix, Size viewport) = _pending.Pop();
                string name = child.Name.LocalName;
                if (IsDefinition(name) || child.Name.NamespaceName is not (Svg or "") || !TryTransform((string?)child.Attribute("transform"), out Matrix own))
                {
                    continue;
                }

                Matrix m = parentMatrix.Times(own);
                if (name == "svg")
                {
                    // A viewport of its own (SVG 2 section 8.2): its rectangle and viewBox are one more transform.
                    double Extent(string attr, double of, double fallback) => TryLength((string?)child.Attribute(attr), of, out double v) ? v : fallback;
                    double w = Extent("width", viewport.Width, viewport.Width), h = Extent("height", viewport.Height, viewport.Height);
                    if (w > 0 && h > 0 && TryViewport(child, Extent("x", viewport.Width, 0), Extent("y", viewport.Height, 0), w, h, out Matrix inner, out Size innerSize))
                    {
                        Push(child, m.Times(inner), innerSize);
                    }
                }
                else if (name == "use")
                {
                    if (Instantiate(child, viewport) is { } instance && TryTransform((string?)instance.Attribute("transform"), out Matrix placed))
                    {
                        Push(instance, parentMatrix.Times(placed), viewport);
                    }
                }
                else if (!IsShape(name))
                {
                    Push(child, m, viewport);
                }
                else if (Property(child, "vector-effect", inherited: false) == "non-scaling-stroke")
                {
                    changed |= Keep(child, name, parentMatrix, m, viewport);
                }
            }
        }

        private bool Keep(XElement shape, string name, Matrix parentMatrix, Matrix m, Size viewport)
        {
            if (m.IsSimilarity(out double scale))
            {
                ScaleStroke(shape, 1 / scale, viewport);
                return true;
            }

            if (TryRedraw(shape, name, parentMatrix, m, viewport))
            {
                return true;
            }

            // A stretch that cannot be carried into the viewport (a pattern paint, a shape that is not understood): the stroke gets the
            // mean scale, which is right for a line along either axis of an even-handed stretch and close for the rest.
            double det = Math.Abs(m.Determinant);
            if (!(det > 1e-12))
            {
                return false;
            }

            ScaleStroke(shape, 1 / Math.Sqrt(det), viewport);
            return true;
        }

        private Dictionary<string, XElement> Ids()
        {
            if (_ids is null)
            {
                _ids = new(StringComparer.Ordinal);
                foreach (XElement e in root.DescendantsAndSelf())
                {
                    if ((string?)e.Attribute("id") is { } id)
                    {
                        _ids.TryAdd(id, e);
                    }
                }
            }

            return _ids;
        }

        private XElement? Referenced(XElement e)
        {
            string? href = e.Attributes().FirstOrDefault(a => a.Name.LocalName == "href")?.Value.Trim();
            return href is { Length: > 1 } && href[0] == '#' && Ids().TryGetValue(href[1..], out XElement? target) ? target : null;
        }

        // SVG 2 section 5.6: a use of something that holds a non-scaling stroke is replaced by a group holding a copy, since the copy's stroke
        // depends on where this use puts it. Null when the use can stay as it is.
        private XElement? Instantiate(XElement use, Size viewport)
        {
            if (Referenced(use) is not { } target || use.AncestorsAndSelf().Contains(target) || use.Ancestors().Take(MaxInstanceDepth).Count() == MaxInstanceDepth)
            {
                return null;
            }

            int count = 0;
            bool marked = false;
            foreach (XElement e in target.DescendantsAndSelf())
            {
                marked |= e.Name.LocalName == "use" || Property(e, "vector-effect", inherited: false) == "non-scaling-stroke";
                if (++count > MaxAddedElements - _added)
                {
                    return null;
                }
            }

            if (!marked)
            {
                return null;
            }

            _added += count;
            var copy = new XElement(target);
            foreach (XElement e in copy.DescendantsAndSelf())
            {
                e.Attribute("id")?.Remove();
            }

            if (copy.Name.LocalName is "symbol" or "svg")
            {
                copy.Name = copy.Name.Namespace + "svg";
                foreach (string side in (string[])["width", "height"])
                {
                    if ((string?)use.Attribute(side) is { } given)
                    {
                        copy.SetAttributeValue(side, given);
                    }
                }
            }

            var group = new XElement(use.Name.Namespace + "g");
            foreach (XAttribute a in use.Attributes())
            {
                if (a.Name.LocalName is not ("href" or "x" or "y" or "width" or "height" or "transform"))
                {
                    group.Add(new XAttribute(a));
                }
            }

            double x = TryLength((string?)use.Attribute("x"), viewport.Width, out double ux) ? ux : 0;
            double y = TryLength((string?)use.Attribute("y"), viewport.Height, out double uy) ? uy : 0;
            group.SetAttributeValue("transform", string.Create(CultureInfo.InvariantCulture, $"{(string?)use.Attribute("transform")} translate({Fmt(x)} {Fmt(y)})").Trim());
            group.Add(copy);
            use.ReplaceWith(group);
            return group;
        }

        // The shape becomes a path in the root's pixels under the inverse of its transform, so that the stroke is even there. A clip, mask or
        // filter stays in the shape's own user space on a group around it; a gradient is moved along with the shape.
        private bool TryRedraw(XElement shape, string name, Matrix parentMatrix, Matrix m, Size viewport)
        {
            if (!parentMatrix.TryInvert(out Matrix fromParent) || !m.TryInvert(out Matrix fromShape) || !TryOutline(shape, name, viewport, out List<Segment> outline) || outline.Count == 0)
            {
                return false;
            }

            Span<string?> paints = [null, null];
            for (int i = 0; i < 2; i++)
            {
                string property = i == 0 ? "fill" : "stroke";
                if (Property(shape, property) is { } value && value.Contains("url(", StringComparison.Ordinal) && !TryMovePaint(value, m, outline, viewport, out paints[i]))
                {
                    return false;
                }
            }

            var d = new StringBuilder();
            foreach (Segment s in outline)
            {
                d.Append(s.Command);
                for (int i = 0; i < s.Points.Length; i += 2)
                {
                    (double x, double y) = m.Apply(s.Points[i], s.Points[i + 1]);
                    d.Append(' ').Append(Fmt(x)).Append(' ').Append(Fmt(y));
                }
            }

            // The width in percent is of the viewport the shape stands in, and is then in the root's pixels like any other.
            if (((string[])["stroke-width", "stroke-dasharray", "stroke-dashoffset"]).Any(p => Property(shape, p)?.Contains('%') == true))
            {
                ScaleStroke(shape, 1, viewport);
            }

            var path = new XElement(XName.Get("path", shape.Name.NamespaceName));
            foreach (XAttribute a in shape.Attributes())
            {
                if (Array.IndexOf(Geometry, a.Name.LocalName) < 0)
                {
                    path.Add(new XAttribute(a));
                }
            }

            path.SetAttributeValue("d", d.ToString());
            if (paints[0] is { } fill)
            {
                SetProperty(path, "fill", fill);
            }

            if (paints[1] is { } stroke)
            {
                SetProperty(path, "stroke", stroke);
            }

            var inverse = new XElement(XName.Get("g", shape.Name.NamespaceName), path);
            var outer = new XElement(inverse.Name);
            foreach (string effect in (string[])["clip-path", "mask", "filter"])
            {
                if (Property(shape, effect, inherited: false) is { } v && v != "none")
                {
                    RemoveProperty(path, effect);
                    SetProperty(outer, effect, v);
                }
            }

            // The group around the path undoes the transforms above it: the parent's, or the shape's own too where a group of its user
            // space holds the effects.
            if (outer.HasAttributes)
            {
                inverse.SetAttributeValue("transform", fromShape.ToAttribute());
                outer.SetAttributeValue("transform", (string?)shape.Attribute("transform"));
                outer.Add(inverse);
            }
            else
            {
                inverse.SetAttributeValue("transform", fromParent.ToAttribute());
                outer = inverse;
            }

            shape.ReplaceWith(outer);
            return true;
        }

        // A paint server reads coordinates in the user space of what it paints, which is now the root's pixels: a gradient is copied with the
        // shape's transform in front of its own. A box gradient under a plain stretch needs nothing, its box stretches with it.
        private bool TryMovePaint(string value, Matrix m, List<Segment> outline, Size viewport, out string? moved)
        {
            moved = null;
            int open = value.IndexOf("url(", StringComparison.Ordinal) + 4, close = value.IndexOf(')', open);
            if (close < 0)
            {
                return true;
            }

            string id = value[open..close].Trim().Trim('"', '\'').TrimStart('#');
            if (!Ids().TryGetValue(id, out XElement? server))
            {
                return true;
            }

            if (server.Name.LocalName is not ("linearGradient" or "radialGradient"))
            {
                return false;
            }

            // SVG 2 section 14.2: what a gradient does not say itself it takes from the one its href names.
            var chain = new List<XElement> { server };
            while (chain.Count < 8 && Referenced(chain[^1]) is { } next && !chain.Contains(next))
            {
                chain.Add(next);
            }

            string? Own(string attr) => chain.Select(e => (string?)e.Attribute(attr)).FirstOrDefault(v => v is not null);
            bool box = Own("gradientUnits") != "userSpaceOnUse";
            if (box && m.B == 0 && m.C == 0 && m.A > 0 && m.D > 0)
            {
                return true;
            }

            if (!TryTransform(Own("gradientTransform"), out Matrix transform))
            {
                return false;
            }

            if (box)
            {
                // The box of the points and control points, which is the shape's box unless a curve bulges short of its control points.
                double left = double.MaxValue, top = double.MaxValue, right = double.MinValue, bottom = double.MinValue;
                foreach (Segment s in outline)
                {
                    for (int i = 0; i < s.Points.Length; i += 2)
                    {
                        left = Math.Min(left, s.Points[i]);
                        right = Math.Max(right, s.Points[i]);
                        top = Math.Min(top, s.Points[i + 1]);
                        bottom = Math.Max(bottom, s.Points[i + 1]);
                    }
                }

                transform = new Matrix(right - left, 0, 0, bottom - top, left, top).Times(transform);
            }

            string matrix = m.Times(transform).ToAttribute();
            if (!_paints.TryGetValue((id, matrix), out string? copyId))
            {
                int count = server.DescendantsAndSelf().Count();
                if (count > MaxAddedElements - _added)
                {
                    return false;
                }

                _added += count;
                var copy = new XElement(server);
                copyId = "or-stroke-paint-" + _paints.Count.ToString(CultureInfo.InvariantCulture);
                copy.SetAttributeValue("id", copyId);
                copy.SetAttributeValue("gradientUnits", "userSpaceOnUse");
                copy.SetAttributeValue("gradientTransform", matrix);
                Size of = box ? new Size(1, 1) : viewport;
                void Set(string attr, double percentOf, string fallback)
                {
                    if (TryLength(Own(attr) ?? fallback, percentOf, out double v))
                    {
                        copy.SetAttributeValue(attr, Fmt(v));
                    }
                }

                if (server.Name.LocalName == "linearGradient")
                {
                    Set("x1", of.Width, "0");
                    Set("y1", of.Height, "0");
                    Set("x2", of.Width, "100%");
                    Set("y2", of.Height, "0");
                }
                else
                {
                    Set("cx", of.Width, "50%");
                    Set("cy", of.Height, "50%");
                    Set("r", of.Diagonal, "50%");
                    Set("fx", of.Width, Own("cx") ?? "50%");
                    Set("fy", of.Height, Own("cy") ?? "50%");
                    Set("fr", of.Diagonal, "0");
                }

                server.AddAfterSelf(copy);
                _paints[(id, matrix)] = copyId;
            }

            moved = "url(#" + copyId + ")" + value[(close + 1)..];
            return true;
        }
    }

    // ------------------------------------------------------------------ presentation values

    // The value of a presentation property for an element: its style attribute, then its attribute, then (when inherited) its ancestors'.
    private static string? Property(XElement e, string name, bool inherited = true)
    {
        for (XElement? x = e; x is not null; x = inherited ? x.Parent : null)
        {
            if (StyleValue(x, name) is { } fromStyle)
            {
                return fromStyle;
            }

            if ((string?)x.Attribute(name) is { } attr)
            {
                return attr.Trim();
            }
        }

        return null;
    }

    private static string? StyleValue(XElement e, string name)
    {
        string? style = (string?)e.Attribute("style");
        if (style is null)
        {
            return null;
        }

        string? found = null;
        foreach (string decl in style.Split(';'))
        {
            int colon = decl.IndexOf(':');
            if (colon > 0 && decl[..colon].Trim().Equals(name, StringComparison.OrdinalIgnoreCase))
            {
                found = decl[(colon + 1)..].Trim();
            }
        }

        return found;
    }

    private static void SetProperty(XElement e, string name, string value)
    {
        // The style attribute beats the attribute, so a value that is in the style is replaced there.
        string? style = (string?)e.Attribute("style");
        if (style is not null && StyleValue(e, name) is not null)
        {
            var sb = new StringBuilder();
            foreach (string decl in style.Split(';'))
            {
                int colon = decl.IndexOf(':');
                if (colon > 0 && decl[..colon].Trim().Equals(name, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (decl.Trim().Length > 0)
                {
                    sb.Append(decl.Trim()).Append(';');
                }
            }

            sb.Append(name).Append(':').Append(value);
            e.SetAttributeValue("style", sb.ToString());
        }
        else
        {
            e.SetAttributeValue(name, value);
        }
    }

    // Stroke width, dash lengths and dash offset follow the factor (user units per drawn pixel).
    private static void ScaleStroke(XElement e, double factor, Size viewport)
    {
        double width = 1;
        if (Property(e, "stroke-width") is { } w && TryLength(w, viewport.Diagonal, out double parsed))
        {
            width = parsed;
        }

        SetProperty(e, "stroke-width", Fmt(width * factor));
        if (Property(e, "stroke-dasharray") is { } dashes && !dashes.Equals("none", StringComparison.OrdinalIgnoreCase))
        {
            var parts = new List<string>();
            foreach (string d in dashes.Split([' ', ','], StringSplitOptions.RemoveEmptyEntries))
            {
                if (!TryLength(d, viewport.Diagonal, out double dv))
                {
                    return;
                }

                parts.Add(Fmt(dv * factor));
            }

            SetProperty(e, "stroke-dasharray", string.Join(' ', parts));
        }

        if (Property(e, "stroke-dashoffset") is { } off && TryLength(off, viewport.Diagonal, out double ov))
        {
            SetProperty(e, "stroke-dashoffset", Fmt(ov * factor));
        }
    }

    private static void RemoveProperty(XElement e, string name)
    {
        e.Attribute(name)?.Remove();
        if ((string?)e.Attribute("style") is { } style && StyleValue(e, name) is not null)
        {
            var sb = new StringBuilder();
            foreach (string decl in style.Split(';'))
            {
                int colon = decl.IndexOf(':');
                if (decl.Trim().Length > 0 && !(colon > 0 && decl[..colon].Trim().Equals(name, StringComparison.OrdinalIgnoreCase)))
                {
                    sb.Append(decl.Trim()).Append(';');
                }
            }

            e.SetAttributeValue("style", sb.ToString());
        }
    }

    private readonly record struct Segment(char Command, double[] Points);

    private static bool TryOutline(XElement e, string name, Size viewport, out List<Segment> outline)
    {
        outline = [];
        double N(string attr, double fallback = 0)
        {
            double of = attr is "x" or "x1" or "x2" or "cx" or "rx" or "width" ? viewport.Width : attr == "r" ? viewport.Diagonal : viewport.Height;
            return TryLength((string?)e.Attribute(attr), of, out double v) ? v : fallback;
        }

        switch (name)
        {
            case "line":
                outline.Add(new('M', [N("x1"), N("y1")]));
                outline.Add(new('L', [N("x2"), N("y2")]));
                return true;
            case "polyline":
            case "polygon":
            {
                string[] p = ((string?)e.Attribute("points") ?? string.Empty).Split([' ', ',', '\t', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries);
                if (p.Length < 4 || p.Length % 2 != 0)
                {
                    return false;
                }

                for (int i = 0; i < p.Length; i += 2)
                {
                    if (!TryNumber(p[i], out double x) || !TryNumber(p[i + 1], out double y))
                    {
                        return false;
                    }

                    outline.Add(new(i == 0 ? 'M' : 'L', [x, y]));
                }

                if (name == "polygon")
                {
                    outline.Add(new('Z', []));
                }

                return true;
            }

            case "rect":
            {
                double x = N("x"), y = N("y"), w = N("width"), h = N("height");
                if (!(w > 0) || !(h > 0))
                {
                    return false;
                }

                double rx = N("rx", -1), ry = N("ry", -1);
                if (rx < 0 && ry < 0)
                {
                    rx = ry = 0;
                }
                else if (rx < 0)
                {
                    rx = ry;
                }
                else if (ry < 0)
                {
                    ry = rx;
                }

                rx = Math.Min(rx, w / 2);
                ry = Math.Min(ry, h / 2);
                if (rx <= 0 || ry <= 0)
                {
                    outline.Add(new('M', [x, y]));
                    outline.Add(new('L', [x + w, y]));
                    outline.Add(new('L', [x + w, y + h]));
                    outline.Add(new('L', [x, y + h]));
                    outline.Add(new('Z', []));
                    return true;
                }

                const double K = 0.5522847498307936;
                outline.Add(new('M', [x + rx, y]));
                outline.Add(new('L', [x + w - rx, y]));
                outline.Add(new('C', [x + w - rx + (K * rx), y, x + w, y + ry - (K * ry), x + w, y + ry]));
                outline.Add(new('L', [x + w, y + h - ry]));
                outline.Add(new('C', [x + w, y + h - ry + (K * ry), x + w - rx + (K * rx), y + h, x + w - rx, y + h]));
                outline.Add(new('L', [x + rx, y + h]));
                outline.Add(new('C', [x + rx - (K * rx), y + h, x, y + h - ry + (K * ry), x, y + h - ry]));
                outline.Add(new('L', [x, y + ry]));
                outline.Add(new('C', [x, y + ry - (K * ry), x + rx - (K * rx), y, x + rx, y]));
                outline.Add(new('Z', []));
                return true;
            }

            case "circle":
            case "ellipse":
            {
                double cx = N("cx"), cy = N("cy");
                double rx = name == "circle" ? N("r") : N("rx"), ry = name == "circle" ? rx : N("ry");
                if (!(rx > 0) || !(ry > 0))
                {
                    return false;
                }

                const double K = 0.5522847498307936;
                outline.Add(new('M', [cx + rx, cy]));
                outline.Add(new('C', [cx + rx, cy + (K * ry), cx + (K * rx), cy + ry, cx, cy + ry]));
                outline.Add(new('C', [cx - (K * rx), cy + ry, cx - rx, cy + (K * ry), cx - rx, cy]));
                outline.Add(new('C', [cx - rx, cy - (K * ry), cx - (K * rx), cy - ry, cx, cy - ry]));
                outline.Add(new('C', [cx + (K * rx), cy - ry, cx + rx, cy - (K * ry), cx + rx, cy]));
                outline.Add(new('Z', []));
                return true;
            }

            default:
                return TryPath((string?)e.Attribute("d"), outline);
        }
    }

    // SVG 2 section 9.3 path data, carried to absolute move, line, cubic and close segments (quadratics are raised to cubics, arcs split into cubics).
    private static bool TryPath(string? d, List<Segment> outline)
    {
        if (string.IsNullOrWhiteSpace(d))
        {
            return false;
        }

        int i = 0;
        double cx = 0, cy = 0, sx = 0, sy = 0, lastCx = 0, lastCy = 0;
        char prev = ' ', cmd = ' ';
        bool Number(out double v)
        {
            while (i < d.Length && (char.IsWhiteSpace(d[i]) || d[i] == ','))
            {
                i++;
            }

            int start = i;
            if (i < d.Length && d[i] is '+' or '-')
            {
                i++;
            }

            bool dot = false, digits = false;
            while (i < d.Length && (char.IsAsciiDigit(d[i]) || (d[i] == '.' && !dot)))
            {
                dot |= d[i] == '.';
                digits |= char.IsAsciiDigit(d[i]);
                i++;
            }

            if (digits && i < d.Length && d[i] is 'e' or 'E')
            {
                int save = i++;
                if (i < d.Length && d[i] is '+' or '-')
                {
                    i++;
                }

                int expStart = i;
                while (i < d.Length && char.IsAsciiDigit(d[i]))
                {
                    i++;
                }

                if (i == expStart)
                {
                    i = save;
                }
            }

            v = 0;
            return digits && double.TryParse(d.AsSpan(start, i - start), NumberStyles.Float, CultureInfo.InvariantCulture, out v);
        }

        bool Flag(out double v)
        {
            while (i < d.Length && (char.IsWhiteSpace(d[i]) || d[i] == ','))
            {
                i++;
            }

            v = 0;
            if (i < d.Length && d[i] is '0' or '1')
            {
                v = d[i++] - '0';
                return true;
            }

            return false;
        }

        while (true)
        {
            while (i < d.Length && (char.IsWhiteSpace(d[i]) || d[i] == ','))
            {
                i++;
            }

            if (i >= d.Length)
            {
                break;
            }

            if (char.IsAsciiLetter(d[i]))
            {
                cmd = d[i++];
            }
            else if (cmd == ' ' || cmd is 'Z' or 'z')
            {
                return false;
            }

            bool rel = char.IsAsciiLetterLower(cmd);
            double ox = rel ? cx : 0, oy = rel ? cy : 0;
            double a, b, c, e, f, g, h;
            switch (char.ToUpperInvariant(cmd))
            {
                case 'M':
                    if (!Number(out a) || !Number(out b))
                    {
                        return false;
                    }

                    cx = ox + a;
                    cy = oy + b;
                    sx = cx;
                    sy = cy;
                    outline.Add(new('M', [cx, cy]));
                    cmd = rel ? 'l' : 'L';
                    prev = 'M';
                    continue;
                case 'L':
                    if (!Number(out a) || !Number(out b))
                    {
                        return false;
                    }

                    cx = ox + a;
                    cy = oy + b;
                    outline.Add(new('L', [cx, cy]));
                    prev = 'L';
                    continue;
                case 'H':
                    if (!Number(out a))
                    {
                        return false;
                    }

                    cx = ox + a;
                    outline.Add(new('L', [cx, cy]));
                    prev = 'L';
                    continue;
                case 'V':
                    if (!Number(out a))
                    {
                        return false;
                    }

                    cy = oy + a;
                    outline.Add(new('L', [cx, cy]));
                    prev = 'L';
                    continue;
                case 'C':
                case 'S':
                {
                    double x1, y1;
                    if (char.ToUpperInvariant(cmd) == 'C')
                    {
                        if (!Number(out a) || !Number(out b))
                        {
                            return false;
                        }

                        x1 = ox + a;
                        y1 = oy + b;
                    }
                    else
                    {
                        (x1, y1) = prev == 'C' ? ((2 * cx) - lastCx, (2 * cy) - lastCy) : (cx, cy);
                    }

                    if (!Number(out c) || !Number(out e) || !Number(out f) || !Number(out g))
                    {
                        return false;
                    }

                    lastCx = ox + c;
                    lastCy = oy + e;
                    outline.Add(new('C', [x1, y1, lastCx, lastCy, ox + f, oy + g]));
                    cx = ox + f;
                    cy = oy + g;
                    prev = 'C';
                    continue;
                }

                case 'Q':
                case 'T':
                {
                    double qx, qy;
                    if (char.ToUpperInvariant(cmd) == 'Q')
                    {
                        if (!Number(out a) || !Number(out b))
                        {
                            return false;
                        }

                        qx = ox + a;
                        qy = oy + b;
                    }
                    else
                    {
                        (qx, qy) = prev == 'Q' ? ((2 * cx) - lastCx, (2 * cy) - lastCy) : (cx, cy);
                    }

                    if (!Number(out c) || !Number(out e))
                    {
                        return false;
                    }

                    double ex = ox + c, ey = oy + e;
                    outline.Add(new('C', [cx + (2.0 / 3 * (qx - cx)), cy + (2.0 / 3 * (qy - cy)), ex + (2.0 / 3 * (qx - ex)), ey + (2.0 / 3 * (qy - ey)), ex, ey]));
                    lastCx = qx;
                    lastCy = qy;
                    cx = ex;
                    cy = ey;
                    prev = 'Q';
                    continue;
                }

                case 'A':
                    if (!Number(out a) || !Number(out b) || !Number(out c) || !Flag(out e) || !Flag(out f) || !Number(out g) || !Number(out h))
                    {
                        return false;
                    }

                    Arc(outline, cx, cy, a, b, c, e != 0, f != 0, ox + g, oy + h);
                    cx = ox + g;
                    cy = oy + h;
                    prev = 'A';
                    continue;
                case 'Z':
                    outline.Add(new('Z', []));
                    cx = sx;
                    cy = sy;
                    prev = 'Z';
                    continue;
                default:
                    return false;
            }
        }

        return outline.Count > 0 && outline[0].Command == 'M';
    }

    // SVG 2 section 9.5.1 / appendix B: an elliptical arc as cubic Béziers, one per quarter turn at most.
    private static void Arc(List<Segment> outline, double x0, double y0, double rx, double ry, double rotation, bool large, bool sweep, double x, double y)
    {
        rx = Math.Abs(rx);
        ry = Math.Abs(ry);
        if ((x0 == x && y0 == y) || rx == 0 || ry == 0)
        {
            outline.Add(new('L', [x, y]));
            return;
        }

        double phi = rotation * Math.PI / 180, cp = Math.Cos(phi), sp = Math.Sin(phi);
        double dx = (x0 - x) / 2, dy = (y0 - y) / 2;
        double x1 = (cp * dx) + (sp * dy), y1 = (-sp * dx) + (cp * dy);
        double lambda = (x1 * x1 / (rx * rx)) + (y1 * y1 / (ry * ry));
        if (lambda > 1)
        {
            double s = Math.Sqrt(lambda);
            rx *= s;
            ry *= s;
        }

        double num = (rx * rx * ry * ry) - (rx * rx * y1 * y1) - (ry * ry * x1 * x1);
        double den = (rx * rx * y1 * y1) + (ry * ry * x1 * x1);
        double coef = (large == sweep ? -1 : 1) * Math.Sqrt(Math.Max(0, num / den));
        double cxp = coef * (rx * y1 / ry), cyp = coef * -(ry * x1 / rx);
        double cx = (cp * cxp) - (sp * cyp) + ((x0 + x) / 2), cy = (sp * cxp) + (cp * cyp) + ((y0 + y) / 2);
        double theta = Math.Atan2((y1 - cyp) / ry, (x1 - cxp) / rx);
        double delta = Math.Atan2((-y1 - cyp) / ry, (-x1 - cxp) / rx) - theta;
        if (sweep && delta < 0)
        {
            delta += 2 * Math.PI;
        }
        else if (!sweep && delta > 0)
        {
            delta -= 2 * Math.PI;
        }

        int n = Math.Max(1, (int)Math.Ceiling(Math.Abs(delta) / (Math.PI / 2) - 1e-9));
        double step = delta / n, t = (4.0 / 3) * Math.Tan(step / 4);
        double a = theta;
        for (int i = 0; i < n; i++)
        {
            double a2 = a + step;
            double c1 = Math.Cos(a), s1 = Math.Sin(a), c2 = Math.Cos(a2), s2 = Math.Sin(a2);
            (double, double) P(double ex, double ey) => ((cp * rx * ex) - (sp * ry * ey) + cx, (sp * rx * ex) + (cp * ry * ey) + cy);
            (double p1x, double p1y) = P(c1 - (t * s1), s1 + (t * c1));
            (double p2x, double p2y) = P(c2 + (t * s2), s2 - (t * c2));
            (double p3x, double p3y) = i == n - 1 ? (x, y) : P(c2, s2);
            outline.Add(new('C', [p1x, p1y, p2x, p2y, p3x, p3y]));
            a = a2;
        }
    }
}
