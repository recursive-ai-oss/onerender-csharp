using System.Linq;
using OneRender.Image;
using OneRender.Paged;
using OneRender.Painting;

namespace OneRender.Tests;

/// <summary>Regression tests for the pieces of fragmentation that cut out-of-flow boxes and overflow, and for the page box.</summary>
public class PagedFragmentationTests
{
    private static readonly PageGeometry Small = new(400, 300, 20, 20, 20, 20);

    private static PagedDocument Doc(string css, string body, PageGeometry? page = null) =>
        PagedDocument.Create("<!DOCTYPE html><html><head><style>html,body{margin:0}" + css + "</style></head><body>" + body,
            new PagedOptions(FontProviders.CreateDefault()) { DefaultPage = page ?? Small });

    private static DisplayList Paint(PagedDocument d)
    {
        var list = new DisplayList();
        d.PaintContent(list);
        return list;
    }

    private static List<RectF> Fills(DisplayList l)
    {
        var r = new List<RectF>();
        for (int i = 0; i < l.Count; i++)
        {
            if (l[i].Kind == ItemKind.FillRect)
            {
                r.Add(l[i].RootBounds);
            }
        }

        return r;
    }

    [Fact]
    public void ASafeInsetLargerThanTheSheetLeavesAPageArea()
    {
        // Without a bound the margins take the whole sheet and every px of content becomes a page.
        PagedDocument doc = PagedDocument.Create("<!DOCTYPE html><style>@page{margin:0;page-margin-safety:clamp}body{margin:0}</style><div style='height:3000px'></div>",
            new PagedOptions(FontProviders.CreateDefault()) { DefaultPage = Small, SafePrintableInset = 3780 });
        Assert.InRange(doc.PageCount, 1, 25);
        Assert.True(doc.GetPage(0).Geometry.ContentHeight >= 150);
    }

    [Fact]
    public void AFixedBoxRepeatsOnEveryPage()
    {
        // CSS2 section 9.6.1 (paged media): a fixed box is on every page.
        PagedDocument d = Doc("", "<div style='height:600px'>flow</div><div style='position:fixed;top:0;left:0;height:20px;background:#0f0'>REPEATED</div>");
        Assert.Equal(3, d.PageCount);
        var onPage = new int[d.PageCount];
        var list = Paint(d);
        for (int i = 0; i < list.Count; i++)
        {
            if (list[i].Kind == ItemKind.FillRect)
            {
                RectF b = list[i].RootBounds;
                if (b.Height == 20)
                {
                    onPage[(int)(b.X / d.Stride + 0.01)]++;
                }
            }
        }

        Assert.All(onPage, n => Assert.Equal(1, n));
    }

    [Fact]
    public void AnAbsoluteBoxIsCutByTheColumnsItSpans()
    {
        // Fragmentation 3 section 5.1: an absolutely positioned box is fragmented like its containing block's content.
        PagedDocument d = Doc("", "<div style='columns:2;column-fill:auto;column-gap:0;width:100px;height:40px'>"
            + "<div style='height:30px'></div><div style='position:relative'><div style='height:20px'></div>"
            + "<div style='position:absolute;top:0;width:100%;height:20px;background:#0f0'></div></div></div>");
        var green = Fills(Paint(d)).Where(r => r.Width > 0 && r.Height > 0).OrderBy(r => r.X).ToList();
        Assert.Equal(2, green.Count);
        Assert.Equal(10, green[0].Height, 0.5);
        Assert.Equal(10, green[1].Height, 0.5);
        Assert.True(green[1].X > green[0].X + 40);
    }

    [Fact]
    public void AnAbsoluteBoxPastTheFlowAddsPages()
    {
        PagedDocument d = Doc("", "<div style='position:absolute;top:0;width:50px;height:600px;background:#0f0'></div>");
        Assert.Equal(3, d.PageCount);
    }

    [Fact]
    public void ABlockThatOverflowsAFixedHeightParentContinuesOnTheNextPages()
    {
        PagedDocument d = Doc("", "<div style='height:50px'><div style='height:400px;background:#0f0'></div></div>");
        Assert.Equal(2, d.PageCount);
        var green = Fills(Paint(d)).Where(r => r.Height > 0).ToList();
        Assert.Equal(2, green.Count);
        Assert.Equal(400, green.Sum(r => r.Height), 0.5);
    }

    [Fact]
    public void EveryPageOfALongRunOfBlocksTakesItsOwnName()
    {
        // Pages look for their first content in order; the search resumes where the page before found its own.
        var body = new System.Text.StringBuilder();
        for (int i = 0; i < 60; i++)
        {
            body.Append("<div class=").Append(i / 10 % 2 == 0 ? 'a' : 'b').Append(">x</div>");
        }

        PagedDocument d = Doc("div{height:260px}.a{page:one}.b{page:two}", body.ToString());
        Assert.Equal(60, d.PageCount);
        for (int i = 0; i < d.PageCount; i++)
        {
            Assert.Equal(i / 10 % 2 == 0 ? "one" : "two", d.GetPage(i).Name);
        }
    }

    [Fact]
    public void PageBorderAndPaddingComeOutOfThePageArea()
    {
        // Paged Media 3 section 4.1: margin, border, padding, then the page area; vertical percentages refer to the page height.
        PagedDocument d = Doc("@page{size:400px 300px;margin:10px;border:5px solid;padding:10%}", "x");
        PageGeometry g = d.GetPage(0).Geometry;
        Assert.Equal(10 + 5 + 30, g.MarginTop, 0.01);
        Assert.Equal(10 + 5 + 30, g.MarginBottom, 0.01);
        Assert.Equal(10 + 5 + 40, g.MarginLeft, 0.01);
        Assert.Equal(35, g.InsetTop, 0.01);
        Assert.Equal(400 - 110, g.ContentWidth, 0.01);
        Assert.NotNull(d.GetPageLayer(0));
    }

    [Fact]
    public void TheBodyBackgroundFillsThePageArea()
    {
        // Backgrounds 3 section 2.11.2 applies to every page of a paginated document.
        PagedDocument d = Doc("body{margin:50px;background:#ff0}", "<p>hello</p>");
        RectF first = Fills(Paint(d))[0];
        Assert.True(first.Width >= 360 - 0.5);
        Assert.True(first.Height >= 260 - 0.5);
    }
}
