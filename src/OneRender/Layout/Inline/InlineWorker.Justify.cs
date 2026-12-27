using OneRender.Style;
using OneRender.Text;

namespace OneRender.Layout;

// Where justification may add space (CSS Text 3 section 7.3, text-justify): after word separators, and between characters where
// inter-character asks for it or, under auto, after Chinese and Japanese ones, which are written without spaces.
internal sealed partial class InlineWorker
{
    // Whether any line of the container can be justified; only then are the places between characters counted.
    private bool MayJustify()
    {
        ref readonly ComputedValues cv = ref _container.Values;
        return cv.TextAlign is TextAlignKind.Justify or TextAlignKind.JustifyAll || cv.TextAlignLast == TextAlignLastKind.Justify;
    }

    // Whether the space a justified line is short of may go after this cluster.
    private bool Expands(in Elem el, in GlyphCluster cl, TextJustifyKind justify, bool between)
    {
        if (justify == TextJustifyKind.None)
        {
            return false;
        }

        int at = el.Start + cl.TextStart;
        byte flags = _cf[at];
        if ((flags & CfWordSep) != 0)
        {
            return true;
        }

        // Characters of a cursive script stay joined, and format characters are no typographic characters.
        char c = _t[at];
        if (!between || justify == TextJustifyKind.InterWord || (flags & CfNoLs) != 0 || c is '\u200B' or '\u200D' or '\u2060' || IsBidiControl(c))
        {
            return false;
        }

        if (justify == TextJustifyKind.InterCharacter)
        {
            return true;
        }

        int next = at + cl.TextLength;
        return IsIdeographOrKana(c) || next < el.Start + el.Len && IsIdeographOrKana(_t[next]);
    }

    // The word-separator characters that are not the space (CSS Text 3 section 8.1): no-break space, Ethiopic wordspace, the Aegean word
    // separator line and dot, the Ugaritic word divider and the Phoenician word separator.
    private static bool IsWordSeparator(ReadOnlySpan<char> s, int i) =>
        s[i] is '\u00A0' or '\u1361'
        || char.IsHighSurrogate(s[i]) && i + 1 < s.Length && char.IsLowSurrogate(s[i + 1])
        && char.ConvertToUtf32(s[i], s[i + 1]) is 0x10100 or 0x10101 or 0x1039F or 0x1091F;

    // Ideographs, kana and their punctuation; a high surrogate of the supplementary ideographic planes stands for its pair.
    private static bool IsIdeographOrKana(char c) =>
        c is >= '\u2E80' and <= '\u312F' or >= '\u3190' and <= '\u9FFF' or >= '\uF900' and <= '\uFAFF' or >= '\uFF00' and <= '\uFF9F' or >= '\uD840' and <= '\uD8BF';

    // No space goes after the last character of a line, which has nothing to be separated from, nor between two atomic inlines.
    private void CloseLineToExpansion(ref int seps)
    {
        int after = -1;
        for (int i = _pn - 1; i >= 0; i--)
        {
            ref Piece q = ref _pc[i];
            if (q.Kind == PK.Atomic && after == (int)PK.Atomic)
            {
                seps -= q.Seps;
                q.Seps = 0;
            }

            if (q.Kind is PK.Atomic or PK.Text)
            {
                after = (int)q.Kind;
            }
        }

        for (int i = _pn - 1; i >= 0; i--)
        {
            ref Piece p = ref _pc[i];
            if (p.Kind == PK.Atomic)
            {
                seps -= p.Seps;
                p.Seps = 0;
                return;
            }

            if (p.Kind == PK.Hyphen)
            {
                return;
            }

            if (p.Kind != PK.Text)
            {
                continue;
            }

            int last = (p.HangFrom1 == 0 ? p.Cb : p.HangFrom1 - 1) - 1;
            if (last < p.Ca)
            {
                continue;
            }

            ref Elem el = ref _el[p.Elem];
            ReadOnlySpan<GlyphCluster> cls = _shaped[p.Elem]!.Clusters;
            GlyphCluster cl = cls[(el.Flags & EF.Rtl) != 0 ? cls.Length - 1 - last : last];
            if ((_cf[el.Start + cl.TextStart] & CfWordSep) == 0 && Expands(in el, in cl, V(el.Box).TextJustify, between: true))
            {
                p.Seps--;
                p.NoExpand1 = last + 1;
                seps--;
            }

            return;
        }
    }
}
