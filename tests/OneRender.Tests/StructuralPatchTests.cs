using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using OneRender.Image;
using OneRender.Interaction;
using OneRender.Layout;
using OneRender.Painting;
using OneRender.Tree;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// Rows added to, deleted from, moved and swapped in a long list, a label renamed and rows shown and hidden: the retained list follows the edit in place and the
/// picture is the one a fresh paint gives, at device pixel ratio 1 and 2, in pages with nested scrollers, clipping containers and positioned content (which may
/// paint in full but must come out the same).
/// </summary>
[Collection("ContainedLayoutSwitch")]
[WindowedRegeneration]
public class StructuralPatchTests
{
    private const int W = 600, H = 400;

    public static TheoryData<string, float, int, bool> Scenes()
    {
        var d = new TheoryData<string, float, int, bool>();
        foreach (float dpr in new[] { 1f, 2f })
        {
            foreach (string scene in new[] { "plain", "background", "wrapped", "nested", "clip", "scroller", "positioned", "decorated", "ordered", "outlined", "boxshadow", "textshadow", "opacity" })
            {
                d.Add(scene, dpr, 7, false);
                d.Add(scene, dpr, 11, false);

                // Ink that reaches outside the border box (rings, shadows) has to be damaged where it stood and where it stands.
                d.Add(scene, dpr, 5, true);
                if (scene is "outlined" or "boxshadow" or "textshadow")
                {
                    d.Add(scene, dpr, 13, true);
                    d.Add(scene, dpr, 21, true);
                }
            }
        }

        return d;
    }

    private static string Html(string scene, int rows)
    {
        string head = "<style>.r{margin:0}.bg .r{background:#eef;border-bottom:1px solid #99a}.w{width:150px}.n b{color:#a00}.dec{text-decoration:underline}.out .r:nth-child(5){outline:2px solid #c0c}.bs .r:nth-child(5),.bs .r:nth-child(9){box-shadow:0 0 6px 3px #06c;background:#fed}.ts .r:nth-child(3n){text-shadow:3px 2px 2px #c00}</style>";
        string listStyle = "margin:0;padding:0;list-style:none";
        string cls = scene == "background" ? "bg" : scene == "wrapped" ? "w" : scene == "nested" ? "n" : scene == "outlined" ? "out" : scene == "boxshadow" ? "bs" : scene == "textshadow" ? "ts" : "";
        var sb = new StringBuilder("<!DOCTYPE html>").Append(head).Append("<body style=\"margin:0;font:14px/20px sans-serif\"><div style=\"height:26px;background:#cde\"><span id=lb>Title</span></div>");
        string open = scene switch
        {
            "clip" => "<div style=\"overflow:clip;height:2000px\">",
            "scroller" => "<div style=\"height:300px;overflow:auto\">",
            "positioned" => "<div style=\"position:relative\">",
            "decorated" => "<div class=dec>",
            "opacity" => "<div style=\"opacity:.9\">",
            _ => "<div>",
        };
        sb.Append(open);
        sb.Append(scene == "ordered" ? "<ol" : "<ul").Append(" id=list class=\"").Append(cls).Append("\" style=\"").Append(listStyle).Append(scene == "ordered" ? ";list-style:decimal;padding-left:30px" : string.Empty).Append("\">");
        for (int i = 0; i < rows; i++)
        {
            sb.Append(RowHtml(scene, i, "row "));
        }

        sb.Append(scene == "ordered" ? "</ol>" : "</ul>").Append("</div><div style=\"height:30px;background:#cec\">tail</div></body>");
        return sb.ToString();
    }

    private static string RowHtml(string scene, int i, string prefix) => scene switch
    {
        "wrapped" => string.Create(CultureInfo.InvariantCulture, $"<li class=r>{prefix}{i} {new string('w', 3 + (i * 7 % 40))} {new string('v', i * 3 % 30)} end</li>"),
        "nested" => string.Create(CultureInfo.InvariantCulture, $"<li class=r><div><span>{prefix}{i}</span> <b>bold {i}</b></div></li>"),
        "positioned" => string.Create(CultureInfo.InvariantCulture, $"<li class=r style=\"position:relative\">{prefix}{i}<i style=\"position:absolute;right:4px;top:2px\">x</i></li>"),
        _ => string.Create(CultureInfo.InvariantCulture, $"<li class=r>{prefix}{i}</li>"),
    };

