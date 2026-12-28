using OneRender.Painting;
using OneRender.Layout;
using OneRender.Style;
using OneRender.Tree;
using RecursiveAI.OneHtml;

namespace OneRender.Interaction;

/// <summary>What a hit test found at a point.</summary>
public readonly struct HitResult
{
    private readonly Node _svgTarget;

    /// <summary>The <c>cursor</c> declared for the SVG shape that was hit, or null.</summary>
    internal string? SvgCursor { get; }

    internal bool SvgIsText { get; }

    internal HitResult(StyledNode element, Fragment fragment, double localX, double localY, StyledNode textNode, int textOffset, Node svgTarget = default, string? svgCursor = null, bool svgIsText = false)
    {
        _svgTarget = svgTarget;
        SvgCursor = svgCursor;
        SvgIsText = svgIsText;
        Element = element;
        Fragment = fragment;
        LocalX = localX;
        LocalY = localY;
        TextNode = textNode;
        TextOffset = textOffset;
    }

    /// <summary>The element that is the target: the element of the box hit, or the parent element when the point is on text, a marker or generated content.</summary>
    public StyledNode Element { get; }

    /// <summary>The fragment that was hit: a box fragment, or a text fragment.</summary>
    public Fragment Fragment { get; }

    /// <summary>The point in the fragment's border-box space: after undoing scroll offsets and transforms of the fragment and its ancestors, relative to the fragment's top-left corner.</summary>
    public double LocalX { get; }

    /// <summary>See <see cref="LocalX"/>.</summary>
    public double LocalY { get; }

    /// <summary>The text node under the point, or the null handle when the hit is not on text.</summary>
    public StyledNode TextNode { get; }

    /// <summary>
    /// When the hit is on text: the UTF-16 offset into <see cref="TextNode"/>'s text where a caret placed at the point would sit
    /// (the nearer cluster edge); -1 otherwise.
    /// </summary>
    public int TextOffset { get; }

    /// <summary>True when the point is on a run of text.</summary>
    public bool IsText => TextOffset >= 0;

    /// <summary>
    /// The OneHtml element that is the target: the element behind <see cref="Element"/>, or, when the point is on a shape of an inline
    /// <c>&lt;svg&gt;</c>, that shape (SVG 2 §15.6; for content drawn by a <c>use</c> element, the <c>use</c> element). The null node for a node built in C#.
    /// </summary>
    public Node Node
    {
        get
        {
            if (!_svgTarget.IsNull)
            {
                return _svgTarget;
            }

            if (Element.IsNull)
            {
                return default;
            }

            Document? doc = Element.Tree!.SourceDocument;
            int src = Element.SourceIndex;

            // A part the engine adds to a control (the file button, the date fields, a popup entry) has no node of its own: events go to the control.
            for (StyledNode part = Element.Parent; src < 0 && !part.IsNull; part = part.Parent)
            {
                src = part.SourceIndex;
            }

            return doc is null || src < 0 ? default : doc.GetNode(src);
        }
    }
}

/// <summary>
/// Finds what is under a point, in CSS 2.2 Appendix E paint order, and maps between layout space and viewport space. It reads the
/// fragment tree, the box styles and the host's <see cref="ScrollState"/>; it never changes them.
/// </summary>
/// <remarks>
/// <para>
/// Fragments are put in the same stacking contexts and phases as the painter puts them (negative z-index, blocks, floats, inline
/// content, positioned with z-index auto or 0, positive z-index), and the point is tried against them in the reverse of paint
/// order, so the first fragment hit is the topmost. Tests honour <c>visibility</c>, <c>pointer-events</c>, rounded border edges,
/// overflow clips (with their radii), scroll offsets and 2D transforms, including those of ancestors. A box that is out of its
/// containing block's clip because it is positioned is clipped by that block and not by the ancestors in between (CSS Overflow 3 §3).
/// </para>
/// <para>
/// The tree is indexed once by <see cref="Rebuild"/>; queries allocate nothing and use explicit stacks, never recursion over tree
/// depth. At most <see cref="MaxEffectChain"/> clipping, scrolling or transformed ancestors are applied to one fragment; a fragment
/// under more is not hit. Not thread-safe.
/// </para>
/// <para>
/// Coordinates are viewport (client) coordinates: the scroll offset of the viewport is applied inside.
/// </para>
/// </remarks>
public sealed partial class HitTester
{
    /// <summary>The most clipping, scrolling or transformed ancestors applied to one fragment. 1,024.</summary>
    public const int MaxEffectChain = 1024;

    private const int PhaseNegative = 0;
    private const int PhaseBlocks = 1;
    private const int PhaseFloats = 2;
    private const int PhaseInlines = 3;
    private const int PhaseZero = 4;
    private const int PhasePositive = 5;
    private const int PhaseCount = 6;

    private const ushort FlagAtomic = 1;
    private const ushort FlagStacking = 2;
    private const ushort FlagClips = 4;
    private const ushort FlagText = 8;
    private const ushort FlagScroller = 16;
    private const ushort FlagScrollable = 32;
    private const ushort FlagTransform = 64;
    private const ushort FlagFixed = 128;
    private const ushort FlagSticky = 256;
    private const ushort FlagClipPath = 512;
    private const ushort FlagSnap = 1024;
    private const ushort FlagAnchorShift = 2048;

    // The entry's area cannot be bounded; it is always tried.
    private const ushort FlagUnbounded = 4096;

    // The entry is bounded in another space than its list's: a query maps the point into that space before it compares.
    private const ushort FlagForeign = 8192;

    // The unit lists, itself or through a unit below it, something its clip and scrolling do not apply to (a positioned box whose containing
    // block is further out): nothing around it may take its box for the area of what it lists.
    private const ushort FlagLeaks = 16384;

    // Effects of a box's own that move the point before it reaches the box. A clip-path only leaves points out.
    private const ushort FlagMoves = FlagTransform | FlagSticky | FlagAnchorShift;

    // Lists at least this long get a bounding tree; shorter ones are scanned.
    private const int TreeThreshold = 32;
    private const int LeafSize = 8;
    private const double BoundSlack = 1e-3;

    private readonly FragmentTree _tree;
    private readonly BoxTree _boxes;
    private readonly ScrollState? _scroll;
    private double _vw;
    private double _vh;

    private int _built = -1;
    private int _builtVersion = -1;
    private ushort[] _flags = new ushort[64];
    private int[] _owner = new int[64];
    private int[] _context = new int[64];
    private int[] _containing = new int[64];
    private int[] _effectParent = new int[64];
    private double[] _absX = new double[64];
    private double[] _absY = new double[64];
    // Each unit's paint lists, one per phase, as runs of one array: slot = unit * PhaseCount + phase covers _items[_slotStart[slot] .. _slotStart[slot + 1]).
    private int[] _slotStart = new int[(64 * PhaseCount) + 1];
    private int[] _slotTree = new int[64 * PhaseCount];
    private int[] _items = new int[64];
    private int[] _pairSlot = new int[64];
    private int[] _pairFrag = new int[64];
    private int _pairCount;
    private int[] _listOwner = new int[64];
    private int[] _order = new int[64];
    private int _orderCount;

    // Where each entry can be hit, in the layout space of the unit that lists it, or in its own when that differs (FlagForeign, see BoundOf);
    // empty for unbounded entries.
    private double[] _bx0 = new double[64];
    private double[] _by0 = new double[64];
    private double[] _bx1 = new double[64];
    private double[] _by1 = new double[64];

    // Bounding trees of the long lists: heap-ordered nodes of four doubles each, leaves holding LeafSize entries.
    private double[] _tb = Array.Empty<double>();
    private int _treeUsed;
    private int[] _bigBase = new int[8];
    private int[] _bigLeaves = new int[8];
    private int[] _bigInfStart = new int[8];
    private int[] _bigInfCount = new int[8];
    private int _bigCount;
    private int[] _infPos = new int[64];
    private int _infUsed;
    private ScrollRange[] _range = new ScrollRange[64];
    private long[] _sortKeys = new long[64];
    private readonly ClipEscapes _escapes = new();
    private readonly OutOfFlowOrder _outOfFlowOrder = new();
    private int[] _sortFrags = new int[64];
    private int _sortCount;
    private int _vpSource = -1;
    private ScrollRange _vpRange;

    // Traversal stack of units (stacking contexts and other atomic fragments).
    private int[] _unit = new int[32];
    private int[] _unitPhase = new int[32];
    private int[] _unitCur = new int[32];
    private double[] _unitQx = new double[32];
    private double[] _unitQy = new double[32];
    private bool[] _unitQv = new bool[32];

    private int[] _chain = new int[8]; // these five are grown together by GrowChain
    private double[] _chainDx = new double[8];
    private double[] _chainDy = new double[8];
    private double[] _chainStuckX = new double[8]; // what the sticky boxes from each link outward have moved it
    private double[] _chainStuckY = new double[8];
    private readonly HitResult[] _one = new HitResult[1];

    // The transforms of the chain being mapped through, so that each is worked out once for a rectangle's four corners.
    private bool[] _chainMoves = new bool[8];
    private System.Numerics.Matrix4x4[] _chainMatrix = new System.Numerics.Matrix4x4[8];

    // Transforms already worked out, while a caller that changes nothing asks about many boxes.
    private readonly Dictionary<int, (bool Has, System.Numerics.Matrix4x4 Matrix)> _transforms = [];
    private bool _remembering;

    internal void RememberTransforms(bool on)
    {
        _remembering = on;
        _transforms.Clear();
    }

    // The query's point in the spaces of foreign entries, each mapped once per query: slot 2a is the space inside the effect a, slot 2f+1 the
    // space of the box f behind its own transform or shift. Nothing is kept between queries, so scrolling and animating cost nothing here.
    private int[] _mapStamp = [];
    private bool[] _mapOk = [];
    private double[] _mapX = [];
    private double[] _mapY = [];
    private int _query;
    private double _queryX, _queryY;

    // Tests and measurements: fragments examined by queries, and a switch that visits every listed entry as the walk did before the index.
    internal long TestedFragments;
    internal bool DisableIndex;

    internal int UnboundedEntries
    {
        get
        {
            EnsureBuilt();
            EnsureIndex();
            int n = 0;
            for (int i = 0; i < _built; i++)
            {
                if ((_flags[i] & FlagUnbounded) != 0)
                {
                    n++;
                }
            }

            return n;
        }
    }

    /// <summary>Creates a hit tester for a laid-out tree.</summary>
    /// <param name="tree">The fragment tree. Call <see cref="Rebuild"/> again after layout changes it.</param>
    /// <param name="scroll">The host's scroll positions; null means everything is at scroll position zero.</param>
    /// <param name="viewportWidth">The viewport width in CSS px; 0 or less means unknown, which turns off the viewport bounds and viewport scrolling.</param>
    /// <param name="viewportHeight">The viewport height in CSS px.</param>
    /// <exception cref="ArgumentNullException"><paramref name="tree"/> is null.</exception>
    public HitTester(FragmentTree tree, ScrollState? scroll = null, double viewportWidth = 0, double viewportHeight = 0)
    {
        ArgumentNullException.ThrowIfNull(tree);
        _tree = tree;
        _boxes = tree.Boxes;
        _scroll = scroll;
        _vw = viewportWidth;
        _vh = viewportHeight;
    }

    /// <summary>The fragment tree this tester reads.</summary>
    public FragmentTree Tree => _tree;

    /// <summary>The viewport width given at creation, or after the page it serves was resized.</summary>
    public double ViewportWidth => _vw;

    /// <summary>The viewport height given at creation, or after the page it serves was resized.</summary>
    public double ViewportHeight => _vh;

    // The viewport changed size; the next Rebuild computes the viewport's scroll range for it.
    internal void SetViewport(double width, double height)
    {
        _vw = width;
        _vh = height;
    }

    /// <summary>
    /// Brings the index up to date after a change that was laid out on one box alone (an edit, an animation tick): when the last layout rewrote one subtree in place and the index was
    /// current before it, only that subtree's positions and scroll ranges are read again; otherwise the next query reads what it needs.
    /// </summary>
    /// <summary>How many times <see cref="RebuildAfterSplice"/> brought the index up to date by refreshing one subtree (a diagnostic for tests).</summary>
    internal int RefreshedInPlace { get; private set; }

    /// <summary>Why the last <see cref="RebuildAfterSplice"/> indexed in full (bits: no fragments, the last layout was not of one box, the index was not current before it; 8 when the refresh itself gave up) (a diagnostic for tests).</summary>
    internal int LastRefreshWhy { get; private set; }

    internal void RebuildAfterSplice()
    {
        int n = _tree.Count;
        LastRefreshWhy = (n > 0 ? 0 : 1) + (_tree.SpliceVersion == _tree.Version ? 0 : 2) + (_builtVersion == _tree.Version - 1 ? 0 : 4);
        if (n > 0 && !_indexPending && _tree.SpliceVersion == _tree.Version && _builtVersion == _tree.Version - 1)
        {
            bool done = _tree.ShiftVersion == _tree.Version ? ShiftEnabled && RefreshShifted(_tree.SpliceRoot)
                : _tree.ReshapeVersion == _tree.Version ? RefreshReshaped(_tree.SpliceRoot) : n == _built && RefreshBelow(_tree.SpliceRoot);
            if (done)
            {
                _builtVersion = _tree.Version;
                RefreshedInPlace++;
                return;
            }

            if (LastRefreshWhy < 100000)
            {
                LastRefreshWhy = 8;
            }
        }

        Invalidate();
    }

    /// <summary>Tests and timings turn the in-place refresh after a shift off to measure the full rebuild.</summary>
    internal static bool ShiftEnabled = true;

    // The viewport's scroll range follows the document's extent, which a shift changes. The index only needs the range to say the same about whether
    // the viewport scrolls (that decides which entries are scrollable); a shift takes the new range.
    private bool ViewportStays(bool shifted)
    {
        ViewportOverflow.Resolve(_boxes, out _, out _, out int source);
        if (source != _vpSource)
        {
            return false;
        }

        ScrollRange range = ScrollState.GetViewportRange(_tree, _vw, _vh);
        if (shifted)
        {
            return range.CanScroll == _vpRange.CanScroll;
        }

        return range.Equals(_vpRange);
    }

    private int[] _moved = new int[64];
    private int _movedCount;

    // The last layout gave a box another outer size: the siblings after it (with everything below them) moved along the block axis and the boxes above it
    // took the new size. The box itself is refreshed as after any splice; the moved subtrees are read again for their positions and bounds (no entry changes list
    // or place); the boxes above are bounded again from the top of the change to the root. False, with the index to be built in full, when anything else changed.
    private bool RefreshFail([System.Runtime.CompilerServices.CallerLineNumber] int line = 0)
    {
        LastRefreshWhy = 100000 + line;
        return false;
    }

    private bool RefreshShifted(int root)
    {
        int count = _tree.Count;
        bool reshaped = _tree.ReshapeVersion == _tree.Version;
        if (_built <= 0 || (uint)root >= (uint)_built || (!reshaped && count != _built))
        {
            return RefreshFail();
        }

        bool done = reshaped ? RefreshReshaped(root, shifted: true) : RefreshBelow(root, shifted: true);
        if (!done)
        {
            return false;
        }

        if (_scroll is not null)
        {
            _vpRange = ScrollState.GetViewportRange(_tree, _vw, _vh);
        }

        // The moved subtrees in pre-order.
        _movedCount = 0;
        for (int r = 0; r < _tree.ShiftRunCount; r++)
        {
            for (int s = _tree.ShiftRunFirst(r); s >= 0; s = _tree.NextSiblingOf(s))
            {
                int i = s;
                while (i >= 0)
                {
                    if ((uint)i >= (uint)_built)
                    {
                        return RefreshFail();
                    }

                    if (_movedCount == _moved.Length)
                    {
                        Array.Resize(ref _moved, _movedCount * 2);
                    }

                    _moved[_movedCount++] = i;
                    int parent = _tree.ParentOf(i);
                    Rect bb = _tree.BorderBoxOf(i);
                    _absX[i] = _absX[parent] + bb.X;
                    _absY[i] = _absY[parent] + bb.Y;
                    int c = _tree.FirstChildOf(i);
                    if (c >= 0)
                    {
                        i = c;
                        continue;
                    }

                    while (true)
                    {
                        if (i == s)
                        {
                            i = -1;
                            break;
                        }

                        int next = _tree.NextSiblingOf(i);
                        if (next >= 0)
                        {
                            i = next;
                            break;
                        }

                        i = _tree.ParentOf(i);
                    }
                }
            }
        }

        // Entries first (children before parents), then the trees over the lists of the units among them. Scroll ranges of what moved are relative to the box and stand.
        for (int k = _movedCount - 1; k >= 0; k--)
        {
            int f = _moved[k];
            if (_listOwner[f] >= 0)
            {
                BoundOf(f);
            }
        }

        for (int k = 0; k < _movedCount; k++)
        {
            int u = _moved[k];
            if ((_flags[u] & FlagAtomic) == 0)
            {
                continue;
            }

            for (int phase = 0; phase < PhaseCount; phase++)
            {
                int slot = (u * PhaseCount) + phase;
                if (_slotTree[slot] >= 0 && !BuildTree(slot, inPlace: true))
                {
                    return RefreshFail();
                }
            }
        }

        return RefreshChain(root);
    }

    private bool IsAncestor(int ancestor, int of)
    {
        for (int a = _tree.ParentOf(of); a >= 0; a = _tree.ParentOf(a))
        {
            if (a == ancestor)
            {
                return true;
            }
        }

        return false;
    }

