using OneRender.Style;
using OneRender.Tree;

namespace OneRender.Layout;

public sealed partial class BlockLayoutEngine
{
    /// <summary>
    /// Builds the grid of a table about to be opened and settles its border and padding (CSS2 §17.6.2: a collapsing table has half of
    /// the outer collapsed borders as its border and no padding). Returns null when tables nest too deeply; the box is then laid out as a block.
    /// </summary>
    private TableLevel? TablePrepare(Box table, double basis)
    {
        TableLevel? L = AcquireTable();
        if (L is null)
        {
            return null;
        }

        BuildTable(L, table);
        PrepareTableBorders(L, table, basis);
        return L;
    }

    /// <summary>Lays out the rows, cells and captions of the table whose frame is at <paramref name="ni"/> (CSS2 §17.5).</summary>
    private void TableOpen(int ni, Box table, TableLevel L, double basis)
    {
        try
        {
            TableLayoutAll(ni, table, L, basis);
        }
        finally
        {
            ReleaseTable();
        }
    }

    // CSS2 §9.3.1 does not let a table part hold boxes of its own: an absolutely positioned child of a table, row group or row is positioned
    // against its containing block like any other, and its static position is the table's content origin (a box in no column or row has no
    // better place). Without this the box was dropped from layout altogether.
    private void QueueTablePartAbsolutes(int ni, Box table, double left, double right, double top)
    {
        for (Box a = table.FirstChild; !a.IsNull; a = a.NextSibling)
        {
            QueueIfAbsolute(ni, a, left, right, top);
            if (a.Kind != BoxKind.Container || a.Context is not (FormattingContext.TableRowGroup or FormattingContext.TableHeaderGroup or FormattingContext.TableFooterGroup or FormattingContext.TableRow))
            {
                continue;
            }

            for (Box b = a.FirstChild; !b.IsNull; b = b.NextSibling)
            {
                QueueIfAbsolute(ni, b, left, right, top);
                if (b.Kind == BoxKind.Container && b.Context == FormattingContext.TableRow)
                {
                    for (Box c = b.FirstChild; !c.IsNull; c = c.NextSibling)
                    {
                        QueueIfAbsolute(ni, c, left, right, top);
                    }
                }
            }
        }
    }

    private void QueueIfAbsolute(int ni, Box b, double left, double right, double top)
    {
        if (b.Kind == BoxKind.Container && (b.Flags & BoxTraits.OutOfFlow) != 0 && b.Values.Position is PositionKind.Absolute or PositionKind.Fixed && b.Values.Floating == FloatKind.None && _absCount < MaxAbsolute)
        {
            Enqueue(in _frames[ni], b, left, right, top);
        }
    }

