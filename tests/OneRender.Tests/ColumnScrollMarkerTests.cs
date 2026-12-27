using System.IO;
using System.Linq;
using OneRender.Image;
using OneRender.Interaction;
using OneRender.Painting;
using OneRender.TestSupport;
using RecursiveAI.OneHtml;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// The scroll markers of the columns of a multicol container (CSS Multicol 2 <c>::column::scroll-marker</c>, CSS Overflow 5 section 3.1): one marker per
/// column fragment, a click scrolls to the column, and the current column follows the scroll position as Chrome 155 does (probed at 1 px steps
/// on a container with 18 columns of 93.3 px and a gap of 10 px in a 300 px scrollport).
/// </summary>
public class ColumnScrollMarkerTests
{
    private const string Dir = "scroll-controls";

    private static string Html() => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "testdata", Dir, "columns.html"));

    private static InteractivePage Open(string? html = null) =>
        InteractivePage.Create(html ?? Html(), new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 700, ViewportHeight = 500 });

    private static IReadOnlyList<ScrollControlInfo> Markers(InteractivePage p) =>
        [.. p.GetScrollControls(Ix.Id(p, "cols")).Where(c => c.Kind == ScrollControlKind.Marker)];

    private static int Current(InteractivePage p)
    {
        IReadOnlyList<ScrollControlInfo> m = Markers(p);
        int at = -1;
        for (int i = 0; i < m.Count; i++)
        {
            if (m[i].Current)
            {
                Assert.Equal(-1, at); // exactly one is current
                at = i;
            }
        }

        return at;
    }

    private static void ScrollTo(InteractivePage p, double x) => p.ScrollTo(Ix.Id(p, "cols"), new ScrollToOptions { Left = x });

    private static RgbaImage Draw(InteractivePage p)
    {
        var list = new RetainedDisplayList();
        p.Repaint(new Painter(), list, new PaintOptions(700, 500) { Fonts = FontProviders.CreateDefault(), Scroll = p.Page.Scroll });
        return DisplayListRasterizer.Render(list.Current, 700, 500, new RasterOptions());
    }

    private static void Dump(string name, RgbaImage image)
    {
        if (Environment.GetEnvironmentVariable("ONERENDER_DUMP") is { Length: > 0 } dump)
        {
            File.WriteAllBytes(Path.Combine(dump, name), image.ToPng());
        }
    }

    private static int Differing(RgbaImage ours, string chromeFile)
    {
        OneImage.Image chrome = OneImage.Image.Load(Path.Combine(AppContext.BaseDirectory, "testdata", Dir, chromeFile));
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

    [Fact]
    public void ThereIsOneMarkerForEachColumnFragmentAndOnlyInAContainerWithAGroup()
    {
        InteractivePage p = Open();
        Assert.Equal(18, Markers(p).Count);
        Assert.All(Markers(p), m => Assert.Equal("link", m.Role));

        // Without scroll-marker-group there is no group, so no markers (the probe of Chrome shows none either).
        InteractivePage none = Open(Html().Replace("scroll-marker-group:after;", string.Empty));
        Assert.Empty(Markers(none));
    }

    [Fact]
    public void TheNumberFollowsTheColumnsWhenTheContainerIsResized()
    {
        InteractivePage p = Open();
        Assert.Equal(18, Markers(p).Count);
        // A taller container holds more of the content in each column, so there are fewer columns.
        InteractivePage tall = Open(Html().Replace("height:60px", "height:90px"));
        Assert.Equal(11, Markers(tall).Count);
        // The container's height changes after the page was made: the markers are made again.
        p.SetAttribute(Ix.Id(p, "cols"), "style", "height:90px");
        Assert.Equal(11, Markers(p).Count);
    }

    // Chrome 155's current marker at each scroll position of the 18 columns (positions 103.33 apart, range 1550).
    [Theory]
    [InlineData(0, 0)]
    [InlineData(51, 0)]
    [InlineData(52, 1)]
    [InlineData(155, 1)]
    [InlineData(156, 2)]
    [InlineData(1000, 10)]
    [InlineData(1500, 15)]
    [InlineData(1520, 15)]
    [InlineData(1530, 16)]
    [InlineData(1540, 16)]
    [InlineData(1545, 17)]
    [InlineData(1549, 17)]
    [InlineData(1550, 17)]
    public void TheCurrentMarkerIsTheColumnNearestTheScrollPositionWithTheEndsSpread(double scrollLeft, int expected)
    {
        InteractivePage p = Open();
        ScrollTo(p, scrollLeft);
        Assert.Equal(expected, Current(p));
    }

    [Fact]
    public void AClickScrollsToTheColumnAndMakesItCurrent()
    {
        InteractivePage p = Open();
        // Markers are 20 px apart from the group's left edge, as in the probe, which clicked at x 152 for the seventh.
        var marker = Markers(p)[6];
        double x = marker.Bounds.X + (marker.Bounds.Width / 2), y = marker.Bounds.Y + (marker.Bounds.Height / 2);
        p.HandlePointer(Ix.Move(x, y, 1));
        p.HandlePointer(Ix.Down(x, y, 2));
        p.HandlePointer(Ix.Up(x, y, 3));
        Assert.Equal(620, p.Layout.ScrollLeft(Ix.Id(p, "cols")), 1);
        Assert.Equal(6, Current(p));

        // The activation made it current; scrolling by hand lets the position decide again.
        ScrollTo(p, 0);
        Assert.Equal(0, Current(p));
    }

    [Fact]
    public void FocusingAColumnMarkerDoesNotMakeItCurrentAsChromeDoesNot()
    {
        InteractivePage p = Open();
        p.HandleKey(Ix.Key("Tab"));
        p.HandleKey(Ix.Key("Tab", false));
        p.HandleKey(Ix.Key("Tab"));
        p.HandleKey(Ix.Key("Tab", false));
        p.HandleKey(Ix.Key("Tab"));
        p.HandleKey(Ix.Key("Tab", false));
        Assert.Equal(0, Current(p));
        Assert.True(p.ScrollPartFocused);
    }

    [Theory]
    [InlineData(0, "chrome-columns-0.png")]
    [InlineData(103, "chrome-columns-103.png")]
    [InlineData(1000, "chrome-columns-1000.png")]
    [InlineData(1545, "chrome-columns-1545.png")]
    public void TheMarkersLookLikeChromes(double scrollLeft, string capture)
    {
        InteractivePage p = Open();
        ScrollTo(p, scrollLeft);
        RgbaImage ours = Draw(p);
        Dump("cm-" + scrollLeft + ".png", ours);
        int diff = Differing(ours, capture);
        Assert.True(diff < 120, $"{diff} pixels differ from {capture}");
    }
}
