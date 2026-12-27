using OneRender.Interaction;
using OneRender.Style;
using RecursiveAI.OneHtml.Mutation;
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

    // What was derived under a row an animation owned must not be found again when the row's index names another style.
    [Fact]
    public void NothingDerivedUnderAPrivateRowOutlivesIt()
    {
        var table = new StyleTable();
        ComputedValues values = ComputedValues.Initial;
        values.FontSize = 14;
        Assert.True(table.TryAllocatePrivate(in values, out StyleId row));
        Assert.Equal(14, table[table.GetAnonymous(row, DisplayType.Block)].FontSize);
        table.ReleasePrivate(row);

        values.FontSize = 12;
        StyleId shared = table.Derive(default, in values);
        Assert.Equal(row, shared);
        Assert.Equal(12, table[table.GetAnonymous(shared, DisplayType.Block)].FontSize);
    }

    // The same on a page: color transitions give elements rows of their own, and later styles take them over.
    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    public void AnAnonymousBoxTakesTheFontOfItsOwnParentAfterTransitions(int seed)
    {
        const string Html = "<!DOCTYPE html><style>body{font:14px/1.5 Liberation Sans}div{display:flex;width:300px;transition:color 1s linear}.red{color:red}</style>"
            + "<div id=d0>one</div><div id=d1>two</div><div id=d2>three</div><div id=d3>four</div>";
        var md = MutableDocument.Parse(Html);
        var options = new HtmlPageOptions(OneRender.Image.FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 300 };
        InteractivePage p = InteractivePage.Create(md, options);
        var random = new Random(seed);
        double now = 0;
        for (int step = 0; step < 60; step++)
        {
            MutableNode element = md.GetElementById("d" + random.Next(4));
            if (random.Next(2) == 0)
            {
                element.SetAttribute("class", element.GetAttribute("class") == "red" ? string.Empty : "red");
            }
            else
            {
                element.SetAttribute("style", "font-size:" + (10 + (2 * random.Next(8))) + "px");
            }

            p.Advance(now += random.Next(3) switch { 0 => 16, 1 => 400, _ => 2000 });
            for (int i = 0; i < 4; i++)
            {
                MutableNode d = md.GetElementById("d" + i);
                string style = d.GetAttribute("style") ?? string.Empty;
                double size = style.Length == 0 ? 14 : double.Parse(style.AsSpan(10, 2), System.Globalization.CultureInfo.InvariantCulture);
                Assert.Equal(size * 1.5, p.Layout.GetBoundingClientRect(p.NodeOf(d)).Height);
            }
        }
    }
}
