namespace OneRender.Forms;

/// <summary>
/// A part of a native control that the engine paints inside the control's box without a node of its own, as the user agent shadow tree of a
/// browser's control would hold. <see cref="Interaction.LayoutQueries.TryGetControlPartRect(RecursiveAI.OneHtml.Node, ControlPart, out Layout.Rect)"/> reports its box.
/// </summary>
public enum ControlPart : byte
{
    /// <summary>The bar of a <c>meter</c> (<c>::-webkit-meter-bar</c>): the whole track, centered across the control.</summary>
    MeterBar,

    /// <summary>
    /// The filled part of a <c>meter</c> (<c>::-webkit-meter-optimum-value</c>, <c>-suboptimum-value</c> or <c>-even-less-good-value</c>,
    /// whichever the value's region selects): it starts at the bar's inline-start side and is zero wide for a value at the minimum.
    /// </summary>
    MeterValue,
}
