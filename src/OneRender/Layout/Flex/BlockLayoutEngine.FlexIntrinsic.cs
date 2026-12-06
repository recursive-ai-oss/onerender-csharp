using OneRender.Style;
using OneRender.Tree;

namespace OneRender.Layout;

public sealed partial class BlockLayoutEngine
{
    private static bool IsFlexItemBox(Box c) =>
        c.Kind is BoxKind.Container or BoxKind.Replaced
        && (c.Flags & BoxTraits.OutsideMarker) == 0
        && c.Values.Position is not (PositionKind.Absolute or PositionKind.Fixed);

    /// <summary>0 for a block container; 1 for a single-line row, 2 for a wrapping row and 3 for a column flex container.</summary>
    private static byte FlexIntrinsicKind(Box b)
    {
        if (b.Kind != BoxKind.Container || b.Context != FormattingContext.Flex)
        {
            return 0;
        }

        ref readonly ComputedValues v = ref b.Values;
        if (v.FlexDirection is FlexDirectionKind.Column or FlexDirectionKind.ColumnReverse)
        {
            return 3;
        }

        return v.FlexWrap == FlexWrapKind.NoWrap ? (byte)1 : (byte)2;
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

    /// <summary>
    /// Flexbox §9.9: an item's contribution is its outer size, held to its flex base size from above when it cannot grow and from below
    /// when it cannot shrink; a single-line row adds the contributions, a wrapping row breaks everywhere for min-content and never for
    /// max-content, and a column takes the widest item.
    /// </summary>
    private void MergeFlex(ref IntrinsicFrame parent, Box child, double minC, double maxC)
    {
        ref readonly ComputedValues v = ref child.Values;
        double baseOuter = maxC;
        bool definiteBasis = false;
        if (parent.Flex != 3 && !v.FlexBasisContent && v.FlexBasis.IsPx)
        {
            double ph = FixedPadding(child.Index, in v);
            double edges = ph + v.MarginLeft.Resolve(0) + v.MarginRight.Resolve(0);
            double inner = v.BoxSizing == BoxSizingKind.BorderBox ? v.FlexBasis.Value - ph : v.FlexBasis.Value;
            baseOuter = Math.Max(0, inner) + edges;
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

        minC = Math.Min(minC, maxC);
        double lastTrim = 0;
        ref readonly ComputedValues cv = ref _boxes.Make(parent.Box).Values;
        if (cv.Ext.MarginTrim != 0 && v.Position is not (PositionKind.Absolute or PositionKind.Fixed))
        {
            // CSS Box 4 section 3.3: the margins of the items at the container's content edges are not part of what it needs.
            PhysicalMarginTrim(in cv, out bool trimTop, out bool trimRight, out bool trimBottom, out bool trimLeft);
            double ml = v.MarginLeft.IsPx ? v.MarginLeft.Value : 0, mr = v.MarginRight.IsPx ? v.MarginRight.Value : 0;
            bool wrap = cv.FlexWrap != FlexWrapKind.NoWrap;
            if (parent.Flex == 3)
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
                if (parent.Flex == 2)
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
            default:
                parent.Min = Math.Max(parent.Min, minC);
                parent.Max = Math.Max(parent.Max, maxC);
                break;
        }
    }

    private static void FinishFlexIntrinsic(ref IntrinsicFrame f)
    {
        if (f.LastTrim != 0)
        {
            f.Max = Math.Max(0, f.Max - f.LastTrim);
            if (f.Flex == 1)
            {
                f.Min = Math.Max(0, f.Min - f.LastTrim);
            }
        }

        if (f.Count > 1 && f.Flex != 3)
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
