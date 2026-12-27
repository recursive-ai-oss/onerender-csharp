using OneRender.Image;
using OneRender.Interaction;
using OneRender.Painting;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace OneRender.Tests;

public class OutOfFlowPaintOrderTests
{
    private const string Cover = "<div class=a><div></div></div>";
    private const string Style = "<!doctype html><style>body{margin:0}.a{position:absolute;top:0;left:0}.a div{position:relative;width:50px;height:50px;background:blue}"
        + ".s{position:relative;width:50px;height:50px;background:green}table{border-spacing:0}td{padding:0}</style>";

    [Theory]
    [InlineData("<div style='position:relative'>" + Cover + "<div class=s></div></div>")]
    [InlineData("<div style='position:relative'>" + Cover + "<div class=s style='display:inline-block'></div></div>")]
    [InlineData("<div style='position:relative'>" + Cover + "<div class=s style='display:inline-block;position:sticky;top:0'></div></div>")]
    [InlineData("<table style='position:relative'>" + Cover + "<thead class=s style='position:sticky;top:0'><tr><td style='width:50px;height:50px'></table>")]
    public void APositionedBoxPaintsOverAnAbsoluteBoxThatComesBeforeIt(string body)
    {
        Assert.Equal((0, 128, 0), Pixel(body));
        Node hit = Ix.Page(Style + body, 100, 100).ElementFromPoint(10, 10);
        Assert.NotEqual("a", hit.Parent.GetAttribute("class"));
    }

    [Fact]
    public void AnAbsoluteBoxAfterAPositionedOneStillPaintsOverIt()
    {
        Assert.Equal((0, 0, 255), Pixel("<div style='position:relative'><div class=s style='display:inline-block'></div>" + Cover + "</div>"));
    }

    private static (int, int, int) Pixel(string body)
    {
        InteractivePage page = Ix.Page(Style + body, 100, 100);
        var list = new DisplayList();
        page.Page.Paint(list);
        byte[] pixels = DisplayListRasterizer.Render(list, 100, 100).Pixels;
        int at = ((10 * 100) + 10) * 4;
        return (pixels[at], pixels[at + 1], pixels[at + 2]);
    }
}
