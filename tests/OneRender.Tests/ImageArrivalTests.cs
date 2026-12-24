using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using OneRender.Image;
using OneRender.Interaction;
using OneRender.Painting;
using OneRender.Style;
using OneRender.Text;
using OneRender.Tree;
using RecursiveAI.OneHtml;
using Xunit;

namespace OneRender.Tests;

// An image that arrives costs work in proportion to what it changes, and leaves the page as building it with the image would.
// The pages have no classic scrollbars: those keep the state of the layout before, which after any edit can settle unlike a first layout.
public class ImageArrivalTests
{
    private const int W = 300, H = 400;

    private static readonly (int W, int H)[] Sizes = [(10, 10), (40, 20), (20, 40), (200, 100), (100, 60), (500, 40)];

    private static byte[] Png(int w, int h, int tint) =>
        new RgbaImage(w, h, Enumerable.Range(0, w * h).SelectMany(i => new byte[] { (byte)(tint * 53), (byte)(tint * 97), (byte)((i % w) * 255 / w), 255 }).ToArray()).ToPng();

    // The store's answers, with the source of an img chosen by the test, as a host does for srcset or an image it has not fetched.
    private sealed class Host(ImageStore store, Dictionary<string, string> chosen) : IImageSource, IImageResolver, IResourceResolver
    {
        public void Forget(string address) => store.Forget(address);

        public bool TryGetElementSource(Node element, out string address) => chosen.TryGetValue(element.GetAttribute("src") ?? string.Empty, out address!);

        public bool TryGetImage(string address, out ImageInfo image) => store.TryGetImage(address, out image);

        public bool TryGetImage(string address, bool storedOrientation, out ImageInfo image) => store.TryGetImage(address, storedOrientation, out image);

        public bool TryGetNaturalSize(ReplacedKind kind, ReadOnlySpan<char> source, out double width, out double height) =>
            ((IResourceResolver)store).TryGetNaturalSize(kind, source, out width, out height);

        public bool TryGetNaturalRatio(ReplacedKind kind, ReadOnlySpan<char> source, out double ratio) =>
            ((IResourceResolver)store).TryGetNaturalRatio(kind, source, out ratio);

        public RgbaImage? Resolve(ImageHandle handle) => store.Resolve(handle);
    }

    private sealed class Surface
    {
        public readonly Host Store;
        public readonly InteractivePage Page;
        private readonly Painter _painter = new();
        private readonly RetainedDisplayList _list = new();
        private readonly TextFontProvider _fonts;
        private PaintOptions _options;

        public Surface(string html, Dictionary<string, byte[]> bytes, double width = W, Dictionary<string, string>? chosen = null, long decodedLimit = ImageStore.DefaultMaxDecodedBytes)
        {
            Store = new Host(new ImageStore(a => bytes.GetValueOrDefault(a)) { MaxDecodedBytes = decodedLimit }, chosen ?? []);
            var fonts = FontProviders.CreateDefault();
            Page = InteractivePage.Create(html, new HtmlPageOptions(fonts) { Images = Store, Replaced = Store, ViewportWidth = width, ViewportHeight = H, Scrollbars = OneRender.Layout.ScrollbarMode.Hidden });
            _fonts = fonts;
            _options = new PaintOptions(width, H) { Fonts = fonts, Images = Store, Scroll = Page.Page.Scroll };
            Page.Repaint(_painter, _list, in _options);
        }

        public int Patched => _painter.PatchedPaints;

        public void Resize(double width)
        {
            Page.Resize(width, H);
            _options = new PaintOptions(width, H) { Fonts = _fonts, Images = Store, Scroll = Page.Page.Scroll };
        }

        public byte[] Paint()
        {
            _options = _options with { Scroll = Page.Page.Scroll };
            Page.Repaint(_painter, _list, in _options);
            return DisplayListRasterizer.Render(_list.Current, W, H, new RasterOptions { Images = Store }).Pixels;
        }

