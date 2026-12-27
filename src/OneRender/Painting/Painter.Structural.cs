using OneRender.Layout;
using OneRender.Style;
using OneRender.Tree;

namespace OneRender.Painting;

// Fragments added to and removed from a layout that is not laid out at the same indices as the one before it (a row inserted into or deleted from a long
// list: every fragment after it stands one slot further on). The layout delta pairs the two trees (LayoutDelta.Mapped, OldIndexOf, MapAdded*, MapRemoved*), and
// the painter follows the edit instead of painting the page again:
//
//   1. every per-fragment record of the last paint moves to the new indices, as a few block copies (the map is piecewise contiguous);
//   2. the items of removed fragments are cut out of the retained list, and the items of added fragments are painted and put in after the items of the nearest
//      fragment before them in the same paint list (the list of an owner's phase, which holds its entries in tree order);
//   3. the item indices every record holds are mapped once through the cuts and insertions, and the siblings that only moved are shifted as before.
//
// Anything outside this (an added or removed fragment that scrolls, clips, sticks, groups, decorates, is in a table, is numbered, belongs to a box that has other
// fragments, ...) declines, and the caller paints the whole list.
public sealed partial class Painter
{
    /// <summary>Tests and timings turn the in-place follow of added and removed fragments off to measure the full paint.</summary>
    internal static bool StructuralPatchEnabled = true;

    /// <summary>How many flushes followed added and removed fragments in place (a diagnostic for tests and benchmarks).</summary>
    internal int MappedPaints { get; private set; }

    // Tree-order ordinals of the fragments, for the few comparisons a patch needs (fragment indices do not follow tree order).
    private int[] _treeOrd = [];
    private bool _treeOrdValid;

    // ---- runs: pieces of the new index range that stand for consecutive old indices ----

    private int[] _rnNew = new int[16], _rnOld = new int[16], _rnLen = new int[16];
    private int _rnCount;

    private byte[]? _spareB;
    private byte[]? _spareF;
    private bool[]? _spareZ;
    private int[]? _spareI;
    private long[]? _spareL;
    private double[]? _spareD;

    // ---- the cuts and insertions of items ----

    private struct ItemOp
    {
        public int Start;
        public int End;
        public int Delta;
        public int Key; // the position among inserts at the same place: stretch
        public int Pred; // the fragment the inserted items follow (inserts only)
        public long List; // the paint list of the inserted items
        public int First; // the first record of the inserted fragments
        public int Records;
        public int Prefix; // the sum of the deltas of the ops before this one
        public int Built; // how many items were built for an insertion
    }

    private struct AddRecord
    {
        public int Fragment;
        public int Stretch;
        public int Pred;
        public int Pos;
        public int Rank;
        public int Seq;
        public long List;
        public int Rel;
        public int Op;
    }

    private ItemOp[] _itemOps = new ItemOp[16];
    private int _itemOpCount;
    private AddRecord[] _adds = new AddRecord[16];
    private int _addCount;
    private int[] _removedStart = new int[16], _removedEnd = new int[16];
    private int _removedRanges;
    private int[] _addMark = new int[64];
    private int _addStamp;
    private int[] _addRoot = new int[64];
    private bool _mappedImages;
    private int _mapSize;
    private int[] _boxSeen = new int[64], _boxNew = new int[64];
    private int _boxSeenStamp;
    private bool[] _newSpan = new bool[64];

    /// <summary>The line of <c>Painter.Structural.cs</c> that last declined to follow an added or removed fragment (a diagnostic for tests).</summary>
    internal int LastMappedDecline { get; private set; }

    private bool MFail([System.Runtime.CompilerServices.CallerLineNumber] int line = 0)
    {
        LastMappedDecline = line;
        LastPatchDecline = 100000 + line;
        return false;
    }

    // Whether the options and what the last paint recorded allow following added and removed fragments at all; nothing is changed.
    private bool MapPrecheck(LayoutDelta delta, in PaintOptions options)
    {
        if (!StructuralPatchEnabled || !delta.Mapped || delta.Aligned || delta.ReshapeRoot >= 0 || delta.OldCount != _journalCount || delta.NewCount != _tree.Count)
        {
            return MFail();
        }

        BoxTree boxes = _boxes;
        if (_tree.HasTableBorders || _tree.HasGapRules || boxes.Styled.Styles.HasVertical || _edit is not null || options.Editing is not null
            || options.HostEditing is not null || _journalEditView is not null || _journalSpell is not null || _jsRange || _selRange || _jhCaretFragment >= 0 || _jhSegCount > 0
            || _jhEmptyBox >= 0 || _jhCompBox >= 0 || _hostEdit is not null || (options.Spelling?.Count ?? 0) > 0)
        {
            return MFail();
        }

        if (_hid.Length < _n || _rMark.Length < _n)
        {
            return MFail();
        }

        return true;
    }

