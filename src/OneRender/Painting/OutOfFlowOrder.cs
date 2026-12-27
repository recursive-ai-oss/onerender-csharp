using OneRender.Layout;
using OneRender.Style;
using OneRender.Tree;

namespace OneRender.Painting;

// The order of positioned boxes that share a z-index, for the painter and the hit tester.
internal sealed class OutOfFlowOrder
{
    private int[] _boxRank = [];
    private int[] _boxRankEnd = [];
    private long[] _unitHeads = new long[16];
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
        }

        // A unit is an out-of-flow box with the entries of its subtree, which the walk put right after it.
        Array.Clear(_unitEndAt, 0, count);
        int units = 0;
        for (int k = first; k < count;)
        {
            if (!IsOutOfFlowFragment(sortFrags[k]))
            {
                k++;
                continue;
            }

            int head = _tree.BoxOf(sortFrags[k]);
            int end = k + 1;
            while (end < count && RankOf(sortFrags[end]) is var r && r > _boxRank[head] && r < _boxRankEnd[head])
            {
                end++;
            }

            if (units == _unitHeads.Length)
            {
                Array.Resize(ref _unitHeads, units * 2);
            }

            _unitHeads[units++] = ((long)_boxRank[head] << 32) | (uint)k;
            _unitEndAt[k] = end;
            k = end;
        }

        // The units in tree order are merged with the rest, which keeps the order the walk gave it (flex and grid `order` included).
        Array.Sort(_unitHeads, 0, units);
        bool moved = false;
        int next = 0, unit = 0, place = 0;
        while (place < count)
        {
            while (next < count && _unitEndAt[next] != 0)
            {
                next = _unitEndAt[next];
            }

            if (unit < units && (next >= count || (int)(_unitHeads[unit] >> 32) < RankOf(sortFrags[next])))
            {
                int start = (int)_unitHeads[unit++];
                for (int k = start; k < _unitEndAt[start]; k++)
                {
                    moved |= k != place;
                    _newPlace[k] = place++;
                }
            }
            else
            {
                moved |= next != place;
                _newPlace[next++] = place++;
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
