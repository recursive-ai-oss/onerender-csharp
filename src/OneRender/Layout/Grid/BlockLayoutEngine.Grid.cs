using OneRender.Style;
using OneRender.Tree;

namespace OneRender.Layout;

public sealed partial class BlockLayoutEngine
{
    /// <summary>Grid containers nested inside grid items this deep are laid out as plain blocks (a diagnostic says so).</summary>
    private const int MaxGridDepth = 24;

    /// <summary>Subgrids nested this deep still share their parent's tracks; deeper ones become independent grids.</summary>
    private const int MaxSubgridDepth = 32;

    /// <summary>Grid items one container lays out; later children are not laid out (a diagnostic says so).</summary>
    private const int MaxGridItems = 1 << 20;

    private readonly GridPlacer _placer = new();
    private readonly GridTrackSizer _sizer = new();
    private GridLevel[] _gridLevels = new GridLevel[4];
    private int _gridDepth;
    private bool _gridReplacedForce;
    private double _absRepW;
    private double _absRepH;

    private struct GCtx
    {
        public int Box;
        public int Frag;
        public int Parent;
        public int FirstItem;
        public int ItemCount;
        public int FirstChild;
        public int NextSibling;
        public int AbsFirst;
        public int AbsCount;
        public bool Sub0;
        public bool Sub1;
        public bool Rtl;

        // Grid 2 §9.1: a subgrid in a writing mode orthogonal to the grid that owns the level swaps its own axes with the level's (its
        // columns run along the level's rows). Properties of the box that are per axis (templates, gaps, placement, alignment) are read
        // through LogicalAxis. Dir0 and Dir1 are the physical directions (+1 or -1) of the level's axes as
        // this box's own axes run along them, so a subgrid compares equal to the grid owning the tracks when their lines run the same way.
        public bool Swap;

        // An orthogonal subgrid's own tracks along the level's axis 0, sized ahead of the level's columns (SizeOrthogonalOwnAxes).
        public bool HasOwnExtent0;
        public double OwnExtent0;

        public sbyte Dir0;
        public sbyte Dir1;
        public int Owner0;
        public int Owner1;
        public int Off0;
        public int Off1;
        public int Span0;
        public int Span1;
        public int Count0;
        public int Count1;

        // Own gaps in px (NaN: normal, the parent's) and the effective gaps the lines actually have.
        public double Gap0;
        public double Gap1;
        public double Eff0;
        public double Eff1;

        // Margin + border + padding of the box on the start and end side of each axis.
        public double S0;
        public double E0;
        public double S1;
        public double E1;

        // Content box size and its offset inside the box's fragment.
        public double CW;
        public double CH;
        public double PadL;
        public double PadT;

        // For a subgrid: where its content box starts in the owner's coordinates, per axis.
        public double Org0;
        public double Org1;
        public double SizedH;
        public double MinCH;
        public double MaxCH;

        // Border + padding of the box on each physical side.
        public double BpL;
        public double BpR;
        public double BpT;
        public double BpB;
        public double GutL, GutR, GutB; // the scrollbar gutters counted in Bp: inside the specified size, not added to it

        public int CbFrag;
        public int TfFrag;
        public double OvL;
        public double OvT;
        public double OvR;
        public double OvB;

        // Grid lanes: the container's grid axis (0 columns, 1 rows), or -1 for a regular grid.
        public int LaneAxis;
    }

    private struct GItem
    {
        public int Box;
        public int Ctx;
        public int Child;
        public int Pos0;
        public int Span0;
        public int Pos1;
        public int Span1;
        public int O0;
        public int O1;

        // Extra margin from enclosing subgrids on each side of each axis.
        public double ES0;
        public double EE0;
        public double ES1;
        public double EE1;

        // Layout results: logical offset and border-box size in the owner's coordinates.
        public double X;
        public double Y;
        public double W;
        public double H;
        public double ML;
        public double MR;
        public double MT;
        public double MB;
        public double AreaWidth; // the column size of the item's grid area, which percentages of its margins and padding are of
        public bool HasAreaWidth;
        public double MeasH;
        public double MeasBase;
        public double MeasLastBase;
        public double ShimX;

        // Box Alignment 3 §9.3 and §7.1 in the column axis: a box whose block axis runs along the grid's inline axis and whose align-content is a
        // baseline lines its content up with the others of its column by growing its padding edge on its block-start (1, first baseline) or
        // block-end (2, last baseline) side by ShimX.
        public byte CBX;
        public bool JB;
        public bool JL;
        public int GKey;
        public bool GEnd;

        // A baseline group that overflows its lane gives up its alignment: its members sit at the start (Box Alignment 3 section 9.3, safe end fallback).
        public bool LastB;

        // Box Alignment 3 §9.3 and §7.1: an item whose align-content is a baseline lines its content up with the others of its row group by
        // growing its own padding edge, rather than by moving: 1 for the first baseline, 2 for the last, 0 for none.
        public byte ContentBaseline;

        // Row-axis baseline sharing: 1 when the item's group is aligned at the start of its track, 2 at the end, 0 for none (Box Alignment 3 §9.3).
        public byte BEdge;
        public bool Opp;

        // A replaced item's natural width-to-height ratio (0 for none), kept to derive its width from a stretched height.
        public double NatRatio;
        public double Shim;
        /// <summary>Column lanes: the content-baseline shim computed for the item, and whether it opens its lane.</summary>
        public double CbShim;
        public bool CbFirst;
        public AlignKind J;
        public AlignKind A;
        public AlignOverflowKind JO;
        public AlignOverflowKind AO;
        public bool StretchW;
        public bool StretchH;
        public bool Baseline;
        public bool Replaced;
        public bool Measured;
        public int Frag;

        // Grid lanes: the item's start in the stacking axis, its outer size there, the end of its alignment container,
        // and whether it has an automatic position in the grid axis.
        public double SPos;
        public double SOuter;
        public double SRaw;
        public double SEnd;
        public bool LaneAuto;

        // Grid lanes, inline stacking axis: the width fixed by the first pass.
        public bool UseForceW;
        public double ForceW;
    }

    private sealed class GridLevel
    {
        public GCtx[] Ctx = new GCtx[4];
        public int CtxCount;
        public GItem[] Item = new GItem[16];
        public GridPlaceItem[] Place = new GridPlaceItem[16];
        public int ItemCount;
        public GridAxis[] Axis = new GridAxis[8];
        public SizeItem[] Size = new SizeItem[16];
        public SizeItem[] Placeholder = new SizeItem[8]; // Grid 2 §9: the zero-size items standing in for an empty edge of a subgrid
        public int[] PlaceholderCtx = new int[8];
        public double[] PlaceholderBoth = new double[8]; // the same edges counting both sides of the track, for automatically placed lanes subgrids
        public int PlaceholderCount;
        public int[] SizeMap = new int[16];
        public int[] Stack = new int[16];
        public int[] BaseLeaf = new int[16]; // the items sharing row-lane baseline groups: lane items and the items of the subgrids below them
        public int[] Abs = new int[16];
        public int AbsCount;
        public long[] OrderKeys = new long[16];
        public int[] Group = new int[16];
        public double[] GroupBase = new double[16];
        public double[] GroupBaseLast = new double[16];
        public double[] GroupRow = new double[16];
        public int ColLeaves;
        public bool[] Used = new bool[16];

        public void Reset()
        {
            CtxCount = 0;
            ItemCount = 0;
            AbsCount = 0;
        }

        public GridAxis AxisOf(int ctx, int axis)
        {
            int i = 2 * ctx + axis;
            if (i >= Axis.Length)
            {
                Array.Resize(ref Axis, Math.Max(i + 1, Axis.Length * 2));
            }

            return Axis[i] ??= new GridAxis();
        }

        public int AddCtx()
        {
            if (CtxCount == Ctx.Length)
            {
                Array.Resize(ref Ctx, Ctx.Length * 2);
            }

            return CtxCount++;
        }

        public int AddItem()
        {
            if (ItemCount == Item.Length)
            {
                Array.Resize(ref Item, Item.Length * 2);
                Array.Resize(ref Place, Place.Length * 2);
            }

            return ItemCount++;
        }

