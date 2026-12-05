using OneRender.Layout;
using OneRender.Style;
using OneRender.Tree;
using RecursiveAI.OneHtml;

namespace OneRender.Interaction;

/// <summary>
/// The reading order of the elements of a page (CSS Display 4 section 5, <c>reading-flow</c> and <c>reading-order</c>): a walk of the flat
/// tree in which the children of every reading flow container are visited in the order the property asks for. Sequential focus navigation
/// and the accessibility order follow it. It changes neither layout nor painting.
/// </summary>
/// <remarks>
/// <para>
/// The items of a container are its box-generating children in the flat tree: a slot or a <c>display: contents</c> element has no box, so
/// its children take part as items of the container. A <c>display: contents</c> element that is not a slot is visited as one unit at the place
/// of its first item after sorting, ahead of its own children (the ordering the shadow-dom focus-navigation tests expect). Out-of-flow boxes
/// (absolute and fixed) are not placed by the flow: they come after the in-flow items, ordered by <c>reading-order</c> and then by tree order.
/// </para>
/// <para>
/// Ordering is: <c>reading-order</c> ascending (the ordinal groups), then the container's keyword (the <c>order</c> property, or the visual
/// position of the item), then tree order. The walk runs when a page asks for the order, not on the frame path, and its depth never
/// follows the depth of the tree (explicit stacks).
/// </para>
/// </remarks>
internal sealed class ReadingFlowOrder
{
    private const double Epsilon = 0.5;

    private readonly StyledTree _styled;
    private readonly Func<StyledNode, Rect?> _rectOf;
    private readonly Dictionary<int, int> _rank = [];
    private readonly Dictionary<int, List<Node>> _sorted = [];
    private readonly Dictionary<int, Key> _groupKey = [];
    private readonly List<Node> _gather = [];
    private readonly Stack<Node> _slotStack = new();

    private readonly record struct Key(int Ro, long Sec);

    private sealed class Context
    {
        public ReadingFlowKind Kind;
        public readonly Dictionary<int, long> Secondary = [];
    }

    private readonly struct Frame(Node node, Context? context)
    {
        public readonly Node Node = node;
        public readonly Context? Context = context;
    }

    /// <summary>Creates an order builder over a styled tree.</summary>
    /// <param name="styled">The page's styled tree (its nodes are matched to the document's by source index).</param>
    /// <param name="rectOf">The border box of a styled node in one coordinate space, or null when it has none.</param>
    public ReadingFlowOrder(StyledTree styled, Func<StyledNode, Rect?> rectOf)
    {
        _styled = styled;
        _rectOf = rectOf;
    }

