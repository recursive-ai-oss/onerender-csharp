namespace OneRender.Layout;

// A minimal producer, to be replaced by the one the structural layout path writes (it should fill the same LayoutDelta members).
// The pairing of a layout with the one before it when fragments were added, removed or stand at other indices (a row inserted in a long list: every fragment
// after it is one slot further on). Everything here describes the two trees and nothing about how layout got to the new one, so any layout that writes
// a tree and a copy map (`_srcOf`) gets it. A consumer that holds per-fragment records for the old tree can move them to the new indices with it.
internal sealed partial class LayoutDelta
{
    private int[] _newToOld = new int[64];
    private int[] _mapAdded = new int[16];
    private int[] _mapRemoved = new int[16];
    private int[] _mapStamp = new int[64];
    private int _stamp;

    /// <summary>True when <see cref="OldIndexOf"/>, the added and removed lists, the changed list and the shift runs describe the change by pairing the two trees; <see cref="Aligned"/> is then false.</summary>
    internal bool Mapped { get; private set; }

    /// <summary>How many fragments the earlier tree had (when <see cref="Mapped"/>).</summary>
    internal int OldCount { get; private set; }

    /// <summary>How many fragments the new tree has (when <see cref="Mapped"/>).</summary>
    internal int NewCount { get; private set; }

    /// <summary>The index in the earlier tree of the fragment <paramref name="newIndex"/> stands for, or -1 for a fragment that is new.</summary>
    internal int OldIndexOf(int newIndex) => _newToOld[newIndex];

    /// <summary>How many new fragments have no counterpart.</summary>
    internal int MapAddedCount { get; private set; }

    internal int MapAddedAt(int i) => _mapAdded[i];

    /// <summary>How many fragments of the earlier tree have no counterpart (indices in the earlier tree).</summary>
    internal int MapRemovedCount { get; private set; }

    internal int MapRemovedAt(int i) => _mapRemoved[i];

    internal int[] BeginMap(int newCount, int oldCount)
    {
        if (_newToOld.Length < newCount)
        {
            _newToOld = new int[Math.Max(newCount, _newToOld.Length * 2)];
        }

        if (_mapStamp.Length < newCount)
        {
            _mapStamp = new int[_newToOld.Length];
            _stamp = 0;
        }

        if (++_stamp == int.MaxValue)
        {
            Array.Clear(_mapStamp);
            _stamp = 1;
        }

        NewCount = newCount;
        OldCount = oldCount;
        MapAddedCount = 0;
        MapRemovedCount = 0;
        return _newToOld;
    }

    internal void EndMap() => Mapped = true;

    /// <summary>The line of the check that made the last pairing give up (a diagnostic for tests).</summary>
    internal int MapWhy { get; private set; }

    internal bool MapFail([System.Runtime.CompilerServices.CallerLineNumber] int line = 0)
    {
        MapWhy = line;
        return false;
    }

    internal void MarkInRun(int newIndex) => _mapStamp[newIndex] = _stamp;

    internal bool IsInRun(int newIndex) => _mapStamp[newIndex] == _stamp;

    internal void AddMapAdded(int f)
    {
        if (MapAddedCount == _mapAdded.Length)
        {
            Array.Resize(ref _mapAdded, MapAddedCount * 2);
        }

        _mapAdded[MapAddedCount++] = f;
    }

    internal void AddMapRemoved(int f)
    {
        if (MapRemovedCount == _mapRemoved.Length)
        {
            Array.Resize(ref _mapRemoved, MapRemovedCount * 2);
        }

        _mapRemoved[MapRemovedCount++] = f;
    }
}

public sealed partial class FragmentTree
{
    /// <summary>Whether layouts that cannot align with the one before them pair the two trees (costs a pass over both); a consumer of the pairing turns it on.</summary>
    internal static bool MapEnabled;

    private int[] _pairStack = new int[64];
    private int[] _pairSeen = new int[64];
    private int _pairSeenStamp;

