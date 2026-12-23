using System.Text;
using OneRender.Image;
using OneRender.Interaction;
using OneRender.Painting;
using RecursiveAI.OneHtml;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// A page that shows nested documents is patched like any other: after each input the retained list is what a full paint of the same
/// page gives, the damage covers what changed, and hovering allocates nothing.
/// </summary>
public class FramePatchTests
{
    private const string Inner = "<style>body{margin:0;font:12px Liberation Sans}p{margin:0;height:16px}p:hover{background:#0f0;border:2px solid #000}</style><p>a<p>b<p>c<p>d<p>e<p>f<p>g";

    private static string Markup()
    {
        var html = new StringBuilder("<style>body{margin:0;font:14px Liberation Sans}.r{height:18px}.r:hover{background:#ff0;box-shadow:0 0 2px #000}"
            + "iframe{display:block;width:200px;height:60px}.i{display:inline;width:90px;height:40px}#s{height:90px;overflow:auto}</style>");
        html.Append("<div class=r>top</div><iframe srcdoc='").Append(Inner).Append("'></iframe><div class=r>between <iframe class=i srcdoc='")
            .Append(Inner).Append("'></iframe></div><div id=s><div class=r>in</div><iframe srcdoc=\"<iframe srcdoc='<p>deep' style='height:30px'></iframe><p>outer\"></iframe><div class=r>out</div></div>");
        for (int i = 0; i < 60; i++)
        {
            html.Append("<div class=r>row ").Append(i).Append("</div>");
        }

        return html.ToString();
    }

    private static HtmlPageOptions Options() => new(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 300 };

    // A full paint that leaves the page's own record of what it last painted alone.
    private static void Full(InteractivePage p, RetainedDisplayList list, in PaintOptions options)
    {
        p.Flush();
        PaintOptions framed = options with { Frames = p.Page.NestedFrames, Form = p.Page.Form, Editing = p.Page.Form.ActiveView, HostEditing = p.Page.Form.HostView, Spelling = p.Page.Form.Spelling };
        new Painter().Paint(p.Page.Fragments, list, in framed);
    }

