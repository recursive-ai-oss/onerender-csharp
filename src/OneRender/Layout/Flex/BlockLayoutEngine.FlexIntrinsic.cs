using OneRender.Style;
using OneRender.Tree;

namespace OneRender.Layout;

public sealed partial class BlockLayoutEngine
{
    private static bool IsFlexItemBox(Box c) =>
        c.Kind is BoxKind.Container or BoxKind.Replaced
        && (c.Flags & BoxTraits.OutsideMarker) == 0
        && c.Values.Position is not (PositionKind.Absolute or PositionKind.Fixed);

    /// <summary>
    /// 0 for a block container; 1 for a single-line row, 2 for a wrapping row and 3 for a column flex container; 4 and 5 for a wrapping row and a
    /// column that balance their lines over a minimum line count above one (<paramref name="lines"/> is that count).
    /// </summary>
    private byte FlexIntrinsicKind(Box b, out int lines, out double mainLimit)
    {
        lines = 0;
        mainLimit = double.NaN;
        if (b.Kind != BoxKind.Container || b.Context != FormattingContext.Flex)
        {
            return 0;
        }

        ref readonly ComputedValues v = ref b.Values;
        bool balanced = v.FlexWrap is FlexWrapKind.Balance or FlexWrapKind.BalanceReverse && v.Ext.FlexLineCountM1 > 0;
        if (balanced)
        {
            lines = v.Ext.FlexLineCountM1 + 1;
        }

        if (v.FlexDirection is FlexDirectionKind.Column or FlexDirectionKind.ColumnReverse)
        {
            if (balanced)
            {
                return 5;
            }

            if (v.FlexWrap != FlexWrapKind.NoWrap)
            {
                // Flexbox 1 section 9.9.2: a wrapping column is as wide as the lines its items make in the block size it has, which is its height or
                // else its maximum height when that is a length.
                NotePercentBasis(b.Index, PercentBasisSignature(b));
                if (DefiniteContentHeight(b, 0, out mainLimit)
                    || ((v.MaxHeight.IsPx || v.MaxHeight.Kind == LengthKind.Percent) && DefiniteContentHeight(b, 0, out mainLimit, v.MaxHeight)))
                {
                    return 6;
                }

                mainLimit = double.NaN;
            }

            return 3;
        }

        return v.FlexWrap == FlexWrapKind.NoWrap ? (byte)1 : balanced ? (byte)4 : (byte)2;
    }

    private static double FlexIntrinsicCrossGap(Box b)
    {
        if (b.Kind != BoxKind.Container || b.Context != FormattingContext.Flex)
        {
            return 0;
        }

        ref readonly ComputedValues v = ref b.Values;
        bool row = v.FlexDirection is FlexDirectionKind.Row or FlexDirectionKind.RowReverse;
        Length g = row ? v.RowGap : v.ColumnGap;
        return g.Kind == LengthKind.Px ? Math.Max(0, g.Value) : 0;
    }

    // Percentage gaps count as zero in intrinsic sizes (Box Alignment 3 §8.3).
    private static double FlexIntrinsicGap(Box b)
    {
        if (b.Kind != BoxKind.Container || b.Context != FormattingContext.Flex)
        {
            return 0;
        }

        ref readonly ComputedValues v = ref b.Values;
        bool row = v.FlexDirection is FlexDirectionKind.Row or FlexDirectionKind.RowReverse;
        Length g = row ? v.ColumnGap : v.RowGap;
        return g.Kind == LengthKind.Px ? Math.Max(0, g.Value) : 0;
    }

    // Flexbox §9.8 and CSS Sizing 4 §5.1: an item with a preferred ratio, an auto width and a stretched height in a single-line row whose
    // height is definite has the container's inner height as its definite height, and the ratio turns that into the width it contributes.
    private void StretchedRatioWidth(ref IntrinsicFrame parent, Box child, in ComputedValues v, ref double minC, ref double maxC)
    {
        Box container = _boxes.Make(parent.Box);
        ref readonly ComputedValues cv = ref container.Values;
        AlignKind a = v.AlignSelf == AlignKind.Auto ? cv.AlignItems : v.AlignSelf;
        if (a is not (AlignKind.Normal or AlignKind.Stretch) || v.MarginTop.IsAuto || v.MarginBottom.IsAuto
            || cv.WritingMode != WritingModeKind.HorizontalTb)
        {
            return;
        }

        NotePercentBasis(container.Index, PercentBasisSignature(container));
        if (!DefiniteContentHeight(container, 0, out double inner))
        {
            return;
        }

        double mv = (v.MarginTop.IsPx ? v.MarginTop.Value : 0) + (v.MarginBottom.IsPx ? v.MarginBottom.Value : 0);
        double pv = v.BorderTopWidth + v.BorderBottomWidth + BlockPad(v.PaddingTop, 0) + BlockPad(v.PaddingBottom, 0);
        double ph = FixedPadding(child.Index, in v);
        bool box = v.BoxSizing == BoxSizingKind.BorderBox && !v.AspectRatioAuto;
        double outerH = Math.Max(0, inner - mv);
        double h = Clamp(Math.Max(0, outerH - pv), v.MinHeight.IsPx ? v.MinHeight.Value : 0, v.MaxHeight.IsPx ? v.MaxHeight.Value : double.PositiveInfinity);
        double w = box ? Math.Max(0, (h + pv) * v.AspectRatio - ph) : Math.Max(0, h * v.AspectRatio);
        double outer = w + ph + (v.MarginLeft.IsPx ? v.MarginLeft.Value : 0) + (v.MarginRight.IsPx ? v.MarginRight.Value : 0);
        // A scroll container too: the width comes from the definite height, not from content that would be scrolled.
        minC = Math.Max(minC, outer);
        maxC = Math.Max(maxC, outer);
    }

