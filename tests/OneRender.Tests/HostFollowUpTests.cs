using OneRender.Image;
using OneRender.Interaction;
using OneRender.Painting;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace OneRender.Tests;

/// <summary>Held nodes across the flush a pointer press triggers, the sequential navigation starting point, and the focus ring of a scrolled textarea.</summary>
public class HostFollowUpTests
{
    private const string Body =
        "<div id=first style='height:30px'>first</div><div id=src draggable=true style='height:30px'>drag</div>" +
        "<button id=after>after</button><button id=last>last</button>";

    private static (MutableDocument Doc, InteractivePage Page) Make(string body = Body, int w = 400, int h = 300)
    {
        MutableDocument md = MutableDocument.Parse(Ix.Head + body + "</body></html>");
        return (md, InteractivePage.Create(md, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = w, ViewportHeight = h, Scrollbars = OneRender.Layout.ScrollbarMode.Hidden }, new InteractionOptions { DragAndDrop = true }));
    }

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

    [Theory]
    [InlineData("src")]
    [InlineData("after")]
    public void APressWhoseListenerLeavesEditsPendingDoesNotKeepAStaleNode(string id)
    {
        (MutableDocument md, InteractivePage page) = Make();
        MutableNode target = Find(md, id);
        // The listener edits the document and does not flush: the press's own default actions flush afterwards, at dispatch depth 0.
        page.Events.AddEventListener(EventTarget.Of(page.NodeOf(target)), "pointerdown", _ =>
        {
            MutableNode extra = md.CreateElement("div");
            extra.SetAttribute("id", "extra");
            Find(md, "first").Parent.InsertBefore(extra, Find(md, "first"));
        });
        double y = page.GetBoundingClientRect(target).Y + 5;
        page.HandlePointer(Ix.Down(20, y, 0));
        page.HandlePointer(Ix.Up(20, y, 10));

        // Any later flush used to throw "node belongs to another document".
        Find(md, "first").SetAttribute("title", "x");
        Exception? thrown = Record.Exception(() => page.Flush());
        Assert.Null(thrown);
        Assert.Null(Record.Exception(() => page.MoveFocus(true)));
        Assert.True(page.Page.Document.GetElementById("extra") is { IsNull: false });
    }

    [Fact]
    public void ThePointerPressSetsTheNavigationStartAndTabContinuesFromIt()
    {
        (MutableDocument md, InteractivePage page) = Make();
        double y = page.GetBoundingClientRect(Find(md, "src")).Y + 5;
        page.HandlePointer(Ix.Down(20, y, 0));
        page.HandlePointer(Ix.Up(20, y, 10));
        page.MoveFocus(true);
        Assert.Equal("after", page.FocusedMutableNode.GetAttribute("id"));
    }

    [Fact]
    public void SetNavigationStartMovesWhereTabBegins()
    {
        (MutableDocument md, InteractivePage page) = Make();
        page.SetNavigationStart(Find(md, "first"));
        page.MoveFocus(true);
        Assert.Equal("after", page.FocusedMutableNode.GetAttribute("id"));

        page.Blur();
        page.SetNavigationStart(page.NodeOf(Find(md, "after")));
        page.MoveFocus(true);
        Assert.Equal("last", page.FocusedMutableNode.GetAttribute("id"));

        page.Blur();
        page.SetNavigationStart(page.NodeOf(Find(md, "last")));
        page.MoveFocus(false);
        Assert.Equal("after", page.FocusedMutableNode.GetAttribute("id"));

        // The null node clears the start: Tab then begins at the top of the page.
        page.Blur();
        page.SetNavigationStart(default(Node));
        page.MoveFocus(true);
        Assert.Equal("after", page.FocusedMutableNode.GetAttribute("id"));
    }

    [Fact]
    public void TheNavigationStartSurvivesAnEditThatRenumbersThePage()
    {
        (MutableDocument md, InteractivePage page) = Make();
        page.SetNavigationStart(Find(md, "src"));
        MutableNode extra = md.CreateElement("div");
        Find(md, "first").Parent.InsertBefore(extra, Find(md, "first"));
        page.Flush();
        page.MoveFocus(true);
        Assert.Equal("after", page.FocusedMutableNode.GetAttribute("id"));
    }

    [Fact]
    public void SetNavigationStartRefusesANodeOfAnotherDocument()
    {
        (_, InteractivePage page) = Make();
        MutableDocument other = MutableDocument.Parse(Ix.Head + Body + "</body></html>");
        Assert.Throws<ArgumentException>(() => page.SetNavigationStart(Find(other, "src")));
    }

    [Fact]
    public void AFocusedScrolledTextareaDrawsItsRingAroundItsBorderBox()
    {
        var sb = new System.Text.StringBuilder();
        for (int i = 0; i < 60; i++)
        {
            sb.Append("line ").Append(i).Append('\n');
        }

        const int W = 400, H = 420;
        InteractivePage p = Ix.Page("<textarea id=a style='position:absolute;left:20px;top:80px;width:300px;height:200px;padding:0'>" + sb + "</textarea>", W, H, "body{background:#fff}");
        p.Focus(Ix.Id(p, "a"), FocusReason.Keyboard);
        for (int i = 0; i < 30; i++)
        {
            p.HandleKey(Ix.Key("ArrowDown"));
        }

        var list = new DisplayList();
        p.Page.Paint(list);
        byte[] px = DisplayListRasterizer.Render(list, W, H).Pixels;
        // Under the textarea (it ends at y 280) nothing is drawn: the ring used to run on to the bottom of the page along the left edge.
        for (int y = 290; y < H; y += 10)
        {
            for (int x = 15; x < 330; x += 5)
            {
                int o = ((y * W) + x) * 4;
                Assert.True(px[o] == 255 && px[o + 1] == 255 && px[o + 2] == 255, $"pixel {x},{y} is not white");
            }
        }
    }
}
