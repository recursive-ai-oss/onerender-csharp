using OneRender.Style;
using OneRender.Tree;

namespace OneRender.Layout;

public sealed partial class BlockLayoutEngine
{
    private static readonly byte[] NoTactics = Array.Empty<byte>();

    private readonly double[] _anInset = new double[4]; // top, right, bottom, left as anchor expressions gave them
    private readonly bool[] _anInsetSet = new bool[4];
    private bool _anShrinkX, _anShrinkY, _anZeroX, _anZeroY;
    private byte _anModeX, _anModeY; // 0: the ordinary rules place the box; 1: aligned by a fraction of the free space; 2: centered on the anchor
    private bool _anAreaDrivenX, _anAreaDrivenY;
    private double _anFracX, _anFracY;
    private bool _anAreaActive;

    private sealed class OptionStyle
    {
        public ComputedValues Base;
        public ComputedValues V;
        public AnchorStyle An = AnchorStyle.Default;
        public byte[] Tactics = NoTactics;
        public PositionTryRules? Rules;
        public uint Declared; // bits of TryProperties the option's @position-try rule sets
    }

    private readonly Dictionary<(int Style, int Option), OptionStyle?> _optionCache = new();

    private static double GridLine(int i, double c0, double c1, double a0, double a1) => i switch
    {
        0 => Math.Min(c0, a0),
        1 => a0,
        2 => a1,
        _ => Math.Max(c1, a1),
    };

    /// <summary>
    /// Settles what a box's anchor properties say before its size is read: the position area (which replaces the containing block), the
    /// anchor expressions in the insets, sizes and margins, and how the box is aligned.
    /// </summary>
    private void AnchorBegin(int box, AnchorStyle an, byte[] tactics, ref ComputedValues lv, ref double cbx, ref double cby, ref double cbw, ref double cbh, bool cbRtl)
    {
        _anQuery = box;
        _anStyle = an;
        _anCbRtl = cbRtl;
        _anSelfRtl = lv.Direction == DirectionKind.Rtl;
        _anSelfFrame = lv.OwnFrame;
        _anDefault = -2;
        _anRefAxes = 0;
        _anDefaultMissing = false;
        _anScrollX = _anScrollY = 0;
        _anShiftX = _anShiftY = 0;
        _anScrolls = false;
        _anAnchoredEdges = 0;
        int anchoredNode = AnchorScrollState is null ? -1 : _boxes.NodeIndexOf(box);
        _anRemembered = anchoredNode < 0 ? null : AnchorScrollState!.RememberedScroll.Of(anchoredNode, _boxes.Styled.GenerationOf(anchoredNode));
        _anRemembered?.Begin(_anOption, _anRecalculate);
        _anEnv ??= new AnchorEvalEnv(this);
        Array.Clear(_anInsetSet);
        _anShrinkX = _anShrinkY = _anZeroX = _anZeroY = false;
        _anModeX = _anModeY = 0;
        _anAreaDrivenX = _anAreaDrivenY = false;
        _anAreaActive = false;
        _anCbX = cbx;
        _anCbY = cby;
        _anCbW = cbw;
        _anCbH = cbh;

        // Anchor Positioning 1 §2.4: a box with a default anchor element uses the scrollable containing block in place of a scroll
        // container's padding box, so the whole scrollable overflow area is there to position in.
        if (_anCbFrag >= 0 && !_anIsFixed && ResolveDefaultAnchor() >= 0)
        {
            ScrollableContainingBlock(_anCbFrag, cbRtl, ref cbx, ref cby, ref cbw, ref cbh);
            _anCbX = cbx;
            _anCbY = cby;
            _anCbW = cbw;
            _anCbH = cbh;
        }

        bool needsDefault = an.Area.IsSet || an.JustifyAnchorCenter || an.AlignAnchorCenter;
        bool haveDefault = needsDefault && ResolveDefaultAnchor() >= 0;
        if (needsDefault && !haveDefault)
        {
            _anDefaultMissing = true;
        }

        int x0 = 0, x1 = 2, y0 = 0, y1 = 2;
        if (an.Area.IsSet && haveDefault)
        {
            AreaTracks(in an.Area, tactics, out x0, out x1, out y0, out y1);
            double nx0 = GridLine(x0, cbx, cbx + cbw, _anDefL, _anDefR), nx1 = GridLine(x1 + 1, cbx, cbx + cbw, _anDefL, _anDefR);
            double ny0 = GridLine(y0, cby, cby + cbh, _anDefT, _anDefB), ny1 = GridLine(y1 + 1, cby, cby + cbh, _anDefT, _anDefB);
            cbx = nx0;
            cbw = Math.Max(0, nx1 - nx0);
            cby = ny0;
            cbh = Math.Max(0, ny1 - ny0);
            _anCbX = cbx;
            _anCbY = cby;
            _anCbW = cbw;
            _anCbH = cbh;
            _anAreaActive = true;
            _anAnchoredEdges = (y0 >= 1 ? 1 : 0) | (x1 <= 1 ? 2 : 0) | (y1 <= 1 ? 4 : 0) | (x0 >= 1 ? 8 : 0);
            _anZeroX = _anZeroY = true;
        }

        // Alignment (§4): anchor-center, or the area's default for a `normal` value; an explicit position keeps the ordinary rules, but an
        // auto-sized box then fits its content instead of stretching.
        AlignKind jk = lv.JustifySelf == AlignKind.Auto ? AlignKind.Normal : lv.JustifySelf;
        AlignKind ak = lv.AlignSelf == AlignKind.Auto ? AlignKind.Normal : lv.AlignSelf;
        if (an.JustifyAnchorCenter && haveDefault)
        {
            _anModeX = 2;
            _anZeroX = true;
        }
        else if (_anAreaActive && jk == AlignKind.Normal)
        {
            double f = AreaDefaultFraction(x0, x1);
            _anModeX = (byte)(double.IsNaN(f) ? 2 : 1);
            _anFracX = double.IsNaN(f) ? 0 : f;
            _anAreaDrivenX = true;
        }

        if (an.AlignAnchorCenter && haveDefault)
        {
            _anModeY = 2;
            _anZeroY = true;
        }
        else if (_anAreaActive && ak == AlignKind.Normal)
        {
            double f = AreaDefaultFraction(y0, y1);
            _anModeY = (byte)(double.IsNaN(f) ? 2 : 1);
            _anFracY = double.IsNaN(f) ? 0 : f;
            _anAreaDrivenY = true;
        }

        _anShrinkX = _anModeX != 0 || jk is not (AlignKind.Normal or AlignKind.Stretch);
        _anShrinkY = _anModeY != 0 || ak is not (AlignKind.Normal or AlignKind.Stretch);
        if (!_anAreaActive && _anModeX == 0 && !an.JustifyAnchorCenter)
        {
            _anShrinkX = false;
        }

        if (!_anAreaActive && _anModeY == 0 && !an.AlignAnchorCenter)
        {
            _anShrinkY = false;
        }

        KeepZeroed(box);
        ResolveAnchorExpressions(an, ref lv, cbw, cbh);
        KeepResolved(box, an, ref lv);
    }

