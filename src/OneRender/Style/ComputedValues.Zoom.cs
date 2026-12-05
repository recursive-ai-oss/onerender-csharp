namespace OneRender.Style;

public partial struct ComputedValues
{
    /// <summary>
    /// The element's effective zoom (CSS Viewport 1 §4): the product of its <c>zoom</c> and its ancestors'. 1 when nothing is zoomed. Every
    /// length in these values is already multiplied by it; divide by it to get the unscaled value script and computed-style APIs report.
    /// </summary>
    public readonly double Zoom => Ext.EffZoom > 0 ? Ext.EffZoom : 1;
}
