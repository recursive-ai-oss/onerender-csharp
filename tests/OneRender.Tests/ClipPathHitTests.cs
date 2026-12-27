using OneRender.Image;
using OneRender.Interaction;
using RecursiveAI.OneHtml;
using Xunit;

namespace OneRender.Tests;

/// <summary>A clip path takes what it cuts off out of hit testing (CSS Masking 1 §3).</summary>
public class ClipPathHitTests
{
    private static InteractivePage Page(string css, string body)
    {
        string html = Ix.Head.Replace("</style>", "body{margin:0}" + css + "</style>", StringComparison.Ordinal) + body + "</body></html>";
        InteractivePage p = InteractivePage.Create(html, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 800, ViewportHeight = 600, AnimationTime = 0 });
        p.Advance(0);
        return p;
    }

    private static bool Hits(InteractivePage p, string id, double x, double y) => p.ElementFromPoint(x, y) == Ix.Id(p, id);

    [Theory]
    [InlineData("path('M0 0 L100 0 L0 100 Z')", 20, 20, 90, 90)]
    [InlineData("shape(from 0px 0px, curve to 0px 100px with 100px 50px)", 40, 50, 90, 50)]
    [InlineData("inset(0px round 50px)", 50, 50, 3, 3)]
    public void ShapesAreTestedByTheirOutline(string clip, int inX, int inY, int outX, int outY)
    {
        InteractivePage p = Page("#a{width:100px;height:100px;clip-path:" + clip + "}", "<div id=a></div>");
        Assert.True(Hits(p, "a", inX, inY));
        Assert.False(Hits(p, "a", outX, outY));
    }

    [Theory]
    [InlineData("<clipPath id=c><circle cx='50' cy='50' r='50'/></clipPath>", 50, 50, 3, 3)]
    [InlineData("<clipPath id=c clipPathUnits='objectBoundingBox' transform='translate(50, 0)'><rect width='0.5' height='1'/></clipPath>", 75, 50, 25, 50)]
    [InlineData("<clipPath id=n clipPathUnits='objectBoundingBox'><circle cx='0.25' cy='0.25' r='0.25'/></clipPath><clipPath id=c clipPathUnits='objectBoundingBox' clip-path='url(#n)'><rect width='0.5' height='0.5'/></clipPath>", 25, 25, 3, 3)]
    public void ReferencedClipPathsAreTested(string defs, int inX, int inY, int outX, int outY)
    {
        InteractivePage p = Page("#a{width:100px;height:100px;clip-path:url(#c)}svg{position:absolute;top:300px}", "<div id=a></div><svg width=0 height=0>" + defs + "</svg>");
        Assert.True(Hits(p, "a", inX, inY));
        Assert.False(Hits(p, "a", outX, outY));

        // Again from the scene that was kept.
        Assert.True(Hits(p, "a", inX, inY));
    }

    [Fact]
    public void SvgShapesAreTestedInTheirGeometryBox()
    {
        InteractivePage p = Page(
            "rect{width:100px;height:100px;stroke-width:50px;stroke:blue;fill:red}",
            "<svg width=600 height=400><rect id=a x=50 y=50 style='clip-path:inset(0px) fill-box'/><rect id=b x=250 y=50 style='clip-path:inset(10px) stroke-box'/></svg>");
        Assert.True(Hits(p, "a", 51, 51));
        Assert.False(Hits(p, "a", 49, 51));
        Assert.True(Hits(p, "b", 236, 36));
        Assert.False(Hits(p, "b", 234, 36));
    }

    [Fact]
    public void AGroupsStrokeBoxFollowsItsChildrensTransforms()
    {
        InteractivePage p = Page(string.Empty, "<svg width=200 height=200><g clip-path='circle(50%) stroke-box'><rect id=a x=0 y=60 width=80 height=80 fill=blue stroke=blue stroke-width=20 transform='translate(60,0)'/></g></svg>");
        Assert.True(Hits(p, "a", 100, 100));
        Assert.False(Hits(p, "a", 55, 55));
    }
}
