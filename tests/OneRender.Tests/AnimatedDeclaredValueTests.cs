using OneRender.Interaction;
using OneRender.Style;
using OneRender.Tree;
using RecursiveAI.OneHtml;
using Xunit;

namespace OneRender.Tests;

// An animation gives its values to the descendants that inherit them. One that declares the property keeps its own value, also when that
// value equals the animated element's (CSS Cascade 4 section 7).
public class AnimatedDeclaredValueTests
{
    private const string Blue = "rgb(0, 0, 255)", Red = "rgb(255, 0, 0)", Green = "rgb(0, 128, 0)";

    private const string Own = "visibility:hidden;color:rgb(0,0,255)";

    private const string Rules =
        "@keyframes show{to{visibility:visible;color:rgb(255,0,0)}}.pop{visibility:hidden;color:rgb(0,0,255)}" +
        ".same,.ps::before,.ps::after,li.ps::marker{" + Own + "}" +
        ".now{visibility:visible;color:rgb(255,0,0)}.other{color:green}.inh,.pi::before{visibility:inherit;color:inherit}" +
        ".unset{visibility:unset;color:unset}.revert{visibility:revert;color:revert}.cc{color:currentColor}" +
        ".ps::before,.pi::before,.pn::before{content:'b'}.ps::after{content:'a'}.late{" + Own + "}";

    private const string Body =
        "<div class=pop id=d><div class=same id=same><span id=under>t</span></div><div class=now id=now>t</div><div class=other id=other>t</div>" +
        "<div class=inh id=inh><span id=deep>t</span></div><div class=unset id=unset>t</div><div class=revert id=revert>t</div>" +
        "<div class=cc id=cc>t</div><div class=ps id=ps></div><div class=pi id=pi></div><div class=pn id=pn></div><ul><li class=ps id=li>x</li></ul>" +
        "<div><div class=same id=grand>t</div></div><div id=late>t</div></div>";

    private static void Check(InteractivePage p, string id, string visibility, string color, PseudoElementTarget pseudo = PseudoElementTarget.None)
    {
        Node n = Ix.Id(p, id);
        Assert.Equal(
            $"{id} {pseudo}: {visibility} {color}",
            $"{id} {pseudo}: {p.GetResolvedValue(n, "visibility", pseudo)} {p.GetResolvedValue(n, "color", pseudo)}");
    }

    private static void CheckAll(InteractivePage p, string visibility, string color)
    {
        foreach (string id in new[] { "d", "inh", "deep", "unset", "revert", "cc", "late" })
        {
            Check(p, id, visibility, color);
        }

        Check(p, "pi", visibility, color, PseudoElementTarget.Before);
        Check(p, "pn", visibility, color, PseudoElementTarget.Before);
        Check(p, "same", "hidden", Blue);
        Check(p, "under", "hidden", Blue);
        Check(p, "grand", "hidden", Blue);
        Check(p, "now", "visible", Red);
        Check(p, "other", visibility, Green);
        Check(p, "ps", "hidden", Blue, PseudoElementTarget.Before);
        Check(p, "ps", "hidden", Blue, PseudoElementTarget.After);
    }

    private static void CheckMarker(InteractivePage p)
    {
        StyledTree tree = p.Page.Styled;
        int found = 0;
        for (int i = 0; i < tree.Count; i++)
        {
            if (tree.KindOf(i) == (byte)StyledNodeKind.Marker)
            {
                found++;
                ComputedValues v = tree.Styles[tree.StyleOf(i)];
                Assert.Equal((VisibilityKind.Hidden, 0f, 1f), (v.Visibility, v.Color.R, v.Color.B));
            }
        }

        Assert.Equal(1, found);
    }

