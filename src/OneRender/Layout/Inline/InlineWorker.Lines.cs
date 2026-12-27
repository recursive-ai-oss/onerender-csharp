using OneFont;
using OneRender.Style;
using OneRender.Text;
using OneRender.Tree;

namespace OneRender.Layout;

internal sealed partial class InlineWorker
{
    private enum PK : byte
    {
        Text,
        Open,
        Close,
        Atomic,
        Tab,
        Hyphen,
        Br,
        Abs,
        Dead,
        Leader,
        Ellipsis,
    }

    private struct Piece
    {
        public PK Kind;
        public byte Level;
        public byte VMode;     // atomic: 0 baseline-relative, 1 top, 2 bottom
        public int Elem;
        public int Ca;         // clusters [Ca, Cb) of the element, logical order
        public int Cb;
        public int Owner;      // box index of the innermost inline box (the container's own when none)
        public int Seps;
        public int Seg;
        public double W;
        public double LsTrim;  // text: the text-autospace space taken off W because the line ends after its last character
        public double X;
        public double Shift;   // atomic: baseline shift relative to its owner's baseline
        public double Base;    // atomic: its baseline y in line coordinates, set once the line height is known
        public bool InkBefore; // abs: something that draws comes before it in logical order on the line
        public int HangFrom1;  // text: separators from this logical cluster on (plus one; 0 for none) hang and take no justification
        public int NoExpand1;  // text: the logical cluster (plus one; 0 for none) that ends the line and takes no justification
        public int HyBox1;     // hyphen: the box whose style the hyphen takes, plus one; 0 for the text's own
    }

    private struct Seg
    {
        public int Box;
        public int Parent;
        public int Depth;
        public double MinX;
        public double MaxX;
        public double OriginX;
        public double OriginY;
        public bool HasOpen;
        public bool HasClose;
    }

    private struct BM
    {
        public int Stamp;
        public int Parent;
        public bool Bare;      // quirks mode: an inline box with no left or right border or padding
        public bool Texty;     // quirks mode: it holds text of its own on this line
        public byte Mode;      // 0 aligned to the baseline chain, 1 top, 2 bottom
        public bool ExclHard;  // as Excl, but not for an outside marker
        public bool Excl;      // inside a top- or bottom-aligned subtree: does not stretch the line
        public double A;
        public double D;
        public double HL;
        public double HB;
        public double XH;
        public double Size;
        public double Shift;
        public double Abs;     // baseline offset from the root inline box's baseline, y down
        public double Base;    // baseline y in line coordinates
        public double Central; // set in vertical text: how far below the central baseline its glyphs' alphabetic baseline lies
    }

    private Piece[] _pc = new Piece[32];
    private int _pn;
    private int[] _order = new int[32];
    private byte[] _plv = new byte[32];
    private Seg[] _sg = new Seg[16];
    private int _sgn;
    private PagedArray<BM, Blocks512> _bm = new(0);
    private int _stamp;
    private int[] _touched = new int[16];
    private int _tn;
    private int[] _chain = new int[16];
    private int[] _path = new int[16];

    // Glyph scratch for building one text fragment.
    private int[] _gid = new int[64];
    private double[] _gx = new double[64];
    private double[] _gy = new double[64];
    private int[] _gc = new int[64];
    private double[] _clx = new double[64];

    // Font metrics cache, direct-mapped by style row.
    private readonly int[] _mcStyle = new int[256];
    private readonly int[] _mcVersion = new int[256];
    private readonly long[] _mcGeneration = new long[256];
    private readonly double[] _mcA = new double[256];
    private readonly double[] _mcD = new double[256];
    private readonly double[] _mcGap = new double[256];
    private readonly double[] _mcXh = new double[256];

    private double _firstBaseline;
    private double _lastBaseline;
    private double _maxRight;
    private double _hangClipLeft = double.NegativeInfinity; // the left edge of the scrollable part, when spaces hang there
    private double _hangClip = double.PositiveInfinity; // the right edge of the scrollable part of the line being emitted

    // Extent of everything the lines occupy, in the container fragment's border-box coordinates (scrollable overflow).
    private double _ovL, _ovT, _ovR, _ovB;
    private double _lineX, _lineY, _lineH;

    private void AddOverflow(double x, double y, double w, double h)
    {
        // Line-local to container coordinates.
        _ovL = Math.Min(_ovL, _lineX + x);
        _ovT = Math.Min(_ovT, _lineY + y);
        _ovR = Math.Max(_ovR, _lineX + x + w);
        _ovB = Math.Max(_ovB, _lineY + y + h);
        if (_rec is not null)
        {
            _hlOvL = Math.Min(_hlOvL, _lineX + x);
            _hlOvT = Math.Min(_hlOvT, _lineY + y);
            _hlOvR = Math.Max(_hlOvR, _lineX + x + w);
            _hlOvB = Math.Max(_hlOvB, _lineY + y + h);
        }
    }

    private static void Ensure<T>(ref T[] a, int n)
    {
        if (a.Length < n)
        {
            Array.Resize(ref a, Math.Max(n, a.Length * 2));
        }
    }

    // ------------------------------------------------------------------ entry points

    internal InlineLayoutResult Layout(in InlineLayoutRequest request, FragmentTree output, Fragment parent, IAtomicInlineHost? host, CancellationToken ct)
    {
        ResetState(request.Container, request.Fonts, host, true, ct);
        _req = request;
        _out = output;
        _parent = parent;
        _availW = Math.Max(0, request.AvailableWidth);
        if (request.HardLines is { } memo0)
        {
            if (TryHardLineWindow(in request, memo0, out bool touched, out InlineLayoutResult windowed))
            {
                return windowed;
            }

            if (touched)
            {
                // The window path collected part of the text before it gave up: start again from the whole.
                ResetState(request.Container, request.Fonts, host, true, ct);
            }
        }

        if (request.HardLines is null && TryLoadPrepared())
        {
            BeginFirstLine();
            return LayoutKept(in request);
        }

        Collect();
        if (_rawN == 0)
        {
            return new InlineLayoutResult(0, 0, double.NaN, double.NaN);
        }

        if (request.HardLines is { } memo)
        {
            if (HardLinesEligible(in request, out int textBox))
            {
                return LayoutHardLinesWhole(in request, memo, textBox);
            }

            memo.Valid = false;
        }

        BeginFirstLine();
        Prepare();
        if (request.HardLines is null)
        {
            SavePrepared();
            return LayoutKept(in request);
        }

        return LayoutLines(in request);
    }

    internal void Measure(Box container, IFontProvider fonts, IAtomicInlineHost? host, out double minContent, out double maxContent)
    {
        ResetState(container, fonts, host, false, default);
        _availW = 0;
        minContent = 0;
        maxContent = 0;
        if (TryLoadPrepared())
        {
            TextOnly = true;
        }
        else
        {
            Collect();
            TextOnly = HoldsOnlyText();
            if (_rawN == 0)
            {
                return;
            }

            Prepare();
            SavePrepared();
        }

        double indentBase = Edge(container.Values.TextIndent, 0);
        bool laterBlock = ContinuesABlock();
        for (int pass = 1; pass <= 2; pass++)
        {
            _measureWhich = pass;
            _measureMin = pass == 1;
            // The min-content width takes every break there is, also where a negative indent leaves room before the line is full.
            double avail = pass != 1 ? double.PositiveInfinity : indentBase < 0 ? -1e9 : 0;
            double widest = 0;
            int e = 0, c = 0;
            bool first = true;
            while (e < _elN)
            {
                ScanLine(e, c, avail, IndentFor(in container.Values, first && !laterBlock, first || _lastForced, indentBase));
                widest = Math.Max(widest, _lineW);
                _lastForced = _endForced;
                first = false;
                if (_endE == e && _endC == c)
                {
                    // No progress: take the element whole (cannot happen with a line that places something).
                    _endE = e + 1;
                    _endC = 0;
                }

                e = _endE;
                c = _endC;
            }

            if (pass == 1)
            {
                minContent = widest;
            }
            else
            {
                maxContent = widest;
            }
        }

        _measureWhich = 0;
        _measureMin = false;
        if (maxContent < minContent)
        {
            maxContent = minContent;
        }
    }

