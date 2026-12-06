using System.Collections.Generic;
using OneRender.Image;
using Xunit;

namespace OneRender.Tests;

/// <summary>Minimized cases for stretch sizing, percentage heights of replaced content, subgrid edges and block <c>align-content</c>.</summary>
public class GridSizingAlignRegressionTests
{
    private static Dictionary<string, ElementBox> Lay(string body, string css = "")
    {
        string html = "<!DOCTYPE html><html><head><meta charset=utf-8><style>body{margin:0}" + css + "</style></head><body>" + body + "</body></html>";
        var map = new Dictionary<string, ElementBox>();
        foreach (ElementBox b in GeometryProbe.LayOut(html, null, null, 800, 600, FontProviders.ForCurrentThread()))
        {
            map[b.Path] = b;
        }

        return map;
    }

    // Grid 2 §9 and Writing Modes 4 §7.3: a subgrid in a writing mode orthogonal to its grid swaps its axes, so the item's width
    // (the subgrid's block axis) sizes the grid's column and the subgrid's padding adds to both.
    [Fact]
    public void OrthogonalSubgridSwapsAxesWhenSizingTheGrid()
    {
        var m = Lay("<div style='display:inline-grid;padding:5px'><div style='display:grid;grid-template:subgrid/subgrid;writing-mode:vertical-rl;padding:5px'><div style='width:20px;height:40px'></div></div></div>");
        Assert.Equal(30, m["0/1/0/0"].Width, 6);
        Assert.Equal(50, m["0/1/0/0"].Height, 6);
        Assert.Equal(40, m["0/1/0"].Width, 6);
        Assert.Equal(60, m["0/1/0"].Height, 6);
    }

    // Grid 2 §9.1: a horizontal subgrid inside a vertical grid places its items in the owner's frame, so they come out where the same
    // items do in a plain nested grid.
    [Theory]
    [InlineData("h")]
    [InlineData("v")]
    public void HorizontalSubgridInVerticalGridMatchesAPlainNestedGrid(string item)
    {
        string css = "body{display:grid;place-items:start}.grid{display:grid;padding:5px}.h{writing-mode:horizontal-tb}.v{writing-mode:vertical-rl}.i.h{width:80px;height:20px}.i.v{width:20px;height:80px}";
        string inner = "<div class='grid v'><div class='grid h' style='X'><div class='i " + item + "'></div></div></div>";
        var plain = Lay(inner.Replace(" style='X'", ""), css);
        var sub = Lay(inner.Replace("X", "grid-template:subgrid/subgrid"), css);
        foreach (string path in new[] { "0/1/0", "0/1/0/0", "0/1/0/0/0" })
        {
            Assert.Equal(plain[path].Width, sub[path].Width, 6);
            Assert.Equal(plain[path].Height, sub[path].Height, 6);
            Assert.Equal(plain[path].X, sub[path].X, 6);
            Assert.Equal(plain[path].Y, sub[path].Y, 6);
        }
    }

    // Writing Modes 4 §7.3 with Grid 2 §9.1: the own tracks of a vertical subgrid with direction rtl start at the bottom of the level.
    [Fact]
    public void OrthogonalSubgridOwnTracksFollowItsInlineDirection()
    {
        var m = Lay("<div class='g'><div class='s'><div style='width:40px;height:30px'></div></div></div>",
            ".g{display:inline-grid;grid:100px auto/200px auto;border:3px solid;width:300px;height:400px}.s{display:grid;grid:subgrid/50px;grid-area:span 2/span 2;writing-mode:vertical-lr;direction:rtl}");
        Assert.Equal(3 + 400 - 30, m["0/1/0/0/0"].Y, 6);
    }

    // Grid 2 §11.5 with Sizing 3: an item with min-width: max-content has its max-content size as its minimum contribution, which only
    // tracks with an intrinsic minimum take on (not the track whose minimum is 0px).
    [Fact]
    public void MinWidthMaxContentIsTheMinimumContributionOfASpanningItem()
    {
        var m = Lay("<div class='g'><div class='i'><div style='width:90px;height:5px'></div></div><div class='a' style='grid-column:1/2'></div><div class='a' style='grid-column:3/4'></div></div>",
            ".g{display:grid;position:relative;width:100px;justify-items:start;grid-template:20px/fit-content(100px) 5px minmax(0px,auto)}.i{grid-column:1/-1;min-width:max-content}.a{position:absolute;width:100%;height:5px}");
        Assert.Equal(85, m["0/1/0/1"].Width, 6);
        Assert.Equal(10, m["0/1/0/2"].Width, 6);
    }

