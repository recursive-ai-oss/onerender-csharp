using OneRender.Style;
using OneRender.Tree;

namespace OneRender.Layout;

public sealed partial class BlockLayoutEngine
{
    /// <summary>The most columns a multi-column container uses in one row (Multicol 1 §3.4 lets a user agent cap the count).</summary>
    internal const int MaxColumns = 10_000;

    private readonly Fragmenter _frag = new();

    /// <summary>
    /// Multicol 1 §3.4: the used column count and width for a container whose content box is <paramref name="available"/> wide.
    /// <c>column-gap: normal</c> is 1em (§4.1).
    /// </summary>
    internal static void ResolveColumns(in ComputedValues v, double available, out double colWidth, out double gap, out int count)
    {
        Length g = v.ColumnGap;
        gap = g.Kind switch
        {
            LengthKind.Normal => v.FontSize,
            LengthKind.Px or LengthKind.Percent or LengthKind.Calc => g.Resolve(available),
            _ => 0,
        };
        if (double.IsNaN(gap) || gap < 0)
        {
            gap = 0;
        }

        double w = Math.Max(0, available);
        int n;
        if (v.ColumnWidth.Kind != LengthKind.Auto)
        {
            double cw = Math.Max(0, v.ColumnWidth.Value);
            double denom = cw + gap;
            double fit = denom > 0 ? Math.Floor((w + gap) / denom) : MaxColumns;
            n = (int)Math.Clamp(fit, 1, MaxColumns);
            if (v.ColumnCount > 0)
            {
                n = Math.Min(n, v.ColumnCount);
            }
        }
        else
        {
            n = Math.Clamp(v.ColumnCount, 1, MaxColumns);
        }

        count = n;
        colWidth = Math.Max(0, (w - ((n - 1) * gap)) / n);
    }

    /// <summary>
    /// Multicol 1 section 6.1: whether a <c>column-span: all</c> box opened in frame <paramref name="pi"/> spans a multi-column container:
    /// the frames between them are in-flow block containers that start no formatting context of their own (a float, flex item, scroll
    /// container or flow root keeps the span inside it). Returns the container's frame.
    /// </summary>
    private bool SpannerContainer(int pi, out int mcIndex)
    {
        mcIndex = -1;
        for (int j = pi; j >= 0; j--)
        {
            ref Frame f = ref _frames[j];
            if ((f.Flags & FrameFlags.Multicol) != 0)
            {
                mcIndex = j;
                return j < pi;
            }

            if ((f.Flags & (FrameFlags.Float | FrameFlags.Flex | FrameFlags.ScrollContainer | FrameFlags.Marker)) != 0 || f.Box < 0 || !Fragmenter.SpanPasses(_boxes.Make(f.Box)))
            {
                return false;
            }
        }

        return false;
    }

    private static void MulticolOpen(ref Frame nf, in ComputedValues v, double contentW)
    {
        ResolveColumns(in v, contentW, out double colW, out double gap, out int count);
        nf.Flags |= FrameFlags.Multicol;
        nf.McFullW = contentW;
        nf.McColW = colW;
        nf.McGap = gap;
        nf.McCount = count;
        nf.ContentWidth = colW;
    }