    private void TableLayoutAll(int ni, Box table, TableLevel L, double basis)
    {
        ref readonly ComputedValues tv = ref table.Values;
        double borderW = _frames[ni].W;
        double contentW = _frames[ni].ContentWidth;
        double originX = _frames[ni].ContentLeft;
        double originY = _frames[ni].ContentTop;
        double specH = _frames[ni].SpecH;
        double minH = _frames[ni].MinH;
        if (_quirks && L.GroupCount == 0 && L.CaptionCount == 0)
        {
            // Quirks section 3.10: a table with no row group and no caption has a used height of 0 (Chrome 156 keeps its border).
            _frames[ni].SpecH = specH = 0;
            _frames[ni].MinH = minH = 0;
        }

        int tableFrag = _frames[ni].Frag;
        var tableFragment = new Fragment(_out, tableFrag);
        bool fixedLayout = IsFixedLayout(in tv);
        int C = L.ColumnCount, R = L.RowCount;
        AnalyzeColumns(L, table, basis);
        AssignColumnWidths(L, contentW, fixedLayout);

        int visibleCols = 0;
        double gridW = 0;
        for (int j = 0; j < C; j++)
        {
            if (!L.Columns[j].Collapsed)
            {
                visibleCols++;
                gridW += L.Columns[j].Width;
            }
        }

        double x = originX + (visibleCols > 0 ? L.SpacingH : 0);
        double rowX = x;
        bool anyBefore = false;
        for (int j = L.Rtl ? C - 1 : 0; L.Rtl ? j >= 0 : j < C; j += L.Rtl ? -1 : 1)
        {
            ref TableColumn col = ref L.Columns[j];
            // A collapsed column sits where the previous column ended and takes no spacing (CSS2 §17.5.5).
            col.X = col.Collapsed && anyBefore ? x - L.SpacingH : x;
            if (!col.Collapsed)
            {
                x += col.Width + L.SpacingH;
                anyBefore = true;
            }
        }

        double rowW = visibleCols > 0 ? gridW + (L.SpacingH * (visibleCols - 1)) : 0;

        // Top captions come first (CSS2 §17.4.1).
        double y = 0;
        for (int i = 0; i < L.CaptionCount; i++)
        {
            Box cap = _boxes.Make(L.Captions[i]);
            if (cap.Values.CaptionSide == CaptionSideKind.Top)
            {
                // CSS Tables 3 §2: the caption belongs to the table wrapper box, outside the table's border and padding, so it starts at the
                // frame's edge; the grid (with its border and padding) follows it.
                y = PlaceCaption(ni, tableFragment, cap, borderW, 0, y);
            }
        }

        double gridTop = y;
        if (_frames[ni].WrapperHeight && !double.IsNaN(specH))
        {
            // CSS Tables 3 §3: a height the flex algorithm gave the table is the wrapper box's, which holds the captions; the grid takes
            // what they leave.
            double bottomCaptions = 0;
            for (int i = 0; i < L.CaptionCount; i++)
            {
                Box cap = _boxes.Make(L.Captions[i]);
                if (cap.Values.CaptionSide != CaptionSideKind.Bottom)
                {
                    continue;
                }

                FragmentMark mark = _out.Mark(tableFragment);
                int absMark = _absCount;
                Fragment cf = RunIndependent(cap, tableFragment, borderW, double.NaN, out Insets cm);
                if (!cf.IsNull)
                {
                    bottomCaptions += _out.BorderBoxOf(cf.Index).Height + cm.Top + cm.Bottom;
                }

                _out.Truncate(mark);
                MemoTruncate(mark.Count);
                _frag.DropPlansFrom(mark.Count);
                _frag.DropPlansFrom(mark.Count);
                _absCount = absMark;
            }

            specH = Math.Max(0, specH - gridTop - bottomCaptions);
        }

        int visibleRows = 0;
        for (int r = 0; r < R; r++)
        {
            if (!L.Rows[r].Collapsed)
            {
                visibleRows++;
            }
        }

        QueueTablePartAbsolutes(ni, table, originX, originX + contentW, originY + gridTop);

        // The six layers (CSS2 §17.5.1) paint in tree order: column groups and columns first, then row groups, rows and cells.
        CreateColumnFragments(L, tableFragment);

        // CSS2 §17.5.3 and CSS Tables 3 §3.6: in a table of one row with a specified height, a cell's percentage height has that row's height
        // for a basis, so the cell's own percentage-sized content can resolve against it.
        L.RowBasisH = R == 1 && !double.IsNaN(specH) ? Math.Max(0, specH - (L.SpacingV * 2)) : double.NaN;

        // Rows, cells: lay each cell out at its column width to learn its height.
        FragmentMark rowsMark = _out.Mark(tableFragment);
        int rowsAbs = _absCount;
        bool redone = false;

        // CSS2 §17.5.5 and CSS Tables 3 §3.6: row heights are worked out as if no row were collapsed (so a specified table height is shared out
        // among every row, and a cell that spans a collapsed row has its full height to grow into); the collapsed rows are then taken out.
        for (int r = 0; r < R; r++)
        {
            L.Rows[r].WasCollapsed = L.Rows[r].Collapsed;
            L.Rows[r].Collapsed = false;
        }

    RedoRows:
        int curGroup = -2;
        int nextGroup = 0;
        Fragment groupFrag = default;
        for (int r = 0; r < R; r++)
        {
            if ((r & 63) == 63)
            {
                _token.ThrowIfCancellationRequested();
            }

            ref TableRow row = ref L.Rows[r];
            if (row.Group != curGroup)
            {
                curGroup = row.Group;
                groupFrag = default;
                if (curGroup >= 0)
                {
                    MakeEmptyGroupFragments(L, tableFragment, nextGroup, curGroup);
                    nextGroup = curGroup + 1;
                    groupFrag = _out.AddBox(tableFragment, _boxes.Make(L.Groups[curGroup].Box), new Rect(0, 0, 0, 0));
                    L.Groups[curGroup].Frag = groupFrag.Index;
                }
            }

            Fragment rowParent = groupFrag.IsNull ? tableFragment : groupFrag;
            Fragment rowFrag = _out.AddBox(rowParent, _boxes.Make(row.Box), new Rect(0, 0, 0, 0));
            row.Frag = rowFrag.Index;
            // A cell shorter than its baseline is deep has a negative part below it, which counts: alone it must not make its row taller (CSS2 §17.5.3).
            double h = 0, asc = 0, below = double.NegativeInfinity;
            row.SpecifiedHeight = !double.IsNaN(row.Spec);
            for (int k = 0; k < row.CellCount; k++)
            {
                ref TableCell cell = ref L.Cells[row.FirstCell + k];
                MeasureCell(L, ref cell, rowFrag, contentW);
                if (cell.Frag < 0)
                {
                    continue;
                }

                if (cell.RowSpan == 1)
                {
                    row.SpecifiedHeight |= _boxes.Make(cell.Box).Values.Height.Kind == LengthKind.Px;
                    // A cell with nothing in it has no baseline for the row to line up with.
                    if (IsBaselineAligned(_boxes.Make(cell.Box).Values.VerticalAlign) && !(cell.Synth && _boxes.Make(cell.Box).FirstChild.IsNull))
                    {
                        asc = Math.Max(asc, cell.Baseline);
                        below = Math.Max(below, cell.Height - cell.Baseline);
                    }
                    else
                    {
                        h = Math.Max(h, cell.Height);
                    }
                }
            }

            row.Ascent = asc;
            row.Height = Math.Max(Math.Max(double.IsNaN(row.Spec) ? 0 : row.Spec, h), asc + below);
        }

        MakeEmptyGroupFragments(L, tableFragment, nextGroup, L.GroupCount);

        // Cells that span rows raise the rows they cover when they are taller than them (CSS2 §17.5.3).
        for (int i = 0; i < L.CellCount; i++)
        {
            ref TableCell cell = ref L.Cells[i];
            if (cell.Skip || cell.Frag < 0 || cell.RowSpan == 1)
            {
                continue;
            }

            int n = 0;
            double sum = 0;
            for (int r = cell.Row; r < cell.Row + cell.RowSpan; r++)
            {
                if (!L.Rows[r].Collapsed)
                {
                    n++;
                    sum += L.Rows[r].Height;
                }
            }

            if (n == 0)
            {
                continue;
            }

            double need = cell.Height - (sum + (L.SpacingV * (n - 1)));
            if (need > 0)
            {
                // CSS2 §17.5.3 leaves the split open. Chrome 156 gives each spanned row a share of the shortfall in proportion to
                // its height, so a row that is empty stays empty, and when every spanned row is empty the last one takes it all.
                int lastRow = -1;
                for (int r = cell.Row; r < cell.Row + cell.RowSpan; r++)
                {
                    if (!L.Rows[r].Collapsed)
                    {
                        lastRow = r;
                    }
                }

                for (int r = cell.Row; r < cell.Row + cell.RowSpan; r++)
                {
                    if (!L.Rows[r].Collapsed)
                    {
                        L.Rows[r].Height += sum > 0 ? need * L.Rows[r].Height / sum : r == lastRow ? need : 0;
                    }
                }
            }
        }

        // A row group's specified height is a minimum for its rows together (CSS Tables 3 §3.6 row measures): the shortfall is shared by the
        // rows as a spanning cell's is.
        for (int g = 0; g < L.GroupCount; g++)
        {
            ref TableGroup grp = ref L.Groups[g];
            if (double.IsNaN(grp.Spec) || grp.RowCount == 0)
            {
                continue;
            }

            double gsum = L.SpacingV * (grp.RowCount - 1);
            for (int r = grp.FirstRow; r < grp.FirstRow + grp.RowCount; r++)
            {
                gsum += L.Rows[r].Height;
            }

            double gneed = grp.Spec - gsum;
            if (gneed > 0)
            {
                double rowSum = gsum - (L.SpacingV * (grp.RowCount - 1));
                int lastRowOfGroup = grp.FirstRow + grp.RowCount - 1;
                for (int r = grp.FirstRow; r <= lastRowOfGroup; r++)
                {
                    L.Rows[r].Height += rowSum > 0 ? gneed * L.Rows[r].Height / rowSum : r == lastRowOfGroup ? gneed : 0;
                }
            }
        }

        double rowsTotal = 0;
        for (int r = 0; r < R; r++)
        {
            if (!L.Rows[r].Collapsed)
            {
                rowsTotal += L.Rows[r].Height;
            }
        }

        rowsTotal += R > 0 ? L.SpacingV * (R + 1) : 0;

        // A specified height (or min-height) is a minimum for the grid: the extra goes to the rows in proportion to their heights.
        double target = rowsTotal;
        if (!double.IsNaN(specH))
        {
            target = Math.Max(target, specH);
        }

        target = Math.Max(target, minH);
        if (target > rowsTotal && R > 0)
        {
            double extra = target - rowsTotal;
            // The extra height goes to the rows whose height is not specified, when there are any; all rows share it otherwise.
            // Header and footer group rows keep their height while body rows can take the extra (CSS2 §17.5.3 leaves it to the UA).
            bool anyBody = false;
            for (int r = 0; r < R; r++)
            {
                if (!L.Rows[r].Collapsed && !IsHeaderFooterRow(L, r))
                {
                    anyBody = true;
                    break;
                }
            }

            int autoRows = 0;
            double heights = 0;
            for (int r = 0; r < R; r++)
            {
                if (!L.Rows[r].Collapsed && !L.Rows[r].SpecifiedHeight && (!anyBody || !IsHeaderFooterRow(L, r)))
                {
                    autoRows++;
                    heights += L.Rows[r].Height;
                }
            }

            bool onlyAuto = autoRows > 0;
            if (!onlyAuto)
            {
                for (int r = 0; r < R; r++)
                {
                    if (!L.Rows[r].Collapsed && (!anyBody || !IsHeaderFooterRow(L, r)))
                    {
                        autoRows++;
                        heights += L.Rows[r].Height;
                    }
                }
            }

            for (int r = 0; r < R; r++)
            {
                ref TableRow row = ref L.Rows[r];
                if (!row.Collapsed && (!anyBody || !IsHeaderFooterRow(L, r)) && (!onlyAuto || !row.SpecifiedHeight))
                {
                    row.Height += heights > 0 ? extra * row.Height / heights : extra / autoRows;
                }
            }

            rowsTotal = target;
        }
        else if (target > rowsTotal)
        {
            // CSS2 §17.5.3: a table with no rows still honours its specified height.
            rowsTotal = target;
        }

        // An orthogonal cell's lines are as long as the row is tall (Writing Modes 4 §7.3.1), which is known only now: lay such cells
        // out again at the height they will have so that text-align and the like see the real line length.
        if (!redone)
        {
            bool again = false;
            for (int i = 0; i < L.CellCount; i++)
            {
                ref TableCell cell = ref L.Cells[i];
                if (cell.Skip || cell.Frag < 0 || !IsOrthogonalCell(L, in _boxes.Make(cell.Box).Values))
                {
                    continue;
                }

                double spanH = 0;
                int spanN = 0;
                for (int r = cell.Row; r < cell.Row + cell.RowSpan; r++)
                {
                    if (!L.Rows[r].Collapsed)
                    {
                        spanH += L.Rows[r].Height;
                        spanN++;
                    }
                }

                spanH += L.SpacingV * Math.Max(0, spanN - 1);
                if (spanH > cell.Height + 0.001)
                {
                    cell.ForceH = spanH;
                    again = true;
                }
            }

            if (again)
            {
                redone = true;
                // The positioned boxes the discarded cells queued point at fragments that no longer exist; the redo queues them again.
                _out.Truncate(rowsMark);
                MemoTruncate(_out.Count);
                _frag.DropPlansFrom(_out.Count);
                _absCount = Math.Min(_absCount, rowsAbs);
                goto RedoRows;
            }
        }

        double removedRows = 0;
        int rowsLeft = 0;
        for (int r = 0; r < R; r++)
        {
            ref TableRow row = ref L.Rows[r];
            row.Collapsed = row.WasCollapsed;
            if (row.Collapsed)
            {
                removedRows += row.Height + (KeepsGroupSlot(L, r) ? 0 : L.SpacingV);
                row.Height = 0;
            }
            else
            {
                rowsLeft++;
            }
        }

        if (R > 0)
        {
            rowsTotal = rowsLeft > 0 ? rowsTotal - removedRows : 0;
        }

        // Positions.
        double ry = gridTop + (visibleRows > 0 ? L.SpacingV : 0);
        bool anyRowBefore = false;
        for (int r = 0; r < R; r++)
        {
            ref TableRow row = ref L.Rows[r];
            // A collapsed row sits where the previous row ended and takes no spacing (CSS2 §17.5.5). A collapsed row group is one empty
            // row of zero height that keeps its spacing, however many rows it holds; they all sit at that slot.
            row.Y = row.Collapsed && anyRowBefore ? ry - L.SpacingV : ry;
            if (!row.Collapsed || KeepsGroupSlot(L, r))
            {
                ry += row.Height + L.SpacingV;
                anyRowBefore = true;
            }
        }

        double ovL = 0, ovT = 0, ovR = borderW, ovB = 0;
        double firstBaseline = double.NaN;
        for (int g = 0; g < L.GroupCount; g++)
        {
            ref TableGroup grp = ref L.Groups[g];
            if (grp.Frag < 0)
            {
                continue;
            }

            int first = -1, last = -1;
            for (int r = grp.FirstRow; r < grp.FirstRow + grp.RowCount; r++)
            {
                if (!L.Rows[r].Collapsed)
                {
                    if (first < 0)
                    {
                        first = r;
                    }

                    last = r;
                }
            }

            if (first < 0)
            {
                // A group with no visible row is an empty box where its rows would have begun: the next row's place, or the grid's end.
                int next = grp.FirstRow + grp.RowCount;
                double ey = grp.RowCount > 0 ? L.Rows[grp.FirstRow].Y : next < R ? L.Rows[next].Y : ry - (anyRowBefore ? L.SpacingV : 0);
                // A collapsed group keeps its width and has no height; a group with no rows at all has neither.
                _out.SetBorderBox(new Fragment(_out, grp.Frag), new Rect(rowX, originY + ey, grp.RowCount > 0 ? rowW : 0, 0));
                continue;
            }

            double gy = L.Rows[first].Y;
            double gh = L.Rows[last].Y + L.Rows[last].Height - gy;
            _out.SetBorderBox(new Fragment(_out, grp.Frag), new Rect(rowX, originY + gy, rowW, gh));
        }

        for (int r = 0; r < R; r++)
        {
            ref TableRow row = ref L.Rows[r];
            if (row.Frag < 0)
            {
                continue;
            }

            double px = 0, py = 0;
            if (row.Group >= 0 && L.Groups[row.Group].Frag >= 0)
            {
                Rect gb = _out.BorderBoxOf(L.Groups[row.Group].Frag);
                px = gb.X;
                py = gb.Y;
            }

            double rowAbsY = originY + row.Y;
            _out.SetBorderBox(new Fragment(_out, row.Frag), new Rect(rowX - px, rowAbsY - py, rowW, row.Height));
            for (int k = 0; k < row.CellCount; k++)
            {
                ref TableCell cell = ref L.Cells[row.FirstCell + k];
                if (cell.Frag < 0)
                {
                    continue;
                }

                PlaceCell(L, ref cell, rowX, rowAbsY, originY, ref ovL, ref ovT, ref ovR, ref ovB);
                ShiftRelative(L, cell.Frag, cell.Box, cell.Width, row.Spec);
            }

            if (double.IsNaN(firstBaseline) && r == FirstVisibleRow(L))
            {
                // Vertical text keeps the baseline of the first cell's own content, which central alignment is measured from.
                double bl = row.Ascent > 0 ? row.Ascent
                    : _boxes.Make(L.BoxIndex).Values.OwnFrame == FlowFrame.HorizontalTb || row.CellCount == 0 ? LowestContentBottom(L, in row)
                    : L.Cells[row.FirstCell].Synth ? row.Height - L.Cells[row.FirstCell].SynthBelow : L.Cells[row.FirstCell].Baseline;
                if (!double.IsNaN(bl))
                {
                    firstBaseline = originY + row.Y + bl;
                }
            }
        }

        // CSS2 §9.4.3 and CSS Position 3 §3.1: a relatively positioned row or row group moves after the table is laid out; its cells and rows
        // move with it, and the space it took stays where it was.
        for (int r = 0; r < R; r++)
        {
            if (L.Rows[r].Frag >= 0)
            {
                ShiftRelative(L, L.Rows[r].Frag, L.Rows[r].Box, rowW,
                    L.Rows[r].Group >= 0 ? SpecifiedPx(in _boxes.Make(L.Groups[L.Rows[r].Group].Box).Values) : SpecifiedPx(in _boxes.Make(L.BoxIndex).Values));
            }
        }

        for (int g = 0; g < L.GroupCount; g++)
        {
            if (L.Groups[g].Frag >= 0)
            {
                ShiftRelative(L, L.Groups[g].Frag, L.Groups[g].Box, rowW, SpecifiedPx(in _boxes.Make(L.BoxIndex).Values));
            }
        }

        FinishColumnFragments(L, originY, gridTop, rowsTotal);

        double bottom = gridTop + rowsTotal;
        for (int i = 0; i < L.CaptionCount; i++)
        {
            Box cap = _boxes.Make(L.Captions[i]);
            if (cap.Values.CaptionSide == CaptionSideKind.Bottom)
            {
                if (L.Collapse)
                {
                    // The collapsed table's half-borders wrap the grid only; a bottom caption sits below them (CSS2 §17.4).
                    bottom = PlaceCaption(ni, tableFragment, cap, borderW, originY, bottom + L.Bb) - L.Bb;
                }
                else
                {
                    // Below the grid's bottom border and padding, which the frame's content bottom does not include.
                    bottom = PlaceCaption(ni, tableFragment, cap, borderW, originY + _frames[ni].BottomEdge, bottom);
                }
            }
        }

        if (L.Collapse)
        {
            TableBorderPaint tp = CollapsedPaint(in L.Tt, in L.Tr, in L.Tb, in L.Tl);
            tp.Segmented = L.Segmented;
            _out.SetTableBorders(tableFrag, tp);
        }

        ref Frame f = ref _frames[ni];
        f.Cursor = bottom;
        f.NextChild = -1;
        f.SpecH = double.NaN;
        f.MinH = 0;
        f.MaxH = double.PositiveInfinity;
        f.Flags |= FrameFlags.HasContent | FrameFlags.AnyChild;
        f.FirstBaseline = firstBaseline;
        f.OvL = Math.Min(f.OvL, ovL);
        f.OvT = Math.Min(f.OvT, ovT);
        f.OvR = Math.Max(f.OvR, ovR);
        f.OvB = Math.Max(f.OvB, ovB);
        RememberTable(table, L, fixedLayout, redone, specH, minH, contentW, rowX, rowW, borderW);
    }

