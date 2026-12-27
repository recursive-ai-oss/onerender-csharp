namespace OneRender.Layout;

public sealed partial class FragmentTree
{
    // The kind of a slot no fragment uses any more: a line that an edit removed from a text area, say. Such a slot is linked to nothing, is skipped by every
    // walk of the tree, and is handed to the next fragment a splice adds, so a field edited for hours does not grow the columns.
    internal const byte DeadKind = 255;

    private int[] _free = new int[16];
    private int _freeCount;

    /// <summary>The <see cref="Version"/> of the last splice that gave its box a different set of fragments; meaningful while it equals <see cref="Version"/>.</summary>
    internal int ReshapeVersion { get; private set; } = -1;

    /// <summary>
    /// True once a reshaped splice has given this tree fragments that take free slots: siblings may then stand in the tree in another order than their slots, so the
    /// layout after it cannot say that slot i of the next layout is the fragment of slot i here. A layout starts from an empty tree and clears it.
    /// </summary>
    internal bool SlotsOutOfTreeOrder { get; private set; }

    /// <summary>True when fragment <paramref name="i"/> was removed by a splice and not yet reused.</summary>
    internal bool IsDead(int i) => _kind[i] == DeadKind;

    /// <summary>How many slots wait for reuse.</summary>
    internal int DeadCount => _freeCount;

    /// <summary>The <paramref name="k"/>-th slot waiting for reuse.</summary>
    internal int DeadAt(int k) => _free[k];

    private int TakeSlot()
    {
        if (_freeCount == 0)
        {
            // Out of free slots: the columns are extended by a stretch of them in one step, so a field that keeps gaining lines changes the size of the tree
            // once in a long while, not with every line (what is indexed by fragment count has to be built again each time it changes).
            int reserve = 64 + (_count / 64);
            while (_count + reserve > _kind.Length)
            {
                Grow();
            }

            if (_free.Length < reserve)
            {
                Array.Resize(ref _free, reserve * 2);
            }

            for (int k = reserve - 1; k >= 0; k--)
            {
                int slot = _count + k;
                InitFragment(slot, DeadKind, -1, -1, 0, 0, 0, 0);
                _free[_freeCount++] = slot;
            }

            _count += reserve;
        }

        return _free[--_freeCount];
    }

    private static bool SpliceKind(byte kind) => kind is (byte)FragmentKind.Box or (byte)FragmentKind.Line or (byte)FragmentKind.Text;

    /// <summary>
    /// True when the subtree of this tree below fragment <paramref name="dst"/> can be replaced by <paramref name="src"/> (rooted at its fragment 0) even though they
    /// do not have the same shape: both are made of boxes, lines and text only, hold no table, gap or grid record, and the roots are the same box.
    /// With <paramref name="tracks"/> the track sizes of a grid do not count, as in <see cref="CanSplice"/>.
    /// </summary>
    internal bool CanSpliceReshaped(FragmentTree src, int dst, bool tracks = false)
    {
        if (src._count == 0 || (uint)dst >= (uint)_count || _kind[dst] != src._kind[0] || _box[dst] != src._box[0])
        {
            return false;
        }

        return SubtreeIsPlain(this, dst, tracks) && SubtreeIsPlain(src, 0, tracks);
    }

    private static bool SubtreeIsPlain(FragmentTree t, int root, bool tracks = false)
    {
        int sp = 0;
        t.PushOne(ref sp, root);
        while (sp > 0)
        {
            int f = t._spliceStack[--sp];
            if (!SpliceKind(t._kind[f]) || t.HasSideData(f, tracks))
            {
                return false;
            }

            for (int c = t._first[f]; c >= 0; c = t._next[c])
            {
                t.PushOne(ref sp, c);
            }
        }

        return true;
    }

    private void PushOne(ref int sp, int v)
    {
        if (sp + 1 > _spliceStack.Length)
        {
            Array.Resize(ref _spliceStack, _spliceStack.Length * 2);
        }

        _spliceStack[sp++] = v;
    }

