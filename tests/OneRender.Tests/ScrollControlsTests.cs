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
    public void TabStepsThroughMarkersTheContainerAndItsEnabledButtonsAndEnterActivates()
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
        p.HandleKey(Ix.Key("Tab"));
        Assert.False(p.ScrollPartFocused); // the container itself
        Assert.Equal(s, p.FocusedElement);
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
        Assert.False(p.ScrollPartFocused);
        p.HandleKey(Ix.Key("Tab", m: KeyModifiers.Shift));
        Assert.True(p.ScrollPartFocused); // the last marker
        p.HandleKey(Ix.Key("Tab"));
        Assert.False(p.ScrollPartFocused); // the container again
        p.HandleKey(Ix.Key("Tab"));
        Assert.True(p.ScrollPartFocused); // the up button
    }
}
