using OneRender.Style;

namespace OneRender.Layout;

/// <summary>Whether layout gives scroll containers scrollbars.</summary>
public enum ScrollbarMode : byte
{
    /// <summary>No scrollbars: nothing takes space and nothing is painted; boxes still scroll. Paged output and low-level layout (the default of a layout input) use this.</summary>
    Hidden,

    /// <summary>
    /// Classic scrollbars, as a desktop browser shows them: a scroll container whose <c>overflow</c> is <c>scroll</c>, or <c>auto</c> with content
    /// beyond its box, keeps a gutter of 15 px (10 px for <c>scrollbar-width: thin</c>) between its border and its content, and the display list
    /// paints a track and a thumb there. The viewport has one too when the document is taller or wider than it.
    /// </summary>
    Classic,
}

/// <summary>The scrollbars a box has after layout, as bits in the box tree.</summary>
internal static class ScrollbarBits
{
    /// <summary>A vertical scrollbar is shown.</summary>
    public const byte Vertical = 1;

    /// <summary>A horizontal scrollbar is shown.</summary>
    public const byte Horizontal = 2;

    /// <summary>The thickness of a scrollbar in px: 15 for <c>auto</c>, 10 for <c>thin</c>, 0 for <c>none</c> (CSS Scrollbars 1 §3).</summary>
    public static double Thickness(in ComputedValues v) => v.ScrollbarWidth switch
    {
        ScrollbarWidthKind.None => 0,
        ScrollbarWidthKind.Thin => 10,
        _ => 15,
    };

    /// <summary>
    /// Whether a box gets scrollbars at all. A text area scrolls its own text and keeps the space its column count already reserves,
    /// so it is left out here.
    /// </summary>
    public static bool Applies(in ComputedValues v) => v.IsScrollContainer && v.Control != Forms.ControlKind.TextArea && Thickness(in v) > 0;

    /// <summary>The bars a box with these overflow values wants when its content does or does not extend beyond the scrollport on each axis.</summary>
    public static byte Desired(OverflowKind overflowX, OverflowKind overflowY, double thickness, bool exceedsY, bool exceedsX)
    {
        if (!(thickness > 0))
        {
            return 0;
        }

        byte bits = 0;
        if (overflowY == OverflowKind.Scroll || (overflowY == OverflowKind.Auto && exceedsY))
        {
            bits |= Vertical;
        }

        if (overflowX == OverflowKind.Scroll || (overflowX == OverflowKind.Auto && exceedsX))
        {
            bits |= Horizontal;
        }

        return bits;
    }

    /// <summary>
    /// The gutters of a box in px. A vertical scrollbar sits at the end edge (the right edge, or the left one for <c>direction: rtl</c>);
    /// <c>scrollbar-gutter: stable</c> keeps that gutter without a bar and <c>both-edges</c> mirrors it at the start edge (CSS Overflow 4 §3).
    /// A horizontal scrollbar sits at the bottom.
    /// </summary>
    public static void Gutters(in ComputedValues v, byte bars, out double left, out double right, out double bottom)
    {
        left = right = bottom = 0;
        double t = Thickness(in v);
        if (!(t > 0) || v.Control == Forms.ControlKind.TextArea)
        {
            return;
        }

        bool stable = v.ScrollbarGutter != ScrollbarGutterKind.Auto && v.OverflowY is OverflowKind.Hidden or OverflowKind.Scroll or OverflowKind.Auto;
        if ((bars & Vertical) != 0 || stable)
        {
            // In a vertical frame the bit stands for the page's bottom bar, which sits at the frame's right edge whatever the direction.
            if (v.Direction == DirectionKind.Rtl && v.OwnFrame == FlowFrame.HorizontalTb)
            {
                left = t;
            }
            else
            {
                right = t;
            }

            if (v.ScrollbarGutter == ScrollbarGutterKind.StableBothEdges && stable)
            {
                left = right = t;
            }
        }

        if ((bars & Horizontal) != 0)
        {
            bottom = t;
        }
    }

    /// <summary>
    /// The viewport's gutters: its classic scrollbars plus what the root's <c>scrollbar-gutter</c> keeps (CSS Overflow 4 §3: the root's value
    /// applies to the viewport). The bar is always taken at the right edge, which is where the viewport's bar is laid out and painted.
    /// </summary>
    public static void ViewportGutters(Tree.BoxTree boxes, byte bars, out double left, out double right, out double bottom)
    {
        left = right = bottom = 0;
        ref readonly ComputedValues rv = ref boxes.Root.Values;
        double t = Thickness(in rv);
        if (!(t > 0))
        {
            return;
        }

        ViewportOverflow.Resolve(boxes, out _, out OverflowKind oy, out _);
        bool stable = rv.ScrollbarGutter != ScrollbarGutterKind.Auto && oy is OverflowKind.Hidden or OverflowKind.Scroll or OverflowKind.Auto;
        if ((bars & Vertical) != 0 || stable)
        {
            right = t;
        }

        if (stable && rv.ScrollbarGutter == ScrollbarGutterKind.StableBothEdges)
        {
            left = t;
        }

        if ((bars & Horizontal) != 0)
        {
            bottom = t;
        }
    }

    /// <summary>
    /// The bars of a box in physical terms. Layout records them in the box's own flow frame, where a vertical writing mode's inline
    /// axis is the page's vertical one, so the two bits trade places for a vertical box (CSS Writing Modes 4 §7.1).
    /// </summary>
    public static byte Physical(byte bars, in ComputedValues v)
    {
        if (v.OwnFrame == FlowFrame.HorizontalTb || bars == 0 || bars == (Vertical | Horizontal))
        {
            return bars;
        }

        return bars == Vertical ? Horizontal : Vertical;
    }

    /// <summary>The gutters of a box of the tree, from the bars layout gave it.</summary>
    public static void GuttersOf(Tree.BoxTree boxes, int box, in ComputedValues v, out double left, out double right, out double bottom)
    {
        byte bars = box < 0 ? (byte)0 : boxes.BarsOf(box);
        Gutters(in v, bars, out left, out right, out bottom);
    }

    /// <summary>The gutters of a box in the page's own sides, from the bars layout gave it (<see cref="Physical"/>).</summary>
    public static void PhysicalGuttersOf(Tree.BoxTree boxes, int box, in ComputedValues v, out double left, out double right, out double bottom)
    {
        byte bars = box < 0 ? (byte)0 : Physical(boxes.BarsOf(box), in v);
        Gutters(in v, bars, out left, out right, out bottom);
    }
}
