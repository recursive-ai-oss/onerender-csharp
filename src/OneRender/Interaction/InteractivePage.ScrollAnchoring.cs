using OneRender.Layout;
using OneRender.Style;
using OneRender.Tree;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;

namespace OneRender.Interaction;

// CSS Scroll Anchoring 1: when an edit changes layout above the content a scroller shows, the scroller moves by the same amount so the content
// stays where it was. Before a flush applies its edits, each scroller that is scrolled away from its origin picks an anchor node (§2.1); after
// layout the scroller is moved by the anchor's movement along the block axis (§2.2), unless a suppression trigger fired (§2.2.2).
// Only horizontal writing modes are anchored.
public sealed partial class InteractivePage
{
    private struct AnchorRecord
    {
        public bool Viewport;
        public MutableNode Scroller;
        public MutableNode Anchor;
        public double Start;
        public double OldX;
        public double OldY;
        public int PathHash;
        public MutableNode AreaY;
        public bool SnapOnly;

        // Where the snapped areas started when the record was taken.
        public double AreaLeft;
        public double AreaTop;
    }

    // The absolutely positioned boxes of the page before the edits, the document they were in, and the elements that hold one that has since
    // left or joined them. All are gathered once a flush, however many scrollers are anchored.
    private readonly HashSet<MutableNode> _outOfFlowBefore = [];
    private readonly HashSet<int> _flowChangedIn = [];
    private WorkingSnapshot? _anchoredIn;

    // An edit the user or an editing command makes moves content where the caret is; holding the scroll position still is what editing expects.
    private bool _editedSinceLayout;

    private AnchorRecord[] _anchors = new AnchorRecord[8];
    private int _anchorCount;
    private int[] _anchorScrollers = new int[8];
    private int[] _anchorStack = new int[64];
    private int[] _anchorCursor = new int[64];
    private bool[] _anchorOpaque = new bool[64];

    // The part of the viewing region each level of the walk can be seen in: a box that clips narrows it for what it holds.
    private double[] _anchorTop = new double[64];
    private double[] _anchorBottom = new double[64];

    // Called before the edits of a flush are applied, while the page still shows the old layout.
    private void CaptureAnchors()
    {
        _anchorCount = 0;
        _anchoredIn = _snap;
        if (_mutable is null || _snap is null)
        {
            return;
        }

        FragmentTree tree = _page.Fragments;
        if (tree.Count == 0)
        {
            return;
        }

        bool edited = _editedSinceLayout;
        _editedSinceLayout = false;
        ViewportOffset(out double vx, out double vy);
        ref readonly ComputedValues rv = ref _page.Boxes.Root.Values;
        BlockAxis viewportAxis = BlockAxisOf(in rv);
        if (!edited && rv.OverflowAnchor == OverflowAnchorKind.Auto && BlockOffset(viewportAxis, vx, vy) != 0)
        {
            var port = new Rect(vx, vy, _hits.ViewportWidth, _hits.ViewportHeight);
            double origin = BlockStartOf(viewportAxis, new Rect(0, 0, _hits.ViewportWidth, _hits.ViewportHeight));
            RecordAnchor(0, true, viewportAxis, origin, vx, vy, InFlowAxis(viewportAxis, Snapport(in rv, port)));
        }

        int n = edited ? 0 : _page.Scroll.CollectScrolled(_page.Styled, ref _anchorScrollers);
        for (int i = 0; i < n; i++)
        {
            StyledNode sn = _page.Styled.Make(_anchorScrollers[i]);
            Box box = _page.Boxes.PrincipalBox(sn);
            if (box.IsNull)
            {
                continue;
            }

            Fragment f = tree.FragmentOf(box);
            if (f.IsNull || !_hits.IsScrollContainer(f.Index))
            {
                continue;
            }

            ref readonly ComputedValues v = ref box.Values;
            if (v.OverflowAnchor != OverflowAnchorKind.Auto)
            {
                continue;
            }

            (double ox, double oy) = _page.Scroll.GetOffset(tree, box);
            BlockAxis axis = BlockAxisOf(in v);
            if (BlockOffset(axis, ox, oy) == 0)
            {
                continue; // §2.2.2: a scroller at its origin is not anchored
            }

            Rect padding = PaddingBoxOf(f.Index);
            var scrolled = new Rect(padding.X + ox, padding.Y + oy, padding.Width, padding.Height);
            RecordAnchor(f.Index, false, axis, BlockStartOf(axis, padding), ox, oy, InFlowAxis(axis, Snapport(in v, scrolled)), sn);
        }

        CaptureSnaps();
    }

    // CSS Scroll Snap 1 §4.1.2: a snap container that was snapped is snapped again, to the same snap areas when they still exist, after
    // layout changed where the snap positions are. The areas it rested on are remembered per axis.
    private void CaptureSnaps()
    {
        FragmentTree tree = _page.Fragments;
        ViewportOffset(out double vx, out double vy);
        if (_page.Boxes.Root.Values.ScrollSnapType != ScrollSnapAxis.None)
        {
            AddSnapRecord(true, -1, _page.Boxes.Root.Node, vx, vy);
        }

        for (int f = 0, n = MayHaveSnapContainers ? tree.Count : 0; f < n; f++)
        {
            if (tree.IsDead(f))
            {
                continue;
            }

            // The style is asked first: the hit tester would read the chain of every fragment.
            Box box = tree.Make(f).Box;
            if (box.IsNull || box.Values.ScrollSnapType == ScrollSnapAxis.None || !_hits.IsSnapContainer(f) || box.Node.IsNull)
            {
                continue;
            }

            (double ox, double oy) = _page.Scroll.GetOffset(tree, box);
            AddSnapRecord(false, f, box.Node, ox, oy);
        }
    }

