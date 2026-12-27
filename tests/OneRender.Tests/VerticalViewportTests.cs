using OneRender.Image;
using OneRender.Interaction;
using OneRender.Layout;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace OneRender.Tests;

/// <summary>Vertical writing modes where they meet the viewport: scrolling into view, the top layer and resizing.</summary>
public class VerticalViewportTests
{
    private static HtmlPageOptions Options(double width = 800, double height = 600) =>
        new(FontProviders.CreateDefault()) { ViewportWidth = width, ViewportHeight = height, Scrollbars = ScrollbarMode.Classic };

    private static Node ById(InteractivePage p, string id) => p.Page.Document.GetElementById(id);

    [Theory]
    [InlineData("vertical-rl", "ltr", -200, 200)]
    [InlineData("vertical-lr", "ltr", 200, 200)]
    [InlineData("vertical-rl", "rtl", -200, -200)]
    [InlineData("sideways-lr", "ltr", 200, -200)]
    public void ScrollIntoViewStartFollowsTheWritingModeOfTheScroller(string mode, string direction, double left, double top)
    {
        // The target is one box in from the block start and one in from the inline start of a 600px square of content.
        string html = "<!DOCTYPE html><div id=s style='writing-mode:" + mode + ";direction:" + direction + ";overflow:hidden;width:300px;height:300px'>"
            + "<div style='width:600px;height:600px;position:relative'>"
            + "<div id=t style='position:absolute;inset-block-start:200px;inset-inline-start:200px;width:200px;height:200px'></div></div></div>";
        InteractivePage p = InteractivePage.Create(html, Options());
        Assert.True(p.ScrollIntoView(ById(p, "t"), new ScrollIntoViewOptions { Block = ScrollLogicalPosition.Start, Inline = ScrollLogicalPosition.Start }));
        Assert.Equal(left, p.Layout.ScrollLeft(ById(p, "s")), 1);
        Assert.Equal(top, p.Layout.ScrollTop(ById(p, "s")), 1);
    }

    [Theory]
    [InlineData("horizontal-tb", "ltr", 0, 0)]
    [InlineData("vertical-rl", "ltr", 700, 0)]
    [InlineData("vertical-rl", "rtl", 700, 500)]
    [InlineData("vertical-lr", "ltr", 0, 0)]
    [InlineData("sideways-lr", "ltr", 0, 500)]
    public void APopoverWithAutoInsetsSitsAtTheStartOfTheInitialContainingBlock(string mode, string direction, double x, double y)
    {
        string html = "<!DOCTYPE html><html style='writing-mode:" + mode + ";direction:" + direction + "'><body style='margin:0'>"
            + "<div style='width:100px;height:100px'></div><div id=t popover style='inset:auto;margin:0;border:none;padding:0;width:100px;height:100px'></div>";
        InteractivePage p = InteractivePage.Create(html, Options());
        p.ShowPopover(ById(p, "t"));
        p.Flush();
        Rect r = p.Layout.GetBoundingClientRect(ById(p, "t"));
        Assert.Equal(x, r.X, 1);
        Assert.Equal(y, r.Y, 1);
    }

    [Theory]
    [InlineData("<div style='width:10px;height:10px'><div><div id=v style='writing-mode:vertical-rl;width:100px'>")]
    [InlineData("<div id=v style='writing-mode:vertical-rl;width:100px'>")]
    public void ResizingTheViewportRelaysOutAnOrthogonalFlow(string wrappers)
    {
        string html = "<!DOCTYPE html><body style='margin:0'>" + wrappers
            + "<div style='float:left;width:100px;height:50px'></div><div id=b style='float:left;width:100px;height:50px'></div>";
        InteractivePage p = InteractivePage.Create(MutableDocument.Parse(html), Options(300, 150));
        p.Resize(100, 50);
        p.Layout.OffsetHeight(ById(p, "v"));
        p.Resize(100, 100);
        InteractivePage fresh = InteractivePage.Create(html, Options(100, 100));
        Rect second = fresh.Layout.GetBoundingClientRect(ById(fresh, "b"));
        Assert.Equal((0d, 50d), (second.X, second.Y));
        foreach (string id in new[] { "v", "b" })
        {
            Rect want = fresh.Layout.GetBoundingClientRect(ById(fresh, id)), got = p.Layout.GetBoundingClientRect(ById(p, id));
            Assert.Equal((want.X, want.Y, want.Width, want.Height), (got.X, got.Y, got.Width, got.Height));
        }
    }

