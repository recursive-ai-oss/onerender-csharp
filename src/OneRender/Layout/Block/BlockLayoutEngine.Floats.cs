using OneRender.Style;
using OneRender.Tree;

namespace OneRender.Layout;

public sealed partial class BlockLayoutEngine : IFloatMover
{
    // Bounds on hostile input. A block formatting context that needs more than MaxFloatWork float visits to place floats and
    // answer line queries, or holds more than MaxFloats floats, stops searching: later floats are stacked below everything
    // placed so far and lines ignore floats. A diagnostic says so.
    private const int MaxFloats = 1 << 18;
    private const long MaxFloatWork = 50_000_000;
    private const double FitEpsilon = 1e-6;

    /// <summary>A placed float's margin box in the coordinates of its block formatting context root's content box.</summary>
    private struct FloatRect
    {
        public double Left;
        public double Top;
        public double Right;
        public double Bottom;
        public bool IsLeft;

        // Index into the engine's pool of float shapes, or -1: the float area is the margin box (CSS Shapes 1 §1.3).
        public int Shape;

        public int Frag;
    }

    /// <summary>Per block formatting context state; the floats are the tail of <see cref="_floats"/> from <see cref="FloatBase"/>.</summary>
    private struct BfcState
    {
        public int FloatBase;
        public int LiveBase;
        public int DefBase;

        // CSS2 §9.5.1 rule 5: no float starts higher than the highest-starting (lowest) float placed so far.
        public double TopFloor;
        public double MaxBottomLeft;
        public double MaxBottomRight;
        public double MaxBottom;

        // The outer bottom of the latest initial letter. Later left floats and letters go below it rather than beside it, and `clear` does
        // not see it (measured against Chrome 156, css-inline initial-letter float and short-paragraph tests).
        public double LetterBottom;

        // Union of the float border boxes, for the scrollable overflow of the root.
        public double OvL;
        public double OvT;
        public double OvR;
        public double OvB;

        public long Work;
        public bool Capped;
    }

    /// <summary>A laid-out float waiting for a position.</summary>
    private struct PendingFloat
    {
        public int Frag;
        public double Bw;
        public double Bh;
        public double Mt;
        public double Mr;
        public double Mb;
        public double Ml;
        public bool Left;
        public ClearKind Clear;
        public double OwnerBfcLeft;
        public double OwnerWidth;
        public double OwnerContentLeft;
        public double OwnerContentTop;

        // Relative positioning of the float (CSS2 §9.4.3): drawn shifted, but it occupies its normal place for everything else.
        public double Dx;
        public double Dy;

        // The float's shape-outside area, or -1 (see FloatRect.Shape).
        public int Shape;

        // The float is an initial letter (CSS Inline 3 section 7), which rule 5 of CSS2 section 9.5.1 does not hold below earlier floats.
        public bool InitialLetter;
    }

    private FloatRect[] _floats = new FloatRect[64];
    private int _floatCount;

    // Indices of the floats that can still affect a float placed from now on (those whose bottom is below the lowest float top).
    private int[] _live = new int[64];
    private int _liveCount;

    private BfcState[] _bfcs = new BfcState[16];
    private int _bsp;

    private PendingFloat[] _deferred = new PendingFloat[8];
    private int _defCount;

    // Shapes of the floats laid out in this run, pooled so a relayout allocates nothing once warm. Floats refer to them by index.
    private FloatShape[] _shapes = new FloatShape[4];
    private int _shapeCount;
    private long _shapeRows;
    private FloatShapeBuilder? _shapeBuilder;
    private const long MaxShapeRows = 1 << 23;

    private void PushBfc()
    {
        if (_bsp == _bfcs.Length)
        {
            Array.Resize(ref _bfcs, _bfcs.Length * 2);
        }

        _bfcs[_bsp++] = new BfcState
        {
            FloatBase = _floatCount,
            LiveBase = _liveCount,
            DefBase = _defCount,
            TopFloor = double.NegativeInfinity,
            MaxBottomLeft = double.NegativeInfinity,
            MaxBottomRight = double.NegativeInfinity,
            MaxBottom = double.NegativeInfinity,
            LetterBottom = double.NegativeInfinity,
            OvL = double.PositiveInfinity,
            OvT = double.PositiveInfinity,
            OvR = double.NegativeInfinity,
            OvB = double.NegativeInfinity,
        };
    }

