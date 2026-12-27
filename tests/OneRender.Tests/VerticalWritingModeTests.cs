using OneRender.Layout;
using Xunit;

namespace OneRender.Tests;

/// <summary>Vertical writing modes in layout (CSS Writing Modes 4 §7 and §8).</summary>
public class VerticalWritingModeTests
{
    [Fact]
    public void ATableInAVerticalFlowKeepsItsMinimumInlineSizeUnderMaxInlineSize()
    {
        // CSS Tables 3 §3.4: a maximum width never takes a table below the minimum width of its columns.
        TableLayoutTests.Lay l = TableLayoutTests.Run(
            "<div style='width:min-content'><div id=t style='writing-mode:vertical-rl;display:table;max-inline-size:30px;block-size:100px;border-inline:10px solid green'>"
            + "<div style='inline-size:80px;block-size:100px'></div></div></div>");
        TableLayoutTests.Is(l, "t", 0, 0, 100, 100);
    }

    [Fact]
    public void AVerticalBoxInAHorizontalOneKeepsItsPhysicalSizes()
    {
        TableLayoutTests.Lay l = TableLayoutTests.Run("<div id=v style='writing-mode:vertical-rl;width:30px;height:70px'><div id=c style='width:10px;height:20px'></div></div>");
        TableLayoutTests.Is(l, "v", 0, 0, 30, 70);
        // Blocks stack from the right edge in vertical-rl.
        TableLayoutTests.Is(l, "c", 20, 0, 10, 20);
    }

    [Fact]
    public void APositionedBoxUnderAVerticalStaticAncestorIsPlacedByThePagesAxes()
    {
        // CSS Writing Modes 4 §7.3.2: the box is laid out against the initial containing block, not the static box it sits in.
        TableLayoutTests.Lay l = TableLayoutTests.Run(
            "<div style='writing-mode:vertical-rl'><div id=a style='position:absolute;top:50px;left:10px;width:20px;height:40px'></div></div>");
        TableLayoutTests.Is(l, "a", 10, 50, 20, 40);
    }

    [Fact]
    public void ScrollbarBitsOfAVerticalBoxSwapToThePage()
    {
        // Layout records the bars in the box's own frame; paint and queries read the page's axes.
        Assert.Equal(ScrollbarBits.Horizontal, ScrollbarBits.Physical(ScrollbarBits.Vertical, VerticalValues()));
        Assert.Equal(ScrollbarBits.Vertical, ScrollbarBits.Physical(ScrollbarBits.Vertical, default));
    }

    [Fact]
    public void PercentPaddingOfAVerticalBoxResolvesAgainstTheContainingBlockWidth()
    {
        // CSS Writing Modes 4 §7.2: a percentage on padding is taken of the containing block's inline size, here the 200px width.
        TableLayoutTests.Lay l = TableLayoutTests.Run(
            "<div style='width:200px'><div id=v style='writing-mode:vertical-rl;height:50px;padding-left:50%;padding-right:25%'></div></div>");
        TableLayoutTests.Is(l, "v", 0, 0, 150, 50);
    }

    [Fact]
    public void ABodyWithAHorizontalModeKeepsTheRootHorizontalUnderAVerticalHtml()
    {
        // CSS Writing Modes 4 §8: the root takes the writing mode of its body.
        TableLayoutTests.Lay l = TableLayoutTests.Run("<div id=a style='width:30px;height:10px'></div>", "html{writing-mode:vertical-rl}body{writing-mode:horizontal-tb}");
        TableLayoutTests.Is(l, "a", 0, 0, 30, 10);
    }

    [Fact]
    public void ARightToLeftTableOrdersItsColumnsFromTheRight()
    {
        // CSS Tables 3 §3.1: column 0 is at the inline-start side, which is the right in a right-to-left table.
        TableLayoutTests.Lay l = TableLayoutTests.Run(
            "<table style='direction:rtl;border-spacing:0'><tr><td id=a style='width:30px;padding:0;height:10px'></td><td id=b style='width:50px;padding:0'></td></tr></table>");
        TableLayoutTests.Is(l, "a", 50, 0, 30, 10);
        TableLayoutTests.Is(l, "b", 0, 0, 50, 10);
    }

    [Fact]
    public void WritingModeAndDirectionDoNotApplyToTableRows()
    {
        // CSS Writing Modes 3 §7.1: a row keeps the table's flow, so the cells still sit side by side.
        TableLayoutTests.Lay l = TableLayoutTests.Run(
            "<table style='border-spacing:0'><tr style='writing-mode:vertical-rl;direction:rtl'><td id=a style='width:30px;padding:0;height:10px'></td><td id=b style='width:50px;padding:0'></td></tr></table>");
        TableLayoutTests.Is(l, "a", 0, 0, 30, 10);
        TableLayoutTests.Is(l, "b", 30, 0, 50, 10);
    }

