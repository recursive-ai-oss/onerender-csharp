namespace OneRender.Layout;

public sealed partial class FragmentTree
{
    // ---------------------------------------------------------------------------------------------------------------------
    // Children added to and dropped from one fragment in place, for a long list that gained or lost a few rows. Every other fragment keeps its index; the slots of
    // dropped fragments wait for reuse (as after SpliceReshaped), and new fragments take them.
    // ---------------------------------------------------------------------------------------------------------------------

    private LayoutDelta? _structScratch;
    private int[] _structAddedList = new int[64];
    private int _structAddedTotal;
    private int[] _structRemovedList = new int[64];
    private int _structRemovedTotal;
    private int _structOldCount;

    /// <summary>The <see cref="Version"/> of the last layout that added or dropped children of a fragment in place; meaningful while it equals <see cref="Version"/>.</summary>
    internal int StructVersion { get; private set; } = -1;

    /// <summary>True when the subtree rooted at <paramref name="f"/> holds only boxes, lines and text and no table, gap or grid record, so it can be dropped or written in place.</summary>
    internal bool IsPlainSubtree(int f) => (uint)f < (uint)_count && SubtreeIsPlain(this, f);

    /// <summary>True when the whole tree <paramref name="src"/> (rooted at its fragment 0) holds only boxes, lines and text and no side record.</summary>
    internal static bool IsPlainTree(FragmentTree src) => src._count > 0 && SubtreeIsPlain(src, 0);

    /// <summary>Starts a layout that adds and drops children in place: the version moves on and the lists of what was added and dropped start empty.</summary>
    internal void BeginStructural()
    {
        _version++;
        _structAddedTotal = 0;
        _structRemovedTotal = 0;
        _structOldCount = _count;
        StructVersion = _version;
    }

    /// <summary>Takes fragment <paramref name="f"/> and everything below it out of its parent's children. Their slots are free for the next fragment that is added.</summary>
    internal void RemoveChildSubtree(int f)
    {
        int p = _parent[f], prev = _prev[f], next = _next[f];
        if (prev >= 0)
        {
            _next[prev] = next;
        }
        else if (p >= 0)
        {
            _first[p] = next;
        }

        if (next >= 0)
        {
            _prev[next] = prev;
        }
        else if (p >= 0)
        {
            _last[p] = prev;
        }

        int sp = 0;
        PushOne(ref sp, f);
        while (sp > 0)
        {
            int g = _spliceStack[--sp];
            for (int c = _first[g]; c >= 0; c = _next[c])
            {
                PushOne(ref sp, c);
            }

            if (_kind[g] == (byte)FragmentKind.Box && (uint)_box[g] < (uint)_boxFirst.Length)
            {
                _boxFirst[_box[g]] = -1;
                _boxLast[_box[g]] = -1;
            }

            int r = _run[g];
            if (r >= 0)
            {
                _garbageRuns++;
                _garbageGlyphs += _runs[r].GlyphCount;
            }

            _run[g] = -1;
            _kind[g] = DeadKind;
            _box[g] = -1;
            _parent[g] = -1;
            _first[g] = -1;
            _last[g] = -1;
            _next[g] = -1;
            _prev[g] = -1;
            _nextOfBox[g] = -1;
            _srcOf[g] = -1;
            _ex[g] = 0;
            _ox[g] = 0;
            if (_freeCount == _free.Length)
            {
                Array.Resize(ref _free, _freeCount * 2);
            }

            _free[_freeCount++] = g;
            if (_structRemovedTotal == _structRemovedList.Length)
            {
                Array.Resize(ref _structRemovedList, _structRemovedTotal * 2);
            }

            _structRemovedList[_structRemovedTotal++] = g;
        }
    }

    /// <summary>
    /// Adds a copy of the tree <paramref name="src"/> (rooted at its fragment 0, laid out alone) as a child of <paramref name="parent"/>, before child <paramref name="before"/> (the
    /// last child for -1), at offset (<paramref name="x"/>, <paramref name="y"/>) in the parent. Returns the new root fragment.
    /// </summary>
    internal int InsertChildSubtree(FragmentTree src, int parent, int before, double x, double y)
    {
        AnyScrollShift |= src.AnyScrollShift;
        AnyHidden |= src.AnyHidden;
        _structScratch ??= new LayoutDelta();
        int root = -1;
        int sp = 0;
        PushPair(ref sp, parent, 0);
        while (sp > 0)
        {
            int s = _spliceStack[--sp];
            int dp = _spliceStack[--sp];
            int d = TakeSlot();
            InitFragment(d, src._kind[s], dp, src._box[s], 0, 0, 0, 0);
            _structScratch.Reset(false);
            Overwrite(src, s, d, _structScratch);
            if (root < 0)
            {
                root = d;
                _x[d] = x;
                _y[d] = y;
            }

            if (_structAddedTotal == _structAddedList.Length)
            {
                Array.Resize(ref _structAddedList, _structAddedTotal * 2);
            }

            _structAddedList[_structAddedTotal++] = d;
            if (src._kind[s] == (byte)FragmentKind.Box)
            {
                int b = _box[d];
                if ((uint)b < (uint)_boxFirst.Length)
                {
                    _boxFirst[b] = -1;
                    _boxLast[b] = -1;
                }

                LinkBox(b, d);
            }

            for (int c = src._last[s]; c >= 0; c = src._prev[c])
            {
                PushPair(ref sp, d, c);
            }
        }

        if (before >= 0)
        {
            MoveLastBefore(parent, before);
        }

        return root;
    }

    /// <summary>
    /// Finishes a layout that added and dropped children in place: fills the pairing of <paramref name="delta"/> (every fragment stands where it stood; the added ones have no counterpart and
    /// the dropped slots are listed as gone), and compacts the glyph runs when dropped text outweighs the live one.
    /// </summary>
    internal void EndStructural(LayoutDelta delta)
    {
        int n = _count;
        int[] map = delta.BeginMap(n, _structOldCount);
        int old = Math.Min(n, _structOldCount);
        for (int i = 0; i < old; i++)
        {
            map[i] = i;
        }

        for (int i = old; i < n; i++)
        {
            map[i] = -1;
        }

        for (int k = 0; k < _structAddedTotal; k++)
        {
            int a = _structAddedList[k];
            map[a] = -1;
            delta.AddMapAdded(a);
        }

        for (int k = 0; k < _structRemovedTotal; k++)
        {
            // A dropped slot stands for nothing in the new tree, whether or not a fragment that was added took it.
            int r = _structRemovedList[k];
            if (r < n)
            {
                map[r] = -1;
            }

            delta.AddMapRemoved(r);
        }

        // Every slot that waits for reuse stands for nothing, whether it was dropped now or earlier.
        for (int k = 0; k < _freeCount; k++)
        {
            int dead = _free[k];
            if (dead < n)
            {
                map[dead] = -1;
            }
        }

        delta.EndMap();
        if (_garbageGlyphs > 4096 + (_glyphCount - _garbageGlyphs) || _garbageRuns > 1024 + (_runCount - _garbageRuns))
        {
            CompactRuns();
        }
    }
}
