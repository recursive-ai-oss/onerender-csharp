using System.Text;
using OneRender.Image;
using OneRender.Interaction;
using OneRender.Painting;
using RecursiveAI.OneHtml;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// A box with a scope of its own (opacity group, transform, clip, scroll container) is painted again in place when it changes, and the retained
/// list is then what a full paint gives, with every changed item damaged.
/// </summary>
public class PatchScopedBoxesTests
{
    private const string Style = "<style>body{margin:0;font:12px Liberation Sans}p{margin:0;height:14px}.box{width:120px;height:40px;background:#ddd}"
        + "#fade{position:relative}#fixed{position:fixed;top:200px;left:200px;opacity:.5}#clip{overflow:hidden}#round{overflow:hidden;border-radius:6px}"
        + "#scroll{overflow:auto}#turn{transform:translate(2px,0)}#abs{position:absolute;top:120px;left:250px;overflow:hidden}"
        + "#pill{display:inline-block;width:40px;height:10px}#z{position:relative;z-index:1}.spin{animation:s 1s linear infinite}@keyframes s{to{opacity:.2}}"
        + "#in:hover,p:hover{background:#ff0}</style>";

    private static readonly string[] Boxes = ["fade", "fixed", "clip", "round", "scroll", "turn", "abs", "pill", "z"];

    private static string Markup()
    {
        var html = new StringBuilder("<!DOCTYPE html>").Append(Style);
        foreach (string id in Boxes)
        {
            html.Append(id == "pill" ? "<p><span id=pill></span> beside" : $"<div class=box id={id}><p id=in-{id}>inside {id}<p>more<p>and more<p>the last</div>");
        }

        for (int i = 0; i < 12; i++)
        {
            html.Append("<p id=row").Append(i).Append(">row ").Append(i);
        }

        return html.ToString();
    }

    private static HtmlPageOptions Options() => new(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 300 };

    private static string StyleFor(Random rng) => rng.Next(12) switch
    {
        0 => "opacity:.3",
        1 => "opacity:.6",
        2 => "opacity:0",
        3 => "opacity:1",
        4 => "background:#cfc",
        5 => "background:#fcc;box-shadow:2px 2px 3px #000",
        6 => "transform:translate(9px,3px)",
        7 => "transform:scale(.8);opacity:.7",
        8 => "height:52px",
        9 => "border-radius:12px",
        10 => "outline:2px solid red",
        _ => "",
    };

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    [InlineData(7)]
    [InlineData(8)]
    public void RandomChangesEqualAFullPaint(int seed)
    {
        var rng = new Random(seed);
        InteractivePage p = InteractivePage.Create(Markup(), Options());
        var painter = new Painter();
        var retained = new RetainedDisplayList();
        var options = new PaintOptions(400, 300) { Scroll = p.Page.Scroll };
        p.Repaint(painter, retained, in options);
        var done = new StringBuilder();
        double time = 0;
        for (int step = 0; step < 300; step++)
        {
            var before = new RetainedDisplayList();
            PatchAroundWholeBoxesTests.Full(p, before, in options);
            retained.ClearDamage();
            var what = new StringBuilder();
            bool scrolled = false;
            for (int n = 1 + rng.Next(3); n > 0; n--)
            {
                string id = Boxes[rng.Next(Boxes.Length)];
                Node element = p.Page.Document.GetElementById(rng.Next(4) == 0 && id != "pill" ? "in-" + id : id);
                int op = rng.Next(8);
                what.Append(' ').Append(op).Append(':').Append(id);
                switch (op)
                {
                    case 0:
                        p.HandlePointer(new PointerInput { Action = PointerAction.Move, X = rng.Next(300), Y = rng.Next(300), Time = time });
                        break;
                    case 1:
                        scrolled |= (p.HandleWheel(new WheelInput { X = rng.Next(200), Y = rng.Next(300), DeltaY = rng.Next(-30, 40), Time = time }) & InputOutcome.Scrolled) != 0;
                        break;
                    case 2:
                        time += rng.Next(20, 400);
                        p.Advance(time);
                        break;
                    case 3 when rng.Next(3) == 0:
                        p.SetAttribute(element, "class", rng.Next(2) == 0 ? "box spin" : "box");
                        break;
                    default:
                        string style = StyleFor(rng);
                        what.Append('=').Append(style);
                        p.SetAttribute(element, "style", style);
                        break;
                }
            }

            if (scrolled && rng.Next(2) == 0)
            {
                painter.PatchScroll(retained);
            }

            done.Append(" |").Append(what);
            p.Repaint(painter, retained, in options);
            PatchAroundWholeBoxesTests.Equal(p, before.Current, retained, in options, $"step {step}:{what}");
        }

        Assert.True(painter.PatchedPaints > 60, $"patched {painter.PatchedPaints}");
    }

