using OneRender.Image;
using OneRender.Interaction;
using OneRender.TestSupport;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// A listener removes or replaces the node the pointer is over, the node that is pressed, the focused node, the pointer capture target or
/// the drag source (web components re-render their shadow roots while input is being handled): no input call throws.
/// </summary>
public class StateRemovalInListenerTests
{
    private const string Html =
        "<!DOCTYPE html><html><head><style>html,body{margin:0}div{width:60px;height:30px}#b{height:30px}</style></head>" +
        "<body><div id=a><button id=b style='width:60px;height:30px'>b</button></div><div id=c draggable=true>c</div><div id=host style='height:40px'></div></body></html>";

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

    private static (MutableDocument Doc, InteractivePage Page) Make(bool drag = false)
    {
        MutableDocument md = MutableDocument.Parse(Html);
        return (md, InteractivePage.Create(md, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 300, ViewportHeight = 200, Scrollbars = OneRender.Layout.ScrollbarMode.Hidden }, new InteractionOptions { DragAndDrop = drag }));
    }

    private static void Sweep(InteractivePage p)
    {
        // Moves, a press and a release over the places the removed nodes were, and a few keys: none may throw.
        foreach ((double x, double y) in new[] { (10.0, 10.0), (10.0, 45.0), (10.0, 80.0), (200.0, 150.0), (10.0, 10.0) })
        {
            p.HandlePointer(Ix.Move(x, y, 5));
            p.HandlePointer(Ix.Down(x, y, 6));
            p.HandlePointer(Ix.Move(x + 8, y + 2, 7, MouseButtons.Primary));
            p.HandlePointer(Ix.Up(x + 8, y + 2, 8));
        }

        p.HandleKey(Ix.Key("Tab"));
        p.HandleKey(Ix.Key("a"));
        p.Advance(1000);
    }

    [Theory]
    [InlineData("pointerdown")]
    [InlineData("pointermove")]
    [InlineData("pointerover")]
    [InlineData("mousedown")]
    [InlineData("pointerup")]
    [InlineData("click")]
    public void RemovingTheTargetInAPointerListenerDoesNotThrow(string type) { Removing(type, commit: false); Removing(type, commit: true); }

    private static void Removing(string type, bool commit)
    {
        (MutableDocument md, InteractivePage p) = Make();
        MutableNode b = Find(md, "b");
        p.Events.AddEventListener(EventTarget.Of(p.NodeOf(b)), type, e =>
        {
            if (b.Parent.IsNull)
            {
                return;
            }

            b.Remove();
            if (commit)
            {
                p.Flush();
            }
        }, new EventListenerOptions());
        p.HandlePointer(Ix.Move(10, 10, 1));
        p.HandlePointer(Ix.Down(10, 10, 2));
        p.HandlePointer(Ix.Move(12, 12, 3, MouseButtons.Primary));
        p.HandlePointer(Ix.Up(12, 12, 4));
        Sweep(p);
        Assert.True(b.Parent.IsNull);
    }

    [Theory]
    [InlineData("pointerdown")]
    [InlineData("pointermove")]
    [InlineData("pointerover")]
    [InlineData("pointerup")]
    public void ReplacingTheContentOfAShadowRootInAListenerDoesNotThrow(string type) { Replacing(type, commit: false); Replacing(type, commit: true); }

    private static void Replacing(string type, bool commit)
    {
        (MutableDocument md, InteractivePage p) = Make();
        MutableNode host = Find(md, "host");
        MutableNode root = host.AttachShadow(new ShadowRootInit(ShadowRootMode.Open));
        root.SetInnerHtml("<button id=in style='width:60px;height:30px'>x</button>");
        p.Flush();
        MutableNode inner = root.FirstChild;
        int renders = 0;
        p.Events.AddEventListener(EventTarget.Of(p.NodeOf(host)), type, e =>
        {
            renders++;
            root.SetInnerHtml("<button id=in style='width:60px;height:30px'>y" + renders + "</button>");
            if (commit)
            {
                p.Flush();
            }
        }, new EventListenerOptions());
        Assert.False(inner.IsNull);
        p.HandlePointer(Ix.Move(10, 70, 1));
        p.HandlePointer(Ix.Down(10, 70, 2));
        p.HandlePointer(Ix.Move(12, 72, 3, MouseButtons.Primary));
        p.HandlePointer(Ix.Up(12, 72, 4));
        p.HandlePointer(Ix.Move(14, 72, 5));
        Sweep(p);
        Assert.True(renders > 0);
    }

    [Fact]
    public void RemovingTheFocusedAndCapturedNodeInAListenerDoesNotThrow()
    {
        (MutableDocument md, InteractivePage p) = Make();
        MutableNode b = Find(md, "b");
        p.Focus(b, FocusReason.Script);
        p.Events.AddEventListener(EventTarget.Of(p.NodeOf(b)), "pointerdown", e =>
        {
            b.Remove();
            p.Flush();
        }, new EventListenerOptions());
        p.HandlePointer(Ix.Down(10, 10, 2));
        p.HandlePointer(Ix.Move(12, 12, 3, MouseButtons.Primary));
        p.HandlePointer(Ix.Up(12, 12, 4));
        Sweep(p);
        Assert.True(p.FocusedMutableNode.IsNull);
    }

    [Theory]
    [InlineData("dragstart")]
    [InlineData("drag")]
    [InlineData("dragenter")]
    [InlineData("dragover")]
    [InlineData("drop")]
    [InlineData("dragend")]
    public void RemovingNodesInADragListenerDoesNotThrow(string type) { Dragging(type, commit: false); Dragging(type, commit: true); }

    private static void Dragging(string type, bool commit)
    {
        (MutableDocument md, InteractivePage p) = Make(drag: true);
        MutableNode c = Find(md, "c"), host = Find(md, "host");
        MutableNode target = type is "dragenter" or "dragover" or "drop" ? host : c;
        p.Events.AddEventListener(EventTarget.Of(p.NodeOf(host)), "dragenter", e => e.PreventDefault(), new EventListenerOptions());
        p.Events.AddEventListener(EventTarget.Of(p.NodeOf(host)), "dragover", e => e.PreventDefault(), new EventListenerOptions());
        p.Events.AddEventListener(EventTarget.Of(p.NodeOf(target)), type, e =>
        {
            if (!target.Parent.IsNull)
            {
                target.Remove();
                if (commit)
                {
                    p.Flush();
                }
            }
        }, new EventListenerOptions());
        // c is at y 30..60, host at 60..100.
        p.HandlePointer(Ix.Down(10, 45, 1));
        p.HandlePointer(Ix.Move(16, 46, 2, MouseButtons.Primary));
        p.HandlePointer(Ix.Move(20, 80, 3, MouseButtons.Primary));
        p.HandlePointer(Ix.Move(22, 82, 4, MouseButtons.Primary));
        p.HandlePointer(Ix.Up(22, 82, 5));
        Assert.False(p.IsDragging);
        Sweep(p);
    }

    [Fact]
    public void AStateNodeFromAnOlderNumberingBecomesACurrentElementOrIsLetGo()
    {
        (MutableDocument md, InteractivePage p) = Make();
        MutableNode b = Find(md, "b");
        Node stale = p.NodeOf(b);
        b.Remove();
        p.Flush();
        Node first = p.FreshState(stale);
        Assert.True(first.IsNull || (first.IsElement && ReferenceEquals(first.Document, p.Page.Document)));
        // Later the old numbering is no longer known: the state is let go, not thrown at the cascade.
        Find(md, "c").SetAttribute("title", "1");
        p.Flush();
        Find(md, "c").SetAttribute("title", "2");
        p.Flush();
        Node later = p.FreshState(stale);
        Assert.True(later.IsNull || later.IsElement);
        Assert.True(p.FreshState(default).IsNull);
    }
}
