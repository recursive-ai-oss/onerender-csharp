using System.Linq;
using OneRender.Interaction;
using RecursiveAI.OneHtml;
using Xunit;

namespace OneRender.Tests;

/// <summary>Input event order, presence and trust (UI Events, Pointer Events, HTML), checked against a Chrome 156 trace of the same steps.</summary>
public class InputFidelityTests
{
    private const string Page =
        "<div id=box tabindex=-1 style='position:absolute;left:20px;top:20px;width:200px;height:80px'></div>" +
        "<input id=inp style='position:absolute;left:20px;top:120px;width:160px;height:24px'>" +
        "<button id=btn style='position:absolute;left:20px;top:170px;width:100px;height:30px'>go</button>";

    private static InteractivePage Open() => Ix.Page(Page, 400, 260);

    private static PointerInput SecondaryDown(double t) => new() { Action = PointerAction.Down, X = 120, Y = 60, Time = t, Button = 2, Buttons = MouseButtons.Secondary };

    private static PointerInput SecondaryUp(double t) => new() { Action = PointerAction.Up, X = 120, Y = 60, Time = t, Button = 2, Buttons = MouseButtons.None };

    // One line per event with the fields the trace compares, seen from a capturing listener on the document.
    private static List<string> Log(InteractivePage p, params string[] types)
    {
        var log = new List<string>();
        foreach (string t in types)
        {
            p.Events.AddEventListener(p.DocumentTarget, t, e => log.Add(Line(e)), new EventListenerOptions { Capture = true });
        }

        return log;
    }

    private static string Name(EventTarget t) => t.IsNull ? "-" : t.IsDocument ? "#document" : Ix.IdOf(t.Node);

    private static string Line(DomEvent e)
    {
        string s = e.Type + "@" + Name(e.Target) + (e.IsTrusted ? " trusted" : " untrusted") + (e.Bubbles ? " bubbles" : string.Empty);
        if (e is UIEvent u && e is not KeyboardEvent)
        {
            s += " detail=" + u.Detail;
        }

        if (e is MouseEvent m)
        {
            s += " btn=" + m.Button + " btns=" + (int)m.Buttons + " s=" + m.ScreenX + "," + m.ScreenY;
        }

        if (e is KeyboardEvent k)
        {
            s += " key=" + k.Key + " kc=" + k.KeyCode + " cc=" + k.CharCode;
        }

        return s;
    }

    [Fact]
    public void HostClickCountBecomesDetailAndFiresDblclick()
    {
        InteractivePage p = Open();
        List<string> log = Log(p, "mousedown", "mouseup", "click", "dblclick");
        p.HandlePointer(Ix.Move(120, 60, 1));
        // One press the system numbers 2: no earlier press, yet detail is 2 throughout.
        p.HandlePointer(new PointerInput { Action = PointerAction.Down, X = 120, Y = 60, Time = 10, Button = 0, Buttons = MouseButtons.Primary, ClickCount = 2 });
        p.HandlePointer(Ix.Up(120, 60, 20));
        Assert.Equal(
            [
                "mousedown@box trusted bubbles detail=2 btn=0 btns=1 s=120,60",
                "mouseup@box trusted bubbles detail=2 btn=0 btns=0 s=120,60",
                "click@box trusted bubbles detail=2 btn=0 btns=0 s=120,60",
                "dblclick@box trusted bubbles detail=2 btn=0 btns=0 s=120,60",
            ],
            log);
    }

    [Fact]
    public void WithoutAHostCountThePageCountsByTimeAndDistance()
    {
        InteractivePage p = Open();
        List<string> log = Log(p, "click");
        for (int i = 0; i < 3; i++)
        {
            p.HandlePointer(Ix.Down(120, 60, 100 + (i * 100)));
            p.HandlePointer(Ix.Up(120, 60, 120 + (i * 100)));
        }

        Assert.Equal(["detail=1", "detail=2", "detail=3"], log.Select(l => l[(l.IndexOf("detail", StringComparison.Ordinal))..].Split(' ')[0]));
    }

