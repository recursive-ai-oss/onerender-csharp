using System.IO;
using System.Linq;
using System.Text.Json;
using OneRender.Image;
using OneRender.Interaction;
using OneRender.Layout;
using OneRender.Style;
using OneRender.Tree;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Css;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// The values the host gives <c>env()</c> (CSS Environment Variables 1): at creation (<see cref="HtmlPageOptions.Environment"/>) and at runtime
/// (<see cref="InteractivePage.SetEnvironment"/>), compared with the boxes a real browser reports for emulated safe-area insets.
/// </summary>
public class EnvironmentValuesTests
{
    private static readonly EnvironmentValues Insets = EnvironmentValues.Default
        .With("safe-area-inset-top", "24px").With("safe-area-inset-right", "11px").With("safe-area-inset-bottom", "13px").With("safe-area-inset-left", "5px");

    private static HtmlPageOptions Options(EnvironmentValues? env = null, IResourceResolver? replaced = null) =>
        new(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 300, Scrollbars = ScrollbarMode.Hidden, Environment = env ?? EnvironmentValues.Default, Replaced = replaced, BaseUrl = replaced is null ? null : "http://host/dir/page.html" };

    private static string Dir(string sub) => Path.Combine(AppContext.BaseDirectory, "testdata", "env", sub);

    private static Rect Box(InteractivePage p, string id) => p.Layout.GetBoundingClientRect(p.Page.Document.GetElementById(id));

    private static void AssertBoxes(InteractivePage p, string expectedFile)
    {
        JsonElement expected = JsonDocument.Parse(File.ReadAllText(Path.Combine(Dir("chrome"), expectedFile))).RootElement;
        var problems = new List<string>();
        foreach (JsonProperty prop in expected.GetProperty("elements").EnumerateObject())
        {
            Rect r = Box(p, prop.Name);
            double[] w = prop.Value.EnumerateArray().Select(x => x.GetDouble()).ToArray();
            if (Math.Abs(r.X - w[0]) > 0.51 || Math.Abs(r.Y - w[1]) > 0.51 || Math.Abs(r.Width - w[2]) > 0.51 || Math.Abs(r.Height - w[3]) > 0.51)
            {
                problems.Add($"{prop.Name}: {r.X:0.##},{r.Y:0.##},{r.Width:0.##},{r.Height:0.##} want {w[0]:0.##},{w[1]:0.##},{w[2]:0.##},{w[3]:0.##}");
            }
        }

        Assert.True(problems.Count == 0, string.Join("\n", problems));
    }

