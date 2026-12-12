using System.Linq;
using System.Text;
using OneRender.Image;
using OneRender.Interaction;
using OneRender.Layout;
using OneRender.TestSupport;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// An edit or a style change that gives a box another outer size moves the boxes after it and resizes the boxes above it without laying them out again, and the
/// page comes out exactly as a layout of the whole page makes it (positions, sizes, overflow and baselines of every fragment, and what hit testing answers).
/// </summary>
[Collection("ContainedLayoutSwitch")]
public class OuterSizeLayoutTests
{
    private const int W = 600, H = 400;

    private static string Rows(int n, string prefix = "")
    {
        var sb = new StringBuilder();
        for (int i = 0; i < n; i++)
        {
            sb.Append("<div style='height:20px'>").Append(prefix).Append("Row ").Append(i).Append("</div>");
        }

        return sb.ToString();
    }

    private static InteractivePage Make(string body, out MutableDocument md)
    {
        string html = "<!DOCTYPE html><html><head><style>html,body{margin:0}body{font:16px Liberation Sans}</style></head><body>" + body + "</body></html>";
        md = MutableDocument.Parse(html);
        return InteractivePage.Create(md, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = W, ViewportHeight = H, Scrollbars = ScrollbarMode.Classic });
    }

    private static MutableNode Find(MutableDocument md, string id)
    {
        var stack = new Stack<MutableNode>();
        stack.Push(md.Root);
        while (stack.Count > 0)
        {
            MutableNode n = stack.Pop();
            if (n.Kind == NodeKind.Element && n.GetAttribute("id") == id)
            {
                return n;
            }

            for (MutableNode c = n.LastChild; !c.IsNull; c = c.PreviousSibling)
            {
                stack.Push(c);
            }
        }

        throw new InvalidOperationException(id);
    }

    private static string? LastRefusal;
    private static readonly Dictionary<string, int> Refusals = new();

    private static string RefusalSummary() => string.Join("; ", Refusals.Select(kv => kv.Value + "x " + kv.Key));

    private static void AssertSameAsFullLayout(InteractivePage p, string what)
    {
        HtmlPage hp = p.Page;
        var fresh = new FragmentTree(hp.Boxes);
        new BlockLayoutEngine().Layout(hp.Boxes, new LayoutInput(W, H, hp.Options.Fonts) { Scrollbars = hp.Options.EffectiveScrollbars }, fresh);
        string? dd = fresh.FirstDifferenceByWalk(hp.Fragments);
        if (dd is not null)
        {
            string[] fa = fresh.Dump().Split('\n'), fb = hp.Fragments.Dump().Split('\n');
            int q = 0;
            while (q < fa.Length && q < fb.Length && fa[q] == fb[q]) q++;
            dd += "\nDBG line " + q + "\n fresh: " + string.Join("\n        ", fa.Skip(Math.Max(0, q - 3)).Take(8)) + "\n page:  " + string.Join("\n        ", fb.Skip(Math.Max(0, q - 3)).Take(8)) + "\n" + hp.Boxes.Dump().Split('\n').Length;
        }
        Assert.True(null == dd, what + ": " + dd);
        Assert.True(hp.Fragments.BoxChainsAgreeWithTree(), what + ": the fragments of a box are not chained in tree order");
        var freshHits = new HitTester(fresh, hp.Scroll, W, H);
        for (double y = 0; y < H; y += 13)
        {
            for (double x = 0; x < 300; x += 29)
            {
                bool a = p.Hits.HitTest(x, y, out HitResult ra);
                bool b = freshHits.HitTest(x, y, out HitResult rb);
                Assert.True(a == b && (!a || (ra.Element == rb.Element && ra.TextOffset == rb.TextOffset && ra.LocalX == rb.LocalX && ra.LocalY == rb.LocalY)), $"{what}: hit at {x},{y}");
            }
        }
    }

    private static int Shifted(InteractivePage p) => p.Page.Updater!.ShiftedLayouts;

    // Runs the steps and returns how many were laid out without the page (the result is the same either way).
    private static int Run(InteractivePage p, IEnumerable<(string Name, Action Act)> steps)
    {
        double t = 1000;
        int shifted = 0, n = 0;
        Refusals.Clear();
        foreach ((string name, Action act) in steps)
        {
            int before = Shifted(p);
            act();
            p.Advance(t += 16);
            _ = p.Page.Fragments;
            if (Shifted(p) > before)
            {
                shifted++;
            }
            else
            {
                LastRefusal = p.Page.Updater!.ContainedRefusal;
                Refusals[LastRefusal ?? "(contained, same size)"] = Refusals.GetValueOrDefault(LastRefusal ?? "(contained, same size)") + 1;
            }

            n++;
            AssertSameAsFullLayout(p, $"step {n} ({name})");
        }

        if (Environment.GetEnvironmentVariable("ONERENDER_TIMING") is not null)
        {
            System.IO.File.AppendAllText(Environment.GetEnvironmentVariable("ONERENDER_TIMING_OUT") ?? "timing-shapes.txt", $"outer-size run: {shifted} of {n} steps without the page; {RefusalSummary()}\n");
        }

        return shifted;
    }

    private static List<(string, Action)> TypingSteps(InteractivePage p, double timeBase = 1000)
    {
        double t = timeBase;
        var steps = new List<(string, Action)>();
        void Key(string k) => steps.Add((k, () => p.HandleKey(new KeyInput { Key = k, Code = k, Down = true, Time = t += 16 })));
        void Type(string s) => steps.Add(("type " + s.Length, () => p.InsertText(s, t += 16)));
        for (int round = 0; round < 3; round++)
        {
            Type("hello");
            Type(" world and some more words that wrap around the box");
            Key("Enter");
            Type("second paragraph with more words to wrap around the narrow box again");
            Key("Enter");
            Key("Enter");
            for (int i = 0; i < 40; i++)
            {
                Key("Backspace");
            }
        }

        return steps;
    }

    private static void FocusEditor(InteractivePage p, MutableDocument md)
    {
        MutableNode host = Find(md, "f");
        p.Focus(host, FocusReason.Script);
        p.CollapseSelection(host.FirstChild, 1);
    }

    private const string Editor = "<div id=f contenteditable style='width:200px;line-height:20px'>abc</div>";
    private const string FitEditor = "<div id=f contenteditable style='display:flow-root;width:fit-content;min-width:20px;max-width:300px;line-height:20px'>abc</div>";
    private const string FitInline = "<div id=f contenteditable style='width:fit-content;min-width:20px;max-width:300px;line-height:20px'>abc</div>";
    private const string FlowRootEditor = "<div id=f contenteditable style='display:flow-root;width:200px;line-height:20px;margin:6px 0'>abc</div>";
    private const string CenteredEditor = "<div id=f contenteditable style='max-width:300px;margin:0 auto;line-height:20px'>abc</div>";

    [Theory]
    [InlineData("plain", Editor)]
    [InlineData("plain", FitEditor)]
    [InlineData("plain", FlowRootEditor)]
    [InlineData("plain", CenteredEditor)]
    [InlineData("plain", FitInline)]
    [InlineData("nested", Editor)]
    [InlineData("nested", FlowRootEditor)]
    [InlineData("scroller", Editor)]
    [InlineData("scroller", FitEditor)]
    [InlineData("fixed", Editor)]
    [InlineData("float", Editor)]
    [InlineData("flex", Editor)]
    [InlineData("margins", FlowRootEditor)]
    public void AnEditorThatGrowsAndShrinksIsLaidOutLikeThePage(string around, string editor)
    {
        string body = around switch
        {
            "plain" => Rows(40, "a") + editor + Rows(300, "b"),
            "nested" => "<div style='padding:6px;border:2px solid #888'><div style='margin:0 4px'>" + Rows(5) + editor + Rows(5) + "</div></div>" + Rows(300),
            "scroller" => "<div style='height:300px;overflow:auto'>" + Rows(30) + editor + Rows(300) + "</div>" + Rows(20),
            "fixed" => "<div style='height:400px;border:1px solid #333'>" + Rows(10) + editor + Rows(30) + "</div>" + Rows(100),
            "float" => "<div style='float:right;width:30px;height:30px'></div>" + Rows(5) + editor + Rows(100),
            "flex" => "<div style='display:flex'><div style='flex:1'>" + Rows(3) + editor + Rows(10) + "</div><div style='width:50px'>x</div></div>" + Rows(100),
            _ => "<div style='margin:10px 0'>" + Rows(4) + "</div>" + editor + "<div style='margin:12px 0;height:30px;background:#eee'></div>" + Rows(100),
        };
        InteractivePage p = Make(body, out MutableDocument md);
        FocusEditor(p, md);
        int shifted = Run(p, TypingSteps(p));
        if (around is "plain" or "nested" or "scroller" or "fixed" or "margins" && editor != FitInline)
        {
            Assert.True(shifted >= 20, $"{shifted} edits were laid out without the page; refusals: {RefusalSummary()}");
        }
    }

    [Fact]
    public void AFirstCharacterIntoAnEmptyBlockFieldIsLaidOutLikeThePage()
    {
        InteractivePage p = Make("<p>Name</p><input id=f style='display:block;width:90px'>" + Rows(300), out MutableDocument md);
        Node f = Ix.Id(p, "f");
        p.Focus(f);
        double t = 1000;
        var steps = new List<(string, Action)>();
        for (int i = 0; i < 6; i++)
        {
            steps.Add(("first", () => p.InsertText("a", t += 16)));
            steps.Add(("more", () => p.InsertText("bc", t += 16)));
            for (int k = 0; k < 3; k++)
            {
                steps.Add(("back", () => p.HandleKey(new KeyInput { Key = "Backspace", Code = "Backspace", Down = true, Time = t += 16 })));
            }
        }

        int shifted = Run(p, steps);
        Assert.True(shifted >= 1, "no step was laid out without the page; refusals: " + RefusalSummary());
        _ = md;
    }

    [Theory]
    [InlineData("<div id=f style='height:30px;background:#c33'></div>", "plain")]
    [InlineData("<div id=f style='height:30px;background:#c33;margin:7px 0 9px'></div>", "plain")]
    [InlineData("<div id=f style='height:30px;background:#c33;margin:0 12px'>text in the box</div>", "nested")]
    [InlineData("<div id=f style='height:30px;background:#c33'></div>", "scroller")]
    public void AWidthThatChangesInFlowMovesNothingAndIsLaidOutLikeThePage(string box, string around)
    {
        string body = around switch
        {
            "plain" => Rows(5) + box + Rows(300),
            "nested" => "<div style='padding:6px'>" + Rows(3) + box + Rows(3) + "</div>" + Rows(100),
            _ => "<div style='height:200px;overflow:auto'>" + Rows(5) + box + Rows(200) + "</div>",
        };
        InteractivePage p = Make(body, out MutableDocument md);
        MutableNode f = Find(md, "f");
        string baseStyle = f.GetAttribute("style") ?? "";
        var steps = new List<(string, Action)>();
        for (int i = 1; i <= 30; i++)
        {
            int w = 20 + ((i * 37) % 280);
            steps.Add(("width " + w, () => f.SetAttribute("style", baseStyle + ";width:" + w + "px")));
        }

        steps.Add(("height too", () => f.SetAttribute("style", baseStyle + ";width:100px;height:55px")));
        steps.Add(("back", () => f.SetAttribute("style", baseStyle)));
        int shifted = Run(p, steps);
        Assert.True(shifted >= 20, $"{shifted} changes were laid out without the page; refusals: {RefusalSummary()}");
    }
}
