using OneRender.Image;
using OneRender.Interaction;
using OneRender.Tree;
using RecursiveAI.OneHtml;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// Transitions of custom properties: a registered property interpolates by its syntax (CSS Properties and Values API 1 §5.2), any other
/// value pair changes discretely and only with <c>transition-behavior: allow-discrete</c> (CSS Transitions 2 §3).
/// </summary>
public class CustomPropertyTransitionTests
{
    private static InteractivePage Page(string css)
    {
        string html = Ix.Head.Replace("</style>", css + "</style>", StringComparison.Ordinal) + "<div id=a></div><div id=kid></div></body></html>";
        return InteractivePage.Create(html, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 300, AnimationTime = 0 });
    }

    // The new value and a half-elapsed transition arrive in one change (negative delay), so the value at the change is the 50% value.
    private static string AtHalf(string syntax, string from, string to, string extra = "", bool register = true)
    {
        string reg = register ? "@property --p{syntax:'" + syntax + "';inherits:false;initial-value:" + from + "}" : string.Empty;
        InteractivePage p = Page(reg + "#a{width:50px;height:50px;--p:" + from + "}#a:hover{--p:" + to + ";transition:--p 1s -500ms linear" + extra + "}");
        p.Advance(0);
        p.HandlePointer(Ix.Move(10, 10, 100));
        p.Advance(100);
        return p.GetResolvedValue(Ix.Id(p, "a"), "--p")!;
    }

    [Theory]
    [InlineData("<angle>", "100deg", "200deg", "150deg")]
    [InlineData("<length>", "100px", "200px", "150px")]
    [InlineData("<number>", "100", "200", "150")]
    [InlineData("<integer>", "100", "200", "150")]
    [InlineData("<percentage>", "100%", "200%", "150%")]
    [InlineData("<time>", "100s", "200s", "150s")]
    [InlineData("<resolution>", "100dppx", "200dppx", "150dppx")]
    [InlineData("<color>", "rgb(100, 100, 100)", "rgb(200, 200, 200)", "rgb(150, 150, 150)")]
    [InlineData("<length-percentage>", "100px", "100%", "calc(50% + 50px)")]
    [InlineData("<transform-function>", "translateX(100px)", "translateX(200px)", "translateX(150px)")]
    [InlineData("<transform-list>", "translateX(100px) scale(2)", "translateX(200px) scale(4)", "translateX(150px) scale(3)")]
    [InlineData("<length>+", "100px 10px", "200px 30px", "150px 20px")]
    [InlineData("<length>#", "100px, 10px", "200px, 30px", "150px, 20px")]
    public void ARegisteredPropertyInterpolatesBySyntax(string syntax, string from, string to, string expected) =>
        Assert.Equal(expected, AtHalf(syntax, from, to));

    [Fact]
    public void AMatchingAlternativeInterpolatesAndATypeChangeIsDiscrete()
    {
        Assert.Equal("150px", AtHalf("<length> | <percentage>", "100px", "200px"));
        // Different alternatives do not interpolate: without allow-discrete nothing transitions, with it the end value shows from 50%.
        Assert.Equal("200%", AtHalf("<length> | <percentage>", "100px", "200%"));
        Assert.Equal("200%", AtHalf("<length> | <percentage>", "100px", "200%", ";transition-behavior:allow-discrete"));
    }

    [Fact]
    public void ADiscreteTypeSwitchesAtHalfOnlyWithAllowDiscrete()
    {
        Assert.Equal("b", AtHalf("<custom-ident>", "a", "b", ";transition-behavior:allow-discrete"));
        InteractivePage p = Page("@property --p{syntax:'<custom-ident>';inherits:false;initial-value:a}#a{width:50px;height:50px;--p:a}#a:hover{--p:b;transition:--p 1s linear}");
        p.Advance(0);
        p.HandlePointer(Ix.Move(10, 10, 100));
        p.Advance(100);
        p.Advance(800);
        Assert.Equal("b", p.GetResolvedValue(Ix.Id(p, "a"), "--p"));
    }

    [Fact]
    public void ALengthTransitionRunsOverTimeAndEndsOnTheNewValue()
    {
        InteractivePage p = Page("@property --p{syntax:'<length>';inherits:false;initial-value:0px}#a{width:50px;height:50px;--p:0px}#a:hover{--p:100px}#a{transition:--p 1s linear}");
        p.Advance(0);
        p.HandlePointer(Ix.Move(10, 10, 100));
        p.Advance(100);
        p.Advance(350);
        Assert.Equal("25px", p.GetResolvedValue(Ix.Id(p, "a"), "--p"));
        p.Advance(850);
        Assert.Equal("75px", p.GetResolvedValue(Ix.Id(p, "a"), "--p"));
        p.Advance(1200);
        Assert.Equal("100px", p.GetResolvedValue(Ix.Id(p, "a"), "--p"));
    }

    [Fact]
    public void AnInheritingRegisteredPropertyIsSeenByDescendants()
    {
        InteractivePage p = Page("@property --p{syntax:'<length>';inherits:true;initial-value:0px}#a{width:50px;height:50px;--p:0px;transition:--p 1s linear}#a:hover{--p:100px}");
        p.Advance(0);
        p.HandlePointer(Ix.Move(10, 10, 100));
        p.Advance(100);
        p.Advance(600);
        Assert.Equal("50px", p.GetResolvedValue(Ix.Id(p, "a"), "--p"));
        Assert.Equal("50px", p.GetAnimatedValue(Ix.Id(p, "a"), "--p"));
        Assert.Null(p.GetAnimatedValue(Ix.Id(p, "kid"), "opacity"));
    }

    [Fact]
    public void AnUnregisteredPropertySwitchesAtHalfWithAllowDiscrete()
    {
        Assert.Equal("200px", AtHalf("*", "100px", "200px", ";transition-behavior:allow-discrete", register: false));
    }

    [Fact]
    public void ReversingATransitionPartWayShortensIt()
    {
        InteractivePage p = Page("@property --p{syntax:'<length>';inherits:false;initial-value:0px}#a{width:50px;height:50px;--p:0px;transition:--p 1s linear}#a:hover{--p:100px}");
        p.Advance(0);
        p.HandlePointer(Ix.Move(10, 10, 100));
        p.Advance(100);
        p.Advance(600);
        p.HandlePointer(Ix.Move(300, 250, 600));
        p.Advance(600);
        Assert.Equal("50px", p.GetResolvedValue(Ix.Id(p, "a"), "--p"));
        p.Advance(800);
        Assert.Equal("30px", p.GetResolvedValue(Ix.Id(p, "a"), "--p"));
    }

    [Fact]
    public void ATransitionOfACustomPropertyFiresTheTransitionEvents()
    {
        InteractivePage p = Page("@property --p{syntax:'<length>';inherits:false;initial-value:0px}#a{width:50px;height:50px;--p:0px;transition:--p 1s linear}#a:hover{--p:100px}");
        var log = new List<string>();
        Node a = Ix.Id(p, "a");
        foreach (string t in new[] { "transitionrun", "transitionstart", "transitionend" })
        {
            p.Events.AddEventListener(EventTarget.Of(a), t, e => log.Add(e.Type + ":" + ((TransitionEvent)e).PropertyName));
        }

        p.Advance(0);
        p.HandlePointer(Ix.Move(10, 10, 100));
        p.Advance(100);
        p.Advance(1200);
        Assert.Equal(["transitionrun:--p", "transitionstart:--p", "transitionend:--p"], log);
    }

    private static InteractivePage Animated(string syntax, string keyframes, string rule, string initial = "0px")
    {
        InteractivePage p = Page("@property --p{syntax:'" + syntax + "';inherits:false;initial-value:" + initial + "}@keyframes k{" + keyframes + "}#a{width:50px;height:50px;" + rule + "}");
        p.Advance(0);
        return p;
    }

    [Fact]
    public void AKeyframeAnimationInterpolatesARegisteredProperty()
    {
        InteractivePage p = Animated("<length>", "from{--p:100px}to{--p:200px}", "animation:k 1s linear both");
        p.Advance(500);
        Assert.Equal("150px", p.GetResolvedValue(Ix.Id(p, "a"), "--p"));
        p.Advance(1500);
        Assert.Equal("200px", p.GetResolvedValue(Ix.Id(p, "a"), "--p"));
    }

    [Fact]
    public void AMissingKeyframeEndUsesTheElementsOwnValueAndAnEndedAnimationWithoutFillLetsGo()
    {
        InteractivePage p = Animated("<length>", "to{--p:100px}", "--p:0px;animation:k 1s linear");
        p.Advance(500);
        Assert.Equal("50px", p.GetResolvedValue(Ix.Id(p, "a"), "--p"));
        p.Advance(1500);
        Assert.Equal("0px", p.GetResolvedValue(Ix.Id(p, "a"), "--p"));
    }

    [Fact]
    public void AKeyframeValueWithAttrReadsTheElementsAttribute()
    {
        string html = Ix.Head.Replace("</style>", "@property --n{syntax:'<number>';inherits:false;initial-value:0}@keyframes k{from,to{--n:attr(data-n type(<number>))}}#a{animation:k 1s linear both}</style>", StringComparison.Ordinal) + "<div id=a data-n=42></div></body></html>";
        InteractivePage p = InteractivePage.Create(html, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 300, AnimationTime = 0 });
        p.Advance(500);
        Assert.Equal("42", p.GetResolvedValue(Ix.Id(p, "a"), "--n"));
    }

    [Fact]
    public void ADiscreteKeyframeAnimationSwapsAtHalfAndFiresItsEvents()
    {
        InteractivePage p = Page("@property --p{syntax:'<custom-ident>';inherits:false;initial-value:a}@keyframes k{from{--p:a}to{--p:b}}#a{width:50px;height:50px;animation:k 1s linear both}");
        var log = new List<string>();
        Node a = Ix.Id(p, "a");
        foreach (string t in new[] { "animationstart", "animationend" })
        {
            p.Events.AddEventListener(EventTarget.Of(a), t, e => log.Add(e.Type + ":" + ((AnimationEvent)e).AnimationName));
        }

        p.Advance(0);
        p.Advance(400);
        Assert.Equal("a", p.GetResolvedValue(a, "--p"));
        p.Advance(600);
        Assert.Equal("b", p.GetResolvedValue(a, "--p"));
        p.Advance(1200);
        Assert.Equal(["animationstart:k", "animationend:k"], log);
    }

    [Fact]
    public void AGeneratedBoxHasItsOwnCustomPropertiesToTransition()
    {
        InteractivePage p = Page("@property --p{syntax:'<length>';inherits:false;initial-value:0px}#a{width:50px;height:50px}#a::before{content:'x';--p:0px;transition:--p 1s linear}#a:hover::before{--p:100px}");
        p.Advance(0);
        p.HandlePointer(Ix.Move(10, 10, 100));
        p.Advance(100);
        p.Advance(600);
        Assert.Equal("50px", p.GetResolvedValue(Ix.Id(p, "a"), "--p", PseudoElementTarget.Before));
        Assert.Equal("0px", p.GetResolvedValue(Ix.Id(p, "a"), "--p"));
    }

    [Fact]
    public void BorderWidthTransitionsWhenTheBorderStyleChangesFromNone()
    {
        // The style change makes the used width 0 before the change, but the computed width of 30px is what the transition starts from.
        InteractivePage p = Page("#a{width:50px;height:50px;border-style:none;border-width:30px;transition:border-width 3s linear}#a:hover{border-style:solid;border-width:0}");
        p.Advance(0);
        p.HandlePointer(Ix.Move(10, 10, 100));
        p.Advance(100);
        p.Advance(1100);
        Assert.Equal("20px", p.GetResolvedValue(Ix.Id(p, "a"), "border-top-width"));
    }

    [Fact]
    public void AStandardPropertyThatReadsATransitioningRegisteredPropertyFollowsIt()
    {
        // CSS Properties and Values API 1 §3.3: width: var(--w) shows the interpolated value of --w, not the end value.
        InteractivePage p = Page("@property --w{syntax:'<length>';inherits:false;initial-value:100px}#a{height:50px;--w:100px;width:var(--w)}#a:hover{--w:200px;transition:--w 1s -500ms linear}");
        p.Advance(0);
        Assert.Equal("100px", p.GetResolvedValue(Ix.Id(p, "a"), "width"));
        p.HandlePointer(Ix.Move(10, 10, 100));
        p.Advance(100);
        Assert.Equal("150px", p.GetResolvedValue(Ix.Id(p, "a"), "width"));
        p.Advance(1200);
        Assert.Equal("200px", p.GetResolvedValue(Ix.Id(p, "a"), "width"));
    }
}
