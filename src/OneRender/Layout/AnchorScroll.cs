using OneRender.Painting;
using OneRender.Style;
using OneRender.Tree;

namespace OneRender.Layout;

/// <summary>
/// How far scrolling and sticky positioning currently carry an anchor box from where layout put it, as seen by a box anchored to it
/// (CSS Anchor Positioning 1 §3.5, default scroll shift). Layout measures the anchor with it; painting and hit testing move the box by the
/// difference between what it is now and what layout used. Both fragments are walked up only as far as what moves the two alike.
/// </summary>
internal static class AnchorScroll
{
    private const int MaxSteps = 4096;
    private const int MaxSticky = 16;
    private const int MaxChain = 8;

    /// <param name="tree">The laid-out fragments.</param>
    /// <param name="scroll">The scroll positions.</param>
    /// <param name="anchor">The anchor's fragment.</param>
    /// <param name="containing">The fragment of the anchored box's containing block, -1 for the initial one.</param>
    /// <param name="fixedBox">Whether the anchored box stays still in the viewport.</param>
    /// <param name="vpSource">The box whose overflow the viewport took over, or -1.</param>
    /// <param name="vw">The viewport width.</param>
    /// <param name="vh">The viewport height.</param>
    /// <param name="dx">The horizontal displacement: sticky offsets less scroll offsets.</param>
    /// <param name="dy">The vertical displacement.</param>
    /// <param name="layingOut">Whether the tree is still being laid out.</param>
    /// <param name="turned">Whether the tree being laid out holds a vertical writing mode's flow frame, whose axes are not the page's.</param>
    /// <returns>Whether anything that scrolls or sticks lies between the two, so the displacement can change without a layout.</returns>
    public static bool Of(FragmentTree tree, ScrollState scroll, int anchor, int containing, bool fixedBox, int vpSource, double vw, double vh, out double dx, out double dy, bool layingOut = false, bool turned = false) =>
        Of(tree, scroll, anchor, containing, fixedBox, vpSource, vw, vh, out dx, out dy, layingOut, turned, chain: 0);

    private static bool Of(FragmentTree tree, ScrollState scroll, int anchor, int containing, bool fixedBox, int vpSource, double vw, double vh, out double dx, out double dy, bool layingOut, bool turned, int chain)
    {
        dx = dy = 0;
        bool depends = false;
        BoxTree boxes = tree.Boxes;
        Span<int> sticky = stackalloc int[MaxSticky];
        int stickies = 0;
        bool underFixed = false;
        bool inside = false;
        for (int f = anchor, steps = 0; f >= 0 && steps < MaxSteps; f = tree.ParentOf(f), steps++)
        {
            inside |= f != anchor && IsAncestorOrSelf(tree, f, containing);
            if ((FragmentKind)tree.KindOf(f) != FragmentKind.Box || tree.BoxOf(f) < 0)
            {
                continue;
            }

            int bi = tree.BoxOf(f);
            Box b = boxes.Make(bi);
            if (b.IsAnonymous)
            {
                continue;
            }

            ref readonly ComputedValues v = ref b.Values;
            underFixed |= v.Position == PositionKind.Fixed;
            if (inside)
            {
                continue; // what moves from here up moves both boxes; only a fixed box further up still matters
            }

            if (v.Position == PositionKind.Sticky && stickies < MaxSticky)
            {
                sticky[stickies++] = f;
            }

            if (f != anchor && bi != vpSource && v.IsScrollContainer)
            {
                Offsets(tree, scroll, f, out double sx, out double sy, turned);
                depends = true;
                dx -= sx;
                dy -= sy;
            }

            // Transforms 1 §2: what moved inside a transformed box moves on screen by the same distance carried through its transform
            // (its linear part; the translation and origin move both ends alike). The anchor's own transform does not apply to where it sits.
            if (f != anchor && v.HasTransform && (dx != 0 || dy != 0))
            {
                Rect own = tree.BorderBoxOf(f);
                var area = new RectF(0, 0, (float)own.Width, (float)own.Height);
                if (TransformGeometry.Compute(in v, in area, in area, out System.Numerics.Matrix4x4 m))
                {
                    (dx, dy) = ((m.M11 * dx) + (m.M21 * dy), (m.M12 * dx) + (m.M22 * dy));
                }
            }

            // An anchor that itself follows its default anchor (or sits in a box that does) has moved by its own default scroll shift.
            // The chain of such anchors is as long as a page cares to make it, so only its first links are followed.
            if (chain < MaxChain && tree.AnyScrollShift && tree.ScrollShiftBoxOf(f) >= 0 && v.Position is PositionKind.Absolute or PositionKind.Fixed)
            {
                int next = tree.FirstFragmentOfBox(tree.ScrollShiftBoxOf(f));
                if (next >= 0)
                {
                    int held = ContainingBlockOf(tree, f, v.Position);
                    depends |= Of(tree, scroll, next, held, v.Position == PositionKind.Fixed && held < 0, vpSource, vw, vh, out double sx, out double sy, layingOut, turned, chain + 1);
                    (double usedX, double usedY) = tree.ScrollShiftUsedOf(f);
                    int axes = tree.ScrollShiftAxesOf(f);
                    dx += (axes & 1) != 0 ? sx - usedX : 0;
                    dy += (axes & 2) != 0 ? sy - usedY : 0;
                }
            }
        }

        depends |= stickies > 0;

        // Outermost first, so a sticky box inside another is measured where the outer one has carried it.
        double bx = 0, by = 0;
        Span<double> stuckX = stackalloc double[stickies], stuckY = stackalloc double[stickies];
        for (int i = stickies - 1; i >= 0; i--)
        {
            Sticky(tree, scroll, sticky[i], vpSource, vw, vh, sticky[(i + 1)..stickies], stuckX[(i + 1)..], stuckY[(i + 1)..], ref bx, ref by);
            (stuckX[i], stuckY[i]) = (bx, by);
        }

        dx += bx;
        dy += by;
        if (fixedBox && !underFixed)
        {
            // While the tree is being laid out its overflow is not known yet, and clamping to it would cut the scroll short; the position was
            // clamped when it was set, and a layout that shrinks the page clamps it again, which lays out anew.
            ScrollRange page = layingOut ? default : ScrollState.GetViewportRange(tree, vw, vh);
            dx -= layingOut ? scroll.ViewportX : page.ClampX(scroll.ViewportX);
            dy -= layingOut ? scroll.ViewportY : page.ClampY(scroll.ViewportY);
            depends = true;
        }

        return depends;
    }

