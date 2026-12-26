using System.Linq;
using OneRender.Interaction;
using OneRender.Style;
using RecursiveAI.OneHtml;
using Xunit;

namespace OneRender.Tests;

/// <summary>Touch panning under <c>touch-action</c> (Pointer Events 3), notched-wheel animation and the pointer ids of touch contacts.</summary>
public class TouchAndWheelTests
{
    private const string Tall = "<div id=t style='height:3000px'></div>";

    private static PointerInput Touch(PointerAction a, double x, double y, double t) =>
        new() { Action = a, X = x, Y = y, Time = t, PointerType = "touch", PointerId = 1, Button = 0, Buttons = a == PointerAction.Up ? MouseButtons.None : MouseButtons.Primary };

    private static string Computed(InteractivePage p, string id) =>
        ComputedValueText.Get(PropertyId.TouchAction, in p.Page.Styled.FindBySource(Ix.Id(p, id).Index).Values);

    private static List<string> Drag(InteractivePage p, double dx, double dy)
    {
        var log = new List<string>();
        foreach (string type in new[] { "pointerdown", "pointermove", "pointercancel", "pointerup", "scroll" })
        {
            p.Events.AddEventListener(EventTarget.Window, type, e => log.Add(e.Type), new EventListenerOptions { Capture = true });
        }

        p.HandlePointer(Touch(PointerAction.Down, 50, 50, 0));
        p.HandlePointer(Touch(PointerAction.Move, 50 + (dx / 2), 50 + (dy / 2), 8));
        p.HandlePointer(Touch(PointerAction.Move, 50 + dx, 50 + dy, 16));
        p.HandlePointer(Touch(PointerAction.Move, 50 + dx, 50 + dy + 5, 24));
        p.HandlePointer(Touch(PointerAction.Up, 50 + dx, 50 + dy + 5, 32));
        return log;
    }

    [Fact]
    public void AllowedPanCancelsThePointerAndScrollsThePage()
    {
        InteractivePage p = Ix.Page(Tall, 300, 200);
        List<string> log = Drag(p, 0, -60);
        Assert.Contains("pointercancel", log);
        Assert.DoesNotContain("pointerup", log);
        Assert.True(p.Scroll.ViewportY > 0);
    }

    [Theory]
    [InlineData(10, 0, "mousedown mouseup click")]
    [InlineData(30, 0, "")]
    [InlineData(30, 30, "")]
    public void OnlyAContactThatStaysInsideTheSlopClicks(double farthest, double last, string expected)
    {
        InteractivePage p = Ix.Page("<button id=t style='width:200px;height:100px;touch-action:none'>b</button>", 300, 200);
        var log = new List<string>();
        foreach (string type in new[] { "mousedown", "mouseup", "click" })
        {
            p.Events.AddEventListener(EventTarget.Window, type, e => log.Add(e.Type), new EventListenerOptions { Capture = true });
        }

        p.HandlePointer(Touch(PointerAction.Down, 50, 50, 0));
        p.HandlePointer(Touch(PointerAction.Move, 50 + farthest, 50, 8));
        p.HandlePointer(Touch(PointerAction.Up, 50 + last, 50, 16));
        Assert.Equal(expected, string.Join(' ', log));
    }

    [Fact]
    public void AContactLiftedFarFromWhereItWentDownClicksNothing()
    {
        InteractivePage p = Ix.Page("<button id=t style='width:200px;height:100px'>b</button>", 300, 200);
        int clicks = 0;
        p.Events.AddEventListener(EventTarget.Window, "click", _ => clicks++);
        p.HandlePointer(Touch(PointerAction.Down, 50, 50, 0));
        p.HandlePointer(Touch(PointerAction.Up, 90, 50, 16));
        Assert.Equal(0, clicks);
    }

    private static PointerInput Hover(double x, double y, double t) =>
        new() { Action = PointerAction.Move, X = x, Y = y, Time = t, PointerType = "touch", PointerId = 1, Button = 0, Buttons = MouseButtons.None };

    [Fact]
    public void AMoveWithNoContactAfterARealPanDoesNotPanFromTheOldPress()
    {
        InteractivePage p = Ix.Page(Tall, 300, 200);
        Drag(p, 0, -60);
        double y = p.Scroll.ViewportY;
        Assert.True(y > 0);
        p.HandlePointer(Hover(50, 150, 100));
        p.HandlePointer(Hover(50, 190, 116));
        Assert.Equal(y, p.Scroll.ViewportY);
    }