        public string Describe() => Page.Page.Boxes.Dump() + Page.Page.Fragments.Dump();

        public DamageRegion Damage => _list.Damage;
    }

    private static readonly string[] Containers =
    [
        "<div>{0}</div>",
        "<div style='display:flex'>{0}</div>",
        "<div style='display:flex;width:90px'>{0}</div>",
        "<div style='display:flex;flex-direction:column'>{0}</div>",
        "<div style='display:flex;flex-direction:column;height:50px'>{0}</div>",
        "<div style='display:flex;flex-wrap:wrap;align-items:flex-start'>{0}</div>",
        "<div style='display:grid;grid-template-columns:repeat(2,1fr)'>{0}</div>",
        "<div style='display:grid;grid-template-columns:auto auto;justify-content:start'>{0}</div>",
        "<table><tr><td>{0}</td><td>cell</td></tr></table>",
        "<div style='float:left'>{0}</div><p>words beside the float, enough to wrap onto more than one line here</p>",
        "<p>words {0} words</p>",
        "<div style='display:inline-block'>{0}</div> after",
        "<div style='position:relative;width:120px;height:80px'>{0}</div>",
        "<div style='width:max-content'>{0}</div>",
        "<div style='height:90px'>{0}</div>",
    ];

    private static readonly string[] Shapes =
    [
        "",
        "width=60 height=30",
        "width=40 height=80",
        "width=60",
        "height=30",
        "style='width:60px;height:30px'",
        "style='width:60px;height:30px;object-fit:cover'",
        "style='width:100%;height:40px'",
        "style='width:50%'",
        "width=100 height=60 style='width:100%;height:auto'",
        "width=200 height=100 style='max-width:100%;height:auto'",
        "style='width:100%;height:100%;object-fit:contain'",
        "style='position:absolute;left:0;top:0;width:100%;height:100%'",
        "style='width:60px;aspect-ratio:2/1'",
        "width=60 height=30 style='display:block;margin:2px;padding:3px;border:1px solid'",
        "width=60 height=30 style='flex:1'",
        "width=60 height=30 style='flex:0 0 auto;min-width:0'",
        "width=60 height=30 style='vertical-align:top'",
        "style='width:30px;height:60px;display:block'",
    ];

