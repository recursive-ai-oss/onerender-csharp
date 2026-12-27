using OneRender.Style;
using OneRender.Tree;

namespace OneRender.Layout;

// The last baseline set of flex and grid containers (Flexbox 1 section 8.5, Grid 2 section 11.6), read from the item fragments: the walk
// over line boxes in tree order would take it from whichever item comes last, wherever that item sits and however it is aligned.
public sealed partial class BlockLayoutEngine
{
    /// <summary>Containers nested deeper than this answer with their last line box instead, so that no page can deepen the stack.</summary>
    private const int MaxLastBaselineNesting = 32;

    /// <summary>
    /// The last baseline of a horizontal flex or grid container from its border box top; NaN when the fragment is neither or has no items.
    /// An item with no baseline of its own contributes one synthesized from its border box (Box Alignment 3 section 9.1).
    /// </summary>
    private double ItemsLastBaseline(Fragment frag, int depth)
    {
        int boxIndex = _out.BoxOf(frag.Index);
        if (boxIndex < 0 || depth >= MaxLastBaselineNesting)
        {
            return double.NaN;
        }

        Box box = _boxes.Make(boxIndex);
        if (box.IsNull || box.Context is not (FormattingContext.Flex or FormattingContext.Grid))
        {
            return double.NaN;
        }

        ref readonly ComputedValues v = ref box.Values;
        if (v.IsGridLanes || v.OwnFrame != FlowFrame.HorizontalTb || v.Frame != FlowFrame.HorizontalTb || v.HidesBaseline)
        {
            return double.NaN;
        }

        Fragment item = box.Context == FormattingContext.Grid ? LastGridBaselineItem(frag, in v) : LastFlexBaselineItem(frag, in v);
        if (item.IsNull)
        {
            return double.NaN;
        }

        Rect r = item.BorderBox;
        double inner = LastBaselineFromFragment(item, r.Height, false, false, depth + 1);
        if (double.IsNaN(inner) && item.FirstChild.IsNull && !item.Box.FirstChild.IsNull)
        {
            // A flex container inside a box that is only measured has not placed its items: the line walk of the caller answers.
            return double.NaN;
        }

        return r.Y + (double.IsNaN(inner) ? r.Height : WithinScroller(item.Box, inner, r.Height));
    }

    /// <summary>
    /// The last baseline of a horizontal table from its border box top; NaN when the fragment is no table or has no row with a cell. It is
    /// the lowest row's baseline: that of its baseline-aligned content, else its cells' lowest content box edge (CSS2 section 17.5.3).
    /// </summary>
    private static double TableLastBaseline(Fragment table)
    {
        Box box = table.Box;
        if (box.IsNull || box.Context != FormattingContext.Table || box.Values.OwnFrame != FlowFrame.HorizontalTb || box.Values.Frame != FlowFrame.HorizontalTb)
        {
            return double.NaN;
        }

        Fragment row = default;
        double rowTop = 0, rowBottom = double.NegativeInfinity;
        for (Fragment c = table.FirstChild; !c.IsNull; c = c.NextSibling)
        {
            if (c.Kind != FragmentKind.Box)
            {
                continue;
            }

            FormattingContext context = c.Box.Context;
            if (context == FormattingContext.TableRow)
            {
                Note(c, c.BorderBox.Y, ref row, ref rowTop, ref rowBottom);
            }
            else if (context is FormattingContext.TableRowGroup or FormattingContext.TableHeaderGroup or FormattingContext.TableFooterGroup)
            {
                for (Fragment r = c.FirstChild; !r.IsNull; r = r.NextSibling)
                {
                    if (r.Kind == FragmentKind.Box && r.Box.Context == FormattingContext.TableRow)
                    {
                        Note(r, c.BorderBox.Y + r.BorderBox.Y, ref row, ref rowTop, ref rowBottom);
                    }
                }
            }
        }

        if (row.IsNull)
        {
            return double.NaN;
        }

        double aligned = double.NaN, lowest = double.NaN;
        for (Fragment cell = row.FirstChild; !cell.IsNull; cell = cell.NextSibling)
        {
            if (cell.Kind != FragmentKind.Box || cell.Box.Context != FormattingContext.TableCell)
            {
                continue;
            }

            Rect r = cell.BorderBox;
            if (cell.Box.Values.VerticalAlign is not (VerticalAlignKind.Top or VerticalAlignKind.Bottom or VerticalAlignKind.Middle)
                && !double.IsNaN(cell.Baseline))
            {
                aligned = double.IsNaN(aligned) ? r.Y + cell.Baseline : Math.Max(aligned, r.Y + cell.Baseline);
            }

            double edge = r.Y + r.Height - cell.Border.Bottom - cell.Padding.Bottom;
            lowest = double.IsNaN(lowest) ? edge : Math.Max(lowest, edge);
        }

        return rowTop + (double.IsNaN(aligned) ? lowest : aligned);

        static void Note(Fragment candidate, double top, ref Fragment row, ref double rowTop, ref double rowBottom)
        {
            double bottom = top + candidate.BorderBox.Height;
            if (bottom >= rowBottom && !candidate.FirstChild.IsNull)
            {
                (row, rowTop, rowBottom) = (candidate, top, bottom);
            }
        }
    }

    private static bool IsInFlowItem(Fragment c) => c.Kind == FragmentKind.Box && !c.Box.Values.IsOutOfFlow;