    [Fact]
    public void BorderSpacingKeepsItsInlineAndBlockMeaningInAVerticalTable()
    {
        // The first value is the spacing along the inline axis, which is the page's vertical one in vertical-rl.
        TableLayoutTests.Lay l = TableLayoutTests.Run(
            "<table style='writing-mode:vertical-rl;border-spacing:10px 0'><tr><td id=a style='width:20px;height:20px;padding:0'></td><td id=b style='width:20px;height:20px;padding:0'></td></tr></table>");
        TableLayoutTests.Is(l, "a", 0, 10, 20, 20);
        TableLayoutTests.Is(l, "b", 0, 40, 20, 20);
    }

    [Fact]
    public void ASecondFloatOnALineMustFitBesideTheFirstAndTheContent()
    {
        // CSS2 §9.5.1 rule 6: with "A" already on the line, the left float fits beside it but the right one then has no room.
        TableLayoutTests.Lay l = TableLayoutTests.Run(
            "<div style='width:100px;font:50px/1 Ahem'>A <div id=l style='float:left;width:50px;height:50px'></div> <div id=r style='float:right;width:50px;height:50px'></div></div>");
        TableLayoutTests.Is(l, "l", 0, 0, 50, 50);
        TableLayoutTests.Is(l, "r", 50, 50, 50, 50);
    }

    [Fact]
    public void AnInlineBoxWithAnotherBlockFlowDirectionIsAnInlineBlock()
    {
        // CSS Writing Modes 3 §3.1: its width and height are not ignored.
        TableLayoutTests.Lay l = TableLayoutTests.Run("<span id=s style='writing-mode:vertical-rl;width:40px;height:30px'>x</span>");
        TableLayoutTests.Is(l, "s", 0, 0, 40, 30);
    }

    [Fact]
    public void TheWidthAttributeOfAColumnSizesIt()
    {
        // HTML §15.3.8: col width is a presentational hint.
        TableLayoutTests.Lay l = TableLayoutTests.Run(
            "<table style='border-spacing:0;table-layout:fixed;width:300px'><col><col width=100><tr><td id=a style='padding:0'></td><td id=b style='padding:0'></td></tr></table>");
        TableLayoutTests.Is(l, "b", 200, 0, 100, 0);
    }

    [Fact]
    public void APositionedBoxInAnOrthogonalParentStartsAtTheParentsBlockStartCorner()
    {
        // CSS2 §10.3.7 with Writing Modes 4 §7.3: the static position follows the parent's flow (here blocks start at the right edge),
        // while the box's own logical sizes follow its mode: inline-size is the height in vertical-rl.
        TableLayoutTests.Lay l = TableLayoutTests.Run(
            "<div style='position:relative;width:100px;height:100px'><div style='writing-mode:vertical-rl;width:50px;height:50px'>"
            + "<div id=a style='position:absolute;inline-size:20px;block-size:15px'></div></div></div>");
        TableLayoutTests.Is(l, "a", 35, 0, 15, 20);
    }

    [Fact]
    public void CombinedTextTakesOneEmAlongTheLine()
    {
        // CSS Writing Modes 4 §9.1: the combined text is one upright cell, an em long on the line however many characters it holds.
        TableLayoutTests.Lay l = TableLayoutTests.Run(
            "<div style='writing-mode:vertical-rl;font:20px/1 Ahem'><span id=t style='text-combine-upright:all'>1234</span>b</div>");
        // The default fonts stand in for Ahem here, so only the cell itself is pinned: it starts the line and is one em square.
        TableLayoutTests.Is(l, "t", 0, 0, 20, 20);
    }

    [Fact]
    public void UprightLatinTextStacksAtTheFontsVerticalPitchAndSidewaysTextAtItsHorizontalAdvance()
    {
        // CSS Writing Modes 4 section 5.1: upright characters advance along the column by the font's vertical advance (ascent plus descent
        // when the font has no vertical metrics), sideways ones by their horizontal advance, which is far smaller for digits.
        TableLayoutTests.Lay l = TableLayoutTests.Run(
            "<div id=u style='writing-mode:vertical-rl;text-orientation:upright;font:20px serif;display:inline-block'>00000</div>"
            + "<div id=s style='writing-mode:vertical-rl;text-orientation:sideways;font:20px serif;display:inline-block'>00000</div>");
        Assert.True(l["u"].Height > l["s"].Height * 1.5, $"upright {l["u"].Height} sideways {l["s"].Height}");
    }