    private static void Equal(InteractivePage p, DisplayList before, RetainedDisplayList retained, in PaintOptions options, string where)
    {
        var fresh = new RetainedDisplayList();
        Full(p, fresh, in options);
        DisplayList a = retained.Current, b = fresh.Current;
        Assert.True(a.Count == b.Count, $"{where}: {a.Count} items, {b.Count} in a full paint");
        for (int k = 0; k < a.Count; k++)
        {
            Assert.True(a[k].Kind == b[k].Kind && a[k].Id == b[k].Id && a[k].ContentHash == b[k].ContentHash && a[k].ContextHash == b[k].ContextHash && a[k].RootBounds == b[k].RootBounds,
                $"{where}: item {k} {a[k].Kind} {a[k].RootBounds} vs {b[k].Kind} {b[k].RootBounds}");
        }

        var had = new HashSet<(ItemKind, ulong, ulong, RectF)>();
        for (int k = 0; k < before.Count; k++)
        {
            had.Add((before[k].Kind, before[k].ContentHash, before[k].ContextHash, before[k].RootBounds));
        }

        for (int k = 0; k < a.Count; k++)
        {
            RectF r = a[k].RootBounds;
            if (r.Width <= 0 || r.Height <= 0 || had.Contains((a[k].Kind, a[k].ContentHash, a[k].ContextHash, r)))
            {
                continue;
            }

            float x = Math.Clamp(r.X + (r.Width / 2), 0, 399), y = Math.Clamp(r.Y + (r.Height / 2), 0, 299);
            if (x != r.X + (r.Width / 2) || y != r.Y + (r.Height / 2))
            {
                continue;
            }

            bool covered = false;
            for (int j = 0; j < retained.Damage.Count; j++)
            {
                RectF d = retained.Damage[j];
                covered |= x >= d.X && x <= d.X + d.Width && y >= d.Y && y <= d.Y + d.Height;
            }

            Assert.True(covered, $"{where}: changed item {k} {a[k].Kind} {r} is not damaged");
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    public void RandomHoverAndScrollEqualAFullPaint(int seed)
    {
        InteractivePage p = InteractivePage.Create(Markup(), Options());
        var painter = new Painter();
        var retained = new RetainedDisplayList();
        var options = new PaintOptions(400, 300) { Scroll = p.Page.Scroll };
        p.Repaint(painter, retained, in options);
        var rng = new Random(seed);
        for (int step = 0; step < 120; step++)
        {
            var before = new RetainedDisplayList();
            Full(p, before, in options);
            retained.ClearDamage();
            double x = rng.Next(4) == 0 ? rng.Next(400) : rng.Next(200), y = rng.Next(300);
            string what;
            if (rng.Next(5) == 0)
            {
                double dy = rng.Next(-40, 60);
                what = $"wheel {x},{y} by {dy}";
                if ((p.HandleWheel(new WheelInput { X = x, Y = y, DeltaY = dy, Time = step }) & InputOutcome.Scrolled) != 0)
                {
                    painter.PatchScroll(retained);
                }
            }
            else
            {
                what = $"move {x},{y}";
                p.HandlePointer(new PointerInput { Action = PointerAction.Move, X = x, Y = y, Time = step });
            }

            p.Repaint(painter, retained, in options);
            Equal(p, before.Current, retained, in options, $"step {step} {what}");
        }

        Assert.True(painter.PatchedPaints + painter.UnitRepaints > 40, $"patched {painter.PatchedPaints} + {painter.UnitRepaints} decline {painter.LastPatchDecline} unit {painter.LastUnitDecline}");
    }

    [Fact]
    public void HoveringAroundAndInsideFramesAllocatesNothingOnceWarm()
    {
        InteractivePage p = InteractivePage.Create(Markup(), Options());
        var painter = new Painter();
        var retained = new RetainedDisplayList();
        var options = new PaintOptions(400, 300);
        p.Repaint(painter, retained, in options);
        // The list's buffers are sized by the first few full paints; after that neither a patch nor the full paint that now and then
        // takes the place of one allocates.
        long painted = 0;
        for (int i = 0; i < 3000; i++)
        {
            // Alternately a row of the page and a line inside the first frame.
            p.HandlePointer(new PointerInput { Action = PointerAction.Move, X = 30, Y = i % 2 == 0 ? 260 : 18 + 8 + (16 * (i / 2 % 3)), Time = i });
            long start = GC.GetAllocatedBytesForCurrentThread();
            p.Repaint(painter, retained, in options);
            long bytes = GC.GetAllocatedBytesForCurrentThread() - start;
            retained.ClearDamage();
            painted += i >= 1500 ? bytes : 0;
        }

        Assert.True(painted == 0, $"{painted} bytes in 1500 repaints");
        Assert.True(painter.PatchedPaints > 2500, $"patched {painter.PatchedPaints}");
    }

    private sealed class Host : IFrameHost
    {
        public InteractivePage? Frame;

        public bool TryGetFrame(Node element, double width, double height, out InteractivePage page)
        {
            page = Frame!;
            page.Resize(width, height);
            return true;
        }
    }

    [Fact]
    public void AHostFrameThatChangesIsPaintedAgainAlone()
    {
        var host = new Host { Frame = InteractivePage.Create("<p>one", Options()) };
        InteractivePage p = InteractivePage.Create("<style>body{margin:0}iframe{display:block;width:200px;height:120px}</style><iframe id=f></iframe><div>after</div>",
            new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 300, FrameHost = host });
        var painter = new Painter();
        var retained = new RetainedDisplayList();
        var options = new PaintOptions(400, 300);
        p.Repaint(painter, retained, in options);
        int patched = painter.PatchedPaints;
        foreach (string markup in new[] { "<p>two", "<p>two<p style='background:red'>three<p>four", "<p>one", "<iframe srcdoc=x></iframe>", "<p>end" })
        {
            var before = new RetainedDisplayList();
            Full(p, before, in options);
            retained.ClearDamage();
            host.Frame = InteractivePage.Create(markup, Options());
            p.InvalidateFrame(p.Page.Document.GetElementById("f"));
            p.Repaint(painter, retained, in options);
            Equal(p, before.Current, retained, in options, markup);
            for (int j = 0; j < retained.Damage.Count; j++)
            {
                RectF d = retained.Damage[j];
                Assert.True(d.Y + d.Height <= 123, $"{markup}: damage X reaches outside the frame");
            }
        }

        Assert.True(painter.PatchedPaints > patched, "never patched");
    }
}
