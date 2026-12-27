using System.Linq;
using System.Text;
using OneRender.Image;
using OneRender.Interaction;
using OneRender.Painting;
using RecursiveAI.OneHtml;
using Xunit;

namespace OneRender.Tests;

/// <summary>Pictures that arrive or change on a page with frames are patched in, and the retained list is then what a full paint gives.</summary>
public class FrameImageArrivalTests
{
    private const string Markup = "<!DOCTYPE html><style>body{margin:0;font:12px Liberation Sans}.r{height:14px}iframe{width:120px;height:90px;border:0}</style>"
        + "<div><img src=a width=20 height=20> <img src=b> <input value=typed spellcheck=false></div>"
        + "<iframe srcdoc=\"<style>body{margin:0}</style><img src=c width=30 height=30><img src=d><p style='background:url(e);height:20px'>in</p>"
        + "<iframe srcdoc='<img src=f>' style='height:30px;border:0'></iframe>\"></iframe>"
        + "<div style='background:url(g);height:20px'></div><div class=r>row</div><div class=r>row</div><img id=p width=1 height=1 src=h>";

    private static readonly string[] Addresses = ["a", "b", "c", "d", "e", "f", "g", "h", "h2"];

    private static byte[] Png(int w, int h, int tint) =>
        new RgbaImage(w, h, Enumerable.Range(0, w * h).SelectMany(i => new byte[] { (byte)(tint * 53), (byte)(tint * 97), (byte)((i % w) * 255 / w), 255 }).ToArray()).ToPng();

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    public void ArrivalsEqualAFullPaint(int seed)
    {
        var rng = new Random(seed);
        var bytes = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        foreach (string name in Addresses)
        {
            bytes[name] = Png(20, 20, name[0] % 5);
        }

        var store = new ImageStore(a => bytes.GetValueOrDefault(a));
        var fonts = FontProviders.CreateDefault();
        InteractivePage p = InteractivePage.Create(Markup, new HtmlPageOptions(fonts) { Images = store, Replaced = store, ViewportWidth = 400, ViewportHeight = 300, Scrollbars = OneRender.Layout.ScrollbarMode.Hidden });
        var painter = new Painter();
        var retained = new RetainedDisplayList();
        var options = new PaintOptions(400, 300) { Fonts = fonts, Images = store, Scroll = p.Page.Scroll };
        p.Repaint(painter, retained, in options);
        var done = new StringBuilder();
        for (int step = 0; step < 40; step++)
        {
            var before = new RetainedDisplayList();
            PatchAroundWholeBoxesTests.Full(p, before, in options);
            retained.ClearDamage();
            string address = Addresses[rng.Next(Addresses.Length)];
            switch (1 + rng.Next(5))
            {
                case 1:
                    done.Append(" caret");
                    p.HandlePointer(new PointerInput { Action = PointerAction.Down, X = 80, Y = 30, Time = step * 530 });
                    p.HandlePointer(new PointerInput { Action = PointerAction.Up, X = 80, Y = 30, Time = step * 530 });
                    p.Advance((step + 1) * 530);
                    break;
                default:
                    done.Append(" got ").Append(address);
                    bytes[address] = Png(rng.Next(2) == 0 ? 20 : 40, 20, rng.Next(5));
                    store.Forget(address);
                    p.ImageAvailable();
                    break;
            }

            p.Repaint(painter, retained, in options);
            PatchAroundWholeBoxesTests.Equal(p, before.Current, retained, in options, $"step {step}:{done}");
        }

        Assert.True(painter.PatchedPaints > 20, $"patched {painter.PatchedPaints}");
    }

    [Fact]
    public void APictureThatNothingShowsIsPatchedOnAPageWithFrames()
    {
        var bytes = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        foreach (string name in Addresses)
        {
            bytes[name] = Png(20, 20, 1);
        }

        var store = new ImageStore(a => bytes.GetValueOrDefault(a));
        var fonts = FontProviders.CreateDefault();
        InteractivePage p = InteractivePage.Create(Markup, new HtmlPageOptions(fonts) { Images = store, Replaced = store, ViewportWidth = 400, ViewportHeight = 300, Scrollbars = OneRender.Layout.ScrollbarMode.Hidden });
        var painter = new Painter();
        var retained = new RetainedDisplayList();
        var options = new PaintOptions(400, 300) { Fonts = fonts, Images = store, Scroll = p.Page.Scroll };
        p.Repaint(painter, retained, in options);
        retained.ClearDamage();

        bytes["unused"] = Png(5, 5, 2);
        p.ImageAvailable();
        p.Repaint(painter, retained, in options);
        Assert.True(painter.PatchedPaints == 1, $"declined {painter.LastPatchDecline}");
        Assert.True(retained.Damage.IsEmpty);

        // One the frame shows: patched, and damaged where the frame stands.
        var before = new RetainedDisplayList();
        PatchAroundWholeBoxesTests.Full(p, before, in options);
        bytes["d"] = Png(40, 20, 3);
        store.Forget("d");
        p.ImageAvailable();
        p.Repaint(painter, retained, in options);
        Assert.True(painter.PatchedPaints == 2, $"declined {painter.LastPatchDecline}");
        Assert.False(retained.Damage.IsEmpty);
        PatchAroundWholeBoxesTests.Equal(p, before.Current, retained, in options, "d");
    }
}
