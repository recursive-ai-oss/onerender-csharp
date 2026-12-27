using OneRender.Style;

namespace OneRender.Layout;

// A box in a vertical writing mode is laid out in a frame where lines run left to right and blocks stack top to bottom, then turned
// into the page's own axes (CSS Writing Modes 4 §7.1). The turn is a reflection or rotation of each rectangle inside its parent.
public sealed partial class FragmentTree
{
    /// <summary>When set, layout leaves the root element's own flow unturned (see <see cref="DeferredRootFrame"/>) so paged output can cut it in that flow's frame.</summary>
    internal bool DeferRootMap { get; init; }

    /// <summary>For paged output with pages of different widths: per box index, the width the page the box starts on adds to the layout width (Paged Media 3 §7: a named page can have its own size). Null when every page is as wide as the layout.</summary>
    internal double[]? PageWidthDeltas { get; init; }

    /// <summary>The frame the root element's content is still in, or <see cref="FlowFrame.HorizontalTb"/> when it was turned into the page's axes.</summary>
    internal FlowFrame DeferredRootFrame { get; set; }

    /// <summary>For paged output of a horizontal root: the block size of each page's area. A page's column is only as tall as its content, so the root's canvas background, which is cut over the pages end to end, needs the page areas' own heights. Null when the tree isn't paged.</summary>
    internal double[]? PageAreaHeights { get; set; }

    private int[] _mapStack = new int[64];
    private double[] _mapW = new double[64];
    private double[] _mapH = new double[64];
    private byte[] _mapFrame = new byte[64];

    /// <summary>
    /// Turns the descendants of a flow root's fragment from its flow frame into physical coordinates, and the root's own edges and
    /// overflow. The root's own rectangle is left for the caller, which knows where its parent put it. Descendants that are flow roots
    /// of their own were already turned and keep their contents.
    /// </summary>
    internal void MapFlowRoot(Fragment root, FlowFrame frame)
    {
        int r = root.Index;
        double rw = _w[r], rh = _h[r];
        MapTableBorders(r, frame);
        MapGapRules(r, rw, rh, frame);
        int sp = 0;
        double gutterRight = 0, gutterBottom = 0;
        if (frame is FlowFrame.VerticalRl or FlowFrame.SidewaysLr && _box[r] >= 0 && ScrollbarBits.Applies(in Boxes.Make(_box[r]).Values))
        {
            ScrollbarBits.PhysicalGuttersOf(Boxes, _box[r], in Boxes.Make(_box[r]).Values, out _, out double right, out double bottom);
            (gutterRight, gutterBottom) = frame == FlowFrame.VerticalRl ? (right, 0d) : (0d, bottom);
        }

        PushMap(ref sp, r, rw, rh, frame);
        while (sp > 0)
        {
            sp--;
            int p = _mapStack[sp];
            double pw = _mapW[sp], ph = _mapH[sp];
            FlowFrame pf = (FlowFrame)_mapFrame[sp];
            // Lines of vertical-lr text run with the over side to the right: what a line holds is turned like vertical-rl.
            FlowFrame cf = frame == FlowFrame.VerticalLr && (FragmentKind)_kind[p] == FragmentKind.Line ? FlowFrame.VerticalRl : pf;
            for (int c = _first[p]; c >= 0; c = _next[c])
            {
                double cw = _w[c], ch = _h[c];
                if (!((FragmentKind)_kind[c] == FragmentKind.Box && Boxes.IsFlowRootBox(_box[c]) && !Boxes.HoldsItemsInOwnerFrame(_box[c])))
                {
                    MapGapRules(c, cw, ch, cf);
                }

                // Blocks of vertical-rl start at the right and lines of sideways-lr at the bottom, where the page's scrollbars stand: the content
                // starts beside them.
                double along = p == r ? pw - gutterBottom : pw, across = p == r ? ph - gutterRight : ph;
                Rect m = MapRect(new Rect(_x[c], _y[c], cw, ch), along, across, cf);
                Insets mappedBorder = MapInsets(BorderOf(c), cf);
                Insets mappedPadding = MapInsets(PaddingOf(c), cf);
                Rect mappedOverflow = MapRect(OverflowOf(c), cw, ch, cf);
                Rect cb = ContainingRectOf(c);
                _x[c] = m.X;
                _y[c] = m.Y;
                PutSize(c, m.Width, m.Height);
                PutBorder(c, mappedBorder);
                PutPadding(c, mappedPadding);
                PutOverflow(c, mappedOverflow);
                if (cb.Width >= 0)
                {
                    // The containing block of an out-of-flow box lives in the parent's frame, like the box itself.
                    PutContainingRect(c, MapRect(cb, along, across, cf));
                }

                // A subgrid in an orthogonal writing mode is turned with its owner (Grid 2 §9.1): its items sit in the owner's frame.
                bool nestedRoot = (FragmentKind)_kind[c] == FragmentKind.Box && Boxes.IsFlowRootBox(_box[c]) && !Boxes.HoldsItemsInOwnerFrame(_box[c]);
                if (!nestedRoot)
                {
                    MapTableBorders(c, cf);
                }

                if (_first[c] < 0 || nestedRoot)
                {
                    continue;
                }

                PushMap(ref sp, c, cw, ch, cf);
            }
        }
    }

