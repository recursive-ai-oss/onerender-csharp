using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using OneRender.Image;
using OneRender.Interaction;
using OneRender.Painting;
using OneRender.TestSupport;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// Indicative timings of structural edits (insert, remove, move, show and hide, a details toggle) in pages of 1k, 20k and 100k rows, with the
/// phases of the flush. Runs only when ONERENDER_TIMING is set and appends its rows to the file named by ONERENDER_TIMING_OUT.
/// </summary>
[Collection("ContainedLayoutSwitch")]
[WindowedRegeneration]
public class StructuralEditTimingTests
{
    private const int W = 600, H = 400;

    private static readonly string[] Sheets =
    [
        ".r{margin:0;height:20px}.g{margin:0}",
        ".g{margin:0}.r{margin:0;height:20px}.r:nth-child(even){background:#eee}.r+.r{border-top:1px solid #ccc}.r:last-child{color:#c00}",
    ];

    public static TheoryData<string, int, int> Cases()
    {
        // The sheet argument is the shape too: 0 and 1 are a flat list with a plain and a structural-selector sheet; 2 and 3 the same rows in groups of 1000.
        var d = new TheoryData<string, int, int>();
        foreach (string c in new[] { "insert", "remove", "move", "hide", "details" })
        {
            foreach (int sheet in new[] { 0, 1, 2, 3 })
            {
                foreach (int rows in new[] { 1000, 20000, 100000 })
                {
                    d.Add(c, rows, sheet);
                }
            }
        }

        return d;
    }

    private static MutableNode Row(MutableDocument md, int i) => Row(md.DocumentElement.LastChild, i);

    private static MutableNode Row(MutableNode parent, int i)
    {
        MutableNode n = parent.FirstChild;
        for (int k = 0; k < i && !n.IsNull; k++)
        {
            n = n.NextSibling;
        }

        return n;
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void Cost(string name, int rows, int sheet)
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

        bool grouped = sheet >= 2;
        var sb = new StringBuilder("<!DOCTYPE html><style>").Append(Sheets[sheet & 1]).Append("</style><body style='margin:0'>");
        for (int i = 0; i < rows; i++)
        {
            if (grouped && i % 1000 == 0)
            {
                sb.Append("<div class=g>");
            }

            sb.Append("<div class=r id=r").Append(i).Append(">Row ").Append(i).Append("</div>");
            if (grouped && i % 1000 == 999)
            {
                sb.Append("</div>");
            }
        }

        sb.Append("<details id=d><summary>More</summary><p>Hidden text</p></details></body>");
        var fonts = FontProviders.CreateDefault();
        MutableDocument md = MutableDocument.Parse(sb.ToString());
        var page = InteractivePage.Create(md, new HtmlPageOptions(fonts) { ViewportWidth = W, ViewportHeight = H });
        var painter = new Painter();
        var list = new RetainedDisplayList();
        var options = new PaintOptions(W, H) { Fonts = fonts, Scroll = page.Page.Scroll, Images = new ImageStore(_ => null) };
        page.Repaint(painter, list, in options);

        MutableNode body = md.DocumentElement.LastChild;
        int mid = rows / 2;
        MutableNode target, after, far;
        MutableNode host = body;
        if (grouped)
        {
            host = Row(md, rows / 2000);
            target = Row(host, 500);
            far = Row(host, 540);
        }
        else
        {
            target = Row(body, mid);
            far = Row(body, mid + 40);
        }

        after = target.NextSibling;
        MutableNode details = body.LastChild;
        if (grouped)
        {
            // The details element follows the groups.
        }

        MutableNode fresh = md.CreateElement("div");
        fresh.SetAttribute("class", "r");
        fresh.AppendChild(md.CreateTextNode("New row"));
        // Each edit is timed; its undo is flushed outside the timing, so the page returns to its state.
        (Action Edit, Action Undo) steps = name switch
        {
            "insert" => (() => host.InsertBefore(fresh, target), () => fresh.Remove()),
            "remove" => (() => target.Remove(), () => host.InsertBefore(target, after)),
            "move" => (() => host.InsertBefore(target, far), () => host.InsertBefore(target, after)),
            "hide" => (() => target.SetAttribute("style", "display:none"), () => target.RemoveAttribute("style")),
            _ => (() => details.SetAttribute("open", ""), () => details.RemoveAttribute("open")),
        };

        for (int i = 0; i < 3; i++)
        {
            steps.Edit();
            page.Flush();
            page.Repaint(painter, list, in options);
            steps.Undo();
            page.Flush();
            page.Repaint(painter, list, in options);
        }

        double bestEdit = double.MaxValue, bestAll = double.MaxValue;
        string why = "";
        double[] ph = new double[10];
        double[] best = new double[10];
        Array.Fill(best, double.MaxValue);
        for (int i = 0; i < 7; i++)
        {
            long s = Stopwatch.GetTimestamp();
            steps.Edit();
            page.Flush();
            double e = Stopwatch.GetElapsedTime(s).TotalMilliseconds;
            page.Repaint(painter, list, in options);
            double all = Stopwatch.GetElapsedTime(s).TotalMilliseconds;
            HtmlPage hp = page.Page;
            ph[0] = page.LastCascadeMs;
            ph[1] = page.LastRebaseMs;
            ph[2] = hp.LastPrepareMs;
            ph[3] = hp.LastPlaceMs;
            ph[4] = hp.LastStyledMs;
            ph[5] = hp.LastDisplayCheckMs;
            ph[6] = hp.LastBoxesLayoutMs;
            ph[7] = page.LastHitsMs;
            ph[8] = hp.Updater!.LastBoxesMs;
            ph[9] = hp.Updater.LastLayoutMs;
            if (e < bestEdit)
            {
                why = hp.Updater.ContainedRefusal + " " + hp.Updater.ContainedRefusalDetail + " hits:" + page.Hits.LastRefreshWhy;
                bestEdit = e;
                Array.Copy(ph, best, ph.Length);
            }

            bestAll = Math.Min(bestAll, all);
            steps.Undo();
            page.Flush();
            page.Repaint(painter, list, in options);
        }

        string row = $"{name} rows={rows} sheet={sheet}: edit {bestEdit:F2} all {bestAll:F2} | cascade {best[0]:F2} rebase {best[1]:F2} prepare {best[2]:F2} place {best[3]:F2} styled {best[4]:F2} displayCheck {best[5]:F2} boxes+layout {best[6]:F2} (boxes {best[8]:F2} layout {best[9]:F2}) hits {best[7]:F2} | rebuilds {page.MutationRebuildCount} reason {page.LastMutationRebuildReason} | layout '{why}'\n";
        File.AppendAllText(Environment.GetEnvironmentVariable("ONERENDER_TIMING_OUT") ?? "timing-structural.txt", row);
    }

