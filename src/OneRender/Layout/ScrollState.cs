using System.Collections.Generic;
using OneRender.Style;
using RecursiveAI.OneHtml;
using OneRender.Tree;

namespace OneRender.Layout;

/// <summary>The offsets a scroll container can be scrolled to, in px: scrolling right moves <c>X</c> up, scrolling down moves <c>Y</c> up.</summary>
public readonly struct ScrollRange : IEquatable<ScrollRange>
{
    /// <summary>Creates a range.</summary>
    /// <param name="minX">Smallest horizontal offset; 0, or negative for right-to-left containers whose content extends to the left.</param>
    /// <param name="maxX">Largest horizontal offset, at least <paramref name="minX"/>.</param>
    /// <param name="minY">Smallest vertical offset; 0.</param>
    /// <param name="maxY">Largest vertical offset, at least <paramref name="minY"/>.</param>
    public ScrollRange(double minX, double maxX, double minY, double maxY)
    {
        MinX = minX;
        MaxX = Math.Max(minX, maxX);
        MinY = minY;
        MaxY = Math.Max(minY, maxY);
    }

    /// <summary>Smallest horizontal offset.</summary>
    public double MinX { get; }

    /// <summary>Largest horizontal offset.</summary>
    public double MaxX { get; }

    /// <summary>Smallest vertical offset.</summary>
    public double MinY { get; }

    /// <summary>Largest vertical offset.</summary>
    public double MaxY { get; }

    /// <summary>True when the container can scroll on at least one axis.</summary>
    public bool CanScroll => MaxX > MinX || MaxY > MinY;

    /// <summary>Clamps a horizontal offset into the range; NaN becomes 0.</summary>
    /// <param name="x">The requested offset.</param>
    public double ClampX(double x) => double.IsNaN(x) ? Math.Clamp(0, MinX, MaxX) : Math.Clamp(x, MinX, MaxX);

    /// <summary>Clamps a vertical offset into the range; NaN becomes 0.</summary>
    /// <param name="y">The requested offset.</param>
    public double ClampY(double y) => double.IsNaN(y) ? Math.Clamp(0, MinY, MaxY) : Math.Clamp(y, MinY, MaxY);

    /// <inheritdoc />
    public bool Equals(ScrollRange other) => MinX.Equals(other.MinX) && MaxX.Equals(other.MaxX) && MinY.Equals(other.MinY) && MaxY.Equals(other.MaxY);

    /// <inheritdoc />
    public override bool Equals(object? obj) => obj is ScrollRange r && Equals(r);

    /// <inheritdoc />
    public override int GetHashCode() => HashCode.Combine(MinX, MaxX, MinY, MaxY);

    /// <summary>Equality.</summary>
    public static bool operator ==(ScrollRange left, ScrollRange right) => left.Equals(right);

    /// <summary>Inequality.</summary>
    public static bool operator !=(ScrollRange left, ScrollRange right) => !left.Equals(right);

    /// <inheritdoc />
    public override string ToString() => FormattableString.Invariant($"x {MinX:0.##}..{MaxX:0.##}, y {MinY:0.##}..{MaxY:0.##}");

    // Whether content reaching this far scrolls in a port this long. Browsers compare the two rounded to whole px, so a fraction of a px
    // past the edge makes no scrollbar (observed in Chrome: 800.49 in 800 does not scroll, 800.5 does, and so does 100.6 in 100.4).
    internal static bool Overflows(double content, double port) => Math.Floor(content + 0.5 + 1e-6) > Math.Floor(port + 0.5 + 1e-6);

    // To the nearest 1/65536 px, so sums of fractional layout lengths do not leave a whole position a hair short.
    internal static double Reach(double content, double port) => Overflows(content, port) ? Math.Round((content - port) * 65536) / 65536 : 0;

    /// <summary>
    /// Whether a horizontal box's content starts at its right edge, so its scroll positions run negative to the left. A grid lanes container
    /// whose grid axis (column lanes, <c>track-reverse</c>) or stacking axis (row lanes, <c>fill-reverse</c>) is reversed starts at the left
    /// edge even in a right-to-left direction (Grid Lanes 1 section 2.3), and its overflow to the right can be reached.
    /// </summary>
    internal static bool RightToLeftOrigin(in ComputedValues v)
    {
        if (v.Direction != DirectionKind.Rtl)
        {
            return false;
        }

        if (!v.IsGridLanes || v.WritingMode != WritingModeKind.HorizontalTb)
        {
            return true;
        }

        bool columns = v.GridLanesAxis == LanesAxis.Row ? false : v.GridLanesAxis == LanesAxis.Column || !(v.GridTemplateColumns.IsEmpty && !v.GridTemplateRows.IsEmpty);
        return !(columns ? v.GridLanesTrackReverse : v.GridLanesFillReverse);
    }

    /// <summary>
    /// Which edges a box's scroll positions start from: <paramref name="flowsLeft"/> when the content starts at the right edge (positions run
    /// negative to the left), <paramref name="flowsUp"/> when it starts at the bottom edge. They follow the writing mode and direction (CSSOM View
    /// section 6), and a flex container's reversed main axis moves its start to the other edge (Flexbox 1 section 5.1), so a right-to-left row
    /// reversed starts at the left and a left-to-right one reversed at the right.
    /// </summary>
    /// <param name="v">The box's computed values.</param>
    /// <param name="flexContainer">Whether the box lays out as a flex container.</param>
    /// <param name="flowsLeft">Whether horizontal positions run negative.</param>
    /// <param name="flowsUp">Whether vertical positions run negative.</param>
    internal static void Origin(in ComputedValues v, bool flexContainer, out bool flowsLeft, out bool flowsUp)
    {
        bool vertical = v.WritingMode != WritingModeKind.HorizontalTb;
        bool rtl = v.Direction == DirectionKind.Rtl;
        flowsLeft = vertical ? v.WritingMode is WritingModeKind.VerticalRl or WritingModeKind.SidewaysRl : RightToLeftOrigin(in v);
        flowsUp = vertical && (rtl != (v.WritingMode == WritingModeKind.SidewaysLr));
        if (flexContainer && !vertical)
        {
            if (v.FlexDirection == FlexDirectionKind.RowReverse)
            {
                flowsLeft = !flowsLeft;
            }
            else if (v.FlexDirection == FlexDirectionKind.ColumnReverse)
            {
                flowsUp = true;
            }
        }
    }

    /// <summary>
    /// <see cref="Origin"/> for the scrollbar decisions of layout, which take the direction alone in vertical writing modes.
    /// </summary>
    internal static void HorizontalOrigin(in ComputedValues v, bool flexContainer, out bool flowsLeft, out bool flowsUp)
    {
        if (v.WritingMode != WritingModeKind.HorizontalTb)
        {
            flowsLeft = RightToLeftOrigin(in v);
            flowsUp = false;
            return;
        }

        Origin(in v, flexContainer, out flowsLeft, out flowsUp);
    }

    /// <summary>
    /// The range of a fragment's box. The scrollport is the padding box (Overflow 3 §2.1); the scrollable overflow area was recorded
    /// by layout. Overflow that extends before the start edge of a left-to-right container cannot be reached (Overflow 3 §2.2).
    /// </summary>
    internal static ScrollRange Of(FragmentTree tree, int fragment, in ComputedValues v)
    {
        Rect bb = tree.BorderBoxOf(fragment);
        Insets border = tree.BorderOf(fragment);
        Rect ov = tree.OverflowOf(fragment);
        double maxX = 0, minX = 0, maxY = 0, minY = 0;
        // CSSOM View §6 (scrolling area origin): the scroll position is 0 at the start edge of the content and runs negative toward the end
        // on an axis whose content flows right to left (x) or bottom to top (y).
        int boxIndex = tree.BoxOf(fragment);
        Origin(in v, boxIndex >= 0 && tree.Boxes.Make(boxIndex).Context == FormattingContext.Flex, out bool flowsLeft, out bool flowsUp);
        // The scrollport is the padding box without the scrollbars' gutters (CSS Overflow 3 §3).
        ScrollbarBits.PhysicalGuttersOf(tree.Boxes, tree.BoxOf(fragment), in v, out double gutL, out double gutR, out double gutB);
        if (v.OverflowX != OverflowKind.Visible && v.OverflowX != OverflowKind.Clip)
        {
            double portW = bb.Width - border.Left - border.Right - gutL - gutR;
            maxX = ScrollRange.Reach(ov.Right - border.Left - gutL, portW);
            if (flowsLeft)
            {
                minX = 0 - ScrollRange.Reach(bb.Width - border.Right - gutR - ov.X, portW);
                maxX = 0;
            }
        }

        if (v.OverflowY != OverflowKind.Visible && v.OverflowY != OverflowKind.Clip)
        {
            double portH = bb.Height - border.Top - border.Bottom - gutB;
            maxY = ScrollRange.Reach(ov.Bottom - border.Top, portH);
            if (flowsUp)
            {
                minY = 0 - ScrollRange.Reach(bb.Height - border.Bottom - gutB - ov.Y, portH);
                maxY = 0;
            }
        }

        return new ScrollRange(minX, maxX, minY, maxY);
    }
}

