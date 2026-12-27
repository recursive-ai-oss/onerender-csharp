using System;
using System.Threading;
using OneFont;
using OneRender.Layout;
using OneRender.Style;
using OneRender.Text;
using OneRender.Tests.Support;
using OneRender.Tree;
using Xunit;

namespace OneRender.Tests;

/// <summary>Block fragmentation (CSS Fragmentation 3) and multi-column layout (CSS Multi-column Layout 1), checked on fragment geometry.</summary>
public class MulticolTests
{
    private sealed class NoFonts : IFontProvider
    {
        public FontCatalog Catalog => throw new NotSupportedException();

        public ResolvedFontList Resolve(in ComputedValues style) => throw new NotSupportedException();

        public ShapedText Shape(ReadOnlySpan<char> text, in ComputedValues style, bool rightToLeft = false) => throw new NotSupportedException();

        public FontMetricsInfo GetMetrics(in ComputedValues style) => throw new NotSupportedException();
    }

    /// <summary>One line per non-blank character of the container's text, each as high as the used line-height, so tests control the line count.</summary>
    internal sealed class OneLinePerCharacter : IInlineLayout
    {
        public InlineLayoutResult Layout(in InlineLayoutRequest request, FragmentTree output, Fragment parent, CancellationToken cancellationToken)
        {
            Box container = request.Container;
            double lh = PlaceholderInlineLayout.LineHeight(in container.Values);
            int n = 0;
            for (Box b = container.FirstChild; !b.IsNull; b = b.NextSibling)
            {
                if (b.Kind == BoxKind.Text)
                {
                    foreach (char ch in b.Text)
                    {
                        if (!char.IsWhiteSpace(ch))
                        {
                            output.AddLine(parent, new Rect(request.ContentLeft, request.ContentTop + (n * lh), request.AvailableWidth, lh), lh * 0.8);
                            n++;
                        }
                    }
                }
            }

            return new InlineLayoutResult(n * lh, n, n > 0 ? lh * 0.8 : double.NaN, n > 0 ? ((n - 1) * lh) + (lh * 0.8) : double.NaN);
        }

        public void Measure(Box container, IFontProvider fonts, out double minContent, out double maxContent)
        {
            minContent = 0;
            maxContent = 0;
        }
    }

    internal sealed class Lay
    {
        public Pipeline P = null!;
        public FragmentTree F = null!;
        public BlockLayoutEngine Engine = null!;

        public Box BoxOf(string id) => P.Boxes.PrincipalBox(P.Styled.FindBySource(P.Document.GetElementById(id).Index));

        public Fragment Frag(string id) => F.FragmentOf(BoxOf(id));

        public Rect this[string id] => F.AbsoluteBorderBox(Frag(id));

        /// <summary>The border boxes of all fragments of an element, in document coordinates, in column order.</summary>
        public Rect[] Pieces(string id)
        {
            var list = new System.Collections.Generic.List<Rect>();
            for (Fragment f = Frag(id); !f.IsNull; f = f.NextOfBox)
            {
                list.Add(F.AbsoluteBorderBox(f));
            }

            return list.ToArray();
        }

        public int[] PieceColumns(string id)
        {
            var list = new System.Collections.Generic.List<int>();
            for (Fragment f = Frag(id); !f.IsNull; f = f.NextOfBox)
            {
                list.Add(f.FragmentainerIndex);
            }

            return list.ToArray();
        }

        public Fragment[] Columns(string id)
        {
            var list = new System.Collections.Generic.List<Fragment>();
            for (Fragment c = Frag(id).FirstChild; !c.IsNull; c = c.NextSibling)
            {
                if (c.Kind == FragmentKind.Column)
                {
                    list.Add(c);
                }
            }

            return list.ToArray();
        }
    }

    internal static Lay Run(string body, string css = "", double width = 800)
    {
        string html = "<!DOCTYPE html><html><head><style>body{margin:0}div,p{display:block}" + css + "</style></head><body>" + body + "</body></html>";
        Pipeline p = Pipeline.FromHtml(html, width, 600);
        var f = new FragmentTree(p.Boxes);
        var engine = new BlockLayoutEngine(new OneLinePerCharacter());
        engine.Layout(p.Boxes, new LayoutInput(width, double.NaN, new NoFonts()), f);
        return new Lay { P = p, F = f, Engine = engine };
    }

    private static string Block(string id, double h, string extra = "") => "<div id=" + id + " style='break-inside:avoid;height:" + h + "px;" + extra + "'></div>";

    // ---------------------------------------------------------------- Multicol 1 §3.4: column count and width

    [Theory]
    [InlineData("column-count:3", 600, 3, 189.3333333)] // gap normal = 1em = 16px: (600 - 32) / 3
    [InlineData("column-width:100px", 600, 5, 104.0)] // floor((600+16)/(100+16)) = 5 columns, (600 - 64) / 5 = 107.2... see the exact figure below
    [InlineData("column-width:100px;column-count:2", 600, 2, 292.0)] // the count caps the number the width allows
    [InlineData("column-width:400px;column-count:5", 600, 1, 600.0)] // only one 400px column fits
    [InlineData("column-width:1000px", 600, 1, 600.0)] // a column is never wider than the container
    public void ColumnCountAndWidthResolution(string style, double avail, int expectedCount, double expectedWidth)
    {
        Lay l = Run("<div id=m style='" + style + ";width:" + avail + "px'>" + Block("a", 10) + "</div>");
        ComputedValues v = l.BoxOf("m").Values;
        BlockLayoutEngine.ResolveColumns(in v, avail, out double cw, out double g, out int n);
        Assert.Equal(16, g, 6);
        Assert.Equal(expectedCount, n);
        double expected = (avail - ((expectedCount - 1) * 16)) / expectedCount;
        Assert.Equal(expected, cw, 6);
        _ = expectedWidth;
        Assert.Equal(cw, l.Columns("m")[0].BorderBox.Width, 6);
    }

    [Fact]
    public void ColumnWidthResolutionFollowsThePseudoAlgorithm()
    {
        Lay l = Run("<div id=m style='column-width:100px;column-gap:20px;width:500px'>" + Block("a", 10) + "</div>");
        ComputedValues v = l.BoxOf("m").Values;
        BlockLayoutEngine.ResolveColumns(in v, 500, out double cw, out double gap, out int n);
        Assert.Equal(4, n); // floor((500 + 20) / (100 + 20))
        Assert.Equal(20, gap);
        Assert.Equal(110, cw, 6); // (500 + 20) / 4 - 20
    }

    // ---------------------------------------------------------------- balancing and filling

    [Fact]
    public void TheRoomAfterAChildThatFillsAColumnIsCutIntoTheNextColumns()
    {
        // Fragmentation 3 section 4.1 class C: a block 300px high whose only child fills the first column leaves 200px of empty room, which
        // continues in two more columns instead of overflowing the first.
        Lay l = Run("<div id=m style='column-count:4;column-gap:0;column-fill:auto;width:400px;height:100px'><div id=a style='height:300px'><div style='height:100px'></div></div></div>");
        Assert.Equal([0, 1, 2], l.PieceColumns("a"));
    }

