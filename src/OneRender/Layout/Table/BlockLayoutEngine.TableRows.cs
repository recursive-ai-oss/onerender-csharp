using OneRender.Style;
using OneRender.Tree;

namespace OneRender.Layout;

public sealed partial class BlockLayoutEngine
{
    // ---------------------------------------------------------------------------------------------------------------------
    // Rows added to, dropped from and edited in a long table.
    //
    // A table is laid out as a whole because a cell can widen its column, and the column decides the width of every cell below it (CSS2 §17.5.2). When the edit leaves
    // the widths of the columns as they were, the rows it did not touch are exactly where they were, only lower or higher by the height that came or went, so the
    // rows that changed are laid out alone, at the widths the columns have, and written into the row group's fragment between the rows that stay. The rule that says the
    // columns keep their widths:
    //   - table-layout: fixed: the widths come from the table's width and the first row (CSS2 §17.5.2.1), so any row but the first may change as it likes;
    //   - automatic layout: a column is as wide as its widest cell asks (minimum and maximum content width, CSS2 §17.5.2.2). A record kept from the last layout of the
    //     table says how wide the widest cell of each column is and how many cells ask exactly that; an edit leaves the column alone when no new cell asks for more, and
    //     the cells that go (or are replaced) are not the only ones that asked for the width they had.
    // Only tables with separate borders, no column elements, no spanning cells, no collapsed rows or columns, no height of their own and at least a few rows qualify;
    // anything else, and any edit this cannot account for, is laid out as a whole.
    // ---------------------------------------------------------------------------------------------------------------------

    /// <summary>Whether rows added to, dropped from and edited in a long table are laid out alone and written in place.</summary>
    internal static bool TableRowEditsEnabled { get => !t_tableRowEditsEnabledOff; set => t_tableRowEditsEnabledOff = !value; }

    [System.ThreadStatic]
    private static bool t_tableRowEditsEnabledOff;

    /// <summary>The fewest rows a table has for its layout to be remembered for row edits; a short table is cheap to lay out whole.</summary>
    internal static int TableRowEditsMinRows { get => 64 + t_tableRowEditsMinRowsChange; set => t_tableRowEditsMinRowsChange = value - 64; }

    [System.ThreadStatic]
    private static int t_tableRowEditsMinRowsChange;

    /// <summary>How many layouts wrote rows of a table in place (a diagnostic for tests and tooling).</summary>
    internal int TableRowLayouts { get; private set; }

    private const int MemoMaxColumns = 64;

    // Counts the layouts since the one a table's record was made in: an edit is laid out from the record only when no other layout has run since.
    private long _layoutSerial;
    private bool _inMiniRun;
    private readonly Dictionary<int, TableMemo> _tableMemos = [];

    private double[] _trSpareMin = [], _trSpareMax = [];
    private int[] _trSpareBox = [];

    // A table copied from the layout before is as it was then, so what was remembered of it for row edits still holds. What is kept by cell is
    // kept by the cell's fragment, which the copy moved.
    private void CarryTableRecords(FragmentTree prev, int copied)
    {
        if (_tableMemos.Count == 0 || _trialNesting > 0)
        {
            return;
        }

        foreach (KeyValuePair<int, TableMemo> entry in _tableMemos)
        {
            TableMemo m = entry.Value;
            if (m.Serial != _layoutSerial - 1 || m.Table >= _boxes.Count)
            {
                continue;
            }

            int old = prev.FirstFragmentOfBox(m.Table), p = old;
            while (p >= 0 && p != copied)
            {
                p = prev.ParentOf(p);
            }

            int now = p < 0 ? -1 : _out.FirstFragmentOfBox(m.Table);
            if (now < 0)
            {
                continue;
            }

            m.Serial = _layoutSerial;
            if (!m.Fixed)
            {
                CarryCellRecords(prev, m, now);
            }
        }
    }

    private void CarryCellRecords(FragmentTree prev, TableMemo m, int table)
    {
        if (_trSpareBox.Length < _out.Count + 16)
        {
            int n = _out.Count + (_out.Count / 2) + 16;
            _trSpareMin = new double[n];
            _trSpareMax = new double[n];
            _trSpareBox = new int[n];
        }

        Array.Fill(_trSpareBox, -1);
        for (int a = _out.FirstChildOf(table); a >= 0; a = _out.NextSiblingOf(a))
        {
            for (int b = _out.FirstChildOf(a); b >= 0; b = _out.NextSiblingOf(b))
            {
                // A row lies in the table itself or in a row group.
                CarryCell(prev, m, b);
                for (int c = _out.FirstChildOf(b); c >= 0; c = _out.NextSiblingOf(c))
                {
                    CarryCell(prev, m, c);
                }
            }
        }

        (m.CellMin, _trSpareMin) = (_trSpareMin, m.CellMin);
        (m.CellMax, _trSpareMax) = (_trSpareMax, m.CellMax);
        (m.CellBox, _trSpareBox) = (_trSpareBox, m.CellBox);
    }

    private void CarryCell(FragmentTree prev, TableMemo m, int cell)
    {
        int box = _out.BoxOf(cell);
        int old = box < 0 ? -1 : prev.FirstFragmentOfBox(box);
        if (old >= 0 && old < m.CellBox.Length && m.CellBox[old] == box)
        {
            _trSpareBox[cell] = box;
            _trSpareMin[cell] = m.CellMin[old];
            _trSpareMax[cell] = m.CellMax[old];
        }
    }

