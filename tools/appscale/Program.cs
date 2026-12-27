using OneRender.Image;
using System.Diagnostics;
using System.Text;
using OneRender;
using OneRender.Interaction;
using OneRender.Painting;

// Usage: appscale click <lines> | idle <rows> | mem <rows> | para <paragraphs> | heap <rows> | heappara <paragraphs>
RecursiveAI.OneHtml.Mutation.MutableDocument? mdoc = null;
string mode = args.Length > 0 ? args[0] : "click";
int n = args.Length > 1 && int.TryParse(args[1], System.Globalization.CultureInfo.InvariantCulture, out int n0) ? n0 : 1000;

string Textarea(int lines)
{
    var sb = new StringBuilder("<!DOCTYPE html><html><body style='margin:0'><textarea id=ta style='width:780px;height:560px;font:13px monospace" + (Environment.GetEnvironmentVariable("WS") is { Length: > 0 } ws ? ";white-space:" + ws : "") + "'>");
    for (int i = 0; i < lines; i++)
    {
        sb.Append("Line ").Append(i).Append(": the quick brown fox jumps over the lazy dog\n");
    }

    return sb.Append("</textarea></body></html>").ToString();
}

string LongInput(int chars)
{
    var sb = new StringBuilder("<!DOCTYPE html><html><body style='margin:0'><input id=ta style='width:600px;font:13px monospace' value='");
    for (int i = 0; sb.Length < chars; i++)
    {
        sb.Append("word").Append(i).Append(' ');
    }

    return sb.Append("'></body></html>").ToString();
}

string Rows(int rows)
{
    var sb = new StringBuilder("<!DOCTYPE html><html><body style='margin:0'><input id=in style='width:300px'><div id=l style='height:560px;overflow:auto'>");
    for (int i = 0; i < rows; i++)
    {
        sb.Append("<div class=r style='display:flex;gap:6px;height:24px;padding:2px 4px;border-bottom:1px solid #ddd'><span style='flex:1'>Item number ").Append(i)
            .Append("</span><span>").Append(i % 97).Append("</span><button>Open</button></div>");
    }

    return sb.Append("</div></body></html>").ToString();
}

string Editable(int count)
{
    var sb = new StringBuilder("<!DOCTYPE html><html><body style='margin:0;width:780px'><div id=ed contenteditable style='height:560px;overflow:auto;font:14px sans-serif'>");
    for (int i = 0; i < count; i++)
    {
        sb.Append("<p>Paragraph ").Append(i).Append(" of the document, long enough that it might wrap in a column this narrow when it is typed into.</p>");
    }

    return sb.Append("</div></body></html>").ToString();
}

string Paras(int count)
{
    var sb = new StringBuilder("<!DOCTYPE html><html><body style='margin:0;width:800px'>");
    for (int i = 0; i < count; i++)
    {
        sb.Append("<p>Paragraph ").Append(i).Append(" of some text that runs a little longer than a line, so it wraps in a narrow column and shapes a few runs.</p>");
    }

    return sb.Append("</body></html>").ToString();
}

static long Rss() => Process.GetCurrentProcess().WorkingSet64 / (1024 * 1024);
static double Ms(Stopwatch s) => s.Elapsed.TotalMilliseconds;

InteractivePage Make(string html, out Painter painter, out RetainedDisplayList list, out PaintOptions po)
{
    var fonts = FontProviders.CreateDefault();
    var opts = new HtmlPageOptions(fonts) { ViewportWidth = 800, ViewportHeight = 600 };
    var io = Environment.GetEnvironmentVariable("AFTER") == "idle" ? new InteractionOptions { IdleTrimMs = 1000 } : null;
    InteractivePage p;
    if (Environment.GetEnvironmentVariable("MUTABLE") == "1" || mode == "typece")
    {
        mdoc = RecursiveAI.OneHtml.Mutation.MutableDocument.Parse(html);
        p = InteractivePage.Create(mdoc, opts, io);
    }
    else
    {
        p = InteractivePage.Create(html, opts, io);
    }

    painter = new Painter();
    list = new RetainedDisplayList();
    // IMAGES=1: an image source is attached, as a hosting app has; DPR scales the device-pixel ratio.
    var store = Environment.GetEnvironmentVariable("IMAGES") == "1" ? new ImageStore(_ => null) : null;
    double dpr = double.TryParse(Environment.GetEnvironmentVariable("DPR"), System.Globalization.CultureInfo.InvariantCulture, out double d) ? d : 1;
    po = new PaintOptions(800, 600) { Fonts = fonts, Scroll = p.Page.Scroll, Images = store, DevicePixelRatio = dpr };
    return p;
}

