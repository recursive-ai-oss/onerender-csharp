using System.Text;

namespace OneRender.WptRunner;

/// <summary>
/// Rewrites the XHTML spelling of a document into HTML that the engine's HTML parser reads the same way an XML parser would
/// read it, for the constructs the reftests in <c>.xht</c> and <c>.xhtml</c> files use. It is not a conforming XML parser: it does
/// no well-formedness checking, no namespace processing, no entity declarations from a DTD and no XML-specific tree building
/// (an XML document gets no implicit <c>tbody</c>, <c>html</c>, <c>head</c> or <c>body</c> elements, and this keeps the HTML ones).
/// </summary>
/// <remarks>
/// What it does: CDATA sections become their character data (XML 1.0 §2.7), kept verbatim inside <c>style</c> and <c>script</c>
/// and escaped elsewhere; an empty-element tag on a non-void element (<c>&lt;div/&gt;</c>) becomes a start tag and an end tag,
/// since the HTML parser would otherwise ignore the slash and nest what follows (XML 1.0 §3.1); the XML declaration and other
/// processing instructions are dropped.
/// </remarks>
public static class XhtmlSource
{
    private static readonly HashSet<string> Void = new(StringComparer.Ordinal)
    {
        "area", "base", "basefont", "br", "col", "embed", "frame", "hr", "img", "input", "link", "meta", "param", "source", "track", "wbr",
    };

    private static bool PredefinedEntity(string s, int i, out char value, out int length)
    {
        (string Name, char Value)[] entities = [("&lt;", '<'), ("&gt;", '>'), ("&amp;", '&'), ("&quot;", '"'), ("&apos;", '\'')];
        foreach ((string name, char v) in entities)
        {
            if (StartsWith(s, i, name))
            {
                value = v;
                length = name.Length;
                return true;
            }
        }

        value = default;
        length = 0;
        return false;
    }

    /// <summary>True when the file name is an XHTML document by extension.</summary>
    public static bool IsXhtml(string path) =>
        path.EndsWith(".xht", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".xhtml", StringComparison.OrdinalIgnoreCase);

    /// <summary>Converts XHTML source text to the HTML the engine parses.</summary>
    public static string ToHtml(string xhtml)
    {
        var sb = new StringBuilder(xhtml.Length);
        string? raw = null; // the open style or script element, whose content is raw text
        bool closingRaw = false;
        int headDepth = 0; // 1 directly inside head: an XML parser leaves character data there in the head, where it is never rendered
        int i = 0;
        while (i < xhtml.Length)
        {
            char c = xhtml[i];
            if (c != '<')
            {
                if (raw is not null && c == '&' && PredefinedEntity(xhtml, i, out char decoded, out int length))
                {
                    // XML 1.0 §4.6: outside a CDATA section the character data of style and script still has its five predefined entities
                    // replaced (a selector written with &gt; is a child combinator).
                    sb.Append(decoded);
                    i += length;
                    continue;
                }

                if (closingRaw && c == '>')
                {
                    closingRaw = false;
                    if (headDepth > 0)
                    {
                        headDepth--;
                    }
                }
                else if (headDepth == 1 && raw is null && !closingRaw && !char.IsWhiteSpace(c))
                {
                    i++; // the HTML parser would end the head here and start the body with the text
                    continue;
                }

                sb.Append(c);
                i++;
                continue;
            }

            if (StartsWith(xhtml, i, "<![CDATA["))
            {
                int end = xhtml.IndexOf("]]>", i + 9, StringComparison.Ordinal);
                int stop = end < 0 ? xhtml.Length : end;
                ReadOnlySpan<char> text = xhtml.AsSpan(i + 9, stop - (i + 9));
                if (raw is not null)
                {
                    sb.Append(text);
                }
                else
                {
                    foreach (char t in text)
                    {
                        _ = t switch { '&' => sb.Append("&amp;"), '<' => sb.Append("&lt;"), '>' => sb.Append("&gt;"), _ => sb.Append(t) };
                    }
                }

                i = end < 0 ? xhtml.Length : end + 3;
                continue;
            }

            if (raw is not null)
            {
                if (StartsWith(xhtml, i, "<!--"))
                {
                    // XML 1.0 section 2.5: a comment inside a style element is a comment, not CSS text.
                    int close = xhtml.IndexOf("-->", i + 4, StringComparison.Ordinal);
                    i = close < 0 ? xhtml.Length : close + 3;
                    continue;
                }

                if (StartsWith(xhtml, i, "</") && IsNameAt(xhtml, i + 2, raw))
                {
                    raw = null;
                    closingRaw = true; // the rest of the end tag follows as plain characters
                }

                sb.Append(c);
                i++;
                continue;
            }

            if (StartsWith(xhtml, i, "<!--"))
            {
                int end = xhtml.IndexOf("-->", i + 4, StringComparison.Ordinal);
                int stop = end < 0 ? xhtml.Length : end + 3;
                sb.Append(xhtml, i, stop - i);
                i = stop;
                continue;
            }

            if (StartsWith(xhtml, i, "<?"))
            {
                int end = xhtml.IndexOf("?>", i + 2, StringComparison.Ordinal);
                i = end < 0 ? xhtml.Length : end + 2;
                continue;
            }

            if (i + 1 < xhtml.Length && (xhtml[i + 1] == '!' || xhtml[i + 1] == '/'))
            {
                int end = xhtml.IndexOf('>', i);
                int stop = end < 0 ? xhtml.Length : end + 1;
                sb.Append(xhtml, i, stop - i);
                if (xhtml[i + 1] == '/' && headDepth > 0)
                {
                    headDepth--;
                }

                i = stop;
                continue;
            }

            if (i + 1 < xhtml.Length && char.IsAsciiLetter(xhtml[i + 1]))
            {
                int nameEnd = i + 1;
                while (nameEnd < xhtml.Length && char.IsAsciiLetterOrDigit(xhtml[nameEnd]))
                {
                    nameEnd++;
                }

                string tagName = xhtml.Substring(i + 1, nameEnd - i - 1).ToLowerInvariant();
                int after = Tag(xhtml, i, sb, ref raw);
                bool empty = after >= 2 && xhtml[after - 2] == '/';
                if (!empty && !Void.Contains(tagName))
                {
                    if (tagName == "head" && headDepth == 0)
                    {
                        headDepth = 1;
                    }
                    else if (headDepth > 0)
                    {
                        headDepth++;
                    }
                }

                i = after;
                continue;
            }

            sb.Append(c);
            i++;
        }

        // An XML document is never in quirks mode (DOM Standard, document mode); without a doctype the HTML parser would pick it.
        string html = WrapTableContent(sb.ToString());
        return html.Contains("<!DOCTYPE", StringComparison.OrdinalIgnoreCase) ? html : "<!DOCTYPE html>" + html;
    }

