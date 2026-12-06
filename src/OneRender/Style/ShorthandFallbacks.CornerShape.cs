using RecursiveAI.OneHtml.Css;

namespace OneRender.Style;

internal static partial class ShorthandFallbacks
{
    // CSS Borders 4 section 3.8: corner-shape and the physical corner-<side>-shape shorthands. The logical ones depend on the element's
    // writing mode, which a declaration does not know, so they are not expanded here.
    private static bool IsCornerShapeShorthand(string name) => name.ToLowerInvariant() is "corner-shape" or "corner-top-shape" or "corner-right-shape"
        or "corner-bottom-shape" or "corner-left-shape";

    /// <summary>
    /// For a flow-relative corner shape property (<c>corner-start-start-shape</c> and its siblings, <c>corner-block-start-shape</c> and the other
    /// side shorthands) the physical property whose value grammar it shares; null for any other name.
    /// </summary>
    internal static string? LogicalCornerShapeGrammar(string name) => name.ToLowerInvariant() switch
    {
        "corner-start-start-shape" or "corner-start-end-shape" or "corner-end-start-shape" or "corner-end-end-shape" => "corner-top-left-shape",
        "corner-block-start-shape" or "corner-block-end-shape" or "corner-inline-start-shape" or "corner-inline-end-shape" => "corner-top-shape",
        _ => null,
    };

    private static ReadOnlySpan<PropertyId> CornerShapeLonghands(string name) => name.ToLowerInvariant() switch
    {
        "corner-top-shape" => [PropertyId.CornerTopLeftShape, PropertyId.CornerTopRightShape],
        "corner-right-shape" => [PropertyId.CornerTopRightShape, PropertyId.CornerBottomRightShape],
        "corner-bottom-shape" => [PropertyId.CornerBottomLeftShape, PropertyId.CornerBottomRightShape],
        "corner-left-shape" => [PropertyId.CornerTopLeftShape, PropertyId.CornerBottomLeftShape],
        _ => [PropertyId.CornerTopLeftShape, PropertyId.CornerTopRightShape, PropertyId.CornerBottomRightShape, PropertyId.CornerBottomLeftShape],
    };

    private static bool ExpandCornerShape(string name, ComponentValueList value, List<(PropertyId, ComponentValueList)> output)
    {
        var parts = new string[4];
        int n = 0;
        bool all = name.Equals("corner-shape", StringComparison.OrdinalIgnoreCase);
        int max = all ? 4 : 2;
        foreach (ComponentValue part in value)
        {
            if (part.IsWhitespace)
            {
                continue;
            }

            if (n == max)
            {
                return false;
            }

            parts[n++] = part.Raw.ToString();
        }

        if (n == 0)
        {
            return false;
        }

        ReadOnlySpan<PropertyId> targets = CornerShapeLonghands(name);
        if (all)
        {
            // Like border-radius: a missing right is the top, a missing bottom is the top, a missing left is the right.
            string tl = parts[0], tr = n > 1 ? parts[1] : tl, br = n > 2 ? parts[2] : tl, bl = n > 3 ? parts[3] : tr;
            output.Add((targets[0], Text(tl)));
            output.Add((targets[1], Text(tr)));
            output.Add((targets[2], Text(br)));
            output.Add((targets[3], Text(bl)));
            return true;
        }

        output.Add((targets[0], Text(parts[0])));
        output.Add((targets[1], Text(n > 1 ? parts[1] : parts[0])));
        return true;
    }
}