    private static string Random(Random r, List<string> addresses)
    {
        var body = new StringBuilder("<!DOCTYPE html><style>body{margin:0;font-size:10px}p{margin:2px 0}</style><body>");
        for (int c = r.Next(1, 4); c > 0; c--)
        {
            var items = new StringBuilder();
            for (int i = r.Next(1, 4); i > 0; i--)
            {
                if (r.Next(8) == 0)
                {
                    items.Append("<span>text</span>");
                    continue;
                }

                string address = "i" + addresses.Count + ".png";
                addresses.Add(address);
                string alt = r.Next(3) switch { 0 => "alt=''", 1 => "alt=pic", _ => "" };
                items.Append($"<img src={address} {alt} {Shapes[r.Next(Shapes.Length)]}>");
            }

            body.Append(Containers[r.Next(Containers.Length)].Replace("{0}", items.ToString(), StringComparison.Ordinal));
        }

        switch (r.Next(9))
        {
            case 0:
                addresses.Add("list.png");
                body.Append("<ul style='list-style-image:url(list.png)'><li>one</ul>");
                break;
            case 1:
                addresses.Add("content.png");
                body.Append("<style>.c::before{content:url(content.png)}</style><p class=c>x</p>");
                break;
            case 2:
                addresses.Add("back.png");
                body.Append("<div style='background:url(back.png);height:20px'></div>");
                break;
            case 3:
                addresses.Add("poster.png");
                body.Append("<video poster=poster.png></video>");
                break;
            case 4:
                addresses.Add("mask.png");
                body.Append("<div style='mask-image:url(mask.png);background:red;height:20px'></div>");
                break;
        }

        return body.Append("<p>after</p>").ToString();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(100)]
    [InlineData(200)]
    [InlineData(300)]
    [InlineData(400)]
    public void ArrivalsLeaveThePageAsBuiltWithTheImages(int from)
    {
        for (int seed = from; seed < from + 40; seed++)
        {
            var r = new Random(seed);
            var addresses = new List<string>();
            string html = Random(r, addresses);
            var bytes = new Dictionary<string, byte[]>(StringComparer.Ordinal);
            var chosen = new Dictionary<string, string>(StringComparer.Ordinal);
            // Every other run holds so few decoded pixels that pictures are dropped, decoded again and drawn smaller.
            long limit = seed % 2 == 0 ? ImageStore.DefaultMaxDecodedBytes : 20_000;
            var page = new Surface(html, bytes, W, chosen, limit);
            for (int wave = 0; wave < 4; wave++)
            {
                // Some arrive together, some are replaced by a picture of another size, some go away, some never come.
                for (int n = r.Next(1, 4); n > 0 && addresses.Count > 0; n--)
                {
                    string address = addresses[r.Next(addresses.Count)];
                    if (bytes.ContainsKey(address) && r.Next(6) == 0)
                    {
                        bytes.Remove(address);
                    }
                    else
                    {
                        (int w, int h) = Sizes[r.Next(Sizes.Length)];
                        bytes[address] = Png(w, h, r.Next(1, 5));
                    }

                    page.Store.Forget(address);
                }

                // The host picks another source for one of them, or says it has not fetched it.
                if (r.Next(3) == 0 && addresses.Count > 0)
                {
                    chosen[addresses[r.Next(addresses.Count)]] = r.Next(3) == 0 ? string.Empty : addresses[r.Next(addresses.Count)];
                }

                page.Page.ImageAvailable();
                Same(page, new Surface(html, bytes, W, chosen, limit), seed, wave, html);
            }

            // What layout recorded before an arrival must not be copied into a later layout.
            foreach (double width in (double[])[180, 80, W])
            {
                page.Resize(width);
                Same(page, new Surface(html, bytes, width, chosen, limit), seed, (int)width, html);
            }
        }
    }

    private static void Same(Surface page, Surface fresh, int seed, int step, string html)
    {
        byte[] painted = page.Paint();
        string where = $"seed {seed} step {step}: {html}\n";
        string want = fresh.Describe(), got = page.Describe();
        Assert.True(want == got, where + FirstDifference(want, got));
        Assert.True(fresh.Paint().AsSpan().SequenceEqual(painted), where + "pixels differ");
    }

    private static string FirstDifference(string want, string got)
    {
        string[] a = want.Split('\n'), b = got.Split('\n');
        int i = 0;
        while (i < a.Length && i < b.Length && a[i] == b[i])
        {
            i++;
        }

        return $"line {i}: fresh '{(i < a.Length ? a[i] : "")}' page '{(i < b.Length ? b[i] : "")}'";
    }