    [Fact]
    public void ATableGridWithNoRowsBetweenItsCaptionsIsCutLikeEmptyRoom()
    {
        // CSS Tables 3 section 2: the grid of a 200px high table lies between its 100px captions, so the wrapper is 400px high and fills four columns.
        Lay l = Run("<div id=m style='column-count:4;column-gap:0;column-fill:auto;width:400px;height:100px'><div id=t style='display:table;height:200px;width:100%'>"
            + "<div style='display:table-caption;height:100px'></div><div style='display:table-caption;caption-side:bottom;height:100px'></div></div></div>");
        Assert.Equal([0, 1, 2, 3], l.PieceColumns("t"));
    }

    [Fact]
    public void ThreeBlocksBalanceIntoTwoColumns()
    {
        // 3 x 50px in 2 columns: the least height that fits is 100 (two blocks in the first column).
        Lay l = Run("<div id=m style='column-count:2;column-gap:0;width:400px'>" + Block("a", 50) + Block("b", 50) + Block("c", 50) + "</div>");
        Assert.Equal(100, l["m"].Height, 2);
        Assert.Equal(new Rect(0, 0, 200, 50), l["a"]);
        Assert.Equal(new Rect(0, 50, 200, 50), l["b"]);
        Assert.Equal(new Rect(200, 0, 200, 50), l["c"]);
        Assert.Equal([0, 0, 1], new[] { l.Frag("a").FragmentainerIndex, l.Frag("b").FragmentainerIndex, l.Frag("c").FragmentainerIndex });
    }

    [Fact]
    public void BalancingMakesRoomForPositionedContentThatReachesPastTheFlow()
    {
        // Two 100px blocks and a 100px positioned box that starts where they end: balanced columns of 100px would leave it in a third
        // column, so the columns grow until all of it fits in two (Break 3 §5.1).
        Lay l = Run("<div id=m style='column-count:2;column-gap:0;width:400px'>" + Block("a", 100) + Block("b", 100)
            + "<div style='position:relative'><div style='position:absolute;height:100px;width:10px'></div></div></div>");
        Assert.Equal(200, l["m"].Height, 2);
    }

    [Fact]
    public void AFloatThatCannotBreakAndWouldCrossAColumnEndMovesToTheNextColumn()
    {
        // Break 3 §5.1: the 60px float does not fit in the 50px left of the first column and must stay whole, so it goes to the next
        // column's top; the block that clears it is not narrowed by it in the first column.
        Lay l = Run("<div id=m style='columns:3;column-fill:auto;width:600px;height:100px'><div style='width:200px'>" + Block("a", 50)
            + "<div id=f style='float:left;width:50px;height:60px;break-inside:avoid'></div>"
            + "<div id=c style='clear:right;display:flow-root;width:100px;height:50px'></div></div></div>");
        Assert.Equal(new Rect(0, 50, 100, 50), l["c"]);
    }

    [Fact]
    public void FillAutoUsesTheContainerHeight()
    {
        Lay l = Run("<div id=m style='column-count:3;column-gap:0;column-fill:auto;height:100px;width:300px'>" + Block("a", 50) + Block("b", 50) + Block("c", 50) + "</div>");
        Assert.Equal(100, l["m"].Height, 2);
        Assert.Equal(new Rect(0, 0, 100, 50), l["a"]);
        Assert.Equal(new Rect(0, 50, 100, 50), l["b"]);
        Assert.Equal(new Rect(100, 0, 100, 50), l["c"]);
        Assert.Equal(2, l.Columns("m").Length);
    }

    [Fact]
    public void FillAutoWithAutoHeightKeepsEverythingInOneColumn()
    {
        Lay l = Run("<div id=m style='column-count:3;column-gap:0;column-fill:auto;width:300px'>" + Block("a", 50) + Block("b", 50) + "</div>");
        Assert.Equal(100, l["m"].Height, 2);
        Assert.Single(l.Columns("m"));
    }

    [Fact]
    public void BalancedColumnsOfAFixedHeightContainerFitTheContent()
    {
        // column-fill: balance (the default) also balances inside a fixed height; the container keeps its height.
        Lay l = Run("<div id=m style='column-count:2;column-gap:0;height:300px;width:200px'>" + Block("a", 50) + Block("b", 50) + "</div>");
        Assert.Equal(300, l["m"].Height, 2);
        Assert.Equal(50, l["a"].Height, 2);
        Assert.Equal(0, l["b"].Y, 2); // one block per column
        Assert.Equal(100, l["b"].X, 2);
    }

    [Fact]
    public void LinesAndABlockThatCannotSplitBalanceAroundTheBlock()
    {
        // 4 lines of 20px and a 100px replaced-like box (a scroll container is monolithic), two columns: columns can not be shorter than 100.
        Lay l = Run("<div id=m style='column-count:2;column-gap:0;width:200px;line-height:20px'><p id=t style='margin:0;orphans:1;widows:1'>xxxx</p><div id=big style='overflow:hidden;height:100px'></div></div>");
        Assert.Equal(100, l["m"].Height, 2);
        Assert.Equal(new Rect(0, 0, 100, 80), l["t"]);
        Assert.Equal(new Rect(100, 0, 100, 100), l["big"]);
    }

    // ---------------------------------------------------------------- break control

    [Fact]
    public void ForcedColumnBreakStartsANewColumn()
    {
        Lay l = Run("<div id=m style='column-count:3;column-gap:0;column-fill:auto;height:100px;width:300px'>" + Block("a", 30) + Block("b", 30, "break-before:column") + Block("c", 30) + "</div>");
        Assert.Equal(0, l["a"].X, 2);
        Assert.Equal(100, l["b"].X, 2);
        Assert.Equal(0, l["b"].Y, 2);
        Assert.Equal(100, l["c"].X, 2);
        Assert.Equal(30, l["c"].Y, 2);
    }

    [Fact]
    public void BreakAfterColumnAndAlwaysAliasBehaveAsForcedBreaks()
    {
        Lay l = Run("<div id=m style='column-count:2;column-gap:0;column-fill:auto;height:100px;width:200px'>" + Block("a", 30, "break-after:column") + Block("b", 30) + "</div>");
        Assert.Equal(100, l["b"].X, 2);
        Lay l2 = Run("<div id=m style='column-count:2;column-gap:0;column-fill:auto;height:100px;width:200px'>" + Block("a", 30, "break-after:page") + Block("b", 30) + "</div>");
        Assert.Equal(0, l2["b"].X, 2); // page breaks do nothing in a column context without a page
    }

    [Fact]
    public void BreakPropagatesFromTheFirstChildToItsParent()
    {
        Lay l = Run("<div id=m style='column-count:2;column-gap:0;width:200px'>" + Block("a", 30) + "<div id=p><div id=c style='height:30px;break-before:column'></div></div></div>");
        Assert.Equal(100, l["c"].X, 2);
    }

