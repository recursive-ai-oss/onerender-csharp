using System.Globalization;
using System.Text;

namespace OneRender.Text;

/// <summary>
/// Finds the places where a word may be hyphenated automatically (<c>hyphens: auto</c>, CSS Text 4 section 6.2). The engine ships pattern
/// hyphenators for American and British English and two dozen other languages (<see cref="PatternHyphenator.BuiltIn"/>); a host supplies
/// others through <see cref="TextFontProvider.Hyphenator"/>.
/// </summary>
/// <remarks>
/// Layout of very deeply nested content may continue on a further thread while the calling thread waits, so this may be called on
/// another thread than the one that called the engine (see docs/untrusted-input.md).
/// </remarks>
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
    private readonly string _primary;

    private static Lazy<PatternHyphenator> s_english = NewEnglish();

    private static Lazy<PatternHyphenator> NewEnglish() => new(() => new PatternHyphenator("en", EnglishHyphenationPatterns.Data));

    // Lets go of the patterns read so far; they are read again when text next needs them.
    internal static void ReleaseBuiltInPatterns()
    {
        Volatile.Write(ref s_english, NewEnglish());
        ((BuiltInHyphenator)BuiltIn).Release();
    }

    /// <summary>The American English hyphenator that is used when the host supplies none. It serves every <c>en</c> language tag.</summary>
    public static PatternHyphenator English => Volatile.Read(ref s_english).Value;

    /// <summary>
    /// The hyphenator used when the host supplies none: the patterns that ship with the engine, picked by the text's language. American English
    /// (and any other <c>en</c> tag) uses the English patterns, <c>en-GB</c> the British ones; German, French, Spanish, Italian, Portuguese, Dutch,
    /// Danish, Polish and the other languages listed in <c>docs/text.md</c> have theirs. A language with none is not hyphenated.
    /// </summary>
    public static IHyphenator BuiltIn { get; } = new BuiltInHyphenator();

    /// <summary>Reads patterns in the text form: a line with the fewest letters before and after a hyphen, the patterns, an empty line, the exceptions.</summary>
    /// <param name="language">The language the patterns serve, for example <c>en</c>; only its primary subtag is compared with the text's language.</param>
    /// <param name="utf8">The pattern text in UTF-8.</param>
    public PatternHyphenator(string language, ReadOnlySpan<byte> utf8)
    {
        int tagEnd = language.IndexOf('-', StringComparison.Ordinal);
        _primary = tagEnd < 0 ? language : language.Substring(0, tagEnd);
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
        return primary.Equals(_primary, StringComparison.OrdinalIgnoreCase);
    }
}

// Picks the shipped patterns for a language tag and loads them on first use.
internal sealed class BuiltInHyphenator : IHyphenator
{
    // Primary subtags (and the one regional tag) that have an embedded pattern file; each loads once.
    private static readonly string[] Tags =
    [
        "af", "be", "bg", "cy", "da", "de", "en-gb", "es", "et", "fr", "gl", "it", "ka", "la", "lt", "nl", "pl", "pt", "sk", "sl", "sq", "tk", "uk",
    ];

    private readonly Lazy<PatternHyphenator?>[] _loaded = new Lazy<PatternHyphenator?>[Tags.Length];

    public BuiltInHyphenator() => Release();

    public void Release()
    {
        for (int i = 0; i < Tags.Length; i++)
        {
            string tag = Tags[i];
            _loaded[i] = new Lazy<PatternHyphenator?>(() => Load(tag));
        }
    }

    public bool TryHyphenate(string language, ReadOnlySpan<char> word, Span<bool> opportunities)
    {
        ReadOnlySpan<char> tag = language;
        int dash = tag.IndexOf('-');
        ReadOnlySpan<char> primary = dash < 0 ? tag : tag.Slice(0, dash);
        if (primary.Equals("en", StringComparison.OrdinalIgnoreCase))
        {
            // British spelling has its own patterns; every other English tag, and a text with no language, uses the American ones.
            return IsBritish(tag) && _loaded[Array.IndexOf(Tags, "en-gb")].Value is { } gb
                ? gb.TryHyphenate("en", word, opportunities)
                : PatternHyphenator.English.TryHyphenate(language, word, opportunities);
        }

        for (int i = 0; i < Tags.Length; i++)
        {
            if (primary.Equals(Tags[i], StringComparison.OrdinalIgnoreCase))
            {
                return _loaded[i].Value is { } h && h.TryHyphenate(language, word, opportunities);
            }
        }

        // No patterns for this language (or no language at all: automatic hyphenation needs one).
        return false;
    }

    private static bool IsBritish(ReadOnlySpan<char> tag) =>
        tag.StartsWith("en-GB", StringComparison.OrdinalIgnoreCase) || tag.StartsWith("en-AU", StringComparison.OrdinalIgnoreCase)
        || tag.StartsWith("en-NZ", StringComparison.OrdinalIgnoreCase) || tag.StartsWith("en-IE", StringComparison.OrdinalIgnoreCase)
        || tag.StartsWith("en-IN", StringComparison.OrdinalIgnoreCase) || tag.StartsWith("en-ZA", StringComparison.OrdinalIgnoreCase);

    private static PatternHyphenator? Load(string tag)
    {
        using System.IO.Stream? stream = typeof(BuiltInHyphenator).Assembly.GetManifestResourceStream("hyphenation/" + tag + ".txt");
        if (stream is null)
        {
            return null;
        }

        using var buffer = new System.IO.MemoryStream();
        stream.CopyTo(buffer);
        return new PatternHyphenator(tag, buffer.GetBuffer().AsSpan(0, (int)buffer.Length));
    }
}
