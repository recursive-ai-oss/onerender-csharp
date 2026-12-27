using System;
using System.Text;
using OneRender.Image;

namespace OneRender.Fuzz;

/// <summary>
/// A page whose inline svg names elements of another svg and of a second file, by use and by url(), with the references and
/// the file built from the input bytes. Renders through the whole pipeline; no exception may escape and the render must finish.
/// </summary>
internal static class SvgReferenceTarget
{
    private static readonly string[] Pieces =
    [
        "url(", ")", "#", "'", "\"", "&quot;", " ", "%", "%23", "%2", "f.svg", "other.svg", "data:image/svg+xml,", "../", "a", "b", "g", "p", "m", "c", ",", ";", "/", "?", "://", "\\",
    ];

    private static readonly string[] Elements =
    [
        "<linearGradient id='a'><stop stop-color='red'/></linearGradient>",
        "<linearGradient id='b' href='#a'/>",
        "<pattern id='p' width='4' height='4' patternUnits='userSpaceOnUse'><rect width='2' height='2' fill='url(#a)'/></pattern>",
        "<pattern id='a' width='1' height='1'><rect width='9' height='9' fill='url(#a)'/></pattern>",
        "<marker id='m'><path d='M0 0h3v3z' marker-end='url(#m)'/></marker>",
        "<clipPath id='c' clip-path='url(#c)'><rect width='9' height='9'/></clipPath>",
        "<symbol id='g'><use href='#b'/><use href='f.svg#g'/></symbol>",
        "<filter id='b'><feImage href='#g'/></filter>",
        "<mask id='g'><rect width='9' height='9' fill='url(#p)' mask='url(#g)'/></mask>",
    ];

    private static readonly string[] Attributes = ["fill", "stroke", "marker-start", "marker", "filter", "clip-path", "mask", "style"];

    public static void Run(ReadOnlySpan<byte> data)
    {
        if (data.Length < 3)
        {
            return;
        }

        int pos = 0;
        byte[] bytes = data.ToArray();
        int Next(int n) => (pos < bytes.Length ? bytes[pos++] : 0) % n;
        string Reference()
        {
            var r = new StringBuilder();
            for (int i = Next(12); i > 0; i--)
            {
                int k = Next(Pieces.Length + 1);
                r.Append(k < Pieces.Length ? Pieces[k] : ((char)Next(256)).ToString());
            }

            return r.ToString().Replace('<', ' ');
        }

        var file = new StringBuilder("<svg xmlns='http://www.w3.org/2000/svg'>");
        for (int i = Next(8); i > 0; i--)
        {
            file.Append(Elements[Next(Elements.Length)]);
        }

        byte[] other = Encoding.UTF8.GetBytes(file.Append("</svg>").ToString());
        var html = new StringBuilder("<!DOCTYPE html><svg width='0' height='0'>");
        for (int i = Next(4); i > 0; i--)
        {
            html.Append(Elements[Next(Elements.Length)]);
        }

        html.Append("</svg><svg width='40' height='40'>");
        for (int i = 1 + Next(8); i > 0; i--)
        {
            string attribute = Attributes[Next(Attributes.Length)];
            string name = Attributes[Next(Attributes.Length - 1)];
            string value = Next(3) == 0 ? Reference() : (Next(2) == 0 ? "url(f.svg#" : "url(#") + "abgpmc"[Next(6)] + ")" + (Next(4) == 0 ? Reference() : string.Empty);
            if (Next(4) == 0)
            {
                html.Append("<use href=\"").Append((Next(2) == 0 ? "f.svg#" + "abgpmc"[Next(6)] : Reference()).Replace('"', ' ')).Append("\"/>");
            }

            html.Append("<path d='M1 1h30v30z' ").Append(attribute).Append("=\"")
                .Append(attribute == "style" ? name + ":" + value.Replace('"', '\'') : value.Replace('"', ' ')).Append("\"/>");
        }

        html.Append("</svg>");
        HtmlRender.ToImage(html.ToString(), new HtmlRenderOptions { Width = 64, Height = 64, Resources = _ => other });
    }

    public static int WriteSeeds(string dir)
    {
        System.IO.Directory.CreateDirectory(dir);
        var rng = new Random(31);
        for (int i = 0; i < 32; i++)
        {
            byte[] b = new byte[40 + rng.Next(400)];
            rng.NextBytes(b);
            System.IO.File.WriteAllBytes(System.IO.Path.Combine(dir, "seed" + i.ToString("D2", System.Globalization.CultureInfo.InvariantCulture)), b);
        }

        return 0;
    }
}