    private sealed class TableMemo
    {
        public long Serial;
        public int Table;
        public bool Fixed;
        public int C;
        public double[] ColX = [], ColW = [], ColNat = [];
        public double SpacingH, SpacingV, ContentW, RowX, RowW, BorderW;
        public int FirstRowBox;

        // Automatic layout: per column the widest minimum and maximum a cell asks for and how many cells ask exactly that; per cell (by fragment) what it asks.
        public double[] MaxMin = [], MaxMax = [];
        public int[] CntMin = [], CntMax = [];
        public double[] CellMin = [], CellMax = [];
        public int[] CellBox = [];

        public void EnsureCells(int n)
        {
            if (CellBox.Length >= n)
            {
                return;
            }

            int old = CellBox.Length, size = Math.Max(n, old * 2);
            Array.Resize(ref CellMin, size);
            Array.Resize(ref CellMax, size);
            Array.Resize(ref CellBox, size);
            Array.Fill(CellBox, -1, old, size - old);
        }
    }

    // Called when a table has been laid out as part of the page: keeps what a later edit of its rows needs, or forgets the table when it does not qualify.
    private void RememberTable(Box table, TableLevel L, bool fixedLayout, bool redone, double specH, double minH, double contentW, double rowX, double rowW, double borderW)
    {
        int t = table.Index;
        int R = L.RowCount, C = L.ColumnCount;
        bool ok = TableRowEditsEnabled && !_inMiniRun && !L.Collapse && !L.Rtl && !redone && R >= Math.Max(1, TableRowEditsMinRows) && C > 0 && C <= MemoMaxColumns
            && double.IsNaN(specH) && minH == 0;
        for (int j = 0; ok && j < C; j++)
        {
            ref TableColumn col = ref L.Columns[j];
            ok = col.Box < 0 && col.GroupBox < 0 && !col.Collapsed;
        }

        for (int g = 0; ok && g < L.GroupCount; g++)
        {
            ok = double.IsNaN(L.Groups[g].Spec) && !L.Groups[g].Collapsed && L.Groups[g].Frag >= 0;
        }

        for (int r = 0; ok && r < R; r++)
        {
            ok = !L.Rows[r].WasCollapsed && L.Rows[r].Frag >= 0;
        }

        for (int i = 0; ok && i < L.CellCount; i++)
        {
            ref TableCell cell = ref L.Cells[i];
            ok = cell.ColSpan == 1 && cell.RowSpan == 1 && cell.Frag >= 0 && cell.Col < C;
        }

        if (!ok)
        {
            _tableMemos.Remove(t);
            return;
        }

        if (_tableMemos.Count > 16)
        {
            var stale = new List<int>();
            foreach (KeyValuePair<int, TableMemo> p in _tableMemos)
            {
                if (p.Value.Serial != _layoutSerial)
                {
                    stale.Add(p.Key);
                }
            }

            foreach (int key in stale)
            {
                _tableMemos.Remove(key);
            }
        }

        if (!_tableMemos.TryGetValue(t, out TableMemo? m))
        {
            m = new TableMemo();
            _tableMemos[t] = m;
        }

        m.Serial = _layoutSerial;
        m.Table = t;
        m.Fixed = fixedLayout;
        m.C = C;
        m.SpacingH = L.SpacingH;
        m.SpacingV = L.SpacingV;
        m.ContentW = contentW;
        m.RowX = rowX;
        m.RowW = rowW;
        m.BorderW = borderW;
        m.FirstRowBox = L.Rows[0].Box;
        if (m.ColX.Length < C)
        {
            m.ColX = new double[MemoMaxColumns];
            m.ColW = new double[MemoMaxColumns];
            m.ColNat = new double[MemoMaxColumns];
            m.MaxMin = new double[MemoMaxColumns];
            m.MaxMax = new double[MemoMaxColumns];
            m.CntMin = new int[MemoMaxColumns];
            m.CntMax = new int[MemoMaxColumns];
        }

        for (int j = 0; j < C; j++)
        {
            m.ColX[j] = L.Columns[j].X;
            m.ColW[j] = L.Columns[j].Width;
            m.ColNat[j] = L.Columns[j].NatMax;
            m.MaxMin[j] = double.NegativeInfinity;
            m.MaxMax[j] = double.NegativeInfinity;
            m.CntMin[j] = 0;
            m.CntMax[j] = 0;
        }

        if (fixedLayout)
        {
            return;
        }

        m.EnsureCells(_out.Count + 16);
        Array.Fill(m.CellBox, -1);
        for (int i = 0; i < L.CellCount; i++)
        {
            ref TableCell cell = ref L.Cells[i];
            int j = cell.Col;
            bool special = !double.IsNaN(cell.Fixed) || !double.IsNaN(cell.Percent);
            m.CellBox[cell.Frag] = cell.Box;
            m.CellMin[cell.Frag] = special ? double.NaN : cell.Min;
            m.CellMax[cell.Frag] = cell.Max;
            if (cell.Min > m.MaxMin[j])
            {
                m.MaxMin[j] = cell.Min;
                m.CntMin[j] = 1;
            }
            else if (cell.Min == m.MaxMin[j])
            {
                m.CntMin[j]++;
            }

            if (cell.Max > m.MaxMax[j])
            {
                m.MaxMax[j] = cell.Max;
                m.CntMax[j] = 1;
            }
            else if (cell.Max == m.MaxMax[j])
            {
                m.CntMax[j]++;
            }
        }
    }

