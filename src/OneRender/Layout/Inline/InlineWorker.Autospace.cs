using System.Globalization;
using System.Text;
using OneRender.Style;
using OneRender.Text;

namespace OneRender.Layout;

// CSS Text 4 section 8.4 (text-autospace): between an ideograph and a directly adjoining non-ideographic letter or numeral the line gets
// extra space of text-autospace-size (0.125) times the ideographic advance. The space belongs to the character before the boundary and
// is rendered within the innermost element that contains the boundary, whose text-autospace decides.
internal sealed partial class InlineWorker
{
    private const float AutospaceSize = 0.125f;

    // The space text-autospace puts after the cluster's last character, if any.
    private double AutoAfter(in Elem e, in GlyphCluster cl)
    {
        int at = e.Start + cl.TextStart + cl.TextLength - 1;
        return at >= 0 && at < _asp.Length ? _asp[at] * _fit : 0;
    }

    internal const int AsNone = 0, AsIdeograph = 1, AsLetter = 2, AsNumeral = 3;

    internal static int AutospaceClass(int cp)
    {
        if (cp < 0x80)
        {
            return cp is >= '0' and <= '9' ? AsNumeral : char.IsAsciiLetter((char)cp) ? AsLetter : AsNone;
        }

        // Ideographs: U+3041..U+30FF except punctuation, CJK strokes and the katakana extensions, and Han.
        if ((cp >= 0x3041 && cp <= 0x30FF) || (cp >= 0x31C0 && cp <= 0x31FF) || (cp >= 0x3400 && cp <= 0x4DBF) || (cp >= 0x4E00 && cp <= 0x9FFF)
            || (cp >= 0xF900 && cp <= 0xFAFF) || (cp >= 0x20000 && cp <= 0x3FFFD))
        {
            UnicodeCategory c0 = CharUnicodeInfo.GetUnicodeCategory(cp);
            return c0 is UnicodeCategory.ConnectorPunctuation or UnicodeCategory.DashPunctuation or UnicodeCategory.OpenPunctuation or UnicodeCategory.ClosePunctuation
                or UnicodeCategory.InitialQuotePunctuation or UnicodeCategory.FinalQuotePunctuation or UnicodeCategory.OtherPunctuation ? AsNone : AsIdeograph;
        }

        // East Asian wide and fullwidth characters are neither letters nor numerals here.
        if ((cp >= 0x1100 && cp <= 0x115F) || (cp >= 0x2E80 && cp <= 0xA4CF) || (cp >= 0xAC00 && cp <= 0xD7A3) || (cp >= 0xFE30 && cp <= 0xFE6F)
            || (cp >= 0xFF00 && cp <= 0xFF60) || (cp >= 0xFFE0 && cp <= 0xFFE6) || (cp >= 0x1F300 && cp <= 0x1FAFF))
        {
            return AsNone;
        }

        UnicodeCategory cat = CharUnicodeInfo.GetUnicodeCategory(cp);
        return cat switch
        {
            UnicodeCategory.UppercaseLetter or UnicodeCategory.LowercaseLetter or UnicodeCategory.TitlecaseLetter or UnicodeCategory.ModifierLetter
                or UnicodeCategory.OtherLetter or UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark or UnicodeCategory.EnclosingMark => AsLetter,
            UnicodeCategory.DecimalDigitNumber => AsNumeral,
            _ => AsNone,
        };
    }

    // A combining mark or variation selector takes the class of the character it follows (CSS Text 4 section 8.4: the classes are of
    // typographic character units).
    private int AutospaceClassBefore(int p, out int start)
    {
        // The character that ends at index p (exclusive).
        while (true)
        {
            start = p - 1;
            if (p >= 2 && char.IsLowSurrogate(_t[p - 1]) && char.IsHighSurrogate(_t[p - 2]))
            {
                start = p - 2;
            }

            int cp = start == p - 2 ? char.ConvertToUtf32(_t[p - 2], _t[p - 1]) : _t[p - 1];
            if (start == 0 || !IsMark(cp))
            {
                return AutospaceClass(cp);
            }

            p = start;
        }
    }

    private static bool IsMark(int cp) =>
        cp >= 0x300 && (cp is >= 0xE0100 and <= 0xE01EF
            || (cp is not (>= 0xD800 and <= 0xDFFF) && CharUnicodeInfo.GetUnicodeCategory(cp) is UnicodeCategory.NonSpacingMark or UnicodeCategory.SpacingCombiningMark or UnicodeCategory.EnclosingMark));