    [Theory]
    [InlineData(1000, "li")]
    [InlineData(20000, "li")]
    [InlineData(100000, "li")]
    
    [InlineData(1000, "oli")]
    [InlineData(20000, "oli")]
    [InlineData(100000, "oli")]
    [InlineData(1000, "div")]
    [InlineData(20000, "div")]
    [InlineData(100000, "div")]
    
    public void AppPageCost(int rows, string tag)
    {
        if (Environment.GetEnvironmentVariable("ONERENDER_TIMING") is null || Environment.GetEnvironmentVariable("ONERENDER_TIMING_ONLY") != "app")
        {
            return;
        }

        var sb = new StringBuilder("<!DOCTYPE html><style>.r{margin:0}.r:hover{background:#eee}#ed{min-height:20px;border:1px solid #888}</style><body style='margin:0;font:14px/20px sans-serif'>");
        sb.Append("<button id=bt>b</button><label id=lb for=f>Name</label><input id=f value=hello style='width:300px;height:24px;box-sizing:border-box'>");
        sb.Append("<div id=ed contenteditable=true><p>one</p><p>two</p></div>");
        string item = tag == "oli" ? "li" : tag;
        sb.Append(tag == "li" ? "<ul id=list style='margin:0;padding:0;list-style:none'>" : tag == "oli" ? "<ol id=list style='margin:0;padding:0 0 0 40px'>" : "<div id=list>");
        for (int i = 0; i < rows; i++)
        {
            sb.Append('<').Append(item).Append(" class=r>row ").Append(i).Append("</").Append(item).Append('>');
        }

        sb.Append(tag == "li" ? "</ul></body>" : tag == "oli" ? "</ol></body>" : "</div></body>");
        var fonts = FontProviders.CreateDefault();
        MutableDocument md = MutableDocument.Parse(sb.ToString());
        var page = InteractivePage.Create(md, new HtmlPageOptions(fonts) { ViewportWidth = W, ViewportHeight = H });
        var painter = new Painter();
        var list = new RetainedDisplayList();
        var options = new PaintOptions(W, H) { Fonts = fonts, Scroll = page.Page.Scroll, Images = new ImageStore(_ => null) };
        page.Repaint(painter, list, in options);
        MutableNode label = md.DocumentElement.LastChild.FirstChild.NextSibling;
        MutableNode ul = Row(md, 4);
        MutableNode mid = Row(ul, rows / 2), after = mid.NextSibling;
        MutableNode fresh = md.CreateElement(item);
        fresh.SetAttribute("class", "r");
        fresh.AppendChild(md.CreateTextNode("new"));
        int n = 0;
        var cases = new (string Name, Action Edit, Action Undo)[]
        {
            ("label", () => label.SetTextContent("Name " + n++), () => { }),
            ("rowadd", () => ul.InsertBefore(fresh, mid), () => fresh.Remove()),
            ("rowdel", () => mid.Remove(), () => ul.InsertBefore(mid, after)),
        };
        var outp = new StringBuilder();
        foreach ((string name, Action edit, Action undo) in cases)
        {
            double best = double.MaxValue, bestLayout = 0;
            string why = "";
            for (int i = 0; i < 6; i++)
            {
                long t0 = Stopwatch.GetTimestamp();
                edit();
                page.Flush();
                double e = Stopwatch.GetElapsedTime(t0).TotalMilliseconds;
                if (e < best)
                {
                    best = e;
                    bestLayout = page.Page.Updater!.LastLayoutMs;
                    why = page.Page.Updater.ContainedRefusal + " " + page.Page.Updater.ContainedRefusalDetail + " reused " + page.Page.Updater.ReusedSubtrees + " contained " + page.Page.Updater.ContainedLayouts;
                }

                page.Repaint(painter, list, in options);
                undo();
                page.Flush();
                page.Repaint(painter, list, in options);
            }

            outp.Append($"app {tag} rows={rows} {name}: flush {best:F2} layout {bestLayout:F2} [{why}]\n");
        }

        File.AppendAllText(Environment.GetEnvironmentVariable("ONERENDER_TIMING_OUT") ?? "timing-structural.txt", outp.ToString());
    }
}
