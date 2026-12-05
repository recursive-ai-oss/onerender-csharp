using OneRender.Image;
using OneRender.Interaction;
using OneRender.Layout;
using OneRender.TestSupport;
using RecursiveAI.OneHtml;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// Second round of the script-runtime page APIs: scroll events from every source, the clip query, <c>checkVisibility()</c> and scroll offsets
/// snapped to device pixels. Snapping values were measured with Chrome 156 at --force-device-scale-factor 1, 1.5 and 2 (scrollTop = 10.5 reads
/// 11, 10.667 and 10.5); CSSOM View leaves the rounding of a scroll position to the user agent.
/// </summary>
public class ScriptRuntimeRound2Tests
{
    private const string Scroller = "<div id=s style='width:100px;height:100px;overflow:auto'><div style='height:1000px;width:300px'></div><button id=b>x</button></div><div style='height:2000px'></div>";

    private static InteractivePage PageAt(string body, double dpr, int w = 300, int h = 200)
    {
        string html = Ix.Head + body + "</body></html>";
        return InteractivePage.Create(html, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = w, ViewportHeight = h, DevicePixelRatio = dpr, Scrollbars = ScrollbarMode.Hidden });
    }

    // ------------------------------------------------------------------ scroll events from every source

    [Fact]
    public void DeferredScrollEventsCoverWheelKeyboardAndFocus()
    {
        InteractivePage p = Ix.Page(Scroller, 300, 200);
        Node s = Ix.Id(p, "s");
        var log = new List<string>();
        p.Events.AddEventListener(EventTarget.Of(s), "scroll", e => log.Add("scroll@s"));
        p.Events.AddEventListener(p.DocumentTarget, "scroll", e => log.Add("scroll@doc"));
        p.DeferScrollEvents = true;

        // Wheel over the scroller moves the scroller.
        p.HandleWheel(new WheelInput { X = 50, Y = 50, DeltaY = 30 });
        Assert.True(p.Layout.ScrollTop(s) > 0);
        Assert.Empty(log);
        Assert.True(p.TryGetPendingScrollEvent(0, out Node t0, out bool end0));
        Assert.Equal(s, t0);
        Assert.False(end0);
        Assert.False(p.TryGetPendingScrollEvent(p.PendingScrollEventCount, out _, out _));
        p.DispatchPendingScrollEvents();
        Assert.Equal(["scroll@s"], log);
        log.Clear();

        // A key with nothing focused scrolls the viewport.
        p.HandleKey(Ix.Key("PageDown"));
        Assert.Empty(log);
        Assert.True(p.PendingScrollEventCount > 0);
        p.DispatchPendingScrollEvents();
        Assert.Contains("scroll@doc", log);
        log.Clear();

        // Focus scrolls the focused button into view in the scroller.
        double before = p.Layout.ScrollTop(s);
        p.Focus(Ix.Id(p, "b"));
        Assert.True(p.Layout.ScrollTop(s) > before);
        Assert.Empty(log);
        Assert.True(p.PendingScrollEventCount > 0);
        p.DispatchPendingScrollEvents();
        Assert.Contains("scroll@s", log);
    }

    [Fact]
    public void DispatchingPendingScrollEventsAllocatesNothing()
    {
        InteractivePage p = Ix.Page(Scroller, 300, 200);
        Node s = Ix.Id(p, "s");
        p.DeferScrollEvents = true;
        double top = 100;
        Allocation.AssertZero(() =>
        {
            top = top == 100 ? 200 : 100;
            p.ScrollTo(s, new ScrollToOptions { Top = top });
            p.DispatchPendingScrollEvents();
        }, "scrolling a container and draining its events", warmup: 8, iterations: 50);
    }

    // ------------------------------------------------------------------ clip query

    private static ElementClip Clip(InteractivePage p, string id)
    {
        Assert.True(p.Layout.GetClipRect(Ix.Id(p, id), out ElementClip c));
        return c;
    }

    [Fact]
    public void AnOverflowClipCutsTheBoxToTheScrollport()
    {
        InteractivePage p = Ix.Page("<div style='margin:10px;width:100px;height:50px;overflow:hidden;border:5px solid red'><div id=t style='width:300px;height:30px;margin-left:20px'></div></div>");
        ElementClip c = Clip(p, "t");
        Assert.False(c.IsEmpty);
        Assert.True(c.IsClipped);
        // The padding box of the outer box: x 15..115 (width 100 less nothing: border-box 100 wide leaves 90 inside), y 15.
        Assert.Equal(35, c.Rect.X);
        Assert.Equal(15, c.Rect.Y);
        Assert.Equal(70, c.Rect.Width);
        Assert.Equal(30, c.Rect.Height);
    }

    [Fact]
    public void ABoxScrolledOutOfItsClipIsEmptyAndTheObserverAgrees()
    {
        InteractivePage p = Ix.Page("<div id=s style='width:100px;height:100px;overflow:auto'><div style='height:300px'></div><div id=t style='height:20px'></div></div>");
        Node t = Ix.Id(p, "t");
        Assert.True(p.Layout.GetClipRect(t, out ElementClip c));
        Assert.True(c.IsEmpty);
        p.Layout.ComputeIntersection(t, default, default, default, out IntersectionResult r);
        Assert.False(r.IsIntersecting);
        p.ScrollTo(Ix.Id(p, "s"), new ScrollToOptions { Top = 250 });
        Assert.True(p.Layout.GetClipRect(t, out c));
        Assert.False(c.IsEmpty);
        Assert.Equal(20, c.Rect.Height);
        p.Layout.ComputeIntersection(t, default, default, default, out r);
        Assert.True(r.IsIntersecting);
    }

    [Fact]
    public void AnAbsoluteBoxIsNotCutByAnOverflowThatIsNotItsContainingBlock()
    {
        InteractivePage p = Ix.Page("<div style='position:relative;width:200px;height:200px'><div style='width:50px;height:50px;overflow:hidden'><div id=t style='position:absolute;left:100px;top:100px;width:40px;height:40px'></div></div></div>");
        ElementClip c = Clip(p, "t");
        Assert.False(c.IsEmpty);
        Assert.False(c.IsClipped);
        Assert.Equal(100, c.Rect.X);
    }

    [Fact]
    public void PaintContainmentClipsToThePaddingBox()
    {
        InteractivePage p = Ix.Page("<div style='contain:paint;width:60px;height:60px'><div id=t style='width:200px;height:20px'></div></div>");
        ElementClip c = Clip(p, "t");
        Assert.Equal(60, c.Rect.Width);
    }

    [Fact]
    public void OverflowClipMarginMovesTheClipEdgeOutwardOnClipAxes()
    {
        InteractivePage p = Ix.Page("<div style='margin:20px;width:60px;height:60px;overflow:clip;overflow-clip-margin:10px'><div id=t style='width:200px;height:20px;margin-left:-15px'></div></div>");
        ElementClip c = Clip(p, "t");
        Assert.Equal(10, c.Rect.X);
        Assert.Equal(80, c.Rect.Width);
    }

    [Fact]
    public void ClipPathAndTheClipPropertyCutWhatIsInsideTheBox()
    {
        InteractivePage p = Ix.Page(
            "<div style='width:100px;height:100px;clip-path:inset(10px 20px 30px 40px)'><div id=a style='width:100px;height:100px'></div></div>" +
            "<div style='position:absolute;left:200px;top:0;width:100px;height:100px;clip:rect(5px,60px,70px,10px)'><div id=b style='width:100px;height:100px'></div></div>");
        ElementClip a = Clip(p, "a");
        Assert.Equal(40, a.Rect.X);
        Assert.Equal(10, a.Rect.Y);
        Assert.Equal(40, a.Rect.Width);
        Assert.Equal(60, a.Rect.Height);
        ElementClip b = Clip(p, "b");
        Assert.Equal(210, b.Rect.X);
        Assert.Equal(5, b.Rect.Y);
        Assert.Equal(50, b.Rect.Width);
        Assert.Equal(65, b.Rect.Height);
    }

    [Fact]
    public void AnElementWithoutABoxHasNoClip()
    {
        InteractivePage p = Ix.Page("<div id=n style='display:none'></div>");
        Assert.False(p.Layout.GetClipRect(Ix.Id(p, "n"), out ElementClip c));
        Assert.False(c.HasBox);
        Assert.False(p.Layout.GetClipRect(default(Node), out c));
    }

    [Fact]
    public void ReadingTheClipAllocatesNothing()
    {
        InteractivePage p = Ix.Page("<div style='width:100px;height:100px;overflow:hidden;clip-path:inset(1px)'><div id=t style='width:300px;height:30px'></div></div>");
        Node t = Ix.Id(p, "t");
        Allocation.AssertZero(() => p.Layout.GetClipRect(t, out _), "reading a clip", warmup: 4, iterations: 100);
    }

    // ------------------------------------------------------------------ checkVisibility

    [Fact]
    public void CheckVisibilityFollowsCssomViewOptionBySetOption()
    {
        InteractivePage p = Ix.Page(
            "<div id=box></div><div id=none style='display:none'><span id=inner>x</span></div><div id=contents style='display:contents'><span id=c2>x</span></div>" +
            "<div id=op style='opacity:0'><span id=opkid>x</span></div><div id=vis style='visibility:hidden'><span id=viskid style='visibility:visible'>x</span></div>" +
            "<div id=hid style='content-visibility:hidden;width:50px;height:50px'><span id=hidkid>x</span></div>" +
            "<div style='height:2000px'></div><div id=auto style='content-visibility:auto;width:50px;height:50px'><span id=autokid>x</span></div>");
        LayoutQueries q = p.Layout;
        var none = new CheckVisibilityOptions();
        Assert.True(q.CheckVisibility(Ix.Id(p, "box"), in none));
        Assert.False(q.CheckVisibility(Ix.Id(p, "none"), in none));
        Assert.False(q.CheckVisibility(Ix.Id(p, "inner"), in none));
        Assert.False(q.CheckVisibility(Ix.Id(p, "contents"), in none));
        Assert.True(q.CheckVisibility(Ix.Id(p, "c2"), in none));

        // Opacity 0 counts only when asked, on the element or an ancestor; both option names work.
        Assert.True(q.CheckVisibility(Ix.Id(p, "opkid"), in none));
        Assert.False(q.CheckVisibility(Ix.Id(p, "opkid"), new CheckVisibilityOptions { CheckOpacity = true }));
        Assert.False(q.CheckVisibility(Ix.Id(p, "op"), new CheckVisibilityOptions { OpacityProperty = true }));

        // visibility is not inherited past a child that resets it, and counts only when asked.
        Assert.True(q.CheckVisibility(Ix.Id(p, "vis"), in none));
        Assert.False(q.CheckVisibility(Ix.Id(p, "vis"), new CheckVisibilityOptions { CheckVisibilityCss = true }));
        Assert.False(q.CheckVisibility(Ix.Id(p, "vis"), new CheckVisibilityOptions { VisibilityProperty = true }));
        Assert.True(q.CheckVisibility(Ix.Id(p, "viskid"), new CheckVisibilityOptions { CheckVisibilityCss = true }));

        // content-visibility: hidden hides what is inside, not the element itself; auto only when asked and skipping.
        Assert.True(q.CheckVisibility(Ix.Id(p, "hid"), in none));
        Assert.False(q.CheckVisibility(Ix.Id(p, "hidkid"), in none));
        Assert.True(q.CheckVisibility(Ix.Id(p, "autokid"), in none));
        Assert.False(q.CheckVisibility(Ix.Id(p, "autokid"), new CheckVisibilityOptions { ContentVisibilityAuto = true }));
        Assert.True(q.CheckVisibility(Ix.Id(p, "auto"), new CheckVisibilityOptions { ContentVisibilityAuto = true }));
        p.ScrollViewport(new ScrollToOptions { Top = 1900 });
        Assert.True(q.CheckVisibility(Ix.Id(p, "autokid"), new CheckVisibilityOptions { ContentVisibilityAuto = true }));
        Assert.False(q.CheckVisibility(default(Node), in none));
    }

    [Fact]
    public void ContentVisibilityIsAComputedProperty()
    {
        InteractivePage p = Ix.Page("<div id=a style='content-visibility:hidden'></div><div id=b style='content-visibility:bogus'></div>");
        Assert.Equal("hidden", p.GetResolvedValue(Ix.Id(p, "a"), "content-visibility"));
        Assert.Equal("visible", p.GetResolvedValue(Ix.Id(p, "b"), "content-visibility"));
    }

    [Fact]
    public void CheckVisibilityAllocatesNothing()
    {
        InteractivePage p = Ix.Page("<div style='opacity:1'><span id=t>x</span></div>");
        Node t = Ix.Id(p, "t");
        var all = new CheckVisibilityOptions { CheckOpacity = true, CheckVisibilityCss = true, ContentVisibilityAuto = true };
        Allocation.AssertZero(() => p.Layout.CheckVisibility(t, in all), "checkVisibility", warmup: 4, iterations: 100);
    }

    // ------------------------------------------------------------------ scroll offsets snap to device pixels

    [Theory]
    [InlineData(1.0, 10.5, 11)]
    [InlineData(1.0, 10.4, 10)]
    [InlineData(1.0, 2.5, 3)]
    [InlineData(1.0, 0.49, 0)]
    [InlineData(1.5, 10.5, 10.666666984558105)]
    [InlineData(1.5, 10.25, 10)]
    [InlineData(1.5, 0.5, 0.6666666865348816)]
    [InlineData(1.5, 1.5, 1.3333333730697632)]
    [InlineData(1.5, 2.5, 2.6666667461395264)]
    [InlineData(2.0, 10.25, 10.5)]
    [InlineData(2.0, 10.75, 11)]
    [InlineData(2.0, 0.49, 0.5)]
    public void ScrollOffsetsSnapToDevicePixelsLikeTheReferenceBrowser(double dpr, double requested, double expected)
    {
        InteractivePage p = PageAt(Scroller, dpr);
        Node s = Ix.Id(p, "s");
        // A request that snaps back to the position the box is at moves nothing.
        Assert.Equal(expected != 0, p.ScrollTo(s, new ScrollToOptions { Top = requested, Left = requested }));
        Assert.Equal(expected, p.Layout.ScrollTop(s));
        Assert.Equal(expected, p.Layout.ScrollLeft(s));
        Assert.Equal(expected != 0, p.ScrollViewport(new ScrollToOptions { Top = requested }));
        Assert.Equal(expected, p.Layout.ScrollTop(p.Page.Document.DocumentElement));
    }

    [Fact]
    public void ScrollByAccumulatesOnTheSnappedPosition()
    {
        InteractivePage p = PageAt(Scroller, 2);
        Node s = Ix.Id(p, "s");
        p.ScrollBy(s, new ScrollToOptions { Top = 10.5 });
        Assert.Equal(10.5, p.Layout.ScrollTop(s));
        p.ScrollBy(s, new ScrollToOptions { Top = 0.25 });
        Assert.Equal(11, p.Layout.ScrollTop(s));
    }

    [Fact]
    public void ASteadyScrollFrameAllocatesNothing()
    {
        InteractivePage p = Ix.Page(Scroller, 300, 200);
        Node s = Ix.Id(p, "s");
        double top = 100;
        Allocation.AssertZero(() =>
        {
            top = top == 100 ? 200 : 100;
            p.ScrollTo(s, new ScrollToOptions { Top = top });
            p.ScrollViewport(new ScrollToOptions { Top = top });
        }, "scrolling a container and the viewport", warmup: 8, iterations: 50);
    }
}