    /// <summary>
    /// Closes a multi-column container: plans its columns from the strip laid out at column width, and returns the content height.
    /// The fragment tree is rewritten after the whole layout is done (see <see cref="ApplyColumns"/>).
    /// </summary>
    private double MulticolClose(int ti)
    {
        ref Frame t = ref _frames[ti];
        double strip = t.Cursor + _pos + _neg;
        _pos = _neg = 0;
        _clearedRun = false;
        if (_bsp > 0)
        {
            strip = Math.Max(strip, _bfcs[_bsp - 1].MaxBottom);
        }

        strip = Math.Max(0, strip);
        ref readonly ComputedValues v = ref _boxes.Make(t.Box).Values;
        double height = t.SpecH;
        if (double.IsNaN(height) && !double.IsInfinity(t.MaxH))
        {
            height = t.MaxH;
        }

        // Multicol 2 section 4.2 and 4.4: a set column-height fixes the columns' block size and column-wrap (auto: wrap) puts overflow
        // columns in new rows below; without column-height a wrapping container with a definite height uses that height for its
        // columns (the open question in section 4.4 resolves to the available space).
        double colHeight = double.NaN;
        bool wrap = false;
        if (v.ColumnHeight.Kind == LengthKind.Px)
        {
            colHeight = Math.Max(0, v.ColumnHeight.Value);
            wrap = v.ColumnWrap != ColumnWrapKind.Nowrap;
        }
        else if (v.ColumnWrap == ColumnWrapKind.Wrap && !double.IsNaN(height) && !double.IsInfinity(height))
        {
            colHeight = height;
            wrap = true;
        }

        double rowGap = v.RowGap.Kind switch
        {
            LengthKind.Normal => v.FontSize,
            LengthKind.Px or LengthKind.Percent or LengthKind.Calc => v.RowGap.Resolve(double.NaN),
            _ => 0,
        };
        if (double.IsNaN(rowGap) || rowGap < 0)
        {
            rowGap = 0;
        }

        bool rtl = (t.Flags & FrameFlags.Rtl) != 0;
        var input = new PlanInput
        {
            Frag = t.Frag,
            Box = t.Box,
            ContentLeft = t.ContentLeft,
            ContentTop = t.ContentTop,
            ColW = t.McColW,
            Stride = t.McColW + t.McGap,
            ContentW = t.McFullW,
            Rtl = rtl,
            Columns = t.McCount,
            Balance = v.ColumnFill == ColumnFillKind.Balance,
            Height = height,
            HeightIsMax = double.IsNaN(t.SpecH) && !double.IsNaN(height) && double.IsNaN(colHeight),
            StripH = strip,
            ColHeight = colHeight,
            Wrap = wrap,
            RowGap = rowGap,
        };
        if (double.IsNaN(colHeight) && NestedContext(ti, out double firstH, out double outerH))
        {
            input.Nested = true;
            input.NestOof = HasPositionedDescendant(_boxes.Make(_frames[ti].Box));
            input.NestFirstH = firstH;
            input.NestH = outerH;
            input.NestMinH = t.MinH;
            input.NestSpecH = t.SpecH;
            input.NestAvoidBefore = v.BreakBefore is BreakKind.Avoid or BreakKind.AvoidColumn;
        }

        input.CutRows = wrap && NestedContext(ti, out _, out _);

        double outH = _frag.Plan(_out, in input, _token);
        PlanRecord plan = _frag.PlanAt(_frag.PlanCount - 1);
        // Multicol 1 with Box Alignment 3 section 9.1: the container's baseline comes from the columns, not from the strip they are cut from.
        double columnBaseline = _frag.FirstBaseline(_out, in plan);
        if (!double.IsNaN(columnBaseline))
        {
            t.FirstBaseline = t.ContentTop + columnBaseline;
        }

        double firstRow = _frag.FirstRowHeight(in plan);
        if (plan.RowCount == 1)
        {
            double share = Math.Ceiling(strip / Math.Max(1, t.McCount));
            _frag.NoteColumnHeight(t.Box, firstRow, double.IsNaN(height) ? share : Math.Min(share, height));
        }

        if (v.Ext.Continue == 1 && !double.IsNaN(firstRow) && double.IsNaN(t.SpecH))
        {
            // continue: discard drops the rows below the first, so the container ends with the first row's columns.
            outH = Math.Min(outH, firstRow);
        }

        double contentH = !double.IsNaN(t.SpecH) ? (plan.Nested ? outH : t.SpecH) : Math.Max(t.MinH, Math.Min(t.MaxH, outH));

        // The strip is as tall as all the columns together; the container's overflow is its columns, which can stick out sideways.
        t.OvT = 0;
        t.OvB = 0;
        t.OvL = 0;
        t.OvR = t.W;
        int cols = Math.Max(plan.Wrap ? Math.Min(plan.Columns, t.McCount) : plan.MaxRowColumns, 1);
        if (rtl)
        {
            t.OvL = Math.Min(0, t.ContentLeft + t.McFullW - t.McColW - ((cols - 1) * (t.McColW + t.McGap)));
        }
        else
        {
            t.OvR = Math.Max(t.W, t.ContentLeft + ((cols - 1) * (t.McColW + t.McGap)) + t.McColW);
        }

        return contentH;
    }

    // Whether the container holds absolutely positioned boxes, which may reach columns its flow does not.
    private static bool HasPositionedDescendant(Box root)
    {
        Box b = root.FirstChild;
        int steps = 0;
        while (!b.IsNull && ++steps <= 20_000)
        {
            if ((b.Flags & BoxTraits.OutOfFlow) != 0 && b.Values.Floating == FloatKind.None)
            {
                return true;
            }

            Box next = b.FirstChild;
            while (next.IsNull)
            {
                if (b.Index == root.Index)
                {
                    return false;
                }

                next = b.NextSibling;
                if (next.IsNull)
                {
                    b = b.Parent;
                    if (b.IsNull || b.Index == root.Index)
                    {
                        return false;
                    }
                }
            }

            b = next;
        }

        return !b.IsNull;
    }