    // Writing Modes 4 §7.3.1: a vertical grid in a horizontal grid is as wide as its block-axis tracks plus its padding.
    [Fact]
    public void OrthogonalPlainGridIsAsWideAsItsBlockTracks()
    {
        string all = "";
        foreach (string[] p in new[] { new[] { "5", "5" }, new[] { "0", "0" }, new[] { "0", "5" }, new[] { "5", "0" } })
        {
            var m = Lay("<div style='display:inline-grid;padding:" + p[0] + "px'><div style='display:grid;writing-mode:vertical-rl;padding:" + p[1] + "px'><div style='width:20px;height:40px'></div></div></div>");
            all += p[0] + "/" + p[1] + ": " + m["0/1/0/0"].Width + "x" + m["0/1/0/0"].Height + " " + m["0/1/0"].Width + "x" + m["0/1/0"].Height + "; ";
        }

        Assert.Equal("5/5: 30x50 40x60; 0/0: 20x40 20x40; 0/5: 30x50 30x50; 5/0: 20x40 30x50; ", all);
    }

    // CSS Sizing 4 stretch-fit: the bottom margin of a last child and the top margin that collapses through the parent are ignored.
    [Fact]
    public void StretchHeightIgnoresMarginsAtTheParentEdges()
    {
        var m = Lay("<div style='height:100px'><div style='height:stretch;margin-bottom:50px'></div></div>");
        Assert.Equal(100, m["0/1/0/0"].Height, 6);
    }

    // CSS Position 3 §5.3: a stretched positioned box is sized by the containing block less its insets.
    [Fact]
    public void PositionedStretchSubtractsTheInsets()
    {
        var m = Lay("<div style='position:relative;width:200px;height:200px'><div style='position:absolute;top:20px;left:30px;width:stretch;height:stretch'></div></div>");
        Assert.Equal(170, m["0/1/0/0"].Width, 6);
        Assert.Equal(180, m["0/1/0/0"].Height, 6);
    }

    // CSS Sizing 3 §5.2.1: a percentage height of replaced content resolves against a definite container, through an inline box.
    [Fact]
    public void ReplacedPercentHeightSeesTheDefiniteBlockAcrossAnInline()
    {
        var m = Lay("<div style='float:left;height:100px'><span><svg viewBox='0 0 10 10' style='height:100%'></svg></span></div>");
        Assert.Equal(100, m["0/1/0"].Width, 6);
    }

    // Grid 2 §9: a subgrid with no items still makes room for its border and padding.
    [Fact]
    public void EmptySubgridKeepsRoomForItsBorderAndPadding()
    {
        var m = Lay("<div style='display:inline-grid;grid:repeat(3,auto)/repeat(5,auto)'><div style='display:grid;grid-row:1/-1;grid-column:1/-1;grid-template:subgrid/subgrid;padding:11px 7px 20px 13px;border:solid;border-width:14px 18px 5px 12px'></div></div>");
        Assert.Equal(13 + 12 + 7 + 18, m["0/1/0"].Width, 6);
        Assert.Equal(11 + 14 + 20 + 5, m["0/1/0"].Height, 6);
    }

    // Grid 2 §11.5: an auto column takes the widest max-content item of any row that has an item in it.
    [Fact]
    public void AutoColumnTakesTheWidestMaxContentItemOfAllRows()
    {
        var m = Lay("<div style='display:grid;grid-template:auto auto auto/auto auto auto;width:870px;gap:20px;padding:20px;align-items:start;font:15px/1 monospace'>"
            + "<div style='grid-row:1'>This is some text</div><div style='grid-row:2'>Some larger words in this sentence</div>"
            + "<div style='grid-row:3'>The cat cannot be separated from milk</div>"
            + "<div style='grid-row:1/3;align-self:stretch;transform:translateX(-3em)'>The cat still cannot be separated from milk</div>"
            + "<div style='grid-row:1/3;align-self:stretch;transform:translateX(-3em)'>The cat still cannot be separated from milk</div></div>",
            "#x{}div>div{width:max-content;padding:10px}");
        // Padding 20, the first column as wide as the third item, then a gap of 20.
        double want = 20 + m["0/1/0/2"].Width + 20;
        Assert.True(System.Math.Abs(want - m["0/1/0/3"].X) < 0.1, "want " + want + " got " + m["0/1/0/3"].X);
    }