/// <summary>
/// The scroll positions the host has set: one for the viewport and one per scroll container (a box with <c>overflow</c> other than
/// <c>visible</c> or <c>clip</c>). Positions are plain input, like time: the engine never scrolls by itself. Layout does not read them;
/// the painter applies them as translations, so changing one never relays out and, through
/// <c>Painter.PatchScroll</c>, never repaints either.
/// </summary>
/// <remarks>
/// Offsets are stored as requested and clamped to the scrollable overflow when used, so a position set before layout, or kept
/// across a relayout that shrinks the content, is always valid. A container is keyed by its element (the styled node and the
/// generation of its slot), so its position follows it when boxes are made again around it, when siblings are inserted, removed or moved,
/// and is forgotten when the node is removed. The viewport's scrollable area is the root element's scrollable overflow.
/// </remarks>
public sealed class ScrollState
{
    /// <summary>The column scroll markers' counts and current columns, kept with the scroll positions so a page built again starts from them.</summary>
    internal ColumnMarkerState Columns { get; } = new();

    private double[] _x = new double[16];
    private double[] _y = new double[16];
    // Generation of the node's slot plus one when the position was set; 0 for never set.
    private int[] _gen = new int[16];

    /// <summary>Counts every position that was set, so a reader can tell whether anything moved since it last looked.</summary>
    internal int Version { get; private set; }

