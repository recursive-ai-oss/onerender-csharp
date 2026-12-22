using OneRender.Image;
using System.Collections.Generic;
using OneRender.Interaction;
using OneRender.Layout;
using OneRender.Painting;
using OneRender.Style;
using OneRender.TestSupport;
using OneRender.Tree;
using RecursiveAI.OneHtml;
using Xunit;

namespace OneRender.Tests;

/// <summary>HTML §4.12.5 canvas sizes and bitmap, §4.8.4.3 chosen image sources, and late images.</summary>
public class HostImageTests
{
    private sealed class Host : IImageSource, IResourceResolver
    {
        public readonly Dictionary<string, (int Handle, double W, double H)> Images = [];
        public readonly Dictionary<string, string> Chosen = [];
        public int? CanvasHandle;
        public int Misses;

        public bool TryGetImage(string address, out ImageInfo image)
        {
            if (Images.TryGetValue(address, out var i))
            {
                image = new ImageInfo(new ImageHandle(i.Handle), i.W, i.H);
                return true;
            }

            Misses++;
            image = default;
            return false;
        }

        public bool TryGetNaturalSize(ReplacedKind kind, ReadOnlySpan<char> source, out double width, out double height)
        {
            width = height = 0;
            if (Images.TryGetValue(source.ToString(), out var i))
            {
                width = i.W;
                height = i.H;
                return true;
            }

            return false;
        }

        public bool TryGetElementSource(Node element, out string address) => Chosen.TryGetValue(element.GetAttribute("id") ?? "", out address!);

        public bool TryGetCanvas(Node element, out ImageInfo image)
        {
            image = new ImageInfo(new ImageHandle(CanvasHandle ?? 0), 1, 1);
            return CanvasHandle is not null;
        }
    }

    private static InteractivePage Page(string body, Host host, bool scripting = true) =>
        InteractivePage.Create("<!DOCTYPE html><body style='margin:0'>" + body, new HtmlPageOptions(FontProviders.CreateDefault())
        {
            ViewportWidth = 400,
            ViewportHeight = 300,
            Images = host,
            Replaced = host,
            ScriptingEnabled = scripting,
            Scrollbars = ScrollbarMode.Hidden,
        });

    private static Rect Box(InteractivePage p, string id) => p.Layout.GetBoundingClientRect(p.Page.Document.GetElementById(id));

    private static DisplayList Paint(InteractivePage p)
    {
        var list = new DisplayList();
        p.Page.Paint(list);
        return list;
    }

    private static List<DisplayItem> Images(DisplayList list)
    {
        var r = new List<DisplayItem>();
        for (int i = 0; i < list.Count; i++)
        {
            if (list[i].Kind == ItemKind.Image)
            {
                r.Add(list[i]);
            }
        }

        return r;
    }

    [Theory]
    [InlineData("width=\"  100px\" height=\"abc\"", 100, 150)]
    [InlineData("width=-1 height=-1", 300, 150)]
    [InlineData("width=abc height=0", 300, 0)]
    [InlineData("width=0 height='+7.9'", 0, 7)]
    [InlineData("width='\t\n 12' height=''", 12, 150)]
    [InlineData("", 300, 150)]
    public void ACanvasSizeIsParsedAsANonNegativeInteger(string attrs, double w, double h)
    {
        // HTML §4.12.5 with §2.3.4.1: invalid or missing values give 300 and 150.
        InteractivePage p = Page("<canvas id=c " + attrs + " style='display:block'></canvas>", new Host());
        Rect r = Box(p, "c");
        Assert.Equal(w, r.Width);
        Assert.Equal(h, r.Height);
    }

    [Fact]
    public void TheHostsCanvasBitmapIsDrawnInTheContentBoxWithObjectFit()
    {
        var host = new Host { CanvasHandle = 5 };
        InteractivePage p = Page("<canvas id=c width=100 height=50 style='display:block;width:200px;height:200px;object-fit:contain'></canvas>", host);
        List<DisplayItem> items = Images(Paint(p));
        DisplayItem item = Assert.Single(items);
        Assert.Equal(5, item.Image.Value);
        Assert.Equal(new RectF(0, 50, 200, 100), item.RootBounds); // CSS Images 3 §5.5: contain keeps the 2:1 ratio, §5.6 centers it
    }

