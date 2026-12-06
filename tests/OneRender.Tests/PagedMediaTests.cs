using System.Linq;
using OneRender.Image;
using OneRender.Paged;
using OneRender.Painting;

namespace OneRender.Tests;

public class PagedMediaTests
{
    private static readonly PageGeometry Small = new(400, 300, 20, 20, 20, 20);

    private static PagedDocument Doc(string html, PageGeometry? page = null) =>
        PagedDocument.Create("<!DOCTYPE html><html><head><style>html,body{margin:0}" + html, new PagedOptions(FontProviders.CreateDefault()) { DefaultPage = page ?? Small });

    private static string Block(int count, int height = 100, string cls = "b") =>
        string.Concat(Enumerable.Range(0, count).Select(i => $"<div class='{cls}' id='b{i}' style='height:{height}px'>block {i}</div>"));

    [Fact]
    public void ADocumentWithNothingToPlaceIsOneEmptyPage()
    {
        // A frameset lays out no boxes, so the planner places nothing; the document still has one page.
        PagedDocument d = PagedDocument.Create("<!DOCTYPE html><frameset cols='*,100'><frame src='about:blank'><frame src='about:blank'></frameset>", new PagedOptions(FontProviders.CreateDefault()) { DefaultPage = Small });
        Assert.Equal(1, d.PageCount);
        Assert.False(d.GetPage(0).IsBlank);
    }

    [Fact]
    public void NegativeMarginsAroundASmallPageAreaKeepThePageBoxAtLeastOnePixel()
    {
        // Paged Media 3 section 5.2: margins of -3px around a 5px area sum to a page box of -1px; the box keeps a positive size.
        PagedDocument d = Doc("@page{margin:-3px;height:5px}</style></head><body>" + Block(2, 50));
        for (int i = 0; i < d.PageCount; i++)
        {
            PageGeometry g = d.GetPage(i).Geometry;
            Assert.True(g.Width >= 1 && g.Height >= 1, "page " + i + " is " + g.Width + " by " + g.Height);
        }
    }

    [Fact]
    public void PageSizeAndMarginsComeFromTheRule()
    {
        PagedDocument d = Doc("@page{size:200px 150px;margin:10px 20px 30px 40px}</style></head><body>" + Block(3, 50));
        PageGeometry g = d.GetPage(0).Geometry;
        Assert.Equal(200, g.Width);
        Assert.Equal(150, g.Height);
        Assert.Equal((10, 20, 30, 40), (g.MarginTop, g.MarginRight, g.MarginBottom, g.MarginLeft));
        // 110 px of page area: two 50 px blocks fit, the third goes on a second page.
        Assert.Equal(2, d.PageCount);
    }

    [Theory]
    [InlineData("A4", 793.7007874, 1122.5196850)]
    [InlineData("letter landscape", 1056, 816)]
    [InlineData("landscape", 400, 300)]
    [InlineData("10cm", 377.9527559, 377.9527559)]
    [InlineData("A5 portrait", 559.3700787, 793.7007874)]
    public void SizeKeywordsAndOrientation(string size, double w, double h)
    {
        PagedDocument d = Doc("@page{size:" + size + ";margin:0}</style></head><body>" + Block(1, 10));
        Assert.Equal(w, d.GetPage(0).Geometry.Width, 3);
        Assert.Equal(h, d.GetPage(0).Geometry.Height, 3);
    }

    [Fact]
    public void LandscapeTurnsTheDefaultSize()
    {
        PagedDocument d = Doc("@page{size:landscape;margin:0}</style></head><body>" + Block(1, 10), new PageGeometry(300, 400, 0, 0, 0, 0));
        Assert.Equal(400, d.GetPage(0).Geometry.Width);
        Assert.Equal(300, d.GetPage(0).Geometry.Height);
    }

