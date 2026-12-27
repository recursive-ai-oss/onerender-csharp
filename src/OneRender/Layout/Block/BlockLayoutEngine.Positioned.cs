using OneRender.Forms;
using OneRender.Style;
using OneRender.Text;
using OneRender.Tree;

namespace OneRender.Layout;

public sealed partial class BlockLayoutEngine
{
    private struct AbsEntry
    {
        public int Box;
        public int Parent; // fragment the box is a child of (its parent box's fragment)
        public int Frag; // the placeholder fragment, created in tree order so paint order sees the box where it sits in the document
        public int Cb; // containing block fragment, -1 for the initial containing block
        public int CbBoxPlus1; // a positioned inline box (box index + 1) whose fragment becomes the containing block once the line has made it; 0 for none
        public bool Fixed;
        public int Tf; // the transformed ancestor that holds fixed boxes inside this one, -1 for none
        public bool Resolved; // placed early because a later box anchors to something inside it
        public bool ParentRtl;
        public double StaticStart; // parent-relative border-box coordinates of the hypothetical box's margin edges
        public double StaticEnd;
        public double StaticTop;
        public bool StaticBottom; // the static position is the bottom edge: a flow whose inline axis runs up the page starts there
        public byte StaticAlign; // 0 start edge, 1 left, 2 center, 3 right: an inline-level box in a block container follows text-align

        // Set for a child of a flex container (Flexbox §4.1): the container's content box and where in it the box sits when its insets are auto.
        public bool HasArea;
        public double AreaX;
        public double AreaY;
        public double AreaW;
        public double AreaH;
        public double FracX;
        public double FracY;
        // Box Alignment 3 section 4.4: whether alignment on a physical axis is safe, and whether the start edge it falls back to is the far one.
        public bool SafeX;
        public bool SafeY;
        public bool StartRight;
        public bool StartBottom;

        // CSS Align 3 §9.2 (and Position 3 §4): the static-position rectangle of a child of a block container is its content box; set by QueueAbsolute,
        // the height is read from the finished parent fragment when the box is resolved.
        public bool BlockAreaX;
        public bool BlockAreaY;

        // Grid 2 §10: the grid area that is the containing block, relative to the padding box (NaN: the padding edge).
        public bool HasGridArea;
        public bool StaticInArea; // grid placement on both axes: the static position is that of a sole item in the grid area
        public double GridAreaL;
        public double GridAreaT;
        public double GridAreaR;
        public double GridAreaB;
    }

    private const int MaxAbsolute = 1 << 22;

    private AbsEntry[] _abs = new AbsEntry[16];
    private int _absCount;
    private int _absPre = -1;
    private bool _absForce;
    private double _absW;
    private double _absMl;
    private double _absMr;
    private double _absH;
    private bool _absLimits; // the used min-height and max-height below are those of the position option in force, not the box's own style
    private double _absMinH;
    private double _absMaxH;
    private int _vpSource = -1;
    private double _icbW;
    private double _icbH;
    private double[] _ox = new double[64];
    private double[] _oy = new double[64];
    private int[] _cbOf = new int[64];
    private byte[] _dirty = new byte[64];
    private int[] _stamp = new int[64];
    private int _stampNo;
    private int[] _walk = new int[64];
    private int[] _post = new int[64];

    private void BeginPositioning(BoxTree boxes, in LayoutInput input)
    {
        _absCount = 0;
        _movedByColumns.Clear();
        _absPre = -1;
        _absForce = false;
        ViewportOverflow.Resolve(boxes, out _, out _, out _vpSource);
        // The box whose overflow went to the viewport has no bars of its own, whatever it had while the overflow was still its own.
        if (_vpSource > 0)
        {
            boxes.SetBars(_vpSource, 0);
        }

        _icbW = input.AvailableWidth;
        _icbH = input.AvailableHeight;
        _quirks = boxes.Styled.SourceDocument?.Mode == RecursiveAI.OneHtml.QuirksMode.Quirks;
        BeginAnchors(boxes.Count);
    }

    private Fragment NewFragment(int preCreated, in Frame parent, Box c, Rect borderBox)
    {
        if (preCreated >= 0)
        {
            var f = new Fragment(_out, preCreated);
            _out.SetBorderBox(f, borderBox);
            return f;
        }

        return _out.AddBox(FragmentAt(in parent), c, borderBox);
    }

    private static double InsetPx(Length l, double basis) =>
        l.Kind is LengthKind.Px or LengthKind.Percent or LengthKind.Calc ? l.Resolve(basis) : double.NaN;

    /// <summary>
    /// CSS2 §9.4.3: the shift of a relatively positioned box. With both insets given, <c>left</c> wins over <c>right</c> in
    /// left-to-right containers and <c>top</c> over <c>bottom</c> always; one given inset moves the box by it, and the other
    /// one moves it the opposite way. Percentages of <c>top</c>/<c>bottom</c> against a height that depends on content are <c>auto</c>.
    /// </summary>
    internal static void RelativeOffset(in ComputedValues v, double cbWidth, double cbHeight, bool rtl, out double dx, out double dy, double ownBorderWidth = 0)
    {
        dx = dy = 0;
        if (v.Control == ControlKind.RangeThumb || v.ThumbFraction != 0)
        {
            // CSS Forms 1 §4.2 (range slider): the thumb sits where the value is along the track, so it moves by its share of the room
            // the track's content box leaves beside it. The margins stay where they are (measured from Chrome's rendering).
            // In a right-to-left track a box narrower than the track starts at the right edge, so it is moved back from there.
            double room = cbWidth - ownBorderWidth;
            dx = (v.ThumbFraction * room) - (rtl ? room : 0);
            return;
        }

        if (v.Position != PositionKind.Relative)
        {
            return;
        }

        double l = InsetPx(v.Left, cbWidth), r = InsetPx(v.Right, cbWidth);
        if (double.IsNaN(l))
        {
            dx = double.IsNaN(r) ? 0 : -r;
        }
        else if (double.IsNaN(r))
        {
            dx = l;
        }
        else
        {
            dx = rtl ? -r : l;
        }

        double t = InsetPx(v.Top, cbHeight), b = InsetPx(v.Bottom, cbHeight);
        if (double.IsNaN(t))
        {
            dy = double.IsNaN(b) ? 0 : -b;
        }
        else
        {
            dy = t;
        }
    }

    // ---- queueing ----

    /// <summary>
    /// An absolutely positioned child met while placing the in-flow children of frame <paramref name="pi"/>: its static position
    /// is where it would have been in the flow (CSS2 §10.6.4: the top margin edge of the hypothetical box, after the margins
    /// that precede it). Its containing block is not known until that block's size is, so the box waits in a queue.
    /// </summary>
    private void QueueAbsolute(int pi, Box c)
    {
        ref Frame f = ref _frames[pi];
        if (f.Box < 0 || _absCount >= MaxAbsolute)
        {
            return;
        }

        bool pending = (f.Flags & FrameFlags.TopPending) != 0;
        double top = f.ContentTop + (pending ? 0 : f.Cursor + _pos + _neg);
        Enqueue(in f, c, f.ContentLeft, f.ContentLeft + f.ContentWidth, top);
        if (!c.Values.DisplayWasInlineLevel && (f.Flags & FrameFlags.Flex) == 0 && _boxes.Make(f.Box).Context is FormattingContext.Block or FormattingContext.FlowRoot)
        {
            ref AbsEntry be = ref _abs[_absCount - 1];
            ref readonly ComputedValues bv = ref _boxes.Make(f.Box).Values;
            ref readonly ComputedValues kv = ref c.Values;
            AlignKind ja = kv.JustifySelf == AlignKind.Auto ? bv.JustifyItems : kv.JustifySelf;
            AlignKind aa = kv.AlignSelf == AlignKind.Auto ? AlignKind.Normal : kv.AlignSelf; // align-items does not apply to a block container
            bool brtl = bv.Direction == DirectionKind.Rtl;
            be.FracX = SelfFraction(ja, in kv, kv.Frame, brtl, inlineAxis: true);
            be.FracY = SelfFraction(aa, in kv, kv.Frame, false, inlineAxis: false);
            // The start edge is where the box sits anyway; only a different alignment needs the content box.
            be.BlockAreaX = be.FracX != (brtl ? 1 : 0);
            be.BlockAreaY = be.FracY != 0;
            be.AreaX = f.ContentLeft;
            be.AreaY = f.ContentTop;
            be.AreaW = f.ContentWidth;
        }

        if (c.Values.DisplayWasInlineLevel && (f.Flags & (FrameFlags.Flex)) == 0)
        {
            // CSS Position 3 §4: the static position of a box that was inline-level is where it would sit on a line of this container,
            // so it is aligned by text-align inside the container's content box (floats do not narrow it).
            ref readonly ComputedValues pv = ref _boxes.Make(f.Box).Values;
            bool rtl = pv.Direction == DirectionKind.Rtl;
            ref AbsEntry ae = ref _abs[_absCount - 1];
            ae.StaticAlign = pv.TextAlign switch
            {
                TextAlignKind.Left => (byte)1,
                TextAlignKind.Right => (byte)3,
                TextAlignKind.Center => (byte)2,
                TextAlignKind.End => rtl ? (byte)1 : (byte)3,
                _ => rtl ? (byte)3 : (byte)1,
            };
            if (_bsp > 0)
            {
                // CSS2 §9.4.2: the line the box would sit on is shortened by the floats beside it, so the range text-align works in is
                // what they leave at that height.
                double by = f.BfcTop + (top - f.ContentTop);
                ((IExclusionSpace)this).Query(by, 0, f.BfcLeft, f.BfcLeft + f.ContentWidth, out double rs, out double re, out _);
                if (re > rs)
                {
                    // A line the floats leave no room on would drop below them; that move is not made here, so the full width stands.
                    ae.StaticStart = f.ContentLeft + (rs - f.BfcLeft);
                    ae.StaticEnd = f.ContentLeft + (re - f.BfcLeft);
                }
            }

            // CSS Text 3 §7.2: that line's indent. The reference browser aligns the empty line's point first and then moves it by the whole
            // indent, so both ends of the range move.
            Length l = pv.TextIndent;
            if (l.Kind is LengthKind.Px or LengthKind.Percent or LengthKind.Calc)
            {
                double indent = InlineWorker.IndentFor(in pv, true, false, l.Resolve(f.ContentWidth)) * (rtl ? -1 : 1);
                ae.StaticStart += indent;
                ae.StaticEnd += indent;
            }
        }
    }

