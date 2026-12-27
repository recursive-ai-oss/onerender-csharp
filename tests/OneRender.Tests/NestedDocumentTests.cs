using System.Linq;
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

    [Fact]
    public void ABlockInsideAnInlineBoxPaintsInAPageThatCanHoldFrames()
    {
        // The painter looks at every box for an embedded document; boxes made around a block in an inline have no element of their own.
        DisplayList list = Paint("<style>div::first-line{background:orange}</style><div><span>One<br>Two<div>Block</div>After</span></div>", null);
        Assert.True(list.Count > 0);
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
    public void FrameSizingContentHeightTakesTheHeightOfADocumentThatOptsIn()
    {
        var docs = new Documents(new Dictionary<string, string>
        {
            ["http://host/dir/yes.html"] = "<!DOCTYPE html><head><style>*{margin:0}</style><meta name='responsive-embedded-sizing' content='allow-origins=*'></head><div style='width:100px;height:400px'></div>",
            ["http://host/dir/no.html"] = "<!DOCTYPE html><head><style>*{margin:0}</style></head><div style='width:100px;height:400px'></div>",
        });
        HtmlPage page = HtmlPage.Create("<!DOCTYPE html><body style='margin:0'><iframe id=a frameborder=0 src='yes.html' style='display:block;frame-sizing:content-height'></iframe>"
            + "<iframe id=b frameborder=0 src='no.html' style='display:block;frame-sizing:content-height'></iframe>"
            + "<iframe id=c frameborder=0 src='yes.html' style='display:block;frame-sizing:content-height;height:50px'></iframe>",
            new HtmlPageOptions(FontProviders.CreateDefault()) { Replaced = docs, BaseUrl = "http://host/dir/page.html" });
        Assert.True(page.Fragments.TryGetBorderBox(page.Document.GetElementById("a"), out Layout.Rect a));
        Assert.True(page.Fragments.TryGetBorderBox(page.Document.GetElementById("b"), out Layout.Rect b));
        Assert.True(page.Fragments.TryGetBorderBox(page.Document.GetElementById("c"), out Layout.Rect c));
        Assert.Equal(300, a.Width);
        Assert.Equal(400, a.Height);
        Assert.Equal(150, b.Height);
        Assert.Equal(50, c.Height);
    }

    [Theory]
    [InlineData("allow-origins=*", 400)]
    [InlineData("allow-origins='self'", 400)]
    [InlineData("allow-origins=https://other.example http:", 400)]
    [InlineData("allow-origins=http://host", 400)]
    [InlineData("allow-origins=http://h\ud800\udb00t\uffff", 150)]
    [InlineData("allow-origins=https://other.example", 150)]
    [InlineData("allow-origins='none'", 150)]
    [InlineData("allow-origins=", 150)]
    [InlineData("ALLOW-ORIGINS=*", 150)]
    [InlineData("*", 150)]
    [InlineData(null, 150)]
    public void AFrameTakesItsDocumentsSizeOnlyWhenTheDocumentAllowsTheEmbeddersOrigin(string? content, int height)
    {
        string meta = content is null ? "<meta name=responsive-embedded-sizing>" : $"<meta name=responsive-embedded-sizing content=\"{content}\">";
        var docs = new Documents(new Dictionary<string, string>
        {
            ["http://host/dir/a.html"] = "<!DOCTYPE html><head><style>*{margin:0}</style>" + meta + "</head><div style='height:400px'></div>",
        });
        HtmlPage page = HtmlPage.Create("<!DOCTYPE html><body style='margin:0'><iframe id=a frameborder=0 src='a.html' style='display:block;frame-sizing:content-block-size'></iframe>",
            new HtmlPageOptions(FontProviders.CreateDefault()) { Replaced = docs, BaseUrl = "http://host/dir/page.html" });
        Assert.True(page.Fragments.TryGetBorderBox(page.Document.GetElementById("a"), out Layout.Rect a));
        Assert.Equal(height, a.Height);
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

    private static bool HasFill(DisplayList list, Func<PaintColor, bool> match, out int index, out RectF area)
    {
        index = -1;
        area = default;
        for (int i = 0; i < list.Count; i++)
        {
            DisplayItem it = list[i];
            if (it.Kind == ItemKind.FillRect && match(it.Paint.Color))
            {
                index = i;
                area = it.RootBounds;
                return true;
            }
        }

        return false;
    }

    [Fact]
    public void ABlockLevelFramePaintsItsContentAfterLaterBlockBackgrounds()
    {
        // CSS2 Appendix E: the frame's own background is step 4, its content is foreground, so a later block pulled over it paints between them.
        DisplayList list = Paint("<iframe srcdoc=\"<style>html{background:lime}</style>\" style='display:block;border:0;width:100px;height:100px;background:red'></iframe>"
            + "<div style='width:100px;height:100px;background:green;margin-top:-100px'></div>", null);
        Assert.True(HasFill(list, c => c.G > 0.9f && c.R < 0.1f, out int lime, out _));
        Assert.True(HasFill(list, c => c.G > 0.4f && c.G < 0.6f && c.R < 0.1f, out int green, out _));
        Assert.True(lime > green);
    }

    [Fact]
    public void AFragmentOpensTheFrameScrolledToItsTarget()
    {
        var docs = new Documents(new Dictionary<string, string>
        {
            ["http://host/dir/tall.html"] = "<body style='margin:0'><div style='height:500px'></div><div id=t style='height:100px;background:#0f0'></div><div style='height:2000px'></div>",
        });
        DisplayList list = Paint("<iframe src='tall.html#t' style='display:block;border:0;width:100px;height:100px'></iframe>", docs);
        Assert.True(HasFill(list, c => c.G > 0.9f && c.R < 0.1f, out _, out RectF area));
        Assert.Equal(0, area.Y);
    }

    [Fact]
    public void AMetaColorSchemeSetsTheRootScheme()
    {
        HtmlPage page = HtmlPage.Create("<!DOCTYPE html><meta name=color-scheme content='dark'><body>x", new HtmlPageOptions(FontProviders.CreateDefault()));
        var list = new DisplayList();
        page.Paint(list);
        Assert.True(HasFill(list, c => c.R < 0.1f && c.G < 0.1f && c.B < 0.1f && c.A > 0.99f, out _, out _));
    }

    [Fact]
    public void InteractivePagesPaintFramesAndFindElementsInThem()
    {
        var docs = new Documents(new Dictionary<string, string>
        {
            ["http://host/dir/c.html"] = "<body style='margin:0'><div id=inner style='height:30px;background:#0f0'></div>",
        });
        Interaction.InteractivePage page = Interaction.InteractivePage.Create("<!DOCTYPE html><body style='margin:0'><div style='height:20px'></div><iframe id=f src='c.html' style='display:block;border:0;width:100px;height:50px'></iframe>",
            new HtmlPageOptions(FontProviders.CreateDefault()) { Replaced = docs, BaseUrl = "http://host/dir/page.html", Scrollbars = Layout.ScrollbarMode.Hidden });
        var painter = new Painter();
        var retained = new RetainedDisplayList();
        page.Repaint(painter, retained, new PaintOptions(800, 600));
        Assert.True(HasFill(retained.Current, c => c.G > 0.9f && c.R < 0.1f, out _, out RectF area));
        Assert.Equal(new RectF(0, 20, 100, 30), area);
        Assert.True(page.TryElementFromPointInFrame(10, 25, out HtmlPage? child, out RecursiveAI.OneHtml.Node element));
        Assert.Equal("inner", element.GetAttribute("id"));
        Assert.NotNull(child);
        Assert.False(page.TryElementFromPointInFrame(10, 5, out _, out _));
    }

    [Fact]
    public void ReloadFramesAsksTheHostAgainForADocumentThatArrivedLater()
    {
        var sources = new Dictionary<string, string>();
        var docs = new Documents(sources);
        Interaction.InteractivePage page = Interaction.InteractivePage.Create("<!DOCTYPE html><body style='margin:0'><iframe id=f src='c.html' style='display:block;border:0;width:100px;height:50px'></iframe><iframe id=g src='d.html' style='display:block;border:0;width:100px;height:50px'></iframe>",
            new HtmlPageOptions(FontProviders.CreateDefault()) { Replaced = docs, BaseUrl = "http://host/dir/page.html", Scrollbars = Layout.ScrollbarMode.Hidden });
        var painter = new Painter();
        var retained = new RetainedDisplayList();
        page.Repaint(painter, retained, new PaintOptions(800, 600));
        Assert.False(HasFill(retained.Current, c => c.G > 0.9f && c.R < 0.1f, out _, out _));
        page.Repaint(painter, retained, new PaintOptions(800, 600));
        Assert.Equal(1, docs.Asked.AsEnumerable().Count(a => a == "http://host/dir/c.html"));

        // The document arrives; without a reload the frame stays empty.
        sources["http://host/dir/c.html"] = "<body style='margin:0'><div style='height:30px;background:#0f0'></div>";
        page.Repaint(painter, retained, new PaintOptions(800, 600));
        Assert.False(HasFill(retained.Current, c => c.G > 0.9f && c.R < 0.1f, out _, out _));

        // Another address: nothing to do.
        Assert.Equal(Interaction.InputOutcome.None, page.ReloadFrames("http://host/dir/other.html"));
        Assert.Equal(Interaction.InputOutcome.Relaid, page.ReloadFrames("http://host/dir/c.html#part"));
        int askedForD = docs.Asked.AsEnumerable().Count(a => a == "http://host/dir/d.html");
        page.Repaint(painter, retained, new PaintOptions(800, 600));
        Assert.True(HasFill(retained.Current, c => c.G > 0.9f && c.R < 0.1f, out _, out RectF area));
        Assert.Equal(new RectF(0, 0, 100, 30), area);
        Assert.Equal(askedForD, docs.Asked.AsEnumerable().Count(a => a == "http://host/dir/d.html"));

        // Every frame.
        sources["http://host/dir/d.html"] = "<body style='margin:0'><div style='height:20px;background:#00f'></div>";
        Assert.Equal(Interaction.InputOutcome.Relaid, page.ReloadFrames());
        page.Repaint(painter, retained, new PaintOptions(800, 600));
        Assert.True(HasFill(retained.Current, c => c.B > 0.9f && c.R < 0.1f && c.G < 0.1f, out _, out _));
    }

    private static Interaction.InteractivePage FramePage(string child, out Painter painter, out RetainedDisplayList retained)
    {
        var docs = new Documents(new Dictionary<string, string> { ["http://host/dir/c.html"] = child });
        Interaction.InteractivePage page = Interaction.InteractivePage.Create("<!DOCTYPE html><body style='margin:0'><div id=top style='height:20px'></div><iframe id=f src='c.html' style='display:block;border:0;width:100px;height:50px'></iframe>",
            new HtmlPageOptions(FontProviders.CreateDefault()) { Replaced = docs, BaseUrl = "http://host/dir/page.html", Scrollbars = Layout.ScrollbarMode.Hidden });
        painter = new Painter();
        retained = new RetainedDisplayList();
        page.Repaint(painter, retained, new PaintOptions(800, 600));
        return page;
    }

    [Fact]
    public void PointerInputInAFrameReachesTheDocumentInsideAtItsOwnCoordinates()
    {
        Interaction.InteractivePage page = FramePage("<body style='margin:0'><div id=inner tabindex=0 style='height:30px;background:#0f0'></div>", out _, out _);
        Assert.True(page.TryGetFramePage(page.Page.Document.GetElementById("f"), out Interaction.InteractivePage? frame));
        var seen = new List<string>();
        frame!.Events.AddEventListener(Interaction.EventTarget.Of(frame.Page.Document.GetElementById("inner")), "click", e => seen.Add("click" + ((Interaction.MouseEvent)e).ClientX));
        page.Events.AddEventListener(Interaction.EventTarget.Of(page.Page.Document.GetElementById("f")), "click", _ => seen.Add("outer"));
        var down = new Interaction.PointerInput { Action = Interaction.PointerAction.Down, X = 10, Y = 25, Button = 0, Buttons = Interaction.MouseButtons.Primary, Time = 1 };
        page.HandlePointer(in down);
        Interaction.InputOutcome up = page.HandlePointer(new Interaction.PointerInput { Action = Interaction.PointerAction.Up, X = 10, Y = 25, Button = 0, Time = 2 });
        Assert.Equal(["click10"], seen);
        Assert.NotEqual(Interaction.InputOutcome.None, up);
        Assert.Equal("inner", frame.FocusedElement.GetAttribute("id"));
    }

    [Fact]
    public void WheelAndKeysGoToTheFrameUnderThePointerAndTheFocusedFrame()
    {
        Interaction.InteractivePage page = FramePage("<body style='margin:0'><div id=inner tabindex=0 style='height:400px;background:#0f0'></div>", out Painter painter, out RetainedDisplayList retained);
        Assert.True(page.TryGetFramePage(page.Page.Document.GetElementById("f"), out Interaction.InteractivePage? frame));
        Interaction.InputOutcome o = page.HandleWheel(new Interaction.WheelInput { X = 10, Y = 25, DeltaY = 40, Time = 1 });
        Assert.True((o & Interaction.InputOutcome.Relaid) != 0);
        Assert.Equal(40, frame!.Scroll.ViewportY);
        page.Repaint(painter, retained, new PaintOptions(800, 600));
        Assert.Equal(0, page.Scroll.ViewportY);
        // A press focuses the frame, then keys scroll it.
        page.HandlePointer(new Interaction.PointerInput { Action = Interaction.PointerAction.Down, X = 10, Y = 25, Button = 0, Buttons = Interaction.MouseButtons.Primary, Time = 2 });
        page.HandlePointer(new Interaction.PointerInput { Action = Interaction.PointerAction.Up, X = 10, Y = 25, Button = 0, Time = 3 });
        double before = frame.Scroll.ViewportY;
        page.HandleKey(new Interaction.KeyInput { Down = true, Key = "PageDown", Code = "PageDown", Time = 4 });
        Assert.True(frame.Scroll.ViewportY > before);
        // A wheel over the page's own area scrolls the page, not the frame.
        double inner = frame.Scroll.ViewportY;
        page.HandleWheel(new Interaction.WheelInput { X = 10, Y = 5, DeltaY = 40, Time = 5 });
        Assert.Equal(inner, frame.Scroll.ViewportY);
    }

    [Fact]
    public void AnimationsInAFrameRunOnThePagesClockAndRepaint()
    {
        Interaction.InteractivePage page = FramePage("<style>@keyframes k{from{background:#f00}to{background:#00f}} #a{height:30px;animation:k 1s linear forwards}</style><body style='margin:0'><div id=a></div>", out Painter painter, out RetainedDisplayList retained);
        Assert.True(page.IsAnimating);
        Assert.True(HasFill(retained.Current, c => c.R > 0.9f && c.B < 0.1f, out _, out _));
        Interaction.InputOutcome o = page.Advance(1000);
        Assert.True((o & Interaction.InputOutcome.Animated) != 0 && (o & Interaction.InputOutcome.Relaid) != 0);
        page.Repaint(painter, retained, new PaintOptions(800, 600));
        Assert.True(HasFill(retained.Current, c => c.B > 0.9f && c.R < 0.1f, out _, out _));
    }
}
