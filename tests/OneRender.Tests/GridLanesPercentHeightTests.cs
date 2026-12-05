using System.Linq;
using OneRender.Interaction;
using OneRender.TestSupport;
using Xunit;

namespace OneRender.Tests;

/// <summary>Grid 3 section 6: a percentage height on an item of a row-lanes container resolves against its lane, so an image with a ratio takes its width from it.</summary>
public class GridLanesPercentHeightTests
{
    private static string Boxes(string css, string container)
    {
        string imgs = string.Concat(Enumerable.Range(0, 6).Select(i => "<img id=i" + i + " src=missing.png width=113 height=120>"));
        InteractivePage p = Ix.Page("<style>body{margin:0}img{height:100%;width:auto;display:block}" + css + "</style><div class=g " + container + ">" + imgs + "</div>", 800, 600);
        var sb = new System.Text.StringBuilder();
        for (int i = 0; i < 6; i++)
        {
            Layout.Rect r = p.Layout.GetBoundingClientRect(Ix.Id(p, "i" + i));
            sb.Append(Math.Round(r.X, 2)).Append(',').Append(Math.Round(r.Y, 2)).Append(',').Append(Math.Round(r.Width, 2)).Append(',').Append(Math.Round(r.Height, 2)).Append(' ');
        }

        return sb.ToString();
    }

    [Fact]
    public void FixedLanesGiveTheSameBoxesAsTheEquivalentGrid()
    {
        string lanes = Boxes(".g{display:grid-lanes;flow-tolerance:0;grid-template-rows:repeat(auto-fill,100px);height:400px;width:200px;gap:10px}", "");
        string grid = Boxes(".g{display:grid;grid-auto-flow:column;grid-template-rows:repeat(auto-fill,100px);height:400px;width:150px;gap:10px}", "");
        Assert.Equal(grid, lanes);
    }
}