    private int AutospaceClassAt(int p)
    {
        if (char.IsHighSurrogate(_t[p]) && p + 1 < _n && char.IsLowSurrogate(_t[p + 1]))
        {
            return AutospaceClass(char.ConvertToUtf32(_t[p], _t[p + 1]));
        }

        return AutospaceClass(_t[p]);
    }

    private void ComputeAutospace(int n)
    {
        Array.Clear(_asp, 0, Math.Min(n, _asp.Length));
        bool anyWide = false;
        for (int i = 0; i < n; i++)
        {
            if (_t[i] >= '\u3041')
            {
                anyWide = true;
                break;
            }
        }

        if (!anyWide)
        {
            return;
        }

        int r = 0;
        for (int p = 1; p < n; p++)
        {
            if (char.IsLowSurrogate(_t[p]) && char.IsHighSurrogate(_t[p - 1]))
            {
                continue;
            }

            if (IsMark(char.IsHighSurrogate(_t[p]) && p + 1 < n && char.IsLowSurrogate(_t[p + 1]) ? char.ConvertToUtf32(_t[p], _t[p + 1]) : _t[p]))
            {
                continue;
            }

            int ca = AutospaceClassBefore(p, out _);
            int cb = AutospaceClassAt(p);
            if (ca == AsNone || cb == AsNone || (ca == AsIdeograph) == (cb == AsIdeograph) || (ca == AsIdeograph && cb == AsIdeograph))
            {
                continue;
            }

            int other = ca == AsIdeograph ? cb : ca;
            // The element holding the boundary: the text's own box inside a text, otherwise the nearest box around both sides.
            int rb = r;
            while (rb < _rawN && !(_raw[rb].Kind == EK.Text && p - 1 >= _raw[rb].Start && p - 1 < _raw[rb].Start + _raw[rb].Len))
            {
                rb++;
            }

            if (rb >= _rawN)
            {
                continue;
            }

            r = rb;
            int box = _raw[rb].Box;
            if (p >= _raw[rb].Start + _raw[rb].Len)
            {
                int ra = rb + 1;
                while (ra < _rawN && !(_raw[ra].Kind == EK.Text && p >= _raw[ra].Start && p < _raw[ra].Start + _raw[ra].Len))
                {
                    if (_raw[ra].Kind is EK.Atomic or EK.Float or EK.Newline or EK.Tab)
                    {
                        ra = _rawN;
                        break;
                    }

                    ra++;
                }

                if (ra >= _rawN)
                {
                    continue;
                }

                box = CommonBox(_raw[rb].Box, _raw[ra].Box);
            }

            ref readonly ComputedValues v = ref V(box);
            if (v.WritingMode is WritingModeKind.VerticalRl or WritingModeKind.VerticalLr && v.TextOrientation == TextOrientationKind.Upright)
            {
                continue; // upright characters in vertical text get no automatic space
            }

            if (v.LetterSpacing.Kind is LengthKind.Px or LengthKind.Percent && v.LetterSpacing.Value != 0)
            {
                continue; // as the reference browser does, letter-spacing replaces the automatic space (the tests of letter-spacing expect it)
            }

            int off = v.Ext.Autospace;
            if ((other == AsLetter && (off & 1) != 0) || (other == AsNumeral && (off & 2) != 0))
            {
                continue;
            }

            double ic = _fonts.GetMetrics(in v).IdeographicAdvance;
            _asp[p - 1] = (float)(AutospaceSize * (ic > 0 ? ic : v.FontSize));
        }
    }

    // The space is added after a cluster in the order it is drawn. Where right-to-left text meets an ideograph that follows it, the run's
    // last character is drawn at the run's left end, away from the ideograph, so the space goes after the run's first character, which is
    // the one drawn beside it (CSS Text 4 section 8.4: between the two).
    private void PlaceAutospaceInBidi()
    {
        if ((_paraLevel & 1) != 0)
        {
            return;
        }

        int start = -1;
        for (int p = 0; p + 1 < _n; p++)
        {
            if ((_lv[p] & 1) == 0)
            {
                start = -1;
                continue;
            }

            if (start < 0)
            {
                start = p;
            }

            if ((_lv[p + 1] & 1) == 0 && _asp[p] != 0 && start < p)
            {
                int to = start;
                while (to < p && (char.IsLowSurrogate(_t[to + 1]) || IsMark(_t[to + 1])))
                {
                    to++;
                }

                if (to < p)
                {
                    _asp[to] += _asp[p];
                    _asp[p] = 0;
                }
            }
        }
    }
}
