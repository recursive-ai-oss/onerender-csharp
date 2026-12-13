using System.Diagnostics;
using System.IO;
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
/// Indicative timings of the edits that change a field's fragment shape or its size, of composition, of a selection over many lines, of typing with spelling marks and of
/// animation ticks, next to pages of different sizes. Runs only when ONERENDER_TIMING is set and appends its rows to timing-shapes.txt.
/// </summary>
[Collection("ContainedLayoutSwitch")]
[ReshapedSplice]
public class EditShapeCostTimingTests
{
    private const int W = 600, H = 400;

    private static string Html(string head, string top, int rows, bool scroller)
    {
        var sb = new StringBuilder("<!DOCTYPE html><style>@keyframes spin{to{transform:rotate(360deg)}}@keyframes grow{from{width:20px}to{width:80px}}").Append(head).Append("</style><body style='margin:0'>").Append(top);
        if (scroller)
        {
            sb.Append("<div style='height:300px;overflow:auto'>");
        }

        for (int i = 0; i < rows; i++)
        {
            sb.Append("<div style='height:20px'>Row ").Append(i).Append("</div>");
        }

        return sb.Append(scroller ? "</div></body>" : "</body>").ToString();
    }

    private sealed class Words : ISpellingHost
    {
        public InteractivePage? Page;

        public bool RequestCheck(SpellCheckRequest request)
        {
            var bad = new List<SpellRange>();
            foreach (SpellWord w in request.Words)
            {
                if (request.Text.AsSpan(w.Start, w.Length).Length > 3)
                {
                    bad.Add(new SpellRange(w.Start, w.Length));
                }
            }

            Page!.CompleteSpellCheck(request, bad);
            return true;
        }
    }

    private static MutableNode FindById(MutableDocument md, string id)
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