    private static readonly HashSet<string> NonContainers = new(StringComparer.Ordinal)
    {
        "table", "tbody", "thead", "tfoot", "tr",
    };

    private static bool IsProperTableChild(string parent, string child) => parent switch
    {
        "table" => child is "caption" or "colgroup" or "col" or "thead" or "tbody" or "tfoot" or "tr" or "script" or "template",
        "tr" => child is "td" or "th" or "script" or "template",
        _ => child is "tr" or "script" or "template",
    };

    /// <summary>
    /// An XML parser puts whatever a table holds directly in it (text, a span, a block) into the table, where the CSS table model wraps it
    /// in anonymous rows and cells (CSS 2 section 17.2.1); the HTML parser used here would move it in front of the table. Content that
    /// is not a table part is wrapped in a row and a cell without padding that sit on the baseline like anonymous ones (any other element would be moved out again by the parser), which
    /// lays out as the anonymous boxes do.
    /// </summary>
    private static string WrapTableContent(string html)
    {
        if (!html.Contains("<table", StringComparison.OrdinalIgnoreCase))
        {
            return html;
        }

        var sb = new StringBuilder(html.Length + 64);
        var stack = new List<string>();
        var wrapped = new List<int>(); // per open element: how many wrapper elements are open inside it (0, 1 for a cell, 2 for row and cell)
        int i = 0;
        while (i < html.Length)
        {
            string? top = stack.Count > 0 ? stack[^1] : null;
            bool inTable = top is not null && NonContainers.Contains(top);
            if (html[i] != '<' || i + 1 >= html.Length || !(char.IsAsciiLetter(html[i + 1]) || html[i + 1] == '/' || html[i + 1] == '!'))
            {
                int next = html.IndexOf('<', i + 1);
                int stop = next < 0 ? html.Length : next;
                if (inTable && wrapped[^1] == 0 && html.AsSpan(i, stop - i).Trim().Length > 0)
                {
                    OpenWrapper(sb, top!, wrapped);
                }

                sb.Append(html, i, stop - i);
                i = stop;
                continue;
            }

            int end = html.IndexOf('>', i);
            if (end < 0)
            {
                sb.Append(html, i, html.Length - i);
                break;
            }

            string tag = html.Substring(i, end + 1 - i);
            if (tag.StartsWith("<!", StringComparison.Ordinal))
            {
                if (tag.StartsWith("<!--", StringComparison.Ordinal))
                {
                    int close = html.IndexOf("-->", i + 4, StringComparison.Ordinal);
                    end = close < 0 ? html.Length - 1 : close + 2;
                    tag = html.Substring(i, end + 1 - i);
                }

                sb.Append(tag);
                i = end + 1;
                continue;
            }

            if (tag[1] == '/')
            {
                string closing = tag[2..^1].Trim().ToLowerInvariant();
                int at = stack.LastIndexOf(closing);
                if (at >= 0)
                {
                    while (stack.Count > at + 1)
                    {
                        CloseWrappers(sb, wrapped);
                        stack.RemoveAt(stack.Count - 1);
                        wrapped.RemoveAt(wrapped.Count - 1);
                    }

                    CloseWrappers(sb, wrapped);
                    stack.RemoveAt(stack.Count - 1);
                    wrapped.RemoveAt(wrapped.Count - 1);
                }

                sb.Append(tag);
                i = end + 1;
                continue;
            }

            int nameEnd = 1;
            while (nameEnd < tag.Length && !char.IsWhiteSpace(tag[nameEnd]) && tag[nameEnd] != '>' && tag[nameEnd] != '/')
            {
                nameEnd++;
            }

            string name = tag.Substring(1, nameEnd - 1).ToLowerInvariant();
            if (inTable)
            {
                if (IsProperTableChild(top!, name))
                {
                    CloseWrappers(sb, wrapped);
                }
                else if (wrapped[^1] == 0)
                {
                    OpenWrapper(sb, top!, wrapped);
                }
            }

            sb.Append(tag);
            i = end + 1;
            if (name is "style" or "script")
            {
                int close = html.IndexOf("</" + name, i, StringComparison.OrdinalIgnoreCase);
                int stop = close < 0 ? html.Length : close;
                sb.Append(html, i, stop - i);
                i = stop;
                continue;
            }

            if (!Void.Contains(name))
            {
                stack.Add(name);
                wrapped.Add(0);
            }
        }

        return sb.ToString();
    }

