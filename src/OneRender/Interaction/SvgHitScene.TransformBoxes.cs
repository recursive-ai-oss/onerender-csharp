using System.Globalization;
using System.Numerics;
using System.Text;
using OneRender.Layout;
using OneRender.Painting;
using OneRender.Style;
using OneRender.Tree;

namespace OneRender.Interaction;

// CSS Transforms 1 §6 (transform-box, transform-origin) for the elements of an inline svg. The renderer of the drawing only knows the
// view box as a reference box, so an element whose origin depends on its own bounds gets its whole transform worked out here and written
// back as a matrix() in the transform attribute. The markup is what is drawn, hit and measured, so all three then agree.
internal sealed partial class SvgHitScene
{
    /// <summary>
    /// Marks an element whose transform is to be worked out: an attribute of this name holding
    /// <c>style|flags|transform attribute|transform-origin attribute</c>. XML forbids the character, so no page attribute has the name.
    /// </summary>
    internal const string TransformMarker = "\u0001";

    // A rectangle that grows; empty until something is added.
    private struct Extent
    {
        public double X0, Y0, X1, Y1;
        public bool Any;

        public void Add(double x, double y)
        {
            if (!double.IsFinite(x) || !double.IsFinite(y))
            {
                return;
            }

            if (!Any)
            {
                (X0, Y0, X1, Y1, Any) = (x, y, x, y, true);
                return;
            }

            X0 = Math.Min(X0, x);
            Y0 = Math.Min(Y0, y);
            X1 = Math.Max(X1, x);
            Y1 = Math.Max(Y1, y);
        }

        public void Add(in Extent e, in M map)
        {
            if (!e.Any)
            {
                return;
            }

            map.Apply(e.X0, e.Y0, out double ax, out double ay);
            Add(ax, ay);
            map.Apply(e.X1, e.Y0, out ax, out ay);
            Add(ax, ay);
            map.Apply(e.X0, e.Y1, out ax, out ay);
            Add(ax, ay);
            map.Apply(e.X1, e.Y1, out ax, out ay);
            Add(ax, ay);
        }

        public readonly Extent Inflate(double by) => Any ? new Extent { X0 = X0 - by, Y0 = Y0 - by, X1 = X1 + by, Y1 = Y1 + by, Any = true } : this;
    }

    // The bounds of an element in its own user space: of the geometry alone and with the stroke. Rendered is false for what a container
    // leaves out of its bounds (a shape of no size still has a place as its own reference box).
    private struct Bounds
    {
        public Extent Fill, Stroke;
        public bool Rendered;
    }

    private struct BoxInfo
    {
        public Props Props;
        public byte Join, Cap;
        public double Miter, VpW, VpH;
    }

    /// <summary>Replaces every marked element's transform by the matrix about its origin (no attribute when that is the identity).</summary>
    internal static string ResolveTransforms(string markup, StyleTable styles)
    {
        var s = new SvgHitScene(markup, null, -1) { _fonts = styles.Fonts };
        var written = s.ResolveMarked(styles);
        var sb = new StringBuilder(markup.Length);
        const string Start = " " + TransformMarker + "=\"";
        int copied = 0, next = 0;
        while (copied < markup.Length)
        {
            int at = markup.IndexOf(Start, copied, StringComparison.Ordinal);
            int end = at < 0 ? -1 : markup.IndexOf('"', at + Start.Length);
            if (end < 0)
            {
                break;
            }

            sb.Append(markup, copied, at - copied);
            if (next < written.Count && written[next] is { } matrix)
            {
                sb.Append(" transform=\"").Append(matrix).Append('"');
            }

            next++;
            copied = end + 1;
        }

        return sb.Append(markup, copied, markup.Length - copied).ToString();
    }

