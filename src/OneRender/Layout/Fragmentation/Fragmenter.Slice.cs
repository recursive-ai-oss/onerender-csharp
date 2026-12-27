namespace OneRender.Layout;

internal sealed partial class Fragmenter
{
    // Fragmentainer records of the pass being recorded: where each starts and ends in strip coordinates.
    private double[] _fkYs = new double[16];
    private double[] _fkYe = new double[16];
    private double[] _fkT = new double[16];
    private double[] _fkB = new double[16];
    private bool[] _fkBlank = new bool[16];
    private bool[] _fkForced = new bool[16];
    private int _fkN;

    // Page planning: the block sizes of the first fragmentainers repeat their last two entries alternately when set, so a left/right
    // pattern continues past the explicit entries; and a forced break to a left or right page may insert a blank page.
    private bool _cyclic;

    /// <summary>Whether an inset on the block-end side also fixes a box's block position (a vertical root, whose physical right or left inset is its block-end or block-start one).</summary>
    internal bool BlockEndOffsets { get; set; }

    /// <summary>For paged output: the content width of each page, by page index; pages past the end (or all, when null) are as wide as the plan's column width.</summary>
    internal double[]? PageWidths { get; set; }
    private bool _sidesOn;
    private bool _firstRight = true;
    private int _cap = MaxFragmentainers;
    private int _maxCols = int.MaxValue;

    // Set while a wrapped container's last row is sliced again from the break that began it: that break is not taken twice.
    private bool _skipStartForced;

    // The size of a whole fragmentainer when the first one being sliced is only part of one (a flex item that starts part way down a column): monolithic content that fits a whole fragmentainer moves instead of being cut.
    private double _monoH;

    // Where the in-flow content of the row being sliced ends; the row's end may lie beyond it when absolutely positioned boxes reach further.
    private double _inEnd = double.PositiveInfinity;

    // Where the first child of the first row of columns starts: the room above it is its margin.
    private double _leadTop = double.NegativeInfinity;
    private readonly double[] _one = new double[1];

    private void Record(double ys, double ye, double t, double b)
    {
        if (_fkN == _fkYs.Length)
        {
            int n = _fkN * 2;
            Array.Resize(ref _fkYs, n);
            Array.Resize(ref _fkYe, n);
            Array.Resize(ref _fkT, n);
            Array.Resize(ref _fkB, n);
            Array.Resize(ref _fkBlank, n);
            Array.Resize(ref _fkForced, n);
        }

        _fkYs[_fkN] = ys;
        _fkYe[_fkN] = ye;
        _fkT[_fkN] = t;
        _fkB[_fkN] = b;
        _fkBlank[_fkN] = false;
        _fkForced[_fkN] = false;
        _fkN++;
    }

    private int UpperBound(double y, int lo, int hi)
    {
        while (lo < hi)
        {
            int mid = (lo + hi) >> 1;
            if (_c[mid].Ye <= y)
            {
                lo = mid + 1;
            }
            else
            {
                hi = mid;
            }
        }

        return lo;
    }

    // A filler (an empty box with a height) that the fragmentainer's end falls inside: the cut position, or NaN.
    private bool _fillerOverflows;

    // The filler found was monolithic content taller than a fragmentainer, which is cut only as overflow: balancing may not count it as fitting.
    private bool _fillerMonoCut;

    // The filler found is an avoid-inside box taller than a fragmentainer: a legal break before it is preferred to cutting it (Break 3 section 3.3).
    private bool _fillerAvoidMono;

    // The filler found is a trailing margin: the fragmentainer after the cut starts where the margin ends.
    private bool _fillerTrailMargin;

    // The filler found cuts before a box's bottom padding and border: a last resort, behind any break between the
    // box's own boxes or lines.
    private bool _fillerBeforeTail;
    private double _fillerBoxTop;
    private double _fillerTallTop;
    private double _fillerEnd;