    [Fact]
    public void KeypressFollowsKeydownAndPrecedesBeforeinput()
    {
        InteractivePage p = Open();
        p.HandlePointer(Ix.Down(100, 130, 1));
        p.HandlePointer(Ix.Up(100, 130, 2));
        List<string> log = Log(p, "keydown", "keypress", "beforeinput", "input", "keyup");
        p.HandleKey(new KeyInput { Key = "a", Code = "KeyA", Down = true });
        p.HandleKey(new KeyInput { Key = "a", Code = "KeyA", Down = false });
        p.HandleKey(new KeyInput { Key = "A", Code = "KeyA", Down = true, Modifiers = KeyModifiers.Shift });
        p.HandleKey(new KeyInput { Key = "Backspace", Code = "Backspace", Down = true });
        p.HandleKey(new KeyInput { Key = "Tab", Code = "Tab", Down = true });
        Assert.Equal(
            [
                "keydown@inp trusted bubbles key=a kc=65 cc=0",
                "keypress@inp trusted bubbles key=a kc=97 cc=97",
                "beforeinput@inp trusted bubbles",
                "input@inp trusted bubbles",
                "keyup@inp trusted bubbles key=a kc=65 cc=0",
                "keydown@inp trusted bubbles key=A kc=65 cc=0",
                "keypress@inp trusted bubbles key=A kc=65 cc=65",
                "beforeinput@inp trusted bubbles",
                "input@inp trusted bubbles",
                "keydown@inp trusted bubbles key=Backspace kc=8 cc=0",
                "beforeinput@inp trusted bubbles",
                "input@inp trusted bubbles",
                "keydown@inp trusted bubbles key=Tab kc=9 cc=0",
            ],
            log.Select(l => l.StartsWith("beforeinput", StringComparison.Ordinal) || l.StartsWith("input", StringComparison.Ordinal) ? l[..(l.IndexOf("bubbles", StringComparison.Ordinal) + 7)] : l));
    }

    [Fact]
    public void CancelingKeypressStopsTheTyping()
    {
        InteractivePage p = Open();
        p.HandlePointer(Ix.Down(100, 130, 1));
        p.HandlePointer(Ix.Up(100, 130, 2));
        p.Events.AddEventListener(p.DocumentTarget, "keypress", e => e.PreventDefault());
        InputOutcome o = p.HandleKey(new KeyInput { Key = "x", Code = "KeyX", Down = true });
        Assert.True((o & InputOutcome.DefaultPrevented) != 0);
        Assert.Equal(string.Empty, p.GetValue(Ix.Id(p, "inp")));
    }

    [Fact]
    public void KeypressSkipsCommandChordsAndNonCharacterKeys()
    {
        InteractivePage p = Open();
        List<string> log = Log(p, "keypress");
        p.HandleKey(new KeyInput { Key = "c", Code = "KeyC", Down = true, Modifiers = KeyModifiers.Control });
        p.HandleKey(new KeyInput { Key = "ArrowDown", Code = "ArrowDown", Down = true });
        p.HandleKey(new KeyInput { Key = "Escape", Code = "Escape", Down = true });
        Assert.Empty(log);
        p.HandleKey(new KeyInput { Key = "Enter", Code = "Enter", Down = true });
        Assert.Equal(["keypress@body trusted bubbles key=Enter kc=13 cc=13"], log);
    }

    [Fact]
    public void ContextmenuFollowsTheSecondaryPressAndAuxclickTheRelease()
    {
        InteractivePage p = Open();
        p.HandlePointer(Ix.Move(120, 60, 1));
        List<string> log = Log(p, "pointerdown", "mousedown", "contextmenu", "pointerup", "mouseup", "auxclick", "click");
        p.HandlePointer(SecondaryDown(2));
        p.HandlePointer(SecondaryUp(3));
        Assert.Equal(
            [
                "pointerdown@box trusted bubbles detail=0 btn=2 btns=2 s=120,60",
                "mousedown@box trusted bubbles detail=1 btn=2 btns=2 s=120,60",
                "contextmenu@box trusted bubbles detail=0 btn=2 btns=2 s=120,60",
                "pointerup@box trusted bubbles detail=0 btn=2 btns=0 s=120,60",
                "mouseup@box trusted bubbles detail=1 btn=2 btns=0 s=120,60",
                "auxclick@box trusted bubbles detail=1 btn=2 btns=0 s=120,60",
            ],
            log);
    }

