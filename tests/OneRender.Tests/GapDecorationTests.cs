using OneRender.Image;
using OneRender.Style;
using OneRender.Tests.Support;

namespace OneRender.Tests;

/// <summary>Gap decorations (CSS Gaps 1): where the rules of grid, flex and multi-column containers are drawn, and how a hostile list is bounded.</summary>
public class GapDecorationTests
{
    private const string Reset = "<!DOCTYPE html><html><body style='margin:0'>";

    private static RgbaImage Render(string body, int size = 64) =>
        HtmlRender.ToImage(Reset + body, new HtmlRenderOptions { Width = size, Height = size });

    private static (byte, byte, byte) Px(RgbaImage img, int x, int y)
    {
        int o = ((y * img.Width) + x) * 4;
        return (img.Pixels[o], img.Pixels[o + 1], img.Pixels[o + 2]);
    }

    private static (byte, byte, byte) Red => (255, 0, 0);
    private static (byte, byte, byte) Blue => (0, 0, 255);
    private static (byte, byte, byte) White => (255, 255, 255);

    private const string Rules = "column-rule:4px solid red;row-rule:4px solid blue;";

    [Fact]
    public void SubgridRowRulesFollowItsRowsAcrossAColumnBreak()
    {
        // The break cuts the gap after the first row, so the rows below move up and their rules with them: in the second column the
        // second row ends at 50 and the rule of the 20px gap after it is centred on 60 (Gaps 1 section 3 with Break 3 section 5.1).
        RgbaImage img = Render("<div style='width:320px;height:100px;columns:3;column-fill:auto;column-gap:10px'>"
            + "<div style='display:grid;grid-template-rows:90px 50px 50px;row-gap:20px'>"
            + "<div style='display:grid;grid-template-rows:subgrid;grid-row:1/-1;row-rule:10px solid blue'><div></div><div></div><div></div></div></div></div>", 320);
        Assert.Equal(Blue, Px(img, 160, 57));
        Assert.NotEqual(Blue, Px(img, 160, 67));
    }

    [Fact]
    public void AFixedHeightFlexContainerKeepsItsRuleLengthAcrossAColumnBreak()
    {
        // A break in the middle of the 20px row gap trims 10px and moves the items up, but the container's fixed height is still used
        // up in full, so the rule between the two lines runs 100px in each column (Gaps 1 section 3 with Break 3 section 5.1).
        RgbaImage img = Render("<div style='columns:2;column-width:100px;width:330px;height:150px'>"
            + "<div style='display:flex;flex-wrap:wrap;flex-direction:column;align-items:center;justify-content:center;border:2px solid #888;"
            + "column-gap:10px;row-gap:20px;width:90px;height:200px;column-rule:10px solid blue;row-rule:20px solid gold'>"
            + "<div style='width:30px;height:30px'></div><div style='width:30px;height:30px'></div><div style='width:30px;height:30px'></div><div style='width:30px;height:30px'></div><div style='width:30px;height:30px'></div><div style='width:30px;height:30px'></div><div style='width:30px;height:30px'></div><div style='width:30px;height:30px'></div></div></div>", 400);
        Assert.Equal(Blue, Px(img, 220, 95));
        Assert.Equal(White, Px(img, 220, 105));
        Assert.Equal(Blue, Px(img, 47, 90));
    }

    [Fact]
    public void GridRulesAreCenteredInTheGapsAndRowRulesPaintOverColumnRules()
    {
        RgbaImage img = Render("<div style='display:grid;grid-template:10px 10px/10px 10px;gap:10px;" + Rules + "'><div></div><div></div><div></div><div></div></div>");
        Assert.Equal(Red, Px(img, 15, 5));
        Assert.Equal(Blue, Px(img, 5, 15));
        Assert.Equal(Blue, Px(img, 15, 15)); // rule-overlap: row-over-column
        Assert.Equal(White, Px(img, 5, 5));
        Assert.Equal(White, Px(img, 11, 5)); // the rule is 4px wide in a 10px gap
    }

    [Fact]
    public void AnItemSpanningAGapInterruptsItsColumnRule()
    {
        RgbaImage img = Render("<div style='display:grid;grid-template:10px 10px 10px/10px 10px;gap:10px;column-rule:4px solid red'>"
            + "<div></div><div></div><div style='grid-row:2;grid-column:1/3'></div><div></div><div></div></div>", 64);
        Assert.Equal(Red, Px(img, 15, 5));
        Assert.Equal(White, Px(img, 15, 25));
        Assert.Equal(Red, Px(img, 15, 45));
    }

    [Fact]
    public void BetweenVisibilityLeavesGapsNextToEmptyCellsBare()
    {
        string grid = "<div style='display:grid;grid-template:10px 10px/10px 10px;gap:10px;column-rule:4px solid red;rule-visibility-items:";
        RgbaImage between = Render(grid + "between'><div></div></div>");
        Assert.Equal(White, Px(between, 15, 5));
        RgbaImage all = Render(grid + "all'><div></div></div>");
        Assert.Equal(Red, Px(all, 15, 5));
    }

    [Fact]
    public void InsetsShortenARuleAtItsEnds()
    {
        RgbaImage img = Render("<div style='display:grid;grid-template:10px 10px/10px 10px;gap:10px;column-rule:4px solid red;column-rule-inset:3px'><div></div><div></div><div></div><div></div></div>");
        Assert.Equal(White, Px(img, 15, 1));
        Assert.Equal(Red, Px(img, 15, 5));
    }

