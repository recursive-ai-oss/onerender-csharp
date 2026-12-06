using OneRender.Style;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Css;

namespace OneRender.Tree;

// The pseudo-elements a scroll container generates (CSS Overflow 5 section 3):
//  - ::scroll-button(<direction>), when its content is not none: one box per direction, after the container's ::after and before the end of the
//    container, in the order block-start, inline-start, inline-end, block-end;
//  - ::scroll-marker-group, when scroll-marker-group is after: a box that follows the container as its sibling.
// A direction may be written physically (up, left, right, down) or logically (block-start and so on); a rule on either styles the same button.
public sealed partial class HtmlFrontEnd
{
    private static readonly PseudoElementKind[] s_logicalButtons =
    [
        PseudoElementKind.ScrollButtonBlockStart,
        PseudoElementKind.ScrollButtonInlineStart,
        PseudoElementKind.ScrollButtonInlineEnd,
        PseudoElementKind.ScrollButtonBlockEnd,
    ];

    // The physical direction a slot (block-start, inline-start, inline-end, block-end) points in for a writing mode and direction.
    private static PseudoElementKind PhysicalButton(in ComputedValues v, int slot)
    {
        bool rtl = v.Direction == DirectionKind.Rtl;
        bool vertical = v.WritingMode != WritingModeKind.HorizontalTb;
        if (!vertical)
        {
            return slot switch
            {
                0 => PseudoElementKind.ScrollButtonUp,
                1 => rtl ? PseudoElementKind.ScrollButtonRight : PseudoElementKind.ScrollButtonLeft,
                2 => rtl ? PseudoElementKind.ScrollButtonLeft : PseudoElementKind.ScrollButtonRight,
                _ => PseudoElementKind.ScrollButtonDown,
            };
        }

        bool blockFromLeft = v.WritingMode is WritingModeKind.VerticalLr or WritingModeKind.SidewaysLr;
        return slot switch
        {
            0 => blockFromLeft ? PseudoElementKind.ScrollButtonLeft : PseudoElementKind.ScrollButtonRight,
            1 => rtl ? PseudoElementKind.ScrollButtonDown : PseudoElementKind.ScrollButtonUp,
            2 => rtl ? PseudoElementKind.ScrollButtonUp : PseudoElementKind.ScrollButtonDown,
            _ => blockFromLeft ? PseudoElementKind.ScrollButtonRight : PseudoElementKind.ScrollButtonLeft,
        };
    }

    // Whether a rule styles a ::scroll-button() of the element. An object with no resource that has one is an ordinary box, since the buttons are
    // children it must be able to hold (CSS Overflow 5 section 3.2); otherwise it stays the empty replaced box of its default size.
    private static bool HasScrollButtonRule(DocumentStyles styles, Node element)
    {
        for (PseudoElementKind k = PseudoElementKind.ScrollButtonUp; k <= PseudoElementKind.ScrollButtonNext; k++)
        {
            if (styles.GetPseudoStyle(element, k) is not null)
            {
                return true;
            }
        }

        return false;
    }

    private void AddScrollParts(DocumentStyles styles, Node owner, int ownerIdx, int depth)
    {
        // The buttons are made for any element whose rule gives them content, scroll container or not (css-overflow scroll-buttons-001 expects them
        // on a plain div); the draft's "scroll containers" wording is satisfied by the author asking for them.
        ComputedValues ov = _tree.Styles[_tree.StyleOf(ownerIdx)];

        for (int slot = 0; slot < 4; slot++)
        {
            PseudoElementKind physical = PhysicalButton(in ov, slot);
            PseudoElementKind used = physical;
            ComputedStyle? ps = styles.GetPseudoStyle(owner, physical);
            if (ps is null)
            {
                used = s_logicalButtons[slot];
                ps = styles.GetPseudoStyle(owner, used);
            }

            if (ps is not null)
            {
                CreatePseudoNode(StyledNodeKind.ScrollButton, ps, ownerIdx, owner, depth, styles, used);
            }
        }

        int parent = _tree.ParentOf(ownerIdx);
        if (parent >= 0 && ov.IsScrollContainer && (ov.Ext.ScrollMarkerGroup & 3) == 2 && styles.GetPseudoStyle(owner, PseudoElementKind.ScrollMarkerGroup) is { } group)
        {
            // The group is the container's following sibling, so it is added to the container's parent once the container is complete.
            CreatePseudoNode(StyledNodeKind.ScrollMarkerGroup, group, parent, owner, depth, styles, PseudoElementKind.ScrollMarkerGroup);
        }
    }
}