    /// <summary>Whether any element of the tree is a reading flow container (so the order can differ from tree order).</summary>
    /// <param name="styled">The styled tree.</param>
    public static bool AnyContainer(StyledTree styled)
    {
        StyleTable table = styled.Styles;
        for (int i = 0; i < styled.Count; i++)
        {
            ref readonly ComputedValues v = ref table[styled.StyleOf(i)];
            if (v.Ext.ReadingFlow != 0 && IsContainer(in v))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Builds the order of the elements under <paramref name="root"/>: afterwards <see cref="RankOf"/> answers a position for each element.</summary>
    /// <param name="root">The document node of the snapshot.</param>
    public void Build(Node root)
    {
        _rank.Clear();
        _sorted.Clear();
        _groupKey.Clear();
        int counter = 0;
        var stack = new Stack<Frame>();
        stack.Push(new Frame(root, null));
        var children = new List<Node>();
        while (stack.Count > 0)
        {
            Frame f = stack.Pop();
            Node n = f.Node;
            Context? own = null;
            if (n.IsElement)
            {
                _rank[n.Index] = counter++;
                StyledNode s = _styled.FindBySource(n.Index);
                if (!s.IsNull)
                {
                    ref readonly ComputedValues v = ref s.Values;
                    if (v.Ext.ReadingFlow != 0 && IsContainer(in v) && Applies((ReadingFlowKind)v.Ext.ReadingFlow, in v))
                    {
                        own = MakeContext(n, s);
                    }
                    else if (v.Display.IsContents)
                    {
                        own = f.Context;
                    }
                }
            }

            children.Clear();
            if (own is not null && _sorted.TryGetValue(n.Index, out List<Node>? sorted))
            {
                children.AddRange(sorted);
            }
            else
            {
                Gather(n, children);
            }

            for (int i = children.Count - 1; i >= 0; i--)
            {
                stack.Push(new Frame(children[i], own));
            }
        }
    }

    /// <summary>The position of an element in the reading order, or <see cref="int.MaxValue"/> for an element that is not rendered.</summary>
    /// <param name="n">An element of the snapshot.</param>
    public int RankOf(Node n) => _rank.TryGetValue(n.Index, out int r) ? r : int.MaxValue;

    // CSS Display 4 section 5: a block, flex or grid container (not a table, not an inline box).
    private static bool IsContainer(in ComputedValues v)
    {
        DisplayType d = v.Display;
        if (d.IsNone || d.IsContents)
        {
            return false;
        }

        if (d.Outside == OuterDisplay.Block)
        {
            return d.Inside is InnerDisplay.Flow or InnerDisplay.FlowRoot or InnerDisplay.Flex or InnerDisplay.Grid or InnerDisplay.GridLanes;
        }

        return d.Outside == OuterDisplay.Inline && d.Inside is InnerDisplay.FlowRoot or InnerDisplay.Flex or InnerDisplay.Grid or InnerDisplay.GridLanes;
    }

    // The flex keywords take effect on flex containers only, the grid keywords on grid containers only; source-order on any.
    private static bool Applies(ReadingFlowKind kind, in ComputedValues v)
    {
        InnerDisplay inside = v.Display.Inside;
        return kind switch
        {
            ReadingFlowKind.FlexVisual or ReadingFlowKind.FlexFlow => inside == InnerDisplay.Flex,
            ReadingFlowKind.GridRows or ReadingFlowKind.GridColumns or ReadingFlowKind.GridOrder => inside is InnerDisplay.Grid or InnerDisplay.GridLanes,
            _ => true,
        };
    }

    // The element children of a node in the flat tree that have a box or stand in for one: a slot without a box of its own gives its children.
    // Elements with display: none are left out with everything below them.
    private void Gather(Node parent, List<Node> into)
    {
        Node c = parent.FlatFirstChild;
        var pending = _slotStack;
        pending.Clear();
        while (true)
        {
            if (c.IsNull)
            {
                if (pending.Count == 0)
                {
                    return;
                }

                c = pending.Pop();
                continue;
            }

            Node next = c.FlatNextSibling;
            if (c.IsElement)
            {
                StyledNode s = _styled.FindBySource(c.Index);
                if (c.IsSlot && (s.IsNull || s.Values.Display.IsContents))
                {
                    // Resume with the siblings after the slot once its children are done.
                    if (!next.IsNull)
                    {
                        pending.Push(next);
                    }

                    c = c.FlatFirstChild;
                    continue;
                }

                if (!s.IsNull && !s.Values.Display.IsNone)
                {
                    into.Add(c);
                }
            }

            c = next;
        }
    }

    private Context MakeContext(Node container, StyledNode containerStyled)
    {
        var ctx = new Context { Kind = (ReadingFlowKind)containerStyled.Values.Ext.ReadingFlow };

        // The leaves are the boxes the container's order applies to: every box reached through slots and display: contents elements.
        var groups = new List<Node>();
        var leaves = new List<Node>();
        var work = new List<Node> { container };
        var entries = new List<Node>();
        for (int w = 0; w < work.Count; w++)
        {
            entries.Clear();
            Gather(work[w], entries);
            foreach (Node e in entries)
            {
                StyledNode s = _styled.FindBySource(e.Index);
                if (s.Values.Display.IsContents)
                {
                    groups.Add(e);
                    work.Add(e);
                }
                else if (!IsOutOfFlow(in s.Values))
                {
                    leaves.Add(e);
                }
            }
        }

        AssignSecondary(ctx, in containerStyled.Values, leaves);

        // Sort the innermost groups first: a group's place is the place of its first item, so its items must be sorted before it is placed.
        // Groups are discovered outside in, so walking them backwards visits inner ones first; the container comes last.
        for (int g = groups.Count - 1; g >= 0; g--)
        {
            SortEntries(ctx, groups[g], isGroup: true);
        }

        SortEntries(ctx, container, isGroup: false);
        return ctx;
    }

    private void SortEntries(Context ctx, Node parent, bool isGroup)
    {
        var entries = new List<Node>();
        Gather(parent, entries);
        var inFlow = new List<(Node Node, Key Key, int Seq)>();
        var outOfFlow = new List<(Node Node, Key Key, int Seq)>();
        int seq = 0;
        foreach (Node e in entries)
        {
            ref readonly ComputedValues v = ref _styled.FindBySource(e.Index).Values;
            if (v.Display.IsContents)
            {
                inFlow.Add((e, _groupKey.TryGetValue(e.Index, out Key gk) ? gk : default, seq++));
            }
            else if (IsOutOfFlow(in v))
            {
                outOfFlow.Add((e, new Key(v.Ext.ReadingOrder, 0), seq++));
            }
            else
            {
                inFlow.Add((e, new Key(v.Ext.ReadingOrder, ctx.Secondary.TryGetValue(e.Index, out long sec) ? sec : 0), seq++));
            }
        }

        inFlow.Sort(CompareEntries);
        outOfFlow.Sort(CompareEntries);
        var list = new List<Node>(inFlow.Count + outOfFlow.Count);
        foreach (var item in inFlow)
        {
            list.Add(item.Node);
        }

        foreach (var item in outOfFlow)
        {
            list.Add(item.Node);
        }

        _sorted[parent.Index] = list;
        if (isGroup)
        {
            _groupKey[parent.Index] = inFlow.Count > 0 ? inFlow[0].Key : (outOfFlow.Count > 0 ? outOfFlow[0].Key : default);
        }
    }

    private static int CompareEntries((Node Node, Key Key, int Seq) a, (Node Node, Key Key, int Seq) b)
    {
        int c = a.Key.Ro.CompareTo(b.Key.Ro);
        if (c != 0)
        {
            return c;
        }

        c = a.Key.Sec.CompareTo(b.Key.Sec);
        return c != 0 ? c : a.Seq.CompareTo(b.Seq);
    }

    private static bool IsOutOfFlow(in ComputedValues v) => v.Position is PositionKind.Absolute or PositionKind.Fixed;

    // ---- the keyword's own ordering of the items

    private void AssignSecondary(Context ctx, in ComputedValues container, List<Node> leaves)
    {
        switch (ctx.Kind)
        {
            case ReadingFlowKind.FlexFlow:
            case ReadingFlowKind.GridOrder:
                // The order-modified document order (the sort is stable, so equal values keep tree order).
                foreach (Node n in leaves)
                {
                    ctx.Secondary[n.Index] = _styled.FindBySource(n.Index).Values.Order;
                }

                return;
            case ReadingFlowKind.FlexVisual:
            case ReadingFlowKind.GridRows:
            case ReadingFlowKind.GridColumns:
                AssignVisual(ctx, in container, leaves);
                return;
        }
    }

    private readonly record struct Box(int Index, double I0, double I1, double B0, double B1);

    // The item's border box in the container's writing mode: inline position in the reading direction, block position in block progression.
    private Box? LogicalBox(Node n, in ComputedValues container)
    {
        Rect? rect = _rectOf(_styled.FindBySource(n.Index));
        if (rect is not { } r)
        {
            return null;
        }

        bool rtl = container.Direction == DirectionKind.Rtl;
        double x0 = r.X, x1 = r.X + r.Width, y0 = r.Y, y1 = r.Y + r.Height;
        switch (container.WritingMode)
        {
            case WritingModeKind.VerticalRl:
            case WritingModeKind.SidewaysRl:
                return rtl ? new Box(n.Index, -y1, -y0, -x1, -x0) : new Box(n.Index, y0, y1, -x1, -x0);
            case WritingModeKind.VerticalLr:
                return rtl ? new Box(n.Index, -y1, -y0, x0, x1) : new Box(n.Index, y0, y1, x0, x1);
            case WritingModeKind.SidewaysLr:
                return rtl ? new Box(n.Index, y0, y1, x0, x1) : new Box(n.Index, -y1, -y0, x0, x1);
            default:
                return rtl ? new Box(n.Index, -x1, -x0, y0, y1) : new Box(n.Index, x0, x1, y0, y1);
        }
    }

    private void AssignVisual(Context ctx, in ComputedValues container, List<Node> leaves)
    {
        var boxes = new List<Box>(leaves.Count);
        foreach (Node n in leaves)
        {
            if (LogicalBox(n, in container) is { } b)
            {
                boxes.Add(b);
            }
        }

        if (ctx.Kind == ReadingFlowKind.FlexVisual)
        {
            bool mainIsInline = container.FlexDirection is FlexDirectionKind.Row or FlexDirectionKind.RowReverse;
            // The lines of a flex container run across the main axis: reading goes line by line, along each line.
            boxes.Sort((a, b) =>
            {
                double la = mainIsInline ? a.B0 : a.I0, lb = mainIsInline ? b.B0 : b.I0;
                return la.CompareTo(lb);
            });
            int rank = 0, i = 0;
            while (i < boxes.Count)
            {
                int j = i;
                double end = mainIsInline ? boxes[i].B1 : boxes[i].I1;
                while (j + 1 < boxes.Count && (mainIsInline ? boxes[j + 1].B0 : boxes[j + 1].I0) < end - Epsilon)
                {
                    j++;
                    end = Math.Max(end, mainIsInline ? boxes[j].B1 : boxes[j].I1);
                }

                var line = boxes.GetRange(i, j - i + 1);
                line.Sort((a, b) => (mainIsInline ? a.I0 : a.B0).CompareTo(mainIsInline ? b.I0 : b.B0));
                foreach (Box b in line)
                {
                    ctx.Secondary[b.Index] = rank++;
                }

                i = j + 1;
            }

            return;
        }

        // Grid: rows are distinct block starts, columns distinct inline starts, in reading order.
        var rows = DistinctStarts(boxes, inline: false);
        var cols = DistinctStarts(boxes, inline: true);
        foreach (Box b in boxes)
        {
            long row = RankIn(rows, b.B0), col = RankIn(cols, b.I0);
            ctx.Secondary[b.Index] = ctx.Kind == ReadingFlowKind.GridRows ? (row << 24) + col : (col << 24) + row;
        }
    }

    private static List<double> DistinctStarts(List<Box> boxes, bool inline)
    {
        var starts = new List<double>(boxes.Count);
        foreach (Box b in boxes)
        {
            starts.Add(inline ? b.I0 : b.B0);
        }

        starts.Sort();
        var distinct = new List<double>();
        foreach (double s in starts)
        {
            if (distinct.Count == 0 || s - distinct[^1] > Epsilon)
            {
                distinct.Add(s);
            }
        }

        return distinct;
    }

    private static int RankIn(List<double> distinct, double start)
    {
        int best = 0;
        for (int i = 0; i < distinct.Count; i++)
        {
            if (distinct[i] <= start + Epsilon)
            {
                best = i;
            }
            else
            {
                break;
            }
        }

        return best;
    }

    /// <summary>
    /// Puts <paramref name="order"/> (focusable elements in tree order within their navigation scopes) into reading order. Elements with equal
    /// <c>tabindex</c> change places only among themselves, so the positive-tabindex groups stay ahead of the rest.
    /// </summary>
    /// <param name="order">The elements; rewritten in place.</param>
    /// <param name="tabIndexOf">The valid tabindex of an element, or 0 when it has none.</param>
    public void Reorder(List<Node> order, Func<Node, int> tabIndexOf)
    {
        int n = order.Count;
        if (n < 2)
        {
            return;
        }

        var items = new (int Class, int Position, int Rank)[n];
        for (int i = 0; i < n; i++)
        {
            int t = tabIndexOf(order[i]);
            items[i] = (t > 0 ? t : 0, i, RankOf(order[i]));
        }

        // Positions of each class in ascending order, and the class's elements by rank (ties keep their current order).
        var byPosition = new (int Class, int Position, int Rank)[n];
        Array.Copy(items, byPosition, n);
        Array.Sort(byPosition, (a, b) => a.Class != b.Class ? a.Class.CompareTo(b.Class) : a.Position.CompareTo(b.Position));
        var byRank = new (int Class, int Position, int Rank)[n];
        Array.Copy(items, byRank, n);
        Array.Sort(byRank, (a, b) =>
        {
            if (a.Class != b.Class)
            {
                return a.Class.CompareTo(b.Class);
            }

            int c = a.Rank.CompareTo(b.Rank);
            return c != 0 ? c : a.Position.CompareTo(b.Position);
        });

        var result = new Node[n];
        for (int i = 0; i < n; i++)
        {
            result[byPosition[i].Position] = order[byRank[i].Position];
        }

        for (int i = 0; i < n; i++)
        {
            order[i] = result[i];
        }
    }
}
