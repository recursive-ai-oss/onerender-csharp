namespace OneRender.Layout;

public sealed partial class FragmentTree
{
    // Glyph runs the published tree no longer refers to after a splice; they are dropped when they outweigh the live ones.
    /// <summary>The fragment whose subtree the last <see cref="Splice"/> rewrote; meaningful while <see cref="SpliceVersion"/> equals <see cref="Version"/>.</summary>
    internal int SpliceRoot { get; private set; } = -1;

    /// <summary>The <see cref="Version"/> the last splice produced: an index built for the version before it needs only the subtree of <see cref="SpliceRoot"/> looked at again.</summary>
    internal int SpliceVersion { get; private set; } = -1;

    private int _garbageGlyphs;
    private int _garbageRuns;
    private int[] _spliceStack = new int[128];

    // Fragments that hold records outside the columns (table borders, gap rules, grid tracks) are never overwritten in place. Only a caller that
    // asks for it writes over the track sizes of a grid (OverwriteGridTracks); each longer list leaves its old slots behind, so a tree that has
    // gathered very many is not written over any more.
    private bool HasSideData(int i, bool tracks) =>
        (_tbCount > 0 && i < _tbIndex.Length && _tbIndex[i] >= 0)
        || (_grTotal > 0 && i < _grCount.Length && _grCount[i] != 0)
        || (tracks ? _gtTotal > 1 << 20 : _gtTotal > 0 && i < _gtCount.Length && _gtCount[i] != 0);

    private void PushPair(ref int sp, int d, int s)
    {
        if (sp + 2 > _spliceStack.Length)
        {
            Array.Resize(ref _spliceStack, _spliceStack.Length * 2);
        }

        _spliceStack[sp++] = d;
        _spliceStack[sp++] = s;
    }

