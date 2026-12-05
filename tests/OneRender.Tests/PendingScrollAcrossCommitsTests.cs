using OneRender.Image;
using OneRender.Interaction;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace OneRender.Tests;

/// <summary>Scroll events waiting for the rendering update follow their element through commits (CSSOM View "run the scroll steps").</summary>
public class PendingScrollAcrossCommitsTests
{
    private const string Html = "<!DOCTYPE html><html><body style='margin:0'><div id=s style='height:100px;overflow:auto'><div style='height:1000px'></div></div><p id=x>x</p></body></html>";

    private static (InteractivePage Page, MutableDocument Doc, MutableNode Body) Make()
    {
        MutableDocument md = MutableDocument.Parse(Html);
        var p = InteractivePage.Create(md, new HtmlPageOptions(OneRender.Image.FontProviders.CreateDefault()) { ViewportWidth = 300, ViewportHeight = 200 });
        MutableNode body = md.Root;
        foreach (MutableNode n in All(md.Root))
        {
            if (n.Kind == NodeKind.Element && n.LocalName == "body")
            {
                body = n;
            }
        }

        return (p, md, body);
    }

    private static IEnumerable<MutableNode> All(MutableNode root)
    {
        var stack = new Stack<MutableNode>();
        stack.Push(root);
        while (stack.Count > 0)
        {
            MutableNode n = stack.Pop();
            yield return n;
            for (MutableNode c = n.FirstChild; !c.IsNull; c = c.NextSibling)
            {
                stack.Push(c);
            }
        }
    }

    private static void Edit(InteractivePage p, MutableDocument md, MutableNode body)
    {
        MutableNode d = md.CreateElement("div");
        body.AppendChild(d);
        p.Flush();
    }

    [Fact]
    public void ScrollEventsQueuedBeforeSeveralCommitsStillReachTheElement()
    {
        (InteractivePage p, MutableDocument md, MutableNode body) = Make();
        Node s = Ix.Id(p, "s");
        int scrolls = 0, ends = 0;
        p.Events.AddEventListener(EventTarget.Of(s), "scroll", _ => scrolls++);
        p.Events.AddEventListener(EventTarget.Of(s), "scrollend", _ => ends++);
        p.DeferScrollEvents = true;
        Assert.True(p.ScrollTo(s, new ScrollToOptions { Top = 100 }));
        Assert.Equal(2, p.PendingScrollEventCount);
        Edit(p, md, body);
        Edit(p, md, body);
        Assert.True(p.TryGetPendingScrollEvent(0, out Node target, out _));
        Assert.Equal("s", target.GetAttribute("id"));
        Assert.Equal(2, p.DispatchPendingScrollEvents());
        Assert.Equal((1, 1), (scrolls, ends));
    }

    [Fact]
    public void ScrollEventsOfAnElementThatLeftAreDroppedWithoutThrowing()
    {
        (InteractivePage p, MutableDocument md, MutableNode body) = Make();
        Node s = Ix.Id(p, "s");
        p.DeferScrollEvents = true;
        Assert.True(p.ScrollTo(s, new ScrollToOptions { Top = 100 }));
        foreach (MutableNode n in All(md.Root))
        {
            if (n.Kind == NodeKind.Element && n.GetAttribute("id") == "s")
            {
                n.Remove();
                break;
            }
        }

        p.Flush();
        Edit(p, md, body);
        Assert.Equal(0, p.PendingScrollEventCount);
        Assert.Equal(0, p.DispatchPendingScrollEvents());
    }
}
