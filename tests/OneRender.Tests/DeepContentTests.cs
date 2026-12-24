using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading;
using OneRender.Image;
using OneRender.Interaction;
using OneRender.Layout;
using OneRender.Painting;
using OneRender.Style;
using OneRender.Tree;
using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace OneRender.Tests;

/// <summary>Deeply nested content on threads with little stack: a stack overflow ends the process, so each of these would take the test run down.</summary>
public class DeepContentTests
{
    private const string Head = "<!DOCTYPE html><html><head><style>body{margin:0;font:12px Liberation Sans}</style></head><body>";

    private static void OnThread(int stackKb, Action action)
    {
        Exception? error = null;
        var thread = new Thread(() => error = Record.Exception(action), stackKb * 1024);
        thread.Start();
        thread.Join();
        Assert.Null(error);
    }

    // Calls down until little more than the given room is left, as a script deep in its own calls would.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Deeper(int kilobytes, Action action)
    {
        Span<byte> used = stackalloc byte[4096];
        used[0] = 1;
        if (kilobytes > 0)
        {
            Deeper(kilobytes - 4, action);
        }
        else
        {
            action();
        }

        Assert.Equal(1, used[0]);
    }

    private static string Nest(string open, string close, int n) =>
        Head + string.Concat(Enumerable.Repeat(open, n)) + "<span id=deep>word</span>" + string.Concat(Enumerable.Repeat(close, n)) + "</body></html>";

    public static TheoryData<string> Nestings => new()
    {
        Nest("<div style='display:inline-block;padding:1px'>", "</div>", 100),
        Nest("<div style='display:flex;padding:1px'>", "</div>", 100),
        Nest("<div style='display:grid;padding:1px'>", "</div>", 60),
        Nest("<table><tr><td>", "</td></tr></table>", 40),
        Nest("<ruby>a", "<rt>b</rt></ruby>", 40),
        Nest("<div style='display:inline-flex'><span style='display:inline-grid'><span style='display:inline-table'>", "</span></span></div>", 40),
        Nest("<div style='writing-mode:vertical-rl'><div style='writing-mode:horizontal-tb;padding:1px'>", "</div></div>", 8),
        Nest("<div style='position:relative;writing-mode:vertical-rl'><div style='position:absolute;writing-mode:horizontal-tb'>", "</div></div>", 8),
    };

    [Theory]
    [MemberData(nameof(Nestings))]
    public void LayoutThatRunsOutOfStackContinuesElsewhereWithTheSameResult(string html)
    {
        byte[] roomy = [], deep = [];
        OnThread(32 * 1024, () => roomy = HtmlRender.ToImage(html, new HtmlRenderOptions { Width = 300, Height = 200 }).Pixels.AsSpan().ToArray());
        var engine = new BlockLayoutEngine();
        OnThread(1536, () => Deeper(1100, () => deep = HtmlRender.ToImage(html, new HtmlRenderOptions { Width = 300, Height = 200, Layout = engine }).Pixels.AsSpan().ToArray()));
        Assert.Equal(roomy, deep);
    }

    [Fact]
    public void OneThreadServesEveryNestingLevelOfALayoutAndAnOrdinaryStackStartsNone()
    {
        // Many boxes side by side, so that the stack runs low at many places.
        string html = Nest("<div style='display:inline-block'><div style='display:inline-block'>x</div><div style='display:inline-block'>y</div>", "</div>", 60);
        var engine = new BlockLayoutEngine();
        OnThread(32 * 1024, () => HtmlRender.ToImage(html, new HtmlRenderOptions { Layout = engine }));
        Assert.Equal(0, engine.Relay.ThreadsStarted);
        OnThread(1536, () => Deeper(1200, () => HtmlRender.ToImage(html, new HtmlRenderOptions { Layout = engine })));
        Assert.InRange(engine.Relay.ThreadsStarted, 1, 4);
    }

    [Fact]
    public void APlatformWithoutThreadsLeavesOutWhatTheStackCannotHold()
    {
        var engine = new BlockLayoutEngine();
        engine.Relay.ThreadsUnavailable = true;
        var page = default(HtmlPage);
        OnThread(1536, () => Deeper(1200, () =>
            page = HtmlPage.Create(Nest("<div style='display:inline-block'>", "</div>", 100), new HtmlPageOptions(FontProviders.CreateDefault()) { Layout = engine })));
        Assert.Contains(page!.Styled.Diagnostics.Items, d => d.Kind == DiagnosticKind.LimitExceeded && d.Message.Contains("stack", StringComparison.Ordinal));
    }

