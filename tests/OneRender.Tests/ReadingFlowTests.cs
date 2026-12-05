using System.Linq;
using OneRender.Interaction;
using RecursiveAI.OneHtml;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// CSS Display 4 section 5: <c>reading-flow</c> and <c>reading-order</c> put the children of a container in the order sequential focus
/// navigation visits them. The markup follows the shapes the shadow-dom focus-navigation tests use.
/// </summary>
public class ReadingFlowTests
{
    private static string[] Order(string html) => Order(Ix.Page(html));

    private static string[] Order(InteractivePage p) => p.GetTabOrder().Select(n => Ix.IdOf(n)).ToArray();

    private const string Grid = "<style>.g{display:grid;reading-flow:grid-order}</style>";

    [Fact]
    public void NormalKeepsTreeOrderAndIgnoresReadingOrder()
    {
        Assert.Equal(["a", "b", "c"], Order("<div style='display:grid'><button id=a style='order:2;reading-order:1'></button><button id=b style='order:1;reading-order:-1'></button><button id=c></button></div>"));
    }

    [Fact]
    public void GridOrderFollowsTheOrderProperty()
    {
        Assert.Equal(["b", "c", "a"], Order(Grid + "<div class=g><button id=a style='order:3'></button><button id=b style='order:1'></button><button id=c style='order:2'></button></div>"));
    }

    [Fact]
    public void ReadingOrderGroupsComeBeforeTheKeyword()
    {
        // Ordinal groups first (-1, 0, 6); inside one group the keyword decides.
        Assert.Equal(["b3", "b5", "b4", "b6", "b1", "b2"], Order(
            "<style>.g{display:grid;grid-template-columns:repeat(3,150px);grid-auto-flow:dense;reading-flow:grid-rows}</style><div class=g>"
            + "<button id=b1 style='order:2;reading-order:2'></button><button id=b2 style='order:-1;reading-order:6'></button>"
            + "<button id=b3 style='order:1;reading-order:-1'></button><button id=b4 style='order:-2;reading-order:2'></button>"
            + "<button id=b5 style='order:0;reading-order:0'></button><button id=b6 style='order:-1;reading-order:2'></button></div>"));
    }

    [Fact]
    public void SourceOrderAppliesToBlockFlexAndGridContainersButNotInline()
    {
        const string items = "<button id=a style='reading-order:1'></button><button id=b style='reading-order:-1'></button><button id=c></button>";
        Assert.Equal(["b", "c", "a"], Order("<div style='reading-flow:source-order'>" + items + "</div>"));
        Assert.Equal(["b", "c", "a"], Order("<div style='display:flex;reading-flow:source-order'>" + items + "</div>"));
        Assert.Equal(["a", "b", "c"], Order("<div style='display:inline;reading-flow:source-order'>" + items + "</div>"));
    }

    [Fact]
    public void FlexFlowUsesOrder()
    {
        Assert.Equal(["c", "a", "b"], Order("<div style='display:flex;reading-flow:flex-flow'><button id=a></button><button id=b></button><button id=c style='order:-1'></button></div>"));
    }

    [Fact]
    public void FlexVisualFollowsThePlacementOnTheScreen()
    {
        Assert.Equal(["c", "b", "a"], Order("<div style='display:flex;flex-direction:row-reverse;reading-flow:flex-visual'><button id=a></button><button id=b></button><button id=c></button></div>"));
        Assert.Equal(["c", "b", "a"], Order("<div style='display:flex;flex-direction:row-reverse;direction:rtl;reading-flow:flex-visual'><button id=a></button><button id=b></button><button id=c></button></div>"));
    }

    [Fact]
    public void GridRowsAndColumnsFollowTheAreas()
    {
        const string css = "<style>.g{display:grid;grid-template-columns:repeat(3,150px);grid-template-areas:'d b b' 'c c a'}"
            + ".a{grid-area:a}.b{grid-area:b}.c{grid-area:c}.d{grid-area:d}</style>";
        const string items = "<button class=a id=a></button><button class=b id=b></button><button class=c id=c></button><button class=d id=d></button>";
        Assert.Equal(["d", "b", "c", "a"], Order(css + "<div class=g style='reading-flow:grid-rows'>" + items + "</div>"));
        Assert.Equal(["d", "c", "b", "a"], Order(css + "<div class=g style='reading-flow:grid-columns'>" + items + "</div>"));
    }