        public void AddAbs(int box)
        {
            if (AbsCount == Abs.Length)
            {
                Array.Resize(ref Abs, Abs.Length * 2);
            }

            Abs[AbsCount++] = box;
        }
    }

    private GridLevel LevelAt(int depth)
    {
        if (depth >= _gridLevels.Length)
        {
            Array.Resize(ref _gridLevels, Math.Max(depth + 1, _gridLevels.Length * 2));
        }

        return _gridLevels[depth] ??= new GridLevel();
    }

    private void GridDiagnostic(string message) => _boxes.Styled.Diagnostics.Add(DiagnosticKind.LimitExceeded, message);

    // ---- entry ----

    /// <summary>
    /// Lays out the children of the grid container whose frame is <paramref name="ni"/> (CSS Grid 2 §12): places the items, sizes the
    /// columns, then the rows, and lays each item out in its grid area. Returns false when the grid is nested too deeply; the
    /// container is then laid out as a block.
    /// </summary>
    private bool GridOpen(int ni, Box c)
    {
        if (_gridDepth >= MaxGridDepth)
        {
            GridDiagnostic("grid containers nested deeper than " + MaxGridDepth.ToString(System.Globalization.CultureInfo.InvariantCulture) + " levels are laid out as blocks");
            return false;
        }

        GridLevel L = LevelAt(_gridDepth);
        _gridDepth++;
        int trimMark = _trimSaved.Count;
        bool outerFit = _lanesFit;
        _lanesFit = false;
        try
        {
            L.Reset();
            double cw = _frames[ni].ContentWidth;
            double specH = _frames[ni].SpecH;
            int root = L.AddCtx();
            ref GCtx rc = ref L.Ctx[root];
            rc = default;
            rc.Box = c.Index;
            rc.Frag = _frames[ni].Frag;
            rc.Parent = -1;
            rc.FirstChild = -1;
            rc.NextSibling = -1;
            rc.Owner0 = rc.Owner1 = root;
            rc.CW = cw;
            rc.CH = specH;
            rc.MinCH = _frames[ni].MinH;
            rc.MaxCH = _frames[ni].MaxH;
            double ratioH = _frames[ni].RatioH;
            if (double.IsNaN(specH) && !double.IsNaN(ratioH))
            {
                // CSS Sizing 4 §5.1: an auto height with a definite width follows the preferred aspect ratio, and the content size is
                // its automatic minimum unless the box scrolls or has a min-height. The rows are sized inside that height, so the
                // ratio height acts as a minimum (a clamp when the content may not push it).
                bool contentMin = (_frames[ni].Flags & FrameFlags.ScrollContainer) == 0 && c.Values.MinHeight.Kind == LengthKind.Auto;
                double clamped = Math.Max(rc.MinCH, Math.Min(rc.MaxCH, ratioH));
                rc.MinCH = contentMin ? Math.Max(rc.MinCH, Math.Min(rc.MaxCH, ratioH)) : clamped;
                if (!contentMin)
                {
                    rc.MaxCH = clamped;
                }
            }

            rc.Rtl = c.Values.Direction == DirectionKind.Rtl;
            DirectionsOf(in c.Values, c.Values.OwnFrame, false, out rc.Dir0, out rc.Dir1);
            rc.PadL = _frames[ni].ContentLeft;
            rc.PadT = _frames[ni].ContentTop;
            rc.Gap0 = rc.Gap1 = double.NaN;
            rc.Eff0 = ResolveGap(c.Values.ColumnGap, cw);
            rc.Eff1 = ResolveGap(c.Values.RowGap, specH);
            rc.LaneAxis = LaysOutAsLanes(in c.Values) ? LanesGridAxis(in c.Values) : -1;
            BuildGrid(L);
            if (rc.LaneAxis >= 0)
            {
                LanesLayout(L, ni, c);
                return true;
            }

            if (c.Values.Ext.MarginTrim != 0)
            {
                TrimGridItemMargins(L, in c.Values);
            }

            double specifiedHeight = rc.CH;
            SizeAllColumns(L);
            SizeAllRows(L);
            if (RegisterItemAreas(L, true))
            {
                // Grid 2 §12.1 step 3: a min-content contribution that changed with the row sizes re-resolves the columns, once only.
                L.Ctx[0].CH = specifiedHeight;
                SizeAllColumns(L);
                SizeAllRows(L);
            }

            LayoutGridItems(L, ni);
            return true;
        }
        finally
        {
            RestoreTrimmedMargins(trimMark);
            _gridDepth--;
            _lanesFit = outerFit;
        }
    }

    // Styles the items of a grid container were given with their margins discarded by margin-trim, to be put back when the grid is done.
    private readonly List<long> _trimSaved = [];

    /// <summary>
    /// CSS Box 4 section 3.3: the margins of grid items that sit at the grid container's content edges are discarded: the block-start
    /// margin of items in the first row, the block-end margin of those whose area ends at the last row, and the same for columns. The
    /// items see styles with those margins zero until <see cref="RestoreTrimmedMargins"/>.
    /// </summary>
    private void TrimGridItemMargins(GridLevel L, in ComputedValues container)
    {
        PhysicalMarginTrim(in container, out bool top, out bool right, out bool bottom, out bool left);
        int lastCol = 0, lastRow = 0;
        for (int i = 0; i < L.ItemCount; i++)
        {
            ref GItem it = ref L.Item[i];
            if (it.Ctx == 0 && it.Child < 0)
            {
                lastCol = Math.Max(lastCol, it.O0 + it.Span0);
                lastRow = Math.Max(lastRow, it.O1 + it.Span1);
            }
        }

        // The explicit tracks count even when no item reaches them.
        lastCol = Math.Max(lastCol, L.AxisOf(0, 0).Explicit);
        lastRow = Math.Max(lastRow, L.AxisOf(0, 1).Explicit);
        StyleTable styles = _boxes.Styled.Styles;
        for (int i = 0; i < L.ItemCount; i++)
        {
            ref GItem it = ref L.Item[i];
            if (it.Ctx != 0 || it.Child >= 0)
            {
                continue;
            }

            // Grid 2 section 7.2.3.2 and Box 4 section 3.3: collapsed auto-fit tracks do not count, so an item beside only collapsed tracks is at the edge.
            bool t = top && CollapsedRun(L, 1, 0, it.O1), b = bottom && CollapsedRun(L, 1, it.O1 + it.Span1, lastRow);
            bool l = left && CollapsedRun(L, 0, 0, it.O0), r = right && CollapsedRun(L, 0, it.O0 + it.Span0, lastCol);
            if (!(t || b || l || r))
            {
                continue;
            }

            Box item = _boxes.Make(it.Box);
            ComputedValues cv = item.Values;
            if (t && cv.MarginTop.Kind != LengthKind.Auto) { cv.MarginTop = Length.Zero; }
            if (b && cv.MarginBottom.Kind != LengthKind.Auto) { cv.MarginBottom = Length.Zero; }
            if (l && cv.MarginLeft.Kind != LengthKind.Auto) { cv.MarginLeft = Length.Zero; }
            if (r && cv.MarginRight.Kind != LengthKind.Auto) { cv.MarginRight = Length.Zero; }
            StyleId original = _boxes.StyleOf(it.Box);
            StyleId trimmed = styles.Derive(original, in cv);
            if (trimmed.Index != original.Index)
            {
                _trimSaved.Add(((long)it.Box << 32) | (uint)original.Index);
                _boxes.SetStyleRow(it.Box, trimmed);
            }
        }
    }

    // Whether every track of the axis from <from> up to <to> is an auto-fit repetition that no item occupies (so it collapses to nothing).
    private static bool CollapsedRun(GridLevel L, int axis, int from, int to)
    {
        if (from >= to)
        {
            return true;
        }

        GridAxis ax = L.AxisOf(0, axis);
        if (!ax.AutoFit || ax.AutoTo <= ax.AutoFrom || from < ax.Before + ax.AutoFrom || to > ax.Before + ax.AutoTo)
        {
            return false;
        }

        for (int i = 0; i < L.ItemCount; i++)
        {
            ref GItem it = ref L.Item[i];
            if (it.Ctx != 0 || it.Child >= 0)
            {
                continue;
            }

            int s = axis == 0 ? it.O0 : it.O1, e = s + (axis == 0 ? it.Span0 : it.Span1);
            if (s < to && e > from)
            {
                return false;
            }
        }

        return true;
    }