    [Fact]
    public void AvoidBreakBetweenSiblingsPicksAnEarlierBreak()
    {
        // 5 x 40px with fill:auto in 100px columns. Without avoid the break is after the second block (80 <= 100).
        // break-after:avoid on the second moves the break before it, so the heading stays with what follows.
        string css = "#m{column-count:2;column-gap:0;column-fill:auto;height:100px;width:200px}";
        Lay plain = Run("<div id=m>" + Block("a", 40) + Block("b", 40) + Block("c", 40) + "</div>", css);
        Assert.Equal(0, plain["b"].X, 2);
        Assert.Equal(100, plain["c"].X, 2);
        Lay avoid = Run("<div id=m>" + Block("a", 40) + Block("b", 40, "break-after:avoid") + Block("c", 40) + "</div>", css);
        Assert.Equal(0, avoid["a"].X, 2);
        Assert.Equal(100, avoid["b"].X, 2);
        Assert.Equal(100, avoid["c"].X, 2);
    }

    [Fact]
    public void ConflictingAvoidRulesFallBackToTheLatestBreak()
    {
        // Every break point is discouraged: the content still has to break, at the latest point that fits.
        string css = "#m{column-count:2;column-gap:0;column-fill:auto;height:100px;width:200px}";
        Lay l = Run("<div id=m>" + Block("a", 40, "break-after:avoid") + Block("b", 40, "break-after:avoid") + Block("c", 40) + "</div>", css);
        Assert.Equal(0, l["b"].X, 2);
        Assert.Equal(100, l["c"].X, 2);
    }

    [Fact]
    public void BreakInsideAvoidKeepsABoxTogether()
    {
        string css = "#m{column-count:2;column-gap:0;column-fill:auto;height:100px;width:200px}";
        Lay l = Run("<div id=m>" + Block("a", 60) + "<div id=k style='break-inside:avoid'>" + Block("k1", 30) + Block("k2", 30) + "</div></div>", css);
        Assert.Equal(100, l["k"].X, 2);
        Assert.Single(l.Pieces("k"));
        Assert.Equal(0, l["k"].Y, 2);
    }

    [Fact]
    public void BreakInsideAutoSplitsTheBoxAndKeepsItsPiecesAddressable()
    {
        string css = "#m{column-count:2;column-gap:0;column-fill:auto;height:100px;width:200px}";
        Lay l = Run("<div id=m>" + Block("a", 60) + "<div id=k style='background:red'>" + Block("k1", 30) + Block("k2", 30) + "</div></div>", css);
        Rect[] pieces = l.Pieces("k");
        Assert.Equal(2, pieces.Length);
        Assert.Equal(new Rect(0, 60, 100, 40), pieces[0]); // fills the rest of the column (Fragmentation 3 §5.3)
        Assert.Equal(new Rect(100, 0, 100, 30), pieces[1]);
        Assert.Equal([0, 1], l.PieceColumns("k"));
        Assert.Equal(0, l["k1"].X, 2);
        Assert.Equal(100, l["k2"].X, 2);
    }

    [Fact]
    public void OrphansKeepLinesAtTheBottomOfAColumn()
    {
        // 6 lines of 20px, columns 100px: 5 lines fit. widows 2 leaves 4 and 2 with orphans 2.
        string css = "#m{column-count:2;column-gap:0;column-fill:auto;height:100px;width:200px;line-height:20px} p{margin:0}";
        Lay l = Run("<div id=m><p id=t style='widows:2;orphans:2'>xxxxxx</p></div>", css);
        Rect[] pieces = l.Pieces("t");
        Assert.Equal(2, pieces.Length);
        Assert.Equal(80, LastLineBottom(l, pieces, 0), 2);
        Assert.Equal(40, pieces[1].Height, 2);
    }

    private static double LastLineBottom(Lay l, Rect[] pieces, int index)
    {
        double bottom = 0;
        for (Fragment f = l.Frag("t"); !f.IsNull; f = f.NextOfBox)
        {
            if (f.FragmentainerIndex != index)
            {
                continue;
            }

            for (Fragment c = f.FirstChild; !c.IsNull; c = c.NextSibling)
            {
                Rect r = l.F.AbsoluteBorderBox(c);
                bottom = Math.Max(bottom, r.Bottom - pieces[index].Y);
            }
        }

        return bottom;
    }

    [Fact]
    public void WidowsPullLinesToTheNextColumn()
    {
        // 6 lines, 5 fit; widows 3 needs 3 in the second column, so the break comes after 3 lines.
        string css = "#m{column-count:2;column-gap:0;column-fill:auto;height:100px;width:200px;line-height:20px} p{margin:0}";
        Lay l = Run("<div id=m><p id=t style='widows:3;orphans:1'>xxxxxx</p></div>", css);
        Rect[] pieces = l.Pieces("t");
        Assert.Equal(2, pieces.Length);
        Assert.Equal(60, LastLineBottom(l, pieces, 0), 2);
        Assert.Equal(60, pieces[1].Height, 2);
    }

    [Fact]
    public void ABlockWithFewerLinesThanOrphansIsKeptTogether()
    {
        string css = "#m{column-count:2;column-gap:0;column-fill:auto;height:100px;width:200px;line-height:20px} p{margin:0}";
        Lay l = Run("<div id=m>" + Block("a", 60) + "<p id=t style='orphans:4'>xxx</p></div>", css);
        Assert.Single(l.Pieces("t"));
        Assert.Equal(100, l["t"].X, 2);
    }

    [Fact]
    public void WhenOrphansAndWidowsCannotBeMetTheyAreDropped()
    {
        // 4 lines in a 2-line column with orphans 3: no allowed break, so rule 3 is dropped (§4.4) and the lines break after 2.
        string css = "#m{column-count:2;column-gap:0;column-fill:auto;height:40px;width:200px;line-height:20px} p{margin:0}";
        Lay l = Run("<div id=m><p id=t style='orphans:3;widows:3'>xxxx</p></div>", css);
        Rect[] pieces = l.Pieces("t");
        Assert.Equal(2, pieces.Length);
        Assert.Equal(40, pieces[0].Height, 2);
    }

    // ---------------------------------------------------------------- margins at breaks

    [Fact]
    public void MarginsAtAnUnforcedBreakAreTruncated()
    {
        string css = "#m{column-count:2;column-gap:0;column-fill:auto;height:100px;width:200px}";
        Lay l = Run("<div id=m>" + Block("a", 90) + Block("b", 40, "margin-top:30px") + "</div>", css);
        Assert.Equal(100, l["b"].X, 2);
        Assert.Equal(0, l["b"].Y, 2); // the 30px margin is dropped at the top of the column
    }

    [Fact]
    public void MarginsAfterAForcedBreakAreKept()
    {
        Lay l = Run("<div id=m style='column-count:2;column-gap:0;width:200px'>" + Block("a", 40, "margin-bottom:10px") + Block("b", 40, "margin-top:25px;break-before:column") + "</div>");
        Assert.Equal(100, l["b"].X, 2);
        Assert.Equal(25, l["b"].Y, 2);
    }

    [Fact]
    public void BalancingStartsFromHalfTheContentIncludingMarginsAndTruncatesTheMarginAtTheBreak()
    {
        // Multicol 1 section 7.1 leaves the balanced height to the UA; the height that holds half of the content (margins included) is kept
        // when it fits, and the margin between the two blocks is dropped at the top of the second column (Fragmentation 3 section 5.2).
        Lay l = Run("<div id=m style='column-count:2;column-gap:0;width:200px'><p id=a>x</p><p id=b>x</p></div>", "p{margin:16px 0;line-height:18px}");
        Assert.Equal(16, l["a"].Y, 2);
        Assert.Equal(100, l["b"].X, 2);
        Assert.Equal(0, l["b"].Y, 2);
        Assert.Equal(42, l["m"].Height, 2);
    }