    [Fact]
    public void FlexColumnRulesFollowEachLineAndRowRulesRunTheFullWidth()
    {
        string item = "<div style='width:10px;height:10px'></div>";
        RgbaImage img = Render("<div style='display:flex;flex-wrap:wrap;width:30px;gap:10px;" + Rules + "'>" + item + item + item + "</div>");
        Assert.Equal(Red, Px(img, 15, 5));
        Assert.Equal(Blue, Px(img, 5, 15));
        Assert.Equal(Blue, Px(img, 25, 15)); // flex row rules do not break at the column gaps by default
        Assert.Equal(White, Px(img, 15, 25)); // the second line has one item and so no column gap
    }

    [Fact]
    public void ASubgridPaintsItsOwnRulesOverTheTracksItShares()
    {
        // The parent has no rules; the subgrid takes the two columns of the parent and brings its own column rule (Gaps 1 §3, Grid 2 §9).
        RgbaImage img = Render("<div style='display:grid;grid-template:10px/10px 10px 10px;gap:10px'>"
            + "<div style='display:grid;grid-column:2/4;grid-template-columns:subgrid;column-rule:4px solid red'><div></div><div></div></div></div>", 64);
        Assert.Equal(Red, Px(img, 35, 5));
        Assert.Equal(White, Px(img, 15, 5));
    }

    [Fact]
    public void RuleValuesStayInLogicalOrderRightToLeft()
    {
        RgbaImage img = Render("<div style='display:grid;grid-template:10px/10px 10px 10px;gap:10px;direction:rtl;width:50px;column-rule:4px solid;column-rule-color:red,blue'>"
            + "<div></div><div></div><div></div></div>", 64);
        // The first gap (red) is the one nearest the inline start, which is on the right.
        Assert.Equal(Red, Px(img, 35, 5));
        Assert.Equal(Blue, Px(img, 15, 5));
    }

    [Fact]
    public void AColumnRuleOfAVerticalFlexContainerIsHorizontalOnThePage()
    {
        // In vertical-lr the inline axis runs down, so the gap between two items of a line is a horizontal gap (Writing Modes 4 §7.1).
        RgbaImage img = Render("<div style='display:flex;writing-mode:vertical-lr;gap:10px;column-rule:4px solid red;width:64px'>"
            + "<div style='width:10px;height:10px'></div><div style='width:10px;height:10px'></div></div>", 64);
        Assert.Equal(Red, Px(img, 5, 15));
        Assert.Equal(White, Px(img, 15, 5));
    }

    [Fact]
    public void ARuleInAScrollContainerScrollsWithItsContent()
    {
        RgbaImage img = Render("<div style='overflow:hidden;width:20px;height:50px'><div style='display:grid;grid-template:10px/10px 10px;gap:10px;column-rule:4px solid red;width:30px;height:40px'><div></div><div></div></div></div>");
        Assert.Equal(Red, Px(img, 15, 5));
    }

    [Fact]
    public void ZIndexAppliesToGridItemsThatAreNotPositioned()
    {
        RgbaImage img = Render("<div style='display:grid;width:20px;height:20px'><div style='grid-area:1/1;z-index:2;background:blue'></div>"
            + "<div style='grid-area:1/1;background:red'></div></div>");
        Assert.Equal(Blue, Px(img, 5, 5));
    }

    [Fact]
    public void HostileValueListsAreRejectedWithoutHarm()
    {
        // A repeat() count past the bound makes the declaration invalid, so the color stays currentcolor (black).
        RgbaImage img = Render("<div style='display:grid;grid-template:10px/10px 10px;gap:10px;column-rule-style:solid;column-rule-width:4px;column-rule-color:repeat(99999999, red)'><div></div><div></div></div>");
        Assert.Equal(((byte)0, (byte)0, (byte)0), Px(img, 15, 5));
        // A long literal list is fine and the first gap takes its first value.
        RgbaImage ok = Render("<div style='display:grid;grid-template:10px/10px 10px;gap:10px;column-rule-style:solid;column-rule-width:4px;column-rule-color:red,blue,red'><div></div><div></div></div>");
        Assert.Equal(Red, Px(ok, 15, 5));
    }

    [Fact]
    public void ColumnRuleValuesAreAssignedToGapsInFlowOrder()
    {
        RgbaImage img = Render("<div style='display:grid;grid-template:10px/10px 10px 10px;gap:10px;column-rule-style:solid;column-rule-width:4px;column-rule-color:red,blue'><div></div><div></div><div></div></div>", 64);
        Assert.Equal(Red, Px(img, 15, 5));
        Assert.Equal(Blue, Px(img, 35, 5));
    }

    [Fact]
    public void MulticolRulesBreakBetweenRowsOfColumnsOnlyWhereTheContainerWraps()
    {
        RgbaImage img = Render("<div style='column-count:2;column-gap:20px;column-rule:4px solid red;width:60px'>"
            + "<div style='height:20px;background:white;break-after:column;break-inside:avoid'></div>"
            + "<div style='height:20px;break-inside:avoid'></div></div>");
        Assert.Equal(Red, Px(img, 30, 10));
        Assert.Equal(White, Px(img, 30, 30));
    }
}
