using OneRender.Interaction;
using OneRender.Tests.Support;
using Xunit;

namespace OneRender.Tests;

/// <summary>Flexbox section 8.3: only an item whose computed cross size is auto is stretched; a sizing keyword is not auto.</summary>
public class FlexStretchKeywordTests
{
    [Theory]
    [InlineData("height:fit-content", 30)]
    [InlineData("height:max-content", 30)]
    [InlineData("height:min-content", 30)]
    [InlineData("height:auto", 200)]
    public void ARowItemWithASizingKeywordKeepsItsContentHeight(string css, double expected)
    {
        InteractivePage p = Ix.Page("<div style='display:flex;height:200px'><div id=c style='" + css + "'><div style='height:30px'></div></div></div>", 600, 600);
        Assert.Equal(expected, p.Layout.GetBoundingClientRect(Ix.Id(p, "c")).Height);
    }

    [Theory]
    [InlineData("width:fit-content", 30)]
    [InlineData("width:max-content", 30)]
    [InlineData("width:auto", 200)]
    public void AColumnItemWithASizingKeywordKeepsItsContentWidth(string css, double expected)
    {
        InteractivePage p = Ix.Page("<div style='display:flex;flex-direction:column;width:200px'><div id=c style='" + css + "'><div style='width:30px;height:5px'></div></div></div>", 600, 600);
        Assert.Equal(expected, p.Layout.GetBoundingClientRect(Ix.Id(p, "c")).Width);
    }
}
