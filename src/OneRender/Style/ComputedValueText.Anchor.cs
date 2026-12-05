namespace OneRender.Style;

// getComputedStyle text of the CSS Anchor Positioning 1 properties.
internal static partial class ComputedValueText
{
    /// <summary>The text of an anchor-positioning property, or null when <paramref name="id"/> is not one.</summary>
    private static string? AnchorText(PropertyId id, in ComputedValues v)
    {
        AnchorStyle a = v.Anchoring;
        switch (id)
        {
            case PropertyId.AnchorName: return a.Names is null ? "none" : string.Join(", ", a.Names);
            case PropertyId.AnchorScope:
                return a.ScopeKind switch { 1 => "all", 2 => a.ScopeNames is null ? "none" : string.Join(", ", a.ScopeNames), _ => "none" };
            case PropertyId.PositionAnchor:
                return a.AnchorKind switch { 1 => "none", 2 => "auto", 3 => a.AnchorName ?? "none", 4 => "match-parent", _ => "normal" };
            case PropertyId.PositionArea: return AnchorStyle.AreaText(a.Area);
            case PropertyId.PositionTryFallbacks:
            {
                if (a.Fallbacks is null || a.Fallbacks.Length == 0)
                {
                    return "none";
                }

                var parts = new string[a.Fallbacks.Length];
                for (int i = 0; i < parts.Length; i++)
                {
                    parts[i] = a.Fallbacks[i].Text;
                }

                return string.Join(", ", parts);
            }

            case PropertyId.PositionTryOrder:
                return a.TryOrder switch { 1 => "most-width", 2 => "most-height", 3 => "most-block-size", 4 => "most-inline-size", _ => "normal" };
            case PropertyId.PositionVisibility:
            {
                if (a.Visibility == 0)
                {
                    return "always";
                }

                var sb = new System.Text.StringBuilder();
                if ((a.Visibility & AnchorStyle.VisAnchorValid) != 0)
                {
                    sb.Append("anchors-valid");
                }

                if ((a.Visibility & AnchorStyle.VisAnchorVisible) != 0)
                {
                    sb.Append(sb.Length > 0 ? " " : "").Append("anchors-visible");
                }

                if ((a.Visibility & AnchorStyle.VisNoOverflow) != 0)
                {
                    sb.Append(sb.Length > 0 ? " " : "").Append("no-overflow");
                }

                return sb.ToString();
            }

            default: return null;
        }
    }
}