    private bool _lastForced;

    // See InlineLayoutEngine.MeasuredTextOnly.
    internal bool TextOnly { get; private set; }

    private bool HoldsOnlyText()
    {
        for (int i = 0; i < _rawN; i++)
        {
            if (_raw[i].Kind is EK.Atomic or EK.Float)
            {
                return false;
            }
        }

        return true;
    }

    private const int MaxBalancedLines = 6;

    // CSS Text 4 section 5.2 (text-wrap-style: balance): the lines of a block are made as even as the line count allows. The count is that of
    // ordinary breaking; the width is the narrowest one that keeps it. A paragraph of more lines than the limit is broken as usual, which the
    // specification allows, and so is a box under a line clamp.
    private double BalancedWidth(double indentBase, in ComputedValues cv, double full, int limit, int startE, int startC)
    {
        if (!(full > 0) || double.IsInfinity(full))
        {
            return double.PositiveInfinity;
        }

        // Under a line clamp only the lines before the clamp point are balanced (CSS Overflow 4 section 5.3): the content they hold is what the
        // narrower width has to fit in the same number of lines.
        int n = CountLines(full, indentBase, in cv, Math.Min(limit, MaxBalancedLines + 1), out _, int.MaxValue, 0, startE, startC);
        if (n < 2 || n > MaxBalancedLines)
        {
            return double.PositiveInfinity;
        }

        int endE = _clE, endC = _clC;

        // No line is made narrower than the longest unbreakable piece: balancing never breaks inside a word.
        CountLines(0, indentBase, in cv, int.MaxValue, out double widest, endE, endC, startE, startC);
        double lo = Math.Min(widest, full), hi = full;
        for (int i = 0; i < 24; i++)
        {
            double mid = (lo + hi) / 2;
            if (CountLines(mid, indentBase, in cv, n + 1, out _, endE, endC, startE, startC) <= n)
            {
                hi = mid;
            }
            else
            {
                lo = mid;
            }
        }

        return hi;
    }

    private int _clE, _clC;

    private int CountLines(double width, double indentBase, in ComputedValues cv, int cap, out double widest, int stopE, int stopC, int startE = 0, int startC = 0)
    {
        widest = 0;
        _ellNarrow = true;
        bool laterBlock = ContinuesABlock();
        bool savedForced = _lastForced;
        int e = startE, c = startC, count = 0;
        bool first = startE == 0 && startC == 0;
        // CSS Text 4 section 5.2: the lines between two forced breaks are balanced on their own, so the group ends at the first forced one.
        _lastForced = !first;
        while (e < _elN && count < cap && (e < stopE || (e == stopE && c < stopC)))
        {
            _ct.ThrowIfCancellationRequested();
            ScanLine(e, c, width, IndentFor(in cv, first && !laterBlock, first || _lastForced, indentBase));
            widest = Math.Max(widest, _lineW);
            _lastForced = _endForced;
            first = false;
            if (_endE == e && _endC == c)
            {
                _endE = e + 1;
                _endC = 0;
            }

            e = _endE;
            c = _endC;
            count++;
            if (_lastForced)
            {
                break;
            }
        }

        _lastForced = savedForced;
        _ellNarrow = false;
        _clE = e;
        _clC = c;
        return count;
    }

    // CSS Text 3 section 8.1 indents the first formatted line of a block, and the lines an anonymous block box holds after a block
    // sibling are not it (CSS2 section 9.2.1.1: around the parts of an inline box a block splits, or text between blocks).
    private bool ContinuesABlock()
    {
        if (!_container.IsAnonymous || _container.Parent.IsNull || _container.Parent.Context is not (FormattingContext.Block or FormattingContext.FlowRoot))
        {
            return false;
        }

        int looked = 0;
        for (Box b = _container.PreviousSibling; !b.IsNull && looked++ < 64; b = b.PreviousSibling)
        {
            if ((b.Flags & BoxTraits.OutOfFlow) == 0 && b.Values.Floating == FloatKind.None)
            {
                return true;
            }
        }

        return false;
    }

    // CSS Text 3 §7.2: text-indent indents the first formatted line, and with each-line the lines after a forced break; hanging
    // inverts which lines are indented.
    internal static double IndentFor(in ComputedValues v, bool firstLine, bool afterForced, double indent)
    {
        bool affected = firstLine || (v.TextIndentEachLine && afterForced);
        return (v.TextIndentHanging ? !affected : affected) ? indent : 0;
    }

    // ------------------------------------------------------------------ lines

    // The side of the square the icon of a broken image takes, in px; the same room the front end keeps for it with a text indent.
    private const double BrokenIconSize = 16;

