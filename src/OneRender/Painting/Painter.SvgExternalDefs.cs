using System.Text;
using OneRender.Tree;

namespace OneRender.Painting;

// SVG 2 section 5.8 and HTML section 4.8.? (id references in a document): an id names an element anywhere in the document, so a shape of one
// inline svg can use a gradient, symbol, clip path or filter that another inline svg of the page defines. The SVG renderer reads one svg at a
// time, so the definitions an svg names but does not hold are copied into it.
public sealed partial class Painter
{
    private const int MaxExternalDefs = 64;
    private const int MaxExternalDefChars = 1 << 18;
    private readonly Dictionary<string, string> _externalDefsCache = new(StringComparer.Ordinal);
    private readonly List<string> _externalIds = [];

    private string WithDefsOfOtherSvgs(int f, string markup)
    {
        StyledTree? tree = _boxes.Make(_tree.BoxOf(f)).Node.Tree;
        if (tree is null || tree.SvgDefs.Count == 0 || !(markup.Contains("url(#", StringComparison.Ordinal) || markup.Contains("href=", StringComparison.Ordinal)))
        {
            return markup;
        }

        if (_externalDefsCache.TryGetValue(markup, out string? known))
        {
            return known;
        }

        string result = AppendExternalDefs(tree, markup);
        if (_externalDefsCache.Count >= 64)
        {
            _externalDefsCache.Clear();
        }

        _externalDefsCache[markup] = result;
        return result;
    }

    private string AppendExternalDefs(StyledTree tree, string markup)
    {
        int close = markup.LastIndexOf("</svg>", StringComparison.Ordinal);
        if (close < 0)
        {
            return markup;
        }

        var extra = new StringBuilder();
        string scan = markup;
        for (int round = 0; round < 4; round++)
        {
            _externalIds.Clear();
            CollectReferencedIds(scan, _externalIds);
            int before = extra.Length;
            foreach (string id in _externalIds)
            {
                if (Defines(markup, id) || Defines(extra, id))
                {
                    continue;
                }

                foreach (SvgDef d in tree.SvgDefs)
                {
                    if (string.Equals(d.Id, id, StringComparison.Ordinal))
                    {
                        if (extra.Length + d.Markup.Length > MaxExternalDefChars)
                        {
                            Diagnostics.Add(DiagnosticKind.LimitExceeded, "inline svg: the definitions it takes from other svgs are over the size limit; the rest are not copied");
                            round = 4;
                            break;
                        }

                        extra.Append(d.Markup);
                        break;
                    }
                }

                if (extra.Length > 0 && CountDefs(extra) >= MaxExternalDefs)
                {
                    round = 4;
                    break;
                }
            }

            if (extra.Length == before)
            {
                break;
            }

            scan = extra.ToString(Math.Max(0, before), extra.Length - before);
        }

        if (extra.Length == 0)
        {
            return markup;
        }

        return new StringBuilder(markup.Length + extra.Length + 16).Append(markup, 0, close).Append("<defs>").Append(extra).Append("</defs>").Append(markup, close, markup.Length - close).ToString();
    }

    private static int CountDefs(StringBuilder sb)
    {
        int n = 0;
        for (int i = 0; i < sb.Length; i++)
        {
            if (sb[i] == '<' && i + 1 < sb.Length && sb[i + 1] != '/')
            {
                n++;
            }
        }

        return n;
    }

    private static bool Defines(string markup, string id) => markup.Contains("id=\"" + id + "\"", StringComparison.Ordinal) || markup.Contains("id='" + id + "'", StringComparison.Ordinal);

    private static bool Defines(StringBuilder markup, string id) => Defines(markup.ToString(), id);

    // The ids a piece of markup names: url(#id) in any attribute or style, and href="#id" or xlink:href="#id".
    private static void CollectReferencedIds(string s, List<string> ids)
    {
        int i = 0;
        while (i < s.Length && ids.Count < 256)
        {
            int url = s.IndexOf("url(#", i, StringComparison.Ordinal);
            int href = s.IndexOf("href=", i, StringComparison.Ordinal);
            bool useUrl = url >= 0 && (href < 0 || url < href);
            int start;
            if (useUrl)
            {
                start = url + 5;
            }
            else if (href >= 0)
            {
                int q = href + 5;
                if (q + 1 >= s.Length || s[q] is not ('"' or '\'') || s[q + 1] != '#')
                {
                    i = q;
                    continue;
                }

                start = q + 2;
            }
            else
            {
                return;
            }

            int end = start;
            while (end < s.Length && s[end] is not (')' or '"' or '\'' or ' ' or ';'))
            {
                end++;
            }

            if (end > start && end - start <= 128)
            {
                string id = s.Substring(start, end - start);
                if (!ids.Contains(id))
                {
                    ids.Add(id);
                }
            }

            i = Math.Max(end, start);
        }
    }
}
