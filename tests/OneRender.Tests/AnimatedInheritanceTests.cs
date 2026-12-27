using OneRender.Interaction;
using OneRender.Style;
using OneRender.Tree;
using Xunit;

namespace OneRender.Tests;

// An inherited value an animation gives an element is inherited by its descendants' generated boxes too.
public class AnimatedInheritanceTests
{
    [Theory]
    [InlineData("visibility:visible", "<button>x</button>")]
    [InlineData("visibility:visible;color:rgb(255,0,0)", "<span>x</span><ul><li>item</li></ul>")]
    public void GeneratedBoxesFollowAnAnimatedAncestor(string to, string body)
    {
        InteractivePage p = Ix.Page(
            "<style>@keyframes show{to{" + to + "}}.pop{visibility:hidden;color:rgb(0,0,255);animation:show 1s linear .5s forwards}" +
            "button::before,span::before{content:'b'}button::after,span::after{content:'a'}li::marker{content:'m'}</style>" +
            "<div class=pop><div>" + body + "</div></div>");
        p.Advance(0);
        p.Advance(3000);
        StyledTree tree = p.Page.Styled;
        int generated = 0;
        for (int i = 0; i < tree.Count; i++)
        {
            if (tree.KindOf(i) is (byte)StyledNodeKind.Before or (byte)StyledNodeKind.After or (byte)StyledNodeKind.Marker)
            {
                generated++;
                ComputedValues v = tree.Styles[tree.StyleOf(i)];
                Assert.Equal(VisibilityKind.Visible, v.Visibility);
                if (to.Contains("color", StringComparison.Ordinal))
                {
                    Assert.Equal((1f, 0f), (v.Color.R, v.Color.B));
                }
            }
        }

        Assert.True(generated >= 2);
    }

    [Theory]
    [InlineData("animation:show 1s linear .5s forwards")]
    [InlineData("transition:visibility 1s,color 1s")]
    public void AnElementThatSetsOnePropertyStillTakesTheOthers(string how)
    {
        InteractivePage p = Ix.Page(
            "<style>@keyframes show{to{visibility:visible;color:rgb(255,0,0)}}.pop{visibility:hidden;color:rgb(0,0,255);" + how + "}" +
            ".go{visibility:visible;color:rgb(255,0,0)}.own{color:rgb(0,255,0)}.own::before{content:'b'}</style>" +
            "<div class=pop id=d><div class=own><span>inner</span></div></div>");
        p.Advance(0);
        if (how.StartsWith("transition", StringComparison.Ordinal))
        {
            p.SetAttribute(Ix.Id(p, "d"), "class", "pop go");
        }

        p.Advance(100);
        p.Advance(3000);
        StyledTree tree = p.Page.Styled;
        int own = 0;
        for (int i = 0; i < tree.Count; i++)
        {
            ComputedValues v = tree.Styles[tree.StyleOf(i)];
            if (v.Color.G == 1f)
            {
                own++;
                Assert.Equal(VisibilityKind.Visible, v.Visibility);
            }
        }

        // The element, its generated box, the span and the texts.
        Assert.True(own >= 4, own.ToString());
    }
}
