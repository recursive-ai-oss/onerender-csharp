using System;
using System.Linq;
using System.Threading;
using OneRender.Image;
using OneRender.Interaction;
using OneRender.Painting;
using OneRender.Style;
using OneRender.Text;
using OneRender.Tree;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace OneRender.Tests;

// A picture that changes after the page is built has to be the one painted: a new address from a script or the host's choice, a
// new background, or new bytes behind the same address.
public class ImageSwapTests
{
    // red.png and green.png are 20x20, big.png is a 30x30 green one. The host answers for an address once it has arrived.
    private sealed class Host : IImageSource, IImageResolver, IResourceResolver
    {
        public ImageStore Store = New(false);
        public string? Missing;
        public string? Chosen;
        public Func<Node, string?>? Choose;

        public static ImageStore New(bool swapped) => new(a =>
            a.EndsWith("red.png", StringComparison.Ordinal) ? Square(swapped ? (byte)0 : (byte)255, swapped ? (byte)255 : (byte)0, 20)
            : a.EndsWith("green.png", StringComparison.Ordinal) ? Square(0, 255, 20)
            : a.EndsWith("big.png", StringComparison.Ordinal) ? Square(0, 255, 30)
            : a.EndsWith("left.png", StringComparison.Ordinal) ? Half(true)
            : a.EndsWith("right.png", StringComparison.Ordinal) ? Half(false)
            : null);

        private static byte[] Square(byte r, byte g, int side) =>
            new RgbaImage(side, side, Enumerable.Range(0, side * side).SelectMany(_ => new byte[] { r, g, 0, 255 }).ToArray()).ToPng();

        private static byte[] Half(bool left) => new RgbaImage(20, 20, Enumerable.Range(0, 400).SelectMany(i => new byte[] { 0, 0, 0, (i % 20 < 10) == left ? (byte)255 : (byte)0 }).ToArray()).ToPng();

        public bool TryGetImageAlpha(ReadOnlySpan<char> address, out int width, out int height, out ReadOnlyMemory<byte> alpha) =>
            ((IResourceResolver)Store).TryGetImageAlpha(address, out width, out height, out alpha);

        public bool TryGetElementSource(Node element, out string address)
        {
            string? chosen = element.LocalName == "img" ? Choose?.Invoke(element) ?? Chosen : null;
            address = chosen ?? string.Empty;
            return chosen is not null;
        }

        public bool TryGetImage(string address, out ImageInfo image)
        {
            image = default;
            return address != Missing && Store.TryGetImage(address, out image);
        }

        public bool TryGetNaturalSize(ReplacedKind kind, ReadOnlySpan<char> source, out double width, out double height)
        {
            width = height = 0;
            return !source.SequenceEqual(Missing) && ((IResourceResolver)Store).TryGetNaturalSize(kind, source, out width, out height);
        }

        public RgbaImage? Resolve(ImageHandle handle) => Store.Resolve(handle);
    }

    private sealed class Swap
    {
        private const string Head = "<!DOCTYPE html><style>body{margin:0}img,video,svg{display:block}";
        public readonly Host Host = new();
        public readonly MutableDocument Document;
        public readonly InteractivePage Page;

        public Swap(string body, string css = "", Action<Host>? setUp = null)
        {
            setUp?.Invoke(Host);
            Document = MutableDocument.Parse(Head + css + "</style><body>" + body);
            Page = InteractivePage.Create(Document, new HtmlPageOptions(FontProviders.CreateDefault()) { Images = Host, Replaced = Host, ViewportWidth = 100, ViewportHeight = 100 });
        }

        public void Set(string id, string name, string value)
        {
            Find(Document.Root, id).SetAttribute(name, value);
            Page.Flush();
        }

        private static MutableNode Find(MutableNode from, string id)
        {
            for (MutableNode n = from.FirstChild; !n.IsNull; n = n.NextSibling)
            {
                if (n.Kind == NodeKind.Element && n.GetAttribute("id") == id)
                {
                    return n;
                }

                MutableNode found = Find(n, id);
                if (!found.IsNull)
                {
                    return found;
                }
            }

            return default;
        }

