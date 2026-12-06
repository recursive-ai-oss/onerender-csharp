using System.Globalization;
using System.Text;

namespace OneRender.Painting;

// CSS Overflow 3 §3 and SVG 2 §8.3: an outermost svg element with overflow: visible paints outside its viewport. The raster backends draw an svg
// document into a bitmap of its viewport, so the document is wrapped: a larger outer svg holds the original element as a nested svg that is
// allowed to overflow, and the display item covers the larger area.
internal static class SvgOverflow
{
    /// <summary>The most the viewport grows on each side, in CSS px.</summary>
    public const double MaxMargin = 256;

    /// <summary>The margin used for a viewport of this size, or 0 when growing it would make the bitmap too large.</summary>
    public static double MarginFor(double width, double height)
    {
        double m = Math.Min(Math.Max(width, height), MaxMargin);
        m = Math.Max(m, 32);
        return (width + (2 * m)) * (height + (2 * m)) > 4_000_000 ? 0 : m;
    }

    /// <summary>
    /// Wraps <paramref name="markup"/> (a serialized svg element) so it can draw <paramref name="margin"/> px outside a viewport of
    /// <paramref name="width"/> by <paramref name="height"/>. Returns the markup unchanged when its start tag cannot be read.
    /// </summary>
    public static string Wrap(string markup, double width, double height, double margin)
    {
        int open = markup.IndexOf("<svg", StringComparison.Ordinal);
        if (open < 0)
        {
            return markup;
        }

        int i = open + 4, end = -1;
        char quote = '\0';
        for (; i < markup.Length && i < open + 65536; i++)
        {
            char c = markup[i];
            if (quote != '\0')
            {
                if (c == quote)
                {
                    quote = '\0';
                }
            }
            else if (c is '"' or '\'')
            {
                quote = c;
            }
            else if (c == '>')
            {
                end = i;
                break;
            }
        }

        if (end < 0)
        {
            return markup;
        }

        string tag = markup.Substring(open + 4, end - open - 4);
        bool selfClose = tag.EndsWith('/');
        if (selfClose)
        {
            tag = tag.Substring(0, tag.Length - 1);
        }

        var inner = new StringBuilder(tag.Length + 96);
        string? style = null;
        bool hasViewBox = false, hasAspect = false;
        string? oldW = null, oldH = null;
        int p = 0;
        while (p < tag.Length)
        {
            while (p < tag.Length && char.IsWhiteSpace(tag[p]))
            {
                p++;
            }

            int ns = p;
            while (p < tag.Length && tag[p] != '=' && !char.IsWhiteSpace(tag[p]))
            {
                p++;
            }

            if (p == ns)
            {
                break;
            }

            string name = tag.Substring(ns, p - ns);
            while (p < tag.Length && char.IsWhiteSpace(tag[p]))
            {
                p++;
            }

            string? value = null;
            if (p < tag.Length && tag[p] == '=')
            {
                p++;
                while (p < tag.Length && char.IsWhiteSpace(tag[p]))
                {
                    p++;
                }

                if (p < tag.Length && tag[p] is '"' or '\'')
                {
                    char q = tag[p++];
                    int vs = p;
                    while (p < tag.Length && tag[p] != q)
                    {
                        p++;
                    }

                    value = tag.Substring(vs, p - vs);
                    p++;
                }
            }

            switch (name)
            {
                case "width":
                    oldW = value;
                    continue;
                case "height":
                    oldH = value;
                    continue;
                case "x" or "y" or "overflow" or "xmlns":
                    continue;
                case "style":
                    style = value;
                    break;
                case "viewBox":
                    hasViewBox = true;
                    break;
                case "preserveAspectRatio":
                    hasAspect = true;
                    break;
            }

            inner.Append(' ').Append(name);
            if (value is not null)
            {
                inner.Append("=\"").Append(value.Replace("\"", "&quot;", StringComparison.Ordinal)).Append('"');
            }
        }

        if (!hasViewBox && Number(oldW, out double ow) && Number(oldH, out double oh) && ow > 0 && oh > 0)
        {
            inner.Append(" viewBox=\"0 0 ").Append(F(ow)).Append(' ').Append(F(oh)).Append('"');
            if (!hasAspect)
            {
                inner.Append(" preserveAspectRatio=\"none\"");
            }
        }

        double ow2 = width + (2 * margin), oh2 = height + (2 * margin);
        var sb = new StringBuilder(markup.Length + 256);
        sb.Append(markup, 0, open);
        sb.Append("<svg xmlns=\"http://www.w3.org/2000/svg\" viewBox=\"").Append(F(-margin)).Append(' ').Append(F(-margin)).Append(' ').Append(F(ow2)).Append(' ').Append(F(oh2)).Append('"');
        if (style is not null)
        {
            sb.Append(" style=\"").Append(style.Replace("\"", "&quot;", StringComparison.Ordinal)).Append('"');
        }

        sb.Append("><svg xmlns=\"http://www.w3.org/2000/svg\" overflow=\"visible\" x=\"0\" y=\"0\" width=\"").Append(F(width)).Append("\" height=\"").Append(F(height)).Append('"').Append(inner).Append('>');
        if (!selfClose)
        {
            sb.Append(markup, end + 1, markup.Length - end - 1);
            sb.Append("</svg>");
        }
        else
        {
            sb.Append("</svg></svg>");
        }

        return sb.ToString();
    }

    private static string F(double v) => v.ToString("0.####", CultureInfo.InvariantCulture);

    private static bool Number(string? s, out double v)
    {
        v = 0;
        if (s is null)
        {
            return false;
        }

        s = s.Trim();
        if (s.EndsWith("px", StringComparison.Ordinal))
        {
            s = s.Substring(0, s.Length - 2);
        }

        return double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out v) && double.IsFinite(v);
    }
}
