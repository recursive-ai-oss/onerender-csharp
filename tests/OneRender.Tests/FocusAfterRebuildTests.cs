using OneRender.Image;
using OneRender.Interaction;
using OneRender.TestSupport;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// Focus moves on in the same turn that the page which held it stops being rendered (a router hiding the old page): the old element has no styled node
/// any more, and mirroring its blur must not reach a slot the styled tree has handed out again.
/// </summary>
public class FocusAfterRebuildTests
{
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

    [Theory]
    [InlineData("display", false)]
    [InlineData("display", true)]
    [InlineData("hidden", false)]
    [InlineData("hidden", true)]
    public void FocusMovesOnWhileThePageThatHeldItStopsBeingRendered(string how, bool extraEdit)
    {
        MutableDocument doc = MutableDocument.Parse("<!DOCTYPE html><body style=\"margin:0\"><div id=list><table><tr><td><button id=open>Open</button></td></tr></table></div><h1 id=h tabindex=-1>Title</h1><p id=p>text</p></body>");
        InteractivePage page = InteractivePage.Create(doc, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 300 });
        MutableNode open = Find(doc.Root, "open");
        MutableNode h = Find(doc.Root, "h");
        page.Focus(open);
        page.Flush();
        Assert.Equal(open, page.MutableNodeOf(page.FocusedElement));

        // One turn of a re-render: the list page is hidden (it stays in the document), and focus goes to the new page's heading.
        MutableNode list = Find(doc.Root, "list");
        if (how == "display")
        {
            list.SetAttribute("style", "display:none");
        }
        else
        {
            list.SetAttribute("hidden", "");
        }

        if (extraEdit)
        {
            MutableNode p = Find(doc.Root, "p");
            p.AppendChild(doc.CreateTextNode(" more"));
            h.SetTextContent("Other title");
        }

        page.Focus(h);
        page.Flush();
        page.Flush();
        Assert.Equal(h, page.MutableNodeOf(page.FocusedElement));
    }
}
