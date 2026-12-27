using System.Text;
using OneRender.Style;
using OneRender.Tree;
using OneFont;
using RecursiveAI.OneHtml;

namespace OneRender.Layout;

/// <summary>
/// The fragment tree: what layout writes and paint, hit testing and tooling read. Each fragment is a piece of a box (or a
/// line, or a run of text) with its border box, resolved border and padding, scrollable overflow and, for text, its shaped
/// glyphs. Struct-of-arrays columns with <see cref="Fragment"/> handles; the engine appends fragments in tree order.
/// </summary>
/// <remarks>
/// <para>Coordinates: a fragment's offset is relative to the top-left of its parent fragment's border box. The root's offset
/// is relative to the origin of the document. Out-of-flow boxes are children of the fragment of their containing block.</para>
/// <para>The tree is retained: <see cref="Clear"/> keeps the storage, so laying out the same boxes again allocates nothing once warm.
/// Not thread-safe; one layout writes at a time.</para>
/// </remarks>
public sealed partial class FragmentTree
{
    private byte[] _kind = new byte[64];
    private byte[] _traits = new byte[64];
    private int[] _anchorBox = new int[64]; // 1 + the box a positioned fragment follows when that box's scroll container scrolls (default scroll shift); 0 for none
    private byte[] _anchorAxes = new byte[64]; // bit 0: the horizontal axis compensates, bit 1: the vertical one
    private double[] _anchorDx = new double[64]; // the scroll and sticky displacement of that box which layout used
    private double[] _anchorDy = new double[64];
    private int[] _box = new int[64];
    private int[] _parent = new int[64];
    private int[] _first = new int[64];
    private int[] _last = new int[64];
    private int[] _next = new int[64];
    private int[] _prev = new int[64];
    private int[] _nextOfBox = new int[64];
    private int[] _textStart = new int[64];
    private int[] _textLength = new int[64];
    private int[] _run = new int[64];
    private int[] _fragmentainer = new int[64];
    private double[] _x = new double[64];
    private double[] _y = new double[64];
    private double[] _w = new double[64];
    private double[] _h = new double[64];
    private double[] _baseline = new double[64];
    private (double Over, double Under)[] _lineEdge = new (double, double)[64];
    private int[] _boxFirst = [];
    private int[] _boxLast = [];
    private GlyphRun[] _runs = new GlyphRun[16];
    private int _runCount;
    private int[] _glyphId = new int[256];
    private double[] _glyphX = new double[256];
    private double[] _glyphY = new double[256];
    private int[] _glyphCluster = new int[256];
    private int _glyphCount;
    private int _count;

    /// <summary>Creates an empty fragment tree for the fragments of <paramref name="boxes"/>.</summary>
    /// <param name="boxes">The box tree whose boxes the fragments are pieces of.</param>
    public FragmentTree(BoxTree boxes)
    {
        ArgumentNullException.ThrowIfNull(boxes);
        Boxes = boxes;
    }

    /// <summary>The box tree the fragments belong to.</summary>
    public BoxTree Boxes { get; }

    /// <summary>The number of fragments.</summary>
    public int Count => _count;

    /// <summary>The number of glyph runs.</summary>
    public int GlyphRunCount => _runCount;

    private int _version;

    // Counts the times the contents were replaced; an index built over the tree is stale when this moved, even if the count did not.
    internal int Version => _version;

    /// <summary>The root fragment (the fragment of the root box), or the null handle when empty.</summary>
    public Fragment Root => _count == 0 ? default : new Fragment(this, 0);

    /// <summary>Removes every fragment and glyph run; keeps the storage. A layout calls this first.</summary>
    public void Clear()
    {
        _version++;
        _count = 0;
        _freeCount = 0;
        ReshapeVersion = -1;
        SlotsOutOfTreeOrder = false;
        _edCount = 0;
        _ovCount = 0;
        _copyShifted = false;
        DeferredRootFrame = FlowFrame.HorizontalTb;
        _runCount = 0;
        _glyphCount = 0;
        _garbageGlyphs = 0;
        _garbageRuns = 0;
        ClearTableBorders();
        ClearGapRules();
        ClearGridTracks();
        int n = Boxes.Count;
        if (_boxFirst.Length < n)
        {
            int size = Math.Max(n, _boxFirst.Length * 2);
            _boxFirst = new int[size];
            _boxLast = new int[size];
        }

        Array.Fill(_boxFirst, -1);
        Array.Fill(_boxLast, -1);
    }

    // ---- writing (used by layout) ----