    // The matrix of every marked element, in document order.
    private List<string?> ResolveMarked(StyleTable styles)
    {
        var info = new BoxInfo[_count];
        var bounds = new Bounds[_count];
        var matrices = new string?[_count];
        for (int i = 0; i < _count; i++)
        {
            if (Attr(i, "id") is { } id)
            {
                _ids.TryAdd(id, i);
            }
        }

        Prepare(info);

        // Children and use targets first: a container's bounds are the union of its children's, each under its own transform.
        var state = new byte[_count]; // 0 new, 1 waiting for what it depends on, 2 done
        var stack = new Stack<int>();
        for (int start = 0; start < _count; start++)
        {
            stack.Push(start);
            while (stack.Count > 0)
            {
                int i = stack.Peek();
                if (state[i] == 2 || _nodes[i].Name == "#text")
                {
                    stack.Pop();
                    continue;
                }

                if (state[i] == 0)
                {
                    state[i] = 1;
                    PushDependencies(i, state, stack);
                    continue;
                }

                stack.Pop();
                state[i] = 2;
                bounds[i] = BoundsOf(i, info, bounds);
                if (Attr(i, TransformMarker) is { } marker)
                {
                    matrices[i] = MatrixOf(marker, styles, in bounds[i], in info[i]);
                    SetTransform(i, matrices[i]);
                }
            }
        }

        var inOrder = new List<string?>();
        for (int i = 0; i < _count; i++)
        {
            if (_nodes[i].Attrs is { } a && Array.IndexOf(a, TransformMarker) >= 0)
            {
                inOrder.Add(matrices[i]);
            }
        }

        return inOrder;
    }

    // The marker stays in place under another name, so that the element is still counted and Transform reads the new value.
    private void SetTransform(int i, string? matrix)
    {
        string[] a = _nodes[i].Attrs!;
        var next = new List<string>(a.Length + 2);
        for (int k = 0; k + 1 < a.Length; k += 2)
        {
            if (a[k] != "transform")
            {
                next.Add(a[k]);
                next.Add(a[k + 1]);
            }
        }

        if (matrix is not null)
        {
            next.Add("transform");
            next.Add(matrix);
        }

        _nodes[i].Attrs = [.. next];
    }

    // Document order, so a parent comes before its children: inherited stroke properties and the viewport percentages refer to.
    private void Prepare(BoxInfo[] info)
    {
        var initial = new BoxInfo
        {
            Props = new Props { Events = Pe.VisiblePainted, Visible = true, FillPainted = true, StrokeWidth = 1, FontSize = 16, FontWeight = 400, Clip = -1 },
            Miter = 4,
        };
        for (int i = 0; i < _count; i++)
        {
            if (_nodes[i].Name == "#text")
            {
                continue;
            }

            int parent = _nodes[i].Parent;
            BoxInfo b = parent < 0 ? initial : info[parent];
            if (parent >= 0)
            {
                string p = _nodes[parent].Name;
                if (p == "svg" && _nodes[parent].Parent >= 0)
                {
                    double w = Len(Attr(parent, "width"), b.VpW, b.VpW), h = Len(Attr(parent, "height"), b.VpH, b.VpH);
                    (b.VpW, b.VpH) = ViewBoxSize(parent, w, h);
                }
                else if (p == "svg")
                {
                    // The outermost svg: its view box, else its width and height attributes.
                    (b.VpW, b.VpH) = ViewBoxSize(parent, Len(Attr(parent, "width"), 0, 0), Len(Attr(parent, "height"), 0, 0));
                }
                else if (p == "symbol")
                {
                    (b.VpW, b.VpH) = ViewBoxSize(parent, b.VpW, b.VpH);
                }
            }

            b.Props = ReadProps(i, b.Props);

            // A percentage of the stroke width is of the normalized diagonal of the viewport (SVG 2 §8.9).
            if (Prop(i, "stroke-width")?.Trim() is { } width && width.EndsWith('%') && TryLength(width, Math.Sqrt(((b.VpW * b.VpW) + (b.VpH * b.VpH)) / 2), 16, out double sw) && sw >= 0)
            {
                Props p = b.Props;
                p.StrokeWidth = sw;
                b.Props = p;
            }

            if (Prop(i, "stroke-linejoin") is { } join)
            {
                join = join.Trim();
                b.Join = join == "round" ? (byte)1 : join == "bevel" ? (byte)2 : (byte)0;
            }

            if (Prop(i, "stroke-linecap") is { } cap)
            {
                cap = cap.Trim();
                b.Cap = cap == "round" ? (byte)1 : cap == "square" ? (byte)2 : (byte)0;
            }

            if (Prop(i, "stroke-miterlimit") is { } miter && double.TryParse(miter, NumberStyles.Float, CultureInfo.InvariantCulture, out double limit) && limit >= 1)
            {
                b.Miter = limit;
            }

            info[i] = b;
        }
    }

