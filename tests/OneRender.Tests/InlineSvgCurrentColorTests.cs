using System.Globalization;
using System.Linq;
using OneRender.Image;
using OneRender.Interaction;
using OneRender.Layout;
using OneRender.Painting;
using OneRender.TestSupport;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace OneRender.Tests;

// A transition or animation of `color` above an inline svg: what paints with currentColor shows the colour of the moment
// (CSS Color 4 section 4.4), so a picture at any time equals a page written with that colour.
public class InlineSvgCurrentColorTests
{
    private const string Head = "<!DOCTYPE html><body style='margin:0'><style>a{display:block;color:rgb(0,0,0)}svg{display:block}";

    // Each way of painting with the current colour, and beside it parts that keep their own.
    private const string Icon =
        "<svg width='100' height='40' fill='currentColor'>"
        + "<rect id='plain' width='10' height='40'/>"
        + "<rect id='attr' x='10' width='10' height='40' fill='red' stroke='currentColor' stroke-width='4'/>"
        + "<rect id='css' x='20' width='10' height='40' style='fill:currentcolor'/>"
        + "<g color='blue'><rect id='attrown' x='30' width='10' height='40'/></g>"
        + "<rect id='cssown' x='40' width='10' height='40' style='color:green'/>"
        + "<defs><linearGradient id='g'><stop id='stop' stop-color='currentColor'/></linearGradient><rect id='used' x='60' width='10' height='40'/></defs>"
        + "<rect id='grad' x='50' width='10' height='40' fill='url(#g)'/>"
        + "<use id='use' href='#used'/>"
        + "<g fill='blue'><rect id='blue' x='70' width='10' height='40'/></g></svg>";

    private const string OwnColour = "<svg width='20' height='10' style='color:green' fill='currentColor'><rect width='10' height='10'/></svg>"
        + "<svg width='20' height='10' color='red' fill='currentColor'><rect width='10' height='10'/></svg>";

    private const string NoCurrentColour = "<svg width='20' height='10'><rect width='10' height='10' fill='purple'/></svg>";

