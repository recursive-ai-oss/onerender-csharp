using OneRender.Image;
using OneRender.Interaction;
using RecursiveAI.OneHtml;
using Xunit;

namespace OneRender.Tests;

/// <summary>The dialog element's modal steps and the popover API: focus, close requests, the events and their order.</summary>
public class TopLayerApiTests
{
    private const string DialogPage =
        "<button id=open>open</button><button id=other style='position:absolute;left:300px;top:200px'>other</button>" +
        "<dialog id=d><input id=in><button id=ok>ok</button><form method=dialog><button id=yes value=yes>yes</button><button id=no value=no>no</button></form></dialog>";

    private static void Log(InteractivePage p, List<string> log, string target, params string[] types) =>
        Ix.Record(p, log, EventTarget.Of(Ix.Id(p, target)), target, false, types);

    private static bool Shown(InteractivePage p, string id) => p.Layout.GetBoundingClientRect(Ix.Id(p, id)).Width > 0;

    private static string Focused(InteractivePage p) => Ix.IdOf(p.FocusedElement);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ShowModalMovesFocusInsideAndCloseGivesItBack(bool mutable)
    {
        InteractivePage p = Make(DialogPage, mutable);
        p.Focus(Ix.Id(p, "other"));
        var log = new List<string>();
        Log(p, log, "d", "close", "cancel");
        Log(p, log, "other", "blur", "focus");

        p.ShowModal(Ix.Id(p, "d"));
        Assert.Equal("in", Focused(p));
        Assert.True(p.IsModalElement(Ix.Id(p, "d")));
        Assert.True(Shown(p, "d"));
        Assert.Equal("blur@other", Clean(log));

        // A script cannot focus what the modal blocks.
        p.Focus(Ix.Id(p, "other"));
        Assert.Equal("in", Focused(p));

        p.CloseDialog(Ix.Id(p, "d"), "done");
        Assert.Equal("other", Focused(p));
        Assert.False(p.IsModalElement(Ix.Id(p, "d")));
        Assert.False(Shown(p, "d"));
        Assert.Equal("done", p.GetReturnValue(Ix.Id(p, "d")));

        // close is a queued task: it comes when the host runs the queue.
        Assert.DoesNotContain("close@d", Clean(log));
        p.DispatchQueuedEvents();
        Assert.Equal("blur@other focus@other close@d", Clean(log));
    }

    [Fact]
    public void AModalWithNothingFocusableFocusesTheDialogItself()
    {
        InteractivePage p = Make("<button id=b>b</button><dialog id=d>text only</dialog>", false);
        p.Focus(Ix.Id(p, "b"));
        p.ShowModal(Ix.Id(p, "d"));
        Assert.Equal("d", Focused(p));
        p.CloseDialog(Ix.Id(p, "d"));
        Assert.Equal("b", Focused(p));
    }

    [Fact]
    public void ShowModalReportsWhatTheDialogCannotDo()
    {
        InteractivePage p = Make("<div id=x></div><dialog id=d open>open</dialog>", false);
        Assert.Throws<ArgumentException>(() => p.ShowModal(Ix.Id(p, "x")));
        Assert.Throws<InvalidOperationException>(() => p.ShowModal(Ix.Id(p, "d")));
    }

    [Fact]
    public void EscapeAsksTheDialogToCancelAndThenCloses()
    {
        InteractivePage p = Make(DialogPage, false);
        var log = new List<string>();
        Log(p, log, "d", "cancel", "close");
        p.ShowModal(Ix.Id(p, "d"));

        // A listener that cancels the cancel event keeps the dialog open.
        bool keep = true;
        p.Events.AddEventListener(EventTarget.Of(Ix.Id(p, "d")), "cancel", e => { if (keep) { e.PreventDefault(); } });
        p.HandleKey(Ix.Key("Escape"));
        p.HandleKey(Ix.Key("Escape", false));
        p.DispatchQueuedEvents();
        Assert.True(p.IsModalElement(Ix.Id(p, "d")));
        Assert.Equal(["cancel@d"], log.ConvertAll(s => s.Replace("*", string.Empty, StringComparison.Ordinal)));

        keep = false;
        log.Clear();
        p.HandleKey(Ix.Key("Escape"));
        p.HandleKey(Ix.Key("Escape", false));
        Assert.False(Shown(p, "d"));
        p.DispatchQueuedEvents();
        Assert.Equal(["cancel@d", "close@d"], log.ConvertAll(s => s.Replace("*", string.Empty, StringComparison.Ordinal)));
    }

    [Fact]
    public void AFormWithMethodDialogClosesItsDialogWithTheSubmittersValue()
    {
        InteractivePage p = Make(DialogPage, false);
        var log = new List<string>();
        Log(p, log, "d", "close");
        var formdata = 0;
        p.Events.AddEventListener(EventTarget.Of(Ix.Id(p, "d")), "formdata", _ => formdata++);
        p.Focus(Ix.Id(p, "open"));
        p.ShowModal(Ix.Id(p, "d"));
        p.Focus(Ix.Id(p, "no"));
        p.HandleKey(Ix.Key("Enter"));
        p.HandleKey(Ix.Key("Enter", false));
        Assert.False(Shown(p, "d"));
        Assert.Equal("no", p.GetReturnValue(Ix.Id(p, "d")));
        Assert.Equal("open", Focused(p));
        Assert.Equal(0, formdata);
        p.DispatchQueuedEvents();
        Assert.Single(log);
    }

