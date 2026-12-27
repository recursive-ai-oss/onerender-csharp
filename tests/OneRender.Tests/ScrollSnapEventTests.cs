using OneRender.Interaction;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;
using OneRender.Image;
using Xunit;

namespace OneRender.Tests;

public class ScrollSnapEventTests
{
    private const string Scroller = "<div id=s style='height:100px;width:100px;overflow:auto;scroll-snap-type:y mandatory'>"
        + "<div id=a style='height:100px;scroll-snap-align:start'></div><div id=b style='height:100px;scroll-snap-align:start'></div>"
        + "<div style='height:100px'></div></div>";

    private static MutableNode Find(MutableNode n, string id)
    {
        if (n.Kind == NodeKind.Element && n.GetAttribute("id") == id)
        {
            return n;
        }

        for (MutableNode c = n.FirstChild; !c.IsNull; c = c.NextSibling)
        {
            MutableNode found = Find(c, id);
            if (!found.IsNull)
            {
                return found;
            }
        }

        return default;
    }

    private static (InteractivePage Page, MutableDocument Doc, List<string> Log) Open(string html)
    {
        MutableDocument doc = MutableDocument.Parse("<!doctype html><body style='margin:0'>" + html);
        InteractivePage page = InteractivePage.Create(doc, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 300 });
        page.Flush();
        var log = new List<string>();
        foreach (string type in (string[])["scroll", "scrollsnapchanging", "scrollsnapchange", "scrollend"])
        {
            page.Events.AddEventListener(EventTarget.Of(Ix.Id(page, "s")), type, e => log.Add(e is SnapEvent snap
                ? e.Type + ":" + Id(snap.SnapTargetBlock) + "," + Id(snap.SnapTargetInline)
                : e.Type));
        }

        return (page, doc, log);

        static string Id(Node n) => n.IsNull ? "-" : n.GetAttribute("id") ?? "?";
    }

    [Fact]
    public void AScrollToAnotherSnapAreaFiresChangingAndChangeBeforeScrollend()
    {
        var (page, doc, log) = Open(Scroller);
        page.ScrollTo(Find(doc.Root, "s"), new ScrollToOptions { Top = 100 });
        Assert.Equal(["scroll", "scrollsnapchanging:b,-", "scrollsnapchange:b,-", "scrollend"], log);
    }

    [Fact]
    public void QueuedSnapEventsComeBeforeScrollend()
    {
        var (page, doc, log) = Open(Scroller);
        page.DeferScrollEvents = true;
        page.ScrollTo(Find(doc.Root, "s"), new ScrollToOptions { Top = 100 });
        page.DispatchPendingScrollEvents();
        Assert.Equal(["scroll", "scrollsnapchanging:b,-", "scrollsnapchange:b,-", "scrollend"], log);
    }

    [Fact]
    public void ALayoutThatKeepsTheSnapTargetFiresNothingAndOneThatChangesItFires()
    {
        var (page, doc, log) = Open(Scroller);
        Find(doc.Root, "b").SetAttribute("style", "height:120px;scroll-snap-align:start");
        page.Flush();
        Assert.Empty(log);
        Find(doc.Root, "s").SetAttribute("style", "height:100px;width:100px;overflow:auto");
        page.Flush();
        Assert.Equal(["scrollsnapchanging:-,-", "scrollsnapchange:-,-"], log);
        log.Clear();
        Find(doc.Root, "s").SetAttribute("style", "height:100px;width:100px;overflow:auto;scroll-snap-type:y mandatory");
        page.Flush();
        Assert.Equal(["scrollsnapchanging:a,-", "scrollsnapchange:a,-"], log);
    }
}
