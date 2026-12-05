using OneRender.Layout;
using OneRender.Image;
using OneRender.Painting;
using OneRender.Interaction;
using OneRender.TestSupport;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace OneRender.Tests;

/// <summary>Form state that lives on the DOM node (checkedness, value, host-fed popover and modal state) reaches the page without an attribute edit.</summary>
public class DomFormStateTests
{
    private const string Html =
        "<!DOCTYPE html><html><head><style>" +
        "html,body{margin:0}*{box-sizing:border-box}body{font:14px Liberation Sans}" +
        "#c{display:block;width:20px;height:20px;margin:0}#c:checked{margin-left:40px}" +
        "#d{display:block;width:20px;height:20px;margin:0}#d:checked{margin-left:40px}" +
        "#r1,#r2{display:block;width:20px;height:20px;margin:0}#r1:checked,#r2:checked{margin-left:30px}" +
        "#dlg{display:block;width:50px;height:50px;margin:0}#dlg:modal{margin-left:25px}" +
        "#po{width:60px;height:30px;margin:0}" +
        "</style></head><body>" +
        "<input id=c type=checkbox><input id=d type=checkbox checked>" +
        "<input id=r1 type=radio name=g checked><input id=r2 type=radio name=g>" +
        "<div id=dlg></div><div id=po popover>pop</div><input id=t value=hello></body></html>";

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

    private static (MutableDocument Doc, InteractivePage Page) Make()
    {
        MutableDocument md = MutableDocument.Parse(Html);
        return (md, InteractivePage.Create(md, Options()));
    }

    private static double Left(InteractivePage p, MutableDocument md, string id) => p.GetBoundingClientRect(Find(md, id)).X;

    [Fact]
    public void CheckednessSetOnTheNodeRestylesWithoutAnAttributeEdit()
    {
        (MutableDocument md, InteractivePage p) = Make();
        Assert.Equal(0, Left(p, md, "c"));
        Find(md, "c").Checked = true;
        Assert.Equal(40, Left(p, md, "c"));
        Assert.False(Find(md, "c").HasAttribute("checked"));
        Find(md, "d").Checked = false;
        Assert.Equal(0, Left(p, md, "d"));
        Assert.Equal(0, p.MutationRebuildCount);
    }

    [Fact]
    public void CheckingARadioOnTheNodeUnchecksItsGroupOnThePage()
    {
        (MutableDocument md, InteractivePage p) = Make();
        Assert.Equal(30, Left(p, md, "r1"));
        Find(md, "r2").Checked = true;
        Assert.Equal(30, Left(p, md, "r2"));
        Assert.Equal(0, Left(p, md, "r1"));
        Assert.False(p.IsChecked(p.NodeOf(Find(md, "r1"))));
    }

    [Fact]
    public void ModalAndPopoverStateAreFedByTheHost()
    {
        (MutableDocument md, InteractivePage p) = Make();
        Assert.Equal(0, Left(p, md, "dlg"));
        Node dlg = p.NodeOf(Find(md, "dlg"));
        Assert.NotEqual(InputOutcome.None, p.SetModal(dlg, true));
        Assert.Equal(25, Left(p, md, "dlg"));
        Assert.Equal(InputOutcome.None, p.SetModal(dlg, true));
        p.SetModal(dlg, false);
        Assert.Equal(0, Left(p, md, "dlg"));

        Node po = p.NodeOf(Find(md, "po"));
        Assert.Equal(0, p.OffsetHeight(Find(md, "po")));
        p.SetPopoverOpen(po, true);
        Assert.True(p.OffsetHeight(Find(md, "po")) > 0);
        p.SetPopoverOpen(po, false);
        Assert.Equal(0, p.OffsetHeight(Find(md, "po")));
    }

    [Fact]
    public void AValueSetOnTheNodeShowsInTheControl()
    {
        (MutableDocument md, InteractivePage p) = Make();
        Find(md, "t").Value = "world";
        p.Flush();
        Assert.Equal("world", p.GetValue(p.NodeOf(Find(md, "t"))));
    }
}
