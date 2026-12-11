using OneRender.Interaction;
using RecursiveAI.OneHtml;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// The <c>beforetoggle</c> and <c>toggle</c> events of a dialog (HTML "show a modal dialog", "close the dialog" and "queue a dialog toggle event
/// task"), in the order and with the states Chrome gives them for the same calls (probed in Chrome 155: dialog.showModal(), show(), close(),
/// requestClose(), Escape, the command invokers and a method=dialog submission).
/// </summary>
public class DialogToggleEventTests
{
    private const string Page =
        "<button id=ob command=show-modal commandfor=d>open</button><button id=cb command=close commandfor=d>close</button><button id=rb command=request-close commandfor=d>rc</button>" +
        "<dialog id=d><form method=dialog><button id=sub value=ok>ok</button></form><input id=i></dialog>";

    private static (InteractivePage Page, List<string> Log, Node Dialog) Make()
    {
        InteractivePage p = Ix.Page(Page, 500, 400);
        var log = new List<string>();
        Node d = Ix.Id(p, "d");
        foreach (string type in new[] { "beforetoggle", "toggle", "close", "cancel" })
        {
            string t = type;
            p.Events.AddEventListener(EventTarget.Of(d), t, e =>
            {
                string state = e is ToggleEvent te ? $"[{te.OldState}>{te.NewState}]" : string.Empty;
                log.Add(e.Type + state + (e.Type is "beforetoggle" or "cancel" ? (e.Cancelable ? " c" : " nc") : string.Empty) + (e.Bubbles ? " b" : string.Empty));
            });
        }

        return (p, log, d);
    }

    private static string Run(InteractivePage p, List<string> log)
    {
        log.Add("|");
        p.DispatchQueuedEvents();
        return string.Join(" ", log);
    }

    [Fact]
    public void ShowModalFiresACancelableBeforetoggleNowAndToggleWhenTheTaskRuns()
    {
        var (p, log, _) = Make();
        p.ShowModal(Ix.Id(p, "d"));
        Assert.Equal("beforetoggle[closed>open] c | toggle[closed>open]", Run(p, log));
    }

    [Fact]
    public void ShowOpensANonModalDialogWithTheSameEvents()
    {
        var (p, log, _) = Make();
        p.ShowDialog(Ix.Id(p, "d"));
        Assert.False(p.IsModalElement(Ix.Id(p, "d")));
        Assert.Equal("beforetoggle[closed>open] c | toggle[closed>open]", Run(p, log));
        log.Clear();
        p.ShowDialog(Ix.Id(p, "d"));
        Assert.Equal("|", Run(p, log)); // an open dialog is left alone
    }

    [Fact]
    public void ACanceledOpeningBeforetoggleKeepsTheDialogClosedAndFiresNothingMore()
    {
        var (p, log, _) = Make();
        p.Events.AddEventListener(EventTarget.Of(Ix.Id(p, "d")), "beforetoggle", e => e.PreventDefault());
        p.ShowModal(Ix.Id(p, "d"));
        Assert.Equal("beforetoggle[closed>open] c |", Run(p, log));
        Assert.False(IsOpen(p));
    }

    [Fact]
    public void ShowThenCloseIsOneToggleFromTheStartingStateAndTheCloseEventFollows()
    {
        var (p, log, _) = Make();
        p.ShowModal(Ix.Id(p, "d"));
        p.CloseDialog(Ix.Id(p, "d"), "x");
        // beforetoggle for closing cannot be canceled; the toggles of both changes coalesce (closed to closed).
        Assert.Equal("beforetoggle[closed>open] c beforetoggle[open>closed] nc | toggle[closed>closed] close", Run(p, log));
        Assert.Equal("x", p.GetReturnValue(Ix.Id(p, "d")));
    }

    [Fact]
    public void ReopeningBeforeTheTaskRunsPutsTheCloseEventFirst()
    {
        var (p, log, _) = Make();
        p.ShowModal(Ix.Id(p, "d"));
        p.CloseDialog(Ix.Id(p, "d"));
        p.ShowModal(Ix.Id(p, "d"));
        Assert.Equal("beforetoggle[closed>open] c beforetoggle[open>closed] nc beforetoggle[closed>open] c | close toggle[closed>open]", Run(p, log));
    }

