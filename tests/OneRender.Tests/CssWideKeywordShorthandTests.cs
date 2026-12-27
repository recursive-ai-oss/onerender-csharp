using OneRender.Style;
using OneRender.Tests.Support;
using OneRender.Tree;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// A CSS-wide keyword on a shorthand sets every longhand to it (CSS Cascade 4 §7.3, CSS Values 4 §3), also for the shorthands
/// OneHtml keeps whole because it has no grammar for them.
/// </summary>
public class CssWideKeywordShorthandTests
{
    // The nth element with this tag name (document order).
    private static string Compute(string css, string body, string tag, string property, int nth = 0)
    {
        Pipeline p = Pipeline.FromHtml("<style>" + css + "</style>" + body, userAgentSheet: true);
        for (int i = 0; i < p.Styled.Count; i++)
        {
            var n = new StyledNode(p.Styled, i);
            if (n.Kind == StyledNodeKind.Element && n.TagName == tag && nth-- == 0)
            {
                Assert.True(Properties.TryGet(property, out PropertyId pid));
                return ComputedValueText.Get(pid, in n.Values);
            }
        }

        throw new InvalidOperationException("no <" + tag + ">");
    }

    // The user-agent rule `tr, td, th { vertical-align: inherit }` gives a cell its row's value.
    [Fact]
    public void VerticalAlignInheritReachesTableCells() =>
        Assert.Equal("top", Compute("", "<table><tr style='vertical-align:top'><td>x</td></tr></table>", "td", "vertical-align"));

    // An explicit `initial` is baseline, not the parent's value.
    [Fact]
    public void VerticalAlignInitialIsBaselineBelowAParentThatIsNot()
    {
        const string Body = "<div style='vertical-align:top'><span style='vertical-align:initial'>x</span><b style='vertical-align:inherit'>y</b></div>";
        Assert.Equal("baseline", Compute("", Body, "span", "vertical-align"));
        Assert.Equal("top", Compute("", Body, "b", "vertical-align"));
    }

    [Theory]
    [InlineData("flex:3 1 0", "flex:inherit", "flex-grow")]
    [InlineData("border-radius:7px", "border-radius:inherit", "border-top-left-radius")]
    [InlineData("white-space:pre", "white-space:inherit", "white-space-collapse")]
    [InlineData("place-items:end", "place-items:inherit", "align-items")]
    public void InheritOnAShorthandSetsItsLonghands(string parentRule, string childRule, string longhand)
    {
        string body = "<section style='" + parentRule + "'><article style='" + childRule + "'>x</article></section>";
        string parent = Compute("", body, "section", longhand);
        Assert.NotEqual(Compute("", "<article>x</article>", "article", longhand), parent);
        Assert.Equal(parent, Compute("", body, "article", longhand));
    }

    [Theory]
    [InlineData("flex:5", "flex", "flex-grow")]
    [InlineData("border-radius:9px", "border-radius", "border-top-left-radius")]
    [InlineData("white-space:pre", "white-space", "white-space-collapse")]
    [InlineData("place-items:end", "place-items", "align-items")]
    public void InitialOnAShorthandResetsItsLonghands(string set, string shorthand, string longhand)
    {
        string plain = Compute("", "<article>x</article>", "article", longhand);
        Assert.NotEqual(plain, Compute("", "<article style='" + set + "'>x</article>", "article", longhand));
        Assert.Equal(plain, Compute("", "<article style='" + set + ";" + shorthand + ":initial'>x</article>", "article", longhand));
    }

    // A shorthand the cascade keeps whole and a longhand of it are ranked apart by the cascade, so the engine settles which came later
    // (CSS Cascade 4 §6.4.4): the later declaration of one rule or style attribute wins, whatever its value, including a CSS-wide keyword.
    [Theory]
    [InlineData("text-emphasis:filled circle;text-emphasis-color:inherit", "rgb(0, 0, 255)")]
    [InlineData("text-emphasis:filled circle;text-emphasis-color:initial", "currentcolor")]
    [InlineData("text-emphasis-color:#0a0;text-emphasis:filled circle", "currentcolor")]
    [InlineData("text-emphasis-color:inherit;text-emphasis:filled circle", "currentcolor")]
    [InlineData("text-emphasis:filled circle #0a0;text-emphasis-color:inherit", "rgb(0, 0, 255)")]
    [InlineData("text-emphasis-color:#0a0 !important;text-emphasis:filled circle", "rgb(0, 170, 0)")]
    [InlineData("text-emphasis:filled circle;text-emphasis-color:#0a0", "rgb(0, 170, 0)")]
    public void ALonghandAndItsShorthandInOneBlockTheLaterWins(string declarations, string expected)
    {
        string inline = "<div style='color:#f00;text-emphasis-color:#00f'><p style='" + declarations + "'>x</p></div>";
        Assert.Equal(expected, Compute("", inline, "p", "text-emphasis-color"));
        string sheet = "<div style='color:#f00;text-emphasis-color:#00f'><p>x</p></div>";
        Assert.Equal(expected, Compute("p{" + declarations + "}", sheet, "p", "text-emphasis-color"));
    }

    [Theory]
    [InlineData("overflow-x:scroll;overflow:hidden", "hidden")]
    [InlineData("overflow:hidden;overflow-x:scroll", "scroll")]
    [InlineData("overflow:scroll;overflow-x:inherit", "hidden")]
    public void OverflowAndItsLonghandInOneBlockTheLaterWins(string declarations, string expectedX)
    {
        // The parent's overflow is hidden, so `inherit` has something to take.
        Assert.Equal(expectedX, Compute("", "<div style='overflow:hidden'><p style='" + declarations + "'>x</p></div>", "p", "overflow-x"));
    }

    [Theory]
    [InlineData("border-top-left-radius:20px;border-radius:5px", "5px")]
    [InlineData("border-radius:5px;border-top-left-radius:20px", "20px")]
    [InlineData("border-radius:5px;border-top-left-radius:inherit", "9px")]
    public void BorderRadiusAndItsLonghandInOneBlockTheLaterWins(string declarations, string expected) =>
        Assert.Equal(expected, Compute("", "<div style='border-top-left-radius:9px'><p style='" + declarations + "'>x</p></div>", "p", "border-top-left-radius"));
}
