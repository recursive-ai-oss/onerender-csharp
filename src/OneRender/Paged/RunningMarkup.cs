using System.Text;
using RecursiveAI.OneHtml;

namespace OneRender.Paged;

/// <summary>
/// Writes a running element (GCPM 3 §3) and its subtree as HTML so a page layer can lay it out inside a page-margin box. The walk is
/// iterative and bounded by a node count and a size. Scripts are left out; the root gets <c>position: static</c> last in its style
/// attribute so the <c>running()</c> declaration that took it out of the flow does not apply inside the margin box.
/// </summary>
internal static class RunningMarkup
{
    /// <summary>The most nodes one running element may have.</summary>
    public const int MaxNodes = 20_000;

    /// <summary>The largest serialization, in characters.</summary>
    public const int MaxChars = 1 << 20;

    private static bool IsVoid(string tag) =>
        tag is "area" or "base" or "br" or "col" or "embed" or "hr" or "img" or "input" or "link" or "meta" or "source" or "track" or "wbr";

    /// <summary>Serializes <paramref name="root"/>; null when it has too many nodes or is too large.</summary>
    public static string? Serialize(Node root)
    {
        var sb = new StringBuilder();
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
                string tag = n.LocalName;
                bool isRoot = n.Index == root.Index;
                bool skip = tag is "script" or "template";
                sb.Append('<').Append(tag);
                bool styleSeen = false;
                foreach (Attr a in n.Attributes)
                {
                    string an = a.QualifiedName;
                    if (an.Length == 0 || an.StartsWith("on", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    sb.Append(' ').Append(an).Append("=\"");
                    Escape(sb, a.Value, true);
                    if (isRoot && an.Equals("style", StringComparison.OrdinalIgnoreCase))
                    {
                        styleSeen = true;
                        sb.Append(";position:static");
                    }

                    sb.Append('"');
                }

                if (isRoot && !styleSeen)
                {
                    sb.Append(" style=\"position:static\"");
                }

                sb.Append('>');
                Node first = n.FirstChild;
                if (IsVoid(tag) || skip || first.IsNull)
                {
                    if (!IsVoid(tag))
                    {
                        sb.Append("</").Append(tag).Append('>');
                    }
                }
                else
                {
                    n = first;
                    descend = true;
                }
            }
            else if (n.Kind == NodeKind.Text)
            {
                if (n.Parent.LocalName == "style")
                {
                    // Style text is raw: escaping would break selectors such as a > b.
                    sb.Append(n.Data.ToString().Replace("</", "<\\/", StringComparison.Ordinal));
                }
                else
                {
                    Escape(sb, n.Data, false);
                }
            }

            if (descend)
            {
                continue;
            }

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

    private static void Escape(StringBuilder sb, ReadOnlySpan<char> text, bool attribute)
    {
        foreach (char c in text)
        {
            switch (c)
            {
                case '&':
                    sb.Append("&amp;");
                    break;
                case '<':
                    sb.Append("&lt;");
                    break;
                case '>':
                    sb.Append("&gt;");
                    break;
                case '"' when attribute:
                    sb.Append("&quot;");
                    break;
                default:
                    sb.Append(c);
                    break;
            }
        }
    }
}