        public void Arrive()
        {
            Host.Missing = null;
            Page.ImageAvailable();
        }

        public string At(int x, int y)
        {
            var list = new DisplayList();
            Page.Page.Paint(list, null, CancellationToken.None);
            RgbaImage image = DisplayListRasterizer.Render(list, 100, 100, new RasterOptions { Background = PaintColor.White, Images = Host }, CancellationToken.None);
            int at = ((y * 100) + x) * 4;
            byte[] p = image.Pixels;
            return (p[at], p[at + 1], p[at + 2]) switch { (255, 0, 0) => "red", (0, 255, 0) => "green", (255, 255, 255) => "white", var other => other.ToString() };
        }

        // The colour in the middle of the old picture, and past its right edge where only the bigger one reaches.
        public (string, string) Seen() => (At(10, 10), At(25, 25));
    }

    private static (string, string) Green(string address) => ("green", address == "big.png" ? "green" : "white");

    [Theory]
    [InlineData("green.png")]
    [InlineData("big.png")]
    public void ImgSrcSetByAScript(string next)
    {
        var s = new Swap("<img id=a src=red.png>");
        Assert.Equal(("red", "white"), s.Seen());
        s.Set("a", "src", next);
        Assert.Equal(Green(next), s.Seen());
    }

    [Theory]
    [InlineData("green.png")]
    [InlineData("big.png")]
    public void ImgSrcSetByAScriptWithTheImageArrivingLater(string next)
    {
        var s = new Swap("<img id=a src=red.png>", setUp: h => h.Missing = next);
        s.Set("a", "src", next);
        s.Arrive();
        Assert.Equal(Green(next), s.Seen());
    }

    [Theory]
    [InlineData("green.png")]
    [InlineData("big.png")]
    public void TheHostsChoiceOfSourceChanging(string next)
    {
        var s = new Swap("<img src=red.png>");
        Assert.Equal(("red", "white"), s.Seen());
        HtmlPage built = s.Page.Page;
        s.Host.Chosen = next;
        s.Page.ImageAvailable();
        Assert.Equal(Green(next), s.Seen());
        Assert.Same(built, s.Page.Page); // updated where it stands, not built again
    }

    [Theory]
    [InlineData("green.png")]
    [InlineData("big.png")]
    public void TheHostsChoiceMadeAfterThePageIsBuilt(string next)
    {
        var s = new Swap("<img src=red.png>", setUp: h => h.Missing = next);
        s.Host.Chosen = next;
        s.Arrive();
        Assert.Equal(Green(next), s.Seen());
    }

    [Theory]
    [InlineData("<img id=a srcset=red.png>", "green.png")]
    [InlineData("<img id=a srcset=red.png>", "big.png")]
    [InlineData("<picture><source id=a srcset=red.png><img src=red.png></picture>", "green.png")]
    [InlineData("<picture><source id=a srcset=red.png><img src=red.png></picture>", "big.png")]
    public void SrcsetAndPictureSetByAScript(string body, string next)
    {
        // ImageStore reads srcset and picture itself.
        ImageStore store = Host.New(false);
        MutableDocument md = MutableDocument.Parse("<!DOCTYPE html><style>body{margin:0}img{display:block}</style><body>" + body);
        InteractivePage p = InteractivePage.Create(md, new HtmlPageOptions(FontProviders.CreateDefault()) { Images = store, Replaced = store, ViewportWidth = 100, ViewportHeight = 100 });
        MutableNode target = md.Root.LastChild.LastChild.FirstChild;
        if (target.LocalName == "picture")
        {
            target = target.FirstChild;
        }

        target.SetAttribute("srcset", next);
        p.Flush();
        var list = new DisplayList();
        p.Page.Paint(list, null, CancellationToken.None);
        RgbaImage image = DisplayListRasterizer.Render(list, 100, 100, new RasterOptions { Background = PaintColor.White, Images = store }, CancellationToken.None);
        Assert.Equal((0, 255), (image.Pixels[((10 * 100) + 10) * 4], image.Pixels[(((10 * 100) + 10) * 4) + 1]));
    }