    private void KeepZeroed(int box)
    {
        int node = _boxes.NodeIndexOf(box);
        if (AnchorScrollState is null || node < 0)
        {
            return;
        }

        int axes = (_anZeroX ? 1 : 0) | (_anZeroY ? 2 : 0);
        if (axes != 0)
        {
            AnchorScrollState.AutoIsZero[node] = axes;
        }
        else if (AnchorScrollState.AutoIsZero.Count > 0)
        {
            AnchorScrollState.AutoIsZero.Remove(node);
        }
    }

    private void ResolveAnchorExpressions(AnchorStyle an, ref ComputedValues lv, double cbw, double cbh)
    {
        if (an.Exprs is null)
        {
            return;
        }

        for (int s = 0; s < an.Exprs.Length; s++)
        {
            AnchorExpr? ex = an.Exprs[s];
            if (ex is null)
            {
                continue;
            }

            var written = (AnchorSlot)s;
            // The expression belongs to the property as written; the style being changed is the frame's view of it.
            AnchorSlot slot = MapSlot(_anFrame, written);
            double basis = slot is AnchorSlot.Top or AnchorSlot.Bottom or AnchorSlot.Height or AnchorSlot.MinHeight or AnchorSlot.MaxHeight ? cbh : cbw;
            double val = ex.Eval(_anEnv!, written, basis);
            switch (slot)
            {
                case AnchorSlot.Top:
                case AnchorSlot.Right:
                case AnchorSlot.Bottom:
                case AnchorSlot.Left:
                    _anInset[(int)slot] = val;
                    _anInsetSet[(int)slot] = true;
                    break;
                case AnchorSlot.Width: lv.Width = double.IsNaN(val) ? Length.Auto : Length.FromPx(Math.Max(0, val)); break;
                case AnchorSlot.Height: lv.Height = double.IsNaN(val) ? Length.Auto : Length.FromPx(Math.Max(0, val)); break;
                case AnchorSlot.MinWidth: lv.MinWidth = double.IsNaN(val) ? Length.Auto : Length.FromPx(Math.Max(0, val)); break;
                case AnchorSlot.MinHeight: lv.MinHeight = double.IsNaN(val) ? Length.Auto : Length.FromPx(Math.Max(0, val)); break;
                case AnchorSlot.MaxWidth: lv.MaxWidth = double.IsNaN(val) ? Length.None : Length.FromPx(Math.Max(0, val)); break;
                case AnchorSlot.MaxHeight: lv.MaxHeight = double.IsNaN(val) ? Length.None : Length.FromPx(Math.Max(0, val)); break;
                case AnchorSlot.MarginTop: lv.MarginTop = double.IsNaN(val) ? Length.Zero : Length.FromPx(val); break;
                case AnchorSlot.MarginRight: lv.MarginRight = double.IsNaN(val) ? Length.Zero : Length.FromPx(val); break;
                case AnchorSlot.MarginBottom: lv.MarginBottom = double.IsNaN(val) ? Length.Zero : Length.FromPx(val); break;
                default: lv.MarginLeft = double.IsNaN(val) ? Length.Zero : Length.FromPx(val); break;
            }
        }
    }

    private void AnchorAdjustInsets(ref double left, ref double right, ref double top, ref double bottom, ref double mlv, ref double mrv, ref double mtv, ref double mbv)
    {
        for (int side = 0; side < 4; side++)
        {
            _anAnchoredEdges |= _anInsetSet[side] ? 1 << side : 0;
        }

        if (_anInsetSet[0])
        {
            top = _anInset[0];
        }

        if (_anInsetSet[1])
        {
            right = _anInset[1];
        }

        if (_anInsetSet[2])
        {
            bottom = _anInset[2];
        }

        if (_anInsetSet[3])
        {
            left = _anInset[3];
        }

        // §4.1: with only one inset in an axis given, the area's default alignment goes toward that inset's edge.
        if (_anAreaDrivenX && double.IsNaN(left) != double.IsNaN(right))
        {
            _anModeX = 1;
            _anFracX = double.IsNaN(left) ? 1 : 0;
        }

        if (_anAreaDrivenY && double.IsNaN(top) != double.IsNaN(bottom))
        {
            _anModeY = 1;
            _anFracY = double.IsNaN(top) ? 1 : 0;
        }

        if (_anZeroX)
        {
            left = double.IsNaN(left) ? 0 : left;
            right = double.IsNaN(right) ? 0 : right;
            mlv = double.IsNaN(mlv) ? 0 : mlv;
            mrv = double.IsNaN(mrv) ? 0 : mrv;
        }

        if (_anZeroY)
        {
            top = double.IsNaN(top) ? 0 : top;
            bottom = double.IsNaN(bottom) ? 0 : bottom;
            mtv = double.IsNaN(mtv) ? 0 : mtv;
            mbv = double.IsNaN(mbv) ? 0 : mbv;
        }
    }

