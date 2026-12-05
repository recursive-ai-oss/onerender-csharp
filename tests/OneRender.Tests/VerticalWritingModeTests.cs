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

    private static OneRender.Style.ComputedValues VerticalValues()
    {
        OneRender.Style.ComputedValues v = default;
        v.WritingMode = OneRender.Style.WritingModeKind.VerticalRl;
        return v;
    }
}
