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

/// <summary>
/// CSS Animations 1 and CSS Transitions 1 on the elements of an inline svg. An animated page at a time is compared with a page that has
/// the values of that time written down, and a list patched frame by frame with a fresh paint.
/// </summary>
public class SvgAnimationTests
{
    private const string Head = "<!DOCTYPE html><body style='margin:0'><style>";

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

    // The page with the values written down and no motion.
    private static byte[] Still(string css, string body) => Fresh(Open(MutableDocument.Parse(Head + css + "</style>" + body)));

    private const string Ring = "<svg width='100' height='100' viewBox='0 0 100 100'><circle id='t' cx='50' cy='50' r='40' fill='none' stroke='black' stroke-width='10' stroke-dasharray='63 189'/></svg>";
    private const string Group = "<svg width='100' height='100' viewBox='0 0 100 100'><g id='t'><rect x='45' y='5' width='10' height='30'/><rect x='45' y='65' width='10' height='15' fill='red'/></g></svg>";
    private const string Box = "<svg width='100' height='100'><rect id='t' x='10' y='10' width='40' height='30' fill='blue'/></svg>";

    public static TheoryData<string, string, string, string> Spinners => new()
    {
        { "turning group", Group, "#t{transform-origin:center;animation:a 1s linear infinite}@keyframes a{to{transform:rotate(360deg)}}", "#t{transform-origin:center;transform:rotate(90deg)}" },
        { "rotate about its own box", Group, "#t{transform-box:fill-box;transform-origin:center;animation:a 1s linear infinite}@keyframes a{to{rotate:360deg}}", "#t{transform-box:fill-box;transform-origin:center;rotate:90deg}" },
        { "running dash offset", Ring, "#t{animation:a 1s linear infinite}@keyframes a{to{stroke-dashoffset:-252}}", "#t{stroke-dashoffset:-63}" },
        { "offset in pixels from the attribute", Ring, "#t{animation:a 1s linear infinite}@keyframes a{from{stroke-dashoffset:40px}to{stroke-dashoffset:0}}", "#t{stroke-dashoffset:30}" },
        { "growing dash", Ring, "#t{animation:a 1s linear infinite}@keyframes a{from{stroke-dasharray:1,250}to{stroke-dasharray:201,50}}", "#t{stroke-dasharray:51 200}" },
        { "stroke colour", Ring, "#t{animation:a 1s linear infinite}@keyframes a{from{stroke:#000}to{stroke:#f00}}", "#t{stroke:rgb(64,0,0)}" },
        { "fill from the attribute", Box, "#t{animation:a 1s linear infinite}@keyframes a{to{fill:#ff0000}}", "#t{fill:rgb(64,0,191)}" },
        { "fill opacity and width", Box, "#t{stroke:black;animation:a 1s linear infinite}@keyframes a{to{fill-opacity:0;stroke-width:9}}", "#t{stroke:black;fill-opacity:.75;stroke-width:3}" },
        { "opacity", Box, "#t{animation:a 1s linear infinite}@keyframes a{to{opacity:0}}", "#t{opacity:.75}" },
        { "radius", Ring, "#t{animation:a 1s linear infinite}@keyframes a{to{r:20px}}", "#t{r:35px}" },
        { "clip-path shape", Box, "#t{clip-path:circle(50%);animation:a 1s linear infinite}@keyframes a{to{clip-path:circle(10%)}}", "#t{clip-path:circle(40%)}" },
        { "shape transform", Box, "#t{animation:a 1s linear infinite}@keyframes a{to{transform:translate(80px,40px) scale(2)}}", "#t{transform:translate(20px,10px) scale(1.25)}" },
    };

    private const string Used = "<svg width='100' height='100'><defs><rect id='t' x='10' y='10' width='20' height='20'/></defs><use href='#t'/><use href='#t' y='40'/></svg>";
    private const string Symbol = "<svg width='100' height='100'><symbol id='s' viewBox='0 0 10 10'><circle id='t' cx='5' cy='5' r='4'/></symbol><use href='#s' width='50' height='50'/></svg>";

