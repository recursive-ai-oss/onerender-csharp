using OneRender.Style;
using OneRender.Tree;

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

    /// <summary>
    /// The width in px of the bar at the side of a box: 15 for <c>auto</c>, 10 for <c>thin</c>, 0 for <c>none</c> (CSS Scrollbars 1 §3), or what
    /// <c>::-webkit-scrollbar</c> gives it.
    /// </summary>
    public static double Width(in ComputedValues v) => v.CustomScrollbar is { } custom ? custom.Width : Standard(in v);

    /// <summary>The height in px of the bar at the bottom of a box.</summary>
    public static double Height(in ComputedValues v) => v.CustomScrollbar is { } custom ? custom.Height : Standard(in v);

    private static double Standard(in ComputedValues v) => v.ScrollbarWidth switch
    {
        ScrollbarWidthKind.None => 0,
        ScrollbarWidthKind.Thin => 10,
        _ => 15,
    };

    /// <summary>
    /// The custom scrollbar of the viewport: the body's <c>::-webkit-scrollbar</c> when it has one, else the root's, unless the root's
    /// <c>scrollbar-width</c> or <c>scrollbar-color</c> asks for the ordinary ones.
    /// </summary>
    public static CustomScrollbar? ViewportCustom(Tree.BoxTree boxes)
    {
        Box root = boxes.Root;
        if (root.IsNull)
        {
            return null;
        }

        ref readonly ComputedValues rv = ref root.Values;
        if (rv.ScrollbarWidth != ScrollbarWidthKind.Auto || !rv.ScrollbarColorAuto)
        {
            return null;
        }

        Box body = boxes.BodyBox();
        return (body.IsNull ? null : body.Values.CustomScrollbar) ?? rv.CustomScrollbar;
    }

    /// <summary>The width of the viewport's bar at the side and the height of its bar at the bottom, in px.</summary>
    public static (double Width, double Height) ViewportSize(Tree.BoxTree boxes)
    {
        if (ViewportCustom(boxes) is { } custom)
        {
            return (custom.Width, custom.Height);
        }

        double t = boxes.Root.IsNull ? 0 : Standard(in boxes.Root.Values);
        return (t, t);
    }

    /// <summary>
    /// Whether a box gets scrollbars at all. A text area scrolls its own text and keeps the space its column count already reserves,
    /// so it is left out here.
    /// </summary>
    public static bool Applies(in ComputedValues v) => v.IsScrollContainer && v.Control != Forms.ControlKind.TextArea && (Width(in v) > 0 || Height(in v) > 0);

    /// <summary>The bars a box with these overflow values wants when its content does or does not extend beyond the scrollport on each axis.</summary>
    public static byte Desired(OverflowKind overflowX, OverflowKind overflowY, double width, double height, bool exceedsY, bool exceedsX)
    {
        byte bits = 0;
        if (width > 0 && (overflowY == OverflowKind.Scroll || (overflowY == OverflowKind.Auto && exceedsY)))
        {
            bits |= Vertical;
        }

        if (height > 0 && (overflowX == OverflowKind.Scroll || (overflowX == OverflowKind.Auto && exceedsX)))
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
        double t = Width(in v), bt = Height(in v);
        if (!(t > 0 || bt > 0) || v.Control == Forms.ControlKind.TextArea)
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
            bottom = bt;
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
        (double t, double bt) = ViewportSize(boxes);
        if (!(t > 0 || bt > 0))
        {
            return;
        }

        ViewportOverflow.Resolve(boxes, out OverflowKind ox, out OverflowKind oy, out _);
        bool vertical = rv.WritingMode != WritingModeKind.HorizontalTb;
        bool stable = rv.ScrollbarGutter != ScrollbarGutterKind.Auto && (vertical ? ox : oy) is OverflowKind.Hidden or OverflowKind.Scroll or OverflowKind.Auto;
        if ((bars & Vertical) != 0 || (stable && !vertical))
        {
            right = t;
        }

        if (stable && !vertical && rv.ScrollbarGutter == ScrollbarGutterKind.StableBothEdges)
        {
            left = t;
        }

        if ((bars & Horizontal) != 0 || (stable && vertical))
        {
            bottom = bt;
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
        if (v.WritingMode == WritingModeKind.HorizontalTb || v.ScrollbarGutter == ScrollbarGutterKind.Auto)
        {
            Gutters(in v, bars, out left, out right, out bottom);
            return;
        }

        // CSS Overflow 4 §3: the stable gutter is at the inline edges, which in a vertical writing mode are the top and bottom ones.
        ComputedValues plain = v;
        plain.ScrollbarGutter = ScrollbarGutterKind.Auto;
        Gutters(in plain, bars, out left, out right, out bottom);
        bool scrolls = v.OverflowX is OverflowKind.Hidden or OverflowKind.Scroll or OverflowKind.Auto
            || v.OverflowY is OverflowKind.Hidden or OverflowKind.Scroll or OverflowKind.Auto;
        if (scrolls)
        {
            bottom = Height(in v);
        }
    }
}