    [Fact]
    public void PageSelectorsCascadeBySpecificity()
    {
        // :first beats the plain rule, :left beats :right on a left page, a name beats a pseudo-class.
        PagedDocument d = Doc("@page{margin:10px}@page:first{margin-top:50px}@page:left{margin-left:70px}@page:right{margin-right:60px}@page wide{size:600px 300px;margin:5px}div.s{page:wide}</style></head><body>"
            + Block(2, 240) + Block(2, 240));
        Assert.Equal(50, d.GetPage(0).Geometry.MarginTop);
        Assert.Equal(60, d.GetPage(0).Geometry.MarginRight);
        Assert.Equal(10, d.GetPage(0).Geometry.MarginLeft);
        Assert.Equal(70, d.GetPage(1).Geometry.MarginLeft);
        Assert.Equal(10, d.GetPage(1).Geometry.MarginTop);
    }

    [Fact]
    public void ANamedPageForcesBreaksAndTakesItsOwnSize()
    {
        PagedDocument d = Doc("@page{size:300px 200px;margin:0}@page wide{size:500px 200px;margin:0}.w{page:wide;height:20px}</style></head><body><div style='height:20px'>a</div><div class='w'>b</div><div class='w'>c</div><div style='height:20px'>d</div>");
        Assert.Equal(3, d.PageCount);
        Assert.Null(d.GetPage(0).Name);
        Assert.Equal("wide", d.GetPage(1).Name);
        Assert.Equal(500, d.GetPage(1).Geometry.Width);
        Assert.Null(d.GetPage(2).Name);
    }

    [Fact]
    public void BreakToLeftInsertsABlankPage()
    {
        // Page 1 is a right page, so a forced break to a left page keeps page 2 and a break to a right page leaves one blank.
        PagedDocument left = Doc("@page{margin:0}</style></head><body><div style='height:20px'>a</div><div style='break-before:left;height:20px'>b</div>");
        Assert.Equal(2, left.PageCount);
        Assert.False(left.GetPage(1).IsBlank);
        Assert.False(left.GetPage(1).IsRight);

        PagedDocument right = Doc("@page{margin:0}</style></head><body><div style='height:20px'>a</div><div style='break-before:right;height:20px'>b</div>");
        Assert.Equal(3, right.PageCount);
        Assert.True(right.GetPage(1).IsBlank);
        Assert.False(right.GetPage(2).IsBlank);
        Assert.True(right.GetPage(2).IsRight);

        PagedDocument verso = Doc("@page{margin:0}</style></head><body><div style='height:20px'>a</div><div style='break-before:verso;height:20px'>b</div>");
        Assert.Equal(2, verso.PageCount);
        PagedDocument recto = Doc("@page{margin:0}</style></head><body><div style='height:20px'>a</div><div style='break-before:recto;height:20px'>b</div>");
        Assert.Equal(3, recto.PageCount);
    }

    [Fact]
    public void RightToLeftDocumentsStartOnALeftPage()
    {
        PagedDocument d = Doc("@page{margin:0}html{direction:rtl}</style></head><body><div style='height:20px'>a</div><div style='break-before:verso;height:20px'>b</div>");
        Assert.False(d.GetPage(0).IsRight);
        Assert.Equal(2, d.PageCount);
        Assert.True(d.GetPage(1).IsRight);

        // recto is the left page of a right-to-left document, so the second page cannot be it without a blank one.
        PagedDocument r = Doc("@page{margin:0}html{direction:rtl}</style></head><body><div style='height:20px'>a</div><div style='break-before:recto;height:20px'>b</div>");
        Assert.Equal(3, r.PageCount);
    }

    [Fact]
    public void MarginBoxesAreDrawnOnEveryPage()
    {
        PagedDocument d = Doc("@page{size:400px 300px;margin:40px;@top-center{content:'Header'}@bottom-right{content:'Page ' counter(page) ' of ' counter(pages)}}</style></head><body>" + Block(4, 100));
        Assert.Equal(2, d.PageCount);
        DisplayList l0 = d.GetPageLayer(0)!;
        DisplayList l1 = d.GetPageLayer(1)!;
        Assert.NotNull(l0);
        Assert.NotSame(l0, l1);
        string t0 = RunText(l0), t1 = RunText(l1);
        Assert.Contains("Header", t0);
        Assert.Contains("Page 1 of 2", t0);
        Assert.Contains("Page 2 of 2", t1);
    }

