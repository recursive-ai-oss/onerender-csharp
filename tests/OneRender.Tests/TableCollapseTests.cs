using OneRender.Image;
using OneRender.Interaction;
using RecursiveAI.OneHtml;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// Table geometry the script-visible way: collapsed rows, columns and groups (CSS Tables 3 section 3.6, CSS2 section 17.5.5), fixed layout with
/// sizing keywords, empty tables, row group heights, column group widths and replaced elements given a table display.
/// </summary>
public class TableCollapseTests
{
    private const string Head = "<!DOCTYPE html><html><head><style>html,body{margin:0}body{font:10px/1 Liberation Mono}" +
        "x-table{display:table}x-colgroup{display:table-column-group}x-col{display:table-column}x-tbody{display:table-row-group}" +
        "x-tr{display:table-row}x-td{display:table-cell}</style></head><body>";

    private static InteractivePage Open(string body, int w = 600, int h = 600) =>
        InteractivePage.Create(Head + body + "</body></html>",
            new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = w, ViewportHeight = h, Scrollbars = ScrollbarMode.Hidden });

    private static Node Id(InteractivePage p, string id) => p.Page.Document.GetElementById(id);

    private const string BlockCss = "<style>x-table{border:5px solid black}x-table span{display:inline-block;vertical-align:top;background:lime;margin:3px;height:100px;width:100px}</style>";

    private static string ColumnTable(string id, string colgroup) =>
        "<x-table id=" + id + ">" + colgroup + "<x-tbody><x-tr><x-td><span>row 1</span></x-td><x-td><span></span></x-td></x-tr>" +
        "<x-tr><x-td><span>row 2</span></x-td><x-td><span></span></x-td></x-tr>" +
        "<x-tr><x-td><span>row 3</span></x-td><x-td><span style='height:50px'></span></x-td></x-tr></x-tbody></x-table>";

    [Fact]
    public void CollapsingAColumnChangesTheTableWidthButNotItsHeight()
    {
        // CSS2 section 17.5.5: the cells of a collapsed column still make the rows as tall as they would be.
        InteractivePage p = Open(BlockCss + ColumnTable("one", "") + ColumnTable("two", "<x-colgroup style='visibility:collapse'></x-colgroup>"));
        Assert.Equal(p.Layout.OffsetHeight(Id(p, "one")), p.Layout.OffsetHeight(Id(p, "two")));
        Assert.Equal(116, p.Layout.OffsetWidth(Id(p, "two")));
    }

    [Fact]
    public void ASpanningCellDoesNotKeepACollapsedColumnOpen()
    {
        string cell = "<td><div style='width:10px;height:10px'></div></td>";
        InteractivePage p = Open("<style>td{padding:0}</style><table id=t style='border-spacing:0'><col><col style='visibility:collapse'><col>" +
            "<tr>" + cell + cell + cell + "</tr><tr>" + cell + cell + cell + "</tr><tr>" + cell + cell + cell + "</tr>" +
            "<tr><td colspan=3><div style='width:30px;height:10px'></div></td></tr></table>");
        Assert.Equal(40, p.Layout.OffsetHeight(Id(p, "t")));
        Assert.Equal(20, p.Layout.OffsetWidth(Id(p, "t")));
    }

    [Fact]
    public void ACollapsedRowTakesItsHeightOutOfAFixedHeightTable()
    {
        InteractivePage p = Open("<style>table{background:red}td{background:green;padding:0}</style><table id=t style='height:150px;border-spacing:0'>" +
            "<tr><td style='width:50px'>a</td></tr><tr style='visibility:collapse'><td style='width:100px'>hello</td></tr><tr><td>b</td></tr></table>");
        Assert.Equal(100, p.Layout.OffsetWidth(Id(p, "t")));
        Assert.Equal(100, p.Layout.OffsetHeight(Id(p, "t")));
    }

    [Fact]
    public void CollapsedRowsAndGroupsAddNothingToTheScrollableOverflow()
    {
        string cells = "<td></td><td></td>";
        InteractivePage p = Open("<style>table{border-spacing:0}td{width:50px;height:50px;padding:0}</style>" +
            "<div id=row style='overflow-y:auto;width:200px;height:100px;border:1px solid black'><table><tbody><tr>" + cells + "</tr><tr>" + cells + "</tr><tr style='visibility:collapse'>" + cells + "</tr></tbody></table></div>" +
            "<div id=section style='overflow-y:auto;width:200px;height:50px;border:1px solid black'><table><thead><tr>" + cells + "</tr></thead><tbody style='visibility:collapse'><tr>" + cells + "</tr><tr>" + cells + "</tr></tbody></table></div>");
        Assert.Equal(100, p.Layout.ScrollHeight(Id(p, "row")));
        Assert.Equal(50, p.Layout.ScrollHeight(Id(p, "section")));
    }

    [Fact]
    public void ARowAndASpanningColumnCollapseWithoutShrinkingTheRowsThatRemain()
    {
        string d(int w, int h) => "<div style='width:" + w + "px;height:" + h + "px'></div>";
        InteractivePage p = Open("<style>td{padding:0}</style><table id=t style='border-spacing:0'><col><col><col span=2 style='visibility:collapse'>" +
            "<tr><td>" + d(25, 25) + "</td><td>" + d(20, 20) + "</td><td>" + d(15, 15) + "</td><td>" + d(10, 10) + "</td></tr>" +
            "<tr><td rowspan=2 colspan=3>" + d(45, 25) + "</td><td>" + d(10, 10) + "</td></tr>" +
            "<tr style='visibility:collapse'><td>" + d(70, 40) + "</td></tr></table>");
        Assert.Equal(45, p.Layout.OffsetWidth(Id(p, "t")));
        Assert.Equal(35, p.Layout.OffsetHeight(Id(p, "t")));
    }

    [Fact]
    public void ACollapsedRowInsideARowspanLeavesTheOtherRowsAsTheyWere()
    {
        const string css = "<style>table{border-spacing:0;border-collapse:collapse}td{border:1px solid blue;padding:5px}</style>";
        string rows(string a, string b) => "<tr id=" + a + "><td rowspan=5>B<br>B<br>B<br>B<br>B</td></tr><tr id=" + a + "1><td>aaaa</td></tr><tr" + b + "><td>bbbb</td></tr>" +
            "<tr id=" + a + "3><td>cccc</td></tr><tr id=" + a + "4><td>dddd</td></tr>";
        InteractivePage p = Open(css + "<table id=one>" + rows("r", " id=rb") + "</table><table id=two>" + rows("s", " id=sb style='visibility:collapse'") + "</table>");
        Assert.Equal(p.Layout.OffsetWidth(Id(p, "one")), p.Layout.OffsetWidth(Id(p, "two")));
        Assert.Equal(p.Layout.OffsetHeight(Id(p, "r4")), p.Layout.OffsetHeight(Id(p, "s4")));
        Assert.Equal(p.Layout.OffsetHeight(Id(p, "r3")), p.Layout.OffsetHeight(Id(p, "s3")));
        Assert.Equal(p.Layout.OffsetHeight(Id(p, "r1")), p.Layout.OffsetHeight(Id(p, "s1")));
        Assert.Equal(0, p.Layout.OffsetHeight(Id(p, "sb")));
    }

    [Theory]
    [InlineData("10px")]
    [InlineData("100%")]
    [InlineData("calc(10px + 100%)")]
    [InlineData("min-content")]
    [InlineData("fit-content")]
    [InlineData("stretch")]
    public void FixedLayoutAppliesToEveryTableWidthButAutoAndMaxContent(string width)
    {
        // CSS Tables 3 section 3.6: table-layout: fixed applies unless the inline size is auto or max-content.
        InteractivePage p = Open("<style>x-table{table-layout:fixed;border-spacing:0}x-td:first-child{padding:0;width:50px;height:50px}" +
            "x-td+x-td{padding:0;height:50px}x-td>div{width:100px}</style><div style='width:0'><x-table id=t style='width:" + width + "'><x-tr><x-td><div></div></x-td><x-td></x-td></x-tr></x-table></div>");
        Assert.Equal(50, p.Layout.OffsetWidth(Id(p, "t")));
    }

    [Fact]
    public void AutoAndMaxContentWidthsKeepTheAutoLayout()
    {
        foreach (string width in new[] { "auto", "max-content" })
        {
            InteractivePage p = Open("<style>x-table{table-layout:fixed;border-spacing:0}x-td:first-child{padding:0;width:50px;height:50px}" +
                "x-td+x-td{padding:0;height:50px}x-td>div{width:100px}</style><div style='width:0'><x-table id=t style='width:" + width + "'><x-tr><x-td><div></div></x-td><x-td></x-td></x-tr></x-table></div>");
            Assert.Equal(100, p.Layout.OffsetWidth(Id(p, "t")));
        }
    }

    [Fact]
    public void ATableWithNoRowIgnoresItsColumnElements()
    {
        InteractivePage p = Open("<x-table id=t style='min-width:50px;height:50px;background:blue'><x-col style='width:100px'></x-col><x-col style='width:100px'></x-col></x-table>" +
            "<x-table id=u style='min-width:50px;height:50px'><x-col style='width:100px'></x-col><x-col style='width:100px'></x-col><x-tr style='height:100px'></x-tr></x-table>");
        Assert.Equal(50, p.Layout.OffsetWidth(Id(p, "t")));
        Assert.Equal(200, p.Layout.OffsetWidth(Id(p, "u")));
    }

    [Fact]
    public void AnEmptyRowGroupIsAnEmptyBoxAtTheSpacing()
    {
        InteractivePage p = Open("<x-table id=t style='border-spacing:10px;position:relative'><x-tbody id=a></x-tbody><x-tbody id=b><x-tr><x-td style='padding:50px'></x-td></x-tr></x-tbody></x-table>");
        Assert.Equal(120, p.Layout.OffsetWidth(Id(p, "t")));
        Assert.Equal(120, p.Layout.OffsetHeight(Id(p, "t")));
        Assert.Equal(0, p.Layout.OffsetWidth(Id(p, "a")));
        Assert.Equal(0, p.Layout.OffsetHeight(Id(p, "a")));
        Assert.Equal(10, p.Layout.OffsetLeft(Id(p, "a")));
        Assert.Equal(10, p.Layout.OffsetTop(Id(p, "a")));
        Assert.Equal(100, p.Layout.OffsetWidth(Id(p, "b")));
        Assert.Equal(100, p.Layout.OffsetHeight(Id(p, "b")));
    }

    [Theory]
    [InlineData("<tbody style='height:1px'><tr style='height:10px'><td style='height:1px'></td></tr></tbody>")]
    [InlineData("<tbody style='height:10px'><tr style='height:1px'><td style='height:1px'></td></tr></tbody>")]
    [InlineData("<tbody style='height:1px'><tr style='height:1px'><td style='height:10px'></td></tr></tbody>")]
    [InlineData("<tbody style='height:10px'><tr><td style='height:1px'></td></tr></tbody>")]
    public void ARowGroupsHeightIsAMinimumForItsRows(string body)
    {
        InteractivePage p = Open("<table id=t cellspacing=0 cellpadding=0>" + body + "</table>");
        Assert.Equal(10, p.Layout.OffsetHeight(Id(p, "t")));
    }

    [Theory]
    [InlineData("<colgroup style='width:1px'><col style='width:10px'></colgroup><tr><td style='width:1px'></td></tr>", 10)]
    [InlineData("<colgroup style='width:10px'><col style='width:1px'></colgroup><tr><td style='width:1px'></td></tr>", 1)]
    [InlineData("<colgroup style='width:1px'><col style='width:1px'></colgroup><tr><td style='width:10px'></td></tr>", 10)]
    [InlineData("<colgroup style='width:10px'><col></colgroup><tr><td style='width:1px'></td></tr>", 10)]
    public void AColumnWithoutAWidthTakesItsGroupsWidth(string body, int width)
    {
        InteractivePage p = Open("<table id=t cellspacing=0 cellpadding=0>" + body + "</table>");
        Assert.Equal(width, p.Layout.OffsetWidth(Id(p, "t")));
    }

    [Theory]
    [InlineData("table-row")]
    [InlineData("table-cell")]
    [InlineData("table-column")]
    [InlineData("table-row-group")]
    [InlineData("table-caption")]
    public void AControlWithATableInternalDisplayIsInlineInsideATable(string display)
    {
        // CSS Display 3 section 2.7: a replaced element (a form control here) with a table-internal display is handled as inline.
        InteractivePage p = Open("<style>input{width:100px}x-table{display:table;width:400px;border-spacing:10px}</style><div><x-table><x-tr><x-td><input id=a style='display:inline'></x-td></x-tr><input id=b style='display:" + display + "'></x-table></div>");
        Assert.Equal(p.Layout.GetBoundingClientRect(Id(p, "a")).Width, p.Layout.GetBoundingClientRect(Id(p, "b")).Width, 3);
    }
}

