using OneRender.Image;
using OneRender.Tree;
using OneRender.TestSupport;
using OneRender.Interaction;
using OneRender.Painting;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace OneRender.Tests;

/// <summary>Keyboard use of an open drop-down in a page whose document is built and edited through a <see cref="MutableDocument"/>.</summary>
public class SelectKeyboardLiveTests
{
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

    // mode 0: no edit; 1: edit before the page paints; 2: the select is created by an edit; 3: an edit while the list is open; 4, 5: a listener edits the document during the opening click (a structural edit, a new style sheet); 6: a change listener edits the document, as a component's handler does when the choice moves.
    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    public void ArrowDownInAnOpenDropDownMovesTheHighlightAfterTheDocumentWasEdited(int mode)
    {
        string sel = "<select id=s style='width:120px'><option>Free<option>Pro<option>Team</select>";
        MutableDocument md = MutableDocument.Parse("<!DOCTYPE html><html><body style='margin:0'><p id=p>x</p><div id=host>" + (mode == 2 ? "" : sel) + "</div></body></html>");
        InteractivePage p = InteractivePage.Create(md, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 300, ViewportHeight = 200 });
        var painter = new Painter();
        var retained = new RetainedDisplayList();
        var options = new PaintOptions(300, 200) { Scroll = p.Page.Scroll };
        if (mode == 1)
        {
            Find(md, "p").SetAttribute("title", "changed");
        }

        if (mode == 2)
        {
            Find(md, "host").SetInnerHtml(sel);
        }

        p.Repaint(painter, retained, in options);
        if (mode >= 4)
        {
            p.Events.AddEventListener(EventTarget.Of(p.NodeOf(Find(md, "s"))), "click", _ =>
            {
                MutableNode d = md.CreateElement("div");
                d.AppendChild(md.CreateTextNode("added"));
                Find(md, "host").AppendChild(d);
                if (mode == 5)
                {
                    MutableNode st = md.CreateElement("style");
                    st.AppendChild(md.CreateTextNode("#p{color:red}"));
                    Find(md, "host").AppendChild(st);
                }
            });
        }

        if (mode == 6)
        {
            p.Events.AddEventListener(EventTarget.Of(p.NodeOf(Find(md, "s"))), "change", _ =>
            {
                MutableNode d = md.CreateElement("div");
                d.AppendChild(md.CreateTextNode("chosen"));
                Find(md, "host").AppendChild(d);
                p.Flush();
            });
        }

        Layout.Rect box = p.GetBoundingClientRect(Find(md, "s"));
        p.HandlePointer(Ix.Move(box.X + 5, box.Y + 5));
        p.HandlePointer(Ix.Down(box.X + 5, box.Y + 5));
        p.HandlePointer(Ix.Up(box.X + 5, box.Y + 5));
        Assert.True(p.IsDropdownOpen(p.NodeOf(Find(md, "s"))));
        if (mode == 3)
        {
            Find(md, "p").SetAttribute("title", "changed");
            Find(md, "p").SetTextContent("y");
        }

        p.HandleKey(Ix.Key("ArrowDown"));
        p.HandleKey(Ix.Key("Enter"));
        Assert.Equal(1, p.GetSelectedIndex(p.NodeOf(Find(md, "s"))));
    }
}
