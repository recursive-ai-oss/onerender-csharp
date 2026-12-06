using System;
using OneFont;
using OneRender.Layout;
using OneRender.Style;
using OneRender.TestSupport;
using OneRender.Text;
using OneRender.Tests.Support;
using OneRender.Tree;
using Xunit;

namespace OneRender.Tests;

/// <summary>Grid layout (CSS Grid 2): placement, track sizing, alignment, subgrid. Text-free boxes only, so sizes are exact.</summary>
public class GridLayoutTests
{
    private sealed class NoFonts : IFontProvider
    {
        public FontCatalog Catalog => throw new NotSupportedException();

        public ResolvedFontList Resolve(in ComputedValues style) => throw new NotSupportedException();

        public ShapedText Shape(ReadOnlySpan<char> text, in ComputedValues style, bool rightToLeft = false) => throw new NotSupportedException();

        public FontMetricsInfo GetMetrics(in ComputedValues style) => throw new NotSupportedException();
    }

    private sealed class FixedImages : IResourceResolver
    {
        public bool TryGetNaturalSize(ReplacedKind kind, ReadOnlySpan<char> source, out double width, out double height)
        {
            width = 20;
            height = 10;
            return true;
        }
    }

    private sealed class Lay
    {
        public Pipeline P = null!;
        public FragmentTree F = null!;
        public BlockLayoutEngine Engine = null!;

        public Fragment Frag(string id) => F.FragmentOf(P.Boxes.PrincipalBox(P.Styled.FindBySource(P.Document.GetElementById(id).Index)));

        /// <summary>The border box in the root's coordinates.</summary>
        public Rect this[string id] => F.AbsoluteBorderBox(Frag(id));
    }

    private static Lay Run(string body, string css = "", double width = 800)
    {
        string html = "<!DOCTYPE html><html><head><style>body{margin:0}" + css + "</style></head><body>" + body + "</body></html>";
        Pipeline p = Pipeline.FromHtml(html, width, 600, resolver: new FixedImages());
        var f = new FragmentTree(p.Boxes);
        var engine = new BlockLayoutEngine();
        engine.Layout(p.Boxes, new LayoutInput(width, double.NaN, new NoFonts()), f);
        return new Lay { P = p, F = f, Engine = engine };
    }

    private static void Is(Lay l, string id, double x, double y, double w, double h)
    {
        Rect r = l[id];
        Assert.True(Math.Abs(r.X - x) < 0.01 && Math.Abs(r.Y - y) < 0.01 && Math.Abs(r.Width - w) < 0.01 && Math.Abs(r.Height - h) < 0.01,
            "#" + id + " expected " + x + "," + y + " " + w + "x" + h + " but was " + r.X + "," + r.Y + " " + r.Width + "x" + r.Height);
    }

    [Fact]
    public void DenseGridLanesBackfillsTheStartMostOfEquallyHighSpaces()
    {
        // Grid 3 section 4.4: item e fits the space left in lane two at the same height where normal placement would put it in lane
        // three, and the start-most of them wins; f then takes lane three, and g follows it.
        Lay l = Run("<div id=g><i id=a style='height:110px'></i><i id=b></i><i id=c></i><i id=d style='grid-column:1 / span 2'></i>"
            + "<i id=e style='height:60px'></i><i id=f></i><i id=h></i></div>",
            "#g{display:grid-lanes;grid-template-columns:repeat(3,20px);grid-lanes-pack:dense;gap:10px;width:80px}i{display:block;height:40px}");
        string all = "";
        foreach (string id in new[] { "a", "b", "c", "d", "e", "f", "h" })
        {
            all += " " + id + "=" + l[id];
        }

        Assert.True(l["e"].Equals(new Rect(30, 50, 20, 60)), all);
        Is(l, "d", 0, 120, 50, 40);
        Is(l, "e", 30, 50, 20, 60);
        Is(l, "f", 60, 50, 20, 40);
        Is(l, "h", 60, 100, 20, 40);
    }

    [Fact]
    public void AGridSubgridInAGridLanesContainerSharesTheLaneTracksAndSizesItsOwnRows()
    {
        // Grid 3 section 3.1: the stacking axis has no tracks to share, so the subgrid's rows are its own, and its height is its row.
        Lay l = Run("<div id=g><i id=s></i><div id=sg><i id=p></i><i id=q></i></div></div>",
            "#g{display:grid-lanes;grid-template-columns:repeat(3,20px);gap:10px;width:80px}i{display:block;height:20px}"
            + "#sg{display:grid;grid-template:subgrid / subgrid;grid-column:2 / span 2}");
        Is(l, "sg", 30, 0, 50, 20);
        Is(l, "p", 30, 0, 20, 20);
        Is(l, "q", 60, 0, 20, 20);
    }