    /// <summary>
    /// True when the subtree below fragment <paramref name="dst"/> of this tree and the whole tree <paramref name="src"/> (rooted at its fragment 0) have the same shape:
    /// the same fragments of the same kinds and boxes in the same order, and none of them holds a table, gap or grid record. With <paramref name="tracks"/>
    /// the track sizes of a grid do not count: the caller's splice writes them over as well.
    /// </summary>
    internal bool CanSplice(FragmentTree src, int dst, bool tracks = false)
    {
        if (src._count == 0 || (uint)dst >= (uint)_count)
        {
            return false;
        }

        int sp = 0;
        PushPair(ref sp, dst, 0);
        while (sp > 0)
        {
            int s = _spliceStack[--sp];
            int d = _spliceStack[--sp];
            if (_kind[d] != src._kind[s] || _box[d] != src._box[s] || HasSideData(d, tracks) || src.HasSideData(s, tracks))
            {
                return false;
            }

            int cd = _first[d], cs = src._first[s];
            while (cd >= 0 && cs >= 0)
            {
                PushPair(ref sp, cd, cs);
                cd = _next[cd];
                cs = src._next[cs];
            }

            if (cd >= 0 || cs >= 0)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Writes what <paramref name="src"/> laid out for a box over the fragments below <paramref name="dst"/> (see <see cref="CanSplice"/>), in place, so every other fragment keeps its index.
    /// The fragment <paramref name="dst"/> itself is not changed. <paramref name="delta"/> receives the fragments whose values differ.
    /// With <paramref name="more"/> the splice is a further one of the same layout: the list goes on and the version stays.
    /// </summary>
    internal void Splice(FragmentTree src, int dst, LayoutDelta delta, bool more = false)
    {
        if (!more)
        {
            delta.Reset(true);
        }

        AnyScrollShift |= src.AnyScrollShift;
        AnyHidden |= src.AnyHidden;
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
            while (cd >= 0 && cs >= 0)
            {
                PushPair(ref sp, cd, cs);
                cd = _next[cd];
                cs = src._next[cs];
            }
        }

        TakeBaseline(src, dst, delta);
        OverwriteGridTracks(src, 0, dst);
        if (!SameOverflowAs(dst, src, 0))
        {
            // The box clips, so only its own scrollable area changed (a field's text growing past its edge).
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

        if (!more)
        {
            _version++;
        }

        SpliceRoot = dst;
        SpliceVersion = _version;
        if (_garbageGlyphs > 4096 + (_glyphCount - _garbageGlyphs) || _garbageRuns > 1024 + (_runCount - _garbageRuns))
        {
            CompactRuns();
        }
    }

    // The box's own baseline may differ when nothing reads it (a field that gained its first line).
    private void TakeBaseline(FragmentTree src, int dst, LayoutDelta delta)
    {
        if (BitsDiffer(_baseline[dst], src._baseline[0]))
        {
            _baseline[dst] = src._baseline[0];
            delta.Add(dst, LayoutDelta.Changed | LayoutDelta.Moved);
        }
    }

    private void Overwrite(FragmentTree src, int s, int d, LayoutDelta delta)
    {
        byte flags = 0;
        if (_x[d] != src._x[s] || _y[d] != src._y[s] || BitsDiffer(_baseline[d], src._baseline[s]))
        {
            flags = LayoutDelta.Changed | LayoutDelta.Moved;
        }
        else if (!SameValuesAt(d, src, s, out bool overflowOnly))
        {
            flags = overflowOnly ? LayoutDelta.OverflowOnly : LayoutDelta.Changed;
        }

        if (flags != 0)
        {
            delta.Add(d, flags);
        }

        _traits[d] = src._traits[s];
        _anchorBox[d] = src._anchorBox[s];
        _anchorAxes[d] = src._anchorAxes[s];
        _anchorDx[d] = src._anchorDx[s];
        _anchorDy[d] = src._anchorDy[s];
        _textStart[d] = src._textStart[s];
        _textLength[d] = src._textLength[s];
        _fragmentainer[d] = src._fragmentainer[s];
        _x[d] = src._x[s];
        _y[d] = src._y[s];
        _w[d] = src._w[s];
        _h[d] = src._h[s];
        _baseline[d] = src._baseline[s];
        _lineEdge[d] = src._lineEdge[s];
        _srcOf[d] = -1;
        OverwriteEdges(src, s, d);
        OverwriteGridTracks(src, s, d);

        int rs = src._run[s], rd = _run[d];
        if (rs < 0)
        {
            if (rd >= 0)
            {
                _garbageRuns++;
                _garbageGlyphs += _runs[rd].GlyphCount;
                _run[d] = -1;
            }

            return;
        }

        if (rd >= 0 && SameRunAt(d, src, s))
        {
            return;
        }

        GlyphRun r = src._runs[rs];
        GlyphRunId id = AddGlyphRun(
            r.Face, r.FontSize, r.TextStart, r.TextLength, r.RightToLeft,
            new ReadOnlySpan<int>(src._glyphId, r.GlyphStart, r.GlyphCount),
            new ReadOnlySpan<double>(src._glyphX, r.GlyphStart, r.GlyphCount),
            new ReadOnlySpan<double>(src._glyphY, r.GlyphStart, r.GlyphCount),
            new ReadOnlySpan<int>(src._glyphCluster, r.GlyphStart, r.GlyphCount), r.SyntheticBold, r.SyntheticSlant, r.Upright, r.Wait);
        if (rd >= 0)
        {
            _garbageRuns++;
            _garbageGlyphs += _runs[rd].GlyphCount;
        }

        _run[d] = id.Index;
    }

    // Gives fragment d the border, padding, containing block and overflow of fragment s of source, reusing d's slots.
    private void OverwriteEdges(FragmentTree source, int s, int d)
    {
        int slot = source._ex[s];
        if (slot == 0)
        {
            if (_ex[d] != 0)
            {
                _ed[_ex[d] - 1] = new EdgeData { ContainingRect = NoContainingRect };
            }
        }
        else
        {
            EdgeData data = source._ed[slot - 1];
            if (_ex[d] == 0)
            {
                SlotOf(d) = data;
            }
            else
            {
                _ed[_ex[d] - 1] = data;
            }
        }

        Rect ov = source.OverflowOf(s);
        if (_ox[d] != 0)
        {
            _ov[_ox[d] - 1] = ov;
        }
        else if (!ov.Equals(new Rect(0, 0, _w[d], _h[d])))
        {
            OverflowSlotOf(d) = ov;
        }
    }

    /// <summary>True when fragment <paramref name="i"/> has the border, padding and traits fragment <paramref name="j"/> of <paramref name="o"/> has.</summary>
    internal bool SameEdgesAs(int i, FragmentTree o, int j) =>
        _traits[i] == o._traits[j] && _anchorBox[i] == o._anchorBox[j] && _anchorAxes[i] == o._anchorAxes[j] && _anchorDx[i] == o._anchorDx[j] && _anchorDy[i] == o._anchorDy[j] && _fragmentainer[i] == o._fragmentainer[j]
        && BorderOf(i).Equals(o.BorderOf(j)) && PaddingOf(i).Equals(o.PaddingOf(j));

    internal bool SameOverflowAs(int i, FragmentTree o, int j) => OverflowOf(i).Equals(o.OverflowOf(j));

    private bool SameValuesAt(int i, FragmentTree o, int j, out bool overflowOnly)
    {
        overflowOnly = false;
        if (_w[i] != o._w[j] || _h[i] != o._h[j] || _traits[i] != o._traits[j] || _anchorBox[i] != o._anchorBox[j] || _anchorAxes[i] != o._anchorAxes[j] || _anchorDx[i] != o._anchorDx[j] || _anchorDy[i] != o._anchorDy[j] || _fragmentainer[i] != o._fragmentainer[j]
            || _textStart[i] != o._textStart[j] || _textLength[i] != o._textLength[j]
            || !BorderOf(i).Equals(o.BorderOf(j)) || !PaddingOf(i).Equals(o.PaddingOf(j)))
        {
            return false;
        }

        if (!SameRunAt(i, o, j))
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

    private bool SameRunAt(int i, FragmentTree o, int j)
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
            && a.RightToLeft == b.RightToLeft && a.GlyphCount == b.GlyphCount && a.SyntheticBold == b.SyntheticBold && a.SyntheticSlant == b.SyntheticSlant && a.Upright == b.Upright
            && new ReadOnlySpan<int>(_glyphId, a.GlyphStart, a.GlyphCount).SequenceEqual(new ReadOnlySpan<int>(o._glyphId, b.GlyphStart, b.GlyphCount))
            && new ReadOnlySpan<double>(_glyphX, a.GlyphStart, a.GlyphCount).SequenceEqual(new ReadOnlySpan<double>(o._glyphX, b.GlyphStart, b.GlyphCount))
            && new ReadOnlySpan<double>(_glyphY, a.GlyphStart, a.GlyphCount).SequenceEqual(new ReadOnlySpan<double>(o._glyphY, b.GlyphStart, b.GlyphCount))
            && new ReadOnlySpan<int>(_glyphCluster, a.GlyphStart, a.GlyphCount).SequenceEqual(new ReadOnlySpan<int>(o._glyphCluster, b.GlyphStart, b.GlyphCount));
    }

    // Spare storage the compaction writes into, then swaps with the live arrays, so that a page edited for hours allocates nothing once warm.
    private GlyphRun[]? _spareRuns;
    private int[]? _spareGlyphId, _spareGlyphCluster, _runMapScratch;
    private double[]? _spareGlyphX, _spareGlyphY;
    private bool[]? _doneScratch;

    // Keeps only the glyph runs some fragment still points to, in the order of the fragments; a run several fragments share stays shared.
    private void CompactRuns()
    {
        if (_runMapScratch is null || _runMapScratch.Length < _runCount)
        {
            _runMapScratch = new int[Math.Max(_runCount, 64) * 2];
        }

        int[] map = _runMapScratch;
        Array.Fill(map, -1, 0, _runCount);
        int liveRuns = 0, liveGlyphs = 0;
        for (int i = 0; i < _count; i++)
        {
            int r = _run[i];
            if (r >= 0 && map[r] < 0)
            {
                map[r] = liveRuns++;
                liveGlyphs += _runs[r].GlyphCount;
            }
        }

        // Room to grow before the next compaction is due, so the arrays are not resized in between.
        int glyphRoom = liveGlyphs + (liveGlyphs / 2) + 8192, runRoom = liveRuns + (liveRuns / 2) + 2048;
        if (_spareRuns is null || _spareRuns.Length < runRoom)
        {
            _spareRuns = new GlyphRun[runRoom];
        }

        if (_spareGlyphId is null || _spareGlyphId.Length < glyphRoom)
        {
            _spareGlyphId = new int[glyphRoom];
            _spareGlyphX = new double[glyphRoom];
            _spareGlyphY = new double[glyphRoom];
            _spareGlyphCluster = new int[glyphRoom];
        }

        if (_doneScratch is null || _doneScratch.Length < liveRuns)
        {
            _doneScratch = new bool[Math.Max(liveRuns, 64) * 2];
        }

        Array.Clear(_doneScratch, 0, liveRuns);
        GlyphRun[] runs = _spareRuns;
        int[] ids = _spareGlyphId, gc = _spareGlyphCluster!;
        double[] gx = _spareGlyphX!, gy = _spareGlyphY!;
        bool[] done = _doneScratch;
        int at = 0;
        for (int i = 0; i < _count; i++)
        {
            int r = _run[i];
            if (r < 0)
            {
                continue;
            }

            int m = map[r];
            if (!done[m])
            {
                done[m] = true;
                GlyphRun g = _runs[r];
                Array.Copy(_glyphId, g.GlyphStart, ids, at, g.GlyphCount);
                Array.Copy(_glyphX, g.GlyphStart, gx, at, g.GlyphCount);
                Array.Copy(_glyphY, g.GlyphStart, gy, at, g.GlyphCount);
                Array.Copy(_glyphCluster, g.GlyphStart, gc, at, g.GlyphCount);
                runs[m] = new GlyphRun(g.Face, g.FontSize, at, g.GlyphCount, g.TextStart, g.TextLength, g.RightToLeft) { SyntheticBold = g.SyntheticBold, SyntheticSlant = g.SyntheticSlant, Upright = g.Upright, Wait = g.Wait };
                at += g.GlyphCount;
            }

            _run[i] = m;
        }

        (_spareRuns, _runs) = (_runs, runs);
        (_spareGlyphId, _glyphId) = (_glyphId, ids);
        (_spareGlyphX, _glyphX) = (_glyphX, gx);
        (_spareGlyphY, _glyphY) = (_glyphY, gy);
        (_spareGlyphCluster, _glyphCluster) = (_glyphCluster, gc);
        _runCount = liveRuns;
        _glyphCount = at;
        _garbageGlyphs = 0;
        _garbageRuns = 0;
    }

    /// <summary>
    /// Compares every value of this tree with <paramref name="o"/>, fragment by fragment in index order (tests and tooling). Returns null when they are the same,
    /// otherwise a description of the first difference.
    /// </summary>
    internal string? FirstDifferenceFrom(FragmentTree o)
    {
        if (_count != o._count)
        {
            return "fragment count " + _count + " against " + o._count;
        }

        for (int i = 0; i < _count; i++)
        {
            string? what = null;
            if (_kind[i] != o._kind[i] || _box[i] != o._box[i] || _parent[i] != o._parent[i] || _first[i] != o._first[i] || _next[i] != o._next[i])
            {
                what = "structure";
            }
            else if (BitsDiffer(_x[i], o._x[i]) || BitsDiffer(_y[i], o._y[i]) || BitsDiffer(_w[i], o._w[i]) || BitsDiffer(_h[i], o._h[i]) || BitsDiffer(_baseline[i], o._baseline[i]))
            {
                what = "rectangle or baseline";
            }
            else if (!SameValuesAt(i, o, i, out _) || !OverflowOf(i).Equals(o.OverflowOf(i)) || !_lineEdge[i].Equals(o._lineEdge[i]))
            {
                what = "values";
            }

            if (what is not null)
            {
                return what + " of fragment " + i + " (" + (FragmentKind)_kind[i] + " of box " + _box[i] + ")";
            }
        }

        return null;
    }
}
