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
    public void AnUntilFoundBlockIsSizedAsEmpty()
    {
        // HTML rendering: hidden=until-found is content-visibility: hidden, so the element is sized as if it had no contents (Containment 2 section 4).
        ElementBox[] boxes = Lay("<div id=a>a</div><div hidden='until-found'>f</div><div>z</div>");
        Assert.Equal(0, Find(boxes, "div", 1).Height, 3);
    }

    [Fact]
    public void AHiddenRootSvgHasNoSize()
    {
        ElementBox[] boxes = Lay("<svg viewBox='0 0 200 200' style='content-visibility:hidden'><text x='5' y='16'>Hi</text></svg>");
        ElementBox svg = Find(boxes, "svg");
        Assert.Equal(0, svg.Width, 3);
        Assert.Equal(0, svg.Height, 3);
    }

    [Fact]
    public void TheContentsOfAHiddenBlockStayLaidOutWhileTheBlockIsEmptySized()
    {
        // Containment 2 section 3.2: the block is sized as if empty, yet geometry of what it holds can still be read.
        ElementBox[] boxes = Lay("<div id=o style='content-visibility:hidden;width:100px'><div id=i style='margin:25px;width:50px;height:50px'></div></div><div id=n>z</div>");
        Assert.Equal(0, Find(boxes, "div", 0).Height, 3);
        ElementBox inner = Find(boxes, "div", 1);
        Assert.Equal(50, inner.Width, 3);
        Assert.Equal(50, inner.Height, 3);
        Assert.Equal(25, inner.Y, 3);
        Assert.Equal(0, Find(boxes, "div", 2).Y, 3);
    }

    [Fact]
    public void TheContentsOfAHiddenBlockAreNotPainted()
    {
        RgbaImage img = HtmlRender.ToImage(
            "<!DOCTYPE html><body style='margin:0'><div style='content-visibility:hidden;contain-intrinsic-size:40px 40px'><div style='width:40px;height:40px;background:#000;visibility:visible'>x</div></div></body>",
            new HtmlRenderOptions { Width = 60, Height = 60 });
        for (int i = 0; i < img.Pixels.Length; i += 4)
        {
            Assert.True(img.Pixels[i] > 200);
        }
    }

    [Fact]
    public void AQueryContainerSitsBesideAFloatThatLeavesRoomForIt()
    {
        // Containment 3 section 3.1: a container is an independent formatting context, so it is placed beside the float, not under it.
        ElementBox[] boxes = Lay("<div style='width:50px;height:50px'><div style='float:left;width:25px;height:50px'></div><div style='width:25px;height:50px;container-type:inline-size'></div></div>");
        Assert.Equal(25, Find(boxes, "div", 2).X, 3);
    }

    [Theory]
    [InlineData("Fail")]
    [InlineData("<span>Fail</span>")]
    [InlineData("<div>Fail</div>")]
    [InlineData("<div style='position:absolute;top:0;left:0;width:30px;height:30px;background:#000'></div>")]
    [InlineData("<div style='position:fixed;top:0;left:0;width:30px;height:30px;background:#000'></div>")]
    public void NothingInsideAHiddenBlockIsPainted(string inside)
    {
        RgbaImage img = HtmlRender.ToImage(
            "<!DOCTYPE html><body style='margin:0;font:40px sans-serif'><div style='content-visibility:hidden;width:100px;height:100px'>" + inside + "</div></body>",
            new HtmlRenderOptions { Width = 120, Height = 120 });
        for (int i = 0; i < img.Pixels.Length; i += 4)
        {
            Assert.True(img.Pixels[i] > 200);
        }
    }

    [Fact]
    public void AFlowRootWhoseHeightComesFromItsContentKeepsOffFloatsLowerDown()
    {
        // CSS2 section 9.5: the 170 px tall box would overlap the left float 100 px down, so it goes below the floats that block it.
        ElementBox[] boxes = Lay("<div style='width:400px'><div style='float:right;width:200px;height:100px'></div><div style='float:left;width:250px;height:100px'></div><div style='float:right;width:300px;height:100px'></div><div style='contain:inline-size;display:flow-root;width:fit-content'><div style='height:170px'></div></div></div>");
        Assert.Equal(200, Find(boxes, "div", 4).Y, 3);
    }

    [Fact]
    public void ACenteredTableBetweenFloatsIsCenteredInTheRoomLeft()
    {
        // CSS2 sections 9.5 and 17.4: the table's margin box stays clear of both floats, and align=center centres it in what remains.
        ElementBox[] boxes = Lay("<div style='width:800px'><div style='float:left;width:100px;height:100px'></div><div style='float:right;width:200px;height:100px'></div><table align=center style='width:300px'><tr><td>x</td></tr></table></div>");
        // Room is x 100 to 600, so a 300 px table sits at 200.
        Assert.Equal(200, Find(boxes, "table").X, 3);
    }
}
