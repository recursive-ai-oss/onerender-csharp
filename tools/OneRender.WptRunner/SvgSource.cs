namespace OneRender.WptRunner;

/// <summary>
/// Makes a standalone SVG document readable by the HTML parser. A browser shows such a document with its root element at the corner of
/// the viewport: there is no body around it and no body margin (SVG 2 section 8.2, the outermost svg element).
/// </summary>
public static class SvgSource
{
    private const string Page = "<!DOCTYPE html><style>:where(html,body){margin:0;height:100%}:where(body>svg){display:block}</style>";

    /// <summary>True when the file name is an SVG document by extension.</summary>
    public static bool IsSvg(string path) => path.EndsWith(".svg", System.StringComparison.OrdinalIgnoreCase);

    /// <summary>Puts the document into a page without margins; the XML declaration and doctype are dropped.</summary>
    public static string ToHtml(string svg)
    {
        int root = svg.IndexOf("<svg", System.StringComparison.Ordinal);
        return Page + (root > 0 ? svg[root..] : svg);
    }
}