    /// <summary>
    /// Aligns the laid-out box within its inset-modified containing block (§4) and records its margin box and that block for the fallback
    /// test and <c>position-visibility</c>. <paramref name="x"/> and <paramref name="y"/> are relative to the parent fragment.
    /// </summary>
    private void AnchorPlace(ref double x, ref double y, in Rect bb, double ml, double mr, double mt, double mb, double left, double right, double top, double bottom,
        double px, double py, double cb0x, double cb0y, double cb0w, double cb0h, double cbx, double cby, double cbw, double cbh, bool cbRtl,
        AlignOverflowKind jOverflow, AlignOverflowKind aOverflow)
    {
        double imL = cbx + (double.IsNaN(left) ? 0 : left), imR = cbx + cbw - (double.IsNaN(right) ? 0 : right);
        double imT = cby + (double.IsNaN(top) ? 0 : top), imB = cby + cbh - (double.IsNaN(bottom) ? 0 : bottom);
        double mw = bb.Width + ml + mr, mh = bb.Height + mt + mb;
        double oL = cb0x, oR = cb0x + cb0w, oT = cb0y, oB = cb0y + cb0h;
        bool root = _anCbFrag < 0;
        bool scroller = root ? !_anIsFixed : ClipsOverflow(_out.BoxOf(_anCbFrag));
        if (root && _anIsFixed && _out.Count > 0)
        {
            // A fixed box can be scrolled to when it is outside the viewport: its limit is the root's whole scrollable overflow area.
            Rect ov = _out.OverflowOf(0);
            // Only the reachable side counts: content past the scroll origin (left of it, or above it) cannot be scrolled to.
            if (jOverflow == AlignOverflowKind.Default)
            {
                if (cbRtl)
                {
                    oL = Math.Min(oL, _ox[0] + ov.X);
                }
                else
                {
                    oR = Math.Max(oR, _ox[0] + ov.Right);
                }
            }

            if (aOverflow == AlignOverflowKind.Default)
            {
                oB = Math.Max(oB, _oy[0] + ov.Bottom);
            }
        }

        if (_anModeX != 0)
        {
            double pos = _anModeX == 2 ? ((_anDefL + _anDefR) / 2) - (mw / 2) : imL + ((imR - imL - mw) * _anFracX);
            pos = Limit(pos, mw, imL, imR, oL, oR, jOverflow, scroller && cbRtl, scroller && !cbRtl, !cbRtl);
            x = pos + ml - px;
        }

        if (_anModeY != 0)
        {
            double pos = _anModeY == 2 ? ((_anDefT + _anDefB) / 2) - (mh / 2) : imT + ((imB - imT - mh) * _anFracY);
            pos = Limit(pos, mh, imT, imB, oT, oB, aOverflow, false, scroller, true);
            y = pos + mt - py;
        }

        _anFitL = px + x - ml;
        _anFitR = px + x + bb.Width + mr;
        _anFitT = py + y - mt;
        _anFitB = py + y + bb.Height + mb;
        _anImL = imL;
        _anImR = imR;
        _anImT = imT;
        _anImB = imB;
        _anImNegative = imR < imL || imB < imT;
    }

    // CSS Box Alignment 3 §4.4.1.2: an absolutely positioned box aligned inside its inset-modified containing block stays inside it when it fits;
    // when it does not, it covers that block and may overflow it only within the overflow limit rect, the bounding rectangle of the block and the
    // original containing block, opened to infinity where a scroll container could scroll to reach the box. A box too big for the limit rect is
    // start-aligned in it. The keyword that allows overflow keeps the alignment as given.
    private static double Limit(double pos, double size, double imStart, double imEnd, double cbStart, double cbEnd, AlignOverflowKind kind, bool loOpen, bool hiOpen, bool startIsLo)
    {
        if (kind == AlignOverflowKind.Unsafe)
        {
            return pos;
        }

        const double eps = 0.001;
        if (imEnd >= imStart && size <= imEnd - imStart + eps)
        {
            return Math.Min(Math.Max(pos, imStart), imEnd - size);
        }

        double lo = loOpen ? double.NegativeInfinity : Math.Min(imStart, cbStart);
        double hi = hiOpen ? double.PositiveInfinity : Math.Max(imEnd, cbEnd);
        if (imEnd >= imStart && size <= hi - lo + eps)
        {
            double minPos = Math.Max(lo, imEnd - size), maxPos = Math.Min(imStart, hi - size);
            if (minPos <= maxPos)
            {
                return Math.Min(Math.Max(pos, minPos), maxPos);
            }
        }

        return startIsLo && !double.IsInfinity(lo) ? lo : (!double.IsInfinity(hi) ? hi - size : pos);
    }

    // ---- the fallback loop (§6.5) ----

    // The queue this resolution works through (see ResolveAbsolutesFrom): which entries are ready to be placed now.
    private int _pendFrom;
    private int _pendFirst = int.MinValue;
    private bool _pendIcb = true;
    private int _anEarlyDepth;

    private void ResolveOne(int e)
    {
        if (_abs[e].Resolved)
        {
            return;
        }

        RetargetToInlineBox(e);
        int box = _abs[e].Box;
        int cbBox = _abs[e].Cb >= 0 ? _out.BoxOf(_abs[e].Cb) : -1;
        Box c = _boxes.Make(box);
        AnchorStyle? an = c.Values.AnchorData;
        if (an is null || !an.UsesAnchors)
        {
            RecordPositioned(e);
            ResolveCore(e, in c.Values, null, NoTactics);
        }
        else
        {
            // Marked before the others are placed: one of them may look for its own earlier boxes, this one among them.
            _abs[e].Resolved = true;
            ResolveEarlierBoxes(e, box);
            ResolveAnchored(e, c, an);
        }

        _abs[e].Resolved = true;
        if ((uint)box < (uint)_anDone.Length)
        {
            _anDone[box] = _anGen;
            _anCbBox[box] = cbBox;
        }
    }

    // Anchor Positioning 1 §2.3: an anchor must be laid out before the box that uses it, so every queued positioned box that comes earlier
    // in tree order (and could therefore hold the anchor, or be it) is placed first. The queue is in discovery order, which differs from
    // tree order when a positioned box sits inside another one.
    private void ResolveEarlierBoxes(int e, int box)
    {
        if (_anEarlyDepth >= 32)
        {
            return;
        }

        EnsureAnchorIndex();

        for (int o = _pendFrom; o < Math.Min(_absCount, 4096); o++)
        {
            AbsEntry other = _abs[o];
            if (o == e || other.Resolved || other.Cb == int.MinValue || (ComesAfter(other.Box, box) && !ContainedDeeper(o, e)))
            {
                continue;
            }

            if (!(other.Cb >= _pendFirst || (_pendIcb && other.Cb == -1)))
            {
                continue;
            }

            _anEarlyDepth++;
            ResolveOne(o);
            _anEarlyDepth--;
            _abs[o].Cb = int.MinValue;
        }
    }

    // Whether one queued box is laid out in a containing block inside the other's: it is then an acceptable anchor wherever it stands in
    // tree order, and it can never anchor back.
    private bool ContainedDeeper(int inner, int outer)
    {
        int icb = _abs[inner].Cb >= 0 ? _out.BoxOf(_abs[inner].Cb) : -1;
        int ocb = _abs[outer].Cb >= 0 ? _out.BoxOf(_abs[outer].Cb) : -1;
        return icb >= 0 && icb != ocb && (ocb < 0 || IsDescendantOrSelf(icb, ocb));
    }