    private static void OpenWrapper(StringBuilder sb, string container, List<int> wrapped)
    {
        if (container != "tr")
        {
            sb.Append("<tr>");
            wrapped[^1] = 2;
        }
        else
        {
            wrapped[^1] = 1;
        }

        sb.Append("<td style=\"padding:0;vertical-align:baseline\">");
    }

    private static void CloseWrappers(StringBuilder sb, List<int> wrapped)
    {
        if (wrapped.Count == 0)
        {
            return;
        }

        for (int k = 1; k <= wrapped[^1]; k++)
        {
            sb.Append(k == 1 ? "</td>" : "</tr>");
        }

        wrapped[^1] = 0;
    }

    // A start tag: copies it, expanding an empty-element tag on a non-void element, and notes a raw-text element.
    private static int Tag(string s, int start, StringBuilder sb, ref string? raw)
    {
        int i = start + 1;
        while (i < s.Length && !char.IsWhiteSpace(s[i]) && s[i] != '>' && s[i] != '/')
        {
            i++;
        }

        string name = s.Substring(start + 1, i - start - 1);
        char quote = '\0';
        int end = i;
        while (end < s.Length)
        {
            char c = s[end];
            if (quote != '\0')
            {
                if (c == quote)
                {
                    quote = '\0';
                }
            }
            else if (c is '"' or '\'')
            {
                quote = c;
            }
            else if (c == '>')
            {
                break;
            }

            end++;
        }

        bool unterminated = end >= s.Length;
        int close = unterminated ? s.Length : end + 1;
        bool selfClosing = !unterminated && end > start && s[end - 1] == '/' && quote == '\0';
        string lower = name.ToLowerInvariant();
        if (selfClosing && !Void.Contains(lower))
        {
            sb.Append(s, start, end - 1 - start).Append("></").Append(name).Append('>');
            return close;
        }

        sb.Append(s, start, close - start);
        if (!selfClosing && lower is "pre" or "textarea" or "listing" && close < s.Length && s[close] is '\n' or '\r')
        {
            // The HTML parser drops a newline that directly follows these start tags (HTML §13.2.6.4.7); an XML parser keeps it.
            sb.Append('\n');
        }

        if (!selfClosing && (lower == "style" || lower == "script"))
        {
            raw = lower;
        }

        return close;
    }

    private static bool StartsWith(string s, int at, string what) => string.CompareOrdinal(s, at, what, 0, what.Length) == 0;

    private static bool IsNameAt(string s, int at, string name)
    {
        if (string.Compare(s, at, name, 0, name.Length, StringComparison.OrdinalIgnoreCase) != 0)
        {
            return false;
        }

        int after = at + name.Length;
        return after >= s.Length || s[after] is '>' or '/' || char.IsWhiteSpace(s[after]);
    }
}
