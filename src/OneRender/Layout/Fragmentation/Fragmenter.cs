using OneRender.Style;
using OneRender.Tree;

namespace OneRender.Layout;

/// <summary>The kind of fragmentainer a slicer fills; it decides which break values force or discourage a break (CSS Fragmentation 3 §3, §4.3).</summary>
internal enum FragmentationKind : byte
{
    /// <summary>Columns of a multi-column container: <c>column</c> forces a break, <c>avoid</c> and <c>avoid-column</c> discourage one.</summary>
    Column,

    /// <summary>Pages: <c>page</c>, <c>left</c>, <c>right</c>, <c>recto</c> and <c>verso</c> force a break, <c>avoid</c> and <c>avoid-page</c> discourage one.</summary>
    Page,
}

/// <summary>The break values that apply at one break point, combined (§4.3: all forced types are honoured).</summary>
[Flags]
internal enum BreakBits : ushort
{
    None = 0,
    ForceColumn = 1,
    ForcePage = 2,
    Avoid = 4,
    AvoidColumn = 8,
    AvoidPage = 16,
    SideLeft = 32,
    SideRight = 64,
    SideRecto = 128,
    SideVerso = 256,

    /// <summary>Set on the forced breaks the fragmenter itself puts at the boundaries of an unfolded flex container; they are not authored breaks.</summary>
    Unfolded = 512,
}

/// <summary>A place where the flow may be cut, in strip coordinates (block offsets from the top of the unfragmented flow).</summary>
internal struct BreakCandidate
{
    /// <summary>Where the content above the break ends (bottom of the earlier box or line).</summary>
    public double Ye;

    /// <summary>Where the content below the break resumes in the next fragmentainer (top of the later box or line); the gap between <see cref="Ye"/> and this is the truncated margin.</summary>
    public double Ys;

    /// <summary>Top border and padding that boxes with <c>box-decoration-break: clone</c> repeat at the start of the next fragmentainer.</summary>
    public double CloneTop;

    /// <summary>Bottom border and padding that cloned boxes add at the end of the fragmentainer before the break.</summary>
    public double CloneBottom;

    public int Seq;

    /// <summary>0: allowed by every rule; 1: breaks the orphans/widows rule only (§4.4 rule 3); 2: breaks an avoid rule (rules 1, 2 or 4).</summary>
    public byte Level;

    public bool Forced;
    public bool IsLine;

    /// <summary>The candidate sits before a float that follows an in-flow sibling; it takes the strictest level of the candidates at the same place.</summary>
    public bool FloatTop;

    /// <summary>For a candidate inside a table row: the row's block size.</summary>
    public double RowH;

    /// <summary>For a line candidate: the lines of its block above the break, the block's fragment, and its orphans (a break must leave that many lines of the block in the fragmentainer it ends).</summary>
    public int LineNo;
    public int Block;
    public int Orphans;
    public BreakBits Bits;
}

/// <summary>What one pass of slicing a row of the flow into fragmentainers produced.</summary>
internal struct SliceResult
{
    public int Count;
    public int MaxLevel;
    public bool Overflow;
    public bool Truncated;
    public double MaxExtent;

    /// <summary>The content height of the last fragmentainer.</summary>
    public double LastExtent;
}

/// <summary>A flow cut into fragmentainers: where each one starts and ends in strip coordinates.</summary>
internal struct RowRecord
{
    public int FkStart;
    public int FkCount;
    public double H;
    public double OutY;
    public int ColBase;

    /// <summary>The block size of the columns of a wrapped container's last row when they were balanced inside the column height; NaN otherwise.</summary>
    public double LastH;

    /// <summary>The block size of the first row of a wrapped container's row group that starts inside a grid row (after a spanner); NaN or 0 when it is a whole column height.</summary>
    public double FirstH;

    /// <summary>The block size left in the container for a row that holds no in-flow content (NaN when it does or the container's height is not definite); positioned boxes that reach on are cut into columns this tall.</summary>
    public double Room;

    /// <summary>The strip offset where such a row's columns start.</summary>
    public double RoomStart;
}

internal struct SpannerRecord
{
    public int Frag;
    public double Top;
    public double Bottom;
    public double OutY;
}

internal struct PlanRecord
{
    /// <summary>The container's block size, or its column height, is definite: only then do in-flow boxes that overflow a fixed-height parent continue in further columns.</summary>
    public bool DefiniteH;

    public int Frag;
    public double ContentLeft;
    public double ContentTop;
    public double ColW;
    public double Stride;
    public double ContentW;
    public bool Rtl;
    public int RowStart;
    public int RowCount;
    public int SpanStart;
    public int SpanCount;
    public double OutH;
    public int Columns;

    /// <summary>The most columns any one row of the container has (rows are separated by <c>column-span: all</c> boxes).</summary>
    public int MaxRowColumns;