    private void AddRun(int newStart, int oldStart, int len)
    {
        if (_rnCount == _rnNew.Length)
        {
            Array.Resize(ref _rnNew, _rnCount * 2);
            Array.Resize(ref _rnOld, _rnCount * 2);
            Array.Resize(ref _rnLen, _rnCount * 2);
        }

        _rnNew[_rnCount] = newStart;
        _rnOld[_rnCount] = oldStart;
        _rnLen[_rnCount] = len;
        _rnCount++;
    }

    // The runs of the map; false when the old indices of the runs do not run forward (siblings in another order).
    private bool BuildRuns(LayoutDelta delta)
    {
        _rnCount = 0;
        int n = delta.NewCount;
        int prevEnd = 0;
        int i = 0;
        while (i < n)
        {
            int o = delta.OldIndexOf(i);
            if (o < 0)
            {
                i++;
                continue;
            }

            int start = i;
            i++;
            while (i < n && delta.OldIndexOf(i) == o + (i - start))
            {
                i++;
            }

            if (o < prevEnd || o + (i - start) > delta.OldCount)
            {
                return false;
            }

            prevEnd = o + (i - start);
            AddRun(start, o, i - start);
        }

        return true;
    }

    // The new index of old fragment v, or -1 when it was removed.
    private int MapFragment(int v)
    {
        if (v < 0)
        {
            return v;
        }

        if (_rnCount > 0 && _rnNew[0] == 0 && _rnOld[0] == 0 && v < _rnLen[0])
        {
            return v;
        }

        int lo = 0, hi = _rnCount - 1;
        while (lo <= hi)
        {
            int mid = (lo + hi) >> 1;
            if (v < _rnOld[mid])
            {
                hi = mid - 1;
            }
            else if (v >= _rnOld[mid] + _rnLen[mid])
            {
                lo = mid + 1;
            }
            else
            {
                return _rnNew[mid] + (v - _rnOld[mid]);
            }
        }

        return -1;
    }

    // Whether every run moves forward (or none moves back) and the other way round: then the records move in place, the runs that stay put cost nothing and the
    // others are one memory move each.
    private bool _rnForward, _rnBackward;

    private void ClassifyRuns()
    {
        _rnForward = true;
        _rnBackward = true;
        for (int k = 0; k < _rnCount; k++)
        {
            if (_rnNew[k] < _rnOld[k])
            {
                _rnForward = false;
            }

            if (_rnNew[k] > _rnOld[k])
            {
                _rnBackward = false;
            }
        }
    }

    // _flags keeps its length: it also holds the entries past the fragments, and has a spare of its own for that.
    private void Remap<T>(ref T[] a, ref T[]? spare, LayoutDelta delta, int length)
        where T : struct
    {
        if (a.Length == length && (_rnForward || _rnBackward))
        {
            if (_rnForward)
            {
                for (int k = _rnCount - 1; k >= 0; k--)
                {
                    if (_rnNew[k] != _rnOld[k])
                    {
                        Array.Copy(a, _rnOld[k], a, _rnNew[k], _rnLen[k]);
                    }
                }
            }
            else
            {
                for (int k = 0; k < _rnCount; k++)
                {
                    if (_rnNew[k] != _rnOld[k])
                    {
                        Array.Copy(a, _rnOld[k], a, _rnNew[k], _rnLen[k]);
                    }
                }
            }

            for (int k = 0; k < delta.MapAddedCount; k++)
            {
                a[delta.MapAddedAt(k)] = default;
            }

            return;
        }

        T[] to = spare is not null && spare.Length == length ? spare : new T[length];
        for (int k = 0; k < _rnCount; k++)
        {
            Array.Copy(a, _rnOld[k], to, _rnNew[k], _rnLen[k]);
        }

        for (int k = 0; k < delta.MapAddedCount; k++)
        {
            to[delta.MapAddedAt(k)] = default;
        }

        spare = a;
        a = to;
    }

    // Maps the fragment indices an array holds; false when one of them names a removed fragment.
    private bool MapValues(int[] a, int n)
    {
        for (int i = 0; i < n; i++)
        {
            int v = a[i];
            if (v < 0)
            {
                continue;
            }

            if (_rnCount > 0 && _rnNew[0] == 0 && _rnOld[0] == 0 && v < _rnLen[0])
            {
                continue;
            }

            int m = MapFragment(v);
            if (m < 0)
            {
                return false;
            }

            a[i] = m;
        }

        return true;
    }

    private static bool PlainJ(byte j) => (j & (JUnpatchable | JSpecial | JBelow | JDecoration | JOutline | JWhole)) == 0;

    // The paint list a fragment's items stand in: the phase of the owner that paints it, or -1 when it has none this path knows.
    private long ListKeyOf(int f, bool old)
    {
        if (!old && (FragmentKind)_tree.KindOf(f) == FragmentKind.Text || old && (_flags[f] & FlagIsText) != 0)
        {
            return (3L << 40) | (uint)_ownerFor[f];
        }

        long phase = _phaseOf[f] >> 40;
        return phase is 3 or 4 ? _phaseOf[f] : -1;
    }