    private void PopBfc()
    {
        ref BfcState s = ref _bfcs[--_bsp];
        _floatCount = s.FloatBase;
        _liveCount = s.LiveBase;
        _defCount = s.DefBase;
    }

    private static double ClearEdge(in BfcState s, ClearKind clear) => clear switch
    {
        ClearKind.Left => s.MaxBottomLeft,
        ClearKind.Right => s.MaxBottomRight,
        ClearKind.Both => Math.Max(s.MaxBottomLeft, s.MaxBottomRight),
        _ => double.NegativeInfinity,
    };

    private void Cap(ref BfcState s, string why)
    {
        if (!s.Capped)
        {
            s.Capped = true;
            _boxes.Styled.Diagnostics.Add(DiagnosticKind.LimitExceeded, why);
        }
    }

    /// <summary>
    /// The room between the floats that intersect the band [y, y + h) inside [cbL, cbR], and the smallest bottom edge among them.
    /// The floats are sorted by top (rule 5 of CSS2 §9.5.1), so the scan stops at the first one that starts below the band.
    /// </summary>
    private void BandAll(ref BfcState s, double y, double h, double cbL, double cbR, out double left, out double right, out double next, bool shaped = false)
    {
        left = cbL;
        right = cbR;
        next = double.PositiveInfinity;
        if (s.Capped)
        {
            return;
        }

        double yEnd = y + h;
        int i = s.FloatBase;
        int end = _floatCount;
        for (; i < end; i++)
        {
            ref FloatRect f = ref _floats[i];
            if (h > 0 ? f.Top >= yEnd : f.Top > y)
            {
                break;
            }

            if (f.Bottom <= y)
            {
                continue;
            }

            if (shaped && f.Shape >= 0)
            {
                // CSS Shapes 1 §1.3, §3: lines wrap around the float's shape rather than its margin box, on the float's own side only. Where the
                // shape does not reach the band the float changes nothing, and the next place the room may differ is the next row of the shape.
                FloatShape sh = _shapes[f.Shape];
                s.Work += 4;
                if (!sh.Extent(y - f.Top, h > 0 ? yEnd - f.Top : y - f.Top, out double lo, out double hi))
                {
                    continue;
                }

                if (f.IsLeft)
                {
                    double edge = f.Left + hi;
                    if (edge > left)
                    {
                        left = edge;
                    }
                }
                else
                {
                    double edge = f.Left + lo;
                    if (edge < right)
                    {
                        right = edge;
                    }
                }

                double rowEnd = f.Top + sh.NextBoundary(y - f.Top);
                if (Math.Min(rowEnd, f.Bottom) < next)
                {
                    next = Math.Min(rowEnd, f.Bottom);
                }

                continue;
            }

            if (f.IsLeft)
            {
                if (f.Right > left)
                {
                    left = f.Right;
                }
            }
            else if (f.Left < right)
            {
                right = f.Left;
            }

            if (f.Bottom < next)
            {
                next = f.Bottom;
            }
        }

        s.Work += i - s.FloatBase;
        if (s.Work > MaxFloatWork)
        {
            Cap(ref s, "floats in one block formatting context need too much work to lay out; later floats are stacked and lines ignore floats");
        }
    }