    private void RestoreTrimmedMargins(int mark)
    {
        for (int i = _trimSaved.Count - 1; i >= mark; i--)
        {
            long e = _trimSaved[i];
            _boxes.SetStyleRow((int)(e >> 32), new StyleId((int)(e & 0xFFFFFFFF)));
        }

        if (_trimSaved.Count > mark)
        {
            _trimSaved.RemoveRange(mark, _trimSaved.Count - mark);
        }
    }

    /// <summary>
    /// CSS Grid 2 §12 with CSS Containment 2 §3.1: a grid with size containment has no item contributions, so an axis is as large as its
    /// fixed-length tracks and gaps; keyword, flexible and percentage tracks count as zero. NaN when the box is not such a grid
    /// or its template repeats to fill the room.
    /// </summary>
    private static double ContainedGridExtent(Box b, bool columns)
    {
        ref readonly ComputedValues v = ref b.Values;
        if (b.Context != FormattingContext.Grid || (LaysOutAsLanes(in v) && LanesGridAxis(in v) != (columns ? 0 : 1)))
        {
            // Grid Lanes 1: only the axis the lanes' tracks are written for is sized by them; the other one is stacked items.
            return double.NaN;
        }

        GridTrackList list = columns ? v.GridTemplateColumns : v.GridTemplateRows;
        if (list.IsSubgrid || list.HasAutoRepeat)
        {
            return double.NaN;
        }

        double sum = 0;
        int n = 0;
        for (int pass = 0; pass < 2; pass++)
        {
            foreach (GridTrackSize t in pass == 0 ? list.Head : list.Tail)
            {
                double size = t.Max.Kind == GridBreadthKind.Length && t.Max.Length.Kind == LengthKind.Px ? t.Max.Length.Value
                    : t.Min.Kind == GridBreadthKind.Length && t.Min.Length.Kind == LengthKind.Px ? t.Min.Length.Value : 0;
                sum += Math.Max(0, size);
                n++;
            }
        }

        return n == 0 ? double.NaN : sum + ResolveGap(columns ? v.ColumnGap : v.RowGap, double.NaN) * (n - 1);
    }

    private static double ResolveGap(Length g, double basis)
    {
        if (g.Kind is not (LengthKind.Px or LengthKind.Percent or LengthKind.Calc))
        {
            return 0;
        }

        // Box Alignment 3 §8.1: a percentage gap against an indefinite size counts as zero for sizing (the lengths of a calc() stay).
        double v = g.Kind == LengthKind.Px ? g.Value : g.Resolve(double.IsNaN(basis) ? 0 : basis);
        return double.IsNaN(v) || v < 0 ? 0 : v;
    }

    // ---- building: items, templates, placement ----

    private void BuildGrid(GridLevel L)
    {
        for (int k = 0; k < L.CtxCount; k++)
        {
            if ((++_counter & 63) == 0)
            {
                _token.ThrowIfCancellationRequested();
            }

            GatherItems(L, k);
            ExpandTemplates(L, k);
            PlaceItems(L, k);
            CreateSubgrids(L, k);
        }

        RegisterItemAreas(L, false);
    }

    /// <summary>
    /// Grid 2 §6.2: a percentage height on a grid item resolves against its grid area, and a stretched item's block size is definite.
    /// With <paramref name="sized"/> false the area is known only when the rows it spans are fixed lengths; with it true the rows have
    /// been sized (Grid 2 §12.1 step 3: sizes that depend on the row sizes are resolved again). Returns whether any item's basis
    /// changed, which makes the intrinsic sizes of everything below it stale.
    /// </summary>
    private bool RegisterItemAreas(GridLevel L, bool sized)
    {
        if (_gridRowLength.Length == 0 || (sized && _gridIntrinsicMode != 0))
        {
            return false;
        }

        bool changed = false;
        for (int i = 0; i < L.ItemCount; i++)
        {
            changed |= RegisterItemArea(L, i, sized);
        }

        return changed;
    }

    /// <summary>The grid area basis of one item (see <see cref="RegisterItemAreas"/>); items of a subgrid take it from the rows they share.</summary>
    private bool RegisterItemArea(GridLevel L, int i, bool sized)
    {
        ref GItem it = ref L.Item[i];
        if (it.Box >= _gridRowLength.Length || it.Child >= 0 || (it.Ctx != 0 && !L.Ctx[it.Ctx].Sub1))
        {
            return false;
        }

        if (_boxes.Make(L.Ctx[L.Ctx[it.Ctx].Owner1].Box).Values.GridTemplateRows.IsSubgrid)
        {
            // A subgrid measured on its own has no rows of its own to resolve against: the basis its parent grid registered stands.
            return false;
        }

        Box b = _boxes.Make(it.Box);
        ref readonly ComputedValues v = ref b.Values;
        double want = double.NaN;
        bool percent = v.Height.IsPercentage || v.MaxHeight.IsPercentage || v.MinHeight.IsPercentage;
        bool stretched = !it.Replaced && v.Height.Kind == LengthKind.Auto && !v.MarginTop.IsAuto && !v.MarginBottom.IsAuto
            && SelfAlignIn(L, it.Ctx, in v, false, out _) is AlignKind.Normal or AlignKind.Stretch;
        // An orthogonal box's height is its inline size: left to itself it fits its content into the area (Grid 2 section 12.3, Writing
        // Modes 4 section 7.3.1).
        bool orthogonal = L.Ctx[0].LaneAxis < 0 && !it.Replaced && v.Height.Kind == LengthKind.Auto && (v.Frame == FlowFrame.HorizontalTb) != (v.OwnFrame == FlowFrame.HorizontalTb);
        if (percent || stretched || orthogonal)
        {
            double len = double.NaN;
            if (sized)
            {
                GridAxis ax1 = L.AxisOf(L.Ctx[it.Ctx].Owner1, 1);
                int e1 = it.O1 + Math.Max(it.Span1, 1);
                if (it.O1 >= 0 && e1 <= ax1.Count)
                {
                    len = ax1.End[e1 - 1] - ax1.Start[it.O1];
                }
            }
            else if (FixedRowsOf(L, i, out double fixedLen))
            {
                len = fixedLen;
            }

            if (double.IsFinite(len))
            {
                want = len;
            }
        }

        if (_gridRowLength[it.Box].Equals(want))
        {
            return false;
        }

        ChangeRowLength(b, want);
        return true;
    }

    // Whether a block size can change an inline size somewhere in the box.
    private bool BlockSizeReachesWidths(Box root)
    {
        Box n = root;
        int depth = 0;
        while (true)
        {
            bool within = depth == 0 || _boxes.UsesBlockSizeWithin(n.Index);
            if (within && PassesBlockSizeOn(n, root))
            {
                return true;
            }

            if (within && !n.FirstChild.IsNull)
            {
                n = n.FirstChild;
                depth++;
                continue;
            }

            while (depth > 0 && n.NextSibling.IsNull)
            {
                n = n.Parent;
                depth--;
            }

            if (depth == 0)
            {
                return false;
            }

            n = n.NextSibling;
        }
    }

    // Whether the item's block size can change an inline size at this box of it: a percentage or stretched height, an aspect ratio, a replaced box
    // with a natural ratio that a flex or grid container can stretch (or the item itself), a wrapping column, columns or a turned writing mode.
    private bool PassesBlockSizeOn(Box n, Box item)
    {
        ref readonly ComputedValues v = ref n.Values;
        bool itself = n.Index == item.Index;
        if (BoxTree.TurnsOnBlockSize(in v, n.Context))
        {
            return true;
        }

        return (BoxTree.SizesByBlockSize(in v) || (n.Kind == BoxKind.Replaced && (itself || n.Parent.Context is FormattingContext.Flex or FormattingContext.Grid)))
            && (itself || BlockSizeCanComeFrom(item, n));
    }