    private TableBorderPaint CollapsedPaint(in TableEdge top, in TableEdge right, in TableEdge bottom, in TableEdge left)
    {
        var p = default(TableBorderPaint);
        p.StyleTop = EdgeStyle(in top);
        p.StyleRight = EdgeStyle(in right);
        p.StyleBottom = EdgeStyle(in bottom);
        p.StyleLeft = EdgeStyle(in left);
        p.ColorTop = EdgeColor(in top);
        p.ColorRight = EdgeColor(in right);
        p.ColorBottom = EdgeColor(in bottom);
        p.ColorLeft = EdgeColor(in left);
        return p;
    }

    private static BorderStyleKind EdgeStyle(in TableEdge e) => e.Prio == 0 ? BorderStyleKind.None : (BorderStyleKind)e.Style;

    private ColorValue EdgeColor(in TableEdge e)
    {
        if (e.Prio == 0)
        {
            return ColorValue.Transparent;
        }

        ref readonly ComputedValues v = ref _boxes.Make(e.Box).Values;
        ColorValue c = e.Side switch { 0 => v.BorderTopColor, 1 => v.BorderRightColor, 2 => v.BorderBottomColor, _ => v.BorderLeftColor };
        return c.Resolve(v.Color);
    }

    private static bool KeepsGroupSlot(TableLevel L, int r)
    {
        int g = L.Rows[r].Group;
        return g >= 0 && L.Groups[g].Collapsed && L.Groups[g].FirstRow == r;
    }

