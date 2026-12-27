using System.Linq;
using OneRender.Image;
using OneRender.Interaction;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// Drag start coordinates, hidden=until-found reveal on a plain page, select events from the host, a composition left by moving focus,
/// currentSrc after a failed load, and adjacent formats merged by the format commands.
/// </summary>
public class HostEventAndEditingFixTests
{
    [Fact]
    public void DragstartReportsTheDownPointNotTheMoveThatCrossedTheThreshold()
    {
        InteractivePage p = Ix.Page("<div id=d draggable=true style='width:80px;height:40px'>drag me</div>", 400, 300, io: new InteractionOptions { DragAndDrop = true, DragStartDistance = 4 });
        var seen = new List<(double X, double Y, double PageX, double PageY)>();
        p.Events.AddEventListener(EventTarget.Of(Ix.Id(p, "d")), "dragstart", e =>
        {
            var m = (MouseEvent)e;
            seen.Add((m.ClientX, m.ClientY, m.PageX, m.PageY));
        }, new EventListenerOptions());
        p.HandlePointer(Ix.Move(20, 20, 0));
        p.HandlePointer(Ix.Down(20, 20, 1));
        p.HandlePointer(Ix.Move(22, 20, 2, MouseButtons.Primary));
        Assert.Empty(seen);
        p.HandlePointer(Ix.Move(40, 30, 3, MouseButtons.Primary));
        Assert.Equal([(20.0, 20.0, 20.0, 20.0)], seen);
        p.HandlePointer(Ix.Up(60, 40, 4));
    }

    [Fact]
    public void ARevealOnAPageWithoutAMutableDocumentShowsTheContentAndOpensTheDetails()
    {
        InteractivePage p = Ix.Page("<div id=h hidden=until-found><p id=t>hidden text</p></div><details id=d><summary>sum</summary><div id=dd>inside</div></details><details id=d2><summary>o</summary><p id=e>e</p></details>");
        var log = new List<string>();
        p.Events.AddEventListener(EventTarget.Of(Ix.Id(p, "h")), "beforematch", e => log.Add("beforematch"), new EventListenerOptions());
        p.Events.AddEventListener(EventTarget.Of(Ix.Id(p, "d")), "toggle", e => log.Add("toggle:" + ((ToggleEvent)e).NewState), new EventListenerOptions());
        Assert.True(p.RevealHiddenUntilFound(Ix.Id(p, "t")));
        Assert.Equal(["beforematch"], log);
        Assert.Null(p.GetAttribute(Ix.Id(p, "h"), "hidden"));
        Assert.True(p.RevealHiddenUntilFound(Ix.Id(p, "dd")));
        Assert.NotNull(p.GetAttribute(Ix.Id(p, "d"), "open"));
        Assert.Null(p.GetAttribute(Ix.Id(p, "d2"), "open"));
        Assert.Equal(["beforematch", "toggle:open"], log);
        Assert.False(p.RevealHiddenUntilFound(Ix.Id(p, "dd")));
    }

    [Fact]
    public void SettingTheSelectionOfATextControlFiresSelectOnlyWhenItChanged()
    {
        InteractivePage p = Ix.Page("<input id=t value=ab>", 300, 100);
        Node t = Ix.Id(p, "t");
        var log = new List<string>();
        p.Events.AddEventListener(EventTarget.Of(t), "select", e => log.Add("select:" + e.Bubbles), new EventListenerOptions());
        p.Focus(t);
        p.SetSelection(t, 1, 1);
        Assert.Equal(["select:True"], log);
        p.SetSelection(t, 1, 1);
        Assert.Single(log);
        p.SetSelection(t, 0, 2);
        Assert.Equal(2, log.Count);
    }

    [Fact]
    public void MovingFocusDuringACompositionKeepsThePreeditAndOnlyEndsTheComposition()
    {
        InteractivePage p = Ix.Page("<textarea id=a>xy</textarea><input id=b>", 300, 100);
        Node a = Ix.Id(p, "a"), b = Ix.Id(p, "b");
        p.Focus(a);
        p.SetSelection(a, 2, 2);
        p.CompositionStart();
        p.CompositionUpdate("\u3042", 1);
        var log = new List<string>();
        foreach (string type in new[] { "compositionupdate", "beforeinput", "input", "compositionend", "change" })
        {
            string t = type;
            p.Events.AddEventListener(EventTarget.Of(a), t, e => log.Add(t + ":" + (e is CompositionEvent c ? c.Data : "")), new EventListenerOptions());
        }

        p.Focus(b);
        Assert.Equal(["compositionend:\u3042", "change:"], log);
        Assert.Equal("xy\u3042", p.GetValue(a));
        Assert.False(p.IsComposingIn(a));
    }

    [Fact]
    public void CurrentSrcNamesTheAddressThatWasTriedWhenTheLoadFails()
    {
        InteractivePage p = Ix.Page("<video id=v width=200 height=100 src='/media/missing.bad'></video>");
        p.MediaHost = new FailingHost();
        HtmlMediaElement m = p.GetMedia(Ix.Id(p, "v"))!;
        Assert.EndsWith("/media/missing.bad", m.CurrentSrc, StringComparison.Ordinal);
        Assert.Equal(MediaNetworkState.NoSource, m.NetworkState);
        Assert.Equal(MediaErrorCode.SrcNotSupported, m.Error);
    }

    private sealed class FailingHost : IMediaHost
    {
        public MediaHostFeatures Features => MediaHostFeatures.None;

        public MediaCanPlay CanPlayType(string type) => MediaCanPlay.No;

        public IMediaPlayer? Open(MediaPlayerRequest request) => null;
    }

    private static (MutableDocument Doc, InteractivePage Page, MutableNode Ed) Format(string inner)
    {
        string html = "<!DOCTYPE html><html><head><style>html,body{margin:0}body{font:16px Liberation Sans}#ed{width:300px}</style></head><body><div id=ed contenteditable=true>" + inner + "</div></body></html>";
        MutableDocument md = MutableDocument.Parse(html);
        var p = InteractivePage.Create(md, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 300, Scrollbars = OneRender.Layout.ScrollbarMode.Hidden });
        MutableNode ed = md.GetElementById("ed");
        p.Focus(ed, FocusReason.Script);
        return (md, p, ed);
    }

    [Fact]
    public void FormattingTextNextToAFormattedRunJoinsThemIntoOneElementAndUnformattingLeavesNoEmptyOne()
    {
        (MutableDocument _, InteractivePage p, MutableNode ed) = Format("one <b>two</b> three four");
        MutableNode b = ed.FirstChild.NextSibling;
        Assert.True(p.SetBaseAndExtent(p.NodeOf(ed.FirstChild), 0, p.NodeOf(b.FirstChild), 3));
        p.ApplyFormat(TextFormat.Bold);
        Assert.Equal("<b>one two</b> three four", ed.GetHtml());
        p.ApplyFormat(TextFormat.Bold);
        Assert.Equal("one two three four", ed.TextContent);
        Assert.DoesNotContain("<b>", ed.GetHtml(), StringComparison.Ordinal);
    }
}
