namespace OneRender.Layout;

/// <summary>
/// CSS Position 3 §3.4: where a sticky positioned box sits for a given scroll position. The result is a pure function of
/// geometry layout already fixed and the host's scroll offset, so scrolling never needs a relayout.
/// </summary>
public static class StickyPositioning
{
    /// <summary>
    /// <see cref="Offset(Rect, double, double, double, double, Rect, Rect, double, double, double, double, double, double, out double, out double, bool, bool)"/>
    /// for a containing block whose flow runs left to right and top to bottom, where the start inset (top, left) wins an overconstrained axis.
    /// </summary>
    /// <param name="borderBox">The box's border box where layout put it, in the scroll container's unscrolled space.</param>
    /// <param name="marginTop">Top margin in px.</param>
    /// <param name="marginRight">Right margin in px.</param>
    /// <param name="marginBottom">Bottom margin in px.</param>
    /// <param name="marginLeft">Left margin in px.</param>
    /// <param name="containingBlock">The box's containing block in the same space.</param>
    /// <param name="scrollport">The scroll container's scrollport in the same space, before scrolling.</param>
    /// <param name="scrollX">The scroll container's horizontal offset in px.</param>
    /// <param name="scrollY">The scroll container's vertical offset in px.</param>
    /// <param name="top">Resolved <c>top</c> in px, NaN for <c>auto</c>.</param>
    /// <param name="right">Resolved <c>right</c> in px, NaN for <c>auto</c>.</param>
    /// <param name="bottom">Resolved <c>bottom</c> in px, NaN for <c>auto</c>.</param>
    /// <param name="left">Resolved <c>left</c> in px, NaN for <c>auto</c>.</param>
    /// <param name="dx">Receives the horizontal shift in px.</param>
    /// <param name="dy">Receives the vertical shift in px.</param>
    public static void Offset(
        Rect borderBox, double marginTop, double marginRight, double marginBottom, double marginLeft,
        Rect containingBlock, Rect scrollport, double scrollX, double scrollY,
        double top, double right, double bottom, double left,
        out double dx, out double dy) =>
        Offset(borderBox, marginTop, marginRight, marginBottom, marginLeft, containingBlock, scrollport, scrollX, scrollY, top, right, bottom, left, out dx, out dy, false, false);

    /// <summary>Whether a box's flow runs backward on each axis: x right to left, y bottom to top (CSS Writing Modes 4 §3).</summary>
    /// <param name="v">The containing block's computed values.</param>
    /// <param name="x">True when the end edge of the horizontal axis is the left one.</param>
    /// <param name="y">True when the end edge of the vertical axis is the top one.</param>
    public static void ReversedAxes(in OneRender.Style.ComputedValues v, out bool x, out bool y)
    {
        bool vertical = v.WritingMode != OneRender.Style.WritingModeKind.HorizontalTb;
        bool rtl = v.Direction == OneRender.Style.DirectionKind.Rtl;
        x = vertical ? v.WritingMode is OneRender.Style.WritingModeKind.VerticalRl or OneRender.Style.WritingModeKind.SidewaysRl : rtl;
        y = vertical && (rtl != (v.WritingMode == OneRender.Style.WritingModeKind.SidewaysLr));
    }

    /// <summary>
    /// Computes how far a sticky box is shifted, as relative positioning would. On each axis the box is moved inward of the
    /// scrollport edge by its inset when it would otherwise be beyond that edge, but never so far that its margin box leaves its
    /// containing block. With both insets of an axis given and a box too large for both, the start inset (top, left) wins.
    /// </summary>
    /// <param name="borderBox">The box's border box where layout put it, in the scroll container's unscrolled space.</param>
    /// <param name="marginTop">Top margin in px.</param>
    /// <param name="marginRight">Right margin in px.</param>
    /// <param name="marginBottom">Bottom margin in px.</param>
    /// <param name="marginLeft">Left margin in px.</param>
    /// <param name="containingBlock">The box's containing block (its parent's content box) in the same space.</param>
    /// <param name="scrollport">The scroll container's scrollport (padding box) in the same space, as laid out, before scrolling.</param>
    /// <param name="scrollX">The scroll container's horizontal offset in px.</param>
    /// <param name="scrollY">The scroll container's vertical offset in px.</param>
    /// <param name="top">Resolved <c>top</c> in px, NaN for <c>auto</c>.</param>
    /// <param name="right">Resolved <c>right</c> in px, NaN for <c>auto</c>.</param>
    /// <param name="bottom">Resolved <c>bottom</c> in px, NaN for <c>auto</c>.</param>
    /// <param name="left">Resolved <c>left</c> in px, NaN for <c>auto</c>.</param>
    /// <param name="dx">Receives the horizontal shift in px.</param>
    /// <param name="dy">Receives the vertical shift in px.</param>
    /// <param name="endWinsX">True when the containing block's inline or block flow runs right to left, so its end edge is the left one.</param>
    /// <param name="endWinsY">True when the containing block's flow runs bottom to top, so its end edge is the top one.</param>
    public static void Offset(
        Rect borderBox, double marginTop, double marginRight, double marginBottom, double marginLeft,
        Rect containingBlock, Rect scrollport, double scrollX, double scrollY,
        double top, double right, double bottom, double left,
        out double dx, out double dy, bool endWinsX, bool endWinsY)
    {
        dy = Axis(
            borderBox.Y, borderBox.Bottom, marginTop, marginBottom,
            containingBlock.Y, containingBlock.Bottom,
            scrollport.Y + scrollY, scrollport.Bottom + scrollY, top, bottom, endWinsY);
        dx = Axis(
            borderBox.X, borderBox.Right, marginLeft, marginRight,
            containingBlock.X, containingBlock.Right,
            scrollport.X + scrollX, scrollport.Right + scrollX, left, right, endWinsX);
    }