    // From the changed box up to the root: scroll ranges follow the new size, the lists' trees take the new bounds, and the box's own bound (its list's
    // union for a unit) follows.
    private bool RefreshChain(int root)
    {
        for (int a = _tree.ParentOf(root); a >= 0; a = _tree.ParentOf(a))
        {
            if ((_flags[a] & FlagScroller) != 0)
            {
                ref readonly ComputedValues av = ref _boxes.Make(_tree.BoxOf(a)).Values;
                ScrollRange ar = ScrollRange.Of(_tree, a, in av);
                _range[a] = ar;
                if (_scroll is not null && ar.CanScroll != ((_flags[a] & FlagScrollable) != 0))
                {
                    return RefreshFail();
                }
            }

            if ((_flags[a] & FlagAtomic) != 0)
            {
                for (int phase = 0; phase < PhaseCount; phase++)
                {
                    int slot = (a * PhaseCount) + phase;
                    if (_slotTree[slot] >= 0 && !BuildTree(slot, inPlace: true))
                    {
                        return RefreshFail();
                    }
                }
            }

            if (_listOwner[a] >= 0)
            {
                BoundOf(a);
            }
        }

        return true;
    }

    // The unit root (a field, a text area, a scroller) came out with other fragments below it than it had. Nothing below it is a unit of its own, so
    // everything it lists is the list of its slots: they are made again from its new subtree, and the entries of the slots after them move over by the
    // difference. False, with the index to be built in full, when anything below the unit is more than a box, a line or text.
    private bool RefreshReshaped(int root, bool shifted = false)
    {
        int count = _tree.Count;
        if (_built <= 0 || (uint)root >= (uint)_built || (_flags[root] & FlagAtomic) == 0 || count > _flags.Length || _treeUsed > _treeUsedAtBuild + 4096 || _infUsed > _infUsedAtBuild + 4096)
        {
            return RefreshFail();
        }

        if (_scroll is not null && !ViewportStays(shifted))
        {
            return RefreshFail();
        }

        // What the removed fragments were: plain, or the index is built in full.
        for (int k = 0; k < _tree.DeadCount; k++)
        {
            int dead = _tree.DeadAt(k);
            if (dead < _built && (_flags[dead] & ~FlagText) != 0)
            {
                return RefreshFail();
            }
        }

        int sortBefore = _sortCount;
        _pairCount = 0;
        if (_pairSlot.Length < count)
        {
            return RefreshFail();
        }

        // The new subtree in tree order, visited as the full build visits it.
        int i = _tree.FirstChildOf(root);
        while (i >= 0)
        {
            if (i < _built && (_flags[i] & ~FlagText) != 0)
            {
                return RefreshFail();
            }

            Visit(i);
            if ((_flags[i] & ~FlagText) != 0 || _sortCount != sortBefore || _containing[i] != _tree.ParentOf(i))
            {
                return RefreshFail();
            }

            int c = _tree.FirstChildOf(i);
            if (c >= 0)
            {
                i = c;
                continue;
            }

            while (true)
            {
                int next = _tree.NextSiblingOf(i);
                if (next >= 0)
                {
                    i = next;
                    break;
                }

                i = _tree.ParentOf(i);
                if (i == root || i < 0)
                {
                    i = -1;
                    break;
                }
            }
        }

        int first = root * PhaseCount;
        int[] perPhase = _reshapeCounts;
        Array.Clear(perPhase);
        for (int p = 0; p < _pairCount; p++)
        {
            int slot = _pairSlot[p];
            if (slot < first || slot >= first + PhaseCount)
            {
                return RefreshFail();
            }

            perPhase[slot - first]++;
        }

        int oldBuiltSlots = _built * PhaseCount;
        int total = _slotStart[oldBuiltSlots];
        int s0 = _slotStart[first], s1 = _slotStart[first + PhaseCount];
        int m = _pairCount;
        int delta = m - (s1 - s0);
        if (total + delta > _items.Length)
        {
            return RefreshFail();
        }

        if (delta != 0)
        {
            Array.Copy(_items, s1, _items, s0 + m, total - s1);
        }

        int at = s0;
        for (int phase = 0; phase < PhaseCount; phase++)
        {
            _slotStart[first + phase] = at;
            at += perPhase[phase];
        }

        // Entries go in tree order within a phase, as the full build lays them out.
        Array.Clear(_reshapeFill);
        for (int p = 0; p < _pairCount; p++)
        {
            int phase = _pairSlot[p] - first;
            _items[_slotStart[first + phase] + _reshapeFill[phase]++] = _pairFrag[p];
        }

        if (delta != 0)
        {
            for (int s = first + PhaseCount; s <= oldBuiltSlots; s++)
            {
                _slotStart[s] += delta;
            }
        }

        // Slots of fragments the tree has beyond what was indexed are empty.
        int newSlots = count * PhaseCount;
        if (newSlots > oldBuiltSlots)
        {
            int end = total + delta;
            for (int s = oldBuiltSlots + 1; s <= newSlots; s++)
            {
                _slotStart[s] = end;
            }

            Array.Fill(_slotTree, -1, oldBuiltSlots, newSlots - oldBuiltSlots);
            _built = count;
        }

        for (int k = 0; k < _tree.DeadCount; k++)
        {
            int dead = _tree.DeadAt(k);
            if (dead < _built)
            {
                _flags[dead] = 0;
                _listOwner[dead] = -1;
            }
        }

        if ((_flags[root] & FlagScroller) != 0)
        {
            ref readonly ComputedValues rv = ref _boxes.Make(_tree.BoxOf(root)).Values;
            ScrollRange rr = ScrollRange.Of(_tree, root, in rv);
            _range[root] = rr;
            if (_scroll is not null && rr.CanScroll != ((_flags[root] & FlagScrollable) != 0))
            {
                return RefreshFail();
            }
        }

        return RefreshBounds(root, reshaped: true, shifted);
    }

    private readonly int[] _reshapeCounts = new int[PhaseCount];
    private readonly int[] _reshapeFill = new int[PhaseCount];
    private int _treeUsedAtBuild;
    private int _infUsedAtBuild;

    // The fragments below root keep their kinds, boxes and places in the lists; their positions, text and scroll ranges are read again.
    // False when something an entry depends on changed.
    private bool RefreshBelow(int root, bool shifted = false)
    {
        if ((uint)root >= (uint)_built)
        {
            return RefreshFail();
        }

        if (_scroll is not null && !ViewportStays(shifted))
        {
            return RefreshFail();
        }

        int i = _tree.FirstChildOf(root);
        while (i >= 0)
        {
            int parent = _tree.ParentOf(i);
            Rect bb = _tree.BorderBoxOf(i);
            _absX[i] = _absX[parent] + bb.X;
            _absY[i] = _absY[parent] + bb.Y;
            if ((FragmentKind)_tree.KindOf(i) == FragmentKind.Text)
            {
                if (_tree.GlyphRunOf(i).IsValid != ((_flags[i] & FlagText) != 0))
                {
                    return RefreshFail();
                }
            }
            else if ((_flags[i] & FlagScroller) != 0)
            {
                ref readonly ComputedValues v = ref _boxes.Make(_tree.BoxOf(i)).Values;
                ScrollRange r = ScrollRange.Of(_tree, i, in v);
                _range[i] = r;
                if (_scroll is not null && r.CanScroll != ((_flags[i] & FlagScrollable) != 0))
                {
                    return RefreshFail();
                }
            }

            int c = _tree.FirstChildOf(i);
            if (c >= 0)
            {
                i = c;
                continue;
            }

            while (true)
            {
                int next = _tree.NextSiblingOf(i);
                if (next >= 0)
                {
                    i = next;
                    break;
                }

                i = _tree.ParentOf(i);
                if (i == root || i < 0)
                {
                    i = -1;
                    break;
                }
            }
        }

        // The root's own scroll range follows its overflow (a textarea whose text grew).
        if ((_flags[root] & FlagScroller) != 0)
        {
            ref readonly ComputedValues rv = ref _boxes.Make(_tree.BoxOf(root)).Values;
            ScrollRange rr = ScrollRange.Of(_tree, root, in rv);
            _range[root] = rr;
            if (_scroll is not null && rr.CanScroll != ((_flags[root] & FlagScrollable) != 0))
            {
                return RefreshFail();
            }
        }

        return RefreshBounds(root, reshaped: false, shifted);
    }

    // The bounds of what the list entries below root cover follow the new positions: entries first (children before parents), then the trees
    // over the lists below root, then root's own bound. When that one differs from before, the lists above it would need new bounds as well
    // (a walk over their whole length), so the caller indexes the page in full.
    private bool RefreshBounds(int root, bool reshaped, bool shifted = false)
    {
        int sp = 0;
        _refreshStack ??= new int[64];
        _refreshStack[sp++] = root;
        // Pre-order into a list, then bound it backwards.
        var order = _refreshOrder ??= new List<int>();
        order.Clear();
        while (sp > 0)
        {
            int f = _refreshStack[--sp];
            order.Add(f);
            for (int c = _tree.FirstChildOf(f); c >= 0; c = _tree.NextSiblingOf(c))
            {
                if (sp == _refreshStack.Length)
                {
                    Array.Resize(ref _refreshStack, sp * 2);
                }

                _refreshStack[sp++] = c;
            }
        }

        double ox0 = _bx0[root], oy0 = _by0[root], ox1 = _bx1[root], oy1 = _by1[root];
        ushort oldFlags = _flags[root];
        bool outside = false;
        for (int k = order.Count - 1; k >= 0; k--)
        {
            int f = order[k];
            if (_listOwner[f] < 0)
            {
                continue;
            }

            // An entry listed by a unit outside the subtree sits in a list whose tree this does not refresh: that is the unit above the box when the box is no
            // unit itself (its text and inline boxes are listed by the unit around it), and the boxes above are then bounded again from the root up.
            int o = f == root ? root : _listOwner[f];
            while (o >= 0 && o != root)
            {
                o = _tree.ParentOf(o);
            }

            if (o < 0)
            {
                if (!IsAncestor(_listOwner[f], root))
                {
                    return RefreshFail();
                }

                outside = true;
            }

            if (f != root)
            {
                BoundOf(f);
            }
        }

        // A tree over a list of a unit at or below root.
        for (int k = 0; k < order.Count; k++)
        {
            int u = order[k];
            if ((_flags[u] & FlagAtomic) == 0)
            {
                continue;
            }

            for (int phase = 0; phase < PhaseCount; phase++)
            {
                int slot = (u * PhaseCount) + phase;
                if (reshaped && u == root)
                {
                    // The list has another length: its tree is made again beside the old one.
                    _slotTree[slot] = -1;
                    if (_slotStart[slot + 1] - _slotStart[slot] >= TreeThreshold)
                    {
                        BuildTree(slot);
                    }
                }
                else if (_slotTree[slot] >= 0)
                {
                    if (!BuildTree(slot, inPlace: true))
                    {
                        return RefreshFail();
                    }
                }
            }
        }

        bool boundSame = true;
        if (_listOwner[root] >= 0)
        {
            BoundOf(root);
            if (_flags[root] != oldFlags)
            {
                return RefreshFail();
            }

            boundSame = ((_flags[root] & FlagUnbounded) != 0) || (_bx0[root] == ox0 && _by0[root] == oy0 && _bx1[root] == ox1 && _by1[root] == oy1);
        }

        // The lists above hold entries whose bounds changed (the box's own, or the text and inline boxes it lists in the unit around it): their trees and the units'
        // own bounds are made again from the box up.
        return outside || shifted || !boundSame ? RefreshChain(root) : true;
    }

    private int[]? _refreshStack;
    private List<int>? _refreshOrder;

    // Since the last change nothing has asked about the whole page: a query then reads only its fragment and the ancestors, which is all that
    // its position, clips, scrolls and transforms follow from. _seen marks the fragments read for _lazyVersion of the tree.
    private int[] _seen = new int[64];
    private int[] _path = new int[64];
    private int _generation, _lazyVersion = -1, _lazyCount;
    private bool _lazyVisit;

    // Diagnostics for tests: walks of the whole tree, and fragments read one chain at a time.
    internal int FullWalks, ChainVisits;

    // The page changed: the next query reads what it needs again.
    internal void Invalidate()
    {
        _built = -1;
        _builtVersion = -1;
        _lazyVersion = -1;
        _indexPending = false;
    }

    // Brings up to date what a query about one fragment reads: it and its ancestors, or everything when that is current already or when a
    // box follows the scrolling of an anchor, which is elsewhere in the tree.
    private void EnsureAt(int fragment)
    {
        int n = _tree.Count;
        if ((n == _built && _tree.Version == _builtVersion) || (uint)fragment >= (uint)n || _tree.AnyScrollShift)
        {
            EnsureBuilt();
            return;
        }

        if (_lazyVersion != _tree.Version || _lazyCount != n || _stylesMoved)
        {
            Invalidate();
            _stylesMoved = false;
            EnsureCapacity(n);
            if (_seen.Length < n)
            {
                _seen = new int[_flags.Length];
            }

            if (++_generation == int.MaxValue)
            {
                Array.Clear(_seen);
                _generation = 1;
            }

            _sortCount = 0;
            _pairCount = 0;
            ResolveViewport();
            _lazyVersion = _tree.Version;
            _lazyCount = n;
        }

        // A slot a reshaped layout left unused is nobody's box.
        if (_tree.IsDead(fragment))
        {
            _flags[fragment] = 0;
            _containing[fragment] = -1;
            _effectParent[fragment] = -1;
            return;
        }

        int depth = 0;
        for (int f = fragment; f >= 0 && _seen[f] != _generation; f = _tree.ParentOf(f))
        {
            if (depth == _path.Length)
            {
                Array.Resize(ref _path, depth * 2);
            }

            _path[depth++] = f;
        }

        _lazyVisit = true;
        while (depth > 0)
        {
            int f = _path[--depth];
            Visit(f);
            _seen[f] = _generation;
            ChainVisits++;
        }

        _lazyVisit = false;
    }

    private void ResolveViewport()
    {
        ViewportOverflow.Resolve(_boxes, out _, out _, out _vpSource);
        _vpRange = _scroll is null ? default : ScrollState.GetViewportRange(_tree, _vw, _vh);
    }

    /// <summary>Indexes the fragment tree. Call it after each layout; queries also call it when the fragment count changed.</summary>
    public void Rebuild()
    {
        RebuildForQueries();
        EnsureIndex();
    }

    // Rebuild without the spatial index, which only a hit test and the in-place refresh read: a script that changes a page and measures it
    // would build it every time for nothing. The next hit test builds it.
    internal void RebuildForQueries()
    {
        int n = _tree.Count;
        _built = n;
        _builtVersion = _tree.Version;
        _lazyVersion = -1;
        FullWalks++;
        if (n == 0)
        {
            return;
        }

        EnsureCapacity(n);
        _sortCount = 0;
        _has3D = false;
        _escapes.Clear();
        _pairCount = 0;
        _orderCount = 0;
        ResolveViewport();

        int i = 0;
        while (i >= 0)
        {
            _order[_orderCount++] = i;
            Visit(i);
            int c = _tree.FirstChildOf(i);
            if (c >= 0)
            {
                i = c;
                continue;
            }

            while (i >= 0)
            {
                int next = _tree.NextSiblingOf(i);
                if (next >= 0)
                {
                    i = next;
                    break;
                }

                i = _tree.ParentOf(i);
            }
        }

        // Slots no fragment uses carry nothing from an earlier index.
        for (int k = 0; k < _tree.DeadCount; k++)
        {
            int dead = _tree.DeadAt(k);
            _flags[dead] = 0;
            _listOwner[dead] = -1;
        }

        // Entries a stacking context paints at its z-order steps are ordered by (z-index, tree order) once, then linked in that order.
        _outOfFlowOrder.Apply(_tree, _boxes, _sortKeys, _sortFrags, _sortCount);
        _escapes.Apply(_tree, _context, _sortKeys, _sortFrags, _sortCount);
        Array.Sort(_sortKeys, _sortFrags, 0, _sortCount);
        if (_has3D)
        {
            SortPlanes();
        }

        for (int k = 0; k < _sortCount; k++)
        {
            int f = _sortFrags[k];
            int z = (int)((_sortKeys[k] >> 32) - 0x80000000L);
            int p = _tree.ParentOf(_planeRoot[f] > 0 ? _planeRoot[f] : f);
            int context = p < 0 ? f : _context[p];
            if (IsTopLayer(f))
            {
                context = 0;
            }
            else if (_escapes.TargetOf(f) is var escape and >= 0)
            {
                context = _context[_tree.ParentOf(escape)];
            }

            AddEntry(context, z < 0 ? PhaseNegative : (z == 0 ? PhaseZero : PhasePositive), f);
        }

        _indexPending = true;
    }

    private bool _indexPending;

    private void EnsureIndex()
    {
        if (!_indexPending)
        {
            return;
        }

        _indexPending = false;
        BuildIndex(_built);
        _treeUsedAtBuild = _treeUsed;
        _infUsedAtBuild = _infUsed;
    }

    // Frees the index; the next query builds it again.
    internal void TrimMemory()
    {
        AllocateScratch(64);
        _built = -1;
        _builtVersion = -1;
        _indexPending = false;
        _lazyVersion = -1;
        _seen = new int[64];
        _mapStamp = [];
        _mapOk = [];
        _mapX = [];
        _mapY = [];
        _sortCount = 0;
        _tb = Array.Empty<double>();
        _treeUsed = 0;
        _bigCount = 0;
        _pairCount = 0;
    }

    private void EnsureCapacity(int n)
    {
        if (_flags.Length >= n)
        {
            return;
        }

        AllocateScratch(Math.Max(n, _flags.Length * 2));
    }

    private void AllocateScratch(int size)
    {
        _flags = new ushort[size];
        _indexedStyle = new long[size];
        _owner = new int[size];
        _context = new int[size];
        _containing = new int[size];
        _effectParent = new int[size];
        _absX = new double[size];
        _absY = new double[size];
        _slotStart = new int[(size * PhaseCount) + 1];
        _slotTree = new int[size * PhaseCount];
        _items = new int[size];
        _pairSlot = new int[size];
        _pairFrag = new int[size];
        _listOwner = new int[size];
        _order = new int[size];
        _bx0 = new double[size];
        _by0 = new double[size];
        _bx1 = new double[size];
        _by1 = new double[size];
        _range = new ScrollRange[size];
        _sortKeys = new long[size];
        _sortFrags = new int[size];
        _planeRoot = new int[size];
        _planeDepth = new int[size];
    }