    [Fact]
    public void AGridLanesSubgridStacksItsItemsInTheLanesOfItsParent()
    {
        // Grid 3 section 3.5: c goes under the shorter of the two shared lanes, and the subgrid is as high as its stacking.
        Lay l = Run("<div id=g><i id=s style='height:10px'></i><div id=sg><i id=a style='height:20px'></i><i id=b style='height:30px'></i>"
            + "<i id=c style='height:10px'></i></div></div>",
            "#g{display:grid-lanes;grid-template-columns:repeat(3,20px);gap:10px;width:80px;flow-tolerance:0}i{display:block}"
            + "#sg{display:grid-lanes;grid-template-columns:subgrid;grid-column:2 / span 2;row-gap:4px;flow-tolerance:0}");
        Is(l, "sg", 30, 0, 50, 34);
        Is(l, "a", 30, 0, 20, 20);
        Is(l, "b", 60, 0, 20, 30);
        Is(l, "c", 30, 24, 20, 10);
    }

    [Fact]
    public void RowLanesAlignTheFirstBaselinesOfTheItemsOfALane()
    {
        // Box Alignment 3 section 9.3: boxes without a line box take their bottom edge as the baseline, so the lower edges meet.
        Lay l = Run("<div id=g><i id=a style='height:10px'></i><i id=b style='height:30px'></i></div>",
            "#g{display:grid-lanes;grid-template-rows:100px;width:100px;align-items:baseline;flow-tolerance:0}i{display:block;width:30px}");
        Is(l, "a", 0, 20, 30, 10);
        Is(l, "b", 30, 0, 30, 30);
    }

    [Fact]
    public void FlowEndFollowsTheTrackReversedPlacementOfLanes()
    {
        // Grid 3 section 6.2: with track-reverse the flow starts at the right, so flow-end is the left edge of the track.
        Lay l = Run("<div id=g><i id=a></i></div>",
            "#g{display:grid-lanes;grid-lanes-direction:column track-reverse;grid-template-columns:repeat(2,60px);width:120px;justify-items:flow-end}i{display:block;width:20px;height:10px}");
        Is(l, "a", 60, 0, 20, 10);
    }

    [Fact]
    public void AnAutoFitRepeatCollapsesTheTrackAfterTheFirstNTracksAndItsGutter()
    {
        // Grid 3 section 3.3.1: N is the sum of the auto-placed spans (7), so tracks 1 to 7 count as occupied and track 8 collapses; the
        // item placed at line 9 then starts one gutter after track 7.
        Lay l = Run("<div id=g><div id=a style='grid-column:span 4;width:200px'></div><div id=b style='grid-column:4 / span 2;width:100px'></div>"
            + "<div id=c style='grid-column:9 / span 2;width:100px'></div><div id=d style='grid-column:7'></div>"
            + "<div id=e style='grid-column:span 2;width:100px'></div><div id=f></div></div>",
            "#g{display:grid-lanes;flow-tolerance:0;grid-template-columns:repeat(auto-fit,auto);height:200px;width:500px;gap:10px}#g>div{width:50px;height:100px}");
        Is(l, "d", 360, 0, 50, 100);
        Is(l, "c", 420, 0, 100, 100);
        Is(l, "f", 420, 110, 50, 100);
    }

    [Fact]
    public void AnIntrinsicAutoRepeatOfLanesCountsRepetitionsFromHypotheticalTrackSizes()
    {
        // Grid 3 section 3.1.1: five 100px items and one that spans two tracks size three auto tracks of 100px in a 300px container.
        Lay l = Run("<div id=g><i id=a></i><i id=b></i><i id=c></i><i id=d></i><i id=e></i><i id=f style='grid-column:span 2;width:200px'></i></div>",
            "#g{display:grid-lanes;grid-template-columns:repeat(auto-fill,auto);width:300px;height:300px;flow-tolerance:0}i{display:block;width:100px;height:100px}");
        Is(l, "a", 0, 0, 100, 100);
        Is(l, "b", 100, 0, 100, 100);
        Is(l, "c", 200, 0, 100, 100);
        Is(l, "d", 0, 100, 100, 100);
        Is(l, "e", 100, 100, 100, 100);
        Is(l, "f", 0, 200, 200, 100);
    }

    [Fact]
    public void AnAutoPlacedRowSubgridMeasuresItsOwnColumnsAgainstTheLaneItTook()
    {
        // Grid 3 section 3.2: the subgrid's rows are the lane it was placed in (100px), so its square child, 100% high, is 100px wide.
        Lay l = Run("<div id=lanes><div id=k></div><div id=s><div id=p></div></div></div>",
            "#lanes{display:grid-lanes;grid-template-rows:50px 100px;flow-tolerance:0}#k{grid-row:1;width:100px;height:50px}"
            + "#s{display:grid;grid:subgrid / auto;grid-row:auto / span 1;overflow:hidden}#p{aspect-ratio:1;height:100%}");
        Is(l, "k", 0, 0, 100, 50);
        Is(l, "s", 0, 50, 100, 100);
        Is(l, "p", 0, 50, 100, 100);
    }

    [Fact]
    public void AnAutoPlacedRowSubgridMeasuresAgainstAnAutoLaneStretchedByTheContainer()
    {
        Lay l = Run("<div id=lanes><div id=k></div><div id=s><div id=p></div></div></div>",
            "#lanes{display:grid-lanes;grid-template-rows:50px auto;flow-tolerance:0;height:150px}#k{grid-row:1;width:100px;height:50px}"
            + "#s{display:grid;grid:subgrid / auto;grid-row:auto / span 1;overflow:hidden}#p{aspect-ratio:1;height:100%}");
        Is(l, "s", 0, 50, 100, 100);
        Is(l, "p", 0, 50, 100, 100);
    }