    private static int FirstVisibleRow(TableLevel L)
    {
        for (int r = 0; r < L.RowCount; r++)
        {
            if (!L.Rows[r].Collapsed)
            {
                return r;
            }
        }

        return -1;
    }

    // A row group with no rows still has a box, an empty one (CSS Tables 3 §3.6): made in tree order, before the group after it.
    private void MakeEmptyGroupFragments(TableLevel L, Fragment tableFragment, int from, int to)
    {
        for (int g = from; g < to && g < L.GroupCount; g++)
        {
            if (L.Groups[g].RowCount == 0)
            {
                L.Groups[g].Frag = _out.AddBox(tableFragment, _boxes.Make(L.Groups[g].Box), new Rect(0, 0, 0, 0)).Index;
            }
        }
    }

    private bool IsHeaderFooterRow(TableLevel L, int r)
    {
        int g = L.Rows[r].Group;
        return g >= 0 && _boxes.Make(L.Groups[g].Box).Context is FormattingContext.TableHeaderGroup or FormattingContext.TableFooterGroup;
    }

    // A cell whose writing mode is orthogonal to the table's.
    private bool IsOrthogonalCell(TableLevel L, in ComputedValues cv) =>
        cv.IsFlowRoot && (cv.OwnFrame == FlowFrame.HorizontalTb) != (_boxes.Make(L.BoxIndex).Values.OwnFrame == FlowFrame.HorizontalTb);

