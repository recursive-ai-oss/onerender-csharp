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
}
