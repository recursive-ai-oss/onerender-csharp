using OneRender.Interaction;
using Xunit;

namespace OneRender.Tests;

/// <summary>A fixed box of the top layer stays with the viewport when the page scrolls, with everything in it.</summary>
public class TopLayerScrollTests
{
    [Theory]
    [InlineData("")]
    [InlineData("autofocus")]
    public void WhatIsInAFixedPopoverStaysWithTheViewportOfAScrolledPage(string focus)
    {
        InteractivePage p = Ix.Page(
            "<div id=pop popover style='margin:0;inset:auto;top:10px;left:10px;border:0;padding:0'><div id=a tabindex=0 " + focus + ">x</div></div>", 500, 300,
            "body{width:2000px;height:2000px}");
        p.ScrollViewportTo(600, 800);
        p.ShowPopover(Ix.Id(p, "pop"));
        p.Flush();
        Layout.Rect box = p.Layout.GetBoundingClientRect(Ix.Id(p, "a"));
        Assert.Equal((10, 10), (box.X, box.Y));
        Assert.Equal((600, 800), (p.Page.Scroll.ViewportX, p.Page.Scroll.ViewportY));
    }
}
