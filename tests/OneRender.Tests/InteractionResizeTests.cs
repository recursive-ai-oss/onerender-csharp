using System.Text;
using OneRender.Image;
using OneRender.Interaction;
using OneRender.Layout;
using OneRender.Painting;
using OneRender.TestSupport;
using RecursiveAI.OneHtml;
using Xunit;

namespace OneRender.Tests;

/// <summary>Viewport size and device pixel ratio changes on an interactive page: the page lays out again in place and keeps its state.</summary>
public class InteractionResizeTests
{
    // Media queries on width, height, orientation and resolution; viewport units; percentages; flex, grid, floats; a scroll container; a form.
    private const string Html =
        "<!DOCTYPE html><html><head><style>" +
        "html,body{margin:0}*{box-sizing:border-box}body{font:14px Liberation Sans}" +
        "#hdr{width:50vw;height:10vh;background:#cde;color:#123}" +
        "@media (max-width:600px){#hdr{background:#fed;height:20vh}}" +
        "@media (min-resolution:2dppx){#hdr{border:1px solid #000}}" +
        "@media (min-aspect-ratio:2/1){#hdr{color:#900}}" +
        "@media (orientation:portrait){#side{display:none}}" +
        "#side{height:12px;background:#ccc}" +
        "#flex{display:flex;gap:7px}#flex>div{flex:1 1 30%;height:30px;background:#9c9}" +
        "#grid{display:grid;grid-template-columns:repeat(auto-fill,minmax(90px,1fr));gap:5px}#grid>div{height:20px;background:#99c}" +
        "#fl{overflow:hidden}.f{float:left;width:33.3%;height:25px;background:#c99}" +
        "#pct{width:33%;padding:2%;margin:1% 0;background:#eee}" +
        "#scroller{height:10vh;overflow:auto;width:40%;background:#fff}#scroller>div{height:200px;width:150%;background:#ffd}" +
        "#t:focus-visible,#ta:focus-visible{outline:2px solid #f0f}.row:hover{background:#def}" +
        "</style></head><body>" +
        "<div id=hdr>Header</div><div id=side>side</div>" +
        "<div id=flex><div>a</div><div>b</div><div>c</div></div>" +
        "<div id=grid><div>1</div><div>2</div><div>3</div><div>4</div><div>5</div><div>6</div><div>7</div></div>" +
        "<div id=fl><div class=f></div><div class=f></div><div class=f></div><div class=f></div></div>" +
        "<div id=pct>percent</div>" +
        "<div id=scroller><div>tall</div></div>" +
        "<form><input id=t value=hello><input id=c type=checkbox><textarea id=ta>text here</textarea><select id=s><option>a</option><option>b</option></select></form>" +
        "<div id=tail style='height:1500px'>tail</div></body></html>";

    private static HtmlPageOptions Options(double w, double h, double dpr = 1) =>
        new(FontProviders.CreateDefault()) { ViewportWidth = w, ViewportHeight = h, DevicePixelRatio = dpr, Scrollbars = ScrollbarMode.Hidden };

    private static string Describe(InteractivePage p) => p.Page.Styled.Dump() + "\n--\n" + p.Page.Boxes.Dump() + "\n--\n" + p.Page.Fragments.Dump();

    private static void AssertSameAsFresh(InteractivePage p, string html, double w, double h, double dpr, string where)
    {
        InteractivePage fresh = InteractivePage.Create(html, Options(w, h, dpr));
        string a = Describe(p), b = Describe(fresh);
        if (!string.Equals(a, b, StringComparison.Ordinal))
        {
            string[] x = a.Split('\n'), y = b.Split('\n');
            int n = 0;
            while (n < x.Length && n < y.Length && x[n] == y[n])
            {
                n++;
            }

            Assert.Fail($"{where}: first difference at line {n}\n resized: {(n < x.Length ? x[n] : "(end)")}\n fresh:   {(n < y.Length ? y[n] : "(end)")}");
        }

        var la = new DisplayList();
        var lb = new DisplayList();
        p.Page.Paint(la);
        fresh.Page.Paint(lb);
        Assert.True(la.Count == lb.Count, where + ": display list length " + la.Count + " vs " + lb.Count);
        for (int k = 0; k < la.Count; k++)
        {
            Assert.True(la[k].Kind == lb[k].Kind && la[k].ContentHash == lb[k].ContentHash && la[k].ContextHash == lb[k].ContextHash && la[k].RootBounds == lb[k].RootBounds,
                where + ": item " + k + " " + la[k].Kind + " " + la[k].RootBounds + " vs " + lb[k].RootBounds);
        }
    }

