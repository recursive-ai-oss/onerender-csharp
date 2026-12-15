using System.Linq;
using OneRender.Image;
using OneRender.Interaction;
using OneRender.Layout;
using OneRender.TestSupport;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Css;
using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// The page APIs a script runtime needs: observer geometry, scrolling, resolved values, the viewport and the document selection. Expected values
/// come from Resize Observer §3, Intersection Observer §3.2, CSSOM View §7, CSS Scroll Snap 1, CSSOM §9 and the Selection API; where the
/// specification leaves a value to the user agent (smooth scrolling time, the proximity threshold) the test says so.
/// </summary>
public class ScriptRuntimeApiTests
{
    private static HtmlPageOptions Hidden(int w = 300, int h = 200) =>
        new(FontProviders.CreateDefault()) { ViewportWidth = w, ViewportHeight = h, Scrollbars = ScrollbarMode.Hidden };

    private static (MutableDocument Doc, InteractivePage Page) Mutable(string body, string style = "", int w = 300, int h = 200)
    {
        MutableDocument md = MutableDocument.Parse(Ix.Head.Replace("</style>", style + "</style>", StringComparison.Ordinal) + body + "</body></html>");
        return (md, InteractivePage.Create(md, Hidden(w, h)));
    }

    private static MutableNode Find(MutableDocument md, string id)
    {
        var stack = new Stack<MutableNode>();
        stack.Push(md.Root);
        while (stack.Count > 0)
        {
            MutableNode n = stack.Pop();
            if (n.Kind == NodeKind.Element && n.GetAttribute("id") == id)
            {
                return n;
            }

            for (MutableNode c = n.LastChild; !c.IsNull; c = c.PreviousSibling)
            {
                stack.Push(c);
            }
        }

        return default;
    }

    private static Node In(Node root, string id)
    {
        foreach (Node d in root.Descendants)
        {
            if (d.IsElement && d.GetAttribute("id") == id)
            {
                return d;
            }
        }

        return default;
    }

    // ------------------------------------------------------------------ Resize Observer

    private const string Padded = "<div id=a style='width:100px;height:50px;padding:5px 10px;border:2px solid #000'></div><span id=i>inline</span><div id=n style='display:none'></div>";

    [Fact]
    public void ResizeObservationGivesContentAndBorderBoxesAndTheContentRectOrigin()
    {
        InteractivePage p = Ix.Page(Padded);
        Assert.True(p.Layout.GetResizeObservation(Ix.Id(p, "a"), out ResizeObservation o));
        // box-sizing: border-box (Ix.Head): the border box is 100 x 50; border 2 and padding 10 / 5 leave 76 x 36.
        Assert.Equal(new ObservedSize(100, 50), o.BorderBox);
        Assert.Equal(new ObservedSize(76, 36), o.ContentBox);
        Assert.Equal(10, o.ContentLeft);
        Assert.Equal(5, o.ContentTop);
        Assert.Equal(new ObservedSize(76, 36), o.DevicePixelContentBox);
    }

    [Fact]
    public void ANeverReportedObservationIsActiveEvenAtSizeZeroAndQuietOnceReported()
    {
        InteractivePage p = Ix.Page(Padded);
        // Resize Observer §3.1: lastReportedSizes starts at (-1, -1), so an element with no box still reports once, as 0 by 0.
        Assert.False(p.Layout.GetResizeObservation(Ix.Id(p, "n"), out ResizeObservation none));
        Assert.Equal(new ObservedSize(0, 0), none.ContentBox);
        Assert.True(none.IsActive(ResizeObserverBox.ContentBox, ObservedSize.NeverReported));
        Assert.False(none.IsActive(ResizeObserverBox.ContentBox, none.ContentBox));
        // A non-replaced inline box has no size of its own.
        Assert.False(p.Layout.GetResizeObservation(Ix.Id(p, "i"), out _));
        p.Layout.GetResizeObservation(Ix.Id(p, "a"), out ResizeObservation o);
        ObservedSize last = o.Of(ResizeObserverBox.BorderBox);
        Assert.False(o.IsActive(ResizeObserverBox.BorderBox, last));
        Assert.True(o.IsActive(ResizeObserverBox.ContentBox, last));
    }

