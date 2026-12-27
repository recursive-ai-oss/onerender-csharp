using OneRender.Layout;
using OneRender.Forms;
using OneRender.Style;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Css;

namespace OneRender.Tree;

// The pseudo-elements a scroll container generates (CSS Overflow 5 section 3):
//  - ::scroll-button(<direction>), when its content is not none: one box per direction, in the order block-start, inline-start, inline-end,
//    block-end, following the container as siblings (the root element has none, so its buttons are its last children);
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
    internal static PseudoElementKind PhysicalButton(in ComputedValues v, int slot)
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
    private static bool HasScrollButtonRule(StyleSource styles, Node element)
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

    // CSS Overflow 5 section 3.2: a scroll button is styled and laid out as a button element, so with the user agent's border and background it
    // has the native button look, disabled or not; an author border, background or other appearance-disabling property gives the plain box.
    private StyleId ScrollButtonLook(StyleId style, ComputedStyle cs, Node owner, PseudoElementKind kind, StyleSource styles)
    {
        StyleTable table = _tree.Styles;
        ComputedValues v = table[style];
        bool author = AppearanceDisabling.IsDeclaredByAuthor(cs);
        v.Control = ControlKind.Button;
        v.AppearanceDisabled = author;
        v.NativeFrame = v.Appearance != AppearanceKind.None && !author;
        AlignAsButton(ref v, cs);
        v.ControlState = styles.IsScrollButtonDisabled(owner, kind) ? ControlStates.Disabled : ControlStates.None;
        if (_tree.FocusedPartKey == ((long)owner.Index * 64) + (int)kind && !v.OutlineAuto && !(v.OutlineWidth > 0 && v.OutlineStyle != BorderStyleKind.None))
        {
            // :focus-visible on a focused button: the user agent's auto ring, as on a form button (Chrome: auto, 1px, #101010, no offset),
            // unless the author gave the part an outline of its own.
            v.OutlineAuto = true;
            v.OutlineWidth = 1;
            v.OutlineColor = new ColorValue(16 / 255f, 16 / 255f, 16 / 255f, 1);
            v.OutlineOffset = 0;
        }

        return table.Derive(style, in v);
    }

    // A button's content alignment and padding go by the writing mode's axes (1px along the block axis, 6px along the inline one); the user
    // agent sheet states them for horizontal text. Set here, as a rule of ours for every scroll button would count as styling each direction.
    private static void AlignAsButton(ref ComputedValues v, ComputedStyle cs)
    {
        if (!AppearanceDisabling.IsAuthorDeclared(cs, "align-content"))
        {
            v.AlignContent = AlignKind.Normal;
        }

        if (v.WritingMode == WritingModeKind.HorizontalTb)
        {
            return;
        }

        Length block = Length.FromPx(v.Zoom), inline = Length.FromPx(6 * v.Zoom);
        v.PaddingLeft = AppearanceDisabling.IsAuthorDeclared(cs, "padding-left") ? v.PaddingLeft : block;
        v.PaddingRight = AppearanceDisabling.IsAuthorDeclared(cs, "padding-right") ? v.PaddingRight : block;
        v.PaddingTop = AppearanceDisabling.IsAuthorDeclared(cs, "padding-top") ? v.PaddingTop : inline;
        v.PaddingBottom = AppearanceDisabling.IsAuthorDeclared(cs, "padding-bottom") ? v.PaddingBottom : inline;
    }

    private void AddScrollParts(StyleSource styles, Node owner, int ownerIdx, int depth)
    {
        // The buttons are made for any element whose rule gives them content, scroll container or not (css-overflow scroll-buttons-001 expects them
        // on a plain div); the draft's "scroll containers" wording is satisfied by the author asking for them.
        ComputedValues ov = _tree.Styles[_tree.StyleOf(ownerIdx)];
        int parent = _tree.ParentOf(ownerIdx);

        for (int slot = 0; slot < 4; slot++)
        {
            PseudoElementKind physical = PhysicalButton(in ov, slot);
            PseudoElementKind logical = s_logicalButtons[slot];
            // A rule may name the button physically (down) or logically (block-end), and a rule on the other name can be the one that gives it
            // content; the box takes the first of the two whose rules make one.
            for (int attempt = 0; attempt < 2; attempt++)
            {
                PseudoElementKind used = attempt == 0 ? physical : logical;
                if (styles.GetPseudoStyle(owner, used) is not { } ps)
                {
                    continue;
                }

                // Buttons follow their container as siblings, so a flex or grid parent lays them out as items (the root has no parent and keeps
                // them as children).
                bool made = parent >= 0
                    ? CreatePseudoNode(StyledNodeKind.ScrollButtonSibling, ps, parent, owner, depth, styles, used, ownerIdx)
                    : CreatePseudoNode(StyledNodeKind.ScrollButton, ps, ownerIdx, owner, depth, styles, used);
                if (made)
                {
                    _tree.SetPartOwner(_madePseudo, owner.Index);
                    _tree.NoteScrollPartHost(owner.Index);
                    break;
                }
            }
        }

        int groupPlace = ov.Ext.ScrollMarkerGroup & 3;
        if ((parent < 0 || ov.IsScrollContainer) && groupPlace != 0 && styles.GetPseudoStyle(owner, PseudoElementKind.ScrollMarkerGroup) is { } group)
        {
            // CSS Overflow 5 section 3.1: the group is a sibling of the container, in front of it for before and after it for after. It is added
            // once the container is complete, since the markers it holds are the scroll targets inside.
            // It inherits from the container, which is not its parent. The root element, which the viewport scrolls, has no parent to share with
            // a sibling, so its group is its own first or last child.
            bool made = parent >= 0
                ? CreatePseudoNode(StyledNodeKind.ScrollMarkerGroup, group, parent, owner, depth, styles, PseudoElementKind.ScrollMarkerGroup, ownerIdx, groupPlace == 1 ? ownerIdx : -1)
                : CreatePseudoNode(StyledNodeKind.ScrollMarkerGroup, group, ownerIdx, owner, depth, styles, PseudoElementKind.ScrollMarkerGroup, ownerIdx, groupPlace == 1 ? _tree.FirstChildOf(ownerIdx) : -1);
            if (made)
            {
                int groupIdx = _madePseudo;
                _tree.SetPartOwner(groupIdx, owner.Index);
                _tree.NoteScrollPartHost(owner.Index);
                // The page has parts the in-place edit paths do not follow (a marker is not inside its element), so an edit builds it again.
                _tree.NoteScrollPartsSplit();
                AddScrollMarkers(styles, owner, groupIdx, depth + 1);
                AddColumnMarkers(styles, owner, ownerIdx, groupIdx, depth + 1);
            }
        }
    }

    // CSS Overflow 5 section 3.1.4 asks the user agent to size contain the group, so that generating markers does not move what is around it.
    // As the reference browser does, a group taken out of the flow moves nothing and keeps the size of its markers; either way it is layout contained.
    private StyleId ContainScrollMarkerGroup(StyleId style)
    {
        ComputedValues v = _tree.Styles[style];
        v.Display = v.Display.IsContents ? DisplayType.Block : v.Display.Blockified(); // a sibling of the container, not text beside it
        v.Contain |= v.Position is PositionKind.Absolute or PositionKind.Fixed ? ContainParts.Layout : ContainParts.Layout | ContainParts.Size;
        return _tree.Styles.Derive(style, in v);
    }

    // CSS Overflow 5 section 3.3: every element the scroll container scrolls (down to, but not into, another container that has a group of its own)
    // whose ::scroll-marker has content gets a marker in the container's group, in tree order. An absolutely or fixed positioned box whose
    // containing block lies outside the container is not scrolled by it, and neither is anything inside that box.
    private void AddScrollMarkers(StyleSource styles, Node scroller, int groupIdx, int depth)
    {
        // Per open ancestor, from the container down: whether an absolute (bit 0) or a fixed (bit 1) box below it is still scrolled by the container.
        var holds = new List<int> { _tree.FindBySource(scroller.Index) is { IsNull: false } box ? Holds(box, scroller) : 0 };
        Node cur = scroller.FlatFirstChild;
        while (!cur.IsNull)
        {
            bool descend = false;
            int below = holds[^1];
            if (cur.IsElement && _tree.FindBySource(cur.Index) is { IsNull: false } sn && !sn.Values.Display.IsNone && !Escapes(sn, below))
            {
                descend = true;
                if (!sn.Values.Display.IsContents)
                {
                    below |= Holds(sn, cur);
                }

                if (styles.GetPseudoStyle(cur, PseudoElementKind.ScrollMarker) is { } ms
                    && CreatePseudoNode(StyledNodeKind.ScrollMarker, ms, groupIdx, cur, depth, styles, PseudoElementKind.ScrollMarker, sn.Index))
                {
                    _tree.SetPartOwner(_madePseudo, cur.Index);
                }

                if (sn.Values.IsScrollContainer && (sn.Values.Ext.ScrollMarkerGroup & 3) != 0)
                {
                    descend = false;
                }
            }

            Node next = descend ? cur.FlatFirstChild : default;
            if (!next.IsNull)
            {
                holds.Add(below);
            }

            while (next.IsNull && !cur.IsNull)
            {
                next = cur.FlatNextSibling;
                if (next.IsNull)
                {
                    cur = cur.FlatParent;
                    if (cur.Equals(scroller))
                    {
                        return;
                    }

                    holds.RemoveAt(holds.Count - 1);
                }
            }

            cur = next;
        }
    }

    private static bool Escapes(StyledNode node, int holds) => node.Values.Position switch
    {
        PositionKind.Absolute => (holds & 1) == 0,
        PositionKind.Fixed => (holds & 2) == 0,
        _ => false,
    };

    // What the element's box contains of the positioned boxes below it (CSS Position 3 section 2.1). The viewport scrolls everything.
    private static int Holds(StyledNode node, Node element)
    {
        if (!element.FlatParent.IsElement) // the root element
        {
            return 3;
        }

        ComputedValues v = node.Values;
        return (BoxTree.FormsContainingBlock(in v, false) ? 1 : 0) | (BoxTree.FormsContainingBlock(in v, true) ? 2 : 0);
    }

    // The page's memory of the columns the last layout made (see ColumnMarkerState); null for a front end that builds without a page.
    internal ColumnMarkerState? Columns { get; set; }

    private readonly Dictionary<(int Owner, bool Current), ComputedStyle?> _columnStyles = [];

    // The style of a column marker of the container: the one for the current column differs by what :target-current rules give it. Kept until the
    // cascade the front end reads from changes.
    internal ComputedStyle? ColumnMarkerStyle(StyleSource styles, Node owner, bool current)
    {
        if (!_columnStyles.TryGetValue((owner.Index, current), out ComputedStyle? cs))
        {
            cs = styles.GetColumnMarkerStyle(owner, current);
            _columnStyles[(owner.Index, current)] = cs;
        }

        return cs;
    }

    // CSS Multicol 2: a multicol scroll container whose ::column::scroll-marker has content gets one marker per column in the container's group,
    // after the markers of the elements inside it. How many columns there are is known only after layout, so the page lays out first with the
    // count it last measured (none the first time) and builds again when the count differs (see HtmlPage.SyncColumnMarkers).
    private void AddColumnMarkers(StyleSource styles, Node owner, int ownerIdx, int groupIdx, int depth)
    {
        ComputedValues ov = _tree.Styles[_tree.StyleOf(ownerIdx)];
        if (Columns is null || !ov.IsMulticol || styles.GetPseudoStyle(owner, PseudoElementKind.ColumnScrollMarker) is null)
        {
            return;
        }

        _columnStyles.Clear();
        StyleSource source = styles;
        int count = Columns.Counts.TryGetValue(owner.Index, out int n) ? n : 0;
        int current = Columns.CurrentOf(owner.Index);
        int made = 0;
        for (int c = 0; c < count; c++)
        {
            if (ColumnMarkerStyle(source, owner, c == current) is { } cs
                && CreatePseudoNode(StyledNodeKind.ScrollMarker, cs, groupIdx, owner, depth, styles, PseudoElementKind.ColumnScrollMarker, ownerIdx))
            {
                _tree.SetPartOwner(_madePseudo, owner.Index);
                _tree.SetColumnIndex(_madePseudo, c);
                made++;
            }
        }

        _tree.NoteColumnMarkerHost(owner.Index, made);
    }
}
