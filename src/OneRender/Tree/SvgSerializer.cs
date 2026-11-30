using System.Globalization;
using System.Text;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Css;

namespace OneRender.Tree;

/// <summary>
/// Writes an inline <c>&lt;svg&gt;</c> element and its subtree as XML so the SVG renderer can read it. The walk is iterative
/// and bounded by a node count and a size, so a hostile document costs a bounded amount of work.
/// </summary>
internal static class SvgSerializer
{
    /// <summary>The most nodes one inline svg may have.</summary>
    public const int MaxNodes = 20_000;

    /// <summary>The largest serialization, in characters.</summary>
    public const int MaxChars = 1 << 20;

    /// <summary>Serializes <paramref name="root"/>; null when the subtree has too many nodes or is too large.</summary>
    public static string? Serialize(Node root, StringBuilder sb, StyleSource styles = default)
    {
        sb.Clear();
        int nodes = 0;
        Node n = root;
        while (true)
        {
            if (++nodes > MaxNodes || sb.Length > MaxChars)
            {
                return null;
            }

            bool descend = false;
            if (n.Kind == NodeKind.Element)
            {
                sb.Append('<').Append(n.LocalName);
                bool styled = false;
                if (!styles.IsNull && n.Namespace == ElementNamespace.Svg)
                {
                    styled = AppendCascadedStyle(sb, styles.GetStyle(n), n, n.Index == root.Index);
                }

                foreach (Attr a in n.Attributes)
                {
                    if (styled && a.QualifiedName == "style")
                    {
                        continue; // merged into the style written above
                    }

                    sb.Append(' ').Append(a.QualifiedName).Append("=\"");
                    Escape(sb, a.Value, true);
                    sb.Append('"');
                }

                Node first = n.FirstChild;
                if (first.IsNull)
                {
                    sb.Append("/>");
                }
                else
                {
                    sb.Append('>');
                    n = first;
                    descend = true;
                }
            }
            else if (n.Kind == NodeKind.Text)
            {
                Escape(sb, n.Data, false);
            }

            if (descend)
            {
                continue;
            }

            // Advance: next sibling, or up (closing each parent) until the root is closed.
            while (true)
            {
                if (n.Index == root.Index)
                {
                    return sb.ToString();
                }

                Node next = n.NextSibling;
                if (!next.IsNull)
                {
                    n = next;
                    break;
                }

                n = n.Parent;
                sb.Append("</").Append(n.LocalName).Append('>');
                if (n.Index == root.Index)
                {
                    return sb.ToString();
                }
            }
        }
    }

    // The properties the SVG renderer reads from a style attribute (SVG 2 section 6.4, presentation attributes). Names OneHtml's
    // property table does not know simply read as null and are skipped.
    private static readonly string[] CascadedProperties =
    [
        "clip-path", "clip-rule", "color", "color-interpolation", "color-rendering", "direction", "display", "dominant-baseline", "fill", "fill-opacity",
        "fill-rule", "filter", "flood-color", "flood-opacity", "font-family", "font-size", "font-stretch", "font-style", "font-variant", "font-weight",
        "image-rendering", "letter-spacing", "lighting-color", "marker-end", "marker-mid", "marker-start", "mask", "opacity", "paint-order",
        "pointer-events", "shape-rendering", "stop-color", "stop-opacity", "stroke", "stroke-dasharray", "stroke-dashoffset", "stroke-linecap",
        "stroke-linejoin", "stroke-miterlimit", "stroke-opacity", "stroke-width", "text-anchor", "text-decoration", "text-rendering",
        "vector-effect", "visibility", "word-spacing", "writing-mode",
    ];

