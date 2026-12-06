using OneRender.Image;
using OneRender.Interaction;
using OneRender.Layout;
using OneRender.TestSupport;
using RecursiveAI.OneHtml;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// A custom property that a CSS animation or transition drives reaches the descendants that inherit it: their <c>var()</c> uses follow
/// the running value, as the element's own do (CSS Variables 1 §2-3, CSS Animations 1 §3, CSS Transitions 1 §2).
/// </summary>
public class InheritedCustomPropertyMotionTests
{
    private const string Registered = "@property --w{syntax:'<length>';inherits:true;initial-value:10px}";

    private static InteractivePage Page(string css, string body)
    {
        string html = Ix.Head.Replace("</style>", css + "</style>", StringComparison.Ordinal) + body + "</body></html>";
        return InteractivePage.Create(html, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 300, AnimationTime = 0 });
    }

    private static double Width(InteractivePage p, string id) => p.Layout.GetBoundingClientRect(Ix.Id(p, id)).Width;

    private const string Tree = "<div id=a><div id=b><div id=c></div></div><div id=d class=own></div></div>";

    private const string Boxes = "div{height:10px}#a,#b,#c,#d{width:var(--w)}.own{--w:7px}";

    [Fact]
    public void ADescendantThatReadsAnAnimatedInheritedPropertyFollowsIt()
    {
        InteractivePage p = Page(Registered + "@keyframes grow{from{--w:100px}to{--w:200px}}#a{animation:grow 1s linear forwards}" + Boxes, Tree);
        p.Advance(0);
        Assert.Equal(100, Width(p, "a"), 3);
        Assert.Equal(100, Width(p, "c"), 3);
        p.Advance(500);
        Assert.Equal(150, Width(p, "a"), 3);
        Assert.Equal(150, Width(p, "b"), 3);
        Assert.Equal(150, Width(p, "c"), 3);

        // A descendant that declares the property itself keeps its own value.
        Assert.Equal(7, Width(p, "d"), 3);
        p.Advance(1000);
        Assert.Equal(200, Width(p, "c"), 3);
        p.Advance(2000);
        Assert.Equal(200, Width(p, "c"), 3);
    }

    [Fact]
    public void ATransitionedInheritedPropertyReachesDescendantsAndTheyReturnWhenItEnds()
    {
        InteractivePage p = Page(Registered + "#a{--w:100px;transition:--w 1s linear}#a:hover{--w:200px}" + Boxes, Tree);
        p.Advance(0);
        p.HandlePointer(Ix.Move(5, 5, 0));
        p.Advance(0);
        p.Advance(250);
        Assert.Equal(125, Width(p, "a"), 3);
        Assert.Equal(125, Width(p, "c"), 3);
        p.Advance(2000);
        Assert.Equal(200, Width(p, "c"), 3);
        p.HandlePointer(Ix.Move(350, 250, 2100));
        p.Advance(2100);
        p.Advance(3200);
        Assert.Equal(100, Width(p, "c"), 3);
    }

    [Fact]
    public void ADescendantsEmFollowsAnAnimatedFontSizeThroughVar()
    {
        string css = "@property --s{syntax:'<length>';inherits:true;initial-value:10px}@keyframes k{from{--s:10px}to{--s:30px}}" +
            "#a{animation:k 1s linear forwards;font-size:var(--s)}#c{width:2em}div{height:10px}";
        InteractivePage p = Page(css, Tree);
        p.Advance(0);
        p.Advance(500);
        Assert.Equal(40, Width(p, "c"), 3);
    }

    [Theory]
    [InlineData(300)]
    [InlineData(700)]
    [InlineData(1000)]
    public void SteppingToATimeEqualsJumpingThere(int target)
    {
        string css = Registered + "@keyframes grow{from{--w:100px}to{--w:200px}}#a{animation:grow 1s linear forwards}" + Boxes;
        InteractivePage stepped = Page(css, Tree);
        stepped.Advance(0);
        for (int t = 100; t <= target; t += 100)
        {
            stepped.Advance(t);
        }

        InteractivePage jumped = Page(css, Tree);
        jumped.Advance(0);
        jumped.Advance(target);
        foreach (string id in new[] { "a", "b", "c", "d" })
        {
            Assert.Equal(Width(jumped, id), Width(stepped, id), 3);
        }
    }

    [Fact]
    public void FramesAfterTheAnimationHasEndedAllocateNothing()
    {
        InteractivePage p = Page(Registered + "@keyframes grow{from{--w:100px}to{--w:200px}}#a{animation:grow 1s linear forwards}" + Boxes, Tree);
        p.Advance(0);
        p.Advance(1500);
        double t = 1500;
        Allocation.AssertZero(() => p.Advance(t += 16), "frames after the end of a custom property animation", warmup: 20, iterations: 100);
        Assert.Equal(200, Width(p, "c"), 3);
    }

    [Fact]
    public void AnAnimationOfOtherPropertiesStillAllocatesNothingOnAPageWithAnInheritedCustomProperty()
    {
        InteractivePage p = Page(Registered + "@keyframes fade{from{opacity:.2}to{opacity:1}}#a{--w:50px;animation:fade 1s linear infinite alternate}" + Boxes, Tree);
        p.Advance(0);
        double t = 0;
        Allocation.AssertZero(() => p.Advance(t += 16), "opacity animation beside custom properties", warmup: 20, iterations: 100);
    }
}