    // Records what the anchor functions and the option in use came to, for transitions, and gives the properties a running transition
    // holds the value the box's own style has.
    private void KeepResolved(int box, AnchorStyle an, ref ComputedValues lv)
    {
        if (AnchorScrollState is null)
        {
            return;
        }

        Box b = _boxes.Make(box);
        ref readonly ComputedValues own = ref b.Values;
        AnchorStyle? ownAnchor = own.AnchorData;
        int held = ownAnchor?.Held ?? 0;
        int node = _boxes.NodeIndexOf(box);
        if (node >= 0)
        {
            int generation = _boxes.Styled.GenerationOf(node);
            bool made = false;
            AnchoredValues.Entry? entry = ownAnchor is { Exprs: not null } or { Fallbacks.Length: > 0 }
                ? AnchorScrollState.Anchored.Of(node, generation, in own, out made)
                : AnchorScrollState.Anchored.Find(node, generation);
            if (entry is not null)
            {
                entry.Set = 0;
                for (int s = 0; s < AnchoredValues.Slots; s++)
                {
                    AnchorSlot slot = MapSlot(_anFrame, (AnchorSlot)s);
                    bool expression = an.ExprOf((AnchorSlot)s) is not null;
                    Length value = expression && slot <= AnchorSlot.Left
                        ? (double.IsNaN(_anInset[(int)slot]) ? Length.Auto : Length.FromPx(_anInset[(int)slot]))
                        : AnchoredValues.Get(in lv, slot);
                    if (expression || value != AnchoredValues.Get(in own, slot))
                    {
                        entry.Set |= 1 << s;
                        entry.Resolved[s] = value;
                    }

                    if (made)
                    {
                        entry.Shown[s] = (entry.Set & (1 << s)) != 0 ? value : AnchoredValues.Get(in own, slot);
                    }
                }
            }
        }

        for (int s = 0; held != 0 && s < AnchoredValues.Slots; s++)
        {
            if ((held & (1 << s)) != 0)
            {
                AnchorSlot slot = MapSlot(_anFrame, (AnchorSlot)s);
                AnchoredValues.Put(ref lv, slot, AnchoredValues.Get(in own, slot));
                if (slot <= AnchorSlot.Left)
                {
                    _anInsetSet[(int)slot] = false;
                }
            }
        }
    }

    private void ResolveAnchored(int e, Box c, AnchorStyle an)
    {
        EnsureAnchorIndex();
        TryOption[]? opts = an.Fallbacks;
        int n = opts is null ? 0 : Math.Min(opts.Length, MaxTryOptions);
        bool fit;
        if (n == 0)
        {
            _anOption = -1;
            ResolveCore(e, in c.Values, an, NoTactics);
            fit = Fits();
        }
        else
        {
            fit = ResolveFallbacks(e, c, an, n);
        }

        ApplyVisibility(e, c, an, fit);
    }

    // Anchor Positioning 1 §6.5: the option the box used when the page was last shown is tried first; then the others; and when none avoids
    // the overflow the box keeps that one, or its own styles when it has none.
    private bool ResolveFallbacks(int e, Box c, AnchorStyle an, int n)
    {
        PositionTryRules? rules = _boxes.Styled.PositionTryRules;
        PositionChoices.Choice? choice = null;
        FallbackSensitive style = default;
        int node = _boxes.NodeIndexOf(c.Index);
        if (node >= 0 && AnchorScrollState is not null)
        {
            choice = AnchorScrollState.PositionChoices.Of(node, _boxes.Styled.GenerationOf(node));
            int cb = _abs[e].Cb >= 0 ? _boxes.NodeIndexOf(_out.BoxOf(_abs[e].Cb)) : -1;
            style = FallbackSensitive.Of(in c.Values, an, cb);
        }

        int last = -1;
        bool recorded = choice is { Recorded: true } && choice.LastStyle == style && choice.Last < n
            && (ReferenceEquals(choice.LastRules, rules) || !NamesAnyOf(an, PositionTryRules.ChangedNames(choice.LastRules, rules)));
        if (recorded)
        {
            last = choice!.Last;
        }

        int used = last;
        bool fit = recorded && RunOption(e, c, an, last, keepIfFit: true);
        if (recorded && !fit)
        {
            // It no longer fits where it was anchored: it comes first again, anchored where its anchors show now.
            _anRecalculate = true;
            fit = RunOption(e, c, an, last, keepIfFit: true);
            _anRecalculate = false;
        }

        if (!fit && an.TryOrder == 0)
        {
            for (int i = -1; i < n && !fit; i++)
            {
                if ((!recorded || i != last) && (i < 0 || OptionFor(c, an, i) is not null))
                {
                    fit = RunOption(e, c, an, i, keepIfFit: true);
                    used = fit ? i : last;
                }
            }

            if (!fit)
            {
                // Nothing avoids the overflow. The box keeps its option and is anchored afresh, at where its anchors show now.
                _anRecalculate = true;
                RunOption(e, c, an, last, keepIfFit: true, always: true);
                _anRecalculate = false;
            }
        }
        else if (!fit)
        {
            // position-try-order: measure every option's inset-modified containing block, then take the first that fits in size order.
            double[] size = new double[n + 1];
            bool[] ok = new bool[n + 1];
            bool[] fits = new bool[n + 1];
            for (int i = -1; i < n; i++)
            {
                if (i >= 0 && OptionFor(c, an, i) is null)
                {
                    continue;
                }

                fits[i + 1] = RunOption(e, c, an, i, keepIfFit: false);
                ok[i + 1] = true;
                double w = Math.Max(0, _anImR - _anImL), h = Math.Max(0, _anImB - _anImT);
                size[i + 1] = an.TryOrder is 1 or 4 ? w : h;
            }

            int best = -1;
            double bestSize = double.NegativeInfinity;
            for (int k = 0; k <= n; k++)
            {
                if (ok[k] && fits[k] && size[k] > bestSize)
                {
                    best = k - 1;
                    bestSize = size[k];
                }
            }

            fit = best != -1 || fits[0];
            used = fit ? best : last;
            _anRecalculate = !fit;
            RunOption(e, c, an, used, keepIfFit: true, always: true);
            _anRecalculate = false;
        }

        if (choice is not null)
        {
            (choice.Used, choice.UsedStyle, choice.UsedRules) = (used, style, rules);
        }

        return fit;
    }