    [Fact]
    public void CancelingContextmenuReportsDefaultPrevented()
    {
        InteractivePage p = Open();
        p.Events.AddEventListener(p.DocumentTarget, "contextmenu", e => e.PreventDefault());
        InputOutcome o = p.HandlePointer(SecondaryDown(2));
        Assert.True((o & InputOutcome.DefaultPrevented) != 0);
    }

    [Fact]
    public void ChangeOnBlurIsTrustedAndBubbles()
    {
        InteractivePage p = Open();
        p.HandlePointer(Ix.Down(100, 130, 1));
        p.HandlePointer(Ix.Up(100, 130, 2));
        p.HandleKey(new KeyInput { Key = "a", Code = "KeyA", Down = true });
        List<string> log = Log(p, "change");
        p.HandleKey(new KeyInput { Key = "Tab", Code = "Tab", Down = true });
        Assert.Equal(["change@inp trusted bubbles"], log);
    }

    [Fact]
    public void BoundaryEventsAreGroupedByDeviceAndEnterStartsAtTheDocument()
    {
        InteractivePage p = Open();
        var log = new List<string>();
        foreach (string t in new[] { "pointerover", "pointerenter", "mouseover", "mouseenter", "pointerout", "pointerleave", "mouseout", "mouseleave" })
        {
            p.Events.AddEventListener(p.DocumentTarget, t, e => log.Add(e.Type + "@" + Name(e.Target)), new EventListenerOptions { Capture = true });
        }

        p.HandlePointer(Ix.Move(70, 185, 1));
        Assert.Equal(
            [
                "pointerover@btn", "pointerenter@#document", "pointerenter@html", "pointerenter@body", "pointerenter@btn",
                "mouseover@btn", "mouseenter@#document", "mouseenter@html", "mouseenter@body", "mouseenter@btn",
            ],
            log);
        log.Clear();
        p.HandlePointer(Ix.Move(120, 60, 2));
        Assert.Equal(
            [
                "pointerout@btn", "pointerleave@btn", "pointerover@box", "pointerenter@box",
                "mouseout@btn", "mouseleave@btn", "mouseover@box", "mouseenter@box",
            ],
            log);
        log.Clear();
        p.HandlePointer(new PointerInput { Action = PointerAction.Leave, X = -5, Y = -5, Time = 3 });
        Assert.Equal(
            [
                "pointerout@box", "pointerleave@box", "pointerleave@body", "pointerleave@html", "pointerleave@#document",
                "mouseout@box", "mouseleave@box", "mouseleave@body", "mouseleave@html", "mouseleave@#document",
            ],
            log);
    }

    [Fact]
    public void ScreenPositionIsClientPlusTheHostsOffset()
    {
        InteractivePage p = Open();
        p.ScreenOffsetX = 10;
        p.ScreenOffsetY = 210;
        List<string> log = Log(p, "pointermove", "wheel");
        p.HandlePointer(Ix.Move(70, 185, 1));
        p.HandleWheel(new WheelInput { X = 70, Y = 185, DeltaY = 1, Time = 2 });
        Assert.All(log, l => Assert.Contains("s=80,395", l, StringComparison.Ordinal));
        Assert.Equal(2, log.Count);
    }