    // CSS2 section 17.5.3: a row with no baseline-aligned content has its baseline at the lowest content box edge of its cells, from the
    // row's top. A cell that spans further rows ends outside this one. A row with no cell at all has its baseline at its top; one
    // whose cells all span further has none (NaN).
    private double LowestContentBottom(TableLevel L, in TableRow row)
    {
        double lowest = row.CellCount == 0 ? 0 : double.NaN;
        for (int k = 0; k < row.CellCount; k++)
        {
            ref TableCell cell = ref L.Cells[row.FirstCell + k];
            if (cell.Frag < 0 || cell.RowSpan != 1)
            {
                continue;
            }

            Fragment f = new(_out, cell.Frag);
            double bottom = row.Height - f.Border.Bottom - f.Padding.Bottom;
            lowest = double.IsNaN(lowest) ? bottom : Math.Max(lowest, bottom);
        }

        return lowest;
    }

    private static bool IsBaselineAligned(VerticalAlignKind k) => k is not (VerticalAlignKind.Top or VerticalAlignKind.Bottom or VerticalAlignKind.Middle);

    private double PlaceCaption(int ni, Fragment tableFragment, Box cap, double tableBorderW, double originY, double y)
    {
        Fragment cf = RunIndependent(cap, tableFragment, tableBorderW, double.NaN, out Insets m);
        if (cf.IsNull)
        {
            return y;
        }

        Rect r = _out.BorderBoxOf(cf.Index);
        y += m.Top;
        // CSS2 §9.4.3: a relatively positioned caption is moved after it is placed; the space it took stays where it was.
        RelativeOffset(in cap.Values, tableBorderW, double.NaN, (_frames[ni].Flags & FrameFlags.Rtl) != 0, out double cdx, out double cdy);
        _out.SetBorderBox(cf, new Rect(m.Left + cdx, originY + y + cdy, r.Width, r.Height));
        Rect ov = ClippedOverflow(in cap.Values, _out.OverflowOf(cf.Index), r.Width, r.Height);
        ref Frame f = ref _frames[ni];
        f.OvL = Math.Min(f.OvL, m.Left + Math.Min(0, ov.X));
        f.OvR = Math.Max(f.OvR, m.Left + Math.Max(r.Width, ov.X + ov.Width));
        f.OvB = Math.Max(f.OvB, originY + y + Math.Max(r.Height, ov.Y + ov.Height));
        return y + r.Height + m.Bottom;
    }