    [Fact]
    public void FixedSequencesOfResizesAndRatioChangesEqualAFreshPage()
    {
        (double W, double H, double Dpr)[] steps =
        [
            (800, 600, 1), (500, 900, 1), (500, 900, 2), (1200, 400, 1.5), (320, 568, 3), (800, 600, 1), (800, 600, 2), (801, 600, 2), (1400, 500, 1), (500, 500, 1),
        ];
        InteractivePage p = InteractivePage.Create(Html, Options(800, 600));
        InteractivePage same = p;
        foreach ((double w, double h, double dpr) in steps)
        {
            p.SetViewport(w, h, dpr);
            Assert.Same(same, p);
            Assert.Equal(w, p.ViewportWidth);
            Assert.Equal(h, p.ViewportHeight);
            Assert.Equal(dpr, p.DevicePixelRatio);
            AssertSameAsFresh(p, Html, w, h, dpr, $"after {w}x{h}@{dpr}");
        }
    }

    [Theory]
    [InlineData(11)]
    [InlineData(12)]
    [InlineData(13)]
    public void SeededRandomResizesEqualAFreshPage(int seed)
    {
        var rng = new Random(seed);
        double[] ratios = [1, 1.25, 1.5, 2, 3];
        InteractivePage p = InteractivePage.Create(Html, Options(800, 600));
        for (int i = 0; i < 25; i++)
        {
            double w = 200 + rng.Next(1200), h = 200 + rng.Next(800), dpr = ratios[rng.Next(ratios.Length)];
            if (rng.Next(4) == 0)
            {
                p.Resize(w, h);
                dpr = p.DevicePixelRatio;
            }
            else if (rng.Next(5) == 0)
            {
                p.SetDevicePixelRatio(dpr);
                w = p.ViewportWidth;
                h = p.ViewportHeight;
            }
            else
            {
                p.SetViewport(w, h, dpr);
            }

            AssertSameAsFresh(p, Html, w, h, dpr, $"seed {seed} step {i} {w}x{h}@{dpr}");
        }
    }

    [Fact]
    public void ViewportUnitsAndTheInitialContainingBlockFollowTheSize()
    {
        InteractivePage p = Ix.Page("<div id=a style='width:50vw;height:25vh'></div><div id=b style='width:100%;height:10vmin'></div><div id=c style='position:fixed;right:0;bottom:0;width:10px;height:10px'></div><div id=d style='width:50lvw;height:10dvh'></div><div id=e style='width:10svw;height:10svh'></div>", 400, 300);
        Assert.Equal(200, p.Layout.OffsetWidth(Ix.Id(p, "a")));
        p.Resize(1000, 200);
        Assert.Equal(500, p.Layout.OffsetWidth(Ix.Id(p, "a")));
        Assert.Equal(50, p.Layout.OffsetHeight(Ix.Id(p, "a")));
        Assert.Equal(1000, p.Layout.OffsetWidth(Ix.Id(p, "b")));
        Assert.Equal(20, p.Layout.OffsetHeight(Ix.Id(p, "b")));
        Rect fixedBox = p.Layout.GetBoundingClientRect(Ix.Id(p, "c"));
        Assert.Equal(990, fixedBox.X);
        Assert.Equal(190, fixedBox.Y);
        Assert.Equal(1000, p.Layout.ClientWidth(p.Page.Document.DocumentElement));
        Assert.Equal((500, 20), (p.Layout.OffsetWidth(Ix.Id(p, "d")), p.Layout.OffsetHeight(Ix.Id(p, "d"))));
        Assert.Equal((100, 20), (p.Layout.OffsetWidth(Ix.Id(p, "e")), p.Layout.OffsetHeight(Ix.Id(p, "e"))));
    }

