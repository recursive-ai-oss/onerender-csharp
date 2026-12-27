using OneRender.Painting;
using OneRender.Style;
using OneRender.Tree;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Css;
using RecursiveAI.OneHtml.Mutation;

namespace OneRender.Interaction;

// Custom highlights (CSS Custom Highlight API 1): the host owns the registry and says what is in it; the page turns the ranges into stretches of
// the current document for the painter, again after each edit.
public sealed partial class InteractivePage
{
    private const int MaxHighlights = 1024;
    private const int MaxHighlightRanges = 100_000;

    // A boundary pair held across edits: by the mutable document's nodes when the page follows one.
    private readonly record struct HeldRange(MutableNode MutableStart, Node Start, int StartOffset, MutableNode MutableEnd, Node End, int EndOffset);

    private (string Name, int Priority, HeldRange[] Ranges)[] _customHighlights = [];
    private Document? _highlightDocument;
    private OneHtmlSource? _highlightSource;

    /// <summary>
    /// Sets the page's custom highlights, in the order they were registered, replacing those set before; an empty list removes them. Text and
    /// images the ranges cover are painted with the <c>::highlight(name)</c> style of the elements that hold them (CSS Custom Highlight API 1
    /// section 4), below the selection. The page follows its ranges through later edits of the document only as far as their nodes: a host whose
    /// ranges are live sets them again when their offsets change.
    /// </summary>
    /// <param name="highlights">At most 1024 highlights with 100000 ranges between them; the rest is not painted.</param>
    /// <exception cref="ArgumentNullException">The list, a highlight, its name or its ranges are null.</exception>
    /// <remarks>Not thread-safe: call it on the thread that owns the page. The host paints again afterwards.</remarks>
    public void SetCustomHighlights(IReadOnlyList<CustomHighlight> highlights)
    {
        ArgumentNullException.ThrowIfNull(highlights);
        FlushPending();
        var held = new List<(string, int, HeldRange[])>();
        int left = MaxHighlightRanges;
        for (int i = 0; i < highlights.Count && held.Count < MaxHighlights; i++)
        {
            CustomHighlight h = highlights[i];
            ArgumentNullException.ThrowIfNull(h, nameof(highlights));
            ArgumentNullException.ThrowIfNull(h.Name, nameof(highlights));
            ArgumentNullException.ThrowIfNull(h.Ranges, nameof(highlights));
            if (h.Name.Length == 0 || h.Name.StartsWith("::", StringComparison.Ordinal))
            {
                continue;
            }

            var ranges = new HeldRange[Math.Min(h.Ranges.Count, left)];
            int n = 0;
            for (int k = 0; k < ranges.Length; k++)
            {
                HighlightRange r = h.Ranges[k];
                if (r.StartContainer.IsNull || r.EndContainer.IsNull || r.StartOffset < 0 || r.EndOffset < 0)
                {
                    continue;
                }

                ranges[n++] = new HeldRange(Held(r.StartContainer), r.StartContainer, r.StartOffset, Held(r.EndContainer), r.EndContainer, r.EndOffset);
            }

            left -= n;
            Array.Resize(ref ranges, n);
            held.Add((h.Name, h.Priority, ranges));
        }

        if (held.Count == 0 && _customHighlights.Length == 0)
        {
            return;
        }

        // Paint order: by priority, and among equals by registration (the position in the list).
        var order = new int[held.Count];
        for (int i = 0; i < order.Length; i++)
        {
            order[i] = i;
        }

        Array.Sort(order, (a, b) => held[a].Item2 != held[b].Item2 ? held[a].Item2.CompareTo(held[b].Item2) : a.CompareTo(b));
        _customHighlights = new (string, int, HeldRange[])[order.Length];
        for (int i = 0; i < order.Length; i++)
        {
            _customHighlights[i] = held[order[i]];
        }

        BuildHighlightView();
        _highlightsChanged = true;
        _visualEvents++;
    }

    private MutableNode Held(Node n) => _mutable is not null && _snap is not null && ReferenceEquals(n.Document, _snap.Document) ? _snap.ToMutable(n) : default;

    // Set until the next repaint, which then paints in full: a patch only looks at what styles and layout touched.
    private bool _highlightsChanged;

    private void RefreshHighlightsAfterEdit()
    {
        if (_customHighlights.Length > 0 && !ReferenceEquals(_highlightDocument, _page.Document))
        {
            BuildHighlightView();
            _highlightsChanged = true;
        }
    }