    /// <summary>Why the last attempt at laying out rows of a table alone gave up (a diagnostic for tests and tooling).</summary>
    internal string? TableRefusal { get; private set; }

    /// <summary>Why the last table laid out was not remembered for row edits (a diagnostic for tests and tooling).</summary>

    private bool TableRefuse(string why)
    {
        TableRefusal = why;
        ContainedRefusal = why;
        return false;
    }

    private int[] _trRepl = new int[MaxStructAdded];
    private int[] _trDMin = new int[MemoMaxColumns], _trDMax = new int[MemoMaxColumns];
    private double[]? _trMinStore, _trMaxStore; // made when a table first has rows added in place
    private double[] _trNewMin => _trMinStore ??= new double[MaxStructAdded * MemoMaxColumns];
    private double[] _trNewMax => _trMaxStore ??= new double[MaxStructAdded * MemoMaxColumns];
    private readonly int[] _trNewCells = new int[MaxStructAdded];
    private readonly int[] _trRoot = new int[MaxStructAdded];

    // The nearest row at or above a box, or -1.
    private static int RowAbove(BoxTree boxes, int box)
    {
        for (int q = box; q >= 0; q = boxes.ParentOf(q))
        {
            FormattingContext ctx = boxes.Make(q).Context;
            if (ctx == FormattingContext.TableRow)
            {
                return q;
            }

            if (ctx == FormattingContext.Table)
            {
                return -1;
            }
        }

        return -1;
    }

    private bool TryLayoutTableRows(BoxTree boxes, in LayoutInput input, FragmentTree output)
    {
        TableRefusal = null;
        if (!TableRowEditsEnabled || !ShiftedLayoutEnabled || boxes.OwnDirtyCount == 0)
        {
            return false;
        }

        _stMiniRan = false;
        bool done;
        try
        {
            done = TryLayoutTableRowsCore(boxes, in input, output);
        }
        finally
        {
            _out = output;
        }

        if (!done && _stMiniRan)
        {
            ForgetWantedBars();
        }

        return done;
    }