    private static bool NamesAnyOf(AnchorStyle an, HashSet<string>? names)
    {
        foreach (TryOption o in an.Fallbacks ?? [])
        {
            if (names is not null && o.Name is not null && names.Contains(o.Name))
            {
                return true;
            }
        }

        return false;
    }

    private void ResetFit()
    {
        _anFitL = _anFitT = _anFitR = _anFitB = 0;
        _anImL = _anImT = double.NegativeInfinity;
        _anImR = _anImB = double.PositiveInfinity;
        _anImNegative = false;
    }

    // §6.5: whether the box overflows is asked after its default scroll shift.
    private bool Fits()
    {
        const double eps = 0.01;
        double l = _anFitL, t = _anFitT, r = _anFitR, b = _anFitB;
        double iml = _anImL, imt = _anImT, imr = _anImR, imb = _anImB;
        if (_anDefault >= 0 && (_anShiftX != 0 || _anShiftY != 0))
        {
            int axes = CompensatedAxes();
            double sx = 0, sy = 0, sr = 0, sb = 0;
            ShiftByPageDistance((axes & 1) != 0 ? _anShiftX : 0, (axes & 2) != 0 ? _anShiftY : 0, ref sx, ref sy, ref sr, ref sb);
            l += sx;
            r += sx;
            t += sy;
            b += sy;

            // The block's edges that the anchor gave (a position area's lines at the anchor, anchor() insets) move with it;
            // the containing block's own edges stay.
            iml += (_anAnchoredEdges & 8) != 0 ? sx : 0;
            imr += (_anAnchoredEdges & 2) != 0 ? sx : 0;
            imt += (_anAnchoredEdges & 1) != 0 ? sy : 0;
            imb += (_anAnchoredEdges & 4) != 0 ? sy : 0;
        }

        return !_anImNegative && l >= iml - eps && r <= imr + eps && t >= imt - eps && b <= imb + eps;
    }

    // §3.3: the page axes (bit 0 horizontal, bit 1 vertical) in which the box follows its default anchor's scrolling: those where it is
    // aligned to that anchor (a position-area, anchor-center) or an inset refers to something that scrolls with it.
    private int CompensatedAxes()
    {
        int axes = _anRefAxes;
        if (_anAreaActive)
        {
            axes |= 3;
        }

        if (_anModeX == 2)
        {
            axes |= 1 << PageAxisOfFrameAxis(_anFrame, 0);
        }

        if (_anModeY == 2)
        {
            axes |= 1 << PageAxisOfFrameAxis(_anFrame, 1);
        }

        return axes;
    }

    /// <summary>Lays the box out with one position option; an option that does not fit is undone when <paramref name="keepIfFit"/> is set (or always, when not).</summary>
    private bool RunOption(int e, Box c, AnchorStyle an, int option, bool keepIfFit, bool always = false)
    {
        OptionStyle? os = option >= 0 ? OptionFor(c, an, option) : null;
        if (option >= 0 && os is null && !always)
        {
            return false;
        }

        _anOption = option;
        int frag = _abs[e].Frag;
        FragmentMark mark = _out.Mark(new Fragment(_out, frag));
        int absMark = _absCount;
        // A trial only measures: a flex box inside it lays out no content. So the option that is kept is laid out once more, outside a trial.
        _trialNesting += always ? 0 : 1;
        if (os is null)
        {
            ResolveCore(e, in c.Values, an, NoTactics);
        }
        else
        {
            int overrides = os.Declared != 0 ? OverrideInheritingDescendants(c, os) : 0;
            ResolveCore(e, in os.V, os.An, os.Tactics);
            RestoreOverrides(overrides);
        }

        _trialNesting -= always ? 0 : 1;
        bool fit = Fits();
        if (always)
        {
            return true;
        }

        _out.Truncate(mark);
        MemoTruncate(mark.Count);
        _frag.DropPlansFrom(mark.Count);
        _absCount = absMark;
        return fit && (!keepIfFit || RunOption(e, c, an, option, keepIfFit: true, always: true));
    }

    private int[] _scbStack = new int[64];
    private double[] _scbDx = new double[64];
    private double[] _scbDy = new double[64];
    private const int MaxScbFragments = 100_000;

    // The padding box of a scroll container grown to hold the in-flow content it overflows and the padding at the end of it (Overflow 3 §2.2),
    // in the container's frame. Relative offsets are taken back out: the area is the one the layout made, not where a box was moved to
    // afterwards. Boxes that are out of flow, and what a nested scroll container or clip holds, do not count.
    private void ScrollableContainingBlock(int cb, bool rtl, ref double cbx, ref double cby, ref double cbw, ref double cbh)
    {
        ref readonly ComputedValues cv = ref _boxes.Make(_out.BoxOf(cb)).Values;
        if (cv.OverflowX is OverflowKind.Visible or OverflowKind.Clip && cv.OverflowY is OverflowKind.Visible or OverflowKind.Clip)
        {
            return;
        }

        double x0 = cbx, y0 = cby, x1 = cbx + cbw, y1 = cby + cbh;
        double minX = double.PositiveInfinity, minY = double.PositiveInfinity, maxX = double.NegativeInfinity, maxY = double.NegativeInfinity;
        int top = 0, visited = 0;
        _scbStack[top] = cb;
        _scbDx[top] = 0;
        _scbDy[top] = 0;
        top++;
        while (top > 0 && visited < MaxScbFragments)
        {
            top--;
            int f = _scbStack[top];
            double dx = _scbDx[top], dy = _scbDy[top];
            for (int c = _out.FirstChildOf(f); c >= 0 && visited < MaxScbFragments; c = _out.NextSiblingOf(c))
            {
                visited++;
                int bi = _out.BoxOf(c);
                ref readonly ComputedValues v = ref bi >= 0 ? ref _boxes.Make(bi).Values : ref cv;
                if (bi >= 0 && v.Position is PositionKind.Absolute or PositionKind.Fixed)
                {
                    continue;
                }

                double cdx = dx, cdy = dy;
                if (bi >= 0 && v.Position == PositionKind.Relative)
                {
                    Rect pb = _out.BorderBoxOf(f);
                    RelativeOffset(in v, pb.Width, pb.Height, rtl, out double rx, out double ry);
                    cdx += rx;
                    cdy += ry;
                }

                Rect b = _out.BorderBoxOf(c);
                double l = _ox[c] - cdx, t = _oy[c] - cdy;
                minX = Math.Min(minX, l);
                minY = Math.Min(minY, t);
                maxX = Math.Max(maxX, l + b.Width);
                maxY = Math.Max(maxY, t + b.Height);
                bool clips = bi >= 0 && (v.OverflowX != OverflowKind.Visible || v.OverflowY != OverflowKind.Visible);
                if (!clips && _out.FirstChildOf(c) >= 0)
                {
                    if (top == _scbStack.Length)
                    {
                        Array.Resize(ref _scbStack, top * 2);
                        Array.Resize(ref _scbDx, top * 2);
                        Array.Resize(ref _scbDy, top * 2);
                    }

                    _scbStack[top] = c;
                    _scbDx[top] = cdx;
                    _scbDy[top] = cdy;
                    top++;
                }
            }
        }

        if (minX > maxX)
        {
            return;
        }

        Insets pad = _out.PaddingOf(cb);
        if (maxX + pad.Right > x1)
        {
            x1 = maxX + pad.Right;
        }

        if (maxY + pad.Bottom > y1)
        {
            y1 = maxY + pad.Bottom;
        }

        if (minX < x0)
        {
            x0 = minX - pad.Left;
        }

        if (minY < y0)
        {
            y0 = minY - pad.Top;
        }

        cbx = x0;
        cby = y0;
        cbw = x1 - x0;
        cbh = y1 - y0;
    }