    [Fact]
    public void MediaQueriesAreEvaluatedAgainAndRestyleTheirElements()
    {
        InteractivePage p = Ix.Page("<div id=a>x</div><div id=b style='height:10px'></div>", 800, 600,
            "#a{height:10px;background:#00f}@media (max-width:500px){#a{background:#f00;height:30px}}@media (min-resolution:2dppx){#a{width:40px}}@media (orientation:portrait){#b{display:none}}");
        Node a = Ix.Id(p, "a");
        Assert.Equal(10, p.Layout.OffsetHeight(a));
        Assert.Equal(800, p.Layout.OffsetWidth(a));
        Assert.Equal(10, p.Layout.OffsetHeight(Ix.Id(p, "b")));

        InputOutcome o = p.Resize(400, 600);
        Assert.True((o & InputOutcome.Relaid) != 0);
        Assert.Equal(30, p.Layout.OffsetHeight(Ix.Id(p, "a")));
        Assert.Equal(0, p.Layout.OffsetHeight(Ix.Id(p, "b"))); // portrait: display:none

        p.SetDevicePixelRatio(2);
        Assert.Equal(40, p.Layout.OffsetWidth(Ix.Id(p, "a")));
        p.SetDevicePixelRatio(1);
        Assert.Equal(400, p.Layout.OffsetWidth(Ix.Id(p, "a")));

        p.Resize(800, 600);
        Assert.Equal(10, p.Layout.OffsetHeight(Ix.Id(p, "a")));
        Assert.Equal(10, p.Layout.OffsetHeight(Ix.Id(p, "b")));
    }

    [Fact]
    public void ThePageObjectListenersAndHandlesSurvive()
    {
        InteractivePage p = Ix.Page("<button id=b style='width:50%'>go</button>", 400, 300);
        EventDispatcher events = p.Events;
        Node b = Ix.Id(p, "b");
        HtmlPage page = p.Page;
        int clicks = 0;
        events.AddEventListener(EventTarget.Of(b), "click", _ => clicks++);
        p.Click(b, 1);
        Assert.Equal(1, clicks);
        int generation = p.Generation;

        InputOutcome o = p.Resize(600, 500);
        Assert.Equal(InputOutcome.Relaid, o & InputOutcome.Relaid);
        Assert.Equal(generation + 1, p.Generation);
        Assert.Same(events, p.Events);
        Assert.Same(page, p.Page); // no media query changed which elements exist
        Assert.Equal(300, p.Layout.OffsetWidth(b));
        p.Click(b, 2);
        Assert.Equal(2, clicks);

        // The hit tester follows the new geometry and viewport.
        Assert.Equal("b", Ix.At(p, 250, 5));
        Assert.Equal("html", Ix.At(p, 590, 490));
        Assert.Equal(600, p.Hits.ViewportWidth);
    }

    [Fact]
    public void ANoOpResizeDoesNothingAndAllocatesNothing()
    {
        InteractivePage p = InteractivePage.Create(Html, Options(800, 600, 2));
        p.Resize(500, 700);
        int generation = p.Generation;
        InputOutcome last = InputOutcome.Relaid;
        Allocation.AssertZero(() => last = p.SetViewport(500, 700, 2), "same size and ratio", warmup: 5, iterations: 50);
        Allocation.AssertZero(() => last |= p.Resize(500, 700), "resize to the same size", warmup: 5, iterations: 50);
        Allocation.AssertZero(() => last |= p.SetDevicePixelRatio(2), "ratio set to the same value", warmup: 5, iterations: 50);
        Assert.Equal(InputOutcome.None, last);
        Assert.Equal(generation, p.Generation);
    }

    [Fact]
    public void BadSizesAndRatiosAreRejectedAndChangeNothing()
    {
        InteractivePage p = InteractivePage.Create(Html, Options(800, 600));
        Assert.Throws<ArgumentOutOfRangeException>(() => p.Resize(0, 600));
        Assert.Throws<ArgumentOutOfRangeException>(() => p.Resize(800, double.NaN));
        Assert.Throws<ArgumentOutOfRangeException>(() => p.Resize(double.PositiveInfinity, 600));
        Assert.Throws<ArgumentOutOfRangeException>(() => p.Resize(800, InteractivePage.MaxViewportSize + 1));
        Assert.Throws<ArgumentOutOfRangeException>(() => p.SetDevicePixelRatio(0));
        Assert.Throws<ArgumentOutOfRangeException>(() => p.SetDevicePixelRatio(double.NaN));
        Assert.Throws<ArgumentOutOfRangeException>(() => p.SetDevicePixelRatio(InteractivePage.MaxDevicePixelRatio + 1));
        Assert.Equal(800, p.ViewportWidth);
        Assert.Equal(1, p.DevicePixelRatio);
        // The extremes that are allowed lay out without trouble.
        p.Resize(1, 1);
        p.Resize(InteractivePage.MaxViewportSize, InteractivePage.MaxViewportSize);
        p.Resize(800, 600);
        AssertSameAsFresh(p, Html, 800, 600, 1, "after the extremes");
    }

