using OneRender.Layout;
using OneRender.Tree;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;

namespace OneRender.Interaction;

// CSSOM View §10.? Range.getClientRects() and Range.getBoundingClientRect(): the rectangles of the text a range covers and of the elements it
// wholly selects.
public sealed partial class LayoutQueries
{
    private const int MaxRangeNodes = 1_000_000;

    /// <summary>
    /// <c>Range.getClientRects()</c> (CSSOM View §10.1): for every element the range wholly selects whose parent it does not, the rectangles of
    /// <see cref="GetClientRects(Node, Span{Rect})"/>, and for every text node it selects or partly selects, one rectangle per line (and per
    /// font) for the characters inside the range, in viewport coordinates. A collapsed range inside a text node gives one zero-width rectangle at
    /// its position, the way every browser reports a caret. A soft hyphen that is not shown on its line takes no room; one that ends a line has the
    /// width of the hyphen drawn there. The walk visits at most one million nodes.
    /// </summary>
    /// <param name="startNode">The range's start container.</param>
    /// <param name="startOffset">The start offset: UTF-16 units into character data, or a child index.</param>
    /// <param name="endNode">The range's end container.</param>
    /// <param name="endOffset">The end offset.</param>
    /// <param name="rects">Receives the rectangles; extra ones are dropped.</param>
    /// <returns>The number written. Zero when a node is null, belongs to another document, or the range holds nothing that has a box.</returns>
    public int GetRangeClientRects(Node startNode, int startOffset, Node endNode, int endOffset, Span<Rect> rects)
    {
        Sync();
        if (_html is null || startNode.IsNull || endNode.IsNull || !ReferenceEquals(startNode.Document, _html.Document) || !ReferenceEquals(endNode.Document, _html.Document))
        {
            return 0;
        }

        int n = 0;
        bool startText = startNode.Kind == NodeKind.Text;
        bool endText = endNode.Kind == NodeKind.Text;
        if (startText && endText && startNode.Equals(endNode) && startOffset == endOffset)
        {
            return CaretRect(startNode, startOffset, rects);
        }

        // The first node to visit, and the first node after the range (exclusive), in tree order.
        Node first = startText ? startNode : ChildAt(startNode, startOffset, out bool pastStart) is { IsNull: false } c ? c : (pastStart ? AfterSubtree(startNode) : default);
        Node stop = endText ? NextInTreeOrder(endNode) : ChildAt(endNode, endOffset, out bool pastEnd) is { IsNull: false } ec ? ec : (pastEnd ? AfterSubtree(endNode) : default);
        int visited = 0;
        for (Node node = first; !node.IsNull && !node.Equals(stop) && n < rects.Length && visited++ < MaxRangeNodes; node = NextInTreeOrder(node))
        {
            if (node.Kind == NodeKind.Text)
            {
                int a = node.Equals(startNode) ? startOffset : 0;
                int b = node.Equals(endNode) ? endOffset : node.Data.Length;
                n += TextRects(node, a, b, rects.Slice(n));
            }
            else if (node.IsElement && !IsInclusiveAncestor(node, endNode) && ParentNotSelected(node, startNode, endNode))
            {
                n += GetClientRects(StyledOf(node), rects.Slice(n));
            }
        }

        return n;
    }

    /// <summary>
    /// <c>Range.getBoundingClientRect()</c> (CSSOM View §10.1): the bounding box of <see cref="GetRangeClientRects(Node, int, Node, int, Span{Rect})"/>,
    /// ignoring empty rectangles unless all are empty; all zero when the range has none. At most 4,096 rectangles are considered.
    /// </summary>
    /// <param name="startNode">The range's start container.</param>
    /// <param name="startOffset">The start offset.</param>
    /// <param name="endNode">The range's end container.</param>
    /// <param name="endOffset">The end offset.</param>
    /// <returns>The rectangle in viewport coordinates.</returns>
    public Rect GetRangeBoundingClientRect(Node startNode, int startOffset, Node endNode, int endOffset)
    {
        Span<Rect> buf = stackalloc Rect[256];
        int n = GetRangeClientRects(startNode, startOffset, endNode, endOffset, buf);
        bool any = false, anyNonEmpty = false;
        Rect all = default, nonEmpty = default;
        for (int i = 0; i < n; i++)
        {
            Rect r = buf[i];
            all = any ? all.Union(r) : r;
            any = true;
            if (r.Width > 0 || r.Height > 0)
            {
                nonEmpty = anyNonEmpty ? nonEmpty.Union(r) : r;
                anyNonEmpty = true;
            }
        }

        return anyNonEmpty ? nonEmpty : (any ? all : default);
    }