    /// <summary>
    /// As <see cref="BandAll"/>, over the floats that can still matter to a float placed now, and also reporting the raw edges: the
    /// right edge of the rightmost left float and the left edge of the leftmost right float in the band, not limited to the
    /// containing block (negative and positive infinity when there are none). Rules 3 and 7 of CSS2 §9.5.1 need the difference.
    /// </summary>
    private void BandLive(ref BfcState s, double y, double h, double cbL, double cbR, out double left, out double right, out double next, out double rawLeft, out double rawRight)
    {
        left = cbL;
        right = cbR;
        next = double.PositiveInfinity;
        rawLeft = double.NegativeInfinity;
        rawRight = double.PositiveInfinity;
        if (s.Capped)
        {
            return;
        }

        double yEnd = y + h;
        int end = _liveCount;
        int i = s.LiveBase;
        for (; i < end; i++)
        {
            ref FloatRect f = ref _floats[_live[i]];
            if (h > 0 ? f.Top >= yEnd : f.Top > y)
            {
                break;
            }

            if (f.Bottom <= y)
            {
                continue;
            }

            if (f.IsLeft)
            {
                if (f.Right > rawLeft)
                {
                    rawLeft = f.Right;
                }
            }
            else if (f.Left < rawRight)
            {
                rawRight = f.Left;
            }

            if (f.Bottom < next)
            {
                next = f.Bottom;
            }
        }

        if (rawLeft > left)
        {
            left = rawLeft;
        }

        if (rawRight < right)
        {
            right = rawRight;
        }

        s.Work += i - s.LiveBase;
        if (s.Work > MaxFloatWork)
        {
            Cap(ref s, "floats in one block formatting context need too much work to lay out; later floats are stacked and lines ignore floats");
        }
    }

    /// <summary>Drops the floats that end at or above <paramref name="y"/> from the live list: no float placed from y downward can meet them.</summary>
    private void PruneLive(ref BfcState s, double y)
    {
        int write = s.LiveBase;
        for (int i = s.LiveBase; i < _liveCount; i++)
        {
            int idx = _live[i];
            if (_floats[idx].Bottom > y)
            {
                _live[write++] = idx;
            }
        }

        _liveCount = write;
    }

    /// <summary>
    /// CSS2 §9.5.1: positions a laid-out float in the block formatting context on top of the stack and sets its border box in its
    /// containing block's fragment. Returns its margin box in block-formatting-context coordinates.
    /// </summary>
    // Whether the float, whose margin box would start at y, belongs in the next column of a multi-column container with columns of a fixed
    // height: it is taller than none of them, cannot break (break-inside: avoid, or a single line) and would cross a column's end.
    private bool ColumnPush(in PendingFloat r, double y, double h, out double pushed)
    {
        pushed = y;
        int j = _sp - 1;
        while (j >= 0 && (_frames[j].Flags & FrameFlags.Bfc) == 0 && (_frames[j].Flags & FrameFlags.Multicol) == 0)
        {
            j--;
        }

        if (j < 0 || (_frames[j].Flags & FrameFlags.Multicol) == 0 || _frames[j].Box < 0)
        {
            return false;
        }

        // A block between the float and the columns that aligns its content moves what is in it after the floats are placed, so the offset
        // in the strip is not where the float ends up (Box Alignment 3 §9.2).
        for (int q = j + 1; q < _sp; q++)
        {
            if (_frames[q].Box >= 0 && (_frames[q].Flags & FrameFlags.Flex) == 0 && _boxes.Make(_frames[q].Box).Values.AlignContent != AlignKind.Normal)
            {
                return false;
            }

            // A block of a given height that holds the float ends where its height says, so a float pushed past that end overflows it
            // instead of finding a column of its own.
            if (!double.IsNaN(_frames[q].SpecH))
            {
                return false;
            }
        }

        ref readonly ComputedValues mv = ref _boxes.Make(_frames[j].Box).Values;
        double colH;
        if (mv.ColumnHeight.Kind == LengthKind.Px)
        {
            colH = mv.ColumnWrap != ColumnWrapKind.Nowrap ? double.NaN : mv.ColumnHeight.Value;
        }
        else
        {
            colH = mv.ColumnFill == ColumnFillKind.Auto ? _frames[j].SpecH : double.NaN;
        }

        if (!(colH >= 1) || double.IsInfinity(colH) || h > colH + 0.01 || HasSpannerChild(_frames[j].Box))
        {
            return false;
        }

        double top = Math.Floor((y + 0.01) / colH) * colH;
        if (y <= top + 0.01 || y + h <= top + colH + 0.01)
        {
            return false;
        }

        Fragment f = new(_out, r.Frag);
        if (!(f.Box.Values.BreakInside is BreakInsideKind.Avoid or BreakInsideKind.AvoidColumn || HasOneLine(r.Frag)))
        {
            return false;
        }

        pushed = top + colH;
        return true;
    }

