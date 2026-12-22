using OneRender.Interaction;
using OneRender.TestSupport;
using Xunit;

namespace OneRender.Tests;

/// <summary>CSS Grid 2 section 11.5: the tracks a spanning item already fits keep their size when longer spans are distributed.</summary>
public class GridSpanningLimitTests
{
    [Fact]
    public void ALongerSpanGrowsTheTrackNoShorterSpanHasSized()
    {
        InteractivePage p = Ix.Page("<style>.g{display:grid;width:300px;grid-template-columns:repeat(3,1fr);gap:20px;align-items:start}.p{grid-row:span 4;height:500px}.s{grid-row:span 3;height:370px}</style>"
            + "<div class=g id=g><div class=p></div><div class=s></div><div class=p></div><div class=p id=n></div></div>", 600, 1600);
        // Rows 1 to 3 are 110 each from the short item; the fourth takes what the long ones still need.
        Assert.Equal(390, p.Layout.GetBoundingClientRect(Ix.Id(p, "n")).Y - p.Layout.GetBoundingClientRect(Ix.Id(p, "g")).Y);
    }
}
