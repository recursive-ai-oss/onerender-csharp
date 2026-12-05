using System.Linq;
using System.Text;
using OneRender.Image;
using OneRender.Interaction;
using OneRender.Painting;
using OneRender.Style;
using OneRender.TestSupport;
using OneRender.Tests.Support;
using OneRender.Tree;
using RecursiveAI.OneHtml;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// CSS Motion Path 1: parsing and computed values, the position and rotation an element takes on a path, the url() form, the
/// transform order, interpolation, and a running offset animation that allocates nothing.
/// </summary>
public class MotionPathTests
{
    private const string Head = "<!DOCTYPE html><html><head><style>body{margin:0}</style></head><body>";

    private static string Computed(string css, string property)
    {
        Pipeline p = Pipeline.FromHtml("<style>#t{" + css + "}</style><div id=t></div>", userAgentSheet: true);
        for (int i = 0; i < p.Styled.Count; i++)
        {
            var n = new StyledNode(p.Styled, i);
            if (n.Kind == StyledNodeKind.Element && n.TagName == "div")
            {
                Assert.True(Properties.TryGet(property, out PropertyId pid));
                return ComputedValueText.Get(pid, in n.Values);
            }
        }

        throw new InvalidOperationException("no div");
    }

    private static RgbaImage Render(string body, int w = 200, int h = 200) =>
        HtmlRender.ToImage(Head + body, new HtmlRenderOptions { Width = w, Height = h });

    private static bool IsGreen(RgbaImage img, int x, int y)
    {
        int o = ((y * img.Width) + x) * 4;
        return img.Pixels[o] < 40 && img.Pixels[o + 1] > 100 && img.Pixels[o + 2] < 40;
    }

    private static bool IsWhite(RgbaImage img, int x, int y)
    {
        int o = ((y * img.Width) + x) * 4;
        return img.Pixels[o] > 240 && img.Pixels[o + 1] > 240 && img.Pixels[o + 2] > 240;
    }

    // ------------------------------------------------------------------ parsing and computed values

    [Theory]
    [InlineData("none", "none")]
    [InlineData("path('M 0 0 L 10 10')", "path(\"M 0 0 L 10 10\")")]
    [InlineData("ray(45deg closest-side)", "ray(45deg closest-side)")]
    [InlineData("ray(0deg sides contain)", "ray(0deg sides contain)")]
    [InlineData("circle(40px at 10px 20px)", "circle(40px at 10px 20px)")]
    public void OffsetPathParsesAndSerializes(string written, string expected) =>
        Assert.Equal(expected, Computed("offset-path:" + written, "offset-path"));

    [Theory]
    [InlineData("ray()")]
        [InlineData("ray(45deg closest-side closest-side)")]
    [InlineData("path('')")]
    [InlineData("path('M 0')")]
    [InlineData("circle(-5px)")]
    [InlineData("margin-box")]
    [InlineData("polygon()")]
    public void AnInvalidOffsetPathIsDropped(string written) =>
        Assert.Equal("none", Computed("offset-path:" + written, "offset-path"));

    [Fact]
    public void ShorthandSetsEveryLonghand()
    {
        const string Css = "offset: 10px 30px path('M 0 0 L 100 0') 25% auto 45deg / 5px 6px";
        Assert.Equal("path(\"M 0 0 L 100 0\")", Computed(Css, "offset-path"));
        Assert.Equal("25%", Computed(Css, "offset-distance"));
        Assert.Equal("auto 45deg", Computed(Css, "offset-rotate"));
        Assert.Equal("10px 30px", Computed(Css, "offset-position"));
        Assert.Equal("5px 6px", Computed(Css, "offset-anchor"));
    }

    [Fact]
    public void InitialValuesAreNormalAutoAndZero()
    {
        Assert.Equal("normal", Computed("", "offset-position"));
        Assert.Equal("auto", Computed("", "offset-anchor"));
        Assert.Equal("auto", Computed("", "offset-rotate"));
        Assert.Equal("0px", Computed("", "offset-distance"));
        Assert.Equal("none", Computed("", "offset-path"));
    }

    [Fact]
    public void ShorthandNoneResetsTheLonghands()
    {
        Assert.Equal("none", Computed("offset:none", "offset-path"));
        Assert.Equal("auto", Computed("offset:none", "offset-anchor"));
        Assert.Equal("0px", Computed("offset:none", "offset-distance"));
    }

    // ------------------------------------------------------------------ geometry

    // A 20x20 green box with its anchor at its top-left corner, moved along a horizontal path of length 100 (relative to the box).
    private static string Box(string css) =>
        "<div style=\"position:absolute;left:0;top:0;width:20px;height:20px;background:#0a0;offset-anchor:0 0;" + css + "\"></div>";

    [Fact]
    public void DistanceMovesTheAnchorAlongThePath()
    {
        RgbaImage img = Render(Box("offset-path:path('M 0 50 L 100 50');offset-distance:50%"));
        Assert.True(IsGreen(img, 55, 55));
        Assert.True(IsWhite(img, 45, 55));
        Assert.True(IsWhite(img, 75, 55));
        Assert.True(IsWhite(img, 55, 40));
    }

