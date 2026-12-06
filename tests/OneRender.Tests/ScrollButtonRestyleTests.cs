using OneRender.Interaction;
using OneRender.Image;
using OneRender.Painting;
using OneRender.TestSupport;
using Xunit;

namespace OneRender.Tests;

/// <summary>A scroll button restyles in place (here on its owner's hover) to what a rebuild of the page gives.</summary>
public class ScrollButtonRestyleTests
{
    private const string Doc =
        "<!DOCTYPE html><html><head><style>" +
        "body{margin:0} #d{width:100px;height:60px;overflow:auto}" +
        "#d::scroll-button(down){content:'v';color:#0000ff}" +
        "#d:hover::scroll-button(down){color:#ff0000}" +
        "</style></head><body><div id=d><p style='height:200px'>x</p></div></body></html>";

    private static HtmlPageOptions Options() => new(FontProviders.CreateDefault()) { ViewportWidth = 300, ViewportHeight = 100 };

    private static float RedOf(InteractivePage p)
    {
        var painter = new Painter();
        var list = new RetainedDisplayList();
        var paint = new PaintOptions(300, 100) { Scroll = p.Page.Scroll };
        painter.Paint(p.Page.Fragments, list, paint);
        DisplayList l = list.Current;
        for (int i = 0; i < l.Count; i++)
        {
            DisplayItem it = l[i];
            if (it.Kind == ItemKind.GlyphRun && it.GlyphRun.Text.ToString() == "v")
            {
                return it.GlyphRun.Color.R;
            }
        }

        return -1;
    }

    [Fact]
    public void HoveringTheOwnerRestylesItsScrollButton()
    {
        InteractivePage p = InteractivePage.Create(Doc, Options());
        Assert.Equal(0f, RedOf(p), 2);
        p.HandlePointer(Ix.Move(20, 10));
        Assert.Equal(1f, RedOf(p), 2);
        p.HandlePointer(Ix.Move(290, 90));
        Assert.Equal(0f, RedOf(p), 2);
    }
}
