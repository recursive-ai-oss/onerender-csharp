using OneRender.Image;
using OneRender.Layout;
using OneRender.Style;
using Xunit;

namespace OneRender.Tests;

/// <summary>A length too large to represent (1e911px reads as infinity) is held at the limit lengths have, so the geometry built from it stays finite.</summary>
public class HugeLengthTests
{
    [Theory]
    [InlineData("<div style=\"display:flex\"><input style=\"width:1e911px\"><u style=\"width:1e911px\"></u></div>")]
    [InlineData("<div style=\"display:flex\"><i style=\"width:1e911%\"></i><i style=\"width:-1e911px\"></i></div>")]
    [InlineData("<div style=\"width:calc(1e911px + 50%);height:1e911px;margin-left:-1e911px\"><p style=\"padding:1e911px\">a</p></div>")]
    [InlineData("<div style=\"position:absolute;left:1e911px;top:-1e911px;width:1e911px\">a</div>")]
    public void GeometryStaysFinite(string body)
    {
        var page = HtmlPage.Create(
            "<!DOCTYPE html><html><head><style>body{margin:0;font:16px Liberation Sans}</style></head><body>" + body + "</body></html>",
            new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 300 });
        var stack = new Stack<Fragment>();
        stack.Push(page.Fragments.Root);
        while (stack.Count > 0)
        {
            Fragment f = stack.Pop();
            Rect r = f.BorderBox;
            Rect o = f.ScrollableOverflow;
            Assert.True(double.IsFinite(r.X + r.Y + r.Width + r.Height), "border box " + r);
            Assert.False(double.IsNaN(o.X + o.Y + o.Width + o.Height), "scrollable overflow " + o);
            for (Fragment c = f.FirstChild; !c.IsNull; c = c.NextSibling)
            {
                stack.Push(c);
            }
        }
    }

    [Fact]
    public void FromPxHoldsInfinityAtTheLimit()
    {
        Assert.Equal(33554428, Length.FromPx(double.PositiveInfinity).Value);
        Assert.Equal(-33554428, Length.FromPx(-1e300).Value);
        Assert.Equal(0, Length.FromPx(double.NaN).Value);
        Assert.Equal(33554428, Length.FromPercent(double.PositiveInfinity).Value);
    }
}
