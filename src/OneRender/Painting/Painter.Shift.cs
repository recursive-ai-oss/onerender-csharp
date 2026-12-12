using OneRender.Layout;
using OneRender.Style;
using OneRender.Tree;

namespace OneRender.Painting;

// The siblings after a box that changed its outer size moved along the block axis, with everything below them. Their items in the retained list are those of
// a paint of the old layout, only somewhere else: they are moved in place (DisplayList.TranslateRange) instead of painting the page again, and the painter's
// record of where each fragment sits moves with them.
public sealed partial class Painter
{
    /// <summary>Tests and timings turn the in-place move of shifted siblings off to measure the full paint.</summary>
    internal static bool ShiftPaintEnabled = true;

    /// <summary>How many flushes moved the items of shifted siblings in place (a diagnostic for tests and benchmarks).</summary>
    internal int ShiftedPaints { get; private set; }

    private int[] _mvMark = new int[64];
    private double[] _mvOldBase = new double[64];
    private int _mvStamp;

    // Set when moving stopped half way: the record of the last paint no longer describes the list.
    private bool _shiftBroken;

    // Whether a shift by dy (CSS px) lands every snapped edge on the same device pixel it would be painted on from scratch: edges snap to whole device pixels,
    // so moving by a whole number of them moves the snapped edges by exactly that.
    private bool IsWholeDevicePixels(double dy)
    {
        double device = dy * _dpr;
        return Math.Abs(device - Math.Round(device)) <= 1e-9 && Math.Abs(device) < 1e7;
    }

    /// <summary>
    /// Moves the items and the record of every fragment the layout shifted. False when something below a moved box paints from outside its own items
    /// (effects, scrolling, sticky, outlines, decorations that reach other boxes, kinds this does not move) or the shift is not a whole number of device pixels:
    /// the caller paints in full.
    /// </summary>
    private bool ShiftItems(LayoutDelta delta, DamageRegion damage)
    {
        long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
        try
        {
            return ShiftItemsCore(delta, damage);
        }
        finally
        {
            LastShiftMs = System.Diagnostics.Stopwatch.GetElapsedTime(t0).TotalMilliseconds;
        }
    }

    /// <summary>How long the last move of shifted siblings took, in ms (a diagnostic for tests and benchmarks).</summary>
    internal double LastShiftMs { get; private set; }

    /// <summary>Why the last move of a fragment was refused (a diagnostic for tests).</summary>
    internal string LastMoveRefusal { get; private set; } = "";

    private bool ShiftItemsCore(LayoutDelta delta, DamageRegion damage)
    {
        if (!ShiftPaintEnabled || _boxes.Styled.Styles.HasVertical || _tree.HasGapRules || _tree.HasTableBorders)
        {
            return false;
        }

        if (_mvMark.Length < _n)
        {
            _mvMark = new int[Math.Max(_n, _mvMark.Length * 2)];
            _mvOldBase = new double[_mvMark.Length];
            _mvStamp = 0;
        }

        if (++_mvStamp == int.MaxValue)
        {
            Array.Clear(_mvMark);
            _mvStamp = 1;
        }

        double drift = 0;
        for (int r = 0; r < delta.ShiftCount; r++)
        {
            double dy = delta.ShiftDyAt(r);
            if (!IsWholeDevicePixels(dy))
            {
                return false;
            }

            drift += Math.Abs(dy);
            float fdy = (float)dy;
            for (int s = delta.ShiftFirstAt(r); s >= 0; s = _tree.NextSiblingOf(s))
            {
                int f = s;
                while (f >= 0)
                {
                    if (!MoveFragment(f, fdy, damage))
                    {
                        return false;
                    }

                    _mvMark[f] = _mvStamp;
                    int c = _tree.FirstChildOf(f);
                    if (c >= 0)
                    {
                        f = c;
                        continue;
                    }

                    while (true)
                    {
                        if (f == s)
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
        }

        // Entries that follow a fragment (a fixed or animated box) are not among what moves.
        for (int k = 0; k < _patchCount; k++)
        {
            ref PatchEntry e = ref _patch[k];
            if (e.Fragment >= 0 && e.Fragment < _n && _mvMark[e.Fragment] == _mvStamp)
            {
                return false;
            }

            if (e.CullMargin > 0 && e.Kind == PatchScrollKind)
            {
                // Content that left the band the list was painted for may now be in view: the margin the list can still be scrolled by shrinks by the shift.
                e.CullMargin -= drift;
                if (e.CullMargin < 0)
                {
                    return false;
                }
            }
        }

        return true;
    }

    private bool MoveFragment(int f, float fdy, DamageRegion damage)
    {
        bool scroller = (_jflags[f] & JScroller) != 0;
        if ((_jflags[f] & (scroller ? JSpecial | JBelow | JDecoration | JOutline : JUnpatchable | JSpecial | JBelow | JDecoration | JOutline)) != 0
            || (_flags[f] & ((scroller ? 0 : FlagScroller) | FlagSticky | FlagAnchor)) != 0 || _contentLater[f] || _bordersLater[f] || _hid[f] != 0)
        {
            LastMoveRefusal = $"fragment {f} jflags {_jflags[f]} flags {_flags[f]} later {_contentLater[f]}/{_bordersLater[f]} hid {_hid[f]}";
            return false;
        }

        int parent = _tree.ParentOf(f);
        double oldBase = _baseY[f];
        _mvOldBase[f] = oldBase;
        _absY[f] = _absY[parent] + _tree.BorderBoxOf(f).Y;
        double oldParentBase = _mvMark[parent] == _mvStamp ? _mvOldBase[parent] : _baseY[parent];
        if ((FragmentKind)_tree.KindOf(f) == FragmentKind.Line)
        {
            _baseY[f] = _absY[f] + _tree.BaselineOf(f);
        }
        else if (oldBase == oldParentBase)
        {
            // Inherited from the line above it, which has moved already.
            _baseY[f] = _baseY[parent];
        }
        else
        {
            // A relatively positioned inline box stands on its own baseline.
            _baseY[f] = _absY[f] + _tree.BaselineOf(f);
        }

        int count = _spanCount[f];
        if (scroller)
        {
            if (count > 0 && _spanStart[f] >= 0)
            {
                if (!_list.CanTranslate(_spanStart[f], count, true))
                {
                    LastMoveRefusal = $"scroller {f} items not movable";
                    return false;
                }

                _list.TranslateRange(_spanStart[f], count, 0f, fdy, damage, true);
            }

            // The bars stand outside the span, in the clip, and hold paths: painted again over their own items now that the clip has moved.
            if (_barCount[f] > 0 && (_barStart[f] < 0 || !RewriteBars(f, in _boxes.Make(_tree.BoxOf(f)).Values, damage)))
            {
                LastMoveRefusal = $"scroller {f} bars";
                return false;
            }

            return true;
        }

        if (count <= 0 || _spanStart[f] < 0)
        {
            return true;
        }

        if (!_list.CanTranslate(_spanStart[f], count, scroller))
        {
            LastMoveRefusal = $"fragment {f} items not movable";
            return false;
        }

        _list.TranslateRange(_spanStart[f], count, 0f, fdy, damage, scroller);
        return true;
    }
}