    [Fact]
    public void TheFurtherThreadHasTheCallersContextAndThrowsItsExceptions()
    {
        var relay = new StackRelay();
        var local = new AsyncLocal<int> { Value = 7 };
        CultureInfo before = CultureInfo.CurrentCulture;
        var culture = (CultureInfo)CultureInfo.InvariantCulture.Clone();
        culture.NumberFormat.NumberDecimalSeparator = ",";
        var thrown = new OperationCanceledException("cancelled");
        try
        {
            CultureInfo.CurrentCulture = culture;
            relay.Enter();
            int seen = 0, caller = Environment.CurrentManagedThreadId, other = caller, nested = caller;
            CultureInfo? there = null;
            Assert.True(relay.TryRun(() =>
            {
                seen = local.Value;
                there = CultureInfo.CurrentCulture;
                other = Environment.CurrentManagedThreadId;
                Assert.True(relay.TryRun(() => nested = Environment.CurrentManagedThreadId));
            }));
            Assert.Same(thrown, Assert.Throws<OperationCanceledException>(() => relay.TryRun(() => throw thrown)));
            relay.Leave();
            Assert.Equal(7, seen);
            Assert.Same(culture, there);
            Assert.NotEqual(caller, other);
            Assert.NotEqual(other, nested);
            Assert.Equal(2, relay.ThreadsStarted);
        }
        finally
        {
            CultureInfo.CurrentCulture = before;
        }
    }

    [Theory]
    [InlineData("div", "")]
    [InlineData("span", "")]
    [InlineData("div", " contenteditable=true")]
    public void ADocumentAsDeepAsItMayBeRendersAndIsEditedOnOneMegabyte(string tag, string host) => OnThread(1024, () =>
    {
        const int Depth = 2500;
        var html = new StringBuilder(Head).Append("<div id=host").Append(host).Append('>');
        html.Append(string.Concat(Enumerable.Repeat("<" + tag + ">", Depth))).Append("<span id=deep>word</span>");
        html.Append(string.Concat(Enumerable.Repeat("</" + tag + ">", Depth))).Append("</div></body></html>");
        var md = MutableDocument.Parse(html.ToString());
        using InteractivePage page = InteractivePage.Create(md, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 300, ViewportHeight = 100 });
        page.HandlePointer(new PointerInput { Action = PointerAction.Down, X = 5, Y = 5 });
        page.HandlePointer(new PointerInput { Action = PointerAction.Up, X = 5, Y = 5 });
        foreach (string key in "ArrowRight z Backspace Backspace Enter".Split(' '))
        {
            page.HandleKey(new KeyInput { Down = true, Key = key });
        }

        MutableNode outer = md.GetElementById("host").FirstChild;
        Span<Rect> rects = new Rect[8];
        page.Layout.GetClientRects(outer, rects);
        outer.SetAttribute("style", "color:red");
        page.Flush();
    });

    [Theory]
    [InlineData("block")]
    [InlineData("inline-block")]
    [InlineData("flex")]
    public void ABuiltTreeFarDeeperThanADocumentLaysOutOnOneMegabyte(string display) => OnThread(1024, () =>
    {
        var tree = new StyledTree();
        var style = new StyleDeclaration().Set("display", display);
        StyledNode node = tree.AddRoot("div");
        for (int i = 0; i < 20_000; i++)
        {
            node = tree.AddElement(node, "div", style);
        }

        tree.AddText(node, "word");
        var boxes = new BoxTree(tree);
        boxes.Build();
        var fragments = new FragmentTree(boxes);
        new BlockLayoutEngine().Layout(boxes, new LayoutInput(300, 100, FontProviders.ForCurrentThread()), fragments);
        new Painter().Paint(fragments, new DisplayList());
    });

    [Fact]
    public void NestedCanvasFallbackTakesFocusOnOneMegabyte() => OnThread(1024, () =>
    {
        string html = Head + string.Concat(Enumerable.Repeat("<canvas>", 3000)) + "<button id=b>b</button></body></html>";
        using InteractivePage page = InteractivePage.Create(html, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 300, ViewportHeight = 100 });
        page.HandleKey(new KeyInput { Down = true, Key = "Tab" });
    });

    [Fact]
    public void DeepGroupsAroundANonScalingStrokeAreRewrittenOnASmallStack() => OnThread(512, () =>
    {
        const int Depth = 5000;
        string svg = "<svg xmlns='http://www.w3.org/2000/svg' width='20' height='20' viewBox='0 0 10 10'>" + string.Concat(Enumerable.Repeat("<g>", Depth))
            + "<rect width='5' height='5' stroke='red' vector-effect='non-scaling-stroke'/>" + string.Concat(Enumerable.Repeat("</g>", Depth)) + "</svg>";
        Assert.NotEqual(svg, SvgNonScalingStroke.Rewrite(svg));
    });
}
