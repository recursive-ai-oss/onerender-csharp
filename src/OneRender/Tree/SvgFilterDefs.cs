using System.Text;
using OneRender.Style;
using RecursiveAI.OneHtml;

namespace OneRender.Tree;

/// <summary>A <c>&lt;filter&gt;</c> of an inline svg: its serialization without the region attributes, and those attributes as written.</summary>
internal sealed class FilterDef(string markup, string? x, string? y, string? width, string? height, bool userSpace, double fontSize = 16)
{
    /// <summary>The element and its children as XML, without <c>x</c>, <c>y</c>, <c>width</c>, <c>height</c> and <c>filterUnits</c> on the root.</summary>
    public string Markup { get; } = markup;

    /// <summary>The region attributes, or null when absent.</summary>
    public string? X { get; } = x;

    public string? Y { get; } = y;

    public string? Width { get; } = width;

    public string? Height { get; } = height;

    /// <summary>True for <c>filterUnits="userSpaceOnUse"</c>; the default is <c>objectBoundingBox</c> (Filter Effects 1 §15.1).</summary>
    public bool UserSpace { get; } = userSpace;

    /// <summary>The element's font size in px, for <c>em</c> in region attributes; 16 when it names none.</summary>
    public double FontSize { get; } = fontSize;
}

/// <summary>
/// Collects the <c>&lt;filter&gt;</c> elements of an inline svg so that CSS <c>filter: url(#id)</c> can use them. The walk is
/// iterative and bounded like the other svg readers.
/// </summary>
internal static class SvgFilterDefs
{
    /// <summary>The most filters kept per document.</summary>
    public const int MaxDefs = 256;

    /// <summary>Adds the filters found under <paramref name="root"/>; the first definition of an id wins.</summary>
    public static void Collect(Node root, Dictionary<string, FilterDef> defs, StringBuilder sb, StyleSource styles, ColorValue color, bool dark)
    {
        int nodes = 0;
        Node n = root;
        while (!n.IsNull)
        {
            if (++nodes > SvgSerializer.MaxNodes)
            {
                return;
            }

            if (n.Kind == NodeKind.Element && n.LocalName == "filter" && defs.Count < MaxDefs)
            {
                string? id = Attribute(n, "id");
                if (id is { Length: > 0 } && !defs.ContainsKey(id))
                {
                    string? markup = SvgSerializer.Serialize(n, sb, styles, color, dark, skipFilterRegion: true);
                    if (markup is not null)
                    {
                        markup = WithInheritedInterpolation(n, markup);
                        defs[id] = new FilterDef(markup, Attribute(n, "x"), Attribute(n, "y"), Attribute(n, "width"), Attribute(n, "height"),
                            string.Equals(Attribute(n, "filterUnits"), "userSpaceOnUse", StringComparison.Ordinal), FontSizeOf(n));
                    }
                }
            }

            Node first = n.FirstChild;
            if (!first.IsNull)
            {
                n = first;
                continue;
            }

            while (true)
            {
                if (n.Index == root.Index)
                {
                    return;
                }

                Node next = n.NextSibling;
                if (!next.IsNull)
                {
                    n = next;
                    break;
                }

                n = n.Parent;
                if (n.IsNull || n.Index == root.Index)
                {
                    return;
                }
            }
        }
    }

    private const string Interpolation = "color-interpolation-filters";

    // The filter is drawn apart from the elements around it, so the color space it inherits from them is written on it (Filter Effects 1
    // section 10).
    private static string WithInheritedInterpolation(Node filter, string markup)
    {
        for (Node e = filter; !e.IsNull && e.Kind == NodeKind.Element; e = e.Parent)
        {
            string? value = Attribute(e, Interpolation);
            if (Attribute(e, "style") is { } style && style.IndexOf(Interpolation, StringComparison.Ordinal) is var at and >= 0)
            {
                string rest = style[(at + Interpolation.Length)..];
                int end = rest.IndexOf(';', StringComparison.Ordinal);
                value = (end < 0 ? rest : rest[..end]).Trim().TrimStart(':').Trim();
            }

            if (value is null)
            {
                continue;
            }

            // The filter's own attribute is in the markup already.
            return e.Index != filter.Index && value.Equals("sRGB", StringComparison.OrdinalIgnoreCase)
                ? string.Concat("<filter " + Interpolation + "=\"sRGB\"", markup.AsSpan(7))
                : markup;
        }

        return markup;
    }

    // The font-size presentation attribute (or declaration in style) in px; em and rem in a region attribute resolve against it.
    private static double FontSizeOf(Node e)
    {
        string? v = Attribute(e, "font-size");
        if (v is null && Attribute(e, "style") is { } style)
        {
            int at = style.IndexOf("font-size:", StringComparison.Ordinal);
            if (at >= 0)
            {
                int end = style.IndexOf(';', at);
                v = style.Substring(at + 10, (end < 0 ? style.Length : end) - at - 10);
            }
        }

        if (v is not null)
        {
            ReadOnlySpan<char> t = v.AsSpan().Trim();
            if (t.EndsWith("px", StringComparison.Ordinal))
            {
                t = t[..^2];
            }

            if (double.TryParse(t, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double d) && double.IsFinite(d) && d > 0)
            {
                return d;
            }
        }

        return 16;
    }

    private static string? Attribute(Node e, string name)
    {
        foreach (Attr a in e.Attributes)
        {
            if (string.Equals(a.LocalName, name, StringComparison.Ordinal))
            {
                return a.Value.ToString();
            }
        }

        return null;
    }
}
