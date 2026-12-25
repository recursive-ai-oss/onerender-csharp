using OneRender.Image;
using OneRender.Interaction;
using OneRender.TestSupport;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace OneRender.Tests;

/// <summary>A tap whose listeners change the document: every later step of the touch sequence still names nodes of the page as it is now.</summary>
public class TouchTapCommitTests
{
    private const string Html =
        "<!DOCTYPE html><html><head><style>html,body{margin:0}#box{position:absolute;left:10px;top:10px;width:100px;height:60px}" +
        // A list written with a counter style of the page's own: a sheet that changes the style has to build the page again.
        "@counter-style tick{system:cyclic;symbols:x}#ticks{list-style:tick;position:absolute;left:0;top:150px}</style></head>" +
        "<body><div id=box></div><span id=hits>0</span><ul id=ticks><li></li></ul></body></html>";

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

    private static PointerInput Touch(PointerAction a, double t) =>
        new() { Action = a, X = 50, Y = 40, Time = t, PointerType = "touch", PointerId = 3, Button = 0, Buttons = a == PointerAction.Up ? MouseButtons.None : MouseButtons.Primary };

    [Theory]
    [InlineData("pointerdown", false, false)]
    [InlineData("pointerdown", true, false)]
    [InlineData("pointerdown", true, true)]
    [InlineData("pointerup", true, true)]
    [InlineData("touchend", true, true)]
    [InlineData("click", true, true)]
    [InlineData("between")]
    [InlineData("pointerup")]
    [InlineData("touchstart")]
    [InlineData("touchend")]
    [InlineData("mousedown")]
    [InlineData("click")]
    public void ATapSurvivesAnEditMadeByAListenerOfEachStep(string editOn, bool text = false, bool flush = false)
    {
        MutableDocument doc = MutableDocument.Parse(Html);
        InteractivePage page = InteractivePage.Create(doc, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 300, ViewportHeight = 200 });
        MutableNode box = Find(doc.Root, "box");
        var log = new List<string>();
        foreach (string type in new[] { "pointerdown", "pointerup", "touchstart", "touchend", "mousedown", "mouseup", "click" })
        {
            page.Events.AddEventListener(EventTarget.Of(page.NodeOf(box)), type, e =>
            {
                log.Add(e.Type);
                if (e.Type == editOn)
                {
                    if (text)
                    {
                        Find(doc.Root, "hits").FirstChild.SetData("1");
                        if (flush)
                        {
                            page.Flush();
                        }

                        return;
                    }

                    MutableNode d = doc.CreateElement("div");
                    d.SetAttribute("style", "position:absolute;left:200px;top:100px;width:10px;height:10px");
                    MutableNode st = doc.CreateElement("style");
                    st.AppendChild(doc.CreateTextNode("#box{background:#eee}"));
                    box.Parent.PrependChild(st);
                    box.SetAttribute("class", "changed");
                    // Before the box: every node after it is renumbered.
                    box.Parent.InsertBefore(d, box);
                }
            });
        }

        var before = page.NodeOf(box);
        page.HandlePointer(Touch(PointerAction.Down, 0));
        // The host shows what the listeners changed, or what its own timers did, before the finger lifts.
        if (editOn == "between")
        {
            // A counter style in use that changes builds the page again; plain rules are taken in place.
            MutableNode st = doc.CreateElement("style");
            st.AppendChild(doc.CreateTextNode("#box{background:#eee}@counter-style tick{system:cyclic;symbols:y}"));
            box.Parent.PrependChild(st);
            box.Parent.InsertBefore(doc.CreateElement("div"), box);
        }

        page.Flush();
        if (editOn == "between")
        {
            Assert.True(page.MutationRebuildCount > 0, "rebuilt");
            Assert.False(ReferenceEquals(before.Document, page.NodeOf(box).Document), "new document");

            // A second flush: the page's previous snapshot is no longer the one the finger went down in.
            box.Parent.InsertBefore(doc.CreateElement("div"), box);
            box.SetAttribute("class", "again");
            page.Flush();
        }

        page.HandlePointer(Touch(PointerAction.Up, 40));

        Assert.True(page.Events.ListenerExceptionCount == 0, page.Events.LastListenerException?.ToString());
        Assert.Equal(["pointerdown", "touchstart", "pointerup", "touchend", "mousedown", "mouseup", "click"], log);
    }
}
