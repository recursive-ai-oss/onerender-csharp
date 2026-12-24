using OneRender.Image;
using OneRender.Interaction;
using OneRender.Painting;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;
using RecursiveAI.OneHtml.Selectors;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// A modal dialog or showing popover that is removed leaves the top layer (HTML, the removing steps of <c>dialog</c> and of popover), so
/// the page is not left inert.
/// </summary>
public class RemovedModalTests
{
    private const string Page = "<!DOCTYPE html><html><head><style>html,body{margin:0}button{position:absolute;left:10px;top:10px;width:80px;height:30px}" +
        "dialog{border:0;padding:0;margin:0;width:100px;height:100px;position:fixed;left:150px;top:150px}dialog::backdrop{background:red}" +
        "dialog:modal{outline:1px solid blue}</style></head><body><button id=b>b</button><div id=w><dialog id=d><input id=di></dialog></div>" +
        "<div id=other></div></body></html>";

    private static HtmlPageOptions Options() =>
        new(FontProviders.CreateDefault()) { ViewportWidth = 300, ViewportHeight = 300, Scrollbars = OneRender.Layout.ScrollbarMode.Hidden };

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

    // What showModal() leaves on the document.
    private static void ShowModal(MutableDocument md, MutableNode dialog)
    {
        dialog.SetAttribute("open", "");
        md.SetFormState(dialog, FormStateKind.Modal, true);
    }

    private static int Clicks(InteractivePage p, MutableDocument md)
    {
        int clicks = 0;
        p.Events.AddEventListener(EventTarget.Of(p.NodeOf(Find(md, "b"))), "click", _ => clicks++);
        p.HandlePointer(new PointerInput { Action = PointerAction.Down, X = 20, Y = 20, Button = 0, Buttons = MouseButtons.Primary, Time = 1000 });
        p.HandlePointer(new PointerInput { Action = PointerAction.Up, X = 20, Y = 20, Button = 0, Time = 1001 });

        return clicks;
    }

    private static void AssertPageIsLive(InteractivePage p, MutableDocument md)
    {
        Assert.Equal("b", Ix.IdOf(p.ElementFromPoint(20, 20)));
        Assert.Equal(1, Clicks(p, md));
        p.Focus(p.NodeOf(Find(md, "b")));
        Assert.True(p.FocusedMutableNode == Find(md, "b"));
    }