    [Theory]
    [MemberData(nameof(Scenes))]
    public void RandomEditsEqualAFreshPaint(string scene, float dpr, int seed, bool contained)
    {
        bool was = FragmentTree.MapEnabled, wasContained = BlockLayoutEngine.ContainedLayoutEnabled;
        FragmentTree.MapEnabled = true;
        BlockLayoutEngine.ContainedLayoutEnabled = contained;
        try
        {
            Run(scene, dpr, seed, contained);
        }
        finally
        {
            FragmentTree.MapEnabled = was;
            BlockLayoutEngine.ContainedLayoutEnabled = wasContained;
        }
    }

    private static void Run(string scene, float dpr, int seed, bool contained)
    {
        var rng = new Random(seed);
        var fonts = FontProviders.CreateDefault();
        MutableDocument md = MutableDocument.Parse(Html(scene, 60));
        var page = InteractivePage.Create(md, new HtmlPageOptions(fonts) { ViewportWidth = W, ViewportHeight = H, Scrollbars = OneRender.Layout.ScrollbarMode.Classic }, null);
        var painter = new Painter();
        var list = new RetainedDisplayList();
        var options = new PaintOptions(W, H) { Fonts = fonts, Scroll = page.Page.Scroll, DevicePixelRatio = dpr, Images = new ImageStore(_ => null) };
        page.Repaint(painter, list, in options);
        var ro = new RasterOptions { DevicePixelRatio = dpr };
        int pw = (int)(W * dpr), ph = (int)(H * dpr);
        RgbaImage surface = DisplayListRasterizer.Render(list.Current, pw, ph, ro);
        list.ClearDamage();
        MutableNode lst = md.Root.QuerySelector("#list");
        var rows = new List<MutableNode>();
        for (MutableNode r = lst.FirstChild; !r.IsNull; r = r.NextSibling)
        {
            rows.Add(r);
        }

        int serial = 0, mapped0 = painter.MappedPaints, steps = 40;
        string last = "";
        for (int step = 0; step < steps; step++)
        {
            int ops = 1 + rng.Next(scene == "plain" ? 2 : 4);
            var log = new StringBuilder();
            for (int o = 0; o < ops; o++)
            {
                int kind = rng.Next(10);
                switch (kind)
                {
                    case 0:
                    case 1:
                    case 2:
                    {
                        int at = rng.Next(rows.Count + 1);
                        MutableNode tmp = md.CreateElement("div");
                        tmp.SetInnerHtml(RowHtml(scene, 1000 + serial++, "new "));
                        MutableNode li = tmp.FirstChild;
                        MutableNode before = at < rows.Count ? rows[at] : default;
                        if (before.IsNull)
                        {
                            lst.AppendChild(li);
                            rows.Add(li);
                        }
                        else
                        {
                            lst.InsertBefore(li, before);
                            rows.Insert(at, li);
                        }

                        log.Append("add@").Append(at).Append(' ');
                        break;
                    }

                    case 3:
                    case 4:
                    case 5:
                        if (rows.Count > 4)
                        {
                            int at = rng.Next(rows.Count);
                            rows[at].Remove();
                            rows.RemoveAt(at);
                            log.Append("del@").Append(at).Append(' ');
                        }

                        break;
                    case 6:
                        if (rows.Count > 4)
                        {
                            int from = rng.Next(rows.Count), to = rng.Next(rows.Count);
                            if (from != to)
                            {
                                MutableNode r = rows[from];
                                rows.RemoveAt(from);
                                if (to > from)
                                {
                                    to--;
                                }

                                if (to >= rows.Count)
                                {
                                    lst.AppendChild(r);
                                    rows.Add(r);
                                }
                                else
                                {
                                    lst.InsertBefore(r, rows[to]);
                                    rows.Insert(to, r);
                                }

                                log.Append("move ").Append(from).Append("->").Append(to).Append(' ');
                            }
                        }

                        break;
                    case 7:
                        md.Root.QuerySelector("#lb").SetTextContent("Title " + serial++);
                        log.Append("label ");
                        break;
                    case 8:
                        if (rows.Count > 0)
                        {
                            int at = rng.Next(rows.Count);
                            bool hide = rng.Next(2) == 0;
                            rows[at].SetAttribute("style", hide ? "display:none" : "");
                            log.Append(hide ? "hide@" : "show@").Append(at).Append(' ');
                        }

                        break;
                    default:
                        if (rows.Count > 1)
                        {
                            int a = rng.Next(rows.Count), b = rng.Next(rows.Count);
                            if (a != b)
                            {
                                int lo = Math.Min(a, b), hi = Math.Max(a, b);
                                MutableNode ra = rows[lo], rb = rows[hi];
                                MutableNode afterB = rb.NextSibling;
                                lst.InsertBefore(rb, ra);
                                if (afterB.IsNull)
                                {
                                    lst.AppendChild(ra);
                                }
                                else
                                {
                                    lst.InsertBefore(ra, afterB);
                                }

                                rows[lo] = rb;
                                rows[hi] = ra;
                                log.Append("swap ").Append(lo).Append(',').Append(hi).Append(' ');
                            }
                        }

                        break;
                }
            }

            page.Flush();
            page.Repaint(painter, list, in options);
            DisplayListRasterizer.RenderDamage(list.Current, surface, list.Damage, ro);
            list.ClearDamage();
            var fresh = new RetainedDisplayList();
            new Painter().Paint(page.Page.Fragments, fresh, options);
            RgbaImage want = DisplayListRasterizer.Render(fresh.Current, pw, ph, ro);
            last = $"patch '{painter.LastPatchDecline}' mapped {painter.MappedPaints - mapped0}";
            Assert.True(want.Pixels.AsSpan().SequenceEqual(surface.Pixels), $"{scene} dpr {dpr} seed {seed} step {step} [{log}] surface differs; {last}");
            Assert.True(want.Pixels.AsSpan().SequenceEqual(DisplayListRasterizer.Render(list.Current, pw, ph, ro).Pixels), $"{scene} dpr {dpr} seed {seed} step {step} [{log}] retained list differs; {last}");
            if (scene != "scroller")
            {
                // A scroller leaves out what lies far beyond its band, so its list may hold other items than a fresh one with the same picture.
                Assert.Equal(fresh.Current.Count, list.Current.Count);
            }
        }

        if (!contained && scene is "plain" or "background" or "nested" or "wrapped")
        {
            Assert.True(painter.MappedPaints - mapped0 >= 8, $"{scene} dpr {dpr} seed {seed}: only {painter.MappedPaints - mapped0} of {steps} edits followed in place; last {last} mapped decline {painter.LastMappedDecline}");
        }
    }