    private bool HasSpannerChild(int box)
    {
        for (Box c = _boxes.Make(box).FirstChild; !c.IsNull; c = c.NextSibling)
        {
            if (c.Values.ColumnSpan == ColumnSpanKind.All || Fragmenter.IsColumnedLegend(c))
            {
                return true;
            }
        }

        return false;
    }

    // A float with at most one line of text and nothing else that could break (no block children besides anonymous ones).
    private bool HasOneLine(int frag)
    {
        int lines = 0, nodes = 0;
        int node = _out.FirstChildOf(frag);
        while (node >= 0 && nodes < 64)
        {
            nodes++;
            if ((FragmentKind)_out.KindOf(node) == FragmentKind.Line)
            {
                lines++;
            }
            else
            {
                return false;
            }

            node = _out.NextSiblingOf(node);
        }

        return lines == 1 && node < 0;
    }

    private Rect PlaceFloatRecord(in PendingFloat r, double ownerBfcTop, double minTop)
    {
        ref BfcState s = ref _bfcs[_bsp - 1];
        // The room a float needs is its margin width as it stands: negative margins can make it less than nothing, and it then fits where
        // floats already fill the line. What it takes from others is never negative.
        double outer = r.Ml + r.Bw + r.Mr;
        double w = Math.Max(0, outer);
        double h = Math.Max(0, r.Mt + r.Bh + r.Mb);
        double cbL = r.OwnerBfcLeft, cbR = cbL + r.OwnerWidth;

        // Rule 4 and 5: not above the top of the containing block (minTop) nor above any earlier float. CSS2 §9.5.2: clear.
        // An initial letter takes the place of the first line's start: it sits level with the line, beside any earlier floats that the
        // line is beside, rather than below the lowest of them.
        bool letter = r.InitialLetter && !s.Capped;
        double y = letter ? minTop : Math.Max(minTop, s.TopFloor);
        if (r.Left && s.LetterBottom > y)
        {
            y = s.LetterBottom;
        }

        if (r.Clear != ClearKind.None)
        {
            y = Math.Max(y, ClearEdge(in s, r.Clear));
        }

        double x = r.Left ? cbL : cbR - outer;
        if (!s.Capped)
        {
            if (letter)
            {
                // Earlier floats that ended above the lowest float's top are no longer live, but this float starts above that.
                _liveCount = s.LiveBase;
                for (int k = s.FloatBase; k < _floatCount; k++)
                {
                    if (_floats[k].Bottom > y)
                    {
                        if (_liveCount == _live.Length)
                        {
                            Array.Resize(ref _live, _live.Length * 2);
                        }

                        _live[_liveCount++] = k;
                    }
                }
            }
            else
            {
                PruneLive(ref s, y);
            }

            while (true)
            {
                BandLive(ref s, y, h, cbL, cbR, out double bandLeft, out double bandRight, out double next, out double rawLeft, out double rawRight);
                if (s.Capped)
                {
                    break;
                }

                // Rules 2, 3, 7 and 9: as far left (right) as the earlier floats allow; rule 8: as high as possible.
                // Rule 3 is measured against the other side's floats wherever they are; rule 7 applies only when another float on
                // the same side is in the way, wherever it is (a float with no other float on its side may stick out of its containing block).
                bool fits = r.Left
                    ? bandLeft + outer <= rawRight + FitEpsilon && (double.IsNegativeInfinity(rawLeft) || bandLeft + outer <= cbR + FitEpsilon)
                    : bandRight - outer >= rawLeft - FitEpsilon && (double.IsPositiveInfinity(rawRight) || bandRight - outer >= cbL - FitEpsilon);
                if (fits || double.IsPositiveInfinity(next))
                {
                    // Break 3 section 5.1 (floats): a float that cannot break and would cross the end of a column of a container whose columns
                    // have a fixed height moves to the top of the next column; what follows it in the flow stays in the column it was in.
                    if (fits && ColumnPush(in r, y, h, out double pushed))
                    {
                        y = pushed;
                        continue;
                    }

                    // With nothing left to wait for, a float wider than its containing block sits against its edge (rules 1 and 7).
                    x = r.Left ? bandLeft : bandRight - outer;
                    break;
                }

                y = next;
            }
        }

        if (s.Capped)
        {
            if (s.MaxBottom > y)
            {
                y = s.MaxBottom;
            }

            x = r.Left ? cbL : cbR - w;
        }

        double bottom = y + h;
        if (y > s.TopFloor)
        {
            s.TopFloor = y;
        }

        if (bottom > s.MaxBottom)
        {
            s.MaxBottom = bottom;
        }

        if (letter && bottom > s.LetterBottom)
        {
            s.LetterBottom = bottom;
        }

        if (r.Left)
        {
            if (!letter && bottom > s.MaxBottomLeft)
            {
                s.MaxBottomLeft = bottom;
            }
        }
        else if (bottom > s.MaxBottomRight)
        {
            s.MaxBottomRight = bottom;
        }

        if (w > 0 && h > 0 && !s.Capped)
        {
            if (_floatCount - s.FloatBase >= MaxFloats)
            {
                Cap(ref s, "more than " + MaxFloats.ToString(System.Globalization.CultureInfo.InvariantCulture) + " floats in one block formatting context; later floats are stacked and lines ignore floats");
            }
            else
            {
                if (_floatCount == _floats.Length)
                {
                    Array.Resize(ref _floats, _floats.Length * 2);
                }

                if (_liveCount == _live.Length)
                {
                    Array.Resize(ref _live, _live.Length * 2);
                }

                var rect = new FloatRect { Left = x, Top = y, Right = x + w, Bottom = bottom, IsLeft = r.Left, Shape = r.Shape, Frag = r.Frag };
                if (letter && y < s.TopFloor)
                {
                    // The scans stop at the first float that starts below the band, so the floats stay sorted by top.
                    int at = s.FloatBase;
                    while (at < _floatCount && _floats[at].Top <= y)
                    {
                        at++;
                    }

                    Array.Copy(_floats, at, _floats, at + 1, _floatCount - at);
                    _floats[at] = rect;
                    _floatCount++;
                    int q = s.LiveBase;
                    for (int k = s.LiveBase; k < _liveCount; k++)
                    {
                        if (_live[k] >= at)
                        {
                            _live[k]++;
                        }
                        else
                        {
                            q = k + 1;
                        }
                    }

                    Array.Copy(_live, q, _live, q + 1, _liveCount - q);
                    _live[q] = at;
                    _liveCount++;
                }
                else
                {
                    _floats[_floatCount] = rect;
                    _live[_liveCount++] = _floatCount++;
                }
            }
        }

        double borderLeft = x + r.Ml, borderTop = y + r.Mt;
        // CSS Overflow 3 section 2.2: a float adds what it overflows, not only its border box (a clipping float's own is its border box).
        // A scroll container, or a box that clips or contains paint, keeps what it overflows to itself: its stored area is its scroll area.
        ref readonly ComputedValues fv = ref _boxes.Make(new Fragment(_out, r.Frag).Box.Index).Values;
        bool fclips = fv.OverflowX != OverflowKind.Visible || fv.OverflowY != OverflowKind.Visible || fv.ContainsOverflow;
        Rect fo = fclips ? new Rect(0, 0, r.Bw, r.Bh) : new Fragment(_out, r.Frag).ScrollableOverflow;
        double fx = Math.Min(0, fo.X), fy = Math.Min(0, fo.Y);
        double fr = Math.Max(r.Bw, fo.X + fo.Width), fb = Math.Max(r.Bh, fo.Y + fo.Height);
        s.OvL = Math.Min(s.OvL, borderLeft + r.Dx + fx);
        s.OvT = Math.Min(s.OvT, borderTop + r.Dy + fy);
        s.OvR = Math.Max(s.OvR, borderLeft + r.Dx + fr);
        s.OvB = Math.Max(s.OvB, borderTop + r.Dy + fb);
        _out.SetBorderBox(new Fragment(_out, r.Frag), new Rect(r.OwnerContentLeft + (borderLeft - r.OwnerBfcLeft) + r.Dx, r.OwnerContentTop + (borderTop - ownerBfcTop) + r.Dy, r.Bw, r.Bh));
        return new Rect(x, y, w, h);
    }