    private void AddSnapRecord(bool viewport, int fragment, StyledNode scroller, double x, double y)
    {
        if (scroller.IsNull || scroller.SourceIndex < 0)
        {
            return;
        }

        SeedSnapTargets(viewport, fragment);
        BoxScrollState(viewport, fragment, out _, out _, out ScrollRange r);
        double tx = x, ty = y;
        SnapDestination(viewport, fragment, in r, true, true, ref tx, ref ty);
        if ((Math.Abs(tx - x) >= 0.01 && Math.Abs(SnapScroll(tx) - x) >= 0.01) || (Math.Abs(ty - y) >= 0.01 && Math.Abs(SnapScroll(ty) - y) >= 0.01))
        {
            return; // not resting on a snap position (a scroll in flight, or a proximity container away from its areas)
        }

        if (_anchorCount == _anchors.Length)
        {
            Array.Resize(ref _anchors, _anchors.Length * 2);
        }

        MutableNode key = _snap!.ToMutable(_page.Document.GetNode(scroller.SourceIndex));
        SnappedAreas(viewport, fragment, key, in r, x, y, out MutableNode areaX, out MutableNode areaY);
        _anchors[_anchorCount++] = new AnchorRecord
        {
            SnapOnly = true,
            Viewport = viewport,
            Scroller = key,
            Anchor = areaX,
            AreaY = areaY,
            OldX = x,
            OldY = y,
            AreaLeft = AreaFragment(areaX) is >= 0 and int iX && SnapAreaBounds(iX, viewport ? -1 : fragment, out Rect atX) ? atX.X : double.NaN,
            AreaTop = AreaFragment(areaY) is >= 0 and int iY && SnapAreaBounds(iY, viewport ? -1 : fragment, out Rect atY) ? atY.Y : double.NaN,
        };
    }

    private MutableNode AreaNode(int fragment)
    {
        if (fragment < 0)
        {
            return default;
        }

        StyledNode n = _page.Fragments.Make(fragment).Box.Node;
        return n.IsNull || n.SourceIndex < 0 ? default : _snap!.ToMutable(_page.Document.GetNode(n.SourceIndex));
    }

    // The next fragment after i in tree order inside the subtree rooted at `start`, or -1.
    private int NextInSubtree(int i, int start)
    {
        FragmentTree tree = _page.Fragments;
        int child = tree.FirstChildOf(i);
        if (child >= 0)
        {
            return child;
        }

        while (i >= 0)
        {
            if (i == start)
            {
                return -1;
            }

            int sibling = tree.NextSiblingOf(i);
            if (sibling >= 0)
            {
                return sibling;
            }

            i = tree.ParentOf(i);
        }

        return -1;
    }

    // The snap area fragments sitting at the box's offset on each axis.
    private void FindSnappedAreas(bool viewport, int fragment, in ScrollRange range, double x, double y)
    {
        _alignedX.Clear();
        _alignedY.Clear();
        FragmentTree tree = _page.Fragments;
        int start = viewport ? 0 : fragment;
        for (int i = start; i >= 0; i = NextInSubtree(i, start))
        {
            if (i == fragment || (FragmentKind)tree.KindOf(i) != FragmentKind.Box)
            {
                continue;
            }

            AreaPositions(viewport, fragment, in range, i, out double cx, out double cy, out bool ax, out bool ay);
            // CSS Scroll Snap 1 §5.2.1: a box wholly outside the snapport is not snapped to, however one of its edges lines up.
            if (!(ax && Math.Abs(cx - x) < 0.5) && !(ay && Math.Abs(cy - y) < 0.5) || !AreaShown(viewport, fragment, in range, i, x, y))
            {
                continue;
            }

            if (ax && Math.Abs(cx - x) < 0.5)
            {
                _alignedX.Add(i);
            }

            if (ay && Math.Abs(cy - y) < 0.5)
            {
                _alignedY.Add(i);
            }
        }
    }

    // The area a container rests in without being aligned to it: of those covering the snapport, the smallest (CSS Scroll Snap 1 §5.2.2).
    private int CoveringArea(bool viewport, int fragment, in ScrollRange range, double x, double y, bool horizontal)
    {
        int found = -1;
        double smallest = double.PositiveInfinity;
        FragmentTree tree = _page.Fragments;
        int start = viewport ? 0 : fragment;
        for (int i = start; i >= 0; i = NextInSubtree(i, start))
        {
            if (i == fragment || (FragmentKind)tree.KindOf(i) != FragmentKind.Box)
            {
                continue;
            }

            AreaPositions(viewport, fragment, in range, i, out _, out _, out bool ax, out bool ay);
            if (!(horizontal ? ax : ay) || !AreaShown(viewport, fragment, in range, i, x, y))
            {
                continue;
            }

            double length = CoveringLength(viewport, fragment, i, horizontal, horizontal ? x : y);
            if (length > 0 && length < smallest)
            {
                smallest = length;
                found = i;
            }
        }

        return found;
    }