    // Box Alignment 3 §7.1: align-content centers the content of a block container.
    [Fact]
    public void BlockAlignContentCentersContent()
    {
        var m = Lay("<div style='height:100px;align-content:center'><div style='height:20px'></div></div>");
        Assert.Equal(40, m["0/1/0/0"].Y, 6);
    }

    // CSS Sizing 3 §5.1: a fit-content(L) width contributes min(max-content, max(min-content, L)) to a min-content parent.
    [Fact]
    public void FitContentWidthContributesItsClamp()
    {
        var m = Lay("<div style='width:min-content'><div style='width:fit-content(100px)'><div style='display:inline-block;width:60px'></div> <div style='display:inline-block;width:60px'></div></div></div>");
        Assert.Equal(100, m["0/1/0"].Width, 6);
    }

    // Box Alignment 3 §8.1: a percentage row gap counts as zero for the height of an auto-height grid, then resolves against it.
    [Fact]
    public void PercentRowGapDoesNotGrowTheContainer()
    {
        var m = Lay("<div style='display:grid;width:200px;gap:10%;grid-template-columns:90px 90px;grid-template-rows:90px 90px'><div></div><div></div><div></div><div></div></div>");
        Assert.Equal(180, m["0/1/0"].Height, 6);
        Assert.Equal(108, m["0/1/0/2"].Y, 6);
    }

    // Grid 2 §6.2 with Sizing 4 §5.1: an explicit block-axis stretch to a definite row gives a ratio box its width.
    [Fact]
    public void StretchedAspectRatioItemTakesItsWidthFromTheRow()
    {
        var m = Lay("<div style='display:grid;grid-template:100px/200px'><div style='align-self:stretch;aspect-ratio:1'></div></div>");
        Assert.Equal(100, m["0/1/0/0"].Height, 6);
        Assert.Equal(100, m["0/1/0/0"].Width, 6);
    }

    // Grid 2 §9: a subgrid whose direction opposes its parent's numbers its lines from the far edge of the span.
    [Fact]
    public void OppositeDirectionSubgridPlacesItemsFromTheFarEnd()
    {
        var m = Lay("<div style='display:grid;grid-template-columns:repeat(4,30px)'><div style='display:grid;direction:rtl;grid-column:1/5;grid-template-columns:subgrid'><i style='display:block;grid-column:1'></i></div></div>");
        Assert.Equal(90, m["0/1/0/0/0"].X, 6);
    }

    // Grid 2 §8.3: an absolutely positioned box whose start and end lines are the same line has no end line.
    [Fact]
    public void AbsoluteBoxWithEqualLinesRunsToTheGridEdge()
    {
        var m = Lay("<div style='display:grid;grid-template:50px 50px/50px 50px;position:relative;width:100px'><div style='position:absolute;grid-area:2/2/2/2;top:0;left:0;right:0;bottom:0'></div></div>");
        Assert.Equal(50, m["0/1/0/0"].Width, 6);
    }

    // CSS Sizing 4 §4.2: a flex item's `height: stretch` fills the container's definite height, and a ratio carries it to the width.
    [Fact]
    public void FlexItemWithStretchedHeightTakesItsWidthFromTheRatio()
    {
        var m = Lay("<div style='display:flex;height:200px;width:200px'><canvas width=100 height=100 style='height:stretch;align-self:start'></canvas></div>");
        Assert.Equal(200, m["0/1/0/0"].Height, 6);
        Assert.Equal(200, m["0/1/0/0"].Width, 6);
    }

