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
        public bool SnapOnly;
    }

    private AnchorRecord[] _anchors = new AnchorRecord[8];
    private int _anchorCount;
    private int[] _anchorScrollers = new int[8];
    private int[] _anchorStack = new int[64];
    private int[] _anchorCursor = new int[64];
    private bool[] _anchorOpaque = new bool[64];

    // Called before the edits of a flush are applied, while the page still shows the old layout.
    private void CaptureAnchors()
    {
        _anchorCount = 0;
        if (_mutable is null || _snap is null)
        {
            return;
        }

        _hits.EnsureBuilt();
        FragmentTree tree = _page.Fragments;
        if (tree.Count == 0)
        {
            return;
        }

        ViewportOffset(out double vx, out double vy);
        if (vy != 0)
        {
            ref readonly ComputedValues rv = ref _page.Boxes.Root.Values;
            if (rv.OverflowAnchor == OverflowAnchorKind.Auto && rv.WritingMode == WritingModeKind.HorizontalTb)
            {
                double pt = PaddingOf(rv.ScrollPaddingTop, _hits.ViewportHeight), pb = PaddingOf(rv.ScrollPaddingBottom, _hits.ViewportHeight);
                RecordAnchor(0, true, 0, vx, vy, vy + pt, vy + _hits.ViewportHeight - pb);
            }
        }

        int n = _page.Scroll.CollectScrolled(_page.Styled, ref _anchorScrollers);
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
            if (v.OverflowAnchor != OverflowAnchorKind.Auto || v.WritingMode != WritingModeKind.HorizontalTb)
            {
                continue;
            }

            (double ox, double oy) = _page.Scroll.GetOffset(tree, box);
            if (oy == 0)
            {
                continue; // §2.2.2: a scroller at its origin is not anchored
            }

            Rect abs = _hits.AbsoluteBox(f.Index);
            Insets border = tree.BorderOf(f.Index);
            double origin = abs.Y + border.Top;
            double h = abs.Height - border.Top - border.Bottom;
            double pt = PaddingOf(v.ScrollPaddingTop, h), pb = PaddingOf(v.ScrollPaddingBottom, h);
            RecordAnchor(f.Index, false, origin, ox, oy, origin + oy + pt, origin + oy + h - pb, sn);
        }

        CaptureSnaps();
    }

    // CSS Scroll Snap 1 §6.3: a snap container that rests on a snap position is snapped again after layout changed where the positions are.
    private void CaptureSnaps()
    {
        FragmentTree tree = _page.Fragments;
        ViewportOffset(out double vx, out double vy);
        if (_page.Boxes.Root.Values.ScrollSnapType != ScrollSnapAxis.None && RestsOnSnap(true, -1, vx, vy))
        {
            AddSnapRecord(true, _page.Boxes.Root.Node, vx, vy);
        }

        int n = _page.Scroll.CollectScrolled(_page.Styled, ref _anchorScrollers);
        for (int i = 0; i < n; i++)
        {
            StyledNode sn = _page.Styled.Make(_anchorScrollers[i]);
            Box box = _page.Boxes.PrincipalBox(sn);
            if (box.IsNull || box.Values.ScrollSnapType == ScrollSnapAxis.None)
            {
                continue;
            }

            Fragment f = tree.FragmentOf(box);
            if (f.IsNull || !_hits.IsScrollContainer(f.Index))
            {
                continue;
            }

            (double ox, double oy) = _page.Scroll.GetOffset(tree, box);
            if (RestsOnSnap(false, f.Index, ox, oy))
            {
                AddSnapRecord(false, sn, ox, oy);
            }
        }
    }

    private bool RestsOnSnap(bool viewport, int fragment, double x, double y)
    {
        BoxScrollState(viewport, fragment, out _, out _, out ScrollRange r);
        double tx = x, ty = y;
        SnapDestination(viewport, fragment, in r, true, true, ref tx, ref ty);
        return Math.Abs(tx - x) < 0.01 && Math.Abs(ty - y) < 0.01;
    }

    private void AddSnapRecord(bool viewport, StyledNode scroller, double x, double y)
    {
        if (scroller.IsNull || scroller.SourceIndex < 0)
        {
            return;
        }

        if (_anchorCount == _anchors.Length)
        {
            Array.Resize(ref _anchors, _anchors.Length * 2);
        }

        _anchors[_anchorCount++] = new AnchorRecord { SnapOnly = true, Viewport = viewport, Scroller = _snap!.ToMutable(_page.Document.GetNode(scroller.SourceIndex)), OldX = x, OldY = y };
    }

    private void RecordAnchor(int scrollerFragment, bool viewport, double origin, double ox, double oy, double top, double bottom, StyledNode scrollerNode = default)
    {
        int anchor = SelectAnchor(scrollerFragment, top, bottom);
        if (anchor < 0)
        {
            return;
        }

        FragmentTree tree = _page.Fragments;
        Box ab = tree.Make(anchor).Box;
        StyledNode an = ab.Node;
        StyledNode root = viewport ? _page.Boxes.Root.Node : scrollerNode;
        if (an.IsNull || an.SourceIndex < 0 || root.IsNull || root.SourceIndex < 0)
        {
            return;
        }

        if (_anchorCount == _anchors.Length)
        {
            Array.Resize(ref _anchors, _anchors.Length * 2);
        }

        _anchors[_anchorCount++] = new AnchorRecord
        {
            Viewport = viewport,
            Scroller = _snap!.ToMutable(_page.Document.GetNode(root.SourceIndex)),
            Anchor = _snap.ToMutable(_page.Document.GetNode(an.SourceIndex)),
            Start = AnchorStart(anchor) - origin,
            OldX = ox,
            OldY = oy,
            PathHash = AnchorPathHash(an, root),
        };
    }

    // The top of the anchor's scroll anchoring bounding rect: its first fragment, border box united with scrollable overflow, in layout space.
    private double AnchorStart(int fragment)
    {
        FragmentTree tree = _page.Fragments;
        Fragment first = tree.FragmentOf(tree.Make(fragment).Box);
        int f = first.IsNull ? fragment : first.Index;
        Rect abs = _hits.AbsoluteBox(f);
        Rect ov = tree.OverflowOf(f);
        return abs.Y + Math.Min(0, ov.Y);
    }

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
            if (n.Equals(scroller))
            {
                break;
            }

            n = n.Parent;
        }

        return h.ToHashCode();
    }

    // §2.1 candidate examination, in tree order with an explicit stack. Returns the fragment of the anchor node, or -1.
    private int SelectAnchor(int scroller, double top, double bottom)
    {
        FragmentTree tree = _page.Fragments;
        int depth = 0;
        AnchorPush(ref depth, scroller, tree.FirstChildOf(scroller), true);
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
            FragmentKind kind = (FragmentKind)tree.KindOf(c);
            if (kind is FragmentKind.Line or FragmentKind.Column)
            {
                AnchorPush(ref depth, c, tree.FirstChildOf(c), true);
                continue;
            }

            Box box = tree.Make(c).Box;
            if (box.IsNull)
            {
                continue;
            }

            if (kind == FragmentKind.Text)
            {
                if (AnchorVisibility(c, top, bottom) != 2)
                {
                    return c;
                }

                continue;
            }

            if (box.IsAnonymous || (box.Kind == BoxKind.Inline))
            {
                AnchorPush(ref depth, c, tree.FirstChildOf(c), true); // not a candidate itself: a non-atomic inline or an anonymous box
                continue;
            }

            if (AnchorExcluded(c, in box.Values, scroller))
            {
                continue;
            }

            int vis = AnchorVisibility(c, top, bottom);
            if (vis == 2)
            {
                continue;
            }

            if (vis == 0 || _hits.IsScrollContainer(c) || tree.FirstChildOf(c) < 0)
            {
                return c;
            }

            AnchorPush(ref depth, c, tree.FirstChildOf(c), false);
        }

        return -1;
    }

    private void AnchorPush(ref int depth, int fragment, int firstChild, bool opaque)
    {
        if (depth == _anchorStack.Length)
        {
            Array.Resize(ref _anchorStack, depth * 2);
            Array.Resize(ref _anchorCursor, depth * 2);
            Array.Resize(ref _anchorOpaque, depth * 2);
        }

        _anchorStack[depth] = fragment;
        _anchorCursor[depth] = firstChild;
        _anchorOpaque[depth] = opaque;
        depth++;
    }

    // 0 fully visible, 1 partially visible, 2 fully clipped, in the scroller's optimal viewing region [top, bottom] (layout space).
    private int AnchorVisibility(int f, double top, double bottom)
    {
        FragmentTree tree = _page.Fragments;
        Rect abs = _hits.AbsoluteBox(f);
        Rect ov = tree.OverflowOf(f);
        double t = abs.Y + Math.Min(0, ov.Y);
        double b = abs.Y + Math.Max(abs.Height, ov.Bottom);
        bool empty = b <= t;
        if (b < top || t > bottom || (!empty && (b <= top || t >= bottom)))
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
            for (int a = _hits.ContainingOf(f); ; a = tree.ParentOf(a))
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
        if (count == 0)
        {
            return;
        }

        _hits.EnsureBuilt();
        FragmentTree tree = _page.Fragments;
        for (int i = 0; i < count; i++)
        {
            AnchorRecord r = _anchors[i];
            if (r.SnapOnly)
            {
                ResnapAfterLayout(in r);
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
            if (ab.IsNull || sb.IsNull || AnchorPathHash(an, sn) != r.PathHash)
            {
                continue;
            }

            Fragment af = tree.FragmentOf(ab), sf = tree.FragmentOf(sb);
            if (af.IsNull || sf.IsNull)
            {
                continue;
            }

            double origin = 0;
            if (!r.Viewport)
            {
                origin = _hits.AbsoluteBox(sf.Index).Y + tree.BorderOf(sf.Index).Top;
            }

            double delta = AnchorStart(af.Index) - origin - r.Start;
            if (delta == 0)
            {
                continue;
            }

            if (r.Viewport)
            {
                MoveViewport(r.OldX, r.OldY + delta);
            }
            else
            {
                MoveContainer(sf.Index, r.OldX, r.OldY + delta);
            }
        }
    }

    private void ResnapAfterLayout(in AnchorRecord r)
    {
        Node sNode = _snap!.ToNode(r.Scroller);
        StyledNode sn = sNode.IsNull ? default : _page.Styled.FindBySource(sNode.Index);
        Box sb = sn.IsNull ? default : _page.Boxes.PrincipalBox(sn);
        Fragment sf = sb.IsNull ? default : _page.Fragments.FragmentOf(sb);
        if (sf.IsNull)
        {
            return;
        }

        int fragment = r.Viewport ? -1 : sf.Index;
        BoxScrollState(r.Viewport, fragment, out double ox, out double oy, out ScrollRange range);
        double tx = ox, ty = oy;
        SnapDestination(r.Viewport, fragment, in range, true, true, ref tx, ref ty);
        if (tx == ox && ty == oy)
        {
            return;
        }

        if (r.Viewport)
        {
            MoveViewport(tx, ty);
        }
        else
        {
            MoveContainer(fragment, tx, ty);
        }
    }
}
