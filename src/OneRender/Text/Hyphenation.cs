using System.Globalization;
using System.Text;

namespace OneRender.Text;

/// <summary>
/// Finds the places where a word may be hyphenated automatically (<c>hyphens: auto</c>, CSS Text 4 section 6.2). The engine ships a pattern
/// hyphenator for American English; a host supplies others through <see cref="TextFontProvider.Hyphenator"/>.
/// </summary>
public interface IHyphenator
{
    /// <summary>Finds the hyphenation points of one word.</summary>
    /// <param name="language">The BCP 47 language tag of the text, for example <c>en-US</c>; empty when the text has none.</param>
    /// <param name="word">The word: letters only, in the case the text has it. At most <see cref="PatternHyphenator.MaxWordLength"/> characters.</param>
    /// <param name="opportunities">
    /// As long as <paramref name="word"/>. Element <c>i</c> is set to true when a hyphen may follow the characters before index <c>i</c>
    /// (so index 0 is never set); the rest is left as it was.
    /// </param>
    /// <returns>False when the language is not supported, true when the word was examined.</returns>
    bool TryHyphenate(string language, ReadOnlySpan<char> word, Span<bool> opportunities);
}

/// <summary>
/// A hyphenator over Liang-style pattern files, as TeX uses them: digits between letters rate the gap between them, the highest rating
/// at each gap wins and odd ratings allow a hyphen. The built-in instance covers American English.
/// </summary>
public sealed class PatternHyphenator : IHyphenator
{
    /// <summary>The longest word, in UTF-16 units, that is examined; longer words are left alone.</summary>
    public const int MaxWordLength = 64;

    private readonly Dictionary<string, byte[]> _patterns = new(StringComparer.Ordinal);
    private readonly Dictionary<string, byte[]> _exceptions = new(StringComparer.Ordinal);
    private Dictionary<string, byte[]>.AlternateLookup<ReadOnlySpan<char>> _patternLookup;
    private Dictionary<string, byte[]>.AlternateLookup<ReadOnlySpan<char>> _exceptionLookup;
    private int _maxPattern;
    private readonly int _left;
    private readonly int _right;
    private readonly string _language;

    private static readonly Lazy<PatternHyphenator> EnglishInstance = new(() => new PatternHyphenator("en", EnglishHyphenationPatterns.Data));

    /// <summary>The American English hyphenator that is used when the host supplies none. It serves every <c>en</c> language tag.</summary>
    public static PatternHyphenator English => EnglishInstance.Value;

    /// <summary>Reads patterns in the text form: a line with the fewest letters before and after a hyphen, the patterns, an empty line, the exceptions.</summary>
    /// <param name="language">The primary language subtag the patterns serve, for example <c>en</c>.</param>
    /// <param name="utf8">The pattern text in UTF-8.</param>
    public PatternHyphenator(string language, ReadOnlySpan<byte> utf8)
    {
        _language = language;
        string text = Encoding.UTF8.GetString(utf8);
        int pos = 0;
        string head = NextLine(text, ref pos);
        int space = head.IndexOf(' ', StringComparison.Ordinal);
        _left = space > 0 ? int.Parse(head.AsSpan(0, space), NumberStyles.None, CultureInfo.InvariantCulture) : 2;
        _right = space > 0 ? int.Parse(head.AsSpan(space + 1), NumberStyles.None, CultureInfo.InvariantCulture) : 2;
        string line;
        while ((line = NextLine(text, ref pos)).Length > 0)
        {
            AddPattern(line);
        }

        while (pos < text.Length)
        {
            line = NextLine(text, ref pos);
            if (line.Length > 0)
            {
                AddException(line);
            }
        }

        _patternLookup = _patterns.GetAlternateLookup<ReadOnlySpan<char>>();
        _exceptionLookup = _exceptions.GetAlternateLookup<ReadOnlySpan<char>>();
    }

    private static string NextLine(string text, ref int pos)
    {
        int end = text.IndexOf('\n', pos);
        if (end < 0)
        {
            end = text.Length;
        }

        string line = text.Substring(pos, end - pos).TrimEnd('\r');
        pos = Math.Min(text.Length, end + 1);
        return line;
    }

    private void AddPattern(string raw)
    {
        var letters = new StringBuilder(raw.Length);
        var levels = new List<byte>(raw.Length + 1);
        byte pending = 0;
        foreach (char c in raw)
        {
            if (c is >= '0' and <= '9')
            {
                pending = (byte)(c - '0');
            }
            else
            {
                letters.Append(char.ToLowerInvariant(c));
                levels.Add(pending);
                pending = 0;
            }
        }

        levels.Add(pending);
        if (letters.Length == 0)
        {
            return;
        }

        string key = letters.ToString();
        if (_patterns.TryGetValue(key, out byte[]? old))
        {
            for (int i = 0; i < old.Length; i++)
            {
                levels[i] = Math.Max(levels[i], old[i]);
            }
        }

        _patterns[key] = [.. levels];
        _maxPattern = Math.Max(_maxPattern, key.Length);
    }

    private void AddException(string raw)
    {
        var word = new StringBuilder(raw.Length);
        var marks = new List<byte>(raw.Length + 1);
        marks.Add(0);
        foreach (char c in raw)
        {
            if (c == '-')
            {
                marks[^1] = 1;
            }
            else
            {
                word.Append(char.ToLowerInvariant(c));
                marks.Add(0);
            }
        }

        if (word.Length > 0)
        {
            _exceptions[word.ToString()] = [.. marks];
        }
    }

    /// <inheritdoc />
    public bool TryHyphenate(string language, ReadOnlySpan<char> word, Span<bool> opportunities)
    {
        if (!Serves(language))
        {
            return false;
        }

        int n = word.Length;
        if (n > MaxWordLength || n < _left + _right || opportunities.Length < n)
        {
            return true;
        }

        Span<char> lower = stackalloc char[n + 2];
        lower[0] = '.';
        for (int i = 0; i < n; i++)
        {
            lower[i + 1] = char.ToLowerInvariant(word[i]);
        }

        lower[n + 1] = '.';
        Span<byte> levels = stackalloc byte[n + 3];
        if (_exceptionLookup.TryGetValue(lower.Slice(1, n), out byte[]? exception))
        {
            // An exception lists the hyphens of the whole word and replaces the patterns.
            for (int j = 1; j < n; j++)
            {
                if (exception[j] != 0 && j >= _left && n - j >= _right)
                {
                    opportunities[j] = true;
                }
            }

            return true;
        }

        for (int i = 0; i < lower.Length; i++)
        {
            int maxLen = Math.Min(lower.Length - i, _maxPattern);
            for (int len = 1; len <= maxLen; len++)
            {
                if (_patternLookup.TryGetValue(lower.Slice(i, len), out byte[]? pat))
                {
                    for (int k = 0; k < pat.Length; k++)
                    {
                        if (pat[k] > levels[i + k])
                        {
                            levels[i + k] = pat[k];
                        }
                    }
                }
            }
        }

        // The gap before word[j] is the gap before lower[j + 1].
        for (int j = 1; j < n; j++)
        {
            if ((levels[j + 1] & 1) != 0 && j >= _left && n - j >= _right)
            {
                opportunities[j] = true;
            }
        }

        return true;
    }

    private bool Serves(string language)
    {
        ReadOnlySpan<char> tag = language;
        int dash = tag.IndexOf('-');
        ReadOnlySpan<char> primary = dash < 0 ? tag : tag.Slice(0, dash);
        return primary.Equals(_language, StringComparison.OrdinalIgnoreCase);
    }
}