    private static string SafeAreaPage() => File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "testdata", "env", "safe-area.html"));

    [Fact]
    public void BoxesMatchChromeWithoutHostValues() => AssertBoxes(InteractivePage.Create(SafeAreaPage(), Options()), "safe-area-none.json");

    [Fact]
    public void BoxesMatchChromeWithInsetsGivenAtCreation() => AssertBoxes(InteractivePage.Create(SafeAreaPage(), Options(Insets)), "safe-area.json");

    [Fact]
    public void BoxesMatchChromeAfterSetEnvironmentAndBackAgain()
    {
        InteractivePage p = InteractivePage.Create(SafeAreaPage(), Options());
        Assert.Equal(InputOutcome.Relaid, p.SetEnvironment(Insets));
        AssertBoxes(p, "safe-area.json");
        Assert.Equal(InputOutcome.Relaid, p.SetEnvironment(EnvironmentValues.Default));
        AssertBoxes(p, "safe-area-none.json");
    }

    [Fact]
    public void ASetEnvironmentMovesPaddingPositionAndCalcBoxes()
    {
        InteractivePage p = InteractivePage.Create(
            "<!DOCTYPE html><body style='margin:0'><div id=pad style='padding-top:env(safe-area-inset-top);height:auto'><div id=in style='height:10px'></div></div>" +
            "<div id=abs style='position:absolute;left:calc(env(safe-area-inset-left) + 2px);top:200px;width:10px;height:10px'></div>", Options());
        Assert.Equal(10, Box(p, "in").Height);
        Assert.Equal(0, Box(p, "in").Y);
        Assert.Equal(2, Box(p, "abs").X);
        Assert.Equal(InputOutcome.Relaid, p.SetEnvironment(Insets));
        Assert.Equal(24, Box(p, "in").Y);
        Assert.Equal(7, Box(p, "abs").X);
        // Hit testing and the style context follow.
        Assert.Equal("in", Ix.IdOf(p.ElementFromPoint(5, 30)));
        Assert.Equal("pad", Ix.IdOf(p.ElementFromPoint(5, 10)));
        Assert.Equal("24px", p.StyleContext.Environment.Get("safe-area-inset-top"));
        Assert.Equal(Insets, p.Environment);
    }

    [Fact]
    public void APageWithoutEnvDoesNoRelayout()
    {
        InteractivePage p = InteractivePage.Create("<!DOCTYPE html><body style='margin:0'><div id=a style='padding-top:3px;height:10px'></div>", Options());
        HtmlPage page = p.Page;
        Rect before = Box(p, "a");
        Assert.Equal(InputOutcome.None, p.SetEnvironment(Insets));
        Assert.Same(page, p.Page);
        Assert.Equal(before, Box(p, "a"));
        Assert.Equal(Insets, p.Environment);
        Assert.Equal(InputOutcome.None, p.SetEnvironment(Insets));
    }

    [Fact]
    public void EqualValuesChangeNothing()
    {
        InteractivePage p = InteractivePage.Create("<!DOCTYPE html><body style='margin:0'><div id=a style='padding-top:env(safe-area-inset-top);height:10px'></div>", Options(Insets));
        Assert.Equal(34, Box(p, "a").Height);
        Assert.Equal(InputOutcome.None, p.SetEnvironment(Insets));
        Assert.Equal(InputOutcome.None, p.SetEnvironment(EnvironmentValues.Default.With("safe-area-inset-top", "24px").With("safe-area-inset-right", "11px").With("safe-area-inset-bottom", "13px").With("safe-area-inset-left", "5px")));
    }

    [Fact]
    public void ElementsAddedLaterReadTheValuesOfAPageWithoutEnvAtStart()
    {
        InteractivePage p = InteractivePage.Create("<!DOCTYPE html><body style='margin:0'><div id=a style='height:10px'></div>", Options());
        p.SetEnvironment(Insets);
        Assert.Equal("24px", p.StyleContext.Environment.Get("safe-area-inset-top"));
    }

    private sealed class Documents(Dictionary<string, string> sources) : IResourceResolver
    {
        public bool TryGetNaturalSize(ReplacedKind kind, ReadOnlySpan<char> source, out double width, out double height)
        {
            width = height = 0;
            return false;
        }

        public bool TryGetDocument(string address, out string? html) => sources.TryGetValue(address, out html);
    }

    [Fact]
    public void AFrameFollowsTheEmbeddingPagesValues()
    {
        var docs = new Documents(new Dictionary<string, string>
        {
            ["http://host/dir/c.html"] = "<body style='margin:0'><div id=inner style='margin-top:env(safe-area-inset-top);height:30px;background:#0f0'></div>",
        });
        InteractivePage p = InteractivePage.Create("<!DOCTYPE html><body style='margin:0'><div style='height:20px'></div><iframe id=f src='c.html' style='display:block;border:0;width:100px;height:90px'></iframe>", Options(null, docs));
        var painter = new Painting.Painter();
        var retained = new Painting.RetainedDisplayList();
        p.Repaint(painter, retained, new Painting.PaintOptions(400, 300));
        Assert.True(p.TryElementFromPointInFrame(10, 25, out _, out Node e1));
        Assert.Equal("inner", e1.GetAttribute("id"));
        Assert.Equal(InputOutcome.Relaid, p.SetEnvironment(Insets));
        p.Repaint(painter, retained, new Painting.PaintOptions(400, 300));
        // Inside the frame the box now starts 24 px lower: 20 + 24 = 44.
        Assert.True(p.TryElementFromPointInFrame(10, 25, out _, out Node e2));
        Assert.NotEqual("inner", e2.GetAttribute("id"));
        Assert.True(p.TryElementFromPointInFrame(10, 50, out _, out Node e3));
        Assert.Equal("inner", e3.GetAttribute("id"));
        // A frame made after the change starts with the values too.
        Assert.Equal(InputOutcome.Relaid, p.ReloadFrames());
        p.Repaint(painter, retained, new Painting.PaintOptions(400, 300));
        Assert.True(p.TryElementFromPointInFrame(10, 50, out _, out Node e4));
        Assert.Equal("inner", e4.GetAttribute("id"));
    }

    [Fact]
    public void ARenderedImageTakesTheValues()
    {
        const string html = "<!DOCTYPE html><body style='margin:0'><div style='height:40px;margin-top:env(safe-area-inset-top);background:#f00'></div>";
        byte[] Rgba(EnvironmentValues env)
        {
            var o = new HtmlRenderOptions { Width = 20, Height = 80, Environment = env };
            return HtmlRender.ToImage(html, o).Pixels;
        }

        byte[] none = Rgba(EnvironmentValues.Default), moved = Rgba(Insets);
        // Row 5 is red without the inset and white (the page color) with a 24 px inset.
        Assert.Equal(255, none[(5 * 20) * 4 + 0]);
        Assert.Equal(0, none[(5 * 20) * 4 + 1]);
        Assert.Equal(255, moved[(5 * 20) * 4 + 1]);
        Assert.Equal(0, moved[(30 * 20) * 4 + 1]);
    }
}