    [Fact]
    public void PenAndTouchCarryTheirPointerFields()
    {
        InteractivePage p = Open();
        var seen = new List<PointerEvent>();
        var copy = new List<string>();
        p.Events.AddEventListener(p.DocumentTarget, "pointerdown", e =>
        {
            var pe = (PointerEvent)e;
            copy.Add($"{pe.PointerType} id={pe.PointerId} primary={pe.IsPrimary} p={pe.Pressure} w={pe.Width}x{pe.Height} tilt={pe.TiltX},{pe.TiltY} twist={pe.Twist} tp={pe.TangentialPressure}");
            seen.Add(pe);
        }, new EventListenerOptions { Capture = true });
        p.HandlePointer(new PointerInput { Action = PointerAction.Move, X = 120, Y = 60, PointerId = 7, PointerType = "pen", Time = 1 });
        p.HandlePointer(new PointerInput
        {
            Action = PointerAction.Down, X = 120, Y = 60, PointerId = 7, PointerType = "pen", Button = 0, Buttons = MouseButtons.Primary, Time = 2,
            Pressure = 0.25, TiltX = 30, TiltY = -45, Twist = 90, TangentialPressure = 0.5,
        });
        p.HandlePointer(new PointerInput { Action = PointerAction.Down, X = 130, Y = 60, PointerId = 9, PointerType = "touch", Buttons = MouseButtons.Primary, Time = 3, Width = 20, Height = 24, NotPrimary = true });
        Assert.Equal(
            ["pen id=7 primary=True p=0.25 w=1x1 tilt=30,-45 twist=90 tp=0.5", "touch id=9 primary=False p=0.5 w=20x24 tilt=0,0 twist=0 tp=0"],
            copy);
    }

    [Fact]
    public void TouchFollowsTheNoHoverMouseMapping()
    {
        InteractivePage p = Open();
        var log = new List<string>();
        foreach (string t in new[] { "pointerover", "pointerenter", "mouseover", "mouseenter", "mousemove", "pointerdown", "mousedown", "pointerup", "mouseup", "pointerout", "pointerleave", "mouseout", "mouseleave", "click", "gotpointercapture", "lostpointercapture" })
        {
            p.Events.AddEventListener(EventTarget.Of(Ix.Id(p, "box")), t, e => log.Add(e.Type));
        }

        p.HandlePointer(new PointerInput { Action = PointerAction.Down, X = 120, Y = 60, PointerId = 3, PointerType = "touch", Buttons = MouseButtons.Primary, Time = 1 });
        p.HandlePointer(new PointerInput { Action = PointerAction.Up, X = 120, Y = 60, PointerId = 3, PointerType = "touch", Button = 0, Buttons = MouseButtons.None, Time = 2 });
        // Pointer Events §11.3: the mouse events follow the tap and enter the element first; plus implicit capture (§9.4): the capture is announced before the next event and ends after pointerup.
        Assert.Equal(
            [
                "pointerover", "pointerenter", "pointerdown", "gotpointercapture", "pointerup", "lostpointercapture", "pointerout", "pointerleave",
                "mouseover", "mouseenter", "mousemove", "mousedown", "mouseup", "click",
            ],
            log);
    }

    [Fact]
    public void ATouchReleasedByTheDownListenerIsNotCaptured()
    {
        InteractivePage p = Open();
        Node box = Ix.Id(p, "box");
        p.Events.AddEventListener(EventTarget.Of(box), "pointerdown", _ => Assert.Equal(PointerCaptureResult.Applied, p.ReleasePointerCapture(3, box)));
        var log = new List<string>();
        p.Events.AddEventListener(EventTarget.Of(box), "gotpointercapture", e => log.Add(e.Type));
        p.Events.AddEventListener(EventTarget.Of(box), "lostpointercapture", e => log.Add(e.Type));
        p.HandlePointer(new PointerInput { Action = PointerAction.Down, X = 120, Y = 60, PointerId = 3, PointerType = "touch", Buttons = MouseButtons.Primary, Time = 1 });
        p.HandlePointer(new PointerInput { Action = PointerAction.Up, X = 120, Y = 60, PointerId = 3, PointerType = "touch", Buttons = MouseButtons.None, Time = 2 });
        Assert.Empty(log);
    }
}

/// <summary>Pointer capture (Pointer Events §9), the assertions of WPT pointerevents/pointerevent_*pointercapture* written as C# tests.</summary>
public class PointerCaptureTests
{
    private const string Page =
        "<div id=t0 style='position:absolute;left:0;top:0;width:100px;height:100px'></div>" +
        "<div id=t1 style='position:absolute;left:150px;top:0;width:100px;height:100px'></div>";

