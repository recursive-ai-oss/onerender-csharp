using OneRender.Layout;
using Xunit;

namespace OneRender.Tests;

/// <summary>Presentational hints and default sizes of legacy elements (HTML rendering §15.3.3 hr, §15.5 embedded content).</summary>
public class PresentationalHintTests
{
    [Fact]
    public void ARuleTakesItsWidthSizeAndAlignmentFromItsAttributes()
    {
        FlexLayoutTests.Lay l = FlexLayoutTests.Run("<div id=c style='width:400px'><hr id=h size=10 width=50% align=right></div>");
        Rect r = l["h"];
        Assert.Equal(202, r.Width, 6); // 50% content width plus the two 1px borders (content-box)
        Assert.Equal(10, r.Height, 6);
        Assert.Equal(l["c"].X + 198, r.X, 6); // flush with the right edge of the 400px container (margin-right 0)
    }

    [Fact]
    public void AnObjectWithNoResourceAndNoFallbackIsAnEmptyReplacedBox()
    {
        FlexLayoutTests.Lay l = FlexLayoutTests.Run("<object id=a></object><object id=b width=70 height=30></object>", "object{display:block}");
        Assert.Equal("300x150 70x30", $"{l["a"].Width}x{l["a"].Height} {l["b"].Width}x{l["b"].Height}");
    }
}