    [Theory]
    [InlineData("green.png", false)]
    [InlineData("big.png", false)]
    [InlineData("green.png", true)]
    [InlineData("big.png", true)]
    public void BackgroundImageSetByStyleAndByClass(string next, bool later)
    {
        foreach ((string name, string value) in new[] { ("style", "background-image:url(" + next + ")"), ("class", "n") })
        {
            var s = new Swap("<div id=a></div>", "div{width:40px;height:40px;background:url(red.png) no-repeat}.n{background-image:url(" + next + ")}", h => h.Missing = later ? next : null);
            Assert.Equal(("red", "white"), s.Seen());
            s.Set("a", name, value);
            if (later)
            {
                s.Arrive();
            }

            Assert.Equal(Green(next), s.Seen());
        }
    }

    [Theory]
    [InlineData("<video id=a poster=red.png></video>", "poster", "green.png", false)]
    [InlineData("<video id=a poster=red.png></video>", "poster", "big.png", false)]
    [InlineData("<video id=a poster=red.png></video>", "poster", "big.png", true)]
    public void PosterSetByAScript(string body, string attribute, string next, bool later)
    {
        var s = new Swap(body, setUp: h => h.Missing = later ? next : null);
        Assert.Equal("red", s.At(10, 10));
        s.Set("a", attribute, next);
        if (later)
        {
            s.Arrive();
        }

        Assert.Equal("green", s.At(10, 10));
    }

    [Fact]
    public void SvgImageSetByAScript()
    {
        static string Data(byte r, byte g) => "data:image/png;base64," + Convert.ToBase64String(new RgbaImage(20, 20, Enumerable.Range(0, 400).SelectMany(_ => new byte[] { r, g, 0, 255 }).ToArray()).ToPng());
        var s = new Swap("<svg width=40 height=40><image id=a href='" + Data(255, 0) + "' width=20 height=20 /></svg>");
        Assert.Equal("red", s.At(10, 10));
        s.Set("a", "href", Data(0, 255));
        Assert.Equal("green", s.At(10, 10));
    }

    [Theory]
    [InlineData(false, true, "green.png")]
    [InlineData(false, false, "green.png")]
    [InlineData(false, true, "big.png")]
    [InlineData(false, false, "big.png")]
    [InlineData(true, true, "green.png")]
    [InlineData(true, false, "green.png")]
    [InlineData(true, true, "big.png")]
    [InlineData(true, false, "big.png")]
    public void TheHostsChoiceFollowingTheViewport(bool ratio, bool announced, string next)
    {
        var s = new Swap("<img src=red.png>");
        Assert.Equal("red", s.At(10, 10));
        s.Host.Chosen = next;
        if (ratio)
        {
            s.Page.SetDevicePixelRatio(2);
        }
        else
        {
            s.Page.Resize(120, 100);
        }

        if (announced)
        {
            s.Page.ImageAvailable();
        }

        Assert.Equal(Green(next), s.Seen());
    }

    [Theory]
    [InlineData("<img id=a sizes=red.png src=red.png>", "sizes", false)]
    [InlineData("<img id=a sizes=red.png src=red.png>", "sizes", true)]
    [InlineData("<img id=a srcset=red.png src=red.png>", "srcset", false)]
    [InlineData("<img id=a srcset=red.png src=red.png>", "srcset", true)]
    [InlineData("<picture><source id=a srcset=red.png><img src=red.png></picture>", "srcset", false)]
    [InlineData("<picture><source id=a srcset=red.png><img src=red.png></picture>", "srcset", true)]
    [InlineData("<picture><source id=a media=red.png><img src=red.png></picture>", "media", false)]
    [InlineData("<picture><source id=a media=red.png><img src=red.png></picture>", "media", true)]
    public void AHostThatReadsAnAttributeAScriptChanges(string body, string attribute, bool announced)
    {
        // The host's choice is whatever the attribute names, standing in for a choice that depends on it.
        var s = new Swap(body, setUp: h => h.Choose = img =>
            (img.Parent.LocalName == "picture" ? img.Parent.FirstChild : img).GetAttribute(attribute));
        Assert.Equal("red", s.At(10, 10));
        s.Set("a", attribute, "green.png");
        if (announced)
        {
            s.Page.ImageAvailable();
        }

        Assert.Equal("green", s.At(10, 10));
    }