    /// <summary>Appends the fragment of a box as the last child of <paramref name="parent"/>.</summary>
    /// <param name="parent">The parent fragment; the null handle for the root (only one root is allowed).</param>
    /// <param name="box">The box this is a piece of.</param>
    /// <param name="borderBox">The border box relative to the parent's border-box origin.</param>
    /// <returns>The new fragment.</returns>
    /// <exception cref="ArgumentException"><paramref name="parent"/> is not from this tree, or a second root is added, or <paramref name="box"/> is not from this tree's box tree.</exception>
    public Fragment AddBox(Fragment parent, Box box, Rect borderBox)
    {
        if (box.IsNull || !ReferenceEquals(box.Tree, Boxes))
        {
            throw new ArgumentException("The box does not belong to this tree's box tree.", nameof(box));
        }

        int i = Append(FragmentKind.Box, parent, box.Index, borderBox);
        if (_boxFirst.Length <= box.Index)
        {
            int old = _boxFirst.Length;
            int size = Math.Max(Math.Max(Boxes.Count, box.Index + 1), old * 2);
            Array.Resize(ref _boxFirst, size);
            Array.Resize(ref _boxLast, size);
            Array.Fill(_boxFirst, -1, old, size - old);
            Array.Fill(_boxLast, -1, old, size - old);
        }

        if (_boxLast[box.Index] >= 0)
        {
            _nextOfBox[_boxLast[box.Index]] = i;
        }
        else
        {
            _boxFirst[box.Index] = i;
        }

        _boxLast[box.Index] = i;
        return new Fragment(this, i);
    }

    /// <summary>Appends a line box as the last child of <paramref name="parent"/>.</summary>
    /// <param name="parent">The fragment of the block container that establishes the inline formatting context.</param>
    /// <param name="lineBox">The line box rectangle relative to the parent's border-box origin.</param>
    /// <param name="baseline">The distance from the top of the line box to its baseline, in px.</param>
    /// <returns>The new fragment.</returns>
    public Fragment AddLine(Fragment parent, Rect lineBox, double baseline)
    {
        int i = Append(FragmentKind.Line, parent, -1, lineBox);
        _baseline[i] = baseline;
        return new Fragment(this, i);
    }

    /// <summary>Appends a run of text as the last child of <paramref name="parent"/>.</summary>
    /// <param name="parent">The line or inline-box fragment the text is on.</param>
    /// <param name="textBox">The text box the text belongs to.</param>
    /// <param name="textStart">First UTF-16 offset of the box's text shown here.</param>
    /// <param name="textLength">Number of UTF-16 units shown here.</param>
    /// <param name="borderBox">The rectangle the run occupies, relative to the parent's border-box origin.</param>
    /// <param name="run">The shaped glyphs, or <see cref="GlyphRunId.None"/>.</param>
    /// <returns>The new fragment.</returns>
    public Fragment AddText(Fragment parent, Box textBox, int textStart, int textLength, Rect borderBox, GlyphRunId run)
    {
        if (textBox.IsNull || !ReferenceEquals(textBox.Tree, Boxes))
        {
            throw new ArgumentException("The box does not belong to this tree's box tree.", nameof(textBox));
        }

        int i = Append(FragmentKind.Text, parent, textBox.Index, borderBox);
        _textStart[i] = textStart;
        _textLength[i] = textLength;
        _run[i] = run.Index;
        return new Fragment(this, i);
    }

    /// <summary>Stores a run of shaped glyphs and returns its id.</summary>
    /// <param name="face">The face the glyph ids belong to.</param>
    /// <param name="fontSize">The font size in CSS px.</param>
    /// <param name="textStart">Start of the source text, as a UTF-16 offset into the text box's text.</param>
    /// <param name="textLength">Length of the source text in UTF-16 units.</param>
    /// <param name="rightToLeft">True for an odd bidi level.</param>
    /// <param name="glyphIds">Glyph ids in visual order.</param>
    /// <param name="x">Each glyph's origin x relative to the start of the text fragment, same length as <paramref name="glyphIds"/>.</param>
    /// <param name="y">Each glyph's origin y relative to the baseline, same length.</param>
    /// <param name="clusters">For each glyph the UTF-16 offset of its cluster in the source text, same length.</param>
    /// <exception cref="ArgumentException">The spans differ in length.</exception>
    public GlyphRunId AddGlyphRun(FontFace face, double fontSize, int textStart, int textLength, bool rightToLeft, ReadOnlySpan<int> glyphIds, ReadOnlySpan<double> x, ReadOnlySpan<double> y, ReadOnlySpan<int> clusters) =>
        AddGlyphRun(face, fontSize, textStart, textLength, rightToLeft, glyphIds, x, y, clusters, false, 0f);