    [Fact]
    public void ColumnHeightWithWrapMakesRowsOfColumnsBelow()
    {
        // Multicol 2 sections 4.2 and 4.4: 200px of content in two columns of 50px takes two rows, separated by the row gap.
        Lay l = Run("<div id=m style='columns:2;column-fill:auto;width:100px;column-gap:0;row-gap:10px;column-height:50px'><p id=a style='margin:0;line-height:25px;orphans:1;widows:1'>xxxxxxxx</p></div>");
        Assert.Equal(50, l.BoxOf("m").Values.ColumnHeight.Value, 2);
        Rect[] pieces = l.Pieces("a");
        Assert.Equal(4, pieces.Length);
        Assert.Equal(0, pieces[0].X, 2);
        Assert.Equal(0, pieces[0].Y, 2);
        Assert.Equal(50, pieces[1].X, 2);
        Assert.Equal(0, pieces[2].X, 2);
        Assert.Equal(60, pieces[2].Y, 2);
        Assert.Equal(110, l["m"].Height, 2);
    }

    [Fact]
    public void ColumnWrapNowrapKeepsOneRowAndOverflowsSideways()
    {
        Lay l = Run("<div id=m style='columns:2;column-fill:auto;width:100px;column-gap:0;column-height:50px;column-wrap:nowrap'><p id=a style='margin:0;line-height:25px;orphans:1;widows:1'>xxxxxxxx</p></div>");
        Rect[] pieces = l.Pieces("a");
        Assert.Equal(4, pieces.Length);
        Assert.Equal(150, pieces[3].X, 2);
        Assert.Equal(0, pieces[3].Y, 2);
        Assert.Equal(50, l["m"].Height, 2);
    }

    // ---------------------------------------------------------------- balancing edge cases (Multicol 1 section 7)

    [Fact]
    public void AColumnBreakAfterAnUnbreakableBlockBalancesAtItsHeight()
    {
        Lay l = Run("<div id=mc style='columns:10;width:800px'><div><div style='height:100px;contain:size'></div><div style='break-before:column'></div></div></div>");
        Assert.Equal(100, l["mc"].Height, 2);
    }

    [Fact]
    public void AFloatMakesRoomInTheFirstColumnWhenItDoesNotFit()
    {
        Lay l = Run("<div id=mc style='columns:2;width:200px'><div style='height:60px'></div><div style='float:left;width:100%;contain:size;height:40px'></div><div style='clear:left;height:90px'></div></div>");
        Assert.Equal(100, l["mc"].Height, 2);
    }

    [Fact]
    public void NestedBalancingGivesTheOuterTheInnersHeight()
    {
        Lay l = Run("<div id=outer style='columns:2;width:400px'><div id=inner style='columns:2;border-top:solid 3px'><div style='height:97px;contain:size'></div></div></div>");
        Assert.Equal(100, l["inner"].Height, 2);
        Assert.Equal(100, l["outer"].Height, 2);
    }

    // ---------------------------------------------------------------- slice and clone

    [Fact]
    public void SliceDropsBordersAtTheBreakAndCloneRepeatsThem()
    {
        string css = "#m{column-count:2;column-gap:0;column-fill:auto;height:100px;width:200px} #k{border:5px solid;padding:5px 0}";
        Lay slice = Run("<div id=m><div id=k>" + Block("k1", 80) + Block("k2", 40) + "</div></div>", css);
        Rect[] sp = slice.Pieces("k");
        Assert.Equal(2, sp.Length);
        Assert.Equal(100, sp[0].Height, 2);
        Fragment second = slice.Frag("k").NextOfBox;
        Assert.Equal(0, second.Border.Top, 2); // no top border at the start of the continuation
        Assert.Equal(0, slice.Frag("k").Border.Bottom, 2); // no bottom border at the break
        Assert.Equal(5, second.Border.Bottom, 2);

        Lay clone = Run("<div id=m><div id=k style='box-decoration-break:clone'>" + Block("k1", 60) + Block("k2", 40) + "</div></div>", css);
        Rect[] cp = clone.Pieces("k");
        Assert.Equal(2, cp.Length);
        Assert.Equal(5, clone.Frag("k").Border.Bottom, 2);
        Assert.Equal(5, clone.Frag("k").NextOfBox.Border.Top, 2);
        // The cloned padding and border at the bottom of the first column leave less room for content (§5.4).
        Assert.True(clone["k2"].Y >= 10 - 0.01);
    }

    // ---------------------------------------------------------------- monolithic content and overflow

    [Fact]
    public void MonolithicContentTallerThanAColumnOverflowsIt()
    {
        string css = "#m{column-count:2;column-gap:0;column-fill:auto;height:100px;width:200px}";
        Lay l = Run("<div id=m>" + Block("a", 30) + "<div id=big style='overflow:hidden;height:250px'></div>" + Block("c", 30) + "</div>", css);
        Assert.Single(l.Pieces("big"));
        Assert.Equal(250, l["big"].Height, 2);
        Assert.Equal(100, l["big"].X, 2); // it does not fit after a, so it starts the second column and overflows it
        Assert.Equal(200, l["c"].X, 2);
    }

    [Fact]
    public void ContentThatDoesNotFitMakesOverflowColumnsInTheInlineDirection()
    {
        // Multicol 1 §8: with 2 columns and 4 blocks of 60px in a 100px tall container, the extra columns go beyond the container.
        string css = "#m{column-count:2;column-gap:0;column-fill:auto;height:100px;width:200px}";
        Lay l = Run("<div id=m>" + Block("a", 60) + Block("b", 60) + Block("c", 60) + Block("d", 60) + "</div>", css);
        Assert.Equal(0, l["a"].X, 2);
        Assert.Equal(100, l["b"].X, 2);
        Assert.Equal(200, l["c"].X, 2);
        Assert.Equal(300, l["d"].X, 2);
        Assert.Equal(4, l.Columns("m").Length);
        Assert.True(l.Frag("m").ScrollableOverflow.Right >= 400 - 0.01);
    }

    [Fact]
    public void AnEmptyBoxTallerThanAColumnIsCutAcrossColumns()
    {
        string css = "#m{column-count:3;column-gap:0;column-fill:auto;height:100px;width:300px}";
        Lay l = Run("<div id=m><div id=t style='height:250px'></div></div>", css);
        Rect[] pieces = l.Pieces("t");
        Assert.Equal(3, pieces.Length);
        Assert.Equal(100, pieces[0].Height, 2);
        Assert.Equal(100, pieces[1].Height, 2);
        Assert.Equal(50, pieces[2].Height, 2);
    }

    // ---------------------------------------------------------------- nested containers (Multicol 1 section 8, Fragmentation 3 section 4)

