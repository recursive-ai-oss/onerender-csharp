using System.Linq;
using OneRender.Image;
using OneRender.Interaction;
using OneRender.Painting;
using OneRender.TestSupport;
using RecursiveAI.OneHtml;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// What a scroll container's buttons, marker group and markers expose to an accessibility tree, against the tree Chrome 155.0.8059.84 prints
/// (Accessibility.getFullAXTree) for the same pages in both modes of <c>scroll-marker-group</c> (links: navigation and links; tabs: tablist, tabs and a tabpanel): roles, names, disabled and selected states, and the order among the container's content.
/// </summary>
public class ScrollControlsAccessibilityTests
{
    private const string Css = "body{margin:0;font:14px/20px sans-serif}"
        + "#s{position:absolute;left:20px;top:44px;width:200px;height:100px;overflow:auto;border:1px solid #000;scroll-marker-group:PLACE}"
        + "#s::scroll-marker-group{position:absolute;left:20px;top:10px;display:flex;gap:4px;height:24px}"
        + "#s::scroll-button(block-start){content:\"Up\";position:absolute;left:240px;top:44px;width:40px;height:24px;box-sizing:border-box}"
        + "#s::scroll-button(block-end){content:\"Down\";position:absolute;left:240px;top:120px;width:40px;height:24px;box-sizing:border-box}"
        + "#s div{height:80px;background:#cde}#s div:nth-child(even){background:#edc}"
        + "#s div::scroll-marker{display:block;min-width:20px;height:20px;background:#888}"
        + "#s div:nth-child(1)::scroll-marker{content:\"One\"}#s div:nth-child(2)::scroll-marker{content:\"Two\"}"
        + "#s div:nth-child(3)::scroll-marker{content:\"Three\"}#s div:nth-child(4)::scroll-marker{content:\"Four\"}"
        + "#s div::scroll-marker:target-current{background:#e00}";

    private static InteractivePage Open(string place)
    {
        var p = InteractivePage.Create("<style>" + Css.Replace("PLACE", place) + "</style><div id=\"s\"><div>a</div><div>b</div><div>c</div><div>d</div></div>",
            new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 800, ViewportHeight = 600 });
        Draw(p);
        return p;
    }

    private static void Draw(InteractivePage p) =>
        p.Repaint(new Painter(), new RetainedDisplayList(), new PaintOptions(800, 600) { Fonts = FontProviders.CreateDefault(), Scroll = p.Page.Scroll });

    // The lines of Chrome's printer: `role "name" {focusable|disabled|selected}`, markers nested in the group.
    private static string[] Tree(InteractivePage p)
    {
        var lines = new List<string>();
        foreach (ScrollControlInfo c in p.GetScrollControls(Ix.Id(p, "s")))
        {
            string state = c.Kind switch
            {
                ScrollControlKind.Button => c.Disabled ? " {disabled=true}" : " {focusable=true}",
                ScrollControlKind.Marker => c.Role == "tab" && c.Current ? " {focusable=true selected=true}" : " {focusable=true}",
                _ => string.Empty,
            };
            lines.Add((c.Kind == ScrollControlKind.Marker ? "  " : string.Empty) + c.Role + " \"" + c.Name + "\"" + state);
        }

        return lines.ToArray();
    }

    private static readonly string[] Names = ["One", "Two", "Three", "Four"];

    // Chrome 155 prints a links group as navigation > link (no selected state at any scroll position) and a tabs group as tablist > tab.
    private static string[] Group(int selected, bool tabs = true) =>
        [tabs ? "tablist \"\"" : "navigation \"\"", .. Names.Select((n, i) => "  " + (tabs ? "tab" : "link") + " \"" + n + "\" {focusable=true" + (tabs && i == selected ? " selected=true" : string.Empty) + "}")];

    private static string[] GroupAt1 => Group(0);

    [Fact]
    public void BeforeTheGroupComesFirstThenTheButtonsAndTheSelectionFollowsTheScroll()
    {
        InteractivePage p = Open("before tabs");
        Node s = Ix.Id(p, "s");
        Assert.Equal([.. GroupAt1, "button \"Up\" {disabled=true}", "button \"Down\" {focusable=true}"], Tree(p)); // Chrome, at the start

        p.ScrollElementTo(s, 0, 87);
        Draw(p);
        Assert.Equal([.. Group(1), "button \"Up\" {focusable=true}", "button \"Down\" {focusable=true}"], Tree(p));

        p.ScrollElementTo(s, 0, 174);
        Draw(p);
        Assert.Equal([.. Group(2), "button \"Up\" {focusable=true}", "button \"Down\" {focusable=true}"], Tree(p));

        p.ScrollElementTo(s, 0, 1000);
        Draw(p);
        Assert.Equal([.. Group(3), "button \"Up\" {focusable=true}", "button \"Down\" {disabled=true}"], Tree(p)); // at the end
    }

    [Fact]
    public void LinksModeListsNavigationLinksWithoutASelection()
    {
        InteractivePage p = Open("before links");
        Node s = Ix.Id(p, "s");
        Assert.Equal([.. Group(0, false), "button \"Up\" {disabled=true}", "button \"Down\" {focusable=true}"], Tree(p)); // Chrome 155, at the start
        foreach (int y in new[] { 87, 174 })
        {
            p.ScrollElementTo(s, 0, y);
            Draw(p);
            Assert.Equal([.. Group(0, false), "button \"Up\" {focusable=true}", "button \"Down\" {focusable=true}"], Tree(p));
        }

        p.ScrollElementTo(s, 0, 1000);
        Draw(p);
        Assert.Equal([.. Group(0, false), "button \"Up\" {focusable=true}", "button \"Down\" {disabled=true}"], Tree(p));
    }

    [Fact]
    public void AfterTheButtonsComeFirstThenTheGroup()
    {
        InteractivePage p = Open("after tabs");
        Node s = Ix.Id(p, "s");
        Assert.Equal(["button \"Up\" {disabled=true}", "button \"Down\" {focusable=true}", .. GroupAt1], Tree(p));
        p.ScrollElementTo(s, 0, 1000);
        Draw(p);
        Assert.Equal(["button \"Up\" {focusable=true}", "button \"Down\" {disabled=true}", .. Group(3)], Tree(p)); // Chrome, scrolled to the end
    }

    [Fact]
    public void AMarkerNamesTheElementItScrollsTo()
    {
        InteractivePage p = Open("before");
        ScrollControlInfo[] markers = p.GetScrollControls(Ix.Id(p, "s")).Where(c => c.Kind == ScrollControlKind.Marker).ToArray();
        Assert.Equal(4, markers.Length);
        Assert.All(markers, m => Assert.NotEqual(Ix.Id(p, "s"), m.Element));
    }
}

