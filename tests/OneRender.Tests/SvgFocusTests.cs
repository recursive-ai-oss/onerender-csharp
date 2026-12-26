using System.Linq;
using OneRender.Image;
using OneRender.Interaction;
using OneRender.Painting;
using RecursiveAI.OneHtml;
using Xunit;

namespace OneRender.Tests;

/// <summary>Elements of an inline svg take focus as HTML elements do (HTML §6.6.3; SVG 2 §16.2 links).</summary>
public class SvgFocusTests
{
    private const string Svg =
        "<svg width=200 height=100>" +
        "<a id=link href='#x'><rect x=0 y=0 width=40 height=40 /></a>" +
        "<a id=old xlink:href='#y'><rect x=50 y=0 width=40 height=40 /></a>" +
        "<rect id=tab tabindex=0 x=100 y=0 width=40 height=40 />" +
        "<rect id=script tabindex=-1 x=150 y=0 width=40 height=40 />" +
        "<a id=plain><rect id=inplain x=0 y=50 width=40 height=40 /></a>" +
        "</svg>";

    private static InteractivePage Page(string body, string css = "") => Ix.Page("<div style='position:absolute;left:0;top:0'>" + body + "</div>", 400, 300, css);

    private static string Focused(InteractivePage p) => Ix.IdOf(p.FocusedElement);

    [Theory]
    [InlineData("link", true)]
    [InlineData("old", true)]
    [InlineData("tab", true)]
    [InlineData("script", true)]
    [InlineData("plain", false)]
    [InlineData("inplain", false)]
    public void AScriptFocusesLinksAndElementsWithATabIndex(string id, bool takes)
    {
        InteractivePage p = Page(Svg);
        p.Focus(Ix.Id(p, id));
        Assert.Equal(takes ? id : "(none)", Focused(p));
    }

    [Theory]
    [InlineData(10, 10, "link")]
    [InlineData(60, 10, "old")]
    [InlineData(110, 10, "tab")]
    [InlineData(160, 10, "script")]
    [InlineData(10, 60, "(none)")]
    public void APressOnAShapeFocusesWhatHoldsIt(double x, double y, string id)
    {
        InteractivePage p = Page(Svg);
        p.HandlePointer(Ix.Down(x, y, 1));
        Assert.Equal(id, Focused(p));
    }

    [Fact]
    public void TabGoesThroughSvgAndHtmlElementsInTheDocumentsOrder()
    {
        InteractivePage p = Page("<button id=before>b</button>" + Svg + "<button id=after>a</button><svg width=10 height=10><rect id=first tabindex=2 width=5 height=5 /></svg>");
        Assert.Equal(["first", "before", "link", "old", "tab", "after"], p.GetTabOrder().Select(n => Ix.IdOf(n)));

        var reached = new List<string>();
        for (int i = 0; i < 6; i++)
        {
            p.HandleKey(Ix.Key("Tab"));
            reached.Add(Focused(p));
        }

        Assert.Equal(["first", "before", "link", "old", "tab", "after"], reached);
    }

    [Fact]
    public void EnterOnAnSvgLinkClicksItOnce()
    {
        InteractivePage p = Page(Svg);
        var log = new List<string>();
        foreach (string id in new[] { "link", "old", "tab" })
        {
            Ix.Record(p, log, EventTarget.Of(Ix.Id(p, id)), id, false, "click");
        }

        foreach (string id in new[] { "link", "old", "tab" })
        {
            p.Focus(Ix.Id(p, id));
            p.HandleKey(Ix.Key("Enter"));
            p.HandleKey(Ix.Key("Enter") with { Repeat = true });
            p.HandleKey(Ix.Key("Enter", down: false));
        }

        Assert.Equal(["click@link*", "click@old*"], log);
    }

    [Fact]
    public void FocusEventsFireAndTheRingFollowsTheKeyboard()
    {
        InteractivePage p = Page(Svg, "rect{fill:#f00}a:focus-visible rect{fill:#00f}");
        var log = new List<string>();
        Ix.Record(p, log, EventTarget.Of(Ix.Id(p, "link")), "link", false, "focus", "focusin", "blur", "focusout");
        p.HandleKey(Ix.Key("Tab"));
        Assert.Equal("link", Focused(p));
        Assert.Equal((0, 255), RedAndBlue(p, 20, 20));
        p.Blur();
        p.HandlePointer(Ix.Down(10, 10, 1));
        p.HandlePointer(Ix.Up(10, 10, 2));
        Assert.Equal("link", Focused(p));
        Assert.Equal((255, 0), RedAndBlue(p, 20, 20));
        p.Blur();
        Assert.Equal(["focus@link*", "focusin@link*", "blur@link*", "focusout@link*", "focus@link*", "focusin@link*", "blur@link*", "focusout@link*"], log);
    }

    [Theory]
    [InlineData("<svg width=50 height=50 style='display:none'><a id=t href=#><rect width=5 height=5 /></a></svg>", false)]
    [InlineData("<svg width=50 height=50><g style='display:none'><a id=t href=#><rect width=5 height=5 /></a></g></svg>", false)]
    [InlineData("<svg width=50 height=50><defs><a id=t href=#><rect width=5 height=5 /></a></defs></svg>", false)]
    [InlineData("<svg width=50 height=50><a id=t href=# style='visibility:hidden'><rect width=5 height=5 /></a></svg>", false)]
    [InlineData("<svg width=50 height=50 style='visibility:hidden'><a id=t href=# style='visibility:visible'><rect width=5 height=5 /></a></svg>", true)]
    [InlineData("<div inert><svg width=50 height=50><a id=t href=#><rect width=5 height=5 /></a></svg></div>", false)]
    [InlineData("<svg width=50 height=50 tabindex=0 id=t></svg>", true)]
    public void OnlyWhatTheSvgShowsTakesFocus(string body, bool takes)
    {
        InteractivePage p = Page(body);
        p.Focus(Ix.Id(p, "t"));
        Assert.Equal(takes ? "t" : "(none)", Focused(p));
    }

    [Fact]
    public void FocusRestylesTheShapeAndHidingItTakesTheFocusAway()
    {
        InteractivePage p = Page(Svg, "rect{fill:#f00}#tab:focus{fill:#00f}.gone #tab{display:none}");
        Assert.Equal((255, 0), RedAndBlue(p, 120, 20));
        p.Focus(Ix.Id(p, "tab"));
        Assert.Equal((0, 255), RedAndBlue(p, 120, 20));
        p.Blur();
        Assert.Equal((255, 0), RedAndBlue(p, 120, 20));
    }

    [Fact]
    public void FocusScrollsToAnSvgElementOutOfView()
    {
        InteractivePage p = Ix.Page("<div style='height:1000px'></div><svg width=50 height=200><a id=t href=#><rect y=150 width=40 height=40 /></a></svg><div style='height:1000px'></div>", 400, 300);
        p.Focus(Ix.Id(p, "t"));
        var box = p.Layout.GetBoundingClientRect(Ix.Id(p, "t"));
        Assert.InRange(box.Y, 0, 300 - box.Height);
    }

    private static (int Red, int Blue) RedAndBlue(InteractivePage p, int x, int y)
    {
        var list = new DisplayList();
        p.Page.Paint(list);
        RgbaImage image = DisplayListRasterizer.Render(list, 200, 100);
        int o = ((y * image.Width) + x) * 4;
        return (image.Pixels[o], image.Pixels[o + 2]);
    }
}
