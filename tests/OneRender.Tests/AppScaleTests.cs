using System.Linq;
using System.Text;
using OneRender.Image;
using OneRender.Interaction;
using OneRender.Painting;
using OneRender.TestSupport;
using RecursiveAI.OneHtml;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// What an app-sized page costs: a blinking caret repaints only the caret, and a checker answering every paragraph of a long text
/// does not make the page paint again and again. The tests count operations, not time.
/// </summary>
[CollectionDefinition("ProcessMemory", DisableParallelization = true)]
public sealed class ProcessMemoryGroup;

// The two memory tests read the whole process's heap, so no other test may allocate or free beside them: the class runs alone.
[Collection("ProcessMemory")]
public class AppScaleTests
{
    private const int W = 600, H = 400;

    private sealed class Surface
    {
        public readonly InteractivePage Page;
        public readonly Painter Painter = new();
        public readonly RetainedDisplayList List = new();
        public readonly PaintOptions Options;

        public Surface(string html, InteractionOptions? interaction = null)
        {
            var fonts = FontProviders.CreateDefault();
            Page = InteractivePage.Create(html, new HtmlPageOptions(fonts) { ViewportWidth = W, ViewportHeight = H }, interaction);
            Options = new PaintOptions(W, H) { Fonts = fonts, Scroll = Page.Page.Scroll };
            Paint();
        }

        public int Paint() => Page.Repaint(Painter, List, in Options);

        public byte[] Png() => DisplayListRasterizer.Render(List.Current, W, H, new RasterOptions()).ToPng();

        // The same page painted from nothing by another painter, as a window that was just opened would show it.
        public byte[] FreshPng()
        {
            var list = new DisplayList();
            Page.Page.Paint(list);
            return DisplayListRasterizer.Render(list, W, H, new RasterOptions()).ToPng();
        }
    }

    private static string Rows(int rows)
    {
        var sb = new StringBuilder("<!DOCTYPE html><body style='margin:0'><input id=in value=hello style='width:200px'><div style='height:300px;overflow:auto'>");
        for (int i = 0; i < rows; i++)
        {
            sb.Append("<div style='height:20px'>Row ").Append(i).Append("</div>");
        }

        return sb.Append("</div></body>").ToString();
    }

    [Fact]
    public void ABlinkRewritesTheCaretAndNothingElse()
    {
        var s = new Surface(Rows(400));
        Node input = Ix.Id(s.Page, "in");
        s.Page.Focus(input);
        s.Page.SetSelection(input, 5, 5);
        s.Page.Advance(0);
        s.Paint();
        int items = s.List.Current.Count;
        Assert.True(s.Page.IsCaretVisible);
        byte[] on = s.Png();
        Assert.Equal(s.FreshPng(), on);

        int before = s.Painter.CaretPatches;
        s.Page.Advance(s.Page.NextCaretBlinkTime(0));
        Assert.False(s.Page.IsCaretVisible);
        s.List.ClearDamage();
        s.Paint();
        Assert.Equal(before + 1, s.Painter.CaretPatches);
        Assert.Equal(items, s.List.Current.Count);
        Assert.Equal(s.FreshPng(), s.Png());
        Assert.NotEqual(on, s.Png());

        // The damage is the caret's own rectangle, not the page.
        Assert.False(s.List.Damage.IsEmpty);
        RectF d = s.List.Damage.Bounds;
        Assert.True(d.Width < 4 && d.Height < 40, $"damage {d}");

        // On again, and the result is what a full paint gives.
        s.Page.Advance(s.Page.NextCaretBlinkTime(600));
        s.Paint();
        Assert.Equal(before + 2, s.Painter.CaretPatches);
        Assert.Equal(on, s.Png());
    }

    [Fact]
    public void ABlinkAfterAnyOtherChangePaintsInFull()
    {
        var s = new Surface(Rows(50));
        Node input = Ix.Id(s.Page, "in");
        s.Page.Focus(input);
        s.Page.SetSelection(input, 5, 5);
        s.Page.Advance(0);
        s.Paint();
        int patches = s.Painter.CaretPatches;

        // Typing moves the caret and changes the text: a full paint, and the picture is the fresh one.
        s.Page.InsertText("x", 10);
        s.Paint();
        Assert.Equal(patches, s.Painter.CaretPatches);
        Assert.Equal(s.FreshPng(), s.Png());

        // Selecting text now is a rewrite of the highlight and caret items, with the picture a full paint gives.
        s.Page.SetSelection(input, 1, 3);
        s.Paint();
        Assert.Equal(patches + 1, s.Painter.CaretPatches);
        Assert.Equal(s.FreshPng(), s.Png());
    }

    private static string Lines(int n)
    {
        var sb = new StringBuilder("<!DOCTYPE html><body style='margin:0'><textarea id=ta style='width:500px;height:300px;font:13px monospace'>");
        for (int i = 0; i < n; i++)
        {
            sb.Append("Line ").Append(i).Append(": the quick brown fox jumps over the lazy dog\n");
        }

        return sb.Append("</textarea></body>").ToString();
    }