    // The same, with what the painter fakes because the family lacks the face asked for: bold, and a slant in degrees (0 for none).
    internal GlyphRunId AddGlyphRun(FontFace face, double fontSize, int textStart, int textLength, bool rightToLeft, ReadOnlySpan<int> glyphIds, ReadOnlySpan<double> x, ReadOnlySpan<double> y, ReadOnlySpan<int> clusters, bool syntheticBold, float syntheticSlant, bool upright = false, Text.FontWait? wait = null)
    {
        ArgumentNullException.ThrowIfNull(face);
        if (x.Length != glyphIds.Length || y.Length != glyphIds.Length || clusters.Length != glyphIds.Length)
        {
            throw new ArgumentException("The glyph spans must have the same length.");
        }

        if (_runCount == _runs.Length)
        {
            Array.Resize(ref _runs, _runs.Length * 2);
        }

        if (_glyphCount + glyphIds.Length > _glyphId.Length)
        {
            int size = (int)Math.Min(Array.MaxLength, Math.Max((long)_glyphId.Length * 2, (long)_glyphCount + glyphIds.Length));
            Array.Resize(ref _glyphId, size);
            Array.Resize(ref _glyphX, size);
            Array.Resize(ref _glyphY, size);
            Array.Resize(ref _glyphCluster, size);
        }

        glyphIds.CopyTo(_glyphId.AsSpan(_glyphCount));
        x.CopyTo(_glyphX.AsSpan(_glyphCount));
        y.CopyTo(_glyphY.AsSpan(_glyphCount));
        clusters.CopyTo(_glyphCluster.AsSpan(_glyphCount));
        _runs[_runCount] = new GlyphRun(face, fontSize, _glyphCount, glyphIds.Length, textStart, textLength, rightToLeft) { SyntheticBold = syntheticBold, SyntheticSlant = syntheticSlant, Upright = upright, Wait = wait };
        _glyphCount += glyphIds.Length;
        return new GlyphRunId(_runCount++);
    }

    /// <summary>Sets the resolved border widths and padding of a fragment.</summary>
    /// <param name="fragment">A fragment of this tree.</param>
    /// <param name="border">Border widths in px.</param>
    /// <param name="padding">Padding in px.</param>
    public void SetEdges(Fragment fragment, Insets border, Insets padding)
    {
        Check(fragment);
        _srcOf[fragment.Index] = -1;
        PutBorder(fragment.Index, border);
        PutPadding(fragment.Index, padding);
    }

    /// <summary>Replaces the border box of a fragment, for layouts that learn a box's size after placing its children.</summary>
    /// <param name="fragment">A fragment of this tree.</param>
    /// <param name="borderBox">The new border box, relative to the parent's border-box origin.</param>
    public void SetBorderBox(Fragment fragment, Rect borderBox)
    {
        Check(fragment);
        int i = fragment.Index;
        _srcOf[i] = -1;
        _x[i] = borderBox.X;
        _y[i] = borderBox.Y;
        PutSize(i, borderBox.Width, borderBox.Height);
    }

    /// <summary>Sets the scrollable overflow area of a fragment, in the fragment's own coordinates.</summary>
    /// <param name="fragment">A fragment of this tree.</param>
    /// <param name="overflow">The overflow rectangle.</param>
    public void SetScrollableOverflow(Fragment fragment, Rect overflow)
    {
        Check(fragment);
        _srcOf[fragment.Index] = -1;
        PutOverflow(fragment.Index, overflow);
    }

    /// <summary>Sets the baseline of a fragment, measured from its border-box top; NaN means the box has none.</summary>
    /// <param name="fragment">A fragment of this tree.</param>
    /// <param name="baseline">The baseline offset in px, or NaN.</param>
    public void SetBaseline(Fragment fragment, double baseline)
    {
        Check(fragment);
        _srcOf[fragment.Index] = -1;
        _baseline[fragment.Index] = baseline;
    }

    /// <summary>
    /// Moves a fragment, with its subtree, to the end of another parent's children. Inline layout lays out atomic inline-level boxes
    /// before it knows which line and inline box they sit in, then moves them. The fragment keeps its rectangle; set the new one with
    /// <see cref="SetBorderBox"/>.
    /// </summary>
    /// <param name="fragment">A non-root fragment of this tree.</param>
    /// <param name="newParent">A fragment of this tree that is not inside <paramref name="fragment"/>'s subtree.</param>
    /// <exception cref="ArgumentException">A fragment is not from this tree, or <paramref name="fragment"/> is the root.</exception>
    public void Reparent(Fragment fragment, Fragment newParent)
    {
        Check(fragment);
        Check(newParent);
        int i = fragment.Index;
        int old = _parent[i];
        if (old < 0)
        {
            throw new ArgumentException("The root fragment cannot be moved.", nameof(fragment));
        }

        int prev = _prev[i];
        int next = _next[i];
        if (prev >= 0)
        {
            _next[prev] = next;
        }
        else
        {
            _first[old] = next;
        }

        if (next >= 0)
        {
            _prev[next] = prev;
        }
        else
        {
            _last[old] = prev;
        }

        int p = newParent.Index;
        _srcOf[i] = -1;
        _parent[i] = p;
        _next[i] = -1;
        _prev[i] = _last[p];
        if (_last[p] >= 0)
        {
            _next[_last[p]] = i;
        }
        else
        {
            _first[p] = i;
        }

        _last[p] = i;
    }

    /// <summary>Moves the last child of a fragment to stand just before another of its children, so paint order follows document order.</summary>
    internal void MoveLastBefore(int parent, int before)
    {
        int i = _last[parent];
        if (i < 0 || i == before || _parent[before] != parent)
        {
            return;
        }

        int prev = _prev[i];
        _last[parent] = prev;
        if (prev >= 0)
        {
            _next[prev] = -1;
        }
        else
        {
            _first[parent] = -1;
        }

        int bp = _prev[before];
        _prev[i] = bp;
        _next[i] = before;
        _prev[before] = i;
        if (bp >= 0)
        {
            _next[bp] = i;
        }
        else
        {
            _first[parent] = i;
        }
    }