    /// <summary>
    /// Pairs this tree (just laid out) with <paramref name="old"/> (the published one) when their fragments are not at the same indices, and fills <paramref name="delta"/>:
    /// the old index of every fragment, the fragments that are new and the old ones that are gone, the paired fragments whose values differ, and runs of later siblings
    /// that only moved along the block axis with everything below them unchanged. Returns false (the delta is left unaligned and not mapped) when the trees do not
    /// pair up: a box in two places, siblings in another order, table borders, gap rules, grid tracks or fragments reserved for reuse.
    /// </summary>
    internal bool TryMapAgainst(FragmentTree old, LayoutDelta delta)
    {
        if (!MapEnabled)
        {
            return false;
        }

        int n = _count, m = old._count;
        if (n == 0 || m == 0 || !ReferenceEquals(Boxes, old.Boxes) || _tbCount != 0 || old._tbCount != 0 || _grTotal != 0 || old._grTotal != 0 || _gtTotal != 0 || old._gtTotal != 0
            || _freeCount != 0 || old._freeCount != 0 || _kind[0] != old._kind[0] || _parent[0] >= 0 || old._parent[0] >= 0)
        {
            return delta.MapFail();
        }

        delta.Reset(false);
        int[] map = delta.BeginMap(n, m);
        for (int i = 0; i < n; i++)
        {
            int s = _srcOf[i];
            map[i] = s >= 0 && s < m ? s : -1;
        }

        map[0] = 0;
        int sp = 0;
        PushMap(ref sp, 0);
        int pairedWritten = 1;
        while (sp > 0)
        {
            int p = _pairStack[--sp];
            int o = map[p];
            int oc = old._first[o];
            for (int c = _first[p]; c >= 0; c = _next[c])
            {
                int mo = map[c];
                if (mo >= 0)
                {
                    // Copied from the earlier tree whole: its place there is where it was copied from.
                    if (old._parent[mo] != o || old._kind[mo] != _kind[c])
                    {
                        return delta.MapFail();
                    }

                    oc = old._next[mo];
                    continue;
                }

                FragmentKind kind = (FragmentKind)_kind[c];
                int ob = -1;
                int box = _box[c];
                if (kind == FragmentKind.Box && box >= 0)
                {
                    int cand = box < old._boxFirst.Length ? old._boxFirst[box] : -1;
                    if (cand >= 0)
                    {
                        // The same box in the earlier tree: it has to be one fragment there and here, under the paired parent, and not behind where we are.
                        if (old._nextOfBox[cand] >= 0 || _nextOfBox[c] >= 0 || old._parent[cand] != o || old._kind[cand] != _kind[c])
                        {
                            return delta.MapFail();
                        }

                        int hops = 0;
                        int q = oc;
                        while (q >= 0 && q != cand && hops++ < 64)
                        {
                            q = old._next[q];
                        }

                        if (q != cand)
                        {
                            return delta.MapFail();
                        }

                        ob = cand;
                    }
                    else if (oc >= 0 && old._kind[oc] == _kind[c] && (old._box[oc] >= _boxFirst.Length || _boxFirst[old._box[oc]] < 0) && _nextOfBox[c] < 0)
                    {
                        // A box with no counterpart standing where a box that has no counterpart stood: the node was replaced.
                        ob = oc;
                    }
                }
                else if (oc >= 0 && old._kind[oc] == _kind[c] && kind is FragmentKind.Line or FragmentKind.Text && map[c] < 0)
                {
                    ob = oc;
                }

                if (ob < 0)
                {
                    continue;
                }

                map[c] = ob;
                oc = old._next[ob];
                pairedWritten++;
                if (_first[c] >= 0)
                {
                    PushMap(ref sp, c);
                }
            }
        }

        // Every old fragment is paired at most once, with a fragment of the same kind under the paired parent.
        if (_pairSeen.Length < m)
        {
            _pairSeen = new int[Math.Max(m, _pairSeen.Length * 2)];
            _pairSeenStamp = 0;
        }

        if (++_pairSeenStamp == int.MaxValue)
        {
            Array.Clear(_pairSeen);
            _pairSeenStamp = 1;
        }

        for (int i = 0; i < n; i++)
        {
            int o = map[i];
            if (o < 0)
            {
                delta.AddMapAdded(i);
                continue;
            }

            if (_pairSeen[o] == _pairSeenStamp || old._kind[o] != _kind[i] || (i != 0 && map[_parent[i]] != old._parent[o]))
            {
                return delta.MapFail();
            }

            _pairSeen[o] = _pairSeenStamp;
        }

        for (int o = 0; o < m; o++)
        {
            if (_pairSeen[o] != _pairSeenStamp)
            {
                delta.AddMapRemoved(o);
            }
        }

        // Runs of later siblings that moved by one distance with their subtrees unchanged, and the paired fragments laid out again that differ.
        for (int p = 0; p < n; p++)
        {
            if (_srcOf[p] >= 0 || map[p] < 0 || _first[p] < 0)
            {
                continue;
            }

            FindMovedRun(old, delta, map, p);
        }

        for (int i = 0; i < n; i++)
        {
            int o = map[i];
            if (o < 0 || _srcOf[i] >= 0 || delta.IsInRun(i))
            {
                continue;
            }

            byte flags = 0;
            if (_box[i] != old._box[o])
            {
                flags = LayoutDelta.Changed | LayoutDelta.BoxChanged;
                if (_x[i] != old._x[o] || _y[i] != old._y[o] || BitsDiffer(_baseline[i], old._baseline[o]))
                {
                    flags |= LayoutDelta.Moved;
                }
            }
            else if (_x[i] != old._x[o] || _y[i] != old._y[o] || BitsDiffer(_baseline[i], old._baseline[o]))
            {
                flags = LayoutDelta.Changed | LayoutDelta.Moved;
            }
            else if (!SameValues(old, i, o, out bool overflowOnly))
            {
                flags = overflowOnly ? LayoutDelta.OverflowOnly : LayoutDelta.Changed;
            }

            if (flags != 0)
            {
                delta.Add(i, flags);
            }
        }

        delta.EndMap();
        return true;
    }