    private static MutableDocument TimingPage(int rows, bool ordered = false)
    {
        var html = new StringBuilder("<!DOCTYPE html><style>.r{margin:0}</style><body style=\"margin:0;font:14px/20px sans-serif\"><span id=lb>Title</span><div id=v style=\"background:#fff;width:300px\">" + string.Concat(Enumerable.Range(0, 30).Select(i => "<div style=\"height:20px\">item number " + i + "</div>")) + (ordered ? "</div><ol id=list style=\"margin:0;padding:0 0 0 40px\">" : "</div><ul id=list style=\"margin:0;padding:0;list-style:none\">"));
        for (int i = 0; i < rows; i++)
        {
            html.Append(CultureInfo.InvariantCulture, $"<li class=r>row {i}</li>");
        }

        return MutableDocument.Parse(html.Append(ordered ? "</ol></body>" : "</ul></body>").ToString());
    }

    /// <summary>Flush and repaint of one edit to a long list, with and without following fragments in place. Runs only when ONERENDER_TIMING is set.</summary>
    [Theory]
    [InlineData("rowadd", 1000)]
    [InlineData("rowdel", 1000)]
    [InlineData("swap", 1000)]
    [InlineData("label", 1000)]
    [InlineData("rebind", 1000)]
    [InlineData("rowadd", 20000)]
    [InlineData("rowdel", 20000)]
    [InlineData("swap", 20000)]
    [InlineData("label", 20000)]
    [InlineData("rebind", 20000)]
    [InlineData("rowadd", 100000)]
    [InlineData("rowdel", 100000)]
    [InlineData("swap", 100000)]
    [InlineData("label", 100000)]
    [InlineData("rebind", 100000)]
    [InlineData("class", 1000)]
    [InlineData("class", 20000)]
    [InlineData("class", 100000)]
    [InlineData("olrowadd", 1000)]
    [InlineData("olrowdel", 1000)]
    [InlineData("olrowadd", 20000)]
    [InlineData("olrowdel", 20000)]
    [InlineData("olrowadd", 100000)]
    [InlineData("olrowdel", 100000)]
    public void TimeAnEdit(string edit, int rows)
    {
        if (Environment.GetEnvironmentVariable("ONERENDER_TIMING") is null)
        {
            return;
        }

        if (Environment.GetEnvironmentVariable("ONERENDER_EDITS") is { } only && !only.Split(',').Contains(edit))
        {
            return;
        }

        string o = "";
        foreach (bool follow in new[] { false, true })
        {
            bool wasMap = FragmentTree.MapEnabled, wasFollow = Painter.StructuralPatchEnabled, wasRows = Painter.RowMoveEnabled;
            bool wasWindow = BoxTree.WindowedRegenerationEnabled, wasStruct = BlockLayoutEngine.StructuralLayoutEnabled;
            BoxTree.WindowedRegenerationEnabled = follow;
            BlockLayoutEngine.StructuralLayoutEnabled = follow;
            FragmentTree.MapEnabled = follow;
            Painter.StructuralPatchEnabled = follow;
            Painter.RowMoveEnabled = follow;
            try
            {
                o += TimeOnce(edit, rows, follow) + "\n";
            }
            finally
            {
                FragmentTree.MapEnabled = wasMap;
                Painter.StructuralPatchEnabled = wasFollow;
                Painter.RowMoveEnabled = wasRows;
                BoxTree.WindowedRegenerationEnabled = wasWindow;
                BlockLayoutEngine.StructuralLayoutEnabled = wasStruct;
            }
        }

        File.AppendAllText(Environment.GetEnvironmentVariable("ONERENDER_TIMING_OUT") ?? "timing-structural.txt", o);
    }

