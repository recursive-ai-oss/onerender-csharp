using System.Linq;
using System.IO;
using OneRender.Image;
using OneRender.Interaction;
using OneRender.Painting;
using OneRender.TestSupport;
using RecursiveAI.OneHtml;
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
