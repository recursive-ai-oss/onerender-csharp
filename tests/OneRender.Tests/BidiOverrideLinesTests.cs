using OneRender.Image;
using OneRender.Layout;
using OneRender.Style;
using OneRender.Tests.Support;
using OneRender.TestSupport;
using Xunit;

namespace OneRender.Tests;

public class BidiOverrideLinesTests
{
    private static (Pipeline P, FragmentTree F) Lay(string body)
    {
        string html = "<!DOCTYPE html><html><head><meta charset=utf-8><style>body{margin:0;font:20px/24px Liberation Mono}"
            + ".t{width:120px;white-space:pre-wrap;direction:rtl;unicode-bidi:bidi-override;text-align:left}</style></head><body>" + body + "</body></html>";
        Pipeline p = Pipeline.FromHtml(html, 800, 600);
        var f = new FragmentTree(p.Boxes);
        new BlockLayoutEngine().Layout(p.Boxes, new LayoutInput(800, double.NaN, FontProviders.ForCurrentThread()), f);
        return (p, f);
    }

    [Fact]
    public void OverrideReversesTheLinesAfterAPreservedNewline()
    {
        // CSS Writing Modes 3 section 2.4: unicode-bidi: bidi-override covers all of the container's text, including the lines a
        // preserved newline starts.
        var (p, f) = Lay("<div class=t><span id=a>xx</span> <span id=b>yy</span>\n<span id=c>xx</span> <span id=d>yy</span></div>");
        Assert.True(f.TryGetBorderBox(p.Document.GetElementById("a"), out Rect a));
        Assert.True(f.TryGetBorderBox(p.Document.GetElementById("b"), out Rect b));
        Assert.True(f.TryGetBorderBox(p.Document.GetElementById("c"), out Rect c));
        Assert.True(f.TryGetBorderBox(p.Document.GetElementById("d"), out Rect d));
        Assert.True(a.X > b.X);
        Assert.True(c.X > d.X);
    }

    [Theory]
    [InlineData("normal")]
    [InlineData("pre-wrap")]
    public void NoKernPairSpansALineBreakInAReversedRun(string whiteSpace)
    {
        // CSS Text 3 section 5.1: the space a line ends at does not pair with the next line's text. Liberation Serif kerns "L ", and in
        // painted order the first L of a reversed word stands before the space that precedes it in the text.
        const string Style = "font:100px/120px 'Liberation Serif';text-align:left";
        // The span holds the space and the word in one run; its box ends where its longer line, the word, ends (a preserved space
        // hangs past the left edge of the first line).
        var (p, f) = Lay($"<div class=t style=\"{Style};white-space:{whiteSpace};width:300px\"><span id=broken>M LLLL</span></div>"
            + $"<div class=t style=\"{Style};white-space:{whiteSpace};width:900px\"><span id=alone>LLLL</span></div>");
        Assert.True(f.TryGetBorderBox(p.Document.GetElementById("broken"), out Rect broken));
        Assert.True(f.TryGetBorderBox(p.Document.GetElementById("alone"), out Rect alone));
        Assert.True(broken.Height > 120);
        Assert.InRange(broken.X + broken.Width, alone.Width - 0.1, alone.Width + 0.1);
    }

    [Fact]
    public void ASpaceHangingAtTheLeftOfAReversedLineStaysOutsideTheLeftAlignedContent()
    {
        // CSS Text 4 section 4.3.2: the hanging space of a wrapped line lies past its end, which is the left of a reversed line.
        var (p, f) = Lay("<div class=t><span id=w>aaaa bbbb</span> cccc</div>");
        Assert.True(f.TryGetBorderBox(p.Document.GetElementById("w"), out Rect w));
        Assert.InRange(w.X, -0.5, 0.5);
    }