    [Fact]
    public void NestedRowLanesSubgridsSizeTheirColumnsFromWhatTheyHold()
    {
        Lay l = Run("<div id=root><div id=outer><div id=middle><div id=inner><div id=leaf></div></div></div></div></div>",
            "#root{display:grid-lanes;grid-template-rows:100px 200px 300px;height:600px;width:max-content}"
            + "#outer,#middle,#inner{padding-left:10px;padding-right:10px}"
            + "#outer{display:grid-lanes;grid-row:1 / -1;grid-template-rows:subgrid}"
            + "#middle{display:grid-lanes;grid-row:2 / 3;grid-template-rows:subgrid}"
            + "#inner{display:grid;grid-row:1 / -1;grid-template-columns:auto;grid-template-rows:subgrid}"
            + "#leaf{grid-column:1;grid-row:1;width:40px}");
        Is(l, "root", 0, 0, 100, 600);
        Is(l, "leaf", 30, 100, 40, 200);
    }

    [Fact]
    public void RowLanesResolveAPercentageHeightAgainstTheStretchedLane()
    {
        // Grid 2 section 12.1 step 3 with Grid 3: the lane is 100px once stretched, so a 50% high box is 50px.
        Lay l = Run("<div id=g><i id=a></i></div>",
            "#g{display:grid-lanes;grid-template-rows:auto;height:100px;width:200px}i{display:block;height:50%;width:20px}");
        Is(l, "a", 0, 0, 20, 50);
    }

    [Fact]
    public void ColumnLanesResolveAPercentageHeightAgainstTheContainerContentBox()
    {
        // Grid 3 section 6.6: the stacking axis has no tracks, so the percentage is of the container's 80px content height.
        Lay l = Run("<div id=g><i id=a></i></div>",
            "#g{display:grid-lanes;grid-template-columns:50px;height:80px;width:200px}i{display:block;height:25%;max-height:100%;width:20px}");
        Is(l, "a", 0, 0, 20, 20);
    }

    [Fact]
    public void AnAutoPlacedRowSubgridNestedInASubgridMeasuresAgainstTheLaneToo()
    {
        Lay l = Run("<div id=lanes><div id=k></div><div id=s><div id=n><div id=p></div></div></div></div>",
            "#lanes{display:grid-lanes;grid-template-rows:50px 100px;flow-tolerance:0}#k{grid-row:1;width:100px;height:50px}"
            + "#s{display:grid;grid:subgrid / auto;grid-row:auto / span 1;overflow:hidden}#n{display:grid;grid:subgrid / auto;grid-row:1 / -1}"
            + "#p{aspect-ratio:1;height:100%}");
        Is(l, "s", 0, 50, 100, 100);
        Is(l, "p", 0, 50, 100, 100);
    }

    [Fact]
    public void RowLanesStackAutoWidthItemsAtFitContentAndStretchThemToTheEndOfTheirAlignmentContainer()
    {
        // Grid 3 section 4.4 and 6.4: c is stacked at its own size (0 here), then stretched to the end of the container.
        Lay l = Run("<div id=g><i id=a style='width:70px'></i><i id=b style='width:40px'></i><i id=c></i></div>",
            "#g{display:grid-lanes;grid-lanes-direction:row;grid-template-rows:repeat(2,20px);width:190px;flow-tolerance:0;justify-items:stretch}i{display:block}");
        Is(l, "a", 0, 0, 70, 20);
        Is(l, "b", 0, 20, 40, 20);
        Is(l, "c", 40, 20, 150, 20);
    }

    [Fact]
    public void ExplicitTracksAndFr()
    {
        Lay l = Run("<div id=g><div id=a></div><div id=b></div><div id=c></div></div>",
            "#g{display:grid;grid-template-columns:100px 1fr 2fr;grid-template-rows:50px 30px;width:720px;gap:10px}");
        Is(l, "g", 0, 0, 720, 90);
        Is(l, "a", 0, 0, 100, 50);
        Is(l, "b", 110, 0, 200, 50);
        Is(l, "c", 320, 0, 400, 50);
    }

    // ---- placement (Grid 2 §8) ----

    [Fact]
    public void AutoPlacementCreatesImplicitRows()
    {
        Lay l = Run("<div id=g><i id=a></i><i id=b></i><i id=c></i><i id=d></i><i id=e></i></div>",
            "#g{display:grid;grid-template-columns:repeat(2,50px);grid-auto-rows:20px;width:100px}i{display:block}");
        Is(l, "a", 0, 0, 50, 20);
        Is(l, "b", 50, 0, 50, 20);
        Is(l, "e", 0, 40, 50, 20);
        Is(l, "g", 0, 0, 100, 60);
    }