    private InlineLayoutResult LayoutLines(in InlineLayoutRequest request)
    {
        ref readonly ComputedValues cv = ref _container.Values;
        double indentBase = cv.Ext.InitialLetterOwner ? 0 : Edge(cv.TextIndent, _availW);
        _measureWhich = 0;
        _measureMin = false;
        _firstBaseline = double.NaN;
        _lastBaseline = double.NaN;
        _maxRight = 0;
        _ovL = _ovT = double.PositiveInfinity;
        _ovR = _ovB = double.NegativeInfinity;
        IExclusionSpace ex = request.Exclusions;
        // CSS Inline 3 section 7.3: a raised initial letter pushes the first line down so the letter fits above its cap line.
        double y = _winOn ? _winY : cv.Ext.InitialLetterShift;
        int lines = 0;
        int e = 0, c = 0;
        bool first = !_winOn || _winFirst;
        bool laterBlock = ContinuesABlock();
        bool afterForced = true;
        _bm.Grow(_boxes.Count + 1);
        double strut = StrutHeight();
        _quirks = _boxes.Styled.SourceDocument?.Mode is RecursiveAI.OneHtml.QuirksMode.Quirks or RecursiveAI.OneHtml.QuirksMode.LimitedQuirks;
        PrepareBlockEllipsis(in request, in cv);
        int fit = FitApplies(in request) ? cv.Ext.TextFit : 0;
        double consistentFit = fit != 0 && fit >> 2 == 0 ? ConsistentFit(indentBase, in cv) : 1;
        bool clamped = false;
        // A -webkit-line-clamp container goes on laying lines out past its clamp point; these are what it had there.
        double clampY = double.NaN, clampBaseline = double.NaN;
        int clampLines = 0;
        int clampLast = request.PastClampPoint ? _out.LastChildOf(_parent.Index) : -1; // the last fragment before the clamp point
        bool balancing = cv.Ext.TextWrapStyle == 1 && cv.TextWrapMode == TextWrapModeKind.Wrap && !request.NoBalance && !(request.HasLineLimit && request.LineLimit <= 0);
        double balanceW = double.PositiveInfinity;
        if (request.HasLineLimit && request.LineLimit <= 0)
        {
            // The clamp point is before the first line: all of this container's lines are visually suppressed.
            return new InlineLayoutResult(0, 0, double.NaN, double.NaN) { ClampReached = _elN > 0 };
        }

        while (e < _elN)
        {
            _ct.ThrowIfCancellationRequested();
            if (_rec is not null && !_recOpen)
            {
                RecBegin(y);
            }

            // CSS Overflow 4 section 4.2 and 5.3.1: the last line before the clamp point makes room for the block overflow ellipsis.
            if (balancing && afterForced)
            {
                // Each group of lines between forced breaks gets the narrowest width that keeps its own line count.
                int budget = request.BalanceLines > 0 ? request.BalanceLines : request.HasLineLimit ? request.LineLimit - lines : int.MaxValue;
                balanceW = budget > 0 ? BalancedWidth(indentBase, in cv, _availW, budget, e, c) : double.PositiveInfinity;
            }

            bool limitLine = request.HasLineLimit && double.IsNaN(clampY) && lines + 1 >= request.LineLimit;
            _lastBeforeClamp = limitLine;
            bool ellipsize = false;
            double indent = IndentFor(in cv, first && !laterBlock, afterForced, indentBase);
            double top = y;
            double xOff = 0, avail = _availW;
            int ee = e, ec = c;
            int naturalE = e, naturalC = c;
            bool naturalForced = false;
            double band = strut;
            bool hasContent = false;
            for (int guard = 0; guard < MaxLineAttempts; guard++)
            {
                // CSS2 §9.4.2: the line box is as wide as the room between the floats that meet its whole height.
                ex.Query(request.BfcTop + top, band, request.BfcLeft, request.BfcLeft + _availW, out double start, out double end, out double next);
                xOff = start - request.BfcLeft;
                avail = end - start;
                _besideFloat = avail < _availW - 0.001;
                if (avail <= 0 && !double.IsPositiveInfinity(next))
                {
                    top = next - request.BfcTop;
                    continue;
                }

                _ellW = 0;
                _ellAnywhere = false;
                _ellAll = false;
                ScanLine(e, c, Math.Min(avail, balanceW), indent);
                ee = _endE;
                ec = _endC;
                // Out-of-flow boxes right after the line's last item stay with it: they take no room and have no break of their own.
                while (ec == 0 && !_endForced && ee < _elN && _el[ee].Kind == EK.Float && (_el[ee].Flags & EF.Abs) != 0)
                {
                    ee++;
                }

                if (ec == 0 && !_endForced && ee < _elN)
                {
                    // CSS2 §10.1 item 4: the box that contains an absolutely positioned box begins where its start tag is, and a tag that takes no
                    // room belongs to the line it follows when no content comes between it and the break, so a positioned inline box that opens at the
                    // end of a line has its first fragment there.
                    int j = ee, lastAbs = -1;
                    while (j < _elN && (_el[j].Kind == EK.Open && _el[j].W == 0 || _el[j].Kind == EK.Float && (_el[j].Flags & EF.Abs) != 0))
                    {
                        if (_el[j].Kind == EK.Float)
                        {
                            lastAbs = j;
                        }

                        j++;
                    }

                    if (lastAbs >= 0 && j > ee)
                    {
                        ee = lastAbs + 1;
                    }
                }

                (naturalE, naturalC, naturalForced) = (ee, ec, _endForced);
                ellipsize = limitLine && !OnlyBoxEdgesFrom(e, c) && (request.InFlowFollows || MoreContent(ee, ec));
                if (ellipsize && _ellShaped is not null)
                {
                    // CSS Overflow 4 section 4.2: content is displaced from the end of the line as if wrapping, to the last soft wrap
                    // opportunity that leaves room for the ellipsis. Opportunities that overflow-wrap adds are ignored.
                    _ellW = _ellTotalW;
                    _ellNarrow = true;
                    _ellDisplacing = true;
                    ScanLine(e, c, Math.Max(0, avail - _ellW + _ellHang), indent);
                    _ellDisplacing = false;
                    _ellNarrow = false;
                    if (_lineW + _ellW - _ellHang > avail + Eps)
                    {
                        if (HasInteriorOpportunity(e, c, _endE, _endC))
                        {
                            // Even the first chunk leaves no room: break between any two characters instead.
                            _ellAnywhere = true;
                            ScanLine(e, c, Math.Max(0, avail - _ellW + _ellHang), indent);
                            _ellAnywhere = false;
                        }
                        else
                        {
                            // No opportunity to break at: the whole content of the line is displaced by the ellipsis.
                            SetEnd(e, c, false, false, 0);
                            _ellAll = true;
                        }
                    }

                    ee = _endE;
                    ec = _endC;
                }

                _letterPush = 0;
                if (PlaceLineFloats(in request, ex, e, c, ee, ec, avail, top))
                {
                    top += _letterPush;
                    continue; // a float joined this line: it is narrower now
                }

                // The icon of a broken image stands at the start of its alt text as a 16px left float would (HTML rendering §15.4.1 leaves
                // the look to the browser): a first word with no room beside it moves below it (CSS2 §9.5), and takes the whole width.
                if (first && cv.BrokenImage == 3 && indent >= BrokenIconSize && _lineW > avail + Eps)
                {
                    indent -= BrokenIconSize;
                    top += BrokenIconSize;
                    continue;
                }

                // A line too narrow for its first unbreakable piece moves down to where there is more room (§9.5).
                // Where the container does not wrap, the line stays beside the float and overflows (or is cut with its ellipsis there), as the
                // reference browser lays it out (docs/layout-conventions.md).
                if (cv.TextWrapMode == TextWrapModeKind.Wrap && _lineW > avail + Eps && avail < _availW - Eps && !double.IsPositiveInfinity(next))
                {
                    top = next - request.BfcTop;
                    continue;
                }

                if (ee == e && ec == c && !_ellAll)
                {
                    // A line always consumes something; this only guards against a bug turning into an endless loop.
                    ee = e + 1;
                    ec = 0;
                }

                hasContent = BuildPieces(e, c, ee, ec, _endHyphen, indent);
                if (_hasTrim)
                {
                    TrimLineEnd(indent, avail);
                }

                if (hasContent)
                {
                    // The line is as tall as its content needs; floats that start lower than the strut but inside that height narrow it too.
                    VerticalMetrics(out _, out double h);
                    if (Math.Abs(h - band) > Eps)
                    {
                        band = h;
                        ex.Query(request.BfcTop + top, band, request.BfcLeft, request.BfcLeft + _availW, out double s2, out double e2, out _);
                        if (Math.Abs(s2 - start) > Eps || Math.Abs(e2 - end) > Eps)
                        {
                            continue;
                        }
                    }
                }

                break;
            }

            double lineHeight = 0;
            if (hasContent)
            {
                // CSS Text 5 section 1.1: fitting follows wrapping, so the line keeps what it holds and only its size changes. Per line,
                // the last line and lines ending in a forced break keep theirs unless per-line-all says otherwise.
                double factor = fit >> 2 == 0 ? consistentFit : fit >> 2 == 1 && (_endForced || ee >= _elN) ? 1 : LineFit(indent, avail, out double own) ? own : 1;
                if (factor != 1)
                {
                    ScaleLine(factor, e, ec > 0 ? ee : ee - 1);
                    BuildPieces(e, c, ee, ec, _endHyphen, indent);
                    if (_hasTrim)
                    {
                        TrimLineEnd(indent, avail);
                    }
                }

                lineHeight = EmitLine(in request, top, xOff, avail, indent, _endForced || ee >= _elN, out double baseline);
                UnscaleLine();
                if (lines == 0 && cv.Ext.InitialLetterOwner && cv.Frame == FlowFrame.HorizontalTb && ex is IFloatMover mover)
                {
                    top += FitInitialLetterToFirstLine(mover, in cv, baseline);
                }

                if (_flOn)
                {
                    // The first line is done: what follows is styled as usual (CSS2 section 5.12.1).
                    EndFirstLine(ref ee, ref ec);
                    strut = StrutHeight();
                }

                // Lines of vertical-lr text have their over side at the block-end side, so a baseline offered to the box around them is
                // measured from the block-start side: the line's thickness less the distance from the over side (Writing Modes 4 §7.5).
                double offered = _container.Values.Frame == FlowFrame.VerticalLr ? lineHeight - baseline : baseline;
                if (lines == 0)
                {
                    _firstBaseline = top + offered;
                }

                _lastBaseline = top + offered;
                if (_rec is not null)
                {
                    RecLine(top + offered);
                }

                lines++;
                first = false;
            }

            if (!hasContent && _host is not null)
            {
                // Out-of-flow boxes on a line that has nothing else: they sit at the start of the empty line.
                int lastCb = -1, lastCbFrag = -1;
                for (int k = e; k < ee && k < _elN; k++)
                {
                    if (_el[k].Kind == EK.Float && (_el[k].Flags & EF.Abs) != 0)
                    {
                        // A positioned inline box around it still contains it (CSS2 §10.1 item 4), even with nothing else in the
                        // box: it is a box of no width at the start of the line, as tall as its font's content area.
                        int cbBox = PositionedInlineAncestor(_el[k].Box);
                        int stackBox = cbBox >= 0 ? cbBox : EffectInlineAncestor(_el[k].Box);
                        if (stackBox >= 0 && stackBox != lastCb)
                        {
                            Box ob = _boxes.Make(stackBox);
                            FontBox(in ob.Values, ob.Style, out double fa, out double fd, out _, out _);
                            double ctop = request.ContentTop + top + Math.Floor((strut - (fa + fd)) / 2);
                            Fragment cf = _out.AddBox(_parent, ob, new Rect(request.ContentLeft + xOff, ctop, 0, fa + fd));
                            lastCb = stackBox;
                            lastCbFrag = cf.Index;
                        }

                        // That line has its indent too (after a forced break with each-line or hanging).
                        double dx = !_boxes.Make(_el[k].Box).Values.DisplayWasInlineLevel ? 0 : _container.Values.Direction == DirectionKind.Rtl ? -indent : indent;
                        QueueAbs(in request, k, request.ContentLeft + xOff, request.ContentTop + top, cbBox >= 0 ? lastCbFrag : -1, dx: dx);
                    }
                }
            }

            y = top + lineHeight;
            if (ee > e && ee <= _elN && _el[ee - 1].Kind == EK.Newline && (_el[ee - 1].Flags & EF.Br) != 0 && _boxes.Make(_el[ee - 1].Box).Values.Clear is var brClear && brClear != ClearKind.None)
            {
                y = ClearBreak(in request, ex, y, brClear);
            }

            // Past a kept clamp point each further block ends after its own first line.
            if (request.PastClampPoint && lines > 0 && double.IsNaN(clampY))
            {
                (clampY, clampBaseline, clampLines, clamped) = (y, _lastBaseline, lines, true);
            }

            PlaceDeferredFloats(in request, ex, y);
            afterForced = _endForced;
            if (_rec is not null && (_endForced || ee >= _elN))
            {
                RecEnd(y);
            }

            e = ee;
            c = ec;
            _ellW = 0;
            if (ellipsize)
            {
                // The clamp point follows this line: what is left of the content is visually suppressed. When the limit is where the next
                // line would not fit and nothing of this container's content is left, later boxes without lines are still before the clamp point.
                clamped = !request.ClampAtNextLine || MoreContent(e, c);
                if (!request.KeepsClampedLines)
                {
                    break;
                }

                (clampY, clampBaseline, clampLines, clampLast) = (y, _lastBaseline, lines, _out.LastChildOf(_parent.Index));
                // The lines after the clamp point break where they would without it: what the ellipsis displaced is not carried over.
                // A first line styled by ::first-line renumbers the content, so there the displaced content is carried.
                if (!_flOn && (naturalE > e || naturalE == e && naturalC > c))
                {
                    DiscardAfterClamp(in request, e, naturalE, y);
                    (e, c, afterForced) = (naturalE, naturalC, naturalForced);
                }
            }
        }

        _ellShaped = null;
        double height = y;
        if (!double.IsNaN(clampY))
        {
            (height, lines, _lastBaseline) = (clampY, clampLines, clampBaseline);
        }
        else if (clamped)
        {
            DiscardAfterClamp(in request, e, _elN, y);
        }

        return new InlineLayoutResult(height, lines, _firstBaseline, _lastBaseline, _ovL, _ovT, _ovR, _ovB, _host is not null) { ClampReached = clamped, FullHeight = y, ClampLastFragment = clampLast };
    }

