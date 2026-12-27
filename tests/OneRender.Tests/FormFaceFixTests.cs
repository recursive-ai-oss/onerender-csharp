using OneRender.Image;
using OneRender.Interaction;
using OneRender.Layout;
using OneRender.Painting;
using OneRender.TestSupport;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Css;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// Form control faces measured against Chrome 156: the baseline of a colour input, the picker indicator of a date input, and native controls
/// under forced colours.
/// </summary>
public class FormFaceFixTests
{
    private static InteractivePage Page(string body, MediaFeatures? media = null, SystemColorPalette? palette = null) =>
        InteractivePage.Create("<!DOCTYPE html><html><body style='margin:0'>" + body + "</body></html>",
            new HtmlPageOptions(FontProviders.CreateDefault())
            {
                ViewportWidth = 300,
                ViewportHeight = 200,
                Scrollbars = ScrollbarMode.Hidden,
                Media = media ?? new MediaFeatures(),
                SystemColors = palette ?? SystemColorPalette.Default,
            });

    // Flexbox 1 section 8.5: a swatch holds no text, so the input's baseline is the swatch's bottom edge. An empty inline-block marks the
    // line's baseline (its bottom margin edge), and it must sit exactly on the swatch's bottom, at any zoom.
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void AColorInputSitsOnTheBaselineOfItsSwatch(double zoom)
    {
        InteractivePage p = Page("<div style='zoom:" + zoom + ";font:16px Liberation Sans'><input id=c type=color><span id=m style='display:inline-block;width:1px;height:0'></span></div>");
        Assert.True(p.Layout.TryGetControlPartRect(Ix.Id(p, "c"), OneRender.Forms.ControlPart.ColorSwatch, out Rect swatch));
        Rect m = p.Layout.GetBoundingClientRect(Ix.Id(p, "m"));
        Assert.True(Math.Abs((swatch.Y + swatch.Height) - m.Y) < 0.1, $"swatch {swatch}, baseline marker at {m.Y}");
    }

    // The indicator of a calendar type is a square of the font size (to 1/64 px) plus 4 px, centred in the row (Chrome 156).
    [Theory]
    [InlineData("date", 10, 14)]
    [InlineData("date", 13.3333, 17.328125)]
    [InlineData("datetime-local", 20, 24)]
    [InlineData("month", 16, 20)]
    public void ADateIndicatorIsTheFontSizePlusFour(string type, double px, double side)
    {
        string v = type switch { "date" => "2026-06-15", "month" => "2026-06", _ => "2026-06-15T09:30" };
        InteractivePage p = Page($"<input id=i type={type} value='{v}' style='font:{px.ToString(System.Globalization.CultureInfo.InvariantCulture)}px Liberation Sans;display:block;height:60px'>");
        Assert.True(p.Layout.TryGetControlPartRect(Ix.Id(p, "i"), OneRender.Forms.ControlPart.PickerIndicator, out Rect ind));
        Assert.True(Math.Abs(ind.Width - side) < 0.02 && Math.Abs(ind.Height - side) < 0.02, $"{type} {px}px: {ind.Width}x{ind.Height}, expected {side}");
        Rect box = p.Layout.GetBoundingClientRect(Ix.Id(p, "i"));
        double mid = ind.Y + (ind.Height / 2);
        Assert.True(Math.Abs(mid - (box.Y + (box.Height / 2))) < 1.0, $"indicator centre {mid}, box {box}");
    }

    private static string PixelAt(RgbaImage img, int x, int y)
    {
        int o = ((y * img.Width) + x) * 4;
        return $"{img.Pixels[o]},{img.Pixels[o + 1]},{img.Pixels[o + 2]}";
    }

    private static RgbaImage Paint(InteractivePage p)
    {
        var list = new DisplayList();
        p.Page.Paint(list);
        return DisplayListRasterizer.Render(list, 300, 200, new RasterOptions { Background = PaintColor.White });
    }

    [Fact]
    public void ACheckedBoxFillsWithHighlightUnderForcedColors()
    {
        var media = new MediaFeatures { ForcedColors = true };
        InteractivePage p = Page("<input id=c type=checkbox checked style='margin:10px'>", media, SystemColorPalette.ForcedLight);
        Rect r = p.Layout.GetBoundingClientRect(Ix.Id(p, "c"));
        RgbaImage img = Paint(p);
        // Highlight of the forced light palette, away from the check mark.
        Assert.Equal("55,0,110", PixelAt(img, (int)r.X + 3, (int)r.Y + 3));
    }

    [Fact]
    public void ADisabledButtonUsesGrayTextUnderForcedColors()
    {
        var media = new MediaFeatures { ForcedColors = true };
        InteractivePage p = Page("<button id=b disabled>x</button><input id=t disabled>", media, SystemColorPalette.ForcedLight);
        Assert.Equal("rgb(96, 0, 0)", p.GetResolvedValue(Ix.Id(p, "b"), "color"));
        Assert.Equal("rgb(96, 0, 0)", p.GetResolvedValue(Ix.Id(p, "b"), "border-top-color"));
        Assert.Equal("rgb(96, 0, 0)", p.GetResolvedValue(Ix.Id(p, "t"), "border-top-color"));
        Assert.Equal("rgb(0, 0, 0)", p.GetResolvedValue(Ix.Id(p, "t"), "color"));
    }

    [Fact]
    public void TheDarkButtonBorderIsWhiteUnderForcedColors()
    {
        var media = new MediaFeatures { ForcedColors = true, ColorScheme = PrefersColorScheme.Dark };
        InteractivePage p = Page("<button id=b>x</button>", media, SystemColorPalette.ForcedDark);
        Assert.Equal("rgb(255, 255, 255)", p.GetResolvedValue(Ix.Id(p, "b"), "border-top-color"));
    }
}
