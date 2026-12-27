using System.Globalization;
using OneRender.Layout;
using OneRender.Painting;
using OneRender.Style;
using OneRender.Tree;
using OneRender.Text;
using RecursiveAI.OneHtml;

namespace OneRender.Interaction;

/// <summary>
/// The shapes of one inline <c>&lt;svg&gt;</c> as geometry, read from the markup the renderer draws (which already carries the page's
/// cascade as a style attribute on each element), so a point can be matched to the element under it (SVG 2 §15.6, <c>pointer-events</c>)
/// and the boxes of SVG elements can be answered. Every element is mapped back to its DOM node by document order.
/// </summary>
/// <remarks>
/// Elements are tested in reverse document order, so the last one drawn is hit first. A <c>use</c> element is the target for what it
/// instantiates. Text is hit by an estimated box (the advance of every character is taken as half the font size), because the
/// scene has no font access. Not modeled: dashes in stroke hit regions, markers, and clipping by <c>clip-path</c> and masks. A <c>foreignObject</c> is not a shape here: the scene only records where it goes (<see cref="TryForeign"/>), and its HTML is hit by the page's own boxes.
/// The build is iterative and bounded by <see cref="MaxItems"/> and <see cref="MaxFrames"/>.
/// </remarks>
internal sealed partial class SvgHitScene
{
    public const int MaxItems = 20_000;
    public const int MaxFrames = 100_000;
    private const int MaxUseDepth = 8;
    private const int CurveSteps = 16;
    private const int RoundSteps = 8;

    private const byte ShapeRect = 1, ShapeFlat = 2, ShapeText = 3, ShapeImage = 4;

    private readonly XNode[] _nodes;
    private readonly int _count;
    private readonly Dictionary<string, int> _ids = new(StringComparer.Ordinal);
    private List<Item> _items = [];
    private readonly List<ClipRef> _clipRefs = [];
    private readonly Dictionary<int, ClipDef> _clipDefs = [];
    private IFontProvider? _fonts;
    private readonly List<double> _pts = [];
    private readonly List<Sub> _subs = [];
    private int _frames;

    /// <summary>The markup this scene was made from.</summary>
    public string Markup { get; }

    /// <summary>The document the nodes belong to.</summary>
    public Document? Document { get; }

    /// <summary>The element index of the svg root in <see cref="Document"/>.</summary>
    public int RootIndex { get; }

    /// <summary>The content box the scene was laid out for.</summary>
    public double Width { get; private set; }

    /// <summary>See <see cref="Width"/>.</summary>
    public double Height { get; private set; }

    /// <summary>False when the markup could not be matched to the document; every query then finds nothing.</summary>
    public bool IsValid { get; private set; }

    private SvgHitScene(string markup, Document? doc, int rootIndex)
    {
        Markup = markup;
        Document = doc;
        RootIndex = rootIndex;
        _nodes = Parse(markup, out _count);
    }

    /// <summary>Builds the scene of <paramref name="root"/>, which is drawn into a content box of the given size.</summary>
    public static SvgHitScene Build(string markup, Node root, double width, double height, IFontProvider? fonts = null, ISvgGeometry? geometry = null, double userScale = 1)
    {
        var s = new SvgHitScene(markup, root.IsNull ? null : root.Document, root.IsNull ? -1 : root.Index);
        s._userScale = userScale;
        s.Width = width;
        s.Height = height;
        s._fonts = fonts;
        if (s._count > 0 && !root.IsNull && s.MapDom(root))
        {
            s.IsValid = true;
            s.BuildItems(width, height);
            if (geometry is not null)
            {
                s.Measure(geometry, width, height);
            }
        }

        return s;
    }

    // Boxes the host's measurer gave, by DOM element index. When present they answer TryBounds for every element, because the measurer
    // lays text out with the fonts that draw it and knows which elements draw nothing.
    private Dictionary<int, (double X, double Y, double W, double H)>? _measured;

    // The measurer counts the markup's elements in document order (the root is 0); the count is checked against the element's name, so a
    // markup the two read differently is dropped rather than misassigned.
    private void Measure(ISvgGeometry geometry, double width, double height)
    {
        var rects = new List<SvgElementRect>();
        if (!geometry.TryMeasure(Markup, width, height, rects))
        {
            return;
        }

        var byHandle = new Dictionary<int, SvgElementRect>(rects.Count);
        foreach (SvgElementRect r in rects)
        {
            byHandle[r.Element] = r;
        }

        var measured = new Dictionary<int, (double, double, double, double)>(rects.Count);
        int handle = 0;
        for (int i = 0; i < _count; i++)
        {
            if (_nodes[i].Name == "#text")
            {
                continue;
            }

            if (byHandle.TryGetValue(handle, out SvgElementRect r) && !_nodes[i].Dom.IsNull && string.Equals(r.Name, _nodes[i].Name, StringComparison.Ordinal))
            {
                measured[_nodes[i].Dom.Index] = (r.X, r.Y, r.Width, r.Height);
            }

            handle++;
        }

        _measured = measured;

        // Text is hit by the cells the measurer laid out rather than by the estimate (SVG 2 section 15.6: text is hit within its character cells).
        for (int i = 0; i < _items.Count; i++)
        {
            Item it = _items[i];
            if (it.Shape != ShapeText || it.Target.IsNull || !measured.TryGetValue(it.Target.Index, out (double X, double Y, double W, double H) m))
            {
                continue;
            }

            double minX = double.MaxValue, minY = double.MaxValue, maxX = double.MinValue, maxY = double.MinValue;
            for (int k = 0; k < 4; k++)
            {
                it.Inverse.Apply((k & 1) == 0 ? m.X : m.X + m.W, (k & 2) == 0 ? m.Y : m.Y + m.H, out double lx, out double ly);
                minX = Math.Min(minX, lx);
                minY = Math.Min(minY, ly);
                maxX = Math.Max(maxX, lx);
                maxY = Math.Max(maxY, ly);
            }

            it.MinX = minX;
            it.MinY = minY;
            it.MaxX = maxX;
            it.MaxY = maxY;
            _items[i] = it;
        }
    }

    // ---------------------------------------------------------------- queries

    /// <summary>The topmost element at a point of the content box (CSS px from its top-left), or false when no shape is there.</summary>
    public bool TryHit(double x, double y, out Node target) => TryHit(x, y, out target, out _);

    /// <summary>As above; <paramref name="cursor"/> is the <c>cursor</c> value of the element hit (null when none was declared).</summary>
    public bool TryHit(double x, double y, out Node target, out string? cursor) => TryHit(x, y, out target, out cursor, out _);

