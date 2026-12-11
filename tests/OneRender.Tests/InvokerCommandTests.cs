using OneRender.Interaction;
using RecursiveAI.OneHtml;
using Xunit;

namespace OneRender.Tests;

/// <summary>The <c>command</c> and <c>commandfor</c> attributes of a button (HTML §4.10.6), checked against what Chrome does with the same pages.</summary>
public class InvokerCommandTests
{
    private const string Page =
        "<button id=show command=show-modal commandfor=d>show</button>" +
        "<dialog id=d><button id=close command=close commandfor=d value=done>c</button><button id=rc command=request-close commandfor=d value=asked>r</button></dialog>" +
        "<button id=tp command=toggle-popover commandfor=p>tp</button><button id=sp command=show-popover commandfor=p>sp</button><button id=hp command=hide-popover commandfor=p>hp</button>" +
        "<div id=p popover>pop</div>" +
        "<button id=custom command=--my-cmd commandfor=t>c</button><button id=unknown command=bogus commandfor=t>u</button><button id=nofor command=show-modal>n</button>" +
        "<button id=missing command=show-modal commandfor=nope>m</button><button id=dis command=show-modal commandfor=d disabled>d</button>" +
        "<button id=onDiv command=show-modal commandfor=t>od</button><button id=upper command=SHOW-MODAL commandfor=d>up</button>" +
        "<form><button id=sub command=show-modal commandfor=d>s</button><button id=typed type=button command=show-modal commandfor=d>b</button></form>" +
        "<input id=inp type=button command=show-modal commandfor=d value=i><div id=t>target</div>";

    private static InteractivePage Make() => Ix.Page(Page, 500, 400);

    private static void Click(InteractivePage p, string id)
    {
        Node n = Ix.Id(p, id);
        var r = p.Layout.GetBoundingClientRect(n);
        double x = r.X + 2, y = r.Y + 2;
        p.HandlePointer(Ix.Move(x, y, 1));
        p.HandlePointer(Ix.Down(x, y, 2));
        p.HandlePointer(Ix.Up(x, y, 3));
    }

    private static bool Open(InteractivePage p, string id) => p.Layout.GetBoundingClientRect(Ix.Id(p, id)).Width > 0;

    [Fact]
    public void ShowModalOpensTheDialogAndCloseClosesItWithTheButtonsValue()
    {
        InteractivePage p = Make();
        Click(p, "show");
        Assert.True(Open(p, "d"));
        Assert.True(p.IsModalElement(Ix.Id(p, "d")));
        Click(p, "close");
        Assert.False(Open(p, "d"));
        Assert.Equal("done", p.GetReturnValue(Ix.Id(p, "d")));
    }

    [Fact]
    public void TheCommandEventReachesTheTargetFirstWithTheCommandAndTheButton()
    {
        InteractivePage p = Make();
        var log = new List<string>();
        Node d = Ix.Id(p, "d");
        p.Events.AddEventListener(EventTarget.Of(d), "command", e => { var c = (CommandEvent)e; log.Add($"at-target {c.Command} {Ix.IdOf(c.Source)} cancelable={c.Cancelable} bubbles={c.Bubbles} composed={c.Composed} open={Open(p, "d")}"); });
        p.Events.AddEventListener(EventTarget.Window, "command", e => log.Add($"window-capture {e.Phase}"), new EventListenerOptions { Capture = true });
        Click(p, "show");
        Assert.Equal(
            ["window-capture Capturing", "at-target show-modal show cancelable=True bubbles=False composed=False open=False"],
            log);
    }

    [Fact]
    public void CancelingTheCommandEventStopsTheAction()
    {
        InteractivePage p = Make();
        EventListener cancel = e => e.PreventDefault();
        p.Events.AddEventListener(EventTarget.Of(Ix.Id(p, "d")), "command", cancel);
        Click(p, "show");
        Assert.False(Open(p, "d"));
        p.Events.RemoveEventListener(EventTarget.Of(Ix.Id(p, "d")), "command", cancel);
        Click(p, "show");
        Assert.True(Open(p, "d"));
        p.Events.AddEventListener(EventTarget.Of(Ix.Id(p, "d")), "command", cancel);
        Click(p, "close");
        Assert.True(Open(p, "d"));
    }

    [Fact]
    public void RequestCloseSendsCancelFirstAndASetValueWinsWhenItCloses()
    {
        InteractivePage p = Make();
        Click(p, "show");
        var log = new List<string>();
        EventListener stop = e => { log.Add("cancel"); e.PreventDefault(); };
        p.Events.AddEventListener(EventTarget.Of(Ix.Id(p, "d")), "cancel", stop);
        Click(p, "rc");
        Assert.Equal(["cancel"], log);
        Assert.True(Open(p, "d"));
        p.Events.RemoveEventListener(EventTarget.Of(Ix.Id(p, "d")), "cancel", stop);
        Click(p, "rc");
        Assert.False(Open(p, "d"));
        Assert.Equal("asked", p.GetReturnValue(Ix.Id(p, "d")));
    }

    [Fact]
    public void PopoverCommandsShowHideAndToggleAndTheInvokerIsRemembered()
    {
        InteractivePage p = Make();
        Node pop = Ix.Id(p, "p");
        Click(p, "tp");
        Assert.True(p.IsPopoverShowing(pop));
        Click(p, "sp");
        Assert.True(p.IsPopoverShowing(pop));
        Click(p, "hp");
        Assert.False(p.IsPopoverShowing(pop));
        Click(p, "hp");
        Assert.False(p.IsPopoverShowing(pop));
        Click(p, "sp");
        Assert.True(p.IsPopoverShowing(pop));
        Click(p, "tp");
        Assert.False(p.IsPopoverShowing(pop));
    }

    [Fact]
    public void ACustomCommandOnlyFiresTheEventAndKeepsItsCase()
    {
        InteractivePage p = Make();
        var log = new List<string>();
        p.Events.AddEventListener(EventTarget.Of(Ix.Id(p, "t")), "command", e => log.Add(((CommandEvent)e).Command));
        Click(p, "custom");
        Assert.Equal(["--my-cmd"], log);
    }

    [Fact]
    public void NothingHappensOrFiresForUnknownCommandsMissingTargetsDisabledButtonsOrAWrongTargetKind()
    {
        InteractivePage p = Make();
        var log = new List<string>();
        foreach (string id in new[] { "t", "d" })
        {
            p.Events.AddEventListener(EventTarget.Of(Ix.Id(p, id)), "command", e => log.Add(id));
        }

        foreach (string id in new[] { "unknown", "nofor", "missing", "dis", "onDiv", "inp" })
        {
            Click(p, id);
        }

        Assert.Empty(log);
        Assert.False(Open(p, "d"));
    }

    [Fact]
    public void TheCommandNameIsAsciiCaseInsensitive()
    {
        InteractivePage p = Make();
        Click(p, "upper");
        Assert.True(Open(p, "d"));
    }

    [Fact]
    public void ASubmitButtonInAFormSubmitsInsteadAndAButtonTypedButtonRunsItsCommand()
    {
        InteractivePage p = Make();
        Click(p, "sub");
        Assert.False(Open(p, "d"));
        Click(p, "typed");
        Assert.True(Open(p, "d"));
    }

    [Fact]
    public void RequestCloseDialogIsTheApiBehindTheCommand()
    {
        InteractivePage p = Make();
        Click(p, "show");
        p.RequestCloseDialog(Ix.Id(p, "d"));
        Assert.False(Open(p, "d"));
        Assert.Throws<ArgumentException>(() => p.RequestCloseDialog(Ix.Id(p, "t")));
    }
}