    [Fact]
    public void ACaretMoveOrSelectionChangeRewritesTheirItemsOnly()
    {
        var s = new Surface(Lines(3000));
        Node ta = Ix.Id(s.Page, "ta");
        s.Page.Focus(ta);
        s.Page.SetSelection(ta, 100, 100);
        s.Page.Advance(0);
        s.Paint();
        int items = s.List.Current.Count;
        int patches = s.Painter.CaretPatches;

        void Step(Action act, bool patched, string what)
        {
            // A selection over more lines than the block has slots is painted again as a unit and has more items; a caret move after it rewrites them in place.
            items = s.List.Current.Count;
            act();
            s.List.ClearDamage();
            s.Paint();
            Assert.Equal(patches + (patched ? 1 : 0), s.Painter.CaretPatches);
            patches = s.Painter.CaretPatches;
            Assert.True(s.FreshPng().SequenceEqual(s.Png()), what + ": differs from a full paint");
            if (patched)
            {
                Assert.Equal(items, s.List.Current.Count);
            }
        }

        // The caret moves along a line and down a line: only its old and new rectangles are damaged.
        Step(() => s.Page.SetSelection(ta, 110, 110), true, "caret right");
        Assert.False(s.List.Damage.IsEmpty);
        for (int i = 0; i < s.List.Damage.Count; i++)
        {
            Assert.True(s.List.Damage[i].Width < 4 && s.List.Damage[i].Height < 30, $"damage {s.List.Damage[i]}");
        }
        Step(() => s.Page.SetSelection(ta, 170, 170), true, "caret down");
        // Several lines are selected, then fewer, then none.
        Step(() => s.Page.SetSelection(ta, 170, 400), true, "select 6 lines");
        Step(() => s.Page.SetSelection(ta, 175, 190), true, "select within a line");
        Step(() => s.Page.SetSelection(ta, 190, 190), true, "collapse");
        // Selecting a thousand lines needs more items than the block has (256 lines): the control is painted again as a unit, which still matches.
        Step(() => s.Page.SetSelection(ta, 0, 50_000), false, "select 1000 lines");
        // Back to a caret: the unit has another shape than the one a caret is rewritten in, so this one is painted again too, and the next ones are in place.
        Step(() => s.Page.SetSelection(ta, 200, 200), false, "collapse after a big selection");
        Step(() => s.Page.SetSelection(ta, 210, 210), true, "caret after a full paint");
    }

    [Fact]
    public void AnEmptyFieldBlinksAndASelectionInASingleLineFieldRewritesInPlace()
    {
        var s = new Surface("<!DOCTYPE html><body><input id=e style='width:200px'><input id=f value='some text in a field' style='width:200px'>");
        Node e = Ix.Id(s.Page, "e");
        s.Page.Focus(e);
        s.Page.Advance(0);
        s.Paint();
        int patches = s.Painter.CaretPatches;
        s.Page.Advance(s.Page.NextCaretBlinkTime(0));
        s.Paint();
        Assert.Equal(patches + 1, s.Painter.CaretPatches);
        Assert.Equal(s.FreshPng(), s.Png());

        Node f = Ix.Id(s.Page, "f");
        s.Page.Focus(f);
        s.Page.SetSelection(f, 2, 2);
        s.Page.Advance(1000);
        s.Paint();
        patches = s.Painter.CaretPatches;
        s.Page.SetSelection(f, 2, 9);
        s.Paint();
        Assert.Equal(patches + 1, s.Painter.CaretPatches);
        Assert.Equal(s.FreshPng(), s.Png());
        s.Page.SetSelection(f, 5, 5);
        s.Paint();
        Assert.Equal(patches + 2, s.Painter.CaretPatches);
        Assert.Equal(s.FreshPng(), s.Png());
    }

    [Fact]
    public void AnswersThatChangeNothingDoNotAskForAPaint()
    {
        var sb = new StringBuilder("<!DOCTYPE html><body><textarea id=ta style='width:300px;height:200px'>");
        for (int i = 0; i < 300; i++)
        {
            sb.Append("line ").Append(i).Append(" is fine\n");
        }

        var s = new Surface(sb.Append("</textarea>").ToString());
        var host = new CollectingHost();
        s.Page.SpellingHost = host;
        Node ta = Ix.Id(s.Page, "ta");
        s.Page.Focus(ta);
        Assert.True(host.Held.Count >= 300);
        int builds = s.Page.SpellViewBuilds;
        int changed = 0;
        foreach (SpellCheckRequest r in host.Held.ToArray())
        {
            if (s.Page.CompleteSpellCheck(r, []) != InputOutcome.None)
            {
                changed++;
            }
        }

        Assert.Equal(0, changed);
        Assert.Equal(builds, s.Page.SpellViewBuilds);
    }