    /// <summary>Moves the child fragment <paramref name="frag"/> to sit just after its sibling <paramref name="after"/>.</summary>
    internal void MoveAfter(int frag, int after)
    {
        if (frag == after || _parent[frag] != _parent[after] || _next[after] == frag)
        {
            return;
        }

        if (_next[after] >= 0)
        {
            MoveBefore(frag, _next[after]);
            return;
        }

        // Nothing follows: stand before it, then move it in front.
        MoveBefore(frag, after);
        MoveBefore(after, frag);
    }

    /// <summary>
    /// Takes a fragment and its subtree out of the tree, as if their boxes had produced none (the boxes' fragment lists forget them). Inline
    /// layout lays atomic inline-level boxes out before it knows where the lines end; those after a line-clamp container's clamp point
    /// (CSS Overflow 4 section 5.3.1) are dropped this way. The storage stays allocated until the tree is cleared.
    /// </summary>
    internal void Discard(Fragment fragment)
    {
        Check(fragment);
        int i = fragment.Index;
        int old = _parent[i];
        if (old < 0)
        {
            return;
        }

        int prev = _prev[i];
        int next = _next[i];
        if (prev >= 0)
        {
            _next[prev] = next;
        }
        else
        {
            _first[old] = next;
        }

        if (next >= 0)
        {
            _prev[next] = prev;
        }
        else
        {
            _last[old] = prev;
        }

        _srcOf[i] = -1;
        _parent[i] = -1;
        _next[i] = -1;
        _prev[i] = -1;
        // Forget the box fragments of the subtree: walk it without a stack, going down by first child and up by parent.
        int cur = i;
        while (true)
        {
            if ((FragmentKind)_kind[cur] == FragmentKind.Box)
            {
                ForgetBoxFragment(cur);
            }

            if (_first[cur] >= 0)
            {
                cur = _first[cur];
                continue;
            }

            while (cur != i && _next[cur] < 0)
            {
                cur = _parent[cur];
            }

            if (cur == i)
            {
                break;
            }

            cur = _next[cur];
        }
    }

    private void ForgetBoxFragment(int j)
    {
        int b = _box[j];
        if ((uint)b >= (uint)_boxFirst.Length || _boxFirst[b] < 0)
        {
            return;
        }

        if (_boxFirst[b] == j)
        {
            _boxFirst[b] = _nextOfBox[j];
            if (_boxLast[b] == j)
            {
                _boxLast[b] = -1;
            }

            return;
        }

        int c = _boxFirst[b];
        while (_nextOfBox[c] >= 0 && _nextOfBox[c] != j)
        {
            c = _nextOfBox[c];
        }

        if (_nextOfBox[c] == j)
        {
            _nextOfBox[c] = _nextOfBox[j];
            if (_boxLast[b] == j)
            {
                _boxLast[b] = c;
            }
        }
    }

    /// <summary>Marks how a fragment continues into or from its box's other fragments.</summary>
    /// <param name="fragment">A fragment of this tree.</param>
    /// <param name="traits">The flags.</param>
    public void SetTraits(Fragment fragment, FragmentTraits traits)
    {
        Check(fragment);
        if ((traits & FragmentTraits.Hidden) != 0)
        {
            AnyHidden = true;
        }

        _srcOf[fragment.Index] = -1;
        _traits[fragment.Index] = (byte)traits;
    }

    /// <summary>
    /// Remembers the end of the tree so a trial layout of one child can be undone with <see cref="Truncate"/>. Flex layout lays an
    /// item out to learn its size and then discards the fragments.
    /// </summary>
    /// <param name="parent">The fragment the trial adds its fragment to as a child; nothing else outside the trial may gain children before <see cref="Truncate"/>.</param>
    public FragmentMark Mark(Fragment parent)
    {
        Check(parent);
        return new FragmentMark(_count, _runCount, _glyphCount, parent.Index, _last[parent.Index], _copyShifted);
    }

    /// <summary>Like <see cref="Mark"/> for a trial that adds the root fragment (nothing is its parent yet).</summary>
    internal FragmentMark MarkRoot() => new(_count, _runCount, _glyphCount, -1, -1, _copyShifted);