    [Fact]
    public void LineBasedPlacementSpansAndNegativeLines()
    {
        Lay l = Run("<div id=g><i id=a></i><i id=b></i><i id=c></i></div>",
            "#g{display:grid;grid-template-columns:repeat(4,25px);grid-template-rows:10px 10px;width:100px}i{display:block}"
            + "#a{grid-column:2 / span 2;grid-row:1}#b{grid-column:-2 / -1;grid-row:2}#c{grid-column:1 / 3;grid-row:2}");
        Is(l, "a", 25, 0, 50, 10);
        Is(l, "b", 75, 10, 25, 10);
        Is(l, "c", 0, 10, 50, 10);
    }

    [Fact]
    public void NamedAreasAndNamedLines()
    {
        Lay l = Run("<div id=g><i id=h></i><i id=s></i><i id=m></i></div>",
            "#g{display:grid;grid-template-columns:[a] 20px [b] 30px [c];grid-template-rows:10px 20px;width:50px;"
            + "grid-template-areas:'head head' 'side main'}i{display:block}"
            + "#h{grid-area:head}#s{grid-area:side}#m{grid-area:main}");
        Is(l, "h", 0, 0, 50, 10);
        Is(l, "s", 0, 10, 20, 20);
        Is(l, "m", 20, 10, 30, 20);
        Lay l2 = Run("<div id=g><i id=x></i></div>", "#g{display:grid;grid-template-columns:[a] 20px [b] 30px [c];width:50px}i{display:block;height:5px;grid-column:b / c}");
        Is(l2, "x", 20, 0, 30, 5);
    }

    [Fact]
    public void DenseFlowBackfills()
    {
        const string Css = "#g{display:grid;grid-template-columns:repeat(3,10px);grid-auto-rows:10px;width:30px}i{display:block}#a{grid-column:span 2}#b{grid-column:span 2}";
        Lay sparse = Run("<div id=g><i id=a></i><i id=b></i><i id=c></i></div>", Css);
        Is(sparse, "c", 20, 10, 10, 10);
        Lay dense = Run("<div id=g><i id=a></i><i id=b></i><i id=c></i></div>", Css + "#g{grid-auto-flow:row dense}");
        Is(dense, "c", 20, 0, 10, 10);
    }

    [Fact]
    public void ColumnFlow()
    {
        Lay l = Run("<div id=g><i id=a></i><i id=b></i><i id=c></i></div>",
            "#g{display:grid;grid-template-rows:repeat(2,10px);grid-auto-columns:15px;grid-auto-flow:column;width:100px}i{display:block}");
        Is(l, "b", 0, 10, 15, 10);
        Is(l, "c", 15, 0, 15, 10);
    }

    [Fact]
    public void OrderChangesPlacement()
    {
        Lay l = Run("<div id=g><i id=a></i><i id=b></i></div>", "#g{display:grid;grid-template-columns:10px 10px;width:20px}i{display:block;height:5px}#a{order:2}");
        Is(l, "b", 0, 0, 10, 5);
        Is(l, "a", 10, 0, 10, 5);
    }

    // ---- shorthands (Grid 2 §7.4, §8.4, §7.8) ----

    [Fact]
    public void GridTemplateShorthandSetsAreasTracksAndLines()
    {
        Lay l = Run("<div id=g><i id=a></i><i id=b></i><i id=c></i></div>",
            "#g{display:grid;grid-template:'a a' 20px 'b c' 30px / 50px 60px;width:110px}i{display:block}#a{grid-area:a}#b{grid-area:b}#c{grid-area:c}");
        Is(l, "a", 0, 0, 110, 20);
        Is(l, "b", 0, 20, 50, 30);
        Is(l, "c", 50, 20, 60, 30);
    }

    [Fact]
    public void GridAreaShorthandAndAutoFlowShorthand()
    {
        Lay l = Run("<div id=g><i id=a></i><i id=b></i></div>",
            "#g{display:grid;grid:auto-flow dense 10px / 40px 40px 40px;width:120px}i{display:block}#a{grid-area:2 / 2 / 3 / 4}");
        Is(l, "a", 40, 10, 80, 10);
        Is(l, "b", 0, 0, 40, 10);
    }

    [Fact]
    public void PlaceShorthandsSetBothAxes()
    {
        Lay l = Run("<div id=g><i id=a></i></div>", "#g{display:grid;grid-template:60px / 100px;place-items:end center}i{display:block;width:20px;height:10px}");
        Is(l, "a", 40, 50, 20, 10);
    }

    // ---- auto-repeat (Grid 2 §7.2.3.2) ----

    [Fact]
    public void AutoFillKeepsEmptyTracksAndAutoFitCollapsesThem()
    {
        const string Body = "<div id=g><i id=a></i><i id=b></i></div>";
        Lay fill = Run(Body, "#g{display:grid;grid-template-columns:repeat(auto-fill,minmax(100px,1fr));width:350px}i{display:block;height:5px}");
        Is(fill, "a", 0, 0, 350.0 / 3, 5);
        Is(fill, "b", 350.0 / 3, 0, 350.0 / 3, 5);
        Lay fit = Run(Body, "#g{display:grid;grid-template-columns:repeat(auto-fit,minmax(100px,1fr));width:350px}i{display:block;height:5px}");
        Is(fit, "a", 0, 0, 175, 5);
        Is(fit, "b", 175, 0, 175, 5);
        Lay fixedFill = Run(Body, "#g{display:grid;grid-template-columns:repeat(auto-fill,100px);width:350px;gap:10px}i{display:block;height:5px}");
        // 3 tracks fit: 3*100 + 2*10 = 320 <= 350, 4 would need 430.
        Is(fixedFill, "b", 110, 0, 100, 5);
    }