    private void PushDependencies(int i, byte[] state, Stack<int> stack)
    {
        string name = _nodes[i].Name;
        if (name == "use")
        {
            int t = ResolveHref(i);
            if (t >= 0 && state[t] == 0 && !IsAncestorOrSelf(t, i))
            {
                stack.Push(t);
            }
        }

        for (int c = _nodes[i].FirstChild; c >= 0; c = _nodes[c].NextSibling)
        {
            if (state[c] == 0)
            {
                stack.Push(c);
            }
        }
    }

    private Bounds BoundsOf(int i, BoxInfo[] info, Bounds[] bounds)
    {
        BoxInfo b = info[i];
        var result = default(Bounds);
        string name = _nodes[i].Name;
        bool stroked = b.Props.StrokePainted && b.Props.StrokeWidth > 0 && Prop(i, "vector-effect")?.Trim() != "non-scaling-stroke";
        double half = stroked ? b.Props.StrokeWidth / 2 : 0;
        switch (name)
        {
            case "rect":
            case "image":
            case "foreignObject":
                {
                    double x = Len(Attr(i, "x"), b.VpW, 0), y = Len(Attr(i, "y"), b.VpH, 0);
                    double w = Math.Max(0, Len(Attr(i, "width"), b.VpW, 0)), h = Math.Max(0, Len(Attr(i, "height"), b.VpH, 0));
                    result.Fill.Add(x, y);
                    result.Fill.Add(x + w, y + h);
                    result.Stroke = name == "rect" ? result.Fill.Inflate(half) : result.Fill;
                    result.Rendered = w > 0 && h > 0;
                    return result;
                }

            case "circle":
            case "ellipse":
                {
                    double cx = Len(Attr(i, "cx"), b.VpW, 0), cy = Len(Attr(i, "cy"), b.VpH, 0), rx, ry;
                    if (name == "circle")
                    {
                        rx = ry = Len(Attr(i, "r"), Math.Sqrt(((b.VpW * b.VpW) + (b.VpH * b.VpH)) / 2), 0);
                    }
                    else
                    {
                        rx = Len(Attr(i, "rx"), b.VpW, -1);
                        ry = Len(Attr(i, "ry"), b.VpH, -1);
                        (rx, ry) = (rx < 0 ? ry : rx, ry < 0 ? rx : ry);
                    }

                    rx = Math.Max(0, rx);
                    ry = Math.Max(0, ry);
                    result.Fill.Add(cx - rx, cy - ry);
                    result.Fill.Add(cx + rx, cy + ry);
                    result.Stroke = result.Fill.Inflate(half);
                    result.Rendered = rx > 0 && ry > 0;
                    return result;
                }

            case "line":
            case "polyline":
            case "polygon":
            case "path":
                {
                    _items.Clear();
                    _subs.Clear();
                    _pts.Clear();
                    Props p = b.Props;
                    AddFlat(i, name, default, M.Identity, in p, b.VpW, b.VpH, default);
                    foreach (Sub sub in _subs)
                    {
                        // A move with nothing after it draws nothing.
                        if (sub.Count < 2)
                        {
                            continue;
                        }

                        for (int k = 0; k < sub.Count; k++)
                        {
                            result.Fill.Add(_pts[(sub.Start + k) * 2], _pts[((sub.Start + k) * 2) + 1]);
                        }

                        if (stroked)
                        {
                            AddStroke(ref result.Stroke, sub, half, in b);
                        }
                    }

                    if (!stroked)
                    {
                        result.Stroke = result.Fill;
                    }

                    result.Rendered = result.Fill.Any;
                    return result;
                }

            case "text":
                {
                    _items.Clear();
                    Props p = b.Props;
                    AddText(i, default, M.Identity, in p, b.VpW, b.VpH, default);
                    foreach (Item it in _items)
                    {
                        result.Fill.Add(it.MinX, it.MinY);
                        result.Fill.Add(it.MaxX, it.MaxY);
                    }

                    // Glyph outlines are not kept here: the stroke box of text is its box widened by the whole stroke width.
                    result.Stroke = result.Fill.Inflate(half * 2);
                    result.Rendered = result.Fill.Any;
                    return result;
                }

            case "use":
                {
                    int t = ResolveHref(i);
                    if (t < 0 || IsAncestorOrSelf(t, i))
                    {
                        return result;
                    }

                    // The reference box of the use itself leaves its x and y out; MapOf adds them for the containers around it.
                    M map = M.Identity;
                    if (_nodes[t].Name is "symbol" or "svg")
                    {
                        map = ViewBoxMap(t, Len(Attr(i, "width"), b.VpW, b.VpW), Len(Attr(i, "height"), b.VpH, b.VpH));
                    }
                    else
                    {
                        map = MapOf(t, in info[t]);
                    }

                    result.Fill.Add(bounds[t].Fill, map);
                    result.Stroke.Add(bounds[t].Stroke, map);
                    result.Rendered = bounds[t].Rendered;
                    return result;
                }

            case "g":
            case "a":
            case "switch":
            case "svg":
            case "symbol":
                for (int c = _nodes[i].FirstChild; c >= 0; c = _nodes[c].NextSibling)
                {
                    // Text, definitions and everything else that draws nothing has no bounds of its own to add.
                    if (!bounds[c].Rendered || _nodes[c].Name == "symbol" || Prop(c, "display")?.Trim() == "none")
                    {
                        continue;
                    }

                    M map = MapOf(c, in info[c]);
                    result.Fill.Add(bounds[c].Fill, map);
                    result.Stroke.Add(bounds[c].Stroke, map);
                    result.Rendered = true;
                }

                return result;
            default:
                return result;
        }
    }

