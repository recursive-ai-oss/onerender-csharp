using OneRender.Image;
using OneRender.Interaction;
using OneRender.Layout;
using OneRender.TestSupport;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// The width of a date, time, month, datetime-local and week input at 12, 13.33, 16 and 20 px, against Chrome 156's (bundled fonts, both
/// families, a value set), within a pixel. The edit area is the widest text rounded up to a whole pixel, the calendar types reserve six digits
/// for the year (two more than shown) unless both <c>min</c> and <c>max</c> bound it, and the space before AM or PM is U+202F.
/// </summary>
public class TemporalWidthTests
{
    [Theory]
    [InlineData("Carlito", 12, "date", 105)]
    [InlineData("Carlito", 12, "time", 85.59)]
    [InlineData("Carlito", 12, "month", 118)]
    [InlineData("Carlito", 12, "datetime-local", 164)]
    [InlineData("Carlito", 12, "week", 110)]
    [InlineData("Carlito", 13.3333, "date", 115.33)]
    [InlineData("Carlito", 13.3333, "time", 91.98)]
    [InlineData("Carlito", 13.3333, "month", 130.33)]
    [InlineData("Carlito", 13.3333, "datetime-local", 180.33)]
    [InlineData("Carlito", 13.3333, "week", 121.33)]
    [InlineData("Carlito", 16, "date", 135)]
    [InlineData("Carlito", 16, "time", 105.8)]
    [InlineData("Carlito", 16, "month", 153)]
    [InlineData("Carlito", 16, "datetime-local", 212)]
    [InlineData("Carlito", 16, "week", 142)]
    [InlineData("Carlito", 20, "date", 165)]
    [InlineData("Carlito", 20, "time", 126)]
    [InlineData("Carlito", 20, "month", 188)]
    [InlineData("Carlito", 20, "datetime-local", 259)]
    [InlineData("Carlito", 20, "week", 175)]
    [InlineData("Liberation Sans", 12, "date", 108)]
    [InlineData("Liberation Sans", 12, "time", 88.59)]
    [InlineData("Liberation Sans", 12, "month", 128)]
    [InlineData("Liberation Sans", 12, "datetime-local", 171)]
    [InlineData("Liberation Sans", 12, "week", 119)]
    [InlineData("Liberation Sans", 13.3333, "date", 117.33)]
    [InlineData("Liberation Sans", 13.3333, "time", 95.98)]
    [InlineData("Liberation Sans", 13.3333, "month", 140.33)]
    [InlineData("Liberation Sans", 13.3333, "datetime-local", 187.33)]
    [InlineData("Liberation Sans", 13.3333, "week", 131.33)]
    [InlineData("Liberation Sans", 16, "date", 138)]
    [InlineData("Liberation Sans", 16, "time", 109.8)]
    [InlineData("Liberation Sans", 16, "month", 166)]
    [InlineData("Liberation Sans", 16, "datetime-local", 220)]
    [InlineData("Liberation Sans", 16, "week", 155)]
    [InlineData("Liberation Sans", 20, "date", 169)]
    [InlineData("Liberation Sans", 20, "time", 131)]
    [InlineData("Liberation Sans", 20, "month", 204)]
    [InlineData("Liberation Sans", 20, "datetime-local", 270)]
    [InlineData("Liberation Sans", 20, "week", 190)]
    public void AnInputIsAsWideAsChromes(string family, double px, string type, double chrome)
    {
        string value = type switch { "date" => "2026-06-15", "time" => "09:30", "month" => "2026-06", "week" => "2026-W24", _ => "2026-06-15T09:30" };
        string html = $"<!doctype html><body style='margin:0'><input id=i type={type} value='{value}' style='font:{px.ToString(System.Globalization.CultureInfo.InvariantCulture)}px {family}'>";
        InteractivePage p = InteractivePage.Create(html, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 300 });
        double width = p.Layout.GetBoundingClientRect(Ix.Id(p, "i")).Width;
        Assert.True(Math.Abs(width - chrome) <= 1.0, $"{family} {px}px {type}: {width:0.00} against Chrome's {chrome}");
    }

    // The row of a time input, from the same Chrome 156 captures as the widths: the clock sets it, so it does not depend on the font.
    [Theory]
    [InlineData("Carlito", 12, 22.5938)]
    [InlineData("Carlito", 13.3333, 23.9844)]
    [InlineData("Carlito", 16, 26.7969)]
    [InlineData("Carlito", 20, 31)]
    [InlineData("Liberation Sans", 12, 22.5938)]
    [InlineData("Liberation Sans", 13.3333, 23.9844)]
    [InlineData("Liberation Sans", 16, 26.7969)]
    [InlineData("Liberation Sans", 20, 31)]
    public void ATimeInputIsAsTallAsChromes(string family, double px, double chrome)
    {
        string html = $"<!doctype html><body style='margin:0'><input id=i type=time value='09:30' style='font:{px.ToString(System.Globalization.CultureInfo.InvariantCulture)}px {family}'>";
        InteractivePage p = InteractivePage.Create(html, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 300 });
        double height = p.Layout.GetBoundingClientRect(Ix.Id(p, "i")).Height;
        Assert.True(Math.Abs(height - chrome) <= 0.05, $"{family} {px}px: {height:0.000} against Chrome's {chrome}");
    }

    // Chrome 156 with a valid min and max on each type, Liberation Sans 16 px: the year needs no reserve.
    [Theory]
    [InlineData("date", 120)]
    [InlineData("month", 148)]
    [InlineData("week", 137)]
    [InlineData("datetime-local", 203)]
    public void AnInputWithBothBoundsIsNarrowerAsInChrome(string type, double chrome)
    {
        (string value, string min, string max) = type switch
        {
            "date" => ("2026-06-15", "2020-01-01", "2030-12-31"),
            "month" => ("2026-06", "2020-01", "2030-12"),
            "week" => ("2026-W24", "2020-W01", "2030-W52"),
            _ => ("2026-06-15T09:30", "2020-01-01T00:00", "2030-12-31T23:59"),
        };
        string html = $"<!doctype html><body style='margin:0'><input id=i type={type} value='{value}' min='{min}' max='{max}' style='font:16px Liberation Sans'>";
        InteractivePage p = InteractivePage.Create(html, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 300 });
        double width = p.Layout.GetBoundingClientRect(Ix.Id(p, "i")).Width;
        Assert.True(Math.Abs(width - chrome) <= 1.0, $"{type} with min and max: {width:0.00} against Chrome's {chrome}");
    }
}