    private void MeasureCell(TableLevel L, ref TableCell cell, Fragment rowFrag, double tableContentW)
    {
        double w = 0;
        int n = 0;
        double natural = 0;
        for (int j = cell.Col; j < cell.Col + cell.ColSpan; j++)
        {
            natural += L.Columns[j].NatMax;
            if (!L.Columns[j].Collapsed)
            {
                w += L.Columns[j].Width;
                n++;
            }
        }

        bool inCollapsed = n == 0;
        FragmentMark collapsedMark = default;
        if (inCollapsed)
        {
            // CSS2 §17.5.5: a cell in a collapsed column is not shown, but the rows are as tall as its content makes them, so it is laid
            // out at the width its column would have had and then dropped, keeping an empty box.
            natural += L.SpacingH * (cell.ColSpan - 1);
            collapsedMark = _out.Mark(rowFrag);
            w = natural;
        }
        else
        {
            w += L.SpacingH * (n - 1);
        }

        cell.Width = inCollapsed ? 0 : w;
        _tcActive = true;
        _tcT = cell.Bt;
        _tcR = cell.Br;
        _tcB = cell.Bb;
        _tcL = cell.Bl;
        _shrinkNext = false;
        _absForce = true;
        _absW = w;
        _absMl = 0;
        _absMr = 0;
        _absH = double.NaN;
        Box cb = _boxes.Make(cell.Box);
        if (cell.ForceH > 0)
        {
            ref readonly ComputedValues fv = ref cb.Values;
            _absH = Math.Max(0, cell.ForceH - cell.Bt - cell.Bb - BlockPad(fv.PaddingTop, tableContentW) - BlockPad(fv.PaddingBottom, tableContentW));
        }
        else if (!double.IsNaN(L.RowBasisH) && cell.RowSpan == 1 && cb.Values.Height.Kind == LengthKind.Percent)
        {
            ref readonly ComputedValues pv = ref cb.Values;
            _absH = Math.Max(0, (L.RowBasisH * pv.Height.Value / 100) - cell.Bt - cell.Bb - BlockPad(pv.PaddingTop, tableContentW) - BlockPad(pv.PaddingBottom, tableContentW));
        }

        int savedAbs = _absCount;
        // CSS Position 3 §2.1 and CSS Transforms 1 §2: a positioned or transformed row or row group is the containing block of what its cells
        // position. Neither has a frame of its own, so the cell is told.
        ref readonly ComputedValues rowValues = ref _boxes.Make(_out.BoxOf(rowFrag.Index)).Values;
        bool rowTransformed = rowValues.CreatesTransformContext;
        bool groupTransformed = false;
        if (rowValues.Position != PositionKind.Static || rowTransformed)
        {
            _cbOverride = rowFrag.Index;
        }

        if (!rowFrag.Parent.IsNull)
        {
            ref readonly ComputedValues groupValues = ref _boxes.Make(_out.BoxOf(rowFrag.Parent.Index)).Values;
            groupTransformed = _boxes.Make(_out.BoxOf(rowFrag.Parent.Index)).Context
                is FormattingContext.TableRowGroup or FormattingContext.TableHeaderGroup or FormattingContext.TableFooterGroup && groupValues.CreatesTransformContext;
            if (_cbOverride < 0 && (groupValues.Position != PositionKind.Static || groupTransformed))
            {
                _cbOverride = rowFrag.Parent.Index;
            }
        }

        if (rowTransformed || groupTransformed)
        {
            _tfOverride = rowTransformed ? rowFrag.Index : rowFrag.Parent.Index;
        }

        Fragment f = RunIndependent(cb, rowFrag, tableContentW, double.NaN, out _);
        _absForce = false;
        _tcActive = false;
        if (f.IsNull)
        {
            cell.Frag = -1;
            return;
        }

        cell.Frag = f.Index;
        Rect r = _out.BorderBoxOf(f.Index);
        cell.Height = r.Height;
        double bl = _out.BaselineOf(f.Index);
        if (double.IsNaN(bl))
        {
            // CSS2 §17.5.3: a cell without a line box has its baseline at the bottom of its content.
            cell.SynthBelow = cell.Bb + BlockPad(cb.Values.PaddingBottom, tableContentW);
            bl = r.Height - cell.SynthBelow;
            cell.Synth = true;
        }
        else
        {
            cell.Synth = false;
        }

        cell.Baseline = bl;
        if (inCollapsed)
        {
            _out.Truncate(collapsedMark);
            MemoTruncate(_out.Count);
            _frag.DropPlansFrom(_out.Count);
            ForgetRecord(cb.Index);
            _absCount = Math.Min(_absCount, savedAbs);
            cell.Frag = _out.AddBox(rowFrag, cb, new Rect(0, 0, 0, 0)).Index;
        }
    }

    private static double SpecifiedPx(in ComputedValues v) => v.Height.Kind == LengthKind.Px ? v.Height.Resolve(0) : double.NaN;

    // Moves a table part's border box by its own relative offset; percentages resolve against the part's containing block width, and a height that
    // depends on content makes a percentage inset auto; the height basis is the containing part's specified height (CSS Position 3 §3.1).
    private void ShiftRelative(TableLevel L, int frag, int box, double basisW, double basisH)
    {
        ref readonly ComputedValues v = ref _boxes.Make(box).Values;
        if (v.Position != PositionKind.Relative)
        {
            return;
        }

        RelativeOffset(in v, basisW, basisH, L.Rtl, out double dx, out double dy);
        if (dx != 0 || dy != 0)
        {
            Rect b = _out.BorderBoxOf(frag);
            _out.SetBorderBox(new Fragment(_out, frag), new Rect(b.X + dx, b.Y + dy, b.Width, b.Height));
        }
    }

