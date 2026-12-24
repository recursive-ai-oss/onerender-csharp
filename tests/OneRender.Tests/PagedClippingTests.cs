using OneRender.Image;
using OneRender.Paged;
using OneRender.Painting;
using OneRender.TestSupport;
using Xunit;

namespace OneRender.Tests;

/// <summary>What a box clips is seen nowhere outside its clip, on the page where the box ends or on any page after it.</summary>
public sealed class PagedClippingTests
{
    // Pages of 300 by 200. The clipping box starts at y = 150 and is 300 high, so it ends 50 px down the third page.
    private const string Head = "<!doctype html><style>@page{size:300px 200px;margin:0}body{margin:0}.r{background:#f00;height:900px}</style><div style='height:150px'></div>";

    private const string Tall = "<div style='height:10px'><div class='r'></div></div>";

    private static readonly Dictionary<string, string> Contents = new()
    {
        ["flow"] = Tall,
        ["monolithic"] = "<div style='height:10px'><div class='r' style='overflow:hidden'></div></div>",
        ["absolute"] = "<div style='position:absolute;top:200px;left:0;width:100px' class='r'></div>",
        ["float"] = "<div style='height:10px'><div class='r' style='float:left;width:100px'></div></div>",
        ["relative"] = "<div style='height:10px'><div class='r' style='position:relative;top:5px'></div></div>",
        ["transformed"] = "<div style='height:10px'><div class='r' style='transform:translateY(300px)'></div></div>",
        ["columns"] = "<div style='height:10px'><div style='column-count:2'><div class='r'></div></div></div>",
        ["table"] = "<div style='height:10px'><table style='border-spacing:0;width:100%'><tr><td style='background:#f00;height:400px'></td></tr><tr><td style='background:#f00;height:400px'></td></tr></table></div>",
        ["flex"] = "<div style='height:10px'><div style='display:flex'><div class='r' style='width:100px'></div></div></div>",
        ["grid"] = "<div style='height:10px'><div style='display:grid'><div class='r'></div></div></div>",
        ["nested"] = "<div style='height:10px'><div style='clip-path:inset(0);height:600px'>" + Tall + "</div></div>",
        ["escaping overflow"] = "<div style='height:10px'><div style='contain:paint;height:20px'><div class='r'></div></div></div>",
    };

    private static List<(bool Red, int LastRedRow)> Render(string html)
    {
        var options = new PagedOptions(FontProviders.CreateDefault());
        PagedDocument doc = PagedDocument.Create(html, options);
        var pages = new List<(bool, int)>();
        for (int i = 0; i < doc.PageCount; i++)
        {
            RectF region = doc.GetPage(i).ContentRegion;
            var list = new DisplayList();
            doc.PaintContent(list, region.X, region.Y);
            RgbaImage image = DisplayListRasterizer.Render(list, 300, 200);
            int last = -1;
            for (int y = 0; y < 200; y++)
            {
                for (int x = 0; x < 300; x += 4)
                {
                    int p = ((y * 300) + x) * 4;
                    if (image.Pixels[p] > 200 && image.Pixels[p + 1] < 80 && image.Pixels[p + 2] < 80)
                    {
                        last = y;
                    }
                }
            }

            pages.Add((last >= 0, last));
        }

        return pages;
    }