    /// <summary>
    /// Absolutely positioned boxes inside the inline content of a block container. Until the inline layout reports where it met
    /// them, their static position is the start of the container's content box. This is the seam for it: an inline layout that
    /// knows the position of the hypothetical box can call the same queue with that position instead.
    /// </summary>
    private void QueueInlineAbsolutes(int ni)
    {
        Box root = _boxes.Make(_frames[ni].Box);
        Box b = root.FirstChild;
        while (!b.IsNull)
        {
            if ((b.Flags & BoxTraits.OutOfFlow) != 0 && b.Values.Position is PositionKind.Absolute or PositionKind.Fixed)
            {
                ref Frame f = ref _frames[ni];
                if (_absCount < MaxAbsolute)
                {
                    Enqueue(in f, b, f.ContentLeft, f.ContentLeft + f.ContentWidth, f.ContentTop);
                }
            }
            else if (b.Kind == BoxKind.Inline && !b.FirstChild.IsNull)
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
                    b = default;
                    break;
                }
            }
        }
    }

    /// <inheritdoc />
    int IAtomicInlineHost.AbsoluteCount => _absCount;

    /// <inheritdoc />
    void IAtomicInlineHost.SetAbsoluteContainingBox(int from, int box, int innerFragment)
    {
        for (int e = Math.Max(0, from); e < _absCount; e++)
        {
            if (!_abs[e].Fixed && _abs[e].Cb < innerFragment)
            {
                _abs[e].CbBoxPlus1 = box + 1;
            }
        }
    }

    // CSS2 §10.1 item 4: a box inside an atomic inline that sits in a positioned inline box is contained by that inline box; the box's
    // fragment exists once the line holding it has been emitted, which is before any containing block that could resolve the entry closes.
    private void RetargetToInlineBox(int e)
    {
        int box = _abs[e].CbBoxPlus1 - 1;
        if (box < 0)
        {
            return;
        }

        Fragment cf = _out.FragmentOf(_boxes.Make(box));
        if (!cf.IsNull)
        {
            _abs[e].Cb = cf.Index;
            _abs[e].CbBoxPlus1 = 0;
        }
    }

    private void EnqueueRoot(Box root)
    {
        Fragment placeholder = _out.AddBox(default, root, default);
        bool fixedBox = root.Values.Position == PositionKind.Fixed;
        _abs[_absCount++] = new AbsEntry
        {
            Box = root.Index,
            Parent = -1,
            Frag = placeholder.Index,
            Cb = -1,
            Tf = -1,
            Fixed = fixedBox,
            StaticEnd = _icbW,
        };
    }

    private void Enqueue(in Frame f, Box c, double staticStart, double staticEnd, double staticTop)
    {
        Fragment placeholder = _out.AddBox(new Fragment(_out, f.Frag), c, default);
        if (_absCount == _abs.Length)
        {
            Array.Resize(ref _abs, _abs.Length * 2);
        }

        // Transforms 1 §2: a transformed ancestor is the containing block of fixed boxes too, so they scroll with it.
        // CSS Position 4, top layer: nothing above an element in it is its containing block.
        bool topLayer = c.Values.TopLayerOrder > 0;
        bool fixedBox = c.Values.Position == PositionKind.Fixed && (f.TfFrag < 0 || topLayer);
        _abs[_absCount++] = new AbsEntry
        {
            Box = c.Index,
            Parent = f.Frag,
            Frag = placeholder.Index,
            Cb = fixedBox || topLayer ? -1 : (c.Values.Position == PositionKind.Fixed ? f.TfFrag : f.CbFrag),
            Fixed = fixedBox,
            Tf = topLayer ? -1 : f.TfFrag,
            CbBoxPlus1 = fixedBox || topLayer || c.Values.Position == PositionKind.Fixed ? 0 : f.CbInlinePlus1,
            ParentRtl = (f.Flags & FrameFlags.Rtl) != 0,
            StaticStart = staticStart,
            StaticEnd = staticEnd,
            StaticTop = staticTop,
        };
    }

    // ---- resolving ----

    private void EnsureOrigins(int count)
    {
        if (_ox.Length >= count)
        {
            return;
        }

        int size = Math.Max(count, _ox.Length * 2);
        Array.Resize(ref _ox, size);
        Array.Resize(ref _oy, size);
        Array.Resize(ref _cbOf, size);
        Array.Resize(ref _dirty, size);
        Array.Resize(ref _stamp, size);
    }

    /// <summary>
    /// Document-space origins of the fragments [from, to). A parent usually has a lower index than its children, but not always:
    /// inline layout moves an atomic inline's fragment under the line it lands on (<see cref="FragmentTree.Reparent"/>), and that
    /// line is created after it. So a fragment whose parent is not done yet waits for it: the chain up to the first finished
    /// ancestor is walked and filled from the top down, each fragment once.
    /// </summary>
    private void FillOrigins(int from, int to)
    {
        _stampNo++;
        for (int i = from; i < to; i++)
        {
            _cbOf[i] = -1;
            _dirty[i] = 0;
        }

        for (int i = from; i < to; i++)
        {
            if (_stamp[i] == _stampNo)
            {
                continue;
            }

            int n = 0;
            for (int j = i; j >= from && j < to && _stamp[j] != _stampNo; j = _out.ParentOf(j))
            {
                if (n == _walk.Length)
                {
                    Array.Resize(ref _walk, n * 2);
                }

                _walk[n++] = j;
            }

            for (int k = n - 1; k >= 0; k--)
            {
                int f = _walk[k];
                Rect r = _out.BorderBoxOf(f);
                int p = _out.ParentOf(f);
                // A box laid out alone starts at the place it has in the page (zero in a layout of the page), so every sum below is the page's.
                _ox[f] = (p < 0 ? _seedX : _ox[p]) + r.X;
                _oy[f] = (p < 0 ? _seedY : _oy[p]) + r.Y;
                _stamp[f] = _stampNo;
            }
        }
    }

    /// <summary>
    /// Lays out the queued absolutely positioned boxes once everything they can be positioned against is final (CSS2 §10.1,
    /// CSS Position 3 §2). Boxes found while laying out a queued box join the end of the queue, so a box is always resolved
    /// after the box that contains it. Positions are computed from document-space origins kept in a column, so each box costs
    /// O(1) however deep its containing block is.
    /// </summary>
    private void ResolveAbsolutes()
    {
        if ((_absCount == 0 && _copiedOverflowCount == 0) || _out.Count == 0)
        {
            return;
        }

        int n = _out.Count;
        EnsureOrigins(n);
        FillOrigins(0, n);
        if (double.IsNaN(_icbH))
        {
            _icbH = _out.BorderBoxOf(0).Height;
        }

        for (int e = 0; e < _absCount; e++)
        {
            if ((e & 63) == 0)
            {
                _token.ThrowIfCancellationRequested();
            }

            _pendFrom = 0;
            _pendFirst = int.MinValue;
            _pendIcb = true;
            ResolveOne(e);
        }

        ApplyCopiedOverflow(0);
        PropagateAbsoluteOverflow();
    }

    /// <summary>
    /// Places the absolutely positioned boxes a flow root's content queued whose containing block is inside that content, while the content
    /// is still in its own frame. The others stay queued for the outer run.
    /// </summary>
    private void ResolveAbsolutesFrom(int from, int firstFragment, bool includeIcb)
    {
        if ((_absCount <= from && _copiedOverflowCount == 0) || _out.Count == 0)
        {
            return;
        }

        int n = _out.Count;
        EnsureOrigins(n);
        FillOrigins(0, n);
        bool any = false;
        for (int e = from; e < _absCount; e++)
        {
            RetargetToInlineBox(e);
            if (_abs[e].Cb >= firstFragment || (includeIcb && _abs[e].Cb == -1))
            {
                int sf = _pendFrom, sx = _pendFirst;
                bool si = _pendIcb;
                _pendFrom = from;
                _pendFirst = firstFragment;
                _pendIcb = includeIcb;
                ResolveOne(e);
                _pendFrom = sf;
                _pendFirst = sx;
                _pendIcb = si;
                _abs[e].Cb = int.MinValue;
                any = true;
            }
        }

        any |= ApplyCopiedOverflow(firstFragment);
        if (!any)
        {
            return;
        }

        int keep = from;
        for (int e = from; e < _absCount; e++)
        {
            if (_abs[e].Cb != int.MinValue)
            {
                _abs[keep++] = _abs[e];
            }
        }

        _absCount = keep;
        PropagateAbsoluteOverflow();
    }

    /// <summary>
    /// CSS2 §10.1 item 4: the containing block of a box inside an inline box that was split over lines takes its top and left padding
    /// edges from the first fragment and its bottom and right ones from the last (top and right from the first, bottom and left from the
    /// last when the box's direction is right to left). A last fragment that ends before the first begins gives a block of no width.
    /// </summary>
    private void SplitInlineContainingBlock(int cb, bool rtl, ref double cbx, ref double cby, ref double cbw, ref double cbh)
    {
        int box = _out.BoxOf(cb);
        // A block inside the inline box splits it into pieces; they are one box for the containing block (CSS2 §9.2.1.1, §10.1 item 4).
        int first = -1, last = -1;
        for (int piece = _boxes.FirstPieceOf(box), guard = 0; piece >= 0 && guard < 1024; piece = _boxes.NextPieceOf(piece), guard++)
        {
            int pf = _out.FragmentOf(_boxes.Make(piece)).Index;
            if (pf < 0)
            {
                continue;
            }

            if (first < 0)
            {
                first = pf;
            }

            // The empty fragment a forced break leaves at the start of the next line is no box edge of the inline box: the last
            // fragment is the last one that has width (or the very last one when none has).
            int lastWide = -1;
            for (int pfi = pf, guard2 = 0; pfi >= 0 && guard2 < 100_000; pfi = _out.NextOfBoxOf(pfi), guard2++)
            {
                if (_out.BorderBoxOf(pfi).Width > 0)
                {
                    lastWide = pfi;
                }
            }

            last = lastWide >= 0 ? lastWide : _out.LastOfBox(piece);
        }
        if (first < 0 || last < 0 || first == last)
        {
            return;
        }

        Rect fb = _out.BorderBoxOf(first), lb = _out.BorderBoxOf(last);
        Insets fi = _out.BorderOf(first), li = _out.BorderOf(last);
        double top = _oy[first] + fi.Top;
        double bottom = _oy[last] + lb.Height - li.Bottom;
        if (bottom < top)
        {
            return;
        }

        double left = rtl ? _ox[last] + li.Left : _ox[first] + fi.Left;
        double right = rtl ? _ox[first] + fb.Width - fi.Right : _ox[last] + lb.Width - li.Right;
        Box owner = _boxes.Make(box).Parent;
        while (!owner.IsNull && owner.Kind == BoxKind.Inline)
        {
            owner = owner.Parent;
        }

        if (!owner.IsNull && (owner.Values.Direction == DirectionKind.Rtl) != rtl)
        {
            // The inline box runs against its line's direction (an ltr span in an rtl paragraph): the bidi algorithm puts its first fragment
            // visually after its last, so the edges are the extremes of the two in visual order (CSS2 §10.1 item 4).
            left = Math.Min(_ox[first] + fi.Left, _ox[last] + li.Left);
            right = Math.Max(_ox[first] + fb.Width - fi.Right, _ox[last] + lb.Width - li.Right);
        }
        cbx = left;
        cbw = Math.Max(0, right - left);
        cby = top;
        cbh = bottom - top;
    }

    // CSS Ruby 1 section 3.3: a ruby base or annotation is an inline-level box, so when it is positioned the containing block of what is inside is
    // the box's content area (the font's ascent and descent about the baseline), not the table cell this engine lays it out as.
    private void RubyCellContainingBlock(int cb, ref double cby, ref double cbh)
    {
        Box b = _boxes.Make(_out.BoxOf(cb));
        if ((b.Flags & BoxTraits.RubyPart) == 0 || (b.Flags & BoxTraits.Anonymous) != 0 || b.Context != FormattingContext.TableCell || b.Values.Position == PositionKind.Static)
        {
            return;
        }

        // The first line of the cell sits at its top, so the content area is the font's ascent and descent centred in the line (half-leading).
        FontMetricsInfo m = _fonts.GetMetrics(in b.Values);
        double asc = Math.Round(m.Ascent), desc = Math.Round(m.Descent);
        double fs = b.Values.FontSize;
        Length lh = b.Values.LineHeight;
        double line = lh.Kind switch
        {
            LengthKind.Number => Math.Floor(lh.Value * fs),
            LengthKind.Px => Math.Floor(lh.Value),
            LengthKind.Percent => Math.Floor(lh.Value / 100 * fs),
            _ => asc + desc + Math.Round(m.LineGap),
        };
        cby += Math.Floor((line - (asc + desc)) / 2);
        cbh = asc + desc;
    }

    // CSS Position 3 §5.3 and Box Alignment 3 §9: `normal` and `stretch` fill the room the insets leave; any other self-alignment makes an
    // auto size fit-content so there is room to align in.
    private static bool AlignsAwayFromStretch(AlignKind k) => k is not (AlignKind.Normal or AlignKind.Auto or AlignKind.Stretch);

    private void ResolveCore(int e, in ComputedValues vIn, AnchorStyle? an, byte[] tactics)
    {
        AbsEntry a = _abs[e];
        Box c = _boxes.Make(a.Box);
        // An anchored box works on its own copy of the style: the anchor functions and the position area rewrite insets and alignment.
        ComputedValues anchoredCopy = default;
        if (an is not null)
        {
            anchoredCopy = vIn;
            ResetFit();
        }

        ref readonly ComputedValues v = ref (an is not null ? ref anchoredCopy : ref vIn);
        double px = a.Parent < 0 ? 0 : _ox[a.Parent], py = a.Parent < 0 ? 0 : _oy[a.Parent];

        // The containing block is the padding box of the nearest positioned ancestor, or the initial containing block (CSS2 §10.1).
        double cbx = 0, cby = 0, cbw = _icbW, cbh = _icbH;
        if (v.Frame != FlowFrame.HorizontalTb)
        {
            // The initial containing block takes the root's writing mode (CSS Writing Modes 4 §8.1): its inline size is the viewport's height.
            cbw = _icbH;
            cbh = _icbW;
        }

        bool cbRtl = _boxes.Root.Values.Direction == DirectionKind.Rtl;
        if (a.Cb < 0 && !a.Fixed && _outerCb >= 0)
        {
            // The containing block lies above the box that is laid out alone (BlockLayoutEngine.Relayout.cs): its padding box in the page as it stands.
            (cbx, cby, cbw, cbh, cbRtl) = (_outerCbX, _outerCbY, _outerCbW, _outerCbH, _outerCbRtl);
        }

        double gridPbX = 0, gridPbY = 0, gridPbW = 0, gridPbH = 0;
        bool gridPb = false;
        if (a.Cb >= 0)
        {
            Rect cbb = _out.BorderBoxOf(a.Cb);
            Insets cbBorder = _out.BorderOf(a.Cb);
            cbx = _ox[a.Cb] + cbBorder.Left;
            cby = _oy[a.Cb] + cbBorder.Top;
            cbw = Math.Max(0, cbb.Width - cbBorder.Horizontal);
            cbh = Math.Max(0, cbb.Height - cbBorder.Vertical);
            cbRtl = _boxes.Make(_out.BoxOf(a.Cb)).Values.Direction == DirectionKind.Rtl;
            if (_boxes.Make(_out.BoxOf(a.Cb)).Kind == BoxKind.Inline)
            {
                SplitInlineContainingBlock(a.Cb, cbRtl, ref cbx, ref cby, ref cbw, ref cbh);
            }
            else
            {
                RubyCellContainingBlock(a.Cb, ref cby, ref cbh);
            }

            if (_sbOn)
            {
                // Overflow 3 §3: the scrollbars' gutters are not part of the area a scroll container's positioned children size against.
                int cbBox = _out.BoxOf(a.Cb);
                ScrollbarBits.GuttersOf(_boxes, cbBox, in _boxes.Make(cbBox).Values, out double gl, out double gr, out double gb);
                cbx += gl;
                cbw = Math.Max(0, cbw - gl - gr);
                cbh = Math.Max(0, cbh - gb);
            }

            if (a.HasGridArea)
            {
                // Grid 2 §10.1: the containing block is the grid area; a missing line is the padding edge.
                gridPb = true;
                (gridPbX, gridPbY, gridPbW, gridPbH) = (cbx, cby, cbw, cbh);
                double x0 = double.IsNaN(a.GridAreaL) ? 0 : a.GridAreaL, x1 = double.IsNaN(a.GridAreaR) ? cbw : a.GridAreaR;
                double y0 = double.IsNaN(a.GridAreaT) ? 0 : a.GridAreaT, y1 = double.IsNaN(a.GridAreaB) ? cbh : a.GridAreaB;
                cbx += x0;
                cby += y0;
                cbw = Math.Max(0, x1 - x0);
                cbh = Math.Max(0, y1 - y0);
            }
        }

        // A box whose parent sits inside a flow root of another frame than its containing block's is placed in the page's axes (see
        // BoxTree.OuterFrameOf): the containing block, found in its own frame, is turned into the page's axes relative to that parent.
        double ox = px, oy = py;
        FlowFrame cbFrame = a.Cb >= 0 ? _boxes.Make(_out.BoxOf(a.Cb)).Values.OwnFrame : _boxes.Root.Values.OwnFrame;
        if (cbFrame != FlowFrame.HorizontalTb && v.Frame == FlowFrame.HorizontalTb && a.Parent >= 0)
        {
            int rf = a.Parent;
            while (rf >= 0 && rf != a.Cb && !_boxes.IsFlowRootBox(_out.BoxOf(rf)))
            {
                rf = _out.ParentOf(rf);
            }

            if (rf >= 0 && rf != a.Cb)
            {
                Rect rr = _out.BorderBoxOf(rf);
                Rect rp = FragmentTree.MapRect(new Rect(_ox[rf] - cbx, _oy[rf] - cby, rr.Width, rr.Height), cbw, cbh, cbFrame);
                double physW = cbFrame == FlowFrame.HorizontalTb ? cbw : cbh, physH = cbFrame == FlowFrame.HorizontalTb ? cbh : cbw;
                cbx = -rp.X - (px - _ox[rf]);
                cby = -rp.Y - (py - _oy[rf]);
                cbw = physW;
                cbh = physH;
                cbRtl = false;
                px = py = 0;
            }
        }

        // CSS Position 4, top layer: the static-position rectangle of an element in it is its containing block, wherever it sits in the tree.
        if (v.TopLayerOrder > 0 && a.Cb < 0)
        {
            a.StaticStart = cbx - px;
            a.StaticEnd = cbx + cbw - px;
            a.StaticTop = cby - py;
            a.StaticAlign = 0;
            a.StaticBottom = false;
            a.ParentRtl = cbRtl;
        }

        // CSS Anchor Positioning 1: the anchor functions, the position area and the alignment that goes with it are settled against the
        // containing block before any size is read.
        // The box a shifted alignment stays inside (Anchor Positioning 1 §4.1) is the containing block of the box, which for a grid child is the
        // grid container's padding box rather than its grid area.
        double cb0x = gridPb ? gridPbX : cbx, cb0y = gridPb ? gridPbY : cby, cb0w = gridPb ? gridPbW : cbw, cb0h = gridPb ? gridPbH : cbh;
        // Anchored boxes work in the frame their containing block's content is laid out in; a box turned into page axes (above) is not.
        bool anchored = an is not null && cbFrame == v.Frame;
        if (!anchored && AnchorScrollState is { AutoIsZero.Count: > 0 } kept)
        {
            kept.AutoIsZero.Remove(_boxes.NodeIndexOf(a.Box));
        }

        if (anchored)
        {
            _anCbFrag = a.Cb;
            _anFrame = cbFrame;
            _anIsFixed = a.Fixed;
            AnchorBegin(a.Box, an!, tactics, ref anchoredCopy, ref cbx, ref cby, ref cbw, ref cbh, cbRtl);
        }

        double pl = Pad(v.PaddingLeft, cbw), pr = Pad(v.PaddingRight, cbw), pt = BlockPad(v.PaddingTop, cbw), pb = BlockPad(v.PaddingBottom, cbw);
        double ph = pl + pr + v.BorderLeftWidth + v.BorderRightWidth;
        double pv = pt + pb + v.BorderTopWidth + v.BorderBottomWidth;
        double mlv = v.MarginLeft.IsAuto ? double.NaN : MarginPx(v.MarginLeft, cbw);
        double mrv = v.MarginRight.IsAuto ? double.NaN : MarginPx(v.MarginRight, cbw);
        double mtv = v.MarginTop.IsAuto ? double.NaN : BlockMargin(v.MarginTop, cbw);
        double mbv = v.MarginBottom.IsAuto ? double.NaN : BlockMargin(v.MarginBottom, cbw);
        double left = InsetPx(v.Left, cbw), right = InsetPx(v.Right, cbw);
        double top = InsetPx(v.Top, cbh), bottom = InsetPx(v.Bottom, cbh);
        if (anchored)
        {
            AnchorAdjustInsets(ref left, ref right, ref top, ref bottom, ref mlv, ref mrv, ref mtv, ref mbv);
        }

        bool island = c.Kind == BoxKind.Container && v.IsFlowRoot && IsFlowRootContext(c.Context);
        bool replaced = c.Kind == BoxKind.Replaced || island;

        double availContent = Math.Max(0, cbw - ph - (double.IsNaN(mlv) ? 0 : mlv) - (double.IsNaN(mrv) ? 0 : mrv));
        double sizeW, minW = 0, maxW = double.PositiveInfinity, fitMin = 0, fitMax = 0, replacedH = double.NaN;
        if (replaced)
        {
            // CSS2 §10.3.8 / §10.6.5: a replaced box has its used width and height before the insets are looked at.
            double availW = availContent, availH = double.NaN;
            if (v.Width.Kind == LengthKind.Stretch || v.Height.Kind == LengthKind.Stretch)
            {
                // The stretch size of a positioned box is the containing block less its insets and margins; a static position is the inset
                // when both insets are auto.
                double sl = double.IsNaN(left) && double.IsNaN(right) && !a.StaticInArea && !a.HasArea ? (a.ParentRtl ? Math.Max(0, (cbx + cbw) - (px + a.StaticEnd)) : Math.Max(0, px + a.StaticStart - cbx)) : 0;
                double st = double.IsNaN(top) && double.IsNaN(bottom) && !a.StaticInArea && !a.HasArea ? Math.Max(0, a.StaticBottom ? cby + cbh - (py + a.StaticTop) : py + a.StaticTop - cby) : 0;
                availW = Math.Max(0, cbw - sl - (double.IsNaN(left) ? 0 : left) - (double.IsNaN(right) ? 0 : right) - (double.IsNaN(mlv) ? 0 : mlv) - (double.IsNaN(mrv) ? 0 : mrv) - ph);
                availH = Math.Max(0, cbh - st - (double.IsNaN(top) ? 0 : top) - (double.IsNaN(bottom) ? 0 : bottom) - (double.IsNaN(mtv) ? 0 : mtv) - (double.IsNaN(mbv) ? 0 : mbv) - pv);
            }

            if (island)
            {
                // Box Alignment 3 §9: centered in its static position rectangle, the box has room for twice the distance from the rectangle's
                // center to the nearer edge of the containing block, and an orthogonal box's lines (its height) fit that room.
                double islandBasis = cbh;
                if (v.Height.Kind == LengthKind.Auto && (v.OwnFrame == FlowFrame.HorizontalTb) != (v.Frame == FlowFrame.HorizontalTb))
                {
                    // CSS Position 3 §5.3: an orthogonal box's lines fit the inset-modified containing block (the flow root takes its own
                    // margins off the room it is given).
                    double fromStatic = double.IsNaN(top) && double.IsNaN(bottom) && !a.StaticInArea && !a.HasArea ? Math.Max(0, a.StaticBottom ? cby + cbh - (py + a.StaticTop) : py + a.StaticTop - cby) : 0;
                    islandBasis = Math.Max(0, cbh - fromStatic - (double.IsNaN(top) ? 0 : top) - (double.IsNaN(bottom) ? 0 : bottom));
                }

                if (a.HasArea && !a.StaticInArea && !a.HasGridArea && a.FracY == 0.5 && double.IsNaN(top) && double.IsNaN(bottom) && !double.IsNaN(a.AreaH))
                {
                    double cy = py + a.AreaY + (a.AreaH / 2) - cby;
                    islandBasis = Math.Min(cbh, 2 * Math.Max(0, Math.Min(cy, cbh - cy)));
                }

                MeasureFlowRoot(c, new Fragment(_out, a.Frag), in v, cbw, islandBasis, ph, pv, availContent, double.NaN, out sizeW, out replacedH);
                // CSS Position 3 §5.3: an auto size with both insets given fills what they leave, whichever way the content flows, unless a
                // self-alignment other than normal or stretch keeps it at its content size so there is room to align it in.
                bool fillW = v.Width.Kind == LengthKind.Auto && !double.IsNaN(left) && !double.IsNaN(right)
                    && (!AlignsAwayFromStretch(v.JustifySelf) || v.JustifySelf is AlignKind.Baseline or AlignKind.LastBaseline);
                bool fillH = v.Height.Kind == LengthKind.Auto && !double.IsNaN(top) && !double.IsNaN(bottom) && !AlignsAwayFromStretch(v.AlignSelf);
                if (fillW)
                {
                    sizeW = Math.Max(0, cbw - left - right - (double.IsNaN(mlv) ? 0 : mlv) - (double.IsNaN(mrv) ? 0 : mrv) - ph);
                }

                if (fillH)
                {
                    replacedH = Math.Max(0, cbh - top - bottom - (double.IsNaN(mtv) ? 0 : mtv) - (double.IsNaN(mbv) ? 0 : mbv) - pv);
                }

                if (v.AspectRatio > 0 && v.Width.Kind is LengthKind.Auto or LengthKind.Px && v.Height.Kind is LengthKind.Auto or LengthKind.Px)
                {
                    // CSS Sizing 4 §5.1 and CSS Position 3 §5.3: of an orthogonal root's two axes, the one the insets or the style left
                    // definite gives the other through the preferred ratio (physical, width over height).
                    bool wDef = v.Width.Kind == LengthKind.Px || fillW;
                    bool hDef = v.Height.Kind == LengthKind.Px || fillH;
                    bool boxRatio = v.BoxSizing == BoxSizingKind.BorderBox && !v.AspectRatioAuto;
                    if (wDef && !hDef)
                    {
                        replacedH = Math.Max(0, boxRatio ? (sizeW + ph) / v.AspectRatio - pv : sizeW / v.AspectRatio);
                    }
                    else if (hDef && !wDef)
                    {
                        sizeW = Math.Max(0, boxRatio ? (replacedH + pv) * v.AspectRatio - ph : replacedH * v.AspectRatio);
                    }
                }
            }
            else
            {
                ReplacedContentSize(c, in v, cbw, cbh, ph, pv, availW, out sizeW, out replacedH, availH);
            }

        }
        else
        {
            // CSS Position 3 §5.3: a form control is semi-replaced; with both insets given an automatic size fills the space (the
            // widget width only stands in for auto).
            // CSS Position 3 §5.3 and Sizing 4 §4.2: a stretch size, minimum or maximum is the room the given insets and margins leave.
            double stretchW = double.NaN;
            if (v.Width.Kind == LengthKind.Stretch || v.MinWidth.Kind == LengthKind.Stretch || v.MaxWidth.Kind == LengthKind.Stretch
                || (v.WidthIsIntrinsic && !double.IsNaN(left) && !double.IsNaN(right)))
            {
                // With both insets auto the static position stands in for the start inset (or the end inset in a right-to-left parent).
                double staticInset = 0;
                if (double.IsNaN(left) && double.IsNaN(right) && !a.StaticInArea && !a.HasArea)
                {
                    staticInset = a.ParentRtl ? Math.Max(0, (cbx + cbw) - (px + a.StaticEnd)) : Math.Max(0, px + a.StaticStart - cbx);
                }

                stretchW = Math.Max(0, cbw - staticInset - (double.IsNaN(left) ? 0 : left) - (double.IsNaN(right) ? 0 : right) - (double.IsNaN(mlv) ? 0 : mlv) - (double.IsNaN(mrv) ? 0 : mrv) - ph);
            }

            sizeW = v.Width.Kind == LengthKind.Stretch || (v.WidthIsIntrinsic && !double.IsNaN(left) && !double.IsNaN(right))
                ? stretchW
                : ResolveWidthLength(c, v.Width, cbw, ph, v.BoxSizing, availContent, isMin: false);
            minW = v.MinWidth.Kind == LengthKind.Stretch ? stretchW : ResolveWidthLength(c, v.MinWidth, cbw, ph, v.BoxSizing, availContent, isMin: true);
            maxW = v.MaxWidth.Kind == LengthKind.Stretch ? stretchW : ResolveWidthLength(c, v.MaxWidth, cbw, ph, v.BoxSizing, availContent, isMin: false);
            if (double.IsNaN(minW))
            {
                minW = 0;
            }

            if (double.IsNaN(maxW))
            {
                maxW = double.PositiveInfinity;
            }

            if (double.IsNaN(sizeW) && v.Width.Kind == LengthKind.Auto && v.AspectRatio > 0)
            {
                // CSS Sizing 4 §5.1: an auto width takes the preferred aspect ratio from a definite height, either the height property or
                // the room between top and bottom, unless left and right fill the width (then the height follows the width instead).
                RatioTransfer(in v, cbh, double.IsNaN(mtv) ? 0 : mtv, double.IsNaN(mbv) ? 0 : mbv, ph, pv, out double ratioW, out double tMin, out double tMax);
                double explicitMin = minW, explicitMax = maxW;
                minW = Math.Max(minW, Math.Min(tMin, explicitMax));
                maxW = Math.Min(maxW, Math.Max(tMax, explicitMin));
                bool stretchedW = !double.IsNaN(left) && !double.IsNaN(right);
                if (!stretchedW || !double.IsNaN(ratioW))
                {
                    if (!double.IsNaN(ratioW))
                    {
                        sizeW = ratioW;
                        if (v.MinWidth.Kind == LengthKind.Auto && !v.IsScrollContainer)
                        {
                            GetIntrinsic(c, out double rmin, out _);
                            sizeW = Math.Max(sizeW, rmin);
                        }
                    }
                    else if (!double.IsNaN(top) && !double.IsNaN(bottom) && v.Height.Kind == LengthKind.Auto)
                    {
                        double room = cbh - top - bottom - (double.IsNaN(mtv) ? 0 : mtv) - (double.IsNaN(mbv) ? 0 : mbv) - pv;
                        double rh = Math.Max(0, room);
                        sizeW = v.BoxSizing == BoxSizingKind.BorderBox && !v.AspectRatioAuto ? Math.Max(0, (rh + pv) * v.AspectRatio - ph) : rh * v.AspectRatio;
                    }
                }
            }

            if (double.IsNaN(sizeW))
            {
                GetIntrinsic(c, out fitMin, out fitMax);
                // CSS Overflow 3 §3.2: a scrollbar takes room inside the box, so a size that comes from the content grows by it.
                double gutter = GutterWidth(c.Index, in v);
                fitMin += gutter;
                fitMax += gutter;
                if (c.Kind == BoxKind.Container && c.Context == FormattingContext.Table && (!double.IsNaN(left) || !double.IsNaN(right)))
                {
                    // CSS Tables 3 §3.4: an auto-width table is shrink-to-fit even when both insets are given; it does not stretch like a block.
                    // Negative insets give it no more room than the containing block has, as browsers size it.
                    double room = cbw - Math.Max(0, (double.IsNaN(left) ? 0 : left) + (double.IsNaN(right) ? 0 : right)) - (double.IsNaN(mlv) ? 0 : mlv) - (double.IsNaN(mrv) ? 0 : mrv) - ph;
                    sizeW = Math.Min(fitMax, Math.Max(fitMin, Math.Max(0, room)));
                }
                else if ((anchored ? _anShrinkX : AlignsAwayFromStretch(v.JustifySelf)) && !double.IsNaN(left) && !double.IsNaN(right))
                {
                    // Anchor Positioning 1 §4.1 and Position 3 §5.3: a box aligned toward the anchor does not stretch; its auto size is fit-content.
                    sizeW = Math.Min(fitMax, Math.Max(fitMin, Math.Max(0, cbw - left - right - (double.IsNaN(mlv) ? 0 : mlv) - (double.IsNaN(mrv) ? 0 : mrv) - ph)));
                    sizeW = Math.Min(Math.Max(sizeW, minW), maxW);
                }
            }
        }

        SolveAbsoluteAxis(
            cbw, left, right, sizeW, mlv, mrv, ph,
            a.StaticInArea ? 0 : px + a.StaticStart - cbx, a.StaticInArea ? 0 : (cbx + cbw) - (px + a.StaticEnd),
            staticFromStart: !a.ParentRtl, startWins: !cbRtl, negativeCenter: false,
            fitMin, fitMax, minW, maxW,
            out double usedLeft, out double usedW, out double ml, out double mr, center: !a.StaticInArea && !a.HasGridArea && (a.HasArea || a.BlockAreaX) && a.FracX == 0.5 ? px + a.AreaX + (a.AreaW / 2) - cbx : double.NaN);

        // Vertical: the height can come from the box, from an aspect ratio, from the insets, or from its content.
        double sizeH = replacedH, minH = 0, maxH = double.PositiveInfinity;
        bool heightFromRatio = false, stretchIndefinite = false;
        if (!replaced)
        {
            // CSS Position 3 §5.3: a stretch size is the containing block less the insets and margins that are given.
            double staticInsetH = double.IsNaN(top) && double.IsNaN(bottom) && !a.StaticInArea && !a.HasArea ? Math.Max(0, a.StaticBottom ? cby + cbh - (py + a.StaticTop) : py + a.StaticTop - cby) : 0;
            ResolveHeights(in v, cbh, pv, (double.IsNaN(mtv) ? 0 : mtv) + (double.IsNaN(top) ? 0 : top) + staticInsetH, (double.IsNaN(mbv) ? 0 : mbv) + (double.IsNaN(bottom) ? 0 : bottom), usedW + ph, usedW, out double specH, out minH, out maxH, out double ratioH);
            if (v.HeightIsIntrinsic && !double.IsNaN(top) && !double.IsNaN(bottom))
            {
                specH = double.NaN;
            }

            if (v.Height.Kind == LengthKind.Stretch && a.Cb >= 0 && !a.HasArea && IndefiniteContainingBlockHeight(_boxes.Make(_out.BoxOf(a.Cb))))
            {
                stretchIndefinite = true;
                // CSS Sizing 4 §4.2: a stretch size against a containing block whose height depends on its content behaves as auto.
                specH = double.NaN;
            }

            if (v.Height.Kind == LengthKind.CalcSize && !double.IsNaN(top) && !double.IsNaN(bottom) && !CalcSizeBasisIsContent(v.Height))
            {
                // CSS Values 5 calc-size() between two insets: auto and stretch stand for the room the insets leave (CSS Position 3 section 5.3),
                // a length for itself. A content keyword is measured by the box's own layout instead (see heightKeyword).
                double room = Math.Max(0, cbh - top - bottom - (double.IsNaN(mtv) ? 0 : mtv) - (double.IsNaN(mbv) ? 0 : mbv) - pv);
                if (CalcSizeBlock(v.Height, room, pv, v.BoxSizing == BoxSizingKind.BorderBox, cbh, out double calcH))
                {
                    specH = Math.Max(minH, Math.Min(maxH, calcH));
                }
            }

            sizeH = !double.IsNaN(specH) ? specH : (!double.IsNaN(ratioH) ? ratioH : double.NaN);
            // CSS Sizing 4 §5.2: the content-based minimum size of a box with a preferred aspect ratio holds its height up, so the
            // layout finds the height itself from the ratio and its content instead of being forced to the ratio's.
            heightFromRatio = double.IsNaN(specH) && !double.IsNaN(ratioH) && v.MinHeight.Kind == LengthKind.Auto && !v.IsScrollContainer && v.Height.Kind == LengthKind.Auto;
        }

        // Grid 2 §10.2: with auto insets the static position rectangle of a box with a grid placement is its grid area.
        double staticTop = a.StaticInArea ? 0 : py + a.StaticTop - cby;
        // A flow whose inline axis runs up the page starts at the bottom edge (see StaticBottom).
        double staticBottomDist = a.StaticInArea ? 0 : cby + cbh - (py + a.StaticTop);
        double usedTop = 0, usedH = double.NaN, mt = 0, mb = 0;
        // CSS Sizing 3 §5.1: a min-content, max-content or fit-content height is the content height, never the room between the insets.
        bool heightKeyword = !replaced && (v.Height.Kind is LengthKind.MinContent or LengthKind.MaxContent or LengthKind.FitContent or LengthKind.FitContentPx or LengthKind.FitContentPercent
            || (v.Height.Kind == LengthKind.CalcSize && CalcSizeBasisIsContent(v.Height)));
        // CSS Tables 3 §3.4: an auto-height table is as tall as its rows even between two insets; auto margins center it.
        bool tableAutoH = c.Kind == BoxKind.Container && c.Context == FormattingContext.Table && v.Height.Kind == LengthKind.Auto && double.IsNaN(sizeH);
        bool shrinkH = ((anchored ? _anShrinkY : AlignsAwayFromStretch(v.AlignSelf)) && double.IsNaN(sizeH) && !replaced) || tableAutoH;
        bool heightKnown = !double.IsNaN(sizeH) || (!double.IsNaN(top) && !double.IsNaN(bottom) && !heightKeyword && !shrinkH);
        if (heightKnown)
        {
            SolveAbsoluteAxis(
                cbh, top, bottom, sizeH, mtv, mbv, pv,
                staticTop, staticBottomDist,
                staticFromStart: !a.StaticBottom, startWins: true, negativeCenter: true,
                0, 0, minH, maxH,
                out usedTop, out usedH, out mt, out mb);
        }

        int before = _out.Count;
        Fragment parent = a.Parent < 0 ? default : new Fragment(_out, a.Parent);
        _absPre = a.Frag;
        // A position-try option may change min-height and max-height; the box's own layout reads its own style, so it is told the option's.
        _absLimits = anchored && !replaced && (!v.MinHeight.Equals(c.Values.MinHeight) || !v.MaxHeight.Equals(c.Values.MaxHeight));
        if (_absLimits)
        {
            _absMinH = minH;
            _absMaxH = maxH;
        }

        if (!replaced || island)
        {
            _absForce = true;
            _absW = usedW + ph;
            _absMl = ml;
            _absMr = mr;
            _absH = heightFromRatio ? double.NaN : usedH;
            if (island && shrinkH && !heightKnown && !heightFromRatio && v.Height.Kind == LengthKind.Auto && (v.OwnFrame == FlowFrame.HorizontalTb) != (v.Frame == FlowFrame.HorizontalTb))
            {
                // An orthogonal box aligned within its insets keeps the length its lines were fitted to above; laying it out against the
                // containing block would let them run past the insets.
                _absH = replacedH;
            }

        }
        else if (v.Width.Kind == LengthKind.Stretch || v.Height.Kind == LengthKind.Stretch)
        {
            // A stretched replaced box is sized from the insets here; the box layout takes the size as given.
            _gridReplacedForce = true;
            _absRepW = usedW;
            _absRepH = double.IsNaN(usedH) ? replacedH : usedH;
        }

        _tfOverride = a.Tf;
        RunIndependent(c, parent, cbw, stretchIndefinite ? double.NaN : cbh, out _);
        _tfOverride = -1;
        _absPre = -1;
        _absForce = false;
        _absLimits = false;
        _gridReplacedForce = false;

        var frag = new Fragment(_out, a.Frag);
        Rect bb = _out.BorderBoxOf(a.Frag);
        if (!heightKnown)
        {
            double contentH = Math.Max(0, bb.Height - pv);
            if (anchored)
            {
                // The box was laid out from its own style; a minimum or maximum height that came from anchor-size() applies here.
                double clamped = Math.Min(Math.Max(contentH, minH), maxH);
                if (clamped != contentH)
                {
                    contentH = clamped;
                    bb = new Rect(bb.X, bb.Y, bb.Width, contentH + pv);
                }
            }

            SolveAbsoluteAxis(
                cbh, top, bottom, heightKeyword || shrinkH ? contentH : double.NaN, mtv, mbv, pv,
                staticTop, staticBottomDist,
                staticFromStart: !a.StaticBottom, startWins: true, negativeCenter: true,
                contentH, contentH, 0, double.PositiveInfinity,
                out usedTop, out _, out mt, out mb);
        }

        if (a.StaticAlign != 0 && !a.HasArea && !a.HasGridArea && double.IsNaN(left) && double.IsNaN(right))
        {
            double s0 = px + a.StaticStart - cbx, s1 = px + a.StaticEnd - cbx, w = bb.Width + ml + mr;
            // Position 3 §4: the hypothetical box is empty, so text-align picks a point on the line and the box starts there on its
            // inline-start side: it extends right of the point in a left-to-right container and left of it in a right-to-left one.
            double point = a.StaticAlign == 1 ? s0 : a.StaticAlign == 3 ? s1 : s0 + ((s1 - s0) / 2);
            usedLeft = a.ParentRtl ? point - w : point;
        }

        double x = cbx + usedLeft + ml - px;
        double y = cby + usedTop + mt - py;
        {
            // CSS Align 3 §9.2 and Position 3 §4.2: a box with both insets given and no auto margins on an axis is aligned within the
            // inset-modified containing block by align-self / justify-self; free space the alignment leaves is not the margins'.
            bool scrolls = a.Cb >= 0 && !a.Fixed && _boxes.Make(_out.BoxOf(a.Cb)).Values.IsScrollContainer;
            if (!double.IsNaN(left) && !double.IsNaN(right) && !double.IsNaN(mlv) && !double.IsNaN(mrv) && v.JustifySelf is not (AlignKind.Normal or AlignKind.Auto or AlignKind.Stretch))
            {
                double fx = SelfFraction(v.JustifySelf, in v, v.Frame, cbRtl, inlineAxis: true);
                double p = AlignInInsets(cbRtl ? Math.Min(left, cbw - right) : left, Math.Max(0, cbw - left - right), cbw, bb.Width + mlv + mrv, fx, cbRtl, v.JustifySelfOverflow, scrolls, anchored);
                x = cbx + p + mlv - px;
            }

            if (!double.IsNaN(top) && !double.IsNaN(bottom) && !double.IsNaN(mtv) && !double.IsNaN(mbv) && v.AlignSelf is not (AlignKind.Normal or AlignKind.Auto or AlignKind.Stretch))
            {
                double fy = SelfFraction(v.AlignSelf, in v, v.Frame, false, inlineAxis: false);
                double p = AlignInInsets(top, Math.Max(0, cbh - top - bottom), cbh, bb.Height + mtv + mbv, fy, false, v.AlignSelfOverflow, scrolls, anchored);
                y = cby + p + mtv - py;
            }
        }

        if ((a.BlockAreaX || a.BlockAreaY) && !a.HasArea && !a.HasGridArea && !a.StaticInArea && a.Parent >= 0)
        {
            // CSS Align 3 §9.2: with auto insets the box is aligned in the static-position rectangle: the content width of its block container and,
            // in the block axis, no height at all, at the place the box would have started.
            if (a.BlockAreaX && double.IsNaN(left) && double.IsNaN(right))
            {
                x = a.AreaX + ((a.AreaW - bb.Width - ml - mr) * a.FracX) + ml;
            }

            if (a.BlockAreaY && double.IsNaN(top) && double.IsNaN(bottom))
            {
                y = a.StaticTop + ((0 - bb.Height - mt - (double.IsNaN(mbv) ? 0 : mbv)) * a.FracY) + mt;
            }
        }

        if (a.HasArea || a.StaticInArea)
        {
            // Flexbox §4.1: with auto insets the box is aligned in the container's content box as the only flex item;
            // Grid 2 §10.2 does the same in the grid area.
            double ax = a.StaticInArea ? cbx - px : a.AreaX, ay = a.StaticInArea ? cby - py : a.AreaY;
            double aw = a.StaticInArea ? cbw : a.AreaW, ah = a.StaticInArea ? cbh : a.AreaH;
            if (double.IsNaN(left) && double.IsNaN(right))
            {
                double freeX = aw - bb.Width - ml - mr;
                // CSS Align 3 §4.4: `safe` falls back to start alignment when the box would overflow the alignment container.
                x = ax + (freeX * a.FracX) + ml;
                if (freeX < 0 && a.SafeX && Leaves(x - ml, bb.Width + ml + mr, cbx - px, cbw))
                {
                    x = ax + (a.StartRight ? freeX : 0) + ml;
                }
            }

            if (double.IsNaN(top) && double.IsNaN(bottom))
            {
                double freeY = ah - bb.Height - mt - (double.IsNaN(mbv) ? 0 : mbv);
                y = ay + (freeY * a.FracY) + mt;
                if (freeY < 0 && a.SafeY && Leaves(y - mt, ah - freeY, cby - py, cbh))
                {
                    y = ay + (a.StartBottom ? freeY : 0) + mt;
                }
            }
        }

        if (anchored)
        {
            AnchorPlace(ref x, ref y, in bb, ml, mr, mt, mb, left, right, top, bottom, px, py, cb0x, cb0y, cb0w, cb0h, cbx, cby, cbw, cbh, cbRtl, v.JustifySelfOverflow, v.AlignSelfOverflow);
        }

        _out.SetBorderBox(frag, new Rect(x, y, bb.Width, bb.Height));
        // CSSOM §9 needs the containing block (grid area, transformed ancestor) the insets were measured from.
        _out.SetContainingRect(frag, new Rect(cbx - px, cby - py, cbw, cbh));
        EnsureOrigins(_out.Count);
        _ox[a.Frag] = ox + x;
        _oy[a.Frag] = oy + y;
        FillOrigins(Math.Max(before, 0), _out.Count);
        _cbOf[a.Frag] = a.Fixed || (a.Cb < 0 && _aloneRun) ? -2 : (a.Cb >= 0 ? a.Cb : 0);
        MoveToEffectInline(a, frag);
    }

    // Safe alignment of a box at its static position gives way only when the aligned box would leave its containing block (Box Alignment 3
    // section 4.4; an alignment that merely overflows the static-position rectangle stays).
    private static bool Leaves(double start, double size, double cbStart, double cbSize) => start < cbStart - 0.01 || start + size > cbStart + cbSize + 0.01;

    // CSS2 Appendix E and CSS Will Change 1 section 3: an inline box that makes a stacking context (will-change: opacity, say) paints what is
    // inside it, an absolutely positioned descendant included, in that context. The box was queued under its parent block's fragment, which
    // is right for coordinates and containing block but puts it in the wrong stacking context, so it moves under the fragment of the
    // nearest such inline box between it and the block. Its rectangle becomes relative to the new parent; the origins columns stay absolute.
    private void MoveToEffectInline(in AbsEntry a, Fragment frag)
    {
        if (a.Fixed)
        {
            return;
        }

        for (Box p = _boxes.Make(a.Box).Parent; !p.IsNull && p.Kind == BoxKind.Inline; p = p.Parent)
        {
            if (!p.Values.CreatesEffectContextOnInline)
            {
                continue;
            }

            Fragment pf = _out.FragmentOf(p);
            if (pf.IsNull || pf.Index == frag.Index || pf.Index == a.Parent)
            {
                return;
            }

            Rect r = _out.BorderBoxOf(frag.Index);
            Rect cr = _out.ContainingRectOf(frag.Index);
            _out.Reparent(frag, pf);
            _out.SetBorderBox(frag, new Rect(r.X + _ox[a.Parent] - _ox[pf.Index], r.Y + _oy[a.Parent] - _oy[pf.Index], r.Width, r.Height));
            _out.SetContainingRect(frag, new Rect(cr.X + _ox[a.Parent] - _ox[pf.Index], cr.Y + _oy[a.Parent] - _oy[pf.Index], cr.Width, cr.Height));
            return;
        }
    }

    /// <summary>
    /// CSS2 §10.3.7 and §10.6.4 (and §10.3.8 / §10.6.5 for replaced boxes, which arrive with a used size): solves the equation
    /// <c>start + margin-start + size + margin-end + end + extra = containing size</c> on one axis, given which of the insets,
    /// the size and the margins are <c>auto</c> (NaN).
    /// </summary>
    /// <param name="cb">Containing block size on this axis.</param>
    /// <param name="start">Inset at the start edge (left or top), NaN for auto.</param>
    /// <param name="end">Inset at the end edge (right or bottom), NaN for auto.</param>
    /// <param name="size">Content size, NaN for auto.</param>
    /// <param name="marginStart">Start margin, NaN for auto.</param>
    /// <param name="marginEnd">End margin, NaN for auto.</param>
    /// <param name="extra">Padding plus border on this axis.</param>
    /// <param name="staticStart">Distance from the containing block's start edge to the hypothetical box's start margin edge.</param>
    /// <param name="staticEnd">Distance from the containing block's end edge to the hypothetical box's end margin edge.</param>
    /// <param name="staticFromStart">When both insets are auto: use the static start (left-to-right) or the static end.</param>
    /// <param name="startWins">When over-constrained: ignore the end inset (true) or the start inset.</param>
    /// <param name="negativeCenter">Whether two auto margins share a negative remainder equally (the vertical rule) or the end margin takes it (the horizontal rule).</param>
    /// <param name="fitMin">Preferred minimum size, for an auto size (shrink-to-fit).</param>
    /// <param name="fitMax">Preferred size, for an auto size.</param>
    /// <param name="minSize">Minimum content size (§10.4, §10.7).</param>
    /// <param name="maxSize">Maximum content size.</param>
    /// <param name="usedStart">The start inset used.</param>
    /// <param name="usedSize">The content size used.</param>
    /// <param name="usedMarginStart">The start margin used.</param>
    /// <param name="usedMarginEnd">The end margin used.</param>
    /// <param name="center">Where the center of the box's static position rectangle lies from the containing block's start edge when the box is centered in it, else NaN: an auto size then has room for twice the distance from that center to the nearer edge.</param>
    internal static void SolveAbsoluteAxis(
        double cb, double start, double end, double size, double marginStart, double marginEnd, double extra,
        double staticStart, double staticEnd, bool staticFromStart, bool startWins, bool negativeCenter,
        double fitMin, double fitMax, double minSize, double maxSize,
        out double usedStart, out double usedSize, out double usedMarginStart, out double usedMarginEnd, double center = double.NaN)
    {
        SolveCore(cb, start, end, size, marginStart, marginEnd, extra, staticStart, staticEnd, staticFromStart, startWins, negativeCenter, fitMin, fitMax, out usedStart, out usedSize, out usedMarginStart, out usedMarginEnd, center);
        // CSS2 §10.4: a violated maximum, then a violated minimum, repeats the solution with that size as if it were specified.
        if (usedSize > maxSize)
        {
            SolveCore(cb, start, end, maxSize, marginStart, marginEnd, extra, staticStart, staticEnd, staticFromStart, startWins, negativeCenter, fitMin, fitMax, out usedStart, out usedSize, out usedMarginStart, out usedMarginEnd, center);
        }

        if (usedSize < minSize)
        {
            SolveCore(cb, start, end, minSize, marginStart, marginEnd, extra, staticStart, staticEnd, staticFromStart, startWins, negativeCenter, fitMin, fitMax, out usedStart, out usedSize, out usedMarginStart, out usedMarginEnd, center);
        }
    }

    // CSS Align 3 §4.4.1.2: where the margin box of an aligned positioned box starts, from the containing block's start-of-axis edge. With no
    // overflow keyword, and with safe, a box that fits the inset-modified containing block stays inside it; a larger one covers it while staying
    // inside the overflow limit (that rectangle joined with the containing block, without end where the containing block scrolls); a box too large
    // for that starts at the limit's start side. unsafe honours the alignment whatever happens.
    private static double AlignInInsets(double start, double room, double cb, double size, double fraction, bool startAtEnd, AlignOverflowKind overflow, bool scrolls, bool anchored)
    {
        double wanted = start + ((room - size) * fraction);
        if (overflow == AlignOverflowKind.Unsafe || (anchored && !(overflow == AlignOverflowKind.Safe && room < size)))
        {
            return wanted;
        }

        if (anchored)
        {
            return startAtEnd ? start + room - size : start;
        }

        if (size <= room)
        {
            return wanted;
        }

        double low = Math.Min(0, start), high = Math.Max(cb, start + room);
        if (scrolls)
        {
            if (startAtEnd)
            {
                low = double.NegativeInfinity;
            }
            else
            {
                high = double.PositiveInfinity;
            }
        }

        if (size <= high - low)
        {
            double covering = Math.Clamp(wanted, start + room - size, Math.Max(start + room - size, start));
            return Math.Min(Math.Max(covering, low), high - size);
        }

        return startAtEnd ? high - size : low;
    }

    private static void SolveCore(
        double cb, double start, double end, double size, double ms, double me, double extra,
        double staticStart, double staticEnd, bool staticFromStart, bool startWins, bool negativeCenter,
        double fitMin, double fitMax,
        out double usedStart, out double usedSize, out double usedMs, out double usedMe, double center = double.NaN)
    {
        bool sAuto = double.IsNaN(start), eAuto = double.IsNaN(end), zAuto = double.IsNaN(size);
        // CSS Position 3 §4.1: insets that leave less than nothing give way at the end side (the weaker one) until the room is empty.
        if (!sAuto && !eAuto && cb - start - end < 0)
        {
            if (startWins)
            {
                end = cb - start;
            }
            else
            {
                start = cb - end;
            }
        }

        if (!sAuto && !eAuto && !zAuto)
        {
            double free = cb - start - end - size - extra;
            if (double.IsNaN(ms) && double.IsNaN(me))
            {
                if (free < 0 && !negativeCenter)
                {
                    // §10.3.7: the margin at the start of the line becomes 0 and the other one absorbs the negative remainder.
                    if (startWins)
                    {
                        ms = 0;
                        me = free;
                    }
                    else
                    {
                        me = 0;
                        ms = free;
                    }
                }
                else
                {
                    ms = me = free / 2;
                }
            }
            else if (double.IsNaN(ms))
            {
                ms = free - me;
            }
            else if (double.IsNaN(me))
            {
                me = free - ms;
            }
            else if (!startWins)
            {
                // Over-constrained: the inset at the end of the line is ignored, which for rtl is the start one.
                start = cb - end - size - extra - ms - me;
            }

            usedStart = start;
            usedSize = size;
            usedMs = ms;
            usedMe = me;
            return;
        }

        if (double.IsNaN(ms))
        {
            ms = 0;
        }

        if (double.IsNaN(me))
        {
            me = 0;
        }

        double m = ms + me + extra;
        // Box Alignment 3 §9 (abspos-sizing): a box centered in its static position rectangle has room for twice the distance from that
        // rectangle's center to the nearer edge of the containing block.
        double centerRoom = double.NaN;
        if (!double.IsNaN(center) && sAuto && eAuto && zAuto)
        {
            double c = center;
            centerRoom = 2 * Math.Max(0, Math.Min(c, cb - c)) - m;
        }

        if (sAuto && eAuto && zAuto)
        {
            if (staticFromStart)
            {
                start = staticStart;
                sAuto = false;
            }
            else
            {
                end = staticEnd;
                eAuto = false;
            }
        }

        if (zAuto)
        {
            if (sAuto)
            {
                size = Shrink(fitMin, fitMax, cb - end - m);
                start = cb - end - size - m;
            }
            else if (eAuto)
            {
                size = Shrink(fitMin, fitMax, double.IsNaN(centerRoom) ? cb - start - m : centerRoom);
            }
            else
            {
                size = Math.Max(0, cb - start - end - m);
            }
        }
        else if (sAuto)
        {
            start = eAuto ? (staticFromStart ? staticStart : cb - staticEnd - size - m) : cb - end - size - m;
        }

        usedStart = start;
        usedSize = size;
        usedMs = ms;
        usedMe = me;
    }

    // CSS2 §10.3.5: min(max(preferred minimum width, available width), preferred width).
    private static double Shrink(double min, double max, double available) => Math.Min(Math.Max(min, Math.Max(0, available)), max);

    // ---- overflow of positioned boxes ----

    /// <summary>
    /// Overflow 3 §2.2: an absolutely positioned box adds its scrollable overflow to the scroll containers and root that contain it
    /// through its containing block, not through its parent. Fixed boxes add nothing. One pass from the last fragment to the
    /// first carries every contribution up, so each fragment is touched once.
    /// </summary>
    private int PostOrder()
    {
        int n = _out.Count;
        if (_post.Length < n)
        {
            Array.Resize(ref _post, Math.Max(n, _post.Length * 2));
        }

        int k = 0;
        int cur = 0;
        if (n == 0)
        {
            return 0;
        }

        while (true)
        {
            for (int c = _out.FirstChildOf(cur); c >= 0; c = _out.FirstChildOf(cur))
            {
                cur = c;
            }

            while (true)
            {
                _post[k++] = cur;
                int next = _out.NextSiblingOf(cur);
                if (next >= 0)
                {
                    cur = next;
                    break;
                }

                cur = _out.ParentOf(cur);
                if (cur < 0)
                {
                    return k;
                }
            }
        }
    }

    // Whether the columns of a container cut a positioned box and its overflow is re-collected from the cut pieces: its containing block lies
    // inside the container, and nothing from the box up to the container is transformed (a transform moves what the columns cut).
    private bool CutByColumns(int box, int cbBox)
    {
        if (_boxes.Make(box).Values.CreatesTransformContext)
        {
            return false;
        }

        for (int x = cbBox, n = 0; x >= 0 && n < 100_000; x = _boxes.ParentOf(x), n++)
        {
            ref readonly ComputedValues v = ref _boxes.Make(x).Values;
            if (x != cbBox && v.IsMulticol)
            {
                return true;
            }

            if (v.CreatesTransformContext)
            {
                return false;
            }
        }

        return false;
    }

    // Positioned boxes whose containing block is outside a multi-column container they lie in, with what they reach: the columns have
    // still to move them.
    private readonly List<(int Box, Rect Overflow)> _movedByColumns = [];

    // Whether a multi-column container lies between a positioned box and its containing block.
    private bool InColumnsBelow(int box, int cbBox)
    {
        for (int x = _boxes.ParentOf(box), n = 0; x >= 0 && x != cbBox && n < 100_000; x = _boxes.ParentOf(x), n++)
        {
            if (_boxes.Make(x).Values.IsMulticol)
            {
                return true;
            }
        }

        return false;
    }

    // CSS Overflow 3 section 2.2 with Break 3 section 5: a box counts where its fragment is, so once the columns are applied its
    // ancestors reach it there and not where it stood in the uncut strip.
    private void ApplyMovedOverflow()
    {
        foreach ((int index, Rect ov) in _movedByColumns)
        {
            Fragment f = _out.FragmentOf(_boxes.Make(index));
            if (f.IsNull)
            {
                continue;
            }

            Rect bb = _out.BorderBoxOf(f.Index);
            double l = bb.X + ov.X, t = bb.Y + ov.Y, r = bb.X + ov.Right, b = bb.Y + ov.Bottom;
            bool contained = false;
            PositionKind position = _boxes.Make(index).Values.Position;
            int a = _out.ParentOf(f.Index);
            for (int steps = 0; a >= 0 && steps < 100_000; steps++, a = _out.ParentOf(a))
            {
                Rect ar = _out.BorderBoxOf(a);
                if ((FragmentKind)_out.KindOf(a) == FragmentKind.Box)
                {
                    Box box = _boxes.Make(_out.BoxOf(a));
                    ref readonly ComputedValues v = ref box.Values;
                    contained |= v.CreatesTransformContext || v.CreatesFilterContainingBlock || (position == PositionKind.Absolute && v.Position != PositionKind.Static);
                    // A clip below the containing block does not cut a positioned box.
                    if (contained && box.Index != _vpSource && v.OverflowX != OverflowKind.Visible && v.OverflowY != OverflowKind.Visible)
                    {
                        break;
                    }
                }

                Rect o = _out.OverflowOf(a);
                double nl = Math.Min(o.X, l), nt = Math.Min(o.Y, t), nr = Math.Max(o.Right, r), nb = Math.Max(o.Bottom, b);
                if (nl != o.X || nt != o.Y || nr != o.Right || nb != o.Bottom)
                {
                    _out.SetScrollableOverflow(new Fragment(_out, a), new Rect(nl, nt, nr - nl, nb - nt));
                }

                l += ar.X;
                t += ar.Y;
                r += ar.X;
                b += ar.Y;
            }
        }

        _movedByColumns.Clear();
    }

    private void PropagateAbsoluteOverflow()
    {
        // Descendants before ancestors. Fragment indices do not guarantee that (see FillOrigins), so walk the tree in post-order.
        int count = PostOrder();
        for (int q = 0; q < count; q++)
        {
            int i = _post[q];
            if (i == 0)
            {
                continue;
            }

            int target = _cbOf[i];
            bool abs = target != -1;
            if (target == -2 || (!abs && _dirty[i] == 0))
            {
                continue;
            }

            Rect ov = _out.OverflowOf(i);
            Rect bb = _out.BorderBoxOf(i);
            Box box = _boxes.Make(_out.BoxOf(i));
            ref readonly ComputedValues v = ref box.Values;
            if (abs && target >= 0 && CutByColumns(box.Index, _out.BoxOf(target)))
            {
                // A box positioned inside a container's columns is still in the strip's coordinates here; the columns cut it and add what is
                // left of it to the container's overflow when they are applied.
                continue;
            }

            if (box.Index != _vpSource)
            {
                if (v.ContainsOverflow)
                {
                    ov = new Rect(0, 0, bb.Width, bb.Height);
                }

                if (v.OverflowX != OverflowKind.Visible)
                {
                    ov = new Rect(0, ov.Y, bb.Width, ov.Height);
                }

                if (v.OverflowY != OverflowKind.Visible)
                {
                    ov = new Rect(ov.X, 0, ov.Width, bb.Height);
                }
            }

            // A box's border box is always inside its own scrollable overflow (replaced boxes record none).
            double ul = Math.Min(ov.X, 0), ut = Math.Min(ov.Y, 0);
            ov = new Rect(ul, ut, Math.Max(ov.Right, bb.Width) - ul, Math.Max(ov.Bottom, bb.Height) - ut);
            if (abs && v.HasTransform)
            {
                // CSS Overflow 3 §2.2: a transformed box counts where it is drawn, not where it was laid out.
                double tl = ov.X, tt = ov.Y, tr = ov.Right, tb = ov.Bottom;
                TransformOverflow(in v, bb.Width, bb.Height, ref tl, ref tt, ref tr, ref tb);
                ov = new Rect(tl, tt, tr - tl, tb - tt);
            }

            if (abs && target >= 0 && InColumnsBelow(box.Index, _out.BoxOf(target)))
            {
                _movedByColumns.Add((box.Index, ov));
                continue;
            }

            double dx, dy;
            if (abs)
            {
                dx = _ox[i] - _ox[target];
                dy = _oy[i] - _oy[target];
            }
            else
            {
                target = _out.ParentOf(i);
                dx = bb.X;
                dy = bb.Y;
                while (target >= 0 && (FragmentKind)_out.KindOf(target) == FragmentKind.Line)
                {
                    Rect lr = _out.BorderBoxOf(target);
                    dx += lr.X;
                    dy += lr.Y;
                    target = _out.ParentOf(target);
                }

                if (target < 0)
                {
                    continue;
                }
            }

            if (_boxes.Make(_out.BoxOf(target)).Values.SkipsContents)
            {
                // CSS Containment 2 §4: skipped contents, positioned boxes included, add nothing to the box's own scrollable overflow.
                continue;
            }

            if (_boxes.Make(_out.BoxOf(target)) is { Values.IsMulticol: true, Context: FormattingContext.Block or FormattingContext.FlowRoot })
            {
                // What a multi-column container holds is still in the coordinates of the uncut strip here; applying the columns
                // adds what the fragments reach (CSS Multi-column 1 §8).
                _dirty[target] = 1;
                if (abs)
                {
                    ObserveScrollbarsAfterAbsolutes(target);
                }

                continue;
            }

            Rect t = _out.OverflowOf(target);
            double l = Math.Min(t.X, ov.X + dx), tp = Math.Min(t.Y, ov.Y + dy);
            double r = Math.Max(t.Right, ov.Right + dx), b = Math.Max(t.Bottom, ov.Bottom + dy);
            Box scroller = _boxes.Make(_out.BoxOf(target));
            if (((target == 0 && !_aloneRun) || scroller.Index == _vpSource || scroller.Values.IsScrollContainer) && scroller.Values.Direction == DirectionKind.Rtl
                && scroller.Values.Frame == FlowFrame.HorizontalTb)
            {
                // CSS Overflow 3 §2.2: overflow past the inline-start edge cannot be scrolled to, so in a right-to-left scroller it never
                // lengthens the scrollable area on the right.
                r = t.Right;
            }

            if (abs && target != 0 && scroller.Values.IsScrollContainer && EntirelyUnreachable(scroller, target, new Rect(ov.X + dx, ov.Y + dy, ov.Width, ov.Height)))
            {
                (l, tp, r, b) = (t.X, t.Y, t.Right, t.Bottom);
            }

            _out.SetScrollableOverflow(new Fragment(_out, target), new Rect(l, tp, r - l, b - tp));
            _dirty[target] = 1;
            if (abs)
            {
                ObserveScrollbarsAfterAbsolutes(target);
            }
        }
    }

    // CSS Overflow 3 §2.2: a box that lies wholly before a start edge of the scroll container can never be scrolled to, so it does not
    // lengthen the scrollable area on the other axis either. The area is in the frame the container's content is laid out in.
    private bool EntirelyUnreachable(Box scroller, int fragment, Rect area)
    {
        ref readonly ComputedValues v = ref scroller.Values;
        bool flowsLeft = v.Direction == DirectionKind.Rtl, flowsUp = false;
        if (v.Frame == FlowFrame.HorizontalTb && v.WritingMode == WritingModeKind.HorizontalTb)
        {
            ScrollRange.Origin(in v, scroller.Context == FormattingContext.Flex, out flowsLeft, out flowsUp);
        }

        Rect box = _out.BorderBoxOf(fragment);
        Insets border = _out.BorderOf(fragment);
        return (flowsLeft ? area.X >= box.Width - border.Right : area.Right <= border.Left)
            || (flowsUp ? area.Y >= box.Height - border.Bottom : area.Bottom <= border.Top);
    }

    private static bool IndefiniteContainingBlockHeight(Box cb) =>
        cb.Kind == BoxKind.Container && cb.Values.Height.Kind == LengthKind.Auto
        && !(cb.Values.Position is PositionKind.Absolute or PositionKind.Fixed && !cb.Values.Top.IsAuto && !cb.Values.Bottom.IsAuto)
        && cb.Values.Position is PositionKind.Absolute or PositionKind.Fixed;

    /// <summary>True when the innermost basis of a calc-size() is a content keyword, which only the box's own layout can measure.</summary>
    private static bool CalcSizeBasisIsContent(Length l)
    {
        for (int depth = 0; l.Kind == LengthKind.CalcSize && depth < 16; depth++)
        {
            CalcSizeValue cs = l.CalcSize!;
            if (cs.Any)
            {
                return false;
            }

            l = cs.Basis;
        }

        return l.Kind is LengthKind.MinContent or LengthKind.MaxContent or LengthKind.FitContent or LengthKind.FitContentPx or LengthKind.FitContentPercent;
    }
}
