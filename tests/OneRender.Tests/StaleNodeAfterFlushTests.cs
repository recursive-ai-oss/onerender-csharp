using OneRender.Image;
using OneRender.Interaction;
using OneRender.Painting;
using OneRender.TestSupport;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// A host that flushes the page inside an event listener (to show what the listener changed) replaces the snapshot the page's node handles
/// were taken from. What the page does next with such a handle must follow the node into the new snapshot instead of throwing.
/// </summary>
public class StaleNodeAfterFlushTests
{
    private const string Page = "<!DOCTYPE html><html><head><style>body{margin:0;font:14px Liberation Sans}#far{margin-top:900px}</style></head><body>" +
        "<div id=top></div><form id=f><input id=c type=color value='#000000'><input id=d type=date><input id=r1 required><input id=r2 required></form><div id=far>far</div></body></html>";

    private static HtmlPageOptions Options() => new(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 300 };

    private static MutableNode Find(MutableDocument md, string id)
    {
        var stack = new Stack<MutableNode>();
        stack.Push(md.Root);
        while (stack.Count > 0)
        {
            MutableNode n = stack.Pop();
            if (n.Kind == NodeKind.Element && n.GetAttribute("id") == id)
            {
                return n;
            }

            for (MutableNode c = n.LastChild; !c.IsNull; c = c.PreviousSibling)
            {
                stack.Push(c);
            }
        }

        return default;
    }

    // Puts a new element at the top of the page, which renumbers every node, and shows it, as a host's listener does.
    private static void EditAndFlush(MutableDocument md, InteractivePage p)
    {
        // Twice: the handle is then two snapshots old, further back than the one the event bridge remembers.
        for (int i = 0; i < 2; i++)
        {
            MutableNode body = md.DocumentElement.LastChild;
            body.InsertBefore(md.CreateElement("p"), body.FirstChild);
            p.Flush();
        }
    }

    private static (MutableDocument Doc, InteractivePage Page) Make()
    {
        MutableDocument md = MutableDocument.Parse(Page);
        return (md, InteractivePage.Create(md, Options()));
    }

    private static void Listen(InteractivePage p, MutableNode target, string type, EventListener handler) =>
        p.Events.AddEventListener(EventTarget.Of(p.NodeOf(target)), type, handler);

    [Fact]
    public void ChooseColorFiresChangeAfterAListenerFlushedDuringInput()
    {
        (MutableDocument md, InteractivePage p) = Make();
        MutableNode c = Find(md, "c");
        var log = new List<string>();
        Listen(p, c, "input", _ => { log.Add("input"); EditAndFlush(md, p); });
        Listen(p, c, "change", _ => log.Add("change"));
        p.ChooseColor(p.NodeOf(c), "#ff0000");
        Assert.Equal(["input", "change"], log);
        Assert.Equal("#ff0000", p.GetValue(p.NodeOf(c)));
    }

    [Fact]
    public void ChooseDateTimeFiresChangeAfterAListenerFlushedDuringInput()
    {
        (MutableDocument md, InteractivePage p) = Make();
        MutableNode d = Find(md, "d");
        var log = new List<string>();
        Listen(p, d, "input", _ => { log.Add("input"); EditAndFlush(md, p); });
        Listen(p, d, "change", _ => log.Add("change"));
        p.ChooseDateTime(p.NodeOf(d), "2027-02-03");
        Assert.Equal(["input", "change"], log);
    }

    [Fact]
    public void InputColorFiresInputOnlyAndKeepsThePickerOpen()
    {
        (MutableDocument md, InteractivePage p) = Make();
        MutableNode c = Find(md, "c");
        var log = new List<string>();
        Listen(p, c, "input", _ => { log.Add("input"); EditAndFlush(md, p); });
        Listen(p, c, "change", _ => log.Add("change"));
        p.InputColor(p.NodeOf(c), "#00ff00");
        Assert.Equal(["input"], log);
        Assert.Equal("#00ff00", p.GetValue(p.NodeOf(c)));

        // The same color again is no change; the commit then fires change as a picker's does.
        p.InputColor(p.NodeOf(c), "#00ff00");
        Assert.Equal(["input"], log);
        p.ChooseColor(p.NodeOf(c), "#00ff00");
        Assert.Equal(["input", "input", "change"], log);
    }

    [Fact]
    public void ScrollToFragmentFollowsANodeTakenBeforeAPendingEdit()
    {
        (MutableDocument md, InteractivePage p) = Make();
        Node far = p.NodeOf(Find(md, "far"));
        Find(md, "top").AppendChild(md.CreateElement("span"));
        Assert.True(p.ScrollToFragment(far));
        Assert.True(p.Layout.ScrollTop(p.NodeOf(md.DocumentElement)) > 0);
    }

    [Fact]
    public void EveryInvalidControlGetsItsEventWhenAListenerFlushes()
    {
        (MutableDocument md, InteractivePage p) = Make();
        var log = new List<string>();
        foreach (string id in new[] { "r1", "r2" })
        {
            string name = id;
            Listen(p, Find(md, id), "invalid", _ => { log.Add(name); EditAndFlush(md, p); });
        }

        Assert.False(p.CheckValidity(p.NodeOf(Find(md, "f"))));
        Assert.Equal(["r1", "r2"], log);
    }
}