    internal bool TryHit(double x, double y, out Node target, out string? cursor, out bool isText)
    {
        target = default;
        cursor = null;
        isText = false;
        if (!IsValid)
        {
            return false;
        }

        for (int i = _items.Count - 1; i >= 0; i--)
        {
            Item it = _items[i];
            if (it.Events == Pe.None)
            {
                continue;
            }

            it.Inverse.Apply(x, y, out double lx, out double ly);
            if (Hits(in it, lx, ly) && ClipsAllow(it.Clip, x, y))
            {
                target = it.Target;
                cursor = it.Cursor;
                isText = it.Shape == ShapeText;
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// The bounding box of an element in content-box coordinates: the union of the fill boxes of its shapes (and those of its
    /// descendants), each carried through the transforms down to the root. False when the element draws nothing.
    /// </summary>
    public bool TryBounds(Node element, out double x, out double y, out double width, out double height)
    {
        x = y = width = height = 0;
        if (!IsValid || element.IsNull)
        {
            return false;
        }

        if (_measured is not null)
        {
            if (!_measured.TryGetValue(element.Index, out (double X, double Y, double W, double H) m))
            {
                return false;
            }

            (x, y, width, height) = (m.X, m.Y, m.W, m.H);
            return true;
        }

        double minX = double.MaxValue, minY = double.MaxValue, maxX = double.MinValue, maxY = double.MinValue;
        foreach (Item it in _items)
        {
            if (!it.Owners.Contains(element.Index))
            {
                continue;
            }

            for (int k = 0; k < 4; k++)
            {
                double cx = (k & 1) == 0 ? it.MinX : it.MaxX, cy = (k & 2) == 0 ? it.MinY : it.MaxY;
                it.Forward.Apply(cx, cy, out double px, out double py);
                minX = Math.Min(minX, px);
                minY = Math.Min(minY, py);
                maxX = Math.Max(maxX, px);
                maxY = Math.Max(maxY, py);
            }
        }

        if (minX > maxX)
        {
            return false;
        }

        x = minX;
        y = minY;
        width = maxX - minX;
        height = maxY - minY;
        return true;
    }

    private bool Hits(in Item it, double lx, double ly)
    {
        if (it.Events == Pe.BoundingBox)
        {
            return lx >= it.MinX && lx <= it.MaxX && ly >= it.MinY && ly <= it.MaxY;
        }

        bool vis = it.Visible;
        bool needFill = it.Events is Pe.VisiblePainted or Pe.VisibleFill or Pe.Visible or Pe.Painted or Pe.Fill or Pe.All;
        bool needStroke = it.Events is Pe.VisiblePainted or Pe.VisibleStroke or Pe.Visible or Pe.Painted or Pe.Stroke or Pe.All;
        bool visibleOnly = it.Events is Pe.VisiblePainted or Pe.VisibleFill or Pe.VisibleStroke or Pe.Visible;
        bool paintedOnly = it.Events is Pe.VisiblePainted or Pe.Painted;
        if (visibleOnly && !vis)
        {
            return false;
        }

        if (needFill && (!paintedOnly || it.FillPainted) && InFill(in it, lx, ly))
        {
            return true;
        }

        return needStroke && (!paintedOnly || it.StrokePainted) && it.StrokeWidth > 0 && InStroke(in it, lx, ly);
    }

    private bool InFill(in Item it, double x, double y)
    {
        if (x < it.MinX || x > it.MaxX || y < it.MinY || y > it.MaxY)
        {
            return false;
        }

        if (it.Shape is ShapeText or ShapeImage)
        {
            return true;
        }

        int winding = 0;
        bool odd = false;
        for (int s = it.SubStart; s < it.SubStart + it.SubCount; s++)
        {
            Sub sub = _subs[s];
            int n = sub.Count;
            if (n < 3)
            {
                continue;
            }

            for (int i = 0; i < n; i++)
            {
                int a = (sub.Start + i) * 2, b = (sub.Start + ((i + 1) % n)) * 2;
                double x1 = _pts[a], y1 = _pts[a + 1], x2 = _pts[b], y2 = _pts[b + 1];
                if (y1 <= y)
                {
                    if (y2 > y && Cross(x1, y1, x2, y2, x, y) > 0)
                    {
                        winding++;
                        odd = !odd;
                    }
                }
                else if (y2 <= y && Cross(x1, y1, x2, y2, x, y) < 0)
                {
                    winding--;
                    odd = !odd;
                }
            }
        }

        return it.EvenOdd ? odd : winding != 0;
    }

    private static double Cross(double x1, double y1, double x2, double y2, double px, double py) => ((x2 - x1) * (py - y1)) - ((px - x1) * (y2 - y1));

    // The stroke is the set of points within half the stroke width of the outline. Interior vertices and round caps are discs, a square
    // cap extends the end by half the width, a butt cap stops at the end; miter tips are not extended.
    private bool InStroke(in Item it, double x, double y)
    {
        if (it.Shape is ShapeText or ShapeImage)
        {
            return false;
        }

        double hw = it.StrokeWidth / 2, hw2 = hw * hw;
        if (x < it.MinX - hw || x > it.MaxX + hw || y < it.MinY - hw || y > it.MaxY + hw)
        {
            return false;
        }

        for (int s = it.SubStart; s < it.SubStart + it.SubCount; s++)
        {
            Sub sub = _subs[s];
            int n = sub.Count;
            int segs = sub.Closed ? n : n - 1;
            for (int i = 0; i < segs; i++)
            {
                int a = (sub.Start + i) * 2, b = (sub.Start + ((i + 1) % n)) * 2;
                double x1 = _pts[a], y1 = _pts[a + 1], x2 = _pts[b], y2 = _pts[b + 1];
                double dx = x2 - x1, dy = y2 - y1, len2 = (dx * dx) + (dy * dy);
                bool startCap = !sub.Closed && i == 0, endCap = !sub.Closed && i == segs - 1;
                if (len2 <= 0)
                {
                    if (((x - x1) * (x - x1)) + ((y - y1) * (y - y1)) <= hw2 && (!(startCap && endCap) || it.Cap != 0))
                    {
                        return true;
                    }

                    continue;
                }

                double t = (((x - x1) * dx) + ((y - y1) * dy)) / len2;
                double len = Math.Sqrt(len2);
                double extend = it.Cap == 2 ? hw / len : 0;
                double lo = startCap ? -extend : 0, hi = endCap ? 1 + extend : 1;
                if (t >= lo && t <= hi)
                {
                    double px = x1 + (t * dx), py = y1 + (t * dy);
                    if (((x - px) * (x - px)) + ((y - py) * (y - py)) <= hw2)
                    {
                        return true;
                    }
                }

                // Joins and round caps: a disc at the start of the segment unless it is a butt or square cap, and at its end likewise.
                bool startDisc = !startCap || it.Cap == 1, endDisc = !endCap || it.Cap == 1;
                if (startDisc && ((x - x1) * (x - x1)) + ((y - y1) * (y - y1)) <= hw2)
                {
                    return true;
                }

                if (endDisc && ((x - x2) * (x - x2)) + ((y - y2) * (y - y2)) <= hw2)
                {
                    return true;
                }
            }
        }

        return false;
    }

    // ---------------------------------------------------------------- the markup

    private struct XNode
    {
        public string Name;       // "#text" for character data
        public string? Text;
        public int Parent, FirstChild, LastChild, NextSibling;
        public string[]? Attrs;   // name, value, name, value ...
        public string? Style;
        public Node Dom;
    }

    private static XNode[] Parse(string s, out int count)
    {
        var list = new List<XNode>();
        var open = new List<int>();
        int i = 0, n = s.Length;
        while (i < n && list.Count < SvgHitScene.MaxItems * 2)
        {
            if (s[i] != '<')
            {
                int e = s.IndexOf('<', i);
                if (e < 0)
                {
                    e = n;
                }

                if (open.Count > 0)
                {
                    AddNode(list, open, new XNode { Name = "#text", Text = Unescape(s.AsSpan(i, e - i)) }, false);
                }

                i = e;
                continue;
            }

            if (i + 1 < n && (s[i + 1] == '!' || s[i + 1] == '?'))
            {
                int e = s.IndexOf('>', i);
                i = e < 0 ? n : e + 1;
                continue;
            }

            if (i + 1 < n && s[i + 1] == '/')
            {
                int e = s.IndexOf('>', i);
                i = e < 0 ? n : e + 1;
                if (open.Count > 0)
                {
                    open.RemoveAt(open.Count - 1);
                }

                continue;
            }

            i++;
            int ns = i;
            while (i < n && !char.IsWhiteSpace(s[i]) && s[i] != '/' && s[i] != '>')
            {
                i++;
            }

            var node = new XNode { Name = s.Substring(ns, i - ns) };
            var attrs = new List<string>();
            bool selfClose = false;
            while (i < n)
            {
                while (i < n && char.IsWhiteSpace(s[i]))
                {
                    i++;
                }

                if (i >= n)
                {
                    break;
                }

                if (s[i] == '>')
                {
                    i++;
                    break;
                }

                if (s[i] == '/')
                {
                    selfClose = true;
                    i++;
                    continue;
                }

                int an = i;
                while (i < n && !char.IsWhiteSpace(s[i]) && s[i] != '=' && s[i] != '>' && s[i] != '/')
                {
                    i++;
                }

                string name = s.Substring(an, i - an);
                string value = string.Empty;
                if (i < n && s[i] == '=')
                {
                    i++;
                    if (i < n && (s[i] == '"' || s[i] == '\''))
                    {
                        char q = s[i++];
                        int vs = i;
                        int ve = s.IndexOf(q, i);
                        if (ve < 0)
                        {
                            ve = n;
                        }

                        value = Unescape(s.AsSpan(vs, ve - vs));
                        i = Math.Min(n, ve + 1);
                    }
                }

                if (name.Length > 0)
                {
                    if (string.Equals(name, "style", StringComparison.Ordinal))
                    {
                        node.Style = value;
                    }

                    attrs.Add(name);
                    attrs.Add(value);
                }
            }

            node.Attrs = [.. attrs];
            AddNode(list, open, node, !selfClose);
        }

        count = list.Count;
        return [.. list];
    }

    private static void AddNode(List<XNode> list, List<int> open, XNode node, bool push)
    {
        int parent = open.Count > 0 ? open[^1] : -1;
        node.Parent = parent;
        node.FirstChild = node.LastChild = node.NextSibling = -1;
        int idx = list.Count;
        list.Add(node);
        if (parent >= 0)
        {
            XNode p = list[parent];
            if (p.FirstChild < 0)
            {
                p.FirstChild = idx;
            }
            else
            {
                XNode last = list[p.LastChild];
                last.NextSibling = idx;
                list[p.LastChild] = last;
            }

            p.LastChild = idx;
            list[parent] = p;
        }

        if (push)
        {
            open.Add(idx);
        }
    }

    private static string Unescape(ReadOnlySpan<char> t)
    {
        if (t.IndexOf('&') < 0)
        {
            return t.ToString();
        }

        string s = t.ToString();
        return s.Replace("&lt;", "<", StringComparison.Ordinal).Replace("&gt;", ">", StringComparison.Ordinal).Replace("&quot;", "\"", StringComparison.Ordinal)
            .Replace("&apos;", "'", StringComparison.Ordinal).Replace("&#10;", "\n", StringComparison.Ordinal).Replace("&#13;", "\r", StringComparison.Ordinal)
            .Replace("&#9;", "\t", StringComparison.Ordinal).Replace("&amp;", "&", StringComparison.Ordinal);
    }

    // Matches the markup's elements to the DOM's elements in document order. The serializer writes one injected <defs> (a shape clip-path
    // lowered to a <clipPath>) in front of an element; those have no DOM node and are skipped with their contents.
    private bool MapDom(Node root)
    {
        var dom = new List<Node>();
        Node n = root;
        while (true)
        {
            if (n.Kind == NodeKind.Element)
            {
                dom.Add(n);
                if (!n.FirstChild.IsNull)
                {
                    n = n.FirstChild;
                    continue;
                }
            }

            while (true)
            {
                if (n.Index == root.Index)
                {
                    goto done;
                }

                Node next = n.NextSibling;
                if (!next.IsNull)
                {
                    n = next;
                    break;
                }

                n = n.Parent;
                if (n.Index == root.Index)
                {
                    goto done;
                }
            }
        }

    done:
        int k = 0;
        for (int i = 0; i < _count; i++)
        {
            if (_nodes[i].Name == "#text")
            {
                continue;
            }

            if (IsInjected(i))
            {
                _nodes[i].Dom = default;
                continue;
            }

            if (k >= dom.Count || !string.Equals(dom[k].LocalName, _nodes[i].Name, StringComparison.Ordinal))
            {
                return false;
            }

            _nodes[i].Dom = dom[k++];
        }

        for (int i = 0; i < _count; i++)
        {
            if (_nodes[i].Name != "#text" && Attr(i, "id") is { Length: > 0 } id)
            {
                _ids.TryAdd(id, i);
            }
        }

        return k == dom.Count;
    }

    private bool IsInjected(int i)
    {
        for (int a = i; a >= 0; a = _nodes[a].Parent)
        {
            if (_nodes[a].Name == "defs" && Attr(a, HtmlFrontEnd.SvgCopyMarker) is not null)
            {
                return true;
            }

            if (_nodes[a].Name == "defs" && _nodes[a].FirstChild is int c && c >= 0 && _nodes[c].Name == "clipPath" && Attr(c, "id") is { } id && id.StartsWith("or-shape-clip-", StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private string? Attr(int i, string name)
    {
        string[]? a = _nodes[i].Attrs;
        if (a is null)
        {
            return null;
        }

        for (int k = 0; k < a.Length; k += 2)
        {
            if (string.Equals(a[k], name, StringComparison.Ordinal))
            {
                return a[k + 1];
            }
        }

        return null;
    }

    // The value of a property: the last declaration in the style attribute, else the presentation attribute of the same name.
    private string? Prop(int i, string name)
    {
        string? st = _nodes[i].Style;
        if (st is not null)
        {
            string? found = null;
            int start = 0, depth = 0;
            for (int k = 0; k <= st.Length; k++)
            {
                char c = k < st.Length ? st[k] : ';';
                if (c == '(')
                {
                    depth++;
                }
                else if (c == ')' && depth > 0)
                {
                    depth--;
                }
                else if (c == ';' && depth == 0)
                {
                    ReadOnlySpan<char> d = st.AsSpan(start, k - start);
                    int colon = d.IndexOf(':');
                    if (colon > 0 && d[..colon].Trim().Equals(name, StringComparison.OrdinalIgnoreCase))
                    {
                        ReadOnlySpan<char> v = d[(colon + 1)..].Trim();
                        int imp = v.IndexOf("!important", StringComparison.OrdinalIgnoreCase);
                        found = (imp >= 0 ? v[..imp].Trim() : v).ToString();
                    }

                    start = k + 1;
                }
            }

            if (found is not null)
            {
                return found;
            }
        }

        return Attr(i, name);
    }

    // ---------------------------------------------------------------- items

    private enum Pe : byte { VisiblePainted, VisibleFill, VisibleStroke, Visible, Painted, Fill, Stroke, All, None, BoundingBox }

    private struct Props
    {
        public Pe Events;
        public bool Visible, FillPainted, StrokePainted, EvenOdd;
        public byte Cap;
        public double StrokeWidth, FontSize, FontWeight;
        public byte Anchor; // 0 start, 1 middle, 2 end
        public bool Italic;
        public string? Cursor, FontFamily;
        public int Clip;    // the innermost clip-path reference in effect, -1 for none
    }

    private struct Sub
    {
        public int Start, Count;
        public bool Closed;
    }

    private struct Item
    {
        public Node Target;
        public byte Shape;
        public Pe Events;
        public bool Visible, FillPainted, StrokePainted, EvenOdd;
        public byte Cap;
        public double StrokeWidth;
        public string? Cursor;
        public int Clip;
        public int SubStart, SubCount;
        public double MinX, MinY, MaxX, MaxY;
        public M Forward, Inverse;
        public OwnerSet Owners;
    }

    // The element indices whose bounds an item counts toward: the element itself and its ancestors up to the root.
    private readonly struct OwnerSet
    {
        private readonly int[]? _ids;

        public OwnerSet(int[] ids) => _ids = ids;

        public bool Contains(int domIndex)
        {
            if (_ids is null)
            {
                return false;
            }

            foreach (int i in _ids)
            {
                if (i == domIndex)
                {
                    return true;
                }
            }

            return false;
        }
    }

    private struct Frame
    {
        public int El;
        public M Ctm;
        public Props Parent;
        public double VpW, VpH;
        public int UseDepth;
        public Node UseTarget;
    }

    /// <summary>Where a <c>foreignObject</c> sits: the transform from its user space (before its x and y) to the content box, and its viewport in that space.</summary>
    internal readonly record struct ForeignPlacement(M Ctm, double X, double Y, double Width, double Height, double ViewportWidth, double ViewportHeight);

    private Dictionary<int, ForeignPlacement>? _foreign;

    /// <summary>The placement of the <c>foreignObject</c> with the given document element index, once the scene is built.</summary>
    internal bool TryForeign(int domIndex, out ForeignPlacement placement)
    {
        placement = default;
        return _foreign is not null && _foreign.TryGetValue(domIndex, out placement);
    }

    private void BuildItems(double width, double height)
    {
        int root = 0;
        while (root < _count && _nodes[root].Name == "#text")
        {
            root++;
        }

        if (root >= _count || _nodes[root].Name != "svg")
        {
            return;
        }

        var props = new Props { Events = Pe.VisiblePainted, Visible = true, FillPainted = true, StrokePainted = false, StrokeWidth = 1, FontSize = 16, FontWeight = 400, Clip = -1 };
        var stack = new List<Frame>();
        stack.Add(new Frame { El = root, Ctm = M.Identity, Parent = props, VpW = width, VpH = height });
        // The root's own box is the content box (CSS sizes it); width and height attributes only supply the viewBox when none is given.
        while (stack.Count > 0 && _frames++ < MaxFrames && _items.Count < MaxItems)
        {
            Frame f = stack[^1];
            stack.RemoveAt(stack.Count - 1);
            Visit(in f, root, width, height, stack);
        }
    }

    private void Visit(in Frame f, int root, double rootW, double rootH, List<Frame> stack)
    {
        int el = f.El;
        string name = _nodes[el].Name;
        if (name == "#text")
        {
            return;
        }

        if (Prop(el, "display") is { } disp && disp.Trim().Equals("none", StringComparison.OrdinalIgnoreCase))
        {
            return;
        }

        Props p = ReadProps(el, f.Parent);
        M ctm = f.Ctm;
        double vpW = f.VpW, vpH = f.VpH;
        bool isUse = name == "use";
        if (name == "svg")
        {
            if (el == root)
            {
                RootViewBox(el, rootW, rootH, out M vb);
                ctm = ctm.Then(vb);
                (vpW, vpH) = ViewBoxSize(el, rootW, rootH);
            }
            else
            {
                double x = Len(Attr(el, "x"), f.VpW, 0), y = Len(Attr(el, "y"), f.VpH, 0);
                double w = Len(Attr(el, "width"), f.VpW, f.VpW), h = Len(Attr(el, "height"), f.VpH, f.VpH);
                ctm = ctm.Then(Transform(el)).Then(M.Translate(x, y)).Then(ViewBoxMap(el, w, h));
                (vpW, vpH) = ViewBoxSize(el, w, h);
            }
        }
        else if (!isUse)
        {
            ctm = ctm.Then(Transform(el));
        }
        else
        {
            ctm = ctm.Then(Transform(el)).Then(M.Translate(Len(Attr(el, "x"), f.VpW, 0), Len(Attr(el, "y"), f.VpH, 0)));
        }

        p.Clip = ClipOf(el, in ctm, p.Clip);

        Node target = f.UseTarget.IsNull ? _nodes[el].Dom : f.UseTarget;
        switch (name)
        {
            case "g":
            case "a":
            case "switch":
            case "svg":
                PushChildren(el, in ctm, in p, vpW, vpH, f, stack);
                return;
            case "use":
                if (f.UseDepth < MaxUseDepth && ResolveHref(el) is int t && t >= 0 && !IsAncestorOrSelf(t, el))
                {
                    var uf = new Frame
                    {
                        El = t,
                        Ctm = ctm,
                        Parent = p,
                        VpW = vpW,
                        VpH = vpH,
                        UseDepth = f.UseDepth + 1,
                        UseTarget = f.UseTarget.IsNull ? _nodes[el].Dom : f.UseTarget,
                    };
                    if (_nodes[t].Name is "symbol" or "svg")
                    {
                        // SVG 2 §5.6: a symbol or svg instance gets the use's width and height (default 100%) as its viewport.
                        double w = Len(Attr(el, "width"), vpW, vpW), h = Len(Attr(el, "height"), vpH, vpH);
                        uf.Ctm = ctm.Then(ViewBoxMap(t, w, h));
                        uf.VpW = w;
                        uf.VpH = h;
                        PushChildren(t, in uf.Ctm, in p, w, h, uf, stack);
                    }
                    else
                    {
                        stack.Add(uf);
                    }
                }

                return;
            case "rect":
                AddRect(el, target, in ctm, in p, vpW, vpH, f);
                return;
            case "circle":
            case "ellipse":
                AddEllipse(el, target, in ctm, in p, vpW, vpH, f);
                return;
            case "line":
            case "polyline":
            case "polygon":
            case "path":
                AddFlat(el, name, target, in ctm, in p, vpW, vpH, f);
                return;
            case "image":
                AddImage(el, target, in ctm, in p, vpW, vpH, f);
                return;
            case "foreignObject":
                // SVG 2 §13.5: the HTML inside is laid out by the page, not drawn from here; only where it goes is recorded. A foreignObject
                // reached through a use element has no layout box of its own.
                if (f.UseTarget.IsNull && !_nodes[el].Dom.IsNull)
                {
                    (_foreign ??= [])[_nodes[el].Dom.Index] = new ForeignPlacement(ctm, Len(Attr(el, "x"), vpW, 0), Len(Attr(el, "y"), vpH, 0), Math.Max(0, Len(Attr(el, "width"), vpW, 0)), Math.Max(0, Len(Attr(el, "height"), vpH, 0)), vpW, vpH);
                }

                return;
            case "text":
                AddText(el, target, in ctm, in p, vpW, vpH, f);
                return;
            default:
                return; // defs, symbol, clipPath, mask, marker, pattern, gradients, filter, style, title, desc and unknown elements draw nothing
        }
    }

    private bool IsAncestorOrSelf(int anc, int el)
    {
        for (int a = el; a >= 0; a = _nodes[a].Parent)
        {
            if (a == anc)
            {
                return true;
            }
        }

        return false;
    }

    private int ResolveHref(int el)
    {
        string? href = Attr(el, "href") ?? Attr(el, "xlink:href");
        if (href is null || href.Length < 2 || href[0] != '#')
        {
            return -1;
        }

        return _ids.TryGetValue(href.Substring(1), out int t) ? t : -1;
    }

    private void PushChildren(int el, in M ctm, in Props p, double vpW, double vpH, in Frame f, List<Frame> stack)
    {
        // Reverse, so the first child is taken first.
        int start = stack.Count;
        for (int c = _nodes[el].FirstChild; c >= 0; c = _nodes[c].NextSibling)
        {
            if (_nodes[c].Name == "#text")
            {
                continue;
            }

            stack.Add(new Frame { El = c, Ctm = ctm, Parent = p, VpW = vpW, VpH = vpH, UseDepth = f.UseDepth, UseTarget = f.UseTarget });
        }

        stack.Reverse(start, stack.Count - start);
    }

    private Props ReadProps(int el, Props parent)
    {
        Props p = parent;
        if (Prop(el, "pointer-events") is { } pe)
        {
            p.Events = pe.Trim().ToLowerInvariantAscii() switch
            {
                "bounding-box" => Pe.BoundingBox,
                "visiblepainted" or "auto" => Pe.VisiblePainted,
                "visiblefill" => Pe.VisibleFill,
                "visiblestroke" => Pe.VisibleStroke,
                "visible" => Pe.Visible,
                "painted" => Pe.Painted,
                "fill" => Pe.Fill,
                "stroke" => Pe.Stroke,
                "all" => Pe.All,
                "none" => Pe.None,
                _ => p.Events,
            };
        }

        if (Prop(el, "visibility") is { } vis)
        {
            string v = vis.Trim().ToLowerInvariantAscii();
            if (v == "visible")
            {
                p.Visible = true;
            }
            else if (v is "hidden" or "collapse")
            {
                p.Visible = false;
            }
        }

        if (Prop(el, "fill") is { } fill && fill.Trim().Length > 0)
        {
            p.FillPainted = !fill.Trim().Equals("none", StringComparison.OrdinalIgnoreCase);
        }

        if (Prop(el, "stroke") is { } stroke && stroke.Trim().Length > 0)
        {
            p.StrokePainted = !stroke.Trim().Equals("none", StringComparison.OrdinalIgnoreCase);
        }

        if (Prop(el, "stroke-width") is { } sw && TryLength(sw, 0, p.FontSize, out double w) && w >= 0)
        {
            p.StrokeWidth = w;
        }

        if (Prop(el, "fill-rule") is { } fr)
        {
            p.EvenOdd = fr.Trim().Equals("evenodd", StringComparison.OrdinalIgnoreCase);
        }

        if (Prop(el, "stroke-linecap") is { } cap)
        {
            string c = cap.Trim().ToLowerInvariantAscii();
            p.Cap = c == "round" ? (byte)1 : c == "square" ? (byte)2 : c == "butt" ? (byte)0 : p.Cap;
        }

        if (Prop(el, "font-size") is { } fs && TryLength(fs, p.FontSize, p.FontSize, out double fsz) && fsz > 0)
        {
            p.FontSize = fsz;
        }

        if (Prop(el, "cursor") is { } cur && cur.Trim().Length > 0)
        {
            p.Cursor = cur.Trim();
        }

        if (Prop(el, "font-family") is { } ff && ff.Trim().Length > 0)
        {
            p.FontFamily = ff;
        }

        if (Prop(el, "font-weight") is { } fw)
        {
            string wt = fw.Trim().ToLowerInvariantAscii();
            if (wt == "normal")
            {
                p.FontWeight = 400;
            }
            else if (wt == "bold")
            {
                p.FontWeight = 700;
            }
            else if (wt == "bolder")
            {
                p.FontWeight = p.FontWeight < 400 ? 400 : p.FontWeight < 600 ? 700 : 900;
            }
            else if (wt == "lighter")
            {
                p.FontWeight = p.FontWeight > 700 ? 700 : p.FontWeight > 500 ? 400 : 100;
            }
            else if (double.TryParse(wt, NumberStyles.Float, CultureInfo.InvariantCulture, out double wn) && wn >= 1 && wn <= 1000)
            {
                p.FontWeight = wn;
            }
        }

        if (Prop(el, "font-style") is { } fst)
        {
            string st = fst.Trim().ToLowerInvariantAscii();
            p.Italic = st.StartsWith("italic", StringComparison.Ordinal) || st.StartsWith("oblique", StringComparison.Ordinal) ? true : st == "normal" ? false : p.Italic;
        }

        if (Prop(el, "text-anchor") is { } ta)
        {
            string a = ta.Trim().ToLowerInvariantAscii();
            p.Anchor = a == "middle" ? (byte)1 : a == "end" ? (byte)2 : a == "start" ? (byte)0 : p.Anchor;
        }

        return p;
    }

    private M Transform(int el)
    {
        // The serializer writes a CSS transform as the attribute, so the attribute is the resolved one.
        string? t = Attr(el, "transform") ?? Prop(el, "transform");
        return t is null ? M.Identity : ParseTransform(t);
    }

    // SVG 2 §8.2 viewBox and preserveAspectRatio: the transform from viewBox coordinates into a w by h viewport at the origin.
    private M ViewBoxMap(int el, double w, double h)
    {
        if (!TryViewBox(el, out double vx, out double vy, out double vw, out double vh))
        {
            return M.Identity;
        }

        return MapBox(vx, vy, vw, vh, w, h, Attr(el, "preserveAspectRatio"));
    }

    private (double, double) ViewBoxSize(int el, double w, double h) => TryViewBox(el, out _, out _, out double vw, out double vh) ? (vw, vh) : (w, h);

    // The root: a viewBox, else the width and height attributes as a viewBox (the renderer scales the drawing to the box the same way).
    private void RootViewBox(int el, double w, double h, out M map)
    {
        if (TryViewBox(el, out double vx, out double vy, out double vw, out double vh))
        {
            map = MapBox(vx, vy, vw, vh, w, h, Attr(el, "preserveAspectRatio"));
            return;
        }

        if (TryLength(Attr(el, "width"), 0, 16, out double ow) && TryLength(Attr(el, "height"), 0, 16, out double oh) && ow > 0 && oh > 0
            && Attr(el, "width")!.IndexOf('%', StringComparison.Ordinal) < 0 && Attr(el, "height")!.IndexOf('%', StringComparison.Ordinal) < 0)
        {
            map = MapBox(0, 0, ow, oh, w, h, Attr(el, "preserveAspectRatio"));
            return;
        }

        // One user unit is a CSS pixel, which a zoomed svg shows as zoom device pixels.
        map = _userScale == 1 ? M.Identity : new M(_userScale, 0, 0, _userScale, 0, 0);
    }

    private double _userScale = 1;

    private bool TryViewBox(int el, out double x, out double y, out double w, out double h)
    {
        x = y = w = h = 0;
        string? vb = Attr(el, "viewBox");
        if (vb is null)
        {
            return false;
        }

        var v = new List<double>(4);
        ParseNumberList(vb, v);
        if (v.Count != 4 || !(v[2] > 0) || !(v[3] > 0))
        {
            return false;
        }

        x = v[0];
        y = v[1];
        w = v[2];
        h = v[3];
        return true;
    }

    private static M MapBox(double vx, double vy, double vw, double vh, double w, double h, string? par)
    {
        double sx = w / vw, sy = h / vh;
        string[] parts = (par ?? string.Empty).Split(' ', StringSplitOptions.RemoveEmptyEntries);
        int at = parts.Length > 0 && parts[0] == "defer" ? 1 : 0;
        string align = parts.Length > at ? parts[at] : "xMidYMid";
        bool slice = parts.Length > at + 1 && parts[at + 1] == "slice";
        if (align == "none")
        {
            return new M(sx, 0, 0, sy, -vx * sx, -vy * sy);
        }

        double s = slice ? Math.Max(sx, sy) : Math.Min(sx, sy);
        double ex = w - (vw * s), ey = h - (vh * s);
        double ox = align.Contains("xMid", StringComparison.Ordinal) ? ex / 2 : align.Contains("xMax", StringComparison.Ordinal) ? ex : 0;
        double oy = align.Contains("YMid", StringComparison.Ordinal) ? ey / 2 : align.Contains("YMax", StringComparison.Ordinal) ? ey : 0;
        return new M(s, 0, 0, s, ox - (vx * s), oy - (vy * s));
    }

    // ---------------------------------------------------------------- clip-path

    // CSS Masking 1 §3 ("Clipping does affect hit testing"): a point outside the clip path hits nothing of the clipped element. Masks do
    // not (§3, "Masking does not affect hit testing"), so mask is not read at all.
    private struct ClipRef
    {
        public int Parent;      // the clip reference of an ancestor that also clips, or -1
        public int ClipEl;      // the clipPath element, or -1 when the reference is to nothing (an element that clips everything)
        public int RefEl;       // the referencing element, whose bounding box objectBoundingBox units use
        public M Ctm;           // the user space of the referencing element
        public bool BoxDone, BoxValid;
        public double Bx, By, Bw, Bh;
    }

    private sealed class ClipDef
    {
        public List<Item> Shapes = [];
        public bool BoundingBox;
        public M Own;
        public int Own2 = -1;   // a clip-path on the clipPath itself, as a reference index
    }

    // Returns the clip reference in effect for an element: its own clip-path if it has one, else what its parent had.
    private int ClipOf(int el, in M ctm, int inherited)
    {
        string? cp = Prop(el, "clip-path");
        if (cp is null || _clipRefs.Count > 4096)
        {
            return inherited;
        }

        string v = cp.Trim();
        if (v.Length == 0 || v.Equals("none", StringComparison.OrdinalIgnoreCase))
        {
            return inherited;
        }

        if (!TryUrlRef(v, out int target))
        {
            return inherited;       // a basic shape the serializer could not lower, or an unknown form: not applied
        }

        _clipRefs.Add(new ClipRef { Parent = inherited, ClipEl = target >= 0 && _nodes[target].Name == "clipPath" ? target : -1, RefEl = _nodes[el].Dom.IsNull ? -1 : _nodes[el].Dom.Index, Ctm = ctm });
        return _clipRefs.Count - 1;
    }

    /// <summary>A scene of <c>clipPath</c> elements alone, for the boxes of the page that reference them.</summary>
    internal static SvgHitScene ForClips(string markup)
    {
        var s = new SvgHitScene(markup, null, -1);
        for (int i = 0; i < s._count; i++)
        {
            if (s._nodes[i].Name != "#text" && s.Attr(i, "id") is { Length: > 0 } id)
            {
                s._ids.TryAdd(id, i);
            }
        }

        return s;
    }

    /// <summary>Whether a point is inside the clip path <paramref name="id"/> of a box, both measured from the box's corner in the clip path's user units.</summary>
    internal bool ClipContains(string id, double x, double y, double width, double height)
    {
        if (!_ids.TryGetValue(id, out int target) || _nodes[target].Name != "clipPath")
        {
            return true;
        }

        var box = new ClipRef { Parent = -1, ClipEl = target, RefEl = -1, Ctm = M.Identity, BoxDone = true, BoxValid = width > 0 && height > 0, Bw = width, Bh = height };
        return InClip(ref box, -1, x, y, 0);
    }

    private bool TryUrlRef(string v, out int target)
    {
        target = -1;
        if (!v.StartsWith("url(", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        int close = v.IndexOf(')', StringComparison.Ordinal);
        if (close < 0)
        {
            return false;
        }

        string inner = v.Substring(4, close - 4).Trim().Trim('"', '\'');
        if (inner.Length > 1 && inner[0] == '#' && _ids.TryGetValue(inner.Substring(1), out int t))
        {
            target = t;
        }

        return true;    // a reference to nothing clips everything (Masking 1 §3: an invalid reference is an error, the element is not rendered)
    }

    private bool ClipsAllow(int clip, double x, double y)
    {
        int guard = 0;
        while (clip >= 0 && guard++ < 64)
        {
            ClipRef r = _clipRefs[clip];
            if (!InClip(ref r, clip, x, y, 0))
            {
                return false;
            }

            clip = r.Parent;
        }

        return true;
    }

    private bool InClip(ref ClipRef r, int index, double x, double y, int depth)
    {
        if (r.ClipEl < 0 || depth > 8 || !r.Ctm.TryInvert(out M inv))
        {
            return false;
        }

        ClipDef def = DefOf(r.ClipEl);
        inv.Apply(x, y, out double ux, out double uy);
        if (def.BoundingBox)
        {
            if (!def.Own.TryInvert(out M own))
            {
                return false;
            }

            own.Apply(ux, uy, out ux, out uy);

            if (!r.BoxDone)
            {
                r.BoxValid = LocalBounds(r.RefEl, in r.Ctm, out r.Bx, out r.By, out r.Bw, out r.Bh) && r.Bw > 0 && r.Bh > 0;
                r.BoxDone = true;
                _clipRefs[index] = r;
            }

            if (!r.BoxValid)
            {
                return false;
            }

            ux = (ux - r.Bx) / r.Bw;
            uy = (uy - r.By) / r.Bh;
        }

        bool inside = false;
        foreach (Item shape in def.Shapes)
        {
            shape.Inverse.Apply(ux, uy, out double lx, out double ly);
            if (!shape.Inverse.IsSingular && InFill(in shape, lx, ly))
            {
                inside = true;
                break;
            }
        }

        if (!inside)
        {
            return false;
        }

        // A clip-path on the clipPath element intersects with it, in the user space of the element that references it.
        if (def.Own2 >= 0 && def.Own2 != index)
        {
            ClipRef own = _clipRefs[def.Own2];
            own.Ctm = r.Ctm;
            own.RefEl = r.RefEl;
            (own.BoxDone, own.BoxValid, own.Bx, own.By, own.Bw, own.Bh) = (r.BoxDone, r.BoxValid, r.Bx, r.By, r.Bw, r.Bh);
            return InClip(ref own, def.Own2, x, y, depth + 1);
        }

        return true;
    }

    // The bounding box of everything an element draws, in the user space given by <paramref name="space"/>.
    private bool LocalBounds(int refDom, in M space, out double x, out double y, out double w, out double h)
    {
        x = y = w = h = 0;
        if (refDom < 0 || !space.TryInvert(out M inv))
        {
            return false;
        }

        double minX = double.MaxValue, minY = double.MaxValue, maxX = double.MinValue, maxY = double.MinValue;
        foreach (Item it in _items)
        {
            if (!it.Owners.Contains(refDom))
            {
                continue;
            }

            for (int k = 0; k < 4; k++)
            {
                it.Forward.Apply((k & 1) == 0 ? it.MinX : it.MaxX, (k & 2) == 0 ? it.MinY : it.MaxY, out double px, out double py);
                inv.Apply(px, py, out double qx, out double qy);
                minX = Math.Min(minX, qx);
                minY = Math.Min(minY, qy);
                maxX = Math.Max(maxX, qx);
                maxY = Math.Max(maxY, qy);
            }
        }

        if (minX > maxX)
        {
            return false;
        }

        x = minX;
        y = minY;
        w = maxX - minX;
        h = maxY - minY;
        return true;
    }

    // The shapes of a clipPath element in its own user space: its transform, then each child's. Built once, when first used.
    private ClipDef DefOf(int clipEl)
    {
        if (_clipDefs.TryGetValue(clipEl, out ClipDef? done))
        {
            return done;
        }

        var def = new ClipDef { BoundingBox = string.Equals(Attr(clipEl, "clipPathUnits"), "objectBoundingBox", StringComparison.Ordinal) };
        _clipDefs[clipEl] = def;
        def.Own = Transform(clipEl);

        // The clip path's transform applies to the referencing element's user space, outside the bounding box units.
        M start = def.BoundingBox ? M.Identity : def.Own;
        string? own = Prop(clipEl, "clip-path");
        if (own is not null && TryUrlRef(own.Trim(), out int ot))
        {
            _clipRefs.Add(new ClipRef { Parent = -1, ClipEl = ot >= 0 && _nodes[ot].Name == "clipPath" && ot != clipEl ? ot : -1, RefEl = -1, Ctm = M.Identity });
            def.Own2 = _clipRefs.Count - 1;
        }

        List<Item> saved = _items;
        _items = def.Shapes;
        try
        {
            var props = new Props { Events = Pe.All, Visible = true, FillPainted = true, StrokeWidth = 0, FontSize = 16, FontWeight = 400, Clip = -1 };
            for (int c = _nodes[clipEl].FirstChild; c >= 0 && _frames++ < MaxFrames; c = _nodes[c].NextSibling)
            {
                AddClipChild(c, in start, in props, 0);
            }
        }
        finally
        {
            _items = saved;
        }

        return def;
    }

    private void AddClipChild(int c, in M parent, in Props inherited, int depth)
    {
        string name = _nodes[c].Name;
        if (name == "#text" || depth > 2 || (Prop(c, "display") is { } d && d.Trim().Equals("none", StringComparison.OrdinalIgnoreCase)))
        {
            return;
        }

        Props p = ReadProps(c, inherited);
        p.Clip = -1;
        if (!p.Visible)
        {
            return;
        }

        M ctm = parent.Then(Transform(c));
        var f = new Frame { El = c, Ctm = ctm, VpW = Width, VpH = Height };
        // A clip's shapes count by their fill whatever the paint is (Masking 1 §3.1), the rule is clip-rule.
        p.FillPainted = true;
        p.EvenOdd = Prop(c, "clip-rule") is { } cr ? cr.Trim().Equals("evenodd", StringComparison.OrdinalIgnoreCase) : inherited.EvenOdd;
        switch (name)
        {
            case "rect":
                AddRect(c, _nodes[c].Dom, in ctm, in p, Width, Height, f);
                break;
            case "circle":
            case "ellipse":
                AddEllipse(c, _nodes[c].Dom, in ctm, in p, Width, Height, f);
                break;
            case "line":
            case "polyline":
            case "polygon":
            case "path":
                AddFlat(c, name, _nodes[c].Dom, in ctm, in p, Width, Height, f);
                break;
            case "text":
                AddText(c, _nodes[c].Dom, in ctm, in p, Width, Height, f);
                break;
            case "use":
                if (ResolveHref(c) is int t && t >= 0 && _nodes[t].Name != "g" && !IsAncestorOrSelf(t, c))
                {
                    M um = ctm.Then(M.Translate(Len(Attr(c, "x"), Width, 0), Len(Attr(c, "y"), Height, 0)));
                    AddClipChild(t, in um, in p, depth + 1);
                }

                break;
        }
    }

    // ---------------------------------------------------------------- shapes

    private Item NewItem(Node target, byte shape, in M ctm, in Props p, in Frame f, int el)
    {
        var owners = new List<int>();
        if (!_nodes[el].Dom.IsNull)
        {
            for (int a = el; a >= 0; a = _nodes[a].Parent)
            {
                if (!_nodes[a].Dom.IsNull)
                {
                    owners.Add(_nodes[a].Dom.Index);
                }
            }
        }

        if (!f.UseTarget.IsNull)
        {
            owners.Add(f.UseTarget.Index);
            for (Node a = f.UseTarget.Parent; !a.IsNull && a.Kind == NodeKind.Element; a = a.Parent)
            {
                owners.Add(a.Index);
            }
        }

        M inv = ctm.TryInvert(out M r) ? r : M.Identity;
        return new Item
        {
            Target = target,
            Shape = shape,
            Events = p.Events,
            Visible = p.Visible,
            FillPainted = p.FillPainted,
            StrokePainted = p.StrokePainted,
            EvenOdd = p.EvenOdd,
            Cap = p.Cap,
            StrokeWidth = p.StrokeWidth,
            Cursor = p.Cursor,
            Clip = p.Clip,
            Forward = ctm,
            Inverse = ctm.TryInvert(out _) ? inv : M.Singular,
            SubStart = _subs.Count,
            Owners = new OwnerSet([.. owners]),
        };
    }

    private void Commit(Item it, int subStart)
    {
        it.SubCount = _subs.Count - subStart;
        if (it.Inverse.IsSingular)
        {
            return;
        }

        if (it.Shape is ShapeFlat or ShapeRect)
        {
            double minX = double.MaxValue, minY = double.MaxValue, maxX = double.MinValue, maxY = double.MinValue;
            for (int s = it.SubStart; s < it.SubStart + it.SubCount; s++)
            {
                for (int k = 0; k < _subs[s].Count; k++)
                {
                    int a = (_subs[s].Start + k) * 2;
                    minX = Math.Min(minX, _pts[a]);
                    maxX = Math.Max(maxX, _pts[a]);
                    minY = Math.Min(minY, _pts[a + 1]);
                    maxY = Math.Max(maxY, _pts[a + 1]);
                }
            }

            if (minX > maxX)
            {
                return;
            }

            it.MinX = minX;
            it.MinY = minY;
            it.MaxX = maxX;
            it.MaxY = maxY;
        }

        _items.Add(it);
    }

    private void AddPoly(ReadOnlySpan<double> xy, bool closed)
    {
        _subs.Add(new Sub { Start = _pts.Count / 2, Count = xy.Length / 2, Closed = closed });
        for (int i = 0; i < xy.Length; i++)
        {
            _pts.Add(xy[i]);
        }
    }

    private void AddRect(int el, Node target, in M ctm, in Props p, double vpW, double vpH, in Frame f)
    {
        double x = Len(Attr(el, "x"), vpW, 0), y = Len(Attr(el, "y"), vpH, 0), w = Len(Attr(el, "width"), vpW, 0), h = Len(Attr(el, "height"), vpH, 0);
        if (!(w > 0) || !(h > 0))
        {
            return;
        }

        double rx = Len(Attr(el, "rx"), vpW, -1), ry = Len(Attr(el, "ry"), vpH, -1);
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
        Item it = NewItem(target, ShapeRect, in ctm, in p, in f, el);
        int sub = _subs.Count;
        if (rx <= 0 || ry <= 0)
        {
            AddPoly([x, y, x + w, y, x + w, y + h, x, y + h], true);
        }
        else
        {
            var pts = new List<double>();
            Corner(pts, x + w - rx, y + ry, rx, ry, -90);
            Corner(pts, x + w - rx, y + h - ry, rx, ry, 0);
            Corner(pts, x + rx, y + h - ry, rx, ry, 90);
            Corner(pts, x + rx, y + ry, rx, ry, 180);
            AddPoly([.. pts], true);
        }

        Commit(it, sub);
    }

    private static void Corner(List<double> pts, double cx, double cy, double rx, double ry, double startDeg)
    {
        for (int i = 0; i <= RoundSteps; i++)
        {
            double a = (startDeg + (90.0 * i / RoundSteps)) * Math.PI / 180;
            pts.Add(cx + (rx * Math.Cos(a)));
            pts.Add(cy + (ry * Math.Sin(a)));
        }
    }

    private void AddEllipse(int el, Node target, in M ctm, in Props p, double vpW, double vpH, in Frame f)
    {
        double cx = Len(Attr(el, "cx"), vpW, 0), cy = Len(Attr(el, "cy"), vpH, 0), rx, ry;
        if (_nodes[el].Name == "circle")
        {
            rx = ry = Len(Attr(el, "r"), Math.Sqrt(((vpW * vpW) + (vpH * vpH)) / 2), 0);
        }
        else
        {
            rx = Len(Attr(el, "rx"), vpW, -1);
            ry = Len(Attr(el, "ry"), vpH, -1);
            if (rx < 0)
            {
                rx = ry;
            }

            if (ry < 0)
            {
                ry = rx;
            }
        }

        if (!(rx > 0) || !(ry > 0))
        {
            return;
        }

        Item it = NewItem(target, ShapeFlat, in ctm, in p, in f, el);
        int sub = _subs.Count;
        const int N = 96;
        var pts = new double[N * 2];
        for (int i = 0; i < N; i++)
        {
            double a = 2 * Math.PI * i / N;
            pts[i * 2] = cx + (rx * Math.Cos(a));
            pts[(i * 2) + 1] = cy + (ry * Math.Sin(a));
        }

        AddPoly(pts, true);
        Commit(it, sub);
    }

    private void AddFlat(int el, string name, Node target, in M ctm, in Props p, double vpW, double vpH, in Frame f)
    {
        Item it = NewItem(target, ShapeFlat, in ctm, in p, in f, el);
        int sub = _subs.Count;
        switch (name)
        {
            case "line":
                AddPoly([Len(Attr(el, "x1"), vpW, 0), Len(Attr(el, "y1"), vpH, 0), Len(Attr(el, "x2"), vpW, 0), Len(Attr(el, "y2"), vpH, 0)], false);
                break;
            case "polyline":
            case "polygon":
                {
                    string? pts = Attr(el, "points");
                    if (pts is null)
                    {
                        return;
                    }

                    var v = new List<double>();
                    ParseNumberList(pts, v);
                    if (v.Count % 2 == 1)
                    {
                        v.RemoveAt(v.Count - 1);
                    }

                    if (v.Count >= 4)
                    {
                        AddPoly([.. v], name == "polygon");
                    }

                    break;
                }

            default:
                {
                    string? d = Attr(el, "d");
                    if (d is null)
                    {
                        return;
                    }

                    var buf = new PathBuffer();
                    PathDataParser.Parse(d, buf, 0, 0, out _);
                    Flatten(buf);
                    break;
                }
        }

        Commit(it, sub);
    }

    private void Flatten(PathBuffer buf)
    {
        ReadOnlySpan<byte> verbs = buf.Verbs;
        ReadOnlySpan<float> c = buf.Coords;
        var cur = new List<double>();
        int ci = 0;
        double x = 0, y = 0, sx = 0, sy = 0;
        void Flush(bool closed)
        {
            if (cur.Count >= 2)
            {
                AddPoly([.. cur], closed);
            }

            cur.Clear();
        }

        foreach (byte vb in verbs)
        {
            switch ((PathVerb)vb)
            {
                case PathVerb.Move:
                    Flush(false);
                    x = sx = c[ci++];
                    y = sy = c[ci++];
                    cur.Add(x);
                    cur.Add(y);
                    break;
                case PathVerb.Line:
                    x = c[ci++];
                    y = c[ci++];
                    cur.Add(x);
                    cur.Add(y);
                    break;
                case PathVerb.Quad:
                    {
                        double cx = c[ci++], cy = c[ci++], ex = c[ci++], ey = c[ci++];
                        for (int i = 1; i <= CurveSteps; i++)
                        {
                            double t = (double)i / CurveSteps, u = 1 - t;
                            cur.Add((u * u * x) + (2 * u * t * cx) + (t * t * ex));
                            cur.Add((u * u * y) + (2 * u * t * cy) + (t * t * ey));
                        }

                        x = ex;
                        y = ey;
                        break;
                    }

                case PathVerb.Cubic:
                    {
                        double c1x = c[ci++], c1y = c[ci++], c2x = c[ci++], c2y = c[ci++], ex = c[ci++], ey = c[ci++];
                        for (int i = 1; i <= CurveSteps; i++)
                        {
                            double t = (double)i / CurveSteps, u = 1 - t;
                            cur.Add((u * u * u * x) + (3 * u * u * t * c1x) + (3 * u * t * t * c2x) + (t * t * t * ex));
                            cur.Add((u * u * u * y) + (3 * u * u * t * c1y) + (3 * u * t * t * c2y) + (t * t * t * ey));
                        }

                        x = ex;
                        y = ey;
                        break;
                    }

                case PathVerb.Close:
                    Flush(true);
                    x = sx;
                    y = sy;
                    cur.Add(x);
                    cur.Add(y);
                    break;
            }
        }

        Flush(false);
    }

    private void AddImage(int el, Node target, in M ctm, in Props p, double vpW, double vpH, in Frame f)
    {
        double w = Len(Attr(el, "width"), vpW, 0), h = Len(Attr(el, "height"), vpH, 0);
        if (!(w > 0) || !(h > 0))
        {
            return;
        }

        Item it = NewItem(target, ShapeImage, in ctm, in p, in f, el);
        it.FillPainted = true;
        double x = Len(Attr(el, "x"), vpW, 0), y = Len(Attr(el, "y"), vpH, 0);
        it.MinX = x;
        it.MinY = y;
        it.MaxX = x + w;
        it.MaxY = y + h;
        it.SubCount = 0;
        if (!it.Inverse.IsSingular)
        {
            _items.Add(it);
        }
    }

    // Text: one box per run of characters between positioned chunks, from the font size (half an em per character, an em and a quarter
    // tall around the baseline), anchored by text-anchor. Each piece targets the nearest element, text or tspan.
    private void AddText(int el, Node target, in M ctm, in Props p, double vpW, double vpH, in Frame f)
    {
        var pieces = new List<(int El, Node Target, double Ascent, double Descent, double Width, byte Anchor, double X, double Y, bool NewChunk, Props P)>();
        double cx = FirstOf(Attr(el, "x"), vpW, 0), cy = FirstOf(Attr(el, "y"), vpH, 0);
        double dx0 = FirstOf(Attr(el, "dx"), vpW, 0, p.FontSize), dy0 = FirstOf(Attr(el, "dy"), vpH, 0, p.FontSize);
        cx += dx0;
        cy += dy0;
        var stack = new List<(int El, Props P)> { (el, p) };
        bool chunk = true;
        int visited = 0;
        var order = new List<(int El, Props P)>();
        // Pre-order walk over the text's content.
        while (stack.Count > 0 && visited++ < MaxFrames)
        {
            (int e, Props pp) = stack[^1];
            stack.RemoveAt(stack.Count - 1);
            order.Add((e, pp));
            int start = stack.Count;
            for (int c = _nodes[e].FirstChild; c >= 0; c = _nodes[c].NextSibling)
            {
                if (_nodes[c].Name == "#text")
                {
                    stack.Add((c, pp));
                }
                else if (_nodes[c].Name is "tspan" or "a" or "textPath")
                {
                    if (Prop(c, "display") is { } dd && dd.Trim().Equals("none", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    stack.Add((c, ReadProps(c, pp)));
                }
            }

            stack.Reverse(start, stack.Count - start);
        }

        foreach ((int e, Props pp) in order)
        {
            if (_nodes[e].Name == "#text")
            {
                string t = Collapse(_nodes[e].Text ?? string.Empty);
                if (t.Length == 0)
                {
                    continue;
                }

                int owner = _nodes[e].Parent;
                Node tn = f.UseTarget.IsNull ? _nodes[owner].Dom : f.UseTarget;
                double w = Measure(t, in pp, out double asc, out double desc);
                pieces.Add((owner, tn, asc, desc, w, pp.Anchor, cx, cy, chunk, pp));
                cx += w;
                chunk = false;
                continue;
            }

            if (e != el)
            {
                if (Attr(e, "x") is { } xs)
                {
                    cx = FirstOf(xs, vpW, cx);
                    chunk = true;
                }

                if (Attr(e, "y") is { } ys)
                {
                    cy = FirstOf(ys, vpH, cy);
                    chunk = true;
                }

                cx += FirstOf(Attr(e, "dx"), vpW, 0, pp.FontSize);
                cy += FirstOf(Attr(e, "dy"), vpH, 0, pp.FontSize);
            }
        }

        // Anchor each chunk: the run from its start to the next chunk moves left by none, half or all of its length.
        int i = 0;
        while (i < pieces.Count)
        {
            int j = i + 1;
            double total = pieces[i].Width;
            while (j < pieces.Count && !pieces[j].NewChunk)
            {
                total += pieces[j].Width;
                j++;
            }

            double shift = pieces[i].Anchor == 1 ? -total / 2 : pieces[i].Anchor == 2 ? -total : 0;
            for (int k = i; k < j; k++)
            {
                var pc = pieces[k];
                (int e, Node tn, double asc, double desc, double w, double x, double y, Props pp) = (pc.El, pc.Target, pc.Ascent, pc.Descent, pc.Width, pc.X, pc.Y, pc.P);
                Item it = NewItem(tn, ShapeText, in ctm, in pp, in f, e);
                it.FillPainted = pp.FillPainted;
                it.MinX = x + shift;
                it.MaxX = x + shift + w;
                it.MinY = y - asc;
                it.MaxY = y + desc;
                it.SubCount = 0;
                if (!it.Inverse.IsSingular && w > 0)
                {
                    _items.Add(it);
                }
            }

            i = j;
        }
    }

    // The advance of a run of text and the ascent and descent of its font. With the page's font provider the run is shaped like the page's
    // own text (CSS Fonts 4 matching, the generic families, fallback); without one it is estimated from the font size.
    private double Measure(string text, in Props p, out double ascent, out double descent)
    {
        if (_fonts is not null)
        {
            ComputedValues cv = ComputedValues.Initial;
            cv.FontFamily = FamilyList(p.FontFamily);
            cv.FontSize = p.FontSize;
            cv.FontWeight = p.FontWeight;
            cv.FontStyle = p.Italic ? FontStyleKind.Italic : FontStyleKind.Normal;
            ShapedText shaped = _fonts.Shape(text, in cv);
            FontMetricsInfo m = _fonts.GetMetrics(in cv);
            ascent = m.Ascent;
            descent = m.Descent;
            return shaped.Width;
        }

        ascent = p.FontSize * 0.95;
        descent = p.FontSize * 0.3;
        return text.Length * p.FontSize * 0.5;
    }

    // A font-family list as the cascade stores it: names split at top-level commas, quotes removed, generic keywords marked.
    private static FontFamilyList FamilyList(string? css)
    {
        if (string.IsNullOrWhiteSpace(css))
        {
            return FontFamilyList.Default;
        }

        var names = new List<string>();
        var generic = new List<bool>();
        foreach (string part in css.Split(','))
        {
            string n = part.Trim().Trim('"', '\'').Trim();
            if (n.Length == 0 || names.Count >= 16)
            {
                continue;
            }

            bool quoted = part.Trim().Length > 0 && part.Trim()[0] is '"' or '\'';
            names.Add(n);
            generic.Add(!quoted && FontFamilyName.GenericFromKeyword(n) != GenericFamily.None);
        }

        return names.Count == 0 ? FontFamilyList.Default : new FontFamilyList([.. names], [.. generic]);
    }

    private static string Collapse(string s)
    {
        var sb = new System.Text.StringBuilder(s.Length);
        bool space = false;
        foreach (char c in s)
        {
            if (c is ' ' or '\n' or '\t' or '\r')
            {
                space = true;
                continue;
            }

            if (space && sb.Length > 0)
            {
                sb.Append(' ');
            }

            space = false;
            sb.Append(c);
        }

        if (space && sb.Length > 0)
        {
            sb.Append(' ');
        }

        return sb.ToString();
    }

    // ---------------------------------------------------------------- numbers

    private static double FirstOf(string? list, double reference, double fallback, double fontSize = 16)
    {
        if (list is null)
        {
            return fallback;
        }

        ReadOnlySpan<char> s = list.AsSpan().TrimStart();
        int end = 0;
        while (end < s.Length && s[end] != ',' && !char.IsWhiteSpace(s[end]))
        {
            end++;
        }

        return TryLength(s[..end].ToString(), reference, fontSize, out double v) ? v : fallback;
    }

    private static double Len(string? s, double reference, double fallback) => TryLength(s, reference, 16, out double v) ? v : fallback;

    private static bool TryLength(string? s, double reference, double fontSize, out double v)
    {
        v = 0;
        if (string.IsNullOrWhiteSpace(s))
        {
            return false;
        }

        ReadOnlySpan<char> t = s.AsSpan().Trim();
        int e = 0;
        while (e < t.Length && (char.IsAsciiDigit(t[e]) || t[e] is '+' or '-' or '.' || ((t[e] is 'e' or 'E') && e + 1 < t.Length && (char.IsAsciiDigit(t[e + 1]) || t[e + 1] is '+' or '-'))))
        {
            e++;
        }

        if (e == 0 || !double.TryParse(t[..e], NumberStyles.Float, CultureInfo.InvariantCulture, out double n) || !double.IsFinite(n))
        {
            return false;
        }

        ReadOnlySpan<char> unit = t[e..].Trim();
        double scale;
        if (unit.IsEmpty || unit.Equals("px", StringComparison.OrdinalIgnoreCase))
        {
            scale = 1;
        }
        else if (unit.Equals("%", StringComparison.Ordinal))
        {
            scale = reference / 100;
        }
        else if (unit.Equals("pt", StringComparison.OrdinalIgnoreCase))
        {
            scale = 96.0 / 72;
        }
        else if (unit.Equals("pc", StringComparison.OrdinalIgnoreCase))
        {
            scale = 16;
        }
        else if (unit.Equals("in", StringComparison.OrdinalIgnoreCase))
        {
            scale = 96;
        }
        else if (unit.Equals("cm", StringComparison.OrdinalIgnoreCase))
        {
            scale = 96 / 2.54;
        }
        else if (unit.Equals("mm", StringComparison.OrdinalIgnoreCase))
        {
            scale = 96 / 25.4;
        }
        else if (unit.Equals("em", StringComparison.OrdinalIgnoreCase) || unit.Equals("rem", StringComparison.OrdinalIgnoreCase))
        {
            scale = fontSize;
        }
        else if (unit.Equals("ex", StringComparison.OrdinalIgnoreCase))
        {
            scale = fontSize / 2;
        }
        else
        {
            return false;
        }

        v = n * scale;
        return true;
    }

    private static void ParseNumberList(string s, List<double> into)
    {
        int i = 0;
        while (i < s.Length && into.Count < 1_000_000)
        {
            while (i < s.Length && (char.IsWhiteSpace(s[i]) || s[i] == ','))
            {
                i++;
            }

            int st = i;
            if (i < s.Length && s[i] is '+' or '-')
            {
                i++;
            }

            while (i < s.Length && (char.IsAsciiDigit(s[i]) || s[i] == '.' || (s[i] is 'e' or 'E' && i + 1 < s.Length && (char.IsAsciiDigit(s[i + 1]) || s[i + 1] is '+' or '-'))))
            {
                if (s[i] is 'e' or 'E')
                {
                    i++;
                    if (s[i] is '+' or '-')
                    {
                        i++;
                    }

                    continue;
                }

                i++;
            }

            if (i == st)
            {
                break;
            }

            if (!double.TryParse(s.AsSpan(st, i - st), NumberStyles.Float, CultureInfo.InvariantCulture, out double v))
            {
                break;
            }

            into.Add(v);
        }
    }

    // SVG 2 §8.5 / CSS Transforms 1 §6: a list of matrix, translate, scale, rotate, skew and their 3D forms flattened to the plane
    // (translate3d, scale3d, rotateZ, matrix3d; perspective and rotation about x or y have no 2D effect here and read as no transform).
    // A percentage is a fraction of the reference box in a translate and a scale factor in a scale (CSS Transforms 1 §12-13).
    // A syntax error makes the whole list identity.
    internal static M ParseTransform(string s, double refW = 0, double refH = 0)
    {
        M m = M.Identity;
        int i = 0, guard = 0;
        var args = new List<double>();
        while (i < s.Length && guard++ < 1000)
        {
            while (i < s.Length && (char.IsWhiteSpace(s[i]) || s[i] == ','))
            {
                i++;
            }

            int ns = i;
            while (i < s.Length && (char.IsAsciiLetterOrDigit(s[i]) || s[i] == '-'))
            {
                i++;
            }

            if (i == ns || i >= s.Length)
            {
                break;
            }

            string fn = s.Substring(ns, i - ns).ToLowerInvariantAscii();
            while (i < s.Length && char.IsWhiteSpace(s[i]))
            {
                i++;
            }

            if (i >= s.Length || s[i] != '(')
            {
                return M.Identity;
            }

            int close = s.IndexOf(')', i);
            if (close < 0)
            {
                return M.Identity;
            }

            args.Clear();
            string body = s.Substring(i + 1, close - i - 1);
            // A comma separates two arguments: one after the last makes the list invalid, as it does for the drawing.
            if (body.AsSpan().TrimEnd().EndsWith(","))
            {
                return M.Identity;
            }

            bool isTranslate = fn.StartsWith("translate", StringComparison.Ordinal), isScale = fn.StartsWith("scale", StringComparison.Ordinal);
            foreach (string part in body.Split([',', ' ', '\t', '\n', '\r'], StringSplitOptions.RemoveEmptyEntries))
            {
                // translateY and the second argument of translate and translate3d are heights; the others widths.
                bool vertical = fn is "translatey" || (isTranslate && args.Count == 1);
                if (!TryArg(part, isTranslate, isScale, vertical ? refH : refW, out double v))
                {
                    return M.Identity;
                }

                args.Add(v);
            }

            i = close + 1;
            M t;
            switch (fn)
            {
                case "matrix" when args.Count == 6:
                    t = new M(args[0], args[1], args[2], args[3], args[4], args[5]);
                    break;
                case "matrix3d" when args.Count == 16:
                    t = new M(args[0], args[1], args[4], args[5], args[12], args[13]);
                    break;
                case "translate" when args.Count is 1 or 2:
                    t = M.Translate(args[0], args.Count > 1 ? args[1] : 0);
                    break;
                case "translate3d" when args.Count == 3:
                    t = M.Translate(args[0], args[1]);
                    break;
                case "translatex" when args.Count == 1:
                    t = M.Translate(args[0], 0);
                    break;
                case "translatey" when args.Count == 1:
                    t = M.Translate(0, args[0]);
                    break;
                case "translatez" when args.Count == 1:
                case "perspective" when args.Count == 1:
                case "rotatex" when args.Count == 1:
                case "rotatey" when args.Count == 1:
                    t = M.Identity;
                    break;
                case "scale" when args.Count is 1 or 2:
                    t = new M(args[0], 0, 0, args.Count > 1 ? args[1] : args[0], 0, 0);
                    break;
                case "scale3d" when args.Count == 3:
                    t = new M(args[0], 0, 0, args[1], 0, 0);
                    break;
                case "scalex" when args.Count == 1:
                    t = new M(args[0], 0, 0, 1, 0, 0);
                    break;
                case "scaley" when args.Count == 1:
                    t = new M(1, 0, 0, args[0], 0, 0);
                    break;
                case "scalez" when args.Count == 1:
                    t = M.Identity;
                    break;
                case "rotate" when args.Count is 1 or 3:
                case "rotatez" when args.Count == 1:
                    {
                        double a = args[0] * Math.PI / 180, cs = Math.Cos(a), sn = Math.Sin(a);
                        t = new M(cs, sn, -sn, cs, 0, 0);
                        if (args.Count == 3)
                        {
                            t = M.Translate(args[1], args[2]).Then(t).Then(M.Translate(-args[1], -args[2]));
                        }

                        break;
                    }

                case "skewx" when args.Count == 1:
                    t = new M(1, 0, Math.Tan(args[0] * Math.PI / 180), 1, 0, 0);
                    break;
                case "skewy" when args.Count == 1:
                    t = new M(1, Math.Tan(args[0] * Math.PI / 180), 0, 1, 0, 0);
                    break;
                case "skew" when args.Count is 1 or 2:
                    t = new M(1, args.Count > 1 ? Math.Tan(args[1] * Math.PI / 180) : 0, Math.Tan(args[0] * Math.PI / 180), 1, 0, 0);
                    break;
                default:
                    return M.Identity;
            }

            m = m.Then(t);
        }

        return m;
    }

    // One argument: a number or length (px) as is; an angle in degrees (deg, rad, grad, turn); a percentage as a fraction of the reference
    // length in a translate or as a factor in a scale. Anything else is a syntax error.
    private static bool TryArg(string part, bool isTranslate, bool isScale, double reference, out double v)
    {
        v = 0;
        int e = part.Length;
        while (e > 0 && (char.IsAsciiLetter(part[e - 1]) || part[e - 1] == '%'))
        {
            e--;
        }

        if (e == 0 || !double.TryParse(part.AsSpan(0, e), NumberStyles.Float, CultureInfo.InvariantCulture, out v) || !double.IsFinite(v))
        {
            return false;
        }

        string unit = part.Substring(e).ToLowerInvariantAscii();
        switch (unit)
        {
            case "":
            case "px":
            case "deg":
                return true;
            case "%":
                if (isTranslate)
                {
                    v = v * reference / 100;
                    return true;
                }

                if (isScale)
                {
                    v /= 100;
                    return true;
                }

                return false;
            case "rad":
                v *= 180 / Math.PI;
                return true;
            case "grad":
                v *= 0.9;
                return true;
            case "turn":
                v *= 360;
                return true;
            default:
                return false;
        }
    }

    /// <summary>An affine matrix: x' = a x + c y + e, y' = b x + d y + f.</summary>
    internal readonly struct M
    {
        public static readonly M Identity = new(1, 0, 0, 1, 0, 0);
        public static readonly M Singular = new(0, 0, 0, 0, 0, 0);

        public readonly double A, B, C, D, E, F;

        public M(double a, double b, double c, double d, double e, double f)
        {
            A = a;
            B = b;
            C = c;
            D = d;
            E = e;
            F = f;
        }

        public bool IsSingular => A == 0 && B == 0 && C == 0 && D == 0;

        public static M Translate(double x, double y) => new(1, 0, 0, 1, x, y);

        /// <summary>This transform applied first, then <paramref name="inner"/>'s coordinates are nested in it: this × inner.</summary>
        public M Then(in M inner) => new(
            (A * inner.A) + (C * inner.B),
            (B * inner.A) + (D * inner.B),
            (A * inner.C) + (C * inner.D),
            (B * inner.C) + (D * inner.D),
            (A * inner.E) + (C * inner.F) + E,
            (B * inner.E) + (D * inner.F) + F);

        public void Apply(double x, double y, out double ox, out double oy)
        {
            ox = (A * x) + (C * y) + E;
            oy = (B * x) + (D * y) + F;
        }

        public bool TryInvert(out M inverse)
        {
            double det = (A * D) - (B * C);
            if (!(Math.Abs(det) > 1e-12) || !double.IsFinite(det))
            {
                inverse = Singular;
                return false;
            }

            double ia = D / det, ib = -B / det, ic = -C / det, id = A / det;
            inverse = new M(ia, ib, ic, id, -((ia * E) + (ic * F)), -((ib * E) + (id * F)));
            return true;
        }
    }
}

internal static class SvgHitStrings
{
    // ASCII-only lower-casing, independent of the culture.
    public static string ToLowerInvariantAscii(this string s)
    {
        foreach (char c in s)
        {
            if (c is >= 'A' and <= 'Z')
            {
                return string.Create(s.Length, s, static (span, src) =>
                {
                    for (int i = 0; i < span.Length; i++)
                    {
                        char ch = src[i];
                        span[i] = ch is >= 'A' and <= 'Z' ? (char)(ch + 32) : ch;
                    }
                });
            }
        }

        return s;
    }
}
