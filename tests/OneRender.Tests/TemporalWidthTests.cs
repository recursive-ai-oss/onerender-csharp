using OneRender.Image;
using OneRender.Interaction;
using OneRender.Layout;
using OneRender.TestSupport;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// The width of a date, time, month, datetime-local and week input at 12, 13.33, 16 and 20 px, against Chrome 156's (bundled fonts, both
/// families, a value set). The room after the fields grows with the font; the remaining difference is the text measure of the family.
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
        Assert.True(Math.Abs(width - chrome) <= 2.5, $"{family} {px}px {type}: {width:0.00} against Chrome's {chrome}");
    }
}