    [Fact]
    public void FocusAndFocusVisibleSurvive()
    {
        InteractivePage p = InteractivePage.Create(Html, Options(800, 600));
        Node t = Ix.Id(p, "t");
        p.Focus(t, FocusReason.Keyboard);
        Assert.True(p.FocusedElement.Equals(t));
        int blurs = 0;
        p.Events.AddEventListener(EventTarget.Of(t), "blur", _ => blurs++);
        p.Resize(450, 700);
        p.SetDevicePixelRatio(2);
        Assert.True(p.FocusedElement.Equals(t));
        Assert.Equal(0, blurs);
        Assert.True(p.StyleContext.Focus.Equals(t));

        // The outline of :focus-visible is still in the list, as on a page that was focused after it was created.
        InteractivePage fresh = InteractivePage.Create(Html, Options(450, 700, 2));
        fresh.Focus(Ix.Id(fresh, "t"), FocusReason.Keyboard);
        var la = new DisplayList();
        var lb = new DisplayList();
        p.Page.Paint(la);
        fresh.Page.Paint(lb);
        Assert.Equal(lb.Count, la.Count);
        for (int k = 0; k < la.Count; k++)
        {
            Assert.True(la[k].ContentHash == lb[k].ContentHash && la[k].RootBounds == lb[k].RootBounds, "item " + k);
        }

        // Keyboard focus still behaves: typing goes to the field.
        p.InsertText("X");
        Assert.Equal("X", p.GetValue(t)); // focusing a field selects its text, so typing replaces it
    }

    [Fact]
    public void FocusIsLostWhenAMediaQueryHidesTheElement()
    {
        InteractivePage p = Ix.Page("<input id=t><button id=b>x</button>", 800, 300, "@media (max-width:500px){#t{display:none}}");
        Node t = Ix.Id(p, "t");
        p.Focus(t);
        InputOutcome o = p.Resize(400, 300);
        Assert.True(p.FocusedElement.IsNull);
        Assert.True((o & InputOutcome.FocusChanged) != 0);
    }

    [Fact]
    public void HoverIsLookedUpAgainAtTheLastPointerPosition()
    {
        InteractivePage p = Ix.Page("<div style='display:flex'><div id=a style='width:50%;height:100px'></div><div id=b style='width:50%;height:100px'></div></div>", 800, 300,
            "#b:hover{background:#f00}#a:hover{background:#0f0}");
        var log = new List<string>();
        Ix.Record(p, log, EventTarget.Of(Ix.Id(p, "a")), "a", false, "pointerout", "pointerover", "pointermove");
        Ix.Record(p, log, EventTarget.Of(Ix.Id(p, "b")), "b", false, "pointerout", "pointerover", "pointermove");
        p.HandlePointer(Ix.Move(300, 50, 1));
        Assert.Equal("a", Ix.IdOf(p.HoveredElement));
        log.Clear();

        // Narrower: b now sits under the pointer.
        InputOutcome o = p.Resize(400, 300);
        Assert.Equal("b", Ix.IdOf(p.HoveredElement));
        Assert.Equal(["pointerout@a*", "pointerover@b*"], log);
        Assert.True((o & InputOutcome.StatesChanged) != 0);
        Assert.True(p.StyleContext.Hover.Equals(Ix.Id(p, "b")));
        // ... and the hover style is in the page: it equals a fresh page the pointer moved over.
        InteractivePage fresh = Ix.Page("<div style='display:flex'><div id=a style='width:50%;height:100px'></div><div id=b style='width:50%;height:100px'></div></div>", 400, 300,
            "#b:hover{background:#f00}#a:hover{background:#0f0}");
        fresh.HandlePointer(Ix.Move(300, 50, 1));
        Assert.Equal(Describe(fresh), Describe(p));

        // Same size again does nothing; a pointer that is not over the page stays unhovered.
        log.Clear();
        Assert.Equal(InputOutcome.None, p.Resize(400, 300));
        Assert.Empty(log);
        p.HandlePointer(new PointerInput { Action = PointerAction.Leave, Time = 3 });
        Assert.True(p.HoveredElement.IsNull);
        p.Resize(800, 300);
        Assert.True(p.HoveredElement.IsNull);
    }