    private bool TryLayoutTableRowsCore(BoxTree boxes, in LayoutInput input, FragmentTree output)
    {
        bool structural = boxes.StructContainer >= 0;
        int g;
        if (structural)
        {
            g = boxes.StructContainer;
        }
        else
        {
            int row0 = RowAbove(boxes, boxes.OwnDirtyAt(0));
            if (row0 < 0)
            {
                TableRefusal = "table: the change is not in a table row";
                return false;
            }

            g = boxes.ParentOf(row0);
        }

        if (g < 0 || boxes.Make(g).Kind != BoxKind.Container || boxes.Make(g).Context is not (FormattingContext.TableRowGroup or FormattingContext.TableHeaderGroup or FormattingContext.TableFooterGroup))
        {
            TableRefusal = "table: the change is not in a row group";
            return false;
        }

        int t = boxes.ParentOf(g);
        if (t < 0 || boxes.Make(t).Context != FormattingContext.Table)
        {
            TableRefusal = "table: the row group is not in a table";
            return false;
        }

        if (!_tableMemos.TryGetValue(t, out TableMemo? memo))
        {
            return TableRefuse("table: the table was not laid out as one that qualifies");
        }

        if (memo.Serial != _layoutSerial)
        {
            return TableRefuse("table: another layout has run since the table was laid out");
        }

        // What changed: rows that are new, rows that went, rows that stay but changed inside.
        int added = structural ? boxes.StructAddedCount : 0, gone = structural ? boxes.StructGoneCount : 0, repl = 0;
        for (int i = 0; i < boxes.OwnDirtyCount; i++)
        {
            int o = boxes.OwnDirtyAt(i);
            if (o == g)
            {
                if (!structural || !boxes.OwnDirtyIsChildrenOnly(i))
                {
                    return TableRefuse("table: the row group itself changed");
                }

                continue;
            }

            if (LeftTheTree(boxes, o))
            {
                continue;
            }

            int row = -1;
            bool inNew = false;
            for (int q = o; q >= 0; q = boxes.ParentOf(q))
            {
                // The added marks mean something only in a pass that was handed a structural edit; otherwise they are left from an earlier one.
                if (structural && boxes.IsStructAdded(q))
                {
                    inNew = true;
                    break;
                }

                if (boxes.ParentOf(q) == g)
                {
                    row = q;
                    break;
                }
            }

            if (inNew)
            {
                continue;
            }

            if (row < 0 || boxes.Make(row).Context != FormattingContext.TableRow)
            {
                return TableRefuse("table: a change outside the rows of the group");
            }

            bool seen = false;
            for (int k = 0; k < repl && !seen; k++)
            {
                seen = _trRepl[k] == row;
            }

            if (!seen)
            {
                if (repl == MaxStructAdded)
                {
                    return TableRefuse("table: too many rows changed");
                }

                _trRepl[repl++] = row;
            }
        }

        int inserts = added + repl;
        if (inserts + gone == 0 || inserts > MaxStructAdded || gone + repl > _stGoneFrag.Length)
        {
            return TableRefuse("table: too many row edits");
        }

        _viewportHeightForShift = input.AvailableHeight;
        int cf = output.FirstFragmentOfBox(g);
        if (cf < 0 || output.NextOfBoxOf(cf) >= 0 || (FragmentKind)output.KindOf(cf) != FragmentKind.Box || output.BoxOf(cf) != g || output.FirstChildOf(cf) < 0)
        {
            return TableRefuse("table: the row group has no single fragment or no rows");
        }

        int tf = output.ParentOf(cf);
        Box tb = boxes.Make(t);
        if (tf < 0 || output.BoxOf(tf) != t || !TableBoxIsPlain(boxes, tb) || boxes.BarsOf(t) != 0)
        {
            return TableRefuse("table: the table is not a plain block");
        }

        _flowWhy = 0;
        if (!ShiftChain(boxes, output, tb, out int tfCheck, out int depth, out string? chainWhy, out _, out _) || tfCheck != tf)
        {
            return TableRefuse(chainWhy ?? "table: a box above the table is not in a plain block flow");
        }

        ref readonly ComputedValues gv = ref boxes.Make(g).Values;
        if (gv.Height.Kind != LengthKind.Auto || gv.Position != PositionKind.Static || gv.Visibility != VisibilityKind.Visible)
        {
            return TableRefuse("table: the row group has a height of its own or is moved");
        }

        Rect gRect = output.BorderBoxOf(cf), tRect = output.BorderBoxOf(tf);
        // A row group's own overflow is left as the table gave it (an empty rectangle); the table's is its border box when nothing sticks out of it.
        if (!output.OverflowOf(tf).Equals(new Rect(0, 0, tRect.Width, tRect.Height)))
        {
            return TableRefuse("table: something overflows the table");
        }

        if (Math.Abs(tRect.Width - memo.BorderW) > 1e-9)
        {
            return TableRefuse("table: the table has another width than when it was laid out");
        }

        double sv = memo.SpacingV;
        const double Eps = 1e-6;
        double rowXInGroup = memo.RowX - gRect.X;

        // The rows laid out alone (nothing is written to the page's tree yet).
        FragmentTree savedMini = _mini ?? new FragmentTree(boxes);
        int nbx = boxes.FirstChildOf(g);
        int of = output.FirstChildOf(cf);
        bool isFirstGroup = output.BoxOf(of) == memo.FirstRowBox;
        double oldNext = 0, newNext = 0, emitted = 0;
        int addSeen = 0, replSeen = 0, goneSeen = 0, goneTotal = 0, ik = 0, runs = 0, unresolved = 0, lastKept = -1, keptRows = 0;
        bool ok = true;
        string? fail = null;
        for (int k = 0; k < inserts; k++)
        {
            _stBefore[k] = -2;
        }

        try
        {
            while (ok)
            {
                if (addSeen == added && replSeen == repl && goneSeen == gone)
                {
                    break;
                }

                bool nbAdded = structural && nbx >= 0 && boxes.IsStructAdded(nbx);
                int replAt = -1;
                if (!nbAdded && nbx >= 0 && of >= 0 && output.BoxOf(of) == nbx)
                {
                    for (int k = 0; k < repl && replAt < 0; k++)
                    {
                        if (_trRepl[k] == nbx)
                        {
                            replAt = k;
                        }
                    }
                }

                if (nbAdded || replAt >= 0)
                {
                    if (lastKept < 0 && isFirstGroup)
                    {
                        ok = false;
                        fail = "table: the first row of the table changes";
                        break;
                    }

                    if (replAt >= 0 && (Math.Abs(output.YOf(of) - oldNext) > Eps || (FragmentKind)output.KindOf(of) != FragmentKind.Box || output.NextOfBoxOf(of) >= 0 || !output.IsPlainSubtree(of)))
                    {
                        ok = false;
                        fail = "table: a row that changed is not a plain row standing where its fragments say";
                        break;
                    }

                    if (!LayoutRowAlone(boxes, in input, memo, nbx, ik, out double h, out fail))
                    {
                        ok = false;
                        break;
                    }

                    _stBox[ik] = nbx;
                    _stX[ik] = rowXInGroup;
                    _stY[ik] = newNext;
                    _stBefore[ik] = -2;
                    newNext += h + sv;
                    ik++;
                    unresolved++;
                    if (replAt >= 0)
                    {
                        replSeen++;
                        _stGoneFrag[goneTotal++] = of;
                        oldNext += output.HeightOf(of) + sv;
                        of = output.NextSiblingOf(of);
                    }
                    else
                    {
                        addSeen++;
                    }

                    nbx = boxes.NextSiblingOf(nbx);
                    continue;
                }

                if (of >= 0 && (nbx < 0 || output.BoxOf(of) != nbx))
                {
                    int gb = output.BoxOf(of);
                    int gi = 0;
                    while (gi < gone && boxes.StructGoneAt(gi) != gb)
                    {
                        gi++;
                    }

                    if (gi == gone || (FragmentKind)output.KindOf(of) != FragmentKind.Box || output.NextOfBoxOf(of) >= 0 || !output.IsPlainSubtree(of) || Math.Abs(output.YOf(of) - oldNext) > Eps)
                    {
                        ok = false;
                        fail = "table: a dropped row is not a plain row standing where its fragments say";
                        break;
                    }

                    if (lastKept < 0 && isFirstGroup)
                    {
                        ok = false;
                        fail = "table: the first row of the table changes";
                        break;
                    }

                    goneSeen++;
                    _stGoneFrag[goneTotal++] = of;
                    oldNext += output.HeightOf(of) + sv;
                    of = output.NextSiblingOf(of);
                    continue;
                }

                if (of < 0 || nbx < 0 || (FragmentKind)output.KindOf(of) != FragmentKind.Box || Math.Abs(output.YOf(of) - oldNext) > Eps)
                {
                    ok = false;
                    fail = "table: the rows do not match their fragments";
                    break;
                }

                // A row that stays; the first one after an edit starts a run of rows that move together.
                double dy = newNext - oldNext;
                if (Math.Abs(dy) < 1e-9)
                {
                    dy = 0;
                }

                if (dy != emitted)
                {
                    if (!NoteRun(ref runs, of, dy - emitted))
                    {
                        ok = false;
                        fail = "table: too many runs";
                        break;
                    }

                    emitted = dy;
                }

                if (unresolved > 0)
                {
                    for (int k = 0; k < ik; k++)
                    {
                        if (_stBefore[k] == -2)
                        {
                            _stBefore[k] = of;
                        }
                    }

                    unresolved = 0;
                }

                double kh = output.HeightOf(of) + sv;
                oldNext += kh;
                newNext += kh;
                lastKept = of;
                keptRows++;
                nbx = boxes.NextSiblingOf(nbx);
                of = output.NextSiblingOf(of);
            }
        }
        finally
        {
            _mini = savedMini;
            _out = output;
        }

        if (!ok)
        {
            return TableRefuse(fail ?? "table: the rows did not lay out");
        }

        double oldEndNext, dyEnd;
        if (of >= 0)
        {
            if (nbx < 0 || output.BoxOf(of) != nbx || (FragmentKind)output.KindOf(of) != FragmentKind.Box || Math.Abs(output.YOf(of) - oldNext) > Eps)
            {
                return TableRefuse("table: the row after the last edit is not where its fragments say");
            }

            double dy = newNext - oldNext;
            if (Math.Abs(dy) < 1e-9)
            {
                dy = 0;
            }

            if (dy != emitted && !NoteRun(ref runs, of, dy - emitted))
            {
                return TableRefuse("table: too many runs");
            }

            for (int k = 0; k < ik; k++)
            {
                if (_stBefore[k] == -2)
                {
                    _stBefore[k] = of;
                }
            }

            int last = output.LastChildOf(cf);
            oldEndNext = output.YOf(last) + output.HeightOf(last) + sv;
            dyEnd = dy;
        }
        else
        {
            if (nbx >= 0)
            {
                return TableRefuse("table: the new rows outnumber the old fragments");
            }

            if (keptRows == 0 && ik == 0)
            {
                return TableRefuse("table: the row group would be empty");
            }

            oldEndNext = oldNext;
            dyEnd = newNext - oldNext;
            if (Math.Abs(dyEnd) < 1e-9)
            {
                dyEnd = 0;
            }
        }

        for (int k = 0; k < ik; k++)
        {
            if (_stBefore[k] == -2)
            {
                _stBefore[k] = -1;
            }
        }

        if (ik != inserts || Math.Abs(gRect.Height - (oldEndNext - sv)) > Eps)
        {
            return TableRefuse("table: the group is taller than its rows");
        }

        // Automatic layout: the columns keep their widths when no new cell asks for more than the column has, and the cells that go are not the only ones that asked for what it has.
        int C = memo.C;
        if (!memo.Fixed)
        {
            Array.Clear(_trDMin, 0, C);
            Array.Clear(_trDMax, 0, C);
            for (int i = 0; i < goneTotal; i++)
            {
                int col = 0;
                for (int c = output.FirstChildOf(_stGoneFrag[i]); c >= 0; c = output.NextSiblingOf(c), col++)
                {
                    if (col >= C || (FragmentKind)output.KindOf(c) != FragmentKind.Box || c >= memo.CellBox.Length || memo.CellBox[c] != output.BoxOf(c))
                    {
                        return TableRefuse("table: a cell that goes has no record");
                    }

                    double m = memo.CellMin[c], mx = memo.CellMax[c];
                    if (double.IsNaN(m))
                    {
                        return TableRefuse("table: a cell with a width of its own goes");
                    }

                    if (m > memo.MaxMin[col] || mx > memo.MaxMax[col])
                    {
                        return TableRefuse("table: the record of the columns does not hold");
                    }

                    if (m == memo.MaxMin[col])
                    {
                        _trDMin[col]--;
                    }

                    if (mx == memo.MaxMax[col])
                    {
                        _trDMax[col]--;
                    }
                }
            }

            for (int k = 0; k < ik; k++)
            {
                for (int col = 0; col < _trNewCells[k]; col++)
                {
                    double m = _trNewMin[(k * MemoMaxColumns) + col], mx = _trNewMax[(k * MemoMaxColumns) + col];
                    if (m > memo.MaxMin[col] || mx > memo.MaxMax[col])
                    {
                        return TableRefuse("table: a column gets wider");
                    }

                    if (m == memo.MaxMin[col])
                    {
                        _trDMin[col]++;
                    }

                    if (mx == memo.MaxMax[col])
                    {
                        _trDMax[col]++;
                    }
                }
            }

            for (int col = 0; col < C; col++)
            {
                if (memo.CntMin[col] + _trDMin[col] < 1 || memo.CntMax[col] + _trDMax[col] < 1)
                {
                    return TableRefuse("table: a column gets narrower");
                }
            }
        }

        // The rest of the table: what stands after the group moves with it, and nothing may stand before the group that is laid out below it.
        double gOldBottom = gRect.Y + gRect.Height;
        int tailFirst = -1;
        bool afterGroup = false;
        for (int c = output.FirstChildOf(tf); c >= 0; c = output.NextSiblingOf(c))
        {
            if (c == cf)
            {
                afterGroup = true;
                continue;
            }

            double cy = output.YOf(c);
            if (afterGroup)
            {
                if (cy < gOldBottom - Eps)
                {
                    return TableRefuse("table: something after the group is not below it");
                }

                if (tailFirst < 0)
                {
                    tailFirst = c;
                }
            }
            else if (cy > gRect.Y + Eps)
            {
                return TableRefuse("table: something before the group is not above it");
            }
        }

        // What the group, the table and every box above it take; nothing is written yet.
        double gNewH = gRect.Height + dyEnd;
        Rect gNewRect = new(gRect.X, gRect.Y, gRect.Width, gNewH);
        Rect gNewOv = output.OverflowOf(cf);
        Rect tNewRect = new(tRect.X, tRect.Y, tRect.Width, tRect.Height + dyEnd);
        Rect tNewOv = new(0, 0, tRect.Width, tNewRect.Height);
        double tBase = output.BaselineOf(tf);
        if (_levels.Length < depth)
        {
            _levels = new ShiftLevel[Math.Max(depth, _levels.Length * 2)];
        }

        int levels = 0;
        Rect lcOldRect = tRect, lcNewRect = tNewRect, lcOldOv = new Rect(0, 0, tRect.Width, tRect.Height), lcNewOv = tNewOv;
        double lcOldBase = tBase, lcNewBase = tBase;
        bool changed = dyEnd != 0;
        int chainChild = tf;
        while (changed)
        {
            int p = output.ParentOf(chainChild);
            if (p < 0)
            {
                break;
            }

            ref readonly ComputedValues pv = ref boxes.Make(output.BoxOf(p)).Values;
            double dyl = lcNewRect.Height - lcOldRect.Height;
            double pw = output.WidthOf(p), pOldH = output.HeightOf(p);
            double pNewH = dyl != 0 && pv.Height.Kind == LengthKind.Auto ? pOldH + dyl : pOldH;
            Rect pOldOv = output.OverflowOf(p);
            double pOldBase = output.BaselineOf(p);
            if (!ShiftedFigures(boxes, output, p, chainChild, in lcOldRect, in lcNewRect, in lcOldOv, in lcNewOv, lcOldBase, lcNewBase, dyl, pw, pOldH, pNewH, in pv, boxes.BarsOf(output.BoxOf(p)),
                out Rect pNewOv, out double pNewBase, out string? why))
            {
                ForgetWantedBars();
                return TableRefuse(why!);
            }

            ref ShiftLevel lv = ref _levels[levels++];
            lv.Frag = p;
            lv.Child = chainChild;
            lv.Dy = dyl;
            lv.NewH = pNewH;
            lv.NewOv = pNewOv;
            lv.NewBase = pNewBase;
            Rect pRect = output.BorderBoxOf(p);
            lcOldRect = pRect;
            lcNewRect = new Rect(pRect.X, pRect.Y, pRect.Width, pNewH);
            lcOldOv = pOldOv;
            lcNewOv = pNewOv;
            lcOldBase = pOldBase;
            lcNewBase = pNewBase;
            chainChild = p;
            changed = pNewH != pOldH || !pNewOv.Equals(pOldOv) || BitsDiffer(pNewBase, pOldBase);
        }

        // Write: the rows that went, the runs that move, the rows that came, then the group, the rest of the table, the table and the boxes above it.
        if (!memo.Fixed)
        {
            for (int i = 0; i < goneTotal; i++)
            {
                for (int c = output.FirstChildOf(_stGoneFrag[i]); c >= 0; c = output.NextSiblingOf(c))
                {
                    memo.CellBox[c] = -1;
                }
            }
        }

        output.BeginStructural();
        Delta.Reset(false);
        for (int i = 0; i < goneTotal; i++)
        {
            output.RemoveChildSubtree(_stGoneFrag[i]);
        }

        for (int r = 0; r < runs; r++)
        {
            output.ShiftSiblingsFrom(_stRunFirst[r], _stRunDy[r]);
            Delta.AddShift(cf, _stRunFirst[r], _stRunDy[r]);
        }

        for (int k = 0; k < ik; k++)
        {
            _trRoot[k] = output.InsertChildSubtree(_structMinis[k]!, cf, _stBefore[k], _stX[k], _stY[k]);
        }

        output.SetOuterResult(cf, gRect.Width, gNewH, gNewOv, output.BaselineOf(cf));
        if (gNewH != gRect.Height)
        {
            Delta.Add(cf, LayoutDelta.Changed);
        }

        if (dyEnd != 0 && tailFirst >= 0)
        {
            output.ShiftSiblingsFrom(tailFirst, dyEnd);
            Delta.AddShift(tf, tailFirst, dyEnd);
        }

        output.SetOuterResult(tf, tRect.Width, tNewRect.Height, tNewOv, tBase);
        if (dyEnd != 0)
        {
            Delta.Add(tf, LayoutDelta.Changed);
        }

        for (int i = 0; i < levels; i++)
        {
            ref ShiftLevel lv = ref _levels[i];
            int first = output.NextSiblingOf(lv.Child);
            if (lv.Dy != 0 && first >= 0)
            {
                output.ShiftSiblingsFrom(first, lv.Dy);
                Delta.AddShift(lv.Frag, first, lv.Dy);
            }

            double levelOldH = output.HeightOf(lv.Frag);
            bool levelOverflowSame = lv.NewOv.Equals(output.OverflowOf(lv.Frag));
            output.SetOuterResult(lv.Frag, output.WidthOf(lv.Frag), lv.NewH, lv.NewOv, lv.NewBase);
            if (lv.NewH != levelOldH)
            {
                Delta.Add(lv.Frag, LayoutDelta.Changed);
            }
            else if (!levelOverflowSame)
            {
                Delta.Add(lv.Frag, LayoutDelta.OverflowOnly);
            }
        }

        if (runs > 0 || levels > 0 || tailFirst >= 0)
        {
            output.MarkShifted();
        }

        output.EndStructural(Delta);

        // The record of the table follows the edit.
        if (!memo.Fixed)
        {
            memo.EnsureCells(output.Count + 16);
            for (int k = 0; k < ik; k++)
            {
                int col = 0;
                for (int c = output.FirstChildOf(_trRoot[k]); c >= 0; c = output.NextSiblingOf(c), col++)
                {
                    memo.CellBox[c] = output.BoxOf(c);
                    memo.CellMin[c] = _trNewMin[(k * MemoMaxColumns) + col];
                    memo.CellMax[c] = _trNewMax[(k * MemoMaxColumns) + col];
                }
            }

            for (int col = 0; col < C; col++)
            {
                memo.CntMin[col] += _trDMin[col];
                memo.CntMax[col] += _trDMax[col];
            }
        }

        InvalidateRecordsBelow(boxes, g);
        for (int i = 0; i < boxes.DirtyCount; i++)
        {
            _m[boxes.DirtyAt(i)].Valid = false;
        }

        _hits = 0;
        _stores = 0;
        _reuse = false;
        _recording = false;
        ContainedLayouts++;
        ShiftedLayouts++;
        StructuralLayouts++;
        TableRowLayouts++;
        ContainedRefusal = null;
        memo.Serial = ++_layoutSerial;
        boxes.ClearDirty();
        return true;
    }