    /// <summary>The container balances its columns (<c>column-fill: balance</c>); absolutely positioned content then adds no columns.</summary>
    public bool Balanced;

    /// <summary>Columns beyond <see cref="PerRow"/> make further rows below (Multicol 2 <c>column-wrap</c>).</summary>
    public bool Wrap;

    /// <summary>Columns in one row when <see cref="Wrap"/> is set.</summary>
    public int PerRow;

    /// <summary>The gap between rows of columns when <see cref="Wrap"/> is set.</summary>
    public double RowGap;

    /// <summary>The columns were planned as rows that follow the outer container's columns (see <see cref="PlanInput.Nested"/>); the row heights below apply.</summary>
    public bool Nested;

    /// <summary>The container starts the next outer column: a forced break precedes it, so its first row is as tall as the outer columns.</summary>
    public bool PushBefore;

    /// <summary>The container has a definite height: content past it overflows sideways instead of making rows.</summary>
    public bool Definite;

    /// <summary>Room the container leaves empty at its top because its columns start in the next outer column.</summary>
    public double Lead;

    public double FirstH;
    public double RestH;

    /// <summary>The block size of the columns in the last row that holds content.</summary>
    public double LastH;

    /// <summary>The rows of columns that hold content, and all the rows the container's height makes (more when the height is definite).</summary>
    public int ContentRows;
    public int SubRows;
}

/// <summary>
/// Block fragmentation (CSS Fragmentation 3) over a laid-out flow. The flow is first laid out as one tall strip at the
/// fragmentainers' inline size; this class finds the break points in it (§4.1), chooses breaks by the rules of §4.3 to §4.5,
/// and then rewrites the fragment tree into one fragment per fragmentainer, splitting the boxes that cross a break. Multi-column
/// layout uses it with column fragmentainers; paged media can use it with page fragmentainers of any sizes.
/// </summary>
internal sealed partial class Fragmenter
{
    internal const double Eps = 0.001;
    internal const int MaxFragmentainers = 100_000;
    internal const int MaxPieces = 4_000_000;

    // The fragments that copies of fixed boxes may add over a whole document: RepeatedFragments, plus RepeatedFragmentsPerPage for
    // each page on which content of the document's own starts, and never more than MaxRepeatedFragments. Pages that only an empty
    // tall box makes earn nothing, so a few bytes cannot buy copies; a long report earns as many as its headers need.
    internal const int RepeatedFragments = 200_000;
    internal const int RepeatedFragmentsPerPage = 4_000;
    internal const int MaxRepeatedFragments = 2_000_000;

    // What each copy counts beyond its fragments: a fixed box is painted as a layer of its own, so thousands of tiny ones cost
    // several times their fragments.
    internal const int RepeatedBoxCost = 5;

    private FragmentTree _t = null!;
    private BoxTree _boxes = null!;
    private int _viewportSource;
    private bool _noWidows;
    private FragmentationKind _kind;

    // CSS Overflow 3 section 3.3: the box whose overflow went to the viewport behaves as if it were visible, so it neither is a scroll
    // container nor hides what spills past it.
    private void UseBoxes(BoxTree boxes)
    {
        _boxes = boxes;
        ViewportOverflow.Resolve(boxes, out _, out _, out _viewportSource);
    }

    private bool ScrollContainer(Box b) => b.Values.IsScrollContainer && b.Index != _viewportSource;

    // CSS Break 3 section 4.1: a scroll container may be kept whole. On pages one that only hides what overflows it, and grows with
    // its content, is cut like any block, as shipping browsers print it; in columns they keep it whole.
    private bool KeptWholeScroller(Box b)
    {
        if (!ScrollContainer(b))
        {
            return false;
        }

        ref readonly ComputedValues v = ref b.Values;
        return _kind != FragmentationKind.Page || v.OverflowX is OverflowKind.Scroll or OverflowKind.Auto || v.OverflowY is OverflowKind.Scroll or OverflowKind.Auto
            || v.Height.Kind != LengthKind.Auto || v.MaxHeight.Kind != LengthKind.None;
    }

    private bool ClipsBlockOverflow(Box b) => b.Index == _viewportSource ? b.Values.ClipsDescendantPaint : b.Values.ClipsBlockOverflow;

