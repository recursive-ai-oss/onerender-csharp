using System.Linq;
using System.IO;
using OneImage;
using OneRender.Image;
using OneRender.Interaction;
using OneRender.Style;
using OneRender.Text;
using RecursiveAI.OneHtml.Css;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// Variable fonts through the whole page: <c>@font-face</c> weight ranges, <c>font-optical-sizing</c> and <c>font-variation-settings</c>
/// change the advances and the drawn outlines of text (CSS Fonts 4 §2.2, §5, §7.1, §7.2).
/// </summary>
public class VariableFontPageTests
{
    private static readonly byte[] Sans = Tests.Text.TestFonts.Data("variable/schibsted-grotesk/schibsted-grotesk-latin-arrows-wght.woff2");
    private static readonly byte[] Serif = Tests.Text.TestFonts.Data("variable/newsreader/newsreader-latin-opsz-normal.woff2");

    private const string Faces =
        "@font-face{font-family:V;src:url(sans.woff2) format('woff2');font-weight:400 900}" +
        "@font-face{font-family:N;src:url(serif.woff2) format('woff2');font-weight:200 800}" +
        "@font-face{font-family:Fixed;src:url(sans.woff2) format('woff2');font-weight:400}";

    private static byte[]? Load(string address) =>
        address.EndsWith("sans.woff2", StringComparison.Ordinal) ? Sans : address.EndsWith("serif.woff2", StringComparison.Ordinal) ? Serif : null;

    private static string Html(string body, string css = "") =>
        "<!DOCTYPE html><html><head><style>" + Faces + "body{margin:0;font-size:30px}span{display:inline-block;white-space:nowrap}" + css + "</style></head><body>" + body + "</body></html>";

