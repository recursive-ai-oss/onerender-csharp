using System.Linq;
using OneRender.Image;
using OneRender.Layout;
using OneRender.Paged;
using Xunit;

namespace OneRender.Tests;

/// <summary>Regression tests for fragmentation and paged-media rules: boxes placed against a multicol container, page names and sizes, page orientation.</summary>
public class PagedBreakRulesTests
{
    private static PagedDocument Doc(string html, PageGeometry? page = null) =>
        PagedDocument.Create("<!DOCTYPE html><html><head><style>html,body{margin:0}" + html, new PagedOptions(FontProviders.CreateDefault()) { DefaultPage = page ?? new PageGeometry(400, 300, 20, 20, 20, 20) });

    [Fact]
    public void AFlexItemThatDoesNotFitAPageMovesToTheNextOneAlone()
    {
        // Flexbox 1 section 12: the items of a row line are parallel flows. The page content is 100 px tall; the second item, which
        // cannot be cut, does not fit below its margin, while the first does and stays.
        const string Item = "width:50px;contain:size;";
        PagedDocument doc = Doc(
            "</style></head><body><div style='display:flex'><div id=a style='" + Item + "height:40px;margin-top:50px'></div>"
            + "<div id=b style='" + Item + "height:80px;margin-top:50px'></div></div>",
            new PageGeometry(200, 100, 0, 0, 0, 0));
        Assert.Equal(2, doc.PageCount);
    }

    [Fact]
    public void ABoxWithATopAgainstTheMulticolContainerLandsWhereTheOffsetSaysWhateverTheColumnsHold()
    {
        // The flex items are cut after the first (the third must not start a column), so column 0 holds only 50 px of content.
        // The absolutely positioned box has top: 50px against the container: it belongs in column 0, 50 px down, not at the top of column 1.
        PositioningTests.Lay l = PositioningTests.Run(
            "<div style='columns:4;column-fill:auto;column-gap:0;height:100px;width:100px;position:relative'>"
            + "<div style='display:flex;flex-direction:column;width:25px'><div style='height:50px'></div><div style='height:50px'></div><div style='height:300px;break-before:avoid'></div></div>"
            + "<div id='a' style='position:absolute;height:50px;width:25px;top:50px;left:0'></div></div>");
        Rect a = l["a"];
        Assert.Equal(0, a.X, 2);
        Assert.Equal(50, a.Y, 2);
    }

    [Fact]
    public void OverflowOfAFixedHeightBoxDoesNotMoveTheBreakAndContinuesInTheNextColumn()
    {
        // Break 3 5.1: the 150 px child overflows its 70 px parent, so the break goes between the parent and the next box (at 70),
        // not at the column end. The overflow then fills the rest of column 0 and carries on at the top of column 1.
        PositioningTests.Lay l = PositioningTests.Run(
            "<div style='columns:2;column-fill:auto;column-gap:0;height:100px;width:100px;position:relative'>"
            + "<div style='height:70px'><div id='o' style='height:150px'></div></div>"
            + "<div><div style='margin-top:60px'><div style='height:50px'></div><div id='g' style='height:50px'></div></div></div></div>");
        Assert.Equal(50, l["g"].Y, 2);
        Assert.Equal(50, l["g"].X, 2);
    }

    [Fact]
    public void ATrailingMarginDoesNotShortenTheColumnsOfAFixedHeightContainer()
    {
        // Multicol 1 section 7.1: with column-fill: auto the columns are as tall as the container; the margin after the last box is
        // not part of the space the content has to fit in. Boxes 1 and 2 (50 px high, 50 px margin) share the first column.
        PositioningTests.Lay l = PositioningTests.Run(
            "<div style='columns:3;column-fill:auto;column-gap:50px;width:400px;height:150px'>"
            + "<div style='margin-bottom:50px;height:50px'></div><div id='b' style='margin-bottom:50px;height:50px'></div>"
            + "<div id='c' style='margin-bottom:50px;height:50px'></div><div style='margin-bottom:50px;height:50px'></div></div>");
        Assert.Equal(100, l["b"].Y, 2);
        Assert.Equal(0, l["c"].Y, 2);
    }

    [Fact]
    public void ABlockLevelAbsoluteBoxAfterTextStartsAtTheStartEdge()
    {
        // CSS2 10.3.7 with 9.7: the hypothetical box of a div is a block, so it begins at the container's left edge, not after the text.
        PositioningTests.Lay l = PositioningTests.Run("<div style='position:relative;width:300px'>some text<div id='b' style='position:absolute'>x</div><span id='s' style='position:absolute'>y</span></div>");
        Assert.Equal(0, l["b"].X, 2);
        Assert.True(l["b"].Y >= 10, "the block begins below the line of text: " + l["b"]);
        Assert.True(l["s"].X > 10, "an inline-level box stays on the line, after the text: " + l["s"]);
    }

    [Fact]
    public void BoxesWithContentButNoHeightDoNotForcePageNameBreaks()
    {
        // Paged Media 3 7.2: b, c and d have no block size, so they do not start pages of their own; the page name change a to e does.
        PagedDocument d = Doc("div{line-height:1.5}</style></head><body><div style='page:a'>a</div><div style='page:b;height:0'>b</div><div style='page:c;height:0;padding-left:2em'>c</div><div style='page:e'>e</div><div style='page:f'>f</div>");
        Assert.Equal(3, d.PageCount);
    }

    [Fact]
    public void AnEmptyNamedBoxStillStartsAPage()
    {
        PagedDocument d = Doc("</style></head><body><div style='page:a'>a</div><div style='page:c'><div style='display:none'>c</div></div><div style='page:b'>b</div>");
        Assert.Equal(3, d.PageCount);
    }

