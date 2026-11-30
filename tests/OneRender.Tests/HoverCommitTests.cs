using OneRender.Image;
using OneRender.Interaction;
using OneRender.Layout;
using OneRender.TestSupport;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// A listener in a pointer boundary run (out, leave, over, enter) that commits edits: the rest of the run goes on with the same elements
/// of the page's current snapshot, and elements that left the document are skipped.
/// </summary>
public class HoverCommitTests
{
    private const string Html =
        "<!DOCTYPE html><html><head><style>html,body{margin:0}" +
        "#a{position:absolute;left:0;top:0;width:200px;height:100px}" +
        "#b{position:absolute;left:10px;top:10px;width:100px;height:50px}" +
        ".tip{position:absolute;left:300px;top:200px;width:50px;height:20px}" +
        "</style></head><body><div id=a><div id=b></div></div></body></html>";

    private static MutableNode Find(MutableNode n, string id)
    {
        if (n.Kind == NodeKind.Element && n.GetAttribute("id") == id)
        {
            return n;
        }

        for (MutableNode c = n.FirstChild; !c.IsNull; c = c.NextSibling)
        {
            MutableNode r = Find(c, id);
            if (!r.IsNull)
            {
                return r;
            }
        }

        return default;
    }

    private static MutableNode Body(MutableNode n) => Find(n, "a").Parent;

    private static void Move(InteractivePage page, double x, double y) =>
        page.HandlePointer(new PointerInput { Action = PointerAction.Move, X = x, Y = y, Time = 1, PointerId = 1 });

    private static InteractivePage Make(out MutableDocument doc)
    {
        doc = MutableDocument.Parse(Html);
        return InteractivePage.Create(doc, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 500, ViewportHeight = 400 });
    }

    [Fact]
    public void ARunKeepsGoingOnCurrentNodesAfterAListenerCommits()
    {
        InteractivePage page = Make(out MutableDocument doc);
        MutableDocument d = doc;
        MutableNode a = Find(doc.Root, "a"), b = Find(doc.Root, "b"), body = Body(doc.Root);
        MutableNode tip = default;
        var log = new List<string>();

        void Log(string what, DomEvent e)
        {
            // Both the target and the related node must be nodes of the page's current snapshot.
            MutableNode t = page.MutableNodeOf(e.Target.Node);
            EventTarget related = ((MouseEvent)e).RelatedTarget;
            string rel = related.IsNull ? "-" : page.MutableNodeOf(related.Node).GetAttribute("id") ?? "?";
            log.Add(what + ":" + t.GetAttribute("id") + "<" + rel);
        }

        foreach (string type in new[] { "mouseover", "mouseenter", "mouseout", "mouseleave" })
        {
            foreach (MutableNode n in new[] { a, b })
            {
                string name = type;
                page.Events.AddEventListener(EventTarget.Of(page.NodeOf(n)), type, e => Log(name, e));
            }
        }

        // Entering a opens a tooltip and asks for layout, which commits and replaces the snapshot in the middle of the run.
        page.Events.AddEventListener(EventTarget.Of(page.NodeOf(a)), "mouseenter", _ =>
        {
            tip = d.CreateElement("div");
            tip.SetAttribute("class", "tip");
            tip.SetAttribute("id", "tip");
            body.AppendChild(tip);
            page.GetBoundingClientRect(tip);
        });
        page.Events.AddEventListener(EventTarget.Of(page.NodeOf(a)), "mouseleave", _ =>
        {
            tip.Remove();
            page.GetBoundingClientRect(a);
        });

        Move(page, 400, 300);
        log.Clear();
        Move(page, 20, 20);
        Assert.Equal(["mouseover:b<?", "mouseover:b<?", "mouseenter:a<?", "mouseenter:b<?"], log);
        Assert.True(page.Events.ListenerExceptionCount == 0, page.Events.LastListenerException?.ToString());
        Assert.True(!page.HoveredElement.IsNull && page.MutableNodeOf(page.HoveredElement) == b, "hover ends on b");
        Assert.False(tip.IsNull);

        log.Clear();
        Move(page, 400, 300);
        Assert.Equal(["mouseout:b<?", "mouseout:b<?", "mouseleave:b<?", "mouseleave:a<?"], log);
        Assert.True(page.Events.ListenerExceptionCount == 0, page.Events.LastListenerException?.ToString());
        // The empty area belongs to the root element (the body has no height), in the current snapshot.
        Assert.True(!page.HoveredElement.IsNull && page.MutableNodeOf(page.HoveredElement).LocalName == "html", "hover ends on the root element");
    }

    [Fact]
    public void AnElementRemovedByAListenerIsSkippedForTheRestOfTheRun()
    {
        InteractivePage page = Make(out MutableDocument doc);
        MutableNode a = Find(doc.Root, "a"), b = Find(doc.Root, "b");
        var log = new List<string>();
        foreach (MutableNode n in new[] { a, b })
        {
            page.Events.AddEventListener(EventTarget.Of(page.NodeOf(n)), "mouseenter", e => log.Add("enter:" + page.MutableNodeOf(e.Target.Node).GetAttribute("id")));
        }

        // a is entered first; its listener removes b, which is still waiting in the run.
        page.Events.AddEventListener(EventTarget.Of(page.NodeOf(a)), "mouseenter", _ =>
        {
            b.Remove();
            page.GetBoundingClientRect(a);
        });

        Move(page, 400, 300);
        Move(page, 20, 20);
        Assert.Equal(["enter:a"], log);
        Assert.True(page.Events.ListenerExceptionCount == 0, page.Events.LastListenerException?.ToString());
        // b is gone, so the pointer is over a.
        Assert.True(!page.HoveredElement.IsNull && page.MutableNodeOf(page.HoveredElement) == a, "hover falls back to a");
    }
}
