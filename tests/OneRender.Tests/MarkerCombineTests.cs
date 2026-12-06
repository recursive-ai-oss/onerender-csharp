using OneRender.Image;
using OneRender.Interaction;
using Xunit;

namespace OneRender.Tests;

/// <summary>An outside list marker with text-combine-upright is an inline-block with a line of its own, holding the combined cell (CSS Writing Modes 4 section 9.1).</summary>
public class MarkerCombineTests
{
    [Fact]
    public void AnOutsideMarkerHoldsItsCombinedTextInALineOfItsOwn()
    {
        const string Doc = "<!DOCTYPE html><style>body{writing-mode:vertical-lr} ol{display:flow-root} ::marker{all:unset;white-space:pre;text-combine-upright:all}</style>" +
            "<ol><li>outside</li></ol>";
        InteractivePage p = InteractivePage.Create(Doc, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 300 });
        string dump = p.Page.Fragments.Dump();
        // The marker's line is as wide as a line of text (18), the cell inside it one em (16) square.
        Assert.Contains("box marker [0.5, -16, 18 x 16]", dump);
        Assert.Contains("box marker [1.5, 0, 16 x 16]", dump);
    }
}