    private static InteractivePage Open() => Ix.Page(Page, 400, 300);

    private static List<string> Watch(InteractivePage p, string id, params string[] types)
    {
        var log = new List<string>();
        foreach (string t in types)
        {
            p.Events.AddEventListener(EventTarget.Of(Ix.Id(p, id)), t, e => log.Add(e.Type + "@" + id));
        }

        return log;
    }

    [Fact]
    public void SetOnPointerdownGivesGotThenRoutesLaterEventsToTheTargetAndLostComesAfterPointerup()
    {
        InteractivePage p = Open();
        Node t0 = Ix.Id(p, "t0");
        p.Events.AddEventListener(EventTarget.Of(t0), "pointerdown", _ =>
        {
            Assert.Equal(PointerCaptureResult.Applied, p.SetPointerCapture(1, t0));
            // setPointerCapture then hasPointerCapture: true at once, before gotpointercapture.
            Assert.True(p.HasPointerCapture(1, t0));
        });
        var log = new List<string>();
        foreach (string t in new[] { "pointerdown", "gotpointercapture", "pointermove", "mousemove", "pointerup", "mouseup", "lostpointercapture", "pointerout", "pointerover", "pointerleave", "pointerenter" })
        {
            p.Events.AddEventListener(EventTarget.Of(t0), t, e => log.Add(e.Type));
            p.Events.AddEventListener(EventTarget.Of(Ix.Id(p, "t1")), t, e => log.Add(e.Type + "@t1"));
        }

        p.HandlePointer(Ix.Move(50, 50, 1));
        log.Clear();
        p.HandlePointer(Ix.Down(50, 50, 2));
        p.HandlePointer(Ix.Move(200, 50, 3, MouseButtons.Primary));
        p.HandlePointer(Ix.Up(200, 50, 4));
        // The pointer is over t1 at release: lost is announced after pointerup and mouseup, then the boundary events move it to t1.
        Assert.Equal(
            [
                "pointerdown", "gotpointercapture", "pointermove", "mousemove", "pointerup", "mouseup", "lostpointercapture",
                "pointerout", "pointerleave", "pointerover@t1", "pointerenter@t1",
            ],
            log);
        Assert.False(p.HasPointerCapture(1, t0));
    }

    [Fact]
    public void WhileCapturedNothingFiresAtWhatIsUnderThePointer()
    {
        InteractivePage p = Open();
        Node t0 = Ix.Id(p, "t0");
        p.HandlePointer(Ix.Move(50, 50, 1));
        p.HandlePointer(Ix.Down(50, 50, 2));
        Assert.Equal(PointerCaptureResult.Applied, p.SetPointerCapture(1, t0));
        var log = Watch(p, "t1", "pointerover", "pointerenter", "pointermove", "mousemove", "mouseover");
        List<string> own = Watch(p, "t0", "pointermove", "mousemove");
        p.HandlePointer(Ix.Move(200, 50, 3, MouseButtons.Primary));
        p.HandlePointer(Ix.Move(210, 50, 4, MouseButtons.Primary));
        Assert.Empty(log);
        Assert.Equal(["pointermove@t0", "mousemove@t0", "pointermove@t0", "mousemove@t0"], own);
        Assert.Equal("t0", Ix.IdOf(p.HoveredElement));
    }