    [Fact]
    public void ThePageCounterFollowsTheCounterPropertiesOfThePageContext()
    {
        // Paged Media 3 section 8.1: counter-increment on the page context changes the step.
        PagedDocument d = Doc("@page{size:400px 300px;margin:40px;counter-increment:page 2;@bottom-center{content:counter(page)}}</style></head><body>" + Block(5, 100));
        Assert.Equal(3, d.PageCount);
        Assert.Contains("2", RunText(d.GetPageLayer(0)!));
        Assert.Contains("4", RunText(d.GetPageLayer(1)!));
        Assert.Contains("6", RunText(d.GetPageLayer(2)!));

        // Lists 3 section 4.4: counter-set applies after the increment, so the first page shows exactly the value set.
        PagedDocument s = Doc("@page{size:400px 300px;margin:40px;@bottom-center{content:counter(page)}}@page:first{counter-set:page 10}</style></head><body>" + Block(3, 100));
        Assert.Contains("10", RunText(s.GetPageLayer(0)!));
        Assert.Contains("11", RunText(s.GetPageLayer(1)!));
    }

    [Fact]
    public void NamedCountersOfThePageContextCarryFromPageToPageAndMarginBoxesChangeOnlyTheirOwnCopy()
    {
        // Paged Media 3 section 8.1: the page context's increment accumulates over the pages (document value 10: 11, 12); a margin box's
        // own reset and increment show in that box only.
        PagedDocument d = Doc("html{counter-reset:foo 10}@page{size:400px 300px;margin:40px;counter-increment:foo;@top-left{content:counter(foo)}@bottom-right{counter-reset:foo 2;counter-increment:foo;content:counter(foo)}}</style></head><body>" + Block(4, 100));
        Assert.Equal(2, d.PageCount);
        string t0 = RunText(d.GetPageLayer(0)!), t1 = RunText(d.GetPageLayer(1)!);
        Assert.Contains("11", t0);
        Assert.Contains("3", t0);
        Assert.Contains("12", t1);
    }

    // Min-content zero and no margins: the sizes are the old max-content ones.
    private static void Share(double avail, bool[] gen, double[] max, double?[] fixedSize, double[] outer)
    {
        var auto = new bool[3];
        var fix = new double[3];
        for (int k = 0; k < 3; k++)
        {
            auto[k] = fixedSize[k] is null;
            fix[k] = fixedSize[k] ?? 0;
        }

        PagedDocument.Distribute(avail, gen, auto, [0, 0, 0], max, fix, outer);
    }

    [Fact]
    public void TheLargerDoubledSideBoxDecidesTheMiddleBoxAndEmptyBoxesShareEqually()
    {
        // Em units of 16 px: left min 3 max 51, centre min 4 max 36, right min 7 max 23 in 20em: the double right (15em) is larger than
        // the double left (13.5em), so the centre box is 5em and each side box 7.5em.
        var outer = new double[3];
        PagedDocument.Distribute(20, [true, true, true], [true, true, true], [3, 4, 7], [51, 36, 23], [0, 0, 0], outer);
        Assert.Equal([7.5, 5, 7.5], outer);

        // Boxes with no content at all share the side in equal thirds.
        PagedDocument.Distribute(450, [true, true, true], [true, true, true], [0, 0, 0], [0, 0, 0], [0, 0, 0], outer);
        Assert.Equal([150, 150, 150], outer);

        // A side box with a size does not flex: the middle box gets what is left of its double.
        PagedDocument.Distribute(20, [true, true, true], [true, true, false], [1, 5, 0], [1, 5, 0], [0, 0, 4], outer);
        Assert.Equal([4, 12, 4], outer);
    }