    [Fact]
    public void AMoveWithNoContactBeforeAnyPressDoesNotPan()
    {
        InteractivePage p = Ix.Page(Tall, 300, 200);
        p.HandlePointer(Hover(50, 150, 0));
        p.HandlePointer(Hover(50, 50, 16));
        Assert.Equal(0, p.Scroll.ViewportY);
    }

    [Fact]
    public void ATapAfterAMoveWithNoContactStillClicks()
    {
        InteractivePage p = Ix.Page("<button id=b style='display:block;width:100px;height:40px'>b</button>" + Tall, 300, 200);
        int clicks = 0;
        p.Events.AddEventListener(EventTarget.Window, "click", _ => clicks++, new EventListenerOptions { Capture = true });
        p.HandlePointer(Hover(20, 20, 0));
        p.HandlePointer(Touch(PointerAction.Down, 20, 20, 16));
        p.HandlePointer(Touch(PointerAction.Up, 20, 20, 32));
        Assert.Equal(1, clicks);
    }

    [Fact]
    public void TouchActionNoneKeepsThePointerEventsAndDoesNotScroll()
    {
        InteractivePage p = Ix.Page(Tall, 300, 200, extraStyle: "body{touch-action:none}");
        List<string> log = Drag(p, 0, -60);
        Assert.DoesNotContain("pointercancel", log);
        Assert.Contains("pointerup", log);
        Assert.Equal(0, p.Scroll.ViewportY);
    }

    [Fact]
    public void PanXDoesNotAllowAVerticalPan()
    {
        InteractivePage p = Ix.Page(Tall, 300, 200, extraStyle: "body{touch-action:pan-x}");
        List<string> log = Drag(p, 0, -60);
        Assert.DoesNotContain("pointercancel", log);
        Assert.Equal(0, p.Scroll.ViewportY);
    }

    [Fact]
    public void PanDownAllowsOnlyTheFingerMovingDown()
    {
        InteractivePage p = Ix.Page(Tall, 300, 200, extraStyle: "body{touch-action:pan-down}");
        p.ScrollViewportTo(0, 500);
        Assert.Equal(500, p.Scroll.ViewportY);
        List<string> up = Drag(p, 0, -60);
        Assert.DoesNotContain("pointercancel", up);
        Assert.Equal(500, p.Scroll.ViewportY);
        List<string> down = Drag(p, 0, 60);
        Assert.Contains("pointercancel", down);
        Assert.True(p.Scroll.ViewportY < 500);
    }

    [Fact]
    public void TouchActionOfAncestorsIsIntersected()
    {
        InteractivePage p = Ix.Page("<div style='touch-action:pan-y'><div id=c style='touch-action:pan-x;height:3000px'></div></div>", 300, 200);
        List<string> log = Drag(p, 0, -60);
        Assert.DoesNotContain("pointercancel", log);
        Assert.Equal(0, p.Scroll.ViewportY);
    }

    [Fact]
    public void TouchActionSerializesAndIsNotInherited()
    {
        InteractivePage p = Ix.Page("<div id=a style='touch-action:pan-x pan-down pinch-zoom'><div id=b></div></div><div id=m style='touch-action:manipulation'></div>", 300, 200);
        Assert.Equal("pan-x pan-down pinch-zoom", Computed(p, "a"));
        Assert.Equal("auto", Computed(p, "b"));
        Assert.Equal("manipulation", Computed(p, "m"));
    }

    [Fact]
    public void ATouchContactIsNeverPointerOne()
    {
        InteractivePage p = Ix.Page("<div id=a style='height:100px'></div>", 300, 200);
        var ids = new List<int>();
        p.Events.AddEventListener(EventTarget.Window, "pointerdown", e => ids.Add(((OneRender.Interaction.PointerEvent)e).PointerId));
        p.HandlePointer(Touch(PointerAction.Down, 10, 10, 0));
        Assert.Equal([2], ids);
    }