    private bool FindFiller(double limit, double start, double h, int k, out double y, out double cloneTop, out double cloneBottom, out bool inRow, out double rowBottom)
    {
        y = 0;
        _fillerOverflows = false;
        _fillerMonoCut = false;
        _fillerAvoidMono = false;
        _fillerTrailMargin = false;
        _fillerBeforeTail = false;
        inRow = false;
        rowBottom = 0;
        cloneTop = cloneBottom = 0;
        int lo = 0, hi = _fn;
        while (lo < hi)
        {
            int mid = (lo + hi) >> 1;
            if (_fillers[mid].Top < limit + Eps)
            {
                lo = mid + 1;
            }
            else
            {
                hi = mid;
            }
        }

        if (lo == 0)
        {
            return false;
        }

        // Fillers are mostly disjoint in block order, but floats and monolithic boxes can overlap other boxes and several can start above
        // the limit, so look back a little for one that contains the cut.
        for (int i = lo - 1; i >= 0 && i >= lo - 16; i--)
        {
            ref Filler f = ref _fillers[i];
            if (!f.TailGap && f.Top >= limit - Eps)
            {
                continue;
            }

            double cut = limit - f.CloneBottom;
            // Monolithic content that is too tall for the last column overflows it instead of making another one; on pages, and in
            // earlier columns, it is cut where the fragmentainer ends. Content that fits a fragmentainer is moved, never cut.
            if (f.Mono && (_kind == FragmentationKind.Column && ((k + 1 >= _maxCols && !f.Avoidable) || (_nestMode && !f.Avoidable)) || (!f.BreakableFloat && Math.Max(f.Bottom - f.Top, f.Span) <= Math.Max(h, _monoH) + Eps)))
            {
                continue;
            }

            _fillerMonoCut = f.Mono && !f.BreakableFloat;
            _fillerAvoidMono = f.Mono && f.Avoidable;

            // A break right after the last child, where the empty room that follows it begins, is as good as one inside the room (class C).
            bool atTop = f.TailGap && !_nestMode && Math.Abs(cut - f.Top) <= Eps;
            // A limit among a box's bottom padding and border cuts before them, at the end of its content.
            double contentEnd = f.Bottom - f.EdgeBottom;
            bool beforeTail = !f.ToCaption && !f.Mono && !_nestMode && f.EdgeBottom > 0 && (f.TailGap || (f.CloneBottom <= 0 && contentEnd > f.Top + f.EdgeTop + Eps))
                && cut >= contentEnd - Eps && cut < f.Bottom - Eps;
            if (beforeTail)
            {
                cut = contentEnd;
            }

            if ((beforeTail || atTop || cut > f.Top + f.EdgeTop + Eps) && (beforeTail || cut < contentEnd - Eps || (f.ToCaption && !_nestMode && cut <= contentEnd + Eps)) && cut > start + Eps)
            {
                y = cut;
                inRow = f.InRow;
                _fillerOverflows = f.Clip > 0 && f.Clip <= cut + Eps;
                _fillerTrailMargin = f.TrailingMargin;
                _fillerBeforeTail = beforeTail;
                _fillerBoxTop = f.TailGap ? f.BoxTop : f.Top;
                _fillerTallTop = f.InTall ? f.TallTop : double.NegativeInfinity;
                _fillerEnd = f.TailGap && !f.ToCaption ? contentEnd : f.Bottom;
                rowBottom = f.RowBottom;
                cloneTop = f.CloneTop;
                cloneBottom = f.CloneBottom;
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Cuts the strip between <paramref name="rowStart"/> and <paramref name="rowEnd"/> into fragmentainers of the given block sizes by the
    /// rules of CSS Fragmentation 3 §4.4: forced breaks first, then the latest break the rules allow, dropping orphans and widows and
    /// then the avoid rules when nothing else fits, and as a last resort the first break after the point where content no longer
    /// fits (the content overflows). Fragmentainers are at least 1px high (§4).
    /// </summary>
    /// <param name="c0">First candidate of the row.</param>
    /// <param name="c1">End of the row's candidates.</param>
    /// <param name="rowStart">Strip offset where the row's content starts.</param>
    /// <param name="rowEnd">Strip offset where it ends.</param>
    /// <param name="sizes">The block size of the first fragmentainer, the second and so on; the last entry repeats.</param>
    /// <param name="stopAbove">Give up (reporting <c>stopAbove + 1</c> fragmentainers) when the row needs more than this many.</param>
    /// <param name="record">Whether to append the fragmentainers to the record arrays (see <see cref="ClearRecord"/>).</param>
    internal SliceResult Slice(int c0, int c1, double rowStart, double rowEnd, ReadOnlySpan<double> sizes, int stopAbove, bool record)
    {
        var res = new SliceResult();
        double s = rowStart, t = 0;
        int p = c0;
        int k = 0;
        int lastCut = -1;
        bool skipForcedAtStart = false;
        int cap = _cap;
        while (true)
        {
            double h = _cyclic && sizes.Length >= 2 && k >= sizes.Length ? sizes[sizes.Length - 2 + ((k - sizes.Length) & 1)] : sizes[Math.Min(k, sizes.Length - 1)];
            if (!(h >= 1))
            {
                h = 1;
            }

            double limit = s + h - t;
            while (p < c1 && _c[p].Ye < s - Eps)
            {
                p++;
            }

            int cut = -1;
            bool filler = false, lead = false;
            double fy = 0, fT = 0, fB = 0;
            bool final = false;
            int f = p < c1 ? Math.Min(_nextForced[p], c1) : c1;
            if (((k == 0 && _skipStartForced) || skipForcedAtStart) && f < c1 && _c[f].Ye <= s + Eps && _c[f].Ys >= s - Eps)
            {
                // Break 3 section 3.1: a forced break where a fragmentainer starts has nothing before it to break, so it does not
                // make an empty one; this matters when a row is sliced again from the break that began it.
                p = f + 1;
                f = p < c1 ? Math.Min(_nextForced[p], c1) : c1;
            }
            skipForcedAtStart = false;
            bool capped = k + 1 >= cap;
            if (f < c1 && _c[f].Ye <= limit + Eps && !capped)
            {
                cut = f;
            }
            else if (rowEnd <= limit + Eps)
            {
                final = true;
                if (capped && f < c1 && _c[f].Ye <= limit + Eps)
                {
                    res.Truncated = true; // a forced break past the page limit is not taken
                }
            }
            else if (k + 1 >= cap)
            {
                final = true;
                res.Truncated = true;
            }
            else
            {
                int e = UpperBound(limit + Eps, p, c1) - 1;
                while (e >= p && _c[e].Ye + _c[e].CloneBottom > limit + Eps)
                {
                    e--;
                }

                // Progress: a break at the very top of the fragmentainer would leave it empty (§4.4).
                int lo = UpperBound(s + Eps, p, c1);
                if (e >= lo)
                {
                    int i0 = _last0[e];
                    if (i0 >= lo)
                    {
                        cut = i0;
                    }
                    else
                    {
                        int i1 = _last1[e];
                        cut = i1 >= lo ? i1 : _last2[e] >= lo ? _last2[e] : e;
                    }

                    // Break 3 section 3.3 counts the lines of the block left in the fragment the break ends, so a block continued from
                    // the previous fragmentainer starts its count there. A break that leaves too few is a violation like any other: prefer
                    // one that leaves enough, else the latest allowed by the other rules.
                    if (_c[cut].IsLine && !_c[cut].Forced && _c[cut].Level == 0 && OrphansShort(cut, lastCut))
                    {
                        int better = -1;
                        for (int j = cut - 1; j >= lo && better < 0; j--)
                        {
                            if (!_c[j].Forced && _c[j].Level == 0 && !(_c[j].IsLine && OrphansShort(j, lastCut)))
                            {
                                better = j;
                            }
                        }

                        if (better >= 0)
                        {
                            cut = better;
                        }
                        else if (_last1[e] > cut)
                        {
                            cut = _last1[e];
                        }
                    }
                }

                // CSS Tables 3 section 17 / Break 3 section 4.4: a row is moved to the next fragmentainer instead of being cut only when it
                // fits one there; a row taller than the fragmentainer is cut inside, as far down as the break allows.
                if (cut >= 0 && !_c[cut].Forced && _c[cut].Level == 0 && !_c[cut].IsLine)
                {
                    for (int q = e; q > cut; q--)
                    {
                        if (_c[q].RowH > h + Eps && _c[q].Level >= 2 && !_c[q].Forced && _c[q].Ye - _c[cut].Ys < _c[q].RowH - Eps && _c[q].Ye >= _c[cut].Ys - Eps)
                        {
                            cut = q;
                            break;
                        }
                    }
                }

                // A filler inside a table row never beats a break between rows that breaks no rule when the row then fits a page whole:
                // the row moves instead of being cut. A row that would not fit even at the top of the next page is cut where the page ends.
                if (FindFiller(limit, s, h, k, out fy, out fT, out fB, out bool inRow, out double rowBottom)
                    && (cut < 0 || (!_fillerOverflows && _c[cut].Ye > _fillerTallTop + Eps && (_c[cut].Level > 0 || ((!_fillerBeforeTail || _c[cut].Ye <= _fillerBoxTop + Eps) && (inRow ? _kind == FragmentationKind.Column || rowBottom - _c[cut].Ys > h + Eps : fy > _c[cut].Ye)))))
                    && !(_kind == FragmentationKind.Column && _fillerAvoidMono && cut >= 0 && _c[cut].Level == 0 && _c[cut].Ye > s + Eps))
                {
                    filler = true;
                    if ((_fillerMonoCut || _fillerBeforeTail) && _kind == FragmentationKind.Column)
                    {
                        // Multicol 1 section 7.1: a monolithic box cannot be shortened by balancing, so the columns cannot be that short; nor
                        // is a box cut off from its bottom padding and border to balance them.
                        res.Overflow = true;
                    }
                }

                if (cut < 0 && !filler && _inEnd <= limit + Eps)
                {
                    // The flow's own content ends in this fragmentainer; what follows is overflow or absolutely positioned content that
                    // reaches further (CSS Break 3 §5.1), so the next fragmentainer starts where this one ends.
                    filler = true;
                    fy = limit;
                }

                if (cut < 0 && !filler && _leadTop > limit + Eps && s < _leadTop - Eps)
                {
                    // Fragmentation 3 section 5.2: a leading margin longer than the column is cut by the break and truncated.
                    filler = true;
                    fy = limit;
                    lead = true;
                }

                if (cut < 0 && !filler && _emptyOk && LaterSizeAbove(sizes, k, h))
                {
                    // Fragmentation 3 section 4.4 in a nested container: nothing fits this column and the later rows are taller, so the
                    // column stays empty and the content starts the next row, in the next outer column.
                    filler = true;
                    fy = s;
                    fT = t;
                    fB = 0;
                }

                if (cut < 0 && !filler)
                {
                    int n = Math.Max(e + 1, lo);
                    if (_kind == FragmentationKind.Page && h >= 1 && (n < c1 ? _c[n].Ye > limit + Eps : rowEnd > limit + Eps))
                    {
                        // Content that cannot break (a monolithic box or a line taller than the page) runs on through the following
                        // pages, which are filled by its overflow; what comes after it starts on the page its end reaches (CSS Break 4
                        // section 4.1, monolithic overflow).
                        filler = true;
                        fy = limit;
                        res.Overflow = true;
                    }
                    else if (n < c1)
                    {
                        cut = n;
                        res.Overflow = true;
                    }
                    else
                    {
                        final = true;
                    }
                }
            }

            if (final)
            {
                if (rowEnd > limit + Eps)
                {
                    res.Overflow = true;
                }

                res.Count++;
                res.MaxExtent = Math.Max(res.MaxExtent, rowEnd - s + t);
                res.LastExtent = rowEnd - s + t;
                if (record)
                {
                    Record(s, rowEnd, t, 0);
                }

                return res;
            }

            double ye, ys, nt, nb;
            if (filler)
            {
                ye = ys = fy;
                if (_fillerTrailMargin && _fillerEnd > fy + Eps)
                {
                    // Break 3 section 5.2: the margin that is cut by the break is truncated, so what follows starts where it ends.
                    ys = _fillerEnd;
                    skipForcedAtStart = true;
                }
                if (lead)
                {
                    ys = _leadTop;
                }

                nt = fT;
                nb = fB;
            }
            else
            {
                BreakCandidate cc = _c[cut];
                ye = cc.Ye;
                ys = cc.Ys;
                nt = cc.CloneTop;
                nb = cc.CloneBottom;
                if (!cc.Forced && cc.Level > res.MaxLevel)
                {
                    res.MaxLevel = cc.Level;
                }

                p = cut + 1;
                lastCut = filler ? -1 : cut;
            }

            res.Count++;
            res.MaxExtent = Math.Max(res.MaxExtent, ye - s + t + nb);
            if (record)
            {
                Record(s, ye, t, nb);
                _fkForced[_fkN - 1] = !filler && _c[cut].Forced;
            }

            if (res.Count > stopAbove)
            {
                return res;
            }

            s = ys;
            t = nt;
            k++;
            if (_sidesOn && !filler && (_c[cut].Bits & SideMask) != 0 && NeedsBlank(_c[cut].Bits, k) && k + 1 < cap)
            {
                // Paged Media 3 §7.1 / Fragmentation 3 §3.1: break-*: left | right | recto | verso make the next page that side by
                // leaving one blank page when the natural next page is the other side.
                res.Count++;
                if (record)
                {
                    Record(s, s, 0, 0);
                    _fkBlank[_fkN - 1] = true;
                }

                k++;
                if (res.Count > stopAbove)
                {
                    return res;
                }
            }
        }
    }

    private bool LaterSizeAbove(ReadOnlySpan<double> sizes, int k, double h)
    {
        for (int i = k + 1; i < sizes.Length - _nestTail; i++)
        {
            if (sizes[i] > h + Eps)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Slices with one block size for every fragmentainer.</summary>
    internal SliceResult Slice(int c0, int c1, double rowStart, double rowEnd, double size, int stopAbove, bool record)
    {
        _one[0] = size;
        return Slice(c0, c1, rowStart, rowEnd, _one, stopAbove, record);
    }

    private const BreakBits SideMask = BreakBits.SideLeft | BreakBits.SideRight | BreakBits.SideRecto | BreakBits.SideVerso;

    // Whether page index k is a right-hand page: the first page is on the right in a left-to-right document and on the left otherwise.
    private bool IsRightPage(int k) => ((k & 1) == 0) == _firstRight;

    private bool NeedsBlank(BreakBits bits, int k)
    {
        bool right = IsRightPage(k);
        // Several side values on one break: the first in the order left, right, recto, verso decides.
        if ((bits & BreakBits.SideLeft) != 0)
        {
            return right;
        }

        if ((bits & BreakBits.SideRight) != 0)
        {
            return !right;
        }

        // recto is the right page of a left-to-right document and the left page of a right-to-left one; verso the other.
        bool recto = (bits & BreakBits.SideRecto) != 0;
        bool wantRight = recto == _firstRight;
        return right != wantRight;
    }

    /// <summary>Forgets the recorded fragmentainers.</summary>
    internal void ClearRecord() => _fkN = 0;

    internal int RecordCount => _fkN;

    /// <summary>
    /// Finds the smallest block size (to 1/64 px) at which the row fits in <paramref name="columns"/> fragmentainers without breaking
    /// a rule and without overflow; failing that, one that fits ignoring the rules; failing that, <paramref name="upper"/>.
    /// At most 2 × 40 trial slices, each of which stops as soon as it needs more than <paramref name="columns"/> fragmentainers.
    /// </summary>
    internal double Balance(int c0, int c1, double rowStart, double rowEnd, int columns, double upper)
    {
        double total = rowEnd - rowStart;
        // Positioned boxes can reach past content that has no block size of its own; the columns are then balanced to hold them.
        for (int i = 0; !(rowEnd > rowStart) && i < _balIvN; i++)
        {
            total = Math.Max(total, _balIv[i].End - _balRowStart);
        }

        if (!(total > 0))
        {
            return 0;
        }

        double hi = Math.Min(upper, total);
        for (int strict = 1; strict >= 0; strict--)
        {
            long loU = 63;
            long hiU = (long)Math.Ceiling(hi * 64);
            if (loU >= hiU)
            {
                loU = hiU - 1;
            }

            if (!Fits(c0, c1, rowStart, rowEnd, hiU / 64.0, columns, strict == 1))
            {
                continue;
            }

            for (int it = 0; it < 40 && hiU - loU > 1; it++)
            {
                long mid = loU + ((hiU - loU) >> 1);
                if (Fits(c0, c1, rowStart, rowEnd, mid / 64.0, columns, strict == 1))
                {
                    hiU = mid;
                }
                else
                {
                    loU = mid;
                }
            }

            return hiU / 64.0;
        }

        // Forced breaks can need more columns than the container has at any block size. The columns then run on past the last one
        // (Multicol 1 section 8), and the row is as tall as the least height that needs no more columns than the forced breaks do.
        int needed = Slice(c0, c1, rowStart, rowEnd, hi, int.MaxValue, false).Count;
        if (needed > columns && double.IsInfinity(upper))
        {
            long lo2 = 63;
            long hi2 = (long)Math.Ceiling(hi * 64);
            if (lo2 >= hi2)
            {
                lo2 = hi2 - 1;
            }

            for (int it = 0; it < 40 && hi2 - lo2 > 1; it++)
            {
                long mid = lo2 + ((hi2 - lo2) >> 1);
                if (Fits(c0, c1, rowStart, rowEnd, mid / 64.0, needed, false))
                {
                    hi2 = mid;
                }
                else
                {
                    lo2 = mid;
                }
            }

            return hi2 / 64.0;
        }

        return hi;
    }

    private bool Fits(int c0, int c1, double rowStart, double rowEnd, double h, int columns, bool strict)
    {
        SliceResult r = Slice(c0, c1, rowStart, rowEnd, h, columns, false);
        if (r.Count <= columns && _balIvN > 0)
        {
            // Break 3 section 5.1 / Multicol 1 section 7.1: a positioned box that reaches past the in-flow content continues in the columns
            // after it, so balancing makes the columns tall enough for it; the content pushed by breaks moves the static position of what
            // follows it. A box that cannot break is pushed whole into the next column when it would cross a column's end.
            double shift = (((r.Count - 1) * h) + r.LastExtent) - rowEnd;
            for (int i = 0; i < _balIvN; i++)
            {
                double s0 = _balIv[i].Start + (_balIv[i].Start >= rowEnd - Eps ? shift : 0);
                double e0 = _balIv[i].End + (_balIv[i].Start >= rowEnd - Eps ? shift : 0);
                if (e0 - _balRowStart > (columns * h) + Eps)
                {
                    return false;
                }

                if (_balIv[i].Mono && e0 - s0 <= h + Eps && Math.Floor((s0 - _balRowStart + Eps) / h) != Math.Floor((e0 - _balRowStart - Eps) / h))
                {
                    return false;
                }
            }
        }

        return r.Count <= columns && !r.Overflow && (!strict || r.MaxLevel == 0);
    }

    // Whether breaking after line candidate i leaves fewer lines of its block in the fragmentainer than the block's orphans, when the
    // previous break (prev, or -1) fell inside the same block.
    private bool OrphansShort(int i, int prev) =>
        prev >= 0 && _c[prev].IsLine && _c[prev].Block == _c[i].Block && _c[i].LineNo - _c[prev].LineNo < _c[i].Orphans;
}