    [Fact]
    public void PageMarginSafetyRaisesTheMarginsAtTheSheetEdgeAndAutoMarginsTakeTheRest()
    {
        // Paged Media 3 section 7.6, a 54 px margin area and a 24 px inset. add: the margin grows and an auto size shrinks.
        PagedDocument.ResolveFixed(54, 0, null, 0, 0, true, 24, 0, 2, out double off, out double bb);
        Assert.Equal(24, off);
        Assert.Equal(30, bb);

        // clamp raises a smaller margin to the inset but leaves a larger one alone.
        PagedDocument.ResolveFixed(54, 0, null, 0, 30, false, 0, 24, 1, out off, out bb);
        Assert.Equal(0, off);
        Assert.Equal(24, bb);

        // Auto margins around a 10 px box (22 each): the start one is clamped to 24 and the other takes what is left.
        PagedDocument.ResolveFixed(54, 0, 10, null, null, true, 24, 0, 1, out off, out bb);
        Assert.Equal(24, off);

        // A 40 px box leaves 14 px, which is all the start margin can have; the end margin is then 0.
        PagedDocument.ResolveFixed(54, 0, 40, null, null, true, 24, 0, 1, out off, out bb);
        Assert.Equal(14, off);
    }

    [Fact]
    public void MarginBoxGeometryFollowsTheSpecAlgorithm()
    {
        // top-left, top-center and top-right share the page width; the centre box stays centred.
        var gen = new[] { true, true, true };
        var w = new double[3];
        Share(300, gen, [50, 100, 30], [null, null, null], w);
        Assert.Equal(300, w[0] + w[1] + w[2], 6);
        Assert.Equal(w[0], w[2], 6);
        Assert.True(w[1] > 100);

        // Not enough room: they shrink in proportion.
        Share(100, gen, [100, 200, 100], [null, null, null], w);
        Assert.Equal(100, w[0] + w[1] + w[2], 6);
        Assert.Equal(w[0], w[2], 6);
        Assert.Equal(50, w[1], 6);

        // A lone centre box takes the whole side; a lone start box too.
        Share(300, [false, true, false], [0, 40, 0], [null, null, null], w);
        Assert.Equal(300, w[1], 6);
        Share(300, [true, false, false], [40, 0, 0], [null, null, null], w);
        Assert.Equal(300, w[0], 6);

        // Start and end share in proportion to their content.
        Share(300, [true, false, true], [60, 0, 120], [null, null, null], w);
        Assert.Equal(100, w[0], 6);
        Assert.Equal(200, w[2], 6);

        // An authored extent is kept; the other box takes the rest.
        Share(300, [true, false, true], [60, 0, 120], [80, null, null], w);
        Assert.Equal(80, w[0], 6);
        Assert.Equal(220, w[2], 6);
    }

    [Fact]
    public void MarginBoxesLandInTheirMargins()
    {
        PagedDocument d = Doc("@page{size:400px 300px;margin:50px;@top-left-corner{content:'TLC'}@bottom-center{content:'BC'}@left-middle{content:'LM'}}</style></head><body>" + Block(1, 10));
        DisplayList l = d.GetPageLayer(0)!;
        var runs = Runs(l);
        // Corner: inside the top-left 50x50 square; bottom centre: in the bottom margin; left middle: in the left margin.
        (RectF b, string t) tlc = runs.Single(r => r.Text == "TLC");
        // The run bounds include the side bearings of the glyph run, about 4 px each side; the box does not clip them.
        Assert.True(tlc.b.X >= 0 && tlc.b.Right <= 54.5f && tlc.b.Y >= 0 && tlc.b.Bottom <= 50.5f, tlc.b.ToString());
        (RectF b, string t) bc = runs.Single(r => r.Text == "BC");
        Assert.True(bc.b.Y >= 250 && bc.b.Bottom <= 300.5f, bc.b.ToString());
        Assert.InRange(bc.b.X + (bc.b.Width / 2), 195, 205);
        (RectF b, string t) lm = runs.Single(r => r.Text == "LM");
        Assert.True(lm.b.X >= 0 && lm.b.Right <= 50.5f, lm.b.ToString());
        Assert.InRange(lm.b.Y + (lm.b.Height / 2), 145, 155);
    }

