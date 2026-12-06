using OneRender.Interaction;
using Xunit;

namespace OneRender.Tests;

/// <summary>margin-trim (CSS Box 4 §3.3) in block, flex and grid containers, and will-change naming properties that make containing blocks.</summary>
public class MarginTrimTests
{
    private static double Top(string body, string css, string id)
    {
        InteractivePage p = Ix.Page(body, 400, 400, "body{margin:0}" + css);
        return p.Layout.GetBoundingClientRect(Ix.Id(p, id)).Y;
    }

    private static string Computed(string css)
    {
        InteractivePage p = Ix.Page("<div id=t></div>", 400, 400, "#t{" + css + "}");
        return p.GetResolvedValue(Ix.Id(p, "t"), "margin-trim")!;
    }

    [Theory]
    [InlineData("block-start block-end", "block")]
    [InlineData("block-end block-start", "block")]
    [InlineData("block-end", "block-end")]
    [InlineData("none", "none")]
    [InlineData("block block", "none")]
    [InlineData("block-start block-start", "none")]
    [InlineData("none block", "none")]
    public void TheKeywordsParseAndSerializeShortest(string written, string expected)
    {
        Assert.Equal(expected, Computed("margin-trim:" + written));
    }

    [Fact]
    public void ABlockContainerDiscardsTheMarginOfItsFirstAndLastChildAndWhatCollapsesWithIt()
    {
        const string Css = "#c{margin-trim:block}#a{margin-top:30px;margin-bottom:40px;height:10px}#n{margin-top:20px;height:10px}#after{height:5px}";
        const string Body = "<div id=c><div id=a></div><div id=n></div></div><div id=after></div>";
        Assert.Equal(0, Top(Body, Css, "a"));
        // The first child's bottom margin and the second child's top margin collapse and stay (20px beside 40px: 40px).
        Assert.Equal(50, Top(Body, Css, "n"));
        // The last child's bottom margin is gone, so the next block follows the container directly.
        Assert.Equal(60, Top(Body, Css, "after"));
    }

    [Fact]
    public void AnEmptyBoxAtTheEndTakesItsMarginsWithIt()
    {
        const string Css = "#c{margin-trim:block-end;margin-bottom:10px}#a{height:50px;margin-bottom:40px}#e{margin-bottom:100px}#after{height:5px}";
        const string Body = "<div id=c><div id=a></div><div id=e></div></div><div id=after></div>";
        Assert.Equal(60, Top(Body, Css, "after"));
    }

    [Fact]
    public void AFlexContainerDropsTheMarginsOfItemsAtItsEdges()
    {
        const string Css = "#f{display:flex;margin-trim:inline-start block-start}.i{width:20px;height:20px;margin:10px}";
        const string Body = "<div id=f><div class=i id=a></div><div class=i id=b></div></div>";
        InteractivePage p = Ix.Page(Body, 400, 400, "body{margin:0}" + Css);
        Assert.Equal(0, p.Layout.GetBoundingClientRect(Ix.Id(p, "a")).X);
        Assert.Equal(0, p.Layout.GetBoundingClientRect(Ix.Id(p, "a")).Y);
        // Between the items both margins stay; the second item is not at the container's start edge.
        Assert.Equal(40, p.Layout.GetBoundingClientRect(Ix.Id(p, "b")).X);
    }

    [Fact]
    public void WillChangePositionMakesAContainingBlockForAbsoluteButNotFixedBoxes()
    {
        const string Css = "#w{will-change:position;margin:50px 0 0 50px;height:100px}#abs{position:absolute;top:0;left:0}#fix{position:fixed;top:0;left:0}";
        const string Body = "<div id=w><div id=abs></div><div id=fix></div></div>";
        InteractivePage p = Ix.Page(Body, 400, 400, "body{margin:0}" + Css);
        Assert.Equal(50, p.Layout.GetBoundingClientRect(Ix.Id(p, "abs")).Y);
        Assert.Equal(0, p.Layout.GetBoundingClientRect(Ix.Id(p, "fix")).Y);
    }
}