    [Theory]
    [InlineData("fade", "opacity:.4", "opacity:.7")]
    [InlineData("fixed", "opacity:.4", "opacity:.7")]
    [InlineData("z", "opacity:.4", "opacity:0")]
    [InlineData("turn", "transform:translate(4px,0)", "transform:translate(8px,0)")]
    [InlineData("clip", "background:#cfc", "background:#fcc")]
    [InlineData("round", "border-radius:4px", "border-radius:12px")]
    [InlineData("scroll", "background:#cfc", "background:#fcc")]
    [InlineData("abs", "height:30px", "height:50px")]
    [InlineData("row3", "background:#cfc", "background:#fcc")]
    [InlineData("pill", "background:#cfc", "background:#cfc;box-shadow:1px 1px #000")]
    public void AChangingBoxWithAScopeOfItsOwnIsPatched(string id, string one, string other)
    {
        InteractivePage p = InteractivePage.Create(Markup(), Options());
        var painter = new Painter();
        var retained = new RetainedDisplayList();
        var options = new PaintOptions(400, 300) { Scroll = p.Page.Scroll };
        Node element = p.Page.Document.GetElementById(id);
        p.SetAttribute(element, "style", one);
        p.Repaint(painter, retained, in options);
        for (int step = 0; step < 30; step++)
        {
            var before = new RetainedDisplayList();
            PatchAroundWholeBoxesTests.Full(p, before, in options);
            retained.ClearDamage();
            p.SetAttribute(element, "style", step % 2 == 0 ? other : one);
            p.Flush();
            bool layoutRan = p.Page.Fragments.Version != painter.JournalVersion;
            PaintOptions framed = options with { Frames = p.Page.NestedFrames, Form = p.Page.Form };
            long start = GC.GetAllocatedBytesForCurrentThread();
            bool patched = painter.TryPatch(p.Page.Fragments, retained, in framed, layoutRan ? p.Page.Updater!.LayoutDelta : null, layoutRan);
            long bytes = GC.GetAllocatedBytesForCurrentThread() - start;
            p.Page.Boxes.ClearTouched();
            Assert.True(patched, $"step {step}: declined {painter.LastPatchDecline}");
            // The first changes warm the painter's own buffers.
            Assert.True(step < 24 || bytes == 0, $"step {step}: {bytes} bytes");
            Assert.True(painter.PatchedPaints == step + 1, $"step {step}: patched {painter.PatchedPaints}, declined {painter.LastPatchDecline}");
            PatchAroundWholeBoxesTests.Equal(p, before.Current, retained, in options, $"step {step}");
        }
    }

    [Theory]
    [InlineData("opacity:0", "opacity:1", 0)]
    [InlineData("margin-top:500px", "margin-top:0", 0)]
    [InlineData("margin-top:500px", "margin-top:500px", 500)]
    public void AnAnimationThatCannotShowLeavesNoDamageAndIsRightOnceItCan(string hidden, string shown, int scroll)
    {
        InteractivePage p = InteractivePage.Create(
            "<!DOCTYPE html><style>body{margin:0;height:2000px}.box{width:120px;height:40px;background:#000;animation:s 1s linear infinite}"
            + "#other{position:fixed;left:200px;top:0;width:40px;height:40px;background:#ddd}@keyframes s{to{opacity:.2}}</style>"
            + $"<div id=around style='{hidden}'><div class=box></div></div><div id=other></div>", Options());
        var painter = new Painter();
        var retained = new RetainedDisplayList();
        var options = new PaintOptions(400, 300) { Scroll = p.Page.Scroll };
        p.Repaint(painter, retained, in options);
        p.Advance(100);
        p.Repaint(painter, retained, in options);

        // The animation alone: nothing to paint again.
        retained.ClearDamage();
        p.Advance(300);
        p.Repaint(painter, retained, in options);
        Assert.True(retained.Damage.IsEmpty);

        // With a change beside it, only that change is damaged.
        p.SetAttribute(p.Page.Document.GetElementById("other"), "style", "background:#f00");
        p.Advance(500);
        p.Repaint(painter, retained, in options);
        Assert.False(retained.Damage.IsEmpty);
        for (int i = 0; i < retained.Damage.Count; i++)
        {
            Assert.True(retained.Damage[i].X >= 150, $"damaged {retained.Damage[i]}");
        }

        var before = new RetainedDisplayList();
        PatchAroundWholeBoxesTests.Full(p, before, in options);
        retained.ClearDamage();
        p.SetAttribute(p.Page.Document.GetElementById("around"), "style", shown);
        if (scroll != 0)
        {
            p.HandleWheel(new WheelInput { X = 10, Y = 10, DeltaY = scroll, Time = 500 });
        }

        p.Repaint(painter, retained, in options);
        Assert.False(retained.Damage.IsEmpty);
        PatchAroundWholeBoxesTests.Equal(p, before.Current, retained, in options, "shown");
        var full = new RetainedDisplayList();
        PatchAroundWholeBoxesTests.Full(p, full, in options);
        Assert.Equal(DisplayListRasterizer.Render(full.Current, 400, 300).Pixels, DisplayListRasterizer.Render(retained.Current, 400, 300).Pixels);
    }
}
