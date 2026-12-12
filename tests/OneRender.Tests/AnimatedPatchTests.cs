using OneRender.Image;
using OneRender.Interaction;
using OneRender.Painting;
using OneRender.TestSupport;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// Transform and opacity animations are brought up to date in the display list in place (<see cref="InteractivePage.PatchAnimations"/>)
/// while the page around them is edited and laid out again. Each frame the patched list must equal a fresh paint of the same page
/// (CSS Animations 1 §3, CSS Transforms 1 §6).
/// </summary>
public class AnimatedPatchTests
{
    private const string Css =
        "html,body{margin:0}body{font:12px Liberation Sans}#app{width:600px}" +
        "@keyframes spin{to{transform:rotate(360deg)}}" +
        "@keyframes sweep{from{transform:translateX(-100%)}to{transform:translateX(250%)}}" +
        "@keyframes pulse{50%{opacity:.4}}" +
        ".row{height:18px;margin:2px 0;border:1px solid #888}" +
        ".ring{width:16px;height:16px;border:2px solid #333;border-top-color:transparent;border-radius:50%;animation:spin 1s linear infinite}" +
        ".bar{width:200px;height:8px;overflow:hidden;background:#ddd}" +
        ".bar>i{display:block;width:40%;height:8px;background:#06c;animation:sweep 1.5s ease-in-out infinite}" +
        ".skel{width:120px;height:14px;background:#ccc;animation:pulse 2s ease-in-out infinite}";

    private static MutableNode Make(MutableDocument doc, string kind, int n)
    {
        MutableNode row = doc.CreateElement("div");
        row.SetAttribute("class", "row");
        row.SetAttribute("id", "r" + n);
        MutableNode c = doc.CreateElement("div");
        switch (kind)
        {
            case "ring":
                c.SetAttribute("class", "ring");
                break;
            case "bar":
                c.SetAttribute("class", "bar");
                c.AppendChild(doc.CreateElement("i"));
                break;
            case "skel":
                c.SetAttribute("class", "skel");
                break;
            default:
                c.AppendChild(doc.CreateTextNode("row " + n));
                break;
        }

        row.AppendChild(c);
        return row;
    }

    private const string Body = "<body><div id=sc style='height:80px;width:200px;overflow:auto'><div style='height:400px;background:linear-gradient(#eee,#999)'>tall</div></div><textarea id=ta style='width:200px;height:50px'></textarea><input id=in style='width:200px'><div id=app></div></body>";

    private static readonly string[] Kinds = ["ring", "bar", "skel", "plain"];

    // The list a host shows after patches equals a fresh paint in what it draws. Scrolled content far from a container's visible band is left
    // out of a paint, and a patched list was painted at an earlier scroll position, so the items need not be the same ones; the pixels are.
    private static void AssertSame(DisplayList fresh, DisplayList patched, string where)
    {
        var raster = new RasterOptions { Background = PaintColor.White };
        byte[] a = DisplayListRasterizer.Render(fresh, 800, 600, raster).Pixels;
        byte[] b = DisplayListRasterizer.Render(patched, 800, 600, raster).Pixels;
        Assert.True(a.AsSpan().SequenceEqual(b), where + ": the patched list draws something else than a fresh paint");
    }

    /// <summary>A spinner, a sweeping bar and a pulsing skeleton among many static rows, each frame patched like a host does.</summary>
    [Fact]
    public void SpinnerSweepAndPulseTogetherPatchLikeAFreshPaint()
    {
        MutableDocument doc = MutableDocument.Parse("<!DOCTYPE html><html><head><style>" + Css + "</style></head>" + Body + "</html>");
        MutableNode app = Find(doc.Root, "app");
        for (int i = 0; i < 100; i++)
        {
            app.AppendChild(Make(doc, i == 20 ? "ring" : i == 50 ? "bar" : i == 80 ? "skel" : "plain", i));
        }

        Run(doc, app, new Random(1), 0);
    }

    /// <summary>
    /// The page frees its working memory when it has been quiet for a while; a transform animation is not quiet. The painter's arrays
    /// are rebuilt by the next paint, so the first patch after a trim asks for that paint instead of reading them.
    /// </summary>
    [Fact]
    public void FreeingTheWorkingMemoryWhileTwoTransformsRunAsksForAPaintInsteadOfThrowing()
    {
        MutableDocument doc = MutableDocument.Parse("<!DOCTYPE html><html><head><style>" + Css + "</style></head>" + Body + "</html>");
        MutableNode app = Find(doc.Root, "app");
        for (int i = 0; i < 100; i++)
        {
            app.AppendChild(Make(doc, i == 20 ? "ring" : i == 50 ? "bar" : i == 80 ? "skel" : "plain", i));
        }

        InteractivePage page = InteractivePage.Create(doc, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 800, ViewportHeight = 600 }, new InteractionOptions { AnimationStartTime = 0 });
        var painter = new Painter();
        var list = new RetainedDisplayList();
        var paint = new PaintOptions(800, 600) { Scroll = page.Page.Scroll };
        page.Repaint(painter, list, paint);
        page.Advance(0);
        page.Advance(16);
        Assert.True(page.PatchAnimations(painter, list) > 0);