    [Theory]
    [InlineData("animation")]
    [InlineData("transition")]
    [InlineData("script")]
    public void ADeclaredValueStaysUnderAnAnimatedAncestor(string how)
    {
        string extra = how == "animation" ? ".pop{animation:show 1s linear .2s forwards}"
            : how == "transition" ? ".pop{transition:visibility 1s linear,color 1s linear}.pop.go{visibility:visible;color:rgb(255,0,0)}" : "";
        InteractivePage p = Ix.Page("<style>" + Rules + extra + "</style>" + Body);
        p.Advance(0);
        if (how == "transition")
        {
            p.SetAttribute(Ix.Id(p, "d"), "class", "pop go");
        }
        else if (how == "script")
        {
            p.Animate(Ix.Id(p, "d"), [new AnimationKeyframe().Set("visibility", "visible").Set("color", "red")], new AnimationTiming { Duration = 1000, Fill = AnimationFill.Forwards });
        }

        p.Advance(100);
        p.Advance(3000);
        CheckAll(p, "visible", Red);
        CheckMarker(p);

        // A restyle while the value is held: a declaration that equals what the element had inherited, then none again.
        p.SetAttribute(Ix.Id(p, "late"), "class", "late");
        p.Advance(3100);
        Check(p, "late", "hidden", Blue);
        p.SetAttribute(Ix.Id(p, "late"), "class", "");
        p.Advance(3200);
        CheckAll(p, "visible", Red);
    }

    // a hidden overlay over the whole window, on an element an animation shows.
    [Theory]
    [InlineData("::before")]
    [InlineData("::after")]
    public void AHiddenOverlayDoesNotTakeThePointer(string pseudo)
    {
        InteractivePage p = Ix.Page(
            "<button id=b style='display:block;width:200px;height:50px'>b</button><style>#x{display:block;position:fixed;right:0;bottom:0;width:100px;height:100px;" +
            "visibility:hidden;animation:f 1s ease-out .2s forwards}#x" + pseudo + "{content:'';position:fixed;inset:0;z-index:50;visibility:hidden;opacity:0}" +
            "@keyframes f{100%{visibility:visible}}</style><x-p id=x><div>popup</div></x-p>");
        p.Advance(0);
        p.Advance(600);
        p.Advance(2000);
        Assert.Equal("b", Ix.At(p, 20, 20));
        Assert.Equal("hidden", p.GetResolvedValue(Ix.Id(p, "x"), "visibility", pseudo == "::before" ? PseudoElementTarget.Before : PseudoElementTarget.After));
        Assert.Equal("visible", p.GetResolvedValue(Ix.Id(p, "x"), "visibility"));
    }

    [Theory]
    [InlineData("", 1f, 0f)]
    [InlineData("#d::backdrop{color:rgb(0,0,255)}", 0f, 1f)]
    public void ABackdropKeepsWhatItDeclares(string rule, float red, float blue)
    {
        InteractivePage p = Ix.Page(
            "<style>@keyframes show{to{color:rgb(255,0,0)}}#w{color:rgb(0,0,255);animation:show 1s linear forwards}#d::backdrop{background:black}" + rule +
            "#d{color:inherit}</style><div id=w><dialog id=d>x</dialog></div>");
        p.ShowModal(Ix.Id(p, "d"));
        p.Advance(0);
        p.Advance(3000);
        StyledTree tree = p.Page.Styled;
        int found = 0;
        for (int i = 0; i < tree.Count; i++)
        {
            if (tree.KindOf(i) == (byte)StyledNodeKind.Element && tree.SourceIndexOf(i) < 0)
            {
                found++;
                ColorValue color = tree.Styles[tree.StyleOf(i)].Color;
                Assert.Equal((red, blue), (color.R, color.B));
            }
        }

        Assert.Equal(1, found);
    }

    [Fact]
    public void AFontSizeInEmFollowsAndAnEqualLengthStays()
    {
        InteractivePage p = Ix.Page(
            "<style>@keyframes grow{to{font-size:30px}}#d{font-size:10px;animation:grow 1s linear forwards}#px{font-size:10px}#em{font-size:1em}#pc{font-size:100%}</style>" +
            "<div id=d><div id=px>t</div><div id=em>t</div><div id=pc>t</div></div>");
        p.Advance(0);
        p.Advance(3000);
        Assert.Equal("10px", p.GetResolvedValue(Ix.Id(p, "px"), "font-size"));
        Assert.Equal("30px", p.GetResolvedValue(Ix.Id(p, "em"), "font-size"));
        Assert.Equal("30px", p.GetResolvedValue(Ix.Id(p, "pc"), "font-size"));
    }
}