    /// <summary>Removes every fragment, glyph run and glyph added since <paramref name="mark"/> was taken, keeping the storage.</summary>
    /// <param name="mark">A mark of this tree.</param>
    public void Truncate(FragmentMark mark)
    {
        for (int i = _count - 1; i >= mark.Count; i--)
        {
            if ((FragmentKind)_kind[i] != FragmentKind.Box)
            {
                continue;
            }

            int b = _box[i];
            if (_boxFirst[b] >= mark.Count)
            {
                _boxFirst[b] = -1;
                _boxLast[b] = -1;
            }
            else if (_boxLast[b] >= mark.Count)
            {
                int j = _boxFirst[b];
                while (_nextOfBox[j] >= 0 && _nextOfBox[j] < mark.Count)
                {
                    j = _nextOfBox[j];
                }

                _nextOfBox[j] = -1;
                _boxLast[b] = j;
            }
        }

        _count = mark.Count;
        _copyShifted = mark.Shifted;
        _runCount = mark.Runs;
        _glyphCount = mark.Glyphs;
        int p = mark.Parent;
        if (p < 0)
        {
            return;
        }

        _last[p] = mark.ParentLast;
        if (mark.ParentLast >= 0)
        {
            _next[mark.ParentLast] = -1;
        }
        else
        {
            _first[p] = -1;
        }
    }

    // ---- reading ----

    /// <summary>The first fragment of a box, or the null handle if layout produced none (for example for <c>display: none</c> boxes).</summary>
    /// <param name="box">A box of this tree's box tree.</param>
    public Fragment FragmentOf(Box box) =>
        box.IsNull || !ReferenceEquals(box.Tree, Boxes) || (uint)box.Index >= (uint)_boxFirst.Length ? default : Make(_boxFirst[box.Index]);

    /// <summary>Reads a glyph run.</summary>
    /// <param name="id">A valid id from this tree.</param>
    public GlyphRun GetGlyphRun(GlyphRunId id) => _runs[id.Index];

    /// <summary>The glyph ids of a run.</summary>
    /// <param name="run">A run from this tree.</param>
    public ReadOnlySpan<int> GlyphIds(in GlyphRun run) => new(_glyphId, run.GlyphStart, run.GlyphCount);

    /// <summary>The glyph origins' x offsets of a run, relative to the start of its text fragment.</summary>
    /// <param name="run">A run from this tree.</param>
    public ReadOnlySpan<double> GlyphX(in GlyphRun run) => new(_glyphX, run.GlyphStart, run.GlyphCount);

    /// <summary>The glyph origins' y offsets of a run, relative to the baseline.</summary>
    /// <param name="run">A run from this tree.</param>
    public ReadOnlySpan<double> GlyphY(in GlyphRun run) => new(_glyphY, run.GlyphStart, run.GlyphCount);

    /// <summary>For each glyph of a run, the UTF-16 offset of its cluster in the source text.</summary>
    /// <param name="run">A run from this tree.</param>
    public ReadOnlySpan<int> GlyphClusters(in GlyphRun run) => new(_glyphCluster, run.GlyphStart, run.GlyphCount);

    /// <summary>The offset of a fragment's border-box origin from the document origin: the sum of the offsets of the fragment and all its ancestors.</summary>
    /// <param name="fragment">A fragment of this tree.</param>
    public (double X, double Y) AbsoluteOrigin(Fragment fragment)
    {
        Check(fragment);
        double x = 0, y = 0;
        for (int i = fragment.Index; i >= 0; i = _parent[i])
        {
            x += _x[i];
            y += _y[i];
        }

        return (x, y);
    }

    /// <summary>A fragment's border box in document coordinates.</summary>
    /// <param name="fragment">A fragment of this tree.</param>
    public Rect AbsoluteBorderBox(Fragment fragment)
    {
        (double x, double y) = AbsoluteOrigin(fragment);
        return new Rect(x, y, _w[fragment.Index], _h[fragment.Index]);
    }

    /// <summary>
    /// The border box of a styled node in document coordinates: the union of the border boxes of all fragments of its box and,
    /// for a split inline box, of every piece. This is what <c>getBoundingClientRect</c> reports at scroll position zero.
    /// </summary>
    /// <param name="node">A node of the box tree's styled tree.</param>
    /// <param name="borderBox">The border box.</param>
    /// <returns>False when the node generated no box or layout produced no fragment for it.</returns>
    public bool TryGetBorderBox(StyledNode node, out Rect borderBox)
    {
        borderBox = default;
        Box box = Boxes.PrincipalBox(node);
        bool found = false;
        bool split = !box.IsNull && !box.NextPiece.IsNull;
        while (!box.IsNull)
        {
            for (Fragment f = FragmentOf(box); !f.IsNull; f = f.NextOfBox)
            {
                Rect r = AbsoluteBorderBox(f);
                // CSSOM View getBoundingClientRect: after the first rectangle, empty ones (no width or no height) do not count; a piece of a split
                // inline with nothing in it is such a rectangle.
                borderBox = !found ? r : split && (r.Width <= 0 || r.Height <= 0) ? borderBox : borderBox.Union(r);
                found = true;
                if (split && !box.NextPiece.IsNull && f.NextOfBox.IsNull)
                {
                    borderBox = UnionBlockContinuations(f, borderBox);
                }
            }

            box = box.NextPiece;
        }

        return found;
    }