    [Fact]
    public void ANestedContainerFillsTheRoomLeftInTheOuterColumnThenContinuesInTheNext()
    {
        // The inner container starts 50px down a 100px outer column: its first row of columns is 50px tall, and the block that does not fit
        // there starts a taller row in the next outer column, so the inner container is cut between the outer columns.
        string css = "#o{column-count:2;column-gap:0;column-fill:auto;width:200px;height:100px}#i{column-count:2;column-gap:0;column-fill:auto}";
        Lay l = Run("<div id=o>" + Block("a", 50) + "<div id=i>" + Block("b", 50) + "<div id=c style='height:100px;break-inside:avoid'></div></div></div>", css);
        Assert.Equal(0, l["b"].X, 2);
        Assert.Equal(50, l["b"].Y, 2);
        Assert.Equal(100, l["c"].X, 2); // the second outer column
        Assert.Equal(0, l["c"].Y, 2);
        Assert.Equal(2, l.Pieces("i").Length);
    }

    // ---------------------------------------------------------------- column-span, rules, gaps, direction

    [Fact]
    public void SpannerSplitsTheFlowIntoRows()
    {
        Lay l = Run("<div id=m style='column-count:2;column-gap:0;width:200px'>" + Block("a", 40) + Block("b", 40) + Block("s", 30, "column-span:all") + Block("c", 40) + Block("d", 40) + "</div>");
        Assert.Equal(new Rect(0, 0, 100, 40), l["a"]);
        Assert.Equal(new Rect(100, 0, 100, 40), l["b"]);
        Assert.Equal(new Rect(0, 40, 200, 30), l["s"]);
        Assert.Equal(new Rect(0, 70, 100, 40), l["c"]);
        Assert.Equal(new Rect(100, 70, 100, 40), l["d"]);
        Assert.Equal(110, l["m"].Height, 2);
        Assert.Equal(4, l.Columns("m").Length);
    }

    [Fact]
    public void ASpannerInsideABlockSpansTheContainerAndSplitsTheBlock()
    {
        // Multicol 1 section 6.1: the spanner is as wide as the container whatever padding the blocks around it have, and the block is
        // cut in two pieces, one in each row of columns.
        Lay l = Run("<div id=m style='column-count:2;column-gap:0;width:200px'><div id=w style='padding:0 10px'>" + Block("a", 40) + Block("s", 30, "column-span:all") + Block("b", 40) + "</div></div>");
        Assert.Equal(new Rect(0, 40, 200, 30), l["s"]);
        Assert.Equal(2, l.Pieces("w").Length);
        Assert.Equal(40, l["a"].Y + l["a"].Height, 2);
        Assert.Equal(70, l["b"].Y, 2);
    }

    [Fact]
    public void ABlockOfAGivenHeightKeepsItAcrossASpanner()
    {
        // The spanner takes none of the block's 100px: 40px before it, 60px after it, and what follows the block moves down by the spanner.
        Lay l = Run("<div id=m style='column-count:1;width:200px'><div id=w style='height:100px'>" + Block("a", 40) + Block("s", 30, "column-span:all") + Block("b", 60) + "</div>" + Block("z", 10) + "</div>");
        Assert.Equal(40, l["a"].Height, 2);
        Assert.Equal(40, l["s"].Y, 2);
        Assert.Equal(70, l["b"].Y, 2);
        Assert.Equal(130, l["z"].Y, 2);
    }

    [Fact]
    public void APositionedBoxBreaksByItsOwnContentAndGrowsByWhatMoved()
    {
        // Position 3 section 4.1 / Break 3 section 5.1: the 50px box that must not break would cross the end of the 100px column, so it
        // starts the next column and the positioned box, which holds its content, becomes 10px taller.
        Lay l = Run("<div id=m style='columns:2;column-fill:auto;column-gap:0;width:100px;height:100px'><div style='position:relative;height:190px;width:50px'>"
            + "<div id=x style='position:absolute;bottom:0;width:50px'><div style='height:90px'></div>" + Block("b", 50) + "<div style='height:50px'></div></div></div></div>");
        Rect[] p = l.Pieces("x");
        Assert.Equal(2, p.Length);
        Assert.Equal(100, p[0].Height, 2);
        Assert.Equal(100, p[1].Height, 2);
        Assert.Equal(0, l.Pieces("b")[0].Y, 2);
    }

    [Fact]
    public void ARelativeOffsetMovesEveryPieceAfterTheColumnsAreCut()
    {
        // Position 3 section 3.1 with Break 3 section 5.3: the 150px box breaks where it would unshifted (100px columns), and each of its two pieces is then moved by the offset.
        Lay l = Run("<div id=m style='columns:2;column-fill:auto;column-gap:0;width:200px;height:100px'><div id=r style='position:relative;left:7px;top:20px;height:150px'></div></div>");
        Rect[] p = l.Pieces("r");
        Assert.Equal(2, p.Length);
        Assert.Equal(100, p[0].Height, 2);
        Assert.Equal(50, p[1].Height, 2);
        Assert.Equal(20, p[0].Y, 2);
        Assert.Equal(7, p[0].X, 2);
        Assert.Equal(107, p[1].X, 2);
    }

    [Fact]
    public void ForcedBreaksBeyondTheColumnCountMakeTheContainerAsTallAsItsTallestColumn()
    {
        // Multicol 1 section 8: three forced columns in a two-column container leave nothing to balance; the height is the tallest column's.
        Lay l = Run("<div id=m style='columns:2;column-gap:0;width:100px'><div style='height:20px'></div><div style='break-before:column;height:40px'></div><div style='break-before:column;height:100px'></div></div>");
        Assert.Equal(100, l["m"].Height, 2);
    }

    [Fact]
    public void ARowBelowASpannerIsAsTallAsWhatIsLeftOfItsGridRow()
    {
        // Multicol 2 section 4.4: the rows lie on a grid from the container's top (20px columns, 10px gaps). The row before the spanner is
        // balanced (5px), the spanner follows it, and the content after it fills the rest of the first grid row (10px) before the next row begins at 30px.
        Lay l = Run("<div id=m style='columns:2;column-gap:0;width:100px;column-height:20px;column-wrap:wrap;row-gap:10px'><div style='height:10px'></div>"
            + "<div id=s style='column-span:all;height:5px'></div><div id=b style='height:30px'></div></div>");
        Assert.Equal(5, l["s"].Y, 2);
        Rect[] p = l.Pieces("b");
        Assert.Equal(4, p.Length);
        Assert.Equal(10, p[0].Y, 2);
        Assert.Equal(10, p[0].Height, 2);
        Assert.Equal(30, p[2].Y, 2);
        Assert.Equal(5, p[2].Height, 2);
    }

    [Fact]
    public void TheLastRowOfAWrappedContainerBalancesInsideTheColumnHeight()
    {
        // Multicol 2 section 4.2: 180px in 50px columns fills the first row of two columns and balances the rest, 40px and 40px.
        Lay l = Run("<div id=m style='columns:2;column-gap:0;row-gap:10px;column-wrap:wrap;height:50px;width:100px'><div id=a style='height:180px'></div></div>");
        Rect[] p = l.Pieces("a");
        Assert.Equal(4, p.Length);
        Assert.Equal(50, p[0].Height, 2);
        Assert.Equal(40, p[2].Height, 2);
        Assert.Equal(40, p[3].Height, 2);
    }

