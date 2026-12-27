using OneRender.Interaction;
using OneRender.TestSupport;
using Xunit;

namespace OneRender.Tests;

/// <summary>CSS Flexbox 1 section 8.5: a flex container measured for an outer flex layout still has its first item's baseline.</summary>
public class FlexBaselineInTrialTests
{
    [Theory]
    [InlineData("<div class=s><p>t</p></div>")]
    [InlineData("<div class=s><div>t</div></div>")]
    public void ATallInlineBoxInAFlexItemSitsByItsTextBaseline(string box)
    {
        InteractivePage p = Ix.Page("<style>.s{display:inline-flex;width:320px;height:100px}p{margin:0}</style>"
            + "<div style='display:flex'><div id=c>" + box + "</div></div>", 600, 600);
        Assert.Equal(100, p.Layout.GetBoundingClientRect(Ix.Id(p, "c")).Height);
    }
}