    [Fact]
    public void ManyMarksBuildTheViewOnceNotOncePerAnswer()
    {
        var sb = new StringBuilder("<!DOCTYPE html><body><textarea id=ta style='width:300px;height:200px'>");
        for (int i = 0; i < 300; i++)
        {
            sb.Append("line ").Append(i).Append(" xyzzy\n");
        }

        var s = new Surface(sb.Append("</textarea>").ToString());
        var host = new CollectingHost();
        s.Page.SpellingHost = host;
        Node ta = Ix.Id(s.Page, "ta");
        s.Page.Focus(ta);
        int builds = s.Page.SpellViewBuilds;
        foreach (SpellCheckRequest r in host.Held.ToArray())
        {
            int at = r.Text.IndexOf("xyzzy", StringComparison.Ordinal);
            Assert.Equal(InputOutcome.EditChanged, s.Page.CompleteSpellCheck(r, [new SpellRange(at, 5)]));
        }

        // Reading the page, or painting it, builds the view the answers made, once.
        s.Paint();
        Assert.True(s.Page.SpellViewBuilds - builds <= 2, $"{s.Page.SpellViewBuilds - builds} builds");
        Assert.NotNull(s.Page.Page.Form.Spelling);
        Assert.True(s.Page.Page.Form.Spelling!.Count >= 300);
    }

    [Fact]
    public void TrimmingEmptiesTheShapedRunCache()
    {
        var fonts = FontProviders.CreateDefault();
        var page = InteractivePage.Create(Rows(1000), new HtmlPageOptions(fonts) { ViewportWidth = W, ViewportHeight = H });
        page.Resize(W - 1, H);
        page.Resize(W, H);
        var shaper = ((OneRender.Text.TextFontProvider)fonts).Shaper;
        Assert.True(shaper.CachedRuns >= 900, $"{shaper.CachedRuns} runs cached");
        page.TrimMemory();
        Assert.Equal(0, shaper.CachedRuns);
        page.Resize(W - 1, H);
        Assert.True(shaper.CachedRuns >= 900);
    }

    // A full blocking collection that also lets finalizers run, so a reading counts only what is still reachable.
    private static long Settled()
    {
        for (int i = 0; i < 3; i++)
        {
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);
            GC.WaitForPendingFinalizers();
        }

        return GC.GetTotalMemory(true);
    }

    [Fact]
    public void TrimmingFreesWhatTheNextUpdateReusesAndChangesNothingShown()
    {
        var s = new Surface(Rows(3000));
        // Two layouts, so the spare tree and the records of a reusing layout exist, and a second paint, so the second list does too.
        s.Page.Resize(W - 1, H);
        s.Paint();
        s.Page.Resize(W, H);
        s.Paint();
        byte[] before = s.Png();
        long held = Settled();

        s.Page.TrimMemory();
        s.List.TrimMemory();
        long freed = held - Settled();

        // Several hundred bytes per row: the second fragment tree, the layout records and the second display list.
        Assert.True(freed > 3000L * 2000, $"freed {freed} bytes");
        Assert.Equal(before, s.Png());

        // The next layout and paint are full ones and give what a fresh page gives; the one after reuses again.
        s.Page.Resize(W - 1, H);
        s.Paint();
        Assert.Equal(s.FreshPng(), s.Png());
        s.Page.Resize(W, H);
        s.Paint();
        Assert.Equal(before, s.Png());
        Assert.Equal(s.FreshPng(), s.Png());
    }

    [Fact]
    public void APageThatStaysUnchangedFreesItsSpareMemoryOnItsOwnWhenAsked()
    {
        var s = new Surface(Rows(3000), new InteractionOptions { IdleTrimMs = 2000 });
        s.Page.Resize(W - 1, H);
        s.Paint();
        s.Page.Resize(W, H);
        s.Paint();
        byte[] before = s.Png();

        // The first look notes the layout; the trim is due IdleTrimMs later, and nothing is freed before then.
        s.Page.Advance(1000);
        Assert.Equal(3000, s.Page.NextIdleTrimTime(1000));
        long held = Settled();
        s.Page.Advance(2900);

        // Still due, so still held. The heap can't tell: it is the whole process's, and other parts free memory of their own.
        Assert.Equal(3000, s.Page.NextIdleTrimTime(2900));
        s.Page.Advance(3000);
        long freed = held - Settled();
        Assert.True(freed > 3000L * 2000, $"freed {freed} bytes");
        Assert.Equal(double.PositiveInfinity, s.Page.NextIdleTrimTime(3000));
        Assert.Equal(before, s.Png());

        // Queries rebuild the hit-test index by themselves and the next paint is a full one that matches a fresh page.
        Assert.Equal("in", s.Page.ElementFromPoint(10, 10).GetAttribute("id"));
        s.Page.Resize(W - 1, H);
        s.Page.Advance(3100);
        s.Paint();
        Assert.Equal(s.FreshPng(), s.Png());
        Assert.Equal(5100, s.Page.NextIdleTrimTime(3100));
    }

    [Fact]
    public void AnIdleTrimIsOffUnlessAsked()
    {
        var s = new Surface(Rows(100));
        s.Page.Advance(0);
        Assert.Equal(double.PositiveInfinity, s.Page.NextIdleTrimTime(0));
    }

    private sealed class CollectingHost : ISpellingHost
    {
        public readonly List<SpellCheckRequest> Held = [];

        public bool RequestCheck(SpellCheckRequest request)
        {
            Held.Add(request);
            return true;
        }
    }
}
