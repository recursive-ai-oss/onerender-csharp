using OneRender.Image;
using OneRender.Layout;
using OneRender.Paged;

namespace OneRender.Tests;

// A document whose root is vertical stacks its blocks along the pages' horizontal axis, so the pages are cut across their width.
public class VerticalPaginationTests
{
    private static readonly PageGeometry Page = new(400, 300, 0, 0, 0, 0);

    private static PagedDocument Doc(string rootMode, string body) =>
        PagedDocument.Create(
            "<!DOCTYPE html><html style='writing-mode:" + rootMode + "'><head><style>html,body{margin:0}div{height:50px;break-inside:avoid}</style></head><body>" + body + "</body></html>",
            new PagedOptions(FontProviders.CreateDefault()) { DefaultPage = Page });

    private static (int Page, double X, double Y) Place(PagedDocument d, string id)
    {
        Assert.True(d.Content.Fragments.TryGetFirstBorderBox(d.Content.Document.GetElementById(id), out Rect r));
        return ((int)Math.Floor((r.X + 0.5) / d.Stride), r.X - (Math.Floor((r.X + 0.5) / d.Stride) * d.Stride), r.Y);
    }

    [Theory]
    [InlineData("vertical-lr")]
    [InlineData("vertical-rl")]
    public void BlocksThatDoNotFillTheWidthMoveToTheNextPage(string mode)
    {
        // Each block is 250 px along the block axis of a 400 px wide page and may not break, so the second cannot follow the first.
        PagedDocument d = Doc(mode, "<div id='a' style='width:250px'></div><div id='b' style='width:250px'></div>");
        Assert.Equal(2, d.PageCount);
        Assert.Equal(0, Place(d, "a").Page);
        Assert.Equal(1, Place(d, "b").Page);
        Assert.Equal(400, d.GetPage(1).ContentRegion.Width);
        Assert.Equal(300, d.GetPage(1).ContentRegion.Height);
    }

    [Fact]
    public void RightToLeftBlocksStartAtTheRightEdgeOfThePage()
    {
        PagedDocument d = Doc("vertical-rl", "<div id='a' style='width:250px'></div>");
        (int page, double x, _) = Place(d, "a");
        Assert.Equal(0, page);
        Assert.Equal(150, x, 3);
    }

    [Fact]
    public void LeftToRightBlocksStartAtTheLeftEdgeOfThePage()
    {
        PagedDocument d = Doc("vertical-lr", "<div id='a' style='width:250px'></div>");
        (int page, double x, _) = Place(d, "a");
        Assert.Equal(0, page);
        Assert.Equal(0, x, 3);
    }

    [Fact]
    public void PageNamesInsideAnOrthogonalFlowAreIgnored()
    {
        // Paged Media 3 section 7.3: the page property reaches only boxes in the page's own flow.
        PagedDocument d = Doc("vertical-rl", "<div style='writing-mode:horizontal-tb;height:auto'><div id='a' style='page:a'>a</div><div id='b' style='page:b'>b</div></div>");
        Assert.Equal(1, d.PageCount);
    }
}
