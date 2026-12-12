using System.Globalization;
using OneRender.Forms;
using OneRender.Image;
using OneRender.Interaction;
using OneRender.Painting;
using OneRender.TestSupport;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// Unstyled controls on a phone. A device pixel ratio that is not a whole number rounds the default 2 px border down to a device pixel
/// (5 device pixels at 2.625), and the control must still take its native look; <see cref="FormTheme.Android"/> shows a date or time input
/// the way Chrome for Android does, as a field with the value and a drop-down chevron. Numbers are from an API 35 emulator's Chrome.
/// </summary>
public class PhoneFormThemeTests
{
    private const double Ratio = 2.625;

    private static string Num(double d) => d.ToString("0.####", CultureInfo.InvariantCulture);

    private static InteractivePage Open(string body, FormTheme theme, double ratio = 1, string style = "") =>
        InteractivePage.Create("<!doctype html><body style='margin:0;" + style + "'>" + body,
            new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 200, DevicePixelRatio = ratio, FormTheme = theme, Scrollbars = OneRender.Layout.ScrollbarMode.Hidden });

    private static RgbaImage Draw(InteractivePage p, double ratio)
    {
        var list = new RetainedDisplayList();
        p.Repaint(new Painter(), list, new PaintOptions(400, 200) { Fonts = FontProviders.CreateDefault(), DevicePixelRatio = ratio, FormTheme = p.Page.Options.FormTheme });
        return DisplayListRasterizer.Render(list.Current, (int)Math.Ceiling(400 * ratio), (int)Math.Ceiling(200 * ratio), new RasterOptions { DevicePixelRatio = (float)ratio });
    }

    private static int Grey(RgbaImage img, int x, int y)
    {
        int i = ((y * img.Width) + x) * 4;
        return (img.Pixels[i] + img.Pixels[i + 1] + img.Pixels[i + 2]) / 3;
    }

    [Theory]
    [InlineData("text")]
    [InlineData("number")]
    [InlineData("password")]
    public void ATextFieldAtAFractionalRatioHasTheNativeFrame(string type)
    {
        // Chrome: a 1.905 px border (5 device pixels) that is painted as a rounded 2 device pixel line, not as the thick 2 px inset.
        InteractivePage p = Open($"<input id=i type={type}>", FormTheme.Desktop, Ratio);
        RgbaImage img = Draw(p, Ratio);
        OneRender.Layout.Rect r = p.Layout.GetBoundingClientRect(Ix.Id(p, "i"));
        int mid = (int)((r.Y + (r.Height / 2)) * Ratio);
        int left = (int)Math.Round(r.X * Ratio);
        Assert.True(Grey(img, left + 4, mid) > 250, "the field face is white 4 device pixels in");
        Assert.InRange(Grey(img, left, mid), 100, 140);
        Assert.InRange(Grey(img, left + 1, mid), 100, 140);
        Assert.True(Grey(img, left + 2, mid) > 250, "the line is two device pixels thick");
    }

    [Fact]
    public void ADisabledFileInputHasNoBackground()
    {
        InteractivePage p = Open("<input id=i type=file disabled>", FormTheme.Desktop, 1, "background:#f00");
        RgbaImage img = Draw(p, 1);
        OneRender.Layout.Rect r = p.Layout.GetBoundingClientRect(Ix.Id(p, "i"));
        int x = (int)(r.X + r.Width - 3), y = (int)(r.Y + (r.Height / 2));
        int i = ((y * img.Width) + x) * 4;
        Assert.True(img.Pixels[i] > 200 && img.Pixels[i + 1] < 60, "the page's red shows behind the file name");
    }

    [Theory]
    [InlineData("date", "2026-12-12", 10)]
    [InlineData("time", "13:45", 10)]
    [InlineData("month", "2026-12", 10)]
    [InlineData("week", "2026-W50", 10)]
    [InlineData("datetime-local", "2026-12-12T13:45", 15)]
    public void APhoneDateFieldIsAFixedNumberOfEmsWide(string type, string value, double ems)
    {
        // Chrome for Android: 138.86 css px at 13.333 px text, 205.52 for datetime-local; the border is 1 px, the padding 2 px.
        double size = 13.3333;
        InteractivePage p = Open($"<input id=i type={type} value='{value}' style='font:{Num(size)}px Arial'>", FormTheme.Android, Ratio);
        OneRender.Layout.Rect r = p.Layout.GetBoundingClientRect(Ix.Id(p, "i"));
        double border = Math.Floor(Ratio) / Ratio;
        Assert.Equal((ems * size) + 4 + (2 * border), r.Width, 1);
        Assert.Equal(type == "datetime-local" ? 205.52 : 138.86, r.Width, 0.1);
    }

    [Fact]
    public void ThePhoneFieldHasNoEditableFieldsAndTheDesktopOneKeepsThem()
    {
        InteractivePage phone = Open("<input id=i type=date value='2026-12-12'>", FormTheme.Android);
        InteractivePage desktop = Open("<input id=i type=date value='2026-12-12'>", FormTheme.Desktop);
        Assert.False(phone.Layout.TryGetControlPartRect(Ix.Id(phone, "i"), ControlPart.PickerIndicator, out _));
        Assert.True(desktop.Layout.TryGetControlPartRect(Ix.Id(desktop, "i"), ControlPart.PickerIndicator, out _));
        Assert.NotEqual(desktop.Layout.GetBoundingClientRect(Ix.Id(desktop, "i")).Width, phone.Layout.GetBoundingClientRect(Ix.Id(phone, "i")).Width);
    }

    [Fact]
    public void ThePhoneFieldShowsTheValueAsPlainTextAndAnEmptyOneShowsNone()
    {
        // The text has an hour with no leading zero and no placeholders.
        RgbaImage empty = Draw(Open("<input id=i type=date>", FormTheme.Android, Ratio), Ratio);
        RgbaImage full = Draw(Open("<input id=i type=date value='2026-12-12'>", FormTheme.Android, Ratio), Ratio);
        int inkEmpty = 0, inkFull = 0;
        for (int y = 6; y < 50; y++)
        {
            for (int x = 8; x < 250; x++)
            {
                inkEmpty += Grey(empty, x, y) < 128 ? 1 : 0;
                inkFull += Grey(full, x, y) < 128 ? 1 : 0;
            }
        }

        Assert.Equal(0, inkEmpty);
        Assert.True(inkFull > 150, "the date's digits are drawn");
    }

    [Fact]
    public void ThePhoneFieldDrawsAChevronWithTwoDevicePixelStrokes()
    {
        InteractivePage p = Open("<input id=i type=date value='2026-12-12'>", FormTheme.Android, Ratio);
        RgbaImage img = Draw(p, Ratio);
        OneRender.Layout.Rect r = p.Layout.GetBoundingClientRect(Ix.Id(p, "i"));
        int right = (int)Math.Round((r.X + r.Width) * Ratio);
        int top = (int)(r.Y * Ratio), bottom = (int)((r.Y + r.Height) * Ratio);
        int minX = int.MaxValue, maxX = 0, minY = int.MaxValue, maxY = 0;
        for (int y = top + 4; y < bottom - 4; y++)
        {
            for (int x = right - 40; x < right - 3; x++)
            {
                if (Grey(img, x, y) < 128)
                {
                    minX = Math.Min(minX, x);
                    maxX = Math.Max(maxX, x);
                    minY = Math.Min(minY, y);
                    maxY = Math.Max(maxY, y);
                }
            }
        }

        // Chrome: 22 device pixels wide, 12 tall, its right end 12 from the border's outer edge.
        Assert.InRange(maxX - minX + 1, 19, 24);
        Assert.InRange(maxY - minY + 1, 9, 14);
        Assert.InRange(right - 1 - maxX, 8, 14);
        // Two device pixels thick: two arms about 15 device pixels long (60 pixels in all); the desktop's 2 CSS px strokes would be 150.
        int ink = 0;
        for (int y = top + 4; y < bottom - 4; y++)
        {
            for (int x = right - 40; x < right - 3; x++)
            {
                ink += Grey(img, x, y) < 128 ? 1 : 0;
            }
        }

        Assert.InRange(ink, 35, 100);
    }

    [Fact]
    public void AuthorStylesWinOverThePhoneTheme()
    {
        InteractivePage p = Open("<input id=i type=date value='2026-12-12' style='appearance:none;border:3px solid #00f;background:#ff0;width:200px'>", FormTheme.Android, 1);
        RgbaImage img = Draw(p, 1);
        OneRender.Layout.Rect r = p.Layout.GetBoundingClientRect(Ix.Id(p, "i"));
        Assert.Equal(210, r.Width, 0.5);
        int y = (int)(r.Y + (r.Height / 2));
        int i = (((y * img.Width) + (int)r.X + 1) * 4);
        Assert.True(img.Pixels[i + 2] > 200 && img.Pixels[i] < 60, "the author's blue border is drawn");
    }

    [Fact]
    public void ThePhoneThemeDrawsTheSmallResizeHandle()
    {
        // Chrome for Android's glyph is a ten pixel mark, not the desktop's 7 and 3 pixel strokes.
        const string area = "<textarea id=t style='width:160px;height:80px'>hi</textarea>";
        InteractivePage phone = Open(area, FormTheme.Android, Ratio);
        InteractivePage desktop = Open(area, FormTheme.Desktop, Ratio);
        RgbaImage a = Draw(phone, Ratio), b = Draw(desktop, Ratio);
        int differing = 0;
        for (int i = 0; i < a.Pixels.Length; i++)
        {
            differing += a.Pixels[i] != b.Pixels[i] ? 1 : 0;
        }

        Assert.True(differing > 0, "the corner glyph differs");
    }
}
