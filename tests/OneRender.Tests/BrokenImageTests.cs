using OneRender.Image;
using OneRender.Interaction;
using OneRender.Painting;
using OneRender.TestSupport;
using Xunit;

namespace OneRender.Tests;

/// <summary>HTML rendering section 15.4.1: an image that did not load draws a frame and an icon, or the icon and its alt text (sizes measured on Chrome 156).</summary>
public class BrokenImageTests
{
    private static Layout.Rect Box(string img)
    {
        InteractivePage p = Ix.Page("<div style='margin:0;font:16px Arial'>" + img.Replace("<img", "<img id=i", StringComparison.Ordinal) + "</div>", 600, 200);
        return p.Layout.GetBoundingClientRect(Ix.Id(p, "i"));
    }

    private static byte[] Pixels(string img)
    {
        InteractivePage p = Ix.Page("<div style='margin:0;font:16px Arial'>" + img + "</div>", 100, 60);
        var list = new DisplayList();
        p.Page.Paint(list);
        return DisplayListRasterizer.Render(list, 100, 60).Pixels;
    }

    [Theory]
    [InlineData("<img src=missing.png>", 16, 16)]
    [InlineData("<img src=missing.png alt=''>", 0, 0)]
    [InlineData("<img src=missing.png width=100 height=40>", 100, 40)]
    [InlineData("<img src=missing.png width=100 height=40 alt=''>", 100, 40)]
    [InlineData("<img width=30 height=30>", 30, 30)]
    [InlineData("<img srcset='a.png 1x, b.png 2x'>", 16, 16)]
    public void TheBoxIsTheIconsOrTheGivenSize(string img, double width, double height)
    {
        Layout.Rect r = Box(img);
        Assert.Equal(width, r.Width, 0.5);
        Assert.Equal(height, r.Height, 0.5);
    }

    [Fact]
    public void AltTextTakesTheIconsRoomAndIgnoresTheGivenSize()
    {
        Layout.Rect plain = Box("<img src=missing.png alt='Ab'>");
        Layout.Rect sized = Box("<img src=missing.png alt='Ab' width=100 height=100>");
        Assert.Equal(plain.Width, sized.Width, 0.01);
        Assert.Equal(18, plain.Height, 0.5);
        Assert.True(plain.Width > 16 + 10);
    }

    [Theory]
    [InlineData("<img src=missing.png>")]
    [InlineData("<img src=missing.png alt='Ab'>")]
    [InlineData("<img src=missing.png width=24 height=24>")]
    public void TheIconIsDrawn(string img) => Assert.False(Pixels(img).AsSpan().SequenceEqual(Pixels("<span></span>")));

    [Theory]
    [InlineData("<img src=missing.png width=17 height=17>")]
    [InlineData("<img src=missing.png width=40 height=10>")]
    [InlineData("<img width=30 height=30>")]
    [InlineData("<img src=missing.png alt=''>")]
    public void SmallBoxesAndImagesWithoutASourceDrawNothing(string img)
    {
        byte[] blank = Pixels("<span></span>");
        Assert.True(Pixels(img).AsSpan().SequenceEqual(blank));
    }

    // Sizes measured on Chrome 149, standards mode, in a 400 px wide block.
    [Theory]
    [InlineData("<img alt=hi width=800 height=800 style='display:block;max-width:100%;height:auto'>", 400, 400)]
    [InlineData("<img alt=hi width=200 height=50 style='display:block;width:100%;height:auto'>", 400, 100)]
    [InlineData("<img alt=hi width=143 height=90 style='display:inline-block'>", 143, 90)]
    [InlineData("<img alt=hi width=143 height=90 style='display:block;width:auto;height:auto'>", 400, 251.7)]
    [InlineData("<img alt=hi width=200 height=100 style='float:left;width:100px;height:auto'>", 100, 50)]
    [InlineData("<img alt=hi width=200 height=100 style='display:block;width:100px;height:auto;padding:5px;border:2px solid'>", 114, 64)]
    public void ABlockOrInlineBlockImageWithAltTextKeepsTheRatioOfItsSizeAttributes(string img, double width, double height)
    {
        InteractivePage p = Ix.Page("<!doctype html><body style='margin:0;font:12px/20px Arial'><div style='width:400px'>" + img.Replace("<img", "<img id=i src=missing.png", StringComparison.Ordinal) + "</div>", 600, 600);
        Layout.Rect r = p.Layout.GetBoundingClientRect(Ix.Id(p, "i"));
        Assert.Equal(width, r.Width, 0.5);
        Assert.Equal(height, r.Height, 0.5);
    }