    // From an element's own user space into its parent's, as Visit does.
    private M MapOf(int i, in BoxInfo b)
    {
        M m = Transform(i);
        if (_nodes[i].Name is "use" or "svg")
        {
            m = m.Then(M.Translate(Len(Attr(i, "x"), b.VpW, 0), Len(Attr(i, "y"), b.VpH, 0)));
        }

        if (_nodes[i].Name == "svg")
        {
            m = m.Then(ViewBoxMap(i, Len(Attr(i, "width"), b.VpW, b.VpW), Len(Attr(i, "height"), b.VpH, b.VpH)));
        }

        return m;
    }

    // The bounds of a stroked subpath (SVG 2 §13.5): the sides of every segment, the joins and the caps. Dashes are not considered.
    private void AddStroke(ref Extent e, in Sub sub, double half, in BoxInfo b)
    {
        int n = sub.Count;
        double firstX = 0, firstY = 0, lastX = 0, lastY = 0; // unit directions of the first and last segment with a length
        double startX = 0, startY = 0, endX = 0, endY = 0;
        bool any = false;
        int segments = sub.Closed ? n : n - 1;
        for (int k = 0; k < segments; k++)
        {
            int p = (sub.Start + k) * 2, q = (sub.Start + ((k + 1) % n)) * 2;
            double ax = _pts[p], ay = _pts[p + 1], bx = _pts[q], by = _pts[q + 1];
            double len = Math.Sqrt(((bx - ax) * (bx - ax)) + ((by - ay) * (by - ay)));
            if (!(len > 1e-9))
            {
                continue;
            }

            double dx = (bx - ax) / len, dy = (by - ay) / len, nx = -dy * half, ny = dx * half;
            e.Add(ax + nx, ay + ny);
            e.Add(ax - nx, ay - ny);
            e.Add(bx + nx, by + ny);
            e.Add(bx - nx, by - ny);
            if (any)
            {
                AddJoin(ref e, ax, ay, lastX, lastY, dx, dy, half, in b);
            }
            else
            {
                (firstX, firstY, startX, startY) = (dx, dy, ax, ay);
                any = true;
            }

            (lastX, lastY, endX, endY) = (dx, dy, bx, by);
        }

        if (!any)
        {
            // A subpath of no length is a dot with round or square caps.
            if (b.Cap != 0)
            {
                double x = _pts[sub.Start * 2], y = _pts[(sub.Start * 2) + 1];
                e.Add(x - half, y - half);
                e.Add(x + half, y + half);
            }

            return;
        }

        if (sub.Closed)
        {
            AddJoin(ref e, startX, startY, lastX, lastY, firstX, firstY, half, in b);
        }
        else
        {
            AddCap(ref e, startX, startY, -firstX, -firstY, half, b.Cap);
            AddCap(ref e, endX, endY, lastX, lastY, half, b.Cap);
        }
    }

