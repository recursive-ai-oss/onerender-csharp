using System.Linq;
using OneRender.Image;
using OneRender.Interaction;
using OneRender.TestSupport;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// HTML section 6.6.4 focus update steps as the page shows them: the new element is the document's focused element before the old one's
/// blur and focusout run, and focus and focusin fire only while it still is. UI Events gives the order blur, focusout, focus, focusin.
/// </summary>
public class FocusUpdateOrderTests
{
    private const string Html =
        "<!DOCTYPE html><body style='margin:0'><button id=a style='display:block;width:80px;height:20px'></button>" +
        "<button id=b style='display:block;width:80px;height:20px'></button><button id=c style='display:block;width:80px;height:20px'></button>";

    private static (MutableDocument Doc, InteractivePage Page) Make()
    {
        MutableDocument md = MutableDocument.Parse(Html);
        return (md, InteractivePage.Create(md, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 200, ViewportHeight = 100 }));
    }

    private static MutableNode Find(MutableDocument md, string id)
    {
        for (MutableNode n = md.Root; !n.IsNull;)
        {
            if (n.Kind == NodeKind.Element && n.GetAttribute("id") == id)
            {
                return n;
            }

            if (!n.FirstChild.IsNull)
            {
                n = n.FirstChild;
                continue;
            }

            while (!n.IsNull && n.NextSibling.IsNull)
            {
                n = n.Parent;
            }

            n = n.IsNull ? n : n.NextSibling;
        }

        return default;
    }

    private static string Active(MutableDocument md)
    {
        MutableNode n = RecursiveAI.OneHtml.Events.Focus.ActiveElement(md.Root);
        // No focused element: document.activeElement is the body (HTML 6.6.6).
        return n.IsNull ? "body" : n.Kind == NodeKind.Element && n.GetAttribute("id") is { } id ? id : n.LocalName;
    }

    private static void Watch(InteractivePage p, MutableDocument md, string id, List<string> log)
    {
        foreach (string type in new[] { "blur", "focusout", "focus", "focusin" })
        {
            string t = type;
            p.Events.AddEventListener(EventTarget.Of(p.NodeOf(Find(md, id))), t, e =>
            {
                Node related = ((FocusEvent)e).RelatedTarget.Node;
                log.Add($"{t}@{id}<{(related.IsNull ? "-" : related.GetAttribute("id"))} active={Active(md)}");
            });
        }
    }

    [Fact]
    public void ActiveElementInsideEachListenerIsTheNewFocusAndTheOrderHoldsWithRelatedTargets()
    {
        (MutableDocument md, InteractivePage p) = Make();
        var log = new List<string>();
        Watch(p, md, "a", log);
        Watch(p, md, "b", log);
        p.Focus(p.NodeOf(Find(md, "a")));
        Assert.Equal(["focus@a<- active=a", "focusin@a<- active=a"], log);
        log.Clear();
        p.Focus(p.NodeOf(Find(md, "b")));
        // Chrome: during the old element's blur and focusout nothing is focused yet, so the active element is the body.
        Assert.Equal(["blur@a<b active=body", "focusout@a<b active=body", "focus@b<a active=b", "focusin@b<a active=b"], log);
        log.Clear();
        p.Blur();
        // Nothing is focused during the blur of the last focused element: the active element is the body.
        Assert.Equal(["blur@b<- active=body", "focusout@b<- active=body"], log);
        Assert.True(p.FocusedElement.IsNull);
    }

    [Fact]
    public void FocusedElementOfThePageFollowsTheDocumentWhileBlurAndFocusRun()
    {
        (MutableDocument md, InteractivePage p) = Make();
        var log = new List<string>();
        string Now() => p.FocusedElement.IsNull ? "none" : p.FocusedElement.GetAttribute("id") ?? "?";
        foreach (string id in new[] { "a", "b" })
        {
            foreach (string type in new[] { "blur", "focusout", "focus", "focusin" })
            {
                string t = type, i = id;
                p.Events.AddEventListener(EventTarget.Of(p.NodeOf(Find(md, id))), t, e => log.Add($"{t}@{i} {Now()}"));
            }
        }

        p.Focus(p.NodeOf(Find(md, "a")));
        log.Clear();
        p.Focus(p.NodeOf(Find(md, "b")));
        Assert.Equal(["blur@a none", "focusout@a none", "focus@b b", "focusin@b b"], log);
        Assert.Equal("b", Now());
    }

    [Fact]
    public void ScriptFocusAndBlurLeaveTheRightElementFocused()
    {
        (MutableDocument md, InteractivePage p) = Make();
        p.Focus(p.NodeOf(Find(md, "a")));
        Assert.Equal("a", Active(md));
        Assert.Equal("a", p.FocusedElement.GetAttribute("id"));
        p.Focus(p.NodeOf(Find(md, "c")));
        Assert.Equal("c", Active(md));
        p.Blur();
        Assert.Equal("body", Active(md));
        Assert.True(p.FocusedElement.IsNull);
    }

    [Fact]
    public void ClickingAControlFocusesItAndFiresFocusEventsOnce()
    {
        (MutableDocument md, InteractivePage p) = Make();
        var log = new List<string>();
        Watch(p, md, "a", log);
        Watch(p, md, "b", log);
        p.HandlePointer(Ix.Down(5, 5, 1));
        p.HandlePointer(Ix.Up(5, 5, 2));
        Assert.Equal("a", Active(md));
        p.HandlePointer(Ix.Down(5, 25, 3));
        p.HandlePointer(Ix.Up(5, 25, 4));
        Assert.Equal("b", Active(md));
        Assert.Equal("b", p.FocusedElement.GetAttribute("id"));
        Assert.Equal(["focus@a<- active=a", "focusin@a<- active=a", "blur@a<b active=body", "focusout@a<b active=body", "focus@b<a active=b", "focusin@b<a active=b"], log);
    }

    [Fact]
    public void FocusMovedInsideABlurHandlerWinsAndTheEarlierTargetGetsNoFocusEvents()
    {
        (MutableDocument md, InteractivePage p) = Make();
        var log = new List<string>();
        Watch(p, md, "a", log);
        Watch(p, md, "b", log);
        Watch(p, md, "c", log);
        p.Focus(p.NodeOf(Find(md, "a")));
        log.Clear();
        bool moved = false;
        p.Events.AddEventListener(EventTarget.Of(p.NodeOf(Find(md, "a"))), "blur", _ =>
        {
            if (!moved)
            {
                moved = true;
                p.Focus(p.NodeOf(Find(md, "c")));
            }
        });
        p.Focus(p.NodeOf(Find(md, "b")));
        // HTML 6.6.4: b is no longer the focused element when its turn comes, so it gets no focus or focusin; c is.
        Assert.Equal("c", Active(md));
        Assert.Equal("c", p.FocusedElement.GetAttribute("id"));
        Assert.DoesNotContain(log, l => l.StartsWith("focus@b", StringComparison.Ordinal) || l.StartsWith("focusin@b", StringComparison.Ordinal));
        Assert.Contains("focus@c<- active=c", log.Select(l => l.Replace("<b", "<-", StringComparison.Ordinal).Replace("<a", "<-", StringComparison.Ordinal)));
    }

    [Fact]
    public void AnInvalidSubmitFocusesTheFirstInvalidControl()
    {
        MutableDocument md = MutableDocument.Parse("<!DOCTYPE html><body style='margin:0'><form id=f><input id=x style='display:block;width:80px;height:20px' required><button id=s style='display:block;width:80px;height:20px'>Go</button></form>");
        InteractivePage p = InteractivePage.Create(md, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 200, ViewportHeight = 100 });
        p.Focus(p.NodeOf(Find(md, "s")));
        Assert.Equal("s", Active(md));
        p.HandleKey(Ix.Key("Enter"));
        p.HandleKey(Ix.Key("Enter", false));
        Assert.Equal("x", Active(md));
        Assert.Equal("x", p.FocusedElement.GetAttribute("id"));
    }

    [Fact]
    public void FocusPseudoClassesAfterAMoveEqualAFreshPageWithTheSameFocus()
    {
        // :focus, :focus-within and :focus-visible restyle in place; the result must equal a page that had that focus from the start.
        const string styled = "<!DOCTYPE html><style>body{margin:0}button{display:block;width:80px;height:20px}button:focus{background:red}" +
            "#w:focus-within{border:2px solid blue}button:focus-visible{outline:2px solid green}</style><body><div id=w><button id=a></button><button id=b></button></div><button id=c></button>";
        MutableDocument md = MutableDocument.Parse(styled);
        InteractivePage p = InteractivePage.Create(md, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 200, ViewportHeight = 100 });
        p.Focus(p.NodeOf(Find(md, "a")));
        p.Focus(p.NodeOf(Find(md, "c")));
        p.Focus(p.NodeOf(Find(md, "b")), FocusReason.Keyboard);
        p.Flush();
        MutableDocument md2 = MutableDocument.Parse(styled);
        InteractivePage fresh = InteractivePage.Create(md2, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 200, ViewportHeight = 100 });
        fresh.Focus(fresh.NodeOf(Find(md2, "b")), FocusReason.Keyboard);
        fresh.Flush();
        Assert.Equal(fresh.Page.Styled.Dump(), p.Page.Styled.Dump());
        Assert.Equal(fresh.Page.Fragments.Dump(), p.Page.Fragments.Dump());
    }
}
