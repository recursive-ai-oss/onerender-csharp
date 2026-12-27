using OneRender.Image;
using OneRender.Layout;
using OneRender.Style;
using OneRender.Tests.Support;
using OneRender.TestSupport;
using Xunit;

namespace OneRender.Tests;

// Each character is followed by the letter-spacing of its own element, as the reference browser spaces text; CSS Text 4 section 8.2 would give
// the spacing at a box boundary to the common ancestor (docs/layout-conventions.md).
public class LetterSpacingAncestorTests
{
    private static double WidthOf(string body)
    {
        Pipeline p = Pipeline.FromHtml("<!DOCTYPE html><html><head><meta charset=utf-8><style>body{margin:0;font:20px Liberation Mono}p{margin:0;display:inline-block;white-space:pre}.a{letter-spacing:10px}.z{letter-spacing:0}</style></head><body>" + body + "</body></html>", 800, 600);
        var f = new FragmentTree(p.Boxes);
        new BlockLayoutEngine().Layout(p.Boxes, new LayoutInput(800, double.NaN, FontProviders.ForCurrentThread()), f);
        Assert.True(f.TryGetBorderBox(p.Document.GetElementById("p"), out Rect r));
        return r.Width;
    }

    [Fact]
    public void TheSpansOwnSpacingCountsAtTheirBoundaryNotTheParents()
    {
        double spaced = WidthOf("<p id=p class=a><span class=z>AA</span><span class=z>BB</span></p>");
        double none = WidthOf("<p id=p class=z><span class=z>AA</span><span class=z>BB</span></p>");
        Assert.Equal(0, spaced - none, 3);
    }

    [Fact]
    public void ASpanThatCarriesTheSpacingGivesItAfterEachOfItsCharacters()
    {
        double w = WidthOf("<p id=p class=z><span class=a>AA</span><span class=a>BB</span></p>");
        double none = WidthOf("<p id=p class=z><span class=z>AA</span><span class=z>BB</span></p>");
        Assert.Equal(40, w - none, 3);
    }
}
