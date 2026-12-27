using OneRender.Interaction;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Accessibility;
using RecursiveAI.OneHtml.Css;
using Xunit;

namespace OneRender.Tests;

/// <summary>A popover invoker states whether its popover is showing in the accessibility tree built from the page's own style context (HTML §4.10.6, Core-AAM).</summary>
public class PopoverInvokerAccessibilityTests
{
    private const string Page =
        "<button id=pt popovertarget=p>pt</button><button id=cs command=toggle-popover commandfor=p>t</button><div id=p popover>pop</div>";

    private static AxNode Ax(InteractivePage p, string id)
    {
        Document doc = p.Page.Document;
        StyleContext ctx = p.StyleContext;
        AccessibilityTree tree = AccessibilityTree.Build(doc, DocumentStyles.Create(doc, ctx), ctx);
        return tree.Find(doc.GetElementById(id))!;
    }

    [Fact]
    public void InvokersFollowThePopoverThroughShowHideAndTheInvokerClick()
    {
        InteractivePage p = Ix.Page(Page, 500, 400);
        Assert.Equal(false, Ax(p, "pt").States.Expanded);
        p.ShowPopover(Ix.Id(p, "p"));
        Assert.Equal(true, Ax(p, "pt").States.Expanded);
        Assert.Equal(true, Ax(p, "cs").States.Expanded);
        p.HidePopover(Ix.Id(p, "p"));
        Assert.Equal(false, Ax(p, "cs").States.Expanded);

        var r = p.Layout.GetBoundingClientRect(Ix.Id(p, "pt"));
        p.HandlePointer(Ix.Move(r.X + 2, r.Y + 2, 1));
        p.HandlePointer(Ix.Down(r.X + 2, r.Y + 2, 2));
        p.HandlePointer(Ix.Up(r.X + 2, r.Y + 2, 3));
        Assert.True(p.IsPopoverShowing(Ix.Id(p, "p")));
        Assert.Equal(true, Ax(p, "pt").States.Expanded);
    }
}