    private void PlaceCell(TableLevel L, ref TableCell cell, double rowX, double rowAbsY, double originY, ref double ovL, ref double ovT, ref double ovR, ref double ovB)
    {
        double h = 0;
        int n = 0;
        for (int r = cell.Row; r < cell.Row + cell.RowSpan; r++)
        {
            if (!L.Rows[r].Collapsed)
            {
                h += L.Rows[r].Height;
                n++;
            }
        }

        h += L.SpacingV * Math.Max(0, n - 1);
        var frag = new Fragment(_out, cell.Frag);
        if (L.Collapse)
        {
            TableBorderPaint cp = CollapsedPaint(in cell.Et, in cell.Er, in cell.Eb, in cell.El);
            int rows = L.RowCount, cols = L.ColumnCount;
            if ((L.Segmented & 1) != 0 && cell.Row == 0) { cp.OuterTop = (float)HalfBefore(cell.Et.Width); }
            if ((L.Segmented & 2) != 0 && (L.Rtl ? cell.Col == 0 : cell.Col + cell.ColSpan == cols)) { cp.OuterRight = (float)(cell.Er.Width - HalfBefore(cell.Er.Width)); }
            if ((L.Segmented & 4) != 0 && cell.Row + cell.RowSpan == rows) { cp.OuterBottom = (float)(cell.Eb.Width - HalfBefore(cell.Eb.Width)); }
            if ((L.Segmented & 8) != 0 && (L.Rtl ? cell.Col + cell.ColSpan == cols : cell.Col == 0)) { cp.OuterLeft = (float)HalfBefore(cell.El.Width); }
            _out.SetTableBorders(cell.Frag, cp);
        }

        Rect old = _out.BorderBoxOf(cell.Frag);
        double cx = L.Columns[cell.Col].X;
        for (int j = cell.Col + 1; j < cell.Col + cell.ColSpan; j++)
        {
            if (!L.Columns[j].Collapsed)
            {
                cx = L.Columns[cell.Col].Collapsed ? L.Columns[j].X : Math.Min(cx, L.Columns[j].X);
            }
        }

        _out.SetBorderBox(frag, new Rect(cx - rowX, 0, cell.Width, h));

        // CSS2 §17.5.3: the cell's content moves within the cell according to vertical-align.
        ref readonly ComputedValues cv = ref _boxes.Make(cell.Box).Values;
        double dy = 0;
        double alignH = h;
        double used = cell.Height;
        VerticalAlignKind va = cv.VerticalAlign;
        // CSS Align 3 §6.3 (block containers): a table cell's `align-content` other than normal overrides `vertical-align`; `normal` maps
        // vertical-align to a safe alignment, and an unsafe value may shift the content past the start edge.
        bool unsafeShift = false;
        if (cv.AlignContent != AlignKind.Normal)
        {
            unsafeShift = cv.AlignContentOverflow == AlignOverflowKind.Unsafe;
            va = cv.AlignContent switch
            {
                AlignKind.End or AlignKind.FlexEnd or AlignKind.SelfEnd or AlignKind.LastBaseline => VerticalAlignKind.Bottom,
                AlignKind.Center => VerticalAlignKind.Middle,
                _ => VerticalAlignKind.Top,
            };
        }

        // The cell's own block axis in page terms when it is orthogonal to the table: the content is already in page axes here.
        int orthAxis = 0; // 0 none, 1 page y, 2 page x growing right, 3 page x growing left
        if (cv.IsFlowRoot && (cv.OwnFrame == FlowFrame.HorizontalTb) != (_boxes.Make(L.BoxIndex).Values.OwnFrame == FlowFrame.HorizontalTb))
        {
            orthAxis = cv.OwnFrame == FlowFrame.HorizontalTb ? 1 : cv.OwnFrame == FlowFrame.VerticalRl ? 3 : 2;
        }

        if (orthAxis != 0)
        {
            // Writing Modes 4 §7.3 / Tables 3: the content of an orthogonal cell has its own block axis, which runs along the table's
            // inline axis. vertical-align moves it along that axis within the cell's extent there; baseline alignment has no baseline
            // to use and behaves as top.
            alignH = cell.Width;
            used = 0;
            double minStart = double.PositiveInfinity;
            for (int c = _out.FirstChildOf(cell.Frag); c >= 0; c = _out.NextSiblingOf(c))
            {
                Rect cb = _out.BorderBoxOf(c);
                used = Math.Max(used, orthAxis == 1 ? cb.Y + cb.Height : cb.X + cb.Width);
                minStart = Math.Min(minStart, orthAxis == 1 ? cb.Y : cb.X);
            }

            if (orthAxis == 3)
            {
                used = double.IsPositiveInfinity(minStart) ? 0 : cell.Width - minStart;
            }

            // The block-end border and padding in the cell's own frame.
            _boxes.UseInnerView(cell.Box);
            ref readonly ComputedValues ov0 = ref _boxes.Make(cell.Box).Values;
            used += ov0.BorderBottomWidth + Pad(ov0.PaddingBottom, cell.Width);
            _boxes.UseOuterView(cell.Box);

            if (IsBaselineAligned(va) || cv.Width.IsAuto)
            {
                // The content of a cell with no block size of its own already fills it.
                va = VerticalAlignKind.Top;
            }
        }
        else if (va is VerticalAlignKind.Bottom or VerticalAlignKind.Middle && !cv.Height.IsAuto)
        {
            // A cell's own height is a minimum (CSS2 §17.5.3): the content to align is what its children fill, plus the bottom padding and border.
            double inner = 0;
            for (int c = _out.FirstChildOf(cell.Frag); c >= 0; c = _out.NextSiblingOf(c))
            {
                Rect cb = _out.BorderBoxOf(c);
                inner = Math.Max(inner, cb.Y + cb.Height);
            }

            used = Math.Min(used, inner + cell.Bb + BlockPad(cv.PaddingBottom, cell.Width));
        }

        switch (va)
        {
            case VerticalAlignKind.Top:
                break;
            case VerticalAlignKind.Bottom:
                dy = alignH - used;
                break;
            case VerticalAlignKind.Middle:
                dy = (alignH - used) / 2;
                break;
            default:
                if (cell.RowSpan == 1)
                {
                    dy = L.Rows[cell.Row].Ascent - cell.Baseline;
                }

                break;
        }

        if ((dy > 0 || (unsafeShift && dy < 0)) && !double.IsNaN(dy))
        {
            // The content is moved where it lies, so a copy of it would be moved a second time.
            ForgetRecord(cell.Box);

            for (int c = _out.FirstChildOf(cell.Frag); c >= 0; c = _out.NextSiblingOf(c))
            {
                Rect cb = _out.BorderBoxOf(c);
                _out.SetBorderBox(new Fragment(_out, c), orthAxis switch
                {
                    2 => new Rect(cb.X + dy, cb.Y, cb.Width, cb.Height),
                    3 => new Rect(cb.X - dy, cb.Y, cb.Width, cb.Height),
                    _ => new Rect(cb.X, cb.Y + dy, cb.Width, cb.Height),
                });
            }

            // The static position of a positioned child moves with the content it would have been among (CSS Align 3 §7.1).
            for (int i = _absCount - 1; orthAxis < 2 && va is VerticalAlignKind.Middle or VerticalAlignKind.Bottom && i >= 0; i--)
            {
                if (_abs[i].Parent == cell.Frag)
                {
                    _abs[i].StaticTop += dy;
                }
            }

            double bl = _out.BaselineOf(cell.Frag);
            if (!double.IsNaN(bl))
            {
                _out.SetBaseline(frag, bl + dy);
            }
        }

        // CSS2 §17.5.5: a cell that covers a collapsed row is cut to the rows that remain, so its overflow past them does not count.
        Rect ov = n < cell.RowSpan ? new Rect(0, 0, cell.Width, h) : _out.OverflowOf(cell.Frag);
        double top = Math.Min(0, ov.Y);
        double bottom = n < cell.RowSpan ? h : Math.Max(h, ov.Y + ov.Height);
        top = Math.Min(top, unsafeShift && dy < 0 && n >= cell.RowSpan ? ov.Y + dy : top);
        bool shifted = dy > 0 || (unsafeShift && dy < 0);
        if (n >= cell.RowSpan && shifted && orthAxis == 0)
        {
            // Content moved down by vertical-align reaches dy further than it did, not the cell's own box with it (an empty cell moves nothing).
            double moved = 0;
            for (int c = _out.FirstChildOf(cell.Frag); c >= 0; c = _out.NextSiblingOf(c))
            {
                Rect cb = _out.BorderBoxOf(c);
                Rect co = _out.OverflowOf(c);
                moved = Math.Max(moved, cb.Y + Math.Max(cb.Height, co.Y + co.Height));
            }

            bottom = Math.Max(h, moved);
            bottom = Math.Max(bottom, Math.Min(ov.Y + ov.Height, h));
        }
        else if (n >= cell.RowSpan && shifted)
        {
            bottom = Math.Max(h, ov.Y + ov.Height + dy);
        }

        _out.SetScrollableOverflow(frag, new Rect(ov.X, top, ov.Width, bottom - top));
        _ = old;
        // The cell keeps its own overflow; what it clips the table does not take.
        ref readonly ComputedValues cellValues = ref _boxes.Make(_out.BoxOf(cell.Frag)).Values;
        if (cellValues.ContainsOverflow || cellValues.OverflowX != OverflowKind.Visible)
        {
            ov = new Rect(0, ov.Y, cell.Width, ov.Height);
        }

        if (cellValues.ContainsOverflow || cellValues.OverflowY != OverflowKind.Visible)
        {
            top = 0;
            bottom = h;
        }

        double ax = cx, ay = rowAbsY;
        ovL = Math.Min(ovL, ax + Math.Min(0, ov.X));
        ovT = Math.Min(ovT, ay + top);
        ovR = Math.Max(ovR, ax + Math.Max(cell.Width, ov.X + ov.Width));
        ovB = Math.Max(ovB, ay + bottom);
        _ = originY;
    }