    /// <summary><see cref="GetRangeClientRects(Node, int, Node, int, Span{Rect})"/> for nodes of a mutable document, after committing its pending edits.</summary>
    /// <param name="startNode">The range's start container.</param>
    /// <param name="startOffset">The start offset.</param>
    /// <param name="endNode">The range's end container.</param>
    /// <param name="endOffset">The end offset.</param>
    /// <param name="rects">Receives the rectangles.</param>
    /// <returns>The number written; 0 when no page shows the nodes.</returns>
    public int GetRangeClientRects(MutableNode startNode, int startOffset, MutableNode endNode, int endOffset, Span<Rect> rects) =>
        Resolve(startNode, out LayoutQueries q, out Node s) && _owner!.TryNodeOf(endNode, out Node e) ? q.GetRangeClientRects(s, startOffset, e, endOffset, rects) : 0;

    /// <summary><see cref="GetRangeBoundingClientRect(Node, int, Node, int)"/> for nodes of a mutable document, after committing its pending edits.</summary>
    /// <param name="startNode">The range's start container.</param>
    /// <param name="startOffset">The start offset.</param>
    /// <param name="endNode">The range's end container.</param>
    /// <param name="endOffset">The end offset.</param>
    /// <returns>The rectangle; all zero when no page shows the nodes.</returns>
    public Rect GetRangeBoundingClientRect(MutableNode startNode, int startOffset, MutableNode endNode, int endOffset) =>
        Resolve(startNode, out LayoutQueries q, out Node s) && _owner!.TryNodeOf(endNode, out Node e) ? q.GetRangeBoundingClientRect(s, startOffset, e, endOffset) : default;

    // ------------------------------------------------------------------ text

    // The rectangles of the characters [a, b) of a text node: one per text fragment the interval touches.
    private int TextRects(Node text, int a, int b, Span<Rect> rects)
    {
        int n = 0;
        int len = text.Data.Length;
        a = Math.Clamp(a, 0, len);
        b = Math.Clamp(b, 0, len);
        if (b <= a)
        {
            return 0;
        }

        StyledNode sn = _styled.FindBySource(text.Index);
        if (!sn.IsNull)
        {
            int tb = BoxIndex(sn);
            {
                for (int i = 0; i < _fragments.Count && n < rects.Length; i++)
                {
                    Fragment f = new(_fragments, i);
                    if (f.Kind != FragmentKind.Text || f.Box.Index != tb)
                    {
                        continue;
                    }

                    int s = f.TextStart, e = s + f.TextLength;
                    if (e <= s || s >= len)
                    {
                        // A hyphen that ends a line can sit past the end of the node it follows; it belongs to the next text node (below).
                        continue;
                    }

                    int lo = Math.Max(a, s), hi = Math.Min(b, e);
                    if (lo >= hi)
                    {
                        continue;
                    }

                    rects[n++] = f.TextLength == 1 && text.Data[s] == '\u00AD' ? WholeOf(f) : SliceOf(f, lo, hi);
                }
            }
        }

        // A soft hyphen is removed from the text, and the hyphen drawn at a line end is a fragment of the text node before it, placed just past
        // that node's last character when the soft hyphen is the first character of this node (as in "456<span>&shy;</span>").
        if (a == 0 && len > 0 && text.Data[0] == '\u00AD' && n < rects.Length)
        {
            Node prev = PreviousTextNode(text);
            StyledNode ps = prev.IsNull ? default : _styled.FindBySource(prev.Index);
            if (!ps.IsNull)
            {
                int plen = prev.Data.Length;
                int pb = BoxIndex(ps);
                {
                    for (int i = 0; i < _fragments.Count && n < rects.Length; i++)
                    {
                        Fragment f = new(_fragments, i);
                        if (f.Kind == FragmentKind.Text && f.Box.Index == pb && f.TextStart >= plen && f.TextLength == 1)
                        {
                            rects[n++] = WholeOf(f);
                        }
                    }
                }
            }
        }

        return n;
    }

    // Text fragments are not chained to their box, so they are found by scanning the fragment tree for the text box.
    private int BoxIndex(StyledNode s)
    {
        Box b = BoxOf(s);
        return b.IsNull ? -1 : b.Index;
    }

    // A zero-width rectangle at a text position: the first fragment in line order whose text reaches the offset, its end included, as a browser
    // reports a collapsed range. A space that hangs at the end of a wrapped line is not part of what that line reaches, so the offset after it
    // is the start of the next line; an offset between two runs of different direction is the end of the first.
    private int CaretRect(Node text, int offset, Span<Rect> rects)
    {
        StyledNode sn = _styled.FindBySource(text.Index);
        if (sn.IsNull || rects.Length == 0 || offset < 0 || offset > text.Data.Length)
        {
            return 0;
        }

        int tb = BoxIndex(sn);
        ReadOnlySpan<char> data = text.Data;
        for (int i = 0; i < _fragments.Count; i++)
        {
            Fragment f = new(_fragments, i);
            if (f.Kind != FragmentKind.Text || f.Box.Index != tb || f.TextLength <= 0 || f.TextStart >= data.Length)
            {
                continue;
            }

            int s = f.TextStart, e = s + f.TextLength;
            if (offset < s || offset > e)
            {
                continue;
            }

            if (offset == e && offset > s && e < data.Length && data[e - 1] == ' ' && WrapsAfter(f, tb, e))
            {
                // Past the hanging space: the next line holds this offset (found by a later fragment of the scan).
                continue;
            }

            rects[0] = SliceOf(f, offset, offset);
            return 1;
        }

        return 0;
    }