    // CSS Sizing 4 §4.2 and CSS Tables 3: `width: stretch` is a definite width, so a fixed-layout table ignores its cells' content.
    [Fact]
    public void FixedLayoutTableWithStretchWidthIgnoresCellContent()
    {
        var m = Lay("<div style='width:100px'><div style='display:table;table-layout:fixed;width:stretch'><div style='display:table-cell;width:100px'><div style='width:200px;height:10px'></div></div></div></div>");
        Assert.Equal(100, m["0/1/0/0"].Width, 6);
    }

    // CSS2 §9.5: the border box of a block formatting context root stays clear of a float's margin box, but its own margin may overlap it.
    [Fact]
    public void FlowRootMarginMayOverlapAnAdjacentFloat()
    {
        var m = Lay("<div style='width:300px'><div style='float:left;width:100px;height:50px'></div><div style='display:flow-root;margin-left:10px;width:stretch;height:20px'></div></div>");
        Assert.Equal(100, m["0/1/0/1"].X, 6);
        Assert.Equal(200, m["0/1/0/1"].Width, 6);
    }

    // Box Alignment 3 §9.1, §9.2: boxes with no baseline in the inline axis take their start margin edge as it, so those in one column line up.
    [Fact]
    public void ParallelBoxesWithJustifyBaselineAlignAtTheirBorderEdges()
    {
        var m = Lay("<div style='display:grid;justify-items:baseline;width:200px;justify-content:start'><div style='width:50px;height:10px;margin-left:0'></div><div style='width:50px;height:10px;margin-left:10px'></div></div>");
        Assert.Equal(m["0/1/0/0"].X, m["0/1/0/1"].X, 6);
        Assert.Equal(10, m["0/1/0/0"].X, 6);
    }

    // Grid 2 §11.5: items that end in the same row and align on their last baseline share a group, and the shim counts toward the row.
    [Fact]
    public void LastBaselineItemsShareTheirBaselineInARow()
    {
        var m = Lay("<div style='display:grid;grid-template-columns:50px 50px;font:10px/1 Ahem'><div style='align-self:last baseline'>x<br>x</div><div style='align-self:last baseline;font-size:20px'>x<br>x</div></div>");
        // The text is twice as big in the second item, so its last baseline lies twice as far above its bottom edge. Aligning the two
        // baselines therefore leaves the first item's bottom edge above the second's by the first item's distance, a few pixels.
        double gap = (m["0/1/0/1"].Y + m["0/1/0/1"].Height) - (m["0/1/0/0"].Y + m["0/1/0/0"].Height);
        Assert.InRange(gap, 0.5, 4);
    }

    // Grid 3 §3.2: a grid lanes container with layout containment has no parent tracks to share, so it lays out as an ordinary grid and its item fills it.
    [Fact]
    public void ContainedGridLanesSubgridLaysOutAsAnOrdinaryGrid()
    {
        var m = Lay("<div style='display:grid;width:100px;grid-template-rows:0 100px'><div style='display:grid-lanes;grid-template-rows:subgrid;grid-row:1/3;width:100px;height:100px;contain:layout'><div style='grid-row:1'></div></div></div>");
        Assert.Equal(100, m["0/1/0/0/0"].Width, 6);
        Assert.Equal(100, m["0/1/0/0/0"].Height, 6);
    }

    // Multicol 1 with Box Alignment 3 §9.1: a multi-column container's first baseline is the highest first baseline among its columns, so a line in
    // the second column aligns with a neighbour's line when the first column holds only an empty block.
    [Fact]
    public void MulticolBaselineIsTheHighestOfItsColumns()
    {
        var m = Lay("<div style='display:flex;align-items:baseline;font:16px/1 Ahem'><div style='width:50px'><br></div><div style='columns:2;column-fill:auto;height:100px;width:50px'><div style='height:100px'></div><br></div></div>");
        Assert.Equal(m["0/1/0/0"].Y, m["0/1/0/1"].Y, 6);
    }

    // Flexbox §8.3: flex items aligned on their last baseline share the baseline of their last line, so a wrapped item and a one-line item end together.
    [Fact]
    public void FlexLastBaselineUsesTheLastLineOfAWrappedItem()
    {
        var m = Lay("<div style='display:flex;align-items:last baseline;font:10px/1 Ahem'><div style='width:10px'>x x x</div><div>x</div></div>");
        Assert.Equal(m["0/1/0/0"].Y + m["0/1/0/0"].Height, m["0/1/0/1"].Y + m["0/1/0/1"].Height, 6);
    }