    [Fact]
    public void StringSetFeedsRunningHeaders()
    {
        string css = "@page{size:400px 200px;margin:40px;@top-left{content:string(chapter)}@top-right{content:string(chapter,last)}}h1{string-set:chapter content(text);height:60px;margin:0;font-size:16px}";
        PagedDocument d = Doc(css + "</style></head><body><h1>One</h1><h1>Two</h1><h1>Three</h1><h1>Four</h1>");
        Assert.Equal(2, d.PageCount);
        // 120 px of page area, 60 px per heading: One and Two on page 1, Three and Four on page 2.
        string p1 = RunText(d.GetPageLayer(0)!), p2 = RunText(d.GetPageLayer(1)!);
        Assert.Contains("One", p1);
        Assert.Contains("Two", p1);
        Assert.Contains("Three", p2);
        Assert.Contains("Four", p2);
    }

    [Fact]
    public void CountersNumberHeadings()
    {
        PagedDocument d = Doc("body{counter-reset:ch}h2{counter-increment:ch;margin:0;height:20px}h2::before{content:'Chapter ' counter(ch) '. '}</style></head><body><h2>A</h2><h2>B</h2><h2>C</h2>");
        string text = ContentText(d);
        Assert.Contains("Chapter 1. ", text);
        Assert.Contains("Chapter 2. ", text);
        Assert.Contains("Chapter 3. ", text);
    }

    [Fact]
    public void NestedCountersJoin()
    {
        PagedDocument d = Doc("ol{counter-reset:item;margin:0;padding:0;list-style:none}li{counter-increment:item}li::before{content:counters(item,'.') ' '}</style></head><body><ol><li>a<ol><li>b</li><li>c</li></ol></li><li>d</li></ol>");
        string text = ContentText(d);
        Assert.Contains("1 ", text);
        Assert.Contains("1.1 ", text);
        Assert.Contains("1.2 ", text);
        Assert.Contains("2 ", text);
    }

    [Fact]
    public void TargetCounterFindsThePageOfAnElement()
    {
        string css = "a::after{content:' p.' target-counter(attr(href),page)}div.s{height:100px;break-inside:avoid}";
        PagedDocument d = Doc("@page{size:400px 300px;margin:20px}" + css + "</style></head><body><p><a href='#x1'>one</a> <a href='#x2'>two</a></p>" + "<div class='s'></div><div class='s'></div><div class='s' id='x1'>target</div><div class='s'></div><div class='s' id='x2'>target</div>");
        string text = ContentText(d);
        Assert.Equal(3, d.PageCount);
        Assert.Contains("p.2", text);
        Assert.Contains("p.3", text);
        // Both links are destinations.
        Assert.Equal(2, d.Destinations.Count);
        Assert.Equal(1, d.Destinations.Single(x => x.Name == "x1").PageIndex);
    }

    [Fact]
    public void TargetCounterOfACounterAndTargetText()
    {
        string css = "body{counter-reset:s}h2{counter-increment:s;margin:0;height:20px}a.t::after{content:' (section ' target-counter(attr(href),s) ': ' target-text(attr(href)) ')'}";
        PagedDocument d = Doc(css + "</style></head><body><p><a class='t' href='#late'>go</a></p><h2>First</h2><h2 id='late'>Late  heading</h2>");
        string text = ContentText(d);
        Assert.Contains("(section 2: Late heading)", text);
    }

    [Fact]
    public void BoxDecorationBreakCloneRepeatsBordersOnEveryPage()
    {
        PagedDocument d = Doc("@page{size:200px 100px;margin:0}.c{box-decoration-break:clone;border:5px solid #000;padding:5px;background:#eee}.c div{height:50px}</style></head><body><div class='c'><div>a</div><div>b</div><div>c</div></div>");
        Assert.True(d.PageCount >= 2);
        var list = new DisplayList();
        d.PaintContent(list);
        int borders = 0;
        for (int i = 0; i < list.Count; i++)
        {
            if (list[i].Kind == ItemKind.Border)
            {
                borders++;
            }
        }

        Assert.True(borders >= d.PageCount, "one border per page expected, found " + borders);
    }

