using OneRender.Interaction;
using OneRender.Layout;
using RecursiveAI.OneHtml;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// Inline layout, static positions and hit testing where the reference browser's answers were measured on small pages:
/// edges of split right-to-left boxes (CSS2 §8.1, §9.4.2), containing blocks of split inline boxes (CSS2 §10.1), phantom lines
/// (CSS Inline 3 §2.2), raised and lowered text (CSS2 §10.8.1), stacking contexts for hit testing and the viewport edge of
/// <c>elementFromPoint</c> (CSSOM View).
/// </summary>
public class BrowserMatchingLayoutTests
{
    private const string Reset = "body{margin:0;font:16px/20px Arial,sans-serif}";

    private static InteractivePage Page(string style, string body, int w = 1280, int h = 800) =>
        InteractivePage.Create(
            "<!DOCTYPE html><html><head><style>" + Reset + style + "</style></head><body>" + body + "</body></html>",
            new HtmlPageOptions(OneRender.Image.FontProviders.CreateDefault()) { ViewportWidth = w, ViewportHeight = h, Scrollbars = ScrollbarMode.Hidden });

    private static ElementBox Box(InteractivePage p, string path)
    {
        foreach (ElementBox b in p.Page.ElementBoxes())
        {
            if (b.Path == path)
            {
                return b;
            }
        }

        throw new Xunit.Sdk.XunitException("no box at " + path);
    }

    private static Node At(InteractivePage p, string path)
    {
        Node n = p.Page.Document.DocumentElement;
        foreach (string part in path.Split('/')[1..])
        {
            n = n.FirstElementChild;
            for (int i = int.Parse(part, System.Globalization.CultureInfo.InvariantCulture); i > 0; i--)
            {
                n = n.NextElementSibling;
            }
        }

        return n;
    }

    private static void Near(double expected, double actual, double tolerance = 0.1) => Assert.True(Math.Abs(expected - actual) <= tolerance, $"expected {expected}, got {actual}");

    [Fact]
    public void EdgesOfASplitRightToLeftBoxSitOnTheirPhysicalSides()
    {
        // The start edge of a right-to-left box is its right side and the end edge its left, also when the text in it runs left to right:
        // the first line ends with the right edge and its margin, the last starts with the left edge and its margin.
        InteractivePage p = Page(
            "p{margin:0 0 10px;width:260px}.s{padding:2px 6px 2px 10px;margin:0 20px 0 4px;border:2px solid #36c;border-right-width:3px}",
            "<p style='direction:rtl'>rtl <span class=s>wrapping inline box in right to left text here</span> end</p>");
        var rects = new Rect[8];
        int n = p.Layout.GetClientRects(At(p, "0/1/0/0"), rects);
        Assert.Equal(2, n);
        Near(23.77, rects[0].X);
        Near(216.23, rects[0].Width);
        Near(240, rects[0].X + rects[0].Width);
        Near(128.81, rects[1].X);
        Near(100.05, rects[1].Width);
    }

    [Fact]
    public void BoxesInsideASplitInlineTakeTopAndLeftFromTheFirstFragmentAndBottomAndRightFromTheLast()
    {
        // The last fragment ends left of where the first begins: the containing block has no width and sits at the first fragment's left.
        InteractivePage p = Page(
            "p{width:300px;margin:0}.a{position:absolute;width:40px;height:20px}",
            "<p>text inline more text that wraps <span style='position:relative'>another span that wraps lines<span class=a style='right:0;top:0'></span></span></p>");
        var rects = new Rect[4];
        Assert.Equal(2, p.Layout.GetClientRects(At(p, "0/1/0/0"), rects));
        ElementBox a = Box(p, "0/1/0/0/0");
        Near(rects[0].X - 40, a.X);
        Near(rects[0].Y, a.Y);
    }

    [Fact]
    public void StaticPositionInALeftToRightRunOfARightToLeftBlockIsTheLeftEdge()
    {
        // "rtl " and the text after the box are one left-to-right run, right-aligned: the box's left edge is where the run has got to.
        InteractivePage p = Page(
            "p{width:300px;margin:0;direction:rtl;position:relative}.a{position:absolute;width:40px;height:20px}",
            "<p>rtl <span class=a></span> static position text</p>");
        ElementBox a = Box(p, "0/1/0/0");
        // "rtl " is 17.78 px wide and the whole line 144.98: right-aligned, the run starts at 155.02 and the box's left edge is after "rtl ".
        Near(a.X, 172.83);
    }

