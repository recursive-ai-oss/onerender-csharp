using OneRender.Image;
using OneRender.Interaction;
using OneRender.Painting;
using OneRender.TestSupport;
using RecursiveAI.OneHtml;
using Xunit;

namespace OneRender.Tests;

/// <summary>A host that shows no resize handles (iOS Safari draws none on a text area) gets none, and cannot resize by dragging.</summary>
public class ResizeHandleOptionTests
{
    private const string Area = "<textarea id=t style='width:160px;height:80px'>hello</textarea>";

    private static InteractivePage Open(string body, bool handles) =>
        InteractivePage.Create(Ix.Head + body + "</body></html>", new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 300, ViewportHeight = 200, Scrollbars = OneRender.Layout.ScrollbarMode.Hidden, ResizeHandles = handles });

    private static RgbaImage Draw(InteractivePage p)
    {
        var list = new RetainedDisplayList();
        p.Repaint(new Painter(), list, new PaintOptions(300, 200) { Fonts = FontProviders.CreateDefault() });
        return DisplayListRasterizer.Render(list.Current, 300, 200, new RasterOptions());
    }

    private static int Differing(RgbaImage a, RgbaImage b)
    {
        int n = 0;
        for (int i = 0; i < a.Pixels.Length; i += 4)
        {
            if (a.Pixels[i] != b.Pixels[i] || a.Pixels[i + 1] != b.Pixels[i + 1] || a.Pixels[i + 2] != b.Pixels[i + 2])
            {
                n++;
            }
        }

        return n;
    }

    [Fact]
    public void AHostWithNoResizeHandlesDrawsNoneAndDoesNotResize()
    {
        RgbaImage with = Draw(Open(Area, true));
        RgbaImage plain = Draw(Open(Area.Replace("style='", "style='resize:none;", StringComparison.Ordinal), true));
        InteractivePage page = Open(Area, false);
        RgbaImage without = Draw(page);
        Assert.True(Differing(with, plain) > 0, "the default look has a handle");
        Assert.Equal(0, Differing(without, plain));

        Layout.Rect r = page.Layout.GetBoundingClientRect(Ix.Id(page, "t"));
        double x = r.X + r.Width - 5, y = r.Y + r.Height - 5;
        Assert.False(page.IsOverResizeHandle(x, y));
        page.HandlePointer(Ix.Move(x, y));
        page.HandlePointer(Ix.Down(x, y, 10));
        page.HandlePointer(Ix.Move(x + 40, y + 40, 20, MouseButtons.Primary));
        page.HandlePointer(Ix.Up(x + 40, y + 40, 30));
        Assert.Equal(r.Height, page.Layout.GetBoundingClientRect(Ix.Id(page, "t")).Height);
    }
}