    [Fact]
    public void PageLimitStopsTheLayoutAndSaysSo()
    {
        PagedDocument d = PagedDocument.Create("<html><body>" + Block(50, 100) + "</body></html>", new PagedOptions(FontProviders.CreateDefault()) { DefaultPage = Small, MaxPages = 3 });
        Assert.Equal(3, d.PageCount);
        Assert.True(d.Truncated);
        Assert.Contains(d.Diagnostics, x => x.Kind == DiagnosticKind.LimitExceeded);
    }

    [Fact]
    public void HostileMarginBoxContentIsBounded()
    {
        string many = string.Concat(Enumerable.Repeat("counter(page) ", 5000));
        PagedDocument d = Doc("@page{margin:40px;@top-center{content:" + many[..20000] + "}@bottom-center{content:string(" + new string((char)97, 20000) + ")}}</style></head><body>" + Block(1, 10));
        Assert.NotNull(d.GetPageLayer(0));

        // A rule longer than the limit is dropped and said so.
        PagedDocument big = Doc("@page{margin:40px;@top-center{content:" + many + "}}</style></head><body>" + Block(1, 10));
        Assert.Null(big.GetPageLayer(0));
        Assert.Contains(big.Diagnostics, x => x.Kind == DiagnosticKind.LimitExceeded);
    }

    [Fact]
    public void ForcedBreaksAndBlankPagesStayWithinThePageLimit()
    {
        string body = string.Concat(Enumerable.Range(0, 30).Select(i => "<div style='break-before:" + (i % 2 == 0 ? "left" : "right") + ";height:10px'>x</div>"));
        PagedDocument d = PagedDocument.Create("<!DOCTYPE html><html><head><style>html,body{margin:0}@page{margin:0}</style></head><body>" + body, new PagedOptions(FontProviders.CreateDefault()) { DefaultPage = Small, MaxPages = 7 });
        Assert.True(d.PageCount <= 7, "pages: " + d.PageCount);
        Assert.True(d.Truncated);
    }

    [Fact]
    public void TableHeadersAndFootersRepeatOnEveryPage()
    {
        string rows = string.Concat(Enumerable.Range(0, 30).Select(i => $"<tr><td>row{i}</td></tr>"));
        PagedDocument d = Doc("@page{size:300px 150px;margin:10px}table{border-collapse:collapse;width:100%}td,th{padding:0;height:20px;line-height:20px;font-size:12px}</style></head><body><table><thead><tr><th>HEAD</th></tr></thead><tbody>" + rows + "</tbody><tfoot><tr><td>FOOT</td></tr></tfoot></table>");
        Assert.True(d.PageCount >= 4, "pages: " + d.PageCount);
        var list = new DisplayList();
        d.PaintContent(list);
        var runs = Runs(list);
        int region = (int)d.Stride;
        for (int p = 0; p < d.PageCount; p++)
        {
            var onPage = runs.Where(r => (int)(r.Bounds.X / d.Stride + 0.01) == p).ToList();
            Assert.Contains(onPage, r => r.Text == "HEAD");
            Assert.Contains(onPage, r => r.Text == "FOOT");
            (RectF b, string t) head = onPage.First(r => r.Text == "HEAD");
            (RectF b, string t) foot = onPage.First(r => r.Text == "FOOT");
            Assert.True(head.b.Y < foot.b.Y);
            Assert.All(onPage.Where(r => r.Text.StartsWith("row", StringComparison.Ordinal)), r => Assert.True(r.Bounds.Y >= head.b.Bottom - 0.5 && r.Bounds.Bottom <= foot.b.Y + 0.5));
        }

        // Every row appears exactly once, in order.
        var seen = runs.Where(r => r.Text.StartsWith("row", StringComparison.Ordinal)).Select(r => r.Text).ToList();
        Assert.Equal(Enumerable.Range(0, 30).Select(i => "row" + i), seen);
        Assert.Equal(0, region % 1);
    }