    private static readonly string[] TryPropertyNames =
    [
        "top", "right", "bottom", "left", "margin-top", "margin-right", "margin-bottom", "margin-left",
        "width", "height", "min-width", "min-height", "max-width", "max-height",
        "align-self", "justify-self", "position-anchor", "position-area",
    ];

    private int[] _ovBox = new int[8];
    private int[] _ovOld = new int[8];
    private int _ovCount;
    private int[] _ovWork = new int[8];

    // CSS Cascade 5 §7.3: a descendant that sets a property to `inherit` takes the value of its parent, which under a fallback option is
    // the option's value. The cascade ran before layout chose the option, so the boxes that say `inherit` for a property the option's
    // rule sets get styles with the option's value for the duration of the trial. Returns the mark for RestoreOverrides.
    private int OverrideInheritingDescendants(Box c, OptionStyle os)
    {
        int mark = _ovCount;
        StyledTree st = _boxes.Styled;
        int work = 0;
        PushWork(ref work, c.Index);
        // _ovWork holds boxes whose children are still to be visited; each carries the style (as a row) their children inherit from.
        while (work > 0)
        {
            int p = _ovWork[--work];
            ComputedValues pv = p == c.Index ? os.V : _boxes.Styled.Styles[_boxes.StyleOf(p)];
            for (int ch = _boxes.FirstChildOf(p); ch >= 0; ch = _boxes.NextSiblingOf(ch))
            {
                int ni = _boxes.NodeIndexOf(ch);
                if (ni < 0)
                {
                    // An anonymous box passes the parent's values on to the boxes inside it.
                    PushWork(ref work, ch);
                    continue;
                }

                RecursiveAI.OneHtml.Css.ComputedStyle? cs = st.ComputedSourceOf(ni);
                if (cs is null)
                {
                    continue;
                }

                ComputedValues cv = _boxes.Styled.Styles[_boxes.StyleOf(ch)];
                bool any = false;
                for (int pi = 0; pi < TryProperties.Length; pi++)
                {
                    if ((os.Declared & (1u << pi)) != 0 && cs.IsExplicitInherit(TryPropertyNames[pi]))
                    {
                        _boxes.Styled.Styles.CopyProperty(TryProperties[pi], ref cv, in pv);
                        any = true;
                    }
                }

                if (!any)
                {
                    continue;
                }

                StyleId ns = _boxes.Styled.Styles.Derive(_boxes.StyleOf(ch), in cv);
                if (_ovCount == _ovBox.Length)
                {
                    Array.Resize(ref _ovBox, _ovCount * 2);
                    Array.Resize(ref _ovOld, _ovCount * 2);
                }

                _ovBox[_ovCount] = ch;
                _ovOld[_ovCount++] = _boxes.StyleOf(ch).Index;
                _boxes.SetStyleRow(ch, ns);
                PushWork(ref work, ch);
            }
        }

        return mark;
    }

    private void PushWork(ref int work, int box)
    {
        if (work == _ovWork.Length)
        {
            Array.Resize(ref _ovWork, work * 2);
        }

        _ovWork[work++] = box;
    }

    private void RestoreOverrides(int mark)
    {
        while (_ovCount > mark)
        {
            _ovCount--;
            _boxes.SetStyleRow(_ovBox[_ovCount], new StyleId(_ovOld[_ovCount]));
        }
    }

    private OptionStyle? OptionFor(Box c, AnchorStyle an, int index)
    {
        StyleId sid = _boxes.StyleOf(c.Index);
        PositionTryRules? rules = _boxes.Styled.PositionTryRules;
        if (_optionCache.TryGetValue((sid.Index, index), out OptionStyle? cached) && ReferenceEquals(cached?.Rules, rules)
            && (cached is null || ComputedValues.ValueEquals(in cached.Base, in c.Values)))
        {
            return cached;
        }

        TryOption option = an.Fallbacks![index];
        OptionStyle? built = BuildOption(c, sid, an, option, rules);
        if (option.Name is not null && rules is not null && rules.TryGet(option.Name, out PositionTryRule? read) && read.UsesVar)
        {
            // Boxes of one style can have other custom properties.
            return built;
        }

        if (_optionCache.Count > 4096)
        {
            _optionCache.Clear();
        }

        _optionCache[(sid.Index, index)] = built;
        return built;
    }