    [Theory]
    [InlineData("<div style='display:flex;flex-direction:column'><img src=a.png width=60 height=30></div>")]
    [InlineData("<div style='display:grid'><img src=a.png width=60 height=30 alt=''></div>")]
    [InlineData("<div style='position:relative;width:120px;height:80px'><img src=a.png style='position:absolute;width:100%;height:100%;object-fit:cover'></div>")]
    [InlineData("<img src=a.png style='display:block;width:100%;height:40px;object-fit:cover'>")]
    [InlineData("<p style='transition:color 1s'>t</p><img src=a.png width=60 height=30 alt='' style='transition:all 1s;display:block'>")]
    [InlineData("<img src=a.png width=60 height=30 style='max-width:100%;height:auto'>", 60, 30)]
    public void AnImageWhoseSizeIsGivenIsOnlyPainted(string body, int w = 40, int h = 40)
    {
        // The other image never comes: a page that still misses pictures is patched all the same.
        string html = "<!DOCTYPE html><style>body{margin:0}</style><body><p>before</p>" + body + "<img src=never.png width=10 height=10><p>after</p>";
        var bytes = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        var page = new Surface(html, bytes);
        int layout = page.Page.Page.Fragments.Version, patched = page.Patched;
        bytes["a.png"] = Png(w, h, 2);
        page.Store.Forget("a.png");
        page.Page.ImageAvailable();
        byte[] painted = page.Paint();

        Assert.Equal(layout, page.Page.Page.Fragments.Version);
        Assert.Equal(patched + 1, page.Patched);
        var fresh = new Surface(html, bytes);
        Assert.Equal(fresh.Describe(), page.Describe());
        Assert.Equal(fresh.Paint(), painted);
        Assert.True(page.Damage.Count > 0);
        for (int i = 0; i < page.Damage.Count; i++)
        {
            RectF rect = page.Damage[i];
            Assert.True(rect.Height <= 90, "damage past the image: " + rect);
        }
    }

    [Theory]
    [InlineData("<div><img src=a.png alt=pic width=60 height=30 style='display:block'></div>")]
    [InlineData("<p>words <img src=a.png alt=pic width=60 height=30> words</p>")]
    [InlineData("<div style='display:flex'><img src=a.png alt=pic width=60 height=30></div>")]
    [InlineData("<div style='display:flex;flex-direction:column'><img src=a.png alt=pic style='width:60px;height:30px'></div>")]
    [InlineData("<div style='display:grid;grid-template-columns:repeat(2,1fr)'><img src=a.png alt=pic width=60 height=30></div>")]
    [InlineData("<img src=a.png alt=pic style='display:block;width:100%;height:40px;object-fit:cover'>")]
    public void AnImageStillLoadingWhoseSizeIsGivenIsOnlyPainted(string body)
    {
        string html = "<!DOCTYPE html><style>body{margin:0}</style><body><p>before</p>" + body + "<p>after</p>";
        var bytes = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        var chosen = new Dictionary<string, string>(StringComparer.Ordinal) { ["a.png"] = string.Empty };
        var page = new Surface(html, bytes, W, chosen);
        int layout = page.Page.Page.Fragments.Version, patched = page.Patched;
        bytes["a.png"] = Png(200, 100, 2);
        page.Store.Forget("a.png");
        chosen.Clear();
        page.Page.ImageAvailable();
        byte[] painted = page.Paint();

        Assert.Equal(layout, page.Page.Page.Fragments.Version);
        Assert.Equal(patched + 1, page.Patched);
        var fresh = new Surface(html, bytes, W, chosen);
        Assert.Equal(fresh.Describe(), page.Describe());
        Assert.Equal(fresh.Paint(), painted);
    }

    // The picture is larger than the store holds, so it is drawn from a smaller decoding; its size, and so the layout, is the file's.
    [Fact]
    public void AnImageOverTheDecodedPixelLimitIsStillOnlyPainted()
    {
        const string html = "<!DOCTYPE html><style>body{margin:0}</style><body><img src=a.png width=60 height=30><img src=b.png width=60 height=30><p>after</p>";
        var bytes = new Dictionary<string, byte[]>(StringComparer.Ordinal) { ["b.png"] = Png(200, 100, 1) };
        var page = new Surface(html, bytes, decodedLimit: 20_000);
        int layout = page.Page.Page.Fragments.Version;
        bytes["a.png"] = Png(200, 100, 2);
        page.Store.Forget("a.png");
        page.Page.ImageAvailable();
        byte[] painted = page.Paint();

        Assert.Equal(layout, page.Page.Page.Fragments.Version);
        Assert.Equal(new Surface(html, bytes, decodedLimit: 20_000).Paint(), painted);
    }
}
