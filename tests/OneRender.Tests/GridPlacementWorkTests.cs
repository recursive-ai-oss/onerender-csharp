using OneRender.Layout;
using OneRender.Style;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// CSS Grid 2 section 8.5: placing items costs what the items are, not what they span, so a few items across a grid of the largest
/// size are as cheap as in a small one. The cost is counted as work rather than timed.
/// </summary>
public class GridPlacementWorkTests
{
    private static readonly GridLine HugeSpan = new(GridLineKind.Span, 99999, null);

    private static GridPlaceItem Item(GridLine column, GridLine row) => new() { ColStart = column, RowStart = row };

    private static GridPlacer Place(GridPlaceItem[] items, bool dense, int explicitTracks = GridTrackList.MaxTracks)
    {
        var placer = new GridPlacer();
        var names = new GridNameIndex();
        placer.Place(items, new GridPlaceParams { Explicit0 = explicitTracks, Explicit1 = explicitTracks, Dense = dense }, names, names);
        return placer;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ItemsAcrossTheLargestGridAreCheapToPlace(bool dense)
    {
        GridPlaceItem[] items = [Item(HugeSpan, HugeSpan), Item(HugeSpan, HugeSpan), Item(default, default), Item(HugeSpan, HugeSpan), Item(default, default)];
        GridPlacer placer = Place(items, dense);

        Assert.False(placer.HitLimit);
        Assert.InRange(placer.Work, 1, 20_000);
        // The first item covers the whole grid, so every later one goes past it and is clamped into the last row.
        Assert.Equal((0, GridTrackList.MaxTracks), (items[0].Pos1, items[0].Span1));
        for (int i = 1; i < items.Length; i++)
        {
            Assert.Equal((GridTrackList.MaxTracks - 1, 1), (items[i].Pos1, items[i].Span1));
        }
    }

    [Fact]
    public void AnItemTooWideForWhatIsLeftSkipsTheOccupiedRowsAtOnce()
    {
        // Everything but the last column is taken for every row, so a two-column item only fits below.
        GridPlaceItem[] items = [Item(new(GridLineKind.Span, 199, null), new(GridLineKind.Span, 5000, null)), Item(new(GridLineKind.Span, 2, null), default)];
        GridPlacer placer = Place(items, dense: true, explicitTracks: 200);

        Assert.Equal((5000, 0), (items[1].Pos1, items[1].Pos0));
        Assert.InRange(placer.Work, 1, 2_000);
    }

    [Fact]
    public void PlacingAgainAllocatesNothing()
    {
        // Items in a given row make the grid wider than it starts, and each different row adds storage.
        var items = new GridPlaceItem[40];
        var placer = new GridPlacer();
        var names = new GridNameIndex();
        void PlaceAll()
        {
            for (int i = 0; i < items.Length; i++)
            {
                items[i] = Item(new(GridLineKind.Span, 30, null), i % 2 == 0 ? new(GridLineKind.Line, 1 + i / 8, null) : default);
            }

            placer.Place(items, new GridPlaceParams { Explicit0 = 3 }, names, names);
        }

        PlaceAll();
        PlaceAll();
        long before = GC.GetAllocatedBytesForCurrentThread();
        PlaceAll();
        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
    }

    [Fact]
    public void AutoPlacedItemsNeverOverlap()
    {
        var random = new Random(7);
        for (int round = 0; round < 2000; round++)
        {
            var items = new GridPlaceItem[random.Next(2, 30)];
            for (int i = 0; i < items.Length; i++)
            {
                GridLine Span() => new(GridLineKind.Span, random.Next(1, random.Next(4) == 0 ? 140 : 5), null);
                GridLine row = random.Next(6) == 0 ? new(GridLineKind.Line, random.Next(1, 200), null) : Span();
                items[i] = Item(Span(), row);
            }

            var placer = new GridPlacer();
            var names = new GridNameIndex();
            var parameters = new GridPlaceParams { Explicit0 = random.Next(1, 200), ColumnFlow = false, Dense = random.Next(2) == 0 };
            placer.Place(items, parameters, names, names);

            // Items given the same row may share cells only with items the author placed; auto-placed ones never do.
            for (int i = 0; i < items.Length; i++)
            {
                for (int j = i + 1; j < items.Length; j++)
                {
                    GridPlaceItem a = items[i], b = items[j];
                    bool overlap = a.Pos0 < b.Pos0 + b.Span0 && b.Pos0 < a.Pos0 + a.Span0 && a.Pos1 < b.Pos1 + b.Span1 && b.Pos1 < a.Pos1 + a.Span1;
                    Assert.False(overlap, $"round {round}: items {i} and {j} overlap");
                }
            }
        }
    }
}