public class ScrollControlsModeTests
{
    private static InteractivePage Open(string mode)
    {
        string css = "body{margin:0;font:14px/20px sans-serif}#s{position:absolute;left:20px;top:44px;width:200px;height:100px;overflow:auto;border:1px solid #000;scroll-marker-group:before" + mode + "}"
            + "#s::scroll-marker-group{position:absolute;left:20px;top:10px;display:flex;gap:4px;height:24px}"
            + "#s::scroll-button(block-start){content:\"Up\";position:absolute;left:240px;top:44px;width:40px;height:24px;box-sizing:border-box}"
            + "#s::scroll-button(block-end){content:\"Down\";position:absolute;left:240px;top:120px;width:40px;height:24px;box-sizing:border-box}"
            + "#s div{height:80px}#s div::scroll-marker{display:block;min-width:20px;height:20px}"
            + "#s div:nth-child(1)::scroll-marker{content:\"One\"}#s div:nth-child(2)::scroll-marker{content:\"Two\"}"
            + "#s div:nth-child(3)::scroll-marker{content:\"Three\"}#s div:nth-child(4)::scroll-marker{content:\"Four\"}";
        var p = InteractivePage.Create("<style>" + css + "</style><div id=\"s\"><div>a</div><div>b</div><div>c</div><div>d</div></div>",
            new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 800, ViewportHeight = 600 });
        p.Repaint(new Painter(), new RetainedDisplayList(), new PaintOptions(800, 600) { Fonts = FontProviders.CreateDefault(), Scroll = p.Page.Scroll });
        return p;
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(87, 1)]
    [InlineData(174, 2)]
    [InlineData(1000, 3)]
    public void LinksModeIsANavigationOfLinksWithNoSelectionOrPanels(int scroll, int current)
    {
        InteractivePage p = Open(" links");
        Node s = Ix.Id(p, "s");
        p.ScrollElementTo(s, 0, scroll);
        ScrollControlInfo[] parts = [.. p.GetScrollControls(s)];
        Assert.Equal("navigation", parts[0].Role);
        ScrollControlInfo[] links = [.. parts.Where(c => c.Kind == ScrollControlKind.Marker)];
        Assert.All(links, c => { Assert.Equal("link", c.Role); Assert.Null(c.ElementRole); Assert.False(c.ElementHidden); });
        Assert.Equal(current, Array.FindIndex(links, c => c.Current)); // :target-current still follows the scroll; a link has no selected state
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(87, 1)]
    [InlineData(174, 2)]
    [InlineData(1000, 3)]
    public void TabsModeMakesTheCurrentOriginTheOnlyTabpanel(int scroll, int current)
    {
        InteractivePage p = Open(" tabs");
        Node s = Ix.Id(p, "s");
        p.ScrollElementTo(s, 0, scroll);
        ScrollControlInfo[] parts = [.. p.GetScrollControls(s)];
        Assert.Equal("tablist", parts[0].Role);
        ScrollControlInfo[] tabs = [.. parts.Where(c => c.Kind == ScrollControlKind.Marker)];
        Assert.All(tabs, c => { Assert.Equal("tab", c.Role); Assert.Equal("tabpanel", c.ElementRole); });
        Assert.Equal(current, Array.FindIndex(tabs, c => c.Current));
        Assert.Equal(3, tabs.Count(c => c.ElementHidden)); // Chrome lists only the current panel under the container
        Assert.False(tabs[current].ElementHidden);
    }

    [Fact]
    public void LinksIsTheDefaultMode()
    {
        InteractivePage p = Open(string.Empty);
        Assert.Equal("navigation", p.GetScrollControls(Ix.Id(p, "s"))[0].Role);
    }
}
