using OneRender.Style;

namespace OneRender.Layout;

/// <summary>
/// Where the parts of one classic scrollbar are: a bar of the given thickness holds a button (an arrow) at each end and, between them,
/// the track with the thumb. All values are px along the bar's own axis, measured from its start edge (the top of a vertical bar, the left
/// of a horizontal one).
/// </summary>
internal readonly struct ScrollbarAxis
{
    public ScrollbarAxis(bool vertical, double x, double y, double length, double thickness, double client, double content, ScrollbarLook? look = null)
    {
        Vertical = vertical;
        X = x;
        Y = y;
        Length = length;
        Thickness = thickness;
        Client = client;
        Content = content;
        Look = look;
        if (look is not null)
        {
            // A custom bar has no buttons: the track is the whole bar, and there is no thumb when there is nothing to scroll.
            TrackLength = Math.Max(0, length);
            double share = !double.IsNaN(look.ThumbLength) ? look.ThumbLength : content > 0 ? Math.Round(TrackLength * client / content, MidpointRounding.AwayFromZero) : TrackLength;
            ThumbLength = content > client ? Math.Min(TrackLength, Math.Max(look.ThumbMinLength, share)) : 0;
            return;
        }

        bool thin = thickness < 15;
        // The thumb runs between the buttons, kept a few px away from them (3 px, 2 px for a thin bar), and is never shorter than 17 px (11 px thin).
        double inset = thin ? 2 : 3;
        double minThumb = thin ? 11 : 17;
        TrackStart = thickness + inset;
        TrackLength = Math.Max(0, length - (2 * thickness) - (2 * inset));
        double len = content > 0 ? Math.Round(TrackLength * client / content, MidpointRounding.AwayFromZero) : TrackLength;
        ThumbLength = Math.Min(TrackLength, Math.Max(minThumb, len));
    }

    /// <summary>True for a bar along the right or left edge.</summary>
    public bool Vertical { get; }

    /// <summary>The bar's left edge in px.</summary>
    public double X { get; }

    /// <summary>The bar's top edge in px.</summary>
    public double Y { get; }

    /// <summary>The bar's extent along its axis.</summary>
    public double Length { get; }

    /// <summary>The bar's extent across its axis.</summary>
    public double Thickness { get; }

    /// <summary>The scrollport's extent along the axis.</summary>
    public double Client { get; }

    /// <summary>The scrollable area's extent along the axis.</summary>
    public double Content { get; }

    /// <summary>Where the thumb's travel starts, from the start of the bar.</summary>
    public double TrackStart { get; }

    /// <summary>How far the thumb's extent can travel along; the thumb's own length comes out of it.</summary>
    public double TrackLength { get; }

    /// <summary>The thumb's length.</summary>
    public double ThumbLength { get; }

    /// <summary>How <c>::-webkit-scrollbar</c> styles the bar; null for an ordinary one.</summary>
    public ScrollbarLook? Look { get; }

    /// <summary>True when the bar has buttons and is long enough to hold both.</summary>
    public bool HasButtons => Look is null && Length >= 2 * Thickness;

    /// <summary>The thumb's start from the bar's start for a scroll position's fraction of its range (0 to 1): whole px, rounded down.</summary>
    public double ThumbStart(double fraction) => TrackStart + Math.Floor(Math.Clamp(fraction, 0, 1) * (TrackLength - ThumbLength) + 1e-9);

    /// <summary>How many px of scrolling one px of thumb travel is worth, for a range of <paramref name="range"/> px.</summary>
    public double ScrollPerThumbPixel(double range) => TrackLength > ThumbLength ? range / (TrackLength - ThumbLength) : 0;
}

/// <summary>The scrollbars of one scroll container or of the viewport, placed.</summary>
internal static class ScrollbarGeometry
{
    /// <summary>
    /// Places the bars of a scrollport. <paramref name="x"/>, <paramref name="y"/>, <paramref name="w"/> and <paramref name="h"/> are the padding box
    /// (the area inside the border); <paramref name="range"/> is the scroll range, whose extent added to the scrollport is the scrollable area.
    /// </summary>
    public static void Place(byte bars, bool rtl, double width, double height, CustomScrollbar? custom, double x, double y, double w, double h, double gutterLeft, double gutterRight, double gutterBottom,
        in ScrollRange range, out ScrollbarAxis vertical, out ScrollbarAxis horizontal)
    {
        bool v = (bars & ScrollbarBits.Vertical) != 0, hz = (bars & ScrollbarBits.Horizontal) != 0;
        double clientW = Math.Max(0, w - gutterLeft - gutterRight), clientH = Math.Max(0, h - gutterBottom);
        vertical = default;
        horizontal = default;
        if (v)
        {
            double bx = rtl ? x : x + w - width;
            vertical = new ScrollbarAxis(true, bx, y, clientH, width, clientH, clientH + (range.MaxY - range.MinY), custom?.Vertical);
        }

        if (hz)
        {
            double x0 = x + (v && rtl ? width : 0);
            double x1 = x + w - (v && !rtl ? width : 0);
            horizontal = new ScrollbarAxis(false, x0, y + h - height, Math.Max(0, x1 - x0), height, clientW, clientW + (range.MaxX - range.MinX), custom?.Horizontal);
        }
    }
}
