using System.Linq;
using OneRender.Painting;
using Xunit;

namespace OneRender.Tests;

// A list a host fills refuses a duplicate id; one the engine paints gives the later item a free id, so a fault there never costs the picture.
public class ItemIdClashTests
{
    private static readonly PaintColor Red = new(1, 0, 0, 1);

    [Fact]
    public void APaintingListGivesTheLaterItemAFreeId()
    {
        var list = new DisplayList { RemapClashes = true };
        var id = new ItemId(7);
        for (int i = 0; i < 100; i++)
        {
            list.FillRect(id, new RectF(i, 0, 1, 1), Red);
        }

        Assert.Equal(100, list.Count);
        Assert.Equal(99, list.Clashes);
        Assert.Equal(100, Enumerable.Range(0, list.Count).Select(i => list[i].Id).Distinct().Count());
        list.Clear();
        Assert.Equal(0, list.Clashes);
    }

    [Fact]
    public void AHostsListStillRefusesOne()
    {
        var list = new DisplayList();
        list.FillRect(new ItemId(7), new RectF(0, 0, 1, 1), Red);
        Assert.Throws<DisplayListException>(() => list.FillRect(new ItemId(7), new RectF(1, 0, 1, 1), Red));
    }
}