    /// <summary>
    /// A float of the block flow has been laid out (its fragment exists, its size is known): positions it at the current flow
    /// position of its parent, or, while the parent's top margin is still pending, holds it until that position is settled.
    /// </summary>
    private void FinishFloat(int pi, int frag, double bw, double bh, double mt, double mr, double mb, double ml, in ComputedValues v, double dx, double dy)
    {
        ref Frame p = ref _frames[pi];
        var rec = new PendingFloat
        {
            Frag = frag,
            Bw = bw,
            Bh = bh,
            Mt = mt,
            Mr = mr,
            Mb = mb,
            Ml = ml,
            Left = v.Floating == FloatKind.Left,
            Clear = v.Clear,
            OwnerBfcLeft = p.BfcLeft,
            OwnerWidth = p.ContentWidth,
            OwnerContentLeft = p.ContentLeft,
            OwnerContentTop = p.ContentTop,
            Dx = dx,
            Dy = dy,
            Shape = MakeShape(in v, frag, bw, bh, mt, mr, mb, ml, p.ContentWidth),
            InitialLetter = v.Ext.InitialLetterSize >= 1,
        };
        if ((p.Flags & FrameFlags.TopPending) != 0)
        {
            // CSS2 §8.3.1 and §9.5.1 rule 4: the float sits where the box that holds it ends up, which margins still to come may move.
            if (_defCount == _deferred.Length)
            {
                Array.Resize(ref _deferred, _deferred.Length * 2);
            }

            rec.OwnerContentTop = 0;
            _deferred[_defCount++] = rec;
            return;
        }

        // The float goes where a block would: after the margins collected so far (rule 5 keeps it below earlier floats).
        double minTop = p.BfcTop + p.Cursor + _pos + _neg;
        PlaceFloatRecord(in rec, p.BfcTop, minTop);
    }

