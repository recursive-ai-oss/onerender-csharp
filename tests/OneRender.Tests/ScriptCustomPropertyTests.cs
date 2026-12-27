using OneRender.Image;
using OneRender.Interaction;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// Script animations of custom properties (Web Animations 1 §5.4 with CSS Properties and Values API 1 §5): the keyframes interpolate by
/// the registered syntax, compose with the underlying value, and properties that read them follow.
/// </summary>
public class ScriptCustomPropertyTests
{
    private const string Registrations =
        "@property --n{syntax:'<number>';inherits:false;initial-value:100}" +
        "@property --l{syntax:'<length>';inherits:false;initial-value:100px}" +
        "@property --f{syntax:'<transform-function>';inherits:false;initial-value:translateX(100px)}" +
        "@property --t{syntax:'<transform-list>';inherits:false;initial-value:translateX(100px)}";

    private static InteractivePage Page(string css = "")
    {
        string html = Ix.Head.Replace("</style>", Registrations + css + "</style>", StringComparison.Ordinal) + "<div id=box data-n=42></div></body></html>";
        return InteractivePage.Create(html, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 300, AnimationTime = 0 });
    }

    private static string? At(InteractivePage p, string name, AnimationComposite composite, params string[] keyframes)
    {
        var frames = new AnimationKeyframe[keyframes.Length];
        for (int i = 0; i < frames.Length; i++)
        {
            frames[i] = new AnimationKeyframe { Composite = composite }.Set(name, keyframes[i]);
        }

        PageAnimation a = p.Animate(Ix.Id(p, "box"), frames, new AnimationTiming { Duration = 1000, Fill = AnimationFill.Both });
        a.Pause();
        a.CurrentTime = 500;
        string? value = p.GetAnimatedValue(Ix.Id(p, "box"), name);
        a.Cancel();
        return value;
    }

    [Theory]
    [InlineData("--n", AnimationComposite.Replace, "100", "200", "150")]
    [InlineData("--n", AnimationComposite.Add, "200", "300", "350")]
    [InlineData("--l", AnimationComposite.Replace, "10em", "20em", "240px")]
    [InlineData("--f", AnimationComposite.Add, "translateX(200px)", "translateX(300px)", "translateX(350px)")]
    [InlineData("--t", AnimationComposite.Add, "translateX(200px)", "translateX(300px)", "translateX(100px) translateX(250px)")]
    [InlineData("--t", AnimationComposite.Accumulate, "translateX(200px)", "translateX(300px)", "translateX(350px)")]
    [InlineData("--u", AnimationComposite.Replace, "a", "b", "b")]
    public void ValuesInterpolateAndCompose(string name, AnimationComposite composite, string from, string to, string expected)
    {
        Assert.Equal(expected, At(Page("#box{font-size:16px}"), name, composite, from, to));
    }

    [Theory]
    [InlineData("#box{animation:k 1000s linear paused;animation-composition:add}@keyframes k{from{--n:10}to{--n:10}}", "52")]
    [InlineData("#box{animation:k 1000s linear paused}@keyframes k{from{--n:10;animation-composition:add}to{--n:10;animation-composition:add}}", "52")]
    [InlineData("#box{animation:k 1000s linear paused}@keyframes k{from{--n:10}to{--n:10}}", "10")]
    public void AStyleSheetAnimationComposesAsItsCompositionSays(string css, string expected)
    {
        InteractivePage p = Page("#box{--n:attr(data-n type(<number>))}" + css);
        p.Advance(0);
        Assert.Equal(expected, p.GetResolvedValue(Ix.Id(p, "box"), "--n"));
    }

    [Fact]
    public void ALoneKeyframeStartsAtTheRegisteredInitialValue() => Assert.Equal("150", At(Page(), "--n", AnimationComposite.Replace, "200"));

    [Fact]
    public void APropertyThatReadsTheAnimatedValueFollows()
    {
        InteractivePage p = Page("#box{width:var(--l);height:10px}");
        PageAnimation a = p.Animate(Ix.Id(p, "box"),
            [new AnimationKeyframe().Set("--l", "100px"), new AnimationKeyframe().Set("--l", "200px")],
            new AnimationTiming { Duration = 1000, Fill = AnimationFill.Both });
        a.Pause();
        a.CurrentTime = 250;
        Assert.Equal("125px", p.GetResolvedValue(Ix.Id(p, "box"), "width"));
        a.Cancel();
        Assert.Equal("100px", p.GetResolvedValue(Ix.Id(p, "box"), "width"));
    }
}