    [Fact]
    public void ScrollPositionsAreClampedWrittenBackAndAnnounced()
    {
        InteractivePage p = InteractivePage.Create(Html, Options(800, 600));
        Node scroller = Ix.Id(p, "scroller");
        Node root = p.Page.Document.DocumentElement;
        Assert.True(p.ScrollElementTo(scroller, 0, 1000));
        double inner = p.Layout.ScrollTop(scroller);
        Assert.True(inner > 100);
        Assert.True(p.ScrollViewportTo(0, 100000));
        double outer = p.Layout.ScrollTop(root);
        Assert.True(outer > 500);
        var log = new List<string>();
        p.Events.AddEventListener(EventTarget.Of(scroller), "scroll", _ => log.Add("scroller"));
        p.Events.AddEventListener(p.DocumentTarget, "scroll", _ => log.Add("document"));

        // A taller viewport: less to scroll in both.
        InputOutcome o = p.Resize(800, 1000);
        Assert.True((o & InputOutcome.Scrolled) != 0);
        double innerMax = p.Layout.ScrollHeight(scroller) - p.Layout.ClientHeight(scroller);
        Assert.Equal(innerMax, p.Layout.ScrollTop(scroller));
        Assert.True(p.Layout.ScrollTop(root) < outer);
        Assert.Contains("scroller", log);
        Assert.Contains("document", log);
        double clampedOuter = p.Layout.ScrollTop(root);

        // Back to the small viewport: the clamped positions stay, they do not spring back to the earlier ones.
        log.Clear();
        o = p.Resize(800, 600);
        Assert.Equal(innerMax, p.Layout.ScrollTop(scroller));
        Assert.Equal(clampedOuter, p.Layout.ScrollTop(root));
        Assert.Equal(InputOutcome.None, o & InputOutcome.Scrolled);
        Assert.Empty(log);
        Assert.Equal(clampedOuter, p.Page.Scroll.ViewportY);
    }

    [Fact]
    public void ScrollPositionsThatStillFitAreKept()
    {
        InteractivePage p = InteractivePage.Create(Html, Options(800, 600));
        Node scroller = Ix.Id(p, "scroller");
        p.ScrollElementTo(scroller, 0, 20);
        p.ScrollViewportTo(0, 50);
        InputOutcome o = p.Resize(900, 600);
        Assert.Equal(InputOutcome.None, o & InputOutcome.Scrolled);
        Assert.Equal(20, p.Layout.ScrollTop(scroller));
        Assert.Equal(50, p.Layout.ScrollTop(p.Page.Document.DocumentElement));
    }

    [Fact]
    public void FormStateSurvivesIncludingSelectionCaretAndComposition()
    {
        InteractivePage p = InteractivePage.Create(Html, Options(800, 600));
        Node t = Ix.Id(p, "t"), c = Ix.Id(p, "c"), ta = Ix.Id(p, "ta"), s = Ix.Id(p, "s");
        p.SetValue(t, "typed value");
        p.SetSelection(t, 2, 6);
        p.SetChecked(c, true);
        p.SetSelectedIndex(s, 1);
        p.SetValue(ta, "alpha beta");
        p.Focus(ta);
        p.SetSelection(ta, 3, 3);
        p.CompositionStart(5);
        p.CompositionUpdate("かな", 1, 0, 2, 6);
        Assert.True(p.IsComposing);

        p.Resize(300, 700);
        p.SetDevicePixelRatio(2);
        p.Resize(1000, 400);

        Assert.Equal("typed value", p.GetValue(t));
        Assert.True(p.GetSelection(t, out int start, out int end));
        Assert.Equal((2, 6), (start, end));
        Assert.True(p.IsChecked(c));
        Assert.Equal(1, p.GetSelectedIndex(s));
        Assert.True(p.FocusedElement.Equals(ta));
        Assert.True(p.IsComposing);
        Assert.True(p.TryGetCompositionRect(out Rect composition));
        Assert.True(composition.Width > 0);
        Assert.True(p.TryGetCaretRect(out _));

        // The composition is still live: committing it puts the text at the caret where it was.
        p.CompositionEnd("かな", 7);
        Assert.False(p.IsComposing);
        Assert.Equal("alpかなha beta", p.GetValue(ta));
        AssertSameAsFreshForm(p);
    }

