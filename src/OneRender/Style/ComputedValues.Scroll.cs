namespace OneRender.Style;

// The properties that steer programmatic scrolling: scroll-behavior (CSSOM View §7.1), the scroll snap properties (CSS Scroll Snap 1)
// and scroll-margin / scroll-padding, which scrollIntoView and snapping read. None of them is inherited and none affects layout or paint.
public partial struct ComputedValues
{
    private static void InitScroll(ref ComputedValues v)
    {
        v.ScrollBehavior = ScrollBehaviorKind.Auto;
        v.TouchAction = TouchActionKinds.Auto;
        v.OverflowAnchor = OverflowAnchorKind.Auto;
        v.ScrollInitialTarget = false;
        v.ContentVisibility = ContentVisibilityKind.Visible;
        v.ContainerW = v.ContainerH = v.OwnContainerW = v.OwnContainerH = -1;
        v.ScrollSnapType = ScrollSnapAxis.None;
        v.ScrollSnapStrictness = ScrollSnapStrictness.Proximity;
        v.ScrollSnapAlignBlock = ScrollSnapAlignKind.None;
        v.ScrollSnapAlignInline = ScrollSnapAlignKind.None;
        v.ScrollSnapStop = ScrollSnapStopKind.Normal;
        v.OverscrollX = v.OverscrollY = OverscrollKind.Auto;
        v.ScrollMarginTop = v.ScrollMarginRight = v.ScrollMarginBottom = v.ScrollMarginLeft = 0;
        v.ScrollPaddingTop = v.ScrollPaddingRight = v.ScrollPaddingBottom = v.ScrollPaddingLeft = Length.Auto;
    }

    internal static bool ScrollEquals(in ComputedValues a, in ComputedValues b) =>
        a.ScrollBehavior == b.ScrollBehavior && a.TouchAction == b.TouchAction && a.OverflowAnchor == b.OverflowAnchor && a.ScrollInitialTarget == b.ScrollInitialTarget && a.ContentVisibility == b.ContentVisibility && a.InSkippedSubtree == b.InSkippedSubtree && a.DetailsClosed == b.DetailsClosed && a.ContainerW == b.ContainerW && a.ContainerH == b.ContainerH && a.OwnContainerW == b.OwnContainerW && a.OwnContainerH == b.OwnContainerH && a.ScrollSnapType == b.ScrollSnapType && a.ScrollSnapStrictness == b.ScrollSnapStrictness
        && a.ScrollSnapAlignBlock == b.ScrollSnapAlignBlock && a.ScrollSnapAlignInline == b.ScrollSnapAlignInline && a.ScrollSnapStop == b.ScrollSnapStop && a.OverscrollX == b.OverscrollX && a.OverscrollY == b.OverscrollY
        && a.ScrollMarginTop.Equals(b.ScrollMarginTop) && a.ScrollMarginRight.Equals(b.ScrollMarginRight) && a.ScrollMarginBottom.Equals(b.ScrollMarginBottom) && a.ScrollMarginLeft.Equals(b.ScrollMarginLeft)
        && a.ScrollPaddingTop.Equals(b.ScrollPaddingTop) && a.ScrollPaddingRight.Equals(b.ScrollPaddingRight) && a.ScrollPaddingBottom.Equals(b.ScrollPaddingBottom) && a.ScrollPaddingLeft.Equals(b.ScrollPaddingLeft);

    internal static void ScrollHash(ref HashCode h, in ComputedValues v)
    {
        h.Add(v.ScrollBehavior);
        h.Add(v.TouchAction);
        h.Add(v.OverflowAnchor);
        h.Add(v.ScrollInitialTarget);
        h.Add(v.ContentVisibility);
        h.Add(v.InSkippedSubtree);
        h.Add(v.DetailsClosed);
        h.Add(v.ContainerW);
        h.Add(v.ContainerH);
        h.Add(v.OwnContainerW);
        h.Add(v.OwnContainerH);
        h.Add(v.ScrollSnapType);
        h.Add(v.ScrollSnapStrictness);
        h.Add(v.ScrollSnapAlignBlock);
        h.Add(v.ScrollSnapAlignInline);
        h.Add(v.ScrollSnapStop);
        h.Add(v.OverscrollX);
        h.Add(v.OverscrollY);
        h.Add(v.ScrollMarginTop);
        h.Add(v.ScrollMarginRight);
        h.Add(v.ScrollMarginBottom);
        h.Add(v.ScrollMarginLeft);
        h.Add(v.ScrollPaddingTop);
        h.Add(v.ScrollPaddingRight);
        h.Add(v.ScrollPaddingBottom);
        h.Add(v.ScrollPaddingLeft);
    }
}