    [Fact]
    public void TheRowsOfAWrappingContainerContinueInTheNextOuterColumn()
    {
        // Fragmentation 3 section 4: 40px rows 20px apart in 120px outer columns: two rows fit, the gap at the break is truncated.
        Lay l = Run("<div style='columns:2;column-fill:auto;column-gap:0;width:200px;height:120px'><div style='column-count:1;column-height:40px;column-wrap:wrap;row-gap:20px'>"
            + Block("a", 40) + Block("b", 40) + Block("c", 40) + Block("d", 40) + "</div></div>");
        Assert.Equal((0, 60), (l["a"].X, l["b"].Y));
        Assert.Equal((100, 0), (l["c"].X, l["c"].Y));
        Assert.Equal((100, 60), (l["d"].X, l["d"].Y));
    }

    [Fact]
    public void APositionedGridChildStaysWhereItsOffsetPutsItInTheContainer()
    {
        // The containing block is the multi-column container itself, so the columns that cut the grid do not move the box.
        Lay l = Run("<div style='position:relative;columns:2;column-fill:auto;column-gap:0;width:200px;height:100px'><div style='display:grid;grid-template-rows:150px'>"
            + "<div></div><div id=x style='position:absolute;top:80px;left:0;width:10px;height:10px'></div></div></div>");
        Assert.Equal((0, 80), (l["x"].X, l["x"].Y));
    }

    [Fact]
    public void APositionedBoxAfterASpannerSitsInTheRowThatFollowsIt()
    {
        // Position 3 section 4.1: a box with no offsets sits where it would in the flow, which is below the spanner here, not at the container's top.
        Lay l = Run("<div id=m style='columns:2;column-gap:0;width:200px'>" + Block("a", 20) + Block("s", 10, "column-span:all") + Block("b", 20) + "<div id=x style='position:absolute;width:10px;height:10px'></div></div>");
        Assert.True(l["x"].Y >= 30 - 0.01, "the box starts below the spanner");
    }

    [Fact]
    public void AFloatThatMustNotBreakMovesToTheNextColumnWhole()
    {
        // Break 3 section 5.1: the 100px float does not fit in the 50px left of the first column and must stay whole, fits a whole column, and moves.
        Lay l = Run("<div id=m style='columns:2;column-fill:auto;column-gap:0;width:100px;height:100px'>" + Block("a", 50) + "<div style='height:100px'><div id=f style='float:left;break-inside:avoid;width:100%;height:100px'></div></div></div>");
        Rect[] p = l.Pieces("f");
        Assert.Single(p);
        Assert.Equal(50, p[0].X, 2);
        Assert.Equal(0, p[0].Y, 2);
    }

    [Fact]
    public void AFloatThatMayBreakInsideAnEmptyBlockIsCutWhereTheColumnEnds()
    {
        // Break 3 section 5.1: the 100px float starts at 50px in a 100px column and may break, so it continues in the second column, and the
        // box that clears it follows its last fragment there.
        Lay l = Run("<div id=m style='columns:2;column-fill:auto;column-gap:0;width:100px;height:100px'>" + Block("a", 50) + "<div><div id=f style='float:left;width:100%;height:100px'></div></div><div id=c style='clear:both;height:50px'></div></div>");
        Rect[] p = l.Pieces("f");
        Assert.Equal(2, p.Length);
        Assert.Equal(50, p[0].Height, 2);
        Assert.Equal(50, p[1].Height, 2);
        Assert.Equal(50, l["c"].X, 2);
        Assert.Equal(50, l["c"].Y, 2);
    }

    [Fact]
    public void ABoxThatFlowsPastAFloatPushedToTheNextColumnContinuesInTheColumnThatPushedIt()
    {
        // Break 3 section 5.1: the float that must stay whole goes to the second column, and the block formatting context root after it
        // is not displaced by it in the first, where it continues from the 70px of in-flow content.
        Lay l = Run("<div id=m style='columns:4;column-fill:auto;column-gap:0;width:100px;height:100px'>" + Block("a", 70) + "<div id=f style='float:left;break-inside:avoid;width:100%;height:100px'></div><div id=r style='display:flow-root;width:100%;height:230px'></div></div>");
        Rect[] f = l.Pieces("f");
        Assert.Single(f);
        Assert.Equal(25, f[0].X, 2);
        Rect[] r = l.Pieces("r");
        Assert.Equal(0, r[0].X, 2);
        Assert.Equal(70, r[0].Y, 2);
        Assert.Equal(230, r[0].Height + r[1].Height + r[2].Height, 2);
    }

    [Fact]
    public void ABreakInsideTheTrailingMarginOfABlockDropsTheRestOfTheMargin()
    {
        // Break 3 section 5.2: the 50px margin after the 70px child is cut by the end of the 100px column, so the flow root ends there and
        // the forced break before the next box, which would begin the second column, has nothing to break.
        Lay l = Run("<div id=m style='columns:2;column-fill:auto;column-gap:0;width:100px;height:100px'><div id=r style='display:flow-root'><div style='height:70px;margin-bottom:50px'></div></div><div id=n style='break-before:column;height:100px'></div></div>");
        Assert.Equal(50, l["n"].X, 2);
        Assert.Equal(0, l["n"].Y, 2);
    }

    [Fact]
    public void ABoxThatClearsAFloatStartsTheNextColumnWhenTheFloatEndsTheFirst()
    {
        // Break 3 section 4.1 class C: the floats stay in the first column, the clearing box that follows them starts the second.
        Lay l = Run("<div id=m style='columns:2;column-fill:auto;column-gap:0;width:100px;height:100px'>" + Block("a", 50) + "<div><div id=f style='float:left;width:100%;height:50px'></div><div id=c style='clear:left;height:100px'></div></div></div>");
        Assert.Equal(0, l["f"].X, 2);
        Assert.Equal(50, l["c"].X, 2);
        Assert.Equal(0, l["c"].Y, 2);
    }

    [Fact]
    public void ASpannerOfAContainerInsideAColumnIsCutWithTheOuterColumns()
    {
        // Multicol 1 section 6.1 with Fragmentation 3 section 4.4: the inner container's spanners are blocks that the outer 100px column cuts.
        Lay l = Run("<div style='columns:2;width:100px;height:100px;column-fill:auto;column-gap:0'><div id=i style='columns:2;column-gap:0'><div style='height:40px'></div><div id=s style='column-span:all;height:60px'></div><div id=t style='column-span:all;height:100px'></div></div></div>");
        Rect[] p = l.Pieces("t");
        Assert.Equal(2, p.Length);
        Assert.Equal(0, p[0].X, 2);
        Assert.Equal(50, p[1].X, 2);
        Assert.Equal(100, p[0].Height + p[1].Height, 2);
    }

    [Fact]
    public void ForcedBreaksInAWrappedContainerMakeOneColumnEach()
    {
        // Multicol 2 section 4.2: four boxes with a column break after each fill two rows of two columns; balancing the last row does
        // not take the break that began it a second time.
        string items = Block("a", 1, "break-after:column") + Block("b", 1, "break-after:column") + Block("c", 1, "break-after:column") + Block("d", 1, "break-after:column");
        Lay l = Run("<div id=m style='columns:2;column-height:25px;column-wrap:wrap;gap:0;width:100px'>" + items + "</div>");
        Assert.Equal(50, l["m"].Height, 2);
        Assert.Equal(0, l["c"].X, 2);
        Assert.Equal(50, l["d"].X, 2);
    }

