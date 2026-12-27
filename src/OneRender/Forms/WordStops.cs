using System.Globalization;
using System.Text;

namespace OneRender.Forms;

/// <summary>
/// Where Ctrl+arrow and Ctrl+Delete stop, as Chrome 156 on Linux does: the word boundaries of UAX #29 with Chrome's differences from
/// them (a full stop between letters is a boundary), and runs of punctuation and symbols taken as one.
/// </summary>
/// <remarks>Words of scripts written without spaces are not divided: that takes a dictionary.</remarks>
internal static class WordStops
{
    private enum Kind : byte
    {
        Space,
        Break,
        Word,
        Punctuation,
    }

    /// <summary>The end of the word at or after <paramref name="offset"/>.</summary>
    public static int Next(ReadOnlySpan<char> text, int offset)
    {
        int i = Math.Clamp(offset, 0, text.Length);
        int start = i;
        while (i < text.Length && KindOf(text, i) == Kind.Space)
        {
            i++;
        }

        if (i < text.Length && text[i] == '\n')
        {
            // Spaces before a line break are a step of their own.
            if (i > start)
            {
                return i;
            }

            return i + 1;
        }

        if (i >= text.Length)
        {
            return text.Length;
        }

        i++;
        while (i < text.Length && Joined(text, i, forward: true))
        {
            i++;
        }

        return i;
    }

    /// <summary>The start of the word before <paramref name="offset"/>.</summary>
    public static int Previous(ReadOnlySpan<char> text, int offset)
    {
        int i = Math.Clamp(offset, 0, text.Length);
        int start = i;
        while (i > 0 && KindOf(text, i - 1) == Kind.Space)
        {
            i--;
        }

        if (i > 0 && text[i - 1] == '\n')
        {
            // The start of the line is a stop of its own when there are spaces to cross.
            return i < start ? i : i - 1;
        }

        if (i == 0)
        {
            return 0;
        }

        i--;
        while (i > 0 && Joined(text, i, forward: false))
        {
            i--;
        }

        return i;
    }

    // Whether no stop falls between the characters at i - 1 and i.
    private static bool Joined(ReadOnlySpan<char> text, int i, bool forward)
    {
        char a = text[i - 1], b = text[i];
        if (char.IsHighSurrogate(a) && char.IsLowSurrogate(b))
        {
            return true;
        }

        Kind ka = KindOf(text, i - 1), kb = KindOf(text, i);
        if (ka == Kind.Break || kb == Kind.Break)
        {
            return false;
        }

        // The underscore extends a word on either side. Between a word's underscore and the punctuation after it only the way back stops.
        if (a == '_' && b != '_' && kb == Kind.Punctuation)
        {
            return forward || i < 2 || KindOf(text, i - 2) != Kind.Word;
        }

        return ka == kb || (a == '_' && kb == Kind.Word) || (b == '_' && ka == Kind.Word);
    }

    private static Kind KindOf(ReadOnlySpan<char> text, int i)
    {
        char c = text[i];
        if (c == '\n')
        {
            return Kind.Break;
        }

        if (char.IsWhiteSpace(c))
        {
            return Kind.Space;
        }

        if (char.IsLetterOrDigit(c))
        {
            return Kind.Word;
        }

        if (char.IsSurrogate(c))
        {
            int at = char.IsLowSurrogate(c) && i > 0 ? i - 1 : i;
            return Rune.DecodeFromUtf16(text[at..], out Rune rune, out _) == System.Buffers.OperationStatus.Done && !Rune.IsLetterOrDigit(rune)
                ? Kind.Punctuation
                : Kind.Word;
        }

        if (CharUnicodeInfo.GetUnicodeCategory(c) is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark or UnicodeCategory.EnclosingMark)
        {
            return Kind.Word;
        }

        // An apostrophe or a middle dot between letters, and an apostrophe, full stop or comma between digits, stay inside the word.
        if (i > 0 && i + 1 < text.Length)
        {
            char before = text[i - 1], after = text[i + 1];
            bool letters = char.IsLetter(before) && char.IsLetter(after);
            bool digits = char.IsDigit(before) && char.IsDigit(after);
            if ((letters && c is '\'' or '\u2019' or '\u00B7') || (digits && c is '\'' or '\u2019' or '.' or ','))
            {
                return Kind.Word;
            }
        }

        // '_' counts as punctuation here; Joined lets it extend a word.
        return Kind.Punctuation;
    }
}
