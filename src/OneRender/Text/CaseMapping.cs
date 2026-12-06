using System.Text;

namespace OneRender.Text;

/// <summary>
/// The character mappings behind <c>text-transform</c> (CSS Text 3 §2.1): full case mapping with the language tailorings the
/// specification names, title casing for <c>capitalize</c>, <c>full-width</c> and <c>full-size-kana</c>. Mapping never depends on the host's
/// culture: .NET's invariant one-to-one mapping covers the common letters and the generated tables the rest.
/// </summary>
internal static class CaseMapping
{
    /// <summary>The tailoring of a language: the special rules its text gets.</summary>
    internal enum Tailoring : byte
    {
        None,
        Turkic,
        Lithuanian,
        Greek,
        Dutch,
    }

    /// <summary>The room <see cref="Upper"/>, <see cref="Lower"/> and <see cref="Title"/> need in their destination.</summary>
    internal const int MaxMapped = 8;

    internal static Tailoring TailoringOf(string language)
    {
        ReadOnlySpan<char> l = language;
        int dash = l.IndexOfAny('-', '_');
        if (dash >= 0)
        {
            l = l[..dash];
        }

        // An explicit script that is not Latin overrides the language's rules (CSS Text 3 §2.1: tr-Cyrl is not Turkish orthography).
        if (dash >= 0 && HasNonLatinScript(language))
        {
            return Tailoring.None;
        }

        if (l.Equals("tr", StringComparison.OrdinalIgnoreCase) || l.Equals("az", StringComparison.OrdinalIgnoreCase))
        {
            return Tailoring.Turkic;
        }

        if (l.Equals("lt", StringComparison.OrdinalIgnoreCase))
        {
            return Tailoring.Lithuanian;
        }

        if (l.Equals("el", StringComparison.OrdinalIgnoreCase))
        {
            return Tailoring.Greek;
        }

        return l.Equals("nl", StringComparison.OrdinalIgnoreCase) ? Tailoring.Dutch : Tailoring.None;
    }

