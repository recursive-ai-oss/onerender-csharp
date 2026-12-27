using OneRender.Forms;
using OneRender.Image;

// Usage: OneRender.Shot <out-dir> <WxH> <page.html>...   writes <out-dir>/<page>.png for each page, with the bundled fonts (classic scrollbars when ONERENDER_SHOT_BARS=1).
//        OneRender.Shot hyph <lang>:<word>...             prints the letters before each place the built-in hyphenator allows a hyphen.
//        ONERENDER_SHOT_FOCUS=<id> focuses that element first and writes <page>-<id>.png; ONERENDER_SHOT_THEME=android or ios picks the phone theme.
//        ONERENDER_SHOT_DPR=2.625 sets the device pixel ratio (Width and Height stay in CSS px); ONERENDER_SHOT_DARK=1 asks for the dark scheme.
//        OneRender.Shot find <out.png> <WxH> <query> <page.html>   searches the page like a find bar and writes the highlighted page.
if (args.Length == 5 && args[0] == "find")
{
    string[] fwh = args[2].Split('x');
    int fw = int.Parse(fwh[0], System.Globalization.CultureInfo.InvariantCulture), fh = int.Parse(fwh[1], System.Globalization.CultureInfo.InvariantCulture);
    var page = OneRender.Interaction.InteractivePage.Create(File.ReadAllText(args[4]),
        new OneRender.HtmlPageOptions(OneRender.Image.FontProviders.CreateDefault()) { ViewportWidth = fw, ViewportHeight = fh });
    Console.WriteLine(page.FindText(args[3]) + " matches");
    var list = new OneRender.Painting.RetainedDisplayList();
    page.Repaint(new OneRender.Painting.Painter(), list, new OneRender.Painting.PaintOptions(fw, fh) { Fonts = OneRender.Image.FontProviders.CreateDefault() });
    File.WriteAllBytes(args[1], OneRender.Image.DisplayListRasterizer.Render(list.Current, fw, fh).ToPng());
    return 0;
}

//        OneRender.Shot anim <out-prefix> <WxH> <ms,ms,...> <page.html>   plays the page's animated images to each time (resources from the page's folder) and writes <out-prefix>-<ms>.png.
//        OneRender.Shot idle <seconds> <WxH> <page.html>   runs the page the way a host loop would (advance and draw only while it asks) and prints the CPU time spent.
if (args.Length == 5 && args[0] == "anim" || args.Length == 4 && args[0] == "idle")
{
    bool idle = args[0] == "idle";
    string[] pwh = args[idle ? 2 : 2].Split('x');
    int pw = int.Parse(pwh[0], System.Globalization.CultureInfo.InvariantCulture), ph = int.Parse(pwh[1], System.Globalization.CultureInfo.InvariantCulture);
    string pageFile = args[idle ? 3 : 4];
    string folder = Path.GetDirectoryName(Path.GetFullPath(pageFile))!;
    var store = new OneRender.Image.ImageStore(a => File.Exists(Path.Combine(folder, a)) ? File.ReadAllBytes(Path.Combine(folder, a)) : null);
    var live = OneRender.Interaction.InteractivePage.Create(File.ReadAllText(pageFile),
        new OneRender.HtmlPageOptions(OneRender.Image.FontProviders.CreateDefault()) { ViewportWidth = pw, ViewportHeight = ph, Images = store, Replaced = store, Scrollbars = OneRender.Layout.ScrollbarMode.Hidden });
    var painter = new OneRender.Painting.Painter();
    var retained = new OneRender.Painting.RetainedDisplayList();
    var paint = new OneRender.Painting.PaintOptions(pw, ph) { Scroll = live.Page.Scroll, Images = store, Fonts = OneRender.Image.FontProviders.CreateDefault() };
    live.Repaint(painter, retained, in paint);
    if (!idle)
    {
        foreach (string t in args[3].Split(','))
        {
            double ms = double.Parse(t, System.Globalization.CultureInfo.InvariantCulture);
            if ((live.Advance(ms) & OneRender.Interaction.InputOutcome.Animated) != 0)
            {
                live.Repaint(painter, retained, in paint);
            }

            string file = args[1] + "-" + ((int)ms).ToString("0000", System.Globalization.CultureInfo.InvariantCulture) + ".png";
            File.WriteAllBytes(file, OneRender.Image.DisplayListRasterizer.Render(retained.Current, pw, ph, new OneRender.Image.RasterOptions { Images = store }).ToPng());
            Console.WriteLine(file);
        }

        return 0;
    }

    int seconds = int.Parse(args[1], System.Globalization.CultureInfo.InvariantCulture);
    var clock = System.Diagnostics.Stopwatch.StartNew();
    var cpu = System.Diagnostics.Process.GetCurrentProcess();
    TimeSpan cpuBefore = cpu.TotalProcessorTime;
    int ticks = 0, drawn = 0, asleep = 0;
    double lastFrameAt = 0;
    while (clock.Elapsed.TotalSeconds < seconds)
    {
        if (live.IsAnimating)
        {
            ticks++;
            if ((live.Advance(clock.Elapsed.TotalMilliseconds) & OneRender.Interaction.InputOutcome.Animated) != 0)
            {
                live.Repaint(painter, retained, in paint);
                drawn++;
                lastFrameAt = clock.Elapsed.TotalSeconds;
            }

            Thread.Sleep(16);
        }
        else
        {
            asleep++;
            Thread.Sleep(100); // a host with nothing to animate waits for input
        }
    }

    cpu.Refresh();
    Console.WriteLine($"{seconds} s: cpu {(cpu.TotalProcessorTime - cpuBefore).TotalMilliseconds:0} ms, advances {ticks}, repaints {drawn}, idle waits {asleep}, last frame change at {lastFrameAt:0.00} s, animating at end: {live.IsAnimating}");
    return 0;
}

