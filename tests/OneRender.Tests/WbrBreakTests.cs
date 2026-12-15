using OneRender.Image;
using OneRender.Interaction;
using OneRender.Layout;
using RecursiveAI.OneHtml;
using System.Linq;
using Xunit;

namespace OneRender.Tests;

/// <summary>A <c>wbr</c> element is a line break opportunity whatever <c>white-space</c> says (HTML rendering; the reference browser wraps at it under nowrap and pre too).</summary>
public class WbrBreakTests
{
    private static double Height(string style, string inner)
    {
        InteractivePage page = InteractivePage.Create(
            "<!DOCTYPE html><html><head><style>body{margin:0;font:16px/20px Liberation Sans}div{width:80px;" + style + "}</style></head><body><div id=d>" + inner + "</div></body></html>",
            new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 300, ViewportHeight = 400 });
        return page.Layout.GetBoundingClientRect(Ix.Id(page, "d")).Height;
    }

    private const string Run = "<span>wbr<wbr>test<wbr>case<wbr>here<wbr>now</span>";

    [Theory]
    [InlineData("")]
    [InlineData("white-space:nowrap")]
    [InlineData("white-space:pre")]
    [InlineData("white-space:pre-wrap")]
    [InlineData("text-wrap-mode:nowrap")]
    public void AWbrBreaksTheLineInEveryWhiteSpaceMode(string style) =>
        Assert.True(Height(style, Run) >= 40, style);

    [Fact]
    public void ALiteralZeroWidthSpaceStaysPutUnderNowrap() =>
        Assert.Equal(20, Height("white-space:nowrap", "wbr&#8203;test&#8203;case&#8203;here&#8203;now"));

    [Fact]
    public void WithoutAWbrTheRunStaysOnOneLineUnderNowrap() =>
        Assert.Equal(20, Height("white-space:nowrap", "<span>wbrtestcasehere</span>"));

    private static (int Spans, int Wbrs, double[] Widths) Rects(string inner, int width = 300)
    {
        InteractivePage page = InteractivePage.Create(
            "<!DOCTYPE html><html><head><style>body{margin:0;font:16px/20px Liberation Sans}div{width:" + width + "px}</style></head><body><div id=d>" + inner + "</div></body></html>",
            new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 400 });
        var buf = new Rect[32];
        int n = page.Layout.GetClientRects(Ix.Id(page, "d").FirstChild, buf);
        int w = 0;
        foreach (Node c in Ix.Id(page, "d").FirstChild.Descendants)
        {
            if (c.IsElement && c.LocalName == "wbr")
            {
                w += page.Layout.GetClientRects(c, buf.AsSpan(n));
            }
        }

        return (n, w, buf.Take(n).Select(r => r.Width).ToArray());
    }

    [Fact]
    public void ASpanThatHoldsAWbrHasARectangleForEachRunAndEachWbrWhichHasNoneOfItsOwn()
    {
        (int spans, int wbrs, double[] widths) = Rects("<span>text<wbr>text</span>");
        Assert.Equal(3, spans);
        Assert.Equal(0, widths[1]);
        Assert.Equal(0, wbrs);
    }

    [Fact]
    public void ASpanHasARectangleForEachTextNodeAndForcedBreak()
    {
        Assert.Equal(3, Rects("<span>a<b>b</b>c</span>").Spans);
        Assert.Equal(3, Rects("<span>x<br>y</span>").Spans);
        Assert.Equal(1, Rects("<span>aa bb</span>").Spans);
    }

    [Fact]
    public void ASpanWithPaddingOrAnImageKeepsOneRectanglePerLine()
    {
        Assert.Equal(1, Rects("<span style='padding:2px'>aa<wbr>bb</span>").Spans);
        Assert.Equal(1, Rects("<span>aa<img width=5 height=5>bb</span>").Spans);
    }

    [Fact]
    public void AHyphenAddedAtABreakIsARectangleOfItsOwn() =>
        Assert.Equal(3, Rects("<span>super&shy;cali&shy;fragilistic</span>", 80).Spans);
}