    // The block overflow ellipsis of the container, shaped in its style (CSS Overflow 4 section 4.2), or null when there is none to place.
    private ShapedText? _ellShaped;
    private double _ellW;
    private double _ellTotalW;
    private ShapedText[]? _ellRunsL, _ellRunsR;
    private double _ellHang; // the part of the block ellipsis that hangs past the line end (hanging-punctuation)
    private bool _ellAnywhere;
    private bool _ellNarrow;

    // Set while content is displaced to make room for the block ellipsis: only soft wrap opportunities count then (CSS Overflow 4 section
    // 4.2), and a wbr under nowrap or pre is none, though the line itself breaks there.
    private bool _ellDisplacing;
    private bool _ellAll;

    private void PrepareBlockEllipsis(in InlineLayoutRequest request, in ComputedValues cv)
    {
        _ellShaped = null;
        _ellRunsL = _ellRunsR = null;
        _ellW = 0;
        _ellAnywhere = false;
        if (!request.HasLineLimit || cv.Ext.BlockEllipsisKind == 0)
        {
            return;
        }

        bool rtl = (_paraLevel & 1) != 0;
        string text = "\u2026";
        if (cv.Ext.BlockEllipsisKind == 2)
        {
            // Forced breaks inside the string collapse to spaces (CSS Text 3 section 4.1.3).
            text = (cv.Ext.BlockEllipsisString ?? string.Empty).Replace('\n', ' ').Replace('\r', ' ').Replace('\f', ' ');
        }

        // The string is an isolate at the paragraph's own level (CSS Overflow 4 section 4.2): reordered by UAX #9 on that direction, one
        // shaped run per bidi run in visual order. A plaintext block can have paragraphs of either direction, so both are made.
        _ellRunsL = ShapeEllipsisRuns(text, in cv, false, cv.Ext.BlockEllipsisKind == 1);
        _ellRunsR = ShapeEllipsisRuns(text, in cv, true, cv.Ext.BlockEllipsisKind == 1);
        ShapedText[] mine = rtl ? _ellRunsR : _ellRunsL;
        double total = 0;
        for (int i = 0; i < mine.Length; i++)
        {
            total += mine[i].Width;
        }

        ShapedText st = mine.Length > 0 ? mine[0] : _fonts.Shape(string.Empty, in cv, rtl);
        _ellTotalW = total;
        _ellShaped = st;

        // CSS Overflow 4 §4.2 and CSS Text 4 §9.2: the block ellipsis is affected by hanging-punctuation, so a closing bracket or quote at the
        // end of its string (or a stop, with force-end) hangs past the line's end and takes no room.
        _ellHang = 0;
        byte hp = cv.Ext.HangPunct;
        ShapedText edgeRun = mine.Length == 0 ? st : rtl ? mine[0] : mine[^1];
        ReadOnlySpan<GlyphCluster> ecl = edgeRun.Clusters;
        if (hp != 0 && text.Length > 0 && ecl.Length > 0)
        {
            char lastCh = text[^1];
            bool hangs = ((hp & HpLast) != 0 && IsHangClose(lastCh)) || ((hp & HpForceEnd) != 0 && IsHangStop(lastCh));
            if (hangs)
            {
                _ellHang = ecl[rtl ? 0 : ecl.Length - 1].Advance;
            }
        }
    }

