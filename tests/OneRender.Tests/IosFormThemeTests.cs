using OneRender.Forms;
using OneRender.Image;
using OneRender.Interaction;
using OneRender.Painting;
using OneRender.TestSupport;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// <see cref="FormTheme.Ios"/> draws unstyled controls the way Safari on iOS does; sizes and colors are from the iOS simulator. Also: a mixed
/// check box shows a bar in every theme.
/// </summary>
public class IosFormThemeTests
{
    private static InteractivePage Open(string body, FormTheme theme, bool dark = false) =>
        InteractivePage.Create("<!doctype html><meta name=color-scheme content='light dark'><body style='margin:0;font:11px Arial'>" + body,
            new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 200, DevicePixelRatio = 1, FormTheme = theme, PrefersDarkColorScheme = dark, Scrollbars = OneRender.Layout.ScrollbarMode.Hidden });

    private static RgbaImage Draw(InteractivePage p)
    {
        var list = new RetainedDisplayList();
        p.Repaint(new Painter(), list, new PaintOptions(400, 200) { Fonts = FontProviders.CreateDefault(), DevicePixelRatio = 1, FormTheme = p.Page.Options.FormTheme });
        return DisplayListRasterizer.Render(list.Current, 400, 200, new RasterOptions { DevicePixelRatio = 1 });
    }

    private static (int R, int G, int B) At(RgbaImage img, int x, int y)
    {
        int i = ((y * img.Width) + x) * 4;
        return (img.Pixels[i], img.Pixels[i + 1], img.Pixels[i + 2]);
    }

    private static void Near((int R, int G, int B) c, int r, int g, int b, int tol = 12)
    {
        Assert.True(Math.Abs(c.R - r) <= tol && Math.Abs(c.G - g) <= tol && Math.Abs(c.B - b) <= tol, $"expected ~({r},{g},{b}) got {c}");
    }

    [Fact]
    public void ACheckboxIs16PxAndBlueWhenOn()
    {
        InteractivePage p = Open("<input id=i type=checkbox checked>", FormTheme.Ios);
        OneRender.Layout.Rect r = p.Layout.GetBoundingClientRect(Ix.Id(p, "i"));
        Assert.Equal(16, r.Width, 0.01);
        Assert.Equal(16, r.Height, 0.01);
        RgbaImage img = Draw(p);
        Near(At(img, (int)r.X + 3, (int)r.Y + 13), 0, 136, 255);
    }

    [Fact]
    public void AnUncheckedRadioIsARingWithATransparentInside()
    {
        InteractivePage p = Open("<input id=i type=radio>", FormTheme.Ios);
        OneRender.Layout.Rect r = p.Layout.GetBoundingClientRect(Ix.Id(p, "i"));
        RgbaImage img = Draw(p);
        Near(At(img, (int)(r.X + 8), (int)(r.Y + 8)), 255, 255, 255);
        (int R, int G, int B) edge = At(img, (int)r.X, (int)(r.Y + 8));
        Assert.True(edge.R < 220, "the ring is grey");
    }

    [Theory]
    [InlineData(false, 233, 233, 234)]
    [InlineData(true, 38, 38, 41)]
    public void AButtonIsAGreyPillTwentyHigh(bool dark, int r, int g, int b)
    {
        InteractivePage p = Open("<button id=i>Go</button>", FormTheme.Ios, dark);
        OneRender.Layout.Rect box = p.Layout.GetBoundingClientRect(Ix.Id(p, "i"));
        Assert.Equal(20, box.Height, 0.01);
        RgbaImage img = Draw(p);
        Near(At(img, (int)(box.X + 8), (int)(box.Y + 2)), r, g, b);
    }

    [Fact]
    public void ASubmitButtonIsBlue()
    {
        InteractivePage p = Open("<input id=i type=submit value='Send'>", FormTheme.Ios);
        OneRender.Layout.Rect box = p.Layout.GetBoundingClientRect(Ix.Id(p, "i"));
        Near(At(Draw(p), (int)(box.X + 6), (int)(box.Y + 10)), 0, 136, 255);
    }

    [Fact]
    public void ATextFieldIsTwentyHighWithRoundedCorners()
    {
        InteractivePage p = Open("<input id=i type=text style='background:#fff'>", FormTheme.Ios);
        OneRender.Layout.Rect box = p.Layout.GetBoundingClientRect(Ix.Id(p, "i"));
        Assert.Equal(20, box.Height, 0.01);
        RgbaImage img = Draw(p);
        // The corner pixel is outside the 6 px radius: the page's white, not the border.
        Near(At(img, (int)box.X, (int)box.Y), 255, 255, 255);
    }

    [Fact]
    public void ADateFieldShowsItsValueAsPlainText()
    {
        InteractivePage p = Open("<input id=i type=date value='2026-12-12'>", FormTheme.Ios);
        OneRender.Layout.Rect box = p.Layout.GetBoundingClientRect(Ix.Id(p, "i"));
        Assert.Equal(22, box.Height, 0.01);
        // The pill is as wide as its text and 5 px of padding (and the 1 px frame) each side: wider than a bare number, narrower than 10 em.
        Assert.InRange(box.Width, 60, 110);
    }

    [Fact]
    public void ATextAreaHasNoResizeHandle()
    {
        InteractivePage ios = Open("<textarea id=i rows=3 style='display:block;width:100px'></textarea>", FormTheme.Ios);
        InteractivePage desktop = Open("<textarea id=i rows=3 style='display:block;width:100px'></textarea>", FormTheme.Desktop);
        OneRender.Layout.Rect r = ios.Layout.GetBoundingClientRect(Ix.Id(ios, "i"));
        RgbaImage a = Draw(ios);
        int x = (int)(r.X + r.Width - 4), y = (int)(r.Y + r.Height - 4);
        Near(At(a, x, y), 255, 255, 255, 4);
        RgbaImage d = Draw(desktop);
        OneRender.Layout.Rect dr = desktop.Layout.GetBoundingClientRect(Ix.Id(desktop, "i"));
        (int R, int G, int B) dp = At(d, (int)(dr.X + dr.Width - 5), (int)(dr.Y + dr.Height - 5));
        Assert.True(dp.R < 250 || At(d, (int)(dr.X + dr.Width - 4), (int)(dr.Y + dr.Height - 7)).R < 250, "the desktop draws a handle");
    }

    [Theory]
    [InlineData(FormTheme.Desktop)]
    [InlineData(FormTheme.Android)]
    [InlineData(FormTheme.Ios)]
    public void AMixedCheckboxShowsABar(FormTheme theme)
    {
        InteractivePage p = Open("<input id=i type=checkbox>", theme);
        OneRender.Layout.Rect r = p.Layout.GetBoundingClientRect(Ix.Id(p, "i"));
        RgbaImage before = Draw(p);
        int cx = (int)(r.X + (r.Width / 2)), cy = (int)(r.Y + (r.Height / 2));
        p.SetIndeterminate(p.Page.Document.GetElementById("i")!, true);
        RgbaImage after = Draw(p);
        (int R, int G, int B) on = At(after, cx, cy);
        int changed = 0;
        for (int y = (int)r.Y; y < (int)(r.Y + r.Height); y++)
        {
            for (int x = (int)r.X; x < (int)(r.X + r.Width); x++)
            {
                if (At(before, x, y) != At(after, x, y))
                {
                    changed++;
                }
            }
        }

        Assert.True(changed > 8, "setting the mixed state changes the box");
        // The bar is across the middle, and above it there is no bar: the rows above and below the middle differ from the bar's.
        (int R, int G, int B) above = At(after, cx, (int)r.Y + 3);
        Assert.NotEqual(on, above);
    }

    [Fact]
    public void AnAuthorStyleWinsOverTheIosTheme()
    {
        InteractivePage p = Open("<button id=i style='height:40px;background:#f00;border-radius:0'>Go</button>", FormTheme.Ios);
        OneRender.Layout.Rect box = p.Layout.GetBoundingClientRect(Ix.Id(p, "i"));
        Assert.Equal(40, box.Height, 0.01);
        Near(At(Draw(p), (int)box.X + 1, (int)box.Y + 1), 255, 0, 0);
    }
}