    /// <summary>
    /// The item of a flex container's last line that gives the container its last baseline: one aligned on its last baseline, else one
    /// aligned on its first, else the endmost item. A column takes the item lowest on its last line.
    /// </summary>
    private static Fragment LastFlexBaselineItem(Fragment frag, in ComputedValues v)
    {
        bool row = v.FlexDirection is FlexDirectionKind.Row or FlexDirectionKind.RowReverse;
        bool reversed = v.FlexDirection is FlexDirectionKind.RowReverse or FlexDirectionKind.ColumnReverse;
        if (row)
        {
            reversed ^= v.Direction == DirectionKind.Rtl;
        }

        // With wrap-reverse the line at the physical end of the cross axis is the first in order.
        bool wrap = v.FlexWrap != FlexWrapKind.NoWrap;
        bool firstLine = v.FlexWrap is FlexWrapKind.WrapReverse or FlexWrapKind.BalanceReverse;
        Fragment lineStart = default, previous = default;
        for (Fragment c = frag.FirstChild; !c.IsNull; c = c.NextSibling)
        {
            if (!IsInFlowItem(c))
            {
                continue;
            }

            // A new line starts where the items stop advancing along the main axis.
            bool starts = lineStart.IsNull;
            if (!starts && wrap)
            {
                double step = row ? c.BorderBox.X - previous.BorderBox.X : c.BorderBox.Y - previous.BorderBox.Y;
                starts = reversed ? step >= 0 : step <= 0;
            }

            if (starts)
            {
                if (firstLine && !lineStart.IsNull)
                {
                    break;
                }

                lineStart = c;
            }

            previous = c;
        }

        Fragment endmost = default, lastAligned = default, firstAligned = default;
        for (Fragment c = lineStart; !c.IsNull; c = c.NextSibling)
        {
            if (!IsInFlowItem(c))
            {
                continue;
            }

            if (c.Index != lineStart.Index && wrap)
            {
                double step = row ? c.BorderBox.X - previous.BorderBox.X : c.BorderBox.Y - previous.BorderBox.Y;
                if (firstLine && (reversed ? step >= 0 : step <= 0))
                {
                    break;
                }
            }

            previous = c;
            if (row)
            {
                AlignKind a = c.Box.Values.AlignSelf == AlignKind.Auto ? v.AlignItems : c.Box.Values.AlignSelf;
                if (a == AlignKind.LastBaseline && lastAligned.IsNull)
                {
                    lastAligned = c;
                }
                else if (a == AlignKind.Baseline && firstAligned.IsNull)
                {
                    firstAligned = c;
                }

                if (endmost.IsNull || !reversed)
                {
                    endmost = c;
                }
            }
            else if (endmost.IsNull || c.BorderBox.Bottom > endmost.BorderBox.Bottom)
            {
                endmost = c;
            }
        }

        return !lastAligned.IsNull ? lastAligned : !firstAligned.IsNull ? firstAligned : endmost;
    }

    /// <summary>
    /// The item of a grid's last row that gives the grid its last baseline: one aligned on its last baseline, else one aligned on its first,
    /// else the last in row-major order. The items of the last row are those reaching below the lowest item top.
    /// </summary>
    private Fragment LastGridBaselineItem(Fragment frag, in ComputedValues v)
    {
        double rowTop = LastRowTop(frag, in v);
        Fragment last = default, lastAligned = default, firstAligned = default;
        for (Fragment c = frag.FirstChild; !c.IsNull; c = c.NextSibling)
        {
            if (!IsInFlowItem(c) || c.BorderBox.Bottom <= rowTop)
            {
                continue;
            }

            AlignKind a = c.Box.Values.AlignSelf == AlignKind.Auto ? v.AlignItems : c.Box.Values.AlignSelf;
            if (a == AlignKind.LastBaseline)
            {
                lastAligned = c;
            }
            else if (a == AlignKind.Baseline)
            {
                firstAligned = c;
            }

            // The later column wins whatever the document order; items of one column follow that order.
            double along = c.BorderBox.X + (c.BorderBox.Width / 2), best = last.IsNull ? along : last.BorderBox.X + (last.BorderBox.Width / 2);
            if (last.IsNull || (v.Direction == DirectionKind.Rtl ? along <= best + 0.5 : along >= best - 0.5))
            {
                last = c;
            }
        }

        return !lastAligned.IsNull ? lastAligned : !firstAligned.IsNull ? firstAligned : last;
    }

    // Where the last row starts, from the grid's border box: after the rows before it and the gaps between them. A grid whose tracks were
    // not recorded (a subgrid) takes the lowest item top.
    private double LastRowTop(Fragment frag, in ComputedValues v)
    {
        if (_out.TryGridTracks(frag.Index, 1, out ReadOnlySpan<double> rows, out _, out _) && rows.Length > 0)
        {
            double gap = v.RowGap.Kind == LengthKind.Px ? v.RowGap.Value : 0;
            double top = frag.Border.Top + frag.Padding.Top;
            for (int i = 0; i < rows.Length - 1; i++)
            {
                top += rows[i] + gap;
            }

            return top;
        }

        double lowest = 0;
        for (Fragment c = frag.FirstChild; !c.IsNull; c = c.NextSibling)
        {
            if (IsInFlowItem(c))
            {
                lowest = Math.Max(lowest, c.BorderBox.Y);
            }
        }

        return lowest;
    }
}