    [Fact]
    public void LeadersFillTheLineAndPushThePageNumberToTheEnd()
    {
        string css = "ul{margin:0;padding:0}li{list-style:none;margin:0;padding:0;font-size:12px}li a::after{content:leader('.') target-counter(attr(href),page)}div.s{height:100px;break-inside:avoid}";
        PagedDocument d = Doc("@page{size:400px 300px;margin:20px}" + css + "</style></head><body><ul><li><a href='#x1'>Intro</a></li><li><a href='#x2'>Later</a></li></ul><div class='s'></div><div class='s' id='x1'>t</div><div class='s'></div><div class='s' id='x2'>t</div>");
        var list = new DisplayList();
        d.PaintContent(list);
        var runs = Runs(list);
        (RectF b, string t) dots = runs.First(r => r.Text.StartsWith('.'));
        Assert.DoesNotContain(runs, r => r.Text.Contains('\uE0FE', StringComparison.Ordinal) || r.Text.Contains('\uE0FF', StringComparison.Ordinal));
        // Both page numbers end at the same place, the right edge of the line, whatever the title before the leader.
        var numbers = runs.Where(r => r.Text.Length == 1 && char.IsDigit(r.Text[0])).ToList();
        Assert.Equal(2, numbers.Count);
        Assert.Equal(numbers[0].Bounds.Right, numbers[1].Bounds.Right, 2);
        Assert.True(dots.b.Right <= numbers[0].Bounds.X + 10);
        Assert.True(dots.b.Width > 200);
    }

    private static string ContentText(PagedDocument d)
    {
        var list = new DisplayList();
        d.PaintContent(list);
        return RunText(list);
    }

    private static string RunText(DisplayList l) => string.Join(" ", Runs(l).Select(r => r.Text));

    private static List<(RectF Bounds, string Text)> Runs(DisplayList l)
    {
        var runs = new List<(RectF, string)>();
        for (int i = 0; i < l.Count; i++)
        {
            DisplayItem it = l[i];
            if (it.Kind == ItemKind.GlyphRun)
            {
                runs.Add((it.RootBounds, it.GlyphRun.Text.ToString()));
            }
        }

        return runs;
    }

    private static List<RectF> Fills(DisplayList l, float r, float g, float b)
    {
        var rects = new List<RectF>();
        for (int i = 0; i < l.Count; i++)
        {
            DisplayItem it = l[i];
            if (it.Kind == ItemKind.FillRect && it.Paint.Kind == PaintKind.Solid && Math.Abs(it.Paint.Color.R - r) < 0.01f && Math.Abs(it.Paint.Color.G - g) < 0.01f && Math.Abs(it.Paint.Color.B - b) < 0.01f)
            {
                rects.Add(it.Rect);
            }
        }

        return rects;
    }

    [Fact]
    public void AutoMarginsCenterAMarginBoxAcrossTheMargin()
    {
        // Paged Media 3 5.3.3: with a height and both margins auto, the box sits in the middle of the 60 px margin.
        PagedDocument d = Doc("@page{size:400px 300px;margin:60px;@top-center{content:'x';background:#f00;width:100px;height:20px;margin:auto}}</style></head><body>" + Block(1, 10));
        RectF box = Assert.Single(Fills(d.GetPageLayer(0)!, 1, 0, 0));
        Assert.Equal(150, box.X, 2);
        Assert.Equal(100, box.Width, 2);
        Assert.Equal(20, box.Y, 2);
        Assert.Equal(20, box.Height, 2);
    }

    [Fact]
    public void MarginBoxMarginsTakeSpaceFromTheSideSharing()
    {
        // 5.3.2.2: with only the left box auto-sized the outer widths add up to the available width, so the left box gives up
        // its own margins; the right box has a width and a left margin.
        PagedDocument d = Doc("@page{size:400px 300px;margin:60px;@top-left{content:'x';background:#f00;margin-right:10px}@top-right{content:'x';background:#00f;width:80px;margin-left:20px}}</style></head><body>" + Block(1, 10));
        DisplayList l = d.GetPageLayer(0)!;
        RectF left = Assert.Single(Fills(l, 1, 0, 0));
        RectF right = Assert.Single(Fills(l, 0, 0, 1));
        Assert.Equal(60, left.X, 2);
        Assert.Equal(60 + 280 - 80, right.X, 2);
        Assert.Equal(80, right.Width, 2);
        Assert.Equal(280 - 80 - 20 - 10, left.Width, 2);
    }

