using System.Linq;
using OneRender.Image;
using OneRender.Interaction;
using OneRender.Layout;
using OneRender.TestSupport;
using RecursiveAI.OneHtml;
using Xunit;

namespace OneRender.Tests;

/// <summary>Focus, keys and selection when a scroll marker is activated (CSS Overflow 5 sections 3.1.6, 3.1.8 and 3.1.9).</summary>
public class ScrollMarkerFocusTests
{
    private static InteractivePage Open(string mode, string extra = "") => InteractivePage.Create($$"""
        <style>
          body { margin: 0 }
          #s { scroll-marker-group: before {{mode}}; overflow: auto; width: 200px; height: 100px; white-space: nowrap; }
          #s::scroll-marker-group { display: flex; height: 20px; }
          #s div { display: inline-block; width: 200px; height: 80px; vertical-align: top; {{extra}} }
          #s div::scroll-marker { content: ""; display: inline-block; width: 20px; height: 20px; }
        </style>
        <div id=s><div id=a>text</div><div id=b></div><div id=c></div></div>
        """, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 300, ViewportHeight = 200, Scrollbars = ScrollbarMode.Hidden });

    private static void Click(InteractivePage p, double x, double y)
    {
        p.HandlePointer(Ix.Move(x, y));
        p.HandlePointer(Ix.Down(x, y));
        p.HandlePointer(Ix.Up(x, y));
    }

    private static void Key(InteractivePage p, string key)
    {
        p.HandleKey(new KeyInput { Key = key, Code = key, Down = true });
        p.HandleKey(new KeyInput { Key = key, Code = key, Down = false });
    }

    private static double Left(InteractivePage p) => p.Layout.ScrollLeft(Ix.Id(p, "s"));

    private static string? FocusedMarker(InteractivePage p) =>
        p.GetScrollControls(Ix.Id(p, "s")).SingleOrDefault(c => c.Focused) is { Kind: ScrollControlKind.Marker } marker ? marker.Element.GetAttribute("id") : null;

    [Fact]
    public void InLinksModeAClickScrollsAndLeavesNothingFocused()
    {
        InteractivePage p = Open("links");
        Click(p, 30, 10);

        Assert.Equal(200, Left(p));
        Assert.True(p.FocusedElement.IsNull);
        Assert.Null(FocusedMarker(p));
    }

    [Fact]
    public void InTabsModeAClickedMarkerHasTheFocusAndAClickScrollsBackToIt()
    {
        InteractivePage p = Open("tabs");
        Click(p, 10, 10);

        Assert.Equal(Ix.Id(p, "s"), p.FocusedElement);
        Assert.Equal("a", FocusedMarker(p));

        p.ScrollTo(Ix.Id(p, "s"), new ScrollToOptions { Left = 40 });
        Click(p, 10, 10);
        Assert.Equal(0, Left(p));
        Assert.Equal("a", FocusedMarker(p));
    }

    [Fact]
    public void ArrowKeysMoveAroundTheMarkersOfATabsGroup()
    {
        InteractivePage p = Open("tabs");
        Click(p, 10, 10);

        Key(p, "ArrowRight");
        Assert.Equal(("b", 200.0), (FocusedMarker(p), Left(p)));
        Key(p, "ArrowUp");
        Assert.Equal(("a", 0.0), (FocusedMarker(p), Left(p)));
        Key(p, "ArrowLeft");
        Assert.Equal(("c", 400.0), (FocusedMarker(p), Left(p)));
        Key(p, "ArrowDown");
        Assert.Equal(("a", 0.0), (FocusedMarker(p), Left(p)));
    }

    [Fact]
    public void TheFocusFollowsTheCurrentMarkerWhenTheContainerScrolls()
    {
        InteractivePage p = Open("tabs");
        Click(p, 10, 10);
        p.ScrollTo(Ix.Id(p, "s"), new ScrollToOptions { Left = 200 });
        p.Flush();

        Assert.Equal("b", FocusedMarker(p));
    }

    [Fact]
    public void ATabsGroupIsOneTabStop()
    {
        InteractivePage p = Open("tabs");
        Key(p, "Tab");
        Assert.Equal("a", FocusedMarker(p));
        Key(p, "Tab");
        Assert.Equal(Ix.Id(p, "s"), p.FocusedElement);
        Assert.Null(FocusedMarker(p));
    }

    [Fact]
    public void APressOnAMarkerClearsTheSelection()
    {
        InteractivePage p = Open("links");
        p.SetBaseAndExtent(Ix.Id(p, "a"), 0, Ix.Id(p, "a"), 1);
        Click(p, 10, 10);

        Assert.True(p.DocumentSelection.AnchorNode.IsNull);
    }

    [Fact]
    public void AMarkerAlignsItsElementAsTheElementSnaps()
    {
        InteractivePage p = Open("links", "margin-right: 0; width: 150px; scroll-snap-align: none end;");
        Click(p, 30, 10);

        Assert.Equal(100, Left(p));
    }
}