    [Fact]
    public void ANotchedWheelScrollsAtOnceAndItsScrollEventsWaitForTheFrame()
    {
        InteractivePage p = Ix.Page(Tall, 300, 200);
        var scrolls = new List<double>();
        p.Events.AddEventListener(EventTarget.Window, "scroll", _ => scrolls.Add(p.Scroll.ViewportY));
        p.HandleWheel(new WheelInput { X = 5, Y = 5, DeltaY = 3, Mode = WheelDeltaMode.Line, Time = 0 });
        Assert.Equal(120, p.Scroll.ViewportY);
        Assert.Empty(scrolls);
        p.Advance(16, default);
        Assert.Equal([120d], scrolls);
        p.HandleWheel(new WheelInput { X = 5, Y = 5, DeltaY = 10, Mode = WheelDeltaMode.Pixel, Time = 17 });
        Assert.Equal(130, p.Scroll.ViewportY);
        Assert.Equal([120d, 130d], scrolls);
    }

    [Fact]
    public void AWheelListenerOnTheWindowIsPassiveUnlessItAsksOtherwise()
    {
        // DOM Standard §2.7: wheel listeners on a window are passive by default, so preventDefault is ignored and the scroll is not held back.
        InteractivePage p = Ix.Page(Tall, 300, 200);
        p.Events.AddEventListener(EventTarget.Window, "wheel", e => e.PreventDefault());
        p.HandleWheel(new WheelInput { X = 5, Y = 5, DeltaY = 10, Mode = WheelDeltaMode.Pixel, Time = 0 });
        Assert.Equal(10, p.Scroll.ViewportY);

        // passive: false on the window lets the listener cancel the scroll.
        InteractivePage q = Ix.Page(Tall, 300, 200);
        q.Events.AddEventListener(EventTarget.Window, "wheel", e => e.PreventDefault(), new EventListenerOptions { NonPassive = true });
        q.HandleWheel(new WheelInput { X = 5, Y = 5, DeltaY = 10, Mode = WheelDeltaMode.Pixel, Time = 0 });
        Assert.Equal(0, q.Scroll.ViewportY);
    }

    private static List<string> Tap(InteractivePage p, Func<string, bool>? cancel = null)
    {
        var log = new List<string>();
        foreach (string type in new[] { "pointerdown", "pointerup", "touchstart", "touchmove", "touchend", "touchcancel", "mousedown", "mouseup", "click" })
        {
            p.Events.AddEventListener(EventTarget.Window, type, e =>
            {
                log.Add(e.Type + (e is TouchEvent t ? ":" + t.Touches.Count + "/" + t.TargetTouches.Count + "/" + t.ChangedTouches.Count : ""));
                if (cancel is not null && cancel(e.Type))
                {
                    e.PreventDefault();
                }
            }, new EventListenerOptions { NonPassive = true });
        }

        p.HandlePointer(Touch(PointerAction.Down, 10, 10, 0));
        p.HandlePointer(Touch(PointerAction.Up, 10, 10, 8));
        return log;
    }

    private static PointerInput Finger(PointerAction action, int id, double x) =>
        new() { Action = action, X = x, Y = 10, Time = id * 1000, PointerType = "touch", PointerId = id, Button = 0, Buttons = action == PointerAction.Down ? MouseButtons.Primary : MouseButtons.None };

    // Pointer Events 3 section 4.1: a host may give every contact a new id, as browsers do, for as long as the page lives.
    [Theory]
    [InlineData(PointerAction.Up, 1)]
    [InlineData(PointerAction.Cancel, 1)]
    [InlineData(PointerAction.Up, 5)]
    [InlineData(PointerAction.Cancel, 5)]
    public void EveryContactWithANewIdGetsItsTouchEvents(PointerAction end, int fingers)
    {
        InteractivePage p = Ix.Page("<div id=d style='height:600px'></div>", 300, 200);
        var starts = new List<int>();
        int ends = 0, lost = 0, down = 0;
        var order = new List<string>();
        p.Events.AddEventListener(EventTarget.Window, "touchstart", e => starts.Add(((TouchEvent)e).Touches.Count));
        p.Events.AddEventListener(EventTarget.Window, end == PointerAction.Up ? "touchend" : "touchcancel", _ => ends++);
        p.Events.AddEventListener(EventTarget.Window, "lostpointercapture", _ => lost++);
        p.Events.AddEventListener(EventTarget.Window, "pointerdown", _ => down++);

        // A finger that stays down throughout keeps its place while the others come and go.
        p.HandlePointer(Finger(PointerAction.Down, 2, 250));
        for (int id = 3; id < 43; id += fingers)
        {
            for (int i = 0; i < fingers; i++)
            {
                p.HandlePointer(Finger(PointerAction.Down, id + i, 10 + (20 * i)));
            }

            for (int i = 0; i < fingers; i++)
            {
                p.HandlePointer(Finger(end, id + i, 10 + (20 * i)));
            }
        }

        p.HandlePointer(Finger(end, 2, 250));
        Assert.Equal(41, starts.Count);
        Assert.Equal(Enumerable.Range(0, 40).Select(i => 2 + (i % fingers)), starts.Skip(1));
        Assert.Equal((41, 41, 41), (down, ends, lost));
    }