    [Fact]
    public void OverConstrainedMarginBoxIgnoresTheMarginNextToThePageArea()
    {
        PagedDocument.ResolveFixed(60, 0, 20, 5, 5, ignoreStart: true, out double off, out double size);
        Assert.Equal(35, off, 6);
        Assert.Equal(20, size, 6);
        PagedDocument.ResolveFixed(60, 0, 20, 5, 5, ignoreStart: false, out off, out size);
        Assert.Equal(5, off, 6);
        // A box that does not fit takes its auto margins as zero.
        // Over-constrained once the auto margins are zero: the start margin gives way (5.3.3).
        PagedDocument.ResolveFixed(60, 0, 80, null, null, ignoreStart: true, out off, out size);
        Assert.Equal(-20, off, 6);
        Assert.Equal(80, size, 6);
    }

    [Fact]
    public void MinWidthOfAMarginBoxChangesTheSharing()
    {
        PagedDocument d = Doc("@page{size:400px 300px;margin:60px;@top-left{content:'x';background:#f00;min-width:200px}@top-right{content:'x';background:#00f}}</style></head><body>" + Block(1, 10));
        DisplayList l = d.GetPageLayer(0)!;
        Assert.True(Assert.Single(Fills(l, 1, 0, 0)).Width >= 200 - 0.01);
    }

    [Fact]
    public void MediaQueriesAndViewportUnitsInPageRulesSeeTheDefaultPage()
    {
        // The default page here is 400 by 300 with 20 px margins. An @page size does not change which media rules apply.
        PagedDocument d = Doc("@page{size:1000px 800px;margin:0}@media (max-width:400px){.b{background:#0f0}}</style></head><body>" + Block(1, 10));
        Assert.NotEmpty(ContentFills(d, 0, 1, 0));

        // Viewport units in an @page rule are relative to the default page box (400 by 300).
        PagedDocument v = Doc("@page{size:200vw 100vh;margin:0}</style></head><body>" + Block(1, 10));
        Assert.Equal(800, v.GetPage(0).Geometry.Width, 2);
        Assert.Equal(300, v.GetPage(0).Geometry.Height, 2);
    }

    private static List<RectF> ContentFills(PagedDocument d, float r, float g, float b)
    {
        var list = new DisplayList();
        d.PaintContent(list);
        return Fills(list, r, g, b);
    }

    [Fact]
    public void AFloatThatDoesNotFitMovesToTheNextPage()
    {
        // Page area is 360 by 260. The float is 100 high and starts at 200, so it would run off the page: it moves whole.
        PagedDocument d = Doc("</style></head><body><div style='height:200px'>a</div><div id='f' style='float:left;width:50px;height:100px;background:#00f'></div><div style='height:10px'>after</div>");
        Assert.Equal(2, d.PageCount);
        RectF blue = Assert.Single(ContentFills(d, 0, 0, 1));
        Assert.True(blue.Y >= d.GetPage(1).ContentRegion.Y - 0.01 || blue.X >= d.GetPage(1).ContentRegion.X - 0.01, blue.ToString());
    }

    [Fact]
    public void ABreakNeverFallsInsideTheBorderOfAnEmptyBox()
    {
        // The box starts 5 px above the end of the page, inside its 10 px top border: the whole box goes to the next page.
        PagedDocument d = Doc("</style></head><body><div style='height:255px'>a</div><div style='border:10px solid #00f;height:40px;background:#0f0'></div>");
        Assert.Equal(2, d.PageCount);
        double second = d.GetPage(1).ContentRegion.X;
        var list = new DisplayList();
        d.PaintContent(list);
        bool onSecond = false;
        for (int i = 0; i < list.Count; i++)
        {
            if (list[i].Kind == ItemKind.Border)
            {
                onSecond |= list[i].Rect.X >= second - 0.01;
            }
        }

        Assert.True(onSecond);
    }
}