    /// <summary>The fragment of the containing block of an out-of-flow fragment, or -1 for the initial one (a fixed box no box holds).</summary>
    public static int ContainingBlockOf(FragmentTree tree, int f, PositionKind position)
    {
        for (int a = tree.ParentOf(f); a >= 0; a = tree.ParentOf(a))
        {
            if ((FragmentKind)tree.KindOf(a) != FragmentKind.Box)
            {
                continue;
            }

            ref readonly ComputedValues av = ref tree.Boxes.Make(tree.BoxOf(a)).Values;
            // Transforms 1 §2 and Filter Effects 1 §5: a transform, perspective, filter or will-change that implies one makes its box the
            // containing block of fixed boxes as well as absolute ones, so a fixed box scrolls with the scroll container that is that block.
            bool formsBlock = av.CreatesTransformContext || (av.CreatesFilterContainingBlock && a != 0);
            if (position == PositionKind.Fixed)
            {
                if (formsBlock)
                {
                    return a;
                }

                continue;
            }

            if (a == 0 || av.Position != PositionKind.Static || formsBlock)
            {
                return a;
            }
        }

        return -1;
    }

    private static bool IsAncestorOrSelf(FragmentTree tree, int ancestor, int f)
    {
        for (int p = f, n = 0; p >= 0 && n < MaxSteps; p = tree.ParentOf(p), n++)
        {
            if (p == ancestor)
            {
                return true;
            }
        }

        return false;
    }

    private static void Offsets(FragmentTree tree, ScrollState scroll, int f, out double x, out double y, bool turned = false)
    {
        x = y = 0;
        BoxTree boxes = tree.Boxes;
        int bi = tree.BoxOf(f);
        int node = boxes.NodeIndexOf(bi);
        if (node < 0)
        {
            return;
        }

        if (turned)
        {
            // The ranges of a tree in a flow frame would clamp the page's x against the frame's x; the position was clamped when it was set.
            int turnedGeneration = boxes.Styled.GenerationOf(node);
            x = scroll.RequestedX(node, turnedGeneration);
            y = scroll.RequestedY(node, turnedGeneration);
            return;
        }

        ScrollRange range = ScrollRange.Of(tree, f, in boxes.Make(bi).Values);
        if (range.CanScroll)
        {
            int generation = boxes.Styled.GenerationOf(node);
            x = range.ClampX(scroll.RequestedX(node, generation));
            y = range.ClampY(scroll.RequestedY(node, generation));
        }
    }

    private static void Origin(FragmentTree tree, int f, out double x, out double y)
    {
        x = y = 0;
        for (int p = f, n = 0; p >= 0 && n < MaxSteps; p = tree.ParentOf(p), n++)
        {
            Rect r = tree.BorderBoxOf(p);
            x += r.X;
            y += r.Y;
        }
    }

