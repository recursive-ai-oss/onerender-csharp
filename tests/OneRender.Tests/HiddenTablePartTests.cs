using OneRender.Image;
using OneRender.Interaction;
using OneRender.TestSupport;
using Xunit;

namespace OneRender.Tests;

/// <summary>The hidden attribute on table rows and row groups.</summary>
public class HiddenTablePartTests
{
    [Theory]
    [InlineData("<tr hidden><td>x</td></tr>", 0)]
    [InlineData("<tr hidden style='display:table-row'><td>x</td></tr>", 20)]
    [InlineData("<tr hidden=until-found style='display:block'><td style='display:block;content-visibility:visible'>x</td></tr>", 0)] // the row skips its contents and is sized as empty
    public void AHiddenRowIsNotRenderedUnlessItIsGivenADisplay(string row, double height)
    {
        InteractivePage p = InteractivePage.Create("<!DOCTYPE html><style>table{border-spacing:0;font:12px/20px sans-serif}td{padding:0}</style><table id=t>" + row + "</table>",
            new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 300 });
        Assert.Equal(height, p.Layout.GetBoundingClientRect(p.Page.Document.GetElementById("t")).Height);
    }
}