    // What the index takes from each box's style (see IndexedStyle), and whether styles were rewritten since without the tree changing.
    private long[] _indexedStyle = new long[64];
    private bool _stylesMoved;

    /// <summary>
    /// Styles were rewritten without laying anything out: a box may have gained or lost a transform, a clip path or a stacking
    /// context, or moved in the stacking order. The next query looks, and indexes again where one did.
    /// </summary>
    internal void StylesMoved() => _stylesMoved = true;

    // Everything Visit reads from a box's style, packed: the flags, the paint phase, the stacking context and the containing blocks follow from it.
    private static long IndexedStyle(in ComputedValues v)
    {
        long bits = (v.HasTransform ? 1L : 0)
            | (v.ClipPath.Kind != ClipPathKind.None ? 1L << 1 : 0)
            | (v.CreatesEffectContext ? 1L << 2 : 0)
            | (v.CreatesTransformContext ? 1L << 3 : 0)
            | (v.CreatesFilterContainingBlock ? 1L << 4 : 0)
            | (v.ZIndexAuto ? 1L << 5 : 0)
            | (v.WillChangeZIndex ? 1L << 6 : 0)
            | (v.OverflowX != OverflowKind.Visible || v.OverflowY != OverflowKind.Visible || v.HasPaintContainment ? 1L << 7 : 0)
            | (v.IsScrollContainer ? 1L << 8 : 0)
            | (v.ScrollSnapType != ScrollSnapAxis.None ? 1L << 9 : 0)
            | (HasInset(v.Top) || HasInset(v.Right) || HasInset(v.Bottom) || HasInset(v.Left) ? 1L << 10 : 0)
            | (v.TopLayerOrder > 0 ? 1L << 11 : 0)
            | (v.Floating != FloatKind.None ? 1L << 12 : 0)
            | (v.TransformStyle == TransformStyleKind.Preserve3D ? 1L << 13 : 0)
            | (v.BackfaceHidden ? 1L << 14 : 0)
            | (v.Perspective > 0 ? 1L << 15 : 0)
            | ((long)v.Position << 16);
        return bits | ((long)v.ZIndex << 32);
    }

    private bool IndexedStylesDiffer()
    {
        for (int i = 0; i < _built; i++)
        {
            if ((FragmentKind)_tree.KindOf(i) == FragmentKind.Box && _tree.BoxOf(i) is var box and >= 0 && _indexedStyle[i] != IndexedStyle(in _boxes.Make(box).Values))
            {
                return true;
            }
        }

        return false;
    }

    private void Visit(int i)
    {
        int parent = _tree.ParentOf(i);
        Rect bb = _tree.BorderBoxOf(i);
        _absX[i] = parent < 0 ? bb.X : _absX[parent] + bb.X;
        _absY[i] = parent < 0 ? bb.Y : _absY[parent] + bb.Y;
        _flags[i] = 0;
        _listOwner[i] = -1;
        FragmentKind kind = (FragmentKind)_tree.KindOf(i);
        int owner = parent < 0 ? i : _owner[parent];
        int context = parent < 0 ? i : _context[parent];
        _owner[i] = owner;
        _context[i] = context;
        _containing[i] = parent;
        _effectParent[i] = parent < 0 ? -1 : (IsEffect(parent) ? parent : _effectParent[parent]);

        if (kind is FragmentKind.Line or FragmentKind.Column)
        {
            return;
        }

        int boxIndex = _tree.BoxOf(i);
        if (kind == FragmentKind.Text)
        {
            if (_tree.GlyphRunOf(i).IsValid)
            {
                _flags[i] = FlagText;
                AddEntry(owner, PhaseInlines, i);
            }

            return;
        }

        Box box = _boxes.Make(boxIndex);
        ref readonly ComputedValues v = ref box.Values;
        _indexedStyle[i] = IndexedStyle(in v);
        bool propagated = boxIndex == _vpSource;
        bool clips = !propagated && (v.OverflowX != OverflowKind.Visible || v.OverflowY != OverflowKind.Visible || v.HasPaintContainment);
        if (clips)
        {
            _flags[i] |= FlagClips;
        }

        if (!propagated && v.IsScrollContainer)
        {
            _flags[i] |= FlagScroller;
            if (v.ScrollSnapType != ScrollSnapAxis.None)
            {
                _flags[i] |= FlagSnap;
            }

            ScrollRange r = ScrollRange.Of(_tree, i, in v);
            _range[i] = r;
            if (_scroll is not null && r.CanScroll)
            {
                _flags[i] |= FlagScrollable;
            }
        }

        _planeRoot[i] = 0;
        _has3D |= v.TransformStyle == TransformStyleKind.Preserve3D;
        if (box.IsTransformable && (v.HasTransform || MovedByParent(i)))
        {
            _flags[i] |= FlagTransform;
        }

        if (v.ClipPath.Kind != ClipPathKind.None)
        {
            _flags[i] |= FlagClipPath;
        }

        if (v.Position == PositionKind.Fixed)
        {
            _flags[i] |= FlagFixed;
        }

        if (v.Position is PositionKind.Absolute or PositionKind.Fixed && _tree.AnyScrollShift && _tree.ScrollShiftBoxOf(i) >= 0)
        {
            _flags[i] |= FlagAnchorShift;
        }

        if (v.Position == PositionKind.Sticky && (HasInset(v.Top) || HasInset(v.Right) || HasInset(v.Bottom) || HasInset(v.Left)))
        {
            _flags[i] |= FlagSticky;
        }

        // Positioned boxes belong to the containing-block chain, not to the tree parent, for clips and scrolling (CSS2 §10.1).
        if (parent >= 0 && v.Position is PositionKind.Absolute or PositionKind.Fixed)
        {
            _containing[i] = AnchorScroll.ContainingBlockOf(_tree, i, v.Position);
            _effectParent[i] = _containing[i] < 0 ? -1 : (IsEffect(_containing[i]) ? _containing[i] : _effectParent[_containing[i]]);
        }

        if (parent > 0 && (v.Control == Forms.ControlKind.SelectPopup || v.TopLayerOrder > 0))
        {
            if (v.TopLayerOrder > 0)
            {
                _containing[i] = -1;
            }

            // The top layer is outside the clipping and transforms of the page below it. A fixed box in it stays with the viewport; an
            // absolute one scrolls with the document.
            _effectParent[i] = v.Position != PositionKind.Fixed && IsEffect(0) ? 0 : -1;
        }

        if (parent < 0)
        {
            _flags[i] |= FlagAtomic | FlagStacking;
            _owner[i] = i;
            _context[i] = i;
            return;
        }

        bool positioned = v.Position != PositionKind.Static;
        // Flexbox §4.3 and Grid 2 §9.1: flex and grid items paint like inline blocks, and z-index applies to them although they are not positioned.
        int parentBox = _tree.BoxOf(parent);
        bool item = parentBox >= 0 && v.Position != PositionKind.Absolute && v.Position != PositionKind.Fixed && v.Floating == FloatKind.None
            && _boxes.Make(parentBox).Context is FormattingContext.Flex or FormattingContext.Grid;
        bool zApplies = positioned || item;
        bool stacking = (positioned && (v.Position is PositionKind.Fixed or PositionKind.Sticky || !v.ZIndexAuto)) || (item && !v.ZIndexAuto) || ((positioned || item) && v.WillChangeZIndex) || (box.IsTransformable ? v.CreatesEffectContext : v.CreatesEffectContextOnInline || v.HasHostScope || v.WillChangePosition) || v.TopLayerOrder > 0
            || (v.BackfaceHidden && ThreeDimensional.Participates(this, i))
            || (_has3D && positioned && box.IsTransformable && ThreeDimensional.Participates(this, i) && ThreeDimensional.Unmoved(this, i));
        if (stacking)
        {
            int z = zApplies && !v.ZIndexAuto ? v.ZIndex : 0;
            if (!_lazyVisit && v.TopLayerOrder == 0 && (box.IsTransformable && (v.HasTransform || v.WillChangeContainingBlock) || v.BackfaceHidden || (positioned && _has3D && box.IsTransformable && ThreeDimensional.Unmoved(this, i))) && ThreeDimensional.Participates(this, i))
            {
                z = JoinContext(i, z);
            }

            _flags[i] |= FlagAtomic | FlagStacking;
            _owner[i] = i;
            _context[i] = i;
            Defer(i, z);
            return;
        }

        if (positioned)
        {
            _flags[i] |= FlagAtomic;
            _owner[i] = i;
            Defer(i, 0);
            return;
        }

        if (v.Floating != FloatKind.None)
        {
            _flags[i] |= FlagAtomic;
            _owner[i] = i;
            AddEntry(owner, PhaseFloats, i);
            return;
        }

        if (box.Level == BoxLevel.Inline || item)
        {
            if (item || box.IsAtomicInline)
            {
                _flags[i] |= FlagAtomic;
                _owner[i] = i;
            }

            AddEntry(owner, PhaseInlines, i);
            return;
        }

        if (clips)
        {
            _flags[i] |= FlagAtomic;
            _owner[i] = i;
        }

        AddEntry(owner, PhaseBlocks, i);
    }

    // The nearest ancestor box that contains an absolutely positioned box: the nearest positioned one, or the root. Fixed boxes
    // are contained by the viewport, which neither clips nor scrolls them.
    private bool IsTopLayer(int f) => TopLayerRankOf(f) > 0;

    // The ranking of a top-layer box among the others (modal dialogs, popovers, the open drop-down list); 0 for everything else.
    private int TopLayerRankOf(int f)
    {
        if ((FragmentKind)_tree.KindOf(f) != FragmentKind.Box)
        {
            return 0;
        }

        ref readonly ComputedValues v = ref _boxes.Make(_tree.BoxOf(f)).Values;
        return v.Control == Forms.ControlKind.SelectPopup ? Style.TopLayerRank.Popup : v.TopLayerOrder;
    }

    // As the painter does: a fixed box that a clip above its stacking context must not cut stands beside the outermost clipped context, at
    // that context's z-order. Returns that context, or -1 for a box that stays.
    private int ClipEscape(int f)
    {
        if ((_flags[f] & FlagFixed) == 0 || _containing[f] >= 0)
        {
            return -1;
        }

        int parent = _tree.ParentOf(f);
        int context = parent < 0 ? -1 : _context[parent];
        if (context <= 0)
        {
            return -1;
        }

        int below = context, target = -1;
        for (int a = context, steps = 0; a > 0 && steps < 4096; a = _tree.ParentOf(a), steps++)
        {
            if ((FragmentKind)_tree.KindOf(a) != FragmentKind.Box)
            {
                continue;
            }

            ref readonly ComputedValues av = ref _boxes.Make(_tree.BoxOf(a)).Values;
            if (av.CreatesEffectContext || av.CreatesFilterContainingBlock)
            {
                return -1;
            }

            if ((_flags[a] & FlagStacking) != 0)
            {
                below = a;
            }

            if ((_flags[a] & (FlagClips | FlagScroller)) != 0)
            {
                target = below;
            }
        }

        return target;
    }

    private bool IsEffect(int f) =>
        (_flags[f] & (FlagClips | FlagScrollable | FlagTransform | FlagSticky | FlagClipPath | FlagAnchorShift)) != 0 || (f == 0 && _vpRange.CanScroll);

    private void Defer(int fragment, int z)
    {
        // Paint order is for hit tests, which index the whole tree.
        if (_lazyVisit)
        {
            return;
        }

        if (_sortCount == _sortKeys.Length)
        {
            Array.Resize(ref _sortKeys, _sortKeys.Length * 2);
            Array.Resize(ref _sortFrags, _sortFrags.Length * 2);
        }

        // The planes of one 3D rendering context share the establishing element's place and are ordered by depth after the sort.
        uint order = (uint)_sortCount;
        if (_planeRoot[fragment] > 0 && _planeRoot[fragment] != fragment)
        {
            for (int k = _sortCount - 1; k >= 0; k--)
            {
                if (_sortFrags[k] == _planeRoot[fragment])
                {
                    order = (uint)_sortKeys[k];
                    break;
                }
            }
        }

        int rank = TopLayerRankOf(fragment);
        if (rank == 0 && ClipEscape(fragment) is var escape and >= 0)
        {
            _escapes.Add(fragment, escape);
        }

        if (rank > 0)
        {
            // The top layer sorts after every z-index, by its own ranking and then tree order.
            z = int.MaxValue;
            order = ((uint)rank << 24) | Math.Min(order, 0xFFFFFFu);
        }

        _sortKeys[_sortCount] = (((long)z + 0x80000000L) << 32) | order;
        _sortFrags[_sortCount] = fragment;
        _sortCount++;
    }

    private void AddEntry(int owner, int phase, int fragment)
    {
        if (_lazyVisit)
        {
            return;
        }

        _listOwner[fragment] = owner;
        _pairSlot[_pairCount] = (owner * PhaseCount) + phase;
        _pairFrag[_pairCount] = fragment;
        _pairCount++;
    }

    // ------------------------------------------------------------------ queries

    /// <summary>Finds the topmost target at a point.</summary>
    /// <param name="x">Viewport x in CSS px.</param>
    /// <param name="y">Viewport y in CSS px.</param>
    /// <param name="result">What was hit.</param>
    /// <returns>False when the point is outside the viewport, or nothing is there (an empty tree).</returns>
    public bool HitTest(double x, double y, out HitResult result)
    {
        int n = Collect(x, y, _one);
        result = n > 0 ? _one[0] : default;
        _one[0] = default;
        return n > 0;
    }

    /// <summary>
    /// The used <c>cursor</c> at a viewport point (CSS UI 4 §5.1): that of the topmost element hit, with <c>auto</c> resolved to
    /// <c>text</c> over text and editable text controls and to <c>default</c> elsewhere. A point outside the viewport gives <c>default</c>.
    /// </summary>
    internal CursorInfo CursorAt(double x, double y)
    {
        int n = Collect(x, y, _one);
        HitResult hit = n > 0 ? _one[0] : default;
        _one[0] = default;
        if (n == 0 || hit.Fragment.IsNull)
        {
            return new CursorInfo(CursorKind.Default, null, false, 0, 0);
        }

        if (hit.SvgCursor is { } svgCursor && ParseSvgCursor(svgCursor, hit.SvgIsText) is { } svgInfo)
        {
            return svgInfo;
        }

        ref readonly ComputedValues v = ref hit.Fragment.Box.Values;
        CursorKind kind = v.Cursor;
        if (kind == CursorKind.Auto && v.Control is Forms.ControlKind.DateIndicator or Forms.ControlKind.ClockIndicator or Forms.ControlKind.PickerItem or Forms.ControlKind.PickerNav)
        {
            // The picker indicator and the entries of a popup keep the keyword the page's style sheet gives them: the host draws its own cursor there.
            return new CursorInfo(CursorKind.Auto, v.CursorUrl, v.CursorHasHotspot, v.CursorHotspotX, v.CursorHotspotY);
        }

        if (kind == CursorKind.Auto)
        {
            // CSS UI 4: auto is text over selectable text or an editable text control, the default cursor elsewhere.
            kind = (hit.IsText && !InNonTextControl(hit.Fragment)) || v.Control is Forms.ControlKind.TextField or Forms.ControlKind.Password or Forms.ControlKind.TextArea
                ? CursorKind.Text
                : CursorKind.Default;
        }

        return new CursorInfo(kind, v.CursorUrl, v.CursorHasHotspot, v.CursorHotspotX, v.CursorHotspotY);
    }

    // The text of a date or time field keeps the default arrow, as in Chrome 156 (it is edited by keys and the picker, not as a text run).
    private static bool InNonTextControl(Fragment fragment)
    {
        Fragment f = fragment;
        for (int depth = 0; depth < 12 && !f.IsNull; depth++, f = f.Parent)
        {
            Box box = f.Box;
            if (!box.IsNull && box.Values.Control is Forms.ControlKind.Temporal or Forms.ControlKind.TemporalField)
            {
                return true;
            }
        }

        return false;
    }

    // CSS UI 4 §5.1 on an SVG shape: the last keyword of the list is the fallback and the first url() is the image; auto is text over text.
    private static CursorInfo? ParseSvgCursor(string value, bool isText)
    {
        string? url = null;
        string? word = null;
        int depth = 0, start = 0;
        for (int i = 0; i <= value.Length; i++)
        {
            char c = i < value.Length ? value[i] : ',';
            if (c == '(')
            {
                depth++;
            }
            else if (c == ')' && depth > 0)
            {
                depth--;
            }
            else if (c == ',' && depth == 0)
            {
                string part = value.Substring(start, i - start).Trim();
                if (part.StartsWith("url(", StringComparison.OrdinalIgnoreCase))
                {
                    int close = part.IndexOf(')', StringComparison.Ordinal);
                    url ??= close > 4 ? part.Substring(4, close - 4).Trim().Trim('"', '\'') : null;
                }
                else
                {
                    word = part;
                }

                start = i + 1;
            }
        }

        if (word is null)
        {
            return null;
        }

        int k = -1;
        for (int i = 0; i < CursorWords.All.Length && k < 0; i++)
        {
            if (word.Equals(CursorWords.All[i], StringComparison.OrdinalIgnoreCase))
            {
                k = i;
            }
        }

        if (k < 0)
        {
            return null;
        }

        var kind = (CursorKind)k;
        if (kind == CursorKind.Auto)
        {
            kind = isText ? CursorKind.Text : CursorKind.Default;
        }

        return new CursorInfo(kind, url, false, 0, 0);
    }

    /// <summary>
    /// Finds every element under a point, topmost first (<c>elementsFromPoint</c>): one result per element, each from its topmost
    /// fragment, ending with the root element, which covers the whole canvas.
    /// </summary>
    /// <param name="x">Viewport x in CSS px.</param>
    /// <param name="y">Viewport y in CSS px.</param>
    /// <param name="results">Receives the results; extra hits beyond its length are dropped.</param>
    /// <returns>The number of results written.</returns>
    public int HitTestAll(double x, double y, Span<HitResult> results) => Collect(x, y, results);

