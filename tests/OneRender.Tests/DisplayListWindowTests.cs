using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using OneRender.Image;
using OneRender.Interaction;
using OneRender.Layout;
using OneRender.Painting;
using OneRender.TestSupport;
using OneRender.Tree;
using RecursiveAI.OneHtml;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// Drawing part of a list into an image of its size, with other scroll transforms for that drawing only: the pixels are those of a full render of
/// a list patched the same way, the list is not changed, and several threads may draw it at once.
/// </summary>
public class DisplayListWindowTests
{
    private const int W = 600, H = 400;

    private static string Rows(int n) => ScrollCostTests.Rows2(n);

    private static readonly string Picture = "data:image/svg+xml,<svg xmlns='http://www.w3.org/2000/svg' width='20' height='20'><circle cx='10' cy='10' r='9' fill='teal'/></svg>";

    public static TheoryData<string> Scenes() => new()
    {
        "document", "sticky-and-fixed", "scroller", "effects", "backdrop", "projection", "masks-and-shadows",
    };

    private static string Html(string scene) => ScrollCostTests.Doc(scene switch
    {
        "document" => Rows(200),
        "sticky-and-fixed" => "<div style='position:sticky;top:0;background:#ffd;height:28px'>Header</div><div style='position:fixed;right:30px;bottom:20px;width:60px;height:40px;background:#cfc;border-radius:8px'>Fab</div>" + Rows(200),
        "scroller" => "<div id=s style='margin:10px;height:300px;overflow:auto;border:2px solid #888;border-radius:12px'><div style='position:sticky;top:0;background:#ffd'>Head</div>" + Rows(100) + "</div>" + Rows(40),
        "effects" => "<div style='transform:rotate(3deg);width:300px;margin:20px;background:#eef;opacity:.8'><img src=\"" + Picture + "\"> turned text<div style='filter:blur(2px);background:#fc0;height:30px'>soft</div></div>"
            + "<div style='overflow:hidden;border-radius:30px;background:#dfd;box-shadow:0 2px 8px #0008;mix-blend-mode:multiply'>" + Rows(6) + "</div>" + Rows(60),
        "backdrop" => "<div style='position:sticky;top:0;height:40px;backdrop-filter:blur(6px);background:#fff8'>Frosted</div>" + Rows(100),
        "masks-and-shadows" => "<div style='position:fixed;left:200px;top:30px;width:200px;height:60px;background:#fcc;filter:drop-shadow(12px 30px 9px #000a)'>Shadow</div>"
            + "<div style='mask-image:linear-gradient(90deg,#000,transparent),radial-gradient(circle,#000 40%,#0002);mask-size:100% 60px,90px 90px;background:#9cf'>" + Rows(12) + "</div>"
            + "<div style='isolation:isolate;background:#fd8'><div style='mix-blend-mode:difference;color:#fff;transform:translateX(3.5px)'>" + Rows(8) + "</div></div>" + Rows(60),
        _ => Rows(3) + "<div style='perspective:300px'><div style='transform:rotateY(30deg);background:#cdf;width:200px'>" + Rows(4) + "</div></div>" + Rows(60),
    });

    private static (InteractivePage Page, Painter Painter, RetainedDisplayList List, ImageStore Images) Open(string html)
    {
        var fonts = FontProviders.CreateDefault();
        var images = new ImageStore(_ => null);
        var page = InteractivePage.Create(html, new HtmlPageOptions(fonts) { ViewportWidth = W, ViewportHeight = H, Scrollbars = ScrollbarMode.Classic, Images = images });
        var painter = new Painter();
        var list = new RetainedDisplayList();
        var options = new PaintOptions(W, H) { Fonts = fonts, Scroll = page.Page.Scroll, Images = images };
        page.Repaint(painter, list, in options);
        return (page, painter, list, images);
    }

    private static void AssertPart(RgbaImage full, RgbaImage part, int x, int y, string what)
    {
        for (int row = 0; row < part.Height; row++)
        {
            Assert.True(
                full.Pixels.AsSpan((((y + row) * full.Width) + x) * 4, part.Width * 4).SequenceEqual(part.Pixels.AsSpan(row * part.Width * 4, part.Width * 4)),
                $"{what}: row {row} of the part at {x},{y}");
        }
    }

    private static RgbaImage Blank(int width, int height) => new(width, height, new byte[width * height * 4]);