    // Whether the block size the box takes from around it can be the item's: each containing block on the way up must be able to pass it on. One with
    // a length for a height, or with an automatic height that nothing around it can make definite, is where a percentage ends (CSS2 section 10.5):
    // it resolves the same, or behaves as auto, whatever the item's height is. Anything less plain counts as passing it on.
    private bool BlockSizeCanComeFrom(Box item, Box box)
    {
        if (_quirks)
        {
            return true;
        }

        Box x = box;
        for (int steps = 0; steps < 64 && (x.Flags & BoxTraits.OutOfFlow) == 0; steps++)
        {
            Box p = x.Parent;
            while (!p.IsNull && p.Index != item.Index && (p.IsAnonymous || p.Kind == BoxKind.Inline))
            {
                p = p.Parent;
            }

            if (p.IsNull || p.Index == item.Index)
            {
                return true;
            }

            ref readonly ComputedValues v = ref p.Values;
            if (p.Context is FormattingContext.Block or FormattingContext.FlowRoot or FormattingContext.Flex or FormattingContext.Grid
                && p.Parent.Context is FormattingContext.Block or FormattingContext.FlowRoot
                && (p.Flags & BoxTraits.OutOfFlow) == 0
                && !BlockLengthNeedsBasis(v.MinHeight) && !BlockLengthNeedsBasis(v.MaxHeight)
                && (v.Height.IsPx || (v.Height.Kind == LengthKind.Auto && !(v.AspectRatio > 0))))
            {
                return false;
            }

            x = p;
        }

        return true;
    }

    private static bool BlockLengthNeedsBasis(Length length) => length.IsPercentage || length.Kind == LengthKind.Stretch;

    // ---- a grid item's own intrinsic sizes at the two row lengths it is measured at ----
    //
    // Every layout of a grid measures its items twice: before the rows are sized, when an item's row length is unknown, and after. Where a height can reach a width
    // (an image, a percentage), the sizes of everything below the item were dropped at each change of the row length, so a layout of the grid measured all its
    // items' content again although nothing in them had changed. The item now keeps its own figures for the length before, which come back when that length does;
    // what is below it is dropped only when something goes in there at another length than those figures belong to (EnterItem).

    private struct ItemSizes
    {
        public bool Held;    // the figures below are those of the item at row length Row
        public bool Behind;  // what is kept below the item belongs to row length Below, not to the one the item has now
        public bool Mixed;   // the item changed and what did not change below it kept figures of another row length: none of its own are kept from that
        public double Row, Below, Min, Max, InnerMin, InnerMax;
    }

    private ItemSizes[] _alt = [];

    // A size that was measured and dropped again: what the boxes around it were told is not known any more.
    private bool[] _lost = [];

    // A changed box may have another height, and the sizes of an orthogonal flow root inside it are of lines that long (CSS Writing
    // Modes 4 section 7.3.1), however little changed in the root itself. So are those of what hangs from it by heights that need a basis.
    // Forgets them, and the sizes of the boxes between, which hold them.
    private void ForgetSizesOfHeightTakers(BoxTree boxes, int changed, bool keep)
    {
        if (!boxes.UsesBlockSizeWithin(changed))
        {
            return;
        }

        for (int c = boxes.FirstChildOf(changed); c >= 0;)
        {
            Box box = boxes.Make(c);
            bool turned = (box.Values.Frame == FlowFrame.HorizontalTb) != (box.Values.OwnFrame == FlowFrame.HorizontalTb);
            if (turned && !boxes.IsDirty(c) && !double.IsNaN(_minContent[c]))
            {
                for (int x = c; x >= 0 && x != changed; x = boxes.ParentOf(x))
                {
                    if (keep)
                    {
                        KeepSizes(x);
                    }

                    ForgetIntrinsic(x);
                }
            }

            // Only a box that hands the height on is gone into: an anonymous one, or one whose own height follows it.
            if (!turned && boxes.UsesBlockSizeWithin(c) && (box.IsAnonymous || BoxTree.SizesByBlockSize(in box.Values)) && boxes.FirstChildOf(c) >= 0)
            {
                c = boxes.FirstChildOf(c);
                continue;
            }

            while (c != changed && boxes.NextSiblingOf(c) < 0)
            {
                c = boxes.ParentOf(c);
            }

            c = c == changed ? -1 : boxes.NextSiblingOf(c);
        }
    }

    private void ForgetIntrinsic(int box)
    {
        if (box < _alt.Length)
        {
            ref ItemSizes a = ref _alt[box];
            EnterItem(box);
            a.Mixed = box < _gridRowLength.Length && !double.IsNaN(_gridRowLength[box]);
            a.Held = false;
            _lost[box] = false;
        }

        DropSizes(box);
        _textMin[box] = double.NaN;
        if (box < _gridRowLength.Length)
        {
            _gridRowLength[box] = double.NaN;
        }
    }

    private void DropSizes(int box)
    {
        _minContent[box] = double.NaN;
        _maxContent[box] = double.NaN;
        if (box < _minInner.Length)
        {
            _minInner[box] = double.NaN;
            _maxInner[box] = double.NaN;
        }
    }

    private void ChangeRowLength(Box b, double want)
    {
        int box = b.Index;
        double row = _gridRowLength[box];
        _gridRowLength[box] = want;
        if (!BlockSizeReachesWidths(b))
        {
            // What was measured stays where no width depends on a block size. Without this every layout measured all the text of every stretched item again, since the
            // length is unknown until the rows are sized.
            return;
        }

        if (_alt.Length < _minContent.Length)
        {
            Array.Resize(ref _alt, _minContent.Length);
            Array.Resize(ref _lost, _minContent.Length);
        }

        ref ItemSizes a = ref _alt[box];
        ItemSizes kept = a;
        a.Held = !a.Mixed && !double.IsNaN(_minContent[box]);
        a.Row = row;
        a.Min = _minContent[box];
        a.Max = _maxContent[box];
        a.InnerMin = box < _minInner.Length ? _minInner[box] : double.NaN;
        a.InnerMax = box < _maxInner.Length ? _maxInner[box] : double.NaN;
        if (!a.Behind)
        {
            a.Below = row;
        }

        a.Behind = a.Mixed || Bits(a.Below) != Bits(want);
        DropSizes(box);
        if (kept.Held && Bits(kept.Row) == Bits(want))
        {
            _minContent[box] = kept.Min;
            _maxContent[box] = kept.Max;
            if (box < _minInner.Length)
            {
                _minInner[box] = kept.InnerMin;
                _maxInner[box] = kept.InnerMax;
            }
        }
    }

    // The inside of a box is about to be measured or laid out: what is kept there has to be of the row length the box has.
    private void EnterItem(int box)
    {
        if (box < _alt.Length && _alt[box].Behind)
        {
            _alt[box].Behind = false;
            _alt[box].Mixed = false;
            DropSizesTheRowLengthReaches(_boxes.Make(box));
        }
    }

    // The walk that last dropped a box's sizes, so that the boxes around several that depend on the row length are dropped once.
    private int[] _reached = [];
    private int _reachedWalk;

    // Another row length of an item changes only the sizes of the boxes below it that pass a block size on to a width, and of the boxes between those
    // and the item. Everything else holds the same content sizes at any height (CSS Sizing 3 section 5.1) and keeps them: dropping the whole inside of
    // the item had every layout of a grid measure all of it twice because of one percentage height or picture somewhere in it.
    private void DropSizesTheRowLengthReaches(Box item)
    {
        if (_reached.Length < _minContent.Length)
        {
            Array.Resize(ref _reached, _minContent.Length);
        }

        if (++_reachedWalk == int.MaxValue)
        {
            Array.Clear(_reached);
            _reachedWalk = 1;
        }

        int depth = 0;
        Box n = item;
        while (!n.IsNull)
        {
            bool within = depth == 0 || _boxes.UsesBlockSizeWithin(n.Index);
            if (depth > 0 && within && PassesBlockSizeOn(n, item))
            {
                for (Box d = n; d.Index != item.Index && _reached[d.Index] != _reachedWalk; d = d.Parent)
                {
                    _reached[d.Index] = _reachedWalk;
                    _lost[d.Index] |= !double.IsNaN(_minContent[d.Index]);
                    DropSizes(d.Index);
                    _alt[d.Index] = default;
                }
            }

            if (within && !n.FirstChild.IsNull)
            {
                n = n.FirstChild;
                depth++;
                continue;
            }

            while (depth > 0 && n.NextSibling.IsNull)
            {
                n = n.Parent;
                depth--;
            }

            if (depth == 0)
            {
                return;
            }

            n = n.NextSibling;
        }
    }