    private void BuildHighlightView()
    {
        Document document = _page.Document;
        _highlightDocument = document;
        if (_customHighlights.Length == 0)
        {
            _page.Form.Highlights = null;
            return;
        }

        // Preorder ordinals of every tree of the document, the document's own first and then each shadow tree, one after another.
        var ordinal = new int[document.NodeCount];
        var after = new int[document.NodeCount];
        var tree = new int[document.NodeCount];
        Array.Fill(ordinal, -1);
        var roots = new Queue<Node>();
        roots.Enqueue(document.Root);
        int next = 0, trees = 0;
        while (roots.Count > 0)
        {
            Node root = roots.Dequeue();
            trees++;
            Node node = root;
            while (true)
            {
                ordinal[node.Index] = next++;
                tree[node.Index] = trees;
                if (node.IsElement && node.ShadowRoot is { IsNull: false } shadow)
                {
                    roots.Enqueue(shadow);
                }

                if (!node.FirstChild.IsNull)
                {
                    node = node.FirstChild;
                    continue;
                }

                while (true)
                {
                    after[node.Index] = next;
                    if (node.Equals(root) || !node.NextSibling.IsNull)
                    {
                        break;
                    }

                    node = node.Parent;
                }

                if (node.Equals(root))
                {
                    break;
                }

                node = node.NextSibling;
            }
        }

        var layers = new HighlightView.Interval[_customHighlights.Length][];
        var names = new string[_customHighlights.Length];
        var found = new List<HighlightView.Interval>();
        for (int i = 0; i < layers.Length; i++)
        {
            names[i] = _customHighlights[i].Name;
            found.Clear();
            foreach (HeldRange r in _customHighlights[i].Ranges)
            {
                Node start = Current(r.MutableStart, r.Start, document), end = Current(r.MutableEnd, r.End, document);
                if (start.IsNull || end.IsNull || ordinal[start.Index] < 0 || ordinal[end.Index] < 0 || tree[start.Index] != tree[end.Index])
                {
                    continue;
                }

                long from = PositionOf(start, r.StartOffset, ordinal, after), to = PositionOf(end, r.EndOffset, ordinal, after);
                if (to > from)
                {
                    found.Add(new HighlightView.Interval(from, to));
                }
            }

            found.Sort(static (a, b) => a.Start.CompareTo(b.Start));
            int kept = 0;
            for (int k = 0; k < found.Count; k++)
            {
                if (kept > 0 && found[k].Start <= found[kept - 1].End)
                {
                    found[kept - 1] = found[kept - 1] with { End = Math.Max(found[kept - 1].End, found[k].End) };
                }
                else
                {
                    found[kept++] = found[k];
                }
            }

            layers[i] = new HighlightView.Interval[kept];
            found.CopyTo(0, layers[i], 0, kept);
        }

        _page.Form.Highlights = new HighlightView
        {
            Layers = layers,
            Ordinal = ordinal,
            After = after,
            Style = (element, layer) => HighlightPaintOf(element, layer == HighlightView.Selection ? "::selection" : names[layer]),
        };
    }

    // The node in the current version of the document, or the null node when it is not there.
    private Node Current(MutableNode held, Node node, Document document)
    {
        if (!held.IsNull)
        {
            return _snap is null ? default : _snap.ToNode(held);
        }

        return ReferenceEquals(node.Document, document) ? node : default;
    }

    // A boundary point as a position: inside a text node, or before the child it names (after the node's last descendant when it names none).
    private static long PositionOf(Node node, int offset, int[] ordinal, int[] after)
    {
        if (node.Kind is NodeKind.Text or NodeKind.Comment or NodeKind.ProcessingInstruction)
        {
            return HighlightView.Position(ordinal[node.Index], offset);
        }

        Node child = node.FirstChild;
        for (int i = 0; i < offset && !child.IsNull; i++)
        {
            child = child.NextSibling;
        }

        return HighlightView.Position(child.IsNull ? after[node.Index] : ordinal[child.Index], 0);
    }

    // What a highlight pseudo-element's rules give an element, or null when they change nothing.
    private HighlightPaint? HighlightPaintOf(StyledNode element, string name)
    {
        Node node = InSnapshot(_page.Document.GetNode(element.SourceIndex));
        if (!node.IsElement)
        {
            return null;
        }

        ComputedStyle style = _live is not null ? _live.GetHighlightStyle(node, name) : _view.GetHighlightStyle(node, name);
        bool color = style.IsDeclared("color"), background = style.IsDeclared("background-color");
        bool decorated = style.IsDeclared("text-decoration-line"), shadowed = style.IsDeclared("text-shadow");
        if (!(color || background || decorated || shadowed))
        {
            return null;
        }

        _highlightSource ??= new OneHtmlSource();
        _highlightSource.Reset(style, false);
        StyleTable table = _page.Styled.Styles;
        var paint = new HighlightPaint
        {
            Values = table[table.Compute(style, 0, _highlightSource, element.Style, true, false, weak: true)],
            Decorated = decorated,
            DecorationColored = style.IsDeclared("text-decoration-color"),
            Shadowed = shadowed,
        };

        if (color && !(style.GetValue("color")?.Text.Trim().Equals("currentcolor", StringComparison.OrdinalIgnoreCase) ?? false))
        {
            ColorValue c = paint.Values.Color;
            paint.Color = new PaintColor(c.R, c.G, c.B, c.A);
        }

        if (background)
        {
            ColorValue b = paint.Values.BackgroundColor;
            paint.BackgroundIsCurrent = b.IsCurrentColor;
            paint.Background = b.IsCurrentColor ? default : new PaintColor(b.R, b.G, b.B, b.A);
        }

        return paint;
    }
}