    /// <summary>
    /// Flexbox §9.9: an item's contribution is its outer size, held to its flex base size from above when it cannot grow and from below
    /// when it cannot shrink; a single-line row adds the contributions, a wrapping row breaks everywhere for min-content and never for
    /// max-content, and a column takes the widest item.
    /// </summary>
    private void MergeFlex(ref IntrinsicFrame parent, Box child, double minC, double maxC)
    {
        ref readonly ComputedValues v = ref child.Values;
        if (v.Visibility == VisibilityKind.Collapse)
        {
            // Flexbox §4.4 and §9.4 step 11: a collapsed item is ignored entirely, so it adds neither size nor a gap.
            return;
        }

        if (parent.Flex == 1 && v.AspectRatio > 0 && child.Kind == BoxKind.Container && v.Height.IsAuto && v.Width.IsAuto)
        {
            StretchedRatioWidth(ref parent, child, in v, ref minC, ref maxC);
        }

        double baseOuter = maxC;
        bool definiteBasis = false;
        if (parent.Flex is not (3 or 5 or 6) && !v.FlexBasisContent && v.FlexBasis.IsPx)
        {
            double ph = FixedPadding(child.Index, in v);
            double edges = ph + v.MarginLeft.Resolve(0) + v.MarginRight.Resolve(0);
            double inner = v.BoxSizing == BoxSizingKind.BorderBox ? v.FlexBasis.Value - ph : v.FlexBasis.Value;
            baseOuter = Math.Max(0, inner) + edges;
            // The flex base size is held by max-width and min-width lengths (Flexbox section 9.9.1: the contribution uses the clamped size).
            double sideMargins = v.MarginLeft.Resolve(0) + v.MarginRight.Resolve(0);
            double boxEdges = v.BoxSizing == BoxSizingKind.BorderBox ? 0 : ph;
            if (v.MaxWidth.IsPx)
            {
                baseOuter = Math.Min(baseOuter, Math.Max(0, v.MaxWidth.Value) + boxEdges + sideMargins);
            }

            if (v.MinWidth.IsPx)
            {
                baseOuter = Math.Max(baseOuter, Math.Max(0, v.MinWidth.Value) + boxEdges + sideMargins);
            }

            definiteBasis = true;
            if (v.MinWidth.Kind == LengthKind.Auto && v.Width.Kind == LengthKind.Auto && !v.IsScrollContainer)
            {
                // Flexbox §4.5: the automatic minimum size (its min-content size) keeps the item from contributing less than that.
                baseOuter = Math.Max(baseOuter, minC);
            }
        }

        // Probe (Chrome 156, testdata/forms-probes/avatar/b): an item whose flex base size is its max-content size contributes its own
        // min-content size to a min-content measurement even when it cannot shrink, so `flex: none` does not hold it at its max-content.
        // Only a definite basis (a length) holds the contribution from below.
        if (v.FlexShrink == 0 && definiteBasis)
        {
            minC = Math.Max(minC, baseOuter);
        }

        if (v.FlexGrow == 0)
        {
            maxC = Math.Min(maxC, baseOuter);
        }

        if (v.FlexShrink == 0 && definiteBasis)
        {
            // Flexbox section 9.9.1: an item that cannot shrink contributes at least its flex base size to a max-content size as well.
            maxC = Math.Max(maxC, baseOuter);
        }

        minC = Math.Min(minC, maxC);
        double lastTrim = 0;
        ref readonly ComputedValues cv = ref _boxes.Make(parent.Box).Values;
        if (cv.Ext.MarginTrim != 0 && v.Position is not (PositionKind.Absolute or PositionKind.Fixed))
        {
            // CSS Box 4 section 3.3: the margins of the items at the container's content edges are not part of what it needs.
            PhysicalMarginTrim(in cv, out bool trimTop, out bool trimRight, out bool trimBottom, out bool trimLeft);
            double ml = v.MarginLeft.IsPx ? v.MarginLeft.Value : 0, mr = v.MarginRight.IsPx ? v.MarginRight.Value : 0;
            bool wrap = cv.FlexWrap != FlexWrapKind.NoWrap;
            if (parent.Flex is 3 or 5 or 6)
            {
                // A column's items share one line unless it wraps: every item is at both cross edges.
                if (!wrap)
                {
                    double cut = (trimLeft ? ml : 0) + (trimRight ? mr : 0);
                    minC = Math.Max(0, minC - cut);
                    maxC = Math.Max(0, maxC - cut);
                }
            }
            else
            {
                bool dirRev = cv.FlexDirection == FlexDirectionKind.RowReverse;
                bool mainRev = dirRev ^ (cv.Direction == DirectionKind.Rtl);
                double first = mainRev ? (trimRight ? mr : 0) : (trimLeft ? ml : 0);
                double last = mainRev ? (trimLeft ? ml : 0) : (trimRight ? mr : 0);
                if (parent.Flex is 2 or 4)
                {
                    // A wrapping row's min-content puts each item on a line of its own.
                    minC = Math.Max(0, minC - first - last);
                }
                else if (parent.Count == 0)
                {
                    minC = Math.Max(0, minC - first);
                }

                if (parent.Count == 0)
                {
                    maxC = Math.Max(0, maxC - first);
                }

                lastTrim = last;
            }
        }

        parent.LastTrim = lastTrim;
        parent.Count++;
        switch (parent.Flex)
        {
            case 1:
                parent.Min += minC;
                parent.Max += maxC;
                break;
            case 2:
                parent.Min = Math.Max(parent.Min, minC);
                parent.Max += maxC;
                break;
            case 6:
                parent.Min = Math.Max(parent.Min, minC);
                parent.Max = Math.Max(parent.Max, maxC);
                {
                    double main = ItemMainOuter(in v, child.Kind == BoxKind.Container && child.FirstChild.IsNull && v.AspectRatio <= 0);
                    if (double.IsNaN(main))
                    {
                        parent.Unknown = true;
                    }
                    else
                    {
                        if (_ibalTop + 1 >= _ibal.Length)
                        {
                            Array.Resize(ref _ibal, _ibal.Length * 2);
                        }

                        // Three values per item on the stack: its order, its outer main size and its cross contribution.
                        _ibal[_ibalTop++] = v.Order;
                        if (_ibalTop + 1 >= _ibal.Length)
                        {
                            Array.Resize(ref _ibal, _ibal.Length * 2);
                        }

                        _ibal[_ibalTop++] = main;
                        if (_ibalTop + 1 >= _ibal.Length)
                        {
                            Array.Resize(ref _ibal, _ibal.Length * 2);
                        }

                        _ibal[_ibalTop++] = maxC;
                    }
                }

                break;
            case 4:
                parent.Min = Math.Max(parent.Min, minC);
                parent.Max += maxC;
                if (_ibalTop == _ibal.Length)
                {
                    Array.Resize(ref _ibal, _ibal.Length * 2);
                }

                _ibal[_ibalTop++] = maxC;
                break;
            default:
                parent.Min = Math.Max(parent.Min, minC);
                parent.Max = Math.Max(parent.Max, maxC);
                break;
        }
    }