    // A table that sits in a plain block flow and whose size follows its rows alone.
    private static bool TableBoxIsPlain(BoxTree boxes, Box tb)
    {
        ref readonly ComputedValues v = ref tb.Values;
        if (tb.Kind != BoxKind.Container || tb.Context != FormattingContext.Table || tb.Level != BoxLevel.Block
            || (tb.Flags & (BoxTraits.ListItem | BoxTraits.OutOfFlow | BoxTraits.Continuation | BoxTraits.UnsplitBlockInInline | BoxTraits.OutsideMarker | BoxTraits.Anonymous)) != 0 || !tb.NextPiece.IsNull)
        {
            return false;
        }

        return v.OwnFrame == FlowFrame.HorizontalTb && v.Frame == v.OwnFrame && v.Direction == DirectionKind.Ltr && !v.IsMulticol && v.Position == PositionKind.Static && v.Floating == FloatKind.None
            && v.Height.Kind == LengthKind.Auto && (v.MinHeight.Kind == LengthKind.Auto || (v.MinHeight.Kind == LengthKind.Px && v.MinHeight.Value == 0)) && v.MaxHeight.Kind is LengthKind.None or LengthKind.Auto
            && !v.IsScrollContainer && v.OverflowX == OverflowKind.Visible && v.OverflowY == OverflowKind.Visible && v.Contain == ContainParts.None && v.ContentVisibility == ContentVisibilityKind.Visible
            && v.AnchorData is null && v.BorderCollapse == BorderCollapseKind.Separate && v.Ext.BlockStepSize <= 0 && !v.IsQueryContainer;
    }

