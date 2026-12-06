using System.Text;

namespace OneRender.Text;

/// <summary>
/// The <c>@font-feature-values</c> rules of a document (CSS Fonts 4 section 6.4.2) and the reading of <c>font-variant-alternates</c>
/// through them. Family names match without regard to case; feature value names are case-sensitive. Rules for one family merge,
/// and a later definition of a name replaces an earlier one.
/// </summary>
internal sealed class FontFeatureValues
{
    /// <summary>The most definitions a document may hold; further ones are ignored.</summary>
    public const int MaxDefinitions = 4096;

    // family (lower case) -> "kind:name" -> values
    private readonly Dictionary<string, Dictionary<string, int[]>> _families = new(StringComparer.Ordinal);
    private int _count;

    /// <summary>Whether no rule defined anything.</summary>
    public bool IsEmpty => _count == 0;

    /// <summary>Defines <paramref name="name"/> of one alternate kind for one family.</summary>
    public void Add(string family, string kind, string name, int[] values)
    {
        if (_count >= MaxDefinitions)
        {
            return;
        }

        string key = family.ToLowerInvariant();
        if (!_families.TryGetValue(key, out Dictionary<string, int[]>? map))
        {
            map = new Dictionary<string, int[]>(StringComparer.Ordinal);
            _families[key] = map;
        }

        if (map.TryAdd(kind + ":" + name, values))
        {
            _count++;
        }
        else
        {
            map[kind + ":" + name] = values;
        }
    }

    private int[]? Find(ReadOnlySpan<string> families, string kind, string name)
    {
        string key = kind + ":" + name;
        foreach (string f in families)
        {
            if (_families.TryGetValue(f.ToLowerInvariant(), out Dictionary<string, int[]>? map) && map.TryGetValue(key, out int[]? v))
            {
                return v;
            }
        }

        return null;
    }

    /// <summary>
    /// Reads the prelude of an <c>@font-feature-values</c> rule: a comma separated list of family names, each a string or a run of
    /// identifiers. Null when it is not valid.
    /// </summary>
    public static List<string>? ParseFamilies(string prelude)
    {
        var tokens = new List<Tok>();
        if (!CssValueTokenizer.TryTokenize(prelude.AsSpan(), tokens) || tokens.Count == 0)
        {
            return null;
        }

        var result = new List<string>();
        var sb = new StringBuilder();
        bool any = false;
        for (int i = 0; i <= tokens.Count; i++)
        {
            if (i == tokens.Count || tokens[i].Kind == TokKind.Comma)
            {
                if (!any)
                {
                    return null;
                }

                result.Add(sb.ToString());
                sb.Clear();
                any = false;
                continue;
            }

            Tok t = tokens[i];
            if (t.Kind == TokKind.String && !any)
            {
                sb.Append(t.Text);
                any = true;
                if (i + 1 < tokens.Count && tokens[i + 1].Kind != TokKind.Comma)
                {
                    return null;
                }
            }
            else if (t.Kind == TokKind.Ident)
            {
                if (any)
                {
                    sb.Append(' ');
                }

                sb.Append(t.Text);
                any = true;
            }
            else
            {
                return null;
            }
        }

        return result;
    }

    /// <summary>Whether <paramref name="text"/> is a valid <c>font-variant-alternates</c> value other than <c>normal</c>.</summary>
    public static bool IsValidAlternates(string text) => ParseAlternates(text, null) is not null;

    // One parsed function: its name and the feature value names it lists.
    internal readonly record struct Alternate(string Function, string[] Names);

