using RecursiveAI.OneHtml.Css;

namespace OneRender.Forms;

/// <summary>The value of an <c>input type=color</c> (HTML §4.10.5.1.16).</summary>
internal static class ColorValues
{
    /// <summary>The default value, black.</summary>
    public const string Default = "#000000";

    /// <summary>
    /// The value sanitization algorithm: a CSS color (a keyword, <c>#rgb</c>, <c>#rrggbb</c>, <c>rgb()</c> and the like) becomes lower-case <c>#rrggbb</c> with its
    /// alpha dropped; anything else, and the empty string, becomes <c>#000000</c>. Chrome 156 accepts more than the HTML algorithm's "valid simple color".
    /// </summary>
    public static string Sanitize(string? text)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Length > 64 || !CssColor.TryParse(text, out CssColor c) || c.IsCurrentColor)
        {
            return Default;
        }

        (double r, double g, double b, _) = c.ToSrgb();
        return Hex(r, g, b);
    }

    private static string Hex(double r, double g, double b)
    {
        Span<char> s = stackalloc char[7];
        s[0] = '#';
        Put(s, 1, r);
        Put(s, 3, g);
        Put(s, 5, b);
        return new string(s);
    }

    private static void Put(Span<char> s, int at, double v)
    {
        int n = (int)Math.Round(Math.Clamp(v, 0, 1) * 255, MidpointRounding.AwayFromZero);
        const string Digits = "0123456789abcdef";
        s[at] = Digits[n >> 4];
        s[at + 1] = Digits[n & 15];
    }
}