    [Theory]
    [InlineData("text-indent:-99px", "<span class=a></span>", -99, 0)]
    [InlineData("text-indent:-99px", "<div class=a></div>", 0, 0)]
    [InlineData("text-indent:50px", "<span class=a></span>abcd", 50, 0)]
    [InlineData("text-indent:50px hanging", "abcd<br><span class=a></span>", 50, 18)]
    [InlineData("text-indent:50px", "<div></div><span class=a></span>", 50, 0)]
    [InlineData("text-indent:50px;text-align:right", "<span class=a></span>", 250, 0)]
    [InlineData("text-indent:50px;text-align:center", "<span class=a></span>", 150, 0)]
    [InlineData("text-indent:10%", "<span class=a></span>", 20, 0)]
    [InlineData("text-indent:50px;direction:rtl", "<span class=a></span>", 149, 0)]
    [InlineData("text-indent:50px;direction:rtl", "<span class=a></span>abcd", 149, 0)]
    [InlineData("text-indent:-50px;text-align:right", "<span class=a></span>abcd", 165, 0)]
    public void TheStaticPositionOfAnInlineBoxFirstOnItsLineFollowsTextIndent(string style, string content, double x, double y)
    {
        // Chrome's positions, relative to the 200px block: a box that was inline before positioning is indented as the line is.
        InteractivePage p = Page("section{position:relative;width:200px;font:16px/18px 'Liberation Sans'}.a{position:absolute;width:1px;height:1px}",
            "<section><div style='" + style + "'>" + content + "</div></section>");
        int last = content.Contains("<br>", StringComparison.Ordinal) || content.StartsWith("<div></div>", StringComparison.Ordinal) ? 1 : 0;
        ElementBox a = Box(p, "0/1/0/0/" + last);
        Near(x, a.X, 1);
        Near(y, a.Y, 1);
    }

    [Theory]
    [InlineData("<span class=a></span>", 30)]
    [InlineData("ab<span class=a></span>", 23)]
    [InlineData("<div style='height:10px'></div><span class=a></span>", 35)]
    [InlineData("<div class=a></div>", 30)]
    public void TheStaticPositionInAButtonMovesWithItsCenteredContent(string content, double y)
    {
        InteractivePage p = Page("button{position:relative;width:60px;height:60px;padding:0;border:0;font:14px/14px 'Liberation Sans'}.a{position:absolute;width:1px;height:1px}",
            "<button>" + content + "</button>");
        int child = content.StartsWith("<div style", StringComparison.Ordinal) ? 1 : 0;
        Near(y, Box(p, "0/1/0/" + child).Y, 1);
    }

    [Fact]
    public void AWhiteSpaceOnlyInlineIsABoxOfNoSizeAndTheBlockCollapsesThrough()
    {
        InteractivePage p = Page("p{margin:0 0 6px;width:200px}", "<p>x</p><p><span>  </span></p><p>   </p>");
        ElementBox span = Box(p, "0/1/1/0");
        Near(0, span.Width);
        Near(0, span.Height);
        Near(26, span.Y);
        // The margins of the empty paragraphs join the first one's and leave through the bottom of the body.
        Near(20, Box(p, "0/1").Height);
        Near(26, Box(p, "0/1/2").Y);
    }

    [Fact]
    public void RaisedAndLoweredTextKeepsTheInheritedLineHeight()
    {
        // sub and sup size the line with the line-height of the paragraph (20px here), not with `normal`.
        InteractivePage p = Page("p{margin:0;width:500px}", "<p>t<sub>sub</sub>t<sup>sup</sup></p>");
        Near(30.5156, Box(p, "0/1/0").Height, 0.05);
        Near(2, Box(p, "0/1/0/1").Y);
    }