    [Fact]
    public void NegativePageMarginsMakeAPageAreaLargerThanThePage()
    {
        PagedDocument d = Doc("@page{size:300px;margin:-20px}</style></head><body><div style='height:340px;border:0'>x</div>");
        Assert.Equal(1, d.PageCount);
        PageGeometry g = d.GetPage(0).Geometry;
        Assert.Equal(340, g.ContentWidth, 2);
        Assert.Equal(340, g.ContentHeight, 2);

        // Auto margins take what is left, which is negative here.
        PagedDocument a = Doc("@page{size:300px;width:340px;height:340px;margin:auto}</style></head><body><div style='height:340px'>x</div>");
        Assert.Equal(1, a.PageCount);
        Assert.Equal(-20, a.GetPage(0).Geometry.MarginLeft, 2);
    }

    [Theory]
    [InlineData("rotate-right", 90)]
    [InlineData("rotate-left", 270)]
    [InlineData("upright", 0)]
    public void PageOrientationIsCarriedOnTheGeometry(string value, int degrees)
    {
        PagedDocument d = Doc("@page{size:300px 200px;page-orientation:" + value + "}</style></head><body><div>x</div>");
        Assert.Equal(degrees, d.GetPage(0).Geometry.Rotation);
        Assert.Equal(300, d.GetPage(0).Geometry.Width);
    }

    [Fact]
    public void LinesTallerThanThePageContinueThroughEveryPageTheirOverflowReaches()
    {
        // Break 3 section 5.1: a line taller than the fragmentainer cannot be split, so it overflows and the overflow
        // takes the following pages; three 200 px lines on a 100 px page are 6 pages, with the last one reaching only its end.
        PagedDocument d = Doc("div{line-height:200px;font-size:10px}</style></head><body><div>a<br>b<br>c</div>", new PageGeometry(140, 140, 20, 20, 20, 20));
        Assert.Equal(6, d.PageCount);
    }

    [Fact]
    public void ChildrenThatOverflowTheirParentOfferNoBreakBetweenThemSoAnAvoidedBreakMovesTheParent()
    {
        // Break 3 section 3: the second child of the 10 px box starts below the box's bottom edge, so there is no break between the children;
        // the box has to travel with the avoid-before box that follows it, and both start the second column.
        PositioningTests.Lay l = PositioningTests.Run(
            "<div style='columns:2;column-gap:0;column-fill:auto;height:150px;width:100px;position:relative'>"
            + "<div style='height:50px'></div><div style='height:50px'></div>"
            + "<div id='a' style='height:10px'><div style='height:20px'></div><div style='height:20px'></div></div>"
            + "<div id='b' style='break-before:avoid;break-inside:avoid;height:90px'></div></div>");
        Assert.Equal(50, l["a"].X, 2);
        Assert.Equal(0, l["a"].Y, 2);
        Assert.Equal(10, l["b"].Y, 2);
    }

    [Fact]
    public void AFloatThatStartsBelowTheLastLineAndDoesNotFitGoesToTheNextFragmentainer()
    {
        PositioningTests.Lay l = PositioningTests.Run(
            "<div style='columns:2;column-fill:auto;column-gap:0;width:100px;height:100px'><div style='height:70px'></div>"
            + "<div id='f' style='float:left;width:50px;height:50px'></div><div style='height:10px'></div></div>");
        // The float cannot be cut; it moves to the second column instead of overflowing the first.
        Assert.Equal(50, l["f"].X, 2);
        Assert.Equal(0, l["f"].Y, 2);
    }

    [Fact]
    public void ABlockThatStartsOnAWiderPageIsLaidOutAtThatPagesWidth()
    {
        // Paged Media 3 section 7: a named page can have its own size. The first box starts on a 100 px wide page, the second on a 300 px wide one;
        // its 50% width is half of its own page, and the page regions are as wide as the pages.
        PagedDocument d = Doc("@page{size:100px 50px;margin:0}@page wide{size:300px 50px}</style></head><body><div style='height:10px'>a</div><div id='w' style='page:wide;width:50%;height:10px'>b</div>");
        Assert.Equal(2, d.PageCount);
        Assert.Equal(100, d.GetPage(0).ContentRegion.Width, 2);
        Assert.Equal(300, d.GetPage(1).ContentRegion.Width, 2);
        Assert.True(d.Content.Fragments.TryGetBorderBox(d.Content.Document.GetElementById("w"), out Rect r));
        Assert.Equal(150, r.Width, 2);
    }

    [Fact]
    public void ABreakInsideAnAbsoluteBoxThatIsTheOnlyContentMakesAnotherPage()
    {
        // Break 3 section 5.1: an absolutely positioned box is fragmented with the pages, so its forced break starts page 2.
        PagedDocument d = Doc("@page{size:100px;margin:0}</style></head><body><div style='position:absolute'><div>a</div><div style='break-before:page'>b</div></div>");
        Assert.Equal(2, d.PageCount);
    }

    [Fact]
    public void AnAvoidBoxTallerThanTheColumnOnlyThroughItsMinimumHeightIsNotCutAndStartsTheNextColumn()
    {
        // Break 3 section 3.3: the empty blocks are 40 px high in 30 px columns. The first overflows into the second column; the second starts
        // the column after it (the break before it is allowed) and carries on from there.
        PositioningTests.Lay l = PositioningTests.Run(
            "<div style='columns:3;column-gap:0;column-fill:auto;width:300px;height:30px'>"
            + "<div id='a' style='break-inside:avoid;min-height:40px'></div><div id='b' style='break-inside:avoid;min-height:40px'></div></div>");
        Assert.Equal(0, l["a"].X, 2);
        Assert.Equal(200, l["b"].X, 2);
        Assert.Equal(0, l["b"].Y, 2);
    }
}