    private double[] _ibal = new double[16];
    private bool[] _ibalBreak = new bool[16];
    private int _ibalTop;
    private int[] _ibalOrder = new int[16];

    // The outer main size (height) of a column item when its style gives one: a flex basis or height that is a length, plus the box
    // edges, held to a length min-height and max-height. NaN when it depends on the content.
    private static double ItemMainOuter(in ComputedValues v, bool empty)
    {
        double size;
        if (!v.FlexBasisContent && v.FlexBasis.IsPx)
        {
            size = v.FlexBasis.Value;
        }
        else if (v.Height.IsPx)
        {
            size = v.Height.Value;
        }
        else if (empty && v.Height.IsAuto)
        {
            // A box with nothing in it is as tall as its edges, unless its minimum height says more.
            size = v.BoxSizing == BoxSizingKind.BorderBox ? PlainPaddingV(in v) : 0;
        }
        else
        {
            return double.NaN;
        }

        double edges = PlainPaddingV(in v);
        if (v.BoxSizing != BoxSizingKind.BorderBox)
        {
            size += edges;
        }

        if (v.MaxHeight.IsPx)
        {
            size = Math.Min(size, v.MaxHeight.Value + (v.BoxSizing == BoxSizingKind.BorderBox ? 0 : edges));
        }

        if (v.MinHeight.IsPx)
        {
            size = Math.Max(size, v.MinHeight.Value + (v.BoxSizing == BoxSizingKind.BorderBox ? 0 : edges));
        }

        size = Math.Max(size, edges);
        bool mt = v.MarginTop.IsPx || v.MarginTop.Kind == LengthKind.Auto, mb = v.MarginBottom.IsPx || v.MarginBottom.Kind == LengthKind.Auto;
        if (!mt || !mb)
        {
            return double.NaN;
        }

        return size + (v.MarginTop.IsPx ? v.MarginTop.Value : 0) + (v.MarginBottom.IsPx ? v.MarginBottom.Value : 0);
    }

