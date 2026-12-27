using OneRender.Interaction;
using RecursiveAI.OneHtml.Mutation;
using Xunit;
using static OneRender.Tests.StructuralEditEqualityTests;

namespace OneRender.Tests;

/// <summary>Grid and grid-lanes containers after edits, and where a multi-column context breaks them.</summary>
public class GridDynamicFragmentTests
{
    // The replaced item's percentage height resolves against a row that stretches to the grid's height, so a new grid height
    // has to reach the width the grid measured from the item.
    [Theory]
    [InlineData("inline-grid")]
    [InlineData("inline-grid-lanes")]
    public void AShrinkingGridMeasuresItsReplacedItemAgain(string display)
    {
        var md = MutableDocument.Parse("<!DOCTYPE html><body style='margin:0'><div id=outer style='height:200px;width:600px'>"
            + "<div id=grid style='display:" + display + ";width:min-content;height:100%'><canvas width=60 height=60 style='height:100%'></canvas></div></div>");
        InteractivePage page = InteractivePage.Create(md, Options());
        page.Flush();
        Find(md, "outer").SetAttribute("style", "height:100px;width:600px");
        AssertSameAsFresh(page, md, "shrunk");
        Assert.Equal(100, page.GetBoundingClientRect(Find(md, "grid")).Width, 6);
    }

    // The container's width comes from its content, so it is measured inside the relayout that follows the edit.
    [Fact]
    public void AnItemAppendedToShrinkToFitRowLanesIsLaidOut()
    {
        var md = MutableDocument.Parse("<!DOCTYPE html><body style='margin:0'><div id=lanes style='display:grid-lanes;grid-lanes-direction:row;"
            + "grid-template-rows:repeat(2,60px);gap:20px;width:max-content'><div style='width:40px'></div><div style='width:40px'></div></div>");
        InteractivePage page = InteractivePage.Create(md, Options());
        page.Flush();
        MutableNode item = md.CreateElement("div");
        item.SetAttribute("style", "width:30px");
        Find(md, "lanes").AppendChild(item);
        AssertSameAsFresh(page, md, "appended");
    }
}