    // Where the box must scroll to put one snap area at its alignment, per axis; ax and ay say which axes the area aligns on, within the container's snap type.
    private void AreaPositions(bool viewport, int fragment, in ScrollRange range, int area, out double cx, out double cy, out bool ax, out bool ay)
    {
        ref readonly ComputedValues cv = ref ScrollBoxValues(viewport, fragment);
        ScrollSnapAxis type = cv.ScrollSnapType;
        ref readonly ComputedValues av = ref _page.Boxes.Make(_page.Fragments.BoxOf(area)).Values;
        bool vertical = cv.WritingMode != WritingModeKind.HorizontalTb;
        StickyPositioning.ReversedAxes(in cv, out bool backX, out bool backY);
        SnapAxesOf(type, vertical, out ax, out ay);
        ScrollSnapAlignKind lx = LogicalAlign(in av, vertical, true), ly = LogicalAlign(in av, vertical, false);
        ax = ax && lx != ScrollSnapAlignKind.None;
        ay = ay && ly != ScrollSnapAlignKind.None;
        int owner = viewport ? -1 : fragment;
        ax = ax && NearestScrollContainer(area, true) == owner;
        ay = ay && NearestScrollContainer(area, false) == owner;
        cx = cy = 0;
        if (!SnapAreaBounds(area, viewport ? -1 : fragment, out Rect a))
        {
            ax = ay = false;
            return;
        }

        double portX, portY, portW, portH;
        if (viewport)
        {
            Rect vp = _queries.ViewportRect();
            portX = portY = 0;
            portW = vp.Width;
            portH = vp.Height;
        }
        else
        {
            Rect sp = _queries.ScrollportLayoutOf(fragment);
            portX = sp.X;
            portY = sp.Y;
            portW = sp.Width;
            portH = sp.Height;
        }

        double pl = PaddingOf(cv.ScrollPaddingLeft, portW), pr = PaddingOf(cv.ScrollPaddingRight, portW);
        double pt = PaddingOf(cv.ScrollPaddingTop, portH), pb = PaddingOf(cv.ScrollPaddingBottom, portH);
        cx = range.ClampX(SnapPosition(a.X - av.ScrollMarginLeft, a.Right + av.ScrollMarginRight, portX, portW, pl, pr, PhysicalAlign(lx, backX)));
        cy = range.ClampY(SnapPosition(a.Y - av.ScrollMarginTop, a.Bottom + av.ScrollMarginBottom, portY, portH, pt, pb, PhysicalAlign(ly, backY)));
    }

    private void RecordAnchor(int scrollerFragment, bool viewport, BlockAxis axis, double origin, double ox, double oy, Rect port, StyledNode scrollerNode = default)
    {
        int anchor = SelectFocusedAnchor(scrollerFragment, axis, port.Y, port.Bottom);
        if (anchor < 0)
        {
            anchor = SelectAnchor(scrollerFragment, scrollerFragment, axis, port.Y, port.Bottom);
        }

        if (anchor < 0)
        {
            return;
        }

        FragmentTree tree = _page.Fragments;
        Box ab = tree.Make(anchor).Box;
        StyledNode an = ab.Node;
        StyledNode root = viewport ? _page.Boxes.Root.Node : scrollerNode;
        // A text node keeps its document node apart from the elements' one.
        int source = an.IsNull ? -1 : an.Kind == StyledNodeKind.Text ? _page.Styled.TextSourceOf(an.Index) : an.SourceIndex;
        if (source < 0 || root.IsNull || root.SourceIndex < 0)
        {
            return;
        }

        if (_anchorCount == _anchors.Length)
        {
            Array.Resize(ref _anchors, _anchors.Length * 2);
        }

        if (_anchorCount == 0)
        {
            CollectOutOfFlow();
        }

        _anchors[_anchorCount++] = new AnchorRecord
        {
            Viewport = viewport,
            Scroller = _snap!.ToMutable(_page.Document.GetNode(root.SourceIndex)),
            Anchor = _snap.ToMutable(_page.Document.GetNode(source)),
            Start = AnchorStart(anchor, axis) - origin,
            OldX = ox,
            OldY = oy,
            PathHash = AnchorPathHash(an, root),
        };
    }

    // Anchoring adjusts along the scroller's block axis (CSS Scroll Anchoring 1 section 2.3). Rectangles are turned so that y runs along it,
    // from the block start: down the page, rightward, or leftward.
    private enum BlockAxis : byte
    {
        Down,
        Right,
        Left,
    }

    private static BlockAxis BlockAxisOf(in ComputedValues v) => v.WritingMode switch
    {
        WritingModeKind.HorizontalTb => BlockAxis.Down,
        WritingModeKind.VerticalRl or WritingModeKind.SidewaysRl => BlockAxis.Left,
        _ => BlockAxis.Right,
    };

    private static Rect InFlowAxis(BlockAxis axis, Rect r) => axis switch
    {
        BlockAxis.Down => r,
        BlockAxis.Right => new Rect(r.Y, r.X, r.Height, r.Width),
        _ => new Rect(r.Y, -r.Right, r.Height, r.Width),
    };

    private static double BlockStartOf(BlockAxis axis, Rect r) => InFlowAxis(axis, r).Y;

    private static double BlockOffset(BlockAxis axis, double x, double y) => axis switch
    {
        BlockAxis.Down => y,
        BlockAxis.Right => x,
        _ => -x,
    };

