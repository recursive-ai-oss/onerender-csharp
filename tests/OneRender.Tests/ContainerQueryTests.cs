using OneRender.Layout;
using Xunit;

namespace OneRender.Tests;

/// <summary>CSS Conditional 5: the page measures its query containers and the cascade answers @container rules and cq units from those sizes.</summary>
public class ContainerQueryTests
{
    private static ElementBox[] Lay(string head, string body, int width = 800) =>
        [.. GeometryProbe.LayOut(
            "<!DOCTYPE html><html><head><style>body{margin:0;font:16px/20px Arial,sans-serif}" + head + "</style></head><body>" + body + "</body></html>",
            null, null, width, 600, OneRender.Image.FontProviders.CreateDefault(), ScrollbarMode.Hidden, null, default)];

    private static ElementBox Id(ElementBox[] boxes, string tag, int nth = 0)
    {
        foreach (ElementBox b in boxes)
        {
            if (b.Tag == tag && nth-- == 0)
            {
                return b;
            }
        }

        throw new InvalidOperationException("no " + tag);
    }

    [Theory]
    [InlineData(100, 400)]
    [InlineData(300, 50)]
    [InlineData(500, 20)]
    public void AnInlineSizeContainerAnswersWidthQueriesFromItsOwnWidth(int outer, int height)
    {
        ElementBox[] boxes = Lay(
            "#keg{container-type:inline-size}@container (max-width:200px){#t{height:400px}}@container (min-width:400px){#t{height:20px}}",
            "<div style='width:" + outer + "px'><div id=keg><div id=t><div style='height:50px'></div></div></div></div>");
        Assert.Equal(height, Id(boxes, "div", 1).Height, 3);
    }

    [Fact]
    public void ContainerUnitsResolveAgainstTheContentBoxOfTheNearestContainer()
    {
        ElementBox[] boxes = Lay(
            ".c{container-type:inline-size;width:400px;padding:0 20px}.i{width:50cqw;height:10px}",
            "<div class=c><div class=i></div></div>");
        Assert.Equal(200, Id(boxes, "div", 1).Width, 3);
    }

    [Fact]
    public void ASizeContainerAnswersHeightQueries()
    {
        ElementBox[] boxes = Lay(
            ".c{container-type:size;width:300px;height:120px}.i{width:10px;height:5px}@container (min-height:100px){.i{width:77px}}",
            "<div class=c><div class=i></div></div>");
        Assert.Equal(77, Id(boxes, "div", 1).Width, 3);
    }

    [Fact]
    public void AQueryThatChangesTheContainersOwnSizeSettlesWithoutLooping()
    {
        // The container's width does not depend on its content (inline-size containment), so the loop ends after one correction.
        ElementBox[] boxes = Lay(
            ".c{container-type:inline-size;width:50%}.i{height:10px}@container (min-width:300px){.i{height:90px}}",
            "<div class=c><div class=i></div></div>");
        Assert.Equal(90, Id(boxes, "div", 1).Height, 3);
    }

    private const string Rules = "#c{container-type:inline-size;width:50%}#t{height:10px}@container (min-width:300px){#t{height:90px}}";

    [Fact]
    public void AResizeThatMovesAContainerAcrossAQueryRestylesWhatItReaches()
    {
        Interaction.InteractivePage p = Ix.Page("<div id=c><div id=t></div></div>", 800, 300, Rules);
        Assert.Equal(90, p.Layout.GetBoundingClientRect(Ix.Id(p, "t")).Height, 3);
        p.Resize(400, 300);
        Assert.Equal(10, p.Layout.GetBoundingClientRect(Ix.Id(p, "t")).Height, 3);
        p.Resize(800, 300);
        Assert.Equal(90, p.Layout.GetBoundingClientRect(Ix.Id(p, "t")).Height, 3);
    }

    [Fact]
    public void MeasuringContainersThatKeepTheirSizeAllocatesNothing()
    {
        Interaction.InteractivePage p = Ix.Page("<div id=c><div id=t></div></div>", 800, 300, Rules);
        HtmlPage page = p.Page;
        Assert.False(page.MeasureContainers());
        TestSupport.Allocation.AssertZero(() => page.MeasureContainers(), "measuring settled containers");
    }
}