    // A repeat's track minimum written as min()/max()/clamp()/calc() or a percentage resolves against the container's content
    // box when the repeats are counted (Grid 2 §7.2.3.2, Values 4 §10.1); it used to count as zero, one track per item.
    [Theory]
    [InlineData("minmax(300px,1fr)", 2)]
    [InlineData("minmax(min(300px,100%),1fr)", 2)]
    [InlineData("minmax(max(200px,20%),1fr)", 3)]
    [InlineData("minmax(calc(100px + 100px),1fr)", 3)]
    [InlineData("minmax(clamp(100px,50%,250px),1fr)", 2)]
    [InlineData("minmax(20%,1fr)", 4)]
    [InlineData("min(300px,100%)", 2)]
    [InlineData("minmax(min(300px,100%),300px)", 2)]
    public void AutoFillCountsTracksWithAMathFunctionMinimumAgainstTheContainer(string track, int columns)
    {
        // 680px container, 8px gap, 8 items: n tracks need n*min + (n-1)*8.
        Lay l = Run(IdItems(8), "#g{display:grid;grid-template-columns:repeat(auto-fill," + track + ");gap:8px;width:680px}i{display:block;height:5px}");
        Rect last = l["i7"];
        Assert.Equal(Math.Ceiling(8.0 / columns) * 13 - 8, last.Y + 5, 3);
        Assert.True(l["i0"].Right <= 680.0001);
        Assert.True(l["i" + (columns - 1)].Right <= 680.0001);
        Assert.True(l["i" + columns].X < 0.0001, "the next item starts the second row");
    }

    [Fact]
    public void AutoFitWithAMathFunctionMinimumCollapsesEmptyTracks()
    {
        Lay l = Run(IdItems(2), "#g{display:grid;grid-template-columns:repeat(auto-fit,minmax(min(300px,100%),1fr));gap:8px;width:680px}i{display:block;height:5px}");
        // Two tracks fit; both are used, so they share the container.
        Is(l, "i0", 0, 0, 336, 5);
        Is(l, "i1", 344, 0, 336, 5);
        Lay one = Run(IdItems(1), "#g{display:grid;grid-template-columns:repeat(auto-fit,minmax(min(300px,100%),1fr));gap:8px;width:680px}i{display:block;height:5px}");
        Is(one, "i0", 0, 0, 680, 5);
    }

    [Fact]
    public void AutoFillRowsWithAMathFunctionMinimumCountAgainstTheDefiniteHeight()
    {
        // 100px tall, 30px minimum rows: three fit, so each 1fr row is a third of the height.
        Lay l = Run(IdItems(2), "#g{display:grid;grid-template-rows:repeat(auto-fill,minmax(min(30px,100%),1fr));height:100px;width:100px}i{display:block}");
        Is(l, "i0", 0, 0, 100, 100.0 / 3);
        Is(l, "i1", 0, 100.0 / 3, 100, 100.0 / 3);
    }

    // ---- track sizing (Grid 2 §12) ----

    [Fact]
    public void FlexibleTracksHonourIntrinsicMinimums()
    {
        Lay l = Run("<div id=g><i id=a></i><i id=b></i></div>", "#g{display:grid;grid-template-columns:1fr 1fr;width:400px}i{display:block;height:5px}#a{width:300px}");
        Is(l, "a", 0, 0, 300, 5);
        Is(l, "b", 300, 0, 100, 5);
    }

    [Fact]
    public void AutoTracksStretchAndMinmaxGrows()
    {
        // Grid 2 §12.8: auto tracks take the free space equally when justify-content is normal.
        Lay l = Run("<div id=g><i id=a></i><i id=b></i></div>", "#g{display:grid;grid-template-columns:auto auto;width:300px}i{display:block;height:5px}#a{width:50px}#b{width:100px}");
        Is(l, "b", 125, 0, 100, 5);
        Lay m = Run("<div id=g><i id=a></i><i id=b></i></div>", "#g{display:grid;grid-template-columns:minmax(50px,100px) 1fr;width:300px}i{display:block;height:5px}");
        Is(m, "b", 100, 0, 200, 5);
    }

    [Fact]
    public void ZeroMinimumLetsFlexibleTracksShareTheContainerEvenly()
    {
        Lay l = Run("<div id=g><i id=a></i><i id=b></i><i id=c></i></div>", "#g{display:grid;grid-template-columns:repeat(3,minmax(0,1fr));width:300px}i{display:block;height:5px}#a{width:500px}");
        Is(l, "b", 100, 0, 100, 5);
        Is(l, "c", 200, 0, 100, 5);
    }

