using System.Linq;
using System.Text;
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
/// A box that comes out another size moves the boxes after it. The retained list moves their items in place instead of painting the page again, and after
/// every step the list holds what a paint from nothing writes: the same items with the same hashes and bounds, and the same picture.
/// </summary>
[Collection("ContainedLayoutSwitch")]
[ReshapedSplice]
public class OuterSizePaintTests
{
    private const int W = 600, H = 400;

    private static string Rows(int n, string prefix = "", string style = "height:20px")
    {
        var sb = new StringBuilder();
        for (int i = 0; i < n; i++)
        {
            sb.Append("<div style='").Append(style).Append("'>").Append(prefix).Append("Row ").Append(i).Append("</div>");
        }

        return sb.ToString();
    }

    private sealed class Surface
    {
        public readonly InteractivePage Page;
        public readonly MutableDocument Doc;
        public readonly Painter Painter = new();
        public readonly RetainedDisplayList List = new();
        public readonly PaintOptions Options;
        private double _time = 1000;
        public readonly List<string> Outcomes = new();
        public readonly List<string> Trace = new();

        public Surface(string body)
        {
            var fonts = FontProviders.CreateDefault();
            string html = "<!DOCTYPE html><html><head><style>html,body{margin:0}body{font:16px Liberation Sans}</style></head><body>" + body + "</body></html>";
            Doc = MutableDocument.Parse(html);
            Page = InteractivePage.Create(Doc, new HtmlPageOptions(fonts) { ViewportWidth = W, ViewportHeight = H, Scrollbars = ScrollbarMode.Classic });
            Options = new PaintOptions(W, H) { Fonts = fonts, Scroll = Page.Page.Scroll, Images = new ImageStore(_ => null) };
            Page.Repaint(Painter, List, in Options);
        }

        public double Tick() => _time += 16;

        public void Key(string key) => Page.HandleKey(new KeyInput { Key = key, Code = key, Down = true, Time = Tick() });

        // Runs the step, paints, and checks the list against one painted from nothing.
        public void Step(Action act, string what)
        {
            act();
            Page.Advance(Tick());
            int shiftedBefore = Painter.ShiftedPaints, reshapedBefore = Painter.ReshapedPaints;
            Page.Repaint(Painter, List, in Options);
            Outcomes.Add(Painter.ReshapedPaints > reshapedBefore ? "R" : Painter.ShiftedPaints > shiftedBefore ? "S" : Painter.LastUnitDecline != 0 && Painter.LastPatchDecline != 0 ? Painter.LastPatchDecline + "/u" + Painter.LastUnitDecline : Painter.LastPatchDecline == 0 ? "?" : Painter.LastPatchDecline + ":" + Painter.LastReclassifyFragment + " " + Painter.DebugSpan(Painter.LastReclassifyFragment));
            var fresh = new DisplayList();
            Page.Page.Paint(fresh);
            DisplayList now = List.Current;
            bool same = SameItems(now, fresh, out string why);
            var tr = new StringBuilder();
            for (int q = 0; q < now.Count; q++)
            {
                if (now[q].Kind == ItemKind.Border)
                {
                    tr.Append(q).Append(':').Append(now[q].LocalBounds.Y).Append('/').Append(now[q].LocalBounds.Height).Append(' ');
                }
            }

            Trace.Add(what + " " + Outcomes[^1] + " now " + tr);
            if (!same && why.StartsWith("item "))
            {
                why += " | " + Painter.DebugOwnerOf(int.Parse(why.Split(' ')[1])) + " TRACE " + string.Join(" || ", Trace.TakeLast(4));
            }

            Assert.True(same, what + " [" + Outcomes[^1] + "; recent " + string.Join(" ", Outcomes.TakeLast(6)) + "]: the list differs from a paint from nothing: " + why);
            byte[] a = DisplayListRasterizer.Render(now, W, H, new RasterOptions()).ToPng();
            byte[] b = DisplayListRasterizer.Render(fresh, W, H, new RasterOptions()).ToPng();
            Assert.True(a.SequenceEqual(b), what + ": the picture differs from a paint from nothing");
        }
    }

