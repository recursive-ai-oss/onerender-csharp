using OneImage;
using OneRender.Image;
using OneRender.Painting;
using OneRender.Interaction;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;

namespace OneRender.Tests;

public class ClipPropertyScrollTests
{
    [Fact]
    public void AScrollerUnderTheClipPropertyScrolls()
    {
        const string Html = "<!DOCTYPE html><body style=margin:0><div id=t style='position:absolute;clip:rect(10px,100px,100px,10px);width:200px;height:200px;overflow:scroll;background:red'>"
            + "<div style='position:relative;top:100px;width:100px;height:100px;background:green'></div><div style='height:1000px'></div></div>";
        var md = MutableDocument.Parse(Html);
        InteractivePage p = InteractivePage.Create(md, StructuralEditEqualityTests.Options());
        var painter = new Painter();
        var list = new RetainedDisplayList();
        var paint = new PaintOptions(200, 200) { Scroll = p.Page.Scroll };
        p.Repaint(painter, list, paint);
        p.ScrollTo(p.FindElement("t"), new ScrollToOptions { Top = 100 });
        p.Flush();
        p.Repaint(painter, list, paint);

        RgbaImage img = DisplayListRasterizer.Render(list.Current, 120, 120);
        int o = ((50 * img.Width) + 50) * 4;
        Assert.Equal((0, 128, 0), (img.Pixels[o], img.Pixels[o + 1], img.Pixels[o + 2]));
    }
}