    private static RectI[] Parts(float dpr)
    {
        int w = (int)(W * dpr), h = (int)(H * dpr);
        return [new(0, 0, w, h), new(0, 0, w, (int)(40 * dpr)), new(0, h - 53, w, 53), new(17, 101, 233, 67), new(w - 31, 0, 31, h), new(0, 7, w, 1)];
    }

    [Theory]
    [MemberData(nameof(Scenes))]
    public void APartHasThePixelsOfTheSameAreaOfAFullRender(string scene)
    {
        var (_, _, list, images) = Open(Html(scene));
        foreach (float dpr in new[] { 1f, 1.5f, 2f })
        {
            var options = new RasterOptions { DevicePixelRatio = dpr, Images = images };
            RgbaImage full = DisplayListRasterizer.Render(list.Current, (int)(W * dpr), (int)(H * dpr), options);
            foreach (RectI part in Parts(dpr))
            {
                var target = Blank(part.Width, part.Height);
                DisplayListRasterizer.RenderWindow(list.Current, target, part.X, part.Y, options: options);
                AssertPart(full, target, part.X, part.Y, $"{scene} at ratio {dpr}");
            }
        }
    }

    [Theory]
    [MemberData(nameof(Scenes))]
    public void OtherScrollTransformsDrawWhatPatchingTheListWouldAndLeaveItAsItWas(string scene)
    {
        var (page, painter, list, images) = Open(Html(scene));
        var (patched, patcher, other, _) = Open(Html(scene));
        var at = new ScrollState();
        var entries = new ScrollTransform[painter.ScrollTransformCount];
        var overrides = new TransformOverride[entries.Length];
        Assert.NotEmpty(entries);

        foreach (float dpr in new[] { 1f, 2f })
        {
            var options = new RasterOptions { DevicePixelRatio = dpr, Images = images };
            byte[] before = DisplayListRasterizer.Render(list.Current, (int)(W * dpr), (int)(H * dpr), options).Pixels;
            foreach ((double viewport, double container) in new[] { (0d, 0d), (37d, 120d), (90.5, 33.25), (260d, 260d) })
            {
                at.CopyFrom(page.Page.Scroll);
                at.SetViewportOffset(0, viewport);
                Box s = Scroller(page);
                Box t = Scroller(patched);
                if (!s.IsNull)
                {
                    at.SetOffset(s, 0, container);
                    patched.Page.Scroll.SetOffset(t, 0, container);
                }

                patched.Page.Scroll.SetViewportOffset(0, viewport);
                Assert.True(painter.ScrollCovers(at));
                Assert.Equal(entries.Length, painter.GetScrollTransforms(at, entries));
                for (int i = 0; i < entries.Length; i++)
                {
                    overrides[i] = entries[i].Override;
                }

                Assert.True(patcher.PatchScroll(other) >= 0);
                foreach (ScrollTransform entry in entries)
                {
                    Assert.True(other.Current.TryFind(entry.Id, out int index));
                    Assert.Equal(other.Current[index].Matrix, entry.Override.Matrix);
                }

                RgbaImage full = DisplayListRasterizer.Render(other.Current, (int)(W * dpr), (int)(H * dpr), options);
                foreach (RectI part in Parts(dpr))
                {
                    var target = Blank(part.Width, part.Height);
                    DisplayListRasterizer.RenderWindow(list.Current, target, part.X, part.Y, overrides, options);
                    AssertPart(full, target, part.X, part.Y, $"{scene} at ratio {dpr}, scrolled {viewport}/{container}");
                }
            }

            Assert.True(before.AsSpan().SequenceEqual(DisplayListRasterizer.Render(list.Current, (int)(W * dpr), (int)(H * dpr), options).Pixels));
        }

        // Asking changed nothing: the painter still says where the items stand now, and patching the list has nothing to do.
        Assert.Equal(0, painter.PatchScroll(list));
    }

    private static Box Scroller(InteractivePage page)
    {
        Node s = page.Page.Document.GetElementById("s");
        return s.IsNull ? default : page.Page.Boxes.PrincipalBox(page.Page.Styled.FindBySource(s.Index));
    }

