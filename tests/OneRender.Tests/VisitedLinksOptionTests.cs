using OneRender.Image;
using OneRender.Interaction;
using OneRender.Painting;
using RecursiveAI.OneHtml;
using Xunit;

namespace OneRender.Tests;

/// <summary>Visited links given at construction, and what telling a page about history leaves alone.</summary>
public class VisitedLinksOptionTests
{
    private const string Page = "<!DOCTYPE html><style>a{color:#00f;background:#eee}a:visited{color:#800080;background:#080}</style>" +
        "<a href=/seen><span>x</span></a> <a href=/new>y</a><svg width=20 height=20><a href=/seen><rect width=20 height=20 /></a></svg><input id=i autofocus>";

    private static bool IsSeen(Node n) => n.GetAttribute("href") == "/seen";

    private static HtmlPageOptions Options(Func<Node, bool>? visited) =>
        new(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 300, VisitedLinks = visited };

    private static List<(ItemKind, ulong, ulong, object)> List(HtmlPage page)
    {
        var list = new DisplayList();
        page.Paint(list);
        var items = new List<(ItemKind, ulong, ulong, object)>(list.Count);
        for (int i = 0; i < list.Count; i++)
        {
            items.Add((list[i].Kind, list[i].ContentHash, list[i].ContextHash, list[i].RootBounds));
        }

        return items;
    }

    [Fact]
    public void TheOptionPaintsAsSettingTheLinksAfterwardsDoesWithoutARebuild()
    {
        InteractivePage built = InteractivePage.Create(Page, Options(IsSeen));
        InteractivePage told = InteractivePage.Create(Page, Options(null));
        told.SetVisitedLinks(IsSeen);
        built.Flush();
        told.Flush();

        Assert.Equal(List(told.Page), List(built.Page));
        Assert.Equal(0, built.PageRebuildCount);
        Assert.NotEqual(List(InteractivePage.Create(Page, Options(null)).Page), List(InteractivePage.Create(Page, Options(IsSeen)).Page));
        Assert.NotEqual(List(HtmlPage.Create(Page, Options(null))), List(HtmlPage.Create(Page, Options(IsSeen))));

        // A later call replaces the option.
        built.SetVisitedLinks(null);
        told.SetVisitedLinks(null);
        Assert.Equal(List(told.Page), List(built.Page));
    }

    [Fact]
    public void SettingTheLinksDoesNotRunAutofocus()
    {
        InteractivePage p = InteractivePage.Create(Page, Options(null));

        p.SetVisitedLinks(IsSeen);
        Assert.True(p.FocusedElement.IsNull);

        p.Flush();
        Assert.Equal("i", p.FocusedElement.GetAttribute("id"));

        p.Blur();
        p.SetVisitedLinks(null);
        p.Flush();
        Assert.True(p.FocusedElement.IsNull);
    }
}