    [Fact]
    public void PressingOutsideAModalTargetsTheDialogAndFocusesIt()
    {
        InteractivePage p = Make(DialogPage, false);
        p.ShowModal(Ix.Id(p, "d"));
        var clicks = new List<string>();
        Log(p, clicks, "d", "click");
        Log(p, clicks, "other", "click", "pointerover", "mousedown");
        Log(p, clicks, "d", "pointerover");
        p.HandlePointer(Ix.Move(305, 205, 1));
        p.HandlePointer(Ix.Down(305, 205, 2));
        p.HandlePointer(Ix.Up(305, 205, 3));
        Assert.Equal("pointerover@d click@d", Clean(clicks));
        Assert.Equal("d", Focused(p));
    }

    [Fact]
    public void ThePageBehindAModalTakesNoHoverEither()
    {
        InteractivePage p = Ix.Page(
            "<button id=open>open</button><button id=other style='position:absolute;left:300px;top:200px'>other</button><dialog id=d><input id=in><button id=ok>ok</button></dialog>",
            800, 600, "body{margin:0;font:16px/20px 'Liberation Sans'}button,input{font:16px 'Liberation Sans';box-sizing:border-box}button{display:block;width:60px;height:24px}input{width:100px;height:24px}dialog{width:200px;height:80px}");
        p.ShowModal(Ix.Id(p, "d"));
        var log = new List<string>();
        Log(p, log, "other", "pointerover", "click");
        Log(p, log, "d", "pointerover", "click");
        p.HandlePointer(Ix.Move(300, 210, 1));
        p.HandlePointer(Ix.Down(300, 210, 2));
        p.HandlePointer(Ix.Up(300, 210, 3));
        Assert.Equal("pointerover@d click@d", Clean(log));
    }

    private const string PopoverPage =
        "<button id=b popovertarget=p>toggle</button><button id=x style='margin-left:40px'>x</button><div id=p popover>hello</div><div id=q popover>other</div>";

    // Chrome 156: a method=dialog submission that closes the dialog returns focus as blur, focus, focusout, focusin; close() keeps the standard order.
    [Theory]
    [InlineData(true, "blur@yes focus@other focusout@yes focusin@other")]
    [InlineData(false, "blur@yes focusout@yes focus@other focusin@other")]
    public void FocusReturnsInChromesOrderOnlyAfterASubmission(bool submit, string expected)
    {
        InteractivePage p = Make(DialogPage, false);
        p.Focus(Ix.Id(p, "other"));
        p.ShowModal(Ix.Id(p, "d"));
        p.Focus(Ix.Id(p, "yes"));
        var log = new List<string>();
        foreach (string id in new[] { "yes", "other" })
        {
            Log(p, log, id, "blur", "focus", "focusout", "focusin");
        }

        if (submit)
        {
            Node n = Ix.Id(p, "yes");
            double x = p.Layout.GetBoundingClientRect(n).X + 2, y = p.Layout.GetBoundingClientRect(n).Y + 2;
            p.HandlePointer(Ix.Move(x, y, 1));
            p.HandlePointer(Ix.Down(x, y, 2));
            log.Clear();
            p.HandlePointer(Ix.Up(x, y, 3));
        }
        else
        {
            p.CloseDialog(Ix.Id(p, "d"));
        }

        Assert.Equal("other", Focused(p));
        Assert.Equal(expected, Clean(log));
    }

    private static string Clean(List<string> l) => string.Join(' ', l.ConvertAll(s => s.Replace("*", string.Empty, StringComparison.Ordinal)));

    [Fact]
    public void ShowAndHidePopoverFireBeforetoggleNowAndToggleLater()
    {
        InteractivePage p = Make(PopoverPage, false);
        var log = new List<string>();
        foreach (string id in new[] { "p", "q" })
        {
            string t = id;
            foreach (string type in new[] { "beforetoggle", "toggle" })
            {
                p.Events.AddEventListener(EventTarget.Of(Ix.Id(p, id)), type, e => { var te = (ToggleEvent)e; log.Add($"{te.Type}@{t} {te.OldState}>{te.NewState}"); });
            }
        }

        p.ShowPopover(Ix.Id(p, "p"));
        Assert.Equal("beforetoggle@p closed>open", Clean(log));
        Assert.True(p.IsPopoverShowing(Ix.Id(p, "p")));
        p.DispatchQueuedEvents();
        Assert.Equal("beforetoggle@p closed>open toggle@p closed>open", Clean(log));

        // Showing another auto popover hides the first one, in the order browsers fire.
        log.Clear();
        p.ShowPopover(Ix.Id(p, "q"));
        p.DispatchQueuedEvents();
        Assert.Equal("beforetoggle@q closed>open beforetoggle@p open>closed toggle@p open>closed toggle@q closed>open", Clean(log));
        Assert.False(p.IsPopoverShowing(Ix.Id(p, "p")));

        // A hide and a show before the task runs make one toggle from the state the element started in.
        log.Clear();
        p.TogglePopover(Ix.Id(p, "q"));
        p.TogglePopover(Ix.Id(p, "q"));
        p.DispatchQueuedEvents();
        Assert.Equal("beforetoggle@q open>closed beforetoggle@q closed>open toggle@q open>open", Clean(log));
    }