    public static TheoryData<string, int, bool> Cases()
    {
        var d = new TheoryData<string, int, bool>();
        foreach (string c in new[] { "textarea-line", "empty-field", "ime", "select-1000", "spell", "transform-tick", "width-tick-boxed", "width-tick-flow", "height-tick", "fit-content-field", "grow-editor" })
        {
            foreach ((int rows, bool sc) in new[] { (1000, false), (20000, false), (100000, false), (100000, true) })
            {
                d.Add(c, rows, sc);
            }
        }

        return d;
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void Cost(string name, int rows, bool scroller)
    {
        if (Environment.GetEnvironmentVariable("ONERENDER_TIMING") is null)
        {
            return;
        }

        string filter = Environment.GetEnvironmentVariable("ONERENDER_TIMING_ONLY") ?? "";
        if (filter.Length > 0 && !filter.Split(',').Contains(name))
        {
            return;
        }

        HitTester.CrossCheck = false;
        bool shift = Environment.GetEnvironmentVariable("ONERENDER_NOSHIFT") != "1";
        BlockLayoutEngine.ShiftedLayoutEnabled = shift;
        HitTester.ShiftEnabled = shift;
        Painter.ShiftPaintEnabled = shift;
        Painter.ScrollerBarsPatchEnabled = Environment.GetEnvironmentVariable("ONERENDER_NOBARS") != "1";
        string top = "", head = "";
        string longText = string.Join("\n", Enumerable.Range(0, 1000).Select(i => "line " + i));
        switch (name)
        {
            case "textarea-line": top = "<textarea id=f style='width:200px;height:60px;display:block'>one two three</textarea>"; break;
            case "empty-field": top = "<input id=f value='' style='width:90px;display:block'>"; break;
            case "ime": top = "<input id=f value='hello world' style='width:90px;display:block'>"; break;
            case "select-1000": top = "<textarea id=f style='width:200px;height:200px;display:block'>" + longText + "</textarea>"; break;
            case "spell": top = "<textarea id=f spellcheck=true style='width:200px;height:60px;display:block'>wrongg wordz here and teh rest</textarea>"; break;
            case "transform-tick": top = "<div style='height:30px'><div style='width:30px;height:30px;background:#c33;animation:spin 1s linear infinite'></div></div>"; break;
            case "width-tick-boxed": top = "<div style='width:300px;height:30px;overflow:hidden'><div style='height:30px;background:#c33;animation:grow 1s linear infinite alternate'></div></div>"; break;
            case "height-tick": top = "<div id=f style='height:30px;background:#c33'></div>"; break;
            case "width-tick-flow": top = "<div style='height:30px;background:#c33;animation:grow 1s linear infinite alternate'></div>"; break;
            case "fit-content-field": top = "<div id=f contenteditable style='width:fit-content;min-width:20px;height:24px'>abc</div>"; break;
            case "grow-editor": top = "<div id=f contenteditable style='width:200px'>abc</div>"; break;
        }

        var fonts = FontProviders.CreateDefault();
        MutableDocument doc = MutableDocument.Parse(Html(head, top, rows, scroller));
        var page = InteractivePage.Create(doc, new HtmlPageOptions(fonts) { ViewportWidth = W, ViewportHeight = H });
        if (name == "spell")
        {
            page.SpellingHost = new Words { Page = page };
        }

        var painter = new Painter();
        var list = new RetainedDisplayList();
        var options = new PaintOptions(W, H) { Fonts = fonts, Scroll = page.Page.Scroll, Images = new ImageStore(_ => null) };
        page.Repaint(painter, list, in options);
        double t = 1000;
        Node f = name.Contains("tick") ? default : Ix.Id(page, "f");
        if (!f.IsNull)
        {
            page.Focus(f);
            page.SetSelection(f, 0, 0);
        }

        var steps = new List<(string Label, Action Act)>();
        switch (name)
        {
            case "textarea-line":
                steps.Add(("enter", () => page.HandleKey(new KeyInput { Key = "Enter", Code = "Enter", Down = true, Time = t += 16 })));
                steps.Add(("backspace", () => page.HandleKey(new KeyInput { Key = "Backspace", Code = "Backspace", Down = true, Time = t += 16 })));
                break;
            case "empty-field":
                steps.Add(("first-char", () => page.InsertText("a", t += 16)));
                steps.Add(("last-out", () => page.HandleKey(new KeyInput { Key = "Backspace", Code = "Backspace", Down = true, Time = t += 16 })));
                break;
            case "ime":
                int n = 0;
                steps.Add(("preedit", () => page.CompositionUpdate(n++ % 2 == 0 ? "ni" : "nihao", 2, 0, 2, t += 16)));
                break;
            case "select-1000":
                steps.Add(("select-all", () => page.SetSelection(f, 0, longText.Length)));
                steps.Add(("collapse", () => page.SetSelection(f, 5, 5)));
                break;
            case "spell":
                steps.Add(("type", () => page.InsertText("q", t += 16)));
                steps.Add(("backspace", () => page.HandleKey(new KeyInput { Key = "Backspace", Code = "Backspace", Down = true, Time = t += 16 })));
                break;
            case "height-tick":
                {
                    MutableNode box = FindById(doc, "f");
                    int tick = 0;
                    steps.Add(("tick", () => box.SetAttribute("style", "height:" + (tick++ % 2 == 0 ? 55 : 30) + "px;background:#c33")));
                    break;
                }

            case "fit-content-field":
            case "grow-editor":
                steps.Add(("type", () => page.InsertText("x", t += 16)));
                if (name == "grow-editor")
                {
                    steps.Add(("enter", () => page.HandleKey(new KeyInput { Key = "Enter", Code = "Enter", Down = true, Time = t += 16 })));
                }

                steps.Add(("backspace", () => page.HandleKey(new KeyInput { Key = "Backspace", Code = "Backspace", Down = true, Time = t += 16 })));
                break;
            default:
                steps.Add(("tick", () => { }));
                break;
        }

        if (name == "ime")
        {
            page.CompositionStart(t);
        }

        // Warm up.
        for (int i = 0; i < 3; i++)
        {
            foreach ((_, Action act) in steps)
            {
                act();
                page.Advance(t += 16);
                page.Repaint(painter, list, in options);
            }
        }

        var sb = new StringBuilder($"{name} rows={rows} scroller={scroller}");
        int layouts0 = page.Page.Updater!.ContainedLayouts;
        int patched0 = painter.PatchedPaints, units0 = painter.UnitRepaints, shifted0 = painter.ShiftedPaints, reshaped0 = painter.ReshapedPaints, hits0 = page.Hits.RefreshedInPlace, repaints = 0;
        foreach ((string label, Action act) in steps)
        {
            double bestEdit = double.MaxValue, bestAll = double.MaxValue;
            // Each label runs in sequence with the others, so the page returns to its state.
            for (int i = 0; i < 5; i++)
            {
                foreach ((string l2, Action a2) in steps)
                {
                    long s = Stopwatch.GetTimestamp();
                    a2();
                    double e = Stopwatch.GetElapsedTime(s).TotalMilliseconds;
                    page.Advance(t += 16);
                    page.Repaint(painter, list, in options);
                    repaints++;
                    double all = Stopwatch.GetElapsedTime(s).TotalMilliseconds;
                    if (l2 == label)
                    {
                        bestEdit = Math.Min(bestEdit, e);
                        bestAll = Math.Min(bestAll, all);
                    }
                }
            }

            sb.Append($"  {label}: edit {bestEdit:F3} all {bestAll:F3}");
        }

        sb.Append("  declines:");
        foreach ((string label, Action act) in steps)
        {
            int jc = painter.JournalCount;
            long th = Stopwatch.GetTimestamp();
            act();
            double actMs = Stopwatch.GetElapsedTime(th).TotalMilliseconds;
            th = Stopwatch.GetTimestamp();
            page.Advance(t += 16);
            double advMs = Stopwatch.GetElapsedTime(th).TotalMilliseconds;
            sb.Append($" [{label}: journal {jc} tree {page.Page.Fragments.Count} reshape {page.Page.Fragments.ReshapeVersion == page.Page.Fragments.Version} aligned {page.Page.Updater!.LayoutDelta.Aligned} reshapeRoot {page.Page.Updater.LayoutDelta.ReshapeRoot}]");
            th = Stopwatch.GetTimestamp();
            page.Repaint(painter, list, in options);
            double repMs = Stopwatch.GetElapsedTime(th).TotalMilliseconds;
            th = Stopwatch.GetTimestamp();
            page.Hits.EnsureBuilt();
            double hitMs = Stopwatch.GetElapsedTime(th).TotalMilliseconds;
            sb.Append($" act {actMs:F1} advance {advMs:F1} repaint {repMs:F1} hits {hitMs:F1} (index refreshed {page.Hits.LastRefreshWhy});");
            sb.Append($" {label}=shiftMs {painter.LastShiftMs:F1} patch {painter.LastPatchDecline} (fragment {painter.LastReclassifyFragment} kind {(painter.LastReclassifyFragment >= 0 ? page.Page.Fragments.KindOf(painter.LastReclassifyFragment) : -1)} box {(painter.LastReclassifyFragment >= 0 ? page.Page.Fragments.BoxOf(painter.LastReclassifyFragment) : -1)}) unit {painter.LastUnitDecline}; hits {page.Hits.LastRefreshWhy}; layout '{page.Page.Updater!.ContainedRefusal}' {page.Page.Updater.ContainedRefusalDetail};");
        }

        sb.Append($"  (shifted layouts {page.Page.Updater.ShiftedLayouts}; contained layouts {page.Page.Updater.ContainedLayouts - layouts0}; of {repaints} repaints: patched {painter.PatchedPaints - patched0}, unit {painter.UnitRepaints - units0}, shifted {painter.ShiftedPaints - shifted0}, reshaped {painter.ReshapedPaints - reshaped0}; hit index refreshed {page.Hits.RefreshedInPlace - hits0})\n");
        File.AppendAllText(Environment.GetEnvironmentVariable("ONERENDER_TIMING_OUT") ?? "timing-shapes.txt", sb.ToString());
    }
}