    [Fact]
    public void TheDevicePixelContentBoxSnapsEachEdgeToTheGrid()
    {
        MutableDocument md = MutableDocument.Parse(Ix.Head + Padded + "</body></html>");
        InteractivePage p = InteractivePage.Create(md, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 300, ViewportHeight = 200, DevicePixelRatio = 2, Scrollbars = ScrollbarMode.Hidden });
        Assert.True(p.Layout.GetResizeObservation(Find(md, "a"), out ResizeObservation o));
        Assert.Equal(new ObservedSize(76, 36), o.ContentBox);
        Assert.Equal(new ObservedSize(152, 72), o.DevicePixelContentBox);
    }

    [Fact]
    public void ClassicScrollbarsTakeTheirGutterFromTheContentBox()
    {
        InteractivePage p = InteractivePage.Create(Ix.Head + "<div id=s style='width:100px;height:100px;overflow:scroll'><div style='height:300px'></div></div></body></html>",
            new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 300, ViewportHeight = 200, Scrollbars = ScrollbarMode.Classic });
        p.Layout.GetResizeObservation(Ix.Id(p, "s"), out ResizeObservation o);
        Assert.Equal(new ObservedSize(100, 100), o.BorderBox);
        Assert.Equal(new ObservedSize(85, 85), o.ContentBox);
    }

    [Fact]
    public void GatheringSeesEditsMadeBeforeItAndReportsOnlyWhatChanged()
    {
        (MutableDocument md, InteractivePage p) = Mutable("<div id=a style='width:100px;height:50px'></div><div id=b style='width:60px;height:20px'></div>");
        MutableNode[] targets = [Find(md, "a"), Find(md, "b")];
        ResizeObserverBox[] boxes = [ResizeObserverBox.BorderBox, ResizeObserverBox.ContentBox];
        ObservedSize[] last = [ObservedSize.NeverReported, ObservedSize.NeverReported];
        var current = new ResizeObservation[2];
        var active = new int[2];
        Assert.Equal(2, p.Layout.GatherResizeObservations(targets, boxes, last, current, active));
        last[0] = current[0].Of(boxes[0]);
        last[1] = current[1].Of(boxes[1]);
        Assert.Equal(0, p.Layout.GatherResizeObservations(targets, boxes, last, current, active));

        // The edit is committed by the read itself (CSSOM View §6: a layout read sees every earlier edit).
        targets[1].SetAttribute("style", "width:90px;height:20px");
        Assert.Equal(1, p.Layout.GatherResizeObservations(targets, boxes, last, current, active));
        Assert.Equal(1, active[0]);
        Assert.Equal(new ObservedSize(90, 20), current[1].ContentBox);
    }

    [Fact]
    public void ObservingAnElementInsideAClosedShadowRootWorks()
    {
        InteractivePage p = Ix.Page("<div id=host><template shadowrootmode=closed><div id=inner style='width:70px;height:30px'></div></template></div>");
        Node inner = In(Ix.Id(p, "host").ShadowRoot, "inner");
        Assert.True(p.Layout.GetResizeObservation(inner, out ResizeObservation o));
        Assert.Equal(new ObservedSize(70, 30), o.BorderBox);
    }

    [Fact]
    public void ReadingResizeObservationsAllocatesNothing()
    {
        (MutableDocument md, InteractivePage p) = Mutable("<div id=a style='width:100px;height:50px'></div><div id=b style='width:60px;height:20px'></div>");
        MutableNode[] targets = [Find(md, "a"), Find(md, "b")];
        ResizeObserverBox[] boxes = [ResizeObserverBox.BorderBox, ResizeObserverBox.DevicePixelContentBox];
        ObservedSize[] last = [new(100, 50), new(60, 20)];
        var current = new ResizeObservation[2];
        var active = new int[2];
        LayoutQueries q = p.Layout;
        Allocation.AssertZero(() => q.GatherResizeObservations(targets, boxes, last, current, active), "gathering resize observations", warmup: 4, iterations: 100);
    }

    // ------------------------------------------------------------------ Intersection Observer

    private const string Tall = "<div style='height:100px'></div><div id=t style='height:50px;width:80px'></div><div style='height:1000px'></div>";

    private static IntersectionResult Intersect(InteractivePage p, Node target, Node root = default, IntersectionMargin rootMargin = default, IntersectionMargin scrollMargin = default)
    {
        p.Layout.ComputeIntersection(target, root, in rootMargin, in scrollMargin, out IntersectionResult r);
        return r;
    }

    [Fact]
    public void ATargetInsideTheViewportIntersectsFully()
    {
        InteractivePage p = Ix.Page(Tall, 300, 200);
        IntersectionResult r = Intersect(p, Ix.Id(p, "t"));
        Assert.True(r.IsIntersecting);
        Assert.Equal(1, r.IntersectionRatio);
        Assert.Equal(new Rect(0, 100, 80, 50), r.TargetRect);
        Assert.Equal(new Rect(0, 0, 300, 200), r.RootBounds);
        Assert.Equal(r.TargetRect, r.IntersectionRect);
    }

    [Fact]
    public void ScrollingClipsTheTargetToTheViewportAndTheRatioFollows()
    {
        InteractivePage p = Ix.Page(Tall, 300, 200);
        p.ScrollViewport(new ScrollToOptions { Top = 130 });
        IntersectionResult r = Intersect(p, Ix.Id(p, "t"));
        Assert.True(r.IsIntersecting);
        Assert.Equal(new Rect(0, -30, 80, 50), r.TargetRect);
        Assert.Equal(new Rect(0, 0, 80, 20), r.IntersectionRect);
        Assert.Equal(0.4, r.IntersectionRatio, 6);
        Assert.Equal(1, r.ThresholdIndex([0, 0.5, 1])); // the first threshold above 0.4 is 0.5
        p.ScrollViewport(new ScrollToOptions { Top = 300 });
        r = Intersect(p, Ix.Id(p, "t"));
        Assert.False(r.IsIntersecting);
        Assert.Equal(0, r.IntersectionRatio);
        Assert.Equal(default, r.IntersectionRect);
        Assert.Equal(new Rect(0, -200, 80, 50), r.TargetRect);
    }

    [Fact]
    public void ARootMarginGrowsTheRootAndEdgeContactCountsAsIntersecting()
    {
        InteractivePage p = Ix.Page(Tall, 300, 200);
        p.ScrollViewport(new ScrollToOptions { Top = 250 });
        Assert.True(IntersectionMargin.TryParse("100px", out IntersectionMargin margin));
        // The target spans -150..-100; the root now spans -100..300, so they touch along one edge (Intersection Observer §3.2.10).
        IntersectionResult r = Intersect(p, Ix.Id(p, "t"), default, margin);
        Assert.Equal(new Rect(-100, -100, 500, 400), r.RootBounds);
        Assert.True(r.IsIntersecting);
        Assert.Equal(0, r.IntersectionRatio);
        Assert.Equal(0, r.IntersectionRect.Height);
        Assert.False(Intersect(p, Ix.Id(p, "t")).IsIntersecting);
    }

    [Fact]
    public void AClippingAncestorCutsTheTargetAndAFullyClippedOneDoesNotIntersect()
    {
        InteractivePage p = Ix.Page("<div style='height:30px;overflow:hidden'><div id=a style='height:60px'></div></div><div id=c style='height:30px;overflow:hidden'><div id=b style='margin-top:40px;height:10px'></div></div>", 300, 200);
        IntersectionResult a = Intersect(p, Ix.Id(p, "a"));
        Assert.True(a.IsIntersecting);
        Assert.Equal(0.5, a.IntersectionRatio, 6);
        Assert.Equal(new Rect(0, 0, 300, 30), a.IntersectionRect);
        IntersectionResult b = Intersect(p, Ix.Id(p, "b"));
        Assert.False(b.IsIntersecting);
        Assert.Equal(new Rect(0, 70, 300, 10), b.TargetRect);
        // A scrollMargin grows the scroll container's clip (Intersection Observer §2.2): 15 px more shows the top half of the 40..50 box.
        Assert.True(IntersectionMargin.TryParse("15px", out IntersectionMargin scroll));
        IntersectionResult grown = Intersect(p, Ix.Id(p, "b"), default, default, scroll);
        Assert.True(grown.IsIntersecting);
        Assert.Equal(0.5, grown.IntersectionRatio, 6);
    }

    [Fact]
    public void AnElementRootClipsToItsPaddingAreaAndFollowsItsScroll()
    {
        InteractivePage p = Ix.Page("<div id=r style='margin:50px;width:100px;height:100px;overflow:auto'><div style='height:300px'><div id=in style='margin-top:150px;height:20px'></div></div></div><div id=out style='height:10px'></div>", 300, 400);
        Node root = Ix.Id(p, "r");
        IntersectionResult r = Intersect(p, Ix.Id(p, "in"), root);
        Assert.Equal(new Rect(50, 50, 100, 100), r.RootBounds);
        Assert.False(r.IsIntersecting);
        p.ScrollTo(root, new ScrollToOptions { Top = 120 });
        r = Intersect(p, Ix.Id(p, "in"), root);
        Assert.True(r.IsIntersecting);
        Assert.Equal(new Rect(50, 80, 100, 20), r.TargetRect);
        Assert.Equal(1, r.IntersectionRatio);
        // Not a descendant of the root in the containing block chain: nothing intersects.
        IntersectionResult outside = Intersect(p, Ix.Id(p, "out"), root);
        Assert.False(outside.IsIntersecting);
        Assert.Equal(default, outside.TargetRect);
    }

    [Fact]
    public void AClosedShadowTreeIsClippedByItsHost()
    {
        InteractivePage p = Ix.Page("<div id=host style='height:30px;overflow:hidden'><template shadowrootmode=closed><div id=inner style='height:60px'></div></template></div>");
        IntersectionResult r = Intersect(p, In(Ix.Id(p, "host").ShadowRoot, "inner"));
        Assert.True(r.IsIntersecting);
        Assert.Equal(0.5, r.IntersectionRatio, 6);
    }

    [Fact]
    public void ATargetWithoutABoxDoesNotIntersect()
    {
        InteractivePage p = Ix.Page("<div id=n style='display:none'></div>");
        IntersectionResult r = Intersect(p, Ix.Id(p, "n"));
        Assert.False(r.IsIntersecting);
        Assert.Equal(default, r.TargetRect);
    }

    [Theory]
    [InlineData("", true, 0, 0, 0, 0)]
    [InlineData("10px", true, 10, 10, 10, 10)]
    [InlineData("10px 20px", true, 10, 20, 10, 20)]
    [InlineData("1px 2px 3px", true, 1, 2, 3, 2)]
    [InlineData("1px 2px 3px 4px", true, 1, 2, 3, 4)]
    [InlineData("0 0", true, 0, 0, 0, 0)]
    [InlineData("10", false, 0, 0, 0, 0)]
    [InlineData("5em", false, 0, 0, 0, 0)]
    [InlineData("1px 2px 3px 4px 5px", false, 0, 0, 0, 0)]
    public void RootMarginTextFollowsTheMarginShorthand(string text, bool ok, double t, double r, double b, double l)
    {
        Assert.Equal(ok, IntersectionMargin.TryParse(text, out IntersectionMargin m));
        if (ok)
        {
            Assert.Equal(new IntersectionMargin(t, r, b, l), m);
        }
    }

    [Fact]
    public void PercentRootMarginIsOfTheRootWidthOnTheSidesAndTheHeightOnTopAndBottom()
    {
        Assert.True(IntersectionMargin.TryParse("10%", out IntersectionMargin m));
        InteractivePage p = Ix.Page(Tall, 300, 200);
        IntersectionResult r = Intersect(p, Ix.Id(p, "t"), default, m);
        Assert.Equal(new Rect(-30, -20, 360, 240), r.RootBounds);
    }

    // Values read from Chrome 149 (headless, a 800 x 257 viewport) for the same margins; the specification text says width for every side,
    // Chrome uses the height for top and bottom and truncates each resolved side to whole pixels toward zero.
    [Theory]
    [InlineData("0px 0px 50% 0px", 0, 0, 800, 385)]
    [InlineData("50% 0px 0px 0px", 0, -128, 800, 385)]
    [InlineData("0px 50% 0px 0px", 0, 0, 1200, 257)]
    [InlineData("10%", -80, -25, 960, 307)]
    [InlineData("-50% 0px 0px 0px", 0, 128, 800, 129)]
    [InlineData("0.5px 0px 0px 0px", 0, 0, 800, 257)]
    [InlineData("0px 0px 0px -33.3%", 266, 0, 534, 257)]
    [InlineData("0px 0px 10.7px 0px", 0, 0, 800, 267)]
    [InlineData("10.5%", -84, -26, 968, 309)]
    public void RootMarginMatchesTheReferenceBrowser(string text, double x, double y, double w, double h)
    {
        Assert.True(IntersectionMargin.TryParse(text, out IntersectionMargin m));
        InteractivePage p = Ix.Page("<div id=t style='height:100px;width:200px;margin-top:50px'></div>", 800, 257);
        Assert.Equal(new Rect(x, y, w, h), Intersect(p, Ix.Id(p, "t"), default, m).RootBounds);
    }

    [Fact]
    public void ThresholdIndexIsTheFirstThresholdAboveTheRatio()
    {
        double[] thresholds = [0, 0.25, 0.5, 1];
        InteractivePage p = Ix.Page(Tall, 300, 200);
        Assert.Equal(4, Intersect(p, Ix.Id(p, "t")).ThresholdIndex(thresholds));
        p.ScrollViewport(new ScrollToOptions { Top = 130 });
        Assert.Equal(2, Intersect(p, Ix.Id(p, "t")).ThresholdIndex(thresholds));
    }

    [Fact]
    public void ComputingIntersectionsAllocatesNothing()
    {
        (MutableDocument md, InteractivePage p) = Mutable("<div id=c style='height:30px;overflow:hidden'><div id=a style='height:60px'></div></div>");
        MutableNode a = Find(md, "a");
        LayoutQueries q = p.Layout;
        var rm = new IntersectionMargin(5, 5, 5, 5);
        Allocation.AssertZero(() => q.ComputeIntersection(a, default, in rm, in rm, out _), "computing an intersection", warmup: 4, iterations: 100);
    }

    // ------------------------------------------------------------------ scrolling

    private const string Scroller = "<div id=s style='width:100px;height:100px;overflow:auto'><div style='height:1000px;width:300px'></div></div><div style='height:2000px'></div>";

    private static List<string> Log(InteractivePage p, Node target, params string[] types)
    {
        var log = new List<string>();
        foreach (string t in types)
        {
            p.Events.AddEventListener(EventTarget.Of(target), t, e => log.Add(e.Type));
        }

        return log;
    }

    [Fact]
    public void ScrollToMovesAScrollContainerClampsAndFiresScrollThenScrollend()
    {
        InteractivePage p = Ix.Page(Scroller, 300, 200);
        Node s = Ix.Id(p, "s");
        List<string> log = Log(p, s, "scroll", "scrollend");
        Assert.True(p.ScrollTo(s, new ScrollToOptions { Top = 300 }));
        Assert.Equal(300, p.Layout.ScrollTop(s));
        Assert.Equal(["scroll", "scrollend"], log);
        log.Clear();
        Assert.False(p.ScrollTo(s, new ScrollToOptions { Top = 300 }));
        Assert.Empty(log);
        // The scrolling area is 1000 - 100 tall: the position clamps (CSSOM View §7).
        Assert.True(p.ScrollTo(s, new ScrollToOptions { Top = 5000, Left = 20 }));
        Assert.Equal(900, p.Layout.ScrollTop(s));
        Assert.Equal(20, p.Layout.ScrollLeft(s));
        Assert.True(p.ScrollBy(s, new ScrollToOptions { Top = -100 }));
        Assert.Equal(800, p.Layout.ScrollTop(s));
        Assert.Equal(20, p.Layout.ScrollLeft(s));
        // A missing axis stays; NaN counts as 0.
        Assert.True(p.ScrollTo(s, new ScrollToOptions { Left = double.NaN }));
        Assert.Equal(0, p.Layout.ScrollLeft(s));
        Assert.Equal(800, p.Layout.ScrollTop(s));
    }

    [Fact]
    public void DeferredScrollEventsWaitForTheDrainAndCoalescePerTarget()
    {
        InteractivePage p = Ix.Page(Scroller, 300, 200);
        Node s = Ix.Id(p, "s");
        List<string> log = Log(p, s, "scroll", "scrollend");
        p.DeferScrollEvents = true;
        Assert.True(p.ScrollTo(s, new ScrollToOptions { Top = 100 }));
        Assert.True(p.ScrollTo(s, new ScrollToOptions { Top = 200 }));
        Assert.Empty(log);
        Assert.Equal(2, p.PendingScrollEventCount);
        Assert.Equal(2, p.DispatchPendingScrollEvents());
        Assert.Equal(["scroll", "scrollend"], log);
        Assert.Equal(0, p.PendingScrollEventCount);
        Assert.Equal(0, p.DispatchPendingScrollEvents());
    }

    [Fact]
    public void ScrollingTheViewportFiresTheEventsAtTheDocument()
    {
        InteractivePage p = Ix.Page(Scroller, 300, 200);
        var log = new List<string>();
        p.Events.AddEventListener(p.DocumentTarget, "scroll", e => log.Add("scroll:" + e.Bubbles));
        p.Events.AddEventListener(p.DocumentTarget, "scrollend", e => log.Add("scrollend:" + e.Bubbles));
        Assert.True(p.ScrollViewport(new ScrollToOptions { Top = 500 }));
        Assert.Equal(500, p.Layout.ScrollTop(p.Page.Document.DocumentElement));
        Assert.Equal(["scroll:True", "scrollend:True"], log);
        Assert.True(p.ScrollViewportBy(new ScrollToOptions { Top = 100 }));
        Assert.Equal(600, p.Layout.ScrollTop(p.Page.Document.DocumentElement));
        // The root element scrolls the viewport too.
        Assert.True(p.ScrollTo(p.Page.Document.DocumentElement, new ScrollToOptions { Top = 0 }));
        Assert.Equal(0, p.Layout.ScrollTop(p.Page.Document.DocumentElement));
    }

    [Fact]
    public void ScrollingAnElementThatDoesNotScrollDoesNothing()
    {
        InteractivePage p = Ix.Page("<div id=d style='height:50px'>x</div>" + Scroller, 300, 200);
        Assert.False(p.ScrollTo(Ix.Id(p, "d"), new ScrollToOptions { Top = 10 }));
        Assert.False(p.ScrollTo(default(Node), new ScrollToOptions { Top = 10 }));
    }

    [Fact]
    public void SmoothScrollingRunsOnTheHostClockAndEndsWithOneScrollend()
    {
        InteractivePage p = Ix.Page(Scroller, 300, 200);
        Node s = Ix.Id(p, "s");
        List<string> log = Log(p, s, "scroll", "scrollend");
        Assert.True(p.ScrollTo(s, new ScrollToOptions { Top = 400, Behavior = ScrollBehavior.Smooth }));
        Assert.True(p.IsScrollAnimating);
        Assert.True(p.IsAnimating);
        Assert.Equal(0, p.Layout.ScrollTop(s));
        Assert.Empty(log);
        // UA-defined timing (CSSOM View leaves it open): 25 ms per square root of the distance, 500 ms for 400 px, smoothstep easing.
        Assert.Equal(InputOutcome.None, p.Advance(1000) & InputOutcome.Scrolled);
        InputOutcome o = p.Advance(1250);
        Assert.NotEqual(InputOutcome.None, o & InputOutcome.Scrolled);
        Assert.Equal(200, p.Layout.ScrollTop(s), 6);
        Assert.DoesNotContain("scrollend", log);
        p.Advance(1600);
        Assert.Equal(400, p.Layout.ScrollTop(s));
        Assert.False(p.IsScrollAnimating);
        Assert.Equal(1, log.Count(e => e == "scrollend"));
        Assert.Equal("scrollend", log[^1]);
        p.Advance(5000);
        Assert.Equal(1, log.Count(e => e == "scrollend"));
    }

    [Fact]
    public void ScrollBehaviorSmoothInCssAppliesToAutoAndInstantOverridesIt()
    {
        InteractivePage p = Ix.Page(Scroller, 300, 200, "#s{scroll-behavior:smooth}");
        Node s = Ix.Id(p, "s");
        Assert.True(p.ScrollTo(s, new ScrollToOptions { Top = 100 }));
        Assert.Equal(0, p.Layout.ScrollTop(s));
        Assert.True(p.IsScrollAnimating);
        // A new scroll of the same box ends the one in flight (CSSOM View §7).
        Assert.True(p.ScrollTo(s, new ScrollToOptions { Top = 700, Behavior = ScrollBehavior.Instant }));
        Assert.False(p.IsScrollAnimating);
        Assert.Equal(700, p.Layout.ScrollTop(s));
        p.Advance(10000);
        Assert.Equal(700, p.Layout.ScrollTop(s));
        Assert.Equal("smooth", p.GetResolvedValue(s, "scroll-behavior"));
    }

    [Fact]
    public void AWheelTurnEndsASmoothScrollOfTheSameBox()
    {
        InteractivePage p = Ix.Page(Scroller, 300, 200);
        Node s = Ix.Id(p, "s");
        p.ScrollTo(s, new ScrollToOptions { Top = 900, Behavior = ScrollBehavior.Smooth });
        p.Advance(0);
        p.Advance(100);
        double mid = p.Layout.ScrollTop(s);
        Assert.InRange(mid, 1, 899);
        p.HandleWheel(new WheelInput { X = 50, Y = 50, DeltaY = 20, Time = 101 });
        Assert.False(p.IsScrollAnimating);
        Assert.Equal(mid + 20, p.Layout.ScrollTop(s), 6);
    }

    [Fact]
    public void AMandatorySnapContainerRestsOnTheNearestSnapPosition()
    {
        const string body = "<div id=s style='width:100px;height:100px;overflow:auto;scroll-snap-type:y mandatory'><div class=k></div><div class=k></div><div class=k></div><div class=k></div></div>";
        const string css = ".k{height:100px;scroll-snap-align:start}";
        InteractivePage p = Ix.Page(body, 300, 200, css);
        Node s = Ix.Id(p, "s");
        Assert.True(p.ScrollTo(s, new ScrollToOptions { Top = 130 }));
        Assert.Equal(100, p.Layout.ScrollTop(s));
        Assert.True(p.ScrollTo(s, new ScrollToOptions { Top = 160 }));
        Assert.Equal(200, p.Layout.ScrollTop(s));
        // scrollBy has an intended direction (CSS Scroll Snap 1 §6.1): it takes the nearest snap position ahead, so 40 px from the
        // top reaches the second position instead of snapping back to the first.
        p.ScrollTo(s, new ScrollToOptions { Top = 0 });
        Assert.True(p.ScrollBy(s, new ScrollToOptions { Top = 40 }));
        Assert.Equal(100, p.Layout.ScrollTop(s));
        p.ScrollTo(s, new ScrollToOptions { Top = 0 });
        Assert.True(p.ScrollBy(s, new ScrollToOptions { Top = 60 }));
        Assert.Equal(100, p.Layout.ScrollTop(s));
    }

    [Fact]
    public void ProximitySnappingOnlyCapturesNearbyPositions()
    {
        const string body = "<div id=s style='width:100px;height:100px;overflow:auto;scroll-snap-type:y proximity'><div class=k></div><div class=k></div><div class=k></div></div>";
        InteractivePage p = Ix.Page(body, 300, 200, ".k{height:100px;scroll-snap-align:start}");
        Node s = Ix.Id(p, "s");
        // The threshold is UA-defined (CSS Scroll Snap 1 §4.1); the engine uses a third of the snapport.
        p.ScrollTo(s, new ScrollToOptions { Top = 130 });
        Assert.Equal(100, p.Layout.ScrollTop(s));
        p.ScrollTo(s, new ScrollToOptions { Top = 150 });
        Assert.Equal(150, p.Layout.ScrollTop(s));
    }

    [Fact]
    public void ScrollPaddingAndScrollMarginMoveTheSnapPosition()
    {
        const string body = "<div id=s style='width:100px;height:100px;overflow:auto;scroll-snap-type:y mandatory;scroll-padding-top:10px'><div class=k></div><div class=k id=m style='scroll-margin-top:5px'></div><div class=k></div></div>";
        InteractivePage p = Ix.Page(body, 300, 200, ".k{height:100px;scroll-snap-align:start}");
        Node s = Ix.Id(p, "s");
        // First area: 0 - 0 margin - 10 padding = -10, clamped to 0. Second: 100 - 5 - 10 = 85.
        // (The second area, 105 px with its margin, is larger than the 90 px snapport, so positions 85..105 all keep it covering
        // (CSS Scroll Snap 1 §5.2.2) and 90 would stay; 80 is outside that range and snaps to 85.)
        p.ScrollTo(s, new ScrollToOptions { Top = 80 });
        Assert.Equal(85, p.Layout.ScrollTop(s));
    }

    [Fact]
    public void CenterAndEndSnapAlignments()
    {
        const string body = "<div id=s style='width:100px;height:100px;overflow:auto;scroll-snap-type:y mandatory'><div style='height:100px;scroll-snap-align:center'></div><div style='height:40px;scroll-snap-align:center'></div><div style='height:100px;scroll-snap-align:end'></div></div>";
        InteractivePage p = Ix.Page(body, 300, 200);
        Node s = Ix.Id(p, "s");
        // The 40 px box at 100..140 centered in a 100 px port: 120 - 50 = 70; the last one ends at 240 and aligns its end: 240 - 100 = 140.
        p.ScrollTo(s, new ScrollToOptions { Top = 75 });
        Assert.Equal(70, p.Layout.ScrollTop(s));
        p.ScrollTo(s, new ScrollToOptions { Top = 130 });
        Assert.Equal(140, p.Layout.ScrollTop(s));
    }

    [Fact]
    public void TheViewportSnapsByTheRootElementsSnapType()
    {
        InteractivePage p = Ix.Page("<div class=k></div><div class=k></div><div class=k></div><div class=k></div>", 300, 200, "html{scroll-snap-type:y mandatory}.k{height:200px;scroll-snap-align:start}");
        Assert.True(p.ScrollViewport(new ScrollToOptions { Top = 250 }));
        Assert.Equal(200, p.Layout.ScrollTop(p.Page.Document.DocumentElement));
    }

    private const string Nested = "<div style='height:300px'></div><div id=s style='width:100px;height:100px;overflow:auto'><div style='height:500px'></div><div id=e style='height:20px;width:20px'></div><div style='height:500px'></div></div><div style='height:2000px'></div>";

    [Theory]
    [InlineData(ScrollLogicalPosition.Start, 500)]
    [InlineData(ScrollLogicalPosition.Center, 460)]
    [InlineData(ScrollLogicalPosition.End, 420)]
    [InlineData(ScrollLogicalPosition.Nearest, 420)]
    public void ScrollIntoViewAlignsTheBlockEdgeInEveryScrollingBox(ScrollLogicalPosition block, double innerTop)
    {
        InteractivePage p = Ix.Page(Nested, 300, 200);
        Assert.True(p.ScrollIntoView(Ix.Id(p, "e"), new ScrollIntoViewOptions { Block = block }));
        Assert.Equal(innerTop, p.Layout.ScrollTop(Ix.Id(p, "s")));
    }

    [Fact]
    public void ScrollIntoViewThenMovesTheOuterBoxForWhereTheInnerOneEnded()
    {
        InteractivePage p = Ix.Page(Nested, 300, 200);
        // Block start: the element is at the scrollport's top in the container, which sits at 300, so the viewport scrolls to 300.
        p.ScrollIntoView(Ix.Id(p, "e"), new ScrollIntoViewOptions { Block = ScrollLogicalPosition.Start });
        Assert.Equal(300, p.Layout.ScrollTop(p.Page.Document.DocumentElement));
        Assert.Equal(new Rect(0, 0, 20, 20), p.Layout.GetBoundingClientRect(Ix.Id(p, "e")));
    }

    [Fact]
    public void ContainerNearestLeavesTheViewportAlone()
    {
        InteractivePage p = Ix.Page(Nested, 300, 200);
        Assert.True(p.ScrollIntoView(Ix.Id(p, "e"), new ScrollIntoViewOptions { Block = ScrollLogicalPosition.Start, Container = ScrollIntoViewContainer.Nearest }));
        Assert.Equal(500, p.Layout.ScrollTop(Ix.Id(p, "s")));
        Assert.Equal(0, p.Layout.ScrollTop(p.Page.Document.DocumentElement));
    }

    [Fact]
    public void ScrollMarginAndScrollPaddingShiftTheAlignment()
    {
        InteractivePage p = Ix.Page(Nested.Replace("id=s style='", "id=s style='scroll-padding-top:10px;", StringComparison.Ordinal).Replace("id=e style='", "id=e style='scroll-margin-top:4px;", StringComparison.Ordinal), 300, 200);
        // Start: element top (500) less its margin (4) lines up with the scrollport top plus padding (10).
        p.ScrollIntoView(Ix.Id(p, "e"), new ScrollIntoViewOptions { Block = ScrollLogicalPosition.Start, Container = ScrollIntoViewContainer.Nearest });
        Assert.Equal(486, p.Layout.ScrollTop(Ix.Id(p, "s")));
    }

    [Fact]
    public void ScrollIntoViewOnTheMutableNodeShowsPendingEditsFirstAndSmoothFollowsTheClock()
    {
        (MutableDocument md, InteractivePage p) = Mutable("<div id=s style='width:100px;height:100px;overflow:auto'><div id=pad style='height:50px'></div></div>");
        MutableNode s = Find(md, "s");
        MutableNode e = md.CreateElement("div");
        e.SetAttribute("style", "height:20px");
        s.AppendChild(e);
        MutableNode far = md.CreateElement("div");
        far.SetAttribute("style", "height:800px");
        s.AppendChild(far);
        Assert.True(p.ScrollIntoView(e, new ScrollIntoViewOptions { Block = ScrollLogicalPosition.Start, Behavior = ScrollBehavior.Smooth }));
        Assert.True(p.IsScrollAnimating);
        p.Advance(0);
        p.Advance(10000);
        Assert.Equal(50, p.Layout.ScrollTop(s));
        Assert.False(p.IsScrollAnimating);
    }

    [Fact]
    public void ScrollingElementIsTheRootInStandardsModeAndTheBodyInQuirksMode()
    {
        InteractivePage standards = Ix.Page("<p>x</p>");
        Assert.Equal("html", standards.ScrollingElement.LocalName);
        InteractivePage quirks = InteractivePage.Create("<html><body id=b><p>x</p></body></html>", Hidden());
        Assert.Equal("body", quirks.ScrollingElement.LocalName);
        InteractivePage scrolledBody = InteractivePage.Create("<html><head><style>html{overflow:hidden}body{overflow:auto;height:50px}</style></head><body><div style='height:300px'></div></body></html>", Hidden());
        Assert.True(scrolledBody.ScrollingElement.IsNull);
    }

    [Fact]
    public void ScrollingTheQuirksBodyScrollsTheViewport()
    {
        InteractivePage p = InteractivePage.Create("<html><body style='margin:0'><div style='height:1000px'></div></body></html>", Hidden());
        Node body = p.ScrollingElement;
        Assert.True(p.ScrollTo(body, new ScrollToOptions { Top = 40 }));
        Assert.Equal(40, p.Layout.ScrollTop(p.Page.Document.DocumentElement));
        // CSSOM View §7: scrolling the root element in quirks mode does nothing.
        Assert.False(p.ScrollTo(p.Page.Document.DocumentElement, new ScrollToOptions { Top = 80 }));
    }

    [Fact]
    public void AScrollFrameAllocatesNothing()
    {
        InteractivePage p = Ix.Page(Scroller, 300, 200);
        Node s = Ix.Id(p, "s");
        int step = 0;
        Allocation.AssertZero(() => p.ScrollTo(s, new ScrollToOptions { Top = (step++ % 2) * 300, Behavior = ScrollBehavior.Instant }), "an instant scroll with its events", warmup: 4, iterations: 100);

        // A smooth scroll's frames: warm the path with one scroll, then measure the frames of another.
        for (int round = 0; round < 2; round++)
        {
            p.ScrollTo(s, new ScrollToOptions { Top = 0, Behavior = ScrollBehavior.Instant });
            p.ScrollTo(s, new ScrollToOptions { Top = 800, Behavior = ScrollBehavior.Smooth });
            double t = 100000 + (round * 10000);
            p.Advance(t);
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 1; i <= 40; i++)
            {
                p.Advance(t + (i * 20));
            }

            long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
            Assert.Equal(800, p.Layout.ScrollTop(s));
            if (round == 1)
            {
                Assert.Equal(0, bytes);
            }
        }
    }

    // ------------------------------------------------------------------ resolved values

    [Fact]
    public void ResolvedSizesAreTheUsedValuesOfTheBox()
    {
        InteractivePage p = Ix.Page("<div id=a style='width:50%;margin:0 auto;height:40px;line-height:1.5;font-size:20px;padding:3px'>x</div>", 400, 300);
        Node a = Ix.Id(p, "a");
        Assert.Equal("200px", p.GetResolvedValue(a, "width"));
        Assert.Equal("40px", p.GetResolvedValue(a, "height"));
        Assert.Equal("100px", p.GetResolvedValue(a, "margin-left"));
        Assert.Equal("100px", p.GetResolvedValue(a, "margin-right"));
        Assert.Equal("3px", p.GetResolvedValue(a, "padding-top"));
        Assert.Equal("30px", p.GetResolvedValue(a, "line-height"));
        // The logical names map to the physical ones in horizontal writing.
        Assert.Equal("200px", p.GetResolvedValue(a, "inline-size"));
        Assert.Equal("100px", p.GetResolvedValue(a, "margin-inline-start"));
        Assert.Equal("40px", p.GetResolvedValue(a, "BLOCK-SIZE"));
    }

    [Fact]
    public void ResolvedInsetsOfAPositionedBoxAreTheUsedOffsets()
    {
        InteractivePage p = Ix.Page(
            "<div id=r style='position:relative;margin-left:30px;margin-top:10px;width:200px;height:100px'>" +
            "<div id=b style='position:absolute;right:5px;bottom:7px;width:20px;height:10px'></div>" +
            "<div id=c style='position:absolute;width:20px;height:10px'></div></div>" +
            "<div id=rel style='position:relative;left:12px;bottom:4px;height:5px'></div><div id=st style='height:5px'></div>", 400, 300);
        Node b = Ix.Id(p, "b");
        Assert.Equal("83px", p.GetResolvedValue(b, "top"));
        Assert.Equal("175px", p.GetResolvedValue(b, "left"));
        Assert.Equal("5px", p.GetResolvedValue(b, "right"));
        Assert.Equal("7px", p.GetResolvedValue(b, "bottom"));
        // auto insets resolve to where the box ended up (the static position).
        Assert.Equal("0px", p.GetResolvedValue(Ix.Id(p, "c"), "top"));
        Assert.Equal("0px", p.GetResolvedValue(Ix.Id(p, "c"), "left"));
        Node rel = Ix.Id(p, "rel");
        Assert.Equal("12px", p.GetResolvedValue(rel, "left"));
        Assert.Equal("-12px", p.GetResolvedValue(rel, "right"));
        Assert.Equal("-4px", p.GetResolvedValue(rel, "top"));
        Assert.Equal("4px", p.GetResolvedValue(rel, "bottom"));
        Assert.Equal("auto", p.GetResolvedValue(Ix.Id(p, "st"), "top"));
    }

    [Fact]
    public void ResolvedTransformIsTheMatrix()
    {
        InteractivePage p = Ix.Page("<div id=t style='width:100px;height:50px;transform:translate(10px,20px) scale(2)'></div><div id=n></div>");
        Assert.Equal("matrix(2, 0, 0, 2, 10, 20)", p.GetResolvedValue(Ix.Id(p, "t"), "transform"));
        Assert.Equal("none", p.GetResolvedValue(Ix.Id(p, "n"), "transform"));
    }

    [Fact]
    public void ResolvedValuesOfGeneratedContentAndBoxlessElementsFollowTheCascade()
    {
        InteractivePage p = Ix.Page("<div id=p>x</div><div id=n style='display:none;color:red;--k:5'>y</div>", 400, 300, "#p::before{content:'a';display:block;height:12px}#p{--q:v}");
        Node host = Ix.Id(p, "p");
        Assert.Equal("12px", p.GetResolvedValue(host, "height", PseudoElementTarget.Before));
        Assert.Equal("block", p.GetResolvedValue(host, "display", PseudoElementTarget.Before));
        Assert.Equal("rgb(255, 0, 0)", p.GetResolvedValue(Ix.Id(p, "n"), "color"));
        Assert.Equal("none", p.GetResolvedValue(Ix.Id(p, "n"), "display"));
        Assert.Equal("v", p.GetResolvedValue(host, "--q")?.Trim());
        Assert.Equal("5", p.GetResolvedValue(Ix.Id(p, "n"), "--k")?.Trim());
        Assert.Null(p.GetResolvedValue(default(Node), "width"));
    }

    [Fact]
    public void ScrollSnapAndMarginPropertiesParseAndSerialize()
    {
        InteractivePage p = Ix.Page("<div id=a style='scroll-snap-type:x mandatory;scroll-snap-align:start end;scroll-snap-stop:always;scroll-margin:1px 2px 3px 4px;scroll-padding:10% auto;scroll-behavior:smooth'></div><div id=b style='scroll-snap-type:both;scroll-snap-align:center'></div><div id=c style='scroll-snap-type:diagonal;scroll-margin-top:3'></div>");
        Node a = Ix.Id(p, "a");
        Assert.Equal("x mandatory", p.GetResolvedValue(a, "scroll-snap-type"));
        Assert.Equal("start end", p.GetResolvedValue(a, "scroll-snap-align"));
        Assert.Equal("always", p.GetResolvedValue(a, "scroll-snap-stop"));
        Assert.Equal("1px", p.GetResolvedValue(a, "scroll-margin-top"));
        Assert.Equal("2px", p.GetResolvedValue(a, "scroll-margin-right"));
        Assert.Equal("3px", p.GetResolvedValue(a, "scroll-margin-bottom"));
        Assert.Equal("4px", p.GetResolvedValue(a, "scroll-margin-left"));
        Assert.Equal("10%", p.GetResolvedValue(a, "scroll-padding-top"));
        Assert.Equal("auto", p.GetResolvedValue(a, "scroll-padding-right"));
        Assert.Equal("10%", p.GetResolvedValue(a, "scroll-padding-bottom"));
        Node b = Ix.Id(p, "b");
        Assert.Equal("both", p.GetResolvedValue(b, "scroll-snap-type"));
        Assert.Equal("center", p.GetResolvedValue(b, "scroll-snap-align"));
        Node c = Ix.Id(p, "c");
        Assert.Equal("none", p.GetResolvedValue(c, "scroll-snap-type"));
        Assert.Equal("0px", p.GetResolvedValue(c, "scroll-margin-top"));
    }

    // ------------------------------------------------------------------ viewport

    [Fact]
    public void ViewportChangesAreReportedOnceAfterLayoutAndMediaFollowThem()
    {
        InteractivePage p = Ix.Page("<div id=a style='height:10px'></div>", 300, 200, "#a{width:100px}@media (min-width:400px){#a{width:200px}}");
        var seen = new List<string>();
        p.ViewportChanged += (InteractivePage page, in ViewportInfo before, in ViewportInfo now) =>
            seen.Add(before.Width + "x" + before.Height + "@" + before.DevicePixelRatio + ">" + now.Width + "x" + now.Height + "@" + now.DevicePixelRatio + " a=" + page.GetResolvedValue(Ix.Id(page, "a"), "width"));
        MediaQueryList query = MediaQueryList.Parse("(min-width: 400px)");
        Assert.False(query.Matches(p.MediaEnvironment));
        Assert.Same(p.MediaEnvironment, p.MediaEnvironment);
        Assert.Equal(new ViewportInfo(300, 200, 1), p.Viewport);

        p.Resize(500, 300);
        Assert.Equal(["300x200@1>500x300@1 a=200px"], seen);
        Assert.True(query.Matches(p.MediaEnvironment));
        Assert.Equal(500, p.MediaEnvironment.Width);
        p.Resize(500, 300);
        Assert.Single(seen);
        p.SetDevicePixelRatio(2);
        Assert.Equal(2, seen.Count);
        Assert.Equal(2, p.MediaEnvironment.DevicePixelRatio);
        Assert.True(MediaQueryList.Parse("(min-resolution: 2dppx)").Matches(p.MediaEnvironment));
    }

    // ------------------------------------------------------------------ selection

    private static (InteractivePage Page, Node First, Node Bold, Node Last, Node Para) Selectable()
    {
        InteractivePage p = Ix.Page("<p id=p>Hello <b id=b>brave</b> world</p>");
        Node para = Ix.Id(p, "p");
        Node first = para.FirstChild;
        Node bold = Ix.Id(p, "b");
        return (p, first, bold.FirstChild, para.LastChild, para);
    }

    [Fact]
    public void SelectionStartsEmptyAndReportsTypeAnchorAndFocus()
    {
        (InteractivePage p, Node first, Node bold, Node last, _) = Selectable();
        Assert.Equal(SelectionType.None, p.DocumentSelection.Type);
        Assert.Equal(0, p.DocumentSelection.RangeCount);
        Assert.True(p.DocumentSelection.IsCollapsed);
        Assert.True(p.SetBaseAndExtent(first, 2, last, 3));
        PageSelection s = p.DocumentSelection;
        Assert.Equal(SelectionType.Range, s.Type);
        Assert.Equal(first, s.AnchorNode);
        Assert.Equal(2, s.AnchorOffset);
        Assert.Equal(last, s.FocusNode);
        Assert.Equal(3, s.FocusOffset);
        Assert.False(s.IsBackward);
        Assert.Equal("llo brave wo", p.GetDocumentSelectionText());
        Assert.True(p.SelectionContainsNode(bold, false));
        Assert.True(p.SelectionContainsNode(first, true));
        Assert.False(p.SelectionContainsNode(first, false));
        Assert.True(p.CollapseSelection(bold, 2));
        Assert.Equal(SelectionType.Caret, p.DocumentSelection.Type);
        Assert.Equal(string.Empty, p.GetDocumentSelectionText());
    }

    [Fact]
    public void ExtendingBackwardMakesABackwardSelectionAndTheRangeIsInTreeOrder()
    {
        (InteractivePage p, Node first, _, Node last, _) = Selectable();
        Assert.False(p.ExtendSelection(first, 1));
        p.CollapseSelection(last, 3);
        Assert.True(p.ExtendSelection(first, 2));
        Assert.True(p.DocumentSelection.IsBackward);
        Assert.Equal(last, p.DocumentSelection.AnchorNode);
        Assert.True(p.TryGetSelectionRange(out Node sn, out int so, out Node en, out int eo));
        Assert.Equal((first, 2, last, 3), (sn, so, en, eo));
        Assert.True(p.CollapseSelectionToStart());
        Assert.Equal((first, 2), (p.DocumentSelection.FocusNode, p.DocumentSelection.FocusOffset));
        p.SetBaseAndExtent(first, 2, last, 3);
        Assert.True(p.CollapseSelectionToEnd());
        Assert.Equal((last, 3), (p.DocumentSelection.AnchorNode, p.DocumentSelection.AnchorOffset));
    }

    [Fact]
    public void SelectAllChildrenAndInvalidPoints()
    {
        (InteractivePage p, Node first, _, _, Node para) = Selectable();
        Assert.True(p.SelectAllChildren(para));
        Assert.Equal((0, 3), (p.DocumentSelection.AnchorOffset, p.DocumentSelection.FocusOffset));
        Assert.Equal("Hello brave world", p.GetDocumentSelectionText());
        SelectionType before = p.DocumentSelection.Type;
        // IndexSizeError cases change nothing.
        Assert.False(p.CollapseSelection(first, 7));
        Assert.False(p.CollapseSelection(first, -1));
        Assert.False(p.SetBaseAndExtent(first, 0, para, 4));
        Assert.Equal(before, p.DocumentSelection.Type);
        Assert.Equal((0, 3), (p.DocumentSelection.AnchorOffset, p.DocumentSelection.FocusOffset));
    }

    [Fact]
    public void SelectionChangeFiresAtTheDocumentAndRaisesTheSignalOncePerChange()
    {
        (InteractivePage p, Node first, _, Node last, _) = Selectable();
        int dom = 0, signal = 0;
        p.Events.AddEventListener(p.DocumentTarget, "selectionchange", e => dom++);
        p.SelectionChanged += _ => signal++;
        p.SetBaseAndExtent(first, 1, last, 2);
        p.SetBaseAndExtent(first, 1, last, 2);
        // The event is a queued task: it has not run yet, and changes made before it runs share one.
        Assert.Equal((0, 1), (dom, signal));
        p.DispatchQueuedEvents();
        Assert.Equal((1, 1), (dom, signal));
        p.CollapseSelection(first, 0);
        Assert.True(p.RemoveSelection());
        Assert.False(p.RemoveSelection());
        p.DispatchQueuedEvents();
        Assert.Equal((2, 3), (dom, signal));
        Assert.Equal(SelectionType.None, p.DocumentSelection.Type);
    }

    [Fact]
    public void AMutableDocumentKeepsTheSelectionAcrossEditsAndClearsItWhenItsNodeIsRemoved()
    {
        (MutableDocument md, InteractivePage p) = Mutable("<p id=p>Hello</p><p id=q>World</p>");
        MutableNode text = Find(md, "p").FirstChild;
        MutableNode other = Find(md, "q").FirstChild;
        Assert.True(p.SetBaseAndExtent(text, 1, other, 3));
        int signal = 0;
        p.SelectionChanged += _ => signal++;

        // An edit elsewhere renumbers the page's nodes; the selection follows its nodes.
        Find(md, "q").SetAttribute("style", "color:red");
        p.Flush();
        Assert.True(p.TryGetMutableSelection(out MutableNode an, out int ao, out MutableNode fn, out int fo));
        Assert.Equal((text, 1, other, 3), (an, ao, fn, fo));
        Assert.Equal(0, signal);

        // Shortening the text keeps the offset inside it.
        other.ReplaceData(0, 5, "Wo");
        p.Flush();
        Assert.Equal(2, p.DocumentSelection.FocusOffset);
        Assert.Equal(1, signal);

        // Removing the node a boundary point is in removes the selection.
        Find(md, "q").Remove();
        p.Flush();
        Assert.Equal(SelectionType.None, p.DocumentSelection.Type);
        Assert.Equal(2, signal);
    }
}
