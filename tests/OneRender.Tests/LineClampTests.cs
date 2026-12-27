using System.Linq;
using System;
using OneRender.Image;
using OneRender.Interaction;
using OneRender.TestSupport;
using RecursiveAI.OneHtml.Mutation;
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

    // -webkit-line-clamp: the values below were read from Chrome 156 with the same font and width.
    private static InteractivePage Legacy(string body, string style = "overflow:hidden") => InteractivePage.Create(
        "<!DOCTYPE html><style>body{margin:0;font:16px/20px 'Liberation Sans'}.c{width:200px;display:-webkit-box;-webkit-box-orient:vertical;-webkit-line-clamp:2;" + style + "}</style>" + body,
        new HtmlPageOptions(FontProviders.CreateDefault()) { Scrollbars = Layout.ScrollbarMode.Hidden });

    private static (double X, double Y, double Width, double Height) Box(InteractivePage p, string id)
    {
        var r = p.Layout.GetBoundingClientRect(Ix.Id(p, id));
        return (Math.Round(r.X), Math.Round(r.Y), Math.Round(r.Width), Math.Round(r.Height));
    }

    [Fact]
    public void LinesPastTheWebkitClampKeepTheirRectangles()
    {
        InteractivePage p = Legacy("<div class=c id=c><span id=a>aaaa aaaa aaaa aaaa</span><br><b id=b>bbbb</b><br><span id=x>cccc <i id=i style='display:inline-block;width:10px;height:10px'></i></span><br><span id=d>dddd</span></div>");
        Assert.Equal((0, 0, 200, 40), Box(p, "c"));
        Assert.Equal((0, 41, 46, 17), Box(p, "x"));
        Assert.Equal((36, 45, 10, 10), Box(p, "i"));
        Assert.Equal((0, 61, 36, 17), Box(p, "d"));
        Assert.Equal(80, p.Layout.ScrollHeight(Ix.Id(p, "c")));
        Assert.Equal(40, p.Layout.ClientHeight(Ix.Id(p, "c")));

        // overflow: hidden keeps them out of reach of the pointer.
        Assert.Equal("html", Ix.IdOf(p.ElementFromPoint(5, 50)));
        Assert.Equal("b", Ix.IdOf(p.ElementFromPoint(5, 30)));
    }

    [Theory]
    [InlineData("overflow:hidden")]
    [InlineData("overflow:visible")]
    public void WhatTheClampSuppressesTakesNoPointer(string style)
    {
        InteractivePage p = Legacy("<div class=c><span id=a>a</span><br><span id=b>b</span><br><span id=x>c</span></div>", style);
        Assert.Equal("b", Ix.IdOf(p.ElementFromPoint(3, 30)));
        Assert.Equal("html", Ix.IdOf(p.ElementFromPoint(3, 50)));
        InteractivePage blocks = Legacy("<div class=c><div id=a>a<br>b</div><div id=x style='height:30px;background:red'></div></div>", style);
        Assert.Equal("html", Ix.IdOf(blocks.ElementFromPoint(3, 50)));
        Assert.Equal(40, Box(blocks, "x").Y);
    }

    [Fact]
    public void ABlockThatHoldsTheClampPointEndsThereAndLaterBlocksAfterTheirFirstLine()
    {
        InteractivePage p = Legacy("<div class=c id=c><div id=a>l</div><div id=b>l<br>l<br>l</div><div id=d>l<br>l</div><div id=e style='border:1px solid'><div id=f>l<br>l</div><div id=g>l<br>l</div></div></div>");
        Assert.Equal((0, 0, 200, 40), Box(p, "c"));
        Assert.Equal((0, 20, 200, 20), Box(p, "b"));
        Assert.Equal((0, 40, 200, 20), Box(p, "d"));
        Assert.Equal((0, 60, 200, 22), Box(p, "e"));
        Assert.Equal((1, 81, 198, 20), Box(p, "g"));
        Assert.Equal(60, p.Layout.ScrollHeight(Ix.Id(p, "b")));
    }

    [Fact]
    public void TheMarginsOfWhatTheClampCutsDoNotCount()
    {
        InteractivePage p = Legacy("<div class=c id=c><div id=a style='margin-bottom:9px;border-bottom:2px solid'><div style='margin-bottom:5px'>p1<br>p2<br>p3</div></div></div><div id=n>next</div>");
        Assert.Equal((0, 0, 200, 42), Box(p, "c"));
        Assert.Equal(42, Box(p, "n").Y);
        Assert.Equal(49, Box(Legacy("<div class=c id=c><div style='margin-bottom:9px'>p1<br>p2</div></div>"), "c").Height);
    }

    [Fact]
    public void TheClampLineEllipsisDoesNotMoveWordsToTheNextLine()
    {
        InteractivePage p = Legacy("<div class=c style='-webkit-line-clamp:1'><a id=a href=#>aaaa aaaa aaaa <b>bbbb bbbb bbbb</b> cccc</a> <span id=s>tail tail</span></div>");
        Assert.Equal((124, 21, 45, 17), Box(p, "s"));
    }

    [Fact]
    public void ChangesInsideAWebkitClampBoxMatchAFreshLayout()
    {
        var md = MutableDocument.Parse("<!DOCTYPE html><style>body{margin:0;font:16px/20px Liberation Sans}.c{width:200px;display:-webkit-box;-webkit-box-orient:vertical;-webkit-line-clamp:3;overflow:hidden}</style>"
            + "<div class=c><div id=a>one</div><div id=b style='margin:4px 0'>two</div><div><div id=d>three</div><div id=e>four</div></div></div><p>after</p>");
        InteractivePage p = InteractivePage.Create(md, StructuralEditEqualityTests.Options());
        var random = new Random(7);
        string[] ids = ["a", "b", "d", "e"];
        for (int step = 0; step < 40; step++)
        {
            MutableNode t = StructuralEditEqualityTests.Find(md, ids[random.Next(ids.Length)]);
            t.RemoveChild(t.FirstChild);
            t.AppendChild(md.CreateTextNode(string.Join(' ', Enumerable.Repeat("word", random.Next(1, 14)))));
            StructuralEditEqualityTests.AssertSameAsFresh(p, md, "step " + step, StructuralEditEqualityTests.Options());
        }
    }
}