    /// <summary>
    /// Makes <paramref name="into"/> the fragment of a box whose content was laid out under it as <paramref name="from"/> (the only
    /// child, last in the box's chain): the content moves up, the edges, overflow and baseline carry over, and <paramref name="from"/> is dropped.
    /// </summary>
    internal void MergeInto(Fragment from, Fragment into)
    {
        int f = from.Index, t = into.Index;
        int first = _first[f], last = _last[f];
        _first[t] = first;
        _last[t] = last;
        for (int c = first; c >= 0; c = _next[c])
        {
            _parent[c] = t;
        }

        PutBorder(t, BorderOf(f));
        PutPadding(t, PaddingOf(f));
        PutOverflow(t, OverflowOf(f));
        PutContainingRect(t, ContainingRectOf(f));
        _baseline[t] = _baseline[f];
        _lineEdge[t] = _lineEdge[f];
        int b = _box[f];
        if (b >= 0 && _boxLast[b] == f)
        {
            // The box's chain ends with the dropped fragment.
            int j = _boxFirst[b];
            while (j >= 0 && _nextOfBox[j] != f)
            {
                j = _nextOfBox[j];
            }

            if (j >= 0)
            {
                _nextOfBox[j] = -1;
            }

            _boxLast[b] = j;
        }

        _first[f] = -1;
        _last[f] = -1;
        _parent[f] = -1;
        _box[f] = -1;
        _kind[f] = (byte)FragmentKind.Line;
        _x[f] = _y[f] = _w[f] = _h[f] = 0;
    }

    private void PushMap(ref int sp, int fragment, double w, double h, FlowFrame frame)
    {
        if (sp == _mapStack.Length)
        {
            Array.Resize(ref _mapStack, sp * 2);
            Array.Resize(ref _mapW, sp * 2);
            Array.Resize(ref _mapH, sp * 2);
            Array.Resize(ref _mapFrame, sp * 2);
        }

        _mapFrame[sp] = (byte)frame;

        _mapStack[sp] = fragment;
        _mapW[sp] = w;
        _mapH[sp] = h;
        sp++;
    }

