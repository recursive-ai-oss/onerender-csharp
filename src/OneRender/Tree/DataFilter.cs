using System.Text;

namespace OneRender.Tree;

/// <summary>
/// Filter Effects 1 section 4.2: <c>filter: url(data:image/svg+xml,...#id)</c> names a <c>&lt;filter&gt;</c> in a document of its own. The
/// document is small text we are handed in full, so the element is cut out of it directly: no resource is fetched and nothing outside the
/// address is read. The scan is linear and bounded.
/// </summary>
internal static class DataFilter
{
    /// <summary>The longest data address looked at.</summary>
    public const int MaxChars = 1 << 20;

    /// <summary>Reads the filter a data address names by its fragment; false when it is not an SVG data address or names no filter.</summary>
    public static bool TryParse(string url, out FilterDef def)
    {
        def = null!;
        if (url.Length is 0 or > MaxChars || !url.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        int hash = url.LastIndexOf('#');
        int comma = url.IndexOf(',', StringComparison.Ordinal);
        if (hash < 0 || comma < 0 || comma > hash)
        {
            return false;
        }

        string header = url.Substring(5, comma - 5);
        if (!header.Contains("svg", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        string id = url.Substring(hash + 1);
        string payload = url.Substring(comma + 1, hash - comma - 1);
        string text;
        if (header.EndsWith(";base64", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                text = Encoding.UTF8.GetString(Convert.FromBase64String(Uri.UnescapeDataString(payload)));
            }
            catch (FormatException)
            {
                return false;
            }
        }
        else
        {
            text = Uri.UnescapeDataString(payload);
        }

        return Find(text, id, out def);
    }

    private static bool Find(string text, string id, out FilterDef def)
    {
        def = null!;
        int at = 0;
        while (at < text.Length)
        {
            int open = text.IndexOf("<filter", at, StringComparison.Ordinal);
            if (open < 0)
            {
                return false;
            }

            int nameEnd = open + 7;
            if (nameEnd >= text.Length || !(char.IsWhiteSpace(text[nameEnd]) || text[nameEnd] == '>' || text[nameEnd] == '/'))
            {
                at = nameEnd;
                continue;
            }

            // The end of the start tag, outside quotes.
            int i = nameEnd;
            char quote = '\0';
            while (i < text.Length && (quote != '\0' || text[i] != '>'))
            {
                if (quote == '\0' && (text[i] == '"' || text[i] == '\''))
                {
                    quote = text[i];
                }
                else if (text[i] == quote)
                {
                    quote = '\0';
                }

                i++;
            }

            if (i >= text.Length)
            {
                return false;
            }

            bool selfClosing = text[i - 1] == '/';
            string attrs = text.Substring(nameEnd, i - nameEnd - (selfClosing ? 1 : 0));
            string kept = Attributes(attrs, out string? thisId, out string? x, out string? y, out string? w, out string? h, out bool userSpace);
            if (!string.Equals(thisId, id, StringComparison.Ordinal))
            {
                at = i;
                continue;
            }

            string markup;
            if (selfClosing)
            {
                markup = "<filter" + kept + "/>";
            }
            else
            {
                int close = text.IndexOf("</filter>", i, StringComparison.Ordinal);
                if (close < 0)
                {
                    return false;
                }

                markup = "<filter" + kept + ">" + text.Substring(i + 1, close - i - 1) + "</filter>";
            }

            def = new FilterDef(markup, x, y, w, h, userSpace);
            return true;
        }

        return false;
    }

    // Attributes are written back double-quoted, the form the rasterizer reads.
    private static void Keep(StringBuilder kept, string name, string? value)
    {
        kept.Append(' ').Append(name);
        if (value is not null)
        {
            kept.Append("=\"").Append(value.Replace("\"", "&quot;", StringComparison.Ordinal)).Append('"');
        }
    }

    // Splits a start tag's attributes: the region and unit ones are read out, and the rest are kept as written (in front of a leading space).
    private static string Attributes(string s, out string? id, out string? x, out string? y, out string? w, out string? h, out bool userSpace)
    {
        id = x = y = w = h = null;
        userSpace = false;
        var kept = new StringBuilder();
        int i = 0;
        while (i < s.Length)
        {
            while (i < s.Length && char.IsWhiteSpace(s[i]))
            {
                i++;
            }

            int ns = i;
            while (i < s.Length && s[i] != '=' && !char.IsWhiteSpace(s[i]))
            {
                i++;
            }

            if (i == ns)
            {
                break;
            }

            string name = s.Substring(ns, i - ns);
            while (i < s.Length && char.IsWhiteSpace(s[i]))
            {
                i++;
            }

            string? value = null;
            int start = ns, end = i;
            if (i < s.Length && s[i] == '=')
            {
                i++;
                while (i < s.Length && char.IsWhiteSpace(s[i]))
                {
                    i++;
                }

                if (i < s.Length && (s[i] == '"' || s[i] == '\''))
                {
                    char q = s[i++];
                    int vs = i;
                    while (i < s.Length && s[i] != q)
                    {
                        i++;
                    }

                    value = s.Substring(vs, i - vs);
                    if (i < s.Length)
                    {
                        i++;
                    }
                }
                else
                {
                    int vs = i;
                    while (i < s.Length && !char.IsWhiteSpace(s[i]))
                    {
                        i++;
                    }

                    value = s.Substring(vs, i - vs);
                }

                end = i;
            }

            switch (name)
            {
                case "id": id = value; Keep(kept, name, value); break;
                case "x": x = value; break;
                case "y": y = value; break;
                case "width": w = value; break;
                case "height": h = value; break;
                case "filterUnits": userSpace = string.Equals(value, "userSpaceOnUse", StringComparison.Ordinal); break;
                default: Keep(kept, name, value); break;
            }
        }

        return kept.ToString();
    }
}