    /// <summary>
    /// <c>normal</c> | [ stylistic(&lt;name&gt;) || historical-forms || styleset(&lt;name&gt;#) || character-variant(&lt;name&gt;#) ||
    /// swash(&lt;name&gt;) || ornaments(&lt;name&gt;) || annotation(&lt;name&gt;) ]; each in any order, once. Null when invalid.
    /// </summary>
    internal static List<Alternate>? ParseAlternates(string text, List<Tok>? scratch)
    {
        var tokens = scratch ?? [];
        if (!CssValueTokenizer.TryTokenize(text.AsSpan(), tokens) || tokens.Count == 0)
        {
            return null;
        }

        var result = new List<Alternate>();
        if (tokens.Count == 1 && tokens[0].Kind == TokKind.Ident && tokens[0].Text.Equals("normal", StringComparison.OrdinalIgnoreCase))
        {
            return result;
        }

        int seen = 0;
        int i = 0;
        while (i < tokens.Count)
        {
            Tok t = tokens[i];
            if (t.Kind == TokKind.Ident && t.Text.Equals("historical-forms", StringComparison.OrdinalIgnoreCase))
            {
                if ((seen & 1) != 0)
                {
                    return null;
                }

                seen |= 1;
                result.Add(new Alternate("historical-forms", []));
                i++;
                continue;
            }

            if (t.Kind != TokKind.Function)
            {
                return null;
            }

            string fn = t.Text.ToLowerInvariant();
            int bit = fn switch
            {
                "stylistic" => 2,
                "styleset" => 4,
                "character-variant" => 8,
                "swash" => 16,
                "ornaments" => 32,
                "annotation" => 64,
                _ => 0,
            };
            if (bit == 0 || (seen & bit) != 0)
            {
                return null;
            }

            seen |= bit;
            i++;
            var names = new List<string>();
            bool expectName = true;
            while (i < tokens.Count && tokens[i].Kind != TokKind.CloseParen)
            {
                if (expectName && tokens[i].Kind == TokKind.Ident)
                {
                    names.Add(tokens[i].Text);
                    expectName = false;
                }
                else if (!expectName && tokens[i].Kind == TokKind.Comma)
                {
                    expectName = true;
                }
                else
                {
                    return null;
                }

                i++;
            }

            bool multiple = bit is 4 or 8;
            if (i >= tokens.Count || expectName || names.Count == 0 || (!multiple && names.Count != 1))
            {
                return null;
            }

            i++;
            result.Add(new Alternate(fn, names.ToArray()));
        }

        return result;
    }

    /// <summary>
    /// The <c>font-feature-settings</c> text a <c>font-variant-alternates</c> value stands for in the first family of
    /// <paramref name="families"/> that defines each name; names nothing defines are ignored (CSS Fonts 4 section 6.4).
    /// </summary>
    public static string ToSettings(string alternates, FontFeatureValues? table, ReadOnlySpan<string> families)
    {
        List<Alternate>? parsed = ParseAlternates(alternates, null);
        if (parsed is null)
        {
            return string.Empty;
        }

        var sb = new StringBuilder();
        foreach (Alternate a in parsed)
        {
            if (a.Function == "historical-forms")
            {
                Append(sb, "hist", 1);
                continue;
            }

            if (table is null)
            {
                continue;
            }

            foreach (string name in a.Names)
            {
                int[]? v = table.Find(families, a.Function, name);
                if (v is null || v.Length == 0)
                {
                    continue;
                }

                switch (a.Function)
                {
                    case "stylistic":
                        Append(sb, "salt", v[0]);
                        break;
                    case "styleset":
                        // ss01 to ss99; 0 turns nothing on.
                        foreach (int n in v)
                        {
                            if (n is >= 1 and <= 99)
                            {
                                Append(sb, "ss" + n.ToString("D2", System.Globalization.CultureInfo.InvariantCulture), 1);
                            }
                        }

                        break;
                    case "character-variant":
                        if (v[0] is >= 1 and <= 99 && v.Length <= 2)
                        {
                            Append(sb, "cv" + v[0].ToString("D2", System.Globalization.CultureInfo.InvariantCulture), v.Length == 2 ? v[1] : 1);
                        }

                        break;
                    case "swash":
                        Append(sb, "swsh", v[0]);
                        Append(sb, "cswh", v[0]);
                        break;
                    case "ornaments":
                        Append(sb, "ornm", v[0]);
                        break;
                    case "annotation":
                        Append(sb, "nalt", v[0]);
                        break;
                }
            }
        }

        return sb.ToString();
    }

    private static void Append(StringBuilder sb, string tag, int value)
    {
        if (sb.Length > 0)
        {
            sb.Append(", ");
        }

        sb.Append('"').Append(tag).Append("\" ").Append(value.ToString(System.Globalization.CultureInfo.InvariantCulture));
    }
}
