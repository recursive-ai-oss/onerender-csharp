using OneRender.Layout;
using OneRender.Style;
using OneRender.Tree;

namespace OneRender.Painting;

// The order of positioned boxes that share a z-index, for the painter and the hit tester.
internal sealed class OutOfFlowOrder
{
    private int[] _boxRank = [];
    private int[] _boxRankEnd = [];
    private long[] _blocks = new long[64];
    private int[] _starts = new int[64];
    private long[] _rest = new long[64];
    private int[] _earliest = new int[128];
    private int[] _unitEndAt = new int[64];
    private int[] _newPlace = new int[64];
    private FragmentTree _tree = null!;
    private BoxTree _boxes = null!;

    // CSS2 Appendix E paints positioned boxes of one z-index in tree order. The walk meets them in fragment order, where an absolutely
    // positioned box can come after content that follows it (the lines of an inline formatting context, the rows of a table), so those
    // boxes, each with the positioned boxes inside it, are moved back to where they stand among the others.
    public void Apply(FragmentTree tree, BoxTree boxes, long[] sortKeys, int[] sortFrags, int count)
    {
        _tree = tree;
        _boxes = boxes;
        Reorder(sortKeys, sortFrags, count);
        _tree = null!;
        _boxes = null!;
    }

    private void Reorder(long[] sortKeys, int[] sortFrags, int count)
    {
        int first = 0;
        while (first < count && !IsOutOfFlowFragment(sortFrags[first]))
        {
            first++;
        }

        if (first == count || count < 2)
        {
            return;
        }

        RankBoxes();
        if (_unitEndAt.Length < count)
        {
            _unitEndAt = new int[sortKeys.Length];
            _newPlace = new int[sortKeys.Length];
            _blocks = new long[sortKeys.Length];
            _starts = new int[sortKeys.Length];
            _rest = new long[sortKeys.Length];
            _earliest = new int[sortKeys.Length * 2];
        }

        // A unit is an out-of-flow box with the entries of its subtree, which the walk put right after it; every other entry is on its own.
        int rest = 0;
        for (int k = 0; k < count;)
        {
            int end = k + 1;
            if (IsOutOfFlowFragment(sortFrags[k]))
            {
                int head = _tree.BoxOf(sortFrags[k]);
                while (end < count && RankOf(sortFrags[end]) is var r && r > _boxRank[head] && r < _boxRankEnd[head])
                {
                    end++;
                }
            }
            else
            {
                _rest[rest++] = ((long)RankOf(sortFrags[k]) << 32) | (uint)k;
            }

            _unitEndAt[k] = end;
            k = end;
        }

        // The entries on their own by rank, with a tree over them that gives the earliest place in the walk of any run of ranks.
        Array.Sort(_rest, 0, rest);
        for (int i = 0; i < rest; i++)
        {
            _earliest[rest + i] = (int)_rest[i];
        }

        for (int i = rest - 1; i > 0; i--)
        {
            _earliest[i] = Math.Min(_earliest[i * 2], _earliest[(i * 2) + 1]);
        }

        // An out-of-flow box goes before the first entry that comes from a later sibling of its own, where the walk had that sibling first.
        // Only siblings are compared: elsewhere the walk's order stands, which carries the `order` of flex and grid items.
        int blocks = 0;
        for (int k = 0; k < count; k = _unitEndAt[k])
        {
            long at = ((long)k << 32) | 0x80000000L;
            if (IsOutOfFlowFragment(sortFrags[k]))
            {
                int head = _tree.BoxOf(sortFrags[k]);
                int parent = _boxes.ParentOf(head);
                int before = parent < 0 ? k : Math.Min(k, EarliestOfRanks(rest, _boxRankEnd[head], _boxRankEnd[parent]));
                at = ((long)before << 32) | (uint)_boxRank[head];
            }

            _starts[blocks] = k;
            _blocks[blocks++] = at;
        }

        Array.Sort(_blocks, _starts, 0, blocks);
        bool moved = false;
        for (int i = 0, place = 0; i < blocks; i++)
        {
            for (int k = _starts[i]; k < _unitEndAt[_starts[i]]; k++)
            {
                moved |= k != place;
                _newPlace[k] = place++;
            }
        }

        if (!moved)
        {
            return;
        }

        // A key's order is a place in the walk, its own or that of the first piece of its box; the top layer's carries a rank above it.
        for (int k = 0; k < count; k++)
        {
            long key = sortKeys[k];
            uint order = (uint)key;
            uint old = (int)((key >> 32) - 0x80000000L) == int.MaxValue ? order & 0xFFFFFF : order;
            if (old < (uint)count)
            {
                sortKeys[k] = (key & ~0xFFFFFFFFL) | (order - old + (uint)_newPlace[old]);
            }
        }
    }

    // An absolutely positioned child of a flex or grid container is left alone: the walk already paints it as an item of order 0 among
    // items whose `order` moves them (Flexbox §5.4.1).
    private bool IsOutOfFlowFragment(int f) =>
        (FragmentKind)_tree.KindOf(f) == FragmentKind.Box && _tree.BoxOf(f) is var b && b >= 0
        && _boxes.Make(b).Values.Position is PositionKind.Absolute or PositionKind.Fixed
        && (_boxes.ParentOf(b) is var p && (p < 0 || _boxes.Make(p).Context is not (FormattingContext.Flex or FormattingContext.Grid)));

    // The least walk place among the entries on their own whose rank is in [from, to), or int.MaxValue.
    private int EarliestOfRanks(int rest, int from, int to)
    {
        int low = FirstAtRank(rest, from), high = FirstAtRank(rest, to), least = int.MaxValue;
        for (low += rest, high += rest; low < high; low >>= 1, high >>= 1)
        {
            if ((low & 1) != 0)
            {
                least = Math.Min(least, _earliest[low++]);
            }

            if ((high & 1) != 0)
            {
                least = Math.Min(least, _earliest[--high]);
            }
        }

        return least;
    }

    private int FirstAtRank(int rest, int rank)
    {
        int low = 0, high = rest;
        while (low < high)
        {
            int middle = (low + high) >> 1;
            if ((int)(_rest[middle] >> 32) < rank)
            {
                low = middle + 1;
            }
            else
            {
                high = middle;
            }
        }

        return low;
    }

    private int RankOf(int f) => (FragmentKind)_tree.KindOf(f) == FragmentKind.Box && _tree.BoxOf(f) is var b && b >= 0 ? _boxRank[b] : 0;

    // The place of every box in a preorder walk of the box tree, and where its subtree ends.
    private void RankBoxes()
    {
        int count = _boxes.Count;
        if (_boxRank.Length < count)
        {
            _boxRank = new int[Math.Max(count, _boxRank.Length * 2)];
            _boxRankEnd = new int[_boxRank.Length];
        }

        Array.Clear(_boxRank, 0, count);
        int rank = 0;
        int i = _boxes.Root.Index;
        while (i >= 0)
        {
            _boxRank[i] = rank++;
            int child = _boxes.FirstChildOf(i);
            if (child >= 0)
            {
                i = child;
                continue;
            }

            while (i >= 0)
            {
                _boxRankEnd[i] = rank;
                int sibling = _boxes.NextSiblingOf(i);
                if (sibling >= 0)
                {
                    i = sibling;
                    break;
                }

                i = _boxes.ParentOf(i);
            }
        }
    }
}
