namespace OneRender.Style;

public partial struct ComputedValues
{
    /// <summary>True when the box is a multi-column container: <c>column-count</c> or <c>column-width</c> is not <c>auto</c> (Multicol 1 §2).</summary>
    public readonly bool IsMulticol => ColumnCount > 0 || ColumnWidth.Kind != LengthKind.Auto || ColumnHeight.Kind != LengthKind.Auto;

    private static void InitFragmentation(ref ComputedValues v)
    {
        v.Orphans = 2;
        v.Widows = 2;
        v.ColumnWidth = Length.Auto;
        v.ColumnHeight = Length.Auto;
        v.ColumnRuleWidth = 0;
        v.ColumnRuleColor = ColorValue.CurrentColor;
    }

    /// <summary>
    /// True when the box is sized as if it were empty. <c>contain</c> with <c>size</c> does not apply to table boxes or internal table boxes other
    /// than captions, cells included (Containment 2 §3.1); a box that skips its contents is sized as empty when it is a cell too, as browsers size
    /// it. Non-atomic inlines are not told apart here: a replaced element is also <c>display: inline</c>.
    /// </summary>
    public readonly bool HasSizeContainment => Display.Inside != InnerDisplay.Table
        && (SkipsContents
            || ((Contain & ContainParts.Size) != 0 && !(Display.Outside == OuterDisplay.TableInternal && Display.Inside != InnerDisplay.TableCaption)));

    // CSS Containment 3 §4: inline-size containment (and size containment, which includes it) sizes the box's inline axis as if it had no content.
    internal readonly bool HasInlineSizeContainment => HasSizeContainment || ((Contain & ContainParts.InlineSize) != 0 && Display.Inside != InnerDisplay.Table);

    // CSS Containment 2 §3.2 and §3.3: layout and paint containment do not apply to non-atomic inline boxes, ruby internal boxes or internal table boxes
    // other than cells. content-visibility, which implies them, does not apply there either.
    private readonly bool ContainmentApplies =>
        !Display.IsContents && !Display.IsNone
        && !(Display.Outside == OuterDisplay.Inline && Display.Inside is InnerDisplay.Flow or InnerDisplay.Ruby || Display.IsRubyInternal)
        && !(Display.Outside == OuterDisplay.TableInternal && Display.Inside is not (InnerDisplay.TableCell or InnerDisplay.TableCaption));

    /// <summary>True for a query container (<c>container-type</c> other than normal): CSS Containment 3 section 3.1 makes its principal box an independent formatting context.</summary>
    internal readonly bool IsQueryContainer => Ext.ContainerType != 0 && ContainmentApplies;

    // CSS Containment 3 §3.1: size queries read a container through size containment, which tables and internal table boxes, cells included, cannot
    // have (Containment 2 §3.1). Such a box stays the nearest container, and size queries against it are unknown.
    internal readonly bool IsSizeQueryContainer =>
        IsQueryContainer && Display.Inside != InnerDisplay.Table && !(Display.Outside == OuterDisplay.TableInternal && Display.Inside != InnerDisplay.TableCaption);

    internal readonly bool HasLayoutOrPaintContainment => ((Contain & (ContainParts.Layout | ContainParts.Paint)) != 0 || ContentVisibility != ContentVisibilityKind.Visible) && ContainmentApplies;

    /// <summary>True when paint containment applies: <c>contain</c> includes <c>paint</c> or <c>content-visibility</c> is <c>hidden</c> or <c>auto</c> (Containment 2 §3.3, both imply it), and the box can be contained. Such a box clips its contents to the padding box.</summary>
    public readonly bool HasPaintContainment => ((Contain & ContainParts.Paint) != 0 || ContentVisibility != ContentVisibilityKind.Visible) && ContainmentApplies;

    // CSS Containment 2 §3.2 and §3.3: what overflows a box with paint containment is clipped, and what overflows one with layout containment
    // is ink overflow. Neither adds to the scrollable overflow of the boxes around it, whether or not the box scrolls.
    internal readonly bool ContainsOverflow => HasPaintContainment || ((Contain & ContainParts.Layout) != 0 && HasLayoutOrPaintContainment);

    // CSS Containment 2 §3.2 and §4: a box with layout containment, which a box that skips its contents has, gives no baseline to what is around it.
    internal readonly bool HidesBaseline => ((Contain & ContainParts.Layout) != 0 && HasLayoutOrPaintContainment) || SkipsContents;

    /// <summary>True when <c>content-visibility: hidden</c> applies, so the box's contents are skipped.</summary>
    public readonly bool SkipsContents => ContentVisibility == ContentVisibilityKind.Hidden && ContainmentApplies;

    internal static bool FragmentationEquals(in ComputedValues a, in ComputedValues b) =>
        a.BreakBefore == b.BreakBefore &&
        a.BreakAfter == b.BreakAfter &&
        a.BreakInside == b.BreakInside &&
        a.Contain == b.Contain &&
        a.Orphans == b.Orphans &&
        a.Widows == b.Widows &&
        string.Equals(a.PageName, b.PageName, StringComparison.Ordinal) &&
        a.BoxDecorationBreak == b.BoxDecorationBreak &&
        a.ColumnCount == b.ColumnCount &&
        a.ColumnWidth.Equals(b.ColumnWidth) &&
        a.ColumnFill == b.ColumnFill &&
        a.ColumnHeight.Equals(b.ColumnHeight) &&
        a.ColumnWrap == b.ColumnWrap &&
        a.ColumnSpan == b.ColumnSpan &&
        a.ColumnRuleWidth.Equals(b.ColumnRuleWidth) &&
        a.ColumnRuleStyle == b.ColumnRuleStyle &&
        a.ColumnRuleColor.Equals(b.ColumnRuleColor);

    internal static void FragmentationHash(ref HashCode h, in ComputedValues v)
    {
        h.Add(v.BreakBefore);
        h.Add(v.BreakAfter);
        h.Add(v.BreakInside);
        h.Add(v.Contain);
        h.Add(v.Orphans);
        h.Add(v.Widows);
        h.Add(v.PageName, StringComparer.Ordinal);
        h.Add(v.BoxDecorationBreak);
        h.Add(v.ColumnCount);
        h.Add(v.ColumnWidth);
        h.Add(v.ColumnFill);
        h.Add(v.ColumnHeight);
        h.Add(v.ColumnWrap);
        h.Add(v.ColumnSpan);
        h.Add(v.ColumnRuleWidth);
        h.Add(v.ColumnRuleStyle);
        h.Add(v.ColumnRuleColor);
    }
}