    // Carried with the scroll positions: it is the other thing layout reads of what the page showed before.
    internal PositionChoices PositionChoices { get; } = new();

    internal RememberedScroll RememberedScroll { get; } = new();

    // And the sizes boxes had, for contain-intrinsic-size: auto.
    internal RememberedSizes Remembered { get; } = new();

    internal AnchoredValues Anchored { get; } = new();

    // By node, the axes (1 horizontal, 2 vertical) in which a position area or anchor-center with an anchor is in effect: there auto insets
    // and auto margins are 0 (CSS Anchor Positioning 1 sections 3.1 and 4).
    internal Dictionary<int, int> AutoIsZero { get; } = new();

    /// <summary>Whether an element was ever given a position.</summary>
    internal bool Used { get; private set; }

    // The containers, by styled node, whose position is the one their scroll-initial-target gave them and so may follow it again.
    private HashSet<int>? _initial;
    private bool _viewportGiven;
    private bool _viewportInitial;

    // Whether nothing but an initial scroll target has ever given the viewport a position.
    internal bool ViewportTakesInitialTarget => !_viewportGiven || _viewportInitial;

    internal void MarkViewportInitial()
    {
        _viewportGiven = true;
        _viewportInitial = true;
    }

    internal bool TakesInitialTarget(Box box)
    {
        int node = box.Tree!.NodeIndexOf(box.Index);
        return node >= 0 && (node >= _gen.Length || _gen[node] != box.Tree.Styled.GenerationOf(node) + 1 || _initial?.Contains(node) == true);
    }

    internal void MarkInitial(Box box)
    {
        int node = box.Tree!.NodeIndexOf(box.Index);
        if (node >= 0)
        {
            (_initial ??= []).Add(node);
        }
    }

    /// <summary>The requested horizontal viewport offset in px; 0 initially.</summary>
    public double ViewportX { get; private set; }

    /// <summary>The requested vertical viewport offset in px; 0 initially.</summary>
    public double ViewportY { get; private set; }

    /// <summary>Sets the viewport's scroll position; NaN counts as 0. Allocates nothing.</summary>
    /// <param name="x">Horizontal offset in px.</param>
    /// <param name="y">Vertical offset in px.</param>
    public void SetViewportOffset(double x, double y)
    {
        Version++;
        _viewportGiven = true;
        _viewportInitial = false;
        ViewportX = double.IsNaN(x) ? 0 : x;
        ViewportY = double.IsNaN(y) ? 0 : y;
    }

