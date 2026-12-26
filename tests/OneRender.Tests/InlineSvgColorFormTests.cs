using System;
using System.Collections.Generic;
using System.Text;
using System.Threading;
using OneRender.Image;
using OneRender.Interaction;
using OneRender.Painting;
using OneRender.Tree;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// Every colour form of CSS Color 4 and 5 paints an inline svg as it paints a box, whichever way it is set: the shape in a cell
/// has the pixel of a <c>div</c> with the same background.
/// </summary>
public class InlineSvgColorFormTests
{
    private static readonly string[] Forms =
    [
        "#baac9a", "rgb(186 172 154)", "hsl(34 19% 67%)", "hwb(34 60% 27%)", "lab(71 2 11)", "lch(71 11 80)", "oklab(0.75 0 0.03)",
        "oklch(0.75 0.03 75)", "color(srgb 0.73 0.67 0.6)", "color(srgb-linear 0.49 0.41 0.32)", "color(display-p3 0.7306 0.6758 0.6028)",
        "color(a98-rgb 0.7 0.67 0.6)", "color(prophoto-rgb 0.65 0.6 0.52)", "color(rec2020 0.69 0.65 0.57)", "color(xyz 0.4 0.42 0.37)",
        "color(xyz-d50 0.4 0.42 0.28)", "color-mix(in oklab, #baac9a 60%, #246)", "light-dark(#baac9a, #121212)",
        "light-dark(rgb(186,172,154), var(--none, #121212))", "rgb(from #baac9a b g r)", "oklch(from #baac9a l c h)", "rebeccapurple",
        "Highlight", "contrast-color(#246)", "color(display-p3 1 0 0)", "oklch(0.75 0.03 75 / 0.5)",
    ];

    private const string Stops = "<linearGradient id='g{0}'><stop offset='0' {1}/><stop offset='1' {1}/></linearGradient>";

    // {0} is the cell, {1} the declaration or attribute under test.
    private static readonly (string Name, string Property, string Shape)[] Targets =
    [
        ("fill", "fill", "<rect class='t' width='20' height='20' {1}/>"),
        ("stroke", "stroke", "<path class='t' d='M0 10h20' stroke-width='20' {1}/>"),
        ("stop-color", "stop-color", "<linearGradient id='g{0}'><stop class='t' offset='0' {1}/><stop class='t' offset='1' {1}/></linearGradient><rect width='20' height='20' fill='url(#g{0})'/>"),
        ("current-color", "color", "<g class='t' {1}><rect width='20' height='20' fill='currentColor'/></g>"),
        ("fallback", "fill", "<rect class='t' width='20' height='20' {1}/>"),
        ("flood-color", "flood-color", "<filter id='f{0}' x='0' y='0' width='100%' height='100%'><feFlood class='t' {1}/></filter><rect width='20' height='20' filter='url(#f{0})'/>"),
        ("lighting-color", "lighting-color", "<filter id='l{0}' x='0' y='0' width='100%' height='100%' color-interpolation-filters='sRGB'><feDiffuseLighting class='t' {1}><feDistantLight elevation='90'/></feDiffuseLighting></filter><rect width='20' height='20' filter='url(#l{0})'/>"),
    ];

    public static TheoryData<string, string> Cases()
    {
        var data = new TheoryData<string, string>();
        foreach ((string name, _, _) in Targets)
        {
            foreach (string way in new[] { "style", "style-twice", "rule", "attribute", "var" })
            {
                data.Add(name, way);
            }
        }

        return data;
    }

    private const int Columns = 13;

    private static (string Head, string Body) Page(string target, string way, string[] forms)
    {
        (_, string property, string shape) = Array.Find(Targets, t => t.Name == target);
        var head = new StringBuilder("body{margin:0;display:flex;flex-wrap:wrap;width:260px}svg,div{width:20px;height:20px;display:block}");
        var svgs = new StringBuilder();
        var boxes = new StringBuilder();
        for (int i = 0; i < forms.Length; i++)
        {
            string value = target == "fallback" ? "url(#none) " + forms[i] : forms[i];
            string set = way switch
            {
                "style" => "style='" + property + ":" + value + "'",
                "style-twice" => "style='" + property + ":#000;" + property + ":" + value + "'",
                "attribute" => property + "='" + value + "'",
                "var" => "style='--c:" + forms[i] + ";" + property + ":" + (target == "fallback" ? "url(#none) " : string.Empty) + "var(--c)'",
                _ => string.Empty,
            };
            if (way == "rule")
            {
                head.Append("#s").Append(i).Append(" .t{").Append(property).Append(':').Append(value).Append('}');
            }

            svgs.Append("<svg id='s").Append(i).Append("'>").Append(string.Format(System.Globalization.CultureInfo.InvariantCulture, shape, i, set)).Append("</svg>");
            boxes.Append("<div style='background:").Append(forms[i]).Append("'></div>");
        }

        return (head.ToString(), svgs.ToString() + boxes);
    }

