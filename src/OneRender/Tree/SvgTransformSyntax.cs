namespace OneRender.Tree;

// The grammar of the SVG transform attribute (SVG 1.1 section 7.6, with the CSS units CSS Transforms 1 section 6.3 leaves out): functions
// separated by white space or a comma, numbers separated the same way, and no comma with nothing after it.
internal static class SvgTransformSyntax
{
    public static bool IsValid(ReadOnlySpan<char> s)
    {
        int i = 0;
        SkipSpace(s, ref i);
        while (i < s.Length)
        {
            int start = i;
            while (i < s.Length && char.IsAsciiLetter(s[i]))
            {
                i++;
            }

            (int min, int max, int alsoNot) = s[start..i] switch
            {
                "matrix" => (6, 6, 0),
                "translate" or "scale" => (1, 2, 0),
                "rotate" => (1, 3, 2),
                "skewX" or "skewY" => (1, 1, 0),
                _ => (1, 0, 0),
            };
            SkipSpace(s, ref i);
            if (max == 0 || i >= s.Length || s[i] != '(')
            {
                return false;
            }

            i++;
            SkipSpace(s, ref i);
            int count = 0;
            while (true)
            {
                if (!Number(s, ref i))
                {
                    return false;
                }

                count++;
                SkipSpace(s, ref i);
                if (i < s.Length && s[i] == ')')
                {
                    break;
                }

                if (i < s.Length && s[i] == ',')
                {
                    i++;
                    SkipSpace(s, ref i);
                }
            }

            i++;
            if (count < min || count > max || count == alsoNot)
            {
                return false;
            }

            SkipSpace(s, ref i);
            if (i < s.Length && s[i] == ',')
            {
                i++;
                SkipSpace(s, ref i);
                if (i >= s.Length)
                {
                    return false;
                }
            }
        }

        return true;
    }

    // The hint the cascade makes of an attribute writes units and separators of its own.
    public static bool SameNumbers(string css, string attribute) => Bare(css) == Bare(attribute);

    private static string Bare(string s) => s.Replace("deg", "", StringComparison.Ordinal).Replace("px", "", StringComparison.Ordinal)
        .Replace(",", "", StringComparison.Ordinal).Replace(" ", "", StringComparison.Ordinal);

    private static void SkipSpace(ReadOnlySpan<char> s, ref int i)
    {
        while (i < s.Length && s[i] is ' ' or '\t' or '\r' or '\n' or '\f')
        {
            i++;
        }
    }

    private static bool Number(ReadOnlySpan<char> s, ref int i)
    {
        int start = i;
        if (i < s.Length && s[i] is '+' or '-')
        {
            i++;
        }

        int digits = Digits(s, ref i);
        if (i < s.Length && s[i] == '.')
        {
            i++;
            digits += Digits(s, ref i);
        }

        if (digits == 0)
        {
            i = start;
            return false;
        }

        if (i < s.Length && s[i] is 'e' or 'E')
        {
            int mark = i++;
            if (i < s.Length && s[i] is '+' or '-')
            {
                i++;
            }

            if (Digits(s, ref i) == 0)
            {
                i = mark;
            }
        }

        return true;
    }

    private static int Digits(ReadOnlySpan<char> s, ref int i)
    {
        int start = i;
        while (i < s.Length && char.IsAsciiDigit(s[i]))
        {
            i++;
        }

        return i - start;
    }
}