    /// <summary>
    /// The rectangle of the <paramref name="index"/>-th block that follows the anonymous block holding <paramref name="piece"/>, a fragment of an
    /// inline box that a block split (CSS2 §9.2.1.1): as wide as the container and as tall as the block, in absolute layout space.
    /// </summary>
    /// <param name="piece">A fragment of a piece of the split inline box.</param>
    /// <param name="index">Which block after the piece, from 0.</param>
    /// <param name="rect">The rectangle.</param>
    /// <returns>False when there is no such block.</returns>
    internal bool TryGetBlockContinuation(Fragment piece, int index, out Rect rect)
    {
        rect = default;
        if (piece.IsNull)
        {
            // A piece in content that made no line has no fragment.
            return false;
        }

        Fragment up = piece.Parent;
        while (!up.IsNull && (up.Kind == FragmentKind.Line || (up.Kind == FragmentKind.Box && up.Box.Kind == BoxKind.Inline)))
        {
            up = up.Parent;
        }

        if (up.IsNull || up.Kind != FragmentKind.Box || !up.Box.IsAnonymous)
        {
            return false;
        }

        Rect container = AbsoluteBorderBox(up);
        int k = 0;
        for (Fragment n = up.NextSibling; !n.IsNull && n.Kind == FragmentKind.Box && !n.Box.IsAnonymous; n = n.NextSibling, k++)
        {
            if (k == index)
            {
                Rect b = AbsoluteBorderBox(n);
                rect = new Rect(container.X, b.Y, container.Width, b.Height);
                return true;
            }
        }

        return false;
    }

    // CSS2 §9.2.1.1: the blocks that split an inline sit between the anonymous blocks holding its pieces. Browsers count each of them as a
    // rectangle as wide as the container and as tall as the block, so the element's box spans the container's width.
    private Rect UnionBlockContinuations(Fragment piece, Rect box)
    {
        for (int i = 0; TryGetBlockContinuation(piece, i, out Rect r); i++)
        {
            // An empty block (a closed details element's skipped content) is an empty rectangle, which does not count (CSSOM View getBoundingClientRect).
            if (r.Width > 0 && r.Height > 0)
            {
                box = box.Union(r);
            }
        }

        return box;
    }

    /// <summary>The border box of a OneHtml node in document coordinates; see <see cref="TryGetBorderBox(StyledNode, out Rect)"/>.</summary>
    /// <param name="node">An element of the document the styled tree was built from.</param>
    /// <param name="borderBox">The border box.</param>
    /// <returns>False when the node is not from that document, generated no box, or has no fragment.</returns>
    public bool TryGetBorderBox(Node node, out Rect borderBox)
    {
        borderBox = default;
        StyledTree styled = Boxes.Styled;
        if (node.IsNull || !ReferenceEquals(node.Document, styled.SourceDocument))
        {
            return false;
        }

        StyledNode s = styled.FindBySource(node.Index);
        return !s.IsNull && TryGetBorderBox(s, out borderBox);
    }

    /// <summary>
    /// The border box of the first fragment of an element's principal box in document coordinates: where the element starts. For a box
    /// that a break split (across pages or columns) this is the piece the box begins in, not the union of all pieces.
    /// </summary>
    /// <param name="node">An element of the document the styled tree was built from.</param>
    /// <param name="borderBox">The border box of the first fragment.</param>
    /// <returns>False when the node is not from that document, generated no box, or has no fragment.</returns>
    public bool TryGetFirstBorderBox(Node node, out Rect borderBox)
    {
        borderBox = default;
        StyledTree styled = Boxes.Styled;
        if (node.IsNull || !ReferenceEquals(node.Document, styled.SourceDocument))
        {
            return false;
        }

        StyledNode s = styled.FindBySource(node.Index);
        if (s.IsNull)
        {
            return false;
        }

        Box box = Boxes.PrincipalBox(s);
        if (box.IsNull)
        {
            return false;
        }

        Fragment f = FragmentOf(box);
        if (f.IsNull)
        {
            return false;
        }

        borderBox = AbsoluteBorderBox(f);
        return true;
    }

    /// <summary>A text outline of the tree for tests: one fragment per line, two spaces of indent per level.</summary>
    public string Dump()
    {
        var sb = new StringBuilder();
        if (_count == 0)
        {
            return string.Empty;
        }

        int f = 0;
        int depth = 0;
        while (f >= 0)
        {
            sb.Append(' ', depth * 2);
            DumpFragment(sb, f);
            sb.Append('\n');
            if (_first[f] >= 0)
            {
                f = _first[f];
                depth++;
                continue;
            }

            while (f >= 0 && _next[f] < 0)
            {
                f = _parent[f];
                depth--;
            }

            if (f >= 0)
            {
                f = _next[f];
            }
        }

        return sb.ToString();
    }