    /// <summary>
    /// Fragmentation 3 section 4, Multicol 1 section 8: whether the multi-column container at frame <paramref name="ti"/> sits in the in-flow
    /// content of a column-filling container whose columns have a definite height, and if so how much room is left in the outer column
    /// where its content starts and how tall the outer columns are. The position is the one the strip gives; a break the outer container
    /// takes early (before content that must not split) is not accounted for.
    /// </summary>
    private bool NestedContext(int ti, out double firstH, out double outerH)
    {
        firstH = outerH = 0;
        int m = -1;
        for (int j = ti; j >= 0; j--)
        {
            ref Frame f = ref _frames[j];
            if (j < ti && (f.Flags & FrameFlags.Multicol) != 0)
            {
                m = j;
                break;
            }

            if ((f.Flags & (FrameFlags.Float | FrameFlags.Flex | FrameFlags.ScrollContainer | FrameFlags.TopPending | FrameFlags.Marker)) != 0 || f.Box < 0)
            {
                return false;
            }

            Box b = _boxes.Make(f.Box);
            if (b.Context is not (FormattingContext.Block or FormattingContext.FlowRoot) || (b.Flags & BoxTraits.OutOfFlow) != 0 || b.Level != BoxLevel.Block)
            {
                return false;
            }
        }

        if (m < 0)
        {
            return false;
        }

        ref Frame o = ref _frames[m];
        ref readonly ComputedValues ov = ref _boxes.Make(o.Box).Values;
        double h = double.NaN;
        bool balanced = ov.ColumnFill == ColumnFillKind.Balance && ov.ColumnHeight.Kind != LengthKind.Px
            && !(ov.ColumnWrap == ColumnWrapKind.Wrap && !double.IsNaN(o.SpecH));
        if (balanced)
        {
            // Positioned boxes set how low the nested columns can be, which the cut into outer columns does not see yet.
            if (HasPositionedDescendant(_boxes.Make(_frames[ti].Box)))
            {
                return false;
            }

            // Multicol 1 section 7: the outer columns are as tall as balancing makes them, which a definite height only limits.
            h = _frag.BalancedColumnHeight(o.Box);
        }
        else if (ov.ColumnHeight.Kind == LengthKind.Px)
        {
            h = ov.ColumnHeight.Value;
        }
        else if (!double.IsNaN(o.SpecH))
        {
            h = o.SpecH;
        }

        if (double.IsNaN(h) || double.IsInfinity(h) || h < 1)
        {
            return false;
        }

        // The container's content top in the outer container's strip (which starts at the outer content box).
        double y = -o.ContentTop;
        for (int j = m + 1; j <= ti; j++)
        {
            y += _frames[j].Y + _frames[j].ContentTop;
        }

        double rem = y - (Math.Floor((y + Fragmenter.Eps) / h) * h);
        if (rem < 0)
        {
            rem = 0;
        }

        firstH = h - rem;
        if (firstH < Fragmenter.Eps)
        {
            firstH = h;
        }

        outerH = h;
        return true;
    }

    private void ApplyColumns()
    {
        for (int i = 0; i < _frag.PlanCount; i++)
        {
            _frag.Apply(_out, i, _token);
        }

        _frag.ApplyRelative(_out);

        if (_frag.PieceLimitHit)
        {
            _boxes.Styled.Diagnostics.Add(DiagnosticKind.LimitExceeded, "too many column fragments; some boxes are kept whole in one column");
            _frag.ClearLimitFlag();
        }
    }

    /// <summary>
    /// Multicol 1 sizes (no section covers them in level 1): the content of a multi-column container is laid out in columns, so its
    /// min-content width is the number of columns times the content's min-content width plus the gaps, and its max-content width
    /// the same with the max-content width. Without a column count the container is one column wide at its narrowest, and without
    /// a column width a column is as wide as the content needs.
    /// </summary>
    private static void MulticolIntrinsic(Box b, ref double min, ref double max, double spanMin = 0, double spanMax = 0)
    {
        ref readonly ComputedValues v = ref b.Values;
        if (!v.IsMulticol || b.Context is not (FormattingContext.Block or FormattingContext.FlowRoot))
        {
            return;
        }

        double gap = v.ColumnGap.Kind switch
        {
            LengthKind.Normal => v.FontSize,
            LengthKind.Px => v.ColumnGap.Value,
            _ => 0,
        };
        gap = Math.Max(0, gap);
        double cw = v.ColumnWidth.Kind == LengthKind.Auto ? 0 : Math.Max(0, v.ColumnWidth.Value);
        int n = Math.Max(1, v.ColumnCount);
        // A given column-width is what the columns are at their narrowest (the content is allowed to overflow them); the column-span: all
        // children are outside the columns, so the widest of them is a floor for the whole container.
        double colMin = v.ColumnWidth.Kind == LengthKind.Auto ? min : cw;
        double colMax = Math.Max(max, cw);
        min = Math.Max((n * colMin) + ((n - 1) * gap), spanMin);
        max = Math.Max((n * colMax) + ((n - 1) * gap), spanMax);
    }
}
