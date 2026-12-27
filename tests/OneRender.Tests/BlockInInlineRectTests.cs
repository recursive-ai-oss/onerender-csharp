using OneRender.Image;
using OneRender.Interaction;
using OneRender.Layout;
using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace OneRender.Tests;

/// <summary>An inline box that a block splits covers the block (CSS2 section 9.2.1.1, CSSOM View getBoundingClientRect).</summary>
public class BlockInInlineRectTests
{
    private static InteractivePage Page(MutableDocument md) => InteractivePage.Create(
        md,
        new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 300, Scrollbars = OneRender.Layout.ScrollbarMode.Hidden });

    private static MutableNode Body(MutableDocument md) => md.Root.LastChild.LastChild;

    [Theory]
    [InlineData("<img style='display:block;width:100px;height:80px'>", 80)]
    [InlineData("<span style='display:block;width:18px;height:18px'></span>", 18)]
    [InlineData("<i><div style='height:4px'></div></i>", 4)]
    public void TheBoundingRectOfAnInlineCoversTheBlockInsideIt(string content, double height)
    {
        MutableDocument md = MutableDocument.Parse("<!DOCTYPE html><body style=margin:0><a>" + content + "</a>");
        InteractivePage p = Page(md);
        Assert.Equal(new Rect(0, 0, 400, height), p.Layout.GetBoundingClientRect(p.NodeOf(Body(md).FirstChild)));
    }

    [Fact]
    public void TheEmptyPiecesAreRectsAndTheOffsetBoxCoversTheBlock()
    {
        MutableDocument md = MutableDocument.Parse("<!DOCTYPE html><body style=margin:0><a><img style='display:block;width:100px;height:80px'></a>");
        InteractivePage p = Page(md);
        var a = p.NodeOf(Body(md).FirstChild);
        var rects = new Rect[4];
        Assert.Equal(3, p.Layout.GetClientRects(a, rects));
        Assert.Equal(new Rect(0, 0, 400, 80), rects[1]);
        Assert.Equal(400, p.Layout.OffsetWidth(a));
        Assert.Equal(80, p.Layout.OffsetHeight(a));
    }

    [Fact]
    public void TextAfterABlockImageInAnInlineFollowsTheImage()
    {
        MutableDocument md = MutableDocument.Parse("<!DOCTYPE html><body style=margin:0><span>x<img style='display:block;width:10px;height:80px'><b>y</b></span>");
        InteractivePage p = Page(md);
        MutableNode b = Body(md).FirstChild.LastChild;
        Assert.True(p.Layout.GetBoundingClientRect(p.NodeOf(b)).Y >= 80);
    }
}
