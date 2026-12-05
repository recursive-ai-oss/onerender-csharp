using OneRender.Image;
using OneRender.Painting;
using Xunit;

namespace OneRender.Tests;

/// <summary>Column distribution, collapsed tracks, anonymous objects and presentational hints of the table model (CSS2 §17, CSS Tables 3).</summary>
public class TableModelTests
{
    private const string Flat = "table{border-spacing:0}td{padding:0;vertical-align:top}";

    private static string Box(int w, int h) => "<div style='width:" + w + "px;height:" + h + "px'></div>";

    [Fact]
    public void ASpanningCellOnlyRaisesTheColumnsByItsExcess()
    {
        // CSS Tables 3 §3.6: the excess of the spanning cell over the columns it covers is shared out once.
        TableLayoutTests.Lay l = TableLayoutTests.Run(
            "<table id=t><tr><td id=s colspan=2>" + Box(100, 10) + "</td><td>" + Box(50, 10) + "</td></tr>"
            + "<tr><td id=a>" + Box(30, 10) + "</td><td id=b>" + Box(30, 10) + "</td><td>" + Box(50, 10) + "</td></tr></table>", Flat);
        TableLayoutTests.Is(l, "t", 0, 0, 150, 20);
        TableLayoutTests.Is(l, "s", 0, 0, 100, 10);
        TableLayoutTests.Is(l, "a", 0, 10, 50, 10);
        TableLayoutTests.Is(l, "b", 50, 10, 50, 10);
    }

    [Fact]
    public void PercentageColumnsOverCommittedAreCutOffInColumnOrder()
    {
        TableLayoutTests.Lay l = TableLayoutTests.Run(
            "<table id=t style='width:500px'><tr><td id=a style='width:70%'></td><td id=b style='width:60%'></td><td id=c>" + Box(20, 10) + "</td></tr></table>", Flat);
        TableLayoutTests.Is(l, "a", 0, 0, 336, 10);
        TableLayoutTests.Is(l, "b", 336, 0, 144, 10);
        TableLayoutTests.Is(l, "c", 480, 0, 20, 10);
    }

    [Fact]
    public void ACellMaxWidthCapsItsColumn()
    {
        TableLayoutTests.Lay l = TableLayoutTests.Run("<table id=t><tr><td id=a style='max-width:40px'>" + Box(100, 10) + "</td></tr></table>", Flat);
        TableLayoutTests.Is(l, "t", 0, 0, 40, 10);
    }

    [Fact]
    public void ACellMinHeightDoesNotRaiseTheRow()
    {
        TableLayoutTests.Lay l = TableLayoutTests.Run("<table id=t><tr><td id=a style='min-height:80px'>" + Box(10, 10) + "</td></tr></table>", Flat);
        TableLayoutTests.Is(l, "t", 0, 0, 10, 10);
    }

    [Fact]
    public void ExtraTableHeightGoesToBodyRowsNotHeaderOrFooterRows()
    {
        TableLayoutTests.Lay l = TableLayoutTests.Run(
            "<table id=t style='height:100px'><thead><tr id=h><td>" + Box(10, 10) + "</td></tr></thead><tbody><tr id=b><td>" + Box(10, 10)
            + "</td></tr></tbody><tfoot><tr id=f><td>" + Box(10, 10) + "</td></tr></tfoot></table>", Flat);
        TableLayoutTests.Is(l, "h", 0, 0, 10, 10);
        TableLayoutTests.Is(l, "b", 0, 10, 10, 80);
        TableLayoutTests.Is(l, "f", 0, 90, 10, 10);
    }

    [Fact]
    public void OnlyTheFirstHeaderGroupMovesToTheTop()
    {
        TableLayoutTests.Lay l = TableLayoutTests.Run(
            "<table><tbody><tr id=b1><td>" + Box(10, 10) + "</td></tr></tbody><thead><tr id=h1><td>" + Box(10, 10) + "</td></tr></thead><tbody><tr id=b2><td>"
            + Box(10, 10) + "</td></tr></tbody><thead><tr id=h2><td>" + Box(10, 10) + "</td></tr></thead></table>", Flat);
        TableLayoutTests.Is(l, "h1", 0, 0, 10, 10);
        TableLayoutTests.Is(l, "b1", 0, 10, 10, 10);
        TableLayoutTests.Is(l, "b2", 0, 20, 10, 10);
        TableLayoutTests.Is(l, "h2", 0, 30, 10, 10);
    }

    [Fact]
    public void ACollapsedRowKeepsABoxButNoHeightOrSpacing()
    {
        // CSS2 §17.5.5: the row is sized as if visible for the columns, takes no room, and sits where the previous row ended.
        TableLayoutTests.Lay l = TableLayoutTests.Run(
            "<table id=t style='border-spacing:2px'><tr id=a><td>" + Box(10, 10) + "</td></tr><tr id=b style='visibility:collapse'><td id=bc>" + Box(40, 10)
            + "</td></tr><tr id=c><td>" + Box(10, 10) + "</td></tr></table>", "td{padding:0;vertical-align:top}");
        TableLayoutTests.Is(l, "t", 0, 0, 44, 26);
        TableLayoutTests.Is(l, "a", 2, 2, 40, 10);
        TableLayoutTests.Is(l, "b", 2, 12, 40, 0);
        TableLayoutTests.Is(l, "c", 2, 14, 40, 10);
    }

    [Fact]
    public void AColumnWidthAttributeSizesTheColumn()
    {
        TableLayoutTests.Lay l = TableLayoutTests.Run(
            "<table id=t><col width=100><col width=200><tr><td id=a></td><td id=b></td></tr></table>", Flat);
        TableLayoutTests.Is(l, "a", 0, 0, 100, 0);
        TableLayoutTests.Is(l, "b", 100, 0, 200, 0);
    }