    private static bool HasNonLatinScript(string language)
    {
        foreach (Range part in language.AsSpan().Split('-'))
        {
            ReadOnlySpan<char> p = language.AsSpan()[part];
            if (p.Length == 4 && char.IsLetter(p[0]) && !p.Equals("Latn", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }

    private static int Lookup(int[] keys, int cp)
    {
        int i = Array.BinarySearch(keys, cp);
        return i;
    }

    private static int Write(int cp, Span<char> dest)
    {
        return new Rune(cp).EncodeToUtf16(dest);
    }

    private static int WriteString(string s, Span<char> dest)
    {
        s.CopyTo(dest);
        return s.Length;
    }

    private static bool IsValid(int cp) => Rune.IsValid(cp);

    /// <summary>Full uppercase of <paramref name="cp"/>; returns the number of UTF-16 units written.</summary>
    internal static int Upper(int cp, Tailoring t, Span<char> dest)
    {
        if (t == Tailoring.Turkic && cp == 'i')
        {
            return Write(0x130, dest);
        }

        if (cp < 0x80)
        {
            return Write(cp is >= 'a' and <= 'z' ? cp - 32 : cp, dest);
        }

        int i = Lookup(CaseTables.UpperMultiKeys, cp);
        if (i >= 0)
        {
            return WriteString(CaseTables.UpperMultiValues[i], dest);
        }

        // The simple uppercase mappings the runtime's invariant casing leaves out (UnicodeData.txt): dotless i, long s, micro sign and
        // the combining ypogegrammeni, and the letters whose mapping crosses the Latin and Greek blocks.
        switch (cp)
        {
            case 0x131: return Write('I', dest);
            case 0x17F: return Write('S', dest);
            case 0xB5: return Write(0x39C, dest);
            case 0x345: return Write(0x399, dest);
            case 0x3C2: return Write(0x3A3, dest);
            case 0x1C5 or 0x1C6: return Write(0x1C4, dest);
            case 0x1C8 or 0x1C9: return Write(0x1C7, dest);
            case 0x1CB or 0x1CC: return Write(0x1CA, dest);
            case 0x1F2 or 0x1F3: return Write(0x1F1, dest);
        }

        return Write(IsValid(cp) ? Rune.ToUpperInvariant(new Rune(cp)).Value : cp, dest);
    }

    /// <summary>Lowercase of <paramref name="cp"/>. <paramref name="finalSigma"/> is true for a capital sigma that ends a word.</summary>
    internal static int Lower(int cp, Tailoring t, bool finalSigma, bool dotAbove, Span<char> dest, bool moreAbove = false)
    {
        if (t == Tailoring.Lithuanian)
        {
            // SpecialCasing.txt, Lithuanian: a dot above is kept where the capital's accent would sit on a lower case i.
            switch (cp)
            {
                case 0xCC:
                    return WriteString("i\u0307\u0300", dest);
                case 0xCD:
                    return WriteString("i\u0307\u0301", dest);
                case 0x128:
                    return WriteString("i\u0307\u0303", dest);
                case 'I' or 'J' or 0x12E when moreAbove:
                    dest[0] = (char)(cp == 'I' ? 'i' : cp == 'J' ? 'j' : 0x12F);
                    dest[1] = '\u0307';
                    return 2;
            }
        }

        if (t == Tailoring.Turkic)
        {
            if (cp == 'I')
            {
                return Write(dotAbove ? 'i' : 0x131, dest);
            }

            if (cp == 0x130)
            {
                return Write('i', dest);
            }
        }

        if (cp == 0x130)
        {
            dest[0] = 'i';
            dest[1] = '\u0307';
            return 2;
        }

        if (cp == 0x3A3 && finalSigma)
        {
            return Write(0x3C2, dest);
        }

        if (cp < 0x80)
        {
            return Write(cp is >= 'A' and <= 'Z' ? cp + 32 : cp, dest);
        }

        return Write(IsValid(cp) ? Rune.ToLowerInvariant(new Rune(cp)).Value : cp, dest);
    }

    /// <summary>Title case of <paramref name="cp"/>, the form of the first letter of a word under <c>capitalize</c>.</summary>
    internal static int Title(int cp, Tailoring t, Span<char> dest)
    {
        int i = Lookup(CaseTables.TitleDiffKeys, cp);
        if (i >= 0)
        {
            return WriteString(CaseTables.TitleDiffValues[i], dest);
        }

        return Upper(cp, t, dest);
    }

    /// <summary>The full-width form of <paramref name="cp"/>, or <paramref name="cp"/>.</summary>
    internal static int FullWidth(int cp)
    {
        int i = Lookup(CaseTables.WideKeys, cp);
        return i >= 0 ? CaseTables.WideValues[i] : cp;
    }

    /// <summary>The ordinary kana a small kana stands for, or <paramref name="cp"/>.</summary>
    internal static int FullSizeKana(int cp)
    {
        switch (cp)
        {
            // Halfwidth small katakana (U+FF67..U+FF6F) stand for their ordinary halfwidth forms, and the small kana of Unicode 15
            // that the generated table lacks.
            case >= 0xFF67 and <= 0xFF6B: return cp - 0xFF67 + 0xFF71;
            case 0xFF6C: return 0xFF94;
            case 0xFF6D: return 0xFF95;
            case 0xFF6E: return 0xFF96;
            case 0xFF6F: return 0xFF82;
            case 0x1B155: return 0x30B3;
            default: break;
        }

        int i = Lookup(CaseTables.FullSizeKanaKeys, cp);
        return i >= 0 ? CaseTables.FullSizeKanaValues[i] : cp;
    }

    /// <summary>Greek: the capital for a stressed vowel, with the accent dropped (CSS Text 3 §2.1, the Greek tailoring).</summary>
    internal static int GreekUnaccented(int cp) => cp switch
    {
        0x3AC => 0x391,
        0x3AD => 0x395,
        0x3AE => 0x397,
        0x3AF => 0x399,
        0x3CC => 0x39F,
        0x3CD => 0x3A5,
        0x3CE => 0x3A9,
        0x390 => 0x3AA,
        0x3B0 => 0x3AB,
        _ => 0,
    };
}
