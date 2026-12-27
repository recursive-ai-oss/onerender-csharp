using OneRender.Image;
using OneRender.Interaction;
using OneRender.Layout;
using Xunit;

namespace OneRender.Tests;

/// <summary><c>text-justify</c>: where a justified line takes its extra space (CSS Text 3 section 7.3).</summary>
public class TextJustifyTests
{
    // The distance between the left edges of the last two of three spans on a 200px justified line.
    private static double[] Lefts(string style, string a, string b, string c)
    {
        InteractivePage page = InteractivePage.Create(
            "<!DOCTYPE html><html><head><style>body{margin:0;font:16px/20px Liberation Sans}div{width:200px;text-align-last:justify;" + style
            + "}</style></head><body><div><span id=a>" + a + "</span><span id=b>" + b + "</span><span id=c>" + c + "</span></div></body></html>",
            new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 300, ViewportHeight = 400 });
        Rect last = page.Layout.GetBoundingClientRect(Ix.Id(page, "c"));
        return [page.Layout.GetBoundingClientRect(Ix.Id(page, "b")).X, last.X + last.Width];
    }

    [Theory]
    [InlineData("text-justify:inter-character", "a", "b", "c")]
    [InlineData("text-justify:distribute", "a", "b", "c")]
    [InlineData("", "\u6587", "\u5B57", "\u6587")]
    public void SpaceGoesBetweenCharactersAndNoneAfterTheLast(string style, string a, string b, string c)
    {
        double[] at = Lefts(style, a, b, c);
        Assert.InRange(at[0], 80, 120);
        Assert.Equal(200, at[1], 0.5);
    }

    [Theory]
    [InlineData("", "a", "b", "c")]
    [InlineData("text-justify:inter-word", "\u6587", "\u5B57", "\u6587")]
    public void WithoutAPlaceForItTheLineIsNotStretched(string style, string a, string b, string c) =>
        Assert.True(Lefts(style, a, b, c)[1] < 100);
}