    private ShapedText[] ShapeEllipsisRuns(string text, in ComputedValues cv, bool rtl, bool dotsFallback)
    {
        if (dotsFallback)
        {
            ShapedText whole = _fonts.Shape(text, in cv, rtl);
            if (whole.MissingGlyphCount > 0)
            {
                return new[] { _fonts.Shape("...", in cv, rtl) };
            }
        }

        if (text.Length == 0)
        {
            return Array.Empty<ShapedText>();
        }

        var runs = new List<BidiRun>();
        byte[]? levels = null;
        TextAnalysis.GetBidiRuns(text, rtl ? OneFont.TextDirection.RightToLeft : OneFont.TextDirection.LeftToRight, runs, ref levels, out _);
        var order = new int[runs.Count];
        var scratch = new byte[runs.Count];
        TextAnalysis.GetVisualOrder(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(runs), order, scratch);
        var shaped = new ShapedText[runs.Count];
        for (int i = 0; i < order.Length; i++)
        {
            BidiRun br = runs[order[i]];
            shaped[i] = _fonts.Shape(text.AsSpan(br.Start, br.Length), in cv, br.RightToLeft);
        }

        return shaped;
    }

    // Atomic inline-level boxes are laid out before the lines are known; those from element <paramref name="from"/> up to
    // <paramref name="to"/> are visually suppressed (CSS Overflow 4 section 5.3.1) and leave the tree.
    private void DiscardAfterClamp(in InlineLayoutRequest request, int from, int to, double y)
    {
        for (int k = from; k < to; k++)
        {
            ref Elem el = ref _el[k];
            if (el.Kind == EK.Atomic && el.Frag >= 0 && el.Frag != int.MaxValue)
            {
                _out.Discard(_out.Make(el.Frag));
                el.Frag = -1;
            }
            else if (el.Kind == EK.Float && (el.Flags & EF.Abs) == 0 && el.Frag < 0 && _host is not null)
            {
                QueueAbsolutesInSuppressedFloat(in request, _boxes.Make(el.Box), y);
            }
            else if (el.Kind == EK.Float && (el.Flags & EF.Abs) != 0 && _host is not null)
            {
                // An absolutely positioned box is still shown when the inline boxes around it were laid out (they began before the clamp point).
                bool visible = true;
                for (Box b = _boxes.Make(el.Box).Parent; !b.IsNull && b.Index != _container.Index; b = b.Parent)
                {
                    if (b.Kind == BoxKind.Inline && _out.FragmentOf(b).IsNull)
                    {
                        visible = false;
                        break;
                    }
                }

                int cbBox = PositionedInlineAncestor(el.Box);
                int cbFrag = -1;
                if (visible && cbBox >= 0)
                {
                    Fragment cf = _out.FragmentOf(_boxes.Make(cbBox));
                    visible = !cf.IsNull;
                    cbFrag = cf.IsNull ? -1 : cf.Index;
                }

                if (visible)
                {
                    QueueAbs(in request, k, request.ContentLeft, request.ContentTop + y, cbFrag);
                }
            }
        }
    }

    // CSS Overflow 4 section 5.3.1: an absolutely positioned box inside a float after the clamp point is still shown when the float is not its
    // containing block, since it is only suppressed by a suppressed box in its containing block chain.
    private void QueueAbsolutesInSuppressedFloat(in InlineLayoutRequest request, Box root, double y)
    {
        Box b = root.FirstChild;
        int visited = 0;
        double end = request.ContentLeft + _availW;
        while (!b.IsNull && visited++ < 1 << 20)
        {
            bool enter = false;
            if ((b.Flags & BoxTraits.OutOfFlow) != 0 && b.Values.Floating == FloatKind.None)
            {
                if (b.Values.Position is PositionKind.Absolute or PositionKind.Fixed && !BlockLayoutEngine.PositionedBetween(b, root))
                {
                    _host!.QueueAbsolute(b, -1, request.ContentLeft, end, request.ContentTop + y);
                }
            }
            else if (b.Kind is BoxKind.Container or BoxKind.Inline)
            {
                enter = !b.FirstChild.IsNull;
            }

            if (enter)
            {
                b = b.FirstChild;
                continue;
            }

            while (true)
            {
                Box n = b.NextSibling;
                if (!n.IsNull)
                {
                    b = n;
                    break;
                }

                b = b.Parent;
                if (b.IsNull || b.Index == root.Index)
                {
                    return;
                }
            }
        }
    }

    // A <br> whose clear is set puts what follows it below the floats it clears: the line after it starts where no float of that side
    // is left at the line's top (as browsers treat clear on a line break, which CSS 2 section 9.5.2 leaves to block-level boxes).
    private double ClearBreak(in InlineLayoutRequest request, IExclusionSpace ex, double y, ClearKind clear)
    {
        double left = request.BfcLeft, right = request.BfcLeft + _availW;
        for (int guard = 0; guard < MaxLineAttempts; guard++)
        {
            ex.Query(request.BfcTop + y, 0, left, right, out double start, out double end, out double next);
            bool leftBlocked = start > left + Eps, rightBlocked = end < right - Eps;
            bool blocked = clear switch
            {
                ClearKind.Left => leftBlocked,
                ClearKind.Right => rightBlocked,
                _ => leftBlocked || rightBlocked,
            };
            if (!blocked || double.IsPositiveInfinity(next))
            {
                break;
            }

            y = next - request.BfcTop;
        }

        return y;
    }

    // Whether the line [(e0, c0), (e1, c1)) has a soft wrap opportunity between two of its characters (the ones nowrap inhibits do not count).
    private bool HasInteriorOpportunity(int e0, int c0, int e1, int c1)
    {
        bool ink = false;
        for (int e = e0; e < _elN && (e < e1 || (e == e1 && c1 > 0)); e++)
        {
            ref Elem el = ref _el[e];
            switch (el.Kind)
            {
                case EK.Open:
                case EK.Close:
                case EK.Float:
                case EK.Newline:
                    break;
                case EK.Atomic:
                case EK.Tab:
                    if (ink && _opp[el.Start] != OppNone)
                    {
                        return true;
                    }

                    ink = true;
                    break;
                default:
                {
                    if (el.Leader)
                    {
                        ink = true;
                        break;
                    }

                    ReadOnlySpan<GlyphCluster> cls = _shaped[e]!.Clusters;
                    int k = cls.Length;
                    bool rtl = (el.Flags & EF.Rtl) != 0;
                    bool wrap = (el.Flags & EF.Wrap) != 0;
                    int a = e == e0 ? c0 : 0;
                    int b = e == e1 ? c1 : k;
                    for (int i = a; i < b; i++)
                    {
                        int pos = el.Start + cls[rtl ? k - 1 - i : i].TextStart;
                        if (ink && (wrap || _opp[pos] == OppAcross) && _opp[pos] != OppNone)
                        {
                            return true;
                        }

                        if ((_cf[pos] & CfCollapsible) == 0)
                        {
                            ink = true;
                        }
                    }

                    break;
                }
            }
        }

        return false;
    }

    // Whether anything that gives a line height follows (<paramref name="e"/>, <paramref name="c"/>): collapsible white space, boxes
    // that only open and close, and out-of-flow boxes do not.
    // Whether nothing but the edges of inline boxes, collapsible white space and out-of-flow boxes is left and no forced break ends a line
    // there: such a tail makes no line box, so it is not a line the clamp point can fall on (the empty piece of an inline box that a
    // block splits, after the break that ended the last line).
    private bool OnlyBoxEdgesFrom(int e, int c)
    {
        for (int k = e; k < _elN; k++)
        {
            if (_el[k].Kind == EK.Newline)
            {
                return false;
            }
        }

        return !MoreContent(e, c);
    }

