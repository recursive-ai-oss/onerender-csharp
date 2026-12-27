using System;
using OneRender.Style;
using OneRender.Tree;

namespace OneRender.Layout;

// A block laid out alone does not say what margin reaches through its edges to the boxes around it (CSS 2.2 section 8.3.1): its own place among
// them was made from that margin. So the margins along its top and bottom edges are read from the fragments it had and from those it has now,
// and a layout of the block alone is only taken when they come to the same.
public sealed partial class BlockLayoutEngine
{
    private static bool EdgeMarginsChanged(BoxTree boxes, FragmentTree output, int dst, FragmentTree mini, Box b) =>
        b.Context == FormattingContext.Block
        && (!TryEdgeMargin(boxes, output, dst, true, out double oldPos, out double oldNeg) || !TryEdgeMargin(boxes, mini, 0, true, out double pos, out double neg) || pos != oldPos || neg != oldNeg
            || !TryEdgeMargin(boxes, output, dst, false, out oldPos, out oldNeg) || !TryEdgeMargin(boxes, mini, 0, false, out pos, out neg) || pos != oldPos || neg != oldNeg);

    // The largest positive and most negative margin of the boxes that adjoin one edge of a block. False when the figures cannot be told from
    // the styles as they are now: a box on the way changed what places it.
    private static bool TryEdgeMargin(BoxTree boxes, FragmentTree tree, int f, bool top, out double pos, out double neg)
    {
        pos = neg = 0;
        for (int depth = 0; depth < 256; depth++)
        {
            int box = tree.BoxOf(f);
            if (box < 0 || ChangedItsPlacement(boxes, box))
            {
                return false;
            }

            Box b = boxes.Make(box);
            ref readonly ComputedValues v = ref b.Values;
            if (b.Context != FormattingContext.Block || v.OverflowX != OverflowKind.Visible || v.OverflowY != OverflowKind.Visible || v.HasPaintContainment
                || (v.Contain & ContainParts.Layout) != 0 || (depth > 0 && v.IsMulticol))
            {
                return true;
            }

            Insets border = tree.BorderOf(f), padding = tree.PaddingOf(f);
            if ((top ? border.Top + padding.Top : border.Bottom + padding.Bottom) != 0
                || (!top && v.Height.Kind == LengthKind.Px && v.Height.Value > 0))
            {
                return true;
            }

            // The first (or last) box in the flow; boxes with no height let the margins beyond them through.
            // The margins of the boxes on the way here adjoin the edge as well: what is left behind further down is only what this level added.
            double outerPos = pos, outerNeg = neg;
            int next = -1;
            for (int c = tree.FirstChildOf(f); c >= 0; c = tree.NextSiblingOf(c))
            {
                if (tree.BoxOf(c) < 0 || (FragmentKind)tree.KindOf(c) != FragmentKind.Box)
                {
                    // A line of text stands between the edge and any margin beyond it.
                    next = -1;
                    if (top)
                    {
                        break;
                    }

                    continue;
                }

                if (ChangedItsPlacement(boxes, tree.BoxOf(c)))
                {
                    return false;
                }

                ref readonly ComputedValues cv = ref boxes.Make(tree.BoxOf(c)).Values;
                if (cv.Floating != FloatKind.None || cv.IsOutOfFlow)
                {
                    continue;
                }

                Length m = top ? cv.MarginTop : cv.MarginBottom;
                if (m.Kind != LengthKind.Px)
                {
                    return false;
                }

                bool empty = tree.HeightOf(c) == 0;
                if (empty && (cv.MarginTop.Kind != LengthKind.Px || cv.MarginBottom.Kind != LengthKind.Px))
                {
                    return false;
                }

                if (empty)
                {
                    pos = Math.Max(pos, Math.Max(cv.MarginTop.Value, cv.MarginBottom.Value));
                    neg = Math.Min(neg, Math.Min(cv.MarginTop.Value, cv.MarginBottom.Value));
                }
                else
                {
                    pos = Math.Max(pos, m.Value);
                    neg = Math.Min(neg, m.Value);
                }

                // At the bottom the walk goes on inside the last box with a height, not inside an empty one after it.
                if (top || !empty || next < 0 || tree.HeightOf(next) == 0)
                {
                    next = c;
                }

                if (top && !empty)
                {
                    break;
                }

                if (!top && !empty)
                {
                    // Whatever empty boxes came before this one no longer adjoin the bottom edge.
                    pos = Math.Max(outerPos, m.Value);
                    neg = Math.Min(outerNeg, m.Value);
                }
            }

            if (next < 0)
            {
                return true;
            }

            f = next;
        }

        return false;
    }

    private static bool ChangedItsPlacement(BoxTree boxes, int box)
    {
        for (int i = 0; i < boxes.OwnDirtyCount; i++)
        {
            if (boxes.OwnDirtyAt(i) == box && !boxes.OwnDirtyIsChildrenOnly(i) && !boxes.OwnDirtyKeepsFlow(i))
            {
                return true;
            }
        }

        return false;
    }
}