    // ---- column and column group fragments, only for backgrounds (CSS2 §17.5.1 layers 2 and 3) ----

    private void CreateColumnFragments(TableLevel L, Fragment tableFragment)
    {
        int lastGroup = -1;
        int lastBox = -2;
        Fragment groupFrag = default;
        for (int j = 0; j < L.ColumnCount; j++)
        {
            ref TableColumn col = ref L.Columns[j];
            if (col.GroupBox != lastGroup)
            {
                lastGroup = col.GroupBox;
                lastBox = -2;
                groupFrag = default;
                if (lastGroup >= 0)
                {
                    groupFrag = _out.AddBox(tableFragment, _boxes.Make(lastGroup), new Rect(0, 0, 0, 0));
                }
            }

            col.GroupFrag = groupFrag.IsNull ? -1 : groupFrag.Index;

            // Every column and column group has a box, backgrounds or not; the columns a span attribute repeats share one.
            if (col.Box >= 0 && col.Box != lastBox)
            {
                col.Frag = _out.AddBox(groupFrag.IsNull ? tableFragment : groupFrag, _boxes.Make(col.Box), new Rect(0, 0, 0, 0)).Index;
            }

            lastBox = col.Box;
        }
    }

    private void FinishColumnFragments(TableLevel L, double originY, double gridTop, double rowsTotal)
    {
        int visibleRows = 0;
        for (int r = 0; r < L.RowCount; r++)
        {
            if (!L.Rows[r].Collapsed)
            {
                visibleRows++;
            }
        }

        // Column boxes cover the rows only, not the spacing above the first and below the last row (CSS2 §17.5.1).
        double top = originY + gridTop + (visibleRows > 0 ? L.SpacingV : 0);
        double height = Math.Max(0, rowsTotal - (visibleRows > 0 ? 2 * L.SpacingV : 0));
        int j = 0;
        while (j < L.ColumnCount)
        {
            int groupFrag = L.Columns[j].GroupFrag;
            int groupBox = L.Columns[j].GroupBox;
            int k = j;
            double gx0 = L.Columns[j].X, gx1 = gx0 + L.Columns[j].Width;
            while (k < L.ColumnCount && L.Columns[k].GroupBox == groupBox)
            {
                gx0 = Math.Min(gx0, L.Columns[k].X);
                gx1 = Math.Max(gx1, L.Columns[k].X + L.Columns[k].Width);
                k++;
            }

            if (groupFrag >= 0)
            {
                _out.SetBorderBox(new Fragment(_out, groupFrag), new Rect(gx0, top, gx1 - gx0, height));
            }

            int m = j;
            while (m < k)
            {
                int e = m + 1;
                while (e < k && L.Columns[e].Box == L.Columns[m].Box)
                {
                    e++;
                }

                if (L.Columns[m].Frag >= 0)
                {
                    double cx0 = L.Columns[m].X, cx1 = cx0 + L.Columns[m].Width;
                    bool allCollapsed = true;
                    for (int q = m; q < e; q++)
                    {
                        cx0 = Math.Min(cx0, L.Columns[q].X);
                        cx1 = Math.Max(cx1, L.Columns[q].X + L.Columns[q].Width);
                        allCollapsed &= L.Columns[q].Collapsed;
                    }

                    double px = groupFrag >= 0 ? gx0 : 0, py = groupFrag >= 0 ? top : 0;
                    // A collapsed column has no width and no height (CSS2 §17.5.5).
                    _out.SetBorderBox(new Fragment(_out, L.Columns[m].Frag), new Rect(cx0 - px, top - py, cx1 - cx0, allCollapsed ? 0 : height));
                }

                m = e;
            }

            j = k;
        }
    }
}
