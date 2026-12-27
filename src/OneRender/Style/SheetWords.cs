using System;
using System.Buffers;
using System.Collections.Concurrent;
using System.Numerics;
using System.Runtime.CompilerServices;
using RecursiveAI.OneHtml.Css;

namespace OneRender.Style;

// Whether a style sheet's text mentions a word. A page asks this of every sheet each time it is built or brought up to date, to skip work
// that no rule calls for, and a site's sheets run to megabytes: the first question about a sheet looks for all the words the engine asks
// about in one pass, so a sheet is read once in its life. A parsed sheet never changes, so the answers are kept with it.
internal static class SheetWords
{
    // Lower case. A word missing here is still answered, by a pass of its own.
    internal static readonly string[] Words =
    [
        ":has(", ":nth-", ":empty", ":first-line", ":first-letter", "::picker", "::checkmark", "::file-selector", "::-webkit-file-upload",
        "::scroll-", "::column", "@container", "@counter-style", "@font-", "@font-face", "@media", "keyframes", "position-try",
        "scroll-target-group", "transition", "animation", "running(", "counter", "list-item", "string-set", "target-", "-quote", "content",
        "before", "after", "marker", "placeholder", "selection", "first-l", "first-line", "first-letter", "backdrop", "file-selector",
        "-webkit-scrollbar", "slider-thumb", "slider-track", "slider-fill", "slider-runnable-track", "range-thumb", "range-track",
        "range-progress",
    ];

    private static readonly SearchValues<string> s_search = SearchValues.Create(Words, StringComparison.OrdinalIgnoreCase);

    // For each ASCII character, the words that start with it.
    private static readonly ulong[] s_startingWith = StartingWith();

    private static readonly ConditionalWeakTable<Stylesheet, StrongBox<ulong>> s_found = [];
    private static readonly ConditionalWeakTable<Stylesheet, ConcurrentDictionary<string, bool>> s_others = [];

    // Ordinal, ignoring case.
    public static bool Mentions(this Stylesheet sheet, string word)
    {
        int i = Array.IndexOf(Words, word);
        if (i < 0)
        {
            return s_others.GetValue(sheet, static _ => new(StringComparer.Ordinal))
                .GetOrAdd(word, static (w, s) => s.Text.Contains(w, StringComparison.OrdinalIgnoreCase), sheet);
        }

        return (s_found.GetValue(sheet, static s => new StrongBox<ulong>(Read(s.Text))).Value & (1UL << i)) != 0;
    }

    // Which of the words the text holds, one bit each.
    internal static ulong Read(ReadOnlySpan<char> text)
    {
        ulong found = 0;
        for (int at; (at = text.IndexOfAny(s_search)) >= 0; text = text[(at + 1)..])
        {
            // Every match starts with an ASCII character: the words are ASCII, and ordinal case folding maps nothing else onto them.
            ReadOnlySpan<char> here = text[at..];
            for (ulong left = s_startingWith[here[0] & 0x7F] & ~found; left != 0; left &= left - 1)
            {
                int i = BitOperations.TrailingZeroCount(left);
                if (here.StartsWith(Words[i], StringComparison.OrdinalIgnoreCase))
                {
                    found |= 1UL << i;
                }
            }
        }

        return found;
    }

    private static ulong[] StartingWith()
    {
        var table = new ulong[128];
        for (int i = 0; i < Words.Length; i++)
        {
            table[Words[i][0]] |= 1UL << i;
            table[char.ToUpperInvariant(Words[i][0])] |= 1UL << i;
        }

        return table;
    }
}
