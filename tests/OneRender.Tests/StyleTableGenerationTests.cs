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

    [Fact]
    public void ARowTakenAgainOrChangedInPlaceIsSeen()
    {
        var table = new StyleTable();
        Assert.True(table.TryAllocatePrivate(ComputedValues.Initial, out StyleId id));
        long before = table.Generation;
        table.MutableRow(id).FontSize = 30;
        Assert.NotEqual(before, table.Generation);

        table.ReleasePrivate(id);
        before = table.Generation;
        Assert.True(table.TryAllocatePrivate(ComputedValues.Initial, out StyleId again));
        Assert.Equal(id, again);
        Assert.NotEqual(before, table.Generation);
    }
}