if (args.Length > 1 && args[0] == "hyph")
{
    for (int i = 1; i < args.Length; i++)
    {
        string[] lw = args[i].Split(':');
        Span<bool> found = new bool[lw[1].Length];
        bool known = OneRender.Text.PatternHyphenator.BuiltIn.TryHyphenate(lw[0], lw[1], found);
        var points = new List<int>();
        for (int j = 1; j < lw[1].Length; j++)
        {
            if (found[j])
            {
                points.Add(j);
            }
        }

        Console.WriteLine($"{lw[0]} {lw[1]} {lw[1].Length} {(known ? string.Join(',', points) : "no patterns")}");
    }

    return 0;
}

//        OneRender.Shot boxes <WxH> <page.html>    prints the box of every element with a data-n attribute as JSON (x, y, w, h in css px), laid out with the iOS theme at
//        the device pixel ratio of ONERENDER_SHOT_DPR (default 3) and the rounded line metrics Safari on iOS uses, to set beside what Safari reports for the same page.
if (args.Length == 3 && args[0] == "boxes")
{
    string[] bwh = args[1].Split('x');
    var bfonts = OneRender.Image.FontProviders.CreateDefault();
    bfonts.Catalog.RoundLineMetricsUp = true;
    float bdpr = float.TryParse(Environment.GetEnvironmentVariable("ONERENDER_SHOT_DPR"), System.Globalization.CultureInfo.InvariantCulture, out float b0) ? b0 : 3f;
    string bsource = File.ReadAllText(args[2]);
    var bp = OneRender.Interaction.InteractivePage.Create(bsource,
        new OneRender.HtmlPageOptions(bfonts) { ViewportWidth = int.Parse(bwh[0], System.Globalization.CultureInfo.InvariantCulture), ViewportHeight = int.Parse(bwh[1], System.Globalization.CultureInfo.InvariantCulture),
            DevicePixelRatio = bdpr, FormTheme = OneRender.Forms.FormTheme.Ios, Scrollbars = OneRender.Layout.ScrollbarMode.Hidden, PrefersDarkColorScheme = Environment.GetEnvironmentVariable("ONERENDER_SHOT_DARK") == "1" });
    var items = new List<string>();
    void Walk(RecursiveAI.OneHtml.Node n)
    {
        for (RecursiveAI.OneHtml.Node c = n.FirstChild; !c.IsNull; c = c.NextSibling)
        {
            if (c.GetAttribute("data-n") is { Length: > 0 } name)
            {
                OneRender.Layout.Rect r = bp.Layout.GetBoundingClientRect(c);
                items.Add(System.FormattableString.Invariant($"\"{name}\":{{\"x\":{r.X:0.##},\"y\":{r.Y:0.##},\"w\":{r.Width:0.##},\"h\":{r.Height:0.##}}}"));
            }

            Walk(c);
        }
    }

    Walk(bp.Page.Document.DocumentElement);
    Console.WriteLine("{\"items\":{" + string.Join(",", items) + "}}");
    return 0;
}