    private static InteractivePage Page(string body, string css = "") =>
        InteractivePage.Create(Html(body, css), new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 900, ViewportHeight = 300, BaseUrl = "http://host/", StylesheetBytes = Load, Scrollbars = OneRender.Layout.ScrollbarMode.Hidden });

    private static double Width(InteractivePage p, string id) => p.Layout.GetBoundingClientRect(Ix.Id(p, id)).Width;

    private static long Ink(string body, string css = "")
    {
        RgbaImage img = HtmlRender.ToImage(Html(body, css), new HtmlRenderOptions { Width = 900, Height = 80, BaseUrl = "http://host/", Resources = Load });
        long ink = 0;
        for (int i = 0; i < img.Pixels.Length; i += 4)
        {
            ink += 255 - img.Pixels[i + 1];
        }

        return ink;
    }

    [Fact]
    public void AWeightRangeGivesWiderTextAtHigherWeights()
    {
        InteractivePage p = Page("<span id=a style='font-family:V;font-weight:400'>Hamburgefonstiv</span><br><span id=b style='font-family:V;font-weight:700'>Hamburgefonstiv</span><br><span id=c style='font-family:V;font-weight:900'>Hamburgefonstiv</span>");
        double w400 = Width(p, "a"), w700 = Width(p, "b"), w900 = Width(p, "c");
        Assert.True(w700 > w400 + 1 && w900 > w700 + 1, w400 + " < " + w700 + " < " + w900);
    }

    [Fact]
    public void AWeightRangeDrawsHeavierOutlinesAtHigherWeights()
    {
        long light = Ink("<span style='font-family:V;font-weight:400'>Hamburgefonstiv</span>");
        long bold = Ink("<span style='font-family:V;font-weight:900'>Hamburgefonstiv</span>");
        Assert.True(bold > light * 1.25, "ink " + light + " vs " + bold);
    }

    [Fact]
    public void ANarrowRangeStopsAtItsEndAndTheRestIsFaked()
    {
        // font-weight: 400 only (no range, and not auto) cannot go heavier than 400: bold is synthesized from that instance, as for a static face.
        InteractivePage p = Page("<span id=a style='font-family:Fixed;font-weight:400'>Hamburgefonstiv</span><br><span id=b style='font-family:Fixed;font-weight:900'>Hamburgefonstiv</span>");
        InteractivePage q = Page("<span id=a style='font-family:V;font-weight:400'>Hamburgefonstiv</span><br><span id=b style='font-family:V;font-weight:900'>Hamburgefonstiv</span>");
        Assert.True(Width(q, "b") > Width(p, "b") + 5, "the range gives the real 900 advances, wider than 400 plus synthetic bold");
    }

    [Fact]
    public void OpticalSizeChangesTheAdvancesPerPixelUnlessNone()
    {
        InteractivePage p = Page(
            "<span id=s style='font-family:N;font-size:12px'>Hamburgefonstiv</span><br><span id=l style='font-family:N;font-size:48px'>Hamburgefonstiv</span><br>" +
            "<span id=ns style='font-family:N;font-size:12px;font-optical-sizing:none'>Hamburgefonstiv</span><br><span id=nl style='font-family:N;font-size:48px;font-optical-sizing:none'>Hamburgefonstiv</span>");
        Assert.True(Math.Abs((Width(p, "s") / 12) - (Width(p, "l") / 48)) > 0.05, "auto: the 12 px text is set on the small optical size");
        Assert.True(Math.Abs((Width(p, "ns") / 12) - (Width(p, "nl") / 48)) < 0.01, "none: the same instance scales with the size");
    }

    [Fact]
    public void VariationSettingsOverrideTheWeightProperty()
    {
        InteractivePage p = Page(
            "<span id=a style='font-family:V;font-weight:400;font-variation-settings:\"wght\" 900'>Hamburgefonstiv</span><br>" +
            "<span id=b style='font-family:V;font-weight:900'>Hamburgefonstiv</span><br>" +
            "<span id=c style='font-family:V;font-weight:400'>Hamburgefonstiv</span>");
        Assert.True(Math.Abs(Width(p, "b") - Width(p, "a")) < 0.01, Width(p, "a") + " " + Width(p, "b") + " " + Width(p, "c"));
        Assert.True(Width(p, "a") > Width(p, "c") + 1);
    }

    [Fact]
    public void AStaticFaceIgnoresVariationSettings()
    {
        InteractivePage p = Page(
            "<span id=a style='font-family:Liberation Sans'>Hamburgefonstiv</span><br>" +
            "<span id=b style='font-family:Liberation Sans;font-variation-settings:\"wght\" 900;font-optical-sizing:none'>Hamburgefonstiv</span>");
        Assert.Equal(Width(p, "a"), Width(p, "b"), 3);
    }

    [Theory]
    [InlineData("font-variation-settings", "normal", "normal")]
    [InlineData("font-variation-settings", "'wght' 700", "\"wght\" 700")]
    [InlineData("font-variation-settings", "\"wght\" 650.5, \"opsz\" 9", "\"wght\" 650.5, \"opsz\" 9")]
    [InlineData("font-optical-sizing", "none", "none")]
    [InlineData("font-optical-sizing", "AUTO", "auto")]
    public void TheValuesParseAndInherit(string property, string css, string expected)
    {
        var tree = new OneRender.Tree.StyledTree();
        tree.Styles.SetViewport(800, 600);
        var d = new StyleDeclaration();
        Assert.True(d.TrySet(property, css));
        OneRender.Tree.StyledNode root = tree.AddRoot("html", d);
        OneRender.Tree.StyledNode child = tree.AddElement(root, "div");
        ComputedValues v = child.Values;
        Assert.True(Properties.TryGet(property, out PropertyId id));
        Assert.Equal(expected, ComputedValueText.Get(id, in v));
    }

    [Theory]
    [InlineData("font-variation-settings", "wght 700")]
    [InlineData("font-variation-settings", "'wgh' 700")]
    [InlineData("font-variation-settings", "'wght'")]
    [InlineData("font-variation-settings", "'wght' 700,")]
    [InlineData("font-variation-settings", "'wght' bold")]
    [InlineData("font-variation-settings", "'wght' 700 'wdth' 80")]
    [InlineData("font-optical-sizing", "12px")]
    [InlineData("font-optical-sizing", "auto none")]
    public void InvalidValuesAreRejected(string property, string css)
    {
        Assert.True(Properties.TryGet(property, out PropertyId id));
        Assert.False(new StyleComputer().IsValid(id, CssTree.ParseComponentValueList(css).Values));
    }

    private static bool Valid(string css) => new StyleComputer().IsValid(PropertyId.FontVariationSettings, CssTree.ParseComponentValueList(css).Values);

    [Fact]
    public void TooManyVariationSettingsAreRejected()
    {
        string many = string.Join(", ", Enumerable.Range(0, 65).Select(i => "'a" + (i / 10) + (i % 10) + "x' 1"));
        Assert.False(Valid(many));
        Assert.True(Valid(string.Join(", ", Enumerable.Range(0, 64).Select(i => "'a" + (i / 10) + (i % 10) + "x' 1"))));
    }
}