    [Fact]
    public void SpanningItemGrowsFlexibleTracks()
    {
        // Grid 2 §12.5: an item spanning two flexible tracks raises them in proportion to their factors.
        Lay l = Run("<div id=g><i id=a></i><i id=b></i></div>", "#g{display:grid;grid-template-columns:1fr 2fr;float:left}i{display:block;height:5px}#a{grid-column:1 / 3;width:300px}");
        Is(l, "g", 0, 0, 300, 10);
        Is(l, "b", 0, 5, 100, 5);
    }

    [Fact]
    public void FitContentClampsTheTrack()
    {
        Lay l = Run("<div id=g><i id=a><u></u></i><i id=b></i></div>", "#g{display:grid;grid-template-columns:fit-content(80px) 1fr;width:300px}i{display:block;height:5px}#a{overflow:hidden}u{display:block;width:200px;height:1px}");
        Is(l, "b", 80, 0, 220, 5);
    }

    [Fact]
    public void PercentTracksAndGaps()
    {
        Lay l = Run("<div id=g><i id=a></i><i id=b></i></div>", "#g{display:grid;grid-template-columns:25% 1fr;column-gap:10%;width:200px}i{display:block;height:5px}");
        Is(l, "a", 0, 0, 50, 5);
        Is(l, "b", 70, 0, 130, 5);
    }

    // ---- alignment (Box Alignment 3, Grid 2 §11) ----

    [Fact]
    public void ItemAlignmentInsideTheArea()
    {
        const string Css = "#g{display:grid;grid-template-columns:100px;grid-template-rows:60px;width:100px}i{display:block;width:20px;height:10px}";
        Is(Run("<div id=g><i id=a></i></div>", Css + "#g{justify-items:center;align-items:end}"), "a", 40, 50, 20, 10);
        Is(Run("<div id=g><i id=a></i></div>", Css + "#a{justify-self:end;align-self:center}"), "a", 80, 25, 20, 10);
        Is(Run("<div id=g><i id=a></i></div>", Css + "#g{place-items:center}"), "a", 40, 25, 20, 10);
        Is(Run("<div id=g><i id=a></i></div>", Css + "#a{margin:auto}"), "a", 40, 25, 20, 10);
    }

    [Fact]
    public void ContentAlignmentDistributesFreeSpace()
    {
        const string Css = "#g{display:grid;grid-template-columns:20px 20px;grid-template-rows:10px 10px;width:100px;height:50px}i{display:block}";
        Lay between = Run("<div id=g><i id=a></i><i id=b></i><i id=c></i></div>", Css + "#g{justify-content:space-between;align-content:space-between}");
        Is(between, "b", 80, 0, 20, 10);
        Is(between, "c", 0, 40, 20, 10);
        Lay center = Run("<div id=g><i id=a></i></div>", Css + "#g{place-content:center}");
        Is(center, "a", 30, 15, 20, 10);
        Lay evenly = Run("<div id=g><i id=a></i><i id=b></i></div>", Css + "#g{justify-content:space-evenly}");
        Is(evenly, "b", 60, 0, 20, 10);
        Lay gap = Run("<div id=g><i id=a></i><i id=b></i></div>", Css + "#g{gap:4px 6px}");
        Is(gap, "b", 26, 0, 20, 10);
    }

    [Fact]
    public void StretchedItemsFillTheArea()
    {
        Lay l = Run("<div id=g><i id=a></i></div>", "#g{display:grid;grid-template-columns:100px;grid-template-rows:60px}i{display:block;margin:5px 10px}");
        Is(l, "a", 10, 5, 80, 50);
    }

    [Fact]
    public void ReplacedItemsDoNotStretchByDefault()
    {
        Lay l = Run("<div id=g><img id=a src=x.png></div>", "#g{display:grid;grid-template-columns:100px;grid-template-rows:60px}");
        Is(l, "a", 0, 0, 20, 10);
    }

    // ---- container sizing ----

    [Fact]
    public void ShrinkToFitUsesTheTrackSum()
    {
        Lay l = Run("<div id=g><i id=a></i><i id=b></i></div>", "#g{display:grid;float:left;grid-template-columns:auto auto;gap:10px}i{display:block;height:5px}#a{width:30px}#b{width:50px}");
        Is(l, "g", 0, 0, 90, 5);
        Lay m = Run("<div id=g><i id=a></i><i id=b></i></div>", "#g{display:grid;float:left;grid-template-columns:min-content 1fr;padding:3px}i{display:block;height:5px}#a{width:30px}#b{width:50px}");
        Is(m, "g", 0, 0, 86, 11);
    }

    // ---- absolutely positioned children (Grid 2 §10) ----

    [Fact]
    public void AbsoluteChildUsesTheGridAreaWhenTheGridIsTheContainingBlock()
    {
        Lay l = Run("<div id=g><i id=a></i><b id=p></b></div>",
            "#g{display:grid;position:relative;grid-template-columns:50px 60px;grid-template-rows:20px 30px;width:110px}"
            + "i{display:block}b{position:absolute;grid-column:2;grid-row:2;left:0;top:0;right:0;bottom:0}");
        Is(l, "p", 50, 20, 60, 30);
        Lay none = Run("<div id=g><b id=p></b></div>", "#g{display:grid;position:relative;grid-template-columns:50px 60px;width:110px;height:40px}b{position:absolute;left:0;top:0;right:0;bottom:0}");
        Is(none, "p", 0, 0, 110, 40);
    }

