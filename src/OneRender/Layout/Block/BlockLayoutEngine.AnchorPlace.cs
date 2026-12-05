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
        _anDefaultMissing = false;
        _anAnyAnchorUsed = false;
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

            var slot = (AnchorSlot)s;
            double basis = slot is AnchorSlot.Top or AnchorSlot.Bottom or AnchorSlot.Height or AnchorSlot.MinHeight or AnchorSlot.MaxHeight ? cbh : cbw;
            double val = ex.Eval(_anEnv, slot, basis);
            switch (slot)
            {
                case AnchorSlot.Top:
                case AnchorSlot.Right:
                case AnchorSlot.Bottom:
                case AnchorSlot.Left:
                    _anInset[s] = val;
                    _anInsetSet[s] = true;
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
        _ = cbRtl;
        double imL = cbx + (double.IsNaN(left) ? 0 : left), imR = cbx + cbw - (double.IsNaN(right) ? 0 : right);
        double imT = cby + (double.IsNaN(top) ? 0 : top), imB = cby + cbh - (double.IsNaN(bottom) ? 0 : bottom);
        double mw = bb.Width + ml + mr, mh = bb.Height + mt + mb;
        if (_anModeX != 0)
        {
            double pos = _anModeX == 2 ? ((_anDefL + _anDefR) / 2) - (mw / 2) : imL + ((imR - imL - mw) * _anFracX);
            pos = Limit(pos, mw, imL, imR, cb0x, cb0x + cb0w, jOverflow);
            x = pos + ml - px;
        }

        if (_anModeY != 0)
        {
            double pos = _anModeY == 2 ? ((_anDefT + _anDefB) / 2) - (mh / 2) : imT + ((imB - imT - mh) * _anFracY);
            pos = Limit(pos, mh, imT, imB, cb0y, cb0y + cb0h, aOverflow);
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

    // CSS Box Alignment 3 §4.4: the default (unsafe with scroll-safety limits) alignment may overflow the alignment container, but a box
    // that fits the original containing block is kept inside it; `safe` falls back to the start edge.
    private static double Limit(double pos, double size, double imStart, double imEnd, double cbStart, double cbEnd, AlignOverflowKind kind)
    {
        bool overflows = pos < imStart - 0.001 || pos + size > imEnd + 0.001;
        if (!overflows)
        {
            return pos;
        }

        if (kind == AlignOverflowKind.Safe)
        {
            return imStart;
        }

        if (kind == AlignOverflowKind.Unsafe)
        {
            return pos;
        }

        double hi = cbEnd - size;
        return hi >= cbStart ? Math.Min(Math.Max(pos, cbStart), hi) : pos;
    }

    // ---- the fallback loop (§6.5) ----

    private void ResolveOne(int e)
    {
        int box = _abs[e].Box;
        Box c = _boxes.Make(box);
        AnchorStyle? an = c.Values.AnchorData;
        if (an is null || !an.UsesAnchors)
        {
            ResolveCore(e, in c.Values, null, NoTactics);
        }
        else
        {
            ResolveAnchored(e, c, an);
        }

        if ((uint)box < (uint)_anDone.Length)
        {
            _anDone[box] = _anGen;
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
            ResolveCore(e, in c.Values, an, NoTactics);
            fit = Fits();
        }
        else if (an.TryOrder == 0)
        {
            fit = RunOption(e, c, an, -1, keepIfFit: true);
            for (int i = 0; i < n && !fit; i++)
            {
                if (OptionFor(c, an, i) is not null)
                {
                    fit = RunOption(e, c, an, i, keepIfFit: true);
                }
            }

            if (!fit)
            {
                // Nothing avoids the overflow: the box keeps its own styles.
                ResolveCore(e, in c.Values, an, NoTactics);
            }
        }
        else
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
            if (best >= 0)
            {
                RunOption(e, c, an, best, keepIfFit: true);
            }
            else
            {
                ResolveCore(e, in c.Values, an, NoTactics);
            }
        }

        ApplyVisibility(e, c, an, fit);
    }

    private void ResetFit()
    {
        _anFitL = _anFitT = _anFitR = _anFitB = 0;
        _anImL = _anImT = double.NegativeInfinity;
        _anImR = _anImB = double.PositiveInfinity;
        _anImNegative = false;
    }

    private bool Fits()
    {
        const double eps = 0.01;
        return !_anImNegative && _anFitL >= _anImL - eps && _anFitR <= _anImR + eps && _anFitT >= _anImT - eps && _anFitB <= _anImB + eps;
    }

    /// <summary>Lays the box out with one position option; an option that does not fit is undone when <paramref name="keepIfFit"/> is set (or always, when not).</summary>
    private bool RunOption(int e, Box c, AnchorStyle an, int option, bool keepIfFit)
    {
        OptionStyle? os = option >= 0 ? OptionFor(c, an, option) : null;
        if (option >= 0 && os is null)
        {
            return false;
        }

        int frag = _abs[e].Frag;
        FragmentMark mark = _out.Mark(new Fragment(_out, frag));
        int absMark = _absCount;
        _trialNesting++;
        if (os is null)
        {
            ResolveCore(e, in c.Values, an, NoTactics);
        }
        else
        {
            ResolveCore(e, in os.V, os.An, os.Tactics);
        }

        _trialNesting--;
        bool fit = Fits();
        if (fit && keepIfFit)
        {
            return true;
        }

        _out.Truncate(mark);
        MemoTruncate(mark.Count);
        _frag.DropPlansFrom(mark.Count);
        _absCount = absMark;
        return fit;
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

        OptionStyle? built = BuildOption(c, sid, an, an.Fallbacks![index], rules);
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

                StyleDeclaration.Source src = rule.GetSource(v.Direction == DirectionKind.Rtl);
                ComputedValues cv = _boxes.Styled.Styles.ComputeDetached(src, sid, true);
                foreach (PropertyId id in TryProperties)
                {
                    if (rule.Declares(id))
                    {
                        _boxes.Styled.Styles.CopyProperty(id, ref v, in cv);
                    }
                }

                an = (v.AnchorData ?? AnchorStyle.Default).Clone();
            }

            tactics = opt.Tactics;
            bool cbRtl = ContainingRtl(c);
            foreach (byte t in tactics)
            {
                ApplyTactic(ref v, an, t, cbRtl);
            }
        }

        v.AnchorData = an;
        return new OptionStyle { Base = c.Values, V = v, An = an, Tactics = tactics, Rules = rules };
    }

    private bool ContainingRtl(Box c)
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

    private static void SwapExprs(AnchorStyle an, AnchorSlot a, AnchorSlot b, bool swapX, bool swapY, bool transpose)
    {
        AnchorExpr? ea = an.ExprOf(a), eb = an.ExprOf(b);
        an.SetExpr(a, eb?.Flipped(swapX, swapY, transpose));
        an.SetExpr(b, ea?.Flipped(swapX, swapY, transpose));
    }

    private static void ApplyTactic(ref ComputedValues v, AnchorStyle an, byte tactic, bool containingRtl)
    {
        switch (tactic)
        {
            case TryOption.FlipInline:
            case TryOption.FlipX:
                SwapX(ref v, an);
                break;
            case TryOption.FlipBlock:
            case TryOption.FlipY:
                SwapY(ref v, an);
                break;
            default:
                Transpose(ref v, an);
                if (containingRtl)
                {
                    SwapX(ref v, an);
                    SwapY(ref v, an);
                }

                break;
        }
    }

    private static void SwapX(ref ComputedValues v, AnchorStyle an)
    {
        (v.Left, v.Right) = (v.Right, v.Left);
        (v.MarginLeft, v.MarginRight) = (v.MarginRight, v.MarginLeft);
        SwapExprs(an, AnchorSlot.Left, AnchorSlot.Right, true, false, false);
        SwapExprs(an, AnchorSlot.MarginLeft, AnchorSlot.MarginRight, true, false, false);
        v.JustifySelf = MirrorAlign(v.JustifySelf);
    }

    private static void SwapY(ref ComputedValues v, AnchorStyle an)
    {
        (v.Top, v.Bottom) = (v.Bottom, v.Top);
        (v.MarginTop, v.MarginBottom) = (v.MarginBottom, v.MarginTop);
        SwapExprs(an, AnchorSlot.Top, AnchorSlot.Bottom, false, true, false);
        SwapExprs(an, AnchorSlot.MarginTop, AnchorSlot.MarginBottom, false, true, false);
        v.AlignSelf = MirrorAlign(v.AlignSelf);
    }

    private static void Transpose(ref ComputedValues v, AnchorStyle an)
    {
        (v.Top, v.Left) = (v.Left, v.Top);
        (v.Bottom, v.Right) = (v.Right, v.Bottom);
        (v.MarginTop, v.MarginLeft) = (v.MarginLeft, v.MarginTop);
        (v.MarginBottom, v.MarginRight) = (v.MarginRight, v.MarginBottom);
        (v.Width, v.Height) = (v.Height, v.Width);
        (v.MinWidth, v.MinHeight) = (v.MinHeight, v.MinWidth);
        (v.MaxWidth, v.MaxHeight) = (v.MaxHeight, v.MaxWidth);
        SwapExprs(an, AnchorSlot.Top, AnchorSlot.Left, false, false, true);
        SwapExprs(an, AnchorSlot.Bottom, AnchorSlot.Right, false, false, true);
        SwapExprs(an, AnchorSlot.MarginTop, AnchorSlot.MarginLeft, false, false, true);
        SwapExprs(an, AnchorSlot.MarginBottom, AnchorSlot.MarginRight, false, false, true);
        SwapExprs(an, AnchorSlot.Width, AnchorSlot.Height, false, false, true);
        SwapExprs(an, AnchorSlot.MinWidth, AnchorSlot.MinHeight, false, false, true);
        SwapExprs(an, AnchorSlot.MaxWidth, AnchorSlot.MaxHeight, false, false, true);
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

        // A positioned anchor that was itself hidden hides what hangs on it.
        for (int x = anchor; x >= 0; x = _boxes.ParentOf(x))
        {
            if (x != anchor && x == query)
            {
                break;
            }

            if (x != anchor && ClipsOverflow(x) && !IsContainingBlockOf(x, query))
            {
                int f = _out.FirstFragmentOfBox(x);
                if (f >= 0)
                {
                    Rect bb = _out.BorderBoxOf(f);
                    Insets bd = _out.BorderOf(f);
                    double cl = _ox[f] + bd.Left, ct = _oy[f] + bd.Top, cr = _ox[f] + bb.Width - bd.Right, cb = _oy[f] + bb.Height - bd.Bottom;
                    double il = Math.Max(l, cl), it = Math.Max(t, ct), ir = Math.Min(r, cr), ib = Math.Min(b, cb);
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
        int cbFrag = -1;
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
            return true;
        }

        int cbBox = _out.BoxOf(cbFrag);
        return IsDescendantOrSelf(cbBox, box);
    }
}