    [Fact]
    public void TheEntriesSayWhatEachTransformMoves()
    {
        var (page, painter, _, _) = Open(Html("scroller"));
        var entries = new ScrollTransform[painter.ScrollTransformCount];
        var at = new ScrollState();
        at.SetOffset(Scroller(page), 0, 50);
        at.SetViewportOffset(0, 30);
        Assert.Equal(entries.Length, painter.GetScrollTransforms(at, entries));

        ScrollTransform viewport = Assert.Single(entries, e => e.Kind == ScrollTransformKind.Viewport);
        Assert.Equal(new Vector2(0, -30), viewport.Offset);
        Assert.True(viewport.Box.IsNull);
        Assert.True(viewport.Range.MaxY > 0);
        Assert.Contains(entries, e => e.Kind == ScrollTransformKind.ScrollContainer && e.Offset == new Vector2(0, -50) && e.Box == Scroller(page));
        Assert.Contains(entries, e => e.Kind == ScrollTransformKind.Sticky && e.Offset.Y > 0);
        Assert.Contains(entries, e => e.Kind == ScrollTransformKind.ScrollbarThumb && e.Offset.Y > 0);
        Assert.Throws<ArgumentException>(() => painter.GetScrollTransforms(at, entries.AsSpan(1)));

        long allocated = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 100; i++)
        {
            at.SetViewportOffset(0, i);
            painter.GetScrollTransforms(at, entries);
            painter.ScrollCovers(at);
        }

        Assert.Equal(allocated, GC.GetAllocatedBytesForCurrentThread());
    }

    [Fact]
    public void ScrollingPastWhatAPaintKeptIsSaid()
    {
        var (page, painter, _, _) = Open(ScrollCostTests.Doc("<div id=s style='height:300px;overflow:auto'>" + Rows(2000) + "</div>"));
        var at = new ScrollState();
        at.SetOffset(Scroller(page), 0, 100);
        Assert.True(painter.ScrollCovers(at));
        at.SetOffset(Scroller(page), 0, 30000);
        Assert.False(painter.ScrollCovers(at));
    }

    [Fact]
    public void AnOverrideForSomethingElseThanATransformIsRefused()
    {
        var list = new DisplayList();
        list.FillRect(ItemId.Of(1), new RectF(0, 0, 10, 10), PaintColor.Black);
        var target = Blank(10, 10);
        Assert.Throws<ArgumentException>(() => DisplayListRasterizer.RenderWindow(list, target, 0, 0, [new TransformOverride(ItemId.Of(1), Matrix3x2.Identity)]));
        Assert.Throws<ArgumentException>(() => DisplayListRasterizer.RenderWindow(list, target, 0, 0, [new TransformOverride(ItemId.Of(2), Matrix3x2.Identity)]));
        Assert.Throws<ArgumentOutOfRangeException>(() => DisplayListRasterizer.RenderWindow(list, target, int.MaxValue, 0));
    }

    [Fact]
    public async Task ManyThreadsDrawOneListAtOnce()
    {
        var (_, painter, list, images) = Open(Html("effects"));
        var options = new RasterOptions { Images = images };
        var at = new ScrollState();
        var entries = new ScrollTransform[painter.ScrollTransformCount];
        var work = new List<(int Y, TransformOverride[] Transforms, byte[] Expected)>();
        for (int i = 0; i < 24; i++)
        {
            at.SetViewportOffset(0, i * 23);
            int count = painter.GetScrollTransforms(at, entries);
            TransformOverride[] transforms = [.. entries.Take(count).Select(e => e.Override)];
            var target = Blank(W, 90);
            DisplayListRasterizer.RenderWindow(list.Current, target, 0, i * 11, transforms, options);
            work.Add((i * 11, transforms, target.Pixels));
        }

        // A store that has not decoded its images yet, so the threads race for the first decode.
        var (_, _, fresh, freshImages) = Open(Html("effects"));
        var shared = new RasterOptions { Images = freshImages };
        await Task.WhenAll(Enumerable.Range(0, 8).Select(thread => Task.Run(() =>
        {
            var target = Blank(W, 90);
            for (int i = 0; i < work.Count; i++)
            {
                (int y, TransformOverride[] transforms, byte[] expected) = work[(i + (thread * 3)) % work.Count];
                DisplayListRasterizer.RenderWindow(fresh.Current, target, 0, y, transforms, shared);
                Assert.True(expected.AsSpan().SequenceEqual(target.Pixels), $"thread {thread}, part {i}");
            }
        }, TestContext.Current.CancellationToken)));
    }
}