    // True when the text after offset e starts a fragment of the same box on a lower line than f.
    private bool WrapsAfter(Fragment f, int box, int e)
    {
        Rect here = _hits.AbsoluteBox(f.Index);
        for (int i = 0; i < _fragments.Count; i++)
        {
            Fragment g = new(_fragments, i);
            if (g.Kind == FragmentKind.Text && g.Box.Index == box && g.TextStart == e && g.TextLength > 0)
            {
                return _hits.AbsoluteBox(g.Index).Y > here.Y + 0.5;
            }
        }

        return false;
    }

    // The hyphen drawn at a line end stands for a soft hyphen that is not in the text, so it has no glyph offsets to cut by.
    private Rect WholeOf(Fragment f) => _hits.ToViewport(f, _hits.AbsoluteBox(f.Index));

    // The viewport rectangle of the characters [lo, hi) of one text fragment, from the glyphs' source offsets: the left edge of the first glyph
    // at or after an offset (the fragment's end when there is none).
    private Rect SliceOf(Fragment f, int lo, int hi)
    {
        Rect abs = _hits.AbsoluteBox(f.Index);
        GlyphRunId id = f.GlyphRun;
        double x0 = 0, x1 = abs.Width;
        if (id.IsValid)
        {
            GlyphRun run = _fragments.GetGlyphRun(id);
            ReadOnlySpan<double> xs = _fragments.GlyphX(in run);
            ReadOnlySpan<int> cl = _fragments.GlyphClusters(in run);
            x0 = EdgeAt(xs, cl, lo, abs.Width, run.RightToLeft);
            x1 = EdgeAt(xs, cl, hi, abs.Width, run.RightToLeft);
            if (x1 < x0)
            {
                (x0, x1) = (x1, x0);
            }
        }

        return _hits.ToViewport(f, new Rect(abs.X + x0, abs.Y, x1 - x0, abs.Height));
    }

    // The x of the boundary before the character at a source offset. Glyphs are stored in visual order; a left-to-right run reaches an offset
    // at the first glyph whose cluster is at or past it, a right-to-left one at the right edge of the glyph before the last one below it.
    private static double EdgeAt(ReadOnlySpan<double> xs, ReadOnlySpan<int> clusters, int offset, double width, bool rtl)
    {
        int count = xs.Length;
        if (!rtl)
        {
            for (int k = 0; k < count; k++)
            {
                if (clusters[k] >= offset)
                {
                    return xs[k];
                }
            }

            return width;
        }

        // Right to left: the boundary is at the left edge of the glyphs whose cluster is below the offset, which are to its right.
        double edge = width;
        bool found = false;
        for (int k = 0; k < count; k++)
        {
            if (clusters[k] < offset)
            {
                // This glyph's left edge; the boundary is the leftmost such edge.
                edge = found ? Math.Min(edge, xs[k]) : xs[k];
                found = true;
            }
        }

        if (!found)
        {
            // Nothing is below the offset: the boundary is the right end of the run.
            return width;
        }

        return edge;
    }

    // ------------------------------------------------------------------ tree walk

    private static Node ChildAt(Node parent, int index, out bool past)
    {
        past = true;
        if (parent.Kind is NodeKind.Comment or NodeKind.ProcessingInstruction)
        {
            return default;
        }

        int i = 0;
        for (Node c = parent.FirstChild; !c.IsNull; c = c.NextSibling, i++)
        {
            if (i == index)
            {
                past = false;
                return c;
            }
        }

        return default;
    }

    // The node after a node and all it contains, in tree order.
    private static Node AfterSubtree(Node n)
    {
        for (Node c = n; !c.IsNull; c = c.Parent)
        {
            if (!c.NextSibling.IsNull)
            {
                return c.NextSibling;
            }
        }

        return default;
    }

    private static Node NextInTreeOrder(Node n) => !n.FirstChild.IsNull ? n.FirstChild : AfterSubtree(n);

    private static Node PreviousTextNode(Node n)
    {
        Node cur = n;
        while (!cur.IsNull)
        {
            Node p = cur.PreviousSibling;
            if (p.IsNull)
            {
                cur = cur.Parent;
                continue;
            }

            while (!p.LastChild.IsNull)
            {
                p = p.LastChild;
            }

            if (p.Kind == NodeKind.Text)
            {
                return p;
            }

            cur = p;
        }

        return default;
    }

    private static bool IsInclusiveAncestor(Node ancestor, Node node)
    {
        for (Node c = node; !c.IsNull; c = c.Parent)
        {
            if (c.Equals(ancestor))
            {
                return true;
            }
        }

        return false;
    }

    // An element the walk reaches is wholly selected; its parent is selected too unless the parent holds a boundary of the range.
    private static bool ParentNotSelected(Node element, Node startNode, Node endNode)
    {
        Node parent = element.Parent;
        return parent.IsNull || IsInclusiveAncestor(parent, startNode) || IsInclusiveAncestor(parent, endNode);
    }
}
