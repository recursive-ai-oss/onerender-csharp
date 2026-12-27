using OneRender.Image;
using OneRender.Interaction;
using OneRender.TestSupport;
using RecursiveAI.OneHtml;
using Xunit;

namespace OneRender.Tests;

// CSS Sizing 4 §5.3: the sizes a host reports for the documents of the frames it runs.
public sealed class FrameContentSizeTests
{
    private const string Markup = "<!DOCTYPE html><body style='margin:0'><p>before</p><iframe id=a frameborder=0 style='display:block'></iframe>"
        + "<div id=after style='height:10px'></div><iframe id=b frameborder=0 style='display:block;frame-sizing:content-height;max-height:250px'></iframe>"
        + "<iframe id=c frameborder=0 height=60 style='display:block;frame-sizing:content-height'></iframe><p>after</p>";

    private static InteractivePage Make(string markup = Markup) => InteractivePage.Create(markup, new HtmlPageOptions(FontProviders.CreateDefault()));

    private static (double Width, double Height) Size(InteractivePage p, string id)
    {
        Assert.True(p.Page.Fragments.TryGetBorderBox(p.Page.Document.GetElementById(id), out Layout.Rect r));
        return (r.Width, r.Height);
    }

    private static Node Element(InteractivePage p, string id) => p.Page.Document.GetElementById(id);

    private static string Describe(InteractivePage p) => p.Page.Boxes.Dump() + "\n--\n" + p.Page.Fragments.Dump();

    [Theory]
    [InlineData("content-height", 300, 400)]
    [InlineData("content-width", 500, 150)]
    [InlineData("content-block-size", 300, 400)]
    [InlineData("content-inline-size", 500, 150)]
    [InlineData("content-block-size;writing-mode:vertical-rl", 500, 150)]
    [InlineData("content-inline-size;writing-mode:vertical-rl", 300, 400)]
    [InlineData("auto", 300, 150)]
    public void TheNamedDimensionComesFromTheDocument(string value, int width, int height)
    {
        using InteractivePage p = Make($"<!DOCTYPE html><body style='margin:0'><iframe id=a frameborder=0 style='display:block;frame-sizing:{value}'></iframe>");
        p.SetFrameContentSize(Element(p, "a"), 500, 400);
        Assert.Equal((width, height), Size(p, "a"));
        p.SetFrameContentSize(Element(p, "a"), null, null);
        Assert.Equal((300, 150), Size(p, "a"));
    }

    [Fact]
    public void LayoutAfterAReportedSizeEqualsAFullOne()
    {
        using InteractivePage p = Make();
        Assert.Equal(InputOutcome.None, p.SetFrameContentSize(Element(p, "a"), 500, 400)); // frame-sizing is auto
        Assert.True(p.SetFrameContentSize(Element(p, "b"), 500, 400).HasFlag(InputOutcome.Relaid));
        p.SetFrameContentSize(Element(p, "c"), 500, 400);
        Assert.Equal((300, 150), Size(p, "a"));
        Assert.Equal((300, 250), Size(p, "b"));
        Assert.Equal((300, 60), Size(p, "c"));

        using InteractivePage full = Make();
        full.SetFrameContentSize(Element(full, "b"), 500, 400);
        full.SetFrameContentSize(Element(full, "c"), 500, 400);
        full.DisableInPlaceRestyle = true;
        full.SetAttribute(Element(full, "after"), "data-again", "1");
        full.SetAttribute(Element(full, "after"), "style", "height:10px;");
        Assert.Equal(Describe(full), Describe(p));

        // A later style change reads the kept size: auto ignored it until now.
        p.SetAttribute(Element(p, "a"), "style", "display:block;frame-sizing:content-height");
        Assert.Equal((300, 400), Size(p, "a"));
    }

    [Fact]
    public void ASizeThatIsNotASizeIsRefused()
    {
        using InteractivePage p = Make();
        Assert.Throws<ArgumentOutOfRangeException>(() => p.SetFrameContentSize(Element(p, "a"), -1, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() => p.SetFrameContentSize(Element(p, "a"), 0, double.NaN));
    }

    [Fact]
    public void ALockedInitialContainingBlockStaysWhenTheViewportGrows()
    {
        using InteractivePage p = InteractivePage.Create("<!DOCTYPE html><style>html,body{margin:0;height:100%}</style><body><div id=t style='height:100%'></div>",
            new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 300, ViewportHeight = 150 });
        p.LockInitialContainingBlock();
        p.SetViewport(300, 400, 1);
        Assert.Equal((300, 150), Size(p, "t"));
        Assert.Equal((300, 150), p.ContentExtent());
        p.DisableInPlaceRestyle = true;
        p.SetViewport(320, 400, 1);
        Assert.Equal((300, 150), Size(p, "t"));
    }

    [Fact]
    public void ALockedPageDropsItsScrollbarWhenTheViewportGrowsToTheContent()
    {
        using InteractivePage p = InteractivePage.Create("<!DOCTYPE html><style>body{margin:0}</style><body><div id=t></div>",
            new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 300, ViewportHeight = 150 });
        p.LockInitialContainingBlock();
        p.SetViewport(300, 1, 1);
        p.SetAttribute(Element(p, "t"), "style", "width:100px;height:400px");
        p.ContentExtent();
        Assert.NotEqual(0, p.Page.Boxes.ViewportBars);
        p.SetViewport(300, 400, 1);
        p.ContentExtent();
        Assert.Equal(0, p.Page.Boxes.ViewportBars);
    }
}