    private void DumpFragment(StringBuilder sb, int i)
    {
        var rect = new Rect(_x[i], _y[i], _w[i], _h[i]);
        switch ((FragmentKind)_kind[i])
        {
            case FragmentKind.Line:
                sb.Append("line ").Append(rect.ToString()).Append(" baseline=").Append(_baseline[i].ToString("0.##", System.Globalization.CultureInfo.InvariantCulture));
                break;
            case FragmentKind.Column:
                sb.Append("column ").Append(_fragmentainer[i]).Append(' ').Append(rect.ToString());
                break;
            case FragmentKind.Text:
                sb.Append("text [").Append(_textStart[i]).Append("..").Append(_textStart[i] + _textLength[i]).Append("] ").Append(rect.ToString());
                if (_run[i] >= 0)
                {
                    sb.Append(" glyphs=").Append(_runs[_run[i]].GlyphCount);
                }

                break;
            default:
            {
                Box box = Boxes.Make(_box[i]);
                StyledNode node = box.Node;
                sb.Append("box ").Append(node.IsNull ? "anon" : node.Kind == StyledNodeKind.Element ? node.TagName : node.Kind.ToString().ToLowerInvariant()).Append(' ').Append(rect.ToString());
                break;
            }
        }
    }

    // ---- column access for the handles ----

    internal Fragment Make(int index) => index < 0 ? default : new Fragment(this, index);

    internal byte KindOf(int i) => _kind[i];

    internal byte TraitsOf(int i) => _traits[i];

    /// <summary>The box whose scrolling a positioned fragment follows (Anchor Positioning 1 §3.5, default scroll shift), or -1.</summary>
    internal int ScrollShiftBoxOf(int i) => _anchorBox[i] - 1;

    /// <summary>The axes the shift applies to: bit 0 horizontal, bit 1 vertical.</summary>
    internal int ScrollShiftAxesOf(int i) => _anchorAxes[i];

    /// <summary>True once a fragment of this tree was given a default scroll shift; it stays set (a cheap guard for the paint and hit-test walks).</summary>
    internal bool AnyScrollShift { get; private set; }

    /// <summary>The scroll and sticky displacement of the followed box that this fragment was placed with.</summary>
    internal (double X, double Y) ScrollShiftUsedOf(int i) => (_anchorDx[i], _anchorDy[i]);

    internal void SetScrollShift(int i, int box, int axes, double usedX, double usedY)
    {
        _anchorDx[i] = usedX;
        _anchorDy[i] = usedY;
        _anchorBox[i] = box + 1;
        _anchorAxes[i] = (byte)axes;
        AnyScrollShift = true;
    }

    /// <summary>True once a fragment of this tree was marked <see cref="FragmentTraits.Hidden"/>; it stays set (a cheap guard for the paint and hit-test walks).</summary>
    internal bool AnyHidden { get; private set; }

    /// <summary>Whether the fragment or one of its ancestors is hidden by <c>position-visibility</c>.</summary>
    internal bool IsHiddenByPosition(int i)
    {
        if (!AnyHidden)
        {
            return false;
        }

        for (; i >= 0; i = _parent[i])
        {
            if ((_traits[i] & (byte)FragmentTraits.Hidden) != 0)
            {
                return true;
            }
        }

        return false;
    }

    internal int BoxOf(int i) => _box[i];

    internal int ParentOf(int i) => _parent[i];

    internal int FirstChildOf(int i) => _first[i];

    internal int LastChildOf(int i) => _last[i];

    internal int NextSiblingOf(int i) => _next[i];

    internal int PreviousSiblingOf(int i) => _prev[i];

    internal int NextOfBoxOf(int i) => _nextOfBox[i];

    /// <summary>The index of the last fragment of a box, or -1 when it has none.</summary>
    internal int LastOfBox(int box) => (uint)box < (uint)_boxLast.Length ? _boxLast[box] : -1;

    internal Rect BorderBoxOf(int i) => new(_x[i], _y[i], _w[i], _h[i]);

    /// <summary>Records the containing block an out-of-flow box was resolved against, relative to its parent fragment's border box origin.</summary>
    internal void SetContainingRect(Fragment fragment, Rect rect)
    {
        Check(fragment);
        PutContainingRect(fragment.Index, rect);
    }

    internal double BaselineOf(int i) => _baseline[i];

    /// <summary>
    /// For a line fragment: how far its root inline box's text-box-edge metrics lie inside it (CSS Inline 3 section 6.3). Over is the distance
    /// from the top of the line to the over edge and Under the distance from the under edge to the bottom of the line, both measured
    /// with the font the line's root inline box uses (::first-line included).
    /// </summary>
    internal (double Over, double Under) LineEdgeOf(int i) => _lineEdge[i];

    internal void SetLineEdge(Fragment line, double over, double under)
    {
        Check(line);
        _srcOf[line.Index] = -1;
        _lineEdge[line.Index] = (over, under);
    }

    internal int TextStartOf(int i) => _textStart[i];

    internal int TextLengthOf(int i) => _textLength[i];

    internal GlyphRunId GlyphRunOf(int i) => new(_run[i]);

    internal int FragmentainerOf(int i) => _fragmentainer[i];

    private void Check(Fragment f)
    {
        if (f.IsNull || !ReferenceEquals(f.Tree, this))
        {
            throw new ArgumentException("The fragment does not belong to this tree.", nameof(f));
        }
    }

