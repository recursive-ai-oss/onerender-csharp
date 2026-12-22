using OneRender.Image;
using OneRender.Interaction;
using OneRender.TestSupport;
using Xunit;

namespace OneRender.Tests;

/// <summary>CSS Overflow 4 section 5: line-clamp, max-lines, continue and block-ellipsis.</summary>
public class LineClampTests
{
    private static InteractivePage Page(string body) =>
        InteractivePage.Create("<!DOCTYPE html><body style='margin:0;font:16px/20px serif'>" + body, new HtmlPageOptions(FontProviders.CreateDefault()) { Scrollbars = Layout.ScrollbarMode.Hidden });

    private static double Height(InteractivePage p, string id) => p.Layout.GetBoundingClientRect(Ix.Id(p, id)).Height;

    private const string Five = "Line 1<br>Line 2<br>Line 3<br>Line 4<br>Line 5";

    [Fact]
    public void AnIntegerShowsThatManyLines()
    {
        Assert.Equal(60, Height(Page($"<div id=c style='line-clamp:3'>{Five}</div>"), "c"));
    }

    [Fact]
    public void WithoutAClampTheBoxShowsAllLines()
    {
        Assert.Equal(100, Height(Page($"<div id=c>{Five}</div>"), "c"));
    }

    [Fact]
    public void AutoShowsTheLinesThatFitTheMaximumHeight()
    {
        Assert.Equal(80, Height(Page($"<div id=c style='line-clamp:auto;max-height:85px'>{Five}</div>"), "c"));
    }

    [Fact]
    public void AutoWithoutALimitShowsEverything()
    {
        Assert.Equal(100, Height(Page($"<div id=c style='line-clamp:auto'>{Five}</div>"), "c"));
    }

    [Fact]
    public void AnExactFitHasNoClampPoint()
    {
        Assert.Equal(60, Height(Page("<div id=c style='line-clamp:3'>Line 1<br>Line 2<br>Line 3</div>"), "c"));
    }

    [Fact]
    public void LinesInSeveralBlocksAreCountedTogether()
    {
        Assert.Equal(60, Height(Page("<div id=c style='line-clamp:3'><p style='margin:0'>a<br>b</p><p style='margin:0'>c<br>d</p></div>"), "c"));
    }

    [Fact]
    public void ABlockAfterTheClampPointHasNoFragment()
    {
        InteractivePage p = Page("<div style='line-clamp:1'><p id=a style='margin:0'>one</p><p id=b style='margin:0'>two</p></div>");
        Assert.True(p.Layout.GetBoundingClientRect(Ix.Id(p, "a")).Height > 0);
        Assert.Equal(0, p.Layout.GetBoundingClientRect(Ix.Id(p, "b")).Height);
    }

    [Theory]
    [InlineData("line-clamp:0")]
    [InlineData("line-clamp:-1")]
    [InlineData("line-clamp:2 3")]
    [InlineData("max-lines:0")]
    public void InvalidValuesAreDropped(string style)
    {
        Assert.Equal(100, Height(Page($"<div id=c style='continue:collapse;{style}'>{Five}</div>"), "c"));
    }

    [Fact]
    public void ContinueCollapseWithMaxLinesClamps()
    {
        Assert.Equal(40, Height(Page($"<div id=c style='continue:collapse;max-lines:2'>{Five}</div>"), "c"));
    }

    [Fact]
    public void AFloatAddsNoHeightToTheContainer()
    {
        // CSS Overflow 4 section 5.3.1: floats are clipped to the content edge and add no clearance.
        Assert.Equal(60, Height(Page($"<div id=c style='line-clamp:3'><div style='float:left;width:10px;height:300px'></div>{Five}</div>"), "c"));
    }

    [Fact]
    public void ARelativelyPositionedFloatKeepsItsOffsetInAClampContainer()
    {
        InteractivePage p = Page("<div style='line-clamp:2;margin:18px;padding:18px'><div id=f style='float:left;width:100px;height:300px;position:relative;top:-36px;left:-36px'></div>" + Five + "</div>");
        var r = p.Layout.GetBoundingClientRect(Ix.Id(p, "f"));
        Assert.Equal(0, r.X);
        Assert.Equal(0, r.Y);
    }

    [Fact]
    public void ARelativelyPositionedFloatBesideTextIsMovedByItsOffsets()
    {
        string o = "";
        foreach (string st in new[] { "width:100px;height:30px;position:relative;left:-5px;top:-7px", "float:left;width:100px;height:30px;position:relative;left:5px", "float:left;width:100px;height:30px;position:relative;top:5px", "float:left;width:100px;height:30px;position:relative;left:-5px;top:-7px" })
        {
            InteractivePage p = Page("<div style='display:flow-root;margin:18px;padding:18px'><div id=f style='" + st + "'></div>" + Five + "</div>");
            var r = p.Layout.GetBoundingClientRect(Ix.Id(p, "f"));
            o += r.X + "," + r.Y + ";";
        }

        // The block is the container's first child at (36,36); the floats sit beside the text there and are then shifted.
        Assert.Equal("31,29;41,36;36,41;31,29;", o);
    }

