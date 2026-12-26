using System.Globalization;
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
        { "shape transform", Box, "#t{animation:a 1s linear infinite}@keyframes a{to{transform:translate(80px,40px) scale(2)}}", "#t{transform:translate(20px,10px) scale(1.25)}" },
    };

    [Theory]
    [MemberData(nameof(Spinners))]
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