    private OptionStyle? BuildOption(Box c, StyleId sid, AnchorStyle baseAn, TryOption opt, PositionTryRules? rules)
    {
        ComputedValues v = c.Values;
        AnchorStyle an = baseAn.Clone();
        byte[] tactics = NoTactics;
        uint declared = 0;
        if (opt.IsArea)
        {
            an.Area = opt.Area;
        }
        else
        {
            if (opt.Name is not null)
            {
                if (rules is null || !rules.TryGet(opt.Name, out PositionTryRule? rule))
                {
                    return null; // an unknown name has no effect (§6.1)
                }

                int node = _boxes.NodeIndexOf(c.Index);
                StyleDeclaration.Source src = rule.GetSource(v.Direction == DirectionKind.Rtl, rule.UsesVar && node >= 0 ? _boxes.Styled.CustomOf(node) : null);
                ComputedValues cv = _boxes.Styled.Styles.ComputeDetached(src, sid, true);
                // The rule names physical sides, while layout reads the box through its flow frame; the rule is applied to the box's own
                // style and the frame view is made again.
                bool framed = _boxes.ViewsOn;
                ComputedValues target = framed ? _boxes.Styled.Styles[_boxes.PhysicalStyleOf(c.Index)] : v;
                for (int pi = 0; pi < TryProperties.Length; pi++)
                {
                    PropertyId id = TryProperties[pi];
                    if (rule.Declares(id))
                    {
                        declared |= 1u << pi;
                        _boxes.Styled.Styles.CopyProperty(id, ref target, in cv);
                    }
                }

                v = framed ? ComputedValues.ToFrame(in target, v.Frame) : target;
                an = (v.AnchorData ?? AnchorStyle.Default).Clone();
            }

            tactics = opt.Tactics;
            bool cbRtl = ContainingRtl(c);
            foreach (byte t in tactics)
            {
                ApplyTactic(ref v, an, t, cbRtl, v.Frame);
            }
        }

        v.AnchorData = an;
        return new OptionStyle { Base = c.Values, V = v, An = an, Tactics = tactics, Rules = rules, Declared = declared };
    }

    private static bool ContainingRtl(Box c)
    {
        Box p = c.Parent;
        return !p.IsNull && p.Values.Direction == DirectionKind.Rtl;
    }

    private static readonly PropertyId[] TryProperties =
    [
        PropertyId.Top, PropertyId.Right, PropertyId.Bottom, PropertyId.Left,
        PropertyId.MarginTop, PropertyId.MarginRight, PropertyId.MarginBottom, PropertyId.MarginLeft,
        PropertyId.Width, PropertyId.Height, PropertyId.MinWidth, PropertyId.MinHeight, PropertyId.MaxWidth, PropertyId.MaxHeight,
        PropertyId.AlignSelf, PropertyId.JustifySelf, PropertyId.PositionAnchor, PropertyId.PositionArea,
    ];

    // ---- try tactics (§6.5.2) ----

    private static AlignKind MirrorAlign(AlignKind k) => k switch
    {
        AlignKind.Start => AlignKind.End,
        AlignKind.End => AlignKind.Start,
        AlignKind.FlexStart => AlignKind.FlexEnd,
        AlignKind.FlexEnd => AlignKind.FlexStart,
        AlignKind.SelfStart => AlignKind.SelfEnd,
        AlignKind.SelfEnd => AlignKind.SelfStart,
        AlignKind.Left => AlignKind.Right,
        AlignKind.Right => AlignKind.Left,
        _ => k,
    };

    // Swaps the expressions of two sides or sizes of the frame; they are stored under the property as written, which a vertical frame turns.
    private static void SwapExprs(AnchorStyle an, FlowFrame frame, AnchorSlot a, AnchorSlot b, bool flipH, bool flipV, bool transpose)
    {
        AnchorSlot pa = MapSlot(frame, a), pb = MapSlot(frame, b);
        AnchorExpr? ea = an.ExprOf(pa), eb = an.ExprOf(pb);
        an.SetExpr(pa, eb?.Flipped(flipH, flipV, transpose));
        an.SetExpr(pb, ea?.Flipped(flipH, flipV, transpose));
    }

    private static void ApplyTactic(ref ComputedValues v, AnchorStyle an, byte tactic, bool containingRtl, FlowFrame frame)
    {
        bool framed = frame != FlowFrame.HorizontalTb;
        switch (tactic)
        {
            case TryOption.FlipInline:
                SwapX(ref v, an, frame);
                break;
            case TryOption.FlipX:
                // flip-x flips the page's horizontal axis, which is the frame's vertical one in a vertical frame.
                if (framed) { SwapY(ref v, an, frame); } else { SwapX(ref v, an, frame); }
                break;
            case TryOption.FlipBlock:
                SwapY(ref v, an, frame);
                break;
            case TryOption.FlipY:
                if (framed) { SwapX(ref v, an, frame); } else { SwapY(ref v, an, frame); }
                break;
            default:
                Transpose(ref v, an, frame);
                if (containingRtl)
                {
                    SwapX(ref v, an, frame);
                    SwapY(ref v, an, frame);
                }

                break;
        }
    }

    private static void SwapX(ref ComputedValues v, AnchorStyle an, FlowFrame frame)
    {
        bool h = frame == FlowFrame.HorizontalTb;
        (v.Left, v.Right) = (v.Right, v.Left);
        (v.MarginLeft, v.MarginRight) = (v.MarginRight, v.MarginLeft);
        SwapExprs(an, frame, AnchorSlot.Left, AnchorSlot.Right, h, !h, false);
        SwapExprs(an, frame, AnchorSlot.MarginLeft, AnchorSlot.MarginRight, h, !h, false);
        v.JustifySelf = MirrorAlign(v.JustifySelf);
    }

    private static void SwapY(ref ComputedValues v, AnchorStyle an, FlowFrame frame)
    {
        bool h = frame == FlowFrame.HorizontalTb;
        (v.Top, v.Bottom) = (v.Bottom, v.Top);
        (v.MarginTop, v.MarginBottom) = (v.MarginBottom, v.MarginTop);
        SwapExprs(an, frame, AnchorSlot.Top, AnchorSlot.Bottom, !h, h, false);
        SwapExprs(an, frame, AnchorSlot.MarginTop, AnchorSlot.MarginBottom, !h, h, false);
        v.AlignSelf = MirrorAlign(v.AlignSelf);
    }

    private static void Transpose(ref ComputedValues v, AnchorStyle an, FlowFrame frame)
    {
        // The keywords inside the expressions are rewritten for the page's own axes only; in a vertical frame the swap of the frame's axes
        // is not the page's transposition, and the keywords are left as written.
        bool t = frame == FlowFrame.HorizontalTb;
        (v.Top, v.Left) = (v.Left, v.Top);
        (v.Bottom, v.Right) = (v.Right, v.Bottom);
        (v.MarginTop, v.MarginLeft) = (v.MarginLeft, v.MarginTop);
        (v.MarginBottom, v.MarginRight) = (v.MarginRight, v.MarginBottom);
        (v.Width, v.Height) = (v.Height, v.Width);
        (v.MinWidth, v.MinHeight) = (v.MinHeight, v.MinWidth);
        (v.MaxWidth, v.MaxHeight) = (v.MaxHeight, v.MaxWidth);
        SwapExprs(an, frame, AnchorSlot.Top, AnchorSlot.Left, false, false, t);
        SwapExprs(an, frame, AnchorSlot.Bottom, AnchorSlot.Right, false, false, t);
        SwapExprs(an, frame, AnchorSlot.MarginTop, AnchorSlot.MarginLeft, false, false, t);
        SwapExprs(an, frame, AnchorSlot.MarginBottom, AnchorSlot.MarginRight, false, false, t);
        SwapExprs(an, frame, AnchorSlot.Width, AnchorSlot.Height, false, false, t);
        SwapExprs(an, frame, AnchorSlot.MinWidth, AnchorSlot.MinHeight, false, false, t);
        SwapExprs(an, frame, AnchorSlot.MaxWidth, AnchorSlot.MaxHeight, false, false, t);
        (v.JustifySelf, v.AlignSelf) = (v.AlignSelf, v.JustifySelf);
        (v.JustifySelfOverflow, v.AlignSelfOverflow) = (v.AlignSelfOverflow, v.JustifySelfOverflow);
        (an.JustifyAnchorCenter, an.AlignAnchorCenter) = (an.AlignAnchorCenter, an.JustifyAnchorCenter);
    }

