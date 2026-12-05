namespace OneRender.Style;

/// <summary>
/// How top-layer boxes are numbered in <see cref="ComputedValues.TopLayerOrder"/>: an element added to the top layer n-th gets 2n and its
/// <c>::backdrop</c> 2n - 1, so a backdrop paints directly below its element and above everything added before (CSS Position 4, top layer).
/// A drop-down list of a select uses <see cref="Popup"/>, above all of them.
/// </summary>
internal static class TopLayerRank
{
    /// <summary>The most elements the top layer ranks apart; later ones share the last place and keep tree order.</summary>
    public const int MaxElements = 120;

    /// <summary>The rank of an open drop-down list, above every element in the top layer.</summary>
    public const int Popup = 255;

    public static int Element(int order) => 2 * Math.Min(order, MaxElements);

    public static int Backdrop(int order) => Element(order) - 1;

    public static bool IsBackdrop(int rank) => (rank & 1) == 1 && rank < Popup;
}
