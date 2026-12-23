using OneRender.Interaction;
using OneRender.TestSupport;
using Xunit;

namespace OneRender.Tests;

/// <summary>CSS Sizing 3 section 5.1: in the block axis the content keywords mean the content height, also on a flex container.</summary>
public class FlexContentKeywordHeightTests
{
    [Theory]
    [InlineData("max-height:min-content")]
    [InlineData("max-height:fit-content;flex-direction:row")]
    [InlineData("max-height:max-content;overflow:auto")]
    [InlineData("height:300px;max-height:min-content")]
    public void AContentKeywordMaximumLeavesAFlexContainerItsContent(string style)
    {
        InteractivePage p = Ix.Page("<div id=f style='display:flex;flex-direction:column;" + style + "'><div style='height:100px;width:10px'></div></div>", 600, 400);
        Assert.Equal(100, p.Layout.GetBoundingClientRect(Ix.Id(p, "f")).Height, 0.1);
    }

    [Fact]
    public void AContentKeywordMaximumLeavesAFlexItemItsContent()
    {
        InteractivePage p = Ix.Page("<div id=m style='display:flex;flex-direction:column'><div id=f style='display:flex;flex-direction:column;max-height:min-content;overflow:auto'><div style='height:100px'></div></div></div>", 600, 400);
        Assert.Equal(100, p.Layout.GetBoundingClientRect(Ix.Id(p, "f")).Height, 0.1);
        Assert.Equal(100, p.Layout.GetBoundingClientRect(Ix.Id(p, "m")).Height, 0.1);
    }
}
