namespace OneRender.Style;

// CSS Anchor Positioning 1 computed values.
public partial struct ComputedValues
{
    /// <summary>The anchor-positioning properties of the style, or null when none is set (every property has its initial value).</summary>
    internal AnchorStyle? AnchorData { get; set; }

    /// <summary>The anchor-positioning properties, never null.</summary>
    internal readonly AnchorStyle Anchoring => AnchorData ?? AnchorStyle.Default;
}