    [Fact]
    public void ACanceledBeforetoggleKeepsAPopoverClosed()
    {
        InteractivePage p = Make(PopoverPage, false);
        p.Events.AddEventListener(EventTarget.Of(Ix.Id(p, "p")), "beforetoggle", e => e.PreventDefault());
        p.ShowPopover(Ix.Id(p, "p"));
        Assert.False(p.IsPopoverShowing(Ix.Id(p, "p")));
        Assert.Throws<ArgumentException>(() => p.ShowPopover(Ix.Id(p, "b")));
    }

    [Fact]
    public void AnInvokerButtonShowsHidesAndTogglesItsPopover()
    {
        InteractivePage p = Make(
            "<button id=s popovertarget=p popovertargetaction=show>s</button><button id=h popovertarget=p popovertargetaction=hide>h</button>" +
            "<button id=t popovertarget=p>t</button><div id=p popover=manual>p</div>", false);
        void Click(string id)
        {
            Node n = Ix.Id(p, id);
            double x = p.Layout.GetBoundingClientRect(n).X + 2, y = p.Layout.GetBoundingClientRect(n).Y + 2;
            p.HandlePointer(Ix.Move(x, y, 1));
            p.HandlePointer(Ix.Down(x, y, 2));
            p.HandlePointer(Ix.Up(x, y, 3));
        }

        bool Open() => p.IsPopoverShowing(Ix.Id(p, "p"));
        Click("s");
        Assert.True(Open());
        Click("s");
        Assert.True(Open());
        Click("t");
        Assert.False(Open());
        Click("h");
        Assert.False(Open());
        Click("t");
        Assert.True(Open());
    }

    [Fact]
    public void LightDismissClosesAutoPopoversOnAnOutsideClickAndEscapeButNotManualOnes()
    {
        InteractivePage p = Make(
            "<button id=b>b</button><div id=p popover style='margin:0;left:100px;top:100px;width:100px;height:60px'>a<div id=c popover style='margin:0;left:100px;top:200px;width:50px;height:30px'>child</div></div>" +
            "<div id=m popover=manual style='margin:0;left:250px;top:200px;width:50px;height:30px'>m</div>", false);
        p.ShowPopover(Ix.Id(p, "m"));
        p.ShowPopover(Ix.Id(p, "p"));
        p.ShowPopover(Ix.Id(p, "c"));
        var log = new List<string>();
        foreach (string id in new[] { "p", "c" })
        {
            string t = id;
            p.Events.AddEventListener(EventTarget.Of(Ix.Id(p, id)), "beforetoggle", e => log.Add("beforetoggle@" + t));
        }

        // A click inside the child popover closes nothing; one on the page behind closes the child and then its parent.
        p.HandlePointer(Ix.Move(110, 205, 1));
        p.HandlePointer(Ix.Down(110, 205, 2));
        p.HandlePointer(Ix.Up(110, 205, 3));
        Assert.True(p.IsPopoverShowing(Ix.Id(p, "c")));
        p.HandlePointer(Ix.Move(5, 300, 4));
        p.HandlePointer(Ix.Down(5, 300, 5));
        p.HandlePointer(Ix.Up(5, 300, 6));
        Assert.Equal("beforetoggle@c beforetoggle@p", Clean(log));
        Assert.False(p.IsPopoverShowing(Ix.Id(p, "p")));
        Assert.True(p.IsPopoverShowing(Ix.Id(p, "m")));

        p.ShowPopover(Ix.Id(p, "p"));
        p.HandleKey(Ix.Key("Escape"));
        p.HandleKey(Ix.Key("Escape", false));
        Assert.False(p.IsPopoverShowing(Ix.Id(p, "p")));
        p.HandleKey(Ix.Key("Escape"));
        p.HandleKey(Ix.Key("Escape", false));
        Assert.True(p.IsPopoverShowing(Ix.Id(p, "m")));
    }

    private static InteractivePage Make(string body, bool mutable)
    {
        InteractivePage p = Ix.Page(body, 500, 400);
        if (!mutable)
        {
            return p;
        }

        string html = Ix.Head + body + "</body></html>";
        return InteractivePage.Create(RecursiveAI.OneHtml.Mutation.MutableDocument.Parse(html), new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 500, ViewportHeight = 400, Scrollbars = OneRender.Layout.ScrollbarMode.Hidden });
    }
}
