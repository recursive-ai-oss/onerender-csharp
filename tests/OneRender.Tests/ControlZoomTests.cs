using OneRender.Layout;
using OneRender.Interaction;
using RecursiveAI.OneHtml;
using Xunit;

namespace OneRender.Tests;

/// <summary>CSS zoom on form controls (CSS Viewport 1 §4): a control's built-in sizes scale like the lengths an author writes (sizes read from Chrome 156).</summary>
public class ControlZoomTests
{
    private static Rect Box(string markup, string id, double zoom)
    {
        InteractivePage p = Ix.Page("<div style=\"zoom:" + zoom + "\">" + markup + "</div>", 600, 400);
        return p.Layout.GetBoundingClientRect(Ix.Id(p, id));
    }

    [Theory]
    [InlineData("<input id=c type=color>", 100, 54)]
    [InlineData("<input id=c type=checkbox>", 26, 26)]
    [InlineData("<input id=c type=radio>", 26, 26)]
    [InlineData("<input id=c type=range>", 258, 32)]
    public void ABuiltInSizeScalesWithZoom(string markup, double width, double height)
    {
        Rect r = Box(markup, "c", 2);
        Assert.InRange(r.Width, width - 0.5, width + 0.5);
        Assert.InRange(r.Height, height - 0.5, height + 0.5);
    }

    [Theory]
    [InlineData("<select id=c><option>one</option></select>")]
    [InlineData("<input id=c type=file>")]
    public void ADropDownAndAFileInputAreTwiceAsLargeAtZoomTwo(string markup)
    {
        Rect one = Box(markup, "c", 1);
        Rect two = Box(markup, "c", 2);
        Assert.InRange(two.Width, (2 * one.Width) - 2, (2 * one.Width) + 2);
        Assert.InRange(two.Height, (2 * one.Height) - 2, (2 * one.Height) + 2);
    }

    [Theory]
    [InlineData(OneRender.Forms.ControlPart.ColorSwatchWrapper)]
    [InlineData(OneRender.Forms.ControlPart.ColorSwatch)]
    public void AColorSwatchPartIsTwiceAsLargeAtZoomTwo(OneRender.Forms.ControlPart part)
    {
        Rect Part(double zoom)
        {
            InteractivePage p = Ix.Page("<div style=\"zoom:" + zoom + "\"><input id=c type=color value=#336699></div>", 300, 200);
            Assert.True(p.Layout.TryGetControlPartRect(Ix.Id(p, "c"), part, out Rect r));
            return r;
        }

        Rect one = Part(1);
        Rect two = Part(2);
        Assert.InRange(two.Width, (2 * one.Width) - 0.5, (2 * one.Width) + 0.5);
        Assert.InRange(two.Height, (2 * one.Height) - 0.5, (2 * one.Height) + 0.5);
    }
}