    private bool Monolithic(Box b)
    {
        // §4.1: replaced content and scroll containers have no break points inside; flex, grid and table containers and nested
        // multi-column containers are treated the same until they learn to fragment.
        if (b.Kind != BoxKind.Container)
        {
            return true;
        }

        // Writing Modes 4 section 7.3: a box whose writing mode is orthogonal to its parent's lays its lines out across the fragmentainer
        // and has no break points along it, so it stays whole.
        if (b.Values.IsFlowRoot && (b.Values.Frame == FlowFrame.HorizontalTb) != (b.Values.OwnFrame == FlowFrame.HorizontalTb))
        {
            return true;
        }

        // CSS Break 4 §4.1 / Containment 2: a box with size containment is monolithic.
        if (b.Values.HasSizeContainment)
        {
            return true;
        }

        // §4.1: rows of a table row group are block-level siblings for breaking, so a table and its row groups fragment between
        // rows. A row stays whole (its cells are not split), so a row taller than a fragmentainer overflows it.
        // A header or footer group that avoids breaks inside, as thead and tfoot do in print, stays whole: a break inside it would
        // leave a table page with half a header, and the group is the thing a break repeats (CSS 2 §17.5.2.2). One that does not
        // avoid them breaks between its rows like a row group.
        if (b.Context is FormattingContext.TableHeaderGroup or FormattingContext.TableFooterGroup && AvoidInside(b.Values.BreakInside)
            && FitsAPage(_t.BorderBoxOf(_t.FragmentOf(b).Index).Height))
        {
            return true;
        }

        // CSS Tables 3 §17: a row taller than the fragmentainer breaks inside its cells, which fragment side by side. The walk offers
        // the places inside a row only as a last resort (see Walk.RowUp), so rows still move whole when they fit on the next page.
        if (b.Context is FormattingContext.Table or FormattingContext.TableRowGroup or FormattingContext.TableHeaderGroup or FormattingContext.TableFooterGroup
            or FormattingContext.TableRow or FormattingContext.TableCell or FormattingContext.TableColumn or FormattingContext.TableColumnGroup)
        {
            return ScrollContainer(b) || b.Values.IsMulticol;
        }

        // CSS Flexbox 1 §12: a flex container fragments between its flex lines, and the items fragment inside. Items of one line sit
        // side by side, so the walk only offers a break where no item spans it (see Visit); the strip cut then splits each item that
        // crosses the break, which is what each item's own fragmentation would do for items that start together.
        if (b.Context is FormattingContext.Flex or FormattingContext.Grid)
        {
            return ScrollContainer(b) || b.Values.IsMulticol;
        }

        // A table caption is a block container: its lines and children break like a block's (CSS Tables 3 §17).
        if (b.Context is not (FormattingContext.Block or FormattingContext.FlowRoot or FormattingContext.TableCaption))
        {
            return true;
        }

        ref readonly ComputedValues v = ref b.Values;
        return KeptWholeScroller(b) || v.IsMulticol;
    }

    // A box with size containment and nothing in it is monolithic but its (empty) box can still be cut where it overflows the
    // fragmentainer ("monolithic overflow", CSS Break 4 §4.1): it is walked like an empty box, with a filler that is only used when
    // the box is taller than a fragmentainer. Everything else that is monolithic stays whole.
    private bool IsMono(int frag, Box b) =>
        Monolithic(b) && !IsNested(frag) && !IsSpanNested(frag) && !(b.Kind == BoxKind.Container && b.Values.HasSizeContainment && !ScrollContainer(b) && !b.Values.IsMulticol
            && (b.Context is FormattingContext.Block or FormattingContext.FlowRoot or FormattingContext.Flex or FormattingContext.Grid) && _t.FirstChildOf(frag) < 0);

    private static BreakBits Map(BreakKind k) => k switch
    {
        BreakKind.Avoid => BreakBits.Avoid,
        BreakKind.AvoidPage => BreakBits.AvoidPage,
        BreakKind.AvoidColumn => BreakBits.AvoidColumn,
        BreakKind.Page => BreakBits.ForcePage,
        BreakKind.Left => BreakBits.ForcePage | BreakBits.SideLeft,
        BreakKind.Right => BreakBits.ForcePage | BreakBits.SideRight,
        BreakKind.Recto => BreakBits.ForcePage | BreakBits.SideRecto,
        BreakKind.Verso => BreakBits.ForcePage | BreakBits.SideVerso,
        BreakKind.Column => BreakBits.ForceColumn,
        _ => BreakBits.None,
    };

    private BreakBits ForcedMask => _kind == FragmentationKind.Column ? BreakBits.ForceColumn : BreakBits.ForcePage;

    private BreakBits AvoidMask => BreakBits.Avoid | (_kind == FragmentationKind.Column ? BreakBits.AvoidColumn : BreakBits.AvoidPage);

    private bool AvoidInside(BreakInsideKind k) =>
        k == BreakInsideKind.Avoid || (_kind == FragmentationKind.Column ? k == BreakInsideKind.AvoidColumn : k == BreakInsideKind.AvoidPage);

    private static T[] Grown<T>(T[] a, int needed)
    {
        if (a.Length >= needed)
        {
            return a;
        }

        Array.Resize(ref a, Math.Max(needed, Math.Max(16, a.Length * 2)));
        return a;
    }
}
