using OneRender.Image;
using OneRender.Interaction;
using Xunit;

namespace OneRender.Tests;

/// <summary>The <c>overlay</c> property: top layer membership, and transitions that delay entering and leaving it (CSS Position 4 §3.3).</summary>
public class OverlayTests
{
    private static InteractivePage Page(string css)
    {
        string html = Ix.Head.Replace("</style>", "#p{display:block;width:100px;height:100px;overlay:auto}#p::backdrop{background:green}" + css + "</style>", StringComparison.Ordinal)
            + "<div id=p popover=manual></div></body></html>";
        InteractivePage p = InteractivePage.Create(html, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 300, AnimationTime = 0 });
        p.Advance(0);
        return p;
    }

    private static string Overlay(InteractivePage p) => p.GetResolvedValue(Ix.Id(p, "p"), "overlay")!;

    [Fact]
    public void OnlyTheTopLayerMakesItAuto()
    {
        InteractivePage p = Page(string.Empty);
        Assert.Equal("none", Overlay(p));
        p.ShowPopover(Ix.Id(p, "p"));
        Assert.Equal("auto", Overlay(p));
        p.HidePopover(Ix.Id(p, "p"));
        Assert.Equal("none", Overlay(p));
    }

    [Fact]
    public void ATransitionHoldsTheElementInTheTopLayerUntilItEnds()
    {
        InteractivePage p = Page("#p{transition:overlay 1s allow-discrete}");
        p.ShowPopover(Ix.Id(p, "p"));
        p.Advance(2000);
        p.HidePopover(Ix.Id(p, "p"));
        Assert.Equal("auto", Overlay(p));
        p.Advance(2500);
        Assert.Equal("auto", Overlay(p));
        p.Advance(3500);
        Assert.Equal("none", Overlay(p));
    }

    [Fact]
    public void AStepEndTransitionDelaysEnteringTheTopLayer()
    {
        InteractivePage p = Page("#p{transition:overlay 1s step-end allow-discrete}");
        p.ShowPopover(Ix.Id(p, "p"));
        Assert.Equal("none", Overlay(p));
        p.Advance(1500);
        Assert.Equal("auto", Overlay(p));
    }
}