    private static string TimeOnce(string edit, int rows, bool follow)
    {
        var fonts = FontProviders.CreateDefault();
        bool ordered = edit.StartsWith("ol", StringComparison.Ordinal);
        string kind = ordered ? edit[2..] : edit;
        MutableDocument md = TimingPage(rows, ordered);
        var page = InteractivePage.Create(md, new HtmlPageOptions(fonts) { ViewportWidth = 960, ViewportHeight = 700, Scrollbars = OneRender.Layout.ScrollbarMode.Classic }, null);
        var painter = new Painter();
        var list = new RetainedDisplayList();
        var options = new PaintOptions(960, 700) { Fonts = fonts, Scroll = page.Page.Scroll, DevicePixelRatio = 1 };
        page.Repaint(painter, list, in options);
        list.ClearDamage();
        MutableNode lst = md.Root.QuerySelector("#list");
        MutableNode mid = lst.FirstChild;
        for (int i = 0; i < rows / 2 && !mid.IsNull; i++)
        {
            mid = mid.NextSibling;
        }

        var added = new List<MutableNode>();
        if (kind == "rowdel")
        {
            for (int i = 0; i < 30; i++)
            {
                MutableNode li = md.CreateElement("li");
                li.SetAttribute("class", "r");
                li.AppendChild(md.CreateTextNode("new " + i));
                lst.InsertBefore(li, mid);
                added.Add(li);
            }

            page.Flush();
            page.Repaint(painter, list, in options);
            list.ClearDamage();
        }

        MutableNode a = mid, b = mid.NextSibling.NextSibling.NextSibling;
        int n = 0, mapped0 = painter.MappedPaints, patched0 = painter.PatchedPaints;
        var times = new List<double>();
        var paints = new List<double>();
        var cascades = new List<double>();
        var applies = new List<double>();
        var hits = new List<double>();
        var commits = new List<double>();
        double area = 0;
        int moves = 0;
        for (int i = 0; i < 16; i++)
        {
            long s0 = Stopwatch.GetTimestamp();
            switch (kind)
            {
                case "label":
                    md.Root.QuerySelector("#lb").SetTextContent("Title " + n++);
                    break;
                case "class":
                    // A class toggled on one element near the top of the page (a value-only commit).
                    md.Root.QuerySelector("#lb").SetAttribute("class", n++ % 2 == 0 ? "on" : "off");
                    break;
                case "rowadd":
                    MutableNode li = md.CreateElement("li");
                    li.SetAttribute("class", "r");
                    li.AppendChild(md.CreateTextNode("new " + n++));
                    lst.InsertBefore(li, mid);
                    break;
                case "rebind":
                {
                    // A window onto a long list: every row of the window takes the text of the row after it.
                    MutableNode row = md.Root.QuerySelector("#v").FirstChild;
                    for (; !row.IsNull; row = row.NextSibling)
                    {
                        MutableNode next = row.NextSibling;
                        row.SetTextContent(next.IsNull ? "item number " + (30 + n) : next.TextContent);
                    }

                    n++;
                    break;
                }

                case "swap":
                {
                    // Two rows exchange places: a is put before b's successor, then b before a's old successor.
                    MutableNode after = b.NextSibling;
                    MutableNode aNext = a.NextSibling;
                    lst.InsertBefore(a, after.IsNull ? default : after);
                    if (aNext.IsNull)
                    {
                        lst.AppendChild(b);
                    }
                    else
                    {
                        lst.InsertBefore(b, aNext);
                    }

                    (a, b) = (b, a);
                    break;
                }

                default:
                    added[^1].Remove();
                    added.RemoveAt(added.Count - 1);
                    break;
            }

            long c0 = Stopwatch.GetTimestamp();
            md.Commit();
            _ = md.Snapshot();
            double commitMs = Stopwatch.GetElapsedTime(c0).TotalMilliseconds;
            page.Flush();
            long s1 = Stopwatch.GetTimestamp();
            page.Repaint(painter, list, in options);
            if (i >= 3)
            {
                commits.Add(commitMs);
                RectF db = list.Damage.Bounds;
                double drawn = db.Width * db.Height;
                if (list.Damage.MoveCount > 0)
                {
                    RectF dst = list.Damage.GetMove(0).Destination;
                    drawn -= dst.Width * dst.Height;
                    moves++;
                }

                area += drawn;
                times.Add(Stopwatch.GetElapsedTime(s0).TotalMilliseconds);
                paints.Add(Stopwatch.GetElapsedTime(s1).TotalMilliseconds);
                cascades.Add(page.LastCascadeMs + page.LastRebaseMs);
                applies.Add(page.LastApplyMs);
                hits.Add(page.LastHitsMs);
            }

            list.ClearDamage();
        }

        times.Sort();
        paints.Sort();
        cascades.Sort();
        applies.Sort();
        hits.Sort();
        commits.Sort();
        string parts = $"onehtml commit+snapshot {commits[commits.Count / 2]:F2}; prepare {page.Page.LastPrepareMs:F2} place {page.Page.LastPlaceMs:F2} styled {page.Page.LastStyledMs:F2} display {page.Page.LastDisplayCheckMs:F2} boxes+layout {page.Page.LastBoxesLayoutMs:F2} rebase {page.LastRebaseMs:F2}; restyle {cascades[cascades.Count / 2]:F2} apply (boxes+layout) {applies[applies.Count / 2]:F2} hit index {hits[hits.Count / 2]:F2} ms; ";
        return $"{edit} rows={rows} follow={follow}: flush+repaint median {times[times.Count / 2]:F2} ms (repaint alone {paints[paints.Count / 2]:F2}); to draw {area / 13:F0} px2 per step, {moves} moves; patched {painter.PatchedPaints - patched0} mapped {painter.MappedPaints - mapped0} of 16; {parts}patch '{painter.LastPatchDecline}' mapped decline {painter.LastMappedDecline}; records {painter.LastMapFragmentsMs:F2} ms shift {painter.LastShiftMs:F2} ms items {painter.LastMapItemsMs:F2} ms";
    }