public class TmpProbe
{
    [Fact]
    public void Probe()
    {
        var p = InteractivePage.Create("<!DOCTYPE html><style>html,body{margin:0}input{appearance:none;box-sizing:content-box;width:100px;height:100px;border:5px solid;padding-inline:20px;padding-block:10px;font:10px/1 Liberation Mono}#v{writing-mode:vertical-rl}</style><input id=h><input id=v>", new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 600, ViewportHeight = 600, Scrollbars = ScrollbarMode.Hidden });
        var sb = new System.Text.StringBuilder();
        foreach (string id in new[] { "h", "v" })
        {
            Node n = p.Page.Document.GetElementById(id);
            sb.Append(id).Append(" box ").Append(p.Layout.GetBoundingClientRect(n)).Append(" cl ").Append(p.Layout.ClientLeft(n)).Append(' ').Append(p.Layout.ClientTop(n)).Append(' ').Append(p.Layout.ClientWidth(n)).Append('x').Append(p.Layout.ClientHeight(n)).Append(" sc ").Append(p.Layout.ScrollWidth(n)).Append('x').Append(p.Layout.ScrollHeight(n)).Append(" pad ").Append(p.GetResolvedValue(n, "padding-top")).Append(' ').Append(p.GetResolvedValue(n, "padding-left")).Append(" \n");
        }

        Assert.Fail(sb.ToString());
    }
}
