using OneRender.Image;
using OneRender.Interaction;
using OneRender.Painting;
using OneRender.TestSupport;
using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace OneRender.Tests;

/// <summary>CSS Shapes 1 §4: <c>rect()</c> and <c>xywh()</c> interpolate as the equivalent <c>inset()</c>.</summary>
public class ClipRectInterpolationTests
{
    private static byte[] Draw(string clip)
    {
        InteractivePage page = InteractivePage.Create(
            MutableDocument.Parse("<!DOCTYPE html><style>body{margin:0}@keyframes a{from{clip-path:rect(0px 100px 100% 0px)}to{clip-path:xywh(20px 20px 60px 60px)}}"
                + "div{width:100px;height:100px;background:green;" + clip + "}</style><div></div>"),
            new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 100, ViewportHeight = 100 }, new InteractionOptions { AnimationStartTime = 0 });
        var list = new DisplayList();
        new Painter().Paint(page.Page.Fragments, list, new PaintOptions(100, 100));
        return DisplayListRasterizer.Render(list, 100, 100, new RasterOptions { Background = PaintColor.White }).Pixels;
    }

    [Fact]
    public void HalfWayIsTheInsetHalfWay() => Assert.Equal(Draw("clip-path:inset(10px)"), Draw("animation:a 10s -5s linear paused"));
}
