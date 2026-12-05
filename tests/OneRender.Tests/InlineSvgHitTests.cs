using OneRender.Image;
using OneRender.Interaction;
using RecursiveAI.OneHtml;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// The shapes of an inline svg are targets of hit tests and events (SVG 2 §15.6, <c>pointer-events</c>), and the text in them is drawn
/// with the packaged fonts.
/// </summary>
public class InlineSvgHitTests
{
    private static InteractivePage Page(string svg, string css = "") => Ix.Page("<div id=wrap style='position:absolute;left:0;top:0'>" + svg + "</div>", 400, 300, css);

    private static string At(InteractivePage p, double x, double y) => Ix.At(p, x, y);

    [Fact]
    public void AClickInsideARectTargetsTheRectAndPropagatesThroughTheSvgAndItsAncestors()
    {
        InteractivePage p = Page("<svg id=s width=200 height=100><rect id=r x=10 y=10 width=50 height=50 fill='#c00'/></svg>");
        Assert.Equal("r", At(p, 20, 20));
        Assert.Equal("s", At(p, 100, 80)); // empty svg area: the svg itself
        Assert.Equal("s", At(p, 5, 5));

        var log = new List<string>();
        foreach (string id in new[] { "r", "s", "wrap" })
        {
            Ix.Record(p, log, EventTarget.Of(Ix.Id(p, id)), id, false, "click");
            Ix.Record(p, log, EventTarget.Of(Ix.Id(p, id)), id + "-cap", true, "click");
        }

        p.HandlePointer(Ix.Down(20, 20, 1));
        p.HandlePointer(Ix.Up(20, 20, 2));
        Assert.Equal(["click@wrap-cap", "click@s-cap", "click@r-cap*", "click@r*", "click@s", "click@wrap"], log);
    }

    [Fact]
    public void HoverReachesTheShapeAndItsAncestors()
    {
        InteractivePage p = Page("<svg id=s width=200 height=100><g id=g><rect id=r x=10 y=10 width=50 height=50 fill='#c00'/></g></svg>", "rect:hover{fill:#0c0}");
        p.HandlePointer(Ix.Move(20, 20, 1));
        Assert.Equal("r", Ix.IdOf(p.HoveredElement));
    }

    [Fact]
    public void TheFillAndStrokeRegionsFollowPointerEventsVisibilityAndPaint()
    {
        string svg = "<svg width=300 height=100 viewBox='0 0 300 100'>" +
            "<rect id=nofill x=0 y=0 width=40 height=40 fill=none stroke='#000' stroke-width=10 />" +             // visiblePainted: only the stroke
            "<rect id=all x=50 y=0 width=40 height=40 fill=none pointer-events=all />" +                           // all: the fill region even unpainted
            "<rect id=none x=100 y=0 width=40 height=40 pointer-events=none />" +
            "<rect id=hidden x=150 y=0 width=40 height=40 visibility=hidden />" +
            "<rect id=hiddenall x=200 y=0 width=40 height=40 visibility=hidden pointer-events=fill />" +          // fill needs no visibility
            "<rect id=bbox x=250 y=0 width=40 height=40 fill=none pointer-events=bounding-box /></svg>";
        InteractivePage p = Page(svg);
        Assert.NotEqual("nofill", At(p, 20, 20)); // inside the fill-none rect only the stroke counts
        Assert.Equal("nofill", At(p, 0, 20)); // on the stroke
        Assert.Equal("all", At(p, 70, 20));
        Assert.NotEqual("none", At(p, 120, 20));
        Assert.NotEqual("hidden", At(p, 170, 20));
        Assert.Equal("hiddenall", At(p, 220, 20));
        Assert.Equal("bbox", At(p, 270, 20));
    }

    [Fact]
    public void StrokeOnlyShapesAreHitOnTheirStrokeWidth()
    {
        InteractivePage p = Page("<svg width=200 height=100><line id=l x1=10 y1=50 x2=150 y2=50 stroke=black stroke-width=10 /><circle id=c cx=100 cy=50 r=30 fill=none stroke=red stroke-width=4 /></svg>");
        Assert.Equal("l", At(p, 30, 53));
        Assert.NotEqual("l", At(p, 30, 60));
        Assert.Equal("c", At(p, 100, 20)); // on the circle's stroke, above the line
        Assert.Equal("l", At(p, 100, 52)); // inside the circle: the unfilled circle does not catch it, the line does
    }