    public static TheoryData<string, string> Cases()
    {
        var data = new TheoryData<string, string>();
        foreach (string clip in new[]
        {
            "overflow:hidden", "overflow:clip", "contain:paint", "contain:content", "contain:strict", "content-visibility:auto",
            "clip-path:inset(0)", "clip-path:polygon(0 0,100% 0,100% 100%,0 100%)", "clip-path:inset(0 round 9px)",
            "mask-image:linear-gradient(#000,#000)", "overflow:hidden;border-radius:9px", "overflow:hidden;position:relative",
        })
        {
            foreach (string content in Contents.Keys)
            {
                data.Add(clip, content);
            }
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void NothingShowsOnThePagesAfterTheBox(string clip, string content)
    {
        // Overflow clips only what the box is the containing block of.
        if (content == "absolute" && clip is "overflow:hidden" or "overflow:clip" or "overflow:hidden;border-radius:9px")
        {
            return;
        }

        string box = "<div style='width:300px;height:300px;" + clip + "'>" + Contents[content] + "</div>";

        List<(bool Red, int LastRedRow)> alone = Render(Head + box);
        Assert.True(alone.Count <= 3, $"{alone.Count} pages");
        Assert.True(alone.Count < 3 || alone[2].LastRedRow < 50, $"red to row {alone[^1].LastRedRow} of page 3");

        // With content after the box that needs pages of its own.
        List<(bool Red, int LastRedRow)> followed = Render(Head + box + "<div style='height:700px'></div>");
        Assert.True(followed[2].LastRedRow < 50, $"red to row {followed[2].LastRedRow} of page 3");
        for (int i = 3; i < followed.Count; i++)
        {
            Assert.False(followed[i].Red, $"red on page {i + 1}");
        }
    }

    [Theory]
    [InlineData("display:flex;flex-direction:column;overflow:clip")]
    [InlineData("display:flex;flex-direction:column;contain:paint")]
    [InlineData("display:flex;clip-path:inset(0)")]
    [InlineData("display:grid;contain:paint")]
    [InlineData("display:grid;clip-path:inset(0)")]
    [InlineData("column-count:2;contain:paint")]
    [InlineData("column-count:2;clip-path:inset(0)")]
    [InlineData("display:table;width:300px;clip-path:inset(0)")]
    [InlineData("transform:translateX(0);contain:paint")]
    [InlineData("transform:translateX(0);clip-path:inset(0)")]
    [InlineData("position:relative;contain:paint")]
    [InlineData("position:absolute;top:150px;clip:rect(0,300px,300px,0)")]
    public void OtherKindsOfClippingBoxHideTheirContentTheSameWay(string clip) => NothingShowsOnThePagesAfterTheBox(clip, "flow");

    [Theory]
    [InlineData("clip-path:inset(0)")]
    [InlineData("mask-image:linear-gradient(#000,#000)")]
    public void AFixedBoxStaysInsideTheClipAroundIt(string clip)
    {
        List<(bool Red, int LastRedRow)> pages = Render(Head + "<div style='height:100px;" + clip + "'><div style='position:fixed;top:0;width:100px;height:40px;background:#f00'></div></div><div style='height:700px'></div>");
        for (int i = 2; i < pages.Count; i++)
        {
            Assert.False(pages[i].Red, $"red on page {i + 1}");
        }

        Assert.False(pages[0].Red);
    }

    // Paint and layout containment, a filter or a transform make the ancestor the containing block of a fixed box, which then lies in
    // the flow with it: from the top of the box to its end, not at the top of every page.
    [Theory]
    [InlineData("contain:paint")]
    [InlineData("transform:translate(0);overflow:hidden")]
    [InlineData("filter:opacity(1);overflow:hidden")]
    [InlineData("contain:layout;overflow:hidden")]
    public void AFixedBoxInItsContainingAncestorFollowsItAcrossPages(string style)
    {
        List<(bool Red, int LastRedRow)> pages = Render(Head + "<div style='height:300px;" + style + "'><div style='position:fixed;top:0;left:0;width:100%;height:900px;background:#f00'></div></div><div style='height:600px'></div>");
        Assert.Equal((true, 199), pages[0]);
        Assert.Equal((true, 199), pages[1]);
        Assert.Equal((true, 49), pages[2]);
        for (int i = 3; i < pages.Count; i++)
        {
            Assert.False(pages[i].Red, $"red on page {i + 1}");
        }
    }

    // A shape or rectangle given in lengths is the whole box's, so it ends where the box does and not a box's height into each page.
    [Theory]
    [InlineData("clip-path:polygon(0 0,300px 0,300px 300px,0 300px)")]
    [InlineData("clip-path:circle(2000px at 0 -1700px)")]
    [InlineData("clip-path:path(&quot;M0 0H300V300H0Z&quot;)")]
    [InlineData("position:absolute;top:150px;clip:rect(0,300px,300px,0)")]
    public void AClipInLengthsIsMeasuredFromTheWholeBox(string clip)
    {
        List<(bool Red, int LastRedRow)> pages = Render(Head + "<div style='width:300px;height:300px;" + clip + "'><div class='r'></div></div><div style='height:700px'></div>");
        Assert.True(pages[1].Red);
        Assert.True(pages[2].LastRedRow < 50, $"red to row {pages[2].LastRedRow} of page 3");
        for (int i = 3; i < pages.Count; i++)
        {
            Assert.False(pages[i].Red, $"red on page {i + 1}");
        }
    }

    [Theory]
    [InlineData("overflow:hidden")]
    [InlineData("contain:paint")]
    [InlineData("clip-path:inset(0)")]
    public void ABoxEndingAtAPageEdgeAddsNoPage(string clip)
    {
        List<(bool Red, int LastRedRow)> pages = Render(Head + "<div style='height:250px;" + clip + "'>" + Tall + "</div>");
        Assert.Equal(2, pages.Count);
    }

    // Overflow set on the root, or on the body while the root has none, belongs to the viewport (CSS Overflow 3 section 3.3): the element
    // then clips nothing and print output runs on. With both set the body keeps its own and clips.
    [Theory]
    [InlineData("body{overflow-x:hidden}", 5)]
    [InlineData("body{overflow:hidden}", 5)]
    [InlineData("body{overflow-y:auto}", 5)]
    [InlineData("html{overflow:hidden}", 5)]
    [InlineData("html,body{overflow-x:hidden}", 1)]
    [InlineData("html,body{overflow:hidden}", 1)]
    public void OverflowThatWentToTheViewportDoesNotStopThePages(string overflow, int count)
    {
        List<(bool Red, int LastRedRow)> pages = Render("<!doctype html><style>@page{size:300px 200px;margin:0}html,body{margin:0;height:100%}" + overflow
            + "</style><div style='height:50px'></div><div style='height:700px;background:#f00'></div><div style='height:100px'></div>");
        Assert.Equal(count, pages.Count);
    }

    [Fact]
    public void ContentThatIsNotClippedStillRunsOnToLaterPages()
    {
        Assert.True(Render(Head + "<div style='height:300px'>" + Tall + "</div>").Count > 3);
    }

    // The same holds between the columns of a page on screen.
    [Theory]
    [InlineData("contain:paint")]
    [InlineData("clip-path:inset(0)")]
    [InlineData("overflow:clip")]
    public void NothingShowsInTheColumnsAfterTheBox(string clip)
    {
        RgbaImage image = HtmlRender.ToImage("<body style='margin:0'><div style='column-count:3;column-gap:0;column-fill:auto;width:300px;height:100px'><div style='height:50px;"
            + clip + "'><div style='height:900px;background:#f00'></div></div><div style='height:250px'></div></div>", new HtmlRenderOptions { Width = 300, Height = 100 });
        for (int y = 0; y < 100; y++)
        {
            for (int x = 0; x < 300; x++)
            {
                int p = ((y * 300) + x) * 4;
                bool red = image.Pixels[p] > 200 && image.Pixels[p + 1] < 80;
                Assert.Equal(x < 100 && y < 50, red);
            }
        }
    }
}
