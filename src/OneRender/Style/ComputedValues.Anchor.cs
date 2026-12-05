namespace OneRender.Style;

// CSS Anchor Positioning 1 computed values.
public partial struct ComputedValues
{
    /// <summary>The anchor-positioning properties, never null.</summary>
    internal readonly AnchorStyle Anchoring => AnchorData ?? AnchorStyle.Default;
}