    [Fact]
    public void TransformsViewBoxAndNestedGroupsMapThePoint()
    {
        // viewBox 100 x 50 into 200 x 100: scale 2. The rect is at (10,10)-(30,30) in user space, moved by translate(20,0) and rotated.
        InteractivePage p = Page("<svg width=200 height=100 viewBox='0 0 100 50'><g transform='translate(20 0)'><g><rect id=r x=10 y=10 width=20 height=20 /></g></g>" +
            "<g transform='rotate(90 70 20)'><rect id=q x=60 y=10 width=20 height=40 /></g></svg>");
        Assert.Equal("r", At(p, 2 * 35, 2 * 20));
        Assert.NotEqual("r", At(p, 2 * 25, 2 * 20)); // left of the translated rect
        // q is 20 wide, 40 tall at (60,10); rotated 90 degrees about (70,20) it spans x 40..80, y 10..30.
        Assert.Equal("q", At(p, 2 * 55, 2 * 15));
        Assert.NotEqual("q", At(p, 2 * 65, 2 * 40));
    }

    [Fact]
    public void ThePreserveAspectRatioLetterboxIsNotOnTheShape()
    {
        // A square viewBox in a 200 x 100 box is centered: the user space occupies x 50..150.
        InteractivePage p = Page("<svg id=s width=200 height=100 viewBox='0 0 100 100'><rect id=r x=0 y=0 width=100 height=100 /></svg>");
        Assert.Equal("r", At(p, 100, 50));
        Assert.Equal("s", At(p, 20, 50));
    }

    [Fact]
    public void UseTargetsTheUseElement()
    {
        InteractivePage p = Page("<svg width=200 height=100><defs><rect id=src width=30 height=30 /></defs><use id=u href='#src' x=100 y=20 /></svg>");
        Assert.Equal("u", At(p, 110, 30));
        Assert.Equal("svg", At(p, 10, 30));
    }

    [Fact]
    public void TextAndTspansAreTargets()
    {
        InteractivePage p = Page("<svg width=300 height=100 font-size=20 font-family='sans-serif'><text id=t x=10 y=40>Hello <tspan id=ts>world</tspan></text>" +
            "<text id=m x=200 y=80 text-anchor=middle>mid</text></svg>");
        Assert.Equal("t", At(p, 15, 35));
        Assert.Equal("ts", At(p, 100, 35));
        Assert.Equal("m", At(p, 200, 75));
        Assert.NotEqual("t", At(p, 15, 80));
    }

    [Fact]
    public void ARestyleThatChangesAShapeMovesTheTarget()
    {
        InteractivePage p = Page("<svg id=s width=200 height=100><rect id=r x=10 y=10 width=50 height=50 /></svg>", ".gone{display:none}");
        Assert.Equal("r", At(p, 20, 20));
        p.AddClass(Ix.Id(p, "r"), "gone");
        Assert.Equal("s", At(p, 20, 20));
        p.RemoveClass(Ix.Id(p, "r"), "gone");
        Assert.Equal("r", At(p, 20, 20));
    }

    [Fact]
    public void ABarChartLikeD3MakesGetsPerBarTargetsAndAxisLabelsThatDraw()
    {
        const string chart =
            "<svg id=chart width=240 height=120 viewBox='0 0 240 120'>" +
            "<g transform='translate(30,10)'>" +
            "<g class=axis transform='translate(0,90)' fill=none font-size=10 font-family=sans-serif text-anchor=middle>" +
            "<path class=domain stroke=currentColor d='M0.5,6V0.5H180.5V6'/>" +
            "<g class=tick transform='translate(30.5,0)'><line stroke=currentColor y2=6 /><text id=la fill=currentColor y=9 dy='0.71em'>MMMM</text></g>" +
            "<g class=tick transform='translate(90.5,0)'><line stroke=currentColor y2=6 /><text id=lb fill=currentColor y=9 dy='0.71em'>MMMM</text></g>" +
            "</g>" +
            "<rect id=b1 class=bar x=10 y=30 width=40 height=60 fill=steelblue />" +
            "<rect id=b2 class=bar x=70 y=10 width=40 height=80 fill=steelblue />" +
            "</g></svg>";
        InteractivePage p = Page(chart);
        Assert.Equal("b1", At(p, 30 + 30, 10 + 60));
        Assert.Equal("b2", At(p, 30 + 90, 10 + 50));
        Assert.Equal("chart", At(p, 30 + 60, 10 + 20)); // between the bars

        RgbaImage img = HtmlRender.ToImage(
            "<!DOCTYPE html><html><body style='margin:0'>" + chart + "</body></html>", new HtmlRenderOptions { Width = 240, Height = 120 });
        // The labels are 10 px text centered at x = 30 + 30.5 and 30 + 90.5, baseline about 10 + 90 + 9 + 7 below the axis.
        Assert.True(Ink(img, 45, 110, 77, 120) > 20, "first label has ink");
        Assert.True(Ink(img, 105, 110, 137, 120) > 20, "second label has ink");
        Assert.Equal(0, Ink(img, 150, 110, 230, 120));
    }