    /// <summary>Whether the block formatting context being laid out holds floats that wait for their position.</summary>
    private bool HasDeferred => _bsp > 0 && _defCount > _bfcs[_bsp - 1].DefBase;

    /// <summary>Whether a <c>clear</c> value clears one of the floats waiting for their position.</summary>
    private bool DeferredClearedBy(ClearKind clear)
    {
        for (int i = _bfcs[_bsp - 1].DefBase; i < _defCount; i++)
        {
            if (clear == ClearKind.Both || (clear == ClearKind.Left) == _deferred[i].Left)
            {
                return true;
            }
        }

        return false;
    }

    private void FlushDeferred(double chainTop)
    {
        int first = _bfcs[_bsp - 1].DefBase;
        int n = _defCount;
        _defCount = first;
        for (int i = first; i < n; i++)
        {
            PlaceFloatRecord(in _deferred[i], chainTop, chainTop);
        }
    }

    // ---- IExclusionSpace ----

    void IExclusionSpace.Query(double bfcTop, double height, double bfcLeft, double bfcRight, out double rangeStart, out double rangeEnd, out double nextEdge)
    {
        if (_bsp == 0)
        {
            rangeStart = bfcLeft;
            rangeEnd = Math.Max(bfcLeft, bfcRight);
            nextEdge = double.PositiveInfinity;
            return;
        }

        BandAll(ref _bfcs[_bsp - 1], bfcTop, Math.Max(0, height), bfcLeft, bfcRight, out rangeStart, out double right, out nextEdge, true);
        rangeEnd = Math.Max(rangeStart, right);
    }