    [Fact]
    public void ABreakBeforeASpannerOfAContainerInsideAColumnStartsTheNextColumn()
    {
        // Break 3 section 3.1: break-before: column on the spanner is a forced break between the pieces the outer columns cut.
        Lay l = Run("<div style='columns:2;width:100px;height:100px;column-fill:auto;column-gap:0'><div style='columns:2;column-gap:0'><div style='height:60px'></div><div id=s style='column-span:all;break-before:column;height:30px'></div></div></div>");
        Assert.Equal(50, l["s"].X, 2);
        Assert.Equal(0, l["s"].Y, 2);
    }

    [Fact]
    public void ANegativeMarginBetweenSpannersPullsTheSecondOneUp()
    {
        Lay l = Run("<div style='columns:2;width:100px'><div style='column-span:all;height:100px;margin-bottom:-30px'></div><div id=t style='column-span:all;height:40px'></div></div>");
        Assert.Equal(70, l["t"].Y, 2);
    }

    [Fact]
    public void ColumnGapSeparatesTheColumns()
    {
        Lay l = Run("<div id=m style='column-count:3;column-gap:30px;width:360px'>" + Block("a", 20, "break-after:column") + Block("b", 20, "break-after:column") + Block("c", 20) + "</div>");
        Assert.Equal(100, l["a"].Width, 2); // (360 - 60) / 3
        Assert.Equal(130, l["b"].X, 2);
        Assert.Equal(260, l["c"].X, 2);
    }

    [Fact]
    public void RightToLeftContainersPlaceTheFirstColumnAtTheRight()
    {
        Lay l = Run("<div id=m style='column-count:2;column-gap:0;width:200px;direction:rtl'>" + Block("a", 30, "break-after:column") + Block("b", 30) + "</div>");
        Assert.Equal(100, l["a"].X, 2);
        Assert.Equal(0, l["b"].X, 2);
    }

    [Fact]
    public void NestedMulticolContainersLayOutInsideColumns()
    {
        Lay l = Run("<div id=o style='column-count:2;column-gap:0;width:400px'><div id=i style='column-count:2;column-gap:0'>" + Block("a", 20) + Block("b", 20) + "</div>" + Block("c", 20, "break-before:column") + "</div>");
        Assert.Equal(200, l["i"].Width, 2);
        Assert.Equal(0, l["i"].X, 2);
        Assert.Equal(20, l["i"].Height, 2); // balanced: one block per inner column
        Assert.Equal(100, l["b"].X, 2);
        Assert.Equal(200, l["c"].X, 2);
    }

    [Fact]
    public void ABlockInsideAnInlineContainerSplitsOnlyAtColumnBoundaries()
    {
        // Floats are not cut by a break: a float that starts in a column stays whole in it.
        string css = "#m{column-count:2;column-gap:0;column-fill:auto;height:100px;width:200px}";
        Lay l = Run("<div id=m>" + Block("a", 60) + "<div id=f style='float:left;width:50px;height:80px'></div>" + Block("c", 60) + "</div>", css);
        Assert.Single(l.Pieces("f"));
    }

    // ---------------------------------------------------------------- intrinsic sizes

    [Fact]
    public void MulticolContainersHaveColumnBasedIntrinsicWidths()
    {
        Lay l = Run("<div id=m style='column-count:3;column-gap:10px;float:left'><div style='width:100px;height:10px'></div></div>");
        l.Engine.GetIntrinsicSizes(l.BoxOf("m"), out double min, out double max);
        Assert.Equal(320, min, 2); // 3 x 100 + 2 x 10
        Assert.Equal(320, max, 2);
        Assert.Equal(320, l["m"].Width, 2);
    }

    // ---------------------------------------------------------------- repeatability

    [Fact]
    public void LayingOutTwiceGivesTheSameFragments()
    {
        string css = "#m{column-count:3;column-gap:10px;width:700px}";
        string body = "<div id=m>" + Block("a", 50) + Block("b", 70) + "<p id=t style='margin:0;line-height:20px'>xxxxxxxx</p>" + Block("s", 20) + "</div>";
        Lay l = Run(body, css);
        string first = l.F.Dump();
        l.Engine.Layout(l.P.Boxes, new LayoutInput(800, double.NaN, new NoFonts()), l.F);
        Assert.Equal(first, l.F.Dump());
    }

    [Fact]
    public void RelayoutOfAnUnchangedMulticolPageAllocatesNothing()
    {
        var sb = new System.Text.StringBuilder("<div id=m style='column-count:4;column-gap:10px;width:780px'>");
        for (int i = 0; i < 1000; i++)
        {
            sb.Append("<div style='height:").Append(10 + (i % 7)).Append("px;margin:2px 0").Append(i % 50 == 0 ? ";break-before:column" : string.Empty).Append("'></div>");
        }

        sb.Append("</div>");
        Lay l = Run(sb.ToString());
        for (int i = 0; i < 3; i++)
        {
            l.Engine.Layout(l.P.Boxes, new LayoutInput(800, double.NaN, new NoFonts()), l.F);
        }

        var input = new LayoutInput(800, double.NaN, new NoFonts());
        TestSupport.Allocation.AssertZero(() => l.Engine.Layout(l.P.Boxes, input, l.F), "relayout of an unchanged multicol page");
        Assert.True(l.Columns("m").Length >= 4);
    }

    [Fact]
    public void ManyColumnsAreCappedAndStayFast()
    {
        // 10,000 one-pixel columns of 1px: the count is bounded by the engine's limit.
        Lay l = Run("<div id=m style='column-width:1px;column-gap:0;width:20000px'>" + Block("a", 10, "break-after:column") + "</div>");
        ComputedValues v = l.BoxOf("m").Values;
        BlockLayoutEngine.ResolveColumns(in v, 20000, out _, out _, out int n);
        Assert.Equal(10_000, n);
    }

    [Fact]
    public void ThousandsOfForcedBreaksMakeThousandsOfColumns()
    {
        var sb = new System.Text.StringBuilder("<div id=m style='column-count:10000;column-gap:0;width:10000px'>");
        for (int i = 0; i < 10_000; i++)
        {
            sb.Append("<div style='height:5px;break-after:column'></div>");
        }

        sb.Append("</div>");
        Lay l = Run(sb.ToString(), width: 10000);
        Assert.Equal(10_000, l.Columns("m").Length);
        Assert.Equal(5, l["m"].Height, 2);
    }

    [Fact]
    public void ALongBalancedParagraphStaysWithinTheBalancingBound()
    {
        string text = new string('x', 100_000);
        Lay l = Run("<div id=m style='column-count:4;column-gap:0;width:400px;line-height:10px'><p id=t style='margin:0'>" + text + "</p></div>", width: 400);
        // 100,000 lines of 10px in 4 columns: 250,000px each.
        Assert.Equal(250_000, l["m"].Height, 1);
        Assert.Equal(4, l.Columns("m").Length);
    }

