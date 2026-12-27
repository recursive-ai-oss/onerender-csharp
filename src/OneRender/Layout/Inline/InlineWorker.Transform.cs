using System.Globalization;
using System.Text;
using OneRender.Style;
using OneRender.Text;

namespace OneRender.Layout;

internal sealed partial class InlineWorker
{
    private bool _greekDialytika;
    private bool _dutchJ;

    /// <summary>
    /// CSS Text 3 §2.1 (and Text 4): <c>text-transform</c> of one character. The case change comes first, then <c>full-width</c>, then
    /// <c>full-size-kana</c>. Every output character keeps the source index of the character it came from. The mappings are full
    /// (a sharp s becomes SS), language-tailored where the specification names a tailoring, and never depend on the host's culture.
    /// <c>capitalize</c> puts the first letter of each word in title case.
    /// </summary>
    private void PutMapped(ReadOnlySpan<char> s, ref int i, byte flags, in ComputedValues v, CaseMapping.Tailoring tailoring)
    {
        int src = i;
        int cp = s[i];
        if (char.IsHighSurrogate(s[i]) && i + 1 < s.Length && char.IsLowSurrogate(s[i + 1]))
        {
            cp = char.ConvertToUtf32(s[i], s[i + 1]);
            i++;
        }

        Span<char> buf = stackalloc char[CaseMapping.MaxMapped];
        int n;
        int next = i + 1 < s.Length ? s[i + 1] : 0;
        switch (v.TextTransform)
        {
            case TextTransformKind.Uppercase:
                // SpecialCasing.txt (lt; After_Soft_Dotted): the dot written above an i or j goes when the letter becomes a capital. Greek
                // capitals lose a combining tonos as they lose a precomposed one.
                n = tailoring == CaseMapping.Tailoring.Lithuanian && cp == 0x307 && AfterSoftDotted(s, src)
                    || tailoring == CaseMapping.Tailoring.Greek && cp is 0x300 or 0x301 or 0x342 && AfterGreek(s, src)
                    ? 0
                    : UpperOf(cp, next, tailoring, buf);
                break;
            case TextTransformKind.Lowercase:
                // SpecialCasing.txt (tr, az; After_I): a dot above that follows a capital I is removed, as the I became a plain i.
                n = tailoring == CaseMapping.Tailoring.Turkic && cp == 0x307 && src > 0 && s[src - 1] == 'I'
                    ? 0
                    : CaseMapping.Lower(cp, tailoring, FinalSigma(cp, next), next == 0x307, buf, IsMoreAbove(next));
                break;
            case TextTransformKind.Capitalize:
                if (_dutchJ && cp is 'j' or 'J')
                {
                    _dutchJ = false;
                    n = CaseMapping.Upper(cp, tailoring, buf);
                }
                else if (Rune.IsValid(cp) && (Rune.IsLetter(new Rune(cp)) || Rune.GetUnicodeCategory(new Rune(cp)) == UnicodeCategory.LetterNumber) && !InWord())
                {
                    n = CaseMapping.Title(cp, tailoring, buf);
                    _dutchJ = tailoring == CaseMapping.Tailoring.Dutch && cp is 'i' or 'I' && next is 'j' or 'J';
                }
                else
                {
                    n = new Rune(Rune.IsValid(cp) ? cp : 0xFFFD).EncodeToUtf16(buf);
                }

                break;
            default:
                n = new Rune(Rune.IsValid(cp) ? cp : 0xFFFD).EncodeToUtf16(buf);
                break;
        }

        bool wide = (v.Ext.TransformFlags & 1) != 0;
        bool kana = (v.Ext.TransformFlags & 2) != 0;
        if (!wide && !kana)
        {
            for (int k = 0; k < n; k++)
            {
                Put(buf[k], src, flags);
            }

            return;
        }

        Span<char> one = stackalloc char[2];
        for (int k = 0; k < n;)
        {
            int c = char.IsHighSurrogate(buf[k]) && k + 1 < n && char.IsLowSurrogate(buf[k + 1]) ? char.ConvertToUtf32(buf[k], buf[k + 1]) : buf[k];
            k += c > 0xFFFF ? 2 : 1;
            if (kana)
            {
                c = CaseMapping.FullSizeKana(c);
            }

            if (wide)
            {
                int w = CaseMapping.FullWidth(c);
                // A half-width kana followed by a half-width voiced or semi-voiced mark becomes the one full-width kana.
                if (k >= n && i + 1 < s.Length && s[i + 1] is '\uFF9E' or '\uFF9F')
                {
                    int composed = ComposeKana(c, s[i + 1] == '\uFF9F');
                    if (composed != 0)
                    {
                        w = composed;
                        i++;
                    }
                }

                c = w;
            }

            int units = new Rune(c).EncodeToUtf16(one);
            for (int q = 0; q < units; q++)
            {
                Put(one[q], src, flags);
            }
        }
    }

