using System.Linq;
using OneRender.Image;
using OneRender.Interaction;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace OneRender.Tests;

/// <summary>CSSOM View: a scroll position changes only when the container's content or script moves it, not when an unrelated field loses focus after a change.</summary>
public class ScrollKeptAcrossFocusTests
{
    private static MutableNode Find(MutableNode from, string id)
    {
        var stack = new Stack<MutableNode>();
        stack.Push(from);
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
    [InlineData(false, false, false)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(false, false, true)]
    [InlineData(true, true, true)]
    [InlineData(false, true, true)]
    public void AnEditorScrollerKeepsItsOffsetWhenAFindFieldCommitsAndLosesFocus(bool editBefore, bool listenerMutates, bool focusWithinRule)
    {
        string style = "html,body{margin:0}#ed{position:relative;width:300px;height:200px}#sc{overflow:auto;height:100%}#panel{position:absolute;top:0;right:0;width:100px}" +
            (focusWithinRule ? "#ed:focus-within{outline:1px solid blue}" : string.Empty);
        string lines = string.Concat(Enumerable.Range(0, 1300).Select(i => "<div class=l style='height:30px'>line " + i + "</div>"));
        MutableDocument md = MutableDocument.Parse("<!DOCTYPE html><html><head><style>" + style + "</style></head><body><div id=ed><div id=sc><div id=doc>" + lines +
            "</div></div><div id=panel><input id=find><input id=other></div></div></body></html>");
        InteractivePage p = InteractivePage.Create(md, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 300 });
        MutableNode sc = Find(md.Root, "sc");
        p.ScrollTo(sc, new ScrollToOptions { Top = 1108 });
        Assert.Equal(1108, p.Layout.ScrollTop(sc));
        if (editBefore)
        {
            MutableNode line = Find(md.Root, "doc").FirstChild;
            line.SetTextContent("edited");
            p.Flush();
        }

        p.Focus(p.NodeOf(Find(md.Root, "find")));
        p.InsertText("item7");
        if (listenerMutates)
        {
            p.Events.AddEventListener(EventTarget.Of(p.NodeOf(Find(md.Root, "find"))), "change", ev =>
            {
                MutableNode extra = md.CreateElement("span");
                extra.SetTextContent("x");
                Find(md.Root, "doc").LastChild.AppendChild(extra);
                double read = p.Layout.ScrollTop(sc); Assert.Equal(1108, read); // a layout query inside the listener commits the edit
            });
        }

        p.Focus(p.NodeOf(Find(md.Root, "other")));
        Assert.Equal(1108, p.Layout.ScrollTop(sc));
    }
}