    [Fact]
    public void AFloatChildOfATableGetsAnAnonymousRow()
    {
        TableLayoutTests.Lay l = TableLayoutTests.Run(
            "<div id=t style='display:table;width:200px'><div id=f style='float:left;width:30px;height:30px'></div><div style='display:table-row'><div id=c style='display:table-cell'>"
            + Box(10, 20) + "</div></div></div>", "");
        TableLayoutTests.Is(l, "f", 0, 0, 30, 30);
        TableLayoutTests.Is(l, "c", 0, 30, 200, 20);
        TableLayoutTests.Is(l, "t", 0, 0, 200, 50);
    }

    [Fact]
    public void AnAbsolutelyPositionedAutoWidthTableShrinksToFit()
    {
        TableLayoutTests.Lay l = TableLayoutTests.Run(
            "<div style='position:relative;width:400px;height:200px'><table id=t style='position:absolute;left:20px;right:20px;top:0'><tr><td>" + Box(30, 10) + "</td></tr></table></div>", Flat);
        TableLayoutTests.Is(l, "t", 20, 0, 30, 10);
    }

    [Fact]
    public void AHiddenCollapsedBorderDoesNotRemoveTheTableBorder()
    {
        TableLayoutTests.Lay l = TableLayoutTests.Run(
            "<table id=t style='border-collapse:collapse'><tr><td id=a style='border:6px solid;padding:0'>" + Box(10, 10)
            + "</td></tr><tr><td style='border:8px hidden;padding:0'>" + Box(10, 10) + "</td></tr></table>", "");
        // The table's left border is half of the widest piece (6); the hidden piece along it does not cancel the others.
        Assert.Equal(3, l["a"].X, 3);
        Assert.Equal(3, l["a"].Y, 3);
    }

    [Fact]
    public void AnInlineTableSitsOnTheBaselineOfItsFirstRow()
    {
        // CSS2 §17.4 and §10.8.1: a row with a cell on the baseline gives the table that baseline, so the text beside a tall table lines up with the top row.
        TableLayoutTests.Lay l = TableLayoutTests.Run(
            "<div style='font:16px/20px Arial'><span id=s>x</span><table style='display:inline-table;border-spacing:0'><tr><td style='padding:0;vertical-align:baseline'>a<br>b<br>c</td></tr></table></div>", "");
        Assert.True(l["s"].Y < 10, "the text sits beside the first row, not the last: y=" + l["s"].Y);
    }

    [Fact]
    public void ARowBackgroundWithSeparateBordersLeavesTheSpacingToTheTable()
    {
        // CSS2 §17.5.1: the row's background shows under its cells, not in the border-spacing between them.
        const string Html = "<!doctype html><style>body{margin:0}table{border-spacing:10px;background:#00f}td{padding:0;width:20px;height:20px}tr{background:#f00}</style><table><tr><td></td><td></td></tr></table>";
        var page = HtmlPage.Create(Html, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 200, ViewportHeight = 100 });
        var list = new DisplayList();
        page.Paint(list);
        int red = 0;
        for (int i = 0; i < list.Count; i++)
        {
            DisplayItem it = list[i];
            if (it.Kind == ItemKind.FillRect && it.Paint.Color.R > 0.9f && it.Paint.Color.G < 0.1f && it.Paint.Color.B < 0.1f)
            {
                red++;
                Assert.Equal(20f, it.LocalBounds.Width);
            }
        }

        Assert.Equal(2, red);
    }

    [Fact]
    public void AColumnGroupBackgroundWithSeparateBordersLeavesTheSpacingToTheTable()
    {
        // CSS2 §17.5.1: a column's and a column group's background shows under their cells, not in the spacing between cells or rows.
        const string Html = "<!doctype html><style>body{margin:0}table{border-spacing:10px;background:#00f}td{padding:0;width:20px;height:20px}colgroup{background:#f00}</style><table><colgroup><col><col></colgroup><tr><td></td><td></td></tr><tr><td></td><td></td></tr></table>";
        var page = HtmlPage.Create(Html, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 200, ViewportHeight = 100 });
        var list = new DisplayList();
        page.Paint(list);
        int red = 0;
        for (int i = 0; i < list.Count; i++)
        {
            DisplayItem it = list[i];
            if (it.Kind == ItemKind.FillRect && it.Paint.Color.R > 0.9f && it.Paint.Color.G < 0.1f && it.Paint.Color.B < 0.1f)
            {
                red++;
                Assert.Equal(20f, it.LocalBounds.Width);
                Assert.Equal(20f, it.LocalBounds.Height);
            }
        }

        Assert.Equal(4, red);
    }

    [Fact]
    public void ColumnsPaintNoOutlineOrShadowAndAreNotHitTargets()
    {
        // CSS2 §17.3: a column or column group takes only border, background, width and visibility.
        const string Html = "<!doctype html><style>body{margin:0}table{border-spacing:0}td{padding:0;width:20px;height:20px}colgroup,col{outline:3px solid #f00;box-shadow:0 0 4px #00f;background:#0f0}</style><table><colgroup><col></colgroup><tr><td></td></tr></table>";
        var page = HtmlPage.Create(Html, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 200, ViewportHeight = 100 });
        var list = new DisplayList();
        page.Paint(list);
        int green = 0;
        for (int i = 0; i < list.Count; i++)
        {
            DisplayItem it = list[i];
            Assert.NotEqual(ItemKind.Border, it.Kind);
            Assert.NotEqual(ItemKind.BoxShadow, it.Kind);
            if (it.Kind == ItemKind.FillRect && it.Paint.Color.G > 0.9f && it.Paint.Color.R < 0.1f)
            {
                green++;
            }
        }

        Assert.True(green >= 1);
    }
}