    /// <summary>Sets a scroll container's position; NaN counts as 0. Allocates nothing once the state has seen a box of that index.</summary>
    /// <param name="box">The scroll container's box.</param>
    /// <param name="x">Horizontal offset in px.</param>
    /// <param name="y">Vertical offset in px.</param>
    /// <exception cref="ArgumentException"><paramref name="box"/> is the null handle.</exception>
    public void SetOffset(Box box, double x, double y)
    {
        if (box.IsNull)
        {
            throw new ArgumentException("The box is the null handle.", nameof(box));
        }

        Version++;
        int node = box.Tree!.NodeIndexOf(box.Index);
        if (node < 0)
        {
            return; // an anonymous box is never a scroll container
        }

        if (node >= _x.Length)
        {
            int size = Math.Max(node + 1, _x.Length * 2);
            Array.Resize(ref _x, size);
            Array.Resize(ref _y, size);
            Array.Resize(ref _gen, size);
        }

        Used = true;
        _initial?.Remove(node);
        _x[node] = double.IsNaN(x) ? 0 : x;
        _y[node] = double.IsNaN(y) ? 0 : y;
        _gen[node] = box.Tree.Styled.GenerationOf(node) + 1;
    }

    // An element keeps its scroll position for as long as it stays where it is in the document, also while it has no box (CSSOM View: an
    // element without a box reports 0, and browsers give it its position back with its next box). The arrays above are by styled node, so
    // a position whose element has no node waits here, by the element's index in the document.
    private List<(int Source, double X, double Y)>? _parked;

    // Takes the positions set on an element and its descendants before their styled nodes are removed; <see cref="Unpark"/> gives them to
    // the nodes made for the same elements. Costs nothing on a page that has scrolled no element.
    internal void Park(StyledTree tree, int root)
    {
        for (int i = 0; i < _gen.Length; i++)
        {
            if (!IsScrolled(tree, i))
            {
                continue;
            }

            int up = i;
            while (up >= 0 && up != root)
            {
                up = tree.ParentOf(up);
            }

            int source = tree.SourceIndexOf(i);
            if (up == root && source >= 0)
            {
                (_parked ??= []).Add((source, _x[i], _y[i]));
                // The node goes: its entry must not be found again while the slot is not yet reused.
                _gen[i] = 0;
            }
        }
    }

    // After the styled tree was built again (a restyle that changes which nodes exist), node indices are new: the container positions
    // move to the nodes made from the same source elements. A box made for no element of the document (a list in a picker popup) is named
    // by the element it was made for and its place under it; it keeps its position only if this tree has it too, so a popup that is closed
    // and opened again starts fresh.
    internal void Remap(StyledTree before, StyledTree after)
    {
        List<(int Source, List<int> Path, double X, double Y)>? made = null;
        for (int i = 0; i < _gen.Length; i++)
        {
            if (!IsScrolled(before, i) || !IsAttached(before, i))
            {
                continue;
            }

            if (before.SourceIndexOf(i) is var source and >= 0)
            {
                (_parked ??= []).Add((source, _x[i], _y[i]));
                continue;
            }

            var path = new List<int>();
            int owner = OwnerOf(before, i, path);
            if (owner >= 0)
            {
                (made ??= []).Add((owner, path, _x[i], _y[i]));
            }
        }

        Array.Clear(_x);
        Array.Clear(_y);
        Array.Clear(_gen);
        Unpark(after);
        if (made is null)
        {
            return;
        }

        foreach ((int source, List<int> path, double x, double y) in made)
        {
            int node = after.FindBySource(source) is { IsNull: false } owner ? owner.Index : -1;
            for (int k = path.Count - 1; k >= 0 && node >= 0; k--)
            {
                node = MadeChild(after, node, path[k]);
            }

            if (node >= 0)
            {
                Give(after, node, x, y);
            }
        }
    }

    // The source of the nearest element of the document around a node, and the way down from it: at each step the place among the boxes made
    // for no element, so that what a script adds beside them does not count.
    private static int OwnerOf(StyledTree tree, int node, List<int>? path)
    {
        while (node >= 0 && tree.SourceIndexOf(node) < 0)
        {
            int parent = tree.ParentOf(node);
            if (path is not null && parent >= 0)
            {
                int place = 0;
                for (int c = tree.FirstChildOf(parent); c >= 0 && c != node; c = tree.NextSiblingOf(c))
                {
                    place += IsMade(tree, c) ? 1 : 0;
                }

                path.Add(place);
            }

            node = parent;
        }

        return node >= 0 ? tree.SourceIndexOf(node) : -1;
    }