    private bool MoreContent(int e, int c)
    {
        for (; e < _elN; e++, c = 0)
        {
            ref Elem el = ref _el[e];
            switch (el.Kind)
            {
                case EK.Open:
                case EK.Close:
                case EK.Float:
                case EK.Newline:
                    break;
                case EK.Atomic:
                case EK.Tab:
                    return true;
                default:
                {
                    if (el.Leader)
                    {
                        return true;
                    }

                    int k = _shaped[e]!.Clusters.Length;
                    for (int i = c; i < k; i++)
                    {
                        if ((ClusterFlags(e, i) & CfCollapsible) == 0)
                        {
                            return true;
                        }
                    }

                    break;
                }
            }
        }

        return false;
    }

    private const int MaxLineAttempts = 1 << 16;
    private bool _quirks;
    private int[] _deferred = new int[8];
    private int _deferredN;

    /// <summary>The innermost positioned inline box between a box and the container, or -1.</summary>
    private int PositionedInlineAncestor(int box)
    {
        for (Box p = _boxes.Make(box).Parent; !p.IsNull && p.Index != _container.Index; p = p.Parent)
        {
            if (p.Kind == BoxKind.Inline && (p.Values.Position != PositionKind.Static || p.Values.WillChangePosition || p.Values.CreatesFilterContainingBlockOnInline))
            {
                return p.Index;
            }
        }

        return -1;
    }

    // An inline box that makes a stacking context without containing positioned boxes (will-change: opacity, say) still needs a fragment
    // when it is empty, so what is painted inside it has the context to be painted in (CSS Will Change 1 section 3).
    private int EffectInlineAncestor(int box)
    {
        for (Box p = _boxes.Make(box).Parent; !p.IsNull && p.Index != _container.Index; p = p.Parent)
        {
            if (p.Kind == BoxKind.Inline && p.Values.CreatesEffectContextOnInline)
            {
                return p.Index;
            }
        }

        return -1;
    }

    private double StrutHeight()
    {
        Box sb = _flOn ? _boxes.Make(_flRoot) : _container;
        ref readonly ComputedValues cv = ref sb.Values;
        FontBox(in cv, sb.Style, out double a, out double d, out double gap, out _);
        return Math.Max(0, LineHeightOf(in cv, a, d, gap));
    }

    /// <summary>
    /// CSS2 §9.5.1 rule 6: floats met on this line go at its top if they fit beside what is on the line, and below it otherwise.
    /// Floats that fit are placed now (the caller scans the line again, since they narrow it); the others wait for the line's height.
    /// </summary>
    /// <returns>True when a float was placed on this line.</returns>
    private double _letterPush;

    // True while the pieces of the last line of the block are built.
    private bool _lineLast;
    private bool _besideFloat; // floats narrow the line being built
    private bool _lastBeforeClamp;

    // CSS Inline 3 section 7.3: the initial letter is aligned to the first line as it really is. Ruby annotations over the first line hang
    // above it past its half-leading by g, and the letter's cap line goes down by what the raise does not already cover; when the
    // overhang covers the whole raise, the line needs no push. (Measured against the css-inline initial-letter ruby references.)
    // Returns how far the line moved.
    private double FitInitialLetterToFirstLine(IFloatMover mover, in ComputedValues cv, double baseline)
    {
        // How far the line's baseline lies below where an empty line's strut would put it: what ruby annotations over the line (or any
        // other tall box) added above the strut's half-leading.
        ref BM rootBm = ref _bm[BmOf(_container.Index)];
        double g = baseline - (rootBm.A + rootBm.HL);

        if (!(g > Eps))
        {
            return 0;
        }

        double shift = cv.Ext.InitialLetterShift;
        double dLine = -Math.Min(g, shift);
        double dLetter = Math.Max(0, g - shift);
        for (int ch = _out.LastChildOf(_parent.Index); ch >= 0; ch = _out.PreviousSiblingOf(ch))
        {
            if (_out.KindOf(ch) == (byte)FragmentKind.Line)
            {
                Rect r = _out.BorderBoxOf(ch);
                _out.SetBorderBox(_out.Make(ch), new Rect(r.X, r.Y + dLine, r.Width, r.Height));
                break;
            }
        }

        for (int k = 0; k < _elN; k++)
        {
            ref Elem el = ref _el[k];
            if (el.Kind == EK.Float && el.Frag >= 0 && el.Frag != int.MaxValue && (el.Flags & EF.Abs) == 0 && _boxes.Make(el.Box).Values.Ext.InitialLetterSize >= 1)
            {
                mover.MoveFloat(el.Frag, dLetter, dLine);

                break;
            }
        }

        return dLine;
    }

    private bool PlaceLineFloats(in InlineLayoutRequest request, IExclusionSpace ex, int e0, int c0, int e1, int c1, double avail, double top)
    {
        _deferredN = 0;
        bool placed = false;
        for (int k = e0; k < _elN && (k < e1 || (k == e1 && c1 > 0)); k++)
        {
            ref Elem el = ref _el[k];
            if (el.Kind != EK.Float || el.Frag >= 0 || (el.Flags & EF.Abs) != 0)
            {
                continue;
            }

            double fw = 0;
            if (_host is not null)
            {
                _host.GetAtomicContribution(_boxes.Make(el.Box), out double min, out double max);
                fw = Math.Min(Math.Max(min, _availW), max); // shrink-to-fit, CSS2 §10.3.5
            }

            // CSS2 §9.5.1 rule 5: a float is no higher than any earlier float, so once one has gone below the line every later one on it does too.
            if (_deferredN == 0 && (el.W2 <= Eps || el.W2 + fw <= avail + Eps))
            {
                Box fb = _boxes.Make(el.Box);
                Fragment f = ex.PlaceFloat(in request, _parent, fb, request.BfcTop + top, out Rect margin);
                el.Frag = f.IsNull ? int.MaxValue : f.Index;
                placed = true;
                if (!f.IsNull && fb.Values.Ext.InitialLetterSize >= 1 && margin.Y > request.BfcTop + top + Eps)
                {
                    // An initial letter that had to go below an earlier letter takes the first line down with it.
                    _letterPush = margin.Y - (request.BfcTop + top);
                }
                // CSS2 §9.5.1 rule 6: the next float on this line must fit beside this one as well as beside the content.
                avail -= fw;
            }
            else
            {
                if (_deferredN == _deferred.Length)
                {
                    Array.Resize(ref _deferred, _deferredN * 2);
                }

                _deferred[_deferredN++] = k;
            }
        }

        return placed;
    }

    /// <summary>
    /// Hands an absolutely positioned box in the content to the block layout. Its static position (CSS2 §10.3.7, §10.6.4) is where the
    /// box would have been as an inline-level box: at the inline position reached on the line, at the top of the line box.
    /// </summary>
    private void QueueAbs(in InlineLayoutRequest request, int elem, double x, double lineTop, int containingFrag, bool inkBefore = false, bool inLeftToRightRun = false, double dx = 0, double dy = 0, double lineW = double.NaN)
    {
        Box b = _boxes.Make(_el[elem].Box);
        double end = request.ContentLeft + _availW;
        bool rtl = _container.Values.Direction == DirectionKind.Rtl;
        if (!inkBefore && b.Values.DisplayWasInlineLevel && !double.IsNaN(lineW))
        {
            // First on a line with content: it sits where that content starts, as text-indent and text-align place it, measured from the
            // container's start edge and not from the floats beside the line.
            x += rtl ? end - (_lineX + lineW) : request.ContentLeft - _lineX;
            _host!.QueueAbsolute(b, containingFrag, (rtl ? request.ContentLeft : x) + dx, (rtl ? x : end) + dx, lineTop + dy);
            return;
        }

        if (!inkBefore || !b.Values.DisplayWasInlineLevel)
        {
            // Nothing but out-of-flow boxes before it on the line: the box sits at the container's start edge, not after the floats.
            // A box that was block-level (CSS2 §9.7: its hypothetical box is a block) starts at the start edge whatever precedes it:
            // the text before it forms its own line and the block begins on the next one (§10.3.7).
            _host!.QueueAbsolute(b, containingFrag, request.ContentLeft + dx, end + dx, (inkBefore && !b.Values.DisplayWasInlineLevel ? lineTop + _lineH : lineTop) + dy);
            return;
        }

        if (rtl && inLeftToRightRun)
        {
            // In a right-to-left container, a box inside a left-to-right run of the line (Latin text, say) sits left to right: its left edge is
            // at the point reached on the line, as the surrounding text's would be.
            _host!.QueueAbsolute(b, containingFrag, x + dx, end + dx, lineTop + dy, true);
            return;
        }

        _host!.QueueAbsolute(b, containingFrag, (rtl ? request.ContentLeft : x) + dx, (rtl ? x : end) + dx, lineTop + dy);
    }

