using OneRender.Image;
using OneRender.Interaction;
using OneRender.Layout;
using OneRender.TestSupport;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// The element a pointer was last over leaves the document, or leaves and comes back: no public method throws, and the boundary events
/// that follow are those of Pointer Events 3 §4.2 and UI Events (the pointer is over the nearest element still in the document, which
/// receives an <c>over</c> event and no <c>enter</c>).
/// </summary>
public class HoverRemovalTests
{
    private const string Html =
        "<!DOCTYPE html><html><head><style>html,body{margin:0}body{padding-top:32px}div{width:32px;height:32px}</style></head>" +
        "<body><div id=g><div id=p><div id=c></div></div></div></body></html>";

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

    private static InteractivePage Make(out MutableDocument doc)
    {
        doc = MutableDocument.Parse(Html);
        return InteractivePage.Create(doc, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 300, ViewportHeight = 200 });
    }

    private static void Pointer(InteractivePage page, PointerAction action, double x, double y, double t) =>
        page.HandlePointer(new PointerInput
        {
            Action = action, X = x, Y = y, Time = t, PointerId = 1, Button = 0,
            Buttons = action == PointerAction.Down ? MouseButtons.Primary : MouseButtons.None,
        });

    private static string Name(InteractivePage page, EventTarget t) => page.MutableNodeOf(t.Node).GetAttribute("id") ?? page.MutableNodeOf(t.Node).LocalName;

    private static void Record(InteractivePage page, MutableDocument doc, List<string> log, params string[] types)
    {
        foreach (string type in types)
        {
            foreach (MutableNode n in new[] { Find(doc.Root, "g"), Find(doc.Root, "p"), Find(doc.Root, "c"), Find(doc.Root, "g").Parent })
            {
                MutableNode node = n;
                EventTarget target = EventTarget.Of(page.NodeOf(node));
                page.Events.AddEventListener(target, type, e =>
                {
                    if (page.MutableNodeOf(e.Target.Node).Equals(node))
                    {
                        log.Add(e.Type + "@" + Name(page, e.Target));
                    }
                });
            }
        }
    }

    [Fact]
    public void RemovingTheLastOverElementInAClickListenerRetargetsTheBoundaryEvents()
    {
        InteractivePage page = Make(out MutableDocument doc);
        MutableNode c = Find(doc.Root, "c");
        var log = new List<string>();
        Record(page, doc, log, "pointerenter", "pointerleave", "pointerover", "pointerout", "pointermove");
        page.Events.AddEventListener(EventTarget.Of(page.NodeOf(c)), "click", _ =>
        {
            c.Remove();
            log.Add("click");
        });

        Pointer(page, PointerAction.Move, 10, 42, 1);
        Pointer(page, PointerAction.Down, 10, 42, 2);
        Pointer(page, PointerAction.Up, 10, 42, 3);
        int at = log.IndexOf("click");
        Assert.True(at >= 0);
        log.RemoveRange(0, at + 1);
        Pointer(page, PointerAction.Move, 10, 10, 4);

        Assert.Equal(["pointerover@p", "pointerout@p", "pointerleave@p", "pointerleave@g", "pointerover@body", "pointermove@body"], log);
        Assert.True(page.Events.ListenerExceptionCount == 0, page.Events.LastListenerException?.ToString());
    }

    [Fact]
    public void RemovingTheHoveredElementBetweenInputsDoesNotThrowAndTheNextMoveLeavesItsAncestor()
    {
        InteractivePage page = Make(out MutableDocument doc);
        MutableNode c = Find(doc.Root, "c");
        var log = new List<string>();
        Pointer(page, PointerAction.Move, 10, 42, 1);
        Record(page, doc, log, "pointerenter", "pointerleave", "pointerover", "pointerout", "pointermove");
        c.Remove();
        Exception? thrown = Record(() =>
        {
            page.Flush();
            _ = page.GetBoundingClientRect(Find(doc.Root, "p"));
            Pointer(page, PointerAction.Move, 10, 10, 2);
        });
        Assert.Null(thrown);
        Assert.Equal("pointerover@p", log[0]);
        Assert.Contains("pointerleave@p", log);
        Assert.Contains("pointerover@body", log);
    }

    [Fact]
    public void ReappendingTheLastOverElementDoesNotThrowAndRepeatsNoEnterEvents()
    {
        InteractivePage page = Make(out MutableDocument doc);
        MutableNode p = Find(doc.Root, "p");
        MutableNode c = Find(doc.Root, "c");
        Pointer(page, PointerAction.Move, 10, 42, 1);
        var log = new List<string>();
        Record(page, doc, log, "pointerenter", "pointerleave", "pointerover", "pointerout");
        Exception? thrown = Record(() =>
        {
            c.Remove();
            page.Flush();
            p.AppendChild(c);
            page.Flush();
            Pointer(page, PointerAction.Move, 10, 42, 2);
            Pointer(page, PointerAction.Move, 10, 10, 3);
        });
        Assert.Null(thrown);
        Assert.DoesNotContain(log, e => e.StartsWith("pointerenter@", StringComparison.Ordinal) && e != "pointerenter@c");
    }

    private static Exception? Record(Action action)
    {
        try
        {
            action();
            return null;
        }
        catch (Exception e)
        {
            return e;
        }
    }
}
