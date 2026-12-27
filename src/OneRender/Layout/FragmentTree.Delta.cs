namespace OneRender.Layout;

/// <summary>
/// What a layout changed compared with the layout before it, when both produced fragments in the same places: the fragments that
/// layout wrote again (not copied) and whose values differ from the earlier ones. Paint rewrites only these.
/// </summary>
internal sealed partial class LayoutDelta
{
    /// <summary>The fragment is itself different (size, text, edges ...).</summary>
    internal const byte Changed = 1;

    /// <summary>The fragment moved, or its baseline changed: everything below it is painted somewhere else.</summary>
    internal const byte Moved = 2;

    /// <summary>Only the scrollable overflow differs; paint cares only for boxes that scroll or clip.</summary>
    internal const byte OverflowOnly = 4;

    /// <summary>The fragment stands where one did before but belongs to another box (the node was replaced).</summary>
    internal const byte BoxChanged = 8;

    private int[] _index = new int[64];
    private byte[] _flags = new byte[64];

    /// <summary>True when the fragments of both layouts correspond one to one (same count, same kind, box and parent at every written index).</summary>
    internal bool Aligned { get; private set; }

    /// <summary>The number of changed fragments.</summary>
    internal int Count { get; private set; }

    internal int IndexAt(int i) => _index[i];

    internal byte FlagsAt(int i) => _flags[i];

    internal void Reset(bool aligned)
    {
        Aligned = aligned;
        Count = 0;
        ReshapeRoot = -1;
        ShiftCount = 0;
        Mapped = false;
    }

    internal void Add(int index, byte flags)
    {
        if (Count == _index.Length)
        {
            Array.Resize(ref _index, Count * 2);
            Array.Resize(ref _flags, Count * 2);
        }

        _index[Count] = index;
        _flags[Count] = flags;
        Count++;
    }

    internal void SetUnaligned(int why = 0, int at = -1)
    {
        Aligned = false;
        Why = why;
        WhyAt = at;
    }

    /// <summary>Why the last diff found the trees not aligned (a diagnostic): 1 count, 2 copy moved, 3 box tree, 4 table borders, 5 kind or parent, 6 box, 7 slots out of tree order after a reshaped splice.</summary>
    internal int Why { get; private set; }

    internal int WhyAt { get; private set; }

    // ---- siblings that moved because the box before them changed its size ----

    private int[] _shiftParent = new int[8];
    private int[] _shiftFirst = new int[8];
    private double[] _shiftDy = new double[8];

    /// <summary>How many runs of siblings moved: in each, the fragment and every sibling after it moved by the same distance, with everything below them.</summary>
    internal int ShiftCount { get; private set; }

    internal int ShiftParentAt(int i) => _shiftParent[i];

    /// <summary>The first sibling of run <paramref name="i"/> that moved.</summary>
    internal int ShiftFirstAt(int i) => _shiftFirst[i];

    /// <summary>How far the run moved along its parent's block axis, in px.</summary>
    internal double ShiftDyAt(int i) => _shiftDy[i];

    internal void AddShift(int parent, int first, double dy)
    {
        if (ShiftCount == _shiftParent.Length)
        {
            Array.Resize(ref _shiftParent, ShiftCount * 2);
            Array.Resize(ref _shiftFirst, ShiftCount * 2);
            Array.Resize(ref _shiftDy, ShiftCount * 2);
        }

        _shiftParent[ShiftCount] = parent;
        _shiftFirst[ShiftCount] = first;
        _shiftDy[ShiftCount] = dy;
        ShiftCount++;
    }

    // ---- a splice that gave its subtree other fragments than it had ----

    private int[] _added = new int[16];
    private int[] _removed = new int[16];

    /// <summary>The fragment whose subtree the last layout replaced with another set of fragments, or -1 when it did not.</summary>
    internal int ReshapeRoot { get; private set; } = -1;

    /// <summary>The fragments the reshaping created (in slots that were free or new).</summary>
    internal int AddedCount { get; private set; }

    /// <summary>The fragments the reshaping removed.</summary>
    internal int RemovedCount { get; private set; }

    internal int AddedAt(int i) => _added[i];

    internal int RemovedAt(int i) => _removed[i];

    internal void BeginReshape(int root)
    {
        ReshapeRoot = root;
        AddedCount = 0;
        RemovedCount = 0;
    }

    internal void AddAdded(int f)
    {
        if (AddedCount == _added.Length)
        {
            Array.Resize(ref _added, AddedCount * 2);
        }

        _added[AddedCount++] = f;
    }

    internal void AddRemoved(int f)
    {
        if (RemovedCount == _removed.Length)
        {
            Array.Resize(ref _removed, RemovedCount * 2);
        }

        _removed[RemovedCount++] = f;
    }
}

public sealed partial class FragmentTree
{
    // Where a fragment was copied from in the tree layout reused, or -1 when layout wrote it.
    private int[] _srcOf = new int[64];
    private bool _copyShifted;

