using OneRender.Style;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Css;

namespace OneRender.Tree;

/// <summary>
/// Filter Effects 1 §15.1: a primitive whose pixels may reveal a colour or a resource the page cannot read is tainted, and so is
/// everything computed from it. An <c>feDisplacementMap</c> whose map (<c>in2</c>) is tainted must pass its input through.
/// </summary>
internal static class SvgFilterTaint
{
    /// <summary>The ids of the displacement maps among <paramref name="filter"/>'s primitives that must pass through, or null.</summary>
    public static HashSet<int>? PassThrough(Node filter, StyleSource styles)
    {
        HashSet<int>? found = null;
        Dictionary<string, bool>? results = null;
        bool first = true, previous = false;
        int seen = 0;
        for (Node p = filter.FirstChild; !p.IsNull && seen++ < SvgSerializer.MaxNodes; p = p.NextSibling)
        {
            if (p.Kind != NodeKind.Element || !p.LocalName.StartsWith("fe", StringComparison.Ordinal))
            {
                continue;
            }

            // An input that is not named is the previous result; the first primitive's is SourceGraphic, which is tainted.
            bool fallback = first || previous;
            bool tainted;
            switch (p.LocalName)
            {
                case "feFlood":
                    tainted = UsesCurrentColor(p, "flood-color", styles);
                    break;
                case "feTurbulence":
                    tainted = false;
                    break;
                case "feImage":
                    // An image written into the page itself reveals nothing the page does not already have.
                    string href = (p.GetAttribute("href") ?? p.GetAttribute("xlink:href") ?? string.Empty).TrimStart();
                    tainted = !href.StartsWith("data:", StringComparison.OrdinalIgnoreCase);
                    break;
                case "feMerge":
                    tainted = false;
                    int nodes = 0;
                    for (Node m = p.FirstChild; !m.IsNull && nodes++ < SvgSerializer.MaxNodes; m = m.NextSibling)
                    {
                        if (m.Kind == NodeKind.Element && m.LocalName == "feMergeNode")
                        {
                            tainted |= Input(m.GetAttribute("in"), results, fallback);
                        }
                    }

                    break;
                default:
                    tainted = Input(p.GetAttribute("in"), results, fallback);
                    if (p.LocalName is "feBlend" or "feComposite" or "feDisplacementMap")
                    {
                        bool map = Input(p.GetAttribute("in2"), results, fallback);
                        if (p.LocalName == "feDisplacementMap" && map)
                        {
                            (found ??= []).Add(p.Index);
                        }
                        else
                        {
                            tainted |= map;
                        }
                    }
                    else if (p.LocalName == "feDropShadow")
                    {
                        tainted |= UsesCurrentColor(p, "flood-color", styles);
                    }
                    else if (p.LocalName is "feDiffuseLighting" or "feSpecularLighting")
                    {
                        tainted |= UsesCurrentColor(p, "lighting-color", styles);
                    }

                    break;
            }

            if (p.GetAttribute("result") is { Length: > 0 } result)
            {
                (results ??= new Dictionary<string, bool>(StringComparer.Ordinal))[result] = tainted;
            }

            previous = tainted;
            first = false;
        }

        return found;
    }

    private static bool Input(string? name, Dictionary<string, bool>? results, bool fallback) => name switch
    {
        null or "" => fallback,
        "SourceGraphic" or "SourceAlpha" or "BackgroundImage" or "BackgroundAlpha" or "FillPaint" or "StrokePaint" => true,
        _ => results is not null && results.TryGetValue(name, out bool tainted) ? tainted : fallback,
    };

    // The colour as the cascade or the attribute wrote it; currentcolor anywhere in it (inside color-mix() too) counts.
    private static bool UsesCurrentColor(Node primitive, string property, StyleSource styles)
    {
        Node n = primitive;
        for (int i = 0; i < 2 && !n.IsNull; i++, n = n.Parent)
        {
            string? value = null;
            if (!styles.IsNull && styles.GetStyle(n) is { } style && style.IsDeclared(property) && style.GetValue(property) is { IsInitial: false } v)
            {
                value = v.Text;
            }

            value ??= SvgSerializer.StyleDeclarationValue(n.GetAttribute("style"), property) ?? n.GetAttribute(property);
            if (value is null)
            {
                return false;
            }

            if (!value.Trim().Equals("inherit", StringComparison.OrdinalIgnoreCase))
            {
                return value.Contains("currentcolor", StringComparison.OrdinalIgnoreCase);
            }
        }

        return false;
    }
}