    [Theory]
    [InlineData("dialog", false)]
    [InlineData("dialog", true)]
    [InlineData("ancestor", false)]
    [InlineData("ancestor", true)]
    [InlineData("innerHTML", false)]
    [InlineData("innerHTML", true)]
    [InlineData("replaceWith", false)]
    [InlineData("replaceWith", true)]
    [InlineData("adopt", false)]
    [InlineData("adopt", true)]
    [InlineData("move", false)]
    [InlineData("move", true)]
    public void ARemovedModalDialogDoesNotLeaveThePageInert(string how, bool shownBeforeRemoval)
    {
        MutableDocument md = MutableDocument.Parse(Page);
        InteractivePage p = InteractivePage.Create(md, Options());
        MutableNode d = Find(md, "d"), w = Find(md, "w"), other = Find(md, "other");
        ShowModal(md, d);
        if (shownBeforeRemoval)
        {
            p.Flush();
            Assert.Equal("d", Ix.IdOf(p.ElementFromPoint(20, 20)));
            p.Focus(p.NodeOf(Find(md, "di")));
        }

        switch (how)
        {
            case "dialog":
                d.Remove();
                break;
            case "ancestor":
                w.Remove();
                break;
            case "innerHTML":
                w.SetInnerHtml("");
                break;
            case "replaceWith":
                w.Parent.ReplaceChild(md.CreateElement("span"), w);
                break;
            case "adopt":
                MutableDocument.Parse("<body></body>").AdoptNode(d);
                break;
            case "move":
                other.AppendChild(d);
                break;
        }

        p.Flush();
        if (how != "move")
        {
            // Focus that was inside goes to the body. An element that only moved keeps it, here as for any moved element.
            Assert.True(p.FocusedMutableNode.IsNull);
        }

        AssertPageIsLive(p, md);
        if (how == "move")
        {
            // Open, and no longer modal.
            Assert.Null(md.GetFormState(d, FormStateKind.Modal));
            Assert.False(p.IsModalElement(p.NodeOf(d)));
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ADialogPutBackIsOpenAndNotModal(bool flushBetween)
    {
        MutableDocument md = MutableDocument.Parse(Page);
        InteractivePage p = InteractivePage.Create(md, Options());
        MutableNode d = Find(md, "d"), w = Find(md, "w");
        ShowModal(md, d);
        p.Flush();
        d.Remove();
        if (flushBetween)
        {
            p.Flush();
        }

        w.AppendChild(d);
        p.Flush();
        Assert.False(p.IsModalElement(p.NodeOf(d)));
        AssertPageIsLive(p, md);
        Assert.Equal("d", Ix.IdOf(p.ElementFromPoint(160, 160 + 80)));
    }

    [Fact]
    public void AStatePreservingMoveKeepsTheDialogModal()
    {
        MutableDocument md = MutableDocument.Parse(Page);
        InteractivePage p = InteractivePage.Create(md, Options());
        MutableNode d = Find(md, "d");
        ShowModal(md, d);
        p.Flush();
        p.Focus(p.NodeOf(Find(md, "di")));
        Find(md, "other").MoveBefore(d, default);
        p.Flush();
        Assert.True(p.FocusedMutableNode == Find(md, "di"));
        Assert.True(p.IsModalElement(p.NodeOf(d)));
        Assert.Equal("d", Ix.IdOf(p.ElementFromPoint(20, 20)));
    }

    [Theory]
    [InlineData("a")]
    [InlineData("z")]
    public void TheOtherOfTwoModalsStaysModal(string removed)
    {
        MutableDocument md = MutableDocument.Parse("<!DOCTYPE html><body><button id=b>b</button><dialog id=a><input id=ai></dialog><dialog id=z><input id=zi></dialog>");
        InteractivePage p = InteractivePage.Create(md, Options());
        ShowModal(md, Find(md, "a"));
        p.Flush();
        ShowModal(md, Find(md, "z"));
        p.Flush();
        string left = removed == "a" ? "z" : "a";
        Find(md, removed).Remove();
        p.Flush();
        p.Focus(p.NodeOf(Find(md, "b")));
        Assert.True(p.FocusedMutableNode != Find(md, "b"));
        p.Focus(p.NodeOf(Find(md, left + "i")));
        Assert.True(p.FocusedMutableNode == Find(md, left + "i"));
    }

    [Fact]
    public void ADialogInARemovedShadowHostLeavesTheTopLayer()
    {
        MutableDocument md = MutableDocument.Parse(Page);
        MutableNode host = Find(md, "other");
        MutableNode root = host.AttachShadow(new ShadowRootInit(ShadowRootMode.Open));
        root.SetInnerHtml("<dialog id=s>s</dialog>");
        MutableNode s = root.FirstChild;
        InteractivePage p = InteractivePage.Create(md, Options());
        ShowModal(md, s);
        p.Flush();
        host.Remove();
        AssertPageIsLive(p, md);
        Assert.Null(md.GetFormState(s, FormStateKind.Modal));
    }

    [Fact]
    public void ADialogRemovedBeforeThePageEverFlushedIsNotModalWhenPutBack()
    {
        MutableDocument md = MutableDocument.Parse(Page);
        InteractivePage p = InteractivePage.Create(md, Options());
        MutableNode d = Find(md, "d");
        ShowModal(md, d);
        d.Remove();
        p.Flush();
        Find(md, "w").AppendChild(d);
        AssertPageIsLive(p, md);
    }

    [Fact]
    public void FocusInARemovedModalDialogIsLostAndTheDialogCanBeShownAgain()
    {
        MutableDocument md = MutableDocument.Parse(Page);
        InteractivePage p = InteractivePage.Create(md, Options());
        MutableNode d = Find(md, "d"), w = Find(md, "w");
        p.Focus(p.NodeOf(Find(md, "b")));
        p.ShowModal(p.NodeOf(d));
        p.Flush();
        Assert.True(p.FocusedMutableNode == Find(md, "di"));
        d.Remove();
        p.Flush();
        Assert.True(p.FocusedMutableNode.IsNull);

        // Put back, it is open and not modal, as showModal() on it says.
        w.AppendChild(d);
        p.Flush();
        Assert.Throws<InvalidOperationException>(() => p.ShowModal(p.NodeOf(d)));

        // Removed and shown as a modal again before the page looked.
        d.Remove();
        w.AppendChild(d);
        ShowModal(md, d);
        p.Flush();
        Assert.True(p.IsModalElement(p.NodeOf(d)));
        Assert.Equal("d", Ix.IdOf(p.ElementFromPoint(20, 20)));
    }

    // A script runtime registers its removing steps before the page does, and clears the state itself.
    private sealed class ClearsModalOnRemoval(MutableDocument md) : MutationHooks
    {
        public override void RemovingSteps(MutableNode removed, MutableNode oldParent)
        {
            if (removed.Kind == NodeKind.Element && md.GetFormState(removed, FormStateKind.Modal) is not null)
            {
                md.SetFormState(removed, FormStateKind.Modal, null);
            }
        }
    }

    [Fact]
    public void ADialogWhoseStateAnotherRemovingStepClearedLeavesTheTopLayer()
    {
        MutableDocument md = MutableDocument.Parse(Page);
        using IDisposable hooks = md.AddMutationHooks(new ClearsModalOnRemoval(md));
        InteractivePage p = InteractivePage.Create(md, Options());
        MutableNode d = Find(md, "d");
        ShowModal(md, d);
        p.Flush();
        d.Remove();
        AssertPageIsLive(p, md);
    }

    [Fact]
    public void TheBackdropGoesWithTheDialog()
    {
        MutableDocument md = MutableDocument.Parse(Page);
        InteractivePage p = InteractivePage.Create(md, Options());
        byte[] before = Render(p);
        ShowModal(md, Find(md, "d"));
        p.Flush();
        Assert.NotEqual(before, Render(p));
        Find(md, "d").Remove();
        p.Flush();
        MutableDocument fresh = MutableDocument.Parse(Page);
        Find(fresh, "d").Remove();
        Assert.Equal(Render(InteractivePage.Create(fresh, Options())), Render(p));
    }

    [Fact]
    public void ARemovedPopoverIsHidden()
    {
        MutableDocument md = MutableDocument.Parse("<!DOCTYPE html><body style=margin:0><div id=w><div id=o popover style='margin:0;left:0;top:0;width:50px;height:50px'>o</div></div>");
        InteractivePage p = InteractivePage.Create(md, Options());
        MutableNode o = Find(md, "o"), w = Find(md, "w");
        md.SetFormState(o, FormStateKind.PopoverOpen, true);
        p.Flush();
        Assert.Equal("o", Ix.IdOf(p.ElementFromPoint(20, 20)));
        o.Remove();
        w.AppendChild(o);
        p.Flush();
        Assert.NotEqual("o", Ix.IdOf(p.ElementFromPoint(20, 20)));
        Assert.Null(md.GetFormState(o, FormStateKind.PopoverOpen));
    }

    private static byte[] Render(InteractivePage p)
    {
        var list = new DisplayList();
        p.Page.Paint(list);
        return DisplayListRasterizer.Render(list, 300, 300, new RasterOptions { Background = PaintColor.White }).Pixels;
    }
}