    // Gives slot i the state of a fresh fragment and links it as the last child of p (p < 0 for none).
    private void InitFragment(int i, byte kind, int p, int box, double x, double y, double w, double h)
    {
        DropTableBorders(i);
        DropGapRules(i);
        DropGridTracks(i);
        _kind[i] = kind;
        _srcOf[i] = -1;
        _traits[i] = 0;
        _anchorBox[i] = 0;
        _anchorAxes[i] = 0;
        _anchorDx[i] = 0;
        _anchorDy[i] = 0;
        _box[i] = box;
        _parent[i] = p;
        _first[i] = -1;
        _last[i] = -1;
        _next[i] = -1;
        _prev[i] = -1;
        _nextOfBox[i] = -1;
        _textStart[i] = 0;
        _textLength[i] = 0;
        _run[i] = -1;
        _fragmentainer[i] = 0;
        _x[i] = x;
        _y[i] = y;
        _w[i] = w;
        _h[i] = h;
        _baseline[i] = 0;
        _lineEdge[i] = default;
        _ex[i] = 0;
        _ox[i] = 0;
        if (p >= 0)
        {
            if (_last[p] >= 0)
            {
                _next[_last[p]] = i;
                _prev[i] = _last[p];
            }
            else
            {
                _first[p] = i;
            }

            _last[p] = i;
        }
    }

    private int Append(FragmentKind kind, Fragment parent, int box, Rect rect)
    {
        int p = -1;
        if (parent.IsNull)
        {
            if (_count != 0)
            {
                throw new ArgumentException("The tree already has a root fragment; give a parent.", nameof(parent));
            }
        }
        else
        {
            Check(parent);
            p = parent.Index;
        }

        if (_count == _kind.Length)
        {
            Grow();
        }

        int i = _count++;
        InitFragment(i, (byte)kind, p, box, rect.X, rect.Y, rect.Width, rect.Height);
        return i;
    }

    /// <summary>
    /// Moves the child fragment <paramref name="frag"/> to sit just before its sibling <paramref name="before"/> (both children of the
    /// same parent), so a box queued after its siblings can still stand where it is in the document.
    /// </summary>
    internal void MoveBefore(int frag, int before)
    {
        int p = _parent[frag];
        if (frag == before || p < 0 || _parent[before] != p)
        {
            return;
        }

        int pr = _prev[frag], nx = _next[frag];
        if (pr >= 0)
        {
            _next[pr] = nx;
        }
        else
        {
            _first[p] = nx;
        }

        if (nx >= 0)
        {
            _prev[nx] = pr;
        }
        else
        {
            _last[p] = pr;
        }

        int bp = _prev[before];
        _prev[frag] = bp;
        _next[frag] = before;
        _prev[before] = frag;
        if (bp >= 0)
        {
            _next[bp] = frag;
        }
        else
        {
            _first[p] = frag;
        }
    }

    // Called before a whole layout writes into the tree. Every box of a shown page makes a fragment, and the lines of its text make
    // some more, so the columns of a big page are allocated once instead of doubled up to that size.
    internal void Reserve(int boxes)
    {
        if (boxes >= ColumnCapacity.Large && _kind.Length < boxes)
        {
            Grow(boxes + (boxes / 8 * 3));
        }
    }

    private void Grow() => Grow(_kind.Length * 2);

    private void Grow(int n)
    {
        Array.Resize(ref _kind, n);
        Array.Resize(ref _srcOf, n);
        Array.Resize(ref _traits, n);
        Array.Resize(ref _anchorBox, n);
        Array.Resize(ref _anchorAxes, n);
        Array.Resize(ref _anchorDx, n);
        Array.Resize(ref _anchorDy, n);
        Array.Resize(ref _box, n);
        Array.Resize(ref _parent, n);
        Array.Resize(ref _first, n);
        Array.Resize(ref _last, n);
        Array.Resize(ref _next, n);
        Array.Resize(ref _prev, n);
        Array.Resize(ref _nextOfBox, n);
        Array.Resize(ref _textStart, n);
        Array.Resize(ref _textLength, n);
        Array.Resize(ref _run, n);
        Array.Resize(ref _fragmentainer, n);
        Array.Resize(ref _x, n);
        Array.Resize(ref _y, n);
        Array.Resize(ref _w, n);
        Array.Resize(ref _h, n);
        Array.Resize(ref _baseline, n);
        Array.Resize(ref _lineEdge, n);
        Array.Resize(ref _ex, n);
        Array.Resize(ref _ox, n);
    }
}

/// <summary>A position in a <see cref="FragmentTree"/> to cut back to; see <see cref="FragmentTree.Mark"/>.</summary>
public readonly struct FragmentMark
{
    internal FragmentMark(int count, int runs, int glyphs, int parent, int parentLast, bool shifted)
    {
        Shifted = shifted;
        Count = count;
        Runs = runs;
        Glyphs = glyphs;
        Parent = parent;
        ParentLast = parentLast;
    }

    internal int Count { get; }

    internal int Runs { get; }

    internal int Glyphs { get; }

    internal int Parent { get; }

    internal int ParentLast { get; }

    internal bool Shifted { get; }
}