    /// <summary>A pointer moving over the rows of a long list gives each row a hover background: its range of items changes length. Runs only when ONERENDER_TIMING is set.</summary>
    [Theory]
    [InlineData(1000)]
    [InlineData(20000)]
    [InlineData(100000)]
    public void TimeAHover(int rows)
    {
        if (Environment.GetEnvironmentVariable("ONERENDER_TIMING") is null)
        {
            return;
        }

        var html = new StringBuilder("<!DOCTYPE html><style>.r{margin:0}.r:hover{background:#eee}</style><body style=\"margin:0;font:14px/20px sans-serif\"><ul id=list style=\"margin:0;padding:0;list-style:none\">");
        for (int i = 0; i < rows; i++)
        {
            html.Append(CultureInfo.InvariantCulture, $"<li class=r>row {i}</li>");
        }

        var fonts = FontProviders.CreateDefault();
        MutableDocument md = MutableDocument.Parse(html.Append("</ul></body>").ToString());
        var page = InteractivePage.Create(md, new HtmlPageOptions(fonts) { ViewportWidth = 960, ViewportHeight = 700, Scrollbars = OneRender.Layout.ScrollbarMode.Classic }, null);
        var painter = new Painter();
        var list = new RetainedDisplayList();
        var options = new PaintOptions(960, 700) { Fonts = fonts, Scroll = page.Page.Scroll, DevicePixelRatio = 1 };
        page.Repaint(painter, list, in options);
        list.ClearDamage();
        var times = new List<double>();
        var splices = new List<double>();
        var replaces = new List<double>();
        double t = 1000;
        int patched0 = painter.PatchedPaints;
        for (int i = 0; i < 18; i++)
        {
            long s0 = Stopwatch.GetTimestamp();
            page.HandlePointer(new PointerInput { Action = PointerAction.Move, X = 100, Y = 30 + (i * 60 % 600), PointerId = 1, Time = t += 16 });
            page.Flush();
            page.Repaint(painter, list, in options);
            if (i >= 3)
            {
                times.Add(Stopwatch.GetElapsedTime(s0).TotalMilliseconds);
                splices.Add(painter.LastSpliceMs);
                replaces.Add(list.Current.LastReplaceMs);
            }

            list.ClearDamage();
        }

        times.Sort();
        splices.Sort();
        replaces.Sort();
        File.AppendAllText(Environment.GetEnvironmentVariable("ONERENDER_TIMING_OUT") ?? "timing-structural.txt", $"hover rows={rows}: flush+repaint median {times[times.Count / 2]:F2} ms; records after splice {splices[splices.Count / 2]:F2} ms; replace range {replaces[replaces.Count / 2]:F2} ms; patched {painter.PatchedPaints - patched0} of 18\n");
    }

