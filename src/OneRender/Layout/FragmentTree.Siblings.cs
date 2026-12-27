namespace OneRender.Layout;

public sealed partial class FragmentTree
{
    /// <summary>
    /// True when the fragments <c>[first, first + count)</c> are whole subtrees of consecutive children of <paramref name="parent"/>: every
    /// fragment in the run hangs from <paramref name="parent"/> or from another fragment of the run, and none has a child outside it.
    /// Layout appends a line and its text one after the other, so the lines of a paragraph are such a run.
    /// </summary>
    internal bool IsSiblingRun(int first, int count, int parent)
    {
        int end = first + count;
        if (first < 0 || count < 0 || end > _count || (uint)parent >= (uint)_count)
        {
            return false;
        }

        for (int k = first; k < end; k++)
        {
            int p = _parent[k];
            if (p != parent && (p < first || p >= k))
            {
                return false;
            }

            if (_last[k] >= end)
            {
                return false;
            }
        }

        return count == 0 || _parent[first] == parent;
    }

    /// <summary>
    /// Appends copies of the subtrees in the sibling run <c>[first, first + count)</c> of <paramref name="source"/> (see
    /// <see cref="IsSiblingRun"/>) as the last children of <paramref name="parent"/>, with the lines moved down by <paramref name="dy"/> and
    /// every source offset into the text moved by <paramref name="dText"/>. Glyph runs are copied along. Returns the index of the first copy.
    /// </summary>
    internal int CopySiblingRun(FragmentTree source, int first, int count, int parent, double dy, int dText)
    {
        int d0 = _count;
        if (count == 0)
        {
            return d0;
        }

        int need = d0 + count;
        while (_kind.Length < need)
        {
            Grow();
        }

        int sourceParent = source._parent[first];
        int delta = d0 - first;
        Array.Copy(source._kind, first, _kind, d0, count);
        Array.Copy(source._traits, first, _traits, d0, count);
        Array.Copy(source._anchorBox, first, _anchorBox, d0, count);
        Array.Copy(source._anchorAxes, first, _anchorAxes, d0, count);
        Array.Copy(source._anchorDx, first, _anchorDx, d0, count);
        Array.Copy(source._anchorDy, first, _anchorDy, d0, count);
        AnyScrollShift |= source.AnyScrollShift;
        AnyHidden |= source.AnyHidden;
        Array.Copy(source._box, first, _box, d0, count);
        Array.Copy(source._textStart, first, _textStart, d0, count);
        Array.Copy(source._textLength, first, _textLength, d0, count);
        Array.Copy(source._fragmentainer, first, _fragmentainer, d0, count);
        Array.Copy(source._x, first, _x, d0, count);
        Array.Copy(source._y, first, _y, d0, count);
        Array.Copy(source._w, first, _w, d0, count);
        Array.Copy(source._h, first, _h, d0, count);
        Array.Copy(source._baseline, first, _baseline, d0, count);
        Array.Copy(source._lineEdge, first, _lineEdge, d0, count);
        for (int k = 0; k < count; k++)
        {
            CopyEdges(source, first + k, d0 + k);
        }

        Shift(source._parent, first, _parent, d0, count, delta);
        Shift(source._first, first, _first, d0, count, delta);
        Shift(source._last, first, _last, d0, count, delta);
        Shift(source._next, first, _next, d0, count, delta);
        Shift(source._prev, first, _prev, d0, count, delta);

        // The run's own children hang from the new parent and follow its last child; the links that led out of the run are cut.
        int firstTop = -1, lastTop = -1;
        for (int k = 0; k < count; k++)
        {
            int d = d0 + k;
            if (source._parent[first + k] != sourceParent)
            {
                continue;
            }

            _parent[d] = parent;
            if (dy != 0)
            {
                _y[d] += dy;
            }

            if (firstTop < 0)
            {
                firstTop = d;
                _prev[d] = _last[parent];
            }

            lastTop = d;
        }

        _next[lastTop] = -1;
        if (_last[parent] >= 0)
        {
            _next[_last[parent]] = firstTop;
        }
        else
        {
            _first[parent] = firstTop;
        }

        _last[parent] = lastTop;
        for (int k = d0; k < need; k++)
        {
            DropTableBorders(k);
            DropGapRules(k);
            DropGridTracks(k);
        }

        _count = need;
        _copyShifted |= delta != 0;
        int runsBefore = _runCount;
        CopyRuns(source, first, d0, count);
        for (int k = 0; k < count; k++)
        {
            int i = d0 + k;
            // Moving along the text changes no pixel, so a copy that stays where it was counts as unchanged for paint.
            _srcOf[i] = dy == 0 ? first + k : -1;
            _nextOfBox[i] = -1;
            if ((FragmentKind)_kind[i] == FragmentKind.Box)
            {
                LinkBox(_box[i], i);
            }
        }

        if (dText != 0)
        {
            for (int k = d0; k < need; k++)
            {
                if ((FragmentKind)_kind[k] == FragmentKind.Text)
                {
                    _textStart[k] += dText;
                }
            }

            for (int r = runsBefore; r < _runCount; r++)
            {
                GlyphRun g = _runs[r];
                _runs[r] = new GlyphRun(g.Face, g.FontSize, g.GlyphStart, g.GlyphCount, g.TextStart + dText, g.TextLength, g.RightToLeft)
                {
                    SyntheticBold = g.SyntheticBold,
                    SyntheticSlant = g.SyntheticSlant,
                    Upright = g.Upright,
                    Wait = g.Wait,
                };
                for (int q = g.GlyphStart; q < g.GlyphStart + g.GlyphCount; q++)
                {
                    _glyphCluster[q] += dText;
                }
            }
        }

        return d0;
    }
}