    // ---- position-visibility (§6.6) ----

    private void ApplyVisibility(int e, Box c, AnchorStyle an, bool fit)
    {
        bool hidden = false;
        byte flags = an.Visibility;
        bool anchorBoxMissing = _anDefaultMissing || (_anStyle is not null && _anStyle.Area.IsSet && _anDefault < 0 && _anDefault != -2);
        if ((flags & AnchorStyle.VisAnchorValid) != 0 && anchorBoxMissing)
        {
            hidden = true;
        }

        if ((flags & AnchorStyle.VisNoOverflow) != 0 && !fit)
        {
            hidden = true;
        }

        if (!hidden && (flags & AnchorStyle.VisAnchorVisible) != 0 && _anDefault >= 0 && AnchorIsInvisible(_anDefault, c.Index))
        {
            hidden = true;
        }

        // §3.3 default scroll shift.
        if (_anDefault >= 0)
        {
            int axes = CompensatedAxes();
            if (axes != 0 || _anScrolls)
            {
                _out.SetScrollShift(_abs[e].Frag, _anDefault, axes, _anScrollX, _anScrollY);
            }
        }

        if (hidden)
        {
            var f = new Fragment(_out, _abs[e].Frag);
            _out.SetTraits(f, (FragmentTraits)(_out.TraitsOf(f.Index) | (byte)FragmentTraits.Hidden));
        }
    }

    // §6.6: the anchor is invisible, or fully clipped by a box between it and the positioned box's containing block.
    private bool AnchorIsInvisible(int anchor, int query)
    {
        if (_boxes.Make(anchor).Values.Visibility != VisibilityKind.Visible)
        {
            return true;
        }

        if (!RectOfBox(anchor, out double l, out double t, out double r, out double b))
        {
            return false;
        }

        int anchorFragment = AnchorScrollState is null ? -1 : _out.FirstFragmentOfBox(anchor);

        // Only the boxes on the anchor's containing block chain clip it: an absolutely positioned box escapes the ones in between.
        PositionKind held = _boxes.Make(anchor).Values.Position;
        for (int x = anchor; x >= 0; x = _boxes.ParentOf(x))
        {
            bool clipper = false;
            if (x != anchor)
            {
                ref readonly ComputedValues xv = ref _boxes.Make(x).Values;
                bool holdsFixed = xv.CreatesTransformContext || xv.CreatesFilterContainingBlock;
                clipper = held switch
                {
                    PositionKind.Fixed => holdsFixed,
                    PositionKind.Absolute => holdsFixed || xv.Position != PositionKind.Static,
                    _ => true,
                };
                if (clipper)
                {
                    held = xv.Position;
                }
            }

            if (x != anchor && x == query)
            {
                break;
            }

            // A positioned anchor, or one inside a positioned box, that was itself hidden hides what hangs on it.
            if (_out.AnyHidden && _out.FirstFragmentOfBox(x) is int own and >= 0 && (_out.TraitsOf(own) & (byte)FragmentTraits.Hidden) != 0)
            {
                return true;
            }

            // What the viewport scrolls (the root, and the box whose overflow it took) clips nothing inside the document.
            if (clipper && x != _vpSource && _boxes.ParentOf(x) >= 0 && ClipsOverflow(x) && !IsContainingBlockOf(x, query))
            {
                int f = _out.FirstFragmentOfBox(x);
                if (f >= 0)
                {
                    Rect bb = _out.BorderBoxOf(f);
                    Insets bd = _out.BorderOf(f);
                    double cl = _ox[f] + bd.Left, ct = _oy[f] + bd.Top, cr = _ox[f] + bb.Width - bd.Right, cb = _oy[f] + bb.Height - bd.Bottom;
                    double dx = 0, dy = 0;
                    if (anchorFragment >= 0)
                    {
                        // Where scrolling has carried the anchor within this clipper.
                        AnchorScroll.Of(_out, AnchorScrollState!, anchorFragment, _out.ParentOf(f), false, _vpSource, _icbW, _icbH, out dx, out dy, layingOut: true, turned: _anFrame != FlowFrame.HorizontalTb);
                    }

                    double sl = l, st = t, sr = r, sb = b;
                    ShiftByPageDistance(dx, dy, ref sl, ref st, ref sr, ref sb);
                    double il = Math.Max(sl, cl), it = Math.Max(st, ct), ir = Math.Min(sr, cr), ib = Math.Min(sb, cb);
                    bool zeroArea = r - l <= 0 || b - t <= 0;
                    if (ir < il || ib < it || (!zeroArea && (ir <= il || ib <= it)))
                    {
                        return true;
                    }
                }
            }
        }

        return false;
    }

    private bool ClipsOverflow(int box)
    {
        ref readonly ComputedValues v = ref _boxes.Make(box).Values;
        return v.OverflowX != OverflowKind.Visible || v.OverflowY != OverflowKind.Visible;
    }

    // Whether box is the containing block of the positioned box (or above it): clipping there is not "intervening".
    private bool IsContainingBlockOf(int box, int query)
    {
        int cbFrag = -2; // not a positioned box that is being placed
        for (int e = 0; e < _absCount; e++)
        {
            if (_abs[e].Box == query)
            {
                cbFrag = _abs[e].Cb;
                break;
            }
        }

        if (cbFrag < 0)
        {
            // Every clipping box in the document is inside the initial containing block.
            return cbFrag == -2;
        }

        int cbBox = _out.BoxOf(cbFrag);
        return IsDescendantOrSelf(cbBox, box);
    }
}