    [Fact]
    public void ACanvasWithoutABitmapOrWithoutScriptingDrawsNoImage()
    {
        Assert.Empty(Images(Paint(Page("<canvas width=10 height=10></canvas>", new Host()))));
        var host = new Host { CanvasHandle = 1 };
        InteractivePage off = Page("<canvas id=c width=10 height=10>fallback</canvas>", host, scripting: false);
        Assert.Empty(Images(Paint(off))); // HTML §15.4.2: without scripting the fallback content is shown
    }

    [Fact]
    public void AChosenSourceDrivesTheLayoutOfAnImg()
    {
        // HTML §4.8.4.3: the current request, not the src attribute, gives the image.
        var host = new Host();
        host.Images["small.png"] = (1, 20, 10);
        host.Images["big.png"] = (2, 80, 40);
        host.Chosen["i"] = "big.png";
        InteractivePage p = Page("<img id=i src=small.png srcset='big.png 2x' style='display:block'>", host);
        Rect r = Box(p, "i");
        Assert.Equal(80, r.Width);
        Assert.Equal(40, r.Height);
        Assert.Equal(2, Assert.Single(Images(Paint(p))).Image.Value);
    }

    [Fact]
    public void ALateImageSizesAndPaintsAfterTheHostSaysItIsAvailable()
    {
        var host = new Host();
        InteractivePage p = Page("<img id=i src=late.png alt='' style='display:block'><p id=after>x</p>", host);
        Assert.Empty(Images(Paint(p)));
        double before = Box(p, "after").Y;
        host.Images["late.png"] = (9, 60, 40);
        int generation = p.Generation;
        Assert.Equal(InputOutcome.Relaid, p.ImageAvailable());
        Assert.True(p.Generation > generation);
        Assert.Equal(9, Assert.Single(Images(Paint(p))).Image.Value);
        Assert.Equal(40, Box(p, "after").Y - before); // the empty alt-text box became the 40 px image
    }

    [Theory]
    [InlineData("<img src=late.png alt='a picture'>")]
    [InlineData("<img src=late.png alt=''>")]
    [InlineData("<img src=late.png>")]
    [InlineData("<img src=late.png width=30 height=20>")]
    [InlineData("<img src=late.png width=30 alt=x style='display:block'>")]
    [InlineData("<div style='display:flex'><img src=late.png alt=y><img src=here.png><img src=never.png alt=z></div>")]
    [InlineData("<ol><li><img src=late.png>one<li>two</ol><style>li{counter-increment:c}li::before{content:counter(c)}</style>")]
    [InlineData("<ul style='list-style-image:url(late.png)'><li>one</ul>")]
    [InlineData("<style>p::before{content:url(late.png)}</style><p>x")]
    public void ALateImageLeavesThePageAsBuildingItAgainDoes(string body)
    {
        var host = new Host();
        host.Images["here.png"] = (1, 10, 10);
        string html = body + "<p id=after>after</p>";
        InteractivePage fast = Page(html, host), slow = Page(html, host);
        slow.DisableInPlaceRestyle = true;
        Paint(fast);
        host.Images["late.png"] = (9, 60, 40);
        fast.ImageAvailable();
        slow.ImageAvailable();
        Assert.Equal(Describe(slow), Describe(fast));
        Assert.Equal(Images(Paint(slow)).ConvertAll(i => (i.Image.Value, i.RootBounds)), Images(Paint(fast)).ConvertAll(i => (i.Image.Value, i.RootBounds)));
    }

    private static string Describe(InteractivePage p) => p.Page.Styled.Dump() + p.Page.Boxes.Dump() + p.Page.Fragments.Dump();

    [Fact]
    public void ALateCanvasBitmapIsDrawnAfterTheHostSaysItIsAvailable()
    {
        var host = new Host();
        InteractivePage p = Page("<canvas id=c width=10 height=10></canvas>", host);
        Assert.Empty(Images(Paint(p)));
        host.CanvasHandle = 3;
        p.ImageAvailable();
        Assert.Equal(3, Assert.Single(Images(Paint(p))).Image.Value);
    }

    [Fact]
    public void ABuilderCanvasShowsItsBitmap()
    {
        var tree = new StyledTree();
        StyledNode root = tree.AddRoot("div");
        StyledNode canvas = tree.AddElement(root, "canvas");
        tree.SetNaturalSize(canvas, 40, 20);
        tree.SetCanvasImage(canvas, new ImageHandle(0));
        Assert.True(tree.TryGetCanvasHandle(canvas.Index, out ImageHandle h));
        Assert.Equal(0, h.Value);
        tree.SetCanvasImage(canvas, null);
        Assert.False(tree.TryGetCanvasHandle(canvas.Index, out _));
    }
}