    private void InvalidateIntrinsicSubtree(Box b)
    {
        if (_alt.Length < _minContent.Length)
        {
            Array.Resize(ref _alt, _minContent.Length);
            Array.Resize(ref _lost, _minContent.Length);
        }

        _lost[b.Index] |= !double.IsNaN(_minContent[b.Index]);
        DropSizes(b.Index);
        _alt[b.Index] = default;
        InvalidateIntrinsicBelow(b);
    }

    private void InvalidateIntrinsicBelow(Box b)
    {
        int depth = 0;
        Box n = b;
        while (!n.IsNull)
        {
            if (n.Index != b.Index)
            {
                _lost[n.Index] |= !double.IsNaN(_minContent[n.Index]);
                DropSizes(n.Index);
                _alt[n.Index] = default;
            }

            if (!n.FirstChild.IsNull)
            {
                n = n.FirstChild;
                depth++;
                continue;
            }

            while (depth > 0 && n.NextSibling.IsNull)
            {
                n = n.Parent;
                depth--;
            }

            if (depth == 0)
            {
                return;
            }

            n = n.NextSibling;
        }
    }

    private void GatherItems(GridLevel L, int k)
    {
        Box root = _boxes.Make(L.Ctx[k].Box);
        int first = L.ItemCount;
        int absFirst = L.AbsCount;
        bool anyOrder = false;
        for (Box ch = root.FirstChild; !ch.IsNull; ch = ch.NextSibling)
        {
            if (ch.Kind is not (BoxKind.Container or BoxKind.Replaced))
            {
                continue;
            }

            if ((ch.Flags & BoxTraits.OutOfFlow) != 0 && ch.Values.Position is PositionKind.Absolute or PositionKind.Fixed)
            {
                L.AddAbs(ch.Index);
                continue;
            }

            if (L.ItemCount - first >= MaxGridItems)
            {
                GridDiagnostic("a grid container has more than " + MaxGridItems.ToString(System.Globalization.CultureInfo.InvariantCulture) + " items; the rest are not laid out");
                break;
            }

            int i = L.AddItem();
            ref GItem it = ref L.Item[i];
            it = default;
            it.Box = ch.Index;
            it.Ctx = k;
            it.Child = -1;
            it.Replaced = ch.Kind == BoxKind.Replaced;
            anyOrder |= ch.Values.Order != 0;
        }

        ref GCtx cx = ref L.Ctx[k];
        cx.FirstItem = first;
        cx.ItemCount = L.ItemCount - first;
        cx.AbsFirst = absFirst;
        cx.AbsCount = L.AbsCount - absFirst;
        if (anyOrder && cx.ItemCount > 1)
        {
            // Grid 2 §6.3: items are placed and painted in order-modified document order (a stable sort by `order`).
            if (L.OrderKeys.Length < cx.ItemCount)
            {
                L.OrderKeys = new long[Math.Max(cx.ItemCount, L.OrderKeys.Length * 2)];
            }

            for (int i = 0; i < cx.ItemCount; i++)
            {
                L.OrderKeys[i] = ((long)_boxes.Make(L.Item[first + i].Box).Values.Order << 32) | (uint)i;
            }

            Array.Sort(L.OrderKeys, 0, cx.ItemCount);
            if (L.Size.Length < cx.ItemCount)
            {
                L.Size = new SizeItem[Math.Max(cx.ItemCount, L.Size.Length * 2)];
            }

            for (int i = 0; i < cx.ItemCount; i++)
            {
                // Reuse the size array's slots as a scratch copy of the boxes in sorted order.
                L.Size[i].Start = L.Item[first + (int)(L.OrderKeys[i] & 0xFFFFFFFF)].Box;
            }

            for (int i = 0; i < cx.ItemCount; i++)
            {
                L.Item[first + i].Box = L.Size[i].Start;
                L.Item[first + i].Replaced = _boxes.Make(L.Size[i].Start).Kind == BoxKind.Replaced;
            }
        }
    }

    private void ExpandTemplates(GridLevel L, int k)
    {
        ref GCtx cx = ref L.Ctx[k];
        Box b = _boxes.Make(cx.Box);
        ref readonly ComputedValues v = ref b.Values;
        for (int a = 0; a < 2; a++)
        {
            GridAxis ax = L.AxisOf(k, a);
            ax.Names.Clear();
            ax.ExpCount = 0;
            ax.AutoFrom = ax.AutoTo = 0;
            ax.AutoFit = false;
            int la = LogicalAxis(in cx, a);
            GridTrackList list = la == 0 ? v.GridTemplateColumns : v.GridTemplateRows;
            bool sub = a == 0 ? cx.Sub0 : cx.Sub1;
            GridAreas areas = v.GridTemplateAreas;
            int areaCount = la == 0 ? areas.Columns : areas.Rows;
            if (cx.LaneAxis >= 0 && a != cx.LaneAxis)
            {
                // CSS Grid 3 §3.1: the template properties apply to the grid axis only; the stacking axis has no explicit tracks.
                list = GridTrackList.None;
                areaCount = 0;
            }
            if (sub)
            {
                int span = a == 0 ? cx.Span0 : cx.Span1;
                ax.Explicit = span;
                AddSubgridNames(L, k, a, ax, list, span);
                // Grid 2 §9: a subgrid's own grid-template-areas still name implicit lines (-start/-end); an area reaching past the
                // spanned tracks is clamped to the subgrid's last line, since the subgrid has no tracks beyond its span.
                for (int ar = 0; ar < areas.Names.Length; ar++)
                {
                    int s = Math.Min(Math.Max(0, (la == 0 ? areas.ColumnStart[ar] : areas.RowStart[ar]) - 1), span);
                    int e = Math.Min(Math.Max(0, (la == 0 ? areas.ColumnEnd[ar] : areas.RowEnd[ar]) - 1), span);
                    ax.Names.AddArea(areas.Names[ar], s, e);
                }

                continue;
            }

            if (list.IsSubgrid)
            {
                // A subgrid that cannot share its parent's tracks (too deep, or measured on its own) behaves as `none`.
                list = GridTrackList.None;
            }

            double size = a == 0 ? cx.CW : cx.CH;
            double max = a == 0 ? double.NaN : cx.MaxCH;
            double min = a == 0 ? double.NaN : cx.MinCH;
            if (a == 1 && double.IsNaN(size) && !double.IsInfinity(max) && !double.IsNaN(max))
            {
                size = max;
            }

            if (a == 0 && double.IsNaN(size) && list.HasAutoRepeat)
            {
                // Grid 2 §7.2.3.2: with an indefinite inline size, a definite max-width gives the space to fill, else a definite
                // min-width (also one carried over from min-height by a preferred aspect ratio) the least space to cover.
                ColumnRepeatBounds(in _boxes.Make(cx.Box).Values, cx.Box, out min, out max);
                if (!double.IsNaN(max))
                {
                    size = max;
                }
            }

            double gap = a == 0 ? cx.Eff0 : cx.Eff1;
            ExpandExplicit(list, ax, size, gap, min);
            ax.Explicit = Math.Max(ax.ExpCount, Math.Min(areaCount, GridTrackList.MaxTracks));
            for (int ar = 0; ar < areas.Names.Length; ar++)
            {
                int s = la == 0 ? areas.ColumnStart[ar] - 1 : areas.RowStart[ar] - 1;
                int e = la == 0 ? areas.ColumnEnd[ar] - 1 : areas.RowEnd[ar] - 1;
                ax.Names.AddArea(areas.Names[ar], s, e);
            }
        }
    }