    // ---- subgrid (Grid 2 §9) ----

    [Fact]
    public void SubgridSharesParentColumns()
    {
        Lay l = Run("<div id=g><div id=s><i id=a></i><i id=b></i></div><i id=c></i></div>",
            "#g{display:grid;grid-template-columns:30px 40px 50px;width:120px;grid-auto-rows:10px}"
            + "#s{display:grid;grid-column:2 / 4;grid-template-columns:subgrid}i{display:block}");
        Is(l, "s", 30, 0, 90, 10);
        Is(l, "a", 30, 0, 40, 10);
        Is(l, "b", 70, 0, 50, 10);
    }

    [Fact]
    public void SubgridInBothAxesAndItsEdges()
    {
        Lay l = Run("<div id=g><div id=s><i id=a></i><i id=b></i><i id=c></i><i id=d></i></div></div>",
            "#g{display:grid;grid-template-columns:20px 30px;grid-template-rows:10px 15px;width:50px}"
            + "#s{display:grid;grid-template-columns:subgrid;grid-template-rows:subgrid;grid-column:1 / 3;grid-row:1 / 3;padding:2px}i{display:block}");
        Is(l, "s", 0, 0, 50, 25);
        Is(l, "a", 2, 2, 18, 8);
        Is(l, "d", 20, 10, 28, 13);
    }

    [Fact]
    public void SubgridGapsAndNestedSubgrids()
    {
        // Grid 2 §9: a subgrid's own gap replaces the parent's; the difference is split as extra margin on the items beside a gutter.
        Lay l = Run("<div id=g><div id=s><div id=t><i id=a></i><i id=b></i></div></div></div>",
            "#g{display:grid;grid-template-columns:repeat(3,20px);column-gap:10px;width:80px}"
            + "#s{display:grid;grid-column:1 / 4;grid-template-columns:subgrid}"
            + "#t{display:grid;grid-column:2 / 4;grid-template-columns:subgrid;column-gap:4px}i{display:block;height:5px}");
        Is(l, "a", 30, 0, 23, 5);
        Is(l, "b", 57, 0, 23, 5);
    }

    [Fact]
    public void SubgridLineNames()
    {
        Lay l = Run("<div id=g><div id=s><i id=a></i></div></div>",
            "#g{display:grid;grid-template-columns:[x] 10px [y] 20px [z] 30px [w];width:60px}"
            + "#s{display:grid;grid-column:2 / 4;grid-template-columns:subgrid [p] [q] [r]}i{display:block;height:5px;grid-column:q / r}");
        Is(l, "a", 30, 0, 30, 5);
    }

    // ---- baselines (Grid 2 §11.5, Box Alignment 3 §9) ----

    [Fact]
    public void BaselineAlignedItemsShareABaseline()
    {
        var fonts = OneRender.Image.FontProviders.CreateDefault();
        string html = "<!DOCTYPE html><html><head><style>body{margin:0}#g{display:grid;grid-template-columns:100px 100px;align-items:baseline;font-family:Liberation Sans}"
            + "#a{font-size:20px}#b{font-size:40px}</style></head><body><div id=g><div id=a>x</div><div id=b>x</div></div></body></html>";
        Pipeline p = Pipeline.FromHtml(html, 800, 600);
        var f = new FragmentTree(p.Boxes);
        new BlockLayoutEngine().Layout(p.Boxes, new LayoutInput(800, double.NaN, fonts), f);
        Fragment a = f.FragmentOf(p.Boxes.PrincipalBox(p.Styled.FindBySource(p.Document.GetElementById("a").Index)));
        Fragment b = f.FragmentOf(p.Boxes.PrincipalBox(p.Styled.FindBySource(p.Document.GetElementById("b").Index)));
        double baseA = f.AbsoluteBorderBox(a).Y + a.Baseline, baseB = f.AbsoluteBorderBox(b).Y + b.Baseline;
        Assert.True(Math.Abs(baseA - baseB) < 0.01, "baselines " + baseA + " and " + baseB);
        Assert.True(f.AbsoluteBorderBox(a).Y > 0.5, "the smaller item is pushed down");
    }

    // ---- limits and allocation ----

    private static string IdItems(int n)
    {
        var sb = new System.Text.StringBuilder("<div id=g>");
        for (int i = 0; i < n; i++)
        {
            sb.Append("<i id=i").Append(i).Append("></i>");
        }

        return sb.Append("</div>").ToString();
    }

    private static string Items(int n)
    {
        var sb = new System.Text.StringBuilder("<div id=g>");
        for (int i = 0; i < n; i++)
        {
            sb.Append("<i></i>");
        }

        return sb.Append("</div>").ToString();
    }

