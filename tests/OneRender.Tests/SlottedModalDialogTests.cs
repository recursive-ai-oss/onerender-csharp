using OneRender.Image;
using OneRender.Interaction;
using OneRender.Layout;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace OneRender.Tests;

/// <summary>Content slotted into a modal dialog that sits in a shadow tree is part of the dialog, not of the page it blocks (HTML "blocked by a modal dialog").</summary>
public class SlottedModalDialogTests
{
    private static HtmlPageOptions Options() =>
        new(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 300, Scrollbars = OneRender.Layout.ScrollbarMode.Hidden };

    [Theory]
    [InlineData("<dialog><slot></slot></dialog>")]
    [InlineData("<dialog><div><slot></slot></div></dialog>")]
    public void ContentSlottedIntoAModalDialogIsNotBlocked(string shadow)
    {
        MutableDocument md = MutableDocument.Parse("<!DOCTYPE html><body><div id=h><button id=b>go</button></div><button id=out>out</button>");
        MutableNode root = md.Root.GetElementById("h").AttachShadow(new ShadowRootInit(ShadowRootMode.Open));
        root.SetInnerHtml(shadow);
        InteractivePage p = InteractivePage.Create(md, Options());
        MutableNode dialog = root.FirstChild;
        p.ShowModal(p.NodeOf(dialog));
        AssertUsable(p, md, "b");

        p.Focus(p.NodeOf(md.Root.GetElementById("out")));
        Assert.NotEqual(md.Root.GetElementById("out"), p.FocusedMutableNode);
    }

    // A slot that is itself slotted: the button passes through two shadow trees into the dialog.
    [Fact]
    public void ContentSlottedThroughNestedSlotsIsNotBlocked()
    {
        MutableDocument md = MutableDocument.Parse("<!DOCTYPE html><body><div id=h><button id=b>go</button></div>");
        MutableNode outer = md.Root.GetElementById("h").AttachShadow(new ShadowRootInit(ShadowRootMode.Open));
        outer.SetInnerHtml("<div><slot></slot></div>");
        MutableNode inner = outer.FirstChild.AttachShadow(new ShadowRootInit(ShadowRootMode.Open));
        inner.SetInnerHtml("<dialog><slot></slot></dialog>");
        InteractivePage p = InteractivePage.Create(md, Options());
        p.ShowModal(p.NodeOf(inner.FirstChild));
        AssertUsable(p, md, "b");
    }

    private static void AssertUsable(InteractivePage p, MutableDocument md, string id)
    {
        MutableNode button = md.Root.GetElementById(id);
        p.Focus(p.NodeOf(button));
        Assert.Equal(button, p.FocusedMutableNode);
        int clicks = 0;
        p.Events.AddEventListener(EventTarget.Of(p.NodeOf(button)), "click", _ => clicks++);
        Rect r = p.Layout.GetBoundingClientRect(p.NodeOf(button));
        double x = r.X + (r.Width / 2), y = r.Y + (r.Height / 2);
        p.HandlePointer(Ix.Down(x, y, 1));
        p.HandlePointer(Ix.Up(x, y, 2));
        Assert.Equal(1, clicks);
    }
}