    [Fact]
    public void ALengthDistanceBeyondAnOpenPathClamps()
    {
        RgbaImage img = Render(Box("offset-path:path('M 0 50 L 100 50');offset-distance:500px"));
        Assert.True(IsGreen(img, 105, 55));
        Assert.True(IsWhite(img, 125, 55));
    }

    [Fact]
    public void ADistanceBeyondAClosedPathWraps()
    {
        // The square has length 400; 450px is 50px past the start, which is the top-left corner at (50, 50).
        RgbaImage img = Render(Box("offset-path:path('M 50 50 H 150 V 150 H 50 Z');offset-distance:450px;offset-rotate:0deg"));
        Assert.True(IsGreen(img, 105, 55));
        Assert.True(IsWhite(img, 70, 100));
    }

    [Fact]
    public void RotateAutoTurnsTheBoxToThePathDirection()
    {
        // Heading down the path turns the box 90° clockwise about its top-left anchor: it extends to the left of the line.
        RgbaImage img = Render(Box("offset-path:path('M 100 0 L 100 100');offset-distance:50%;offset-rotate:auto"));
        Assert.True(IsGreen(img, 90, 55));
        Assert.True(IsWhite(img, 110, 55));
    }

    [Fact]
    public void RotateAddsAnAngleToAuto()
    {
        // auto on a path heading right is 0°; the written 90° then turns the box clockwise about its anchor.
        RgbaImage img = Render(Box("offset-path:path('M 0 50 L 100 50');offset-distance:50%;offset-rotate:auto 90deg"));
        Assert.True(IsGreen(img, 45, 55));
        Assert.True(IsWhite(img, 55, 55));
    }

    [Fact]
    public void ARayStartsAtTheElementAndGoesInItsDirection()
    {
        // The 90deg ray points right (CSS bearing: 0 is up, clockwise). With offset-position set the ray starts there.
        RgbaImage img = Render(Box("offset-position:20px 100px;offset-path:ray(90deg sides);offset-distance:60px;offset-rotate:0deg"));
        Assert.True(IsGreen(img, 85, 105));
        Assert.True(IsWhite(img, 60, 105));
    }

    [Fact]
    public void AnchorDecidesWhichPointOfTheBoxLandsOnThePath()
    {
        RgbaImage img = Render(
            "<div style='position:absolute;left:0;top:0;width:20px;height:20px;background:#0a0;offset-path:path(\"M 100 100 L 200 100\");offset-anchor:100% 100%;offset-distance:0'></div>");
        Assert.True(IsGreen(img, 85, 85));
        Assert.True(IsWhite(img, 105, 105));
    }

    [Fact]
    public void TransformRunsInsideTheOffsetTransform()
    {
        // Transforms 2 §6: translate, rotate, scale, offset, transform. The transform acts on the box before it is placed on the path.
        RgbaImage img = Render(Box("offset-path:path('M 0 50 L 100 50');offset-distance:50%;offset-rotate:0deg;transform:translate(0,30px)"));
        Assert.True(IsGreen(img, 55, 85));
        Assert.True(IsWhite(img, 55, 55));
    }

    [Fact]
    public void AnUnresolvedUrlBehavesAsAPathOfOnePoint()
    {
        RgbaImage img = Render(Box("offset-path:url(#nothing);offset-distance:50%;offset-rotate:0deg"));
        Assert.True(IsGreen(img, 5, 5));
    }

    [Fact]
    public void AUrlToAnSvgRectFollowsItsOutline()
    {
        // The rect's path starts at its top-left corner and runs clockwise: a quarter of the 100x100 outline is the top-right corner.
        RgbaImage img = Render(
            "<svg width=0 height=0><defs><rect id=r x=20 y=20 width=100 height=100 /></defs></svg>" +
            Box("offset-path:url(#r);offset-distance:25%;offset-rotate:0deg"));
        Assert.True(IsGreen(img, 125, 25));
        Assert.True(IsWhite(img, 25, 25));
    }

    [Fact]
    public void AnSvgCircleStartsAtItsRightMostPoint()
    {
        RgbaImage img = Render(
            "<svg width=0 height=0><defs><circle id=c cx=100 cy=100 r=50 /></defs></svg>" +
            Box("offset-path:url(#c);offset-distance:0;offset-rotate:0deg"));
        Assert.True(IsGreen(img, 155, 105));
    }

    [Fact]
    public void AnSvgChildWithAnOffsetPathIsMovedAboutItsFillBox()
    {
        // The target's 100x100 fill box has its 25% point as the anchor; the path heads down, so the square turns 90° about the anchor
        // and the anchor lands on the path's midpoint (75, 25): the square covers the red one at (0, 0).
        RgbaImage img = Render(
            "<svg width=200 height=200 style='display:block'><rect width=100 height=100 fill=red />" +
            "<rect style=\"transform-box:fill-box;transform-origin:25% 25%;offset-path:path('M75,-25v100');offset-distance:50%\" x=150 y=100 width=100 height=100 fill='#0a0' /></svg>");
        Assert.True(IsGreen(img, 5, 5));
        Assert.True(IsGreen(img, 95, 95));
        Assert.True(IsWhite(img, 160, 110));
    }