    [Fact]
    public void RelayoutOfAnUnchangedGridAllocatesNothing()
    {
        var sb = new System.Text.StringBuilder("<div id=g>");
        for (int i = 0; i < 1000; i++)
        {
            sb.Append(i % 7 == 0 ? "<i style='grid-column:span 2;height:7px'></i>" : i % 11 == 0 ? "<div class=s><i></i><i></i></div>" : "<i><u></u></i>");
        }

        sb.Append("</div>");
        Lay l = Run(sb.ToString(), "#g{display:grid;grid-template-columns:repeat(10,1fr) 30px;gap:2px;width:700px}i{display:block}u{display:block;height:4px}"
            + ".s{display:grid;grid-template-columns:subgrid;grid-column:span 2}");
        var input = new LayoutInput(800, 600, new NoFonts());
        for (int i = 0; i < 4; i++)
        {
            l.Engine.Layout(l.P.Boxes, input, l.F);
        }

        TestSupport.Allocation.AssertZero(() => l.Engine.Layout(l.P.Boxes, input, l.F), "relayout of an unchanged grid page");
    }

    [Fact]
    public void ATenThousandTrackRepeatIsClamped()
    {
        Lay l = Run(Items(50), "#g{display:grid;grid-template-columns:repeat(1000000,1px);grid-template-rows:repeat(auto-fill,1px);width:50000px;height:100px}i{display:block}");
        Assert.True(l.F.Count > 50);
    }

    [Fact]
    public void ManyItemsStayBounded()
    {
        Lay l = Run(Items(100_000), "#g{display:grid;grid-template-columns:repeat(4,1fr);grid-auto-rows:1px;width:400px}i{display:block}");
        Assert.True(l.F.Count > 100_000);
    }

    [Fact]
    public void HugeLineNumbersAreClamped()
    {
        Lay l = Run("<div id=g><i id=a></i><i id=b></i></div>",
            "#g{display:grid;grid-template-columns:10px 10px;width:20px}i{display:block;height:5px}#a{grid-column:99999999 / span 99999999;grid-row:-99999999}#b{grid-row:1 / 2000000000}");
        Assert.True(l.F.Count > 2);
    }

    [Fact]
    public void HostileValuesNeverProduceNonFiniteBoxes()
    {
        // Found by the grid fuzz target: replaced items with an aspect ratio in 1e9 px tracks used to get an undefined height.
        Lay l = Run("<div style=\"display:grid;grid-template-columns:1e9px calc(10px + 5%);grid-auto-flow:column;grid-auto-rows:120%;justify-items:start;align-items:baseline\">"
            + "<div style=\"display:grid;grid-template-rows:0fr 1fr fit-content(50%);width:-1px;grid-column:0;grid-row:span 2\">"
            + "<div style=\"display:grid;grid-template-columns:0fr -5px;grid-auto-flow:column;grid-auto-rows:repeat(3,[a] 1fr [b]);grid-auto-columns:0;justify-items:baseline;border:1px solid;direction:rtl;grid-column:head\">"
            + "<img src=x.png style=\"grid-column:-1 / 1;justify-self:stretch;min-width:37px;aspect-ratio:1;overflow:hidden\">"
            + "<i style=\"display:block;width:auto;order:1;position:relative;left:0px;right:8px\"><u style=\"display:block;height:20px;width:55px\"></u></i>"
            + "</div></div></div>");
        Fragment f = l.F.Root;
        while (!f.IsNull)
        {
            Rect b = l.F.AbsoluteBorderBox(f);
            Assert.True(double.IsFinite(b.X) && double.IsFinite(b.Y) && double.IsFinite(b.Width) && double.IsFinite(b.Height), b.ToString());
            Fragment next = f.FirstChild;
            while (next.IsNull && !f.IsNull)
            {
                next = f.NextSibling;
                if (next.IsNull)
                {
                    f = f.Parent;
                }
            }

            f = next;
        }
    }

    [Fact]
    public void DeepSubgridNestingDoesNotRecurse()
    {
        var sb = new System.Text.StringBuilder();
        const int Depth = 300;
        for (int i = 0; i < Depth; i++)
        {
            sb.Append("<div class=s>");
        }

        sb.Append("<i id=leaf></i>");
        for (int i = 0; i < Depth; i++)
        {
            sb.Append("</div>");
        }

        Lay l = Run(sb.ToString(), ".s{display:grid;grid-template-columns:subgrid;grid-template-rows:subgrid;grid-column:1 / 3}body>.s{grid-template-columns:20px 30px;grid-template-rows:10px;display:grid}i{display:block}");
        Assert.True(l.F.Count > 1);
    }

    [Fact]
    public void AnAutoPlacedLanesSubgridBroadcastsItsItemsToEveryTrack()
    {
        // Grid 3 section 3.4.1: the item in the subgrid's second column, with the half of the 100px gap it carries, widens the auto track
        // too, because the subgrid could take any start.
        Lay l = Run("<div id=g><div id=s><i id=a></i></div></div>",
            "#g{display:grid-lanes;grid-template-columns:auto 200px;width:200px}#s{display:grid;grid-template-columns:subgrid;gap:100px;grid-column:span 2}#a{display:block;width:100px;height:100px;grid-column:2}");
        Is(l, "a", 200, 0, 100, 100);
    }
}
