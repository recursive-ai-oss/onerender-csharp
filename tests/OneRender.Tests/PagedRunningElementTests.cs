using System.Linq;
using OneRender.Image;
using OneRender.Paged;
using OneRender.Painting;

namespace OneRender.Tests;

/// <summary>Running elements (GCPM 3 section 3): <c>position: running()</c> and <c>content: element()</c> in page-margin boxes.</summary>
public class PagedRunningElementTests
{
    private static readonly PageGeometry Small = new(400, 300, 60, 20, 60, 20);

    private static PagedDocument Doc(string css, string body) =>
        PagedDocument.Create("<!DOCTYPE html><html><head><style>html,body{margin:0}" + css + "</style></head><body>" + body, new PagedOptions(FontProviders.CreateDefault()) { DefaultPage = Small });

    private static string Blocks(int count) =>
        string.Concat(Enumerable.Range(0, count).Select(i => $"<div style='height:100px;break-inside:avoid'>block {i}</div>"));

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

    private static string Text(PagedDocument d, int page) => string.Join(" ", Runs(d.GetPageLayer(page)!).Select(r => r.Text));

    [Fact]
    public void ARunningElementLeavesTheFlowAndShowsInTheMarginBox()
    {
        PagedDocument d = Doc(".h{position:running(hdr);font-size:12px}@page{@top-center{content:element(hdr)}}", "<div class=h>Quarterly <b>report</b></div>" + Blocks(1));
        Assert.Equal(1, d.PageCount);
        string layer = Text(d, 0);
        Assert.Contains("Quarterly", layer);
        Assert.Contains("report", layer);
        var content = new DisplayList();
        d.PaintContent(content);
        Assert.DoesNotContain("Quarterly", string.Join(" ", Runs(content).Select(r => r.Text)));
        // It sits in the top margin.
        Assert.All(Runs(d.GetPageLayer(0)!).Where(r => r.Text.Contains("Quarterly", StringComparison.Ordinal)), r => Assert.True(r.Bounds.Bottom <= 60.5f, r.Bounds.ToString()));
    }

    [Fact]
    public void ElementKeywordsPickTheElementPerPage()
    {
        // 180 px of page area: one 100 px block per page (a header element sits before blocks 0, 2 and 3).
        string body = "<div class=h>H0</div><div style='height:100px;break-inside:avoid'>b0</div><div style='height:100px;break-inside:avoid'>b1</div><div class=h>H2</div><div style='height:100px;break-inside:avoid'>b2</div><div class=h>H3</div><div style='height:100px;break-inside:avoid'>b3</div>";
        string css = ".h{position:running(r)}@page{@top-left{content:element(r)}@top-center{content:element(r, last)}@top-right{content:element(r, first-except)}}";
        PagedDocument d = Doc(css, body);
        Assert.Equal(4, d.PageCount);
        // Page 1: H0 first and last; first-except is empty where an element starts.
        Assert.Equal("H0 H0", Text(d, 0));
        // Page 2: nothing new, so the carried H0 is shown by first and last; first-except shows it too.
        Assert.Equal("H0 H0 H0", Text(d, 1));
        // Page 3: H2 starts here.
        Assert.Equal("H2 H2", Text(d, 2));
        Assert.Equal("H3 H3", Text(d, 3));
    }

    [Fact]
    public void PageCountersInsideARunningElementUseTheirPage()
    {
        string css = ".f{position:running(ft)}.n::after{content:counter(page) ' of ' counter(pages)}@page{@bottom-center{content:element(ft)}}";
        PagedDocument d = Doc(css, "<div class=f>Page <span class=n></span></div>" + Blocks(3));
        Assert.Equal(3, d.PageCount);
        for (int p = 0; p < 3; p++)
        {
            string t = Text(d, p).Replace("  ", " ", StringComparison.Ordinal);
            Assert.Contains($"{p + 1} of 3", t);
        }
    }

    [Fact]
    public void ARunningElementCanHoldMarkupAndBeStyledBySheetRules()
    {
        string css = ".h{position:running(hdr)}.h .l{display:flex;justify-content:space-between;color:#c00}@page{@top-center{content:element(hdr);width:300px}}";
        PagedDocument d = Doc(css, "<div class=h><div class=l><span>Left</span><span>Right</span></div></div>" + Blocks(1));
        var runs = Runs(d.GetPageLayer(0)!);
        (RectF b, string t) left = runs.Single(r => r.Text == "Left");
        (RectF b, string t) right = runs.Single(r => r.Text == "Right");
        Assert.True(right.b.X - left.b.X > 150, "two columns: " + left.b + " " + right.b);
    }

    [Fact]
    public void RunningMarkupCannotBreakOutOrRunScript()
    {
        PagedDocument d = Doc(".h{position:running(x)}@page{@top-center{content:element(x)}}", "<div class=h onclick='x()'>a &lt;b&gt; &amp; c<script>alert(1)</script></div>" + Blocks(1));
        string t = Text(d, 0);
        Assert.Contains("<b>", t);
        Assert.DoesNotContain("alert", t);
    }

    [Fact]
    public void AMissingRunningNameDrawsAnEmptyBox()
    {
        PagedDocument d = Doc("@page{@top-center{content:element(nothing)}}", Blocks(1));
        Assert.DoesNotContain("nothing", Text(d, 0));
    }
}