    [Theory]
    [InlineData("mask-image:url(right.png)", "class")]
    [InlineData("mask-image:url(right.png)", "style")]
    public void MaskImageSetByStyleAndByClass(string rule, string how)
    {
        var s = new Swap("<div id=a></div>", "div{width:20px;height:20px;background:red;mask:url(left.png) no-repeat}.n{" + rule + "}");
        Assert.Equal(("red", "white"), (s.At(5, 10), s.At(15, 10)));
        s.Set("a", how, how == "class" ? "n" : rule);
        Assert.Equal(("white", "red"), (s.At(5, 10), s.At(15, 10)));
    }

    [Theory]
    [InlineData("border-image-source:url(green.png)", "class")]
    [InlineData("border-image-source:url(green.png)", "style")]
    public void BorderImageSetByStyleAndByClass(string rule, string how)
    {
        var s = new Swap("<div id=a></div>", "div{width:20px;height:20px;border:10px solid;border-image:url(red.png) 10}.n{" + rule + "}");
        Assert.Equal("red", s.At(5, 5));
        s.Set("a", how, how == "class" ? "n" : rule);
        Assert.Equal("green", s.At(5, 5));
    }

    [Fact]
    public void ForgetAsksAgainForAMissedImageAndForNewBytes()
    {
        byte[]? bytes = null;
        var store = new ImageStore(_ => bytes, "https://a.example/d/");
        InteractivePage p = InteractivePage.Create("<!DOCTYPE html><style>body{margin:0}img{display:block}</style><img src=p.png>",
            new HtmlPageOptions(FontProviders.CreateDefault()) { Images = store, Replaced = store, ViewportWidth = 100, ViewportHeight = 100 });
        (byte, byte) At()
        {
            var list = new DisplayList();
            p.Page.Paint(list, null, CancellationToken.None);
            byte[] pixels = DisplayListRasterizer.Render(list, 100, 100, new RasterOptions { Background = PaintColor.White, Images = store }, CancellationToken.None).Pixels;
            return (pixels[4040], pixels[4041]);
        }

        static byte[] Square(byte r, byte g) => new RgbaImage(20, 20, Enumerable.Range(0, 400).SelectMany(_ => new byte[] { r, g, 0, 255 }).ToArray()).ToPng();
        foreach ((byte r, byte g, string address) in new[] { ((byte)255, (byte)0, "p.png"), ((byte)0, (byte)255, "https://a.example/d/p.png") })
        {
            bytes = Square(r, g);
            p.ImageAvailable();
            Assert.NotEqual((r, g), At()); // remembered: the miss the first time, the old picture the second
            store.Forget(address);
            p.ImageAvailable();
            Assert.Equal((r, g), At());
        }
    }

    [Theory]
    [InlineData("<img src=red.png>", "")]
    [InlineData("<div></div>", "div{width:20px;height:20px;background:url(red.png)}")]
    [InlineData("<video poster=red.png></video>", "video{width:20px;height:20px}")]
    public void NewBytesBehindTheSameAddress(string body, string css)
    {
        var s = new Swap(body, css);
        Assert.Equal("red", s.At(10, 10));
        s.Host.Store = Host.New(true);
        s.Page.ImageAvailable();
        Assert.Equal("green", s.At(10, 10));
    }
}
