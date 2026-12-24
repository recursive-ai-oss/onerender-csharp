using OneRender.Style;
using Xunit;

namespace OneRender.Tests;

public sealed class StyleTableGenerationTests
{
    [Fact]
    public void ResettingOneTableLeavesWhatIsCachedForAnotherValid()
    {
        var mine = new StyleTable();
        var other = new StyleTable();
        long before = mine.Generation;
        Assert.NotEqual(before, other.Generation);

        other.Reset();
        Assert.Equal(before, mine.Generation);

        mine.Reset();
        Assert.NotEqual(before, mine.Generation);
        Assert.NotEqual(mine.Generation, other.Generation);
    }
}