    private void ColumnRepeatBounds(in ComputedValues v, int boxIndex, out double min, out double max)
    {
        double ph = FixedPadding(boxIndex, in v);
        double pv = v.BorderTopWidth + v.BorderBottomWidth + BlockPad(v.PaddingTop, 0) + BlockPad(v.PaddingBottom, 0);
        min = v.MinWidth.Kind == LengthKind.Px ? Math.Max(0, v.BoxSizing == BoxSizingKind.BorderBox ? v.MinWidth.Value - ph : v.MinWidth.Value) : double.NaN;
        max = v.MaxWidth.Kind == LengthKind.Px ? Math.Max(0, v.BoxSizing == BoxSizingKind.BorderBox ? v.MaxWidth.Value - ph : v.MaxWidth.Value) : double.NaN;
        if (v.AspectRatio > 0 && v.Width.Kind == LengthKind.Auto)
        {
            // A percentage min-height carries over to a width only when the containing block's height is definite (Sizing 4 section 5.1).
            double basisH = double.NaN;
            Box cb = _boxes.Make(boxIndex).Parent;
            while (!cb.IsNull && (cb.IsAnonymous || cb.Kind == BoxKind.Inline))
            {
                cb = cb.Parent;
            }

            if (!cb.IsNull && !cb.Values.HasSizeContainment && DefiniteContentHeight(cb, 0, out double dh))
            {
                basisH = dh;
            }

            RatioTransfer(in v, basisH, 0, 0, ph, pv, out _, out double tMin, out _);
            if (tMin > 0)
            {
                min = double.IsNaN(min) ? tMin : Math.Max(min, tMin);
            }
        }
    }

    /// <summary>Expands <c>repeat()</c> of a track list into the explicit tracks and line names of an axis (Grid 2 §7.2.3).</summary>
    private void ExpandExplicit(GridTrackList list, GridAxis ax, double size, double gap, double minSize)
    {
        int h = list.Head.Length, kk = list.Auto.Length, t = list.Tail.Length;
        int reps = 0;
        if (kk > 0)
        {
            reps = _forcedReps >= 0 ? _forcedReps : AutoRepetitions(list, size, gap, minSize);
            reps = Math.Min(reps, Math.Max(1, (GridTrackList.MaxTracks - h - t) / kk));
        }

        int total = h + reps * kk + t;
        total = Math.Min(total, GridTrackList.MaxTracks);
        ax.EnsureExp(total + 1);
        int line = 0;

        void AddN(string[]? names)
        {
            if (names is null)
            {
                return;
            }

            foreach (string n in names)
            {
                ax.Names.Add(n, line);
            }
        }

        for (int i = 0; i < h && line < total; i++)
        {
            AddN(list.HeadNames[i]);
            ax.Exp[line++] = list.Head[i];
        }

        AddN(list.HeadNames[Math.Min(h, list.HeadNames.Length - 1)]);
        ax.AutoFrom = line;
        for (int j = 0; j < reps; j++)
        {
            AddN(list.AutoNames[0]);
            for (int m = 0; m < kk && line < total; m++)
            {
                ax.Exp[line++] = list.Auto[m];
                AddN(list.AutoNames[m + 1]);
            }
        }

        ax.AutoTo = line;
        ax.AutoFit = list.AutoFit && reps > 0;
        if (t > 0 || reps > 0)
        {
            AddN(list.TailNames[0]);
        }

        for (int m = 0; m < t && line < total; m++)
        {
            ax.Exp[line++] = list.Tail[m];
            AddN(list.TailNames[m + 1]);
        }

        ax.ExpCount = line;
    }

    /// <summary>Grid 2 §7.2.3.2: how many times an auto-fill / auto-fit repeat repeats.</summary>
    private static int AutoRepetitions(GridTrackList list, double size, double gap, double minSize)
    {
        int h = list.Head.Length, kk = list.Auto.Length, t = list.Tail.Length;
        double fixedSum = 0;
        for (int i = 0; i < h; i++)
        {
            fixedSum += RepeatTrackSize(in list.Head[i], size);
        }

        for (int i = 0; i < t; i++)
        {
            fixedSum += RepeatTrackSize(in list.Tail[i], size);
        }

        double autoSum = 0;
        for (int i = 0; i < kk; i++)
        {
            if (list.Auto[i].Min.Kind != GridBreadthKind.Length && list.Auto[i].Max.Kind != GridBreadthKind.Length)
            {
                // Grid 3 §3.1.1: an intrinsic track has no size to count with; lanes containers find the count from hypothetical sizes
                // before this runs, and everything else falls back to one repetition.
                return 1;
            }

            autoSum += Math.Max(1, RepeatTrackSize(in list.Auto[i], size));
        }

        double per = Math.Max(1, autoSum + kk * gap);
        double avail = double.IsNaN(size) ? minSize : size;
        if (double.IsNaN(avail))
        {
            return 1;
        }

        double rest = avail - fixedSum - (h + t - 1) * gap;
        double r = double.IsNaN(size) ? Math.Ceiling(rest / per) : Math.Floor(rest / per);
        if (double.IsNaN(r) || r < 1)
        {
            return 1;
        }

        return (int)Math.Min(r, GridTrackList.MaxTracks);
    }

    // Each repeated track counts as its max track sizing function if that is definite, else its min (Grid 2 §7.2.3.2).
    // A percentage, or a calc()/min()/max()/clamp() holding one, is definite only when the container's size is; it then
    // resolves against that size (Values 4 §10.1: a math function with a percentage resolves like the percentage would).
    private static double RepeatTrackSize(in GridTrackSize t, double basis)
    {
        double max = RepeatBreadth(t.Max, basis);
        double min = RepeatBreadth(t.Min, basis);
        if (!double.IsNaN(max))
        {
            return double.IsNaN(min) ? max : Math.Max(max, min);
        }

        return double.IsNaN(min) ? 0 : min;
    }

    private static double RepeatBreadth(GridBreadth b, double basis)
    {
        if (b.Kind != GridBreadthKind.Length)
        {
            return double.NaN;
        }

        Length l = b.Length;
        switch (l.Kind)
        {
            case LengthKind.Px:
                return l.Value;
            case LengthKind.Percent:
            case LengthKind.Calc:
                return double.IsNaN(basis) ? double.NaN : Math.Max(0, l.Resolve(basis));
            default:
                return double.NaN;
        }
    }

    /// <summary>Line names of a subgrid axis: the subgrid's own names, then the parent's names on the spanned lines (Grid 2 §9).</summary>
    private static void AddSubgridNames(GridLevel L, int k, int a, GridAxis ax, GridTrackList list, int span)
    {
        // Own names: one set per line, starting with line 1; an auto-fill repeat of names fills up to the span.
        int h = list.HeadNames.Length, t = list.TailNames.Length, ac = list.AutoNames.Length;
        int lines = span + 1;
        int line = 0;
        for (int i = 0; i < h && line < lines; i++, line++)
        {
            AddNameSet(ax, list.HeadNames[i], line);
        }

        if (list.HasAutoRepeat && ac > 0)
        {
            int fill = Math.Max(0, lines - h - t);
            int reps = fill / ac;
            for (int j = 0; j < reps; j++)
            {
                for (int m = 0; m < ac; m++, line++)
                {
                    AddNameSet(ax, list.AutoNames[m], line);
                }
            }
        }

        int tailStart = Math.Max(line, Math.Max(0, lines - t));
        line = tailStart;
        for (int i = 0; i < t && line < lines; i++, line++)
        {
            AddNameSet(ax, list.TailNames[i], line);
        }

        int parent = L.Ctx[k].Parent;
        if (parent < 0)
        {
            return;
        }

        int owner = a == 0 ? L.Ctx[k].Owner0 : L.Ctx[k].Owner1;
        if (parent == owner && L.Ctx[owner].LaneAxis == a && LanesAutoChain(L, owner, k))
        {
            // Grid 3 §3.2: an automatically placed subgrid is placed after sizing, so it cannot inherit the line names of the lines it
            // does not yet sit on.
            return;
        }

        int off = (a == 0 ? L.Ctx[k].Off0 : L.Ctx[k].Off1) - (a == 0 ? L.Ctx[parent].Off0 : L.Ctx[parent].Off1);
        ref GCtx pc = ref L.Ctx[parent];
        GridAxis pax = L.AxisOf((a == 0 ? pc.Owner0 : pc.Owner1), a);
        int pOff = a == 0 ? pc.Off0 : pc.Off1;
        _ = pOff;
        // The parent's names, in its own line numbers, restricted to the lines this subgrid covers.
        GridNameIndex src = ParentNames(L, parent, a);
        // The parent's names are numbered in its own direction; a parent that is itself turned around against the grid that owns the
        // tracks finds this subgrid at the mirrored offset.
        bool parentMirrored = a == 0 ? pc.Sub0 && pc.Dir0 != L.Ctx[pc.Owner0].Dir0 : pc.Sub1 && pc.Dir1 != L.Ctx[pc.Owner1].Dir1;
        int itemStartInParent = parentMirrored ? (a == 0 ? pc.Span0 : pc.Span1) - off - span : off;
        _ = pax;
        src.CopyRange(ax.Names, itemStartInParent, itemStartInParent + span, a == 0 ? pc.Dir0 != L.Ctx[k].Dir0 : pc.Dir1 != L.Ctx[k].Dir1);
    }