    // A page with a foreignObject may need results below the topmost one to order them (see OrderForeignHits), so a short buffer is widened.
    private readonly HitResult[] _wide = new HitResult[64];

    private int Collect(double x, double y, Span<HitResult> results)
    {
        if (results.Length >= _wide.Length || results.IsEmpty || !_boxes.Styled.HasForeign)
        {
            return CollectCore(x, y, results);
        }

        int n = CollectCore(x, y, _wide);
        int kept = Math.Min(n, results.Length);
        _wide.AsSpan(0, kept).CopyTo(results);
        _wide.AsSpan(0, n).Clear();
        return kept;
    }

    // Tests set this to check every query against the walk that tries each listed entry; a difference throws.
    internal static bool CrossCheck;
    private HitResult[] _reference = new HitResult[64];

    private int CollectCore(double x, double y, Span<HitResult> results)
    {
        if (!CrossCheck || DisableIndex)
        {
            return CollectIndexed(x, y, results);
        }

        int n = CollectIndexed(x, y, results);
        long tested = TestedFragments;
        if (_reference.Length < results.Length)
        {
            _reference = new HitResult[results.Length];
        }

        Span<HitResult> reference = _reference;
        reference = reference[..results.Length];
        DisableIndex = true;
        int m;
        try
        {
            m = CollectIndexed(x, y, reference);
        }
        finally
        {
            DisableIndex = false;
            TestedFragments = tested;
        }

        bool same = n == m;
        for (int i = 0; same && i < n; i++)
        {
            same = results[i].Element.Equals(reference[i].Element) && results[i].Fragment.Equals(reference[i].Fragment)
                && results[i].LocalX == reference[i].LocalX && results[i].LocalY == reference[i].LocalY && results[i].TextOffset == reference[i].TextOffset;
        }

        reference[..Math.Max(n, m)].Clear();
        return same ? n : throw new InvalidOperationException($"Indexed hit test differs from the full walk at ({x}, {y}): {n} results against {m}.");
    }

    private int CollectIndexed(double x, double y, Span<HitResult> results)
    {
        if (results.IsEmpty || double.IsNaN(x) || double.IsNaN(y))
        {
            return 0;
        }

        EnsureBuilt();
        EnsureIndex();

        if (_tree.Count == 0)
        {
            return 0;
        }

        // The point must lie in the viewport (CSSOM View: elementFromPoint returns null outside it). The reference browser takes the point
        // to whole CSS pixels, halves away from zero, before it asks: a point within half a pixel of the far edge, or at -0.5, is outside.
        double wholeX = Math.Round(x, MidpointRounding.AwayFromZero), wholeY = Math.Round(y, MidpointRounding.AwayFromZero);
        if ((_vw > 0 && (wholeX < 0 || wholeX >= _vw)) || (_vh > 0 && (wholeY < 0 || wholeY >= _vh)))
        {
            return 0;
        }

        if (_query == int.MaxValue)
        {
            Array.Clear(_mapStamp);
            _query = 0;
        }

        _query++;
        _queryX = x;
        _queryY = y;
        int found = 0;
        int sp = 0;
        PushUnit(ref sp, 0, x, y);
        while (sp > 0 && found < results.Length)
        {
            int top = sp - 1;
            int u = _unit[top];
            int phase = _unitPhase[top];
            if (phase < PhaseNegative)
            {
                // Lowest layer: the unit's own box.
                sp--;
                TestFragment(u, x, y, results, ref found);
                continue;
            }

            int slot = (u * PhaseCount) + phase;
            int cur = _unitCur[top];
            if (cur == -2)
            {
                cur = _slotStart[slot + 1] - _slotStart[slot];
            }

            cur = PrevCandidate(slot, cur, _unitQx[top], _unitQy[top], _unitQv[top]);
            if (cur < 0)
            {
                _unitPhase[top] = phase - 1;
                _unitCur[top] = -2;
                continue;
            }

            _unitCur[top] = cur;
            int fragment = _items[_slotStart[slot] + cur];
            if ((_flags[fragment] & FlagAtomic) != 0 && fragment != u)
            {
                PushUnit(ref sp, fragment, x, y);
            }
            else
            {
                TestFragment(fragment, x, y, results, ref found);
            }
        }

        if (found > 1 && _boxes.Styled.HasForeign)
        {
            OrderForeignHits(results, found);
        }

        // The root element stands for the canvas: whatever else is under the point, it is too (CSS Backgrounds 3 §2.11.2).
        if (found < results.Length)
        {
            StyledNode rootElement = ElementOf(0);
            if (!rootElement.IsNull && !Contains(results, found, rootElement) && _boxes.Make(_tree.BoxOf(0)).Values.PointerEvents != PointerEventsKind.None)
            {
                results[found++] = new HitResult(rootElement, _tree.Root, x, y, default, -1);
            }
        }

        return found;
    }

    // SVG 2 §13.5: a foreignObject is painted in the svg's paint order, so a shape drawn after it (after the root child that holds it) is above it and takes the
    // pointer. The page's boxes put the object's content over the whole svg, so a shape found by the svg's own geometry that comes later in the drawing is moved
    // in front of the object's results.
    private void OrderForeignHits(Span<HitResult> results, int found)
    {
        Document? doc = _boxes.Styled.SourceDocument;
        if (doc is null)
        {
            return;
        }

        for (int i = 0; i < found; i++)
        {
            Node fo = ForeignObjectOf(results[i].Element, doc);
            if (fo.IsNull)
            {
                continue;
            }

            Node svg = fo.Parent;
            while (!svg.IsNull && !(svg.IsElement && svg.Namespace == ElementNamespace.Svg && svg.LocalName.Equals("svg", StringComparison.Ordinal)))
            {
                svg = svg.Parent;
            }

            if (svg.IsNull)
            {
                continue;
            }

            int foOrder = RootChildOrder(svg, fo);
            for (int j = i + 1; j < found; j++)
            {
                Node target = results[j].Node;
                if (results[j].Element.IsNull || target.IsNull || results[j].Element.SourceIndex != svg.Index || target.Index == svg.Index || RootChildOrder(svg, target) <= foOrder)
                {
                    continue;
                }

                HitResult moved = results[j];
                for (int k = j; k > i; k--)
                {
                    results[k] = results[k - 1];
                }

                results[i] = moved;
                return;
            }

            return;
        }
    }

    private static Node ForeignObjectOf(StyledNode element, Document doc)
    {
        for (StyledNode a = element; !a.IsNull; a = a.Parent)
        {
            int src = a.SourceIndex;
            if (src < 0)
            {
                continue;
            }

            Node n = doc.GetNode(src);
            if (!n.IsNull && n.IsElement && n.Namespace == ElementNamespace.Svg && n.LocalName.Equals("foreignObject", StringComparison.Ordinal))
            {
                return n;
            }
        }

        return default;
    }

    // The position, among the svg's element children, of the child that holds the node.
    private static int RootChildOrder(Node svg, Node node)
    {
        Node a = node;
        while (!a.Parent.IsNull && a.Parent.Index != svg.Index)
        {
            a = a.Parent;
        }

        int order = 0;
        for (Node s = a.PreviousElementSibling; !s.IsNull; s = s.PreviousElementSibling)
        {
            order++;
        }

        return order;
    }

    // Starts a unit's walk. Its list entries are bounded in the space the point has once the unit's own scroll, transform and clip are undone,
    // which is the space of its parent unit when it has none of its own.
    private void PushUnit(ref int sp, int fragment, double x, double y)
    {
        if (sp == _unit.Length)
        {
            int size = sp * 2;
            Array.Resize(ref _unit, size);
            Array.Resize(ref _unitPhase, size);
            Array.Resize(ref _unitCur, size);
            Array.Resize(ref _unitQx, size);
            Array.Resize(ref _unitQy, size);
            Array.Resize(ref _unitQv, size);
        }

        int inner = RefOf(fragment);
        if (sp > 0 && inner == _effectParent[fragment] && inner == RefOf(_unit[sp - 1]))
        {
            _unitQx[sp] = _unitQx[sp - 1];
            _unitQy[sp] = _unitQy[sp - 1];
            _unitQv[sp] = _unitQv[sp - 1];
        }
        else
        {
            _unitQv[sp] = !DisableIndex && MapThrough(inner, x, y, out _unitQx[sp], out _unitQy[sp]);
        }

        _unit[sp] = fragment;
        _unitPhase[sp] = PhasePositive;
        _unitCur[sp] = -2;
        sp++;
    }

    // The effect whose space a unit's list entries live in: the unit itself when it clips, scrolls or transforms, else the one around it.
    private int RefOf(int unit) => IsEffect(unit) ? unit : _effectParent[unit];

    // The nearest entry before position `limit` in a list that can contain the point, or -1. `valid` is false when the unit's own clip or
    // transform leaves no point for the entries that share its space; only unbounded entries are then tried.
    private int PrevCandidate(int slot, int limit, double qx, double qy, bool valid)
    {
        int start = _slotStart[slot];
        if (DisableIndex)
        {
            return limit - 1;
        }

        int big = _slotTree[slot];
        if (big < 0)
        {
            for (int k = limit - 1; k >= 0; k--)
            {
                int f = _items[start + k];
                ushort flags = _flags[f];
                if ((flags & FlagUnbounded) != 0
                    || ((flags & FlagForeign) != 0 ? ForeignCanHit(f) : valid && qx >= _bx0[f] && qx < _bx1[f] && qy >= _by0[f] && qy < _by1[f]))
                {
                    return k;
                }
            }

            return -1;
        }

        int best = -1;
        if (valid)
        {
            int leaves = _bigLeaves[big];
            best = TreeFind(big, 1, 0, leaves * LeafSize, limit, start, _slotStart[slot + 1] - start, qx, qy);
        }

        // Unbounded and foreign positions are kept in order apart from the tree; the last one before the limit that can be hit competes with the
        // tree's answer.
        int lo = _bigInfStart[big], hi = lo + _bigInfCount[big];
        while (lo < hi)
        {
            int mid = (lo + hi) >>> 1;
            if (_infPos[mid] < limit)
            {
                lo = mid + 1;
            }
            else
            {
                hi = mid;
            }
        }

        for (int i = lo - 1; i >= _bigInfStart[big] && _infPos[i] > best; i--)
        {
            int f = _items[start + _infPos[i]];
            if ((_flags[f] & FlagUnbounded) != 0 || ForeignCanHit(f))
            {
                return _infPos[i];
            }
        }

        return best;
    }

    // Whether the query's point, mapped into the space a foreign entry is bounded in, lies within its bound.
    private bool ForeignCanHit(int f)
    {
        bool own = (_flags[f] & FlagMoves) != 0;
        int effect = _effectParent[f];
        double qx = _queryX, qy = _queryY;
        if (own || effect >= 0)
        {
            int slot = own ? (f * 2) + 1 : effect * 2;
            if (slot >= _mapStamp.Length)
            {
                int size = _flags.Length * 2;
                Array.Resize(ref _mapStamp, size);
                Array.Resize(ref _mapOk, size);
                Array.Resize(ref _mapX, size);
                Array.Resize(ref _mapY, size);
            }

            if (_mapStamp[slot] != _query)
            {
                _mapStamp[slot] = _query;
                _mapOk[slot] = own ? MapToFragment(f, _queryX, _queryY, out _mapX[slot], out _mapY[slot]) : MapThrough(effect, _queryX, _queryY, out _mapX[slot], out _mapY[slot]);
            }

            if (!_mapOk[slot])
            {
                return false;
            }

            qx = _mapX[slot];
            qy = _mapY[slot];
        }

        return qx >= _bx0[f] && qx < _bx1[f] && qy >= _by0[f] && qy < _by1[f];
    }

    private int TreeFind(int big, int node, int lo, int hi, int limit, int start, int count, double qx, double qy)
    {
        if (lo >= limit || lo >= count)
        {
            return -1;
        }

        int o = (_bigBase[big] + node) * 4;
        if (!(qx >= _tb[o] && qx < _tb[o + 2] && qy >= _tb[o + 1] && qy < _tb[o + 3]))
        {
            return -1;
        }

        if (node >= _bigLeaves[big])
        {
            int end = Math.Min(Math.Min(hi, limit), count);
            for (int k = end - 1; k >= lo; k--)
            {
                int f = _items[start + k];
                if (qx >= _bx0[f] && qx < _bx1[f] && qy >= _by0[f] && qy < _by1[f])
                {
                    return k;
                }
            }

            return -1;
        }

        int mid = (lo + hi) >>> 1;
        int r = TreeFind(big, (node * 2) + 1, mid, hi, limit, start, count, qx, qy);
        return r >= 0 ? r : TreeFind(big, node * 2, lo, mid, limit, start, count, qx, qy);
    }

    // Lays the entries out as runs per list, bounds each, and builds trees over the long lists.
    private void BuildIndex(int n)
    {
        int slots = n * PhaseCount;
        Array.Clear(_slotStart, 0, slots + 1);
        for (int p = 0; p < _pairCount; p++)
        {
            _slotStart[_pairSlot[p]]++;
        }

        for (int s = 1; s < slots; s++)
        {
            _slotStart[s] += _slotStart[s - 1];
        }

        _slotStart[slots] = _pairCount;
        for (int p = _pairCount - 1; p >= 0; p--)
        {
            _items[--_slotStart[_pairSlot[p]]] = _pairFrag[p];
        }

        // Children come after their parents in tree order, so walking backwards bounds a unit after everything it lists.
        for (int k = _orderCount - 1; k >= 0; k--)
        {
            int f = _order[k];
            if (_listOwner[f] >= 0)
            {
                BoundOf(f);
            }
        }

        _treeUsed = 0;
        _bigCount = 0;
        _infUsed = 0;
        Array.Fill(_slotTree, -1, 0, slots);
        for (int k = 0; k < _orderCount; k++)
        {
            int u = _order[k];
            if ((_flags[u] & FlagAtomic) == 0)
            {
                continue;
            }

            for (int phase = 0; phase < PhaseCount; phase++)
            {
                int slot = (u * PhaseCount) + phase;
                if (_slotStart[slot + 1] - _slotStart[slot] >= TreeThreshold)
                {
                    BuildTree(slot);
                }
            }
        }
    }

    private void SetUnbounded(int f)
    {
        _flags[f] |= FlagUnbounded;
        _bx0[f] = _by0[f] = double.PositiveInfinity;
        _bx1[f] = _by1[f] = double.NegativeInfinity;
    }

    // Where the entry, and for a unit everything it lists, can be hit. An entry that sits in another effect's space than its list (a positioned
    // box in a scroll container), or that its own transform or shift moves, is bounded in its own space and marked foreign. A unit that lists
    // something its own bound cannot cover is left unbounded and always tried.
    private void BoundOf(int f)
    {
        ushort flags = _flags[f];
        Rect bb = _tree.BorderBoxOf(f);
        double x0 = _absX[f], y0 = _absY[f], x1 = x0 + bb.Width, y1 = y0 + bb.Height;
        bool unit = (flags & FlagAtomic) != 0;
        if (!double.IsFinite(x0) || !double.IsFinite(y0) || !double.IsFinite(x1) || !double.IsFinite(y1)
            || (!unit && (flags & (FlagClips | FlagScrollable)) != 0))
        {
            SetUnbounded(f);
            return;
        }

        if ((flags & FlagMoves) != 0 || !SameSpace(f, RefOf(_listOwner[f])))
        {
            _flags[f] |= FlagForeign;
        }

        // A stacking context also lists positioned boxes its clip does not apply to (CSS Overflow 3 §3): its box says nothing about those.
        if (unit && Leaks(f))
        {
            _flags[f] |= FlagLeaks;
            SetUnbounded(f);
            return;
        }

        if (unit && (flags & FlagClips) != 0)
        {
            // What a clipping unit lists is seen only through its clip, which lies within its border box widened by the clip margin.
            Box box = _boxes.Make(_tree.BoxOf(f));
            ref readonly ComputedValues v = ref box.Values;
            if (v.OverflowX == OverflowKind.Visible || v.OverflowY == OverflowKind.Visible)
            {
                SetUnbounded(f);
                return;
            }

            v.ClipMarginFor(v.OverflowX, out _, out double mx);
            v.ClipMarginFor(v.OverflowY, out _, out double my);
            double m = Math.Max(Math.Abs(mx), Math.Abs(my));
            x0 -= m;
            y0 -= m;
            x1 += m;
            y1 += m;
        }
        else if (unit)
        {
            int u = f;
            for (int slot = u * PhaseCount; slot < (u + 1) * PhaseCount; slot++)
            {
                for (int k = _slotStart[slot]; k < _slotStart[slot + 1]; k++)
                {
                    int e = _items[k];
                    if ((_flags[e] & (FlagUnbounded | FlagForeign)) != 0)
                    {
                        SetUnbounded(f);
                        return;
                    }

                    x0 = Math.Min(x0, _bx0[e]);
                    y0 = Math.Min(y0, _by0[e]);
                    x1 = Math.Max(x1, _bx1[e]);
                    y1 = Math.Max(y1, _by1[e]);
                }
            }
        }

        _bx0[f] = x0 - BoundSlack;
        _by0[f] = y0 - BoundSlack;
        _bx1[f] = x1 + BoundSlack;
        _by1[f] = y1 + BoundSlack;
    }

    private bool Leaks(int unit)
    {
        int space = RefOf(unit);
        for (int k = _slotStart[unit * PhaseCount], end = _slotStart[(unit + 1) * PhaseCount]; k < end; k++)
        {
            int e = _items[k];
            if ((_flags[e] & FlagLeaks) != 0 || !IsWithin(e, space))
            {
                return true;
            }
        }

        return false;
    }