    // Box Alignment 3 §9.1, §9.3: a box that stacks its blocks against the grid's shares no baseline group with the others and falls
    // back to the end of its track, so in a vertical-lr grid a vertical-rl item sits at the right.
    [Fact]
    public void OppositeBlockFlowItemsAlignAtTheEndOfTheTrack()
    {
        var m = Lay("<div style='display:grid;writing-mode:vertical-lr;grid-template:200px/100px 100px;align-items:baseline;font:20px/1 Ahem'><div>x</div><div style='writing-mode:vertical-rl'>x</div></div>");
        Assert.Equal(0, m["0/1/0/0"].X, 6);
        Assert.Equal(200, m["0/1/0/1"].X + m["0/1/0/1"].Width, 6);
    }

    // Grid 2 §11.5.1: a spanning item's max-content space never grows a fit-content() track past its limit, even when it is all that is left.
    [Fact]
    public void SpanningMaxContentStopsAtTheFitContentLimit()
    {
        var m = Lay("<div style='display:grid;justify-content:start;width:100px;column-gap:5px;grid-template-columns:fit-content(20px) 50%'><div style='grid-column:1/-1'><span style='display:inline-block;width:30px'></span> <span style='display:inline-block;width:20px'></span> <span style='display:inline-block;width:30px'></span></div><div style='grid-row:2;grid-column:1;height:1px'></div><div style='grid-row:2;grid-column:2;height:1px'></div></div>");
        Assert.Equal(20, m["0/1/0/1"].Width, 6);
        Assert.Equal(50, m["0/1/0/2"].Width, 6);
    }

    // Grid 2 §10.2: the static position of an out-of-flow child of a vertical grid is in the grid's axes, so align-self (block axis)
    // moves it across the page and justify-self (inline axis) down it.
    [Fact]
    public void StaticPositionInAVerticalGridFollowsTheGridAxes()
    {
        string css = "div.c{display:grid;writing-mode:vertical-rl;width:30px;height:60px;grid:20px/40px}div.c>div{position:absolute;width:6px;height:8px}";
        var end = Lay("<div class=c><div style='align-self:end'></div></div>", css);
        var start = Lay("<div class=c><div style='align-self:start'></div></div>", css);
        var justifyEnd = Lay("<div class=c><div style='justify-self:end'></div></div>", css);
        // Blocks stack from the right in vertical-rl: the block end is the left edge, and the inline end is the bottom.
        Assert.Equal(0, end["0/1/0/0"].X, 6);
        Assert.Equal(30 - 6, start["0/1/0/0"].X, 6);
        Assert.Equal(0, end["0/1/0/0"].Y, 6);
        Assert.Equal(60 - 8, justifyEnd["0/1/0/0"].Y, 6);
    }

    // Grid 2 §6.2 and Writing Modes 4 §7.3.1: a vertical item in a horizontal grid is as tall as its lines are long, so a fit-content() row
    // clamps it, its lines then wrap inside that row and the auto column grows by a line.
    [Fact]
    public void OrthogonalItemWrapsInAFitContentRow()
    {
        var m = Lay("<div style='display:grid;width:100px;height:100px;justify-content:start;align-content:start;grid-template-rows:fit-content(40px)'><div style='writing-mode:vertical-lr;font:10px/1 Liberation Mono'>XXXX XXXX</div></div>");
        Assert.True(m["0/1/0/0"].Height <= 40 + 1e-6);
        Assert.True(m["0/1/0/0"].Width > 14);
    }

    // Grid 3 lanes, Box Alignment 3 §9.3: single-line vertical-rl boxes keep their alphabetic baseline in a column lane (as in a plain grid),
    // so the 20px box and the 28px box in one lane differ by the difference of their descents.
    [Fact]
    public void SingleLineSidewaysBoxesInALaneShareTheirAlphabeticBaseline()
    {
        var m = Lay("<div style='display:grid-lanes;grid-template-columns:60px;justify-items:baseline;width:60px;font:20px/1 Ahem'><i style='font-size:20px'>X</i><i style='font-size:28px'>X</i></div>", "i{display:block;font-style:normal;writing-mode:vertical-rl}");
        double a = m["0/1/0/0"].X, f = m["0/1/0/1"].X;
        Assert.InRange(a - f, 1, 2);
    }

