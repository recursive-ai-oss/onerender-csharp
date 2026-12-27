using OneRender.Interaction;
using OneRender.TestSupport;
using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// Baselines of containers aligned on their last one (CSS Flexbox 1 section 8.5), and content sizes that depend on a height around them
/// (CSS Sizing 4 section 5), which must be measured again when that height changes.
/// </summary>
public class LayoutSizingDependencyTests
{
    [Fact]
    public void ANestedFlexContainerGivesTheBaselineOfItsEndmostItem()
    {
        InteractivePage p = Ix.Page("<style>body{margin:0}.row{display:flex;align-items:last baseline;line-height:0}span{display:inline-block;width:1em;height:1em}</style>"
            + "<div class=row><div id=a style='font-size:20px'><span></span></div><div style='display:flex'>"
            + "<div style='font-size:10px'><span></span></div><div style='font-size:30px'><span></span></div></div></div>", 600, 600);
        Assert.Equal(10, p.Layout.GetBoundingClientRect(Ix.Id(p, "a")).Y);
    }

    [Theory]
    [InlineData("<div id=t style='height:50px;width:fit-content'><div style='display:flex;height:100%'><div style='aspect-ratio:1'></div></div></div>", 100)]
    [InlineData("<div id=t style='height:50px;width:min-content'><div style='height:100%'><div style='min-height:100%;aspect-ratio:1'></div></div></div>", 100)]
    [InlineData("<div id=t style='height:50px;width:min-content'><div style='height:100%'><div style='height:100%;aspect-ratio:1'></div></div></div>", 100)]
    [InlineData("<div id=t style='height:200px;width:max-content'><div style='display:flex;flex-flow:column wrap;max-height:100%'>"
        + "<div style='width:50px;min-height:100px'></div><div style='width:50px;min-height:100px'></div></div></div>", 100)]
    public void AHeightChangeReachesContentWidthsThatDependOnIt(string body, double width)
    {
        var md = MutableDocument.Parse("<!DOCTYPE html><style>body{margin:0}</style>" + body);
        InteractivePage p = InteractivePage.Create(md, StructuralEditEqualityTests.Options());
        MutableNode target = StructuralEditEqualityTests.Find(md, "t");
        _ = p.GetBoundingClientRect(target);
        target.SetAttribute("style", target.GetAttribute("style") + ";height:100px");
        Assert.Equal(width, p.GetBoundingClientRect(target).Width);
    }
}