    // Whether the effect applies to the fragment (-1, the page, always does); false also when that takes too long to tell.
    private bool IsWithin(int f, int effect)
    {
        if (effect < 0)
        {
            return true;
        }

        int a = _effectParent[f];
        for (int guard = 0; a >= 0 && guard < 16; guard++, a = _effectParent[a])
        {
            if (a == effect)
            {
                return true;
            }
        }

        return false;
    }

    // Whether a point reaches the fragment's layout space as it is in the space `inner`: the fragment's effect chain is `inner`'s, or differs
    // from it only by plain clips, which leave the point where it is (a positioned box inside a clipping box that is not its list's owner).
    private bool SameSpace(int f, int inner)
    {
        int a = _effectParent[f];
        for (int guard = 0; a != inner; guard++)
        {
            if (a <= 0 || guard == 8 || (_flags[a] & (FlagTransform | FlagClipPath | FlagSticky | FlagAnchorShift | FlagFixed | FlagScrollable)) != 0)
            {
                return false;
            }

            a = _effectParent[a];
        }

        return true;
    }

    // With inPlace the slot's existing tree is written again over its own storage (same entries, new bounds); false when it no longer fits.
    private bool BuildTree(int slot, bool inPlace = false)
    {
        int start = _slotStart[slot];
        int count = _slotStart[slot + 1] - start;
        int blocks = (count + LeafSize - 1) / LeafSize;
        int leaves = 1;
        while (leaves < blocks)
        {
            leaves <<= 1;
        }

        int id, baseNode, infAt;
        if (inPlace)
        {
            id = _slotTree[slot];
            baseNode = _bigBase[id];
            if (_bigLeaves[id] != leaves)
            {
                return false;
            }

            infAt = _bigInfStart[id];
        }
        else
        {
            id = _bigCount++;
            if (id == _bigBase.Length)
            {
                int size = id * 2;
                Array.Resize(ref _bigBase, size);
                Array.Resize(ref _bigLeaves, size);
                Array.Resize(ref _bigInfStart, size);
                Array.Resize(ref _bigInfCount, size);
            }

            baseNode = _treeUsed;
            _treeUsed += leaves * 2;
            if (_tb.Length < _treeUsed * 4)
            {
                Array.Resize(ref _tb, Math.Max(_treeUsed * 4, _tb.Length * 2));
            }

            _bigBase[id] = baseNode;
            _bigLeaves[id] = leaves;
            _slotTree[slot] = id;
            _bigInfStart[id] = _infUsed;
            infAt = _infUsed;
        }

        for (int node = 1; node < leaves * 2; node++)
        {
            SetNode((baseNode + node) * 4, double.PositiveInfinity, double.PositiveInfinity, double.NegativeInfinity, double.NegativeInfinity);
        }

        for (int k = 0; k < count; k++)
        {
            int f = _items[start + k];
            if ((_flags[f] & (FlagUnbounded | FlagForeign)) != 0)
            {
                if (inPlace)
                {
                    if (infAt - _bigInfStart[id] >= _bigInfCount[id])
                    {
                        return false;
                    }

                    _infPos[infAt++] = k;
                    continue;
                }

                if (_infUsed == _infPos.Length)
                {
                    Array.Resize(ref _infPos, _infPos.Length * 2);
                }

                _infPos[_infUsed++] = k;
                infAt = _infUsed;
                continue;
            }

            int o = (baseNode + leaves + (k / LeafSize)) * 4;
            _tb[o] = Math.Min(_tb[o], _bx0[f]);
            _tb[o + 1] = Math.Min(_tb[o + 1], _by0[f]);
            _tb[o + 2] = Math.Max(_tb[o + 2], _bx1[f]);
            _tb[o + 3] = Math.Max(_tb[o + 3], _by1[f]);
        }

        if (inPlace ? infAt - _bigInfStart[id] != _bigInfCount[id] : false)
        {
            return false;
        }

        _bigInfCount[id] = infAt - _bigInfStart[id];
        for (int node = leaves - 1; node >= 1; node--)
        {
            int o = (baseNode + node) * 4, l = (baseNode + (node * 2)) * 4, r = l + 4;
            _tb[o] = Math.Min(_tb[l], _tb[r]);
            _tb[o + 1] = Math.Min(_tb[l + 1], _tb[r + 1]);
            _tb[o + 2] = Math.Max(_tb[l + 2], _tb[r + 2]);
            _tb[o + 3] = Math.Max(_tb[l + 3], _tb[r + 3]);
        }

        return true;
    }

    private void SetNode(int o, double x0, double y0, double x1, double y1)
    {
        _tb[o] = x0;
        _tb[o + 1] = y0;
        _tb[o + 2] = x1;
        _tb[o + 3] = y1;
    }

    private static bool Contains(Span<HitResult> results, int count, StyledNode element)
    {
        for (int i = 0; i < count; i++)
        {
            if (results[i].Element == element)
            {
                return true;
            }
        }

        return false;
    }

    // Tests one fragment's own area and, when it hits, adds it unless the element is already listed.
    private void TestFragment(int f, double px, double py, Span<HitResult> results, ref int found)
    {
        TestedFragments++;
        FragmentKind kind = (FragmentKind)_tree.KindOf(f);
        int boxIndex = _tree.BoxOf(f);
        if (boxIndex < 0 || _tree.IsHiddenByPosition(f))
        {
            return;
        }

        Box box = _boxes.Make(boxIndex);
        ref readonly ComputedValues v = ref box.Values;
        // Columns and column groups only carry borders, backgrounds, width and visibility (CSS2 §17.3); the cells above them are the targets.
        if (v.Visibility != VisibilityKind.Visible || v.PointerEvents == PointerEventsKind.None || box.Context is FormattingContext.TableColumn or FormattingContext.TableColumnGroup)
        {
            return;
        }

        // HTML §6.6.3: an inert element is not a hit target; what lies under it (or the modal's backdrop over it) is.
        if (ElementOf(f) is { IsNull: false } owner && IsInert(box.Node, owner))
        {
            return;
        }

        if (!MapToFragment(f, px, py, out double qx, out double qy))
        {
            return;
        }

        Rect bb = _tree.BorderBoxOf(f);
        double lx = qx - _absX[f];
        double ly = qy - _absY[f];
        if (!(lx >= 0 && ly >= 0 && lx < bb.Width && ly < bb.Height))
        {
            return;
        }

        StyledNode textNode = default;
        int textOffset = -1;
        if (kind == FragmentKind.Text)
        {
            textNode = box.Node;
            textOffset = TextOffsetAt(f, box, lx);
        }
        else
        {
            FragmentTraits traits = (FragmentTraits)_tree.TraitsOf(f);
            if (v.Ext.BorderShapeOuter is not null)
            {
                // CSS Borders 4 section 7.5.1: a border-shape replaces the box's own edge, and border-radius is ignored.
                if (!ShapeProbe.BorderShapeContains(_tree, f, lx, ly, false))
                {
                    return;
                }
            }
            else if (!InRoundedBox(in v, bb.Width, bb.Height, lx, ly, (traits & FragmentTraits.ContinuesBefore) != 0, (traits & FragmentTraits.ContinuesAfter) != 0))
            {
                return;
            }
        }

        StyledNode element = ElementOf(f);
        if (element.IsNull || Contains(results, found, element))
        {
            return;
        }

        Node svgTarget = default;
        string? svgCursor = null;
        bool svgText = false;
        if (kind != FragmentKind.Text && !box.Node.IsNull && box.Node.Replaced == ReplacedKind.Svg && SvgSceneOf(f, element, out double sox, out double soy) is { } scene)
        {
            scene.TryHit(lx - sox, ly - soy, out svgTarget, out svgCursor, out svgText);
        }

        results[found++] = new HitResult(element, _tree.Make(f), lx, ly, textNode, textOffset, svgTarget, svgCursor, svgText);
    }

    // SVG 2 §15.6: inside an inline svg the target is the shape under the point, found from the geometry of its markup; a point on no shape
    // (or a svg that cannot be read) targets the svg element itself.
    // The shapes of an inline svg and where its content box starts in the fragment's border-box space. Scenes are kept per svg and made again
    // when its markup, document or size change.
    internal SvgHitScene? SvgSceneOf(int f, StyledNode svg, out double ox, out double oy)
    {
        ox = oy = 0;
        string? markup = svg.ReplacedSource;
        Document? doc = svg.Tree?.SourceDocument;
        int src = svg.SourceIndex;
        if (markup is null || doc is null || src < 0)
        {
            return null;
        }

        Insets border = _tree.BorderOf(f), pad = _tree.PaddingOf(f);
        Rect bb = _tree.BorderBoxOf(f);
        ox = border.Left + pad.Left;
        oy = border.Top + pad.Top;
        double cw = Math.Max(0, bb.Width - ox - border.Right - pad.Right), ch = Math.Max(0, bb.Height - oy - border.Bottom - pad.Bottom);
        if (!(cw > 0) || !(ch > 0))
        {
            return null;
        }

        if (!_svgScenes.TryGetValue(svg.Index, out SvgHitScene? scene) || !ReferenceEquals(scene.Markup, markup) || !ReferenceEquals(scene.Document, doc) || scene.RootIndex != src || scene.Width != cw || scene.Height != ch)
        {
            if (_svgScenes.Count >= MaxSvgScenes)
            {
                _svgScenes.Clear();
            }

            scene = SvgHitScene.Build(markup, doc.GetNode(src), cw, ch, Fonts, SvgGeometry);
            _svgScenes[svg.Index] = scene;
        }

        return scene;
    }

    /// <summary>Measures the elements of inline svg documents; null estimates them from the shapes.</summary>
    internal ISvgGeometry? SvgGeometry { get; set; }

    /// <summary>The page's font provider, used to measure SVG text; null measures by an estimate from the font size.</summary>
    internal OneRender.Layout.IFontProvider? Fonts { get; set; }

    // Builds the contours of border-shape boxes for hit tests; made on first use.
    private Painter? _shapeProbe;

    private Painter ShapeProbe => _shapeProbe ??= new Painter();

    private const int MaxSvgScenes = 64;
    private readonly Dictionary<int, SvgHitScene> _svgScenes = [];

    /// <summary>The element a fragment belongs to: its box's element, or the parent element for text, markers and generated content.</summary>
    internal StyledNode ElementOf(int f)
    {
        int bi = _tree.BoxOf(f);
        if (bi < 0)
        {
            return default;
        }

        Box box = _boxes.Make(bi);
        while (!box.IsNull && box.Node.IsNull)
        {
            box = box.Parent;
        }

        if (box.IsNull)
        {
            return default;
        }

        StyledNode n = ElementOfNode(box.Node);
        if (!n.IsNull && Style.TopLayerRank.IsBackdrop(box.Values.TopLayerOrder))
        {
            // CSS Position 4: the originating element of a ::backdrop is the element it backs, and that is its target. The backdrop box is the
            // sibling made right after it.
            for (StyledNode s = n.Parent.FirstChild; !s.IsNull; s = s.NextSibling)
            {
                if (s.NextSibling.Equals(n))
                {
                    return s;
                }
            }
        }

        return n;
    }

    private static StyledNode ElementOfNode(StyledNode n)
    {
        while (!n.IsNull && n.Kind != StyledNodeKind.Element)
        {
            // CSS Overflow 5 section 3: a scroll button, marker group or marker is not an element; it is hit as the element it was made for,
            // which is not always the element around it in the tree.
            int owner = n.Tree?.PartOwnerOf(n.Index) ?? -1;
            if (owner >= 0 && n.Tree!.FindBySource(owner) is { IsNull: false } originating)
            {
                return originating;
            }

            n = n.Parent;
        }

        return n;
    }

    // Whether what a box of the node `made` draws takes no events. That is the element's inertness, except for pseudo-elements with a style of
    // their own (CSS UI 4 section 6.3) and for scroll markers, which are as inert as the group that holds them, not as the element they stand for.
    private static bool IsInert(StyledNode made, StyledNode element)
    {
        for (StyledNode n = made; !n.IsNull && n.Kind != StyledNodeKind.Element; n = n.Parent)
        {
            if (n.Kind == StyledNodeKind.ScrollMarker)
            {
                StyledNode group = n.Parent;
                return group.Values.Ext.InteractivityInert || (ElementOfNode(group) is { IsNull: false } scroller && scroller.Values.Inert)
                    || (n.Values.Ext.InteractivityInert && !element.Values.Ext.InteractivityInert);
            }
        }

        return element.Values.Inert || (!made.IsNull && made.Values.Ext.InteractivityInert);
    }

    // Applies, from the outermost to the fragment itself, the inverse of every scroll, transform and clip on the way, leaving the
    // point in the fragment's layout (absolute, untransformed) space. False when a clip excludes it or a transform cannot be inverted.
    private bool MapToFragment(int f, double px, double py, out double qx, out double qy)
    {
        qx = px;
        qy = py;
        int count = GatherChain(f, out bool selfFirst);
        return count >= 0 && MapChain(count, selfFirst, ref qx, ref qy);
    }

    // The point in the space inside the effect `start` and those around it, as MapToFragment leaves it for a fragment whose nearest effect
    // ancestor is `start`. A negative start is the page itself.
    private bool MapThrough(int start, double px, double py, out double qx, out double qy)
    {
        qx = px;
        qy = py;
        int count = 0;
        for (int a = start; a >= 0; a = _effectParent[a])
        {
            if (count >= MaxEffectChain)
            {
                return false;
            }

            AddToChain(count++, a);
        }

        return MapChain(count, false, ref qx, ref qy);
    }

    private bool MapChain(int count, bool selfFirst, ref double qx, ref double qy)
    {
        ComputeStickyShifts(count);
        for (int k = count - 1; k >= 0; k--)
        {
            int a = _chain[k];
            bool self = selfFirst && k == 0;
            if (a == 0 && _vpRange.CanScroll)
            {
                qx += _vpRange.ClampX(_scroll!.ViewportX);
                qy += _vpRange.ClampY(_scroll.ViewportY);
            }

            qx -= _chainDx[k];
            qy -= _chainDy[k];

            if ((_flags[a] & FlagTransform) != 0 && !InverseTransform(a, ref qx, ref qy))
            {
                return false;
            }

            // CSS Masking 1 §3: what the clip-path leaves out takes no pointer events, the element itself included.
            if ((_flags[a] & FlagClipPath) != 0 && !InsideClipPath(a, qx, qy))
            {
                return false;
            }

            if (self)
            {
                continue;
            }

            if ((_flags[a] & FlagClips) != 0 && !InsideClip(a, qx, qy))
            {
                return false;
            }

            if ((_flags[a] & FlagScrollable) != 0)
            {
                ScrollOffset(a, out double sx, out double sy);
                qx += sx;
                qy += sy;
            }
        }

        return true;
    }

    private void AddToChain(int at, int fragment)
    {
        if (at == _chain.Length)
        {
            int size = Math.Min(at * 2, MaxEffectChain + 2);
            Array.Resize(ref _chain, size);
            _chainDx = new double[size];
            _chainDy = new double[size];
            _chainStuckX = new double[size];
            _chainStuckY = new double[size];
            _chainMoves = new bool[size];
            _chainMatrix = new System.Numerics.Matrix4x4[size];
        }

        _chain[at] = fragment;
    }

    // Collects the effectful fragments that apply to f: itself first when it is one, then the chain of effectful containing blocks.
    private int GatherChain(int f, out bool selfFirst)
    {
        int count = 0;
        selfFirst = false;
        if (IsEffect(f))
        {
            AddToChain(count++, f);
            selfFirst = true;
        }

        for (int a = _effectParent[f]; a >= 0; a = _effectParent[a])
        {
            if (count >= MaxEffectChain)
            {
                return -1;
            }

            AddToChain(count++, a);
        }

        return count;
    }

    private static bool HasInset(Length l) => l.Kind is LengthKind.Px or LengthKind.Percent or LengthKind.Calc;

    private static double InsetOf(Length l, double basis) => HasInset(l) ? l.Resolve(basis) : double.NaN;

    // CSS Position 3 §3.4: the shift of each sticky box on the chain (outermost first, so a nested box sticks within its already shifted
    // container); everything else shifts by 0. A scroll container ends the accumulation: the boxes inside it stick to its scrollport.
    private void ComputeStickyShifts(int count)
    {
        double bx = 0, by = 0;
        for (int k = count - 1; k >= 0; k--)
        {
            int a = _chain[k];
            double dx = 0, dy = 0;
            if ((_flags[a] & FlagSticky) != 0)
            {
                StickyShift(a, k, count, bx, by, out dx, out dy);
                bx += dx;
                by += dy;
            }

            if ((_flags[a] & FlagAnchorShift) != 0)
            {
                // Anchor Positioning 1 §3.5: the box follows the scrolling of its default anchor (the same shift the painter applies).
                AnchorShift(a, out double ax, out double ay);
                dx += ax;
                dy += ay;
            }

            _chainDx[k] = dx;
            _chainDy[k] = dy;
            if ((_flags[a] & FlagScroller) != 0)
            {
                bx = by = 0;
            }

            _chainStuckX[k] = bx;
            _chainStuckY[k] = by;
        }

        _stickyTotalX = bx;
        _stickyTotalY = by;
    }

    private double _stickyTotalX, _stickyTotalY;

    private void AnchorShift(int f, out double dx, out double dy)
    {
        dx = dy = 0;
        int box = _tree.ScrollShiftBoxOf(f);
        int a = box < 0 || _scroll is null ? -1 : _tree.FirstFragmentOfBox(box);
        if (a < 0)
        {
            return;
        }

        AnchorScroll.Of(_tree, _scroll!, a, _containing[f], (_flags[f] & FlagFixed) != 0, _vpSource, _vw, _vh, out double sx, out double sy);
        (double usedX, double usedY) = _tree.ScrollShiftUsedOf(f);
        int axes = _tree.ScrollShiftAxesOf(f);
        dx = (axes & 1) != 0 ? sx - usedX : 0;
        dy = (axes & 2) != 0 ? sy - usedY : 0;
    }