    private static Rect Snapport(in ComputedValues v, Rect port)
    {
        double l = PaddingOf(v.ScrollPaddingLeft, port.Width), r = PaddingOf(v.ScrollPaddingRight, port.Width);
        double t = PaddingOf(v.ScrollPaddingTop, port.Height), b = PaddingOf(v.ScrollPaddingBottom, port.Height);
        return new Rect(port.X + l, port.Y + t, port.Width - l - r, port.Height - t - b);
    }

    private Rect PaddingBoxOf(int fragment)
    {
        Rect abs = _hits.AbsoluteBox(fragment);
        Insets border = _page.Fragments.BorderOf(fragment);
        return new Rect(abs.X + border.Left, abs.Y + border.Top, abs.Width - border.Left - border.Right, abs.Height - border.Top - border.Bottom);
    }

    // CSS Scroll Anchoring 1 §2.1: the focused text field or editing host is examined before the scroller's own children.
    private int SelectFocusedAnchor(int scroller, BlockAxis axis, double top, double bottom)
    {
        if (_focused.IsNull || !FocusRules.IsTextEntry(_focused))
        {
            return -1;
        }

        int f = FragmentIndexOf(_focused);
        FragmentTree tree = _page.Fragments;
        if (f < 0 || f == scroller)
        {
            return -1;
        }

        for (int a = f; a != scroller; a = tree.ParentOf(a))
        {
            if (a < 0)
            {
                return -1;
            }

            Box box = tree.Make(a).Box;
            if (!box.IsNull && !box.IsAnonymous && AnchorExcluded(a, in box.Values, scroller))
            {
                return -1;
            }
        }

        int vis = AnchorVisibility(f, axis, top, bottom);
        if (vis >= 2)
        {
            return -1;
        }

        if (vis == 0 || tree.FirstChildOf(f) < 0 || IsTextField(in tree.Make(f).Box.Values))
        {
            return f;
        }

        int inside = SelectAnchor(f, scroller, axis, top, bottom);
        return inside < 0 ? f : inside;
    }

    private void CollectOutOfFlow()
    {
        _outOfFlowBefore.Clear();
        for (int i = NextInSubtree(0, 0); i >= 0; i = NextInSubtree(i, 0))
        {
            MutableNode node = OutOfFlowNode(i);
            if (!node.IsNull)
            {
                _outOfFlowBefore.Add(node);
            }
        }
    }

    // The element of an out-of-flow box fragment.
    private MutableNode OutOfFlowNode(int i)
    {
        FragmentTree tree = _page.Fragments;
        if ((FragmentKind)tree.KindOf(i) != FragmentKind.Box)
        {
            return default;
        }

        Box box = tree.Make(i).Box;
        return box.IsNull || box.IsAnonymous || box.Values.Position is not (PositionKind.Absolute or PositionKind.Fixed) ? default : AreaNode(i);
    }

    // §2.2.2: an element of a scroller that becomes or stops being absolutely positioned suppresses the adjustment. Marks every element
    // that holds one.
    private void FindFlowChanges()
    {
        _flowChangedIn.Clear();
        foreach (MutableNode node in _outOfFlowBefore)
        {
            Node n = _snap!.ToNode(node);
            StyledNode sn = n.IsNull ? default : _page.Styled.FindBySource(n.Index);
            if (!sn.IsNull && sn.Values.Position is not (PositionKind.Absolute or PositionKind.Fixed))
            {
                MarkFlowChanged(sn);
            }
        }

        for (int i = NextInSubtree(0, 0); i >= 0; i = NextInSubtree(i, 0))
        {
            MutableNode node = OutOfFlowNode(i);
            if (!node.IsNull && !_outOfFlowBefore.Contains(node) && !_anchoredIn!.ToNode(node).IsNull)
            {
                MarkFlowChanged(_page.Fragments.Make(i).Box.Node);
            }
        }
    }

    // Stops at an element already marked, whose ancestors are marked too.
    private void MarkFlowChanged(StyledNode n)
    {
        while (!n.IsNull && _flowChangedIn.Add(n.SourceIndex))
        {
            n = n.Parent;
        }
    }

    // §2.1 "excluded subtree", asked again of the new styles: overflow-anchor: none set together with the change that moves the anchor.
    private static bool OptedOut(StyledNode anchor, StyledNode scroller)
    {
        StyledNode n = anchor.Kind == StyledNodeKind.Text ? anchor.Parent : anchor;
        for (int guard = 0; !n.IsNull && guard < 100000; guard++)
        {
            if (n.Values.OverflowAnchor == OverflowAnchorKind.None)
            {
                return true;
            }

            if (n.Equals(scroller))
            {
                break;
            }

            n = n.Parent;
        }

        return false;
    }

    // The block start of the anchor's scroll anchoring bounding rect: its first fragment, border box united with scrollable overflow, in layout space.
    private double AnchorStart(int fragment, BlockAxis axis)
    {
        FragmentTree tree = _page.Fragments;
        Fragment first = AnchorFragment(tree.Make(fragment).Box);
        int f = first.IsNull ? fragment : first.Index;
        return AnchorBounds(f, axis).Y;
    }

    // The first fragment of an anchor node; text has its fragments in an index of their own.
    private Fragment AnchorFragment(Box box)
    {
        FragmentTree tree = _page.Fragments;
        if (box.Kind != BoxKind.Text)
        {
            return tree.FragmentOf(box);
        }

        int first = tree.FirstTextOf(box.Index);
        return first < 0 ? default : tree.Make(first);
    }

