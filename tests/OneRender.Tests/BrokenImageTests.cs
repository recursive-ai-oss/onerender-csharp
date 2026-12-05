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
}