    /// <summary>The distance sticky positioning (CSS Position 3 §3.4) currently shifts a fragment from where layout put it, counting the sticky boxes it sits in; (0, 0) for one that is not shifted.</summary>
    internal void StickyShiftOf(int fragment, out double dx, out double dy)
    {
        EnsureAt(fragment);
        dx = dy = 0;
        int count = GatherChain(fragment, out _);
        if (count < 0)
        {
            return;
        }

        ComputeStickyShifts(count);
        dx = _stickyTotalX;
        dy = _stickyTotalY;
    }

    /// <summary>How far sticky positioning and default scroll shifts (CSS Anchor Positioning 1 §3.3) currently carry a fragment from where layout put it.</summary>
    internal void ShiftOf(int fragment, out double dx, out double dy)
    {
        StickyShiftOf(fragment, out dx, out dy);
        for (int f = fragment; f >= 0 && _tree.AnyScrollShift; f = _tree.ParentOf(f))
        {
            if ((_flags[f] & FlagAnchorShift) != 0)
            {
                AnchorShift(f, out double ax, out double ay);
                dx += ax;
                dy += ay;
            }
        }
    }

    private void StickyShift(int a, int k, int count, double bx, double by, out double dx, out double dy)
    {
        dx = dy = 0;
        int p = StickyPositioning.ContainingBlockOf(_tree, a);
        if (p < 0)
        {
            return;
        }

        int across = StickyScrollerOf(a, vertical: false), down = StickyScrollerOf(a, vertical: true);
        if (!StickyPortOf(a, across, out Rect port, out double sx, out double sy))
        {
            return;
        }

        if (down != across)
        {
            if (!StickyPortOf(a, down, out Rect other, out _, out sy))
            {
                return;
            }

            port = new Rect(port.X, other.Y, port.Width, other.Height);
        }

        ref readonly ComputedValues v = ref _boxes.Make(_tree.BoxOf(a)).Values;
        double top = InsetOf(v.Top, port.Height), bottom = InsetOf(v.Bottom, port.Height);
        double left = InsetOf(v.Left, port.Width), right = InsetOf(v.Right, port.Width);
        Rect pb = _tree.BorderBoxOf(p);
        Insets pBorder = _tree.BorderOf(p);
        Insets pPad = _tree.PaddingOf(p);
        double cbW = Math.Max(0, pb.Width - pBorder.Horizontal - pPad.Horizontal);
        double cbH = Math.Max(0, pb.Height - pBorder.Vertical - pPad.Vertical), cbRectW = cbW;
        double fromX = 0, fromY = 0;
        // A box whose containing block is the scroll container itself is held to the container's scrollable overflow, not to the content box
        // that scrolls away under it (the content box is only the first screenful).
        if (p == across && across >= 0)
        {
            cbRectW = Math.Max(cbW, port.Width + (_range[across].MaxX - _range[across].MinX));
            fromX = _range[across].MinX;
        }

        if (p == down && down >= 0)
        {
            cbH = Math.Max(cbH, port.Height + (_range[down].MaxY - _range[down].MinY));
            fromY = _range[down].MinY;
        }

        var cb = new Rect(_absX[p] + pBorder.Left + pPad.Left + fromX, _absY[p] + pBorder.Top + pPad.Top + fromY, cbRectW, cbH);
        Rect bb = _tree.BorderBoxOf(a);
        var box = new Rect(_absX[a], _absY[a], bb.Width, bb.Height);
        // The containing block has moved only by what the sticky boxes from it outward moved: one between it and the box moves the box alone.
        double cbx = 0, cby = 0;
        for (int i = k + 1; i < count; i++)
        {
            if (_chain[i] == p)
            {
                (cbx, cby) = (_chainStuckX[i], _chainStuckY[i]);
                break;
            }
        }

        StickyPositioning.ReversedAxes(in _boxes.Make(_tree.BoxOf(p)).Values, out bool endX, out bool endY);
        StickyPositioning.Offset(
            box.Translate(bx, by), MarginOf(v.MarginTop, cbW), MarginOf(v.MarginRight, cbW), MarginOf(v.MarginBottom, cbW), MarginOf(v.MarginLeft, cbW),
            cb.Translate(cbx, cby), port, sx, sy, top, right, bottom, left, out dx, out dy, endX, endY);
    }

    private int StickyScrollerOf(int a, bool vertical)
    {
        for (int c = _containing[a]; c >= 0; c = _containing[c])
        {
            if ((_flags[c] & FlagScroller) != 0 && StickyPositioning.ScrollsAlong(in _boxes.Make(_tree.BoxOf(c)).Values, vertical))
            {
                return c;
            }
        }

        return -1;
    }

    // The view a sticky box stays within, and how far it is scrolled: from a scroll container, or the viewport.
    private bool StickyPortOf(int a, int s, out Rect port, out double sx, out double sy)
    {
        sx = sy = 0;
        if (s < 0)
        {
            port = new Rect(0, 0, _vw, _vh);
            if (!(_vw > 0) || !(_vh > 0))
            {
                return false;
            }

            if (_vpRange.CanScroll && _scroll is not null && !InFixedChain(a))
            {
                sx = _vpRange.ClampX(_scroll.ViewportX);
                sy = _vpRange.ClampY(_scroll.ViewportY);
            }

            return true;
        }

        Rect sb = _tree.BorderBoxOf(s);
        Insets si = _tree.BorderOf(s);
        // The insets are measured from the scroll container's content edges: its padding keeps a stuck box clear of the container's border
        // edge, the way a box that is not stuck is (the interoperable reading of the scrollport in CSS Position 3 section 3.4).
        Insets sPad = _tree.PaddingOf(s);
        ScrollbarBits.PhysicalGuttersOf(_boxes, _tree.BoxOf(s), in _boxes.Make(_tree.BoxOf(s)).Values, out double gl, out double gr, out double gb);
        port = new Rect(_absX[s] + si.Left + gl + sPad.Left, _absY[s] + si.Top + sPad.Top, Math.Max(0, sb.Width - si.Horizontal - gl - gr - sPad.Horizontal), Math.Max(0, sb.Height - si.Vertical - gb - sPad.Vertical));
        if ((_flags[s] & FlagScrollable) != 0)
        {
            ScrollOffset(s, out sx, out sy);
        }

        return true;
    }

    private static double MarginOf(Length l, double basis)
    {
        double m = HasInset(l) ? l.Resolve(basis) : 0;
        return double.IsNaN(m) ? 0 : m;
    }

    private void ScrollOffset(int a, out double x, out double y)
    {
        ScrollRange r = _range[a];
        int bi = _tree.BoxOf(a);
        x = r.ClampX(_scroll!.RequestedX(_tree.Boxes, bi));
        y = r.ClampY(_scroll.RequestedY(_tree.Boxes, bi));
    }

    private bool TransformOf(int a, out System.Numerics.Matrix4x4 m)
    {
        if (!_remembering)
        {
            return ComputeTransform(a, out m);
        }

        if (!_transforms.TryGetValue(a, out (bool Has, System.Numerics.Matrix4x4 Matrix) known))
        {
            known.Has = ComputeTransform(a, out known.Matrix);
            _transforms.Add(a, known);
        }

        m = known.Matrix;
        return known.Has;
    }

    private bool ComputeOwnTransform(int a, out System.Numerics.Matrix4x4 m)
    {
        ref readonly ComputedValues v = ref _boxes.Make(_tree.BoxOf(a)).Values;
        Rect bb = _tree.BorderBoxOf(a);
        Insets bd = _tree.BorderOf(a);
        Insets pd = _tree.PaddingOf(a);
        var border = new RectF((float)_absX[a], (float)_absY[a], (float)bb.Width, (float)bb.Height);
        var content = new RectF((float)(_absX[a] + bd.Left + pd.Left), (float)(_absY[a] + bd.Top + pd.Top),
            (float)Math.Max(0, bb.Width - bd.Horizontal - pd.Horizontal), (float)Math.Max(0, bb.Height - bd.Vertical - pd.Vertical));
        MotionContext motion = v.HasOffsetPath ? MotionContextOf(a, in v) : default;
        return TransformGeometry.Compute(in v, in border, in content, in motion, _motionScratch, out m);
    }

    private readonly MotionScratch _motionScratch = new();

    // The boxes of the element that establishes a's containing block for its offset path (the same choice the painter makes): the nearest
    // non-anonymous ancestor box, or for an absolute box the nearest positioned or transformed one; the viewport for the initial
    // containing block and for a fixed box outside any transformed ancestor.
    private Dictionary<string, string>? ShapesOf(int a) =>
        _boxes.Make(_tree.BoxOf(a)).Node.Tree is { OffsetShapes.Count: > 0 } t ? t.OffsetShapes : null;

    private MotionContext MotionContextOf(int a, in ComputedValues v)
    {
        int cb = -1;
        bool fixedOutside = v.Position == PositionKind.Fixed;
        for (int p = _tree.ParentOf(a); p >= 0; p = _tree.ParentOf(p))
        {
            if ((FragmentKind)_tree.KindOf(p) != FragmentKind.Box)
            {
                continue;
            }

            Box pb = _boxes.Make(_tree.BoxOf(p));
            if (pb.IsAnonymous)
            {
                continue;
            }

            if (v.Position == PositionKind.Fixed)
            {
                if (pb.Values.CreatesTransformContext)
                {
                    cb = p;
                    fixedOutside = false;
                    break;
                }

                continue;
            }

            if (v.Position != PositionKind.Absolute || pb.Values.Position != PositionKind.Static || pb.Values.CreatesTransformContext || p == 0)
            {
                cb = p;
                break;
            }
        }

        bool icb = (cb < 0 && (fixedOutside || v.Position == PositionKind.Absolute))
            || (cb == 0 && v.Position == PositionKind.Absolute && _boxes.Make(_tree.BoxOf(0)).Values.Position == PositionKind.Static && !_boxes.Make(_tree.BoxOf(0)).Values.CreatesTransformContext);
        if (icb || cb < 0)
        {
            var vp = new RectF(0, 0, (float)_vw, (float)_vh);
            return new MotionContext(in vp, in vp, in vp, default) { Shapes = ShapesOf(a) };
        }

        ref readonly ComputedValues cv = ref _boxes.Make(_tree.BoxOf(cb)).Values;
        Rect bb = _tree.BorderBoxOf(cb);
        Insets bd = _tree.BorderOf(cb);
        Insets pd = _tree.PaddingOf(cb);
        double ax = _absX[cb], ay = _absY[cb];
        var border = new RectF((float)ax, (float)ay, (float)bb.Width, (float)bb.Height);
        var padding = new RectF((float)(ax + bd.Left), (float)(ay + bd.Top), (float)Math.Max(0, bb.Width - bd.Horizontal), (float)Math.Max(0, bb.Height - bd.Vertical));
        var content = new RectF((float)(ax + bd.Left + pd.Left), (float)(ay + bd.Top + pd.Top),
            (float)Math.Max(0, bb.Width - bd.Horizontal - pd.Horizontal), (float)Math.Max(0, bb.Height - bd.Vertical - pd.Vertical));
        CornerRadii radii = Painter.ResolveBorderRadii(in cv, bb.Width, bb.Height);
        if (Painter.ShapedCornerRadii(in cv, radii, bb.Width, bb.Height, out CornerRadii shaped, out CornerKs ks))
        {
            return new MotionContext(in border, in padding, in content, in shaped) { Shapes = ShapesOf(a), Ks = ks };
        }

        return new MotionContext(in border, in padding, in content, in radii) { Shapes = ShapesOf(a) };
    }

    private bool InverseTransform(int a, ref double qx, ref double qy)
    {
        // No transform (the value ended at none since the index was made) maps a point to itself; one that cannot be inverted takes no hit.
        if (HiddenBack(a))
        {
            return false;
        }

        if (!TransformOf(a, out System.Numerics.Matrix4x4 m))
        {
            return true;
        }

        if (!TransformGeometry.UnmapPoint(in m, (float)qx, (float)qy, out float ox, out float oy))
        {
            return false;
        }

        qx = ox;
        qy = oy;
        return true;
    }

    // CSS Overflow 3 §3: content is clipped to the padding box (with the rounded inner edge), on the axes that clip.
    // Whether a point (in the fragment's layout space) is inside its clip-path.
    private bool InsideClipPath(int a, double qx, double qy)
    {
        ClipPathSpec cp = _boxes.Make(_tree.BoxOf(a)).Values.ClipPath;
        Rect bb = _tree.BorderBoxOf(a);
        Insets border = _tree.BorderOf(a);
        Insets pad = _tree.PaddingOf(a);
        double x = _absX[a], y = _absY[a], w = bb.Width, h = bb.Height;
        if (cp.Box is GeometryBox.PaddingBox or GeometryBox.ContentBox or GeometryBox.FillBox)
        {
            x += border.Left;
            y += border.Top;
            w = Math.Max(0, w - border.Horizontal);
            h = Math.Max(0, h - border.Vertical);
        }

        if (cp.Box is GeometryBox.ContentBox or GeometryBox.FillBox)
        {
            x += pad.Left;
            y += pad.Top;
            w = Math.Max(0, w - pad.Horizontal);
            h = Math.Max(0, h - pad.Vertical);
        }

        bool InRect(double rx, double ry, double rw, double rh) => qx >= rx && qx < rx + rw && qy >= ry && qy < ry + rh;
        if (cp.Kind != ClipPathKind.Shape)
        {
            return cp.Kind switch
            {
                ClipPathKind.Box => InRect(x, y, w, h),
                ClipPathKind.Reference => InsideClipReference(a, cp, qx - x, qy - y, w, h),
                _ => true,
            };
        }

        if (cp.Shape is ShapeKind.Path or ShapeKind.ShapeFunction || (cp.Shape is ShapeKind.Inset or ShapeKind.Rect or ShapeKind.Xywh && cp.Radii.Length == 8))
        {
            return InsideShapePath(cp, qx - x, qy - y, w, h);
        }

        switch (cp.Shape)
        {
            case ShapeKind.Inset:
            {
                double t = cp.Lengths[0].ResolveOr(h, 0), rt = cp.Lengths[1].ResolveOr(w, 0), b = cp.Lengths[2].ResolveOr(h, 0), l = cp.Lengths[3].ResolveOr(w, 0);
                if (l + rt > w && l + rt > 0)
                {
                    double k = w / (l + rt);
                    l *= k;
                    rt *= k;
                }

                if (t + b > h && t + b > 0)
                {
                    double k = h / (t + b);
                    t *= k;
                    b *= k;
                }

                return InRect(x + l, y + t, Math.Max(0, w - l - rt), Math.Max(0, h - t - b));
            }

            case ShapeKind.Rect:
            {
                double t = cp.Lengths[0].IsAuto ? 0 : cp.Lengths[0].ResolveOr(h, 0), l = cp.Lengths[3].IsAuto ? 0 : cp.Lengths[3].ResolveOr(w, 0);
                double rt = cp.Lengths[1].IsAuto ? w : cp.Lengths[1].ResolveOr(w, 0), b = cp.Lengths[2].IsAuto ? h : cp.Lengths[2].ResolveOr(h, 0);
                rt = Math.Max(rt, l);
                b = Math.Max(b, t);
                return InRect(x + l, y + t, rt - l, b - t);
            }

            case ShapeKind.Xywh:
                return InRect(x + cp.Lengths[0].ResolveOr(w, 0), y + cp.Lengths[1].ResolveOr(h, 0), Math.Max(0, cp.Lengths[2].ResolveOr(w, 0)), Math.Max(0, cp.Lengths[3].ResolveOr(h, 0)));
            case ShapeKind.Circle:
            case ShapeKind.Ellipse:
            {
                double cx = x + cp.Center.X.Resolve(w), cy = y + cp.Center.Y.Resolve(h);
                double dl = cx - x, dr = x + w - cx, dt = cy - y, db = y + h - cy;
                double rx, ry;
                if (cp.Shape == ShapeKind.Circle)
                {
                    rx = ry = cp.RadiusKeyX == 0
                        ? cp.Lengths[0].ResolveOr(Math.Sqrt((w * w) + (h * h)) / Math.Sqrt(2), 0)
                        : Painter.RadialKeyword(cp.RadiusKeyX, dl, dr, dt, db, 2);
                }
                else
                {
                    rx = cp.RadiusKeyX == 0 ? cp.Lengths[0].ResolveOr(w, 0) : Painter.RadialKeyword(cp.RadiusKeyX, dl, dr, dt, db, 0);
                    ry = cp.RadiusKeyY == 0 ? cp.Lengths[1].ResolveOr(h, 0) : Painter.RadialKeyword(cp.RadiusKeyY, dl, dr, dt, db, 1);
                }

                if (!(rx > 0) || !(ry > 0))
                {
                    return false;
                }

                double ux = (qx - cx) / rx, uy = (qy - cy) / ry;
                return (ux * ux) + (uy * uy) <= 1;
            }

            case ShapeKind.Polygon:
            {
                int n = cp.Points.Length / 2;
                if (n < 3)
                {
                    return false;
                }

                // Crossing number for even-odd, winding number for nonzero (CSS Shapes 1 §3.1.2).
                int crossings = 0, winding = 0;
                double px = x + cp.Points[(n - 1) * 2].ResolveOr(w, 0), py = y + cp.Points[((n - 1) * 2) + 1].ResolveOr(h, 0);
                for (int i = 0; i < n; i++)
                {
                    double ex = x + cp.Points[i * 2].ResolveOr(w, 0), ey = y + cp.Points[(i * 2) + 1].ResolveOr(h, 0);
                    if ((py <= qy) != (ey <= qy))
                    {
                        double side = ((ex - px) * (qy - py)) - ((qx - px) * (ey - py));
                        if (ey > py)
                        {
                            if (side > 0)
                            {
                                winding++;
                            }
                        }
                        else if (side < 0)
                        {
                            winding--;
                        }

                        // The edge crosses the horizontal line through the point: count it when the point is left of the crossing.
                        double cross = px + ((qy - py) / (ey - py) * (ex - px));
                        if (qx < cross)
                        {
                            crossings++;
                        }
                    }

                    px = ex;
                    py = ey;
                }

                return cp.EvenOdd ? (crossings & 1) != 0 : winding != 0;
            }

            default:
                return InRect(x, y, w, h);
        }
    }