    // The collapsed-border winners are recorded for the sides of the frame the table was laid out in; the painter wants the page's.
    private void MapTableBorders(int fragment, FlowFrame frame)
    {
        if (frame == FlowFrame.HorizontalTb || _tbCount == 0 || fragment >= _tbIndex.Length || _tbIndex[fragment] < 0)
        {
            return;
        }

        ref TableBorderPaint p = ref _tb[_tbIndex[fragment]];
        TableBorderPaint o = p;
        // Page top, right, bottom, left take the frame side given here (0 top, 1 right, 2 bottom, 3 left); see MapInsets.
        int t, r, b, l;
        switch (frame)
        {
            case FlowFrame.VerticalRl: t = 3; r = 0; b = 1; l = 2; break;
            case FlowFrame.VerticalLr: t = 3; r = 2; b = 1; l = 0; break;
            default: t = 1; r = 2; b = 3; l = 0; break;
        }

        p.StyleTop = Pick(o.StyleTop, o.StyleRight, o.StyleBottom, o.StyleLeft, t);
        p.StyleRight = Pick(o.StyleTop, o.StyleRight, o.StyleBottom, o.StyleLeft, r);
        p.StyleBottom = Pick(o.StyleTop, o.StyleRight, o.StyleBottom, o.StyleLeft, b);
        p.StyleLeft = Pick(o.StyleTop, o.StyleRight, o.StyleBottom, o.StyleLeft, l);
        p.ColorTop = Pick(o.ColorTop, o.ColorRight, o.ColorBottom, o.ColorLeft, t);
        p.ColorRight = Pick(o.ColorTop, o.ColorRight, o.ColorBottom, o.ColorLeft, r);
        p.ColorBottom = Pick(o.ColorTop, o.ColorRight, o.ColorBottom, o.ColorLeft, b);
        p.ColorLeft = Pick(o.ColorTop, o.ColorRight, o.ColorBottom, o.ColorLeft, l);
        p.OuterTop = Pick(o.OuterTop, o.OuterRight, o.OuterBottom, o.OuterLeft, t);
        p.OuterRight = Pick(o.OuterTop, o.OuterRight, o.OuterBottom, o.OuterLeft, r);
        p.OuterBottom = Pick(o.OuterTop, o.OuterRight, o.OuterBottom, o.OuterLeft, b);
        p.OuterLeft = Pick(o.OuterTop, o.OuterRight, o.OuterBottom, o.OuterLeft, l);
        p.Segmented = (byte)(((o.Segmented >> t) & 1) | (((o.Segmented >> r) & 1) << 1) | (((o.Segmented >> b) & 1) << 2) | (((o.Segmented >> l) & 1) << 3));
    }

    /// <summary>
    /// Turns the border and padding the content of a flow root recorded for its own frame's sides into the sides of frame
    /// <paramref name="to"/>. A collapsing table sets its half outer borders itself, so they are not the style's.
    /// </summary>
    internal void ConvertRootEdges(Fragment root, FlowFrame from, FlowFrame to)
    {
        int r = root.Index;
        PutBorder(r, ConvertInsets(BorderOf(r), from, to));
        PutPadding(r, ConvertInsets(PaddingOf(r), from, to));
    }

    private static Insets ConvertInsets(Insets i, FlowFrame from, FlowFrame to)
    {
        Insets p = MapInsets(i, from);
        return to switch
        {
            FlowFrame.VerticalRl => new Insets(p.Right, p.Bottom, p.Left, p.Top),
            FlowFrame.VerticalLr => new Insets(p.Left, p.Bottom, p.Right, p.Top),
            FlowFrame.SidewaysLr => new Insets(p.Left, p.Top, p.Right, p.Bottom),
            _ => p,
        };
    }

    private static T Pick<T>(T top, T right, T bottom, T left, int side) => side switch { 0 => top, 1 => right, 2 => bottom, _ => left };