    [Fact]
    public void OverridingThePendingCaptureGivesGotOnlyToTheLastElement()
    {
        InteractivePage p = Open();
        Node t0 = Ix.Id(p, "t0"), t1 = Ix.Id(p, "t1");
        var log = new List<string>();
        foreach (string id in new[] { "t0", "t1" })
        {
            foreach (string t in new[] { "gotpointercapture", "lostpointercapture" })
            {
                p.Events.AddEventListener(EventTarget.Of(Ix.Id(p, id)), t, e => log.Add(e.Type + "@" + id));
            }
        }

        p.Events.AddEventListener(EventTarget.Of(t0), "pointerdown", _ =>
        {
            p.SetPointerCapture(1, t0);
            Assert.True(p.HasPointerCapture(1, t0));
            p.SetPointerCapture(1, t1);
            Assert.False(p.HasPointerCapture(1, t0));
            Assert.True(p.HasPointerCapture(1, t1));
        });
        p.HandlePointer(Ix.Move(50, 50, 1));
        p.HandlePointer(Ix.Down(50, 50, 2));
        p.HandlePointer(Ix.Move(60, 60, 3, MouseButtons.Primary));
        p.HandlePointer(Ix.Up(60, 60, 4));
        Assert.Equal(["gotpointercapture@t1", "lostpointercapture@t1"], log);
    }

    [Fact]
    public void ReleaseRightAfterCaptureFiresNeitherEvent()
    {
        InteractivePage p = Open();
        Node t0 = Ix.Id(p, "t0");
        var log = Watch(p, "t0", "gotpointercapture", "lostpointercapture");
        p.Events.AddEventListener(EventTarget.Of(t0), "pointerdown", _ =>
        {
            p.SetPointerCapture(1, t0);
            Assert.Equal(PointerCaptureResult.Applied, p.ReleasePointerCapture(1, t0));
            Assert.False(p.HasPointerCapture(1, t0));
        });
        p.HandlePointer(Ix.Move(50, 50, 1));
        p.HandlePointer(Ix.Down(50, 50, 2));
        p.HandlePointer(Ix.Move(60, 60, 3, MouseButtons.Primary));
        p.HandlePointer(Ix.Up(60, 60, 4));
        Assert.Empty(log);
    }

    [Fact]
    public void ReleasingForAnotherElementOrAnUnknownPointerDoesNotCapture()
    {
        InteractivePage p = Open();
        Node t0 = Ix.Id(p, "t0"), t1 = Ix.Id(p, "t1");
        p.HandlePointer(Ix.Move(50, 50, 1));
        p.HandlePointer(Ix.Down(50, 50, 2));
        Assert.Equal(PointerCaptureResult.Applied, p.SetPointerCapture(1, t0));
        Assert.Equal(PointerCaptureResult.NoEffect, p.ReleasePointerCapture(1, t1));
        Assert.True(p.HasPointerCapture(1, t0));
        // WPT invalid_pointerid: an id no pointer has is a NotFoundError for set and for release.
        Assert.Equal(PointerCaptureResult.InvalidPointerId, p.SetPointerCapture(1234, t0));
        Assert.Equal(PointerCaptureResult.InvalidPointerId, p.ReleasePointerCapture(1234, t0));
        Assert.False(p.HasPointerCapture(1234, t0));
    }

    [Fact]
    public void ACaptureAskedWithNoButtonDownHasNoEffect()
    {
        InteractivePage p = Open();
        Node t0 = Ix.Id(p, "t0");
        var log = Watch(p, "t0", "gotpointercapture", "pointerout");
        p.Events.AddEventListener(EventTarget.Of(t0), "pointerover", _ => Assert.Equal(PointerCaptureResult.NoEffect, p.SetPointerCapture(1, t0)));
        p.HandlePointer(Ix.Move(50, 50, 1));
        p.HandlePointer(Ix.Move(200, 50, 2));
        // Inactive button state: the move out of t0 still produces pointerout, and nothing was captured.
        Assert.Equal(["pointerout@t0"], log);
    }

    [Fact]
    public void AnElementOutsideTheDocumentCannotCapture()
    {
        InteractivePage p = Open();
        Assert.Equal(PointerCaptureResult.NotConnected, p.SetPointerCapture(1, default));
    }