    private static GridNameIndex ParentNames(GridLevel L, int parent, int a) => L.AxisOf(parent, a).Names;

    private static void AddNameSet(GridAxis ax, string[]? names, int line)
    {
        if (names is null)
        {
            return;
        }

        foreach (string n in names)
        {
            ax.Names.Add(n, line);
        }
    }

    private void PlaceItems(GridLevel L, int k)
    {
        ref GCtx cx = ref L.Ctx[k];
        Box cb = _boxes.Make(cx.Box);
        ref readonly ComputedValues cv = ref cb.Values;
        int n = cx.ItemCount;
        for (int i = 0; i < n; i++)
        {
            int ii = cx.FirstItem + i;
            Box ib = _boxes.Make(L.Item[ii].Box);
            ref readonly ComputedValues iv = ref ib.Values;
            ref GridPlaceItem pl = ref L.Place[ii];
            pl = default;
            // The item's placement properties name lines of this box's own axes, which are the level's other way round when it is orthogonal.
            pl.ColStart = cx.Swap ? iv.GridRowStart : iv.GridColumnStart;
            pl.ColEnd = cx.Swap ? iv.GridRowEnd : iv.GridColumnEnd;
            pl.RowStart = cx.Swap ? iv.GridColumnStart : iv.GridRowStart;
            pl.RowEnd = cx.Swap ? iv.GridColumnEnd : iv.GridRowEnd;
            if (ib.Kind == BoxKind.Container && ib.Context == FormattingContext.Grid && SubgridDepth(L, k) < MaxSubgridDepth && !IndependentContext(in iv))
            {
                // Grid 2 §9: a subgrid with an automatic span spans as many tracks as its line-name list names, at least one.
                bool childSwap = cx.LaneAxis < 0 && L.Ctx[0].LaneAxis < 0 && (iv.OwnFrame == FlowFrame.HorizontalTb) != (_boxes.Make(L.Ctx[0].Box).Values.OwnFrame == FlowFrame.HorizontalTb);
                GridTrackList childCols = childSwap ? iv.GridTemplateRows : iv.GridTemplateColumns, childRows = childSwap ? iv.GridTemplateColumns : iv.GridTemplateRows;
                if (childCols.IsSubgrid)
                {
                    AutoSubgridSpan(ref pl.ColStart, ref pl.ColEnd, childCols);
                }

                if (childRows.IsSubgrid)
                {
                    AutoSubgridSpan(ref pl.RowStart, ref pl.RowEnd, childRows);
                }
            }
        }

        GridAxis a0 = L.AxisOf(k, 0), a1 = L.AxisOf(k, 1);
        var p = new GridPlaceParams
        {
            Explicit0 = a0.Explicit,
            Explicit1 = a1.Explicit,
            Sub0 = cx.Sub0,
            Sub1 = cx.Sub1,
            ColumnFlow = (cv.GridAutoFlow == GridAutoFlowKind.Column) != cx.Swap,
            Dense = cv.GridAutoFlowDense,
        };
        if (cx.LaneAxis >= 0 && !cx.Sub0 && !cx.Sub1)
        {
            PlaceLanesAxis(L, k);
            return;
        }

        _placer.Place(L.Place.AsSpan(cx.FirstItem, n), in p, a0.Names, a1.Names);
        if (_placer.HitLimit)
        {
            GridDiagnostic("grid auto-placement reached its work or size limit; the remaining items are stacked");
        }

        cx.Count0 = cx.Sub0 ? cx.Span0 : _placer.Count0;
        cx.Count1 = cx.Sub1 ? cx.Span1 : _placer.Count1;
        a0.Before = cx.Sub0 ? 0 : _placer.Before0;
        a1.Before = cx.Sub1 ? 0 : _placer.Before1;
        for (int i = 0; i < n; i++)
        {
            int ii = cx.FirstItem + i;
            ref GItem it = ref L.Item[ii];
            ref GridPlaceItem pl = ref L.Place[ii];
            it.Pos0 = pl.Pos0;
            it.Span0 = pl.Span0;
            it.Pos1 = pl.Pos1;
            it.Span1 = pl.Span1;
            if (cx.Sub0 && cx.Dir0 != L.Ctx[cx.Owner0].Dir0)
            {
                // Grid 2 §9: lines of a subgrid with the opposite direction run from the far edge of the span; positions are kept in
                // the order of the tracks they share.
                it.Pos0 = Math.Max(0, cx.Span0 - it.Pos0 - it.Span0);
            }

            if (cx.Sub1 && cx.Dir1 != L.Ctx[cx.Owner1].Dir1)
            {
                it.Pos1 = Math.Max(0, cx.Span1 - it.Pos1 - it.Span1);
            }

            it.O0 = (cx.Sub0 ? cx.Off0 : 0) + it.Pos0;
            it.O1 = (cx.Sub1 ? cx.Off1 : 0) + it.Pos1;
        }
    }

    // Grid 2 §9: a grid item that establishes an independent formatting context (layout or paint containment; size containment does not) cannot
    // share its parent's tracks, so its `subgrid` computes to `none`.
    private static bool IndependentContext(in ComputedValues v) => v.HasLayoutOrPaintContainment || v.IsQueryContainer;

    private static void AutoSubgridSpan(ref GridLine start, ref GridLine end, GridTrackList list)
    {
        if (start.Kind == GridLineKind.Span || end.Kind == GridLineKind.Span || (start.Kind != GridLineKind.Auto && end.Kind != GridLineKind.Auto))
        {
            return;
        }

        int lines = list.HeadNames.Length + (list.HasAutoRepeat ? 0 : list.TailNames.Length);
        int span = Math.Max(1, lines - 1);
        if (start.Kind == GridLineKind.Auto)
        {
            start = new GridLine(GridLineKind.Span, span, null);
        }
        else
        {
            end = new GridLine(GridLineKind.Span, span, null);
        }
    }

    private static int SubgridDepth(GridLevel L, int k)
    {
        int d = 0;
        for (int c = k; c > 0 && d <= MaxSubgridDepth; c = L.Ctx[c].Parent)
        {
            d++;
        }

        return d;
    }

    /// <summary>The axis of a box's own (logical) properties that the level's axis <paramref name="axis"/> is, for a subgrid that may be orthogonal to it.</summary>
    private static int LogicalAxis(in GCtx c, int axis) => c.Swap ? 1 - axis : axis;

    // CSS Writing Modes 4 §3: the physical direction (+1 right or down, -1 left or up) in which a box's inline axis runs.
    private static int InlineSign(FlowFrame frame, bool rtl) => frame switch
    {
        FlowFrame.SidewaysLr => rtl ? 1 : -1,
        _ => rtl ? -1 : 1,
    };