    private bool InsideClip(int a, double qx, double qy)
    {
        Box box = _boxes.Make(_tree.BoxOf(a));
        ref readonly ComputedValues v = ref box.Values;
        Rect bb = _tree.BorderBoxOf(a);
        Insets border = _tree.BorderOf(a);
        double x = _absX[a] + border.Left;
        double y = _absY[a] + border.Top;
        double w = Math.Max(0, bb.Width - border.Horizontal);
        double h = Math.Max(0, bb.Height - border.Vertical);
        if (ScrollbarBits.Applies(in v))
        {
            // The scrollbars are not part of what the content shows through: a point on one belongs to the scroll container, not to what is under it.
            ScrollbarBits.PhysicalGuttersOf(_boxes, _tree.BoxOf(a), in v, out double gutL, out double gutR, out double gutB);
            x += gutL;
            w = Math.Max(0, w - gutL - gutR);
            h = Math.Max(0, h - gutB);
        }

        bool clipX = v.ClipMarginAppliesX, clipY = v.ClipMarginAppliesY;
        if ((clipX || clipY) && (v.OverflowClipMarginPx != 0 || v.OverflowClipMarginBox != ClipMarginBoxKind.PaddingBox))
        {
            // Overflow 4 §3.2: overflow-clip-margin moves the clip edge outward from the chosen box.
            Insets pad = _tree.PaddingOf(a);
            v.ClipMarginFor(v.OverflowX, out ClipMarginBoxKind bx, out double mx);
            v.ClipMarginFor(v.OverflowY, out ClipMarginBoxKind by, out double my);
            if (clipX)
            {
                if (bx == ClipMarginBoxKind.BorderBox)
                {
                    x = _absX[a];
                    w = bb.Width;
                }
                else if (bx == ClipMarginBoxKind.ContentBox)
                {
                    x += pad.Left;
                    w = Math.Max(0, w - pad.Horizontal);
                }

                x -= mx;
                w += 2 * mx;
            }

            if (clipY)
            {
                if (by == ClipMarginBoxKind.BorderBox)
                {
                    y = _absY[a];
                    h = bb.Height;
                }
                else if (by == ClipMarginBoxKind.ContentBox)
                {
                    y += pad.Top;
                    h = Math.Max(0, h - pad.Vertical);
                }

                y -= my;
                h += 2 * my;
            }

            return InAxis(qx, v.OverflowX, x, w, v.HasPaintContainment) && InAxis(qy, v.OverflowY, y, h, v.HasPaintContainment);
        }

        if (!InAxis(qx, v.OverflowX, x, w, v.HasPaintContainment) || !InAxis(qy, v.OverflowY, y, h, v.HasPaintContainment))
        {
            return false;
        }

        // CSS Borders 4 section 7.5.3: the inner border-shape clips overflow the way the padding edge's radii do.
        if (v.Ext.BorderShapeOuter is not null && v.OverflowX != OverflowKind.Visible && v.OverflowY != OverflowKind.Visible)
        {
            return ShapeProbe.BorderShapeContains(_tree, a, qx - _absX[a], qy - _absY[a], true);
        }

        // Backgrounds 3 §5.2: the padding edge's radii are the border-box radii reduced by the border widths.
        if (v.OverflowX != OverflowKind.Visible && v.OverflowY != OverflowKind.Visible)
        {
            Radii outer = ResolveRadii(in v, bb.Width, bb.Height, false, false);
            if (!outer.IsZero)
            {
                var inner = new Radii(
                    Math.Max(0, outer.Tlx - border.Left), Math.Max(0, outer.Tly - border.Top),
                    Math.Max(0, outer.Trx - border.Right), Math.Max(0, outer.Try - border.Top),
                    Math.Max(0, outer.Brx - border.Right), Math.Max(0, outer.Bry - border.Bottom),
                    Math.Max(0, outer.Blx - border.Left), Math.Max(0, outer.Bly - border.Bottom));
                return InRounded(qx - x, qy - y, w, h, inner);
            }
        }

        return true;
    }

    private static bool InAxis(double q, OverflowKind kind, double start, double length, bool paintContained) =>
        (kind == OverflowKind.Visible && !paintContained) || (q >= start && q < start + length);

    // ------------------------------------------------------------------ rounded boxes

    private readonly struct Radii
    {
        public Radii(double tlx, double tly, double trx, double tryy, double brx, double bry, double blx, double bly)
        {
            Tlx = tlx;
            Tly = tly;
            Trx = trx;
            Try = tryy;
            Brx = brx;
            Bry = bry;
            Blx = blx;
            Bly = bly;
        }

        public double Tlx { get; }

        public double Tly { get; }

        public double Trx { get; }

        public double Try { get; }

        public double Brx { get; }

        public double Bry { get; }

        public double Blx { get; }

        public double Bly { get; }

        public bool IsZero => Tlx <= 0 && Tly <= 0 && Trx <= 0 && Try <= 0 && Brx <= 0 && Bry <= 0 && Blx <= 0 && Bly <= 0;
    }

    private static double Radius(Length l, double basis)
    {
        double r = l.Kind is LengthKind.Px or LengthKind.Percent or LengthKind.Calc ? l.Resolve(basis) : 0;
        return r > 0 && r < 1e8 ? r : 0;
    }

    // Backgrounds 3 §5.1 and §5.5: percentages refer to the border box, and radii that overlap are scaled down together.
    // A box that continues from or into another fragment has square corners on that side (box-decoration-break: slice, §6).
    private static Radii ResolveRadii(in ComputedValues v, double w, double h, bool sliceStart, bool sliceEnd)
    {
        double tlx = Radius(v.BorderTopLeftRadius.Horizontal, w), tly = Radius(v.BorderTopLeftRadius.Vertical, h);
        double trx = Radius(v.BorderTopRightRadius.Horizontal, w), tryy = Radius(v.BorderTopRightRadius.Vertical, h);
        double brx = Radius(v.BorderBottomRightRadius.Horizontal, w), bry = Radius(v.BorderBottomRightRadius.Vertical, h);
        double blx = Radius(v.BorderBottomLeftRadius.Horizontal, w), bly = Radius(v.BorderBottomLeftRadius.Vertical, h);
        if (sliceStart)
        {
            tlx = tly = blx = bly = 0;
        }

        if (sliceEnd)
        {
            trx = tryy = brx = bry = 0;
        }

        double f = 1;
        f = ScaleFor(f, w, tlx + trx);
        f = ScaleFor(f, w, blx + brx);
        f = ScaleFor(f, h, tly + bly);
        f = ScaleFor(f, h, tryy + bry);
        return f < 1
            ? new Radii(tlx * f, tly * f, trx * f, tryy * f, brx * f, bry * f, blx * f, bly * f)
            : new Radii(tlx, tly, trx, tryy, brx, bry, blx, bly);
    }

    private static double ScaleFor(double f, double length, double sum) => sum > length && sum > 0 ? Math.Min(f, length / sum) : f;

    private static bool InRoundedBox(in ComputedValues v, double w, double h, double x, double y, bool sliceStart, bool sliceEnd)
    {
        Radii r = ResolveRadii(in v, w, h, sliceStart, sliceEnd);
        if (r.IsZero)
        {
            return true;
        }

        if (v.Ext.BorderShapeOuter is null && v.Ext.HasCornerShape)
        {
            var ks = new Painting.CornerKs(v.Ext.CornerK(0), v.Ext.CornerK(1), v.Ext.CornerK(2), v.Ext.CornerK(3));
            if (!ks.IsRound)
            {
                return InShapedCorners(r, ks, w, h, x, y);
            }
        }

        return InRounded(x, y, w, h, r);
    }

    // CSS Borders 4 §3.9.4: the point is inside the border contour, which has the shaped corners.
    private static bool InShapedCorners(Radii r, Painting.CornerKs ks, double w, double h, double x, double y)
    {
        if (!(x >= 0 && y >= 0 && x < w && y < h))
        {
            return false;
        }

        var cr = new Painting.CornerRadii((float)r.Tlx, (float)r.Tly, (float)r.Trx, (float)r.Try, (float)r.Brx, (float)r.Bry, (float)r.Blx, (float)r.Bly);
        double s = Painting.CornerContour.OppositeScale(w, h, in cr, in ks);
        if (s < 1)
        {
            float f = (float)s;
            cr = new Painting.CornerRadii(cr.TopLeftX * f, cr.TopLeftY * f, cr.TopRightX * f, cr.TopRightY * f, cr.BottomRightX * f, cr.BottomRightY * f, cr.BottomLeftX * f, cr.BottomLeftY * f);
        }

        var path = new Painting.PathBuffer();
        Painting.CornerContour.Append(path, 0, 0, w, h, in cr, in ks, 0, 0, 0, 0);
        ReadOnlySpan<float> co = path.Coords;
        int n = co.Length / 2;
        bool inside = false;
        for (int i = 0, j = n - 1; i < n; j = i++)
        {
            double xi = co[i * 2], yi = co[(i * 2) + 1], xj = co[j * 2], yj = co[(j * 2) + 1];
            if ((yi > y) != (yj > y) && x < ((xj - xi) * (y - yi) / (yj - yi)) + xi)
            {
                inside = !inside;
            }
        }

        return inside;
    }

    // x and y are relative to the rectangle's top-left corner.
    private static bool InRounded(double x, double y, double w, double h, Radii r)
    {
        if (!(x >= 0 && y >= 0 && x < w && y < h))
        {
            return false;
        }

        return InCorner(x, y, r.Tlx, r.Tly, r.Tlx, r.Tly)
            && InCorner(w - x, y, r.Trx, r.Try, r.Trx, r.Try)
            && InCorner(w - x, h - y, r.Brx, r.Bry, r.Brx, r.Bry)
            && InCorner(x, h - y, r.Blx, r.Bly, r.Blx, r.Bly);
    }

    // The point is measured from the corner; inside the corner square it must lie within the quarter ellipse.
    private static bool InCorner(double dx, double dy, double rx, double ry, double cx, double cy)
    {
        if (rx <= 0 || ry <= 0 || dx >= cx || dy >= cy)
        {
            return true;
        }

        double ex = (cx - dx) / rx;
        double ey = (cy - dy) / ry;
        return (ex * ex) + (ey * ey) <= 1;
    }

    // ------------------------------------------------------------------ text positions

    /// <summary>
    /// The text position a caret placed at a viewport point would take (CSSOM View, <c>caretPositionFromPoint</c>): over text it is the position
    /// under the point; elsewhere the point snaps to the nearest line of the nearest block with text. A point in the gap between blocks takes the
    /// start of the next block, one past the last block takes the end of its last line, and one beside a line takes the nearest edge of
    /// the line's text. Only the viewport scroll is undone: text inside scrolled boxes or transforms is found by its own hit.
    /// </summary>
    internal bool CaretHit(double x, double y, out HitResult result)
    {
        if (HitTest(x, y, out result) && result.IsText)
        {
            return true;
        }

        result = default;
        if (!(x >= 0 && y >= 0 && x < _vw && y < _vh))
        {
            return false;
        }

        double ax = x, ay = y;
        if (_vpRange.CanScroll && _scroll is not null)
        {
            ax += _vpRange.ClampX(_scroll.ViewportX);
            ay += _vpRange.ClampY(_scroll.ViewportY);
        }

        int f = 0;
        for (int depth = 0; depth < 4096; depth++)
        {
            int firstLine = -1;
            for (int c = _tree.FirstChildOf(f); c >= 0; c = _tree.NextSiblingOf(c))
            {
                if ((FragmentKind)_tree.KindOf(c) == FragmentKind.Line)
                {
                    firstLine = c;
                    break;
                }
            }

            if (firstLine >= 0)
            {
                return CaretInLines(f, ax, ay, out result);
            }

            // Block children that hold text. Children laid out side by side (flex and grid items, floats) share a vertical band, so a point
            // inside one child's box takes that child; otherwise the first child whose bottom is below the point (the point is in it or in the gap
            // before it), and among those sharing that band the one nearest the point horizontally.
            int pick = -1, last = -1, aside = -1;
            bool inside = false;
            double bestGap = double.PositiveInfinity;
            for (int c = _tree.FirstChildOf(f); c >= 0; c = _tree.NextSiblingOf(c))
            {
                FragmentKind k = (FragmentKind)_tree.KindOf(c);
                if (k is not (FragmentKind.Box or FragmentKind.Column) || FirstTextIn(c) < 0)
                {
                    continue;
                }

                Rect b = _tree.BorderBoxOf(c);
                double top = _absY[c];
                double left = _absX[c];
                double gap = ax < left ? left - ax : ax >= left + b.Width ? ax - (left + b.Width) : 0;

                // A float or positioned box beside the point is no part of the run of blocks the point stands in: a tall one, early in
                // the document, would otherwise take every gap between the paragraphs next to it.
                if (gap > 0 && IsOutOfFlow(c))
                {
                    aside = c;
                    continue;
                }

                last = c;
                if (ay >= top + b.Height)
                {
                    continue;
                }

                if (pick < 0)
                {
                    pick = c;
                    inside = ay >= top;
                    bestGap = gap;
                    if (!inside)
                    {
                        break;
                    }
                }
                else if (ay >= top && gap < bestGap)
                {
                    pick = c;
                    bestGap = gap;
                }
            }

            if (!inside)
            {
                // A child whose own box misses the point may still hold text under it: an absolutely positioned block, or content that
                // overflows a box with no height. The point then belongs to that text's block, not to the next one.
                int over = PickByTextExtent(f, ax, ay);
                if (over >= 0)
                {
                    f = over;
                    continue;
                }
            }

            if (pick < 0)
            {
                last = last >= 0 ? last : aside;
                return last >= 0 && CaretAtEdge(last, atEnd: true, out result);
            }

            if (!inside)
            {
                return CaretAtEdge(pick, atEnd: false, out result);
            }

            f = pick;
        }

        return false;
    }

    private bool IsOutOfFlow(int fragment)
    {
        int box = _tree.BoxOf(fragment);
        if (box < 0)
        {
            return false;
        }

        ref readonly ComputedValues v = ref _boxes.Make(box).Values;
        return v.Floating != FloatKind.None || v.Position is PositionKind.Absolute or PositionKind.Fixed;
    }

    // Among the block children of a fragment, the one whose text covers the point vertically (the nearest horizontally when several do), or -1.
    private int PickByTextExtent(int f, double ax, double ay)
    {
        int pick = -1;
        double bestGap = double.PositiveInfinity;
        for (int c = _tree.FirstChildOf(f); c >= 0; c = _tree.NextSiblingOf(c))
        {
            if ((FragmentKind)_tree.KindOf(c) is not (FragmentKind.Box or FragmentKind.Column))
            {
                continue;
            }

            double top = double.PositiveInfinity, bottom = double.NegativeInfinity, left = double.PositiveInfinity, right = double.NegativeInfinity;
            int i = _tree.FirstChildOf(c);
            while (i >= 0)
            {
                if ((FragmentKind)_tree.KindOf(i) == FragmentKind.Text && _tree.GlyphRunOf(i).IsValid)
                {
                    Rect tb = _tree.BorderBoxOf(i);
                    top = Math.Min(top, _absY[i]);
                    bottom = Math.Max(bottom, _absY[i] + tb.Height);
                    left = Math.Min(left, _absX[i]);
                    right = Math.Max(right, _absX[i] + tb.Width);
                }

                int d = _tree.FirstChildOf(i);
                if (d >= 0)
                {
                    i = d;
                    continue;
                }

                while (i >= 0 && i != c)
                {
                    int n = _tree.NextSiblingOf(i);
                    if (n >= 0)
                    {
                        i = n;
                        break;
                    }

                    i = _tree.ParentOf(i);
                }

                if (i == c)
                {
                    break;
                }
            }

            if (ay < top || ay >= bottom)
            {
                continue;
            }

            double gap = ax < left ? left - ax : ax >= right ? ax - right : 0;
            if (gap < bestGap && !(gap > 0 && IsOutOfFlow(c)))
            {
                pick = c;
                bestGap = gap;
            }
        }

        return pick;
    }

    // The first or last text fragment with glyphs under a fragment, or -1.
    private int FirstTextIn(int root)
    {
        int i = root;
        while (i >= 0)
        {
            if ((FragmentKind)_tree.KindOf(i) == FragmentKind.Text && _tree.GlyphRunOf(i).IsValid)
            {
                return i;
            }

            int c = _tree.FirstChildOf(i);
            if (c >= 0)
            {
                i = c;
                continue;
            }

            while (i >= 0 && i != root)
            {
                int next = _tree.NextSiblingOf(i);
                if (next >= 0)
                {
                    i = next;
                    break;
                }

                i = _tree.ParentOf(i);
            }

            if (i == root)
            {
                break;
            }
        }

        return -1;
    }

    // The caret in the lines of an inline formatting context: the line the point is on (the first below it when between lines, the last when
    // under them), then the text of that line nearest the point.
    private bool CaretInLines(int block, double ax, double ay, out HitResult result)
    {
        int line = -1;
        for (int c = _tree.FirstChildOf(block); c >= 0; c = _tree.NextSiblingOf(c))
        {
            if ((FragmentKind)_tree.KindOf(c) != FragmentKind.Line || FirstTextIn(c) < 0)
            {
                continue;
            }

            line = c;
            if (ay < _absY[c] + _tree.BorderBoxOf(c).Height)
            {
                break;
            }
        }

        if (line < 0)
        {
            result = default;
            return false;
        }

        bool below = ay >= _absY[line] + _tree.BorderBoxOf(line).Height;
        return CaretOnLine(line, ax, below, out result);
    }

