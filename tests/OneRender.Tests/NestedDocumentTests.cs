using OneRender.Image;
using OneRender.Painting;
using OneRender.Style;
using OneRender.TestSupport;
using OneRender.Tree;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// Nested documents (HTML Standard §4.8.5 to §4.8.7): an iframe, object or embed with an HTML resource is laid out as a page of its own in
/// its content box and painted into the page's display list, clipped to that box.
/// </summary>
public class NestedDocumentTests
{
    private sealed class Documents(Dictionary<string, string> sources) : IResourceResolver
    {
        public List<string> Asked { get; } = [];

        public bool TryGetNaturalSize(ReplacedKind kind, ReadOnlySpan<char> source, out double width, out double height)
        {
            width = height = 0;
            return false;
        }

        public bool TryGetDocument(string address, out string? html)
        {
            Asked.Add(address);
            return sources.TryGetValue(address, out html);
        }
    }

    private static DisplayList Paint(string body, IResourceResolver? resolver, double width = 400, double height = 300)
    {
        HtmlPage page = HtmlPage.Create("<!DOCTYPE html><body style='margin:0'>" + body, new HtmlPageOptions(FontProviders.CreateDefault())
        {
            ViewportWidth = width,
            ViewportHeight = height,
            Replaced = resolver,
            BaseUrl = "http://host/dir/page.html",
            Scrollbars = Layout.ScrollbarMode.Hidden,
        });
        var list = new DisplayList();
        page.Paint(list);
        list.Validate();
        return list;
    }

    private static int CountGreenFills(DisplayList list, out RectF area)
    {
        int n = 0;
        area = default;
        for (int i = 0; i < list.Count; i++)
        {
            DisplayItem it = list[i];
            if (it.Kind == ItemKind.FillRect && it.Paint.Color.G > 0.4f && it.Paint.Color.R < 0.1f && it.Paint.Color.B < 0.1f)
            {
                n++;
                area = it.RootBounds;
            }
        }

        return n;
    }

    [Fact]
    public void SrcdocDocumentFillsItsContentBoxAtThePositionOfTheFrame()
    {
        DisplayList list = Paint("<div style='height:20px'></div><iframe srcdoc=\"<body style='margin:0'><div style='height:500px;background:green'></div>\" "
            + "style='display:block;border:0;margin-left:10px;width:100px;height:50px'></iframe>", null);
        Assert.Equal(1, CountGreenFills(list, out RectF area));
        // The child's 500 px tall box is clipped to the 100 by 50 frame, which sits at (10, 20).
        Assert.Equal(new RectF(10, 20, 100, 50), area);
    }

    [Fact]
    public void ADocumentFromTheHostGetsTheFrameSizeAsItsViewport()
    {
        var docs = new Documents(new Dictionary<string, string>
        {
            ["http://host/dir/child.html"] = "<style>@media (width: 120px) { body { background: green } } html { height: 100% } div { height: 100%; background: green }</style><body style='margin:0'><div></div>",
        });
        DisplayList list = Paint("<iframe src='child.html' style='border:0;width:120px;height:40px'></iframe>", docs);
        Assert.Contains("http://host/dir/child.html", docs.Asked);
        Assert.True(CountGreenFills(list, out RectF area) >= 1);
        Assert.Equal(120, area.Width);
        Assert.Equal(40, area.Height);
    }

    [Fact]
    public void ObjectAndEmbedShowHtmlDocumentsToo()
    {
        var docs = new Documents(new Dictionary<string, string>
        {
            ["http://host/dir/a.html"] = "<body style='margin:0'><div style='height:30px;background:green'></div>",
        });
        Assert.Equal(1, CountGreenFills(Paint("<object data='a.html' style='display:block;width:60px;height:30px'></object>", docs), out _));
        Assert.Equal(1, CountGreenFills(Paint("<embed src='a.html' style='display:block;width:60px;height:30px'>", docs), out _));
    }

    [Fact]
    public void ADocumentThatContainsItselfStopsAtTheDepthBound()
    {
        var docs = new Documents(new Dictionary<string, string>
        {
            ["http://host/dir/self.html"] = "<body style='margin:0'><iframe src='self.html' style='border:0;width:90%;height:90%'></iframe>",
        });
        DisplayList list = Paint("<iframe src='self.html' style='border:0;width:300px;height:200px'></iframe>", docs);
        Assert.True(docs.Asked.Count <= 8);
        list.Validate();
    }

    [Fact]
    public void FrameborderZeroRemovesTheBorderAndTheDefaultBorderTakesTwoPixels()
    {
        HtmlPage plain = HtmlPage.Create("<!DOCTYPE html><body style='margin:0'><iframe id=a style='display:block'></iframe>", new HtmlPageOptions(FontProviders.CreateDefault()));
        HtmlPage none = HtmlPage.Create("<!DOCTYPE html><body style='margin:0'><iframe id=a frameborder=0 style='display:block'></iframe>", new HtmlPageOptions(FontProviders.CreateDefault()));
        Assert.True(plain.Fragments.TryGetBorderBox(plain.Document.GetElementById("a"), out Layout.Rect p));
        Assert.True(none.Fragments.TryGetBorderBox(none.Document.GetElementById("a"), out Layout.Rect q));
        Assert.Equal(304, p.Width);
        Assert.Equal(300, q.Width);
    }

    [Fact]
    public void TheDefaultFrameSizeIsNotAnAspectRatio()
    {
        // CSS2 section 10.3.2 with HTML Standard section 15.4: 300 by 150 is a default size, so a height alone leaves the width at 300.
        HtmlPage page = HtmlPage.Create("<!DOCTYPE html><body style='margin:0'><iframe id=a style='display:block;border:0;height:96px'></iframe>", new HtmlPageOptions(FontProviders.CreateDefault()));
        Assert.True(page.Fragments.TryGetBorderBox(page.Document.GetElementById("a"), out Layout.Rect r));
        Assert.Equal(300, r.Width);
        Assert.Equal(96, r.Height);
    }
}