    private static bool IsMade(StyledTree tree, int node) => tree.SourceIndexOf(node) < 0 && tree.KindOf(node) != (byte)StyledNodeKind.Text;

    private static int MadeChild(StyledTree tree, int parent, int place)
    {
        for (int c = tree.FirstChildOf(parent); c >= 0; c = tree.NextSiblingOf(c))
        {
            if (IsMade(tree, c) && place-- == 0)
            {
                return c;
            }
        }

        return -1;
    }

    // Drops the positions of the elements in <paramref name="left"/>, by their source numbers in the tree. True when a box showed one.
    internal bool Forget(StyledTree tree, HashSet<int>? left)
    {
        if (left is null)
        {
            return false;
        }

        bool shown = false;
        for (int i = 0; i < _gen.Length; i++)
        {
            if (IsScrolled(tree, i) && left.Contains(OwnerOf(tree, i, null)))
            {
                _gen[i] = 0;
                shown = true;
            }
        }

        _parked?.RemoveAll(p => left.Contains(p.Source));
        if (shown)
        {
            Version++;
        }

        return shown;
    }

    // The document's nodes were numbered anew: what waits for a node, and what is kept by element beside the positions, follows.
    internal void Renumber(ReadOnlySpan<int> oldToNew, HashSet<int>? left)
    {
        if (_parked is not null)
        {
            int kept = 0;
            for (int i = 0; i < _parked.Count; i++)
            {
                (int source, double x, double y) = _parked[i];
                if (source < oldToNew.Length && oldToNew[source] >= 0 && left?.Contains(source) != true)
                {
                    _parked[kept++] = (oldToNew[source], x, y);
                }
            }

            _parked.RemoveRange(kept, _parked.Count - kept);
        }

        Columns.Renumber(oldToNew);
    }

    private bool IsScrolled(StyledTree tree, int i) =>
        _gen[i] != 0 && (_x[i] != 0 || _y[i] != 0) && i < tree.Capacity && !tree.IsFreeSlot(i) && tree.GenerationOf(i) + 1 == _gen[i];

    // Whether a node is still in the tree: one that was removed keeps its slot, and its source, until it is reclaimed.
    private static bool IsAttached(StyledTree tree, int i)
    {
        while (i > 0)
        {
            i = tree.ParentOf(i);
        }

        return i == 0;
    }

    // Sets a position that was taken from another node; a node that has a position of its own keeps it.
    private void Give(StyledTree tree, int node, double x, double y)
    {
        if (node >= _x.Length)
        {
            int size = Math.Max(node + 1, _x.Length * 2);
            Array.Resize(ref _x, size);
            Array.Resize(ref _y, size);
            Array.Resize(ref _gen, size);
        }

        if (_gen[node] != tree.GenerationOf(node) + 1)
        {
            Version++;
            _x[node] = x;
            _y[node] = y;
            _gen[node] = tree.GenerationOf(node) + 1;
        }
    }

    // Gives waiting positions to the elements that have a styled node again. A node that has a position of its own keeps it.
    internal void Unpark(StyledTree tree)
    {
        if (_parked is null)
        {
            return;
        }

        int kept = 0;
        for (int i = 0; i < _parked.Count; i++)
        {
            (int source, double x, double y) = _parked[i];
            StyledNode node = tree.FindBySource(source);
            // A removed node answers for its element until its slot is reclaimed.
            if (node.IsNull || !IsAttached(tree, node.Index))
            {
                _parked[kept++] = (source, x, y);
                continue;
            }

            Give(tree, node.Index, x, y);
        }

        _parked.RemoveRange(kept, _parked.Count - kept);
    }