    private static string Texts(InteractivePage p)
    {
        var list = new OneRender.Painting.DisplayList();
        p.Page.Paint(list);
        var sb = new System.Text.StringBuilder();
        for (int i = 0; i < list.Count; i++)
        {
            if (list[i].Kind == OneRender.Painting.ItemKind.GlyphRun)
            {
                sb.Append(list[i].GlyphRun.Text).Append('|');
            }
        }

        return sb.ToString();
    }

    [Fact]
    public void ABlockBetweenTheTextOfAnInlineBoxStillHasLinesAfterIt()
    {
        // A block inside an inline box splits the inline box, so the text after it sits in an anonymous block of inline boxes.
        string a = Texts(Page("<div style='line-clamp:3;-webkit-box-orient:vertical'><span>\n1<br>\n2<br>\n<div>3</div>\n4<br>\n5\n</span></div>"));
        string b = Texts(Page("<div style='line-clamp:3;-webkit-box-orient:vertical'>\n1<br>\n2<br>\n<div>3</div>\n4<br>\n5\n</div>"));
        Assert.Equal(b, a);
        Assert.StartsWith("1|2|3|", a, StringComparison.Ordinal);
    }

    [Fact]
    public void ABlockEllipsisThatEndsInAClosingBracketHangsWithHangingPunctuationLast()
    {
        // CSS Overflow 4 section 4.2 and CSS Text 4 section 9.2: the block ellipsis is affected by hanging-punctuation, so its ")" hangs
        // and the text before it may fill the whole line.
        string css = "font:16px monospace;width:20ch;line-clamp:1 ')';";
        string hung = Texts(Page($"<div style=\"{css}hanging-punctuation:last\">aaaaaaaaaa bbbbbbbbb cccc dddd</div>"));
        string plain = Texts(Page($"<div style=\"{css}\">aaaaaaaaaa bbbbbbbbb cccc dddd</div>"));
        Assert.Contains("bbbbbbbbb", hung, StringComparison.Ordinal);
        Assert.DoesNotContain("bbbbbbbbb", plain, StringComparison.Ordinal);
    }

    [Fact]
    public void APreservedTabAtTheEndOfTheLastLineGoesBeforeTheBlockEllipsis()
    {
        // CSS Overflow 4 section 4.2: the ellipsis takes the place of hanging white space, so the tab is removed and the ellipsis follows the text.
        InteractivePage p = Page("<div id=c style=\"font:16px monospace;white-space:pre;tab-size:4;line-clamp:1\">ab\t\nsecond</div>");
        string t = Texts(p);
        Assert.StartsWith("ab|", t, StringComparison.Ordinal);
        Assert.DoesNotContain("second", t, StringComparison.Ordinal);
        // The ellipsis follows "ab" directly: no tab advance (2 columns here) between them.
        var list = new OneRender.Painting.DisplayList();
        p.Page.Paint(list);
        float abRight = 0, ellLeft = 0;
        for (int i = 0; i < list.Count; i++)
        {
            if (list[i].Kind != OneRender.Painting.ItemKind.GlyphRun)
            {
                continue;
            }

            if (list[i].GlyphRun.Text.ToString() == "ab")
            {
                abRight = list[i].RootBounds.Right - 4f;
            }
            else if (ellLeft == 0)
            {
                ellLeft = list[i].RootBounds.X + 4f;
            }
        }

        Assert.True(ellLeft - abRight < 12f, abRight + " " + ellLeft);
    }

    [Fact]
    public void AutoClampsBetweenTwoFlowRootsThatFollowEachOther()
    {
        // CSS Overflow 4 section 5.3.1: a point between two in-flow blocks is a clamp opportunity, and the lines inside an independent
        // formatting context are not the container's own. 4 lines (80) + the first flow-root (40) fit 120; the second does not.
        InteractivePage p = Page("<div id=c style='line-clamp:auto;max-height:120px'>1<br>2<br>3<br>4<br><div id=a style='display:flow-root'>5<br>6</div><div id=b style='display:flow-root'>7<br>8</div></div>");
        Assert.Equal(120, Height(p, "c"));
        Assert.Equal(40, Height(p, "a"));
        Assert.Equal(0, Height(p, "b"));
    }

    [Fact]
    public void AutoCountsTheFullHeightOfABlockThatClosesAtTheClampPoint()
    {
        // A block with its own height keeps it when the clamp point is inside it, so the point inside it does not fit.
        InteractivePage p = Page("<div id=c style='line-clamp:auto;max-height:120px'>1<br>2<br>3<br>4<div style='height:60px'>5<br>6</div>7</div>");
        Assert.Equal(80, Height(p, "c"));
    }
}