    // The scrollable overflow rectangle, turned to the block axis. It ends at the border box of a box that clips, and overflow before the
    // block start edge is clamped away.
    private Rect AnchorBounds(int fragment, BlockAxis axis)
    {
        Rect abs = _hits.AbsoluteBox(fragment);
        Box box = _page.Fragments.Make(fragment).Box;
        double left = 0, right = abs.Width, bottom = abs.Height;
        if (box.IsNull || !ClipsAnchorContent(fragment, in box.Values))
        {
            Rect ov = _page.Fragments.OverflowOf(fragment);
            left = axis == BlockAxis.Right ? 0 : Math.Min(0, ov.X);
            right = axis == BlockAxis.Left ? abs.Width : Math.Max(abs.Width, ov.Right);
            bottom = Math.Max(abs.Height, ov.Bottom);
        }

        return InFlowAxis(axis, new Rect(abs.X + left, abs.Y, right - left, bottom));
    }

    // A text field draws its value in boxes of its own, which no document node stands for, so the field is the anchor.
    private static bool IsTextField(in ComputedValues v) => v.Control is Forms.ControlKind.TextField or Forms.ControlKind.Password or Forms.ControlKind.TextArea;

    // A box whose scrollable overflow ends at its border box, so nothing outside it shows what it holds.
    private bool ClipsAnchorContent(int f, in ComputedValues v) => _hits.IsScrollContainer(f) || v.HasPaintContainment || v.ClipMarginAppliesY;

    private static int AnchorPathHash(StyledNode from, StyledNode scroller)
    {
        HashCode h = default;
        StyledNode n = from.Kind == StyledNodeKind.Text ? from.Parent : from;
        for (int guard = 0; !n.IsNull && guard < 100000; guard++)
        {
            ref readonly ComputedValues v = ref n.Values;
            h.Add(v.Top); h.Add(v.Right); h.Add(v.Bottom); h.Add(v.Left);
            h.Add(v.MarginTop); h.Add(v.MarginRight); h.Add(v.MarginBottom); h.Add(v.MarginLeft);
            h.Add(v.PaddingTop); h.Add(v.PaddingRight); h.Add(v.PaddingBottom); h.Add(v.PaddingLeft);
            h.Add(v.Width); h.Add(v.Height); h.Add(v.MinWidth); h.Add(v.MaxWidth); h.Add(v.MinHeight); h.Add(v.MaxHeight);
            h.Add(v.Position);
            h.Add(v.Transform);
            h.Add(v.Translate);
            if (n.Equals(scroller))
            {
                break;
            }

            n = n.Parent;
        }

        return h.ToHashCode();
    }

    // §2.1 candidate examination, in tree order with an explicit stack. Returns the fragment of the anchor node, or -1.
    private int SelectAnchor(int root, int scroller, BlockAxis axis, double top, double bottom)
    {
        FragmentTree tree = _page.Fragments;
        int depth = 0;
        AnchorPush(ref depth, root, tree.FirstChildOf(root), true, top, bottom);
        while (depth > 0)
        {
            int c = _anchorCursor[depth - 1];
            if (c < 0)
            {
                int done = _anchorStack[depth - 1];
                bool opaque = _anchorOpaque[depth - 1];
                depth--;
                if (depth > 0 && !opaque)
                {
                    return done; // partially visible, and nothing below it qualified
                }

                continue;
            }

            _anchorCursor[depth - 1] = tree.NextSiblingOf(c);
            double from = _anchorTop[depth - 1], to = _anchorBottom[depth - 1];
            FragmentKind kind = (FragmentKind)tree.KindOf(c);
            if (kind is FragmentKind.Line or FragmentKind.Column)
            {
                AnchorPush(ref depth, c, tree.FirstChildOf(c), true, from, to);
                continue;
            }

            Box box = tree.Make(c).Box;
            if (box.IsNull)
            {
                continue;
            }

            if (kind == FragmentKind.Text)
            {
                if (AnchorVisibility(c, axis, from, to) < 2)
                {
                    return c;
                }

                continue;
            }

            if (box.IsAnonymous || (box.Kind == BoxKind.Inline))
            {
                AnchorPush(ref depth, c, tree.FirstChildOf(c), true, from, to); // not a candidate itself: a non-atomic inline or an anonymous box
                continue;
            }

            if (AnchorExcluded(c, in box.Values, scroller))
            {
                continue;
            }

            int vis = AnchorVisibility(c, axis, from, to);
            if (vis == 3)
            {
                // A box of no height is not itself in view, but what it holds can be (a float or a positioned box outside it).
                AnchorPush(ref depth, c, tree.FirstChildOf(c), true, from, to);
                continue;
            }

            if (vis == 2)
            {
                continue;
            }

            if (vis == 0 || tree.FirstChildOf(c) < 0 || IsTextField(in box.Values))
            {
                return c;
            }

            if (ClipsAnchorContent(c, in box.Values))
            {
                Rect port = InFlowAxis(axis, _hits.AbsoluteBox(c));
                from = Math.Max(from, port.Y);
                to = Math.Min(to, port.Bottom);
            }

            AnchorPush(ref depth, c, tree.FirstChildOf(c), false, from, to);
        }

        return -1;
    }

