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

    [Fact]
    public void ALinkThatLeavesItsScrollTargetGroupStopsBeingCurrent()
    {
        InteractivePage p = InteractivePage.Create(RecursiveAI.OneHtml.Mutation.MutableDocument.Parse("""
            <style>#g { scroll-target-group: auto } a:target-current { color: green } #s { overflow: auto; height: 100px } #s div { height: 100px }</style>
            <div id=g><a id=l1 href=#t1>one</a><a id=l2 href=#t2>two</a></div>
            <div id=s><div id=t1></div><div id=t2></div></div>
            """), new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 300, ViewportHeight = 200 });
        p.Flush();
        var doc = p.MutableDocument!;
        Assert.Equal(128 / 255f, Green(p, "l1"), 3);

        var body = doc.GetElementById("g").Parent;
        body.InsertBefore(doc.CreateElement("p"), body.FirstChild);
        doc.GetElementById("l1").SetAttribute("href", "");
        p.Flush();

        Assert.Equal(0, Green(p, "l1"));
    }

    private static float Green(InteractivePage p, string id)
    {
        var st = p.Page.Styled;
        return st.Styles[st.StyleOf(st.FindBySource(Ix.Id(p, id).Index).Index)].Color.G;
    }

    private static InteractivePage Page(string html) => InteractivePage.Create("<style>body{margin:0} #s::scroll-marker-group{display:flex;height:10px} div::scroll-marker{content:'x'}</style>" + html,
        new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 800, ViewportHeight = 600, Scrollbars = ScrollbarMode.Hidden });

    private static string? Current(InteractivePage p)
    {
        p.Flush();
        return p.GetScrollControls(Ix.Id(p, "s")).SingleOrDefault(c => c.Current).Element.GetAttribute("id");
    }

    // A target far ahead becomes current only once it is less than half a scrollport away.
    [Theory]
    [InlineData(400, "a")]
    [InlineData(690, "a")]
    [InlineData(710, "b")]
    public void ADistantTargetIsNotCurrentUntilItIsNear(double left, string current)
    {
        InteractivePage p = Page("<style>#s{scroll-marker-group:after;overflow:auto;width:600px;white-space:nowrap} #s>div{display:inline-block;width:100px;height:50px;margin-right:900px;vertical-align:top}</style><div id=s><div id=a></div><div id=b></div></div>");
        p.ScrollTo(Ix.Id(p, "s"), new ScrollToOptions { Left = left });
        Assert.Equal(current, Current(p));
    }

    [Theory]
    [InlineData(0, 0, "a")]
    [InlineData(100, 0, "a")]
    [InlineData(0, 100, "b")]
    public void TheBlockAxisChoosesBeforeTheInlineAxis(double left, double top, string current)
    {
        InteractivePage p = Page("<style>#s{scroll-marker-group:after;overflow:auto;width:200px;height:200px;position:relative} #s>div{position:absolute;width:50px;height:50px}</style><div id=s><span style='display:block;width:800px;height:800px'></span><div id=a style='left:100px;top:0'></div><div id=b style='left:0;top:100px'></div></div>");
        p.ScrollTo(Ix.Id(p, "s"), new ScrollToOptions { Left = left, Top = top });
        Assert.Equal(current, Current(p));
    }

    [Fact]
    public void TheElementScrolledIntoViewIsCurrentWhereItCannotBeAligned()
    {
        InteractivePage p = Page("<style>#s{scroll-marker-group:after;overflow:auto;height:200px} #s>div{height:50px}</style><div id=s><div id=a></div><div></div><div></div><div></div><div id=b><span id=in>x</span></div><div></div><div></div></div>");
        p.ScrollIntoView(Ix.Id(p, "in"), new ScrollIntoViewOptions { Block = ScrollLogicalPosition.Start });
        Assert.Equal("b", Current(p));
    }
}