    private static string Differences(RgbaImage image, string[] forms)
    {
        var wrong = new StringBuilder();
        for (int i = 0; i < forms.Length; i++)
        {
            (int svg, int box) = (Cell(i), Cell(forms.Length + i));
            for (int c = 0; c < 3; c++)
            {
                if (Math.Abs(image.Pixels[svg + c] - image.Pixels[box + c]) > 2)
                {
                    wrong.Append('\n').Append(forms[i]).Append(": svg ").Append(image.Pixels[svg]).Append(',').Append(image.Pixels[svg + 1]).Append(',').Append(image.Pixels[svg + 2])
                        .Append(" box ").Append(image.Pixels[box]).Append(',').Append(image.Pixels[box + 1]).Append(',').Append(image.Pixels[box + 2]);
                    break;
                }
            }
        }

        return wrong.ToString();

        int Cell(int i) => (((((i / Columns) * 20) + 10) * image.Width) + ((i % Columns) * 20) + 10) * 4;
    }

    private static int Height => ((2 * Forms.Length / Columns) + 1) * 20;

    [Theory]
    [MemberData(nameof(Cases))]
    public void AShapeHasTheColourOfABox(string target, string way)
    {
        // Filter Effects 1: only the red, green and blue of lighting-color light the surface, so a translucent form has no box to match.
        string[] forms = target == "lighting-color" ? Array.FindAll(Forms, f => f != "Highlight" && !f.Contains('/', StringComparison.Ordinal)) : Forms;
        (string head, string body) = Page(target, way, forms);
        RgbaImage image = HtmlRender.ToImage("<!DOCTYPE html><style>" + head + "</style><body>" + body, new HtmlRenderOptions { Width = 260, Height = Height });
        string wrong = Differences(image, forms);
        Assert.True(wrong.Length == 0, wrong);
    }

    [Theory]
    [InlineData("fill", "style")]
    [InlineData("fill", "attribute")]
    [InlineData("stroke", "style")]
    [InlineData("stroke", "attribute")]
    [InlineData("stop-color", "style")]
    [InlineData("current-color", "style")]
    [InlineData("flood-color", "style")]
    public void AColourSetByAScriptIsPainted(string target, string way)
    {
        var before = new string[Forms.Length];
        Array.Fill(before, "#000");
        (string head, string body) = Page(target, way, before);
        for (int i = 0; i < Forms.Length; i++)
        {
            body = ReplaceAt(body, "<div style='background:#000'>", "<div style='background:" + Forms[i] + "'>");
        }

        MutableDocument document = MutableDocument.Parse("<!DOCTYPE html><style>" + head + "</style><body>" + body);
        InteractivePage page = InteractivePage.Create(document, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 260, ViewportHeight = Height });
        Paint(page);
        (_, string property, _) = Array.Find(Targets, t => t.Name == target);
        int cell = 0;
        Visit(document.Root);
        page.Flush();
        string wrong = Differences(Paint(page), Forms);
        Assert.True(wrong.Length == 0, wrong);

        void Visit(MutableNode node)
        {
            for (MutableNode n = node.FirstChild; !n.IsNull; n = n.NextSibling)
            {
                if (n.Kind != NodeKind.Element)
                {
                    continue;
                }

                if (n.LocalName == "svg")
                {
                    string value = Forms[cell++];
                    Set(n, value);
                }
                else
                {
                    Visit(n);
                }
            }
        }

        void Set(MutableNode node, string value)
        {
            for (MutableNode n = node.FirstChild; !n.IsNull; n = n.NextSibling)
            {
                if (n.Kind == NodeKind.Element)
                {
                    if (n.GetAttribute("class") == "t")
                    {
                        n.SetAttribute(way == "style" ? "style" : property, way == "style" ? property + ":" + value : value);
                    }

                    Set(n, value);
                }
            }
        }

        RgbaImage Paint(InteractivePage p)
        {
            var list = new DisplayList();
            p.Page.Paint(list, null, CancellationToken.None);
            return DisplayListRasterizer.Render(list, 260, Height, new RasterOptions { Background = PaintColor.White }, CancellationToken.None);
        }
    }

    // Replaces the first box still black.
    private static string ReplaceAt(string text, string from, string to)
    {
        int at = text.IndexOf(from, StringComparison.Ordinal);
        return string.Concat(text.AsSpan(0, at), to, text.AsSpan(at + from.Length));
    }
}
