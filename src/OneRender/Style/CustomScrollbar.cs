namespace OneRender.Style;

/// <summary>
/// A scroll container's scrollbars as <c>::-webkit-scrollbar</c> and its family style them. The pseudo-elements are not specified; what
/// follows is Chrome's behaviour: once <c>::-webkit-scrollbar</c> is styled the bars have no arrows, the track and thumb are transparent
/// until a rule paints them, and <c>scrollbar-width</c> or <c>scrollbar-color</c> other than <c>auto</c> turns the pseudo-elements off.
/// </summary>
/// <param name="Width">The width in px of the bar at the side; 0 for none.</param>
/// <param name="Height">The height in px of the bar at the bottom; 0 for none.</param>
/// <param name="Vertical">How the bar at the side looks.</param>
/// <param name="Horizontal">How the bar at the bottom looks.</param>
/// <param name="Corner">The color of the square where the two meet.</param>
internal sealed record CustomScrollbar(double Width, double Height, ScrollbarLook Vertical, ScrollbarLook Horizontal, ColorValue Corner);

/// <summary>The paint and thumb size of one custom scrollbar. Colors are resolved; lengths are px.</summary>
/// <param name="Background">The bar's own background.</param>
/// <param name="Track">The track's background, over the bar's.</param>
/// <param name="Thumb">The thumb's background.</param>
/// <param name="ThumbBorder">The color of the thumb's border.</param>
/// <param name="ThumbBorderWidth">The width of the thumb's border.</param>
/// <param name="ThumbFillInset">How far in from the thumb's edges its background starts (<c>background-clip</c>).</param>
/// <param name="ThumbRadius">The thumb's corner radius.</param>
/// <param name="ThumbLength">The thumb's length along the bar, or NaN to follow the share of the content in view.</param>
/// <param name="ThumbMinLength">The shortest the thumb gets.</param>
internal sealed record ScrollbarLook(
    ColorValue Background, ColorValue Track, ColorValue Thumb, ColorValue ThumbBorder, double ThumbBorderWidth, double ThumbFillInset,
    double ThumbRadius, double ThumbLength, double ThumbMinLength);