    // The sticky offset of fragment f (CSS Position 3 §3.4), added to what the sticky boxes around it have moved (bx, by).
    private static void Sticky(FragmentTree tree, ScrollState scroll, int f, int vpSource, double vw, double vh,
        ReadOnlySpan<int> outer, ReadOnlySpan<double> outerX, ReadOnlySpan<double> outerY, ref double bx, ref double by)
    {
        int p = StickyPositioning.ContainingBlockOf(tree, f);
        if (p < 0)
        {
            return;
        }

        BoxTree boxes = tree.Boxes;
        ref readonly ComputedValues v = ref boxes.Make(tree.BoxOf(f)).Values;
        int across = StickyScrollerOf(tree, p, vpSource, vertical: false), down = StickyScrollerOf(tree, p, vpSource, vertical: true);
        StickyPortOf(tree, scroll, across, vw, vh, out Rect port, out double sx, out double sy);
        if (down != across)
        {
            StickyPortOf(tree, scroll, down, vw, vh, out Rect other, out _, out sy);
            port = new Rect(port.X, other.Y, port.Width, other.Height);
        }

        Rect pb = tree.BorderBoxOf(p);
        Insets pBorder = tree.BorderOf(p), pPad = tree.PaddingOf(p);
        double cbW = Math.Max(0, pb.Width - pBorder.Horizontal - pPad.Horizontal);
        double cbH = Math.Max(0, pb.Height - pBorder.Vertical - pPad.Vertical), cbRectW = cbW;
        double fromX = 0, fromY = 0;
        if (p == across)
        {
            ScrollRange pr = ScrollRange.Of(tree, p, in boxes.Make(tree.BoxOf(p)).Values);
            cbRectW = Math.Max(cbW, port.Width + (pr.MaxX - pr.MinX));
            fromX = pr.MinX;
        }

        if (p == down)
        {
            ScrollRange pr = ScrollRange.Of(tree, p, in boxes.Make(tree.BoxOf(p)).Values);
            cbH = Math.Max(cbH, port.Height + (pr.MaxY - pr.MinY));
            fromY = pr.MinY;
        }

        Origin(tree, p, out double px, out double py);
        Origin(tree, f, out double x, out double y);
        Rect bb = tree.BorderBoxOf(f);
        StickyPositioning.ReversedAxes(in boxes.Make(tree.BoxOf(p)).Values, out bool endX, out bool endY);
        // The containing block has moved only by what the sticky boxes from it outward moved: the innermost of them says how far.
        double cbx = 0, cby = 0;
        for (int i = 0; i < outer.Length && cbx == 0 && cby == 0; i++)
        {
            for (int q = p, n = 0; q >= 0 && n < MaxSteps; q = tree.ParentOf(q), n++)
            {
                if (q == outer[i])
                {
                    (cbx, cby) = (outerX[i], outerY[i]);
                    break;
                }
            }
        }

        StickyPositioning.Offset(
            new Rect(x + bx, y + by, bb.Width, bb.Height), Margin(v.MarginTop, cbW), Margin(v.MarginRight, cbW), Margin(v.MarginBottom, cbW), Margin(v.MarginLeft, cbW),
            new Rect(px + cbx + pBorder.Left + pPad.Left + fromX, py + cby + pBorder.Top + pPad.Top + fromY, cbRectW, cbH), port, sx, sy,
            Inset(v.Top, port.Height), Inset(v.Right, port.Width), Inset(v.Bottom, port.Height), Inset(v.Left, port.Width), out double ox, out double oy, endX, endY);
        bx += ox;
        by += oy;
    }

    private static int StickyScrollerOf(FragmentTree tree, int from, int vpSource, bool vertical)
    {
        BoxTree boxes = tree.Boxes;
        for (int c = from, n = 0; c >= 0 && n < MaxSteps; c = tree.ParentOf(c), n++)
        {
            int ci = tree.BoxOf(c);
            if ((FragmentKind)tree.KindOf(c) == FragmentKind.Box && ci >= 0 && ci != vpSource && !boxes.Make(ci).IsAnonymous && boxes.Make(ci).Values.IsScrollContainer
                && StickyPositioning.ScrollsAlong(in boxes.Make(ci).Values, vertical))
            {
                return c;
            }
        }

        return -1;
    }

    private static void StickyPortOf(FragmentTree tree, ScrollState scroll, int s, double vw, double vh, out Rect port, out double sx, out double sy)
    {
        if (s < 0)
        {
            port = new Rect(0, 0, vw, vh);
            ScrollRange page = ScrollState.GetViewportRange(tree, vw, vh);
            sx = page.ClampX(scroll.ViewportX);
            sy = page.ClampY(scroll.ViewportY);
            return;
        }

        BoxTree boxes = tree.Boxes;
        Origin(tree, s, out double ax, out double ay);
        Rect sb = tree.BorderBoxOf(s);
        Insets si = tree.BorderOf(s), sp = tree.PaddingOf(s);
        ScrollbarBits.PhysicalGuttersOf(boxes, tree.BoxOf(s), in boxes.Make(tree.BoxOf(s)).Values, out double gl, out double gr, out double gb);
        port = new Rect(ax + si.Left + gl + sp.Left, ay + si.Top + sp.Top, Math.Max(0, sb.Width - si.Horizontal - gl - gr - sp.Horizontal), Math.Max(0, sb.Height - si.Vertical - gb - sp.Vertical));
        Offsets(tree, scroll, s, out sx, out sy);
    }

    private static double Inset(Length l, double basis) => l.Kind is LengthKind.Px or LengthKind.Percent or LengthKind.Calc ? l.Resolve(basis) : double.NaN;

    private static double Margin(Length l, double basis)
    {
        double m = l.Kind is LengthKind.Px or LengthKind.Percent or LengthKind.Calc ? l.Resolve(basis) : 0;
        return double.IsNaN(m) ? 0 : m;
    }
}