    public static TheoryData<string, string, string, string> Referenced => new()
    {
        { "use of defs", Used, "#t{animation:a 1s linear infinite}@keyframes a{to{fill:#ff0000}}", "#t{fill:rgb(64,0,0)}" },
        { "use of a symbol", Symbol, "#t{animation:a 1s linear infinite}@keyframes a{to{fill:#ff0000}}", "#t{fill:rgb(64,0,0)}" },
        { "keyframes in the svg's own sheet", "<svg width='100' height='100'><style>.k{animation:q 1s linear infinite}@keyframes q{to{opacity:0}}</style><rect class='k' width='40' height='40'/></svg>", "", "rect{opacity:.75}" },
    };

    [Theory]
    [MemberData(nameof(Spinners))]
    [MemberData(nameof(Referenced))]
    public void AFrameShowsTheValuesOfItsTimeAndIsPatchedInPlace(string name, string body, string moving, string still)
    {
        InteractivePage page = Open(MutableDocument.Parse(Head + moving + "</style>" + body));
        var painter = new Painter();
        var list = new RetainedDisplayList();
        page.Repaint(painter, list, new PaintOptions(200, 200));
        page.Advance(0);
        page.PatchAnimations(painter, list);
        byte[] start = Pixels(list.Current);
        InputOutcome outcome = page.Advance(250);
        Assert.Equal(InputOutcome.Animated, outcome);
        Assert.True(page.PatchAnimations(painter, list) > 0, name);
        byte[] patched = Pixels(list.Current);
        Assert.False(patched.AsSpan().SequenceEqual(start), name + ": nothing moved");
        Assert.True(patched.AsSpan().SequenceEqual(Fresh(page)), name + ": patched differs from a fresh paint");
        Assert.True(patched.AsSpan().SequenceEqual(Still(still, body)), name + ": not the values of this time");
        Assert.False(list.Damage.IsEmpty, name);
    }