//        OneRender.Shot metrics <WxH> <page.html>   prints the scroll metrics of the root and of every element with an id, as JSON like the browser's, with scrollbars hidden.
if (args.Length == 3 && args[0] == "metrics")
{
    string[] mwh = args[1].Split('x');
    int mw = int.Parse(mwh[0], System.Globalization.CultureInfo.InvariantCulture), mh = int.Parse(mwh[1], System.Globalization.CultureInfo.InvariantCulture);
    var mp = OneRender.Interaction.InteractivePage.Create(File.ReadAllText(args[2]),
        new OneRender.HtmlPageOptions(OneRender.Image.FontProviders.CreateDefault()) { ViewportWidth = mw, ViewportHeight = mh, Scrollbars = OneRender.Layout.ScrollbarMode.Hidden });
    var mq = mp.Layout;
    var parts = new List<string>();
    void Add(string name, RecursiveAI.OneHtml.Node e)
    {
        string m1 = System.FormattableString.Invariant($"\"sw\":{mq.ScrollWidth(e)},\"cw\":{mq.ClientWidth(e)},\"sh\":{mq.ScrollHeight(e)},\"ch\":{mq.ClientHeight(e)},\"sl\":{Math.Round(mq.ScrollLeft(e))},\"st\":{Math.Round(mq.ScrollTop(e))}");
        // The reachable range: scroll as far as possible each way and read where the position stopped.
        mp.ScrollTo(e, new OneRender.Interaction.ScrollToOptions { Left = -99999, Top = -99999 });
        double minL = Math.Round(mq.ScrollLeft(e)), minT = Math.Round(mq.ScrollTop(e));
        mp.ScrollTo(e, new OneRender.Interaction.ScrollToOptions { Left = 99999, Top = 99999 });
        double maxL = Math.Round(mq.ScrollLeft(e)), maxT = Math.Round(mq.ScrollTop(e));
        mp.ScrollTo(e, new OneRender.Interaction.ScrollToOptions { Left = 0, Top = 0 });
        parts.Add(System.FormattableString.Invariant($"\"{name}\":{{{m1},\"minL\":{minL},\"maxL\":{maxL},\"minT\":{minT},\"maxT\":{maxT}}}"));
    }

    Add("html", mp.Page.Document.DocumentElement);
    string source = File.ReadAllText(args[2]);
    foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(source, "\\bid=[\"']?([A-Za-z0-9_-]+)"))
    {
        Add(m.Groups[1].Value, mp.Page.Document.GetElementById(m.Groups[1].Value));
    }

    Console.WriteLine("{" + string.Join(",", parts) + "}");
    return 0;
}

if (args.Length < 3)
{
    Console.Error.WriteLine("usage: OneRender.Shot <out-dir> <WxH> <page.html>...");
    return 2;
}