    // Where a fragment stands in tree order. Fragments keep their slots when others come and go, so the index says nothing about order; the ordinals are
    // worked out once per patch, and only when two fragments have to be compared.
    private int TreeOrdinal(int f)
    {
        if (!_treeOrdValid)
        {
            if (_treeOrd.Length < _n)
            {
                _treeOrd = new int[Math.Max(_n, _treeOrd.Length * 2)];
            }

            int k = 0;
            int i = 0;
            while (i >= 0)
            {
                _treeOrd[i] = k++;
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

            _treeOrdValid = true;
        }

        return _treeOrd[f];
    }

    private int PreviousInOrder(int f)
    {
        int p = _tree.PreviousSiblingOf(f);
        if (p < 0)
        {
            return _tree.ParentOf(f);
        }

        for (int c = _tree.LastChildOf(p); c >= 0; c = _tree.LastChildOf(p))
        {
            p = c;
        }

        return p;
    }

    private int NextInOrder(int f)
    {
        int c = _tree.FirstChildOf(f);
        if (c >= 0)
        {
            return c;
        }

        for (int a = f; a >= 0; a = _tree.ParentOf(a))
        {
            int s = _tree.NextSiblingOf(a);
            if (s >= 0)
            {
                return s;
            }
        }

        return -1;
    }

    private void AddRemovedRange(int start, int end)
    {
        if (_removedRanges == _removedStart.Length)
        {
            Array.Resize(ref _removedStart, _removedRanges * 2);
            Array.Resize(ref _removedEnd, _removedRanges * 2);
        }

        _removedStart[_removedRanges] = start;
        _removedEnd[_removedRanges] = end;
        _removedRanges++;
    }

    // Step 1 and 2 of the file comment, for the fragments: the records move to the new indices, added fragments are classified, and the cuts and insertions
    // of items are worked out (not yet made).
    private bool MapFragments(LayoutDelta delta, in PaintOptions options)
    {
        if (!MapPrecheck(delta, in options))
        {
            return false;
        }

        if (!BuildRuns(delta))
        {
            return MFail();
        }

        _mappedImages = false;
        _removedRanges = 0;

        // What the removed fragments painted, read from the records of the last paint (old indices).
        for (int k = 0; k < delta.MapRemovedCount; k++)
        {
            int f = delta.MapRemovedAt(k);
            if (_hid[f] != 0 || (_flags[f] & (FlagAtomic | FlagScroller | FlagSticky | FlagAnchor)) != 0 || !PlainJ(_jflags[f]) || _contentLater[f] || _bordersLater[f]
                || (_phaseOf[f] >> 40) is 1 or 2 || _scrollerFor[f] >= 0 || _stickyAbove[f] >= 0 || _olStart[f] >= 0 && _olCount[f] > 0 || _barCount[f] > 0)
            {
                return MFail();
            }

            // The ids of the fragments the box still has carry their number among its fragments, which the removed one may have been ahead of.
            if (_fragBox[f] >= 0 && _fragBox[f] < _boxes.Count)
            {
                NoteOrdinalBox(_fragBox[f]);
            }

            if (_spanStart[f] >= 0 && _spanCount[f] > 0)
            {
                int s = _spanStart[f], e = s + _spanCount[f];
                if (e > _list.Count)
                {
                    return MFail();
                }

                for (int j = s; j < e && !_mappedImages; j++)
                {
                    _mappedImages = _list.NamesImage(j);
                }

                AddRemovedRange(s, e);
            }
        }

        // The records move. From here on a failure leaves them unusable.
        _shiftBroken = true;
        int n = delta.NewCount;
        _mapSize = Math.Max(_hid.Length, n);
        if (n > _hid.Length)
        {
            // More fragments than the working arrays hold: they grow by doubling, as a full paint grows them. What the arrays that are not moved held
            // (the entry lists of the full walk) is not read again before one.
            _mapSize = Math.Max(n, _hid.Length * 2);
            _listOf = new int[_mapSize];
            _nextEntry = new int[_mapSize];
            _outlineHead = new int[_mapSize];
            _outlineTail = new int[_mapSize];
            _nextOutline = new int[_mapSize];
            _deferOrder = new int[_mapSize];
            _planeRoot = new int[_mapSize];
            _planeDepth = new int[_mapSize];
            _rMark = new int[_mapSize];
            _rDone = new int[_mapSize];
            _rList = new int[_mapSize];
            _chain = new int[_mapSize];
        }

        Array.Fill(_listOf, -1);
        _lists = 0;
        ClassifyRuns();
        Remap(ref _flags, ref _spareF, delta, Math.Max(_mapSize, _flags.Length));
        Remap(ref _hid, ref _spareB, delta, _mapSize);
        Remap(ref _jflags, ref _spareB, delta, _mapSize);
        Remap(ref _contentLater, ref _spareZ, delta, _mapSize);
        Remap(ref _bordersLater, ref _spareZ, delta, _mapSize);
        Remap(ref _blendInside, ref _spareZ, delta, _mapSize);
        Remap(ref _spanStart, ref _spareI, delta, _mapSize);
        Remap(ref _spanCount, ref _spareI, delta, _mapSize);
        Remap(ref _olStart, ref _spareI, delta, _mapSize);
        Remap(ref _olCount, ref _spareI, delta, _mapSize);
        Remap(ref _barStart, ref _spareI, delta, _mapSize);
        Remap(ref _barCount, ref _spareI, delta, _mapSize);
        Remap(ref _unitEnd, ref _spareI, delta, _mapSize);
        Remap(ref _scrollEntryOf, ref _spareI, delta, _mapSize);
        Remap(ref _stickyEntryOf, ref _spareI, delta, _mapSize);
        Remap(ref _listIndex, ref _spareI, delta, _mapSize);
        Remap(ref _listCount, ref _spareI, delta, _mapSize);
        Remap(ref _ordinal, ref _spareI, delta, _mapSize);
        Remap(ref _fragBox, ref _spareI, delta, _mapSize);
        Remap(ref _ownerFor, ref _spareI, delta, _mapSize);
        Remap(ref _contextFor, ref _spareI, delta, _mapSize);
        Remap(ref _scrollerFor, ref _spareI, delta, _mapSize);
        Remap(ref _stickyAbove, ref _spareI, delta, _mapSize);
        Remap(ref _phaseOf, ref _spareL, delta, _mapSize);
        Remap(ref _absX, ref _spareD, delta, _mapSize);
        Remap(ref _absY, ref _spareD, delta, _mapSize);
        Remap(ref _baseY, ref _spareD, delta, _mapSize);
        _n = n;
        _lastTree = _tree;

        // Slots that wait for reuse stand for no fragment: the records they were left with are not read.
        for (int k = 0; k < _tree.DeadCount; k++)
        {
            int dead = _tree.DeadAt(k);
            if (dead < n)
            {
                _spanStart[dead] = -1;
                _spanCount[dead] = 0;
                _flags[dead] = 0;
                _hid[dead] = 0;
                _jflags[dead] = 0;
                _olStart[dead] = -1;
                _olCount[dead] = 0;
                _barStart[dead] = -1;
                _barCount[dead] = 0;
                _unitEnd[dead] = 0;
                _phaseOf[dead] = 0;
                _ownerFor[dead] = -1;
                _contextFor[dead] = -1;
                _scrollerFor[dead] = -1;
                _stickyAbove[dead] = -1;
                _contentLater[dead] = false;
                _bordersLater[dead] = false;
            }
        }

        if (!MapValues(_ownerFor, n) || !MapValues(_contextFor, n) || !MapValues(_scrollerFor, n) || !MapValues(_stickyAbove, n))
        {
            return MFail();
        }

        for (int i = 0; i < n; i++)
        {
            long ph = _phaseOf[i];
            if ((ph >> 40) is 2 or 3 or 4)
            {
                int owner = MapFragment((int)(uint)ph);
                if (owner < 0)
                {
                    return MFail();
                }

                _phaseOf[i] = (ph & ~0xFFFFFFFFL) | (uint)owner;
            }
        }

        for (int k = 0; k < _patchCount; k++)
        {
            if (_patch[k].Fragment >= 0)
            {
                int m = MapFragment(_patch[k].Fragment);
                if (m < 0)
                {
                    return MFail();
                }

                _patch[k].Fragment = m;
            }
        }

        _skipBackground = _skipBackground >= 0 ? MapFragment(_skipBackground) : -1;

        // A frame's items are found by the fragment that shows it, and are painted again once the page around them is patched.
        for (int k = 0; k < _painted.Count; k++)
        {
            int m = MapFragment(_painted[k].Fragment);
            if (m < 0)
            {
                return MFail();
            }

            _painted[k] = _painted[k] with { Fragment = m };
        }

        if (_sortCount > 0)
        {
            for (int k = 0; k < _sortCount; k++)
            {
                int m = MapFragment(_sortFrags[k]);
                if (m < 0)
                {
                    return MFail();
                }

                _sortFrags[k] = m;
            }
        }

        return ClassifyAdded(delta);
    }

    // The added fragments, parents before children, are classified as a full paint does, and the items of each are given the place they go to.
    private bool ClassifyAdded(LayoutDelta delta)
    {
        int n = delta.NewCount;
        if (_addMark.Length < n)
        {
            _addMark = new int[Math.Max(n, _addMark.Length * 2)];
            _addRoot = new int[_addMark.Length];
            _addStamp = 0;
        }

        if (++_addStamp == int.MaxValue)
        {
            Array.Clear(_addMark);
            _addStamp = 1;
        }

        _itemOpCount = 0;
        _addCount = 0;
        _treeOrdValid = false;
        for (int k = 0; k < delta.MapAddedCount; k++)
        {
            _addMark[delta.MapAddedAt(k)] = _addStamp;
        }

        int boxCount = _boxes.Count;
        if (_boxOrdinal.Length < boxCount)
        {
            Array.Resize(ref _boxOrdinal, Math.Max(boxCount, _boxOrdinal.Length * 2));
        }

        if (_boxSeen.Length < boxCount)
        {
            _boxSeen = new int[Math.Max(boxCount, _boxSeen.Length * 2)];
            _boxNew = new int[_boxSeen.Length];
            _boxSeenStamp = 0;
        }

        if (++_boxSeenStamp == int.MaxValue)
        {
            Array.Clear(_boxSeen);
            Array.Clear(_boxNew);
            _boxSeenStamp = 1;
        }

        // The boxes that still have a fragment which stayed.
        for (int i = 0; i < n; i++)
        {
            if (_addMark[i] != _addStamp && _fragBox[i] >= 0)
            {
                _boxSeen[_fragBox[i]] = _boxSeenStamp;
            }
        }

        _noPatch = false;
        int sortBefore = _sortCount;
        int seq = 0;
        for (int k = 0; k < delta.MapAddedCount; k++)
        {
            int root = delta.MapAddedAt(k);
            int parent = _tree.ParentOf(root);
            if (parent < 0)
            {
                return MFail();
            }

            if (_addMark[parent] == _addStamp)
            {
                continue; // reached from its own root
            }

            if (!AncestorsAllow(parent))
            {
                return MFail();
            }

            // The subtree of the added root, in tree order.
            int f = root;
            while (f >= 0)
            {
                _addRoot[f] = root;
                if (!ClassifyOne(f, sortBefore))
                {
                    return false;
                }

                if (!NoteInsert(f, seq++))
                {
                    return false;
                }

                int c = _tree.FirstChildOf(f);
                if (c >= 0)
                {
                    f = c;
                    continue;
                }

                while (true)
                {
                    if (f == root)
                    {
                        f = -1;
                        break;
                    }

                    int next = _tree.NextSiblingOf(f);
                    if (next >= 0)
                    {
                        f = next;
                        break;
                    }

                    f = _tree.ParentOf(f);
                }
            }
        }

        // Every added fragment was reached from a root whose parent stayed.
        if (seq != delta.MapAddedCount)
        {
            return MFail();
        }

        return true;
    }

    // What the fragments above an added or removed one paint must not depend on what is below them: no decoration or outline that reaches the new
    // content, no clip that comes from a stacking-context child, and no scroll or sticky scope (those cull and move their content).
    private bool AncestorsAllow(int a)
    {
        for (int guard = 0; a >= 0 && guard < 4096; a = _tree.ParentOf(a), guard++)
        {
            byte j = _jflags[a];
            if ((j & (JSpecial | JBelow | JDecoration | JOutline | JWhole)) != 0 || (a != 0 && (j & JUnpatchable) != 0) || _hid[a] != 0 || (_flags[a] & (FlagScroller | FlagSticky | FlagAnchor)) != 0)
            {
                return false;
            }
        }

        return true;
    }

    private bool ClassifyOne(int f, int sortBefore)
    {
        FragmentKind kind = (FragmentKind)_tree.KindOf(f);
        if (kind is not (FragmentKind.Box or FragmentKind.Line or FragmentKind.Text))
        {
            return MFail();
        }

        int box = _tree.BoxOf(f);
        if (box >= 0 && kind == FragmentKind.Text)
        {
            // Text fragments are not chained by box. The ids carry the number of the fragment among those of its box, so the box must be new, and its
            // fragments are numbered here in tree order as the full walk numbers them.
            if (_boxSeen[box] == _boxSeenStamp)
            {
                return MFail();
            }

            if (_boxNew[box] != _boxSeenStamp)
            {
                _boxNew[box] = _boxSeenStamp;
                _boxOrdinal[box] = 0;
            }
        }
        else if (box >= 0 && kind == FragmentKind.Box)
        {
            // The ids carry the number of the fragment among those of its box; the ones after this one have to be new too for the others to keep theirs.
            int pos = 0;
            int c = _tree.FirstFragmentOfBox(box);
            while (c >= 0 && c != f)
            {
                pos++;
                c = _tree.NextOfBoxOf(c);
            }

            if (c != f)
            {
                return MFail();
            }

            for (int later = _tree.NextOfBoxOf(f); later >= 0; later = _tree.NextOfBoxOf(later))
            {
                if (_addMark[later] != _addStamp)
                {
                    return MFail();
                }
            }

            _boxOrdinal[box] = pos;
        }

        _spanStart[f] = -1;
        _spanCount[f] = 0;
        Visit(f);
        // The allowed fragments: plain text, lines and boxes with no stacking, clip, atomic, scroll, sticky, anchor, decoration or outline of their own. What
        // their items are and where they go then follows from the tree order alone.
        if ((_flags[f] & ~FlagIsText) != 0 || _jflags[f] != 0)
        {
            return MFail();
        }

        if (_noPatch || _sortCount != sortBefore || _hid[f] != 0 || (_flags[f] & (FlagAtomic | FlagScroller | FlagSticky | FlagAnchor)) != 0 || _scrollerFor[f] >= 0 || _stickyAbove[f] >= 0
            || _contentLater[f] || _bordersLater[f] || (_phaseOf[f] >> 40) is 1 or 2 || kind == FragmentKind.Box && !PlainJ(_jflags[f]))
        {
            return MFail();
        }

        if (kind == FragmentKind.Box)
        {
            Box b = _boxes.Make(box);
            if (b.Level == BoxLevel.Block && b.Values.Display.IsListItem && b.Values.ListStyleType is not ("none" or "disc" or "circle" or "square"))
            {
                // Its number and the numbers of the items after it depend on its place among them.
                return MFail();
            }
        }

        return true;
    }

    // Works out where the items of the added fragment go (after the items of the nearest fragment before it that stands in the same paint list).
    private bool NoteInsert(int f, int seq)
    {
        FragmentKind kind = (FragmentKind)_tree.KindOf(f);
        int stretch;
        if (kind == FragmentKind.Text)
        {
            stretch = (_flags[f] & FlagIsText) != 0 ? 1 : -1;
        }
        else if (kind == FragmentKind.Box)
        {
            stretch = (_phaseOf[f] >> 40) == 4 ? 0 : 1;
        }
        else
        {
            stretch = -1;
        }

        if (stretch < 0)
        {
            return true;
        }

        long list = ListKeyOf(f, false);
        if (list < 0)
        {
            return MFail();
        }

        int rank = 0;
        int pred = -1;
        int root = _addRoot[f];
        int g = PreviousInOrder(f);
        for (int steps = 0; g >= 0; g = PreviousInOrder(g), steps++)
        {
            if (steps > 8192)
            {
                return MFail();
            }

            if (_addMark[g] == _addStamp)
            {
                // An added subtree that stands before this one in the same list is inserted before it: its root counts, this fragment's own root does not.
                int gp = _tree.ParentOf(g);
                if (g != root && gp >= 0 && _addMark[gp] != _addStamp)
                {
                    rank++;
                }

                continue;
            }

            // Allowed to stand between the added fragment and the one its items follow: an ancestor (checked on its own), or a plain fragment, which has no scope,
            // clip, effect or box of its own to paint inside. Anything else could put its items anywhere among the ones that are added.
            if (!IsAncestorOf(g, f) && ((_flags[g] & ~FlagIsText) != 0 || _jflags[g] != 0))
            {
                return MFail();
            }

            // A fragment with no items stands nowhere in particular: where its empty span sits among the items of its neighbours is only as exact as the ties the
            // earlier patches broke, so the items follow the nearest fragment before this one that has items of its own.
            if (_spanStart[g] < 0 || _spanCount[g] == 0 || _hid[g] != 0 || ListKeyOf(g, false) != list)
            {
                continue;
            }

            if ((_flags[g] & (FlagAtomic | FlagScroller | FlagSticky | FlagAnchor)) != 0 || !PlainJ((byte)(_jflags[g] & ~JOutline)))
            {
                return MFail();
            }

            pred = g;
            break;
        }

        if (pred < 0)
        {
            return MFail();
        }

        if (_addCount == _adds.Length)
        {
            Array.Resize(ref _adds, _addCount * 2);
        }

        _adds[_addCount++] = new AddRecord { Fragment = f, Stretch = stretch, Pred = pred, Pos = _spanStart[pred] + _spanCount[pred], Rank = rank, Seq = seq, List = list };
        return true;
    }

    private bool IsAncestorOf(int a, int f)
    {
        for (int p = _tree.ParentOf(f), guard = 0; p >= 0 && guard < 4096; p = _tree.ParentOf(p), guard++)
        {
            if (p == a)
            {
                return true;
            }
        }

        return false;
    }

    // Step 2 and 3 of the file comment for the items. Run after the siblings that moved were shifted.
    private bool MapItems(LayoutDelta delta, RetainedDisplayList retained)
    {
        DamageRegion damage = retained.Damage;
        BuildOps();
        if (_itemOpCount > 0 && !SortedOpsAreSound())
        {
            return MFail();
        }

        // Items that go away give up their ids before the new ones are built, which may reuse them.
        for (int k = 0; k < _removedRanges; k++)
        {
            _list.RetireRange(_removedStart[k], _removedEnd[k]);
        }

        bool cull = _cullOn;
        _cullOn = false;
        _elAny = false;
        try
        {
            // From the end of the list to the start, so the indices the earlier ops name stay what they were.
            for (int k = _itemOpCount - 1; k >= 0; k--)
            {
                ref ItemOp op = ref _itemOps[k];
                if (op.End > op.Start || op.Records == 0)
                {
                    // A cut: no items are built.
                    int newFirst = _list.Count;
                    _list.BeginStage(op.Start);
                    _list.EndStage();
                    _list.ReplaceRange(op.Start, op.End, newFirst, damage);
                    continue;
                }

                int tail = _list.Count;
                _list.BeginStage(op.Start);
                for (int r = op.First; r < op.First + op.Records; r++)
                {
                    ref AddRecord rec = ref _adds[r];
                    int f = rec.Fragment;
                    int start = _list.Count;
                    if ((FragmentKind)_tree.KindOf(f) == FragmentKind.Text)
                    {
                        PaintText(f);
                    }
                    else
                    {
                        PaintBoxDecoration(f);
                    }

                    rec.Rel = start - tail;
                    _spanStart[f] = start - tail;
                    _spanCount[f] = _list.Count - start;
                }

                if (!_list.EndStage() || _noPatch || Diagnostics.Items.Count != 0 || Diagnostics.Dropped != 0)
                {
                    _list.AbortStage(tail);
                    return MFail();
                }

                for (int j = tail; j < _list.Count && !_mappedImages; j++)
                {
                    _mappedImages = _list.NamesImage(j);
                }

                op.Built = _list.Count - tail;
                if (op.Built == 0)
                {
                    continue;
                }

                _list.ReplaceRange(op.Start, op.End, tail, damage);
            }
        }
        finally
        {
            _cullOn = cull;
        }

        // What each op added or removed, and so where the ones after it stand.
        int prefix = 0;
        for (int k = 0; k < _itemOpCount; k++)
        {
            ref ItemOp op = ref _itemOps[k];
            op.Prefix = prefix;
            op.Delta = op.End > op.Start ? -(op.End - op.Start) : op.Built;
            prefix += op.Delta;
        }

        // The records of the fragments painted now, and every index of an item the records hold.
        FinalizeItemIndices();
        if (_mappedImages)
        {
            _list.ImagesRewritten = true;
        }

        return true;
    }

    private bool SortedOpsAreSound()
    {
        for (int k = 1; k < _itemOpCount; k++)
        {
            if (_itemOps[k].Start < _itemOps[k - 1].End)
            {
                return false;
            }
        }

        return true;
    }

    // The cuts (coalesced) and insertions in list order; inserts at one place stand in the order of their stretches and ranks.
    private void BuildOps()
    {
        _itemOpCount = 0;
        // The insertions: sorted by place, stretch, the rank of the added subtree and tree order.
        Array.Sort(_adds, 0, _addCount, AddOrder.Instance);
        int r = 0;
        while (r < _addCount)
        {
            int s = r;
            while (r < _addCount && _adds[r].Pos == _adds[s].Pos && _adds[r].Stretch == _adds[s].Stretch && _adds[r].Pred == _adds[s].Pred)
            {
                r++;
            }

            AddOp(new ItemOp { Start = _adds[s].Pos, End = _adds[s].Pos, Key = _adds[s].Stretch, Pred = _adds[s].Pred, List = _adds[s].List, First = s, Records = r - s });
        }

        // The cuts: removed ranges sorted and joined when they touch.
        if (_removedRanges > 1)
        {
            Array.Sort(_removedStart, _removedEnd, 0, _removedRanges);
        }

        int c = 0;
        while (c < _removedRanges)
        {
            int start = _removedStart[c], end = _removedEnd[c];
            c++;
            while (c < _removedRanges && _removedStart[c] <= end)
            {
                end = Math.Max(end, _removedEnd[c]);
                c++;
            }

            AddOp(new ItemOp { Start = start, End = end, Key = -1 });
        }

        Array.Sort(_itemOps, 0, _itemOpCount, OpOrder.Instance);
    }

    private void AddOp(in ItemOp op)
    {
        if (_itemOpCount == _itemOps.Length)
        {
            Array.Resize(ref _itemOps, _itemOpCount * 2);
        }

        _itemOps[_itemOpCount++] = op;
    }

    private sealed class AddOrder : IComparer<AddRecord>
    {
        internal static readonly AddOrder Instance = new();

        public int Compare(AddRecord a, AddRecord b)
        {
            int c = a.Pos.CompareTo(b.Pos);
            if (c != 0)
            {
                return c;
            }

            c = a.Stretch.CompareTo(b.Stretch);
            if (c != 0)
            {
                return c;
            }

            c = a.Pred.CompareTo(b.Pred);
            if (c != 0)
            {
                return c;
            }

            c = a.Rank.CompareTo(b.Rank);
            return c != 0 ? c : a.Seq.CompareTo(b.Seq);
        }
    }

    private sealed class OpOrder : IComparer<ItemOp>
    {
        internal static readonly OpOrder Instance = new();

        public int Compare(ItemOp a, ItemOp b)
        {
            int c = a.Start.CompareTo(b.Start);
            if (c != 0)
            {
                return c;
            }

            // An insertion before a cut that starts at the same place; insertions in the order of their stretches.
            bool ai = a.End == a.Start, bi = b.End == b.Start;
            if (ai != bi)
            {
                return ai ? -1 : 1;
            }

            return a.Key.CompareTo(b.Key);
        }
    }

    // Where item j (the start of a span, an index into the list before the edits) stands after them.
    private int MapItemStart(int j)
    {
        // The number of ops that end at or before j.
        int lo = 0, hi = _itemOpCount;
        while (lo < hi)
        {
            int mid = (lo + hi) >> 1;
            if (_itemOps[mid].End <= j)
            {
                lo = mid + 1;
            }
            else
            {
                hi = mid;
            }
        }

        int prefix = lo < _itemOpCount ? _itemOps[lo].Prefix : (_itemOpCount == 0 ? 0 : _itemOps[_itemOpCount - 1].Prefix + _itemOps[_itemOpCount - 1].Delta);
        if (lo < _itemOpCount && _itemOps[lo].Start < j && _itemOps[lo].End > _itemOps[lo].Start)
        {
            // Inside a cut: it stands where the cut was.
            return _itemOps[lo].Start + prefix;
        }

        return j + prefix;
    }

    // Like MapItemStart for the exclusive end of a run of items: an end at the place of an insertion stays before what is inserted there.
    private int MapItemEnd(int j)
    {
        int lo = 0, hi = _itemOpCount;
        while (lo < hi)
        {
            int mid = (lo + hi) >> 1;
            ref ItemOp op = ref _itemOps[mid];
            bool before = op.End < j || (op.End == j && op.End > op.Start);
            if (before)
            {
                lo = mid + 1;
            }
            else
            {
                hi = mid;
            }
        }

        int prefix = lo < _itemOpCount ? _itemOps[lo].Prefix : (_itemOpCount == 0 ? 0 : _itemOps[_itemOpCount - 1].Prefix + _itemOps[_itemOpCount - 1].Delta);
        if (lo < _itemOpCount && _itemOps[lo].Start < j && _itemOps[lo].End > _itemOps[lo].Start)
        {
            return _itemOps[lo].Start + prefix;
        }

        return j + prefix;
    }

    private void FinalizeItemIndices()
    {
        int n = _n;
        if (_newSpan.Length < n)
        {
            _newSpan = new bool[Math.Max(n, _newSpan.Length * 2)];
        }

        // The inserted items stand where their op put them: the start of the op after the cuts and insertions before it.
        for (int k = 0; k < _itemOpCount; k++)
        {
            ref ItemOp op = ref _itemOps[k];
            if (op.End > op.Start || op.Records == 0)
            {
                continue;
            }

            int at = op.Start + op.Prefix;
            for (int r = op.First; r < op.First + op.Records; r++)
            {
                _newSpan[_adds[r].Fragment] = true;
            }

            for (int r = op.First; r < op.First + op.Records; r++)
            {
                int f = _adds[r].Fragment;
                _spanStart[f] = at + _adds[r].Rel;
            }
        }

        // Empty spans that stand at the place of an insertion: before the new items when the fragment comes before the one they follow, after otherwise.
        for (int f = 0; f < n; f++)
        {
            if (_newSpan[f])
            {
                continue;
            }

            int j = _spanStart[f];
            if (j >= 0)
            {
                if (_spanCount[f] == 0 && TiesWithInsert(f, j, out int placed))
                {
                    _spanStart[f] = placed;
                }
                else
                {
                    _spanStart[f] = MapItemStart(j);
                }
            }

            if (_unitEnd[f] > 0)
            {
                _unitEnd[f] = MapItemEnd(_unitEnd[f]);
            }

            if (_olStart[f] >= 0)
            {
                _olStart[f] = MapItemStart(_olStart[f]);
            }

            if (_barStart[f] >= 0)
            {
                _barStart[f] = MapItemStart(_barStart[f]);
            }
        }

        for (int k = 0; k < _itemOpCount; k++)
        {
            ref ItemOp op = ref _itemOps[k];
            if (op.End > op.Start || op.Records == 0)
            {
                continue;
            }

            for (int r = op.First; r < op.First + op.Records; r++)
            {
                _newSpan[_adds[r].Fragment] = false;
            }
        }

        _canvasStart = MapItemStart(_canvasStart);
        _vbStart = _vbStart >= 0 ? MapItemStart(_vbStart) : -1;
        _journalItems = _list.Count;
    }

    // An empty span stands between the items of the fragments before it and those after it, and nothing else says where. When items are inserted at the place
    // it stands, or the range of removed items that follows that place (every item between is gone), its place among the new items is the one its fragment has
    // among the added fragments in tree order: after the items of the added fragments before it, before those of the ones after it. Two inserts that could
    // both claim it, or an insert of another paint list, leave the place unknown (-1): a later rewrite that needs the place then paints the page again.
    // start is where it stands now, or -1 when that cannot be told.
    private bool TiesWithInsert(int f, int j, out int start)
    {
        start = 0;
        int match = -1;
        for (int k = 0; k < _itemOpCount; k++)
        {
            ref ItemOp op = ref _itemOps[k];
            if (op.End != op.Start || op.Built == 0)
            {
                continue;
            }

            int reach = op.Start;
            for (int m = k + 1; m < _itemOpCount && _itemOps[m].Start == op.Start; m++)
            {
                if (_itemOps[m].End > _itemOps[m].Start)
                {
                    reach = _itemOps[m].End;
                }
            }

            if (j < op.Start || j > reach)
            {
                continue;
            }

            if (match >= 0)
            {
                start = -1;
                return true;
            }

            match = k;
        }

        if (match < 0)
        {
            return false;
        }

        ref ItemOp hit = ref _itemOps[match];
        if (ListKeyOf(f, false) != hit.List)
        {
            start = -1;
            return true;
        }

        int ordinal = TreeOrdinal(f);
        int before = 0;
        for (int r = hit.First; r < hit.First + hit.Records; r++)
        {
            if (TreeOrdinal(_adds[r].Fragment) < ordinal)
            {
                before += _spanCount[_adds[r].Fragment];
            }
        }

        start = hit.Start + hit.Prefix + before;
        return true;
    }
}
