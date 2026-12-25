using OneRender.Style;
using OneRender.Tree;

namespace OneRender.Layout;

public sealed partial class BlockLayoutEngine
{
    // ---------------------------------------------------------------------------------------------------------------------
    // Copying a subtree that holds absolutely positioned boxes whose containing block lies outside it.
    //
    // Nothing in the flow of such a subtree depends on those boxes, so it can be copied like any other. The boxes themselves cannot: their place and size
    // follow the containing block (CSS Position 3 section 3), which is not part of the subtree. So each is left as the empty placeholder layout makes for
    // it and queued again with the static position the walk had found for it, which is relative to the fragment it stands in and so came along with the
    // copy. Resolving it then takes its own content from the layout before where that still fits.
    // ---------------------------------------------------------------------------------------------------------------------

    // The queue entry of each positioned box as the last full layout resolved it.
    private readonly Dictionary<int, AbsEntry> _positionedRecords = [];
    private int[] _queueAgain = [];
    private int _queueAgainStamp;
    private int[] _queueWalk = new int[32];

    private void RecordPositioned(int e)
    {
        if (_recording && _trialNesting == 0)
        {
            _positionedRecords[_abs[e].Box] = _abs[e];
        }
    }

    // Whether absolutely positioned boxes below this one may take it, or a box around it, as their containing block.
    private static bool MayContainAbsolutes(in ComputedValues v) =>
        v.Position != PositionKind.Static || v.WillChangePosition || v.CreatesTransformContext || v.CreatesFilterContainingBlock;

    // Copies what the earlier layout made below fragment pf to the frame's fragment and queues the positioned boxes that reach outside again. False,
    // with nothing written, when one of them cannot be.
    private bool CopyAndQueueAgain(int ni, Box c, FragmentTree prev, int pf)
    {
        if (_queueAgain.Length < _boxes.Count)
        {
            _queueAgain = new int[_boxes.Count + (_boxes.Count / 8) + 16];
            _queueAgainStamp = 0;
        }

        if (++_queueAgainStamp == int.MaxValue)
        {
            Array.Clear(_queueAgain);
            _queueAgainStamp = 1;
        }

        if (MayContainAbsolutes(in c.Values))
        {
            return false;
        }

        int found = 0;
        int sp = 0;
        _queueWalk[sp++] = c.Index;
        while (sp > 0)
        {
            int parent = _queueWalk[--sp];
            for (int x = _boxes.FirstChildOf(parent); x >= 0; x = _boxes.NextSiblingOf(x))
            {
                if ((_boxes.HazardOf(x) & BoxTree.HazardLooseAbsolute) == 0)
                {
                    continue;
                }

                ref readonly ComputedValues v = ref _boxes.Make(x).Values;
                if (v.Position == PositionKind.Absolute)
                {
                    if (!StaysInItsParent(prev, pf, x))
                    {
                        return false;
                    }

                    _queueAgain[x] = _queueAgainStamp;
                    found++;
                }
                else if (MayContainAbsolutes(in v))
                {
                    // An inline box or a table part that is the containing block.
                    return false;
                }
                else
                {
                    if (sp == _queueWalk.Length)
                    {
                        Array.Resize(ref _queueWalk, sp * 2);
                    }

                    _queueWalk[sp++] = x;
                }
            }
        }

        if (_absCount + found > MaxAbsolute)
        {
            return false;
        }

        while (_absCount + found > _abs.Length)
        {
            Array.Resize(ref _abs, _abs.Length * 2);
        }

        int first = _out.Count;
        ref Frame f = ref _frames[ni];
        _out.CopyDescendantsLeavingOut(prev, pf, f.Frag, _queueAgain, _queueAgainStamp);
        for (int i = first; i < _out.Count; i++)
        {
            int box = _out.BoxOf(i);
            if (box >= 0 && _queueAgain[box] == _queueAgainStamp && (FragmentKind)_out.KindOf(i) == FragmentKind.Box)
            {
                AbsEntry entry = _positionedRecords[box];
                entry.Parent = _out.ParentOf(i);
                entry.Frag = i;
                entry.Cb = f.CbFrag;
                entry.CbBoxPlus1 = 0;
                entry.Tf = f.TfFrag;
                entry.Resolved = false;
                _abs[_absCount++] = entry;
            }
        }

        return true;
    }

    // The box was resolved by a full layout, and what it then showed lay inside the fragment it stands in: the overflow it added to the boxes copied
    // around it is none, so their copies are right wherever it now comes to lie.
    private bool StaysInItsParent(FragmentTree prev, int top, int box)
    {
        if (!_positionedRecords.TryGetValue(box, out AbsEntry record) || record.CbBoxPlus1 != 0 || record.Fixed || _boxes.Make(box).Values.HasTransform)
        {
            return false;
        }

        int f = prev.FirstFragmentOfBox(box);
        if (f < 0 || prev.NextOfBoxOf(f) >= 0)
        {
            return false;
        }

        int parent = prev.ParentOf(f);
        if (parent < 0 || (prev.BoxOf(parent) is int pb and >= 0 && _boxes.Make(pb).Values.IsScrollContainer))
        {
            return false;
        }

        Rect r = prev.BorderBoxOf(f), o = prev.OverflowOf(f);
        if (r.X + o.X < 0 || r.Y + o.Y < 0 || r.X + o.Right > prev.WidthOf(parent) || r.Y + o.Bottom > prev.HeightOf(parent))
        {
            return false;
        }

        for (int p = parent; p >= 0; p = prev.ParentOf(p))
        {
            if (p == top)
            {
                return true;
            }
        }

        return false;
    }
}
