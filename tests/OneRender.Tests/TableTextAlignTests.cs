using OneRender.Interaction;
using OneRender.TestSupport;
using Xunit;

namespace OneRender.Tests;

/// <summary>text-align computed on table cells (CSS Text 3 §6.1; the HTML rendering section gives th the centred default).</summary>
public class TableTextAlignTests
{
    private static string Align(string table, string css, string id)
    {
        InteractivePage p = Ix.Page(table, 400, 300, css);
        return p.GetResolvedValue(Ix.Id(p, id), "text-align")!;
    }

    private const string Table = "<table><thead><tr><th id=h1 scope=row>A</th><th id=h2>B</th><th id=h3>C</th></tr></thead><tbody><tr><td id=d1>1</td><td id=d2>2</td></tr></tbody></table>";

    [Fact]
    public void AnAuthorStartOnAHeaderCellStaysStart() =>
        Assert.Equal("start", Align(Table, "th{text-align:start}", "h1"));

    [Fact]
    public void AnAuthorEndOnAHeaderCellStaysEnd() =>
        Assert.Equal("end", Align(Table, "th{text-align:end}", "h1"));

    [Fact]
    public void AClassRuleStartOnAHeaderCellStaysStart() =>
        Assert.Equal("start", Align("<table><tr><th id=h class=c>A</th></tr></table>", ".c{text-align:start}", "h"));

    [Fact]
    public void TheDefaultHeaderCellIsCentered() => Assert.Equal("center", Align(Table, "", "h2"));

    [Fact]
    public void ACellInheritsAStartFromItsRow() =>
        Assert.Equal("start", Align(Table, "", "d1"));

    [Fact]
    public void AHeaderCellInsideACenteredTableTakesTheInheritedCenter() =>
        Assert.Equal("center", Align(Table, "table{text-align:center}", "h1"));

    [Fact]
    public void AHeaderCellInsideALeftTableKeepsLeft() =>
        Assert.Equal("left", Align(Table, "table{text-align:left}", "h1"));
}