    private static void AddJoin(ref Extent e, double x, double y, double inX, double inY, double outX, double outY, double half, in BoxInfo b)
    {
        if (b.Join == 1)
        {
            e.Add(x - half, y - half);
            e.Add(x + half, y + half);
            return;
        }

        // The miter tip lies on the outer side of the turn, at half × √(2 / (1 + cos turn)) from the corner; past the limit it is a bevel.
        double cos = (inX * outX) + (inY * outY);
        if (b.Join != 0 || !(1 + cos > 1e-9) || Math.Sqrt(2 / (1 + cos)) > b.Miter)
        {
            return;
        }

        double side = (inX * outY) - (inY * outX) > 0 ? -1 : 1;
        double reach = side * half / (1 + cos);
        e.Add(x + ((-inY - outY) * reach), y + ((inX + outX) * reach));
    }

    private static void AddCap(ref Extent e, double x, double y, double dx, double dy, double half, byte cap)
    {
        if (cap == 1)
        {
            e.Add(x - half, y - half);
            e.Add(x + half, y + half);
        }
        else if (cap == 2)
        {
            e.Add(x + ((dx - dy) * half), y + ((dy + dx) * half));
            e.Add(x + ((dx + dy) * half), y + ((dy - dx) * half));
        }
    }

    private static string? MatrixOf(string marker, StyleTable styles, in Bounds bounds, in BoxInfo info)
    {
        string[] parts = marker.Split('|');
        if (parts.Length is not (4 or 5) || !int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out int style) || style >= styles.Count)
        {
            return null;
        }

        ref readonly ComputedValues v = ref styles[new StyleId(style)];
        bool cssTransform = parts[1].Contains('c', StringComparison.Ordinal);
        bool cssOrigin = parts[1].Contains('o', StringComparison.Ordinal);

        // fill-box and content-box are the geometry's bounds, stroke-box and border-box include the stroke, view-box is the viewport.
        Extent box = v.TransformBox switch
        {
            TransformBoxKind.FillBox or TransformBoxKind.ContentBox => bounds.Fill,
            TransformBoxKind.StrokeBox or TransformBoxKind.BorderBox => bounds.Stroke,
            _ => new Extent { X1 = info.VpW, Y1 = info.VpH, Any = true },
        };
        double x = box.Any ? box.X0 : 0, y = box.Any ? box.Y0 : 0;
        double w = box.Any ? box.X1 - box.X0 : 0, h = box.Any ? box.Y1 - box.Y0 : 0;

        // SVG elements have their origin at 0 0 of the reference box unless it is written (Transforms 1 §6).
        double ox = 0, oy = 0, oz = 0;
        if (cssOrigin)
        {
            ox = v.TransformOrigin.X.Resolve(w);
            oy = v.TransformOrigin.Y.Resolve(h);
            oz = v.TransformOriginZ;
        }
        else if (parts[3].Length > 0)
        {
            ReadOrigin(parts[3], w, h, ref ox, ref oy);
        }

