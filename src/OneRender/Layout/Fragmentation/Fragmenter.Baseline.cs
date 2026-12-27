using OneRender.Tree;

namespace OneRender.Layout;

internal sealed partial class Fragmenter
{
    private int[] _bsNext = new int[32];
    private double[] _bsY = new double[32];
    private const int MaxBaselineColumns = 4096;
    private readonly bool[] _bsSeen = new bool[MaxBaselineColumns];

    /// <summary>
    /// The first baseline of a planned multi-column container, in the container's content-box coordinates after the columns are built
    /// (NaN when no in-flow box has one). Multicol 1 and Box Alignment 3 section 9.1: the container's rows of columns and its
    /// <c>column-span: all</c> boxes are its in-flow children, in that order, and the first one with a line box supplies the baseline;
    /// in a row of columns it is the highest of the columns' first baselines. Call it after planning, while the fragment tree is
    /// still one tall strip.
    /// </summary>
    internal double FirstBaseline(FragmentTree tree, in PlanRecord plan) => Baseline(tree, in plan, false);

    /// <summary>
    /// The last baseline, in the same coordinates: the lowest of the last baselines of the columns of the last row of columns, or of the
    /// last <c>column-span: all</c> box when that comes after it (NaN when no in-flow box has one).
    /// </summary>
    internal double LastBaseline(FragmentTree tree, in PlanRecord plan) => Baseline(tree, in plan, true);

    /// <summary>The plan of the multi-column container whose fragment is <paramref name="frag"/>, or -1.</summary>
    internal int PlanOf(int frag)
    {
        for (int i = _planN - 1; i >= 0; i--)
        {
            if (_plans[i].Frag == frag)
            {
                return i;
            }
        }

        return -1;
    }

    private double Baseline(FragmentTree tree, in PlanRecord plan, bool last)
    {
        double best = double.NaN;
        int bestUnit = last ? -1 : int.MaxValue;
        int spanNo = 0, curSpan = -1, sp = 0;
        int c = tree.FirstChildOf(plan.Frag);
        double y = -plan.ContentTop;
        for (int guard = 0; guard < 4_000_000; guard++)
        {
            while (c < 0)
            {
                if (sp == 0)
                {
                    return best;
                }

                sp--;
                c = _bsNext[sp];
                y = _bsY[sp];
            }

            int cur = c;
            c = tree.NextSiblingOf(cur);
            if (sp == 0)
            {
                curSpan = spanNo < plan.SpanCount && _spans[plan.SpanStart + spanNo].Frag == cur ? spanNo++ : -1;
            }

            var kind = (FragmentKind)tree.KindOf(cur);
            Rect r = tree.BorderBoxOf(cur);
            double found = double.NaN;
            bool descend = false;
            if (kind == FragmentKind.Line)
            {
                found = y + r.Y + tree.BaselineOf(cur);
            }
            else if (kind == FragmentKind.Box)
            {
                Box b = tree.Boxes.Make(tree.BoxOf(cur));
                if ((b.Flags & BoxTraits.OutOfFlow) != 0)
                {
                    continue;
                }

                // The last baseline of a flex, grid or table box is not stored on it, so it is found among its lines.
                if (b.Kind == BoxKind.Replaced || (!last && b.Context is FormattingContext.Flex or FormattingContext.Grid or FormattingContext.Table))
                {
                    double bl = tree.BaselineOf(cur);
                    found = double.IsNaN(bl) ? double.NaN : y + r.Y + bl;
                }
                else
                {
                    descend = tree.FirstChildOf(cur) >= 0;
                }
            }

            if (!double.IsNaN(found))
            {
                Note(plan, curSpan, y + r.Y, found, ref best, ref bestUnit, last);
            }

            if (descend)
            {
                if (sp == _bsNext.Length)
                {
                    Array.Resize(ref _bsNext, sp * 2);
                    Array.Resize(ref _bsY, sp * 2);
                }

                _bsNext[sp] = c;
                _bsY[sp] = y;
                sp++;
                c = tree.FirstChildOf(cur);
                y += r.Y;
            }
        }

        return best;
    }

    // Maps a baseline at strip offset v to where the columns put it, and keeps the earliest unit's smallest value. The row and column
    // are those of the box that has the baseline, by its top: a baseline on the box's bottom edge is at the next column's start.
    private void Note(in PlanRecord plan, int span, double top, double v, ref double best, ref int bestUnit, bool last)
    {
        int unit, column = 0;
        double outY;
        if (span >= 0)
        {
            SpannerRecord s = _spans[plan.SpanStart + span];
            unit = (2 * span) + 1;
            outY = s.OutY + (v - s.Top);
        }
        else
        {
            int row = 0;
            while (row < plan.SpanCount && _spans[plan.SpanStart + row].Bottom <= top + Eps)
            {
                row++;
            }

            if (row >= plan.RowCount)
            {
                return;
            }

            RowRecord rec = _rows[plan.RowStart + row];
            if (rec.FkCount <= 0)
            {
                return;
            }

            int k = 0;
            while (k < rec.FkCount - 1 && top >= _pYe[rec.FkStart + k] - Eps)
            {
                k++;
            }

            int at = rec.FkStart + k;
            column = Math.Min(k, MaxBaselineColumns - 1);
            double rowOffset = plan.Wrap && plan.PerRow > 0 ? (k / plan.PerRow) * (rec.H + plan.RowGap) : 0;
            unit = 2 * row;
            outY = rec.OutY + rowOffset + (v - _pYs[at] + _pT[at]);
        }

        if (last)
        {
            if (unit > bestUnit)
            {
                bestUnit = unit;
                best = outY;
            }
            else if (unit == bestUnit)
            {
                best = Math.Max(best, outY);
            }

            return;
        }

        if (unit < bestUnit)
        {
            bestUnit = unit;
            best = outY;
            Array.Clear(_bsSeen);
            _bsSeen[column] = true;
        }
        else if (unit == bestUnit && !_bsSeen[column])
        {
            // Only a column's first line in flow order counts: a later box pulled above it by a negative margin does not.
            _bsSeen[column] = true;
            best = Math.Min(best, outY);
        }
    }
}