    private void PlaceDeferredFloats(in InlineLayoutRequest request, IExclusionSpace ex, double lineBottom)
    {
        for (int i = 0; i < _deferredN; i++)
        {
            ref Elem el = ref _el[_deferred[i]];
            if (el.Frag >= 0)
            {
                continue;
            }

            Fragment f = ex.PlaceFloat(in request, _parent, _boxes.Make(el.Box), request.BfcTop + lineBottom, out _);
            el.Frag = f.IsNull ? int.MaxValue : f.Index;
        }

        _deferredN = 0;
    }

    private double TextWidth(int e, int ca, int cb, out int seps)
    {
        ref Elem el = ref _el[e];
        ReadOnlySpan<GlyphCluster> cls = _shaped[e]!.Clusters;
        int k = cls.Length;
        bool rtl = (el.Flags & EF.Rtl) != 0;
        double w = 0;
        seps = 0;
        bool between = MayJustify();
        TextJustifyKind justify = V(el.Box).TextJustify;
        for (int i = ca; i < cb; i++)
        {
            GlyphCluster cl = cls[rtl ? k - 1 - i : i];
            byte fl = _cf[el.Start + cl.TextStart];
            w += ClusterAdvance(in el, in cl, fl);
            if (i == ca)
            {
                w += LineStartKern(e, i); // a piece that starts inside its element starts its line
            }

            if (Expands(in el, in cl, justify, between))
            {
                seps++;
            }
        }

        return w;
    }

    private bool OnlyBidiControls(int e, int a, int b)
    {
        ref Elem el = ref _el[e];
        ReadOnlySpan<GlyphCluster> cls = _shaped[e]!.Clusters;
        int k = cls.Length;
        for (int i = a; i < b; i++)
        {
            if (!IsBidiControl(_t[el.Start + cls[(el.Flags & EF.Rtl) != 0 ? k - 1 - i : i].TextStart]))
            {
                return false;
            }
        }

        return true;
    }

    private char ClusterChar(int e, int i)
    {
        ref Elem el = ref _el[e];
        ReadOnlySpan<GlyphCluster> cls = _shaped[e]!.Clusters;
        int k = cls.Length;
        return _t[el.Start + cls[(el.Flags & EF.Rtl) != 0 ? k - 1 - i : i].TextStart];
    }

    private byte ClusterFlags(int e, int i)
    {
        ref Elem el = ref _el[e];
        ReadOnlySpan<GlyphCluster> cls = _shaped[e]!.Clusters;
        int k = cls.Length;
        return _cf[el.Start + cls[(el.Flags & EF.Rtl) != 0 ? k - 1 - i : i].TextStart];
    }

    private void AddPiece(PK kind, int e, int ca, int cb, double w, int owner, byte level)
    {
        if (_pn == _pc.Length)
        {
            Array.Resize(ref _pc, _pc.Length * 2);
        }

        ref Piece p = ref _pc[_pn++];
        p = default;
        p.Kind = kind;
        p.Elem = e;
        p.Ca = ca;
        p.Cb = cb;
        p.W = w;
        p.Owner = owner;
        p.Level = level;
    }

