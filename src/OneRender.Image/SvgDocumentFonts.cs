using System.IO;
using System.Text;
using System.Xml;
using OneRender.Style;
using OneRender.Text;
using RecursiveAI.OneHtml.Css;

namespace OneRender.Image;

/// <summary>
/// The fonts an SVG image brings with it. An image may load nothing from outside (SVG 2, secure static mode), so only <c>@font-face</c>
/// sources written as <c>data:</c> addresses in the document's own style sheets count.
/// </summary>
internal static class SvgDocumentFonts
{
    private const int MaxFaces = 16;
    private const int MaxFontBytes = 2 * 1024 * 1024;

    internal readonly record struct Face(string Family, byte[] Data, int Weight, bool Italic);

    public static List<Face> Read(string markup)
    {
        var faces = new List<Face>();
        if (!markup.Contains("@font-face", StringComparison.Ordinal) || !markup.Contains("data:", StringComparison.Ordinal))
        {
            return faces;
        }

        try
        {
            var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 4 * 1024 * 1024 };
            using var reader = XmlReader.Create(new StringReader(markup), settings);
            var css = new StringBuilder();
            bool inStyle = false;
            while (faces.Count < MaxFaces && reader.Read())
            {
                if (reader.NodeType == XmlNodeType.Element && reader.LocalName == "style")
                {
                    inStyle = !reader.IsEmptyElement;
                    css.Clear();
                }
                else if (inStyle && reader.NodeType is XmlNodeType.Text or XmlNodeType.CDATA or XmlNodeType.Whitespace or XmlNodeType.SignificantWhitespace)
                {
                    css.Append(reader.Value);
                }
                else if (inStyle && reader.NodeType == XmlNodeType.EndElement && reader.LocalName == "style")
                {
                    inStyle = false;
                    Add(css.ToString(), faces);
                }
            }
        }
        catch (XmlException)
        {
            // A document that does not parse is not drawn either.
        }

        return faces;
    }

    private static void Add(string css, List<Face> faces)
    {
        foreach (CssNode node in Stylesheet.Parse(css).Rules)
        {
            if (faces.Count >= MaxFaces || node.Kind != CssNodeKind.AtRule || node.AtRuleKind != AtRuleKind.FontFace || FontFaceRule.FromNode(node) is not { } rule)
            {
                continue;
            }

            foreach (FontSource source in rule.Sources)
            {
                if (source.Kind == FontSourceKind.Url && source.Value.StartsWith("data:", StringComparison.OrdinalIgnoreCase)
                    && ResourceAddress.DecodeDataUrl(source.Value, MaxFontBytes) is { Length: > 0 } data)
                {
                    faces.Add(new Face(rule.Family, data, rule.WeightAuto ? 400 : (int)rule.WeightMin, rule.Style != FontStyleKind.Normal));
                    break;
                }
            }
        }
    }
}
