using OneRender.Image;
using OneRender.Interaction;
using OneRender.TestSupport;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// Taking the focused element, or an element holding it, out of a mutable document: Chrome fires blur and focusout at the removed
/// element while it is still in place, with the body as the active element and no related target, and the page has no focused element.
/// </summary>
public class FocusRemovalTests
{
    private const string Html =
        "<!DOCTYPE html><body style='margin:0'><div id=w><input id=a><input id=b></div><input id=c></body>";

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

    private static void Watch(InteractivePage p, MutableDocument md, string id, List<string> log)
    {
        foreach (string type in new[] { "blur", "focusout", "focus", "focusin" })
        {
            string t = type;
            p.Events.AddEventListener(EventTarget.Of(p.NodeOf(Find(md, id))), t, e =>
            {
                Node related = ((FocusEvent)e).RelatedTarget.Node;
                string active = p.FocusedElement.IsNull ? "none" : p.FocusedElement.GetAttribute("id") ?? "?";
                log.Add($"{t}@{id}<{(related.IsNull ? "-" : related.GetAttribute("id"))} active={active}");
            });
        }
    }

    [Fact]
    public void RemovingTheFocusedElementFiresBlurAndFocusoutAndLeavesNothingFocused()
    {
        (MutableDocument md, InteractivePage p) = Make();
        var log = new List<string>();
        Watch(p, md, "a", log);
        p.Focus(p.NodeOf(Find(md, "a")));
        log.Clear();
        Find(md, "a").Remove();
        p.Flush();
        Assert.Equal(["blur@a<- active=none", "focusout@a<- active=none"], log);
        Assert.True(p.FocusedElement.IsNull);
    }

    [Fact]
    public void RemovingAnAncestorOfTheFocusedElementFiresBlurAndFocusoutAtIt()
    {
        (MutableDocument md, InteractivePage p) = Make();
        var log = new List<string>();
        Watch(p, md, "b", log);
        p.Focus(p.NodeOf(Find(md, "b")));
        log.Clear();
        Find(md, "w").Remove();
        p.Flush();
        Assert.Equal(["blur@b<- active=none", "focusout@b<- active=none"], log);
        Assert.True(p.FocusedElement.IsNull);
        p.Focus(p.NodeOf(Find(md, "c")));
        Assert.Equal("c", p.FocusedElement.GetAttribute("id"));
    }

    [Fact]
    public void RemovingAnotherElementKeepsFocus()
    {
        (MutableDocument md, InteractivePage p) = Make();
        var log = new List<string>();
        Watch(p, md, "a", log);
        p.Focus(p.NodeOf(Find(md, "a")));
        log.Clear();
        Find(md, "c").Remove();
        p.Flush();
        Assert.Empty(log);
        Assert.Equal("a", p.FocusedElement.GetAttribute("id"));
    }

    [Fact]
    public void WindowAndAncestorListenersSeeTheBlurAndFocusoutOfARemovedFocusedElement()
    {
        (MutableDocument md, InteractivePage p) = Make();
        var log = new List<string>();
        foreach (string type in new[] { "blur", "focusout" })
        {
            string t = type;
            p.Events.AddEventListener(EventTarget.Window, t, e => log.Add("window " + t), new EventListenerOptions { Capture = true });
            p.Events.AddEventListener(EventTarget.Of(p.NodeOf(Find(md, "w"))), t, e => log.Add("w " + t), new EventListenerOptions { Capture = true });
            p.Events.AddEventListener(EventTarget.Of(p.NodeOf(Find(md, "a"))), t, e => log.Add("a " + t), new EventListenerOptions { Capture = true });
        }

        p.Focus(p.NodeOf(Find(md, "a")));
        log.Clear();
        Find(md, "a").Remove();
        Assert.Equal(["window blur", "w blur", "a blur", "window focusout", "w focusout", "a focusout"], log);
    }
}
