namespace OneRender.Style;

// The flow-relative properties and shorthands of CSS Logical Properties 1, as the physical ones they stand for on an element (CSS Writing
// Modes 4 section 6.4). The cascade maps them for style sheets; transitions and script keyframes name them too.
internal static class LogicalProperties
{
    private static readonly string[] Sides = ["top", "right", "bottom", "left"];

    public static bool IsLogical(string name) => TryMap(name, WritingModeKind.HorizontalTb, false, out _, out _);

    /// <summary>Every logical name, for tables built once.</summary>
    public static IEnumerable<string> Names()
    {
        foreach (string axis in (string[])["inline", "block"])
        {
            yield return axis + "-size";
            yield return "min-" + axis + "-size";
            yield return "max-" + axis + "-size";
            foreach (string side in (string[])["", "-start", "-end"])
            {
                yield return "margin-" + axis + side;
                yield return "padding-" + axis + side;
                yield return "inset-" + axis + side;
                foreach (string suffix in (string[])["", "-width", "-style", "-color"])
                {
                    yield return "border-" + axis + side + suffix;
                }
            }
        }
    }

    /// <summary>
    /// The physical names <paramref name="name"/> stands for: one, or for a two-sided shorthand the start side and then the end side.
    /// <paramref name="perSide"/> is true when a value of the shorthand lists one component for each of them.
    /// </summary>
    public static bool TryMap(string name, WritingModeKind mode, bool rtl, out string[] physical, out bool perSide)
    {
        physical = [];
        perSide = false;
        bool horizontal = mode == WritingModeKind.HorizontalTb;
        string prefix = name.StartsWith("min-", StringComparison.Ordinal) ? "min-" : name.StartsWith("max-", StringComparison.Ordinal) ? "max-" : string.Empty;
        string rest = name.Substring(prefix.Length);
        if (rest is "inline-size" or "block-size")
        {
            physical = [prefix + ((rest == "inline-size") == horizontal ? "width" : "height")];
            return true;
        }

        if (prefix.Length > 0)
        {
            return false;
        }

        string[] parts = name.Split('-');
        if (parts.Length < 2 || parts[0] is not ("margin" or "padding" or "inset" or "border") || parts[1] is not ("inline" or "block"))
        {
            return false;
        }

        bool inline = parts[1] == "inline";
        int next = 2;
        int end = next < parts.Length && parts[next] is "start" or "end" ? (parts[next++] == "end" ? 1 : 0) : -1;
        string suffix = next < parts.Length ? parts[next++] : string.Empty;
        if (next != parts.Length || (suffix.Length > 0 && (parts[0] != "border" || suffix is not ("width" or "style" or "color"))))
        {
            return false;
        }

        int start = StartSide(inline, mode, rtl);
        string Physical(int side) => parts[0] == "inset" ? Sides[side] : parts[0] + "-" + Sides[side] + (suffix.Length > 0 ? "-" + suffix : string.Empty);
        physical = end < 0 ? [Physical(start), Physical((start + 2) % 4)] : [Physical(end == 0 ? start : (start + 2) % 4)];

        // border-block and border-inline give both sides the same width, style and color.
        perSide = end < 0 && !(parts[0] == "border" && suffix.Length == 0);
        return true;
    }

    // The index in Sides of the start side of the inline or the block axis.
    private static int StartSide(bool inline, WritingModeKind mode, bool rtl)
    {
        if (mode == WritingModeKind.HorizontalTb)
        {
            return !inline ? 0 : rtl ? 1 : 3;
        }

        if (!inline)
        {
            return mode is WritingModeKind.VerticalRl or WritingModeKind.SidewaysRl ? 1 : 3;
        }

        // Inline text runs downwards, except in sideways-lr; right-to-left reverses it.
        return (mode == WritingModeKind.SidewaysLr) != rtl ? 2 : 0;
    }
}