    private void FinishFlexIntrinsic(ref IntrinsicFrame f)
    {
        if (f.Flex == 4)
        {
            // Flexbox 2 sections 6.1 and 9.3: with a minimum of N lines the max-content size is the longest line once the items are divided into
            // N balanced lines with unlimited room. (A container with fewer items than N makes one line per item.)
            int n = _ibalTop - f.BalStart;
            int lines = Math.Min(f.Lines, n);
            _ibalTop = f.BalStart;
            if (lines > 1 && n <= 512)
            {
                if (_ibalBreak.Length < n + 1)
                {
                    _ibalBreak = new bool[Math.Max(n + 1, _ibalBreak.Length * 2)];
                }

                if (BalanceCore(_ibal.AsSpan(f.BalStart, n), _ibalBreak, n, f.Gap, double.PositiveInfinity, lines))
                {
                    double longest = 0, run = 0;
                    for (int k = 0; k < n; k++)
                    {
                        double sz = _ibal[f.BalStart + k];
                        if (k == 0 || _ibalBreak[k])
                        {
                            longest = Math.Max(longest, run);
                            run = sz;
                        }
                        else
                        {
                            run += f.Gap + sz;
                        }
                    }

                    f.Max = Math.Max(longest, run);
                    f.Count = 0;
                }
            }
        }
        else if (f.Flex == 6)
        {
            // Flexbox 1 section 9.9.2: break the items, in order, into lines at the block size; the width is the lines' widest items and the gaps.
            int n = (_ibalTop - f.BalStart) / 3;
            int start = f.BalStart;
            _ibalTop = f.BalStart;
            if (!f.Unknown && n > 1 && n <= 1024)
            {
                double total = 0, lineCross = 0, lineMain = 0;
                int lines = 0;
                int[] idx = _ibalOrder.Length >= n ? _ibalOrder : (_ibalOrder = new int[Math.Max(n, _ibalOrder.Length * 2)]);
                for (int k = 0; k < n; k++)
                {
                    // Stable insertion by order: items with equal order keep their document order.
                    int at = k;
                    while (at > 0 && _ibal[start + (idx[at - 1] * 3)] > _ibal[start + (k * 3)])
                    {
                        idx[at] = idx[at - 1];
                        at--;
                    }

                    idx[at] = k;
                }

                for (int k = 0; k < n; k++)
                {
                    double main = _ibal[start + (idx[k] * 3) + 1], cross = _ibal[start + (idx[k] * 3) + 2];
                    if (k > 0 && lineMain + f.Gap + main > f.MainLimit + 1e-6)
                    {
                        total += lineCross;
                        lines++;
                        lineCross = 0;
                        lineMain = 0;
                        lineMain = main;
                        lineCross = cross;
                        continue;
                    }

                    lineMain = k == 0 ? main : lineMain + f.Gap + main;
                    lineCross = Math.Max(lineCross, cross);
                }

                total += lineCross;
                lines++;
                f.Max = total + (Math.Max(0, lines - 1) * f.CrossGap);
            }
        }
        else if (f.Flex == 5 && f.Count > 0)
        {
            // Flexbox 2 section 9.10.2: a balancing column with N lines is as wide as N lines of its widest item and the gaps between them.
            int lines = Math.Min(f.Lines, f.Count);
            f.Max = (lines * f.Max) + (Math.Max(0, lines - 1) * f.Gap);
        }

        if (f.LastTrim != 0)
        {
            f.Max = Math.Max(0, f.Max - f.LastTrim);
            if (f.Flex == 1)
            {
                f.Min = Math.Max(0, f.Min - f.LastTrim);
            }
        }

        if (f.Count > 1 && f.Flex is not (3 or 5 or 6))
        {
            double gaps = f.Gap * (f.Count - 1);
            f.Max += gaps;
            if (f.Flex == 1)
            {
                f.Min += gaps;
            }
        }
    }
}
