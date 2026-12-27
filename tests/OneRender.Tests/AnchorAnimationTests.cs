using OneRender.Image;
using OneRender.Interaction;
using OneRender.Tree;
using RecursiveAI.OneHtml;
using Xunit;

namespace OneRender.Tests;

/// <summary>Animations and transitions of lengths written with <c>anchor()</c> and <c>anchor-size()</c> (CSS Anchor Positioning 1).</summary>
public class AnchorAnimationTests
{
    private const string Setup = "#cb{position:relative;width:400px;height:400px}#a1{anchor-name:--a1;width:100px;height:100px}" +
        "#a2{anchor-name:--a2;width:100px;height:100px}#kid{position:absolute;width:50px;height:50px}";

    private static InteractivePage Page(string css)
    {
        string html = Ix.Head.Replace("</style>", Setup + css + "</style>", StringComparison.Ordinal) +
            "<div id=cb><div id=a1></div><div id=a2></div><div id=kid></div></div></body></html>";
        return InteractivePage.Create(html, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 800, ViewportHeight = 600, AnimationTime = 0 });
    }

    [Fact]
    public void AnAnimationBetweenTwoAnchorFunctionsIsInterpolatedAfterLayout()
    {
        InteractivePage p = Page("#kid{animation:m 100s steps(2,start)}@keyframes m{from{top:anchor(--a1 top)}to{top:anchor(--a2 bottom)}}");
        p.Advance(0);
        Assert.Equal("100px", p.GetResolvedValue(Ix.Id(p, "kid"), "top"));
    }

    [Fact]
    public void ATransitionFromOneAnchorToAnotherRunsBetweenThem()
    {
        InteractivePage p = Page("#kid{top:anchor(--a1 top);width:anchor-size(--a1 width);transition:all 10s -5s linear}" +
            "#a1:hover ~ #kid{top:anchor(--a2 bottom);width:10px}");
        p.Advance(0);
        Assert.Equal("0px", p.GetResolvedValue(Ix.Id(p, "kid"), "top"));
        p.HandlePointer(Ix.Move(80, 90, 100));
        p.Advance(100);
        Assert.Equal("100px", p.GetResolvedValue(Ix.Id(p, "kid"), "top"));
        Assert.Equal("100px", p.GetResolvedValue(Ix.Id(p, "kid"), "top"));
        Assert.Equal("55px", p.GetResolvedValue(Ix.Id(p, "kid"), "width"));
    }
}