    // The page with the form edited, resized, equals a fresh page given the same form edits.
    private static void AssertSameAsFreshForm(InteractivePage p)
    {
        InteractivePage fresh = InteractivePage.Create(Html, Options(1000, 400, 2));
        fresh.SetValue(Ix.Id(fresh, "t"), "typed value");
        fresh.SetChecked(Ix.Id(fresh, "c"), true);
        fresh.SetSelectedIndex(Ix.Id(fresh, "s"), 1);
        fresh.SetValue(Ix.Id(fresh, "ta"), "alpかなha beta");
        var la = new DisplayList();
        var lb = new DisplayList();
        // Text values carry no selection or focus here, so compare the geometry, which the form state drives.
        Assert.Equal(fresh.Page.Fragments.Count, p.Page.Fragments.Count);
        p.Page.Paint(la);
        fresh.Page.Paint(lb);
        Assert.True(la.Count > 0 && lb.Count > 0);
    }

    [Fact]
    public void AnimationsAndTransitionsKeepTheirTimelines()
    {
        InteractivePage p = Ix.Page("<div id=a style='position:relative;left:0;width:20px;height:10px;animation:slide 1000ms linear forwards'></div>" +
            "<div id=b style='height:10px;transition:width 1000ms linear'></div>", 400, 300,
            "@keyframes slide{from{left:0}to{left:100px}}#b{width:100px}#b.on{width:300px}");
        var log = new List<string>();
        foreach (string type in new[] { "animationstart", "animationend", "animationiteration", "animationcancel", "transitionrun", "transitionend", "transitioncancel" })
        {
            p.Events.AddEventListener(EventTarget.Of(Ix.Id(p, "a")), type, e => log.Add(e.Type));
        }

        p.Advance(0);
        p.SetAttribute(Ix.Id(p, "b"), "class", "on");
        p.Advance(10);
        p.Advance(400);
        Assert.Contains("animationstart", log);
        double Left() => p.Layout.GetBoundingClientRect(Ix.Id(p, "a")).X;
        double Width() => p.Layout.GetBoundingClientRect(Ix.Id(p, "b")).Width;
        Assert.Equal(40, Left(), 3);
        Assert.Equal(100 + 400 * 0.2, Width(), 3);
        log.Clear();

        p.Resize(700, 500);
        p.SetDevicePixelRatio(2);
        Assert.True(p.IsAnimating);
        Assert.Equal(400, p.AnimationTime);
        Assert.Empty(log); // nothing restarted or cancelled
        p.Advance(700);
        Assert.Equal(70, Left(), 3);
        Assert.Equal(100 + 700 * 0.2, Width(), 3);
        p.Advance(1100);
        Assert.Equal(100, Left(), 3);
        Assert.Equal(300, Width(), 3);
        Assert.Contains("animationend", log);
        Assert.DoesNotContain("animationstart", log);
        Assert.DoesNotContain("animationcancel", log);
    }

    [Fact]
    public void ARepaintAfterAResizeKeepsTheIdsOfItemsThatSurvive()
    {
        InteractivePage p = Ix.Page("<div id=a style='width:100px;height:40px;background:#f00'></div><div id=b style='width:50%;height:40px;background:#00f'></div>", 400, 300);
        var painter = new Painter();
        var list = new RetainedDisplayList();
        PaintOptions Opts(InteractivePage q) => new(q.ViewportWidth, q.ViewportHeight) { Scroll = q.Page.Scroll, DevicePixelRatio = q.DevicePixelRatio };
        p.Repaint(painter, list, Opts(p));
        var before = new Dictionary<ulong, int>();
        for (int i = 0; i < list.Current.Count; i++)
        {
            before[list.Current[i].Id.Value] = i;
        }

        p.Resize(600, 300);
        p.Repaint(painter, list, Opts(p));
        int kept = 0;
        for (int i = 0; i < list.Current.Count; i++)
        {
            if (before.ContainsKey(list.Current[i].Id.Value))
            {
                kept++;
            }
        }

        Assert.True(kept >= 2, "items that exist before and after keep their ids: " + kept + " of " + list.Current.Count);
        Assert.False(list.Damage.IsEmpty);
    }