    // After a layout changed the scrollable areas (a resize): every stored position is written back clamped to the area it can reach, so
    // a position that was pushed back by a smaller area stays there when the area grows again (CSSOM View: a scroll position is always
    // inside the scrolling area). Returns how many containers moved, with their styled node indices in `moved`; `viewport` says whether the
    // viewport's position moved.
    internal int ClampToRanges(FragmentTree fragments, ScrollRange viewportRange, ref int[] moved, out bool viewport)
    {
        double vx = viewportRange.ClampX(ViewportX), vy = viewportRange.ClampY(ViewportY);
        viewport = vx != ViewportX || vy != ViewportY;
        if (viewport)
        {
            ViewportX = vx;
            ViewportY = vy;
        }

        BoxTree boxes = fragments.Boxes;
        StyledTree styled = boxes.Styled;
        int count = 0;
        int limit = Math.Min(_gen.Length, styled.Capacity);
        for (int i = 0; i < limit; i++)
        {
            if (_gen[i] == 0 || (_x[i] == 0 && _y[i] == 0) || styled.IsFreeSlot(i) || styled.GenerationOf(i) + 1 != _gen[i])
            {
                continue;
            }

            Box box = boxes.PrincipalBox(styled.Make(i));
            // A box that is not laid out keeps its position for when it is.
            if (box.IsNull || fragments.FragmentOf(box).IsNull)
            {
                continue;
            }

            ScrollRange r = GetRange(fragments, box);
            double nx = r.ClampX(_x[i]), ny = r.ClampY(_y[i]);
            if (nx == _x[i] && ny == _y[i])
            {
                continue;
            }

            _x[i] = nx;
            _y[i] = ny;
            if (count == moved.Length)
            {
                Array.Resize(ref moved, Math.Max(8, moved.Length * 2));
            }

            moved[count++] = i;
        }

        return count;
    }

    // The styled node indices of containers whose stored position is not zero (scroll anchoring and re-snapping look only at those).
    internal int CollectScrolled(StyledTree styled, ref int[] nodes)
    {
        int count = 0;
        int limit = Math.Min(_gen.Length, styled.Capacity);
        for (int i = 0; i < limit; i++)
        {
            if (_gen[i] == 0 || (_x[i] == 0 && _y[i] == 0) || styled.IsFreeSlot(i) || styled.GenerationOf(i) + 1 != _gen[i])
            {
                continue;
            }

            if (count == nodes.Length)
            {
                Array.Resize(ref nodes, Math.Max(8, nodes.Length * 2));
            }

            nodes[count++] = i;
        }

        return count;
    }

    /// <summary>
    /// Makes this state hold the positions of another one, for example to ask what a painted list would look like with one of them changed
    /// (<c>Painter.GetScrollTransforms</c>). The other state is only read. Nothing is allocated once this one has held as many containers.
    /// </summary>
    /// <param name="source">The state to copy.</param>
    /// <exception cref="ArgumentNullException"><paramref name="source"/> is null.</exception>
    public void CopyFrom(ScrollState source)
    {
        ArgumentNullException.ThrowIfNull(source);
        if (ReferenceEquals(source, this))
        {
            return;
        }

        if (_x.Length < source._x.Length)
        {
            _x = new double[source._x.Length];
            _y = new double[source._x.Length];
            _gen = new int[source._x.Length];
        }

        Array.Clear(_x);
        Array.Clear(_y);
        Array.Clear(_gen);
        source._x.CopyTo(_x, 0);
        source._y.CopyTo(_y, 0);
        source._gen.CopyTo(_gen, 0);
        _parked = null;
        ViewportX = source.ViewportX;
        ViewportY = source.ViewportY;
        Version++;
    }

    /// <summary>Forgets every position, including the viewport's.</summary>
    public void Clear()
    {
        Array.Clear(_x);
        Array.Clear(_y);
        Array.Clear(_gen);
        _parked = null;
        ViewportX = ViewportY = 0;
    }

    internal double RequestedX(int node, int generation) => (uint)node < (uint)_x.Length && _gen[node] == generation + 1 ? _x[node] : 0;

    internal double RequestedY(int node, int generation) => (uint)node < (uint)_y.Length && _gen[node] == generation + 1 ? _y[node] : 0;

    internal double RequestedX(BoxTree boxes, int box)
    {
        int node = boxes.NodeIndexOf(box);
        return node < 0 ? 0 : RequestedX(node, boxes.Styled.GenerationOf(node));
    }

    internal double RequestedY(BoxTree boxes, int box)
    {
        int node = boxes.NodeIndexOf(box);
        return node < 0 ? 0 : RequestedY(node, boxes.Styled.GenerationOf(node));
    }

