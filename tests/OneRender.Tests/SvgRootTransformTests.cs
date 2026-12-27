using OneRender.Image;
using OneRender.Interaction;
using OneRender.Painting;
using OneRender.Pdf;
using OneRender.TestSupport;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// A transform on an outermost <c>svg</c> moves its box, once (CSS Transforms 1); the drawing inside is not transformed again. The expected
/// rectangles are those Chrome draws.
/// </summary>
public class SvgRootTransformTests
{
    private const string Head = "<!DOCTYPE html><style>body{margin:0;background:#fff}svg{display:block;margin:40px 0 0 50px}";

    private static string Page(string css, string attributes, string inner = "<rect width=20 height=10></rect>") =>
        Head + css + "</style><svg width=60 height=40 " + attributes + ">" + inner + "</svg>";

    // The box around the black pixels: left, top, width, height.
    private static (int, int, int, int) Black(RgbaImage img)
    {
        int left = int.MaxValue, top = int.MaxValue, right = -1, bottom = -1;
        for (int y = 0; y < img.Height; y++)
        {
            for (int x = 0; x < img.Width; x++)
            {
                if (img.Pixels[((y * img.Width) + x) * 4] < 128)
                {
                    (left, top, right, bottom) = (Math.Min(left, x), Math.Min(top, y), Math.Max(right, x), Math.Max(bottom, y));
                }
            }
        }

        return (left, top, right - left + 1, bottom - top + 1);
    }

    [Theory]
    [InlineData("", "style='transform:scale(2);transform-origin:0 0'", 50, 40, 40, 20)]
    [InlineData("svg{transform:scale(2);transform-origin:0 0}", "", 50, 40, 40, 20)]
    [InlineData("", "style='transform:rotate(90deg)'", 90, 30, 10, 20)]
    [InlineData("svg{transform:scale(1.5)}", "style='transform-origin:100% 100%'", 20, 20, 30, 15)]
    [InlineData("", "transform='scale(2)'", 20, 20, 40, 20)]
    [InlineData("svg{transform:translate(30px,0)}", "transform='scale(2)'", 80, 40, 20, 10)]
    [InlineData("svg{transform:translate(10px,10px)!important}", "style='transform:scale(3)'", 60, 50, 20, 10)]
    [InlineData("", "viewBox='0 0 30 20' style='transform:translate(20px,10px)'", 70, 50, 40, 20)]
    public void TheTransformIsAppliedOnce(string css, string attributes, int x, int y, int width, int height) =>
        Assert.Equal((x, y, width, height), Black(HtmlRender.ToImage(Page(css, attributes), new HtmlRenderOptions { Width = 200, Height = 150 })));

    [Fact]
    public void ATransformOnAnElementInsideStays() =>
        Assert.Equal((50, 40, 40, 20), Black(HtmlRender.ToImage(Page("", "", "<rect width=20 height=10 style='transform:scale(2)'></rect>"), new HtmlRenderOptions { Width = 200, Height = 150 })));

    // Half way through, the animation has translate(20px, 10px) scale(1.5), whatever the style attribute says.
    private static string Animated => Page(
        "@keyframes k{from{transform:none}to{transform:translate(40px,20px) scale(2)}}svg{animation:k 10s -5s linear paused;transform-origin:0 0}",
        "style='transform:scale(3)'");

    [Fact]
    public void AnAnimatedTransformIsAppliedOnce() =>
        Assert.Equal((70, 50, 30, 15), Black(HtmlRender.ToImage(Animated, new HtmlRenderOptions { Width = 200, Height = 150, AnimationTime = 0 })));

    [Fact]
    public void ALivePageAppliesAnAnimatedTransformOnce()
    {
        InteractivePage page = InteractivePage.Create(Animated,
            new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 200, ViewportHeight = 150, Scrollbars = OneRender.Layout.ScrollbarMode.Hidden });
        page.Advance(0);
        var painter = new Painter();
        var list = new RetainedDisplayList();
        var options = new PaintOptions(200, 150) { Fonts = FontProviders.CreateDefault(), Scroll = page.Page.Scroll };
        page.Repaint(painter, list, in options);
        Assert.Equal((70, 50, 30, 15), Black(DisplayListRasterizer.Render(list.Current, 200, 150, new RasterOptions())));
    }

    // A style sheet's transform never reached the drawing, so the same page written with a style attribute must come out as the same file.
    [Fact]
    public void ThePdfHasItOnce() =>
        Assert.Equal(
            HtmlPdf.ToPdf(Page("svg{transform:scale(2);transform-origin:0 0}", "")).Length,
            HtmlPdf.ToPdf(Page("", "style='transform:scale(2);transform-origin:0 0'")).Length);
}