    void IFloatMover.MoveFloat(int fragment, double dy, double dTop)
    {
        if (_bsp == 0 || (!(dy > 0) && dTop == 0))
        {
            return;
        }

        ref BfcState s = ref _bfcs[_bsp - 1];
        for (int i = s.FloatBase; i < _floatCount; i++)
        {
            if (_floats[i].Frag != fragment)
            {
                continue;
            }

            // Moving the box down is the same as a larger top margin: the margin box grows at the bottom and starts where the line it
            // belongs to now starts (dTop), so the lines beside it stay indented.
            _floats[i].Bottom += dy;
            _floats[i].Top += dTop;
            if (_floats[i].Bottom > s.MaxBottom)
            {
                s.MaxBottom = _floats[i].Bottom;
            }

            if (_floats[i].Bottom > s.LetterBottom)
            {
                s.LetterBottom = _floats[i].Bottom;
            }

            s.OvB = Math.Max(s.OvB, _floats[i].Bottom);
            Rect b = _out.BorderBoxOf(fragment);
            _out.SetBorderBox(new Fragment(_out, fragment), new Rect(b.X, b.Y + dy, b.Width, b.Height));
            return;
        }
    }

    Fragment IExclusionSpace.PlaceFloat(in InlineLayoutRequest request, Fragment container, Box floatBox, double minBfcTop, out Rect marginBox)
    {
        marginBox = default;
        if (floatBox.IsNull || !ReferenceEquals(floatBox.Tree, _boxes) || floatBox.Values.Floating == FloatKind.None || (floatBox.Flags & BoxTraits.OutOfFlow) == 0)
        {
            throw new ArgumentException("The box is not a float of the box tree being laid out.", nameof(floatBox));
        }

        if (_bsp == 0)
        {
            return default;
        }

        // CSS2 section 10.5: a percentage height on a float in inline content resolves against the containing block's specified height, the
        // closest block that is not an anonymous box.
        double basisH = _sp > 0 ? PercentBasisThroughAnonymous(in _frames[_sp - 1]) : double.NaN;
        Fragment frag = LayoutIndependent(floatBox, container, request.AvailableWidth, basisH, true, out Insets m);
        if (frag.IsNull)
        {
            _boxes.Styled.Diagnostics.Add(DiagnosticKind.LimitExceeded, "floats nested in inline content deeper than " + MaxReentrancy.ToString(System.Globalization.CultureInfo.InvariantCulture) + " levels are not laid out");
            return default;
        }

        Rect bb = frag.BorderBox;
        // CSS2 section 9.4.3: a relatively positioned float is moved after it is placed; the space it took stays where it was.
        bool containerRtl = !floatBox.Parent.IsNull && floatBox.Parent.Values.Direction == DirectionKind.Rtl;
        RelativeOffset(in floatBox.Values, request.AvailableWidth, double.NaN, containerRtl, out double relDx, out double relDy, bb.Width);
        var rec = new PendingFloat
        {
            Frag = frag.Index,
            Bw = bb.Width,
            Bh = bb.Height,
            Mt = m.Top,
            Mr = m.Right,
            Mb = m.Bottom,
            Ml = m.Left,
            Left = floatBox.Values.Floating == FloatKind.Left,
            Clear = floatBox.Values.Clear,
            OwnerBfcLeft = request.BfcLeft,
            OwnerWidth = request.AvailableWidth,
            OwnerContentLeft = request.ContentLeft,
            OwnerContentTop = request.ContentTop,
            Dx = relDx,
            Dy = relDy,
            Shape = MakeShape(in floatBox.Values, frag.Index, bb.Width, bb.Height, m.Top, m.Right, m.Bottom, m.Left, request.AvailableWidth),
            InitialLetter = floatBox.Values.Ext.InitialLetterSize >= 1,
        };
        marginBox = PlaceFloatRecord(in rec, request.BfcTop, minBfcTop);
        return frag;
    }
}
