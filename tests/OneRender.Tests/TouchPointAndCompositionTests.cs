using System.Linq;
using OneRender.Interaction;
using RecursiveAI.OneHtml;
using Xunit;

namespace OneRender.Tests;

/// <summary>Touch point geometry and identifiers (Touch Events §5) and the IME composition value (UI Events §5.7).</summary>
public class TouchPointAndCompositionTests
{
    private static PointerInput T(PointerAction a, int pointerId, double x, double y, double twist = 0) =>
        new()
        {
            Action = a, X = x, Y = y, PointerType = "touch", PointerId = pointerId, Pressure = 0.5, Width = 20, Height = 30, Twist = twist,
            Buttons = a == PointerAction.Up ? MouseButtons.None : MouseButtons.Primary,
        };

    private static List<(string Type, int[] Ids)> Record(InteractivePage p)
    {
        var log = new List<(string, int[])>();
        foreach (string type in new[] { "touchstart", "touchend" })
        {
            p.Events.AddEventListener(EventTarget.Window, type, e =>
            {
                var te = (TouchEvent)e;
                log.Add((type, te.ChangedTouches.Select(t => t.Identifier).ToArray()));
            });
        }

        return log;
    }

    [Fact]
    public void TouchCarriesPageScreenRadiusRotationAndForce()
    {
        InteractivePage p = Ix.Page("<div style='height:3000px'></div>", 300, 200);
        p.ScreenOffsetX = 100;
        p.ScreenOffsetY = 40;
        Touch? got = null;
        p.Events.AddEventListener(EventTarget.Window, "touchmove", e => got = ((TouchEvent)e).ChangedTouches[0]);
        p.HandlePointer(T(PointerAction.Down, 7, 50, 60));
        p.HandlePointer(T(PointerAction.Move, 7, 52, 61, twist: 100));
        Assert.NotNull(got);
        Assert.Equal(52, got!.ClientX);
        Assert.Equal(52 + 100, got.ScreenX);
        Assert.Equal(61 + 40, got.ScreenY);
        Assert.Equal(52, got.PageX);
        Assert.Equal(10, got.RadiusX);
        Assert.Equal(15, got.RadiusY);
        Assert.Equal(10, got.RotationAngle);
        Assert.Equal(0.5, got.Force);
    }

    [Fact]
    public void TouchIdentifiersCountFromZeroAndRestartAfterAllLift()
    {
        InteractivePage p = Ix.Page("<div style='height:100px'></div>", 300, 200);
        var log = Record(p);
        p.HandlePointer(T(PointerAction.Down, 2, 10, 10));
        p.HandlePointer(T(PointerAction.Down, 3, 60, 10));
        p.HandlePointer(T(PointerAction.Up, 2, 10, 10));
        p.HandlePointer(T(PointerAction.Down, 4, 90, 10));
        p.HandlePointer(T(PointerAction.Up, 3, 60, 10));
        p.HandlePointer(T(PointerAction.Up, 4, 90, 10));
        p.HandlePointer(T(PointerAction.Down, 5, 10, 10));
        // starts: 0, 1, then a third while 1 is still down (2), then after all lifted, 0 again; ends carry the contact's own id.
        Assert.Equal(new[] { ("touchstart", 0), ("touchstart", 1), ("touchend", 0), ("touchstart", 2), ("touchend", 1), ("touchend", 2), ("touchstart", 0) },
            log.Select(l => (l.Type, l.Ids[0])).ToArray());
    }

    [Fact]
    public void PointerIdIsUnchangedByTouchIdentifiers()
    {
        InteractivePage p = Ix.Page("<div style='height:100px'></div>", 300, 200);
        int pointerId = -1, touchId = -1;
        p.Events.AddEventListener(EventTarget.Window, "pointerdown", e => pointerId = ((PointerEvent)e).PointerId);
        p.Events.AddEventListener(EventTarget.Window, "touchstart", e => touchId = ((TouchEvent)e).ChangedTouches[0].Identifier);
        p.HandlePointer(T(PointerAction.Down, 9, 10, 10));
        Assert.Equal(9, pointerId);
        Assert.Equal(0, touchId);
    }

    [Fact]
    public void ValueIncludesThePreeditWhileComposingAndIsComposingSaysSo()
    {
        InteractivePage p = Ix.Page("<input id=a value='ab'><input id=b>", 300, 100);
        Node a = Ix.Id(p, "a"), b = Ix.Id(p, "b");
        p.Focus(a);
        Assert.False(p.IsComposing);
        Assert.False(p.IsComposingIn(a));
        p.SetSelection(a, 1, 1);
        p.CompositionStart();
        p.CompositionUpdate("かな", 2);
        Assert.True(p.IsComposing);
        Assert.True(p.IsComposingIn(a));
        Assert.False(p.IsComposingIn(b));
        Assert.Equal("aかなb", p.GetValue(a));
        p.CompositionEnd("か");
        Assert.False(p.IsComposingIn(a));
        Assert.Equal("aかb", p.GetValue(a));
    }

    [Fact]
    public void CommittedValueAndPreeditRangeSeparateThePreeditFromTheValue()
    {
        InteractivePage p = Ix.Page("<input id=a value='xy'>", 300, 100);
        Node a = Ix.Id(p, "a");
        p.Focus(a);
        p.SetSelection(a, 1, 1);
        Assert.False(p.TryGetPreeditRange(a, out _, out _));
        p.CompositionStart();
        p.CompositionUpdate("ni");
        Assert.Equal("xniy", p.GetValue(a));
        Assert.Equal("xy", p.GetCommittedValue(a));
        Assert.True(p.TryGetPreeditRange(a, out int start, out int length));
        Assert.Equal((1, 2), (start, length));

        // A host that writes back the displayed value it read changes nothing: the preedit stays a preedit.
        p.SetValue(a, p.GetValue(a));
        Assert.True(p.IsComposingIn(a));
        Assert.Equal("xy", p.GetCommittedValue(a));
        p.CompositionEnd("\u4f60");
        Assert.Equal("x\u4f60y", p.GetValue(a));
        Assert.Equal("x\u4f60y", p.GetCommittedValue(a));
        Assert.False(p.TryGetPreeditRange(a, out _, out _));
    }

    [Fact]
    public void WritingADifferentValueDuringACompositionCancelsIt()
    {
        InteractivePage p = Ix.Page("<input id=a>", 300, 100);
        Node a = Ix.Id(p, "a");
        p.Focus(a);
        p.CompositionStart();
        p.CompositionUpdate("ni");
        p.SetValue(a, "fresh");
        Assert.False(p.IsComposingIn(a));
        Assert.Equal("fresh", p.GetValue(a));
    }
}