    // SVG 2 section 6.1 and CSS Cascade 4: author rules and the style attribute beat presentation attributes, which beat inheritance.
    // The renderer applies the attributes and inheritance itself, so only what the page's cascade declared for this element goes out
    // as a style attribute (written before the element's own style attribute, which therefore still wins ties). The outermost svg
    // also takes what its HTML ancestors pass down (fill, color, font-*), unless it has the attribute of that name; for deeper
    // elements the parent's declared values reach them through the renderer's own inheritance.
    private static bool AppendCascadedStyle(StringBuilder sb, ComputedStyle style, Node element, bool isRoot)
    {
        bool open = false;
        foreach (string name in CascadedProperties)
        {
            StyleValue? v = style.GetValue(name);
            if (v is null || v.IsInitial || v.Source is not { } src || src.Origin == StyleOrigin.UserAgent)
            {
                continue;
            }

            if (!style.IsDeclared(name) && (!isRoot || element.HasAttribute(name)))
            {
                continue;
            }

            string text = v.Text;
            if (text.Length == 0)
            {
                continue;
            }

            sb.Append(open ? ";" : " style=\"").Append(name).Append(':');
            open = true;
            Escape(sb, text, true);
            if (src.IsImportant)
            {
                sb.Append(" !important");
            }
        }

        if (!open)
        {
            return false;
        }

        if (element.GetAttribute("style") is { Length: > 0 } own)
        {
            sb.Append(';');
            Escape(sb, own, true);
        }

        sb.Append('"');
        return true;
    }

    private static void Escape(StringBuilder sb, ReadOnlySpan<char> text, bool attribute)
    {
        foreach (char c in text)
        {
            switch (c)
            {
                case '&': sb.Append("&amp;"); break;
                case '<': sb.Append("&lt;"); break;
                case '>': sb.Append("&gt;"); break;
                case '"' when attribute: sb.Append("&quot;"); break;
                case < ' ' when c is not ('\t' or '\n' or '\r'): break; // not valid in XML 1.0
                default: sb.Append(c); break;
            }
        }
    }

    /// <summary>SVG 2 §8.2 and HTML §15.4: the natural width and height of the root from its attributes, and the ratio of its viewBox.</summary>
    public static void ReadSize(Node root, out double width, out double height, out double ratio)
    {
        width = height = double.NaN;
        ratio = 0;
        Span<double> nums = stackalloc double[4];
        foreach (Attr a in root.Attributes)
        {
            string name = a.LocalName;
            if (name == "width")
            {
                width = Length(a.Value);
            }
            else if (name == "height")
            {
                height = Length(a.Value);
            }
            else if (name == "viewBox")
            {
                ReadOnlySpan<char> v = a.Value;
                int count = 0, i = 0;
                while (i < v.Length && count < 4)
                {
                    while (i < v.Length && (v[i] is ' ' or ',' or '\t' or '\n' or '\r'))
                    {
                        i++;
                    }

                    int s = i;
                    while (i < v.Length && !(v[i] is ' ' or ',' or '\t' or '\n' or '\r'))
                    {
                        i++;
                    }

                    if (i > s && double.TryParse(v[s..i], NumberStyles.Float, CultureInfo.InvariantCulture, out double d))
                    {
                        nums[count++] = d;
                    }
                    else if (i > s)
                    {
                        break;
                    }
                }

                if (count == 4 && nums[2] > 0 && nums[3] > 0)
                {
                    ratio = nums[2] / nums[3];
                }
            }
        }

        // With one dimension and a viewBox the other follows the ratio; with neither there is no natural size (the 300 × 150 default applies).
        if (ratio > 0 && !double.IsNaN(width) && double.IsNaN(height))
        {
            height = width / ratio;
        }
        else if (ratio > 0 && double.IsNaN(width) && !double.IsNaN(height))
        {
            width = height * ratio;
        }
    }

    // A plain number or px length; percentages and other units give no natural size.
    private static double Length(ReadOnlySpan<char> s)
    {
        s = s.Trim();
        if (s.EndsWith("px", StringComparison.Ordinal))
        {
            s = s[..^2];
        }

        return double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out double d) && double.IsFinite(d) && d >= 0 ? d : double.NaN;
    }
}