    private bool CaretAtEdge(int block, bool atEnd, out HitResult result)
    {
        int target = block;
        int line = -1;
        while (target >= 0)
        {
            int pickLine = -1, pickBlock = -1;
            for (int c = _tree.FirstChildOf(target); c >= 0; c = _tree.NextSiblingOf(c))
            {
                FragmentKind k = (FragmentKind)_tree.KindOf(c);
                if (FirstTextIn(c) < 0)
                {
                    continue;
                }

                if (k == FragmentKind.Line)
                {
                    pickLine = c;
                }
                else if (k is FragmentKind.Box or FragmentKind.Column)
                {
                    pickBlock = c;
                }

                if (!atEnd)
                {
                    break;
                }
            }

            if (pickLine >= 0)
            {
                line = pickLine;
                break;
            }

            target = pickBlock;
        }

        if (line < 0)
        {
            result = default;
            return false;
        }

        // The start of a block is its first line's left edge, the end its last line's right edge.
        return CaretOnLine(line, atEnd ? 1e18 : -1e18, atEnd, out result);
    }

    // The offset in the text of a line nearest to an x position: inside a run it is the position under x, beside the line the nearest edge.
    // `beyond` forces the right edge of the line (a point under the last line takes the end of its text).
    private bool CaretOnLine(int line, double ax, bool beyond, out HitResult result)
    {
        int best = -1;
        double bestDist = double.PositiveInfinity;
        double minLeft = double.PositiveInfinity, maxRight = double.NegativeInfinity;
        int i = line;
        while (true)
        {
            int c = i == line || (FragmentKind)_tree.KindOf(i) != FragmentKind.Text ? _tree.FirstChildOf(i) : -1;
            if (c >= 0)
            {
                i = c;
            }
            else
            {
                while (i != line)
                {
                    int next = _tree.NextSiblingOf(i);
                    if (next >= 0)
                    {
                        i = next;
                        break;
                    }

                    i = _tree.ParentOf(i);
                }

                if (i == line)
                {
                    break;
                }
            }

            if ((FragmentKind)_tree.KindOf(i) == FragmentKind.Text && _tree.GlyphRunOf(i).IsValid)
            {
                double left = _absX[i], right = left + _tree.BorderBoxOf(i).Width;
                minLeft = Math.Min(minLeft, left);
                maxRight = Math.Max(maxRight, right);
                double d = ax < left ? left - ax : ax >= right ? ax - right : 0;
                if (beyond)
                {
                    d = -right;
                }

                if (d < bestDist)
                {
                    bestDist = d;
                    best = i;
                }
            }
        }

        if (best < 0)
        {
            result = default;
            return false;
        }

        if (!beyond && (ax < minLeft || ax >= maxRight) && LineIsRightToLeft(line))
        {
            // A point past the visual end of a right-to-left line is at the line's logical end, and one past its visual start at the logical
            // start, whichever run happens to sit at that edge (the left edge holds the last words of a right-to-left paragraph).
            best = LogicalEdgeRun(line, best, atLogicalEnd: ax < minLeft);
        }

        Box box = _boxes.Make(_tree.BoxOf(best));
        double w = _tree.BorderBoxOf(best).Width;
        double lx = Math.Clamp(ax - _absX[best], 0, w);
        int offset = TextOffsetAt(best, box, lx);
        if (!beyond && (ax < minLeft || ax >= maxRight) && LineIsRightToLeft(line))
        {
            int ts = _tree.TextStartOf(best);
            offset = ax < minLeft ? ts + _tree.TextLengthOf(best) : ts;
        }

        StyledNode element = ElementOf(best);
        result = new HitResult(element, _tree.Make(best), lx, 0, box.Node, offset);
        return true;
    }

    // Whether the text run touching a run's left or right edge on its line is a left-to-right one (false when there is none).
    private bool NeighbourIsLeftToRight(int line, int run, bool left)
    {
        double edge = left ? _absX[run] : _absX[run] + _tree.BorderBoxOf(run).Width;
        int i = line;
        while (true)
        {
            int c = i == line || (FragmentKind)_tree.KindOf(i) != FragmentKind.Text ? _tree.FirstChildOf(i) : -1;
            if (c >= 0)
            {
                i = c;
            }
            else
            {
                while (i != line)
                {
                    int next = _tree.NextSiblingOf(i);
                    if (next >= 0)
                    {
                        i = next;
                        break;
                    }

                    i = _tree.ParentOf(i);
                }

                if (i == line)
                {
                    return false;
                }
            }

            if (i != run && (FragmentKind)_tree.KindOf(i) == FragmentKind.Text && _tree.GlyphRunOf(i).IsValid)
            {
                double other = left ? _absX[i] + _tree.BorderBoxOf(i).Width : _absX[i];
                if (Math.Abs(other - edge) < 0.01 && _tree.TextLengthOf(i) > 0)
                {
                    return !_tree.GetGlyphRun(_tree.GlyphRunOf(i)).RightToLeft;
                }
            }
        }
    }

    private bool LineIsRightToLeft(int line)
    {
        int b = _tree.BoxOf(line);
        if (b < 0 && _tree.ParentOf(line) is int parent and >= 0)
        {
            b = _tree.BoxOf(parent);
        }

        return b >= 0 && _boxes.Make(b).Values.Direction == DirectionKind.Rtl;
    }

    // Among the text runs of a line that share the text node of `like`, the one whose text ends last (or starts first).
    private int LogicalEdgeRun(int line, int like, bool atLogicalEnd)
    {
        int node = _tree.BoxOf(like);
        int pick = like;
        int i = line;
        while (true)
        {
            int c = i == line || (FragmentKind)_tree.KindOf(i) != FragmentKind.Text ? _tree.FirstChildOf(i) : -1;
            if (c >= 0)
            {
                i = c;
            }
            else
            {
                while (i != line)
                {
                    int next = _tree.NextSiblingOf(i);
                    if (next >= 0)
                    {
                        i = next;
                        break;
                    }

                    i = _tree.ParentOf(i);
                }

                if (i == line)
                {
                    break;
                }
            }

            if ((FragmentKind)_tree.KindOf(i) == FragmentKind.Text && _tree.GlyphRunOf(i).IsValid && _tree.BoxOf(i) == node)
            {
                if (atLogicalEnd ? _tree.TextStartOf(i) + _tree.TextLengthOf(i) > _tree.TextStartOf(pick) + _tree.TextLengthOf(pick) : _tree.TextStartOf(i) < _tree.TextStartOf(pick))
                {
                    pick = i;
                }
            }
        }

        return pick;
    }

    // The caret offset nearest to a point on a text fragment: the edge of the glyph cluster under it that the point is closer to.
    private int TextOffsetAt(int f, Box box, double localX)
    {
        GlyphRunId id = _tree.GlyphRunOf(f);
        int start = _tree.TextStartOf(f);
        int end = start + _tree.TextLengthOf(f);
        if (!id.IsValid)
        {
            return start;
        }

        GlyphRun run = _tree.GetGlyphRun(id);
        ReadOnlySpan<double> xs = _tree.GlyphX(in run);
        ReadOnlySpan<int> clusters = _tree.GlyphClusters(in run);
        int count = xs.Length;
        if (count == 0)
        {
            return start;
        }

        double width = _tree.BorderBoxOf(f).Width;

        // Glyphs are in visual order, so glyph k covers [x[k], x[k+1]) on screen (the last to the fragment's end).
        int hit = count - 1;
        for (int k = 0; k < count; k++)
        {
            double right = k + 1 < count ? xs[k + 1] : width;
            if (localX < right)
            {
                hit = k;
                break;
            }
        }

        double left = xs[hit];
        double rightEdge = hit + 1 < count ? xs[hit + 1] : width;
        bool nearerStart = localX < left + ((rightEdge - left) / 2);
        int cluster = Math.Clamp(clusters[hit], start, end);

        // The cluster spans from its own offset to the next larger cluster offset in the run (or the end of the text shown).
        int next = end;
        for (int k = 0; k < count; k++)
        {
            int c = clusters[k];
            if (c > cluster && c < next)
            {
                next = c;
            }
        }

        bool leadingIsStart = !run.RightToLeft;
        int offset = nearerStart == leadingIsStart ? cluster : next;
        return run.RightToLeft ? offset : BidiEdgeOffset(f, start, end, offset);
    }

    // A left-to-right run inside a right-to-left line: where it meets the line's edge or a right-to-left run, the position at its outer
    // edge is the one of that neighbour, so the run's left edge reads as its logical end and its right edge as its logical start
    // (Chrome 156: in an rtl paragraph ending in Latin text, the left edge of that text is offset 13 of 13, its right edge offset 10).
    private int BidiEdgeOffset(int f, int start, int end, int offset)
    {
        if (end <= start || (offset != start && offset != end))
        {
            return offset;
        }

        int line = _tree.ParentOf(f);
        while (line >= 0 && (FragmentKind)_tree.KindOf(line) != FragmentKind.Line)
        {
            line = _tree.ParentOf(line);
        }

        if (line < 0 || !LineIsRightToLeft(line))
        {
            return offset;
        }

        if (offset == start && !NeighbourIsLeftToRight(line, f, left: true))
        {
            return end;
        }

        return offset == end && !NeighbourIsLeftToRight(line, f, left: false) ? start : offset;
    }

    // ------------------------------------------------------------------ layout space to viewport space

    /// <summary>
    /// Maps a rectangle given in a fragment's absolute layout space to its bounding box in the viewport: scroll offsets of the
    /// viewport and of scrolled ancestors are subtracted and 2D transforms applied (CSSOM View: the geometry
    /// <c>getBoundingClientRect</c> reports).
    /// </summary>
    /// <param name="fragment">The fragment whose chain of ancestors applies.</param>
    /// <param name="rect">A rectangle in absolute layout space, usually the fragment's border box.</param>
    /// <returns>The bounding box in viewport space.</returns>
    /// <exception cref="ArgumentException">The fragment is not in this tester's tree.</exception>
    public Rect ToViewport(Fragment fragment, Rect rect) => ToViewport(fragment, rect, ownTransform: true);

    // Without its own transform: a rectangle already given in the space the fragment is placed in.
    internal Rect ToViewport(Fragment fragment, Rect rect, bool ownTransform)
    {
        if (fragment.IsNull || !ReferenceEquals(fragment.Tree, _tree))
        {
            throw new ArgumentException("The fragment is not in this tree.", nameof(fragment));
        }

        EnsureAt(fragment.Index);

        int f = fragment.Index;
        int count = GatherChain(f, out bool selfFirst);
        ComputeStickyShifts(count);
        for (int k = 0; k < count; k++)
        {
            int a = _chain[k];
            _chainMoves[k] = (_flags[a] & FlagTransform) != 0 && (ownTransform || !(selfFirst && k == 0)) && TransformOf(a, out _chainMatrix[k]);
        }

        double minX = double.PositiveInfinity, minY = double.PositiveInfinity, maxX = double.NegativeInfinity, maxY = double.NegativeInfinity;
        for (int corner = 0; corner < 4; corner++)
        {
            double x = (corner & 1) == 0 ? rect.X : rect.Right;
            double y = (corner & 2) == 0 ? rect.Y : rect.Bottom;
            for (int k = 0; k < count; k++)
            {
                int a = _chain[k];
                bool self = selfFirst && k == 0;
                if (!self && (_flags[a] & FlagScrollable) != 0)
                {
                    ScrollOffset(a, out double sx, out double sy);
                    x -= sx;
                    y -= sy;
                }

                if (_chainMoves[k] && TransformGeometry.MapPoint(in _chainMatrix[k], (float)x, (float)y, out float tx, out float ty))
                {
                    x = tx;
                    y = ty;
                }

                x += _chainDx[k];
                y += _chainDy[k];

                if (a == 0 && _vpRange.CanScroll)
                {
                    x -= _vpRange.ClampX(_scroll!.ViewportX);
                    y -= _vpRange.ClampY(_scroll.ViewportY);
                }
            }

            minX = Math.Min(minX, x);
            maxX = Math.Max(maxX, x);
            minY = Math.Min(minY, y);
            maxY = Math.Max(maxY, y);
        }

        return new Rect(minX, minY, maxX - minX, maxY - minY);
    }

    /// <summary>
    /// The border box of a fragment in the layout space of the scroll container that scrolls it (-1: the viewport), with the transforms and
    /// sticky shifts between them applied and no scroll offset subtracted: where the box sits in the scrolled content.
    /// </summary>
    internal Rect BoundsWithinScroller(int fragment, int scroller)
    {
        EnsureAt(fragment);
        Rect box = AbsoluteBox(fragment);
        int count = GatherChain(fragment, out _);
        if (count < 0)
        {
            return box;
        }

        ComputeStickyShifts(count);
        double minX = double.PositiveInfinity, minY = double.PositiveInfinity, maxX = double.NegativeInfinity, maxY = double.NegativeInfinity;
        for (int corner = 0; corner < 4; corner++)
        {
            double x = (corner & 1) == 0 ? box.X : box.Right;
            double y = (corner & 2) == 0 ? box.Y : box.Bottom;
            for (int k = 0; k < count; k++)
            {
                int a = _chain[k];
                if (a == scroller)
                {
                    break;
                }

                if ((_flags[a] & FlagTransform) != 0)
                {
                    ForwardTransform(a, ref x, ref y);
                }

                x += _chainDx[k];
                y += _chainDy[k];
            }

            minX = Math.Min(minX, x);
            maxX = Math.Max(maxX, x);
            minY = Math.Min(minY, y);
            maxY = Math.Max(maxY, y);
        }

        return new Rect(minX, minY, maxX - minX, maxY - minY);
    }

    private void ForwardTransform(int a, ref double x, ref double y)
    {
        if (TransformOf(a, out System.Numerics.Matrix4x4 m) && TransformGeometry.MapPoint(in m, (float)x, (float)y, out float ox, out float oy))
        {
            x = ox;
            y = oy;
        }
    }

    // Whether a scroll container's content is shown away from where layout put it.
    internal bool IsScrolledAway(int fragment)
    {
        EnsureAt(fragment);
        if ((_flags[fragment] & FlagScrollable) == 0)
        {
            return false;
        }

        ScrollOffset(fragment, out double x, out double y);
        return x != 0 || y != 0;
    }

    // ------------------------------------------------------------------ scrolling support

    /// <summary>The fragment whose clip and scroll offset apply to <paramref name="fragment"/>: its containing block (the parent, or the positioned ancestor for absolutely positioned boxes); -1 for the viewport.</summary>
    internal int ContainingOf(int fragment)
    {
        EnsureAt(fragment);
        return _containing[fragment];
    }

    // IsFixedToViewport for use while the index is being built.
    private bool InFixedChain(int fragment)
    {
        for (int f = fragment; f >= 0; f = _containing[f])
        {
            if ((_flags[f] & FlagFixed) != 0 && _containing[f] < 0)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Whether the fragment is, or sits in, a fixed box whose containing block is the viewport, so that scrolling the viewport does not move it.</summary>
    internal bool IsFixedToViewport(int fragment)
    {
        EnsureAt(fragment);
        for (int f = fragment; f >= 0; f = _containing[f])
        {
            if ((_flags[f] & FlagFixed) != 0 && _containing[f] < 0)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Whether scrolling the viewport can bring a fragment into sight. A box fixed to the viewport stays where it is, unless it follows a
    /// default anchor that scrolls with the document (CSS Anchor Positioning 1 §3.5).
    /// </summary>
    internal bool ViewportScrollMoves(int fragment)
    {
        EnsureAt(fragment);
        for (int f = fragment; f >= 0; f = _containing[f])
        {
            if ((_flags[f] & FlagFixed) != 0 && _containing[f] < 0)
            {
                int box = _tree.AnyScrollShift ? _tree.ScrollShiftBoxOf(f) : -1;
                int anchor = box < 0 ? -1 : _tree.FirstFragmentOfBox(box);
                if (anchor < 0)
                {
                    return false;
                }

                // An anchor that is itself held by a fixed box does not move either.
                for (int a = anchor; a >= 0; a = _tree.ParentOf(a))
                {
                    if ((FragmentKind)_tree.KindOf(a) == FragmentKind.Box && _tree.BoxOf(a) >= 0 && _tree.Boxes.Make(_tree.BoxOf(a)).Values.Position == PositionKind.Fixed)
                    {
                        return false;
                    }
                }

                return true;
            }
        }

        return true;
    }

    /// <summary>A viewport point in a fragment's own layout space (undoing the scrolls and transforms above it); false when a clip above excludes it.</summary>
    internal bool MapPoint(int fragment, double x, double y, out double qx, out double qy)
    {
        EnsureBuilt();
        return MapToFragment(fragment, x, y, out qx, out qy);
    }

    /// <summary>Whether the fragment's box is a scroll container with a <c>scroll-snap-type</c>.</summary>
    internal bool IsSnapContainer(int fragment)
    {
        EnsureAt(fragment);
        return (_flags[fragment] & (FlagScroller | FlagSnap)) == (FlagScroller | FlagSnap);
    }

    internal bool IsScrollContainer(int fragment)
    {
        EnsureAt(fragment);
        return (_flags[fragment] & FlagScroller) != 0;
    }

    /// <summary>Whether the fragment's box clips its content (an <c>overflow</c> other than visible, not propagated to the viewport).</summary>
    internal bool ClipsContent(int fragment)
    {
        EnsureAt(fragment);
        return (_flags[fragment] & FlagClips) != 0;
    }

    internal ScrollRange RangeOf(int fragment)
    {
        EnsureAt(fragment);
        return _range[fragment];
    }

    internal ScrollRange ViewportRange
    {
        get
        {
            EnsureAt(0);
            return _vpRange;
        }
    }

    internal Rect AbsoluteBox(int fragment)
    {
        EnsureAt(fragment);
        Rect bb = _tree.BorderBoxOf(fragment);
        return new Rect(_absX[fragment], _absY[fragment], bb.Width, bb.Height);
    }

    internal void EnsureBuilt()
    {
        if (_tree.Count != _built || _tree.Version != _builtVersion || (_stylesMoved && (_has3D || IndexedStylesDiffer())))
        {
            // The index by place is made by the hit test that wants it.
            RebuildForQueries();
        }

        _stylesMoved = false;
    }
}
