using System.Linq;
using OneRender.Image;
using OneRender.Interaction;
using OneRender.Painting;
using OneRender.TestSupport;
using RecursiveAI.OneHtml;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// What a scroll container's buttons, marker group and markers expose to an accessibility tree, against the tree Chrome 155 prints
/// (Accessibility.getFullAXTree) for the same pages: roles, names, disabled and selected states, and the order among the container's content.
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
                ScrollControlKind.Marker => c.Current ? " {focusable=true selected=true}" : " {focusable=true}",
                _ => string.Empty,
            };
            lines.Add((c.Kind == ScrollControlKind.Marker ? "  " : string.Empty) + c.Role + " \"" + c.Name + "\"" + state);
        }

        return lines.ToArray();
    }

    private static readonly string[] GroupAt1 = ["tablist \"\"", "  tab \"One\" {focusable=true selected=true}", "  tab \"Two\" {focusable=true}", "  tab \"Three\" {focusable=true}", "  tab \"Four\" {focusable=true}"];

    private static readonly string[] Names = ["One", "Two", "Three", "Four"];

    private static string[] Group(int selected) =>
        ["tablist \"\"", .. Names.Select((n, i) => "  tab \"" + n + "\" {focusable=true" + (i == selected ? " selected=true" : string.Empty) + "}")];

    [Fact]
    public void BeforeTheGroupComesFirstThenTheButtonsAndTheSelectionFollowsTheScroll()
    {
        InteractivePage p = Open("before");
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
    public void AfterTheButtonsComeFirstThenTheGroup()
    {
        InteractivePage p = Open("after");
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