    // Lays out the row alone at the widths the columns have, into spare tree number k, in the steps a table takes for each of its rows (CSS2 §17.5.3).
    private bool LayoutRowAlone(BoxTree boxes, in LayoutInput input, TableMemo memo, int rowIndex, int k, out double height, out string? fail)
    {
        height = 0;
        fail = null;
        Box rb = boxes.Make(rowIndex);
        ref readonly ComputedValues rv = ref rb.Values;
        if (rb.Kind != BoxKind.Container || rb.Context != FormattingContext.TableRow || rv.Position != PositionKind.Static || rv.Visibility != VisibilityKind.Visible || (rb.Flags & BoxTraits.OutOfFlow) != 0
            || !SubtreeAllowsContainment(boxes, rb))
        {
            fail = "table: a row is moved, collapsed or anchored";
            return false;
        }

        for (Box ch = rb.FirstChild; !ch.IsNull; ch = ch.NextSibling)
        {
            if (ch.Kind != BoxKind.Container || ch.Context != FormattingContext.TableCell || (ch.Flags & BoxTraits.OutOfFlow) != 0)
            {
                fail = "table: a row holds something other than cells";
                return false;
            }
        }

        FragmentTree mini = _structMinis[k] ??= new FragmentTree(boxes);
        if (!ReferenceEquals(mini.Boxes, boxes))
        {
            mini = _structMinis[k] = new FragmentTree(boxes);
        }

        _mini = mini;
        _stMiniRan = true;
        BeginMiniRun(boxes, in input, 0);
        // A row that stays but changed inside may hold records of what it laid out to before (the cell above an edited text): none of them may answer for it.
        InvalidateRecordsBelow(boxes, rowIndex);
        TableLevel? L = AcquireTable();
        if (L is null)
        {
            fail = "table: tables nest too deeply";
            return false;
        }

        try
        {
            L.BoxIndex = memo.Table;
            L.Collapse = false;
            L.Rtl = false;
            L.SpacingH = memo.SpacingH;
            L.SpacingV = memo.SpacingV;
            L.RowBasisH = double.NaN;
            PlaceRow(L, rb, -1, int.MaxValue);
            ref TableRow row = ref L.Rows[0];
            if (row.Collapsed || L.ColumnCount > memo.C)
            {
                fail = "table: a row is collapsed or has more cells than the table has columns";
                return false;
            }

            while (L.ColumnCount < memo.C)
            {
                L.AddColumn();
            }

            for (int j = 0; j < memo.C; j++)
            {
                ref TableColumn col = ref L.Columns[j];
                col.X = memo.ColX[j];
                col.Width = memo.ColW[j];
                col.NatMax = memo.ColNat[j];
                col.Collapsed = false;
            }

            int cells = row.CellCount;
            for (int i = 0; i < cells; i++)
            {
                ref TableCell cell = ref L.Cells[row.FirstCell + i];
                if (cell.ColSpan != 1 || cell.RowSpan != 1)
                {
                    fail = "table: a cell spans rows or columns";
                    return false;
                }

                ref readonly ComputedValues cv = ref boxes.Make(cell.Box).Values;
                BorderOf(in cv, 0, out _, out cell.Bt);
                BorderOf(in cv, 1, out _, out cell.Br);
                BorderOf(in cv, 2, out _, out cell.Bb);
                BorderOf(in cv, 3, out _, out cell.Bl);
                if (!memo.Fixed)
                {
                    CellInputs(ref cell, in cv, false);
                    if (!double.IsNaN(cell.Fixed) || !double.IsNaN(cell.Percent))
                    {
                        fail = "table: a new cell has a width of its own";
                        return false;
                    }

                    _trNewMin[(k * MemoMaxColumns) + i] = cell.Min;
                    _trNewMax[(k * MemoMaxColumns) + i] = cell.Max;
                }
            }

            _trNewCells[k] = cells;
            Fragment rowFrag = _out.AddBox(default, rb, new Rect(0, 0, 0, 0));
            // A cell shorter than its baseline is deep has a negative part below it, which counts: alone it must not make its row taller (CSS2 §17.5.3).
            double h = 0, asc = 0, below = double.NegativeInfinity;
            row.SpecifiedHeight = !double.IsNaN(row.Spec);
            for (int i = 0; i < cells; i++)
            {
                ref TableCell cell = ref L.Cells[row.FirstCell + i];
                MeasureCell(L, ref cell, rowFrag, memo.ContentW);
                if (cell.Frag < 0 || IsOrthogonalCell(L, in boxes.Make(cell.Box).Values))
                {
                    fail = "table: a cell has no box or is orthogonal";
                    return false;
                }

                row.SpecifiedHeight |= boxes.Make(cell.Box).Values.Height.Kind == LengthKind.Px;
                if (IsBaselineAligned(boxes.Make(cell.Box).Values.VerticalAlign))
                {
                    asc = Math.Max(asc, cell.Baseline);
                    below = Math.Max(below, cell.Height - cell.Baseline);
                }
                else
                {
                    h = Math.Max(h, cell.Height);
                }
            }

            row.Ascent = asc;
            row.Height = Math.Max(Math.Max(double.IsNaN(row.Spec) ? 0 : row.Spec, h), asc + below);
            _out.SetBorderBox(rowFrag, new Rect(0, 0, memo.RowW, row.Height));
            double ovL = 0, ovT = 0, ovR = 0, ovB = 0;
            for (int i = 0; i < cells; i++)
            {
                ref TableCell cell = ref L.Cells[row.FirstCell + i];
                PlaceCell(L, ref cell, memo.RowX, 0, 0, ref ovL, ref ovT, ref ovR, ref ovB);
                ShiftRelative(L, cell.Frag, cell.Box, cell.Width, row.Spec);
            }

            if (_sbTouchedCount != 0 || _absCount != 0 || mini.Count == 0 || !FragmentTree.IsPlainTree(mini) || (FragmentKind)mini.KindOf(0) != FragmentKind.Box)
            {
                fail = "table: a row holds scroll bars or positioned boxes";
                return false;
            }

            if (ovL < 0 || ovT < 0 || ovR > memo.BorderW + 1e-9 || ovB > row.Height + 1e-9)
            {
                fail = "table: a cell reaches outside its row";
                return false;
            }

            height = row.Height;
            return true;
        }
        finally
        {
            ReleaseTable();
        }
    }
}
