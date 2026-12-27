using OneRender.Image;
using OneRender.Interaction;
using OneRender.Layout;
using RecursiveAI.OneHtml.Mutation;
using Xunit;
using static OneRender.Tests.StructuralEditEqualityTests;

namespace OneRender.Tests;

/// <summary>What layout keeps beside a fragment: it goes where the fragment goes, and no further.</summary>
[Collection("ContainedLayoutSwitch")]
public class FragmentRecordReuseTests
{
    // The used track sizes and the gap decorations are kept by the container's own fragment, which a copy of its children does not bring along.
    // A layout that starts at the changed box never comes to the container, so the copy is counted with small layouts off, and the page is
    // compared both ways.
    [Theory]
    [InlineData("display:grid;grid-template-columns:1fr 2fr 1fr", false)]
    [InlineData("display:flex;flex-wrap:wrap", false)]
    [InlineData("display:grid;grid-template-columns:1fr 2fr 1fr", true)]
    [InlineData("display:flex;flex-wrap:wrap", true)]
    public void ATakenContainerKeepsItsTracksAndGapRules(string style, bool small)
    {
        bool was = BlockLayoutEngine.ContainedLayoutEnabled;
        BlockLayoutEngine.ContainedLayoutEnabled = small;
        try
        {
            TracksAndGapRulesStay(style, small);
        }
        finally
        {
            BlockLayoutEngine.ContainedLayoutEnabled = was;
        }
    }

    private static void TracksAndGapRulesStay(string style, bool small)
    {
        var md = MutableDocument.Parse("<!DOCTYPE html><body style='margin:0;font:14px Liberation Sans'><div style=display:flex><p id=p>a</p></div><div id=g style='" + style
            + ";width:300px;gap:8px;column-rule:2px solid red;row-rule:2px solid blue'>"
            + "<span style=width:120px>one</span><span style=width:120px>two</span><span style=width:120px>three</span><span style=width:120px>four</span></div>");
        InteractivePage p = InteractivePage.Create(md, Options());
        AssertSameAsFresh(p, md, "load", Options());
        string tracks = p.GetResolvedValue(md.Root.QuerySelector("#g"), "grid-template-columns")!;
        md.Root.QuerySelector("#p").SetTextContent("another");
        AssertSameAsFresh(p, md, "outside", Options());
        Assert.True(small || p.Page.Updater!.ReusedSubtrees >= 1, "reused " + p.Page.Updater!.ReusedSubtrees);
        Assert.Equal(tracks, p.GetResolvedValue(md.Root.QuerySelector("#g"), "grid-template-columns"));
    }

    // A cell of a collapsed column is laid out for its height and then dropped (CSS2 §17.5.5); the columns planned inside it must go with it, or
    // they cut up whatever is laid out in its place.
    [Fact]
    public void ColumnsInADroppedCellLeaveTheRestAlone()
    {
        static RgbaImage Draw(string columns) => HtmlRender.ToImage(
            "<!DOCTYPE html><html><body style='margin:0;font:14px/18px Liberation Sans'><table><col style=visibility:collapse><col><tr>"
            + "<td><div style='height:60px;" + columns + "'>aa<br>bb<br>cc<br>dd<br>ee<br>ff</div></td>"
            + "<td><div>one<br>two<br>three<br>four<br>five<br>six<br>seven<br>eight</div></td></tr></table><p>after</p></body></html>",
            new HtmlRenderOptions { Width = 300, Height = 200 });

        RgbaImage with = Draw("column-count:3"), without = Draw("");
        Assert.True(with.Pixels.SequenceEqual(without.Pixels));
    }
}
