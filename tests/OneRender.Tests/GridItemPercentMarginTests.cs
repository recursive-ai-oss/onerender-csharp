using OneRender.Interaction;
using OneRender.Image;
using OneRender.TestSupport;
using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace OneRender.Tests;

/// <summary>CSS Grid 2 section 6: a grid item's percentage margins are of its grid area, also as getComputedStyle reads them.</summary>
public class GridItemPercentMarginTests
{
    [Theory]
    [InlineData("margin-left")]
    [InlineData("margin-top")]
    public void TheUsedMarginIsOfTheColumnAndFollowsAnEdit(string property)
    {
        MutableDocument doc = MutableDocument.Parse("<!DOCTYPE html><body><div id=g style='display:grid;width:600px;grid-template-columns:100px 500px'><div id=a style='" + property + ":50%'></div></div>");
        InteractivePage p = InteractivePage.Create(doc, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 800, ViewportHeight = 600 });
        MutableNode grid = doc.Root.LastChild.LastChild.FirstChild;
        MutableNode item = grid.FirstChild;
        Assert.Equal("50px", p.GetResolvedValue(item, property));
        grid.SetAttribute("style", "display:grid;width:600px;grid-template-columns:200px 400px");
        p.Flush();
        Assert.Equal("100px", p.GetResolvedValue(item, property));
    }
}