    private void AnchorPush(ref int depth, int fragment, int firstChild, bool opaque, double top, double bottom)
    {
        if (depth == _anchorStack.Length)
        {
            Array.Resize(ref _anchorStack, depth * 2);
            Array.Resize(ref _anchorCursor, depth * 2);
            Array.Resize(ref _anchorOpaque, depth * 2);
            Array.Resize(ref _anchorTop, depth * 2);
            Array.Resize(ref _anchorBottom, depth * 2);
        }

        _anchorStack[depth] = fragment;
        _anchorCursor[depth] = firstChild;
        _anchorOpaque[depth] = opaque;
        _anchorTop[depth] = top;
        _anchorBottom[depth] = bottom;
        depth++;
    }

    // 0 fully visible, 1 partially visible, 2 fully clipped, 3 of no height, in the scroller's optimal viewing region [top, bottom] (layout space).
    private int AnchorVisibility(int f, BlockAxis axis, double top, double bottom)
    {
        Rect bounds = AnchorBounds(f, axis);
        double t = bounds.Y, b = bounds.Bottom;
        if (b <= t)
        {
            Box box = _page.Fragments.Make(f).Box;
            return !box.IsNull && ClipsAnchorContent(f, in box.Values) ? 2 : 3;
        }

        if (b <= top || t >= bottom)
        {
            return 2;
        }

        return t >= top && b <= bottom ? 0 : 1;
    }

    // §2.1 "excluded subtree".
    private bool AnchorExcluded(int f, in ComputedValues v, int scroller)
    {
        if (v.OverflowAnchor == OverflowAnchorKind.None || v.Display == DisplayType.None || v.Position is PositionKind.Fixed or PositionKind.Sticky)
        {
            return true;
        }

        if (v.Position == PositionKind.Absolute)
        {
            FragmentTree tree = _page.Fragments;
            // The viewport's scroller is the root fragment, and every box that does not stay with the screen is inside it.
            for (int a = _hits.ContainingOf(f); scroller != 0; a = tree.ParentOf(a))
            {
                if (a == scroller)
                {
                    return false;
                }

                if (a < 0)
                {
                    return true; // the containing block is outside the scroller
                }
            }
        }

        return false;
    }

    // Called after layout, before the scroll positions are clamped: moves each anchored scroller by the movement of its anchor.
    private void ApplyAnchors()
    {
        int count = _anchorCount;
        _anchorCount = 0;
        FragmentTree tree = _page.Fragments;
        if (count > 0)
        {
            FindFlowChanges();
        }

        for (int i = 0; i < count; i++)
        {
            AnchorRecord r = _anchors[i];
            if (r.SnapOnly)
            {
                continue;
            }

            Node sNode = _snap!.ToNode(r.Scroller), aNode = _snap.ToNode(r.Anchor);
            if (sNode.IsNull || aNode.IsNull)
            {
                continue;
            }

            StyledNode sn = _page.Styled.FindBySource(sNode.Index), an = _page.Styled.FindBySource(aNode.Index);
            Box ab = an.IsNull ? default : _page.Boxes.PrincipalBox(an);
            Box sb = sn.IsNull ? default : _page.Boxes.PrincipalBox(sn);
            if (ab.IsNull || sb.IsNull || AnchorPathHash(an, sn) != r.PathHash || sb.Values.OverflowAnchor != OverflowAnchorKind.Auto || OptedOut(an, sn))
            {
                continue;
            }

            Fragment af = AnchorFragment(ab), sf = tree.FragmentOf(sb);
            if (af.IsNull || sf.IsNull)
            {
                continue;
            }

            // An adjustment would end a smooth scroll that is on its way.
            if (_flowChangedIn.Contains(sn.SourceIndex) || IsScrollingSmoothly(r.Viewport, sNode))
            {
                continue;
            }

            BlockAxis axis = BlockAxisOf(in sb.Values);
            double origin = r.Viewport ? BlockStartOf(axis, new Rect(0, 0, _hits.ViewportWidth, _hits.ViewportHeight)) : 0;
            if (!r.Viewport)
            {
                origin = BlockStartOf(axis, PaddingBoxOf(sf.Index));
            }

            double start = AnchorStart(af.Index, axis) - origin;
            double delta = start - r.Start;
            if (delta == 0)
            {
                continue;
            }

            (_anchoring, _anchorFromX, _anchorFromY) = (true, r.OldX, r.OldY);
            double x = r.OldX + (axis == BlockAxis.Right ? delta : axis == BlockAxis.Left ? -delta : 0);

            // Taken from the new position, so that an anchor kept at the same place in view lands on it without rounding left over.
            double y = axis == BlockAxis.Down ? start - (r.Start - r.OldY) : r.OldY;
            bool moved = r.Viewport ? MoveViewport(x, y) : MoveContainer(sf.Index, x, y);
            _anchoring = false;
            if (moved)
            {
                BoxScrollState(r.Viewport, r.Viewport ? -1 : sf.Index, out double nx, out double ny, out _);
                DropUndoneAnchoring(r.Viewport ? _page.Document.Root : sNode, nx, ny);
            }
        }

        ResnapAll(count, animate: true);
    }