    private static bool SameItems(DisplayList a, DisplayList b, out string why)
    {
        why = "";
        if (a.Count != b.Count)
        {
            why = $"{a.Count} items against {b.Count}";
            return false;
        }

        for (int i = 0; i < a.Count; i++)
        {
            DisplayItem x = a[i], y = b[i];
            if (x.Kind != y.Kind || x.Id.Value != y.Id.Value || x.ContentHash != y.ContentHash || x.ContextHash != y.ContextHash || x.LocalBounds != y.LocalBounds || x.RootBounds != y.RootBounds
                || x.ParentIndex != y.ParentIndex || x.MatchIndex != y.MatchIndex)
            {
                why = $"item {i} ({x.Kind}/{y.Kind}): content {x.ContentHash == y.ContentHash}, context {x.ContextHash == y.ContextHash}, local {x.LocalBounds} against {y.LocalBounds}, root {x.RootBounds} against {y.RootBounds}";
                return false;
            }
        }

        return true;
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

    private const string Editor = "<div id=f contenteditable style='width:200px;line-height:20px;background:#eef'>abc</div>";
    private const string FlowRootEditor = "<div id=f contenteditable style='display:flow-root;width:200px;line-height:20px;margin:6px 0;border:1px solid #888'>abc</div>";

    [Theory]
    [InlineData("plain", Editor)]
    [InlineData("plain", FlowRootEditor)]
    [InlineData("nested", Editor)]
    [InlineData("margins", FlowRootEditor)]
    [InlineData("backgrounds", Editor)]
    [InlineData("scroller", Editor)]
    [InlineData("fixed", Editor)]
    [InlineData("float", Editor)]
    [InlineData("flex", Editor)]
    public void AnEditorThatGrowsAndShrinksIsPaintedLikeAFreshList(string around, string editor)
    {
        string body = around switch
        {
            "plain" => Rows(40, "a") + editor + Rows(120, "b"),
            "nested" => "<div style='padding:6px;border:2px solid #888;background:#fafafa'><div style='margin:0 4px'>" + Rows(5) + editor + Rows(5) + "</div></div>" + Rows(120),
            "scroller" => "<div style='height:300px;overflow:auto'>" + Rows(30) + editor + Rows(120) + "</div>" + Rows(20),
            "fixed" => "<div style='height:400px;border:1px solid #333'>" + Rows(10) + editor + Rows(30) + "</div>" + Rows(100),
            "float" => "<div style='float:right;width:30px;height:30px;background:#c33'></div>" + Rows(5) + editor + Rows(100),
            "flex" => "<div style='display:flex'><div style='flex:1'>" + Rows(3) + editor + Rows(10) + "</div><div style='width:50px'>x</div></div>" + Rows(100),
            "backgrounds" => Rows(8) + editor + "<div style='border:1px solid #333;border-radius:6px;box-shadow:0 2px 4px #888;padding:4px;margin:3px'>" + Rows(4, "card ", "height:20px;background:#def") + "</div>" + Rows(100),
            _ => "<div style='margin:10px 0'>" + Rows(4) + "</div>" + editor + "<div style='margin:12px 0;height:30px;background:#eee'></div>" + Rows(100),
        };
        var s = new Surface(body);
        MutableNode host = Find(s.Doc, "f");
        s.Page.Focus(host, FocusReason.Script);
        s.Page.CollapseSelection(host.FirstChild, 1);
        var steps = new List<(string, Action)>();
        for (int round = 0; round < 2; round++)
        {
            steps.Add(("type", () => s.Page.InsertText("hello", s.Tick())));
            steps.Add(("type long", () => s.Page.InsertText(" world and some more words that wrap around the box", s.Tick())));
            steps.Add(("enter", () => s.Key("Enter")));
            steps.Add(("type", () => s.Page.InsertText("second paragraph with more words to wrap around the narrow box again", s.Tick())));
            steps.Add(("enter", () => s.Key("Enter")));
            steps.Add(("enter", () => s.Key("Enter")));
            for (int i = 0; i < 30; i++)
            {
                steps.Add(("backspace", () => s.Key("Backspace")));
            }
        }

        int n = 0;
        foreach ((string name, Action act) in steps)
        {
            s.Step(act, $"step {++n} ({name})");
        }

        if (around is "plain" or "nested" or "backgrounds" && editor == Editor)
        {
            Assert.True(s.Painter.ReshapedPaints >= 8, $"{s.Painter.ReshapedPaints} steps painted the reshaped block alone: " + string.Join(" ", s.Outcomes.GroupBy(o => o).Select(g => g.Count() + "x" + g.Key)));
        }
    }

    private static string Around(string around, string box) => around switch
    {
        "plain" => Rows(40, "a") + box + Rows(120, "b"),
        "nested" => "<div style='padding:6px;border:2px solid #888;background:#fafafa'><div style='margin:0 4px'>" + Rows(5) + box + Rows(5) + "</div></div>" + Rows(120),
        "scroller" => "<div style='height:300px;overflow:auto'>" + Rows(30) + box + Rows(120) + "</div>" + Rows(20),
        "fixed" => "<div style='height:400px;border:1px solid #333'>" + Rows(10) + box + Rows(30) + "</div>" + Rows(100),
        "float" => "<div style='float:right;width:30px;height:30px;background:#c33'></div>" + Rows(5) + box + Rows(100),
        "flex" => "<div style='display:flex'><div style='flex:1'>" + Rows(3) + box + Rows(10) + "</div><div style='width:50px'>x</div></div>" + Rows(100),
        "backgrounds" => Rows(8) + box + "<div style='border:1px solid #333;border-radius:6px;box-shadow:0 2px 4px #888;padding:4px;margin:3px'>" + Rows(4, "card ", "height:20px;background:#def") + "</div>" + Rows(100),
        "outlines" => Rows(8) + box + "<div style='outline:2px solid #36c;height:20px'>outlined</div>" + Rows(100),
        _ => "<div style='margin:10px 0'>" + Rows(4) + "</div>" + box + "<div style='margin:12px 0;height:30px;background:#eee'></div>" + Rows(100),
    };

    [Theory]
    [InlineData("plain", true)]
    [InlineData("nested", true)]
    [InlineData("margins", true)]
    [InlineData("backgrounds", true)]
    [InlineData("scroller", false)]
    [InlineData("fixed", false)]
    [InlineData("float", false)]
    [InlineData("flex", false)]
    [InlineData("outlines", false)]
    public void ABoxThatChangesHeightMovesTheItemsAfterIt(string around, bool expectMoved)
    {
        var s = new Surface(Around(around, "<div id=f style='height:30px;background:#c33;border:1px solid #333'>panel</div>"));
        MutableNode f = Find(s.Doc, "f");
        var steps = new List<(string, Action)>();
        foreach (int h in new[] { 55, 80, 80, 31, 120, 30, 64, 64, 200, 30 })
        {
            steps.Add(("height " + h, () => f.SetAttribute("style", "height:" + h + "px;background:#c33;border:1px solid #333")));
        }

        // A height that is not a whole number of pixels is painted again in full: edges snap to pixels.
        steps.Add(("height 40.5", () => f.SetAttribute("style", "height:40.5px;background:#c33;border:1px solid #333")));
        steps.Add(("height 30", () => f.SetAttribute("style", "height:30px;background:#c33;border:1px solid #333")));
        int n = 0;
        foreach ((string name, Action act) in steps)
        {
            s.Step(act, $"step {++n} ({name})");
        }

        if (expectMoved)
        {
            Assert.True(s.Painter.ShiftedPaints >= 6, $"{s.Painter.ShiftedPaints} steps moved the items in place: " + string.Join(" ", s.Outcomes.GroupBy(o => o).Select(g => g.Count() + "x" + g.Key)));
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AWidthThatChangesInFlowAndAFirstCharacterIntoAnEmptyFieldPaintLikeAFreshList(bool field)
    {
        string body = field
            ? "<p>Name</p><input id=f style='display:block;width:90px'>" + Rows(150)
            : Rows(5) + "<div id=f style='height:30px;background:#c33;margin:7px 0 9px'></div>" + Rows(150);
        var s = new Surface(body);
        MutableNode f = Find(s.Doc, "f");
        var steps = new List<(string, Action)>();
        if (field)
        {
            Node node = Ix.Id(s.Page, "f");
            s.Page.Focus(node);
            for (int i = 0; i < 4; i++)
            {
                steps.Add(("first", () => s.Page.InsertText("a", s.Tick())));
                steps.Add(("more", () => s.Page.InsertText("bc", s.Tick())));
                for (int k = 0; k < 3; k++)
                {
                    steps.Add(("back", () => s.Key("Backspace")));
                }
            }
        }
        else
        {
            string baseStyle = f.GetAttribute("style") ?? "";
            for (int i = 1; i <= 12; i++)
            {
                int w = 20 + ((i * 37) % 280);
                steps.Add(("width " + w, () => f.SetAttribute("style", baseStyle + ";width:" + w + "px")));
            }

            steps.Add(("height too", () => f.SetAttribute("style", baseStyle + ";width:100px;height:55px")));
            steps.Add(("back", () => f.SetAttribute("style", baseStyle)));
        }

        int n = 0;
        foreach ((string name, Action act) in steps)
        {
            s.Step(act, $"step {++n} ({name})");
        }
    }
}
