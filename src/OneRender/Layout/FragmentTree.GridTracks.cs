namespace OneRender.Layout;

// The used sizes of a grid container's tracks (CSSOM §7.1: the resolved value of grid-template-columns and -rows is the used track
// list), kept per container fragment so a style query can read them without laying out again. Per axis the record is: the track
// count (-1 when the axis was not recorded, as for a subgrid), the implicit tracks before the explicit grid, the explicit track
// count, then one size per track. After both axes comes the inline size of the grid area a grid item sits in (NaN when the
// fragment is no such item), which the percentages of its margins are of (Grid 2 section 6).
public sealed partial class FragmentTree
{
    private const int MaxGridTrackDoubles = 1 << 22;

    private int[] _gtFirst = [];
    private int[] _gtCount = [];
    private double[] _gt = new double[64];
    private int _gtTotal;

    private void ClearGridTracks()
    {
        if (_gtTotal > 0)
        {
            Array.Clear(_gtCount);
            _gtTotal = 0;
        }
    }

    // A fragment index is reused after Truncate; the record of the old occupant must not answer for the new one.
    private void DropGridTracks(int fragment)
    {
        if (_gtTotal > 0 && fragment < _gtCount.Length)
        {
            _gtCount[fragment] = 0;
        }
    }

    /// <summary>Records the used track sizes of a grid container: <paramref name="cols"/> and <paramref name="rows"/> are the axes' track sizes, or empty with a negative count to say the axis is not recorded.</summary>
    internal void SetGridTracks(int fragment, bool hasCols, int colBefore, int colExplicit, ReadOnlySpan<double> cols, bool hasRows, int rowBefore, int rowExplicit, ReadOnlySpan<double> rows, double areaBasis = double.NaN)
    {
        int need = 7 + cols.Length + rows.Length;
        if (_gtTotal + need > MaxGridTrackDoubles)
        {
            return;
        }

        if (fragment >= _gtFirst.Length)
        {
            int size = Math.Max(fragment + 1, Math.Max(64, _gtFirst.Length * 2));
            Array.Resize(ref _gtFirst, size);
            Array.Resize(ref _gtCount, size);
        }

        if (_gtTotal + need > _gt.Length)
        {
            Array.Resize(ref _gt, Math.Max(_gtTotal + need, _gt.Length * 2));
        }

        int at = _gtTotal;
        _gtFirst[fragment] = at;
        _gtCount[fragment] = need;
        _gt[at++] = hasCols ? cols.Length : -1;
        _gt[at++] = colBefore;
        _gt[at++] = colExplicit;
        cols.CopyTo(_gt.AsSpan(at));
        at += cols.Length;
        _gt[at++] = hasRows ? rows.Length : -1;
        _gt[at++] = rowBefore;
        _gt[at++] = rowExplicit;
        rows.CopyTo(_gt.AsSpan(at));
        _gt[at + rows.Length] = areaBasis;
        _gtTotal += need;
    }

    /// <summary>The used track sizes of one axis (0 columns, 1 rows) of a grid container fragment, with the implicit track count before and the explicit track count; false when none were recorded.</summary>
    internal bool TryGridTracks(int fragment, int axis, out ReadOnlySpan<double> sizes, out int before, out int explicitCount)
    {
        sizes = default;
        before = explicitCount = 0;
        if (_gtTotal == 0 || fragment >= _gtCount.Length || _gtCount[fragment] == 0)
        {
            return false;
        }

        int at = _gtFirst[fragment];
        int colN = (int)_gt[at];
        int rowAt = at + 3 + Math.Max(colN, 0);
        int start = axis == 0 ? at : rowAt;
        int n = (int)_gt[start];
        if (n < 0)
        {
            return false;
        }

        before = (int)_gt[start + 1];
        explicitCount = (int)_gt[start + 2];
        sizes = _gt.AsSpan(start + 3, n);
        return true;
    }

    /// <summary>The inline size of the grid area a grid item's fragment was placed in; NaN when none was recorded.</summary>
    internal double GridAreaBasis(int fragment) =>
        _gtTotal == 0 || fragment >= _gtCount.Length || _gtCount[fragment] == 0 ? double.NaN : _gt[_gtFirst[fragment] + _gtCount[fragment] - 1];

    /// <summary>Records that size for an item, keeping the tracks it has as a grid container itself.</summary>
    internal void SetGridAreaBasis(int fragment, double basis)
    {
        if (fragment < _gtCount.Length && _gtTotal > 0 && _gtCount[fragment] > 0)
        {
            _gt[_gtFirst[fragment] + _gtCount[fragment] - 1] = basis;
            return;
        }

        SetGridTracks(fragment, false, 0, 0, default, false, 0, 0, default, basis);
    }

    private void CopyGridTracks(FragmentTree source, int s0, int d0, int n)
    {
        if (source._gtTotal == 0)
        {
            return;
        }

        for (int k = 0; k < n; k++)
        {
            int f = s0 + k;
            if (f >= source._gtCount.Length || source._gtCount[f] == 0)
            {
                continue;
            }

            bool hasCols = source.TryGridTracks(f, 0, out ReadOnlySpan<double> c, out int cb, out int ce);
            bool hasRows = source.TryGridTracks(f, 1, out ReadOnlySpan<double> r, out int rb, out int re);
            SetGridTracks(d0 + k, hasCols, cb, ce, c, hasRows, rb, re, r, source.GridAreaBasis(f));
        }
    }
}
