using OneRender.Image;
using OneRender.Interaction;
using OneRender.Layout;
using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace OneRender.Tests;

/// <summary>An empty inline box keeps its client rectangle (CSSOM View).</summary>
public class EmptyInlineRectTests
{
    private static HtmlPageOptions Options() =>
        new(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 300, Scrollbars = OneRender.Layout.ScrollbarMode.Hidden };

    [Fact]
    public void AnEmptyInlineAppendedAfterShowingAPopoverHasAClientRect()
    {
        MutableDocument md = MutableDocument.Parse("<!DOCTYPE html><body></body>");
        InteractivePage p = InteractivePage.Create(md, Options());
        MutableNode body = md.Root.LastChild.LastChild;
        MutableNode popover = md.CreateElement("span");
        popover.SetAttribute("popover", "auto");
        body.AppendChild(popover);
        p.ShowPopover(p.NodeOf(popover));
        MutableNode span = md.CreateElement("span");
        body.AppendChild(span);
        var rects = new Rect[4];
        Assert.Equal(1, p.Layout.GetClientRects(p.NodeOf(span), rects));
        popover.Remove();
        Assert.Equal(1, p.Layout.GetClientRects(p.NodeOf(span), rects));
    }
}
