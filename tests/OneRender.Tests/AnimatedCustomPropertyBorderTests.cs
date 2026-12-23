using OneRender.Interaction;
using RecursiveAI.OneHtml.Mutation;
using Xunit;
using static OneRender.Tests.StructuralEditEqualityTests;

namespace OneRender.Tests;

/// <summary>
/// CSS Backgrounds 3 section 4.1 and CSS UI 4 section 4.1: a border or outline with the style none has the width 0, also on an element
/// whose style is worked out again while a custom property it reads is animating or transitioning.
/// </summary>
public class AnimatedCustomPropertyBorderTests
{
    private const string Head = "<!doctype html><style>body{margin:0}.use{width:var(--w,40px);height:16px}"
        + "@keyframes size{from{--w:40px}to{--w:80px}}";

    private const string Body = "</style><div id=a class='use move'><div id=b class=use></div></div>";

    [Theory]
    [InlineData(".move{animation:size 1s linear -.5s paused}")]
    [InlineData(".move{animation:size 1s linear}")]
    [InlineData("@property --w{syntax:'<length>';inherits:true;initial-value:40px}.move{transition:--w 1s linear}.wide{--w:80px}")]
    public void NoBorderAppearsBesideAChangingCustomProperty(string rules)
    {
        var md = MutableDocument.Parse(Head + rules + Body);
        InteractivePage p = InteractivePage.Create(md, Options());
        p.Advance(0);
        if (rules.Contains(".wide", StringComparison.Ordinal))
        {
            Find(md, "a").SetAttribute("class", "use move wide");
            p.Flush();
        }

        foreach (double time in new[] { 0.0, 250, 500, 750 })
        {
            p.Advance(time);
            foreach (string id in new[] { "a", "b" })
            {
                var box = p.Layout.GetBoundingClientRect(Ix.Id(p, id));
                Assert.True(box.Height == 16, $"{id} at {time}: {box.Width} x {box.Height}");
            }
        }

        // The property did change on both.
        Assert.InRange(p.Layout.GetBoundingClientRect(Ix.Id(p, "a")).Width, 41, 80);
        Assert.InRange(p.Layout.GetBoundingClientRect(Ix.Id(p, "b")).Width, 41, 80);
    }
}