    // The physical direction in which blocks stack: down, to the right for vertical-lr and to the left for vertical-rl.
    private static int BlockSign(FlowFrame frame) => frame == FlowFrame.VerticalRl ? -1 : 1;

    /// <summary>
    /// The physical directions of the two axes of a level as a box's own axes run along them: the level's inline axis is the box's block
    /// axis when the box is orthogonal to it (<paramref name="swap"/>), and the other way round for the level's block axis.
    /// </summary>
    private static void DirectionsOf(in ComputedValues v, FlowFrame levelFrame, bool swap, out sbyte dir0, out sbyte dir1)
    {
        _ = levelFrame;
        bool rtl = v.Direction == DirectionKind.Rtl;
        int inline = InlineSign(v.OwnFrame, rtl), block = BlockSign(v.OwnFrame);
        dir0 = (sbyte)(swap ? block : inline);
        dir1 = (sbyte)(swap ? inline : block);
    }

    /// <summary>
    /// Box Alignment 3 §6 for an item of the context <paramref name="ctx"/>: the self-alignment in the level's axis (<paramref name="levelInline"/>
    /// for axis 0), read from the property of the box's own axis that runs along it.
    /// </summary>
    private AlignKind SelfAlignIn(GridLevel L, int ctx, in ComputedValues v, bool levelInline, out AlignOverflowKind overflow)
    {
        AlignKind a = SelfAlign(in v, in _boxes.Make(L.Ctx[ctx].Box).Values, levelInline != L.Ctx[ctx].Swap, out overflow);
        if (!levelInline && L.Ctx[ctx].LaneAxis < 0 && v.AlignContent is AlignKind.Baseline or AlignKind.LastBaseline
            && (v.Frame == FlowFrame.HorizontalTb) != (v.OwnFrame == FlowFrame.HorizontalTb) && v.Display.Inside is not (InnerDisplay.Flex or InnerDisplay.Grid))
        {
            // Box Alignment 3 section 9.1: the content of a box whose block axis runs across the grid's has no baseline in the grid's block
            // axis to align, so the box itself takes the baseline position: it joins the row's baseline group by its own edge.
            overflow = AlignOverflowKind.Default;
            return v.AlignContent == AlignKind.Baseline ? AlignKind.Baseline : AlignKind.LastBaseline;
        }

        return a;
    }

    private void CreateSubgrids(GridLevel L, int k)
    {
        ref GCtx pc = ref L.Ctx[k];
        int first = pc.FirstItem, n = pc.ItemCount;
        int lastChild = -1;
        for (int i = 0; i < n; i++)
        {
            int ii = first + i;
            Box ib = _boxes.Make(L.Item[ii].Box);
            ref readonly ComputedValues iv = ref ib.Values;
            if (ib.Kind != BoxKind.Container || ib.Context != FormattingContext.Grid || SubgridDepth(L, k) >= MaxSubgridDepth || IndependentContext(in iv))
            {
                continue;
            }

            // Grid 2 §9.1: the subgrid's inline axis runs along the level's block axis when its writing mode is orthogonal to the level's.
            bool swap = pc.LaneAxis < 0 && L.Ctx[0].LaneAxis < 0 && (iv.OwnFrame == FlowFrame.HorizontalTb) != (_boxes.Make(L.Ctx[0].Box).Values.OwnFrame == FlowFrame.HorizontalTb);
            bool s0 = swap ? iv.GridTemplateRows.IsSubgrid : iv.GridTemplateColumns.IsSubgrid, s1 = swap ? iv.GridTemplateColumns.IsSubgrid : iv.GridTemplateRows.IsSubgrid;
            if (pc.LaneAxis >= 0)
            {
                // Grid 3 §3.1: the stacking axis of a grid lanes container has no tracks to share, so a subgrid there is an ordinary auto axis.
                if (pc.LaneAxis == 0)
                {
                    s1 = false;
                }
                else
                {
                    s0 = false;
                }
            }

            if (!s0 && !s1)
            {
                continue;
            }

            int m = L.AddCtx();
            ref GCtx parent = ref L.Ctx[k];
            ref GCtx cx = ref L.Ctx[m];
            cx = default;
            ref GItem it = ref L.Item[ii];
            it.Child = m;
            cx.Box = ib.Index;
            cx.LaneAxis = -1;
            cx.Parent = k;
            cx.FirstChild = -1;
            cx.NextSibling = -1;
            if (lastChild < 0)
            {
                parent.FirstChild = m;
            }
            else
            {
                L.Ctx[lastChild].NextSibling = m;
            }

            lastChild = m;
            cx.Sub0 = s0;
            cx.Sub1 = s1;
            cx.Swap = swap;
            cx.Rtl = swap ? BlockSign(iv.OwnFrame) != InlineSign(_boxes.Make(L.Ctx[0].Box).Values.OwnFrame, false) : iv.Direction == DirectionKind.Rtl;
            DirectionsOf(in iv, _boxes.Make(L.Ctx[0].Box).Values.OwnFrame, swap, out cx.Dir0, out cx.Dir1);
            cx.Owner0 = s0 ? parent.Owner0 : m;
            cx.Owner1 = s1 ? parent.Owner1 : m;
            cx.Off0 = s0 ? it.O0 : 0;
            cx.Off1 = s1 ? it.O1 : 0;
            cx.Span0 = s0 ? it.Span0 : 0;
            cx.Span1 = s1 ? it.Span1 : 0;
            Length gap0 = swap ? iv.RowGap : iv.ColumnGap, gap1 = swap ? iv.ColumnGap : iv.RowGap;
            cx.Gap0 = gap0.Kind == LengthKind.Normal ? double.NaN : ResolveGap(gap0, parent.CW);
            cx.Gap1 = gap1.Kind == LengthKind.Normal ? double.NaN : ResolveGap(gap1, parent.CH);
            cx.Eff0 = s0 ? (double.IsNaN(cx.Gap0) ? parent.Eff0 : cx.Gap0) : ResolveGap(gap0, double.NaN);
            cx.Eff1 = s1 ? (double.IsNaN(cx.Gap1) ? parent.Eff1 : cx.Gap1) : ResolveGap(gap1, double.NaN);
            double basis = parent.CW;
            double ml = MarginPx(iv.MarginLeft, basis), mr = MarginPx(iv.MarginRight, basis);
            // CSS Overflow 3 §3: the scrollbars of a scroll container take room inside its border, like padding.
            double gutL = 0, gutR = 0, gutB = 0;
            if (_sbOn && ScrollbarBits.Applies(in iv))
            {
                ScrollbarBits.GuttersOf(_boxes, ib.Index, in iv, out gutL, out gutR, out gutB);
            }

            cx.GutL = gutL;
            cx.GutR = gutR;
            cx.GutB = gutB;
            cx.BpL = iv.BorderLeftWidth + Pad(iv.PaddingLeft, basis) + gutL;
            cx.BpR = iv.BorderRightWidth + Pad(iv.PaddingRight, basis) + gutR;
            cx.BpT = iv.BorderTopWidth + BlockPad(iv.PaddingTop, basis);
            cx.BpB = iv.BorderBottomWidth + BlockPad(iv.PaddingBottom, basis) + gutB;
            // Start and end here are in the order of the shared tracks, which is the direction of the grid that owns them.
            bool ownerRtl = s0 ? L.Ctx[parent.Owner0].Rtl : cx.Rtl;
            cx.S0 = ownerRtl ? mr + cx.BpR : ml + cx.BpL;
            cx.E0 = ownerRtl ? ml + cx.BpL : mr + cx.BpR;
            cx.S1 = BlockMargin(iv.MarginTop, basis) + cx.BpT;
            cx.E1 = BlockMargin(iv.MarginBottom, basis) + cx.BpB;
            cx.PadL = iv.BorderLeftWidth + Pad(iv.PaddingLeft, basis);
            cx.PadT = iv.BorderTopWidth + BlockPad(iv.PaddingTop, basis);
            cx.CW = double.NaN;
            cx.CH = double.NaN;
            cx.MinCH = 0;
            cx.MaxCH = double.PositiveInfinity;
        }
    }
}