        page.TrimMemory();
        page.Advance(32);
        Assert.Equal(-1, page.PatchAnimations(painter, list));
        page.Repaint(painter, list, paint);
        page.Advance(48);
        Assert.True(page.PatchAnimations(painter, list) > 0);
        var fresh = new DisplayList();
        new Painter().Paint(page.Page.Fragments, fresh, paint);
        AssertSame(fresh, list.Current, "after the paint that followed the trim");
    }

    /// <summary>A page that is animating is not idle: its memory is not freed under it, and every frame patches.</summary>
    [Fact]
    public void ARunningTransformAnimationKeepsTheIdleTrimAway()
    {
        MutableDocument doc = MutableDocument.Parse("<!DOCTYPE html><html><head><style>" + Css + "</style></head>" + Body + "</html>");
        MutableNode app = Find(doc.Root, "app");
        for (int i = 0; i < 100; i++)
        {
            app.AppendChild(Make(doc, i == 20 ? "ring" : i == 50 ? "bar" : "plain", i));
        }

        InteractivePage page = InteractivePage.Create(doc, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 800, ViewportHeight = 600 }, new InteractionOptions { AnimationStartTime = 0, IdleTrimMs = 100 });
        var painter = new Painter();
        var list = new RetainedDisplayList();
        var paint = new PaintOptions(800, 600) { Scroll = page.Page.Scroll };
        page.Repaint(painter, list, paint);
        page.Advance(0);
        for (int i = 1; i <= 120; i++)
        {
            InputOutcome o = page.Advance(i * 16);
            Assert.Equal(InputOutcome.Animated, o & ~InputOutcome.Relaid);
            Assert.True(page.PatchAnimations(painter, list) > 0, "frame " + i + " patches in place");
        }

        var fresh = new DisplayList();
        new Painter().Paint(page.Page.Fragments, fresh, paint);
        AssertSame(fresh, list.Current, "after two seconds of frames");
    }

    /// <summary>Focusing a field right after the memory was freed scrolls it into view from the rebuilt scroll index; it used to loop on the freed one.</summary>
    [Fact]
    public void FocusRightAfterTheMemoryWasFreedFindsItsScrollContainers()
    {
        MutableDocument doc = MutableDocument.Parse("<!DOCTYPE html><html><head><style>" + Css + "</style></head>" + Body + "</html>");
        InteractivePage page = InteractivePage.Create(doc, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 800, ViewportHeight = 600 }, new InteractionOptions { AnimationStartTime = 0 });
        page.Advance(0);
        page.TrimMemory();
        var worker = new System.Threading.Thread(() => page.Focus(page.FindElement("in"), FocusReason.Script, true));
        worker.IsBackground = true;
        worker.Start();
        Assert.True(worker.Join(10000), "focus returned");
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    [InlineData(7)]
    [InlineData(8)]
    public void RandomAnimationsStartStopAndMoveWhileThePageIsLaidOutAgain(int seed)
    {
        MutableDocument doc = MutableDocument.Parse("<!DOCTYPE html><html><head><style>" + Css + "</style></head>" + Body + "</html>");
        MutableNode app = Find(doc.Root, "app");
        var rnd = new Random(seed);
        for (int i = 0; i < 30; i++)
        {
            app.AppendChild(Make(doc, Kinds[rnd.Next(Kinds.Length)], i));
        }

        Run(doc, app, rnd, 120);
    }

    private static MutableNode Find(MutableNode n, string id)
    {
        if (n.Kind == NodeKind.Element && n.GetAttribute("id") == id)
        {
            return n;
        }

        for (MutableNode c = n.FirstChild; !c.IsNull; c = c.NextSibling)
        {
            MutableNode r = Find(c, id);
            if (!r.IsNull)
            {
                return r;
            }
        }

        return default;
    }

    private static void Run(MutableDocument doc, MutableNode app, Random rnd, int edits)
    {
        InteractivePage page = InteractivePage.Create(doc, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 800, ViewportHeight = 600 }, new InteractionOptions { AnimationStartTime = 0 });
        var painter = new Painter();
        var list = new RetainedDisplayList();
        var paint = new PaintOptions(800, 600) { Scroll = page.Page.Scroll };
        page.Repaint(painter, list, paint);
        page.Advance(0);
        double t = 0;
        int next = 1000;
        int patchedFrames = 0;

        for (int step = 0; step < 60 + edits; step++)
        {
            bool edited = false;
            bool scrolled = false;
            if (step >= 20 && step - 20 < edits)
            {
                // An edit between frames: a row appears or goes, an element's animation starts or stops, the container resizes.
                int count = 0;
                for (MutableNode c = app.FirstChild; !c.IsNull; c = c.NextSibling)
                {
                    count++;
                }

                switch (rnd.Next(5))
                {
                    case 0:
                        {
                            MutableNode row = Make(doc, Kinds[rnd.Next(Kinds.Length)], next++);
                            MutableNode at = app.FirstChild;
                            for (int k = rnd.Next(count + 1); k > 0 && !at.IsNull; k--)
                            {
                                at = at.NextSibling;
                            }

                            if (at.IsNull)
                            {
                                app.AppendChild(row);
                            }
                            else
                            {
                                app.InsertBefore(row, at);
                            }

                            break;
                        }

                    case 1 when count > 3:
                        {
                            MutableNode at = app.FirstChild;
                            for (int k = rnd.Next(count); k > 0; k--)
                            {
                                at = at.NextSibling;
                            }

                            app.RemoveChild(at);
                            break;
                        }

                    case 2:
                        {
                            MutableNode at = app.FirstChild;
                            for (int k = rnd.Next(count); k > 0; k--)
                            {
                                at = at.NextSibling;
                            }

                            MutableNode inner = at.FirstChild;
                            if (inner.Kind == NodeKind.Element)
                            {
                                bool stopped = inner.GetAttribute("style") is { Length: > 0 };
                                inner.SetAttribute("style", stopped ? "" : "animation:none");
                            }

                            break;
                        }

                    case 3:
                        app.SetAttribute("style", "width:" + (300 + rnd.Next(300)) + "px");
                        break;
                    default:
                        {
                            MutableNode at = app.FirstChild;
                            for (int k = rnd.Next(count); k > 0; k--)
                            {
                                at = at.NextSibling;
                            }

                            at.SetAttribute("style", "padding-top:" + rnd.Next(6) + "px");
                            break;
                        }
                }

                edited = true;
            }

            bool caretEdit = false;
            if (rnd.Next(3) == 0 && edits > 0)
            {
                // The host's own edits: a scroll of the scroller, or text and selection in a focused field.
                int act = rnd.Next(4);
                switch (act)
                {
                    case 0:
                        scrolled = page.ScrollTo(page.FindElement("sc"), new ScrollToOptions { Top = rnd.Next(300) });
                        break;
                    case 1:
                        page.Focus(page.FindElement(rnd.Next(2) == 0 ? "ta" : "in"), FocusReason.Script);
                        caretEdit = true;
                        break;
                    case 2:
                        page.InsertText("ab c", t);
                        caretEdit = true;
                        break;
                    default:
                        page.SelectAll();
                        caretEdit = true;
                        break;
                }
            }

                        bool trimmed = rnd.Next(12) == 0;
            if (trimmed)
            {
                page.TrimMemory();
            }

            t += 16;
            InputOutcome o = page.Advance(t);
            string where = "step " + step + (edited ? " (edited)" : "") + (scrolled ? " (scrolled)" : "") + (caretEdit ? " (caret)" : "") + (trimmed ? " (trimmed)" : "");
            bool repaint = (o & (InputOutcome.Relaid | InputOutcome.EditChanged)) != 0 || edited || caretEdit;
            if (scrolled && !repaint && painter.PatchScroll(list) < 0)
            {
                repaint = true;
            }

            if (repaint)
            {
                page.Repaint(painter, list, paint);
            }
            else if ((o & InputOutcome.Animated) != 0)
            {
                if (page.PatchAnimations(painter, list) < 0)
                {
                    page.Repaint(painter, list, paint);
                }
                else
                {
                    patchedFrames++;
                }
            }

            var fresh = new DisplayList();
            new Painter().Paint(page.Page.Fragments, fresh, paint with { Form = page.Page.Form, Editing = page.Page.Form.ActiveView, HostEditing = page.Page.Form.HostView, Frames = page.Page.NestedFrames, Spelling = page.Page.Form.Spelling });
            AssertSame(fresh, list.Current, where);
        }

        Assert.True(patchedFrames > 10, "frames were patched in place: " + patchedFrames);
    }
}
