using OneImage;
using OneRender.Image;
using OneRender.Interaction;
using OneRender.Layout;
using RecursiveAI.OneHtml;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// Animations and transitions of zoomed elements (CSS Viewport 1 §4): keyframe and transition values are written in the element's own
/// units, so the lengths they animate are scaled by its effective zoom exactly as the same declarations would be.
/// </summary>
public class ZoomAnimationTests
{
    private static InteractivePage Page(string css, string body) =>
        InteractivePage.Create(Ix.Head.Replace("</style>", css + "</style>", StringComparison.Ordinal) + body + "</body></html>",
            new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 300, AnimationTime = 0, Scrollbars = ScrollbarMode.Hidden });

    private static Rect Box(InteractivePage p, string id) => p.Layout.GetBoundingClientRect(Ix.Id(p, id));

    [Fact]
    public void AKeyframeLengthIsScaledByTheZoom()
    {
        InteractivePage p = Page("@keyframes f{from{width:10px}to{width:30px}} #a{zoom:2;height:5px;animation:f 1s linear both}", "<div id=a></div>");
        p.Advance(0);
        p.Advance(500);
        Assert.Equal(40, Box(p, "a").Width, 3);
        Assert.Equal("20px", p.GetResolvedValue(Ix.Id(p, "a"), "width"));
    }

    [Fact]
    public void AKeyframeLengthUnderAnAncestorsZoomIsScaled()
    {
        InteractivePage p = Page("@keyframes f{from{width:10px}to{width:30px}} #z{zoom:3} #a{zoom:2;height:5px;animation:f 1s linear both}", "<div id=z><div id=a></div></div>");
        p.Advance(0);
        p.Advance(500);
        Assert.Equal(120, Box(p, "a").Width, 3);
    }

    [Fact]
    public void AKeyframeTranslationWithAPercentageAndALengthIsScaled()
    {
        // translate(calc(50% + 25px)): the percentage is of the box (100px) and the 25px length is scaled by the zoom of 2.
        InteractivePage p = Page("@keyframes f{from{transform:translate(calc(50% + 25px),0)}to{transform:translate(0,0)}} #a{zoom:2;width:50px;height:50px;animation:f 99999s steps(5) infinite alternate}", "<div id=a></div>");
        p.Advance(0);
        p.Advance(1);
        Assert.Equal(100, Box(p, "a").X, 3);
    }

    [Fact]
    public void AStaticTranslationWithAPercentageAndALengthIsScaled()
    {
        InteractivePage p = Page("#a{zoom:2;width:50px;height:50px;transform:translate(calc(50% + 25px),0)}", "<div id=a></div>");
        Assert.Equal(100, Box(p, "a").X, 3);
    }

    [Fact]
    public void ATransitionBetweenLengthsRunsInScaledUnits()
    {
        InteractivePage p = Page("#a{zoom:2;width:10px;height:5px;transition:width 1s linear}#a:hover{width:30px}", "<div id=a></div>");
        p.HandlePointer(Ix.Move(10, 4, 100));
        p.Advance(100);
        p.Advance(600);
        Assert.Equal(40, Box(p, "a").Width, 3);
    }

    [Fact]
    public void AnAccumulatedKeyframeMatrixOnATranslationWithAPercentageIsScaled()
    {
        // The keyframe is matrix3d(..., 25, 50, 0, 1) and the base is translateX(calc(20px + 10%)): 25 + 20 CSS px and 10% of the 100px box, scaled.
        InteractivePage p = Page(
            "@keyframes f{0%{transform:matrix3d(1,0,0,0,0,1,0,0,0,0,1,0,25,50,0,1)}100%{transform:translateX(calc(30px + 10%))}}" +
            "#a{zoom:2;width:50px;height:50px;transform:translateX(calc(20px + 10%));animation:f 9999s steps(5) infinite alternate;animation-composition:accumulate}#r{width:50px;height:50px}",
            "<div id=r></div><div id=a></div>");
        p.Advance(0);
        p.Advance(1);
        Rect r = Box(p, "r"), a = Box(p, "a");
        Assert.Equal(100, a.X - r.X, 3);
        Assert.Equal(100, a.Y - r.Y - 50, 3);
    }
}
