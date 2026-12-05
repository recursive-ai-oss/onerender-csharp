namespace OneRender.Tree;

// The quotation marks `quotes: auto` uses for a language: the outer pair and the pair for quotes inside quotes, as the Unicode CLDR
// "delimiters" data gives them (HTML Standard rendering section 15.3.7: the user agent picks marks suitable for the language; CSS
// Generated Content 3 section 3.1). A language tag is matched without case, dropping subtags from the right until an entry is found;
// a language with no entry uses the root marks.
internal static class QuoteMarks
{
    // outer open, outer close, inner open, inner close
    private static readonly Dictionary<string, string> Table = new(StringComparer.Ordinal)
    {
        ["root"] = "\u201C\u201D\u2018\u2019",
        ["af"] = "\u201C\u201D\u2018\u2019",
        ["am"] = "\u00AB\u00BB\u2039\u203A",
        ["ar"] = "\u201D\u201C\u2019\u2018",
        ["az"] = "\u2018\u2019\u2018\u2019",
        ["be"] = "\u00AB\u00BB\u201E\u201C",
        ["bg"] = "\u201E\u201C\u201A\u2018",
        ["bs"] = "\u201E\u201C\u201A\u2018",
        ["ca"] = "\u00AB\u00BB\u201C\u201D",
        ["cs"] = "\u201E\u201C\u201A\u2018",
        ["cy"] = "\u2018\u2019\u201C\u201D",
        ["da"] = "\u00BB\u00AB\u203A\u2039",
        ["de"] = "\u201E\u201C\u201A\u2018",
        ["de-ch"] = "\u00AB\u00BB\u2039\u203A",
        ["de-li"] = "\u00AB\u00BB\u2039\u203A",
        ["el"] = "\u00AB\u00BB\u201C\u201D",
        ["es"] = "\u00AB\u00BB\u201C\u201D",
        ["es-419"] = "\u201C\u201D\u2018\u2019",
        ["es-mx"] = "\u201C\u201D\u2018\u2019",
        ["es-us"] = "\u201C\u201D\u2018\u2019",
        ["et"] = "\u201E\u201C\u201A\u2018",
        ["eu"] = "\u00AB\u00BB\u2039\u203A",
        ["fa"] = "\u00AB\u00BB\u2039\u203A",
        ["fi"] = "\u201D\u201D\u2019\u2019",
        ["fr"] = "\u00AB\u00BB\u00AB\u00BB",
        ["fr-ch"] = "\u00AB\u00BB\u2039\u203A",
        ["fr-ca"] = "\u00AB\u00BB\u201C\u201D",
        ["gl"] = "\u00AB\u00BB\u201C\u201D",
        ["he"] = "\u201D\u201D\u2019\u2019",
        ["hr"] = "\u201E\u201D\u201A\u2019",
        ["hu"] = "\u201E\u201D\u00BB\u00AB",
        ["hy"] = "\u00AB\u00BB\u201C\u201D",
        ["is"] = "\u201E\u201C\u201A\u2018",
        ["it"] = "\u00AB\u00BB\u201C\u201D",
        ["it-ch"] = "\u00AB\u00BB\u2039\u203A",
        ["ja"] = "\u300C\u300D\u300E\u300F",
        ["ka"] = "\u201E\u201C\u00AB\u00BB",
        ["kk"] = "\u00AB\u00BB\u201E\u201C",
        ["ky"] = "\u00AB\u00BB\u201E\u201C",
        ["lt"] = "\u201E\u201C\u201E\u201C",
        ["lv"] = "\u00AB\u00BB\u201E\u201C",
        ["mk"] = "\u201E\u201C\u2019\u2018",
        ["nb"] = "\u00AB\u00BB\u2018\u2019",
        ["nn"] = "\u00AB\u00BB\u2018\u2019",
        ["no"] = "\u00AB\u00BB\u2018\u2019",
        ["nl"] = "\u2018\u2019\u2018\u2019",
        ["pl"] = "\u201E\u201D\u00AB\u00BB",
        ["pt"] = "\u201C\u201D\u2018\u2019",
        ["pt-pt"] = "\u00AB\u00BB\u201C\u201D",
        ["ro"] = "\u201E\u201D\u00AB\u00BB",
        ["ru"] = "\u00AB\u00BB\u201E\u201C",
        ["sk"] = "\u201E\u201C\u201A\u2018",
        ["sl"] = "\u201E\u201C\u201A\u2018",
        ["sq"] = "\u201E\u201C\u201A\u2018",
        ["sr"] = "\u201E\u201C\u201A\u2018",
        ["sv"] = "\u201D\u201D\u2019\u2019",
        ["uk"] = "\u00AB\u00BB\u201E\u201C",
        ["ur"] = "\u201D\u201C\u2019\u2018",
        ["zh-hant"] = "\u300C\u300D\u300E\u300F",
        ["zh-tw"] = "\u300C\u300D\u300E\u300F",
        ["zh-hk"] = "\u300C\u300D\u300E\u300F",
        ["zh-mo"] = "\u300C\u300D\u300E\u300F",
    };

    /// <summary>The mark of the nesting level <paramref name="depth"/> (0 outermost) for the language tag.</summary>
    public static char Get(string lang, int depth, bool close)
    {
        string marks = Lookup(lang);
        return marks[((depth > 0 ? 1 : 0) * 2) + (close ? 1 : 0)];
    }

    private static string Lookup(string lang)
    {
        if (lang.Length == 0 || lang.Length > 64)
        {
            return Table["root"];
        }

        // BCP 47 tags compare without case; "_" is accepted as a separator too.
        Span<char> tag = stackalloc char[64];
        int n = lang.Length;
        for (int i = 0; i < n; i++)
        {
            char c = lang[i];
            tag[i] = c == '_' ? '-' : c is >= 'A' and <= 'Z' ? (char)(c + 32) : c;
        }

        while (n > 0)
        {
            if (Table.GetAlternateLookup<ReadOnlySpan<char>>().TryGetValue(tag[..n], out string? marks))
            {
                return marks;
            }

            int cut = tag[..n].LastIndexOf('-');
            if (cut < 0)
            {
                break;
            }

            n = cut;
        }

        return Table["root"];
    }
}