    private static OneRender.Style.ComputedValues VerticalValues()
    {
        OneRender.Style.ComputedValues v = default;
        v.WritingMode = OneRender.Style.WritingModeKind.VerticalRl;
        return v;
    }

    [Theory]
    [InlineData("start", "start", 0, 0, 20, 20)]
    [InlineData("end", "center", 20, 10, 20, 20)]
    [InlineData("normal", "self-end", 0, 20, 40, 20)]
    public void APositionedOrthogonalBoxThatIsNotStretchedShrinksToItsContent(string justify, string align, int x, int y, int w, int h)
    {
        // CSS Position 3 §5.3: between two insets, a self-alignment other than normal and stretch leaves room to align the box in.
        TableLayoutTests.Lay l = TableLayoutTests.Run(
            "<div style='position:relative;width:40px;height:40px'><div id=a style='writing-mode:vertical-rl;position:absolute;inset:0;justify-self:"
            + justify + ";align-self:" + align + "'><div style='width:20px;height:20px'></div></div></div>");
        TableLayoutTests.Is(l, "a", x, y, w, h);
    }

    [Theory]
    [InlineData("stretch", 0, 40)]
    [InlineData("self-start", 20, 20)]
    [InlineData("self-end", 0, 20)]
    public void JustifySelfOfAVerticalBlockFollowsItsOwnSides(string justify, int x, int w)
    {
        // CSS Box Alignment 3 §6.1: the block of vertical-rl content starts at its right.
        TableLayoutTests.Lay l = TableLayoutTests.Run(
            "<div style='width:40px'><div id=a style='writing-mode:vertical-rl;justify-self:" + justify + "'><div style='width:20px;height:20px'></div></div></div>");
        TableLayoutTests.Is(l, "a", x, 0, w, 20);
    }

    [Theory]
    [InlineData("", 80, 0)]
    [InlineData("", 120, 0)]
    [InlineData("", 16, 22)]
    [InlineData("unsafe ", 80, -10)]
    public void AnOverflowingPositionedBoxStaysInsideItsContainingBlockUnlessUnsafe(string overflow, int size, int y)
    {
        // CSS Box Alignment 3 §4.4.1.2: centred between the insets (20 and 10 in 100) the box of 80 would start at -10.
        TableLayoutTests.Lay l = TableLayoutTests.Run(
            "<div style='position:relative;width:40px;height:100px'><div id=a style='position:absolute;top:20px;bottom:60px;width:40px;height:"
            + size + "px;align-self:" + overflow + "center'></div></div>");
        TableLayoutTests.Is(l, "a", 0, y, 40, size);
    }

    [Theory]
    [InlineData("display:flex")]
    [InlineData("display:flex;flex-direction:column")]
    public void AVerticalFlexContainerIsLaidOutAsAnItemOfAHorizontalOne(string inner)
    {
        TableLayoutTests.Lay l = TableLayoutTests.Run(
            "<div style='display:flex;align-items:flex-start'><div id=a style='writing-mode:vertical-lr;" + inner + "'><div style='width:20px;height:30px'></div></div></div>");
        TableLayoutTests.Is(l, "a", 0, 0, 20, 30);
    }

    [Fact]
    public void VerticalItemsOfAColumnShareTheirBaselines()
    {
        // CSS Box Alignment 3 §9: the central baselines of vertical-rl boxes, 5px in from their right edges, group at the column's right.
        TableLayoutTests.Lay l = TableLayoutTests.Run(
            "<div style='display:flex;flex-direction:column;width:200px;align-items:baseline;font:10px/10px Liberation Mono'>"
            + "<div id=a style='writing-mode:vertical-rl;padding-left:30px'>two<br>lines</div><div id=b style='writing-mode:vertical-rl;margin-right:8px'>one</div></div>");
        Assert.Equal(142, l["a"].X, 2);
        Assert.Equal(182, l["b"].X, 2);
    }

    [Theory]
    [InlineData("width:500px", "margin-top:50%", 0, 50)]
    [InlineData("height:500px;writing-mode:vertical-lr", "margin-left:50%", 50, 0)]
    public void APercentMarginOfAGridItemIsOfItsAreaWhenTheRowsAreSized(string grid, string margin, int x, int y)
    {
        // Grid 2 §6: the column is 100px, so the margin is 50px and the automatic row no larger than it and the item.
        TableLayoutTests.Lay l = TableLayoutTests.Run(
            "<div id=g style='display:grid;grid-template-columns:100px;justify-items:start;align-items:start;" + grid + "'><div id=a style='" + margin
            + "'><div style='width:10px;height:10px'></div></div></div>");
        TableLayoutTests.Is(l, "a", x, y, 10, 10);
    }
}