    /// <summary>
    /// Turns the static position of an absolutely positioned box (the corner its hypothetical box would start at, and which way the box
    /// grows from it) from the frame of a flow root's content into the root's physical axes. Call it before
    /// <see cref="MapFlowRoot"/>, while the fragments still have their frame sizes. Returns false for a parent inside a nested flow root,
    /// whose own mapping already turned the point.
    /// </summary>
    internal bool MapStaticPoint(Fragment root, int parent, FlowFrame frame, ref double x, ref double y, ref bool right, ref bool bottom)
    {
        for (int p = parent; p != root.Index; p = _parent[p])
        {
            if (p < 0 || ((FragmentKind)_kind[p] == FragmentKind.Box && Boxes.IsFlowRootBox(_box[p])))
            {
                return false;
            }
        }

        double pw = _w[parent], ph = _h[parent];
        // The one-pixel cell the box would grow into shows which way each axis runs after the turn.
        Rect cell = MapRect(new Rect(right ? x - 1 : x, bottom ? y - 1 : y, 1, 1), pw, ph, frame);
        Rect q = MapRect(new Rect(x, y, 0, 0), pw, ph, frame);
        right = Math.Abs(q.X - cell.X) > 0.5;
        bottom = Math.Abs(q.Y - cell.Y) > 0.5;
        x = q.X;
        y = q.Y;
        return true;
    }

    /// <summary>
    /// Turns the static-position rectangle of a positioned box (relative to <paramref name="parent"/>'s border box, in the frame of the
    /// flow root <paramref name="root"/>) into physical axes, like <see cref="MapStaticPoint"/>. Returns false for a parent inside a nested flow root.
    /// </summary>
    internal bool MapStaticArea(Fragment root, int parent, FlowFrame frame, ref Rect area)
    {
        for (int p = parent; p != root.Index; p = _parent[p])
        {
            if (p < 0 || ((FragmentKind)_kind[p] == FragmentKind.Box && Boxes.IsFlowRootBox(_box[p])))
            {
                return false;
            }
        }

        area = MapRect(area, _w[parent], _h[parent], frame);
        return true;
    }

    /// <summary>A rectangle of a frame, inside a parent of the given frame size, in physical coordinates.</summary>
    internal static Rect MapRect(Rect r, double parentW, double parentH, FlowFrame frame) => frame switch
    {
        FlowFrame.VerticalRl => new Rect(parentH - r.Y - r.Height, r.X, r.Height, r.Width),
        FlowFrame.VerticalLr => new Rect(r.Y, r.X, r.Height, r.Width),
        FlowFrame.SidewaysLr => new Rect(r.Y, parentW - r.X - r.Width, r.Height, r.Width),
        _ => r,
    };

    /// <summary>
    /// A rectangle given inside a box laid out in frame <paramref name="from"/> (the box's frame size is <paramref name="w"/> by
    /// <paramref name="h"/>), as the same rectangle in the axes of frame <paramref name="to"/>.
    /// </summary>
    internal static Rect ConvertRect(Rect r, double w, double h, FlowFrame from, FlowFrame to)
    {
        if (from == to)
        {
            return r;
        }

        Rect p = MapRect(r, w, h, from);
        // The box's physical size.
        double pw = from == FlowFrame.HorizontalTb ? w : h, ph = from == FlowFrame.HorizontalTb ? h : w;
        return to switch
        {
            FlowFrame.VerticalRl => new Rect(p.Y, pw - p.X - p.Width, p.Height, p.Width),
            FlowFrame.VerticalLr => new Rect(p.Y, p.X, p.Height, p.Width),
            FlowFrame.SidewaysLr => new Rect(ph - p.Y - p.Height, p.X, p.Height, p.Width),
            _ => p,
        };
    }

    /// <summary>Edge sizes given for the sides of a frame (top, right, bottom, left), as the sides of the page.</summary>
    internal static Insets MapInsets(Insets i, FlowFrame frame) => frame switch
    {
        // Frame top is the page's right, frame right the page's bottom, frame bottom the page's left, frame left the page's top.
        FlowFrame.VerticalRl => new Insets(i.Left, i.Top, i.Right, i.Bottom),
        // Frame top is the page's left, right the bottom, bottom the right, left the top.
        FlowFrame.VerticalLr => new Insets(i.Left, i.Bottom, i.Right, i.Top),
        // Frame top is the page's left, right the top, bottom the right, left the bottom.
        FlowFrame.SidewaysLr => new Insets(i.Right, i.Bottom, i.Left, i.Top),
        _ => i,
    };
}