    private static int ComposeKana(int halfWidth, bool semiVoiced)
    {
        int full = CaseMapping.FullWidth(halfWidth);
        if (halfWidth == 0xFF73 && !semiVoiced)
        {
            return 0x30F4;
        }

        if (halfWidth is >= 0xFF76 and <= 0xFF84 or >= 0xFF8A and <= 0xFF8E)
        {
            if (!semiVoiced)
            {
                return full + 1;
            }

            return halfWidth >= 0xFF8A ? full + 2 : 0;
        }

        return 0;
    }

    private static bool AfterSoftDotted(ReadOnlySpan<char> s, int at)
    {
        for (int i = at - 1; i >= 0; i--)
        {
            if (s[i] is 'i' or 'j' or '\u012F' or '\u0268' or '\u0456' or '\u0458' or '\u1E2D' or '\u1ECB')
            {
                return true;
            }

            // Only marks that do not sit above may stand between.
            if (CharUnicodeInfo.GetUnicodeCategory(s[i]) != UnicodeCategory.NonSpacingMark || IsMoreAbove(s[i]))
            {
                break;
            }
        }

        return false;
    }

    private static bool AfterGreek(ReadOnlySpan<char> s, int at)
    {
        int i = at - 1;
        while (i >= 0 && s[i] is >= '\u0300' and <= '\u036F')
        {
            i--;
        }

        return i >= 0 && s[i] is >= '\u0370' and <= '\u03FF' or >= '\u1F00' and <= '\u1FFF';
    }

    // Combining marks of class 230 (above), the condition SpecialCasing.txt calls More_Above.
    private static bool IsMoreAbove(int c) =>
        c is (>= 0x300 and <= 0x314) or (>= 0x33D and <= 0x344) or 0x346 or (>= 0x34A and <= 0x34C) or (>= 0x350 and <= 0x352) or 0x357 or 0x35B or (>= 0x363 and <= 0x36F);

    private int UpperOf(int cp, int next, CaseMapping.Tailoring tailoring, Span<char> buf)
    {
        if (tailoring != CaseMapping.Tailoring.Greek)
        {
            return CaseMapping.Upper(cp, tailoring, buf);
        }

        // Greek (CSS Text 3 §2.1): capitals carry no tonos; a stressed vowel before an iota or upsilon puts the diaeresis on that letter,
        // and an eta that is a word by itself (the disjunctive "or") keeps its accent.
        if (_greekDialytika && cp is 0x3B9 or 0x3C5 or 0x399 or 0x3A5)
        {
            _greekDialytika = false;
            return new Rune(cp is 0x3B9 or 0x399 ? 0x3AA : 0x3AB).EncodeToUtf16(buf);
        }

        _greekDialytika = false;
        int plain = CaseMapping.GreekUnaccented(cp);
        if (plain == 0)
        {
            return CaseMapping.Upper(cp, tailoring, buf);
        }

        if (cp == 0x3AE && !(_n > 0 && char.IsLetter(_t[_n - 1])) && !(next != 0 && char.IsLetter((char)next)))
        {
            return new Rune(0x389).EncodeToUtf16(buf);
        }

        if (cp is 0x3AC or 0x3AD or 0x3AE or 0x3CC or 0x3CE && next is 0x3B9 or 0x3C5 or 0x399 or 0x3A5)
        {
            _greekDialytika = true;
        }

        return new Rune(plain).EncodeToUtf16(buf);
    }

    // Unicode SpecialCasing, Final_Sigma: a capital sigma that follows a letter and is not followed by one ends a word.
    private bool FinalSigma(int cp, int next) =>
        cp == 0x3A3 && _n > 0 && char.IsLetter(_t[_n - 1]) && !(next != 0 && char.IsLetter((char)next));
}
