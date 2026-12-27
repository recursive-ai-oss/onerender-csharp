using OneRender.Interaction;
using OneRender.TestSupport;
using Xunit;

namespace OneRender.Tests;

/// <summary>CSS Grid 2 section 11.6: which item gives a grid its baseline.</summary>
public class GridBaselineOrderTests
{
    private const string Style = "<style>body{margin:0;line-height:0}.g{display:inline-grid;grid-template-columns:20px 20px;align-items:start}#a{display:inline-block;width:10px;height:100px}</style>";

    [Fact]
    public void TheFirstItemInGridOrderCountsWhateverTheDocumentOrder()
    {
        InteractivePage p = Ix.Page(Style + "<div><span id=a></span><div class=g><div style='grid-area:1/2;height:40px'></div><div id=b style='grid-area:1/1;height:70px'></div></div></div>", 600, 600);
        Assert.Equal(30, p.Layout.GetBoundingClientRect(Ix.Id(p, "b")).Y);
    }

    [Fact]
    public void AnItemWithAnAutoMarginSharesNoBaseline()
    {
        InteractivePage p = Ix.Page(Style.Replace("align-items:start", "align-items:baseline", System.StringComparison.Ordinal)
            + "<div class=g id=g><div style='margin:40px 0;height:20px'></div><div style='margin:auto 0 0;height:20px'></div></div>", 600, 600);
        Assert.Equal(100, p.Layout.GetBoundingClientRect(Ix.Id(p, "g")).Height);
    }
}