    [Fact]
    public void LeadingAboveARaisedBoxIsNotPartOfTheBoxesBelowIt()
    {
        InteractivePage p = Page("p{margin:0;font-size:20px;line-height:30px}", "<p id=p>aaa <em>bb</em> ff <sup>sup</sup></p>");
        // The line grew upwards for the raised box, so a point near the top of the line is above the em's content area.
        Assert.Equal("p", Ix.IdOf(p.ElementFromPoint(42, 5)));
        Assert.Equal("em", Ix.IdOf(p.ElementFromPoint(42, 20)));
    }

    [Fact]
    public void IsolationMakesAStackingContextForHitTesting()
    {
        InteractivePage p = Page(
            ".p{width:120px;height:80px;margin:10px}.n{width:60px;height:60px;position:relative;z-index:-1}",
            "<div class=p id=a style='isolation:isolate'><div class=n id=n></div></div>");
        // The negative z-index child stays inside the isolated parent and is painted over its background, so it is the one hit.
        Assert.Equal("n", Ix.IdOf(p.ElementFromPoint(30, 30)));
    }

    [Fact]
    public void PointsRoundingToTheFarEdgeOfTheViewportAreOutside()
    {
        InteractivePage p = Page("", "<div id=a style='height:3000px'></div>", 400, 300);
        Assert.Equal("a", Ix.IdOf(p.ElementFromPoint(399, 299)));
        Assert.Equal("a", Ix.IdOf(p.ElementFromPoint(399.4, 5)));
        Assert.True(p.ElementFromPoint(399.5, 5).IsNull);
        Assert.True(p.ElementFromPoint(5, 299.9).IsNull);
        Assert.True(p.ElementFromPoint(-0.5, -0.5).IsNull);
        Assert.Equal("a", Ix.IdOf(p.ElementFromPoint(0, 0)));
    }

    [Fact]
    public void AnInlineSplitByABlockHasABoxAsWideAsItsContainer()
    {
        // CSS2 §9.2.1.1: the pieces of the inline sit in anonymous blocks; the element's box spans them (measured: 200 wide in a 200px block).
        InteractivePage p = Page("", "<div style='width:200px'><span>before<div style='width:50px;height:10px'></div>after</span></div>");
        ElementBox span = Box(p, "0/1/0/0");
        Assert.Equal(200, span.Width, 1);
    }

    [Fact]
    public void AnInlineThatIsNotSplitKeepsItsOwnWidth()
    {
        InteractivePage p = Page("", "<div style='width:200px'><span>word</span></div>");
        Assert.True(Box(p, "0/1/0/0").Width < 100);
    }

    [Fact]
    public void APointPastTheVisualEndOfARightToLeftLineIsAtItsLogicalEnd()
    {
        // The last word of the paragraph (abc) sits at the visual left; a point left of it is after the whole text, not before abc.
        InteractivePage p = Page("", "<p style='margin:0;width:200px;direction:rtl'>\u05e9\u05dc\u05d5\u05dd \u05e2\u05d5\u05dc\u05dd abc</p>");
        Assert.True(p.CaretPositionFromPoint(10, 10, out _, out int offset));
        Assert.Equal(13, offset);
        Assert.True(p.CaretPositionFromPoint(199, 10, out _, out int right));
        Assert.True(right <= 1);
    }

    [Fact]
    public void ASpaceBeforeAWbrAtTheEndOfALineIsRemoved()
    {
        // CSS Text 3 §4.1.2: collapsible spaces at the end of a line are removed; a wbr and a forced break add no visible content after them.
        InteractivePage p = Page("", "<p><i>ab</i> <wbr> <br>x</p>");
        double end = Box(p, "0/1/0/0").X + Box(p, "0/1/0/0").Width;
        Near(end, Box(p, "0/1/0/1").X);
        Near(end, Box(p, "0/1/0/2").X);
    }

    [Fact]
    public void AnInlineSplitByAnEmptyBlockDoesNotSpanTheContainer()
    {
        // CSSOM View getBoundingClientRect: an empty rectangle, such as a block with no height, does not count after the first.
        InteractivePage p = Page("", "<div style='width:200px'><span>ab<div style='width:50px;height:0'></div></span></div>");
        Assert.True(Box(p, "0/1/0/0").Width < 100);
    }
}