    [Fact]
    public void ADisplayContentsElementTakesTheKeyOfItsFirstItem()
    {
        Assert.Equal(["order1", "order2", "order4", "order3"], Order(Grid
            + "<div class=g><div style='display:contents'><button id=order3 style='order:3'></button><button id=order1 style='order:1'></button>"
            + "<div style='display:contents'><button id=order4 style='order:4'></button><button id=order2 style='order:2'></button></div></div></div>"));

        // The contents element itself is visited before what it holds.
        Assert.Equal(["c1", "c3", "d1", "d3", "a1", "a3"], Order(Grid
            + "<div class=g><div id=a1 style='display:contents' tabindex=0><button id=a3 style='order:4'></button></div>"
            + "<div id=c1 style='display:contents' tabindex=0><button id=c3 style='order:1'></button></div>"
            + "<div id=d1 style='display:contents' tabindex=0><button id=d3 style='order:2'></button></div></div>"));
    }

    [Fact]
    public void OutOfFlowItemsComeLast()
    {
        Assert.Equal(["f", "e", "c", "d", "a", "b"], Order(Grid
            + "<div class=g><div style='order:2;reading-order:1;position:absolute'><button id=a></button><button id=b></button></div>"
            + "<div style='order:2;position:absolute'><button id=c></button><button id=d></button></div>"
            + "<div style='order:3'><button id=e></button></div><div style='order:1'><button id=f></button></div></div>"));
    }

    [Fact]
    public void NestedContainersOrderTheirOwnItems()
    {
        Assert.Equal(["w", "d3", "b3a", "b3b", "d2", "b2", "d1", "b1a", "b1b"], Order(Grid
            + "<div class=g id=w tabindex=0><div style='order:2' id=d1 tabindex=0>1<button id=b1a style='order:3'></button><button id=b1b></button></div>"
            + "<div id=d2 tabindex=0>2<button id=b2></button></div>"
            + "<div id=d3 style='order:-1' tabindex=0>3<button id=b3a style='order:2'></button><button id=b3b></button></div></div>"));
    }

    [Fact]
    public void SlotsGiveTheirAssignedNodesToTheContainer()
    {
        // The slot has no box (display: contents), so the slotted buttons sort among the container's own items.
        Assert.Equal(["o1", "o2", "o3", "o4", "o5"], Order(Grid
            + "<span id=host><template shadowrootmode=open><style>.w{display:grid;reading-flow:grid-order}</style>"
            + "<div class=w><button id=o4 style='order:4'></button><slot style='order:10'></slot><button id=o2 style='order:2'></button></div></template>"
            + "<button id=o5 style='order:5'></button><button id=o1 style='order:1'></button><button id=o3 style='order:3'></button></span>"));
    }

    [Fact]
    public void PositiveTabindexDoesNotLiftAnItemOutOfTheReadingOrderButOrdersWhatIsInsideOne()
    {
        // The container is a scope: c has tabindex 1 and still comes where its order puts it. Inside item h, the positive value goes first.
        Assert.Equal(["b", "a", "c"], Order(Grid + "<div class=g><button id=a style='order:2'></button><button id=b style='order:1'></button><button id=c tabindex=1 style='order:3'></button></div>"));
        Assert.Equal(["h", "h2", "h1"], Order(Grid + "<div class=g><div id=h tabindex=0><button id=h1></button><button id=h2 tabindex=1></button></div></div>"));
    }

    [Fact]
    public void ElementsOutsideAnyContainerKeepTheOrderHtmlGives()
    {
        Assert.Equal(["p", "x", "b", "a", "y"], Order(Grid + "<button id=x></button><div class=g><button id=a style='order:2'></button><button id=b style='order:1'></button></div><button id=y></button><button id=p tabindex=1></button>"));
    }

    [Fact]
    public void AScrollerWithAScrollMarkerGroupIsFocusableAndComesFirst()
    {
        // CSS Overflow 5 section 3.2, and the carousel reading-flow case: the scroller, then its items in grid order.
        Assert.Equal(["s", "c", "a", "b"], Order("<style>#s{width:120px;height:100px;overflow-x:auto;scroll-marker-group:before;display:grid;grid-auto-flow:column;reading-flow:grid-order}</style>"
            + "<div id=s><div id=a tabindex=0 style='order:2'></div><div id=b tabindex=0 style='order:3'></div><div id=c tabindex=0 style='order:1'></div></div>"));
        Assert.Equal(["a"], Order("<div style='width:50px;height:50px;overflow:auto'><div id=a tabindex=0></div></div>"));
    }
}
