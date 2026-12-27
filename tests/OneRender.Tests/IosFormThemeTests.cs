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
    private static InteractivePage Open(string body, FormTheme theme, bool dark = false, string bodyStyle = "margin:0;font:11px Arial", string head = "<meta name=color-scheme content='light dark'>")
    {
        // Safari on iOS rounds font metrics up; a host that draws as Safari does asks the same of its fonts.
        var fonts = FontProviders.CreateDefault();
        fonts.Catalog.RoundLineMetricsUp = theme == FormTheme.Ios;
        return InteractivePage.Create("<!doctype html>" + head + "<body style='" + bodyStyle + "'>" + body,
            new HtmlPageOptions(fonts) { ViewportWidth = 400, ViewportHeight = 200, DevicePixelRatio = 1, FormTheme = theme, PrefersDarkColorScheme = dark, Scrollbars = OneRender.Layout.ScrollbarMode.Hidden });
    }

    private static RgbaImage Draw(InteractivePage p)
    {
        var list = new RetainedDisplayList();
        p.Repaint(new Painter(), list, new PaintOptions(400, 200) { Fonts = p.Page.Options.Fonts, DevicePixelRatio = 1, FormTheme = p.Page.Options.FormTheme });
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
    public void ATextFieldHasRoundedCorners()
    {
        InteractivePage p = Open("<input id=i type=text style='background:#fff'>", FormTheme.Ios);
        OneRender.Layout.Rect box = p.Layout.GetBoundingClientRect(Ix.Id(p, "i"));
        RgbaImage img = Draw(p);
        // The corner pixel is outside the 6 px radius: the page's white, not the border.
        Near(At(img, (int)box.X, (int)box.Y), 255, 255, 255);
    }

    // Safari sizes a text field from its text: the line (font metrics rounded up), a quarter of the font size of padding above and below and half of
    // it at the sides (rounded down), and a 1 px border; iOS simulator, 9 to 32 px. The line here is the stand-in font's, so it is measured, not assumed.
    [Theory]
    [InlineData(9, 2, 4)]
    [InlineData(11, 2, 5)]
    [InlineData(13, 3, 6)]
    [InlineData(14, 3, 7)]
    [InlineData(16, 4, 8)]
    [InlineData(17, 4, 8)]
    [InlineData(20, 5, 10)]
    [InlineData(24, 6, 12)]
    [InlineData(32, 8, 16)]
    public void ATextFieldAndATextAreaGrowWithTheirText(int size, int along, int across)
    {
        InteractivePage p = Open($"<div id=s style='font:{size}px system-ui'>Hxg</div><input id=i value=Hello style='font-size:{size}px'><br><textarea id=t rows=2 style='font-size:{size}px'>x</textarea>", FormTheme.Ios, bodyStyle: "margin:0");
        double line = Height(p, "s");
        Assert.Equal(line + (2 * along) + 2, Height(p, "i"), 0.01);
        Assert.Equal((2 * line) + (2 * along) + 2, Height(p, "t"), 0.01);
        OneRender.Layout.Rect field = p.Layout.GetBoundingClientRect(Ix.Id(p, "i"));
        Assert.True(field.Width > 2 * (across + 1), "the field is wider than its padding");
    }

    // Safari's pills are as high as the font size is: a drop-down and a button 20/11 of it (a drop-down rounded down to whole pixels), a date, time,
    // month, week or datetime-local field two pixels more than a drop-down. Heights from the iOS simulator at 9 to 32 px.
    [Theory]
    [InlineData(9, 16, 18, 16.4)]
    [InlineData(11, 20, 22, 20)]
    [InlineData(13, 23, 25, 23.6)]
    [InlineData(14, 25, 27, 25.5)]
    [InlineData(16, 29, 31, 29.1)]
    [InlineData(17, 30, 32, 30.9)]
    [InlineData(20, 36, 38, 36.4)]
    [InlineData(24, 43, 45, 43.6)]
    [InlineData(32, 58, 60, 58.2)]
    public void APillIsAsHighAsSafarisAtEveryFontSize(int size, int select, int date, double button)
    {
        InteractivePage p = Open($"<div><select id=s style='font-size:{size}px'><option>Free</option></select> <input id=d type=date value='2026-12-12' style='font-size:{size}px'> <button id=b style='font-size:{size}px'>Go</button> <input id=t type=time style='font-size:{size}px'> <input id=m type=month style='font-size:{size}px'></div>", FormTheme.Ios, bodyStyle: "margin:0");
        Assert.Equal(select, Height(p, "s"), 0.01);
        Assert.Equal(date, Height(p, "d"), 0.01);
        Assert.Equal(date, Height(p, "t"), 0.01);
        Assert.Equal(date, Height(p, "m"), 0.01);
        Assert.Equal(button, Height(p, "b"), 0.06);
    }

    [Theory]
    [InlineData(11, 258)]
    [InlineData(16, 376)]
    public void AFileInputIsAsWideAsSafarisWhateverItsLabel(int size, double minimum)
    {
        InteractivePage p = Open($"<input id=i type=file style='font-size:{size}px'>", FormTheme.Ios, bodyStyle: "margin:0");
        Assert.True(p.Layout.GetBoundingClientRect(Ix.Id(p, "i")).Width >= minimum, "the file input is at least " + minimum);
    }

    [Fact]
    public void AListBoxIsADropDownPillShowingWhatIsSelected()
    {
        InteractivePage p = Open("<select id=m multiple><option>One<option selected>Two<option>Three<option>Four</select> <select id=n size=3><option>One<option>Two</select> <select id=s><option>One</select>", FormTheme.Ios, bodyStyle: "margin:0");
        double pill = Height(p, "s");
        Assert.Equal(20, pill, 0.01);
        Assert.Equal(pill, Height(p, "m"), 0.01);
        Assert.Equal(pill, Height(p, "n"), 0.01);
        // Four rows of a list would be four times as high; the pill is as wide as the widest label with room for the dots.
        Assert.InRange(p.Layout.GetBoundingClientRect(Ix.Id(p, "m")).Width, 40, 80);
        InteractivePage d = Open("<select id=m multiple><option>One<option selected>Two<option>Three<option>Four</select>", FormTheme.Desktop, bodyStyle: "margin:0");
        Assert.True(Height(d, "m") > 40, "a desktop list box shows its rows");
    }

    [Fact]
    public void ADateValueIsNotCutOffAtALargeFont()
    {
        InteractivePage p = Open("<input id=i type=date value='2026-12-12' style='font-size:24px'>", FormTheme.Ios, bodyStyle: "margin:0");
        // The value's line fits inside the pill whatever the font size (it was clipped when the pill was a fixed 22 px high).
        OneRender.Layout.Rect box = p.Layout.GetBoundingClientRect(Ix.Id(p, "i"));
        Assert.True(box.Height >= 43, "the pill grows with its font: " + box.Height);
        RgbaImage img = Draw(p);
        bool ink = false;
        for (int y = (int)box.Y + 2; y < (int)(box.Y + box.Height) - 2 && !ink; y++)
        {
            for (int x = (int)box.X + 10; x < (int)(box.X + box.Width) - 10; x++)
            {
                ink |= At(img, x, y).R < 80;
            }
        }

        Assert.True(ink, "dark text is drawn inside the pill");
    }

    // A progress bar is 10 em by 1 em and a meter 5 em by 1 em, as in Safari (they were 160 x 16 and 80 x 16 whatever the font).
    [Fact]
    public void ABarIsAsLargeAsItsFontSize()
    {
        InteractivePage p = Open("<div style='font-size:20px'><progress id=p></progress> <meter id=m value=.5></meter></div>", FormTheme.Ios, bodyStyle: "margin:0");
        Assert.Equal(200, p.Layout.GetBoundingClientRect(Ix.Id(p, "p")).Width, 0.01);
        Assert.Equal(20, Height(p, "p"), 0.01);
        Assert.Equal(100, p.Layout.GetBoundingClientRect(Ix.Id(p, "m")).Width, 0.01);
        Assert.Equal(20, Height(p, "m"), 0.01);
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

    private static double Height(InteractivePage p, string id) => p.Layout.GetBoundingClientRect(Ix.Id(p, id)).Height;

    [Theory]
    [InlineData("<input id=c type=text value=Hello>", 21.5)]
    [InlineData("<input id=c type=checkbox>", 22)]
    [InlineData("<input id=c type=radio>", 22)]
    [InlineData("<input id=c type=color>", 28)]
    [InlineData("<button id=c>Go</button>", 21.5)]
    public void ALineHoldingAControlIsAsTallAsSafarisAt16PxArial(string control, double height)
    {
        // Safari: ascent, descent and line gap of Arial round up, so a 16 px line is 20 px (15.5 above the baseline) and a 20 px input on that
        // baseline (14 px of it above) makes a 21.5 px line. A check box sits 5 px below the baseline, a color input too.
        InteractivePage p = Open("<div id=l style='font:16px Arial;white-space:nowrap'>" + control + "</div>", FormTheme.Ios, bodyStyle: "margin:0");
        Assert.Equal(height, Height(p, "l"), 0.01);
    }

    [Fact]
    public void ALineOfTextIsTwentyHighAt16PxAndFifteenAt12Px()
    {
        InteractivePage p = Open("<div id=a style='font:16px Arial'>Hxg</div><div id=b style='font:12px Arial'>Hxg</div>", FormTheme.Ios, bodyStyle: "margin:0");
        Assert.Equal(20, Height(p, "a"), 0.01);
        Assert.Equal(15, Height(p, "b"), 0.01);
        InteractivePage d = Open("<div id=a style='font:16px Arial'>Hxg</div>", FormTheme.Desktop, bodyStyle: "margin:0");
        Assert.NotEqual(20, Height(d, "a"), 0.5);
    }

    [Theory]
    [InlineData("date", "2026-12-12", 86)]
    [InlineData("date", "", 86)]
    [InlineData("time", "13:45", 61)]
    [InlineData("month", "2026-12", 102)]
    [InlineData("week", "2026-W50", 94)]
    [InlineData("datetime-local", "2026-12-12T13:45", 151)]
    public void ADatePillIsAsWideAsTheWidestValueOfItsKind(string type, string value, double safari)
    {
        InteractivePage p = Open($"<input id=i type={type} value='{value}'>", FormTheme.Ios, bodyStyle: "margin:0");
        // The stand-in font is not Safari's, so the widths agree to within a few pixels, and they do not depend on the value.
        Assert.InRange(p.Layout.GetBoundingClientRect(Ix.Id(p, "i")).Width, safari - 6, safari + 6);
    }

    [Fact]
    public void AColorInputIsA28PxRingWithAWhiteDiscAndTheColor()
    {
        InteractivePage p = Open("<input id=i type=color value='#3366cc'>", FormTheme.Ios, bodyStyle: "margin:0");
        OneRender.Layout.Rect r = p.Layout.GetBoundingClientRect(Ix.Id(p, "i"));
        Assert.Equal(28, r.Width, 0.01);
        Assert.Equal(28, r.Height, 0.01);
        RgbaImage img = Draw(p);
        Near(At(img, (int)(r.X + 14), (int)(r.Y + 14)), 51, 102, 204);
        Near(At(img, (int)(r.X + 14), (int)(r.Y + 4.5)), 255, 255, 255, 30);
        Near(At(img, (int)(r.X + 26.5), (int)(r.Y + 14)), 255, 0, 0, 120);
    }

    [Fact]
    public void ADisabledColorInputIsFaded()
    {
        InteractivePage on = Open("<input id=i type=color value='#3366cc'>", FormTheme.Ios, bodyStyle: "margin:0");
        InteractivePage off = Open("<input id=i type=color value='#3366cc' disabled>", FormTheme.Ios, bodyStyle: "margin:0");
        Assert.True(At(Draw(off), 14, 14).R > At(Draw(on), 14, 14).R + 60, "the disabled swatch is lighter");
    }

    [Fact]
    public void APasswordShowsBlackCirclesAtSafarisPitch()
    {
        // Safari: six dots 7 px apart.
        InteractivePage p = Open("<input id=i type=password value=secret style='width:100px'>", FormTheme.Ios, bodyStyle: "margin:0");
        RgbaImage img = Draw(p);
        OneRender.Layout.Rect r = p.Layout.GetBoundingClientRect(Ix.Id(p, "i"));
        int y = (int)(r.Y + (r.Height / 2));
        var starts = new List<int>();
        bool inDot = false;
        for (int x = (int)r.X + 2; x < (int)(r.X + r.Width) - 2; x++)
        {
            bool dark = At(img, x, y).R < 128;
            if (dark && !inDot)
            {
                starts.Add(x);
            }

            inDot = dark;
        }

        Assert.Equal(6, starts.Count);
        Assert.InRange(starts[1] - starts[0], 6, 8);
    }

    [Theory]
    [InlineData(FormTheme.Ios, 0, 0, 0)]
    [InlineData(FormTheme.Desktop, 18, 18, 18)]
    [InlineData(FormTheme.Android, 18, 18, 18)]
    public void ADarkPageHasTheCanvasOfItsBrowser(FormTheme theme, int r, int g, int b)
    {
        // Safari paints a page that asks for the dark scheme on black; Chrome, desktop and Android alike, on #121212.
        InteractivePage p = Open("<p>x</p>", theme, head: "<meta name=color-scheme content=dark>");
        Near(At(Draw(p), 390, 190), r, g, b, 1);
    }

    [Fact]
    public void AFocusedControlHasAThreePixelBlueRingAndASliderHasNone()
    {
        InteractivePage p = Open("<button id=b style='margin:10px'>Go</button><input id=r type=range style='margin:10px 40px'>", FormTheme.Ios, bodyStyle: "margin:0");
        p.Focus(p.Page.Document.GetElementById("b")!, FocusReason.Script);
        OneRender.Layout.Rect r = p.Layout.GetBoundingClientRect(Ix.Id(p, "b"));
        RgbaImage img = Draw(p);
        // Safari: rgb(128, 195, 255) on white, the ring just outside the border edge.
        Near(At(img, (int)(r.X - 1.5), (int)(r.Y + (r.Height / 2))), 128, 195, 255, 14);
        Near(At(img, (int)(r.X - 4.5), (int)(r.Y + (r.Height / 2))), 255, 255, 255, 3);
        InteractivePage s = Open("<input id=r type=range style='margin:10px 40px'>", FormTheme.Ios, bodyStyle: "margin:0");
        s.Focus(s.Page.Document.GetElementById("r")!, FocusReason.Script);
        OneRender.Layout.Rect sr = s.Layout.GetBoundingClientRect(Ix.Id(s, "r"));
        Near(At(Draw(s), (int)(sr.X - 1.5), (int)(sr.Y + (sr.Height / 2))), 255, 255, 255, 3);
    }
}