    /// <summary>
    /// Like <see cref="Splice"/> for a subtree that came out with other fragments than it had (a line added to a text area, the first character of an empty field): fragments
    /// that have a counterpart are overwritten in place, extra old ones are removed (their slots wait for reuse) and extra new ones take a free slot or the end of the columns.
    /// Every fragment outside the subtree keeps its index. <paramref name="delta"/> is not aligned and lists what was added and removed.
    /// </summary>
    internal void SpliceReshaped(FragmentTree src, int dst, LayoutDelta delta)
    {
        delta.Reset(false);
        delta.BeginReshape(dst);
        AnyScrollShift |= src.AnyScrollShift;
        AnyHidden |= src.AnyHidden;
        ForgetChainsBelow(dst);

        int sp = 0;
        PushPair(ref sp, dst, 0);
        while (sp > 0)
        {
            int s = _spliceStack[--sp];
            int d = _spliceStack[--sp];
            if (d != dst)
            {
                Overwrite(src, s, d, delta);
            }

            int cd = _first[d], cs = src._first[s];
            int lastMatched = -1;
            // Children are paired in order while they stand for the same box.
            while (cd >= 0 && cs >= 0 && _kind[cd] == src._kind[cs] && _box[cd] == src._box[cs])
            {
                PushPair(ref sp, cd, cs);
                lastMatched = cd;
                cd = _next[cd];
                cs = src._next[cs];
            }

            if (cd >= 0)
            {
                // The rest of the old children go.
                if (lastMatched >= 0)
                {
                    _next[lastMatched] = -1;
                    _last[d] = lastMatched;
                }
                else
                {
                    _first[d] = -1;
                    _last[d] = -1;
                }

                while (cd >= 0)
                {
                    int next = _next[cd];
                    _prev[cd] = -1;
                    _next[cd] = -1;
                    _parent[cd] = -1;
                    KillSubtree(cd, delta, ref sp);
                    cd = next;
                }
            }

            // The rest of the new children are added after the matched ones.
            while (cs >= 0)
            {
                CreateSubtree(src, cs, d, delta, ref sp);
                cs = src._next[cs];
            }
        }

        LinkChainsBelow(dst);
        SlotsOutOfTreeOrder = true;
        TakeBaseline(src, dst, delta);
        OverwriteGridTracks(src, 0, dst);
        if (!SameOverflowAs(dst, src, 0))
        {
            Rect ov = src.OverflowOf(0);
            if (_ox[dst] != 0)
            {
                _ov[_ox[dst] - 1] = ov;
            }
            else
            {
                OverflowSlotOf(dst) = ov;
            }

            delta.Add(dst, LayoutDelta.OverflowOnly);
        }

        _version++;
        SpliceRoot = dst;
        SpliceVersion = _version;
        ReshapeVersion = _version;
        if (_garbageGlyphs > 4096 + (_glyphCount - _garbageGlyphs) || _garbageRuns > 1024 + (_runCount - _garbageRuns))
        {
            CompactRuns();
        }
    }

    // Removes a detached subtree: its slots are marked dead and queued for reuse. The walk uses the splice stack only from `sp` up, so the pairs
    // still waiting to be written stay.
    private void KillSubtree(int root, LayoutDelta delta, ref int sp)
    {
        int top = sp;
        PushOne(ref sp, root);
        while (sp > top)
        {
            int f = _spliceStack[--sp];
            for (int c = _first[f]; c >= 0; c = _next[c])
            {
                PushOne(ref sp, c);
            }

            int r = _run[f];
            if (r >= 0)
            {
                _garbageRuns++;
                _garbageGlyphs += _runs[r].GlyphCount;
            }

            _run[f] = -1;
            _kind[f] = DeadKind;
            _box[f] = -1;
            _parent[f] = -1;
            _first[f] = -1;
            _last[f] = -1;
            _next[f] = -1;
            _prev[f] = -1;
            _nextOfBox[f] = -1;
            _srcOf[f] = -1;
            _ex[f] = 0;
            _ox[f] = 0;
            DropGridTracks(f);
            if (_freeCount == _free.Length)
            {
                Array.Resize(ref _free, _freeCount * 2);
            }

            _free[_freeCount++] = f;
            delta.AddRemoved(f);
        }
    }

    // Adds a copy of the subtree of src rooted at s as the last child of d.
    private void CreateSubtree(FragmentTree src, int s0, int d0, LayoutDelta delta, ref int sp)
    {
        int top = sp;
        PushPair(ref sp, d0, s0);
        while (sp > top)
        {
            int s = _spliceStack[--sp];
            int dp = _spliceStack[--sp];
            int d = TakeSlot();
            InitFragment(d, src._kind[s], dp, src._box[s], 0, 0, 0, 0);
            Overwrite(src, s, d, delta);
            delta.AddAdded(d);
            for (int c = src._last[s]; c >= 0; c = src._prev[c])
            {
                PushPair(ref sp, d, c);
            }
        }
    }