    // Box Alignment 3 §7.1, §9.3: align-content: baseline on grid items lines their content up by growing each item's own block-start padding.
    [Fact]
    public void ContentBaselineGrowsTheItemInsteadOfMovingIt()
    {
        var m = Lay("<div style='display:grid;grid-template-columns:50px 50px;font:20px/1 Liberation Sans'><div style='align-content:baseline;font-size:40px'>A</div><div style='align-content:baseline'>B</div></div>");
        Assert.True(m["0/1/0/1"].Height > 20 + 1e-6);
        Assert.Equal(m["0/1/0/0"].Y, m["0/1/0/1"].Y, 6);
        Assert.Equal(m["0/1/0/0"].Height, m["0/1/0/1"].Height, 6);
    }

    // Box Alignment 3 §7.1, §9.3: a box whose block axis runs along the grid's inline axis lines its content up with the others of its
    // column by growing its own block-start padding, so the smaller text's box becomes wider and the larger one's does not.
    [Fact]
    public void ContentBaselineInTheColumnAxisGrowsOrthogonalItems()
    {
        const string items = "<div style='writing-mode:vertical-lr;justify-self:start{0}'>A</div><div style='writing-mode:vertical-lr;font-size:40px;justify-self:start{0}'>B</div>";
        string css = ".g{display:grid;grid-template-columns:200px;font:20px/1 Liberation Sans}";
        var plain = Lay("<div class='g'>" + string.Format(items, "") + "</div>", css);
        var aligned = Lay("<div class='g'>" + string.Format(items, ";align-content:baseline") + "</div>", css);
        Assert.True(aligned["0/1/0/0"].Width > plain["0/1/0/0"].Width + 1e-6);
        Assert.Equal(plain["0/1/0/1"].Width, aligned["0/1/0/1"].Width, 6);
    }

    // Grid 3 §6.5 with Box Alignment 3 §9.3: in row lanes the items that open their lanes share a column-axis baseline group, so the smaller
    // text's box grows (its first-baseline shim sits on its block-start side) and the larger one's does not; a last baseline keeps its fallback.
    [Fact]
    public void RowLanesShareAColumnAxisContentBaseline()
    {
        const string items = "<div style='writing-mode:vertical-lr;justify-self:start{0}'>A</div><div style='writing-mode:vertical-lr;font-size:40px;justify-self:start{0}'>B</div>";
        string css = ".g{display:grid-lanes;grid-template-rows:50px 50px;font:20px/1 Liberation Sans}";
        var plain = Lay("<div class='g'>" + string.Format(items, "") + "</div>", css);
        var aligned = Lay("<div class='g'>" + string.Format(items, ";align-content:baseline") + "</div>", css);
        Assert.True(aligned["0/1/0/0"].Width > plain["0/1/0/0"].Width + 1e-6);
        Assert.Equal(plain["0/1/0/1"].Width, aligned["0/1/0/1"].Width, 6);
        var last = Lay("<div class='g'>" + string.Format(items, ";align-content:last baseline") + "</div>", css);
        Assert.Equal(plain["0/1/0/0"].Width, last["0/1/0/0"].Width, 6);
    }

    // Grid 3 §6.6: in column lanes a percentage block size inside a calculation resolves against the container's content box, as a plain
    // percentage does, so calc(2px + 100%) of a 10px container is 12px.
    [Fact]
    public void ColumnLanesResolveCalcPercentageHeightsAgainstTheContainer()
    {
        string css = ".g{display:grid-lanes;height:10px;width:100px;grid-template-columns:30px;font:16px/1 Liberation Sans}.i{height:calc(2px + 100%)}.c{height:30px}";
        var m = Lay("<div class='g'><div class='i'><div class='c'></div></div></div>", css);
        Assert.Equal(12, m["0/1/0/0"].Height, 6);
    }
}