PointerInput Ptr(PointerAction a, double x, double y, double t) => new()
{
    Action = a, X = x, Y = y, Button = 0, Buttons = a == PointerAction.Up ? MouseButtons.None : MouseButtons.Primary, PointerId = 1, Time = t,
};

if (mode == "load")
{
    // load <page.html>... : what opening a real page costs. Per page: create, a script element appended (a loader at work), every image
    // arriving, and a class put on the body; median milliseconds and megabytes allocated of five runs after one warm-up, then a hash of
    // the fragment tree at the end, to compare between two builds.
    LoadPages.Run(args[1..]);
    return;
}

var sw = new Stopwatch();
// A host that answers every paragraph with one misspelled word, a batch at a time, as a background checker would.
var spellHost = new QueueSpeller();
bool spell = Environment.GetEnvironmentVariable("SPELL") == "1";
if (mode == "click")
{
    sw.Restart();
    InteractivePage p = Make(Textarea(n), out Painter painter, out RetainedDisplayList list, out PaintOptions po);
    Console.WriteLine($"create {Ms(sw):F0} ms");
    sw.Restart();
    p.Repaint(painter, list, in po);
    Console.WriteLine($"paint {Ms(sw):F0} ms");
    if (spell)
    {
        sw.Restart();
        p.SpellingHost = spellHost;
        Console.WriteLine($"set spelling host {Ms(sw):F0} ms");
    }

    var ta = p.Page.Document.Root.QuerySelectorAll("textarea")[0];
    if (Environment.GetEnvironmentVariable("FOCUS") == "1")
    {
        sw.Restart();
        p.Focus(ta);
        Console.WriteLine($"focus {Ms(sw):F0} ms");
        sw.Restart();
        p.Repaint(painter, list, in po);
        Console.WriteLine($"repaint after focus {Ms(sw):F0} ms");
    }

    double t = 100;
    for (int i = 0; i < 4; i++)
    {
        double y = 100;
        sw.Restart();
        p.HandlePointer(Ptr(PointerAction.Move, 200, y, t));
        double mv = Ms(sw);
        sw.Restart();
        p.HandlePointer(Ptr(PointerAction.Down, 200, y, t += (i % 2 == 0 ? 700 : 100)));
        double dn = Ms(sw);
        sw.Restart();
        p.HandlePointer(Ptr(PointerAction.Up, 200, y, t += 50));
        double up = Ms(sw);
        sw.Restart();
        double dr = spell ? spellHost.Drain(p) : 0;
        double drms = Ms(sw);
        sw.Restart();
        p.Repaint(painter, list, in po);
        double rp = Ms(sw);
        sw.Restart();
        p.ElementFromPoint(200, y);
        double efp = Ms(sw);
        sw.Restart();
        p.GetCursor(200, y);
        double cur = Ms(sw);
        sw.Restart();
        p.RemoveSelection();
        double rs = Ms(sw);
        sw.Restart();
        p.CaretPositionFromPoint(200, y, out _, out _);
        double cpp = Ms(sw);
        sw.Restart();
        p.TryGetCaretRect(out _);
        double cr = Ms(sw);
        sw.Restart();
        string v = p.GetValue(ta);
        double gv = Ms(sw);
        sw.Restart();
        p.ScrollIntoView(ta);
        double si = Ms(sw);
        sw.Restart();
        p.Layout.GetBoundingClientRect(ta);
        p.Layout.ScrollHeight(ta);
        double bb = Ms(sw);
        sw.Restart();
        string? tc = ta.TextContent;
        double tx = Ms(sw);
        Console.WriteLine($"   getValue {gv:F1} scrollIntoView {si:F1} bounds {bb:F1} textContent {tx:F1} ({tc?.Length})");
        sw.Restart();
        Console.WriteLine($"click {i}: move {mv:F1} down {dn:F1} up {up:F1} repaint {rp:F1} elementFromPoint {efp:F1} cursor {cur:F1} removeSel {rs:F1} caretFromPoint {cpp:F1} caretRect {cr:F1} ms; spell drain {drms:F0} ms for {dr} requests");
    }
}
else if (mode == "idle")
{
    sw.Restart();
    InteractivePage p = Make(Rows(n), out Painter painter, out RetainedDisplayList list, out PaintOptions po);
    Console.WriteLine($"create {Ms(sw):F0} ms rss {Rss()} MB");
    p.Repaint(painter, list, in po);
    p.HandlePointer(Ptr(PointerAction.Down, 50, 10, 10));
    p.HandlePointer(Ptr(PointerAction.Up, 50, 10, 60));
    p.Focus(p.Page.Document.Root.QuerySelectorAll("input")[0]);
    p.Repaint(painter, list, in po);
    double now = 1000;
    Console.WriteLine($"next blink {p.NextCaretBlinkTime(now):F0}");
    var cpu0 = Process.GetCurrentProcess().TotalProcessorTime;
    int frames = 40;
    double adv = 0, rep = 0, ras = 0;
    int items = 0;
    // RASTER=1 also draws what each blink damaged, the way a CPU-presenting host does.
    bool raster = Environment.GetEnvironmentVariable("RASTER") == "1";
    RgbaImage? surface = raster ? DisplayListRasterizer.Render(list.Current, 800, 600) : null;
    list.ClearDamage();
    for (int i = 0; i < frames; i++)
    {
        now += 600; // one phase change per step
        sw.Restart();
        InputOutcome o = p.Advance(now);
        o |= p.DispatchQueuedEvents();
        o |= p.Flush(); // what a hosting app runs around each step
        adv += Ms(sw);
        sw.Restart();
        items = p.Repaint(painter, list, in po);
        rep += Ms(sw);
        if (i == 0)
        {
            Console.WriteLine($"outcome {o} items {items} damage rects {list.Damage.Count}");
        }

        if (raster)
        {
            sw.Restart();
            RectF d = list.Damage.Bounds;
            DisplayListRasterizer.RenderRegion(list.Current, surface!, new RectI((int)d.X, (int)d.Y, (int)Math.Ceiling(d.Width) + 1, (int)Math.Ceiling(d.Height) + 1));
            ras += Ms(sw);
        }

        list.ClearDamage();
    }

    if (raster)
    {
        // For comparison: drawing the whole frame, as a host that does not use the damage region would for each blink.
        sw.Restart();
        for (int i = 0; i < 5; i++)
        {
            DisplayListRasterizer.Render(list.Current, 800, 600);
        }

        Console.WriteLine($"whole-frame raster {Ms(sw) / 5:F1} ms");
    }

    var cpu = Process.GetCurrentProcess().TotalProcessorTime - cpu0;
    Console.WriteLine($"per blink: advance {adv / frames:F2} ms repaint {rep / frames:F2} ms raster {ras / frames:F2} ms; cpu per second at 2 blinks/s = {cpu.TotalMilliseconds / frames * 2 / 10:F2}%");
}
else if (mode == "listedit")
{
    // A long list scrolled to the middle (SCROLL fraction): insert a row, remove a row, insert five rows next to the visible ones, each followed
    // by the repaint; then a wheel step inside the margin and one past it.
    Environment.SetEnvironmentVariable("MUTABLE", "1");
    InteractivePage p = Make(Rows(n), out Painter painter, out RetainedDisplayList list, out PaintOptions po);
    p.Repaint(painter, list, in po);
    var doc = mdoc!;
    var host = doc.Root.QuerySelectorAll("#l")[0];
    double frac = double.TryParse(Environment.GetEnvironmentVariable("SCROLL"), System.Globalization.CultureInfo.InvariantCulture, out double fr) ? fr : 0.5;
    p.HandleWheel(new WheelInput { X = 100, Y = 300, DeltaY = n * 24 * frac });
    p.Repaint(painter, list, in po);
    painter.PatchScroll(list);
    if (Environment.GetEnvironmentVariable("HIST") == "1")
    {
        var h = new SortedDictionary<string, int>();
        for (int i = 0; i < list.Current.Count; i++) { string key = list.Current[i].Kind.ToString(); h[key] = h.GetValueOrDefault(key) + 1; }
        Console.WriteLine(string.Join(", ", h.Select(kv => kv.Key + "=" + kv.Value)));
    }

    var row = host.FirstChild;
    for (int i = 0; i < (int)(n * frac) - 1; i++) row = row.NextSibling;
    for (int rep = 0; rep < 5; rep++)
    {
        sw.Restart();
        var nr = doc.CreateElement("div");
        nr.SetAttribute("class", "r");
        nr.SetAttribute("style", "display:flex;gap:6px;height:24px;padding:2px 4px;border-bottom:1px solid #ddd");
        nr.AppendChild(doc.CreateTextNode("new row " + rep));
        host.InsertBefore(nr, row);
        p.Flush();
        double a = Ms(sw);
        int items = p.Repaint(painter, list, in po);
        Console.WriteLine($"insert row: flush {a:F1} ms, total {Ms(sw):F1} ms, items {items}");
        list.ClearDamage();
        sw.Restart();
        var next = row.NextSibling;
        host.RemoveChild(row);
        row = next;
        p.Flush();
        items = p.Repaint(painter, list, in po);
        Console.WriteLine($"remove row: total {Ms(sw):F1} ms, items {items}");
        list.ClearDamage();
        sw.Restart();
        for (int j = 0; j < 5; j++)
        {
            var pr = doc.CreateElement("div");
            pr.SetAttribute("style", "height:24px");
            pr.AppendChild(doc.CreateTextNode("pasted " + j));
            host.InsertBefore(pr, row);
        }

        p.Flush();
        items = p.Repaint(painter, list, in po);
        Console.WriteLine($"insert 5 rows: total {Ms(sw):F1} ms, items {items}");
        list.ClearDamage();
    }

    foreach (double dy in new[] { 50.0, 300.0, 5000.0, -9000.0 })
    {
        sw.Restart();
        p.HandleWheel(new WheelInput { X = 100, Y = 300, DeltaY = dy });
        int c = painter.PatchScroll(list);
        Console.WriteLine($"wheel {dy}: PatchScroll {c} in {Ms(sw):F1} ms, items {list.Current.Count}");
        list.ClearDamage();
    }
}
else if (mode == "caret")
{
    InteractivePage p = Make(Textarea(n), out Painter painter, out RetainedDisplayList list, out PaintOptions po);
    var ta = p.Page.Document.Root.QuerySelectorAll("textarea")[0];
    p.Focus(ta);
    p.SetSelection(ta, 100, 100);
    p.Repaint(painter, list, in po);
    int[] at = [150, 3000, 90000, 20, 500, 1_000_000];
    foreach (int off in at.Where(o => o < n * 55))
    {
        sw.Restart();
        p.SetSelection(ta, off, off);
        double a = Ms(sw);
        sw.Restart();
        p.Repaint(painter, list, in po);
        double b = Ms(sw);
        Console.WriteLine($"caret to {off}: SetSelection {a:F1} ms, Repaint {b:F1} ms, items {list.Current.Count}, damage rects {list.Damage.Count}");
        list.ClearDamage();
    }

    foreach (int len in new[] { 60, 600, 6000 })
    {
        sw.Restart();
        p.SetSelection(ta, 1000, 1000 + len);
        double a = Ms(sw);
        sw.Restart();
        p.Repaint(painter, list, in po);
        Console.WriteLine($"select {len} chars: SetSelection {a:F1} ms, Repaint {Ms(sw):F1} ms, damage rects {list.Damage.Count}");
        list.ClearDamage();
    }
}
else if (mode == "start")
{
    // Create and first paint of the rows page, repeated: the cost of starting an app with a long list.
    for (int i = 0; i < 4; i++)
    {
        sw.Restart();
        InteractivePage p = Make(Rows(n), out Painter painter, out RetainedDisplayList list, out PaintOptions po);
        double create = Ms(sw);
        sw.Restart();
        p.Repaint(painter, list, in po);
        Console.WriteLine($"start {i}: create {create:F0} ms, first paint {Ms(sw):F0} ms");
    }
}
else if (mode == "pixels")
{
    // pixels <manifest-out> <page.html>... : each page painted in a fresh list and rasterized, one line per page with the SHA-256 of its PNG and of the page painted
    // again through the retained list after a no-op repaint. Run on two builds and compare the manifests to see that no pixel moved.
    var lines = new List<string>();
    var fontsP = FontProviders.CreateDefault();
    foreach (string file in args.Skip(2))
    {
        string html = file switch { "gen:textarea" => Textarea(300), "gen:paras" => Paras(60), "gen:rows" => Rows(60), "gen:editable" => Editable(40), _ => File.ReadAllText(file) };
        try
        {
            var opts = new HtmlPageOptions(fontsP) { ViewportWidth = 800, ViewportHeight = 600 };
            InteractivePage pg = InteractivePage.Create(html, opts);
            var pt = new Painter();
            var rl = new RetainedDisplayList();
            var o = new PaintOptions(800, 600) { Fonts = fontsP, Scroll = pg.Page.Scroll };
            pg.Repaint(pt, rl, in o);
            string a = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(DisplayListRasterizer.Render(rl.Current, 800, 600).ToPng()));
            pg.Repaint(pt, rl, in o);
            string b = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(DisplayListRasterizer.Render(rl.Current, 800, 600).ToPng()));
            lines.Add($"{Path.GetFileName(file)} {a[..16]} {(a == b ? "same" : "RETAINED-DIFFERS")}");
        }
        catch (Exception e)
        {
            lines.Add($"{Path.GetFileName(file)} error {e.GetType().Name}");
        }
    }

    File.WriteAllLines(args[1], lines);
    Console.WriteLine($"{lines.Count} pages, {lines.Count(l => l.EndsWith("RETAINED-DIFFERS"))} retained differences, {lines.Count(l => l.Contains(" error "))} errors");
}
else if (mode == "paint")
{
    // Full repaint into an empty list, repeated: the per-glyph cost of painting.
    InteractivePage p = Make(Environment.GetEnvironmentVariable("PAGE") == "paras" ? Paras(n) : Textarea(n), out Painter painter, out RetainedDisplayList list, out PaintOptions po);
    p.Repaint(painter, list, in po);
    for (int i = 0; i < 12; i++)
    {
        var fresh = new RetainedDisplayList();
        sw.Restart();
        int items = p.Repaint(painter, fresh, in po);
        double ms = Ms(sw);
        Console.WriteLine($"paint {i}: {ms:F1} ms, items {items}");
    }
}
else if (mode == "first")
{
    // Create and first paint of a page of n paragraphs, repeated: the first frame of a long document.
    for (int i = 0; i < 4; i++)
    {
        sw.Restart();
        InteractivePage p = Make(Paras(n), out Painter painter, out RetainedDisplayList list, out PaintOptions po);
        double create = Ms(sw);
        sw.Restart();
        p.Repaint(painter, list, in po);
        Console.WriteLine($"first {i}: create {create:F0} ms, first paint {Ms(sw):F0} ms");
    }
}
else if (mode is "type" or "typein" or "typece")
{
    // Typing in the middle of a long textarea (type N lines) or contenteditable (typece N paragraphs): the cost of one character and of the paint after it.
    string html = mode == "type" ? Textarea(n) : mode == "typein" ? LongInput(n) : Editable(n);
    InteractivePage p = Make(html, out Painter painter, out RetainedDisplayList list, out PaintOptions po);
    p.Repaint(painter, list, in po);
    var host = p.Page.Document.Root.QuerySelectorAll(mode == "type" ? "textarea" : mode == "typein" ? "input" : "div")[0];
    if (mode is "type" or "typein")
    {
        p.Focus(host);
        int at = (int)(p.GetValue(host).Length * (double.TryParse(Environment.GetEnvironmentVariable("POS"), System.Globalization.CultureInfo.InvariantCulture, out double pos) ? pos : 0)) + 100;
        p.SetSelection(host, at, at);
    }
    else
    {
        p.HandlePointer(Ptr(PointerAction.Down, 30, 20, 10));
        p.HandlePointer(Ptr(PointerAction.Up, 30, 20, 20));
    }

    p.Advance(30);
    p.Repaint(painter, list, in po);
    double t = 100;
    int types = int.TryParse(Environment.GetEnvironmentVariable("TYPES"), out int ty) ? ty : 6;
    for (int i = 0; i < types; i++)
    {
        sw.Restart();
        string kind = Environment.GetEnvironmentVariable("KIND") ?? "insert";
        if (kind == "insert") p.InsertText("x", t += 30);
        else if (kind == "delete") { p.HandleKey(new KeyInput { Down = true, Key = "Backspace", Code = "Backspace" }); p.HandleKey(new KeyInput { Down = false, Key = "Backspace", Code = "Backspace" }); t += 30; }
        else if (kind == "enter") { p.HandleKey(new KeyInput { Down = true, Key = "Enter", Code = "Enter" }); p.HandleKey(new KeyInput { Down = false, Key = "Enter", Code = "Enter" }); t += 30; }
        else p.InsertText("pasted line of text\n", t += 30);
        double ins = Ms(sw);
        sw.Restart();
        int items = p.Repaint(painter, list, in po);
        if (mode is "type" or "typein") Console.WriteLine($"   value length {p.GetValue(host).Length}");
        if (mode == "typece") Console.WriteLine($"   rebuilds {p.MutationRebuildCount} flushes {p.MutationFlushCount} reason {p.LastMutationRebuildReason}");
        RectF db = list.Damage.Bounds;
        Console.WriteLine($"type {i}: insert {ins:F1} ms, repaint {Ms(sw):F1} ms, items {items}, damage rects {list.Damage.Count}, damage {db.Width:F0}x{db.Height:F0}");
        list.ClearDamage();
    }

    // The caret blinking while nothing else changes: the page should rewrite its caret item and damage only that.
    int blinks = int.TryParse(Environment.GetEnvironmentVariable("BLINKS"), out int bl) ? bl : 4;
    for (int i = 0; i < blinks; i++)
    {
        t += 600;
        p.Advance(t);
        sw.Restart();
        int items = p.Repaint(painter, list, in po);
        RectF b = list.Damage.Bounds;
        Console.WriteLine($"blink {i}: repaint {Ms(sw):F1} ms, items {items}, damage rects {list.Damage.Count}, damage {b.Width:F0}x{b.Height:F0}");
        list.ClearDamage();
    }

    for (int i = 0; i < 3; i++)
    {
        sw.Restart();
        p.HandleKey(new KeyInput { Down = true, Key = "Enter", Code = "Enter" });
        p.HandleKey(new KeyInput { Down = false, Key = "Enter", Code = "Enter" });
        double ins = Ms(sw);
        sw.Restart();
        int items = p.Repaint(painter, list, in po);
        Console.WriteLine($"enter {i}: key {ins:F1} ms, repaint {Ms(sw):F1} ms, items {items}, damage rects {list.Damage.Count}");
        list.ClearDamage();
    }
}
else if (mode is "heap" or "heappara")
{
    InteractivePage p = Make(mode == "heap" ? Rows(n) : Paras(n), out Painter painter, out RetainedDisplayList list, out PaintOptions po);
    p.Repaint(painter, list, in po);
    if (Environment.GetEnvironmentVariable("AFTER") is "relayout" or "trim" or "idle")
    {
        // One change that lays the page out again, as a window resize does, then a paint.
        sw.Restart();
        p.Resize(799, 600);
        p.Repaint(painter, list, in po);
        p.Resize(800, 600);
        p.Repaint(painter, list, in po);
        Console.WriteLine($"two relayouts and repaints {Ms(sw):F0} ms");
        if (Environment.GetEnvironmentVariable("AFTER") == "idle")
        {
            // The host's frames after the last change: the page notes it, waits IdleTrimMs, and frees what only quickens the next update.
            p.Advance(100);
            p.Advance(2000);
        }

        if (Environment.GetEnvironmentVariable("AFTER") == "trim")
        {
            p.TrimMemory();
            list.TrimMemory();
            sw.Restart();
            p.Resize(799, 600);
            p.Repaint(painter, list, in po);
            Console.WriteLine($"first relayout and repaint after trim {Ms(sw):F0} ms");
            p.TrimMemory();
            list.TrimMemory();
        }
    }

    GC.Collect();
    HtmlPage page = p.Page;
    long Reach(object o) { var x = new Heap(); x.Walk(o, "root"); return x.Total; }
    long doc = Reach(page.Document), styled = Reach(page.Styled), boxes = Reach(page.Boxes), frags = Reach(page.Fragments), dl = Reach(list), pa = Reach(painter);
    var h = new Heap();
    h.Walk(page.Fragments, "Fragments");
    h.Walk(list, "DisplayList");
    h.Walk(painter, "Painter");
    h.Walk(p, "Interactive");
    long rest = h.Total;
    double units = n;
    Console.WriteLine($"per unit ({n}), bytes reachable from each (they overlap): document {doc / units:F0}, styled {styled / units:F0}, boxes {boxes / units:F0}, fragments {frags / units:F0}, display list {dl / units:F0}, painter {pa / units:F0}; whole page and painter {rest / units:F0}; total {h.Total / units:F0} B ({h.Total / 1048576} MB)");
    foreach (var kv in h.ByKey.Where(k => k.Key.StartsWith("owner ", StringComparison.Ordinal)).OrderByDescending(k => k.Value.Bytes).Take(14))
    {
        Console.WriteLine($"  {kv.Value.Bytes / units,8:F0} B/unit {kv.Value.Count,9} objs  {kv.Key}");
    }

    foreach (var kv in h.ByKey.Where(k => k.Key.StartsWith("type ", StringComparison.Ordinal)).OrderByDescending(k => k.Value.Bytes).Take(14))
    {
        Console.WriteLine($"  {kv.Value.Bytes / units,8:F0} B/unit {kv.Value.Count,9} objs  {kv.Key}");
    }

    foreach (var kv in h.ByKey.Where(k => !k.Key.StartsWith("type ", StringComparison.Ordinal) && !k.Key.StartsWith("owner ", StringComparison.Ordinal)).OrderByDescending(k => k.Value.Bytes).Take(60))
    {
        Console.WriteLine($"  {kv.Value.Bytes / units,8:F0} B/unit {kv.Value.Count,9} objs {h.Elems.GetValueOrDefault(kv.Key) / units,7:F1} elems/unit  {kv.Key}");
    }
}
else if (mode == "mem" || mode == "para")
{
    if (Environment.GetEnvironmentVariable("WARM") == "1")
    {
        // A small page of the same kind first, so the time below is the work and not the JIT (an app host is ahead-of-time compiled).
        var w = Make(mode == "mem" ? Rows(300) : Paras(300), out Painter wp, out RetainedDisplayList wl, out PaintOptions wo);
        w.Repaint(wp, wl, in wo);
        GC.KeepAlive(w);
    }

    long r0 = Rss();
    GC.Collect();
    long g0 = GC.GetTotalMemory(true);
    sw.Restart();
    InteractivePage p = Make(mode == "mem" ? Rows(n) : Paras(n), out Painter painter, out RetainedDisplayList list, out PaintOptions po);
    Console.WriteLine($"create {Ms(sw):F0} ms");
    sw.Restart();
    p.Repaint(painter, list, in po);
    Console.WriteLine($"paint {Ms(sw):F0} ms items {list.Current.Count}");
    GC.Collect();
    long g1 = GC.GetTotalMemory(true);
    Console.WriteLine($"managed {(g1 - g0) / 1048576} MB ({(g1 - g0) / (double)n:F0} B per unit), rss {Rss()} MB (was {r0})");
    GC.KeepAlive(p);
}

sealed class QueueSpeller : ISpellingHost
{
    private readonly List<SpellCheckRequest> _queue = [];

    public bool RequestCheck(SpellCheckRequest request)
    {
        _queue.Add(request);
        return true;
    }

    public int Drain(InteractivePage page)
    {
        int n = 0;
        while (_queue.Count > 0)
        {
            SpellCheckRequest[] batch = [.. _queue];
            _queue.Clear();
            foreach (SpellCheckRequest r in batch)
            {
                int at = r.Text.IndexOf("fox", StringComparison.Ordinal);
                page.CompleteSpellCheck(r, at < 0 ? [] : [new SpellRange(at, 3)]);
                n++;
            }
        }

        return n;
    }
}