    [Fact]
    public void TouchEventsFollowTheirPointerEventsAndComeBeforeTheLegacyMouseEvents()
    {
        InteractivePage p = Ix.Page("<div style='height:100px'></div>", 300, 200);
        Assert.Equal(["pointerdown", "touchstart:1/1/1", "pointerup", "touchend:0/0/1", "mousedown", "mouseup", "click"], Tap(p));
    }

    [Fact]
    public void ACanceledTouchEndSuppressesTheMouseEventsAndTheClick()
    {
        InteractivePage p = Ix.Page("<div style='height:100px'></div>", 300, 200);
        Assert.Equal(["pointerdown", "touchstart:1/1/1", "pointerup", "touchend:0/0/1"], Tap(p, t => t == "touchend"));
    }

    [Fact]
    public void ACanceledTouchStartKeepsTheBrowserFromPanning()
    {
        InteractivePage p = Ix.Page(Tall, 300, 200);
        List<string> log = Drag(p, 0, -60);
        Assert.Contains("pointercancel", log);
        p.ScrollViewportTo(0, 0);
        var seen = new List<string>();
        p.Events.AddEventListener(EventTarget.Window, "touchstart", e => e.PreventDefault(), new EventListenerOptions { NonPassive = true });
        p.Events.AddEventListener(EventTarget.Window, "pointercancel", e => seen.Add("cancel"));
        p.HandlePointer(Touch(PointerAction.Down, 50, 50, 100));
        p.HandlePointer(Touch(PointerAction.Move, 50, -20, 108));
        p.HandlePointer(Touch(PointerAction.Up, 50, -20, 116));
        Assert.Empty(seen);
        Assert.Equal(0, p.Scroll.ViewportY);
    }

    [Fact]
    public void PointerRawUpdateComesBeforePointerMoveAndOnlyWhenListened()
    {
        InteractivePage p = Ix.Page("<div id=a style='height:100px'></div>", 300, 200);
        var log = new List<string>();
        p.HandlePointer(Ix.Move(5, 5, 0));
        p.Events.AddEventListener(EventTarget.Window, "pointermove", e => log.Add("move"));
        p.HandlePointer(Ix.Move(6, 6, 1));
        Assert.Equal(["move"], log);
        p.Events.AddEventListener(EventTarget.Window, "pointerrawupdate", e => log.Add("raw:" + e.Cancelable));
        p.HandlePointer(Ix.Move(7, 7, 2));
        Assert.Equal(["move", "raw:False", "move"], log);
    }

    [Fact]
    public void HoverAndActiveStyleAlreadyHoldWhenTheBoundaryAndPressListenersRun()
    {
        InteractivePage p = Ix.Page("<div id=a style='height:50px'></div>", 300, 200, extraStyle: "#a{background-color:rgb(0,0,0)} #a:hover{background-color:rgb(255,0,0)} #a:active{background-color:rgb(0,0,255)}");
        var seen = new List<string>();
        Node a = Ix.Id(p, "a");
        float Red() => p.Page.Styled.FindBySource(a.Index).Values.BackgroundColor.R;
        float Blue() => p.Page.Styled.FindBySource(a.Index).Values.BackgroundColor.B;
        foreach (string type in new[] { "pointerover", "mouseover", "pointerenter", "mouseenter" })
        {
            p.Events.AddEventListener(EventTarget.Of(a), type, e => seen.Add(e.Type + ":" + Red()));
        }

        p.Events.AddEventListener(EventTarget.Of(a), "mousedown", e => seen.Add("mousedown:" + Blue()));
        p.HandlePointer(Ix.Move(5, 5, 0));
        p.HandlePointer(Ix.Down(5, 5, 1));
        Assert.Equal(["pointerover:1", "pointerenter:1", "mouseover:1", "mouseenter:1", "mousedown:1"], seen);
    }
}
