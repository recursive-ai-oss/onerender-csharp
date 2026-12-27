using OneRender.Image;
using OneRender.Interaction;
using OneRender.Painting;
using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace OneRender.Tests;

/// <summary>Style changes that make a box again, flex baselines and a document that is an svg element.</summary>
public class DynamicRegressionTests
{
    private static InteractivePage Open(MutableDocument document, ImageStore? store = null) =>
        InteractivePage.Create(document, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 300, ViewportHeight = 200, Images = store, Replaced = store });

    [Theory]
    [InlineData("none", "from-image", 8, 16)]
    [InlineData("from-image", "none", 16, 8)]
    public void AChangeOfImageOrientationGivesThePictureItsOtherSize(string before, string after, int width, int height)
    {
        // Orientation 6 turns the 16 by 8 file a quarter (CSS Images 3 section 5.2).
        byte[] file = PositionAndImageFixTests.Jpeg(8, 6);
        InteractivePage page = Open(MutableDocument.Parse("<!DOCTYPE html><img id=i src=a.jpg style='image-orientation:" + before + "'>"), new ImageStore(_ => file));
        var img = page.MutableDocument!.GetElementById("i");
        var first = page.GetBoundingClientRect(img);
        Assert.Equal((height, width), (first.Width, first.Height));
        img.SetAttribute("style", "image-orientation:" + after);
        page.Flush();
        var box = page.GetBoundingClientRect(img);
        Assert.Equal((width, height), (box.Width, box.Height));
    }

    [Fact]
    public void AFlexItemWithAnAutoCrossMarginSharesNoBaseline()
    {
        // Flexbox 1 section 8.3: align-self has no effect beside an auto margin, so the container takes its first item's baseline.
        InteractivePage page = Open(MutableDocument.Parse(
            "<!DOCTYPE html><body style='margin:0'><div id=c style='display:inline-flex;height:80px'><div id=a>a</div><div style='align-self:baseline;margin-top:auto'>b</div></div><span id=t style='display:inline-block'>t</span>"));
        var first = page.GetBoundingClientRect(page.MutableDocument!.GetElementById("a"));
        var text = page.GetBoundingClientRect(page.MutableDocument!.GetElementById("t"));
        Assert.Equal(first.Y, text.Y);
    }

    [Fact]
    public void AnSvgDocumentDrawsInsideItsOwnViewport()
    {
        InteractivePage page = Open(MutableDocument.ParseXml("<svg xmlns='http://www.w3.org/2000/svg' width='100' height='100'><rect x='40' y='50' width='20' height='100'/></svg>", "image/svg+xml"));
        var list = new RetainedDisplayList();
        page.Repaint(new Painter(), list, new PaintOptions(300, 200));
        RgbaImage img = DisplayListRasterizer.Render(list.Current, 300, 200, new RasterOptions());
        Assert.Equal(0, img.Pixels[((80 * 300) + 50) * 4]);
        Assert.Equal(255, img.Pixels[((120 * 300) + 50) * 4]);
    }
}
