using OneRender.Image;
using OneRender.Interaction;
using OneRender.Painting;
using OneRender.TestSupport;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace OneRender.Tests;

/// <summary>An inherited property a CSS animation drives reaches descendants that declare transitions of other properties (CSS Cascade 4 §7.1).</summary>
public class AnimatedInheritanceTests
{
    [Theory]
    [InlineData("background-color .3s, color .3s")]
    [InlineData("all .3s")]
    public void ADescendantWithTransitionsBecomesVisibleWithItsAnimatedAncestor(string transition)
    {
        string html = Ix.Head.Replace("</style>",
            "#a{visibility:hidden;animation:show 1s linear .5s forwards}@keyframes show{to{visibility:visible}}#b{transition:" + transition + "}</style>", StringComparison.Ordinal)
            + "<div id=a><div id=b><p id=c>text</p></div></div></body></html>";
        InteractivePage p = InteractivePage.Create(html, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 300, AnimationTime = 0 });
        Assert.Equal(0, Glyphs(p));
        for (int t = 0; t <= 3000; t += 250)
        {
            p.Advance(t);
        }

        Assert.Equal(1, Glyphs(p));
    }

    [Theory]
    [InlineData(100)]
    [InlineData(1000)]
    [InlineData(3000)]
    public void ContentInsertedIntoAnAnimatedElementInheritsTheValueItShows(int insertedAt)
    {
        MutableDocument md = MutableDocument.Parse("<!DOCTYPE html><html><head><style>#a{visibility:hidden;animation:show 1s linear .5s forwards}@keyframes show{to{visibility:visible}}"
            + "#b{transition:color .3s}</style></head><body><div id=a></div></body></html>");
        InteractivePage p = InteractivePage.Create(md, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 300, AnimationTime = 0 });
        for (int t = 0; t <= insertedAt; t += 100)
        {
            p.Advance(t);
        }

        MutableNode body = md.Root.FirstChild;
        while (body.Kind != NodeKind.Element)
        {
            body = body.NextSibling;
        }

        MutableNode a = body.LastChild.FirstChild;
        MutableNode b = md.CreateElement("div");
        b.SetAttribute("id", "b");
        MutableNode c = md.CreateElement("p");
        c.AppendChild(md.CreateTextNode("text"));
        b.AppendChild(c);
        a.AppendChild(b);
        p.Flush();
        Assert.Equal(insertedAt > 500 ? 1 : 0, Glyphs(p));
        for (int t = insertedAt; t <= 3200; t += 100)
        {
            p.Advance(t);
        }

        Assert.Equal(1, Glyphs(p));
    }

    [Theory]
    [InlineData(100, "sheet")]
    [InlineData(1000, "sheet")]
    [InlineData(3000, "sheet")]
    [InlineData(3000, "class")]
    [InlineData(100, "class")]
    public void ARestyleUnderAnAnimatedElementKeepsTheValueItShows(int changedAt, string change)
    {
        MutableDocument md = MutableDocument.Parse("<!DOCTYPE html><html><head><style>#a{visibility:hidden;animation:show 1s linear .5s forwards}@keyframes show{to{visibility:visible}}"
            + "#b{transition:color .3s}.k{margin:0}</style></head><body><div id=a><div id=b><p id=c>text</p></div></div></body></html>");
        InteractivePage p = InteractivePage.Create(md, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 300, AnimationTime = 0 });
        for (int t = 0; t <= changedAt; t += 100)
        {
            p.Advance(t);
        }

        MutableNode html = md.Root.FirstChild;
        while (html.Kind != NodeKind.Element)
        {
            html = html.NextSibling;
        }

        if (change == "sheet")
        {
            MutableNode style = md.CreateElement("style");
            style.AppendChild(md.CreateTextNode("p{margin:1px}"));
            html.FirstChild.AppendChild(style);
        }
        else
        {
            html.LastChild.FirstChild.FirstChild.SetAttribute("class", "k");
        }

        p.Flush();
        for (int t = changedAt; t <= 3200; t += 100)
        {
            p.Advance(t);
        }

        Assert.Equal(1, Glyphs(p));
    }

    [Theory]
    [InlineData("10s")]
    [InlineData(".1s")]
    public void ADescendantWithItsOwnTransitionStillInheritsTheAnimatedValue(string duration)
    {
        MutableDocument md = MutableDocument.Parse("<!DOCTYPE html><html><head><style>#a{visibility:hidden;animation:show 1s linear .5s forwards}@keyframes show{to{visibility:visible}}"
            + "#b{color:red;transition:color " + duration + "}#b.k{color:blue}</style></head><body><div id=a><div id=b><p id=c>text</p></div></div></body></html>");
        InteractivePage p = InteractivePage.Create(md, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 300, AnimationTime = 0 });
        p.Advance(100);
        MutableNode html = md.Root.FirstChild;
        while (html.Kind != NodeKind.Element)
        {
            html = html.NextSibling;
        }

        html.LastChild.FirstChild.FirstChild.SetAttribute("class", "k");
        p.Flush();
        for (int t = 200; t <= 3200; t += 100)
        {
            p.Advance(t);
        }

        Assert.Equal(1, Glyphs(p));
    }

    [Fact]
    public void TwoAnimatedAncestorsBothReachADescendant()
    {
        MutableDocument md = MutableDocument.Parse("<!DOCTYPE html><html><head><style>#a{visibility:hidden;animation:show 1s linear .5s forwards}@keyframes show{to{visibility:visible}}"
            + "#b{color:red;transition:color .1s}#b.k{color:blue}#d{transition:margin 1s}</style></head><body><div id=a><div id=b><div id=d><p id=c>text</p></div></div></div></body></html>");
        InteractivePage p = InteractivePage.Create(md, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 300, AnimationTime = 0 });
        p.Advance(100);
        MutableNode html = md.Root.FirstChild;
        while (html.Kind != NodeKind.Element)
        {
            html = html.NextSibling;
        }

        MutableNode b = html.LastChild.FirstChild.FirstChild;
        b.SetAttribute("class", "k");
        p.Flush();
        for (int t = 200; t <= 3200; t += 100)
        {
            p.Advance(t);
        }

        Assert.Equal(1, Glyphs(p));
        b.RemoveAttribute("class");
        p.Flush();
        p.Advance(3300);
        p.Advance(4000);
        Assert.Equal(1, Glyphs(p));
    }

    private static int Glyphs(InteractivePage p)
    {
        var list = new DisplayList();
        p.Page.Paint(list);
        int n = 0;
        for (int i = 0; i < list.Count; i++)
        {
            n += list[i].Kind == ItemKind.GlyphRun ? 1 : 0;
        }

        return n;
    }
}
