using OneRender.Image;
using OneRender.Interaction;
using OneRender.Layout;
using OneRender.Painting;
using OneRender.TestSupport;
using Xunit;

namespace OneRender.Tests;

/// <summary>CSS Containment 2 section 3.1: size containment sizes a box as if it had no content, but fixed grid tracks still count.</summary>
public class ContainSizingTests
{
    private static ElementBox[] Lay(string body, ScrollbarMode bars = ScrollbarMode.Hidden) =>
        [.. GeometryProbe.LayOut(
            "<!DOCTYPE html><html><head><style>body{margin:0;font:16px/20px Arial,sans-serif}</style></head><body>" + body + "</body></html>",
            null, null, 800, 600, OneRender.Image.FontProviders.CreateDefault(), bars, null, default)];

    private static ElementBox Find(ElementBox[] boxes, string tag, int nth = 0)
    {
        foreach (ElementBox b in boxes)
        {
            if (b.Tag == tag && nth-- == 0)
            {
                return b;
            }
        }

        throw new InvalidOperationException("no " + tag);
    }

    [Fact]
    public void AContainedGridIsAsLargeAsItsFixedTracksAndGaps()
    {
        ElementBox[] boxes = Lay("<div style='position:absolute;contain:size;display:grid;gap:20px;grid-template-columns:auto 80px;grid-template-rows:40px 40px;font-size:800px'>&nbsp;</div>");
        ElementBox grid = Find(boxes, "div");
        Assert.Equal(100, grid.Width, 3);
        Assert.Equal(100, grid.Height, 3);
    }

    [Fact]
    public void AContainedSelectIsAsWideAsAnEmptyOne()
    {
        ElementBox[] boxes = Lay("<select style='contain:size'><option>a very long option text that would widen the box</option></select><br><select></select>");
        Assert.Equal(Find(boxes, "select", 1).Width, Find(boxes, "select", 0).Width, 3);
    }

    [Fact]
    public void AContainedScrollContainerKeepsItsScrollbarRoom()
    {
        // The scrollbars sit inside the box, so an empty-sized one is as large as the bars (the content overflows into them).
        ElementBox[] boxes = Lay("<div style='float:left;contain:size;overflow:scroll'><div style='width:100px;height:100px'>x</div></div>", ScrollbarMode.Classic);
        ElementBox box = Find(boxes, "div");
        Assert.True(box.Width > 0 && box.Width < 100);
        Assert.True(box.Height > 0 && box.Height < 100);
    }

    [Theory]
    [InlineData("hidden", false)]
    [InlineData("visible", true)]
    public void ContentVisibilityHiddenSkipsTheContentsOfARootSvg(string value, bool drawn)
    {
        HtmlPage page = HtmlPage.Create(
            "<!DOCTYPE html><body><svg width='20' height='20' viewBox='0 0 20 20' style='content-visibility:" + value + "'><rect width='20' height='20'/></svg></body>",
            new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 100, ViewportHeight = 100 });
        var retained = new RetainedDisplayList();
        new Painter().Paint(page.Fragments, retained, new PaintOptions(100, 100) { Scroll = page.Scroll });
        bool any = false;
        for (int i = 0; i < retained.Current.Count; i++)
        {
            any |= retained.Current[i].Kind == ItemKind.SvgImage;
        }

        Assert.Equal(drawn, any);
    }

    [Fact]
    public void TextInInlineSvgIsDrawnWithTheDefaultFonts()
    {
        RgbaImage img = HtmlRender.ToImage(
            "<!DOCTYPE html><body style='margin:0'><svg width='100' height='40' xmlns='http://www.w3.org/2000/svg'><text x='2' y='30' font-family='sans-serif' font-size='30' fill='black'>Hi</text></svg></body>",
            new HtmlRenderOptions { Width = 100, Height = 40 });
        bool inked = false;
        for (int i = 0; i < img.Pixels.Length; i += 4)
        {
            inked |= img.Pixels[i] < 128;
        }

        Assert.True(inked);
    }

    [Fact]
    public void AnUntilFoundBlockKeepsTheHeightItsTextGives()
    {
        // HTML rendering: hidden=until-found skips painting its contents but the element keeps its own size.
        ElementBox[] boxes = Lay("<div id=a>a</div><div hidden='until-found'>f</div><div>z</div>");
        Assert.Equal(20, Find(boxes, "div", 1).Height, 3);
    }

    [Fact]
    public void AHiddenRootSvgHasNoSize()
    {
        ElementBox[] boxes = Lay("<svg viewBox='0 0 200 200' style='content-visibility:hidden'><text x='5' y='16'>Hi</text></svg>");
        ElementBox svg = Find(boxes, "svg");
        Assert.Equal(0, svg.Width, 3);
        Assert.Equal(0, svg.Height, 3);
    }
}