    private static InteractivePage Open(MutableDocument doc) =>
        InteractivePage.Create(doc, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 200, ViewportHeight = 200 }, new InteractionOptions { AnimationStartTime = 0 });

    private static byte[] Pixels(DisplayList list) =>
        DisplayListRasterizer.Render(list, 200, 200, new RasterOptions { Background = PaintColor.White }).Pixels;

    private static byte[] Fresh(InteractivePage page)
    {
        var list = new DisplayList();
        new Painter().Paint(page.Page.Fragments, list, new PaintOptions(200, 200));
        return Pixels(list);
    }

    private static string Rgb(int r, int g, int b) => string.Create(CultureInfo.InvariantCulture, $"rgb({r}, {g}, {b})");

    private static byte[] Still(string css, string body, int r, int g) =>
        Fresh(Open(MutableDocument.Parse(Head + css + "#a{color:" + Rgb(r, g, 0) + "}</style>" + body)));

    private sealed class Screen(InteractivePage page)
    {
        private readonly Painter _painter = new();
        private readonly RetainedDisplayList _list = new();

        public InteractivePage Page => page;

        public void Paint() => page.Repaint(_painter, _list, new PaintOptions(200, 200));

        public void Shows(byte[] still, string what)
        {
            Assert.True(Fresh(page).AsSpan().SequenceEqual(still), what);
            Paint();
            Assert.True(Pixels(_list.Current).AsSpan().SequenceEqual(still), what + " (retained)");
        }
    }

    [Fact]
    public void ATransitionAboveFadesWhatPaintsWithTheCurrentColourAndNothingElse()
    {
        const string css = "a{transition:color 1s linear}a.on{color:rgb(200,100,0)}";
        string others = string.Concat(Enumerable.Repeat(NoCurrentColour, 3)) + Icon.Replace("<svg ", "<svg id='outside' ", StringComparison.Ordinal);
        string body = "<div><a id='a'><span style='display:block'>" + Icon + OwnColour + NoCurrentColour + "</span></a></div>" + others;
        var doc = MutableDocument.Parse(Head + css + "</style>" + body);
        var screen = new Screen(Open(doc));
        InteractivePage page = screen.Page;
        MutableNode a = Find(doc.Root, "a");
        screen.Paint();
        page.Advance(0);

        void At(double time, int r, int g)
        {
            page.Advance(time);
            screen.Shows(Still(css.Replace("transition", "x-transition", StringComparison.Ordinal), body, r, g), "at " + time.ToString(CultureInfo.InvariantCulture));
        }

        a.SetAttribute("class", "on");
        At(0, 0, 0);
        int made = page.Page.Styled.SvgRemakes;
        At(250, 50, 25);

        // One drawing under the link says currentColor and follows; the one outside it and those without make nothing again.
        // (The drawings with a colour of their own say currentColor too, and their colour has not changed.)
        Assert.Equal(made + 1, page.Page.Styled.SvgRemakes);
        At(500, 100, 50);

        // Turned round half way: back over the part already covered, in that part of the time.
        a.RemoveAttribute("class");
        At(500, 100, 50);
        At(750, 50, 25);
        At(1100, 0, 0);
        Assert.False(page.IsAnimating);

        a.SetAttribute("class", "on");
        At(1100, 0, 0);
        At(1600, 100, 50);
        Find(doc.Root, "a").SetAttribute("data-unrelated", "1");
        At(1850, 150, 75);
        At(2200, 200, 100);
        At(3000, 200, 100);
        Assert.False(page.IsAnimating);
        made = page.Page.Styled.SvgRemakes;
        page.Advance(3100);
        Assert.Equal(made, page.Page.Styled.SvgRemakes);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AnAnimationAboveReachesADrawingAlsoInAShadowTree(bool shadow)
    {
        const string css = "#a{animation:c 1s linear forwards}@keyframes c{from{color:rgb(0,0,0)}to{color:rgb(200,100,0)}}";
        string body = shadow
            ? "<a id='a'><div><template shadowrootmode='open'><style>svg{display:block}</style><div>" + Icon + "</div></template></div></a>"
            : "<a id='a'><div><div>" + Icon + "</div></div></a>";
        var screen = new Screen(Open(MutableDocument.Parse(Head + css + "</style>" + body)));
        screen.Paint();
        foreach ((double time, int r, int g) in new[] { (0.0, 0, 0), (250.0, 50, 25), (750.0, 150, 75), (1500.0, 200, 100), (1600.0, 200, 100) })
        {
            screen.Page.Advance(time);
            screen.Shows(Still(string.Empty, body, r, g), "at " + time.ToString(CultureInfo.InvariantCulture));
        }
    }

    [Fact]
    public void ATransitionOnTheDrawingItselfFadesIt()
    {
        const string css = "#a svg{transition:color 1s linear}#a.on svg{color:rgb(200,100,0)}";
        const string body = "<a id='a'>" + Icon + "</a>";
        var doc = MutableDocument.Parse(Head + css + "</style>" + body);
        var screen = new Screen(Open(doc));
        screen.Paint();
        screen.Page.Advance(0);
        Find(doc.Root, "a").SetAttribute("class", "on");
        screen.Page.Advance(0);
        screen.Page.Advance(500);
        screen.Shows(Still(string.Empty, body, 100, 50), "half way");
        screen.Page.Advance(1200);
        screen.Shows(Still(string.Empty, body, 200, 100), "at the end");
    }

    [Fact]
    public void ADrawingThatCannotBeSeenAsksForNoFrames()
    {
        const string css = "#a{margin-top:900px;width:100px;transition:color 1s linear}#a.on{color:rgb(200,100,0)}";
        var doc = MutableDocument.Parse(Head + css + "</style><a id='a'>" + Icon + "</a>");
        var screen = new Screen(Open(doc));
        screen.Paint();
        screen.Page.Advance(0);
        Find(doc.Root, "a").SetAttribute("class", "on");
        screen.Page.Advance(0);
        long version = screen.Page.VisualVersion;
        screen.Page.Advance(250);
        Assert.Equal(version, screen.Page.VisualVersion);
        Assert.True(screen.Page.NextAnimationFrameTime >= 1000);
    }

    // The values Chrome gives for the same page half way through the animation.
    [Fact]
    public void TheElementsInsideAnswerWithTheColourOfTheMoment()
    {
        const string css = "#a{animation:c 1s linear forwards}@keyframes c{from{color:rgb(0,0,0)}to{color:rgb(200,100,0)}}";
        var doc = MutableDocument.Parse(Head + css + "</style><a id='a'>" + Icon.Replace("<svg ", "<svg id='s' ", StringComparison.Ordinal) + "</a>");
        InteractivePage page = Open(doc);
        page.Advance(0);
        page.Advance(500);
        string now = Rgb(100, 50, 0);
        string? Value(string id, string property) => page.GetAnimatedValue(Find(doc.Root, id), property);

        foreach (string id in new[] { "s", "plain", "css", "use", "used" })
        {
            Assert.Equal(now, Value(id, "color"));
            Assert.Equal(now, Value(id, "fill"));
        }

        Assert.Equal(now, Value("attr", "stroke"));
        Assert.Equal(now, Value("stop", "stop-color"));
        Assert.Null(Value("attr", "fill"));
        Assert.Null(Value("blue", "fill"));
        Assert.Null(Value("plain", "stroke"));
        Assert.Null(Value("plain", "flood-color"));
        Assert.Null(Value("attrown", "color"));
        Assert.Null(Value("attrown", "fill"));
        Assert.Null(Value("cssown", "color"));
        Assert.Null(Value("cssown", "fill"));
    }

    private static MutableNode Find(MutableNode n, string id)
    {
        if (n.Kind == NodeKind.Element && n.GetAttribute("id") == id)
        {
            return n;
        }

        for (MutableNode c = n.FirstChild; !c.IsNull; c = c.NextSibling)
        {
            MutableNode f = Find(c, id);
            if (!f.IsNull)
            {
                return f;
            }
        }

        return default;
    }
}
