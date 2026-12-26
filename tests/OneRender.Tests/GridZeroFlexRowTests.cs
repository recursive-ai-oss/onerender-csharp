using System.Globalization;
using OneRender.Image;
using OneRender.Interaction;
using OneRender.Tests.Support;
using RecursiveAI.OneHtml;
using OneRender.Painting;
using OneRender.TestSupport;
using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// A row of <c>0fr</c> in a grid of automatic height is as high as the minimum contribution of its items (CSS Grid 2 sections 6.6, 11.5 and
/// 11.7): nothing for a scroll container, which is how an accordion closes.
/// </summary>
public class GridZeroFlexRowTests
{
    [Theory]
    [InlineData("grid-template-rows:0fr", "overflow:hidden", 0)]
    [InlineData("grid-template-rows:0fr;transition:grid-template-rows .2s", "overflow:hidden", 0)]
    [InlineData("grid-template-rows:1fr", "overflow:hidden", 100)]
    [InlineData("grid-template-rows:0.5fr", "overflow:hidden", 50)]
    [InlineData("grid-template-rows:0fr", "overflow:auto", 0)]
    [InlineData("grid-template-rows:0fr", "min-height:0", 0)]
    [InlineData("grid-template-rows:0fr", "", 100)]
    [InlineData("grid-template-rows:0fr", "overflow:hidden;padding:5px 0", 10)]
    [InlineData("grid-template-rows:minmax(0,0fr)", "", 0)]
    public void TheGridIsAsHighAsItsMinimum(string grid, string item, double height)
    {
        InteractivePage p = InteractivePage.Create(
            "<!DOCTYPE html><style>.g{display:grid;width:200px;border:0 solid}</style><body><div class=g id=a style='" + grid + "'><div style='" + item
            + "'><div style='height:100px'></div></div></div>",
            new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 800, ViewportHeight = 600 });
        Assert.Equal(height, p.Layout.GetBoundingClientRect(Ix.Id(p, "a")).Height);
    }

    // Each element of class m as "top,height" from the top of a 200px wide wrapper, as the reference browser gives them.
    [Theory]
    [InlineData("""<div class=m style="display:grid;grid-template-rows:0fr;"><div class=m style="overflow:hidden"><div style="height:100px"></div></div></div>""", "0,0 0,0")]
    [InlineData("""<div class=m style="display:grid;grid-template-rows:0fr;"><div class=m style=""><div style="height:100px"></div></div></div>""", "0,100 0,100")]
    [InlineData("""<div class=m style="display:grid;grid-template-rows:0fr;"><div class=m style="overflow:auto"><div style="height:100px"></div></div></div>""", "0,0 0,0")]
    [InlineData("""<div class=m style="display:grid;grid-template-rows:0fr;"><div class=m style="min-height:0"><div style="height:100px"></div></div></div>""", "0,0 0,0")]
    [InlineData("""<div class=m style="display:grid;grid-template-rows:0fr;"><div class=m style="overflow:hidden;padding:5px 0"><div style="height:100px"></div></div></div>""", "0,10 0,10")]
    [InlineData("""<div class=m style="display:grid;grid-template-rows:1fr;"><div class=m style="overflow:hidden"><div style="height:100px"></div></div></div>""", "0,100 0,100")]
    [InlineData("""<div class=m style="display:grid;grid-template-rows:0.5fr;"><div class=m style="overflow:hidden"><div style="height:100px"></div></div></div>""", "0,50 0,25")]
    [InlineData("""<div class=m style="display:grid;grid-template-rows:minmax(0,0fr);"><div class=m style=""><div style="height:100px"></div></div></div>""", "0,0 0,0")]
    [InlineData("""<div class=m style="display:grid;grid-template-rows:auto;"><div class=m style="overflow:hidden"><div style="height:100px"></div></div></div>""", "0,100 0,100")]
    [InlineData("""<div class=m style="display:grid;grid-template-rows:minmax(auto,1fr);"><div class=m style="overflow:hidden"><div style="height:100px"></div></div></div>""", "0,100 0,100")]
    [InlineData("""<div class=m style="display:grid;grid-template-rows:minmax(auto,0fr);"><div class=m style="overflow:hidden"><div style="height:100px"></div></div></div>""", "0,0 0,0")]
    [InlineData("""<div class=m style="display:grid;grid-template-rows:minmax(min-content,0fr);"><div class=m style="overflow:hidden"><div style="height:100px"></div></div></div>""", "0,100 0,100")]
    [InlineData("""<div class=m style="display:grid;grid-template-rows:0fr;min-height:40px"><div class=m style="overflow:hidden"><div style="height:100px"></div></div></div>""", "0,40 0,0")]
    [InlineData("""<div class=m style="display:grid;grid-template-rows:0fr;max-height:40px"><div class=m style="overflow:hidden"><div style="height:100px"></div></div></div>""", "0,0 0,0")]
    [InlineData("""<div class=m style="display:grid;grid-template-rows:0fr;height:max-content"><div class=m style="overflow:hidden"><div style="height:100px"></div></div></div>""", "0,0 0,0")]
    [InlineData("""<div class=m style="display:grid;grid-template-rows:auto;max-height:40px"><div class=m style="overflow:hidden"><div style="height:100px"></div></div></div>""", "0,40 0,100")]
    [InlineData("""<div class=m style="display:grid;grid-template-rows:0.5fr;max-height:40px"><div class=m style="overflow:hidden"><div style="height:100px"></div></div></div>""", "0,40 0,20")]
    [InlineData("""<div class=m style="display:grid;grid-template-rows:0fr 0fr;"><div class=m style="overflow:hidden;grid-row:span 2"><div style="height:100px"></div></div></div>""", "0,0 0,0")]
    [InlineData("""<div class=m style="display:grid;grid-template-rows:auto 0fr;"><div class=m style="overflow:hidden;grid-row:span 2"><div style="height:100px"></div></div></div>""", "0,0 0,0")]
    [InlineData("""<div class=m style="display:grid;grid-template-rows:0fr auto;;grid-template-columns:50px 50px"><div class=m style="overflow:hidden;grid-row:span 2;grid-column:1"><div style="height:100px"></div></div><div class=m style="grid-column:2"><div style='height:20px'></div></div></div>""", "0,20 0,20 0,20")]
    [InlineData("""<div class=m style="display:grid;grid-template-rows:0fr 1fr;"><div class=m style="overflow:hidden"><div style="height:100px"></div></div><div class=m style="overflow:hidden"><div style="height:30px"></div></div></div>""", "0,30 0,0 0,30")]
    [InlineData("""<div class=m style="display:grid;grid-template-rows:0fr 1fr;"><div class=m style=""><div style="height:100px"></div></div><div class=m style=""><div style="height:30px"></div></div></div>""", "0,200 0,100 100,100")]
    [InlineData("""<div class=m style="display:grid;grid-template-rows:0fr;"><div class=m style="display:grid;grid-template-rows:1fr;"><div class=m style="overflow:hidden"><div style="height:100px"></div></div></div></div>""", "0,100 0,100 0,100")]
    [InlineData("""<div class=m style="display:grid;grid-template-rows:1fr;"><div class=m style="display:grid;grid-template-rows:0fr;"><div class=m style="overflow:hidden"><div style="height:100px"></div></div></div></div>""", "0,0 0,0 0,0")]
    [InlineData("""<div class=m style="display:grid;grid-template-rows:0fr;"><div class=m style="display:grid;grid-template-rows:auto;overflow:hidden;min-height:0"><div class=m style="overflow:hidden"><div style="height:100px"></div></div></div></div>""", "0,0 0,0 0,0")]
    [InlineData("""<div class=m style="display:grid;grid-template-rows:0fr;"><div class=m style="display:grid;grid-template-rows:subgrid;grid-row:span 1"><div class=m style="overflow:hidden"><div style="height:100px"></div></div></div></div>""", "0,0 0,0 0,0")]
    [InlineData("""<div class=m style="display:grid;grid-template-rows:0fr 0fr;"><div class=m style="display:grid;grid-template-rows:subgrid;grid-row:span 2"><div class=m style="overflow:hidden"><div style="height:100px"></div></div><div class=m style="overflow:hidden"><div style="height:100px"></div></div></div></div>""", "0,0 0,0 0,0 0,0")]
    [InlineData("""<div style="display:flex;flex-direction:column"><div class=m style="display:grid;grid-template-rows:0fr;"><div class=m style="overflow:hidden"><div style="height:100px"></div></div></div></div>""", "0,0 0,0")]
    [InlineData("""<div style="display:flex"><div class=m style="display:grid;grid-template-rows:0fr;width:100px"><div class=m style="overflow:hidden"><div style="height:100px"></div></div></div><div style="height:60px;width:10px"></div></div>""", "0,60 0,0")]
    [InlineData("""<div class=m style="display:grid;grid-template-rows:0fr;"><div class=m style="overflow:hidden"><ul style="margin:8px 0"><li style="height:20px">a</li><li style="height:20px">b</li></ul></div></div>""", "0,0 0,0")]
    [InlineData("""<div class=m style="display:grid;grid-template-rows:0fr 0fr;row-gap:7px"><div class=m style="overflow:hidden"><div style="height:100px"></div></div><div class=m style="overflow:hidden"><div style="height:100px"></div></div></div>""", "0,7 0,0 7,0")]
    public void TheRowsAreSizedAsTheReferenceBrowserSizesThem(string body, string expected)
    {
        int count = 0;
        for (int at = body.IndexOf("class=m ", StringComparison.Ordinal); at >= 0; at = body.IndexOf("class=m ", StringComparison.Ordinal))
        {
            body = string.Concat(body.AsSpan(0, at), "id=m" + (count++).ToString(CultureInfo.InvariantCulture) + " ", body.AsSpan(at + 8));
        }

        InteractivePage p = Page("<div id=c style='width:200px;position:relative'>" + body + "</div>");
        double top = p.Layout.GetBoundingClientRect(Ix.Id(p, "c")).Y;
        var got = new string[count];
        for (int i = 0; i < count; i++)
        {
            var r = p.Layout.GetBoundingClientRect(Ix.Id(p, "m" + i.ToString(CultureInfo.InvariantCulture)));
            got[i] = string.Create(CultureInfo.InvariantCulture, $"{Math.Round(r.Y - top, 1)},{Math.Round(r.Height, 1)}");
        }

        Assert.Equal(expected, string.Join(' ', got));
    }

    // A column of 0fr takes no width from the max-content size either.
    [Theory]
    [InlineData("0fr", 0)]
    [InlineData("0fr 1fr", 30)]
    public void AColumnOfNoFractionAddsNothingToTheMaxContentWidth(string columns, double width)
    {
        InteractivePage p = Page("<div id=a style='display:grid;width:max-content;grid-template-columns:" + columns
            + "'><div style='overflow:hidden'><div style='width:100px'></div></div><div style='overflow:hidden'><div style='width:30px'></div></div></div>");
        Assert.Equal(width, p.Layout.GetBoundingClientRect(Ix.Id(p, "a")).Width);
    }

    [Fact]
    public void OpeningAndClosingByATransitionGrowsSteadilyAndEndsAtTheContentOrNothing()
    {
        const string Style = ".g{display:grid;width:200px;grid-template-rows:0fr;transition:grid-template-rows 1s linear}.g.open{grid-template-rows:1fr}";
        const string Body = "<div style='overflow:hidden'><div style='height:100px'></div></div></div><div id=after></div>";
        MutableDocument doc = MutableDocument.Parse("<!DOCTYPE html><html><head><style>body{margin:0}" + Style + "</style></head><body><div class=g id=a>" + Body + "</body></html>");
        MutableNode a = doc.Root.LastChild.LastChild.FirstChild;
        Assert.Equal("a", a.GetAttribute("id"));
        InteractivePage p = InteractivePage.Create(doc, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 800, ViewportHeight = 600 }, new InteractionOptions { AnimationStartTime = 0 });
        p.Advance(0);
        Assert.Equal(0, Height(p, "a"));

        double time = 100;
        foreach (bool open in (bool[])[true, false, true])
        {
            p.Advance(time); // a change starts its transition at the last frame
            a.SetAttribute("class", open ? "g open" : "g");
            double last = open ? 0 : 100;
            var between = 0;
            for (int step = 0; step <= 12; step++)
            {
                p.Advance(time + (step * 100));
                double now = Height(p, "a");
                Assert.True(open ? now >= last : now <= last, $"{now} after {last}");
                Assert.Equal(p.Layout.GetBoundingClientRect(Ix.Id(p, "a")).Bottom, p.Layout.GetBoundingClientRect(Ix.Id(p, "after")).Y);
                between += now is > 0 and < 100 ? 1 : 0;
                last = now;
            }

            Assert.True(between >= 8);
            Assert.Equal(open ? 100 : 0, last);
            InteractivePage fresh = Page("<style>" + Style + "</style><div class='" + (open ? "g open" : "g") + "' id=a>" + Body, 0);
            Assert.Equal(Height(fresh, "a"), last);
            time += 2000;
        }
    }

    private static double Height(InteractivePage p, string id) => p.Layout.GetBoundingClientRect(Ix.Id(p, id)).Height;

    private static InteractivePage Page(string body, double? time = null) => InteractivePage.Create(
        "<!DOCTYPE html><body style='margin:0;font:16px/20px sans-serif'>" + body,
        new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 1280, ViewportHeight = 720, AnimationTime = time });
}