    private static double Axis(double start, double end, double marginStart, double marginEnd, double cbStart, double cbEnd, double winStart, double winEnd, double insetStart, double insetEnd, bool endWins)
    {
        double d = 0;
        if (endWins)
        {
            // CSS Position 3 §3.4: a view rectangle smaller than the box gives up its end edge, where end is the containing block's flow end;
            // with the flow reversed that is the physical start edge, so the physical end inset is the one that wins.
            if (!double.IsNaN(insetStart))
            {
                double under = (winStart + insetStart) - start;
                if (under > 0)
                {
                    d = under;
                }
            }

            if (!double.IsNaN(insetEnd))
            {
                double over = (end + d) - (winEnd - insetEnd);
                if (over > 0)
                {
                    d -= over;
                }
            }

            return Clamp(d, start, end, marginStart, marginEnd, cbStart, cbEnd);
        }

        if (!double.IsNaN(insetEnd))
        {
            double over = end - (winEnd - insetEnd);
            if (over > 0)
            {
                d = -over;
            }
        }

        if (!double.IsNaN(insetStart))
        {
            double under = (winStart + insetStart) - (start + d);
            if (under > 0)
            {
                d += under;
            }
        }

        return Clamp(d, start, end, marginStart, marginEnd, cbStart, cbEnd);
    }

    // CSS Position 3 §3.4: each axis sticks to the nearest ancestor that scrolls on that axis; one that only clips it is passed over.
    internal static bool ScrollsAlong(in OneRender.Style.ComputedValues v, bool vertical) =>
        (vertical ? v.OverflowY : v.OverflowX) is not (OneRender.Style.OverflowKind.Visible or OneRender.Style.OverflowKind.Clip);

    // CSS Position 3 §3.4: a sticky box is held to its containing block, the nearest block container or table ancestor. An atomic or inline box on a line has the
    // line box and any inline boxes between it and that block. -1 when there is none, or the box is a piece of a column.
    internal static int ContainingBlockOf(FragmentTree tree, int fragment)
    {
        for (int p = tree.ParentOf(fragment); p >= 0; p = tree.ParentOf(p))
        {
            var kind = (FragmentKind)tree.KindOf(p);
            if (kind == FragmentKind.Box)
            {
                var box = tree.Boxes.Make(tree.BoxOf(p));
                // A cell or row is held to its table, not to the row or row group around it, which is no taller than what it holds.
                // An anonymous block around a run of inline content is no containing block (CSS2 §9.2.1.1).
                if (box.Kind != OneRender.Tree.BoxKind.Inline && !(box.IsAnonymous && box.Context == OneRender.Tree.FormattingContext.Block)
                    && box.Context is not (OneRender.Tree.FormattingContext.TableRow or OneRender.Tree.FormattingContext.TableRowGroup
                        or OneRender.Tree.FormattingContext.TableHeaderGroup or OneRender.Tree.FormattingContext.TableFooterGroup))
                {
                    return p;
                }
            }

            if (kind is not (FragmentKind.Box or FragmentKind.Line))
            {
                break;
            }
        }

        return -1;
    }

    // The margin box stays inside the containing block (the "position box" of §3.4).
    private static double Clamp(double d, double start, double end, double marginStart, double marginEnd, double cbStart, double cbEnd)
    {
        // The margin box stays inside the containing block (the "position box" of §3.4). A box that already overflows the containing block
        // (a fixed-height scroller whose content runs past its content box) is not held to an edge it is past: the edge it overflows is
        // taken as the box's own, so it can follow the scrollport back toward the block but not leave it by the other side.
        if (end + marginEnd > cbEnd)
        {
            cbEnd = end + marginEnd;
        }

        if (start - marginStart < cbStart)
        {
            cbStart = start - marginStart;
        }

        double lo = cbStart - (start - marginStart);
        double hi = cbEnd - (end + marginEnd);
        return Math.Min(Math.Max(d, lo), hi);
    }
}
