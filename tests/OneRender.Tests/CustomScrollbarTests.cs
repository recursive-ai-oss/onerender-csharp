using OneRender.Interaction;
using OneRender.Image;
using OneRender.Layout;
using OneRender.Painting;
using OneRender.TestSupport;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace OneRender.Tests;

/// <summary><c>::-webkit-scrollbar</c> and its family size and paint the scrollbars as Chrome does.</summary>
public class CustomScrollbarTests
{
    private const string Boxes = "<div id=s><div style='width:500px;height:300px'></div></div><div id=a><div style='height:300px'></div></div><div style='height:900px'></div>";

    private static HtmlPageOptions Options() => new(FontProviders.CreateDefault()) { ViewportWidth = 800, ViewportHeight = 600, Scrollbars = ScrollbarMode.Classic };

    private static string Html(string rules) =>
        "<!DOCTYPE html><html><head><style>body{margin:0}#s{width:200px;height:100px;overflow:scroll}#a{width:200px;height:100px;overflow:auto}"
        + rules + "</style></head><body>" + Boxes + "</body></html>";

    // The viewport's bar, the scrolling box's bar at the side and at the bottom, and the auto box's.
    private static (int Viewport, int Side, int Bottom, int Auto) Sizes(InteractivePage p)
    {
        Node s = p.Page.Document.GetElementById("s"), a = p.Page.Document.GetElementById("a");
        return (800 - p.Layout.ClientWidth(p.Page.Document.DocumentElement), 200 - p.Layout.ClientWidth(s), 100 - p.Layout.ClientHeight(s), 200 - p.Layout.ClientWidth(a));
    }

    [Theory]
    [InlineData("", 15, 15, 15, 15)]
    [InlineData("::-webkit-scrollbar{width:8px}", 8, 8, 15, 8)]
    [InlineData("::-webkit-scrollbar{height:6px}", 15, 15, 6, 15)]
    [InlineData("::-webkit-scrollbar{display:none}", 0, 0, 0, 0)]
    [InlineData("::-webkit-scrollbar{width:0}", 0, 0, 15, 0)]
    [InlineData("::-webkit-scrollbar{width:10%}", 0, 0, 15, 0)]
    [InlineData("::-webkit-scrollbar{width:7.6px;min-height:0}", 7, 7, 15, 7)]
    [InlineData("::-webkit-scrollbar{width:30px;max-width:10px}", 10, 10, 15, 10)]
    [InlineData("::-webkit-scrollbar-thumb{background:red}", 15, 15, 15, 15)]
    [InlineData("::-webkit-scrollbar:vertical{width:9px}", 15, 15, 15, 15)]
    [InlineData("::-webkit-scrollbar{width:8px}*{scrollbar-width:thin}", 10, 10, 10, 10)]
    [InlineData("::-webkit-scrollbar{width:8px}*{scrollbar-color:red blue}", 15, 15, 15, 15)]
    [InlineData("body::-webkit-scrollbar{width:8px}", 8, 15, 15, 15)]
    [InlineData("html::-webkit-scrollbar{width:8px}", 8, 15, 15, 15)]
    [InlineData("body::-webkit-scrollbar{width:4px}html::-webkit-scrollbar{width:12px}", 4, 15, 15, 15)]
    public void TheRulesSizeTheBars(string rules, int viewport, int side, int bottom, int auto)
    {
        InteractivePage p = InteractivePage.Create(Html(rules), Options());
        Assert.Equal((viewport, side, bottom, auto), Sizes(p));
    }

    [Fact]
    public void AStyledBarPaintsItsTrackAndThumbAndNoButtons()
    {
        InteractivePage p = InteractivePage.Create(
            Html("::-webkit-scrollbar{width:20px}::-webkit-scrollbar-track{background:#0000c8}::-webkit-scrollbar-thumb{background:#c80000}"), Options());
        var list = new DisplayList();
        p.Page.Paint(list);
        var red = new List<(float W, float H)>();
        int paths = 0;
        for (int i = 0; i < list.Count; i++)
        {
            DisplayItem item = list[i];
            paths += item.Kind == ItemKind.FillPath ? 1 : 0;
            if (item.Kind == ItemKind.FillRoundedRect && item.RootBounds.X < 210)
            {
                red.Add((item.RootBounds.Width, item.RootBounds.Height));
            }
        }

        // #s is 85 px high inside its bottom bar, for 300 px of content: a 24 px thumb. Its bottom thumb is 180 of 500 px: 65 px.
        Assert.Contains((20f, 24f), red);
        Assert.Contains((65f, 15f), red);
        Assert.Equal(0, paths);
    }

    [Theory]
    [InlineData(".k::-webkit-scrollbar{width:4px}")]
    [InlineData(".k ::-webkit-scrollbar{width:4px}")]
    [InlineData("#a:hover::-webkit-scrollbar{width:4px}.k::-webkit-scrollbar-thumb{background:red}.k::-webkit-scrollbar{width:6px}")]
    public void AClassThatChangesTheRulesGivesWhatAFreshPageGives(string rule)
    {
        MutableDocument md = MutableDocument.Parse(Html(rule + "::-webkit-scrollbar{width:8px}"));
        InteractivePage p = InteractivePage.Create(md, Options());
        MutableNode body = md.Root.FirstChild;
        while (!body.IsNull && body.Kind != NodeKind.Element)
        {
            body = body.NextSibling;
        }

        body = body.LastChild;
        MutableNode target = rule.StartsWith(".k ", StringComparison.Ordinal) ? body : body.FirstChild.NextSibling;
        foreach (string? value in new[] { "k", null })
        {
            if (value is null)
            {
                target.RemoveAttribute("class");
            }
            else
            {
                target.SetAttribute("class", value);
            }

            p.Flush();
            InteractivePage fresh = InteractivePage.Create(MutableDocument.Create(md.Snapshot().Document), Options());
            Assert.Equal(fresh.Page.Fragments.Dump(), p.Page.Fragments.Dump());
            var a = new DisplayList();
            var b = new DisplayList();
            p.Page.Paint(a);
            fresh.Page.Paint(b);
            Assert.Equal(b.Count, a.Count);
            for (int k = 0; k < a.Count; k++)
            {
                Assert.True(a[k].ContentHash == b[k].ContentHash && a[k].RootBounds == b[k].RootBounds, $"item {k} {a[k].Kind} {a[k].RootBounds} vs {b[k].RootBounds}");
            }
        }
    }
}