    [Theory]
    [MemberData(nameof(Spinners))]
    public void APageBuiltAtATimeShowsTheSame(string name, string body, string moving, string still)
    {
        var document = MutableDocument.Parse(Head + moving + "</style>" + body);
        InteractivePage page = InteractivePage.Create(document, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 200, ViewportHeight = 200 }, new InteractionOptions { AnimationStartTime = 0 });
        page.Advance(1250);
        Assert.True(Fresh(page).AsSpan().SequenceEqual(Still(still, body)), name);
    }

    [Fact]
    public void AHoverTransitionRunsWithItsEvents()
    {
        const string css = "svg rect{fill:blue;transition:fill 1s linear}.on rect{fill:red}";
        var doc = MutableDocument.Parse(Head + css + "</style><div id=d><svg width='100' height='100'><rect id='t' width='50' height='50'/></svg></div>");
        InteractivePage page = Open(doc);
        var events = new List<string>();
        MutableNode t = Find(doc.Root, "t");
        foreach (string type in (string[])["transitionrun", "transitionstart", "transitionend"])
        {
            page.Events.AddEventListener(page.DocumentTarget, type, e => events.Add(e.Type));
        }

        page.Advance(0);
        Find(doc.Root, "d").SetAttribute("class", "on");
        page.Advance(0);
        page.Advance(500);
        Assert.Equal("rgb(128, 0, 128)", page.GetAnimatedValue(t, "fill"));
        Assert.True(Fresh(page).AsSpan().SequenceEqual(Still("svg rect{fill:rgb(128,0,128)}", "<div><svg width='100' height='100'><rect width='50' height='50'/></svg></div>")));
        page.Advance(1100);
        Assert.Equal(["transitionrun", "transitionstart", "transitionend"], events);
        Assert.False(page.IsAnimating);
        Assert.True(Fresh(page).AsSpan().SequenceEqual(Still("svg rect{fill:red}", "<div><svg width='100' height='100'><rect width='50' height='50'/></svg></div>")));
    }

    [Fact]
    public void TheSvgItselfPassesAnAnimatedFillOn()
    {
        const string css = "svg{fill:blue;transition:all 1s linear}.on{fill:red}";
        var doc = MutableDocument.Parse(Head + css + "</style><svg id=s width='100' height='100'><rect width='50' height='50'/></svg>");
        InteractivePage page = Open(doc);
        page.Advance(0);
        Find(doc.Root, "s").SetAttribute("class", "on");
        page.Advance(0);
        page.Advance(500);
        Assert.True(Fresh(page).AsSpan().SequenceEqual(Still("svg{fill:rgb(128,0,128)}", "<svg width='100' height='100'><rect width='50' height='50'/></svg>")));
    }

    [Fact]
    public void AnimationsStartChangeAndEndByEdits()
    {
        const string css = ".go{animation:a 1s linear infinite}.other{animation:b 1s linear infinite}@keyframes a{to{x:100px}}@keyframes b{to{y:100px}}";
        const string body = "<svg width='200' height='200'><g id='g'><rect id='t' x='0' y='0' width='20' height='20'/></g></svg>";
        var doc = MutableDocument.Parse(Head + css + "</style>" + body);
        InteractivePage page = Open(doc);
        MutableNode t = Find(doc.Root, "t"), g = Find(doc.Root, "g");
        var painter = new Painter();
        var list = new RetainedDisplayList();
        page.Repaint(painter, list, new PaintOptions(200, 200));
        page.Advance(0);
        Assert.False(page.IsAnimating);

        void Check(double x, double y, string what)
        {
            var n = CultureInfo.InvariantCulture;
            byte[] still = Still("", "<svg width='200' height='200'><g><rect x='" + x.ToString(n) + "' y='" + y.ToString(n) + "' width='20' height='20'/></g></svg>");
            Assert.True(Fresh(page).AsSpan().SequenceEqual(still), what);
            page.Repaint(painter, list, new PaintOptions(200, 200));
            Assert.True(Pixels(list.Current).AsSpan().SequenceEqual(still), what + " (retained)");
        }

        page.Advance(100);
        t.SetAttribute("class", "go");
        page.Advance(100);
        Check(0, 0, "started");
        page.Advance(350);
        Check(25, 0, "running");
        Assert.True(page.IsAnimating);
        t.SetAttribute("data-unrelated", "1");
        g.SetAttribute("data-unrelated", "1");
        page.Advance(600);
        Check(50, 0, "after an unrelated edit");
        t.SetAttribute("class", "other");
        page.Advance(600);
        page.Advance(850);
        Check(0, 25, "other animation");
        t.RemoveAttribute("class");
        page.Advance(900);
        Check(0, 0, "ended");
        Assert.False(page.IsAnimating);
        t.SetAttribute("class", "go");
        page.Advance(900);
        page.Advance(1150);
        Check(25, 0, "again");
        t.Remove();
        page.Advance(1200);
        Assert.False(page.IsAnimating);
    }

    // A new element before the drawing renumbers the document's nodes; a new viewport and a new style sheet style the page again.
    [Fact]
    public void ARunningAnimationGoesOnThroughEditsAroundIt()
    {
        const string css = "#t{animation:a 1s linear infinite;transition:opacity 1s linear}@keyframes a{to{x:100px}}";
        var doc = MutableDocument.Parse(Head + css + "</style><div id=d></div><svg id=s width='200' height='20' style='display:block'><rect id='t' width='20' height='20'/></svg>");
        InteractivePage page = Open(doc);
        MutableNode t = Find(doc.Root, "t");
        page.Advance(0);
        page.Advance(250);
        Assert.Equal(25, page.GetBoundingClientRect(t).X, 2);
        Find(doc.Root, "d").AppendChild(doc.CreateElement("span"));
        page.Advance(500);
        Assert.Equal(50, page.GetBoundingClientRect(t).X, 2);
        t.SetAttribute("style", "opacity:0");
        page.Advance(500);
        page.Advance(750);
        Assert.Equal(75, page.GetBoundingClientRect(t).X, 2);
        Assert.Equal("0.75", page.GetAnimatedValue(t, "opacity"));
        page.Resize(300, 300);
        page.Advance(1250);
        Assert.Equal(25, page.GetBoundingClientRect(t).X, 2);
        Assert.Equal("0.25", page.GetAnimatedValue(t, "opacity"));
        MutableNode sheet = doc.CreateElement("style");
        sheet.AppendChild(doc.CreateTextNode("#d{height:5px}"));
        Find(doc.Root, "d").AppendChild(sheet);
        page.Advance(1500);
        Assert.Equal(50, page.GetBoundingClientRect(t).X, 2);
        Find(doc.Root, "s").SetAttribute("style", "display:none");
        page.Advance(1500);
        Assert.False(page.IsAnimating);
        Find(doc.Root, "s").SetAttribute("style", "display:block");
        page.Advance(1500);
        page.Advance(1750);
        Assert.Equal(25, page.GetBoundingClientRect(t).X, 2);
    }

    // A frame in which another element must be painted again: the drawing is painted with it.
    [Fact]
    public void ADrawingMovesInAFrameThatPaintsThePageAgain()
    {
        const string css = "#t{animation:a 1s linear infinite}@keyframes a{to{fill:#f00}}#d{height:20px;animation:b 1s linear infinite}@keyframes b{to{background-color:#0f0}}";
        InteractivePage page = Open(MutableDocument.Parse(Head + css + "</style><div id=d></div>" + Box));
        var painter = new Painter();
        var list = new RetainedDisplayList();
        page.Repaint(painter, list, new PaintOptions(200, 200));
        page.Advance(0);
        for (int i = 1; i < 5; i++)
        {
            Assert.Equal(InputOutcome.Animated | InputOutcome.Relaid, page.Advance(i * 150));
            page.Repaint(painter, list, new PaintOptions(200, 200));
            Assert.True(Pixels(list.Current).AsSpan().SequenceEqual(Fresh(page)), "frame " + i);
        }
    }

    [Fact]
    public void ADrawingThatCannotBeSeenAsksForNoFrame()
    {
        const string css = "#t{animation:a 1s linear infinite}@keyframes a{to{stroke-dashoffset:-252}}";
        foreach (string hidden in (string[])["<div style='visibility:hidden'>" + Ring + "</div>", "<div style='opacity:0'>" + Ring + "</div>", "<div style='margin-top:5000px'>" + Ring + "</div>"])
        {
            InteractivePage page = Open(MutableDocument.Parse(Head + css + "</style>" + hidden));
            var list = new RetainedDisplayList();
            page.Repaint(new Painter(), list, new PaintOptions(200, 200));
            page.Advance(0);
            long version = page.VisualVersion;
            page.Advance(250);
            Assert.Equal(version, page.VisualVersion);
            Assert.NotEqual(0 + 250.0, page.NextAnimationFrameTime);
        }
    }

    [Fact]
    public void ADrawingWithoutMotionGetsNoNodes()
    {
        InteractivePage page = Open(MutableDocument.Parse(Head + "@keyframes a{to{opacity:0}}</style>" + Group));
        Assert.False(page.Page.Styled.HasSvgMotion);
        Assert.False(page.IsAnimating);
    }

    // Animations paused part of the way through; the rectangles and computed values are what Chrome 156 reports for the same markup.
    public static TheoryData<string, string, string, string, string, string?, string?> FromChrome => new()
    {
        { "dash-lcm", "#t{animation:a 1s -500ms linear paused}@keyframes a{from{stroke-dasharray:10}to{stroke-dasharray:20 40}}", "<circle id=t cx=50 cy=50 r=40 />", "t", "10 10 80 80", "stroke-dasharray", "15px, 25px" },
        { "dash-odd", "#t{animation:a 1s -500ms linear paused}@keyframes a{from{stroke-dasharray:1 2 3}to{stroke-dasharray:3 4}}", "<circle id=t cx=50 cy=50 r=40 />", "t", "10 10 80 80", "stroke-dasharray", "2px, 3px, 3px, 2.5px, 2.5px, 3.5px" },
        { "dash-none", "#t{animation:a 1s -250ms linear paused}@keyframes a{to{stroke-dasharray:10 20}}", "<circle id=t cx=50 cy=50 r=40 />", "t", "10 10 80 80", "stroke-dasharray", "none" },
        { "offset-attr", "#t{animation:a 1s -250ms linear paused}@keyframes a{to{stroke-dashoffset:0}}", "<circle id=t cx=50 cy=50 r=40 stroke-dashoffset=40 />", "t", "10 10 80 80", "stroke-dashoffset", "30px" },
        { "fill-none", "#t{animation:a 1s -250ms linear paused}@keyframes a{to{fill:red}}", "<rect id=t width=40 height=30 fill=none />", "t", "0 0 40 30", "fill", "none" },
        { "fill-alpha", "#t{animation:a 1s -500ms linear paused}@keyframes a{from{fill:rgba(0,0,0,0)}to{fill:rgba(255,0,0,1)}}", "<rect id=t width=40 height=30 />", "t", "0 0 40 30", "fill", "rgba(255, 0, 0, 0.5)" },
        { "stroke-none", "#t{animation:a 1s -750ms linear paused}@keyframes a{to{stroke:red}}", "<rect id=t width=40 height=30 />", "t", "0 0 40 30", "stroke", "rgb(255, 0, 0)" },
        { "width-em", "#t{font-size:10px;animation:a 1s -500ms linear paused}@keyframes a{from{stroke-width:1em}to{stroke-width:30px}}", "<rect id=t width=40 height=30 />", "t", "0 0 40 30", "stroke-width", "20px" },
        { "current", "#t{color:lime;animation:a 1s -500ms linear paused}@keyframes a{from{fill:currentColor}to{fill:blue}}", "<rect id=t width=40 height=30 />", "t", "0 0 40 30", "fill", "rgb(0, 128, 128)" },
        { "geom-x", "#t{animation:a 1s -500ms linear paused}@keyframes a{to{x:40px;width:80px}}", "<rect id=t x=10 width=40 height=30 />", "t", "25 0 60 30", "x", "25px" },
        { "geom-r-pct", "#t{animation:a 1s -500ms linear paused}@keyframes a{from{r:10%}to{r:30%}}", "<circle id=t cx=50 cy=50 r=5 />", "t", "10 10 80 80", "r", "20%" },
        { "rot-default-origin", "#t{animation:a 1s -250ms linear paused}@keyframes a{to{transform:rotate(90deg)}}", "<rect id=t x=10 y=10 width=40 height=20 />", "t", "-2.24 13.07 44.61 33.78", null, null },
        { "scale-center", "#t{transform-origin:center;animation:a 1s -500ms linear paused}@keyframes a{to{scale:2}}", "<rect id=t x=10 y=10 width=40 height=20 />", "t", "-35 -35 60 30", null, null },
        { "important", "#t{fill:blue !important;animation:a 1s -500ms linear paused}@keyframes a{to{fill:red}}", "<rect id=t width=40 height=30 />", "t", "0 0 40 30", null, null },
        { "defs-use", "#t{animation:a 1s -500ms linear paused}@keyframes a{to{x:40px}}", "<defs><rect id=t width=10 height=10 /></defs><use id=u href='#t'/>", "u", "20 0 10 10", null, null },
        { "hidden-g", "#t{animation:a 1s -500ms linear paused}@keyframes a{to{visibility:hidden}}", "<g style='display:none'><rect id=t width=10 height=10 /></g>", "t", "0 0 0 0", null, null },
        { "contents-inherit", "#t{animation:a 1s -500ms linear paused}@keyframes a{to{fill:red}}", "<g id=t><rect id=u width=10 height=10 /></g>", "t", "0 0 10 10", null, null },
    };

    [Theory]
    [MemberData(nameof(FromChrome))]
    public void PausedPartWayThroughMatchesChrome(string name, string css, string element, string target, string rect, string? property, string? value)
    {
        var doc = MutableDocument.Parse(Head + css + "</style><svg width='200' height='200' style='display:block'>" + element + "</svg>");
        InteractivePage page = Open(doc);
        page.Advance(0);
        MutableNode node = Find(doc.Root, target);
        Rect r = page.GetBoundingClientRect(node);
        string ours = string.Join(' ', ((double[])[r.X, r.Y, r.Width, r.Height]).Select(v => Math.Round(v, 2).ToString(CultureInfo.InvariantCulture)));
        Assert.True(Near(rect, ours), name + ": " + ours + ", Chrome " + rect);
        if (property is not null)
        {
            Assert.Equal(value, page.GetAnimatedValue(Find(doc.Root, "t"), property));
        }
    }

    private static bool Near(string a, string b) =>
        a.Split(' ').Zip(b.Split(' ')).All(p => Math.Abs(double.Parse(p.First, CultureInfo.InvariantCulture) - double.Parse(p.Second, CultureInfo.InvariantCulture)) <= 0.05);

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