    private void PushMap(ref int sp, int v)
    {
        if (sp == _pairStack.Length)
        {
            Array.Resize(ref _pairStack, sp * 2);
        }

        _pairStack[sp++] = v;
    }

    // The last children of p that all moved down or up by the same distance with nothing below them changed, from the end of the list backwards.
    private void FindMovedRun(FragmentTree old, LayoutDelta delta, int[] map, int p)
    {
        int first = -1;
        double dy = 0;
        for (int c = _last[p]; c >= 0; c = _prev[c])
        {
            int o = map[c];
            if (o < 0 || _srcOf[c] >= 0 || _box[c] != old._box[o] || _x[c] != old._x[o] || BitsDiffer(_baseline[c], old._baseline[o]) || _y[c] == old._y[o])
            {
                break;
            }

            double d = _y[c] - old._y[o];
            if (first >= 0 && d != dy)
            {
                break;
            }

            if (!SameValues(old, c, o, out _) || !SubtreeCopied(old, c, o))
            {
                break;
            }

            dy = d;
            first = c;
        }

        if (first < 0)
        {
            return;
        }

        for (int c = first; c >= 0; c = _next[c])
        {
            delta.MarkInRun(c);
        }

        delta.AddShift(p, first, dy);
    }

    // Everything below c is a copy of everything below o: the same number of fragments, each copied from where it stood.
    private bool SubtreeCopied(FragmentTree old, int c, int o)
    {
        int count = 0;
        int sp = 0;
        for (int k = _first[c]; k >= 0; k = _next[k])
        {
            PushMap(ref sp, k);
        }

        while (sp > 0)
        {
            int f = _pairStack[--sp];
            if (_srcOf[f] < 0)
            {
                return false;
            }

            count++;
            for (int k = _first[f]; k >= 0; k = _next[k])
            {
                PushMap(ref sp, k);
            }
        }

        int oldCount = 0;
        sp = 0;
        for (int k = old._first[o]; k >= 0; k = old._next[k])
        {
            PushMap(ref sp, k);
        }

        while (sp > 0)
        {
            int f = _pairStack[--sp];
            oldCount++;
            for (int k = old._first[f]; k >= 0; k = old._next[k])
            {
                PushMap(ref sp, k);
            }
        }

        return count == oldCount;
    }
}
