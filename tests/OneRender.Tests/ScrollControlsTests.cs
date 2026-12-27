using System.Linq;
using System.IO;
using OneRender.Layout;
using OneRender.Image;
using OneRender.Interaction;
using OneRender.Painting;
using OneRender.TestSupport;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace OneRender.Tests;

/// <summary>Scroll buttons and scroll markers (CSS Overflow 5 section 3), against captures of Chrome.</summary>
public class ScrollControlsTests
{
    private static string Page() => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "testdata", "scroll-controls", "page.html"));

    private static InteractivePage Open(string? html = null) =>
        InteractivePage.Create(html ?? Page(), new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 290, ViewportHeight = 160, Scrollbars = OneRender.Layout.ScrollbarMode.Hidden });

    private static RgbaImage Draw(InteractivePage p)
    {
        var list = new RetainedDisplayList();
        p.Repaint(new Painter(), list, new PaintOptions(290, 160) { Fonts = FontProviders.CreateDefault(), Scroll = p.Page.Scroll });
        return DisplayListRasterizer.Render(list.Current, 290, 160, new RasterOptions());
    }

    private static void Dump(string name, RgbaImage image)
    {
        if (Environment.GetEnvironmentVariable("ONERENDER_DUMP") is { Length: > 0 } dump)
        {
            File.WriteAllBytes(Path.Combine(dump, name), image.ToPng());
        }
    }

    // Pixels that differ from Chrome's capture by more than 24 in any channel.
    private static int Differing(RgbaImage ours, string chromeFile)
    {
        OneImage.Image chrome = OneImage.Image.Load(Path.Combine(AppContext.BaseDirectory, "testdata", "scroll-controls", chromeFile));
        OneImage.Rgba32[] want = chrome.ToArray<OneImage.Rgba32>();
        Assert.Equal(want.Length * 4, ours.Pixels.Length);
        int n = 0;
        for (int i = 0; i < want.Length; i++)
        {
            if (Math.Abs(want[i].R - ours.Pixels[i * 4]) > 24 || Math.Abs(want[i].G - ours.Pixels[(i * 4) + 1]) > 24 || Math.Abs(want[i].B - ours.Pixels[(i * 4) + 2]) > 24)
            {
                n++;
            }
        }

        return n;
    }

    private static void Click(InteractivePage p, double x, double y)
    {
        p.HandlePointer(Ix.Move(x, y));
        p.HandlePointer(Ix.Down(x, y));
        p.HandlePointer(Ix.Up(x, y));
    }

    private static string PartStyles(InteractivePage p)
    {
        var sb = new System.Text.StringBuilder();
        var st = p.Page.Styled;
        foreach ((int part, int _) in st.ScrollParts.OrderBy(k => k.Key))
        {
            var v = st.Styles[st.StyleOf(part)];
            sb.Append(part).Append(' ').Append(st.KindOf(part)).Append(" op=").Append(v.Opacity).Append(" col=").Append(v.Color).Append(" cs=").Append(v.ControlState).Append(" ctl=").Append(v.Control).Append(" bg=").Append(v.BackgroundColor).AppendLine();
        }

        return sb.ToString();
    }

    [Fact]
    public void TheInitialPageInPlaceEqualsABuiltPage()
    {
        InteractivePage a0 = Open();
        Draw(a0);
        InteractivePage b0 = Open();
        b0.DisableInPlaceRestyle = true;
        Draw(b0);
        Assert.Equal(PartStyles(b0), PartStyles(a0));

        InteractivePage a = Open();
        RgbaImage inPlace = Draw(a);
        InteractivePage b = Open();
        b.DisableInPlaceRestyle = true;
        RgbaImage built = Draw(b);
        Dump("sc-initial-inplace.png", inPlace);
        Dump("sc-initial-built.png", built);
        Assert.Equal(built.Pixels, inPlace.Pixels);
    }

    [Fact]
    public void TheInitialPageLooksLikeChromes()
    {
        InteractivePage p = Open();
        RgbaImage ours = Draw(p);
        Dump("sc-initial.png", ours);
        int diff = Differing(ours, "chrome-initial.png");
        Assert.True(diff <= 4, "pixels differing from Chrome: " + diff);
    }

    [Fact]
    public void AScrolledPageLooksLikeChromes()
    {
        InteractivePage p = Open();
        p.ScrollElementTo(Ix.Id(p, "s"), 0, 100);
        RgbaImage ours = Draw(p);
        Dump("sc-scrolled.png", ours);
        int diff = Differing(ours, "chrome-scrolled.png");
        Assert.True(diff <= 4, "pixels differing from Chrome: " + diff);
    }

    [Fact]
    public void ButtonsScrollAPageAndAMarkerScrollsItsElementIntoView()
    {
        InteractivePage p = Open();
        Node s = Ix.Id(p, "s");
        var tops = new List<double>();
        foreach ((double x, double y) in new[] { (255.0, 132.0), (255, 132), (255, 56), (54, 22) })
        {
            Click(p, x, y);
            Draw(p);
            tops.Add(p.Layout.ScrollTop(s));
        }

        Assert.Equal([87.0, 174, 87, 80], tops);
    }

    [Fact]
    public void ButtonsAreDisabledAtTheLimitsAndTheCurrentMarkerFollowsTheScroll()
    {
        InteractivePage p = Open();
        Node s = Ix.Id(p, "s");
        Draw(p);
        Assert.Equal(1, p.ScrollControlState.DisabledButtons); // up, at the start
        Assert.Single(p.ScrollControlState.CurrentTargets);
        int first = p.ScrollControlState.CurrentTargets[0];

        p.ScrollElementTo(s, 0, 100);
        Draw(p);
        Assert.Equal(0, p.ScrollControlState.DisabledButtons);
        Assert.NotEqual(first, p.ScrollControlState.CurrentTargets[0]);

        p.ScrollElementTo(s, 0, 1000);
        Draw(p);
        Assert.Equal(1, p.ScrollControlState.DisabledButtons); // down, at the end
        Assert.Equal(220, p.Layout.ScrollTop(s));
    }

    [Fact]
    public void ADisabledButtonDoesNothingWhenClicked()
    {
        InteractivePage p = Open();
        Node s = Ix.Id(p, "s");
        Draw(p);
        Click(p, 255, 56); // up, disabled at the start
        Assert.Equal(0, p.Layout.ScrollTop(s));
    }

    [Fact]
    public void TabStepsThroughMarkersThenEnabledButtonsThenTheContainerAndEnterActivates()
    {
        InteractivePage p = Open();
        Node s = Ix.Id(p, "s");
        Draw(p);
        p.HandleKey(Ix.Key("Tab"));
        Assert.True(p.ScrollPartFocused); // the first marker
        Assert.Equal(s, p.FocusedElement);
        for (int i = 0; i < 3; i++)
        {
            p.HandleKey(Ix.Key("Tab"));
        }

        p.HandleKey(Ix.Key("Enter")); // the fourth marker: its element is the last, so the end of the range
        Draw(p);
        Assert.Equal(220, p.Layout.ScrollTop(s));
        p.HandleKey(Ix.Key("Tab")); // up is enabled now, down is disabled at the end and is no stop
        Assert.True(p.ScrollPartFocused);
        p.HandleKey(Ix.Key("Enter"));
        Draw(p);
        Assert.Equal(133, p.Layout.ScrollTop(s));
        p.HandleKey(Ix.Key(" ", down: true));
        Assert.Equal(133, p.Layout.ScrollTop(s)); // Space acts on release
        p.HandleKey(Ix.Key(" ", down: false));
        Assert.Equal(46, p.Layout.ScrollTop(s));
        p.HandleKey(Ix.Key("Tab", m: KeyModifiers.Shift));
        Assert.True(p.ScrollPartFocused); // the last marker
        p.HandleKey(Ix.Key("Tab"));
        Assert.True(p.ScrollPartFocused); // the up button
        p.HandleKey(Ix.Key("Tab"));
        Assert.True(p.ScrollPartFocused); // the down button, enabled again at 46
        p.HandleKey(Ix.Key("Tab"));
        Assert.False(p.ScrollPartFocused); // the container itself comes after its buttons, as in Chrome
        Assert.Equal(s, p.FocusedElement);
    }

    // Every way of scrolling brings :disabled and :target-current up to date in the same call (the host may not paint before the next input).
    [Theory]
    [InlineData("key")]
    [InlineData("click")]
    [InlineData("wheel")]
    [InlineData("api")]
    public void EveryScrollPathUpdatesTheStatesAtOnce(string how)
    {
        InteractivePage p = Open();
        Draw(p);
        Assert.Equal(1, p.ScrollControlState.DisabledButtons);
        int first = p.ScrollControlState.CurrentTargets[0];
        InputOutcome outcome = InputOutcome.None;
        switch (how)
        {
            case "key":
                p.HandleKey(Ix.Key("Tab"));
                for (int i = 0; i < 4; i++)
                {
                    p.HandleKey(Ix.Key("Tab")); // the rest of the four markers, then the enabled button
                }

                outcome = p.HandleKey(Ix.Key("Enter"));
                break;
            case "click":
                outcome = ClickOutcome(p, 255, 132);
                break;
            case "wheel":
                outcome = p.HandleWheel(new WheelInput { X = 60, Y = 100, DeltaY = 150 });
                break;
            default:
                Assert.True(p.ScrollElementTo(Ix.Id(p, "s"), 0, 100));
                break;
        }

        // No Repaint yet: the state is already current.
        Assert.Equal(0, p.ScrollControlState.DisabledButtons);
        Assert.NotEqual(first, p.ScrollControlState.CurrentTargets[0]);
        if (how != "api")
        {
            Assert.True(outcome.HasFlag(InputOutcome.Relaid), how + " reported " + outcome);
        }
    }

    private static InputOutcome ClickOutcome(InteractivePage p, double x, double y)
    {
        p.HandlePointer(Ix.Move(x, y));
        p.HandlePointer(Ix.Down(x, y));
        return p.HandlePointer(Ix.Up(x, y));
    }

    // Chrome exposes buttons as button (named by their content, disabled at the limit), the group as navigation and the markers as links (links mode, the default; tabs mode: ScrollControlsModeTests).
    [Fact]
    public void ThePartsAreListedForAnAccessibilityTree()
    {
        InteractivePage p = Open();
        Node s = Ix.Id(p, "s");
        Draw(p);
        IReadOnlyList<ScrollControlInfo> parts = p.GetScrollControls(s);
        Assert.Equal(["navigation::False", "link::False", "link::False", "link::False", "link::False", "button:u:True", "button:d:False"],
            parts.Select(x => x.Role + ":" + x.Name + ":" + x.Disabled).ToArray());
        Assert.Equal([true, false, false, false], parts.Where(x => x.Kind == ScrollControlKind.Marker).Select(x => x.Current).ToArray());
        Assert.All(parts, x => Assert.True(x.Bounds.Width > 0 && x.Bounds.Height > 0));
        Assert.Equal(s, parts[0].Element);

        Assert.True(p.PerformScrollControl(s, ScrollControlKind.Button, 1)); // d
        Assert.Equal(87, p.Layout.ScrollTop(s));
        Assert.False(p.GetScrollControls(s).First(x => x.Kind == ScrollControlKind.Button).Disabled);
        Assert.False(p.PerformScrollControl(s, ScrollControlKind.Button, 5));
        Assert.True(p.PerformScrollControl(s, ScrollControlKind.Marker, 0));
        Assert.Equal(0, p.Layout.ScrollTop(s));
    }

    [Fact]
    public void AFocusedButtonDrawsTheFocusRingAndAMarkerDoesNot()
    {
        InteractivePage p = Open();
        Draw(p);
        RgbaImage plain = Draw(p);
        for (int i = 0; i < 4; i++)
        {
            p.HandleKey(Ix.Key("Tab")); // the four markers
        }

        // Chrome draws no ring on a marker, but the focused marker becomes the current one (red here) until the container scrolls: the only
        // pixels that change are those of the markers.
        RgbaImage tabbed = Draw(p);
        Rect group = p.GetScrollControls(Ix.Id(p, "s")).First(x => x.Kind == ScrollControlKind.MarkerGroup).Bounds;
        int changedMarkerPixels = 0;
        for (int y = 0; y < 160; y++)
        {
            for (int x = 0; x < 290; x++)
            {
                int o = ((y * 290) + x) * 4;
                if (!plain.Pixels.AsSpan(o, 4).SequenceEqual(tabbed.Pixels.AsSpan(o, 4)))
                {
                    Assert.True(x >= group.X && x < group.X + group.Width && y >= group.Y && y < group.Y + group.Height, $"pixel {x},{y} changed outside the marker group");
                    changedMarkerPixels++;
                }
            }
        }

        Assert.True(changedMarkerPixels > 0);
        Assert.Equal(3, p.GetScrollControls(Ix.Id(p, "s")).Where(x => x.Kind == ScrollControlKind.Marker).ToList().FindIndex(x => x.Current));
        p.HandleKey(Ix.Key("Tab")); // the d button (u is disabled at the start)
        RgbaImage ring = Draw(p);
        Dump("sc-focus-button.png", ring);
        ScrollControlInfo d = p.GetScrollControls(Ix.Id(p, "s")).First(x => x.Kind == ScrollControlKind.Button && x.Focused);
        int changed = 0, outside = 0;
        for (int y = 0; y < 160; y++)
        {
            for (int x = 0; x < 290; x++)
            {
                int o = ((y * 290) + x) * 4;
                if (tabbed.Pixels[o] == ring.Pixels[o] && tabbed.Pixels[o + 1] == ring.Pixels[o + 1] && tabbed.Pixels[o + 2] == ring.Pixels[o + 2])
                {
                    continue;
                }

                changed++;
                if (x < d.Bounds.X - 3 || x > d.Bounds.X + d.Bounds.Width + 3 || y < d.Bounds.Y - 3 || y > d.Bounds.Y + d.Bounds.Height + 3)
                {
                    outside++;
                }
            }
        }

        Assert.True(changed > 40, "ring pixels: " + changed);
        Assert.Equal(0, outside);
        p.HandleKey(Ix.Key("Tab")); // the container itself
        Assert.DoesNotContain(p.GetScrollControls(Ix.Id(p, "s")), x => x.Focused);
    }

    // scroll-target-group: auto (Chrome 155 probe): the link of the group whose element is the current target of its container matches
    // :target-current, here at scroll offsets 0, 90 and 170 of three 80 px targets in a 100 px port: the first, second and third link.
    [Theory]
    [InlineData(0, 0)]
    [InlineData(90, 1)]
    [InlineData(170, 2)]
    public void ALinkInAScrollTargetGroupMatchesTargetCurrent(int top, int expected)
    {
        const string html = "<!DOCTYPE html><html><head><style>body{margin:0;font:14px/20px 'Liberation Sans'}" +
            "#nav{scroll-target-group:auto}#nav a{display:inline-block;padding:2px 6px;color:#00f}#nav a:target-current{color:#f00}" +
            "#s{width:240px;height:100px;overflow:auto;border:1px solid #000}#s div{height:80px}" +
            "</style></head><body><div id=nav><a href='#a'>A</a><a href='#b'>B</a><a href='#c'>C</a></div>" +
            "<div id=s><div id=a>one</div><div id=b>two</div><div id=c>three</div></div></body></html>";
        InteractivePage p = Open(html);
        Draw(p);
        HtmlPage before = p.Page;
        p.ScrollElementTo(Ix.Id(p, "s"), 0, top);
        RgbaImage drawn = Draw(p);
        Assert.Same(before, p.Page); // the link is restyled in place
        Node nav = Ix.Id(p, "nav");
        Node link = nav.FirstChild;
        for (int i = 0; i < expected; i++)
        {
            link = link.NextSibling;
        }

        Assert.Equal([link.Index], p.ScrollControlState.CurrentTargets);
        InteractivePage fresh = Open(html);
        fresh.DisableInPlaceRestyle = true;
        Draw(fresh);
        fresh.ScrollElementTo(Ix.Id(fresh, "s"), 0, top);
        Assert.Equal(Draw(fresh).Pixels, drawn.Pixels);
    }

    [Fact]
    public void TheLiveDocumentMatchesTargetCurrentOnALinkAndNotOnAMarkersElement()
    {
        const string html = "<!DOCTYPE html><style>#nav{scroll-target-group:auto}#s{scroll-marker-group:before;height:100px;overflow:auto}#s div{height:80px}#s div::scroll-marker{content:'x'}</style>" +
            "<div id=nav><a id=l1 href='#a'>A</a><a id=l2 href='#b'>B</a></div><div id=s><div id=a>one</div><div id=b>two</div><div style='height:200px'></div></div>";
        var document = RecursiveAI.OneHtml.Mutation.MutableDocument.Parse(html);
        InteractivePage p = InteractivePage.Create(document, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 300, ViewportHeight = 200 });
        bool Matches(string id) => document.Root.QuerySelector("#" + id).Matches(":target-current");

        p.UpdateScrollControls();
        Assert.True(Matches("l1"));
        Assert.False(Matches("l2"));
        Assert.False(Matches("a"));

        p.ScrollElementTo(Ix.Id(p, "s"), 0, 90);
        Assert.False(Matches("l1"));
        Assert.True(Matches("l2"));

        document.Root.QuerySelector("body").AppendChild(document.CreateElement("div"));
        p.Flush();
        p.UpdateScrollControls();
        Assert.True(Matches("l2"));
    }

    // Mandatory snapping: the box rests at its first and last snap positions, short of the ends of its scrollable overflow.
    [Theory]
    [InlineData(0, 1)]
    [InlineData(1000, 1)]
    public void AButtonTowardsNoFurtherSnapPositionIsDisabled(int left, int disabled)
    {
        const string html = "<!DOCTYPE html><style>*{margin:0;padding:0}#s{width:50px;height:50px;overflow:hidden;white-space:nowrap;scroll-snap-type:x mandatory;padding:0 20px}" +
            "#s div{display:inline-block;width:45px;height:45px;margin:5px;scroll-snap-align:center}#s::scroll-button(inline-start),#s::scroll-button(inline-end){content:' '}</style>" +
            "<div id=s><div></div><div></div></div>";
        InteractivePage p = Open(html);
        p.ScrollElementTo(Ix.Id(p, "s"), left, 0);
        p.UpdateScrollControls();

        Assert.Equal(disabled, p.ScrollControlState.DisabledButtons);
    }

    [Theory]
    [InlineData("#s::scroll-button(left){content:'x';position:absolute;top:0;left:0;width:100px;height:100px}")]
    [InlineData("#s::scroll-button(right){content:'x';position:absolute;top:0;left:0;width:100px;height:100px}")]
    public void AButtonWhoseClickRemovesItsScrollerGoesWithIt(string rule)
    {
        var document = RecursiveAI.OneHtml.Mutation.MutableDocument.Parse("<!DOCTYPE html><style>#s{width:300px;height:300px;overflow:auto}#f{height:2000px;width:900px}#s.hide::scroll-button(left),#s.hide::scroll-button(right){display:none}" + rule + "</style><div id=s><div id=f></div></div>");
        InteractivePage p = InteractivePage.Create(document, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 800, ViewportHeight = 600 });
        MutableNode s = document.Root.QuerySelector("#s");
        void Click()
        {
            p.HandlePointer(Ix.Move(15, 15));
            p.HandlePointer(Ix.Down(15, 15));
            p.HandlePointer(Ix.Up(15, 15));
        }

        Click();
        s.SetAttribute("class", "hide");
        p.Flush();
        Click();
        s.SetAttribute("class", "");
        p.Flush();
        p.Events.AddEventListener(EventTarget.Of(Ix.Id(p, "s")), "click", _ => { s.Remove(); p.Flush(); });
        Click();
        p.Flush();
        p.UpdateScrollControls();

        Assert.Empty(p.Page.Styled.ScrollParts);
    }

    // The parts name their element by its place in the document, which an edit before it moves.
    [Fact]
    public void AScrollerWithButtonsStillWorksAfterAnEarlierElementGoes()
    {
        var document = RecursiveAI.OneHtml.Mutation.MutableDocument.Parse("<!DOCTYPE html><style>#s{width:100px;height:100px;overflow:auto}#f{height:900px}#s::scroll-button(down){content:'x'}</style>" +
            "<div id=gone><p>a</p><p>b</p></div><div id=s><div id=f></div></div><p>after</p>");
        InteractivePage p = InteractivePage.Create(document, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 300, ViewportHeight = 300 });
        p.UpdateScrollControls();

        document.Root.QuerySelector("#gone").Remove();
        p.Flush();
        p.ScrollElementTo(Ix.Id(p, "s"), 0, 800);
        p.UpdateScrollControls();

        Assert.Equal(1, p.ScrollControlState.DisabledButtons);
        Assert.Single(p.GetScrollControls(Ix.Id(p, "s")));
    }

    // Elements with buttons are replaced and pressed in turn, as a script that rewrites a container does.
    [Fact]
    public void ButtonsSurviveTheirElementsBeingReplacedAndClicked()
    {
        var document = RecursiveAI.OneHtml.Mutation.MutableDocument.Parse("<!DOCTYPE html><style>body{margin:0}#c{margin-top:100px}a{display:block}.o{width:100px;height:50px}.sc{overflow:auto;white-space:nowrap}.sc span{display:inline-block;width:300px;height:10px}.o::scroll-button(inline-end){content:'';position:absolute;top:0;left:0;width:20px;height:20px}</style><div id=c></div>");
        InteractivePage p = InteractivePage.Create(document, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 800, ViewportHeight = 600 });
        MutableNode c = document.Root.QuerySelector("#c");
        foreach (string markup in new[] { "<a href='#nav' class=o></a>", "<a href='#nav'><div class=o></div></a>", "<a href='#nav' class='o sc'><span></span></a>", "<a href='#nav'><div class='o sc'><span></span></div></a>" })
        {
            c.SetInnerHtml(markup);
            p.Flush();
            p.UpdateScrollControls();
            p.HandlePointer(Ix.Move(10, 10));
            p.HandlePointer(Ix.Down(10, 10));
            p.HandlePointer(Ix.Up(10, 10));
            c.SetInnerHtml("");
        }
    }

    // Indicative only: the time of 40 scrolls that each flip :disabled or :target-current, restyled in place and built again. Written to the dump folder when set.
    [Fact]
    public void InPlaceUpdatesAreNotSlowerThanRebuilding()
    {
        static double Run(bool inPlace)
        {
            InteractivePage p = Open();
            p.DisableInPlaceRestyle = !inPlace;
            Draw(p);
            Node s = Ix.Id(p, "s");
            var sw = System.Diagnostics.Stopwatch.StartNew();
            for (int i = 0; i < 40; i++)
            {
                p.ScrollElementTo(s, 0, (i % 2) * 220);
                p.UpdateScrollControls();
            }

            return sw.Elapsed.TotalMilliseconds;
        }

        Run(true);
        Run(false);
        double fast = Run(true), slow = Run(false);
        if (Environment.GetEnvironmentVariable("ONERENDER_DUMP") is { Length: > 0 } dump)
        {
            File.WriteAllText(Path.Combine(dump, "sc-timing.txt"), $"40 flips: in place {fast:F2} ms, rebuilt {slow:F2} ms");
        }

        Assert.True(fast < slow * 2, $"in place {fast} ms, rebuilt {slow} ms");
    }

    // Chrome 156, recorded at steps of 10 px: the offsets at which the current marker changes for targets of 30, 200, 50, 120, 60 and 300 px
    // in a 100 px scrollport.
    [Theory]
    [InlineData(0, 0)]
    [InlineData(10, 0)]
    [InlineData(20, 1)]
    [InlineData(180, 1)]
    [InlineData(190, 2)]
    [InlineData(250, 2)]
    [InlineData(260, 3)]
    [InlineData(350, 3)]
    [InlineData(360, 4)]
    [InlineData(430, 4)]
    [InlineData(440, 5)]
    [InlineData(600, 5)]
    public void TheCurrentMarkerIsTheFirstTargetThatIsHalfVisible(int top, int expected)
    {
        const string html = "<!DOCTYPE html><html><head><style>body{margin:0}" +
            "#s{position:absolute;left:0;top:44px;width:200px;height:100px;overflow:auto;scroll-marker-group:before}" +
            "#s::scroll-marker-group{display:flex;height:24px}" +
            "#s div::scroll-marker{content:'';display:block;width:20px;height:20px}" +
            "#s div:nth-child(1){height:30px}#s div:nth-child(2){height:200px}#s div:nth-child(3){height:50px}#s div:nth-child(4){height:120px}#s div:nth-child(5){height:60px}#s div:nth-child(6){height:300px}" +
            "</style></head><body><div id=s><div></div><div></div><div></div><div></div><div></div><div></div></div></body></html>";
        InteractivePage p = Open(html);
        p.ScrollElementTo(Ix.Id(p, "s"), 0, top);
        Draw(p);
        int[] current = p.ScrollControlState.CurrentTargets;
        Assert.Single(current);
        Node s = Ix.Id(p, "s");
        Node target = s.FirstChild;
        for (int i = 0; i < expected; i++)
        {
            target = target.NextSibling;
        }

        Assert.Equal(target.Index, current[0]);
    }
}
