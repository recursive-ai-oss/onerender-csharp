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
    public void ANotchedWheelScrollsOnTheHostClockAndAPixelWheelAtOnce()
    {
        InteractivePage p = Ix.Page(Tall, 300, 200);
        var scrolls = new List<double>();
        p.Events.AddEventListener(EventTarget.Window, "scroll", _ => scrolls.Add(p.Scroll.ViewportY));
        p.HandleWheel(new WheelInput { X = 5, Y = 5, DeltaY = 3, Mode = WheelDeltaMode.Line, Time = 0 });
        Assert.Equal(0, p.Scroll.ViewportY);
        Assert.Empty(scrolls);
        Assert.True(p.IsScrollAnimating);
        p.Advance(0, default);
        p.Advance(1000, default);
        Assert.Equal(120, p.Scroll.ViewportY);
        Assert.False(p.IsScrollAnimating);
        p.HandleWheel(new WheelInput { X = 5, Y = 5, DeltaY = 10, Mode = WheelDeltaMode.Pixel, Time = 1001 });
        Assert.Equal(130, p.Scroll.ViewportY);
    }
}
