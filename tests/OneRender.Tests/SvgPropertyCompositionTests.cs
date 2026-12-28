using OneRender.Image;
using OneRender.Interaction;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// The geometry properties of SVG (SVG 2 section 7) animate on any element, and compose with <c>add</c> and <c>accumulate</c>
/// (Web Animations 1 section 5.4.4).
/// </summary>
public class SvgPropertyCompositionTests
{
    private static InteractivePage Page(string css, string body)
    {
        string html = Ix.Head.Replace("</style>", css + "</style>", StringComparison.Ordinal) + body + "</body></html>";
        return InteractivePage.Create(html, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 300, AnimationTime = 0 });
    }

    [Theory]
    [InlineData("<div id=a></div>")]
    [InlineData("<svg><circle id=a></circle></svg>")]
    public void ACssAnimationAddsToTheElementsOwnValue(string body)
    {
        InteractivePage p = Page("@keyframes k{from{cx:100px}to{cx:200px}} #a{cx:50px;animation:k 1s linear both;animation-composition:add}", body);
        p.Advance(0);
        p.Advance(500);
        Assert.Equal("200px", p.GetAnimatedValue(Ix.Id(p, "a"), "cx"));
    }

    [Fact]
    public void AScriptAnimationAddsOnOneEndAndReplacesOnTheOther()
    {
        InteractivePage p = Page("#a{r:50px}", "<div id=a></div>");
        PageAnimation a = p.Animate(Ix.Id(p, "a"),
            [new AnimationKeyframe { Composite = AnimationComposite.Add }.Set("r", "100px"), new AnimationKeyframe { Composite = AnimationComposite.Replace }.Set("r", "200px")],
            new AnimationTiming { Duration = 1000, Fill = AnimationFill.Both });
        p.Advance(10);
        a.Pause();
        a.CurrentTime = 500;
        Assert.Equal("175px", p.GetAnimatedValue(Ix.Id(p, "a"), "r"));
    }
}
