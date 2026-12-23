using OneRender.Style;
using OneRender.Tree;

namespace OneRender.Layout;

public sealed partial class BlockLayoutEngine
{
    // ---------------------------------------------------------------------------------------------------------------------
    // A box laid out alone although its styles do not fix its size.
    //
    // Under flex and grid containers few boxes have a size their styles give. A box that establishes a formatting context can still
    // be laid out alone at the width it had: when it comes out with the height, baseline, overflow and content widths it had, nothing
    // around it can tell the difference. The layout has to see what the full layout gave it, so a box is only tried when its height
    // was not imposed from outside (its record says it was laid out with the height its style gives).
    // ---------------------------------------------------------------------------------------------------------------------

    /// <summary>Whether a box whose styles do not fix its size may be laid out alone and checked. Off only to compare timings and results in tests.</summary>
    internal static bool VerifiedLayoutEnabled { get; set; } = true;

    /// <summary>How many of the contained layouts were of such a box (a diagnostic for tests and tooling).</summary>
    internal int VerifiedLayouts { get; private set; }

    // Each attempt that fails has cost a layout of its box, so only the lowest few are tried.
    private const int MaxVerifiedAttempts = 3;

    private bool TryLayoutVerified(BoxTree boxes, in LayoutInput input, FragmentTree output)
    {
        // A block that left the tree may have held a margin that the boxes above were placed with.
        if (!VerifiedLayoutEnabled || boxes.BlockMarginReleased)
        {
            return false;
        }

        int d0 = boxes.OwnDirtyAt(0);
        int attempts = 0, climbed = 0;
        for (int p = boxes.OwnDirtyIsChildrenOnly(0) ? d0 : boxes.ParentOf(d0); p > 0 && attempts < MaxVerifiedAttempts && climbed < 32; p = boxes.ParentOf(p), climbed++)
        {
            if (!HoldsAllChanges(boxes, p))
            {
                continue;
            }

            Box candidate = boxes.Make(p);
            if (!IsVerifiable(boxes, candidate))
            {
                continue;
            }

            attempts++;
            if (SpliceAlone(boxes, in input, output, candidate))
            {
                VerifiedLayouts++;
                _layoutSerial++;
                return true;
            }
        }

        return false;
    }

    private bool IsVerifiable(BoxTree boxes, Box c)
    {
        if (c.Kind != BoxKind.Container || c.Level != BoxLevel.Block || boxes.HazardOf(c.Index) != 0
            || c.Context is not (FormattingContext.Block or FormattingContext.FlowRoot or FormattingContext.Flex or FormattingContext.Grid)
            || (c.Flags & (BoxTraits.Anonymous | BoxTraits.Continuation | BoxTraits.ListItem | BoxTraits.OutOfFlow | BoxTraits.UnsplitBlockInInline | BoxTraits.CombinedText | BoxTraits.OutsideMarker)) != 0
            || !c.NextPiece.IsNull || c.Index == _vpSource)
        {
            return false;
        }

        ref readonly ComputedValues v = ref c.Values;
        if (v.OwnFrame != FlowFrame.HorizontalTb || v.Frame != v.OwnFrame || v.IsMulticol || IsLineClamp(c, in v) || (c.Context == FormattingContext.Grid && IsSubgridBox(c))
            || v.Ext.TextBoxTrim != 0 || MarginTrimApplies(c, in v) || v.ContentVisibility != ContentVisibilityKind.Visible || v.AnchorData is not null
            || v.Position is PositionKind.Absolute or PositionKind.Fixed || v.Floating != FloatKind.None || v.Display.IsListItem
            || v.PaddingTop.Kind is not LengthKind.Px || v.PaddingRight.Kind is not LengthKind.Px || v.PaddingBottom.Kind is not LengthKind.Px || v.PaddingLeft.Kind is not LengthKind.Px
            || v.Height.Kind is not (LengthKind.Auto or LengthKind.Px) || v.MinHeight.Kind is not (LengthKind.Auto or LengthKind.Px)
            || v.MaxHeight.Kind is not (LengthKind.None or LengthKind.Auto or LengthKind.Px))
        {
            return false;
        }

        Box parent = c.Parent;
        while (!parent.IsNull && parent.Kind == BoxKind.Inline)
        {
            parent = parent.Parent;
        }

        if (parent.IsNull || parent.Kind != BoxKind.Container)
        {
            return false;
        }

        bool item = parent.Context is FormattingContext.Flex or FormattingContext.Grid;
        if (!item && !EstablishesBfc(c, in v, false))
        {
            return false;
        }

        // In a column the content's height is the item's automatic minimum size, which a height in the style hides.
        if (parent.Context == FormattingContext.Flex && parent.Values.FlexDirection is FlexDirectionKind.Column or FlexDirectionKind.ColumnReverse
            && v.Height.Kind == LengthKind.Px && v.MinHeight.Kind == LengthKind.Auto && !v.IsScrollContainer)
        {
            return false;
        }

        // The record of the box's last layout: a height that flex or grid gave it (stretched or flexed) makes percentages inside
        // definite, which a layout of the box alone would not see.
        if (v.Height.Kind == LengthKind.Auto && !(c.Index < _m.Length && _m[c.Index].Valid && double.IsNaN(_m[c.Index].Key.SpecH)))
        {
            return false;
        }

        for (Box a = parent; !a.IsNull; a = a.Parent)
        {
            if (a.Kind != BoxKind.Container)
            {
                continue;
            }

            ref readonly ComputedValues av = ref a.Values;
            // An inline-level box around takes its place on its line from its last line, which the box's first baseline does not tell.
            if (av.IsMulticol || av.OwnFrame != FlowFrame.HorizontalTb || a.Context >= FormattingContext.Table || av.ContentVisibility != ContentVisibilityKind.Visible || IsLineClamp(a, in av)
                || (a.Level == BoxLevel.Inline && a.Index != 0) || av.AlignItems == AlignKind.LastBaseline || av.AlignSelf == AlignKind.LastBaseline)
            {
                return false;
            }
        }

        return true;
    }
}