    // The boxes below dst are laid out again, and so are their fragments' chains.
    private void ForgetChainsBelow(int dst)
    {
        int sp = 0;
        for (int c = _first[dst]; c >= 0; c = _next[c])
        {
            PushOne(ref sp, c);
        }

        while (sp > 0)
        {
            int f = _spliceStack[--sp];
            if (_kind[f] == (byte)FragmentKind.Box && (uint)_box[f] < (uint)_boxFirst.Length)
            {
                _boxFirst[_box[f]] = -1;
                _boxLast[_box[f]] = -1;
            }

            _nextOfBox[f] = -1;
            for (int c = _first[f]; c >= 0; c = _next[c])
            {
                PushOne(ref sp, c);
            }
        }
    }

    // Chains the box fragments below dst per box, in tree order.
    private void LinkChainsBelow(int dst)
    {
        int f = _first[dst];
        if (f < 0)
        {
            return;
        }

        while (true)
        {
            if (_kind[f] == (byte)FragmentKind.Box)
            {
                // A box the change added to the box tree may be past the ends of the chain columns.
                _nextOfBox[f] = -1;
                LinkBox(_box[f], f);
            }

            int c = _first[f];
            if (c >= 0)
            {
                f = c;
                continue;
            }

            while (f != dst && _next[f] < 0)
            {
                f = _parent[f];
            }

            if (f == dst)
            {
                return;
            }

            f = _next[f];
        }
    }

    /// <summary>
    /// Compares the trees as they are read: the fragments reachable from the root, in tree order, value for value, without regard to the slots they sit in. Null when equal,
    /// otherwise a description of the first difference (tests and tooling).
    /// </summary>
    internal string? FirstDifferenceByWalk(FragmentTree o)
    {
        if (_count == 0 || o._count == 0)
        {
            return _count == o._count ? null : "one tree is empty";
        }

        int sp = 0;
        PushPair(ref sp, 0, 0);
        while (sp > 0)
        {
            int j = _spliceStack[--sp];
            int i = _spliceStack[--sp];
            string? what = null;
            if (_kind[i] != o._kind[j] || _box[i] != o._box[j])
            {
                what = "structure";
            }
            else if (BitsDiffer(_x[i], o._x[j]) || BitsDiffer(_y[i], o._y[j]) || BitsDiffer(_w[i], o._w[j]) || BitsDiffer(_h[i], o._h[j]) || BitsDiffer(_baseline[i], o._baseline[j]))
            {
                what = "rectangle or baseline";
            }
            else if (!SameValuesAt(i, o, j, out _) || !OverflowOf(i).Equals(o.OverflowOf(j)) || !_lineEdge[i].Equals(o._lineEdge[j]))
            {
                what = "values";
            }

            if (what is not null)
            {
                return what + " of fragment " + i + " (" + (FragmentKind)_kind[i] + " of box " + _box[i] + ")";
            }

            int ci = _first[i], cj = o._first[j];
            var mine = new List<int>();
            var theirs = new List<int>();
            for (; ci >= 0; ci = _next[ci])
            {
                mine.Add(ci);
            }

            for (; cj >= 0; cj = o._next[cj])
            {
                theirs.Add(cj);
            }

            if (mine.Count != theirs.Count)
            {
                return "child count of fragment " + i + " (" + mine.Count + " against " + theirs.Count + ")";
            }

            for (int k = mine.Count - 1; k >= 0; k--)
            {
                PushPair(ref sp, mine[k], theirs[k]);
            }
        }

        return null;
    }

    /// <summary>True when the fragments of every box chain in tree order from <see cref="FirstFragmentOfBox"/> (tests).</summary>
    internal bool BoxChainsAgreeWithTree()
    {
        var seen = new Dictionary<int, int>();
        int sp = 0;
        PushOne(ref sp, 0);
        var order = new List<int>();
        while (sp > 0)
        {
            int f = _spliceStack[--sp];
            if (_kind[f] == (byte)FragmentKind.Box)
            {
                order.Add(f);
            }

            for (int c = _last[f]; c >= 0; c = _prev[c])
            {
                PushOne(ref sp, c);
            }
        }

        foreach (int f in order)
        {
            int b = _box[f];
            int expected = seen.TryGetValue(b, out int prev) ? _nextOfBox[prev] : _boxFirst[b];
            if (expected != f)
            {
                return false;
            }

            seen[b] = f;
        }

        foreach ((int b, int last) in seen)
        {
            if (_boxLast[b] != last || _nextOfBox[last] >= 0)
            {
                return false;
            }
        }

        return true;
    }
}
