using OneRender.Image;
using OneRender.Interaction;
using OneRender.Layout;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// What a script reads back from the page geometry: client and scroll sizes (CSSOM View §6, §7), range rectangles (§10), table box sizes
/// (CSS Tables 3 §2) and used values of auto margins (CSSOM §9).
/// </summary>
public class ScriptGeometryTests
{
    private const string Head = "<!DOCTYPE html><html><head><style>html,body{margin:0}body{font:10px/1 Liberation Mono}</style></head><body>";

    private static InteractivePage Open(string body, string css = "", int w = 600, int h = 400) =>
        InteractivePage.Create(Head.Replace("</style>", css + "</style>", StringComparison.Ordinal) + body + "</body></html>",
            new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = w, ViewportHeight = h, Scrollbars = ScrollbarMode.Hidden });

    private static Node Id(InteractivePage p, string id) => p.Page.Document.GetElementById(id);

    // ------------------------------------------------------------------ client* of a text field

    [Theory]
    [InlineData("", 25, 5, 100, 120)]
    [InlineData("writing-mode:vertical-rl", 5, 25, 120, 100)]
    public void ClientBoxOfATextFieldLeavesOutItsInlinePadding(string mode, int left, int top, int width, int height)
    {
        // CSSOM View §6: an input clips its text at the content box in the inline axis, so the inline padding is outside client*.
        InteractivePage p = Open("<input id=i>", "input{appearance:none;box-sizing:content-box;width:100px;height:100px;border:5px solid;padding-inline:20px;padding-block:10px;" + mode + "}");
        Node i = Id(p, "i");
        Assert.Equal(left, p.Layout.ClientLeft(i));
        Assert.Equal(top, p.Layout.ClientTop(i));
        Assert.Equal(width, p.Layout.ClientWidth(i));
        Assert.Equal(height, p.Layout.ClientHeight(i));
    }

    [Fact]
    public void ClientBoxOfATextAreaIsItsPaddingBox()
    {
        InteractivePage p = Open("<textarea id=t></textarea>", "textarea{appearance:none;width:300px;height:200px;border-style:solid;border-width:10px 20px;padding:2px;box-sizing:content-box}");
        Node t = Id(p, "t");
        Assert.Equal(304, p.Layout.ClientWidth(t));
        Assert.Equal(204, p.Layout.ClientHeight(t));
        Assert.Equal(20, p.Layout.ClientLeft(t));
        Assert.Equal(10, p.Layout.ClientTop(t));
    }

    // ------------------------------------------------------------------ scrollWidth / scrollHeight

    [Theory]
    [InlineData("visible")]
    [InlineData("hidden")]
    [InlineData("auto")]
    [InlineData("clip")]
    public void ScrollSizeCountsAChildThatNegativeMarginsPullIntoTheBorder(string overflow)
    {
        // CSS Overflow 3 §2.2: the overflow area is the padding box and the border boxes of the content, never the container's own border.
        // The 100 px box sits 10 px outside the 90 px content box on each axis, so it ends at 90, inside the 10 px border.
        InteractivePage p = Open("<div id=w style='width:90px;border:10px solid #d1d1d2;overflow:" + overflow + "'><div style='margin:-10px;height:100px;width:100px'></div></div>");
        Assert.Equal(90, p.Layout.ScrollWidth(Id(p, "w")));
        Assert.Equal(90, p.Layout.ScrollHeight(Id(p, "w")));
    }

    [Theory]
    [InlineData("flow-root", 216, 201)]
    [InlineData("grid", 216, 201)]
    public void ScrollSizeOfAScrollContainerWithNegativeMargins(string display, int width, int height)
    {
        // Content box 80x80, padding 1/4/8/16 (top/right/bottom/left): the 300 px child starts 100 px before the content edge, so its border box
        // reaches 16 - 100 + 300 = 216 across and 1 - 100 + 300 = 201 down. The area gets no extra end padding for a border box.
        InteractivePage p = Open("<div id=w style='display:" + display + ";overflow:hidden;width:80px;height:80px;padding:1px 4px 8px 16px;border-width:1px 50px 40px 4px;border-style:solid'><div style='margin:-100px;height:300px;width:300px'></div></div>");
        Assert.Equal(width, p.Layout.ScrollWidth(Id(p, "w")));
        Assert.Equal(height, p.Layout.ScrollHeight(Id(p, "w")));
    }

    [Theory]
    [InlineData("hidden", "flex")]
    [InlineData("auto", "block")]
    [InlineData("scroll", "flow-root")]
    [InlineData("clip", "inline-block")]
    [InlineData("hidden", "grid")]
    [InlineData("auto", "inline-flex")]
    public void LayoutContainmentGivesTheScrollableOverflowOfAScroller(string overflow, string display)
    {
        // CSS Containment 2 section 3.2: a layout-contained box has the scrollable overflow a scroll container has, end padding included,
        // so scrollHeight and scrollWidth do not depend on whether it scrolls.
        string box(string o) => "<div id=t style='contain:layout;height:0;width:0;padding:2px;border:3px solid;display:" + display + ";overflow:" + o + "'><div style='height:2000px'></div></div>";
        InteractivePage visible = Open(box("visible"));
        InteractivePage other = Open(box(overflow));
        Assert.Equal(visible.Layout.ScrollHeight(Id(visible, "t")), other.Layout.ScrollHeight(Id(other, "t")));
        Assert.Equal(visible.Layout.ScrollWidth(Id(visible, "t")), other.Layout.ScrollWidth(Id(other, "t")));
        Assert.Equal(2004, other.Layout.ScrollHeight(Id(other, "t")));
    }

    [Theory]
    [InlineData("visible", "block")]
    [InlineData("hidden", "flex")]
    [InlineData("auto", "flow-root")]
    [InlineData("scroll", "inline-flex")]
    [InlineData("clip", "inline-block")]
    public void NegativeMarginsThatStayInsideThePaddingBoxAddNoScrollableOverflow(string overflow, string display)
    {
        // CSS Overflow 3 section 2.2: the end padding follows the margin edge of the in-flow content, so children whose negative margins pull their
        // border boxes out past the content box by less than the padding leave the scrollable area as large as the padding box.
        string css = "#t{width:20px;flex-direction:column;padding:10px 20px;overflow:" + overflow + ";display:" + display + "}#t>div{margin:-5px -7px}#t>div>div{height:20px;width:20px}";
        InteractivePage p = Open("<div id=t><div><div></div></div><div><div></div></div><div><div></div></div><div><div></div></div></div>", css);
        Node t = Id(p, "t");
        Assert.Equal(p.Layout.ClientHeight(t), p.Layout.ScrollHeight(t));
        Assert.Equal(p.Layout.ClientWidth(t), p.Layout.ScrollWidth(t));
    }

    [Fact]
    public void ScrollHeightOfAColumnFlexContainerIncludesTheBlockAxisPaddingAroundOverflowingItems()
    {
        // CSS Overflow 3 §2.2: 100 px padding, two 38 px items that overflow the 6 px content box, 100 px padding after them.
        string css = ".s{box-sizing:border-box;display:flex;flex-direction:column;overflow-y:auto;width:100px;height:206px;padding:100px 0;scrollbar-width:none}.s>div{flex-shrink:0;height:38px}";
        InteractivePage p = Open("<div class=s id=a><div></div><div></div></div><div class=s id=b style='flex-direction:column-reverse'><div></div><div></div></div>", css);
        foreach (string id in new[] { "a", "b" })
        {
            Assert.Equal(206, p.Layout.ClientHeight(Id(p, id)));
            Assert.True(p.Layout.ScrollHeight(Id(p, id)) == 276, id + " scrollHeight " + p.Layout.ScrollHeight(Id(p, id)));
        }
    }

    // ------------------------------------------------------------------ tables

    public static TheoryData<string, int, int> TableCases() => new()
    {
        { "<table id=t style='width:20px;height:30px'></table>", 20, 30 },
        { "<table id=t><caption style='width:40px;height:50px'></table>", 40, 50 },
        { "<table id=t style='width:20px;height:30px'><caption style='width:10px;height:20px'></table>", 20, 50 },
        { "<table id=t style='width:20px;height:30px'><caption style='width:40px;height:20px'></table>", 40, 50 },
        { "<table id=t style='width:20px;height:30px;padding:1px 2px 3px 4px'></table>", 20, 30 },
        { "<table id=t style='width:20px;height:30px;padding:1px 2px 3px 4px;box-sizing:content-box'></table>", 26, 34 },
        { "<table id=t style='width:20px;height:30px;border-width:1px 2px 3px 4px;border-style:solid;border-collapse:separate;box-sizing:content-box'></table>", 26, 34 },
        { "<table id=t style='width:20px;height:30px;border-width:2px 4px 6px 8px;border-style:solid;border-collapse:collapse;box-sizing:content-box'><tr><td></table>", 26, 34 },
        { "<table id=t><caption style='width:40px;height:50px;padding:1px 2px 3px 4px'></table>", 46, 54 },
        { "<table id=t><caption style='width:40px;height:50px;border-width:1px 2px 3px 4px;border-style:solid'></table>", 46, 54 },
        { "<table id=t><caption style='width:40px;height:50px;margin:1px 2px 3px 4px'></table>", 46, 54 },
        { "<table id=t style='caption-side:bottom'><caption style='width:40px;height:50px'></table>", 40, 50 },
    };

    [Theory]
    [MemberData(nameof(TableCases))]
    public void TableOffsetClientAndScrollSizesAreOfTheWrapperBox(string markup, int width, int height)
    {
        // CSS Tables 3 §2: the wrapper box holds the captions and the table grid box; the element's client box is that wrapper, which has no border.
        InteractivePage p = Open("<div id=target style='position:absolute'>" + markup + "</div>");
        Node t = Id(p, "t");
        Assert.Equal(width, p.Layout.OffsetWidth(t));
        Assert.Equal(height, p.Layout.OffsetHeight(t));
        Assert.Equal(width, p.Layout.ClientWidth(t));
        Assert.Equal(height, p.Layout.ClientHeight(t));
        Assert.Equal(width, p.Layout.ScrollWidth(t));
        Assert.Equal(height, p.Layout.ScrollHeight(t));
        Assert.Equal(0, p.Layout.ClientLeft(t));
        Assert.Equal(0, p.Layout.ClientTop(t));
        Assert.Equal(0, p.Layout.OffsetLeft(t));
        Assert.Equal(0, p.Layout.OffsetTop(t));
    }

    [Theory]
    [InlineData("border-collapse:collapse")]
    [InlineData("border:8px solid #faa")]
    public void TableClientSizeEqualsItsOffsetSizeWhateverItsBorders(string style)
    {
        InteractivePage p = Open("<table id=t style='" + style + "'><tr><td style='border:8px solid #faa'>a<td style='border:8px solid #faa'>b<tr><td style='border:8px solid #faa'>c<td style='border:8px solid #faa'>d</table>");
        Node t = Id(p, "t");
        Assert.True(p.Layout.OffsetWidth(t) > 0);
        Assert.Equal(p.Layout.OffsetWidth(t), p.Layout.ClientWidth(t));
        Assert.Equal(p.Layout.OffsetHeight(t), p.Layout.ClientHeight(t));
    }

    [Fact]
    public void TableSizesAreRightAfterAScriptInsertsThem()
    {
        MutableDocument doc = MutableDocument.Parse(Head + "<div id=target style='position:absolute'></div></body></html>");
        InteractivePage p = InteractivePage.Create(doc, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 600, ViewportHeight = 400, Scrollbars = ScrollbarMode.Hidden });
        MutableNode target = Find(doc.Root, "target");
        MutableNode copy = doc.CreateElement("table");
        copy.SetAttribute("id", "t2");
        copy.SetAttribute("style", "width:20px;height:30px");
        target.AppendChild(copy);
        Assert.Equal(20, p.Layout.OffsetWidth(copy));
        Assert.Equal(30, p.Layout.OffsetHeight(copy));
        Assert.Equal(30, p.Layout.ScrollHeight(copy));
    }

    private static MutableNode Find(MutableNode n, string id)
    {
        if (n.Kind == NodeKind.Element && n.GetAttribute("id") == id)
        {
            return n;
        }

        for (MutableNode c = n.FirstChild; !c.IsNull; c = c.NextSibling)
        {
            MutableNode r = Find(c, id);
            if (!r.IsNull)
            {
                return r;
            }
        }

        return default;
    }

    // ------------------------------------------------------------------ used auto margins

    [Fact]
    public void AutoMarginsResolveToTheirUsedValuesInBlockAndFlexLayout()
    {
        // CSSOM §9: margins resolve to the used value. A block child centres in 100 px: (100 - 20) / 2 = 40 each side. A flex item's auto margins take
        // the free space of both axes: 40 across, and (50 - 10) / 2 = 20 down.
        string css = ".c{width:100px;height:50px}span{display:block;height:4px;width:14px;margin:auto;border:3px solid blue}";
        InteractivePage p = Open("<div class=c><span id=b></span></div><div class=c style='display:flex'><span id=f></span></div>", css);
        Assert.Equal("40px", p.GetResolvedValue(Id(p, "b"), "margin-left"));
        Assert.Equal("40px", p.GetResolvedValue(Id(p, "b"), "margin-right"));
        Assert.Equal("40px", p.GetResolvedValue(Id(p, "f"), "margin-left"));
        Assert.Equal("40px", p.GetResolvedValue(Id(p, "f"), "margin-right"));
        Assert.Equal("20px", p.GetResolvedValue(Id(p, "f"), "margin-top"));
        Assert.Equal("20px", p.GetResolvedValue(Id(p, "f"), "margin-bottom"));
    }

    // ------------------------------------------------------------------ fixed boxes in scroll containers

    [Fact]
    public void AFixedBoxScrollsWithTheScrollContainerThatIsItsContainingBlock()
    {
        // CSS Position 3 §3.4 and CSS Transforms 1 §2: will-change: transform makes the outer scroller the containing block of fixed boxes, so the
        // fixed box moves with that scroller's offset (1, 2) and not with the inner ones (4, 8) and (16, 32).
        string css = ".sc{width:300px;height:300px;overflow:scroll;scrollbar-width:none}.big{width:5000px;height:5000px}.t{width:100px;height:100px}" +
                     ".acb{position:relative}.fcb{will-change:transform}";
        InteractivePage p = Open(
            "<div class='sc fcb' id=o><div class='sc acb' id=m><div class=sc id=i><div class='t' id=fx style='position:fixed'></div><div class='t' id=ab style='position:absolute'></div>" +
            "<div class='t' id=st></div><div class=big></div></div><div class=big></div></div><div class=big></div></div>", css);
        p.ScrollElementTo(Id(p, "o"), 1, 2);
        p.ScrollElementTo(Id(p, "m"), 4, 8);
        p.ScrollElementTo(Id(p, "i"), 16, 32);
        Assert.Equal(-1, p.Layout.GetBoundingClientRect(Id(p, "fx")).X, 1);
        Assert.Equal(-2, p.Layout.GetBoundingClientRect(Id(p, "fx")).Y, 1);
        Assert.Equal(-5, p.Layout.GetBoundingClientRect(Id(p, "ab")).X, 1);
        Assert.Equal(-10, p.Layout.GetBoundingClientRect(Id(p, "ab")).Y, 1);
        Assert.Equal(-21, p.Layout.GetBoundingClientRect(Id(p, "st")).X, 1);
        Assert.Equal(-42, p.Layout.GetBoundingClientRect(Id(p, "st")).Y, 1);
    }

    // ------------------------------------------------------------------ range rectangles

    // 6 px advances (Liberation Mono at 10 px), a 60 px wide box: ten characters a line.
    private static InteractivePage RangePage(string body, string css = "") =>
        Open("<div id=c style='width:60px'>" + body + "</div>", css);

    private static Rect RangeRect(InteractivePage p, Node node, int a, int b) => p.Layout.GetRangeBoundingClientRect(node, a, node, b);

    [Theory]
    [InlineData(0, 5, 30)]
    [InlineData(1, 5, 24)]
    [InlineData(0, 6, 36)]
    [InlineData(1, 6, 30)]
    [InlineData(0, 7, 42)]
    [InlineData(1, 7, 36)]
    public void ARangeOverTextAroundASoftHyphenIncludesTheHyphenOnlyWhenItEndsALine(int a, int b, int width)
    {
        // CSSOM View §10: the rectangles of the characters selected. The hyphen shown at the end of the first line belongs to the soft hyphen at offset 6.
        InteractivePage p = RangePage("<div id=t1>123456&shy;789012</div>");
        Node text = Id(p, "t1").FirstChild;
        Assert.Equal(width, RangeRect(p, text, a, b).Width, 1);
    }

    [Fact]
    public void ARangeAcrossTheLineBreakIsTwoLinesHigh()
    {
        InteractivePage p = RangePage("<div id=t1>123456&shy;789012</div><div id=t2>123456&shy;789012&shy;345678&shy;901234</div>");
        Rect r = RangeRect(p, Id(p, "t1").FirstChild, 0, 8);
        Assert.Equal(42, r.Width, 1);
        Assert.InRange(r.Height, 20, 22);
        r = RangeRect(p, Id(p, "t2").FirstChild, 0, 8);
        Assert.Equal(42, r.Width, 1);
        Assert.InRange(r.Height, 20, 22);
    }

    [Fact]
    public void ASoftHyphenThatIsNotShownHasNoWidthAndOneThatIsShownHasTheHyphensWidth()
    {
        InteractivePage p = RangePage("<div id=t3>12&shy;456&shy;789012</div>");
        Node t3 = Id(p, "t3").FirstChild;
        Assert.Equal(0, RangeRect(p, t3, 2, 3).Width, 1);
        Assert.Equal(6, RangeRect(p, t3, 6, 7).Width, 1);
    }

    [Fact]
    public void ACollapsedRangeAtANewlineIsAtTheEndOfItsLineAndTheOneAfterAtTheStartOfTheNext()
    {
        // The position of a collapsed range on a preserved line feed is the end of the first line; the next character starts the second line.
        InteractivePage p = RangePage("<div id=e style='white-space:pre'>123456\n789012</div>");
        Node text = Id(p, "e").FirstChild;
        Rect r0 = RangeRect(p, text, 0, 0), r6 = RangeRect(p, text, 6, 6), r7 = RangeRect(p, text, 7, 7);
        Assert.Equal(r0.X, r7.X, 1);
        Assert.True(r6.X > r7.X);
        Assert.Equal(r0.Y, r6.Y, 1);
        Assert.True(r6.Y < r7.Y);
    }
}