    // Snaps every snap container after a layout. Records say where a container rested before the edits: it goes back to the same areas when they
    // still align, and to the nearest snap position otherwise. A container with no record (new, or its snap type was just set) goes to the
    // nearest snap position, unless a smooth scroll is moving it. With animate, that last move follows the box's own scroll-behavior.
    private void ResnapAll(int count, bool animate = false)
    {
        FragmentTree tree = _page.Fragments;
        if (tree.Count == 0)
        {
            return;
        }

        for (int i = 0; i < count; i++)
        {
            AnchorRecord r = _anchors[i];
            if (r.SnapOnly)
            {
                ResnapRecord(in r);
            }
        }

        if (_smoothCount > 0)
        {
            return;
        }

        if (_page.Boxes.Root.Values.ScrollSnapType != ScrollSnapAxis.None && !HasSnapRecord(count, true, default))
        {
            ResnapNearest(true, -1, animate);
        }

        for (int f = 0, n = MayHaveSnapContainers ? tree.Count : 0; f < n; f++)
        {
            // The style is asked first: the hit tester would read the chain of every fragment.
            Fragment candidate = tree.Make(f);
            if (!tree.IsDead(f) && !candidate.Box.IsNull && candidate.Box.Values.ScrollSnapType != ScrollSnapAxis.None && _hits.IsSnapContainer(f) && !HasSnapRecord(count, false, tree.Make(f).Box.Node))
            {
                ResnapNearest(false, f, animate);
            }
        }
    }

    // Looking for snap containers passes over every fragment: a page whose styles never named one is spared that.
    private bool MayHaveSnapContainers => _page.Styled.Styles.HasScrollSnap;

    private bool HasSnapRecord(int count, bool viewport, StyledNode scroller)
    {
        for (int i = 0; i < count; i++)
        {
            if (_anchors[i].SnapOnly && _anchors[i].Viewport == viewport)
            {
                if (viewport)
                {
                    return true;
                }

                Node n = _snap!.ToNode(_anchors[i].Scroller);
                if (!n.IsNull && !scroller.IsNull && n.Index == scroller.SourceIndex)
                {
                    return true;
                }
            }
        }

        return false;
    }

    private void ResnapNearest(bool viewport, int fragment, bool animate)
    {
        BoxScrollState(viewport, fragment, out double ox, out double oy, out ScrollRange range);
        double tx = ox, ty = oy;
        SnapDestination(viewport, fragment, in range, true, true, ref tx, ref ty);
        if (animate && ScrollBoxValues(viewport, fragment).ScrollBehavior == ScrollBehaviorKind.Smooth)
        {
            Node node = viewport ? default : NodeOfFragment(fragment);
            if ((SnapScroll(tx) != ox || SnapScroll(ty) != oy) && !IsScrollingSmoothly(viewport, node))
            {
                StartSmooth(viewport, node, ox, oy, SnapScroll(tx), SnapScroll(ty));
            }

            return;
        }

        MoveSnapped(viewport, fragment, ox, oy, tx, ty);
    }

    private void MoveSnapped(bool viewport, int fragment, double ox, double oy, double tx, double ty)
    {
        // The same whole device pixels a script's scroll comes to rest on.
        tx = SnapScroll(tx);
        ty = SnapScroll(ty);
        if (tx == ox && ty == oy)
        {
            return;
        }

        // A re-snap is a scroll of its own, done at once, so it ends with scrollend (CSSOM View "perform a scroll").
        if (viewport)
        {
            if (MoveViewport(tx, ty))
            {
                FireScrollEnd(_page.Document.Root);
            }
        }
        else if (MoveContainer(fragment, tx, ty) && NodeOfFragment(fragment) is { IsNull: false } n)
        {
            FireScrollEnd(n);
        }
    }

    private void ResnapRecord(in AnchorRecord r)
    {
        int fragment = -1;
        if (!r.Viewport)
        {
            Node sNode = _snap!.ToNode(r.Scroller);
            StyledNode sn = sNode.IsNull ? default : _page.Styled.FindBySource(sNode.Index);
            Box sb = sn.IsNull ? default : _page.Boxes.PrincipalBox(sn);
            Fragment sf = sb.IsNull ? default : _page.Fragments.FragmentOf(sb);
            if (sf.IsNull || !_hits.IsSnapContainer(sf.Index))
            {
                return;
            }

            fragment = sf.Index;
        }

        BoxScrollState(r.Viewport, fragment, out double ox, out double oy, out ScrollRange range);
        // The areas the container rested on, when they still exist and still align. §4.1.2: when both cannot be shown at once the block axis wins.
        int ax = AreaFragment(r.Anchor), ay = AreaFragment(r.AreaY);
        double tx = ox, ty = oy;
        bool haveY = false;
        if (ay >= 0)
        {
            AreaPositions(r.Viewport, fragment, in range, ay, out _, out double cy, out _, out bool alignsY);
            if (alignsY)
            {
                ty = StaysCovered(r.Viewport, fragment, ay, false, r.AreaTop, oy) ? oy : cy;
                haveY = true;
            }
        }

        bool haveX = false;
        if (ax >= 0)
        {
            AreaPositions(r.Viewport, fragment, in range, ax, out double cx, out _, out bool alignsX, out _);
            if (alignsX)
            {
                tx = StaysCovered(r.Viewport, fragment, ax, true, r.AreaLeft, ox) ? ox : cx;
                haveX = true;
            }
        }

        if (haveX && haveY && !AreaShown(r.Viewport, fragment, in range, ax, tx, ty) && !AreaShown(r.Viewport, fragment, in range, ay, tx, ty))
        {
            // §4.1.2: the focused box is kept in view first, then the targeted one; with neither the block axis wins.
            if (IsFocusedArea(ax) != IsFocusedArea(ay) ? IsFocusedArea(ax) : IsTargetArea(ax) && !IsTargetArea(ay))
            {
                haveY = false;
                ty = oy;
            }
            else
            {
                haveX = false;
                tx = ox;
            }
        }

        if (!haveX || !haveY)
        {
            SnapDestination(r.Viewport, fragment, in range, !haveX, !haveY, ref tx, ref ty);
        }

        ulong key = r.Viewport ? 0 : r.Scroller.Key;
        MutableNode[] snapped = _snapChoices.TryGetValue(key, out SnapChoice choice) ? choice.Snapped : [];
        MoveSnapped(r.Viewport, fragment, ox, oy, tx, ty);
        BoxScrollState(r.Viewport, fragment, out double nx, out double ny, out _);
        RememberSnapChoice(r.Viewport, r.Scroller, r.Anchor, r.AreaY, nx, ny, snapped);
    }