    [Fact]
    public void JustifiedRtlLineKeepsItsHangingSpaceOutsideTheJustifiedContent()
    {
        // UAX #9 rule L1 and CSS Text 4 section 4.3.2: the trailing preserved space takes the paragraph level, so it hangs at the left of a
        // right-to-left line while the words (one left-to-right run) reach both edges.
        var (p, f) = Lay("<div class=t style='direction:rtl;unicode-bidi:normal;text-align:justify;width:84px'><span id=a>aa</span> <span id=b>bb</span> <span id=c>ccc</span></div>");
        Assert.True(f.TryGetBorderBox(p.Document.GetElementById("a"), out Rect a));
        Assert.True(f.TryGetBorderBox(p.Document.GetElementById("b"), out Rect b));
        Assert.InRange(a.X, -0.5, 0.5);
        Assert.InRange(b.X + b.Width, 83.5, 84.5);
    }

    [Fact]
    public void BreakSpacesTabsWrapAfterEachTab()
    {
        // CSS Text 3 section 5.1: with white-space: break-spaces a break may follow every preserved space and tab.
        var (p, f) = Lay("<div style='white-space:break-spaces;width:12px'><span id=a>x</span>\t\t\t<span id=b>y</span></div>");
        Assert.True(f.TryGetBorderBox(p.Document.GetElementById("a"), out Rect a));
        Assert.True(f.TryGetBorderBox(p.Document.GetElementById("b"), out Rect b));
        Assert.True(b.Y >= a.Y + 3 * 24 - 0.5);
    }

    [Fact]
    public void JustifyLeavesTabStopsWhereTheyAre()
    {
        // CSS Text 3 section 7.3: tab stops keep lining up under justification; only the spaces after the last tab on the line stretch.
        var (p, f) = Lay("<div style='white-space:pre-wrap;width:360px;tab-size:4'><span id=a>a b\tc d\te f g</span> hhhhhhhhhhhhhhhh</div>"
            + "<div style='white-space:pre-wrap;width:360px;tab-size:4;text-align:justify'><span id=c>a b\tc d\te f g</span> hhhhhhhhhhhhhhhh</div>");
        Assert.True(f.TryGetBorderBox(p.Document.GetElementById("a"), out Rect a));
        Assert.True(f.TryGetBorderBox(p.Document.GetElementById("c"), out Rect c));
        Assert.InRange(c.X, a.X - 0.5, a.X + 0.5);
        Assert.True(c.Width >= a.Width - 0.5);
    }

    [Fact]
    public void FloatFirstOnTheLineGoesBesideTheIndentedLineNotAfterIt()
    {
        // The text-indent belongs to the line after the float, so it does not count as content the float has to fit beside.
        var (p, f) = Lay("<div style='width:100px;text-indent:50px'><span><div id=fl style='float:left;width:100px;height:50px'></div><span id=t>xx</span></span></div>");
        Assert.True(f.TryGetBorderBox(p.Document.GetElementById("fl"), out Rect fl));
        Assert.True(f.TryGetBorderBox(p.Document.GetElementById("t"), out Rect t));
        Assert.InRange(fl.Y, -0.5, 0.5);
        Assert.True(t.Y >= 50 - 0.5);
    }

    [Fact]
    public void WordSpacingPercentagesAreOfTheFontSize()
    {
        // CSS Text 3 section 8.2: a percentage word-spacing is of the font size, whatever the width of the space itself.
        var (p, f) = Lay("<div style='font:20px Liberation Mono'><span id=a style='word-spacing:100%'>a b</span><br><span id=b style='word-spacing:20px'>a b</span><br><span id=c style='word-spacing:calc(50% + 10px)'>a b</span></div>");
        Assert.True(f.TryGetBorderBox(p.Document.GetElementById("a"), out Rect a));
        Assert.True(f.TryGetBorderBox(p.Document.GetElementById("b"), out Rect b));
        Assert.True(f.TryGetBorderBox(p.Document.GetElementById("c"), out Rect c));
        Assert.InRange(a.Width, b.Width - 0.01, b.Width + 0.01);
        Assert.InRange(c.Width, b.Width - 0.01, b.Width + 0.01);
    }
}