    [Fact]
    public void NothingReachesTheCapturedElementBeforeLostpointercapture()
    {
        InteractivePage p = Open();
        Node t0 = Ix.Id(p, "t0");
        p.Events.AddEventListener(EventTarget.Of(t0), "pointerdown", _ => p.SetPointerCapture(1, t0));
        var log = new List<string>();
        foreach (string t in new[] { "gotpointercapture", "lostpointercapture", "pointermove", "pointerup", "pointerout", "pointerleave", "pointerover", "pointerenter" })
        {
            p.Events.AddEventListener(EventTarget.Of(t0), t, e => log.Add(e.Type));
        }

        p.HandlePointer(Ix.Move(10, 10, 1));
        p.HandlePointer(Ix.Down(10, 10, 2));
        log.Clear();
        p.HandlePointer(Ix.Move(12, 10, 3, MouseButtons.Primary));
        p.HandlePointer(Ix.Move(15, 10, 4, MouseButtons.Primary));
        p.HandlePointer(Ix.Up(15, 10, 5));
        Assert.Equal(["gotpointercapture", "pointermove", "pointermove", "pointerup", "lostpointercapture"], log);
    }

    [Fact]
    public void PointerOverOnTheCaptureTargetHasARelatedTarget()
    {
        InteractivePage p = Open();
        Node t0 = Ix.Id(p, "t0");
        p.HandlePointer(Ix.Move(200, 50, 1));
        p.HandlePointer(Ix.Down(200, 50, 2));
        Assert.Equal(PointerCaptureResult.Applied, p.SetPointerCapture(1, t0));
        EventTarget related = default;
        var seen = new List<string>();
        p.Events.AddEventListener(EventTarget.Of(t0), "pointerover", e => { related = ((PointerEvent)e).RelatedTarget; seen.Add(e.Type); });
        p.HandlePointer(Ix.Move(210, 50, 3, MouseButtons.Primary));
        Assert.Equal(["pointerover"], seen);
        Assert.Equal("t0", Ix.IdOf(p.HoveredElement));
        Assert.Equal("t1", Ix.IdOf(related.Node));
    }

    [Fact]
    public void ClicksDuringCaptureGoToTheCommonAncestorOfPressAndTheCaptureTarget()
    {
        InteractivePage p = Open();
        Node t0 = Ix.Id(p, "t0");
        p.Events.AddEventListener(EventTarget.Of(t0), "pointerdown", _ => p.SetPointerCapture(1, t0));
        var log = new List<string>();
        p.Events.AddEventListener(p.DocumentTarget, "click", e => log.Add("click@" + Name(e.Target)), new EventListenerOptions { Capture = true });
        p.HandlePointer(Ix.Move(50, 50, 1));
        p.HandlePointer(Ix.Down(50, 50, 2));
        p.HandlePointer(Ix.Up(200, 50, 3));
        Assert.Equal(["click@t0"], log);
    }

    private static string Name(EventTarget t) => Ix.IdOf(t.Node);

    [Fact]
    public void PointerMovesWhileCapturedAllocateNothing()
    {
        InteractivePage p = Open();
        Node t0 = Ix.Id(p, "t0");
        p.Events.AddEventListener(EventTarget.Of(t0), "pointerdown", _ => p.SetPointerCapture(1, t0));
        int n = 0;
        p.Events.AddEventListener(EventTarget.Window, "pointermove", _ => n++);
        p.HandlePointer(Ix.Move(10, 10, 1));
        p.HandlePointer(Ix.Down(10, 10, 2));
        double x = 10;
        for (int i = 0; i < 300; i++)
        {
            x = x > 300 ? 10 : x + 1;
            p.HandlePointer(Ix.Move(x, 10, 3 + i, MouseButtons.Primary));
        }

        long before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 200; i++)
        {
            x = x > 300 ? 10 : x + 1;
            p.HandlePointer(Ix.Move(x, 10, 400 + i, MouseButtons.Primary));
        }

        // Two consecutive windows: a late JIT compile may land on one, never on both.
        long a = GC.GetAllocatedBytesForCurrentThread() - before;
        before = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 200; i++)
        {
            x = x > 300 ? 10 : x + 1;
            p.HandlePointer(Ix.Move(x, 10, 700 + i, MouseButtons.Primary));
        }

        long b = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.Equal(0, Math.Min(a, b));
        Assert.True(n > 600);
    }
}
