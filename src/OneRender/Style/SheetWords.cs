using System;
using System.Collections.Concurrent;
using System.Runtime.CompilerServices;
using RecursiveAI.OneHtml.Css;

namespace OneRender.Style;

// Whether a style sheet's text mentions a word. A page asks this of every sheet each time it is built or brought up to date, to skip work
// that no rule calls for, and a site's sheets run to megabytes. A parsed sheet never changes, so each answer is kept with it.
internal static class SheetWords
{
    private static readonly ConditionalWeakTable<Stylesheet, ConcurrentDictionary<string, bool>> s_answers = [];

    // Ordinal, ignoring case. The words are the engine's own, so the answers kept for a sheet are few.
    public static bool Mentions(this Stylesheet sheet, string word) =>
        s_answers.GetValue(sheet, static _ => new(StringComparer.Ordinal))
            .GetOrAdd(word, static (w, s) => s.Text.Contains(w, StringComparison.OrdinalIgnoreCase), sheet);
}
