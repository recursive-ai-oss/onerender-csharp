using OneRender.Image;
using OneRender.Interaction;
using OneRender.Layout;
using RecursiveAI.OneHtml;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// Table box edges the CSS 2 table model leaves to the implementation: where group borders lie, what a collapsed row group occupies,
/// where an inline-table and an inline-block holding a table sit on a line, and the image presentational hints of HTML section 15.4.3.
/// </summary>
public class TableBoxBehaviorTests
{
    private const string Head = "<!DOCTYPE html><html><head><style>html,body{margin:0}body{font:10px/1 Liberation Mono}td{padding:0}.m{display:inline-block;width:1px;height:0}</style></head><body>";

    private static InteractivePage Open(string body) =>
        InteractivePage.Create(Head + body + "</body></html>",
            new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 600, ViewportHeight = 400, Scrollbars = ScrollbarMode.Hidden });

    private static Rect Box(InteractivePage p, string id) => p.Layout.GetBoundingClientRect(p.Page.Document.GetElementById(id));

    [Fact]
    public void ColumnGroupBordersLieOnTheOuterEdgesOfItsColumnsOnly()
    {
        // CSS2 section 17.6.2.1: the group's 4 px side borders are the table's outer edges, so the edge between its two columns has no border
        // and each 12 px column gets only its outer half-border (2 px).
        InteractivePage p = Open("<table style='border-collapse:collapse'><colgroup style='border:4px solid #a00'><col><col></colgroup><tr><td id=a>ab</td><td id=b>cd</td></tr></table>");
        Assert.Equal(14, Box(p, "a").Width, 2);
        Assert.Equal(14, Box(p, "b").Width, 2);
    }

    [Fact]
    public void ACollapsedRowGroupIsOneEmptyRowThatKeepsItsSpacing()
    {
        // CSS2 section 17.5.5: the collapsed group takes no height, but its place in the row sequence keeps the spacing around it (2 px).
        InteractivePage p = Open("<table id=t><thead id=h style='visibility:collapse'><tr><td>one</td></tr><tr><td>two</td></tr></thead><tbody id=b><tr><td id=c>three</td></tr></tbody></table>");
        Rect head = Box(p, "h"), body = Box(p, "b");
        Assert.Equal(0, head.Height, 3);
        Assert.Equal(body.Width, head.Width, 3);
        Assert.Equal(2, head.Y, 3);
        Assert.Equal(4, body.Y, 3);
        Assert.Equal(2 + 0 + 2 + 10 + 2, Box(p, "t").Height, 3);
    }

    [Theory]
    [InlineData("left", 10)]
    [InlineData("right", 280)]
    public void ImageHspaceAddsMarginBesideAFloatingImage(string align, int x)
    {
        // HTML section 15.4.3: hspace is the left and right margin, and align=left or right floats the image.
        InteractivePage p = Open("<div style='width:300px'><img id=i width=10 height=10 hspace=10 align=" + align + "></div>");
        Assert.Equal(x, Box(p, "i").X, 3);
    }

    [Fact]
    public void ImageAlignBottomKeepsTheBaseline()
    {
        // HTML section 15.4.3: align=bottom maps to vertical-align: baseline, so it sits as an image with no align does.
        InteractivePage p = Open("<p>a<img id=i width=20 height=20 align=bottom>b<img id=j width=20 height=20></p>");
        Assert.Equal(Box(p, "j").Y, Box(p, "i").Y, 3);
    }

    [Fact]
    public void AnInlineTableSitsOnTheBottomOfItsFirstRowsContent()
    {
        // Spacing 2, cell padding 1 and a 10 px line: the content box ends 2 + 1 + 10 = 13 px under the table's top, and that is its baseline.
        InteractivePage p = Open("<span id=m class=m></span><table id=t style='display:inline-table;border-spacing:2px'><tr><td style='padding:1px 1px 6px'>x</td></tr></table>");
        Assert.Equal(Box(p, "t").Y + 13, Box(p, "m").Y, 3);
    }

    [Fact]
    public void AnInlineBlockHoldingOnlyATableSitsOnItsBottomEdge()
    {
        // CSS2 section 10.8.1: an inline-block takes its last line box's baseline, a table has no line box, so the bottom margin edge is used.
        InteractivePage p = Open("<span id=m class=m></span><div id=b style='display:inline-block'><table><tr><td>x</td></tr></table></div>");
        Rect b = Box(p, "b");
        Assert.Equal(b.Y + b.Height, Box(p, "m").Y, 3);
    }
}