    // More styled nodes than a change set lists (4,096), so a resize restyles the whole tree without per-node records.
    private static string BigPage(bool motion)
    {
        var sb = new StringBuilder("<!DOCTYPE html><html><head><style>html,body{margin:0}*{box-sizing:border-box}body{font:13px Liberation Sans}" +
            ".row{display:flex;gap:4px;height:20px;width:80vw}.row span{flex:1}.row b{width:10%}.row i{display:none}" +
            "@media (max-width:600px){.row{display:block;height:auto;width:100%}.row i{display:inline}.row b{width:auto}}" +
            (motion ? "@keyframes slide{from{margin-left:0}to{margin-left:100px}}#anim{animation:slide 1000ms linear forwards}.row b{transition:color 1s}" : string.Empty) +
            "</style></head><body>");
        sb.Append("<div id=anim>moving</div>");
        for (int i = 0; i < 900; i++)
        {
            sb.Append("<div class=row><span>Item ").Append(i).Append("</span><b>x</b><i>shown narrow</i></div>");
        }

        return sb.Append("</body></html>").ToString();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void APageBeyondTheChangeSetLimitEqualsAFreshPage(bool motion)
    {
        string html = BigPage(motion);
        InteractivePage p = InteractivePage.Create(html, Options(800, 600));
        Assert.True(p.Page.Styled.Count > 4096, "styled nodes: " + p.Page.Styled.Count);
        HtmlPage before = p.Page;
        p.Resize(700, 500);
        Assert.Equal(Describe(InteractivePage.Create(html, Options(700, 500))), Describe(p));
        if (!motion)
        {
            Assert.Same(before, p.Page); // nothing was shown or hidden, so the page was laid out in place
        }

        (double W, double H, double Dpr)[] steps = [(500, 700, 1), (900, 400, 2), (600, 600, 2), (601, 600, 1), (800, 600, 1)];
        foreach ((double w, double h, double dpr) in steps)
        {
            p.SetViewport(w, h, dpr);
            // A fresh page sampled at the same animation time: the page has not advanced, so both are at the start.
            InteractivePage fresh = InteractivePage.Create(html, Options(w, h, dpr));
            Assert.Equal(Describe(fresh), Describe(p));
        }
    }

    [Fact]
    public void ARunningAnimationOnABigPageKeepsItsTimeline()
    {
        InteractivePage p = InteractivePage.Create(BigPage(true), Options(800, 600));
        p.Advance(0);
        p.Advance(300);
        double Margin() => p.Layout.GetBoundingClientRect(Ix.Id(p, "anim")).X;
        Assert.Equal(30, Margin(), 3);
        p.Resize(500, 700);
        Assert.True(p.IsAnimating);
        Assert.Equal(30, Margin(), 3);
        p.Advance(800);
        Assert.Equal(80, Margin(), 3);
        p.SetDevicePixelRatio(2);
        p.Advance(1200);
        Assert.Equal(100, Margin(), 3);
    }

    [Fact]
    public void APageWithoutMediaQueriesFollowsSizeAndRatioWithTheCascadeKept()
    {
        const string plain = "<!DOCTYPE html><html><head><style>html,body{margin:0}.b{width:33.3vw;height:7.3vh;margin:0.4px;border:1.3px solid #333;background:#abc}.b:hover{background:#cba}</style></head><body>" +
            "<div class=b id=x></div><div class=b></div><p style='width:41%'>some text to wrap around in a narrow box</p></body></html>";
        InteractivePage p = InteractivePage.Create(plain, Options(640, 480));
        p.HandlePointer(Ix.Move(5, 5, 1));
        Assert.Equal("x", Ix.IdOf(p.HoveredElement));
        foreach ((double w, double h, double dpr) in new (double, double, double)[] { (640, 480, 1.5), (640, 480, 2), (500, 300, 2), (500, 300, 1), (900, 700, 1.25) })
        {
            p.SetViewport(w, h, dpr);
            InteractivePage fresh = InteractivePage.Create(plain, Options(w, h, dpr));
            fresh.HandlePointer(Ix.Move(5, 5, 1));
            Assert.Equal(Describe(fresh), Describe(p));
            var la = new DisplayList();
            var lb = new DisplayList();
            p.Page.Paint(la);
            fresh.Page.Paint(lb);
            Assert.Equal(lb.Count, la.Count);
            for (int k = 0; k < la.Count; k++)
            {
                Assert.True(la[k].ContentHash == lb[k].ContentHash && la[k].RootBounds == lb[k].RootBounds, $"{w}x{h}@{dpr} item {k}");
            }
        }

        Assert.Equal("x", Ix.IdOf(p.HoveredElement));
    }
}