    // CSS Scroll Snap 1 §5.2.2: an area that has not moved and still covers the snapport leaves the scroll where it is, which is a snap
    // position however its alignment changed.
    private bool StaysCovered(bool viewport, int fragment, int area, bool horizontal, double before, double offset) =>
        SnapAreaBounds(area, viewport ? -1 : fragment, out Rect a) && Math.Abs((horizontal ? a.X : a.Y) - before) <= 0.01
        && CoveringLength(viewport, fragment, area, horizontal, offset) > 0;

    // The length on one axis of an area that is larger than the snapport and covers it at the offset, or 0.
    private double CoveringLength(bool viewport, int fragment, int area, bool horizontal, double offset)
    {
        if (!SnapAreaBounds(area, viewport ? -1 : fragment, out Rect a))
        {
            return 0;
        }

        ref readonly ComputedValues cv = ref ScrollBoxValues(viewport, fragment);
        ref readonly ComputedValues av = ref _page.Boxes.Make(_page.Fragments.BoxOf(area)).Values;
        Rect port = viewport ? _queries.ViewportRect() : _queries.ScrollportLayoutOf(fragment);
        double near = horizontal ? (viewport ? 0 : port.X) + PaddingOf(cv.ScrollPaddingLeft, port.Width) : (viewport ? 0 : port.Y) + PaddingOf(cv.ScrollPaddingTop, port.Height);
        double far = horizontal ? (viewport ? 0 : port.X) + port.Width - PaddingOf(cv.ScrollPaddingRight, port.Width) : (viewport ? 0 : port.Y) + port.Height - PaddingOf(cv.ScrollPaddingBottom, port.Height);
        double start = horizontal ? a.X - av.ScrollMarginLeft : a.Y - av.ScrollMarginTop;
        double end = horizontal ? a.Right + av.ScrollMarginRight : a.Bottom + av.ScrollMarginBottom;
        return end - start > far - near + 0.01 && start <= near + offset + 0.01 && end >= far + offset - 0.01 ? end - start : 0;
    }

    // True when the fragment's element is the focused element or contains it.
    private bool IsFocusedArea(int fragment)
    {
        if (fragment < 0 || _focused.IsNull)
        {
            return false;
        }

        StyledNode n = _page.Fragments.Make(fragment).Box.Node;
        if (n.IsNull || n.SourceIndex < 0)
        {
            return false;
        }

        Node area = _page.Document.GetNode(n.SourceIndex);
        for (Node f = _focused; !f.IsNull; f = f.Parent)
        {
            if (f.Index == area.Index)
            {
                return true;
            }
        }

        return false;
    }

    private int AreaFragment(MutableNode node)
    {
        if (node.IsNull)
        {
            return -1;
        }

        Node n = _snap!.ToNode(node);
        StyledNode sn = n.IsNull ? default : _page.Styled.FindBySource(n.Index);
        Box b = sn.IsNull ? default : _page.Boxes.PrincipalBox(sn);
        Fragment f = b.IsNull ? default : _page.Fragments.FragmentOf(b);
        return f.IsNull ? -1 : f.Index;
    }

    private bool AreaShown(bool viewport, int fragment, in ScrollRange range, int area, double offX, double offY)
    {
        ref readonly ComputedValues cv = ref ScrollBoxValues(viewport, fragment);
        double portX, portY, portW, portH;
        if (viewport)
        {
            Rect vp = _queries.ViewportRect();
            portX = portY = 0;
            portW = vp.Width;
            portH = vp.Height;
        }
        else
        {
            Rect sp = _queries.ScrollportLayoutOf(fragment);
            portX = sp.X;
            portY = sp.Y;
            portW = sp.Width;
            portH = sp.Height;
        }

        double pl = PaddingOf(cv.ScrollPaddingLeft, portW), pr = PaddingOf(cv.ScrollPaddingRight, portW);
        double pt = PaddingOf(cv.ScrollPaddingTop, portH), pb = PaddingOf(cv.ScrollPaddingBottom, portH);
        SnapAreaBounds(area, viewport ? -1 : fragment, out Rect a);
        ref readonly ComputedValues av = ref _page.Boxes.Make(_page.Fragments.BoxOf(area)).Values;
        a = new Rect(a.X - av.ScrollMarginLeft, a.Y - av.ScrollMarginTop, a.Width + av.ScrollMarginLeft + av.ScrollMarginRight, a.Height + av.ScrollMarginTop + av.ScrollMarginBottom);
        return SnapAreaVisible(in a, offX, offY, portX, portY, portW, portH, pl, pr, pt, pb, in range);
    }
}