        ox += x;
        oy += y;
        Matrix4x4 m = v.Transform.ToMatrix(w, h);
        if (!cssTransform)
        {
            M a = ParseTransform(parts[2]);
            m = new Matrix4x4(new Matrix3x2((float)a.A, (float)a.B, (float)a.C, (float)a.D, (float)a.E, (float)a.F));
        }

        // Transforms 2 §6: translate, rotate, scale, then transform, all about the origin.
        m = Matrix4x4.CreateTranslation((float)-ox, (float)-oy, (float)-oz) * m * v.Scale.ToMatrix(w, h) * v.Rotate.ToMatrix(w, h) * v.Translate.ToMatrix(w, h)
            * Matrix4x4.CreateTranslation((float)ox, (float)oy, (float)oz);
        // Transforms 2 §5: the parent's perspective, about its perspective origin in the viewport.
        if (parts.Length == 5 && int.TryParse(parts[4], NumberStyles.None, CultureInfo.InvariantCulture, out int outer) && outer < styles.Count
            && styles[new StyleId(outer)].Perspective > 0)
        {
            ref readonly ComputedValues p = ref styles[new StyleId(outer)];
            var at = new Vector3((float)p.PerspectiveOrigin.X.Resolve(info.VpW), (float)p.PerspectiveOrigin.Y.Resolve(info.VpH), 0);
            Matrix4x4 perspective = Matrix4x4.Identity;
            perspective.M34 = (float)(-1 / p.Perspective);
            m = m * Matrix4x4.CreateTranslation(-at) * perspective * Matrix4x4.CreateTranslation(at);
        }

        // Flattened, a plane that stayed facing the viewer is scaled by its distance; a tilted one is only approximated by matrix().
        if (m.M14 == 0 && m.M24 == 0 && m.M44 > 0 && m.M44 != 1)
        {
            float w44 = 1 / m.M44;
            (m.M11, m.M12, m.M21, m.M22, m.M41, m.M42) = (m.M11 * w44, m.M12 * w44, m.M21 * w44, m.M22 * w44, m.M41 * w44, m.M42 * w44);
        }

        if (m.M11 == 1 && m.M12 == 0 && m.M21 == 0 && m.M22 == 1 && m.M41 == 0 && m.M42 == 0)
        {
            return null;
        }

        static string F(float f) => float.IsFinite(f) ? Math.Round(f, 5).ToString("0.#####", CultureInfo.InvariantCulture) : "0";
        return "matrix(" + F(m.M11) + " " + F(m.M12) + " " + F(m.M21) + " " + F(m.M22) + " " + F(m.M41) + " " + F(m.M42) + ")";
    }

    // The transform-origin presentation attribute: one or two of a length, a percentage or a side keyword (a third value is a depth).
    private static void ReadOrigin(string text, double w, double h, ref double ox, ref double oy)
    {
        string[] t = text.ToLowerInvariantAscii().Split([' ', '\t', '\n', '\r', '\f'], StringSplitOptions.RemoveEmptyEntries);
        // An invalid value leaves the initial one (CSS Transforms 1 §8): each side keyword has its own axis, and the third value is a length.
        if (t.Length is 0 or > 3 || (t.Length == 3 && (t[2].EndsWith('%') || !TryLength(t[2], 0, 16, out _))))
        {
            return;
        }

        string first = t[0], second = t.Length > 1 ? t[1] : "center";
        if ((first is "top" or "bottom" && second is "left" or "right" or "center") || (first == "center" && second is "left" or "right"))
        {
            (first, second) = (second, first);
        }

        static bool Value(string s, string low, string high, double size, out double v)
        {
            v = s == low ? 0 : s == "center" ? size / 2 : s == high ? size : double.NaN;
            return !double.IsNaN(v) || TryLength(s, size, 16, out v);
        }

        if (Value(first, "left", "right", w, out double a) && Value(second, "top", "bottom", h, out double b))
        {
            (ox, oy) = (a, b);
        }
    }
}