    /// <summary>
    /// A window onto a long list: each step gives every row the text of the row after it. The picture is a fresh paint's, and where the rows are plain the damage
    /// says the old rows moved by one row, so the host draws only the row that is new.
    /// </summary>
    [Theory]
    [InlineData("plain", 1f, true)]
    [InlineData("plain", 2f, true)]
    [InlineData("scroller", 1f, true)]
    [InlineData("scroller", 2f, true)]
    [InlineData("ruled", 1f, false)]
    [InlineData("zebra", 2f, false)]
    public void ReboundRowsAreMovedNotRepainted(string kind, float dpr, bool expectMove)
    {
        string rowStyle = kind == "ruled" ? "border-bottom:1px solid #99a;" : string.Empty;
        string wrap = string.Empty;
        var html = new StringBuilder("<!DOCTYPE html><style>.rw{height:20px;line-height:20px;padding:0 8px;" + rowStyle + "}" + (kind == "zebra" ? ".rw:nth-child(odd){background:#eef}" : string.Empty)
            + "</style><body style=\"margin:0;font:14px/20px sans-serif\">" + (kind == "scroller" ? "<div style=\"height:300px;overflow:auto;width:320px\">" : string.Empty) + "<div id=v style=\"background:#fff;width:300px;" + wrap + "\">");
        const int rowCount = 12;
        for (int i = 0; i < rowCount; i++)
        {
            html.Append(CultureInfo.InvariantCulture, $"<div class=rw>item number {i}</div>");
        }

        html.Append(kind == "scroller" ? "</div></div>" : "</div>").Append("<div style=\"height:200px\"></div></body>");
        var fonts = FontProviders.CreateDefault();
        MutableDocument md = MutableDocument.Parse(html.ToString());
        var page = InteractivePage.Create(md, new HtmlPageOptions(fonts) { ViewportWidth = W, ViewportHeight = H, Scrollbars = OneRender.Layout.ScrollbarMode.Classic }, null);
        var painter = new Painter();
        var list = new RetainedDisplayList();
        var options = new PaintOptions(W, H) { Fonts = fonts, Scroll = page.Page.Scroll, DevicePixelRatio = dpr, Images = new ImageStore(_ => null) };
        page.Repaint(painter, list, in options);
        var ro = new RasterOptions { DevicePixelRatio = dpr };
        int pw = (int)(W * dpr), ph = (int)(H * dpr);
        RgbaImage surface = DisplayListRasterizer.Render(list.Current, pw, ph, ro);
        list.ClearDamage();
        var rows = new List<MutableNode>();
        for (MutableNode r = md.Root.QuerySelector("#v").FirstChild; !r.IsNull; r = r.NextSibling)
        {
            rows.Add(r);
        }

        var texts = new List<string>();
        for (int i = 0; i < rowCount; i++)
        {
            texts.Add($"item number {i}");
        }

        int moved = 0, steps = 12;
        double strip = 0, whole = 0;
        for (int step = 0; step < steps; step++)
        {
            texts.RemoveAt(0);
            texts.Add($"item number {rowCount + step}");
            for (int i = 0; i < rowCount; i++)
            {
                rows[i].SetTextContent(texts[i]);
            }

            page.Flush();
            page.Repaint(painter, list, in options);
            bool hasMove = list.Damage.MoveCount == 1;
            moved += hasMove ? 1 : 0;
            RectF bounds = list.Damage.Bounds;
            whole += bounds.Width * bounds.Height;
            strip += hasMove ? (bounds.Width * bounds.Height) - (list.Damage.GetMove(0).Destination.Width * list.Damage.GetMove(0).Destination.Height) : bounds.Width * bounds.Height;
            DisplayListRasterizer.RenderDamage(list.Current, surface, list.Damage, ro);
            list.ClearDamage();
            var fresh = new RetainedDisplayList();
            new Painter().Paint(page.Page.Fragments, fresh, options);
            Assert.True(DisplayListRasterizer.Render(fresh.Current, pw, ph, ro).Pixels.AsSpan().SequenceEqual(surface.Pixels), $"{kind} dpr {dpr} step {step} (moved {hasMove})");
        }

        if (expectMove)
        {
            Assert.True(moved >= steps - 2, $"{kind} dpr {dpr}: only {moved} of {steps} steps carried a move; patch '{painter.LastPatchDecline}' row moves {painter.RowMoves} decline {painter.LastRowMoveDecline} reshaped {painter.ReshapedPaints} refusal {list.Current.LastMoveRefusal} why {page.Page.Updater!.LayoutDelta.Why}@{page.Page.Updater.LayoutDelta.WhyAt} aligned {page.Page.Updater.LayoutDelta.Aligned} reshape {page.Page.Updater.LayoutDelta.ReshapeRoot}");
            Assert.True(strip * 4 < whole, $"{kind} dpr {dpr}: area to draw {strip} of {whole}");
        }
        else
        {
            Assert.Equal(0, moved);
        }
    }
}