    [Fact]
    public void TextAppendedToTheRootRunsInTheModeTheBodyGivesTheViewport()
    {
        MutableDocument document = MutableDocument.Parse("<!DOCTYPE html><body style='writing-mode:vertical-rl;width:0;height:0;margin:0'>");
        InteractivePage p = InteractivePage.Create(document, Options());
        document.DocumentElement.AppendChild(document.CreateTextNode("Root text"));
        p.Flush();
        Node text = p.Page.Document.DocumentElement.LastChild;
        Rect r = p.Layout.GetRangeBoundingClientRect(text, 0, text, 9);
        Assert.True(r.Height > r.Width, r.ToString());
    }

    [Theory]
    [InlineData("horizontal-tb", 0, 300, 0, 400)]
    [InlineData("vertical-rl", -300, 0, -400, 0)]
    [InlineData("vertical-lr", 300, 0, 400, 0)]
    public void ScrollAnchoringAdjustsAlongTheBlockAxisOfTheScroller(string mode, double fromX, double fromY, double toX, double toY)
    {
        string html = "<!DOCTYPE html><body style='margin:0'><div id=s style='writing-mode:" + mode + ";overflow:scroll;width:200px;height:200px'>"
            + "<div id=first style='block-size:50px'></div><div style='block-size:1000px'>"
            + "<div style='block-size:320px'></div><div style='block-size:100px;inline-size:100px'></div></div></div>";
        MutableDocument document = MutableDocument.Parse(html);
        InteractivePage p = InteractivePage.Create(document, Options());
        p.ScrollTo(ById(p, "s"), new ScrollToOptions { Left = fromX, Top = fromY });
        p.SetAttribute(ById(p, "first"), "style", "block-size:150px");
        p.Flush();
        Assert.Equal((toX, toY), (p.Layout.ScrollLeft(ById(p, "s")), p.Layout.ScrollTop(ById(p, "s"))));
    }

    [Theory]
    [InlineData("stable")]
    [InlineData("stable both-edges")]
    public void AStableGutterOfAVerticalScrollerIsAtItsInlineEdgesOnly(string gutter)
    {
        string html = "<!DOCTYPE html><body style='margin:0'><div id=s style='writing-mode:vertical-rl;overflow:auto;scrollbar-gutter:" + gutter
            + ";width:200px;height:200px'><div id=c style='width:100px;height:100%'></div></div>";
        InteractivePage p = InteractivePage.Create(html, Options());
        Rect r = p.Layout.GetBoundingClientRect(ById(p, "c"));
        Assert.Equal(200, r.Right, 1);
        Assert.True(r.Height < 200, r.ToString());
        Assert.Equal(200, p.Layout.ClientWidth(ById(p, "s")));
    }

    [Fact]
    public void ScrollAnchoringHoldsALineOfVerticalText()
    {
        const string html = "<!DOCTYPE html><body style='margin:0'><div id=s style='writing-mode:vertical-rl;overflow:auto;width:300px;height:300px'>"
            + "<div style='width:300px'></div><div style='width:400px;font-size:16px;line-height:25px'>"
            + "<span id=more style='display:none'>a<br>b<br>c<br>d<br></span>line<br></div><div id=after style='display:none;width:300px'></div></div>";
        MutableDocument document = MutableDocument.Parse(html);
        InteractivePage p = InteractivePage.Create(document, Options());
        p.ScrollTo(ById(p, "s"), new ScrollToOptions { Left = -300 });
        p.SetAttribute(ById(p, "more"), "style", "display:inline");
        p.SetAttribute(ById(p, "after"), "style", "width:300px");
        p.Flush();
        Assert.Equal(-400, p.Layout.ScrollLeft(ById(p, "s")), 1);
    }

    [Theory]
    [InlineData("vertical-rl", -200, 200)]
    [InlineData("sideways-lr", 200, -200)]
    public void ScrollIntoViewAllowsForTheScrollbarsOfAVerticalScroller(string mode, double left, double top)
    {
        string html = "<!DOCTYPE html><div id=s style='writing-mode:" + mode + ";overflow:scroll;width:300px;height:300px'>"
            + "<div style='width:600px;height:600px;position:relative'>"
            + "<div id=t style='position:absolute;inset-block-start:200px;inset-inline-start:200px;width:200px;height:200px'></div></div></div>";
        InteractivePage p = InteractivePage.Create(html, Options());
        p.ScrollIntoView(ById(p, "t"), new ScrollIntoViewOptions { Block = ScrollLogicalPosition.Start, Inline = ScrollLogicalPosition.Start });
        Assert.Equal((left, top), (p.Layout.ScrollLeft(ById(p, "s")), p.Layout.ScrollTop(ById(p, "s"))));
    }
}
