using OneRender.Interaction;
using OneRender.TestSupport;
using Xunit;

namespace OneRender.Tests;

/// <summary>CSS Position 3 section 4.1: insets that leave no room.</summary>
public class NegativeInsetRoomTests
{
    [Fact]
    public void TheWeakerInsetGivesWayAndTheBoxCentresOnTheEmptyRoom()
    {
        InteractivePage p = Ix.Page("<div style='position:relative;width:20px;height:20px'><div id=t style='position:absolute;inset:12px;margin:auto;width:18px;height:18px'></div></div>", 600, 600);
        var box = p.Layout.GetBoundingClientRect(Ix.Id(p, "t"));
        Assert.Equal(12, box.X);
        Assert.Equal(3, box.Y);
    }
}