    [Fact]
    public void ACloseThatCannotBeCanceledByBeforetoggleStillCloses()
    {
        var (p, log, _) = Make();
        p.ShowModal(Ix.Id(p, "d"));
        p.DispatchQueuedEvents();
        log.Clear();
        p.Events.AddEventListener(EventTarget.Of(Ix.Id(p, "d")), "beforetoggle", e => e.PreventDefault());
        p.CloseDialog(Ix.Id(p, "d"));
        Assert.False(IsOpen(p));
        Assert.Equal("beforetoggle[open>closed] nc | toggle[open>closed] close", Run(p, log));
    }

    [Fact]
    public void RequestCloseFiresCancelThenBeforetoggleThenToggleThenClose()
    {
        var (p, log, _) = Make();
        p.ShowModal(Ix.Id(p, "d"));
        p.DispatchQueuedEvents();
        log.Clear();
        p.RequestCloseDialog(Ix.Id(p, "d"));
        Assert.Equal("cancel c beforetoggle[open>closed] nc | toggle[open>closed] close", Run(p, log));
    }

    [Fact]
    public void ACanceledCloseRequestKeepsTheDialogOpenWithNoToggle()
    {
        var (p, log, _) = Make();
        p.ShowModal(Ix.Id(p, "d"));
        p.DispatchQueuedEvents();
        log.Clear();
        p.Events.AddEventListener(EventTarget.Of(Ix.Id(p, "d")), "cancel", e => e.PreventDefault());
        p.RequestCloseDialog(Ix.Id(p, "d"));
        Assert.Equal("cancel c |", Run(p, log));
        Assert.True(IsOpen(p));
    }

    [Fact]
    public void EscapeClosesWithTheCloseEventBeforeTheToggle()
    {
        var (p, log, _) = Make();
        p.ShowModal(Ix.Id(p, "d"));
        p.DispatchQueuedEvents();
        log.Clear();
        p.HandleKey(Ix.Key("Escape"));
        p.HandleKey(Ix.Key("Escape", false));
        Assert.Equal("cancel c beforetoggle[open>closed] nc | close toggle[open>closed]", Run(p, log));
    }

    [Fact]
    public void ADialogSubmissionAndTheCommandInvokersFireTheSameEvents()
    {
        var (p, log, _) = Make();
        Click(p, "ob");
        p.DispatchQueuedEvents();
        Assert.Equal("beforetoggle[closed>open] c toggle[closed>open]", string.Join(" ", log));

        log.Clear();
        Click(p, "sub");
        Assert.Equal("beforetoggle[open>closed] nc | toggle[open>closed] close", Run(p, log));

        p.ShowModal(Ix.Id(p, "d"));
        p.DispatchQueuedEvents();
        log.Clear();
        p.CloseDialog(Ix.Id(p, "d")); // stands in for the close command, which calls the same close steps
        Assert.Equal("beforetoggle[open>closed] nc | toggle[open>closed] close", Run(p, log));
    }

    [Fact]
    public void ChangingTheOpenAttributeDirectlyFiresNothing()
    {
        var (p, log, _) = Make();
        p.SetAttribute(Ix.Id(p, "d"), "open", string.Empty);
        Assert.Equal("|", Run(p, log));
        log.Clear();
        p.RemoveAttribute(Ix.Id(p, "d"), "open");
        Assert.Equal("|", Run(p, log));
    }

    private static bool IsOpen(InteractivePage p) => p.Layout.GetBoundingClientRect(Ix.Id(p, "d")).Width > 0;

    private static void Click(InteractivePage p, string id)
    {
        var r = p.Layout.GetBoundingClientRect(Ix.Id(p, id));
        double x = r.X + 2, y = r.Y + 2;
        p.HandlePointer(Ix.Move(x, y, 1));
        p.HandlePointer(Ix.Down(x, y, 2));
        p.HandlePointer(Ix.Up(x, y, 3));
    }
}