    /// <summary>The offsets a scroll container can be scrolled to after the last layout.</summary>
    /// <param name="fragments">The laid-out tree.</param>
    /// <param name="box">The scroll container's box.</param>
    /// <returns>The range; all zero when the box has no fragment, is not a scroll container, or its content fits.</returns>
    public static ScrollRange GetRange(FragmentTree fragments, Box box)
    {
        ArgumentNullException.ThrowIfNull(fragments);
        Fragment f = fragments.FragmentOf(box);
        if (f.IsNull)
        {
            return default;
        }

        ViewportOverflow.Resolve(fragments.Boxes, out _, out _, out int source);
        return box.Index == source ? default : ScrollRange.Of(fragments, f.Index, in box.Values);
    }

    /// <summary>The offsets the viewport can be scrolled to: the root's scrollable overflow beyond the viewport.</summary>
    /// <param name="fragments">The laid-out tree.</param>
    /// <param name="viewportWidth">Viewport width in px.</param>
    /// <param name="viewportHeight">Viewport height in px; 0 or less means unknown, which allows no scrolling.</param>
    public static ScrollRange GetViewportRange(FragmentTree fragments, double viewportWidth, double viewportHeight)
    {
        ArgumentNullException.ThrowIfNull(fragments);
        if (fragments.Count == 0 || !(viewportWidth > 0) || !(viewportHeight > 0))
        {
            return default;
        }

        // The viewport's scrollbars take room from the area the document is shown in.
        byte bars = fragments.Boxes.ViewportBars;
        (double barWidth, double barHeight) = ScrollbarBits.ViewportSize(fragments.Boxes);
        // The root's overflow is in the root's own space; its margins put that space away from the canvas origin.
        Rect ov = fragments.OverflowOf(0);
        Rect rootBox = fragments.BorderBoxOf(0);
        ov = new Rect(ov.X + rootBox.X, ov.Y + rootBox.Y, ov.Width, ov.Height);
        double portW = viewportWidth - ((bars & ScrollbarBits.Vertical) != 0 ? barWidth : 0);
        double maxY = ScrollRange.Reach(ov.Bottom, viewportHeight - ((bars & ScrollbarBits.Horizontal) != 0 ? barHeight : 0));
        if (ViewportOverflow.StartsAtRight(fragments.Boxes))
        {
            // The page starts at the right edge: what lies past it cannot be reached, what lies to the left can (negative positions).
            return new ScrollRange(0 - ScrollRange.Reach(portW - ov.X, portW), 0, 0, maxY);
        }

        return new ScrollRange(0, ScrollRange.Reach(ov.Right, portW), 0, maxY);
    }

    /// <summary>A scroll container's position after clamping to what it can reach.</summary>
    /// <param name="fragments">The laid-out tree.</param>
    /// <param name="box">The scroll container's box.</param>
    /// <returns>The offset in px.</returns>
    public (double X, double Y) GetOffset(FragmentTree fragments, Box box)
    {
        ScrollRange r = GetRange(fragments, box);
        return (r.ClampX(RequestedX(fragments.Boxes, box.Index)), r.ClampY(RequestedY(fragments.Boxes, box.Index)));
    }
}

/// <summary>
/// What the page remembers about the column scroll markers (CSS Multicol 2) of its multicol containers, by the source index of the container:
/// how many columns the last layout made, and which column is the current one.
/// </summary>
internal sealed class ColumnMarkerState
{
    /// <summary>The number of column fragments the last layout found.</summary>
    internal Dictionary<int, int> Counts { get; } = [];

    /// <summary>The current column of each container; absent means the first.</summary>
    internal Dictionary<int, int> Current { get; } = [];

    internal int CurrentOf(int owner) => Current.TryGetValue(owner, out int c) ? c : 0;

    // Both tables are by the container's index in the document, which changes when its nodes are numbered anew.
    internal void Renumber(ReadOnlySpan<int> oldToNew)
    {
        Renumber(Counts, oldToNew);
        Renumber(Current, oldToNew);
    }

    private static void Renumber(Dictionary<int, int> map, ReadOnlySpan<int> oldToNew)
    {
        if (map.Count == 0)
        {
            return;
        }

        var old = new List<KeyValuePair<int, int>>(map);
        map.Clear();
        foreach ((int source, int value) in old)
        {
            if (source < oldToNew.Length && oldToNew[source] >= 0)
            {
                map[oldToNew[source]] = value;
            }
        }
    }
}