    // ------------------------------------------------------------------ interpolation

    private static string At(string prop, string from, string to, double progress)
    {
        string css = "#t{width:20px;height:20px}@keyframes k{from{" + prop + ":" + from + "}to{" + prop + ":" + to + "}}#t{offset-path:path('M 0 0 L 200 0');animation:k 1s linear both}";
        string html = Ix.Head.Replace("</style>", css + "</style>", StringComparison.Ordinal) + "<div id=t></div></body></html>";
        InteractivePage p = InteractivePage.Create(html, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 300 }, new InteractionOptions { AnimationStartTime = 0 });
        p.Advance(progress * 1000);
        ComputedValues values = p.Page.Styled.FindBySource(Ix.Id(p, "t").Index).Values;
        Assert.True(Properties.TryGet(prop, out PropertyId id));
        return ComputedValueText.Get(id, in values);
    }

    [Fact]
    public void DistanceInterpolatesAsALengthPercentage()
    {
        Assert.Equal("50px", At("offset-distance", "0px", "100px", 0.5));
        Assert.Equal("25%", At("offset-distance", "0%", "50%", 0.5));
    }

    [Fact]
    public void RotateInterpolatesAnglesAndKeepsAuto()
    {
        Assert.Equal("45deg", At("offset-rotate", "0deg", "90deg", 0.5));
        Assert.Equal("auto 45deg", At("offset-rotate", "auto 0deg", "auto 90deg", 0.5));
    }

    [Fact]
    public void PathsWithTheSameCommandsInterpolate() =>
        Assert.Equal("path(\"M0 0L50 100\")", At("offset-path", "path('M 0 0 L 0 100')", "path('M 0 0 L 100 100')", 0.5));

    // ------------------------------------------------------------------ the frame path

    [Theory]
    [InlineData("offset-distance:100%")]
    [InlineData("offset-rotate:90deg")]
    [InlineData("offset-distance:100%;offset-rotate:90deg")]
    [InlineData("offset-position:100px 50px")]
    [InlineData("offset-anchor:50px 50px")]
    public void AnimatingTheOffsetAllocatesNothingOnceWarmAndDoesNotRelayout(string keyframe)
    {
        var sb = new StringBuilder("<div id=app style='width:780px;height:400px;position:relative'>");
        for (int i = 0; i < 60; i++)
        {
            sb.Append("<div class=m id=m").Append(i).Append(" style='position:absolute;left:0;top:").Append(i * 6).Append("px;width:8px;height:8px'></div>");
        }

        sb.Append("</div>");
        string Css = "@keyframes mv{to{" + keyframe + "}}" +
            ".m{offset-path:path('M 0 0 C 100 0 200 100 300 100');offset-distance:0%;offset-position:0 0;offset-anchor:0 0;animation:mv 2s linear infinite}";
        InteractivePage p = Ix.Page(sb.ToString(), 800, 600, Css, new InteractionOptions { AnimationStartTime = 0 });
        var painter = new Painter();
        var retained = new RetainedDisplayList();
        var options = new PaintOptions(800, 600) { Scroll = p.Page.Scroll };
        painter.Paint(p.Page.Fragments, retained, options);
        p.Advance(0);
        int generation = p.Generation;
        double t = 0;
        int patched = 0;

        void Frame()
        {
            t += 16;
            p.Advance(t);
            patched = p.PatchAnimations(painter, retained);
        }

        Frame();
        Assert.True(patched >= 60, "every animated element is patched: " + patched);
        Allocation.AssertZero(Frame, "advance and patch of 60 running offset animations", warmup: 20, iterations: 100);
        Assert.Equal(generation, p.Generation);

        // The patched list equals a fresh paint at the same time.
        var fresh = new DisplayList();
        new Painter().Paint(p.Page.Fragments, fresh, options);
        DisplayList patchedList = retained.Current;
        Assert.Equal(fresh.Count, patchedList.Count);
        for (int i = 0; i < fresh.Count; i++)
        {
            Assert.Equal(fresh[i].Id, patchedList[i].Id);
            Assert.Equal(fresh[i].ContentHash, patchedList[i].ContentHash);
        }
    }

    // ------------------------------------------------------------------ hostile input

    [Fact]
    public void HostileValuesNeitherThrowNorHang()
    {
        string huge = new('9', 5000);
        string[] values =
        [
            "path('" + new string('M', 100000) + "')",
            "ray(" + huge + "deg closest-side)",
            "polygon(" + string.Join(",", Enumerable.Repeat("0 0", 20000)) + ")",
            "path('M 0 0 L 1e308 1e308')",
            "circle(1e308px at 1e308px 0)",
            "url(#" + huge + ")",
        ];
        foreach (string v in values)
        {
            RgbaImage img = Render(Box("offset-path:" + v + ";offset-distance:" + huge + "px;offset-rotate:" + huge + "deg;offset-anchor:" + huge + "px 1e308px"), 40, 40);
            Assert.Equal(40, img.Width);
        }
    }
}