    [Fact]
    public void DeeplyNestedBlocksInColumnsDoNotRecurse()
    {
        var sb = new System.Text.StringBuilder("<div id=m style='column-count:2;column-gap:0;width:200px'>");
        for (int i = 0; i < 3_000; i++)
        {
            sb.Append("<div>");
        }

        sb.Append("<div style='height:30px'></div><div style='height:30px'></div>");
        for (int i = 0; i < 3_000; i++)
        {
            sb.Append("</div>");
        }

        sb.Append("</div>");
        Lay l = Run(sb.ToString());
        Assert.Equal(30, l["m"].Height, 2);
        Assert.Equal(2, l.Columns("m").Length);
    }
    [Fact]
    public void TheRoomBelowTheLastChildOfABoxCanBeCut()
    {
        // Fragmentation 3 §4.1 class C: a box taller than its content breaks in the empty part below the content.
        string css = "#m{column-count:3;column-gap:0;column-fill:auto;height:100px;width:300px}";
        Lay l = Run("<div id=m><div id=t style='height:250px'>" + Block("c", 30) + "</div></div>", css);
        Rect[] pieces = l.Pieces("t");
        Assert.Equal(3, pieces.Length);
        Assert.Equal(30, l["c"].Height, 2);
        Assert.Equal(0, l["c"].X, 2);
        Assert.Equal(50, pieces[2].Height, 2);
    }

    [Fact]
    public void ColumnsInsideAFlexItemSurviveTheTrialLayouts()
    {
        Lay l = Run("<div style='display:flex;width:400px'><div id=m style='column-count:2;column-gap:0;flex:1 1 auto'>" + Block("a", 50) + Block("b", 50) + "</div><div style='width:100px;height:10px'></div></div>");
        Assert.Equal(2, l.Columns("m").Length);
        Assert.Equal(300, l["m"].Width, 2);
        Assert.Equal(150, l["b"].X, 2);
        Assert.Equal(50, l["m"].Height, 2);
    }

    [Fact]
    public void AbsolutelyPositionedBoxesInColumnsStayWhole()
    {
        string css = "#m{column-count:2;column-gap:0;column-fill:auto;height:100px;width:200px;position:relative}";
        Lay l = Run("<div id=m>" + Block("a", 60) + "<div id=abs style='position:absolute;left:5px;top:10px;width:10px;height:10px'></div>" + Block("b", 60) + "</div>", css);
        Assert.Single(l.Pieces("abs"));
        Assert.Equal(100, l["b"].X, 2);
    }

    [Fact]
    public void BreakInsideAvoidColumnKeepsABoxTogetherOnlyInColumns()
    {
        string css = "#m{column-count:2;column-gap:0;column-fill:auto;height:100px;width:200px}";
        Lay column = Run("<div id=m>" + Block("a", 60) + "<div id=k style='break-inside:avoid-column'>" + Block("k1", 30) + Block("k2", 30) + "</div></div>", css);
        Assert.Single(column.Pieces("k"));
        Lay page = Run("<div id=m>" + Block("a", 60) + "<div id=k style='break-inside:avoid-page'>" + Block("k1", 30) + Block("k2", 30) + "</div></div>", css);
        Assert.Equal(2, page.Pieces("k").Length);
    }

    [Fact]
    public void LinesKnowTheColumnTheyLandedIn()
    {
        string css = "#m{column-count:2;column-gap:0;column-fill:auto;height:60px;width:200px;line-height:20px} p{margin:0}";
        Lay l = Run("<div id=m><p id=t style='orphans:1;widows:1'>xxxxx</p></div>", css);
        int[] cols = l.PieceColumns("t");
        Assert.Equal([0, 1], cols);
        int zero = 0, one = 0;
        for (Fragment f = l.Frag("t"); !f.IsNull; f = f.NextOfBox)
        {
            for (Fragment c = f.FirstChild; !c.IsNull; c = c.NextSibling)
            {
                Assert.Equal(f.FragmentainerIndex, c.FragmentainerIndex);
                if (c.FragmentainerIndex == 0)
                {
                    zero++;
                }
                else
                {
                    one++;
                }
            }
        }

        Assert.Equal(3, zero);
        Assert.Equal(2, one);
    }

    [Fact]
    public void ColumnsOfAnEmptyContainerCreateNoFragments()
    {
        Lay l = Run("<div id=m style='column-count:3;width:300px'></div>");
        Assert.Empty(l.Columns("m"));
        Assert.Equal(0, l["m"].Height, 2);
    }

    [Fact]
    public void AMinHeightLargerThanTheColumnsKeepsBalancedColumns()
    {
        Lay l = Run("<div id=m style='column-count:2;column-gap:0;min-height:200px;width:200px'>" + Block("a", 30) + Block("b", 30) + "</div>");
        Assert.Equal(200, l["m"].Height, 2);
        Assert.Equal(100, l["b"].X, 2);
    }

    // CSS Overflow 4 section 5.3.3: continue: discard keeps the columns that fit the container and drops the rest; the columns
    // before the overflow still fill to the container height.
    [Fact]
    public void DiscardKeepsFullColumnsAndDropsOverflow()
    {
        Lay l = Run("<div id=m style='column-count:3;column-gap:0;height:40px;width:300px;continue:discard'>" + Block("a", 20) + Block("b", 20) + Block("c", 20) + Block("d", 20) + Block("e", 20) + Block("f", 20) + Block("g", 20) + "</div>");
        Assert.Equal(new Rect(0, 0, 100, 20), l["a"]);
        Assert.Equal(new Rect(0, 20, 100, 20), l["b"]);
        Assert.Equal(new Rect(100, 0, 100, 20), l["c"]);
        Assert.Equal(new Rect(100, 20, 100, 20), l["d"]);
        Assert.Equal(new Rect(200, 0, 100, 20), l["e"]);
        Assert.Equal(new Rect(200, 20, 100, 20), l["f"]);
        Assert.Equal(40, l["m"].Height, 2);
        Assert.Equal(3, l.Columns("m").Length);
    }

    [Fact]
    public void DiscardIgnoresWidowsInTheLastKeptColumn()
    {
        Lay l = Run("<div id=m style='column-count:3;column-gap:0;height:2px;width:300px;continue:discard;font-size:1px;line-height:1px'>1234567</div>");
        Assert.Equal(3, l.Columns("m").Length);
        int lines = 0;
        for (Fragment c = l.Columns("m")[2].FirstChild; !c.IsNull; c = c.NextSibling)
        {
            lines += c.Kind == FragmentKind.Line ? 1 : 0;
        }

        Assert.Equal(2, lines);
    }

    [Fact]
    public void FloatBelowItsBlockInTheLastColumnMovesToTheNextColumn()
    {
        // Fragmentation 3 section 5.1: the float starts where the block ends, which is also where the first column ends.
        Lay l = Run("<div id=m style='column-count:2;column-gap:0;column-fill:auto;height:100px;width:100px'><div><div style='height:100px'></div><div id=f style='float:left;width:50px;height:100px'></div></div></div>");
        Assert.Equal(2, l.Columns("m").Length);
        Assert.False(l.Columns("m")[1].FirstChild.IsNull);
        Assert.Equal(l["m"].X + 50, l["f"].X, 2);
    }
}