    [Fact]
    public void AFlexOrGridItemKeepsTheRatioAlsoWhenItsContainerChangesLater()
    {
        const string Html = "<!doctype html><body style='margin:0;font:12px/20px Arial'><div id=p style='width:400px'>"
            + "<img id=i src=missing.png alt=hi width=200 height=100 style='width:100px;height:auto'></div>";
        InteractivePage p = Ix.Page(Html, 600, 600);
        Layout.Rect Image() => p.Layout.GetBoundingClientRect(Ix.Id(p, "i"));
        double inline = Image().Height;
        Assert.Equal(20, inline, 0.5);
        foreach (string display in new[] { "flex;align-items:flex-start", "grid;justify-items:start" })
        {
            p.SetAttribute(p.Page.Document.GetElementById("p"), "style", "width:400px;display:" + display);
            Assert.Equal(100, Image().Width, 0.5);
            Assert.Equal(50, Image().Height, 0.5);
            p.SetAttribute(p.Page.Document.GetElementById("p"), "style", "width:400px");
            Assert.Equal(inline, Image().Height, 0.01);
        }
    }

    [Theory]
    [InlineData("<img alt='' style='display:block;width:100%'>", 400, 0)]
    [InlineData("<img width=100>", 16, 16)]
    [InlineData("<img alt='' style='display:block;height:50px'>", 400, 50)]
    [InlineData("<img alt='' style='display:inline-block;width:100px'>", 100, 0)]
    [InlineData("<img style='display:block;width:100px'>", 100, 16)]
    [InlineData("<img style='display:block;max-width:100%'>", 400, 16)]
    [InlineData("<img alt=hi style='display:block;max-height:5px'>", 400, 5)]
    [InlineData("<img alt='some alt' style='min-height:90px'>", -1, 90)]
    [InlineData("<img alt='some alt' style='max-width:40px'>", 40, -1)]
    [InlineData("<img alt='some alt' style='width:200px;min-width:100px'>", 100, -1)]
    [InlineData("<img alt='some alt' style='aspect-ratio:2;width:100%'>", -1, 20)]
    public void SizesThatApplyToAnImageThatFailedToLoad(string img, double width, double height)
    {
        InteractivePage p = Ix.Page("<!doctype html><body style='margin:0;font:12px/20px Arial'><div style='width:400px'>" + img.Replace("<img", "<img id=i src=missing.png", StringComparison.Ordinal) + "</div>", 600, 600);
        Layout.Rect r = p.Layout.GetBoundingClientRect(Ix.Id(p, "i"));
        if (width >= 0)
        {
            Assert.Equal(width, r.Width, 0.5);
        }

        if (height >= 0)
        {
            Assert.Equal(height, r.Height, 0.5);
        }
    }

    [Theory]
    [InlineData("alt=''")]
    [InlineData("alt='Ab'")]
    [InlineData("")]
    public void AnImageThatStopsBeingABlockIsAsInAFreshPage(string alt)
    {
        static string Html(string alt, string style) => "<!doctype html><body style='margin:0;font:12px/20px Arial'><div id=p style='width:400px'><img id=i src=missing.png "
            + alt + " style='" + style + "'><span id=s>x</span></div>";

        static string Describe(InteractivePage p) => p.Layout.GetBoundingClientRect(Ix.Id(p, "i")) + " " + p.Layout.GetBoundingClientRect(Ix.Id(p, "s"));

        InteractivePage edited = Ix.Page(Html(alt, "width:100px"), 600, 600);
        foreach (string style in new[] { "display:block;width:100px", "width:100px", "display:inline-block;height:30px", "display:none", "display:block;height:30px", "width:100px" })
        {
            edited.SetAttribute(edited.Page.Document.GetElementById("i"), "style", style);
            Assert.Equal(Describe(Ix.Page(Html(alt, style), 600, 600)), Describe(edited));
        }
    }
}