    [Fact]
    public void SvgTextDrawsInTheImageBackend()
    {
        RgbaImage img = HtmlRender.ToImage(
            "<!DOCTYPE html><html><body style='margin:0'><svg width=100 height=40><text x=5 y=28 font-size=24 font-family='Liberation Serif'>Hi</text>" +
            "<text x=60 y=28 font-size=24 font-family=monospace>H</text></svg></body></html>",
            new HtmlRenderOptions { Width = 100, Height = 40 });
        Assert.True(Ink(img, 5, 8, 35, 30) > 40);
        Assert.True(Ink(img, 60, 8, 80, 30) > 20);
    }

    [Fact]
    public void ElementsInsideAnSvgHaveBoundingClientRects()
    {
        InteractivePage p = Page("<svg id=s width=200 height=100 viewBox='0 0 100 50'><g id=g transform='translate(10 5)'><rect id=r x=10 y=10 width=20 height=20 /><circle id=c cx=60 cy=20 r=10 /></g></svg>");
        Layout.Rect r = p.Layout.GetBoundingClientRect(Ix.Id(p, "r"));
        Assert.Equal((40, 30, 40, 40), (r.X, r.Y, r.Width, r.Height)); // (10+10, 5+10) in user units, scaled by 2
        Layout.Rect g = p.Layout.GetBoundingClientRect(Ix.Id(p, "g"));
        Assert.Equal(40, g.X);
        Assert.Equal(30, g.Y);
        Assert.Equal(2 * 60, g.Width, 0.5); // 20 .. 80 user units across both shapes
    }

    // SVG 2 section 10.4 (geometry properties) and CSS Transforms 1 section 2: these CSS declarations drive painting and hit testing like the attributes.
    [Theory]
    [InlineData("<rect id=r style='width:20px;height:20px;fill:#00ff00' />")]
    [InlineData("<rect id=r width=20 height=20 style='fill:#00ff00;transform:scaleY(-1) translate(0px,-20px)' />")]
    [InlineData("<rect id=r style='width:10px;height:20px;fill:#00ff00;transform:translate(5px,0px) rotate(0deg)' />")]
    [InlineData("<rect id=r class=g />")]
    [InlineData("<circle id=r class=c />")]
    [InlineData("<rect id=r width=3 height=3 x=30 y=30 style='x:0;y:0;width:20px;height:20px;fill:#00ff00' />")]
    public void CssGeometryAndTransformPaintAndHit(string shape)
    {
        string css = ".g{width:20px;height:20px;fill:#00ff00}.c{cx:10px;cy:10px;r:10px;fill:#00ff00}";
        string html = "<!DOCTYPE html><html><head><style>" + css + "</style></head><body style='margin:0'><svg id=s width=40 height=40 viewBox='0 0 40 40' style='display:block'>" + shape + "</svg></body></html>";
        RgbaImage img = HtmlRender.ToImage(html, new HtmlRenderOptions { Width = 40, Height = 40 });
        int o = ((10 * img.Width) + 10) * 4;
        Assert.True(img.Pixels[o] == 0 && img.Pixels[o + 1] == 255, shape);
        InteractivePage p = InteractivePage.Create(html, new HtmlPageOptions(OneRender.Image.FontProviders.CreateDefault()) { ViewportWidth = 40, ViewportHeight = 40 });
        Assert.Equal("r", Ix.IdOf(p.ElementFromPoint(10, 10)));
        Assert.Equal("s", Ix.IdOf(p.ElementFromPoint(35, 35)));
    }

    // The number of clearly dark pixels in a box.
    private static int Ink(RgbaImage img, int x0, int y0, int x1, int y1)
    {
        int n = 0;
        for (int y = y0; y < y1 && y < img.Height; y++)
        {
            for (int x = x0; x < x1 && x < img.Width; x++)
            {
                int o = ((y * img.Width) + x) * 4;
                if (img.Pixels[o] + img.Pixels[o + 1] + img.Pixels[o + 2] < 3 * 140)
                {
                    n++;
                }
            }
        }

        return n;
    }
}