    /// <summary>
    /// Compares this tree (just laid out, not yet published) with <paramref name="old"/> (the published one) and fills
    /// <paramref name="delta"/>: aligned or not, and which written fragments differ.
    /// </summary>
    internal void DiffAgainst(FragmentTree old, LayoutDelta delta)
    {
        if (_count != old._count || _copyShifted || old.SlotsOutOfTreeOrder || !ReferenceEquals(Boxes, old.Boxes) || _tbCount != 0 || old._tbCount != 0)
        {
            delta.Reset(false);
            delta.SetUnaligned(_count != old._count ? 1 : _copyShifted ? 2 : !ReferenceEquals(Boxes, old.Boxes) ? 3 : old.SlotsOutOfTreeOrder ? 7 : 4);
            if (ReferenceEquals(Boxes, old.Boxes))
            {
                // Fragments came and went or stand at other indices: say which is which where the two trees can be paired.
                TryMapAgainst(old, delta);
            }

            return;
        }

        delta.Reset(true);
        for (int i = 0; i < _count; i++)
        {
            if (_srcOf[i] >= 0)
            {
                continue;
            }

            if (_kind[i] != old._kind[i] || _parent[i] != old._parent[i])
            {
                delta.SetUnaligned(5, i);
                return;
            }

            byte flags = 0;
            if (_box[i] != old._box[i])
            {
                // An element or text node that was replaced (its content set again) stands in the same place of the same parent under another box: it is a
                // different fragment to paint, and nothing else about the tree changed.
                flags = LayoutDelta.Changed | LayoutDelta.BoxChanged;
                if (_x[i] != old._x[i] || _y[i] != old._y[i] || BitsDiffer(_baseline[i], old._baseline[i]))
                {
                    flags |= LayoutDelta.Moved;
                }
            }
            else if (_x[i] != old._x[i] || _y[i] != old._y[i] || BitsDiffer(_baseline[i], old._baseline[i]))
            {
                flags = LayoutDelta.Changed | LayoutDelta.Moved;
            }
            else if (!SameValues(old, i, out bool overflowOnly))
            {
                flags = overflowOnly ? LayoutDelta.OverflowOnly : LayoutDelta.Changed;
            }

            if (flags != 0)
            {
                delta.Add(i, flags);
            }
        }
    }

    internal bool HasTableBorders => _tbCount > 0;

    private static bool BitsDiffer(double a, double b) => BitConverter.DoubleToInt64Bits(a) != BitConverter.DoubleToInt64Bits(b);

    private bool SameValues(FragmentTree o, int i, out bool overflowOnly) => SameValues(o, i, i, out overflowOnly);

    private bool SameValues(FragmentTree o, int i, int j, out bool overflowOnly)
    {
        overflowOnly = false;
        if (_w[i] != o._w[j] || _h[i] != o._h[j] || _traits[i] != o._traits[j] || _anchorBox[i] != o._anchorBox[j] || _anchorAxes[i] != o._anchorAxes[j] || _anchorDx[i] != o._anchorDx[j] || _anchorDy[i] != o._anchorDy[j] || _fragmentainer[i] != o._fragmentainer[j]
            || _textStart[i] != o._textStart[j] || _textLength[i] != o._textLength[j]
            || !BorderOf(i).Equals(o.BorderOf(j)) || !PaddingOf(i).Equals(o.PaddingOf(j)))
        {
            return false;
        }

        if (!SameRun(o, i, j))
        {
            return false;
        }

        if (!OverflowOf(i).Equals(o.OverflowOf(j)))
        {
            overflowOnly = true;
            return false;
        }

        return true;
    }

    private bool SameRun(FragmentTree o, int i, int j)
    {
        int ra = _run[i], rb = o._run[j];
        if ((ra < 0) != (rb < 0))
        {
            return false;
        }

        if (ra < 0)
        {
            return true;
        }

        GlyphRun a = _runs[ra], b = o._runs[rb];
        return ReferenceEquals(a.Face, b.Face) && ReferenceEquals(a.Wait, b.Wait) && a.FontSize == b.FontSize && a.TextStart == b.TextStart && a.TextLength == b.TextLength
            && a.RightToLeft == b.RightToLeft && a.GlyphCount == b.GlyphCount
            && new ReadOnlySpan<int>(_glyphId, a.GlyphStart, a.GlyphCount).SequenceEqual(new ReadOnlySpan<int>(o._glyphId, b.GlyphStart, b.GlyphCount))
            && new ReadOnlySpan<double>(_glyphX, a.GlyphStart, a.GlyphCount).SequenceEqual(new ReadOnlySpan<double>(o._glyphX, b.GlyphStart, b.GlyphCount))
            && new ReadOnlySpan<double>(_glyphY, a.GlyphStart, a.GlyphCount).SequenceEqual(new ReadOnlySpan<double>(o._glyphY, b.GlyphStart, b.GlyphCount))
            && new ReadOnlySpan<int>(_glyphCluster, a.GlyphStart, a.GlyphCount).SequenceEqual(new ReadOnlySpan<int>(o._glyphCluster, b.GlyphStart, b.GlyphCount));
    }
}
