using OneRender.Image;
using OneRender.Interaction;
using Xunit;

namespace OneRender.Tests;

/// <summary>Values only layout knows, anchor functions and position options, as computed values (CSS Anchor Positioning 1).</summary>
public class AnchorInterleavingTests
{
    private static InteractivePage Page(string css)
    {
        string html = Ix.Head.Replace("</style>", "#cb{position:relative;width:400px;height:300px}#a{position:absolute;anchor-name:--a;" +
            "left:40px;top:20px;width:100px;height:40px}#kid{position:absolute;position-anchor:--a;width:50px;height:20px}" + css + "</style>",
            StringComparison.Ordinal) + "<div id=cb><div id=a></div><div id=kid></div></div></body></html>";
        return InteractivePage.Create(html, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 800, ViewportHeight = 600, AnimationTime = 0 });
    }

    private static void Set(InteractivePage p, string id, string style) => p.SetAttribute(p.Page.Document.GetElementById(id), "style", style);

    private static string Value(InteractivePage p, string property) => p.GetResolvedValue(Ix.Id(p, "kid"), property)!;

    [Fact]
    public void AnAnchorThatMovesStartsATransitionOfWhatFollowsIt()
    {
        InteractivePage p = Page("#kid{left:anchor(right);width:anchor-size(width);transition:all 1000s steps(2,start)}");
        p.Advance(0);
        Assert.Equal("140px", Value(p, "left"));
        Set(p, "a", "left:60px;width:120px");
        p.Advance(1);
        Assert.Equal("160px", Value(p, "left"));
        Assert.Equal("110px", Value(p, "width"));
    }

    [Fact]
    public void ApplyingAndDroppingAPositionOptionStartsTransitions()
    {
        InteractivePage p = Page("#kid{left:380px}.f{position-try-fallbacks:--near}.t{transition:left 1000s steps(2,start)}@position-try --near{left:200px}");
        p.Advance(0);
        p.SetAttribute(p.Page.Document.GetElementById("kid"), "class", "f t");
        p.Advance(1);
        Assert.Equal("290px", Value(p, "left"));

        p = Page("#kid{left:380px}.f{position-try-fallbacks:--near}.t{transition:left 1000s steps(2,start)}@position-try --near{left:200px}");
        p.SetAttribute(p.Page.Document.GetElementById("kid"), "class", "f");
        p.Advance(0);
        Assert.Equal("200px", Value(p, "left"));
        p.SetAttribute(p.Page.Document.GetElementById("kid"), "class", "t");
        p.Advance(1);
        Assert.Equal("290px", Value(p, "left"));
    }

    [Fact]
    public void APercentageSideRunsFromTheStartOfTheAnchorInEitherInset()
    {
        InteractivePage p = Page("#kid{right:anchor(0%)}");
        p.Advance(0);
        Assert.Equal("360px", Value(p, "right"));
    }

    [Fact]
    public void AutoInsetsAndMarginsAreZeroUnderAPositionArea()
    {
        InteractivePage p = Page("#kid{position-area:bottom right;margin:auto}");
        p.Advance(0);
        Assert.Equal("0px", Value(p, "left"));
        Assert.Equal("0px", Value(p, "margin-left"));
    }

    [Fact]
    public void APositionOptionReadsTheCustomPropertiesOfItsBox()
    {
        InteractivePage p = Page("#kid{left:999px;--to:anchor(right);position-try-fallbacks:--v;min-width:1px}@position-try --v{left:var(--to);min-width:var(--none,7px)}");
        p.Advance(0);
        Assert.Equal("140px", Value(p, "left"));
        Assert.Equal("7px", Value(p, "min-width"));
    }
}