string[] wh = args[1].Split('x');
int w = int.Parse(wh[0], System.Globalization.CultureInfo.InvariantCulture), h = int.Parse(wh[1], System.Globalization.CultureInfo.InvariantCulture);
Directory.CreateDirectory(args[0]);
for (int i = 2; i < args.Length; i++)
{
    string? focusId = Environment.GetEnvironmentVariable("ONERENDER_SHOT_FOCUS");
    string? themeName = Environment.GetEnvironmentVariable("ONERENDER_SHOT_THEME");
    string source = File.ReadAllText(args[i]);
    if (focusId is { Length: > 0 } || themeName is { Length: > 0 } || source.Contains("data-indeterminate", StringComparison.Ordinal))
    {
        // A live page, as a host shows it: the form theme (android or ios), an element focused by a script (ONERENDER_SHOT_FOCUS=<id>, written
        // as <page>-<id>.png) and checkboxes marked data-indeterminate set indeterminate, which only a script can do in a browser.
        FormTheme theme = themeName switch { "android" => FormTheme.Android, "ios" => FormTheme.Ios, _ => FormTheme.Desktop };
        float fd = float.TryParse(Environment.GetEnvironmentVariable("ONERENDER_SHOT_DPR"), System.Globalization.CultureInfo.InvariantCulture, out float f0) ? f0 : 1f;
        var liveFonts = OneRender.Image.FontProviders.CreateDefault();
        // Safari on iOS rounds a font's ascent, descent and line gap up, which sets the height of every line of text.
        liveFonts.Catalog.RoundLineMetricsUp = theme == FormTheme.Ios;
        var live = OneRender.Interaction.InteractivePage.Create(source,
            new OneRender.HtmlPageOptions(liveFonts) { ViewportWidth = w, ViewportHeight = h, DevicePixelRatio = fd, FormTheme = theme, Scrollbars = OneRender.Layout.ScrollbarMode.Hidden, PrefersDarkColorScheme = Environment.GetEnvironmentVariable("ONERENDER_SHOT_DARK") == "1" });
        foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(source, "id=[\"']?([A-Za-z0-9_-]+)[\"']?[^>]*data-indeterminate"))
        {
            live.SetIndeterminate(live.Page.Document.GetElementById(m.Groups[1].Value), true);
        }

        if (focusId is { Length: > 0 })
        {
            live.Focus(live.Page.Document.GetElementById(focusId), OneRender.Interaction.FocusReason.Script);
        }

        var liveList = new OneRender.Painting.RetainedDisplayList();
        live.Repaint(new OneRender.Painting.Painter(), liveList, new OneRender.Painting.PaintOptions(w, h) { Fonts = liveFonts, DevicePixelRatio = fd });
        string livePng = Path.Combine(args[0], Path.GetFileNameWithoutExtension(args[i]) + (focusId is { Length: > 0 } ? "-" + focusId : string.Empty) + ".png");
        File.WriteAllBytes(livePng, OneRender.Image.DisplayListRasterizer.Render(liveList.Current, (int)Math.Ceiling(w * fd), (int)Math.Ceiling(h * fd), new OneRender.Image.RasterOptions { DevicePixelRatio = fd }).ToPng());
        Console.WriteLine(livePng);
        continue;
    }

    float dpr = float.TryParse(Environment.GetEnvironmentVariable("ONERENDER_SHOT_DPR"), System.Globalization.CultureInfo.InvariantCulture, out float d) ? d : 1f;
    RgbaImage img = HtmlRender.ToImage(source, new HtmlRenderOptions { Width = w, Height = h, DevicePixelRatio = dpr, PrefersDarkColorScheme = Environment.GetEnvironmentVariable("ONERENDER_SHOT_DARK") == "1", FormTheme = Environment.GetEnvironmentVariable("ONERENDER_SHOT_THEME") == "android" ? OneRender.Forms.FormTheme.Android : OneRender.Forms.FormTheme.Desktop, Scrollbars = Environment.GetEnvironmentVariable("ONERENDER_SHOT_BARS") == "1" ? OneRender.Layout.ScrollbarMode.Classic : OneRender.Layout.ScrollbarMode.Hidden });
    string png = Path.Combine(args[0], Path.GetFileNameWithoutExtension(args[i]) + ".png");
    File.WriteAllBytes(png, img.ToPng());
    Console.WriteLine(png);
}

return 0;