    /// <summary>
    /// Turns the elements of one line, [(<paramref name="e0"/>, <paramref name="c0"/>), (<paramref name="e1"/>, <paramref name="c1"/>)), into
    /// pieces in logical order: leading collapsible spaces are skipped and trailing ones removed (CSS Text 3 §4.1.2).
    /// </summary>
    /// <returns>True when the line has anything that gives it height.</returns>
    private bool BuildPieces(int e0, int c0, int e1, int c1, bool hyphen, double indent)
    {
        _pn = 0;
        _lineLast = e1 >= _elN || _lastBeforeClamp;
        _lineFirst = e0 == 0 && c0 == 0;
        _lineParaEnd = e1 >= _elN;
        bool ink = false;
        double x = indent;
        double tabBase = 0;
        int tabBox = -1;
        for (int e = e0; e < _elN && (e < e1 || (e == e1 && c1 > 0)); e++)
        {
            ref Elem el = ref _el[e];
            switch (el.Kind)
            {
                case EK.Open:
                    AddPiece(PK.Open, e, 0, 0, el.W, el.Owner, el.Level);
                    x += el.W;
                    if (el.OutMarker)
                    {
                        tabBase = x;
                        tabBox = el.Box;
                    }

                    break;
                case EK.Close:
                    AddPiece(PK.Close, e, 0, 0, el.W, el.Owner, el.Level);
                    x += el.W;
                    if (el.Box == tabBox)
                    {
                        tabBase = 0;
                    }

                    break;
                case EK.Atomic:
                    AddPiece(PK.Atomic, e, 0, 0, el.W, el.Owner, el.Level);
                    _pc[_pn - 1].Seps = V(el.Box).TextJustify == TextJustifyKind.InterCharacter && MayJustify() ? 1 : 0;
                    x += el.W;
                    ink = true;
                    break;
                case EK.Float:
                    if ((el.Flags & EF.Abs) != 0)
                    {
                        // With nothing before it on the line it is at the paragraph's start, whatever the direction of the text after it.
                        AddPiece(PK.Abs, e, 0, 0, 0, el.Owner, ink ? el.Level : (byte)_paraLevel);
                        _pc[_pn - 1].InkBefore = ink;
                    }

                    break;
                case EK.Tab:
                {
                    double tw = TabAdvance(in el, x - tabBase);
                    AddPiece(PK.Tab, e, 0, 0, tw, el.Owner, el.Level);
                    x += tw;
                    ink = true;
                    break;
                }

                case EK.Newline:
                    // A <br> and a preserved segment break both end the line; either one on a line of its own leaves an empty line
                    // as tall as the strut (CSS Text 3 §4.1.3), so both count as content. Only <br> has a box to emit.
                    AddPiece(PK.Br, e, 0, 0, 0, el.Owner, el.Level);
                    ink = true;
                    break;
                default:
                {
                    if (el.Leader)
                    {
                        AddPiece(PK.Leader, e, 0, 0, 0, el.Owner, el.Level);
                        ink = true;
                        break;
                    }

                    int k = _shaped[e]!.Clusters.Length;
                    int cs = e == e0 ? c0 : 0;
                    int ce = e == e1 ? c1 : k;
                    if (!ink)
                    {
                        while (cs < ce && (ClusterFlags(e, cs) & CfCollapsible) != 0)
                        {
                            cs++;
                        }
                    }

                    if (cs >= ce)
                    {
                        break;
                    }

                    double tw = TextWidth(e, cs, ce, out int seps);
                    AddPiece(PK.Text, e, cs, ce, tw, el.Owner, el.Level);
                    _pc[_pn - 1].Seps = seps;
                    // The isolate and embedding controls an element brings into the paragraph (a ruby, unicode-bidi: isolate) are no
                    // content: a line holding only them is as empty as one holding an empty inline box.
                    ink |= !OnlyBidiControls(e, cs, ce);
                    x += tw;
                    break;
                }
            }
        }

        if (hyphen)
        {
            for (int j = _pn - 1; j >= 0; j--)
            {
                if (_pc[j].Kind == PK.Text)
                {
                    ref Elem pe = ref _el[_pc[j].Elem];
                    ReadOnlySpan<GlyphCluster> hc = _shaped[_pc[j].Elem]!.Clusters;
                    GlyphCluster last = hc[(pe.Flags & EF.Rtl) != 0 ? hc.Length - _pc[j].Cb : _pc[j].Cb - 1];
                    int lastPos = pe.Start + last.TextStart + Math.Max(1, last.TextLength) - 1;
                    int hyBox = HyphenBox(lastPos, pe.Box);
                    AddPiece(PK.Hyphen, _pc[j].Elem, 0, 0, HyphenWidth(in pe, hyBox), pe.Owner, pe.Level);
                    _pc[_pn - 1].HyBox1 = hyBox + 1;
                    // Ca of a hyphen piece is the source offset of the soft hyphen, right after the last character before the break. When the soft
                    // hyphen opens the next text node, the character before it belongs to another node: the offset is then counted in the soft
                    // hyphen's own text, so the hyphen's text range stays inside the text of the box it is drawn for.
                    _pc[_pn - 1].Ca = hyBox != pe.Box && _shySrc.TryGetValue(lastPos, out int shySrc) ? shySrc : _src[lastPos] + 1;
                    break;
                }
            }
        }

        // Trailing collapsible spaces are removed, also those before the end edges of inline boxes (§4.1.2).
        bool wordBreak = false;
        int t = _pn - 1;
        while (t >= 0)
        {
            ref Piece p = ref _pc[t];
            // A forced break ends the line, so the spaces before it are trailing too (CSS Text 3 §4.1.3: spaces at the end of a line are removed).
            // An inline box that starts here with no border, padding or margin and holds nothing visible (a wbr) does not make the spaces before it count.
            if (p.Kind is PK.Close or PK.Abs or PK.Br || (p.Kind == PK.Open && p.W == 0))
            {
                t--;
                continue;
            }

            if (p.Kind == PK.Tab && _ellW > 0)
            {
                // CSS Overflow 4 §4.2: the block overflow ellipsis goes where hanging preserved white space would be, so a preserved tab at the end
                // of the line is removed before it, whether or not the line can wrap.
                p.Kind = PK.Dead;
                p.W = 0;
                t--;
                continue;
            }

            if (p.Kind == PK.Text)
            {
                // A wbr produces no visible content, so the collapsible spaces before it are still at the end of the line.
                // CSS Overflow 4 section 4.2: a block overflow ellipsis is placed where hanging preserved spaces would have been, and those
                // spaces are removed before it.
                byte removable = _ellW > 0 && V(_el[p.Elem].Box).TextWrapMode == TextWrapModeKind.Wrap ? (byte)(CfCollapsible | CfWbr | CfPreserved) : (byte)(CfCollapsible | CfWbr);
                // CSS Text 3 section 4.1.3 phase II: a trailing U+1680 OGHAM SPACE MARK is removed along with the collapsible spaces.
                bool collapsing = V(_el[p.Elem].Box).WhiteSpaceCollapse == WhiteSpaceCollapseKind.Collapse;
                while (p.Cb > p.Ca && (((ClusterFlags(p.Elem, p.Cb - 1) & removable) != 0 && (ClusterFlags(p.Elem, p.Cb - 1) & CfBreakSpace) == 0) || (collapsing && ClusterChar(p.Elem, p.Cb - 1) == '\u1680' && (_container.Flags & BoxTraits.RubyPart) == 0)))
                {
                    wordBreak |= (ClusterFlags(p.Elem, p.Cb - 1) & CfWbr) != 0;
                    p.Cb--;
                }

                if (p.Cb == p.Ca)
                {
                    p.Kind = PK.Dead;
                    p.W = 0;
                    t--;
                    continue;
                }

                p.W = TextWidth(p.Elem, p.Ca, p.Cb, out p.Seps);
                ref Elem le = ref _el[p.Elem];
                // The space text-autospace adds after a character is not part of a line that ends there.
                double autoTrim = AutoAfter(in le, in _shaped[p.Elem]!.Clusters[(le.Flags & EF.Rtl) != 0 ? _shaped[p.Elem]!.Clusters.Length - p.Cb : p.Cb - 1]);
                if (autoTrim > 0)
                {
                    p.W -= autoTrim;
                    p.LsTrim = autoTrim;
                }
            }

            break;
        }

        if (_ellW > 0 && _ellShaped is not null)
        {
            // The block overflow ellipsis ends the line, as an isolate at the paragraph's own level (CSS Overflow 4 section 4.2).
            // With unicode-bidi: plaintext the paragraph is the one the line's last text belongs to, so it sets the ellipsis's level.
            byte ellLevel = (byte)_paraLevel;
            if (_container.Values.UnicodeBidi == UnicodeBidiKind.Plaintext)
            {
                for (int j = _pn - 1; j >= 0; j--)
                {
                    if (_pc[j].Kind != PK.Text)
                    {
                        continue;
                    }

                    ref Elem pe = ref _el[_pc[j].Elem];
                    ReadOnlySpan<GlyphCluster> pcl = _shaped[_pc[j].Elem]!.Clusters;
                    int ci = (pe.Flags & EF.Rtl) != 0 ? pcl.Length - _pc[j].Cb : _pc[j].Cb - 1;
                    int pos = ci >= 0 && ci < pcl.Length ? pe.Start + pcl[ci].TextStart : -1;
                    if (pos >= 0 && pos < _n && pos < _paraRtl.Length)
                    {
                        ellLevel = (byte)(_paraRtl[pos] ? 1 : 0);
                    }

                    break;
                }
            }

            AddPiece(PK.Ellipsis, 0, 0, 0, _ellW, _container.Index, ellLevel);
        }

        // HTML rendering: a wbr is a zero width space in the text, so a line holding nothing else still exists, as browsers make it.
        bool content = wordBreak;
        int m = 0;
        for (int j = 0; j < _pn; j++)
        {
            if (_pc[j].Kind == PK.Dead)
            {
                continue;
            }

            if (m != j)
            {
                _pc[m] = _pc[j];
            }

            PK kind = _pc[m].Kind;
            if (kind is PK.Text or PK.Atomic or PK.Tab or PK.Br or PK.Hyphen or PK.Leader or PK.Ellipsis || (kind is PK.Open or PK.Close && (_pc[m].W > 0 || HasEdgeSet(_el[_pc[m].Elem]))))
            {
                content = true;
            }

            m++;
        }

        _pn = m;
        return content;
    }

    // CSS Inline 3 section 2.2: a margin, border or padding that is not zero keeps a line from being a phantom even where they add up to
    // nothing (a border drawn back over itself by a negative margin). Only the edge this piece of the box carries counts.
    private bool HasEdgeSet(in Elem el)
    {
        if ((el.Flags & EF.NoEdge) != 0)
        {
            return false;
        }

        ref readonly ComputedValues v = ref V(el.Box);
        bool left = (el.Kind == EK.Open) == (v.Direction == DirectionKind.Ltr);
        Length margin = left ? v.MarginLeft : v.MarginRight, padding = left ? v.PaddingLeft : v.PaddingRight;
        return !(margin.Kind == LengthKind.Px && margin.Value == 0) || !(padding.Kind == LengthKind.Px && padding.Value == 0)
            || (left ? v.BorderLeftWidth : v.BorderRightWidth) != 0;
    }
}
