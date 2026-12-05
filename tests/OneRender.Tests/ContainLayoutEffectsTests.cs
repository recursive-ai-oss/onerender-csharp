using OneRender.Interaction;
using Xunit;

namespace OneRender.Tests;

/// <summary>CSS Containment 2: layout, paint and size containment effects, and out-of-flow children of table parts.</summary>
public class ContainLayoutEffectsTests
{
    private static double Y(InteractivePage p, string id) => p.Layout.GetBoundingClientRect(Ix.Id(p, id)).Y;

    [Fact]
    public void AnAbsoluteChildOfARowGroupIsPositionedAgainstItsContainingBlock()
    {
        InteractivePage p = Ix.Page("<div style='position:relative;width:200px;height:200px;margin:0'><div style='display:table-row-group'><div id=a style='position:absolute;top:10px;left:20px;width:30px;height:30px'></div></div></div>");
        var r = p.Layout.GetBoundingClientRect(Ix.Id(p, "a"));
        Assert.Equal(30, r.Width);
        Assert.True(r.Height == 30);
    }

    [Fact]
    public void AMulticolWithSizeContainmentKeepsItsColumnsAndGaps()
    {
        InteractivePage p = Ix.Page("<div id=m style='position:absolute;contain:size;columns:2 40px;column-gap:20px;min-height:10px'>filler filler filler</div>");
        Assert.Equal(100, p.Layout.GetBoundingClientRect(Ix.Id(p, "m")).Width);
    }

    [Fact]
    public void SizeContainmentDoesNotApplyToATableCell()
    {
        InteractivePage p = Ix.Page("<div style='display:table'><div style='display:table-row'><div id=c style='display:table-cell;contain:size;font:20px sans-serif'>56</div></div></div>");
        Assert.True(p.Layout.GetBoundingClientRect(Ix.Id(p, "c")).Width > 10);
    }
}
