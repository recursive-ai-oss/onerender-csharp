using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;
using OneRender.Image;
using OneRender.Layout;
using OneRender.Paged;
using OneRender.Painting;
using OneRender.WptRunner.Chrome;

namespace OneRender.WptRunner;

/// <summary>Renders through the engine, by way of the image seam in <c>OneRender.Image</c>.</summary>
internal sealed class EngineRenderer : IPagedReftestRenderer
{
    // WPT print reftests: 12.7 cm by 7.62 cm pages with 12.7 mm margins, which is 480 by 288 CSS px with 48 px margins.
    private static readonly PageGeometry PrintPage = new(480, 288, 48, 48, 48, 48);
    private const string Origin = "https://document.invalid";

    private readonly ReftestStore _store;
    private readonly ScrollbarMode _scrollbars;

    public EngineRenderer(ReftestStore store, ScrollbarMode scrollbars)
    {
        _store = store;
        _scrollbars = scrollbars;

        // A WPT machine has CJK fonts installed; Chrome sees the same files through the fontconfig file (wpt-fontconfig.sh).
        OneRender.Fonts.Cjk.CjkFonts.Register();

        // Mongolian text in vertical-writing tests needs a Mongolian face too; a test machine with only the default fonts draws nothing for either side.
        OneRender.Fonts.Noto.NotoMongolianFonts.Register();
    }

    public RgbaImage Render(string wptPath)
    {
        string source = ReadSource(wptPath);
        if (XhtmlSource.IsXhtml(wptPath))
        {
            source = XhtmlSource.ToHtml(source);
        }

        // What HtmlRenderSeam does, but parsing here so the document carries what the server would send: the content type from the file
        // extension and the Content-Language from the test's .headers file (WPT serves those).
        string baseUrl = Origin + "/" + wptPath;
        string? documentCharset = MetaCharset(source);
        Func<string, byte[]?> resources = url => Load(url.StartsWith(Origin, StringComparison.Ordinal) ? url[Origin.Length..] : url);
        var images = new ImageStore(resources, baseUrl);
        var parse = new RecursiveAI.OneHtml.ParseOptions
        {
            ContentType = XhtmlSource.IsXhtml(wptPath) ? "application/xhtml+xml" : null,
            ContentLanguage = HeaderValue(wptPath, "Content-Language"),
        };
        var pageOptions = new HtmlPageOptions(WptSystemFonts.ForCurrentThread(_store.Root, source.Contains("AHEM_cursive", StringComparison.Ordinal) || source.Contains("AHEM_fantasy", StringComparison.Ordinal)))
        {
            Images = images,
            Replaced = images,
            ViewportWidth = 800,
            ViewportHeight = 600,
            BaseUrl = baseUrl,
            StylesheetBytes = resources,
            // CSS Syntax 3 section 3.2: the transport label, else the sheet's own BOM or @charset, else the referring document's encoding.
            StylesheetEncodingLabel = u => SheetCharset(u) ?? (HasOwnEncoding(Load(u)) ? null : LinkCharset(source, u) ?? documentCharset),
            AnimationTime = 0,
            Scrollbars = _scrollbars,
        };
        HtmlPage page;
        if (parse.ContentType is null && parse.ContentLanguage is null && source.Contains("scroll-snap-type", StringComparison.Ordinal))
        {
            // A browser snaps scroll containers after the first layout (CSS Scroll Snap 1 section 4.1.2); only the interactive page does that,
            // so pages that use snapping are made through it. Its first layout leaves the snapped offsets in the page's scroll state.
            page = OneRender.Interaction.InteractivePage.Create(source, pageOptions).Page;
        }
        else
        {
            page = HtmlPage.Create(RecursiveAI.OneHtml.Document.Parse(source, parse), pageOptions);
        }

        if (Environment.GetEnvironmentVariable("ONERENDER_DUMP_TREE") is { Length: > 0 } dumpPath)
        {
            var sb = new System.Text.StringBuilder();
            void Walk(OneRender.Layout.Fragment n, int depth)
            {
                for (OneRender.Layout.Fragment c = n.FirstChild; !c.IsNull; c = c.NextSibling)
                {
                    var r = c.BorderBox;
                    sb.Append(' ', depth * 2).Append(c.Kind).Append(" box=").Append(c.Kind == OneRender.Layout.FragmentKind.Box ? c.Box.Index : -1).Append(' ').Append(r.X).Append(',').Append(r.Y).Append(' ').Append(r.Width).Append('x').Append(r.Height).Append(" fk=").Append(c.FragmentainerIndex).Append('\n');
                    Walk(c, depth + 1);
                }
            }

            Walk(page.Fragments.Root, 0);
            File.AppendAllText(dumpPath, wptPath + "\n" + sb);
        }

        var list = new DisplayList();
        page.Paint(list, null);
        return DisplayListRasterizer.Render(list, 800, 600, new RasterOptions { Background = PaintColor.White, Images = images, SvgFontFiles = WptSystemFonts.SvgFiles(_store.Root), SvgFontCatalog = WptSystemFonts.ForCurrentThread(_store.Root).Catalog });
    }

    private string? HeaderValue(string wptPath, string name)
    {
        if (wptPath == ReftestParser.BlankDocument)
        {
            return null;
        }

        return HeaderOfFile(_store.FullPath(wptPath), name);
    }

    // The value of a header the suite's server sends for a file, from the file's .headers companion.
    private static string? HeaderOfFile(string path, string name)
    {
        string file = path + ".headers";
        if (!File.Exists(file))
        {
            return null;
        }

        foreach (string line in File.ReadAllLines(file))
        {
            int colon = line.IndexOf(':', StringComparison.Ordinal);
            if (colon > 0 && line.AsSpan(0, colon).Trim().Equals(name, StringComparison.OrdinalIgnoreCase))
            {
                return line[(colon + 1)..].Trim();
            }
        }

        return null;
    }

    public IReadOnlyList<RgbaImage> RenderPages(string wptPath)
    {
        string source = ReadSource(wptPath);
        if (XhtmlSource.IsXhtml(wptPath))
        {
            source = XhtmlSource.ToHtml(source);
        }

        Func<string, byte[]?> resources = url => Load(url.StartsWith(Origin, StringComparison.Ordinal) ? url[Origin.Length..] : url);
        string baseUrl = Origin + "/" + wptPath;
        var images = new ImageStore(resources, baseUrl);
        var options = new PagedOptions(WptSystemFonts.ForCurrentThread(_store.Root))
        {
            SafePrintableInset = SafePrintableInset(source),
            DefaultPage = PrintPage,
            BaseUrl = baseUrl,
            Resources = resources,
            Replaced = images,
            Images = images,
        };
        PagedDocument doc = PagedDocument.Create(source, options);
        var list = new DisplayList();
        doc.PaintContent(list);

        // The content of every page lies side by side in one list; rasterize it once and cut the pages out of it.
        int cw = 1, ch = 1;
        for (int i = 0; i < doc.PageCount; i++)
        {
            RectF r = doc.GetPage(i).ContentRegion;
            cw = Math.Max(cw, (int)Math.Ceiling(r.Right));
            ch = Math.Max(ch, (int)Math.Ceiling(r.Bottom));
        }

        var raster = new RasterOptions { Background = PaintColor.Transparent, Images = images, SvgFontFiles = WptSystemFonts.SvgFiles(_store.Root), SvgFontCatalog = WptSystemFonts.ForCurrentThread(_store.Root).Catalog };
        // Pages side by side can be wider than a raster surface: then each page's window is painted and drawn on its own.
        bool split = cw > DisplayListRasterizer.MaxDimension;
        RgbaImage content = split ? null! : DisplayListRasterizer.Render(list, cw, ch, raster);
        var backdrops = new Dictionary<uint, RgbaImage>();
        DisplayList backdropList = list;
        int backdropWidth = cw, backdropHeight = ch;
        RgbaImage? OnBackdrop(uint rgb)
        {
            if (backdrops.TryGetValue(rgb, out RgbaImage? known))
            {
                return known;
            }

            if (backdrops.Count >= 8)
            {
                return null;
            }

            var colour = PaintColor.FromBytes((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb);
            return backdrops[rgb] = DisplayListRasterizer.Render(backdropList, backdropWidth, backdropHeight, new RasterOptions { Background = colour, Images = images, SvgFontFiles = WptSystemFonts.SvgFiles(_store.Root), SvgFontCatalog = WptSystemFonts.ForCurrentThread(_store.Root).Catalog });
        }

        var pages = new List<RgbaImage>(doc.PageCount);
        for (int i = 0; i < doc.PageCount; i++)
        {
            PageInfo p = doc.GetPage(i);
            PageGeometry g = p.Geometry;
            int pw = Math.Max(1, (int)Math.Ceiling(g.Width)), ph = Math.Max(1, (int)Math.Ceiling(g.Height));
            RgbaImage page = PageCompositor.White(pw, ph);
            DisplayList? layer = doc.GetPageLayer(i);
            if (layer is not null)
            {
                PageCompositor.Over(page, DisplayListRasterizer.Render(layer, pw, ph, raster), 0, 0, pw, ph, 0, 0);
            }

            RectF r = p.ContentRegion;
            int w = (int)Math.Round(Math.Min(r.Width, g.ContentWidth)), h = (int)Math.Round(Math.Min(r.Height, g.ContentHeight));
            int srcX = (int)Math.Round(r.X);
            double fracX = g.MarginLeft - Math.Round(g.MarginLeft), fracY = g.MarginTop - Math.Round(g.MarginTop);
            if (Math.Abs(fracX) > 1e-6 || Math.Abs(fracY) > 1e-6)
            {
                // A page whose margins are not whole pixels (2 cm) shows its content at that fractional offset: the content is painted
                // into a window whose origin puts the page area's corner at the margin, and the window is cut at the page area.
                var window = new DisplayList();
                doc.PaintContent(window, r.X - g.MarginLeft, r.Y - g.MarginTop);
                (DisplayList savedList, int savedW, int savedH) = (backdropList, backdropWidth, backdropHeight);
                backdrops.Clear();
                backdropList = window;
                backdropWidth = pw;
                backdropHeight = ph;
                RgbaImage shifted = DisplayListRasterizer.Render(window, pw, ph, raster);
                int mx = (int)Math.Round(g.MarginLeft), my = (int)Math.Round(g.MarginTop);
                PageCompositor.Over(page, shifted, mx, my, w, h, mx, my, OnBackdrop);
                (backdropList, backdropWidth, backdropHeight) = (savedList, savedW, savedH);
                backdrops.Clear();
                pages.Add(PageCompositor.Rotate(page, g.Rotation));
                continue;
            }

            if (split)
            {
                int x0 = (int)Math.Floor(r.X);
                var window = new DisplayList();
                doc.PaintContent(window, x0);
                backdrops.Clear();
                backdropList = window;
                backdropWidth = Math.Max(1, (int)Math.Ceiling(r.Width) + 1);
                content = DisplayListRasterizer.Render(window, backdropWidth, ch, raster);
                srcX = (int)Math.Round(r.X) - x0;
            }

            PageCompositor.Over(page, content, srcX, (int)Math.Round(r.Y), w, h, (int)Math.Round(g.MarginLeft), (int)Math.Round(g.MarginTop), OnBackdrop);
            pages.Add(PageCompositor.Rotate(page, g.Rotation));
        }

        return pages;
    }

    // A test names the width of the unprintable edge of its sheet, in centimetres, in <meta name="safe-printable-inset" content="1.27">.
    private static double SafePrintableInset(string source)
    {
        int at = source.IndexOf("name=\"safe-printable-inset\"", StringComparison.Ordinal);
        if (at < 0)
        {
            return 0;
        }

        int c = source.IndexOf("content=\"", at, StringComparison.Ordinal);
        int end = c < 0 ? -1 : source.IndexOf('"', c + 9);
        return end > 0 && double.TryParse(source.AsSpan(c + 9, end - c - 9), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double cm) ? cm * 96 / 2.54 : 0;
    }

    // A .sub file is substituted as the suite's server would, with the server's port fixed (the engine has no server).
    private string ReadSource(string wptPath)
    {
        if (wptPath == ReftestParser.BlankDocument)
        {
            return string.Empty;
        }

        string text = File.ReadAllText(_store.FullPath(wptPath));
        return WptServerRules.IsSubstituted(wptPath) ? WptServerRules.Substitute(text, 8000, wptPath) : text;
    }

    // The encoding a document names in a meta element near its start (a charset attribute or an http-equiv Content-Type), or null.
    private static string? MetaCharset(string source)
    {
        string head = source.Length > 1024 ? source[..1024] : source;
        int at = head.IndexOf("charset=", StringComparison.OrdinalIgnoreCase);
        if (at < 0 || head.LastIndexOf("<meta", at, StringComparison.OrdinalIgnoreCase) < 0)
        {
            return null;
        }

        int end = at + 8;
        while (end < head.Length && (char.IsAsciiLetterOrDigit(head[end]) || head[end] is '-' or '_' or ':' or '.'))
        {
            end++;
        }

        return end > at + 8 ? head[(at + 8)..end] : null;
    }

    // CSS 2 section 4.4 puts the charset attribute of the link that refers to a sheet before the referring document's encoding.
    private static string? LinkCharset(string source, string uri)
    {
        int from = 0;
        while (true)
        {
            int open = source.IndexOf("<link", from, StringComparison.OrdinalIgnoreCase);
            if (open < 0)
            {
                return null;
            }

            int close = source.IndexOf('>', open);
            if (close < 0)
            {
                return null;
            }

            from = close;
            string tag = source[open..close];
            string? href = AttributeOf(tag, "href");
            if (href is not null && href.Length > 0 && uri.EndsWith(href, StringComparison.Ordinal))
            {
                return AttributeOf(tag, "charset");
            }
        }
    }

    private static string? AttributeOf(string tag, string name)
    {
        int at = 0;
        while ((at = tag.IndexOf(name + "=", at, StringComparison.OrdinalIgnoreCase)) >= 0)
        {
            if (at > 0 && char.IsWhiteSpace(tag[at - 1]) && at + name.Length + 2 < tag.Length)
            {
                char q = tag[at + name.Length + 1];
                int end = tag.IndexOf(q, at + name.Length + 2);
                if ((q == '"' || q == '\'') && end > 0)
                {
                    return tag[(at + name.Length + 2)..end];
                }
            }

            at += name.Length;
        }

        return null;
    }

    private static bool HasOwnEncoding(byte[]? sheet) =>
        sheet is not null && (sheet.AsSpan().StartsWith("@charset"u8) || sheet.AsSpan().StartsWith(new byte[] { 0xEF, 0xBB, 0xBF }) || sheet.AsSpan().StartsWith(new byte[] { 0xFE, 0xFF }) || sheet.AsSpan().StartsWith(new byte[] { 0xFF, 0xFE }));

    private string? SheetPath(string uri)
    {
        int scheme = uri.IndexOf("://", StringComparison.Ordinal);
        if (scheme > 0 && scheme <= 5)
        {
            int slash = uri.IndexOf('/', scheme + 3);
            uri = slash < 0 ? "/" : uri[slash..];
        }

        return _store.FullPath(ReftestParser.Resolve("/", uri));
    }

    // The charset parameter of the Content-Type the server sends a style sheet (CSS Syntax 3 section 3.2: it beats @charset and the BOM).
    private string? SheetCharset(string uri)
    {
        if (uri.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        string? type = HeaderOfFile(SheetPath(uri)!, "Content-Type");
        int at = type is null ? -1 : type.IndexOf("charset=", StringComparison.OrdinalIgnoreCase);
        return at < 0 ? null : type![(at + 8)..].Split(';')[0].Trim().Trim('"', '\'');
    }

    // RFC 2397: data:[<type>][;base64],<data>; the data is percent-decoded to bytes.
    private static byte[]? DataUrl(string uri)
    {
        int comma = uri.IndexOf(',', StringComparison.Ordinal);
        if (comma < 0)
        {
            return null;
        }

        string data = uri[(comma + 1)..];
        if (uri.AsSpan(0, comma).EndsWith(";base64", StringComparison.OrdinalIgnoreCase))
        {
            try
            {
                return Convert.FromBase64String(Uri.UnescapeDataString(data));
            }
            catch (FormatException)
            {
                return null;
            }
        }

        var bytes = new List<byte>(data.Length);
        for (int i = 0; i < data.Length; i++)
        {
            if (data[i] == '%' && i + 2 < data.Length && Uri.IsHexDigit(data[i + 1]) && Uri.IsHexDigit(data[i + 2]))
            {
                bytes.Add(Convert.ToByte(data.Substring(i + 1, 2), 16));
                i += 2;
            }
            else
            {
                bytes.AddRange(System.Text.Encoding.UTF8.GetBytes(data[i].ToString()));
            }
        }

        return bytes.ToArray();
    }

    private byte[]? Load(string uri)
    {
        // A style sheet sent as something other than text/css is not a style sheet (CSS 2 section 4.1.5 / HTML: the type is checked in standards-compliant mode).
        if (uri.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
        {
            return DataUrl(uri);
        }

        if (uri.EndsWith(".css", StringComparison.Ordinal) || uri.EndsWith(".txt", StringComparison.Ordinal))
        {
            string? ct = HeaderOfFile(SheetPath(uri)!, "Content-Type") ?? (uri.EndsWith(".txt", StringComparison.Ordinal) ? "text/plain" : "text/css");
            if (!ct.AsSpan().TrimStart().StartsWith("text/css", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }
        }

        // An absolute URL names a host of the suite's server (the alternate origin included); every host serves the same files.
        int scheme = uri.IndexOf("://", StringComparison.Ordinal);
        if (scheme > 0 && scheme <= 5)
        {
            int slash = uri.IndexOf('/', scheme + 3);
            uri = slash < 0 ? "/" : uri[slash..];
        }

        string p = ReftestParser.Resolve("/", uri);
        string full = _store.FullPath(p);
        if (!File.Exists(full))
        {
            return null;
        }

        // A document served from a .sub file (a frame's content) is substituted like the test itself.
        return WptServerRules.IsSubstituted(p) ? System.Text.Encoding.UTF8.GetBytes(WptServerRules.Substitute(File.ReadAllText(full), 8000, p)) : File.ReadAllBytes(full);
    }
}

/// <summary>Renders through headless Chrome for Testing, for calibrating the runner.</summary>
internal sealed class ChromeAdapter : IPagedReftestRenderer
{
    private readonly ChromeRenderer _chrome;
    private readonly string _baseUri;

    public ChromeAdapter(ChromeRenderer chrome, string baseUri)
    {
        _chrome = chrome;
        _baseUri = baseUri;
    }

    private string UrlOf(string wptPath) =>
        wptPath == ReftestParser.BlankDocument ? wptPath : _baseUri + "/" + string.Join('/', wptPath.Split('/').Select(Uri.EscapeDataString));

    public RgbaImage Render(string wptPath)
    {
        Screenshot s = _chrome.Render(UrlOf(wptPath));
        return new RgbaImage(s.Width, s.Height, s.Rgba);
    }

    // Chrome prints to PDF through its own paginating path; poppler's pdftoppm (a PDF rasterizer, not a layout engine) turns the pages
    // into 96 dpi bitmaps, so one CSS px is one pixel and a 5 x 3 in page is 480 x 288.
    public IReadOnlyList<RgbaImage> RenderPages(string wptPath)
    {
        byte[] pdf = _chrome.RenderPdf(UrlOf(wptPath));
        string dir = Path.Combine(Path.GetTempPath(), "wptprint-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            string file = Path.Combine(dir, "p.pdf");
            File.WriteAllBytes(file, pdf);
            var psi = new ProcessStartInfo("pdftoppm") { RedirectStandardError = true, UseShellExecute = false };
            foreach (string a in new[] { "-r", "96", "-aaVector", "no", "-png", file, Path.Combine(dir, "pg") })
            {
                psi.ArgumentList.Add(a);
            }

            using Process proc = Process.Start(psi) ?? throw new IOException("pdftoppm did not start");
            string err = proc.StandardError.ReadToEnd();
            if (!proc.WaitForExit(60_000) || proc.ExitCode != 0)
            {
                throw new IOException("pdftoppm failed: " + err);
            }

            // pg-1.png ... pg-12.png (zero-padded to the page count's width), in page order.
            string[] files = Directory.GetFiles(dir, "pg-*.png");
            Array.Sort(files, (x, y) => PageNumber(x).CompareTo(PageNumber(y)));
            var pages = new List<RgbaImage>(files.Length);
            foreach (string f in files)
            {
                Screenshot s = PngReader.Decode(File.ReadAllBytes(f));
                pages.Add(new RgbaImage(s.Width, s.Height, s.Rgba));
            }

            return pages.Count > 0 ? pages : throw new IOException("the PDF has no pages");
        }
        finally
        {
            Directory.Delete(dir, recursive: true);
        }
    }

    private static int PageNumber(string file) =>
        int.Parse(Path.GetFileNameWithoutExtension(file).AsSpan(3), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture);
}

internal static partial class Program
{
    private const string Usage = """
        usage: OneRender.WptRunner run --wpt <checkout> --renderer onerender|chrome|images [options]
        OneRender.WptRunner list --wpt <checkout> [--module <ids>] [--screen-only] [--set core|css]
        OneRender.WptRunner report --results <dir>/<commit> [--renderers chrome,onerender] --out <dir> [--set core|css] [--exclusions <tsv>]

          --wpt <dir>         WPT checkout (fetch-wpt.sh prints it); its folder name is the commit, or pass --commit
          --commit <sha>      commit to record when the folder is not named after it
          --renderer <name>   onerender (the engine, through the image seam), chrome (calibration), or images (judge another
                              renderer's PNGs read from --images; see docs/wpt-results.md)
          --images <dir>      images: the directory holding <wpt-path>.png for every document (and .err files for failures)
          --name <name>       images: the renderer name recorded in the results (default images)
          --renderer-version <text>  the version text recorded in the results (default: the renderer's own)
          --chrome <path>     chrome executable (default: $ONERENDER_CACHE/chrome/<pinned>/chrome-linux64/chrome)
          --fonts <dir>       restrict Chrome to the fonts in this directory
          --fontconfig <file> restrict Chrome to what this fontconfig file lists (tools/geomdiff/scripts/fontconfig.sh writes one)
          --scrollbars <m>    classic (default: the window shows scrollbars, as WPT assumes) or hidden, for both renderers
          --set <name>        only the modules of this set in the module file: core (the original thirty) or css (the rest of css/)
          --include-manual    also run tests WPT treats as manual because of a CSS flag (paged, font, ...)
          --modules <file>    module list (default tools/wpt/modules.json)
          --module <ids>      comma-separated module ids (default all)
          --filter <text>     only tests whose path contains the text
          --test <path>       run one WPT-relative test path (repeatable); prints the verdict
          --tests-file <file> run the WPT-relative test paths listed in the file (one per line), in parallel; prints the verdicts
          --sample <n>        run at most about n tests per module, taking every Nth in path order
          --timeout <sec>     fail a test with "error: timeout" when judging it (rendering all its documents) takes longer (default: no limit)
          --parallel <n>      concurrent tests (default 8 for onerender, 6 for chrome)
          --dump <dir>        save every rendered image as a PNG (for --test runs)
          --out <dir>         write results to <dir>/<commit>/<renderer>/
          --count-skips       render nothing: print how many tests each module has, how many are skipped and why
          --rerun-failures <n>  judge again, one at a time, every test the result files under --out record as failed, up to n times, and keep
                              a pass: a browser under load now and then draws a page before its web font arrives
          --only <file>       with --rerun-failures: only the test ids listed in this file (one per line)
          --resume            skip modules that already have a result file under --out (a run that stopped goes on where it was)
          --budget-min <n>    start no new module after n minutes; exit 3 when modules are left, so the caller runs the same command again

        list prints, one WPT-relative path per line, every file a renderer must produce an image for: each runnable test of the
        modules and every reference reachable from it. --screen-only leaves out print reftests and what only they need.
        """;

    private static int Main(string[] args)
    {
        try
        {
            if (args.Length == 0 || args[0] is not ("run" or "list" or "report" or "probe"))
            {
                Console.Error.WriteLine(Usage);
                return 2;
            }

            Dictionary<string, List<string>> opts = ParseOptions(args);
            return args[0] switch
            {
                "list" => List(opts),
                "probe" => Probe(opts),
                "report" => Report.Run(
                    Opt(opts, "results") ?? throw new ArgumentException("--results is required"),
                    (Opt(opts, "renderers") ?? "chrome,onerender").Split(',', StringSplitOptions.RemoveEmptyEntries),
                    Opt(opts, "out") ?? throw new ArgumentException("--out is required"),
                    Opt(opts, "set"),
                    Opt(opts, "modules") ?? "tools/wpt/modules.json",
                    Opt(opts, "exclusions") ?? "testdata/wpt-results/exclusions.tsv"),
                _ => Run(opts),
            };
        }
        catch (ArgumentException ex)
        {
            Console.Error.WriteLine("error: " + ex.Message);
            Console.Error.WriteLine(Usage);
            return 2;
        }
    }

    private static Dictionary<string, List<string>> ParseOptions(string[] args)
    {
        var o = new Dictionary<string, List<string>>(StringComparer.Ordinal);
        for (int i = 1; i < args.Length; i++)
        {
            if (args[i] is "--screen-only" or "--include-manual" or "--resume" or "--count-skips")
            {
                o[args[i][2..]] = ["1"];
                continue;
            }

            if (!args[i].StartsWith("--", StringComparison.Ordinal) || i + 1 >= args.Length)
            {
                throw new ArgumentException("bad argument: " + args[i]);
            }

            string key = args[i][2..];
            if (!o.TryGetValue(key, out List<string>? list))
            {
                o[key] = list = [];
            }

            list.Add(args[++i]);
        }

        return o;
    }

    [GeneratedRegex("^[0-9a-f]{40}$", RegexOptions.CultureInvariant)]
    private static partial Regex ShaRegex();

    private static string? Opt(Dictionary<string, List<string>> o, string key) => o.TryGetValue(key, out var l) ? l[^1] : null;

    // A test that overruns is recorded as a failure; its thread is abandoned (the process ends when the run does).
    private static Verdict RunWithTimeout(ReftestEvaluator evaluator, string test, int seconds)
    {
        Task<Verdict> task = Task.Factory.StartNew(() => evaluator.Run(test), TaskCreationOptions.LongRunning);
        return task.Wait(TimeSpan.FromSeconds(seconds))
            ? task.Result
            : new Verdict(Outcome.Fail, "error: timeout after " + seconds.ToString(CultureInfo.InvariantCulture) + " s");
    }

    private static int RerunFailures(ReftestEvaluator evaluator, string outDir, List<ModuleDef> modules, int times, string commit, string name, string version, HashSet<string>? only)
    {
        foreach (ModuleDef m in modules)
        {
            string file = Path.Combine(outDir, m.Id + ".json");
            if (!File.Exists(file))
            {
                continue;
            }

            ModuleResult r = ResultsWriter.ReadModule(file);
            int fixedCount = 0, total = 0;
            foreach (string t in r.Tests.Where(kv => kv.Value.Outcome == Outcome.Fail && (only is null || only.Contains(kv.Key))).Select(kv => kv.Key).ToList())
            {
                total++;
                for (int i = 0; i < times; i++)
                {
                    evaluator.ClearCaches();
                    Verdict v = evaluator.Run(t);
                    if (v.Outcome is Outcome.Pass or Outcome.Blank)
                    {
                        r.Tests[t] = v;
                        fixedCount++;
                        break;
                    }
                }
            }

            Console.WriteLine($"{m.Id,-26} failures {total,5} passed on rerun {fixedCount,4}");
            ResultsWriter.WriteModule(outDir, commit, name, version, r);
        }

        ResultsWriter.WriteSummary(outDir);
        return 0;
    }

    // Discovery and skip rules only, no rendering: the size of each module and the skip buckets (the same rules Run applies).
    private static int CountSkips(ReftestStore store, ReftestEvaluator evaluator, List<ModuleDef> modules)
    {
        var total = new SortedDictionary<string, int>(StringComparer.Ordinal);
        int tests = 0, runnable = 0;
        foreach (ModuleDef m in modules)
        {
            var local = new SortedDictionary<string, int>(StringComparer.Ordinal);
            int n = 0, run = 0;
            foreach (string t in store.Discover(m))
            {
                n++;
                string? r = evaluator.SkipReason(t);
                if (r is null)
                {
                    run++;
                    continue;
                }

                string key = r.StartsWith("reference file missing", StringComparison.Ordinal) ? "reference file missing" : r;
                local[key] = local.GetValueOrDefault(key) + 1;
                total[key] = total.GetValueOrDefault(key) + 1;
            }

            tests += n;
            runnable += run;
            Console.WriteLine($"{m.Id,-26} tests {n,6} runnable {run,6}  " + string.Join("; ", local.Select(kv => $"{kv.Value} {kv.Key}")));
        }

        Console.WriteLine($"{"ALL",-26} tests {tests,6} runnable {runnable,6}");
        foreach (var kv in total)
        {
            Console.WriteLine($"  {kv.Value,6}  {kv.Key}");
        }

        return 0;
    }

    // Feature probe: whether the pinned Chrome accepts a declaration, by CSS.supports. The evidence for a "not shipped" verdict.
    private static int Probe(Dictionary<string, List<string>> o)
    {
        string cache = Environment.GetEnvironmentVariable("ONERENDER_CACHE")
                       ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "onerender", "cache");
        string exe = Opt(o, "chrome") ?? Path.Combine(cache, "chrome", "156.0.8078.47", "chrome-linux64", "chrome");
        string profile = Path.Combine(Path.GetTempPath(), "wptprobe-" + Environment.ProcessId.ToString(CultureInfo.InvariantCulture));
        using ChromeRenderer chrome = ChromeRenderer.StartAsync(exe, profile, 1, 800, 600, null).GetAwaiter().GetResult();
        Console.WriteLine("# " + chrome.Version);
        foreach (string decl in o.GetValueOrDefault("decl") ?? [])
        {
            int colon = decl.IndexOf(':', StringComparison.Ordinal);
            string expr = "CSS.supports(" + System.Text.Json.JsonSerializer.Serialize(decl[..colon].Trim()) + "," + System.Text.Json.JsonSerializer.Serialize(decl[(colon + 1)..].Trim()) + ")";
            Console.WriteLine(chrome.Evaluate(expr) + "\t" + decl);
        }

        // One declaration per line ("property: value"), all asked in a single evaluation; prints "true|false<TAB>declaration" lines.
        foreach (string file in o.GetValueOrDefault("decl-file") ?? [])
        {
            string[] lines = File.ReadAllLines(file).Where(l => l.Contains(':', StringComparison.Ordinal)).ToArray();
            var pairs = lines.Select(l => new[] { l[..l.IndexOf(':', StringComparison.Ordinal)].Trim(), l[(l.IndexOf(':', StringComparison.Ordinal) + 1)..].Trim() }).ToArray();
            string json = System.Text.Json.JsonSerializer.Serialize(pairs);
            string result = chrome.Evaluate("JSON.stringify(" + json + ".map(function(d){try{return CSS.supports(d[0],d[1])}catch(e){return false}}))");
            bool[] flags = System.Text.Json.JsonSerializer.Deserialize<bool[]>(result) ?? [];
            for (int i = 0; i < lines.Length && i < flags.Length; i++)
            {
                Console.WriteLine((flags[i] ? "true" : "false") + "\t" + lines[i]);
            }
        }

        foreach (string expr in o.GetValueOrDefault("js") ?? [])
        {
            Console.WriteLine(chrome.Evaluate(expr) + "\t" + expr);
        }

        return 0;
    }

    private static int List(Dictionary<string, List<string>> o)
    {
        string wpt = Opt(o, "wpt") ?? throw new ArgumentException("--wpt is required");
        var store = new ReftestStore(wpt);
        List<ModuleDef> all = ReftestStore.LoadModules(Opt(o, "modules") ?? "tools/wpt/modules.json");
        var wanted = o.TryGetValue("module", out var ml)
            ? ml.SelectMany(m => m.Split(',', StringSplitOptions.RemoveEmptyEntries)).ToHashSet(StringComparer.Ordinal)
            : null;
        bool screenOnly = o.ContainsKey("screen-only");
        string? listSet = Opt(o, "set");

        // Print reftests count as runnable here: the question is which files a renderer has to draw, not which it can.
        var evaluator = new ReftestEvaluator(store, new ImageDirectoryRenderer(string.Empty)) { IncludeManualFlagged = o.ContainsKey("include-manual") };
        var files = new SortedSet<string>(StringComparer.Ordinal);
        foreach (ModuleDef m in all)
        {
            if ((wanted is not null && !wanted.Contains(m.Id)) || (listSet is not null && m.Set != listSet))
            {
                continue;
            }

            foreach (string test in store.Discover(m))
            {
                if (evaluator.SkipReason(test) is not null || (screenOnly && ReftestEvaluator.IsPrint(test)))
                {
                    continue;
                }

                var queue = new Queue<string>();
                queue.Enqueue(test);
                while (queue.Count > 0)
                {
                    string p = queue.Dequeue();
                    if (!files.Add(p))
                    {
                        continue;
                    }

                    foreach (ReferenceLink l in store.Get(p)!.References)
                    {
                        queue.Enqueue(l.Path);
                    }
                }
            }
        }

        foreach (string f in files)
        {
            Console.WriteLine(f);
        }

        return 0;
    }

    private static int Run(Dictionary<string, List<string>> o)
    {
        string wpt = Opt(o, "wpt") ?? throw new ArgumentException("--wpt is required");
        string renderer = Opt(o, "renderer") ?? throw new ArgumentException("--renderer is required");
        if (renderer is not ("onerender" or "chrome" or "images"))
        {
            throw new ArgumentException("--renderer must be onerender, chrome or images");
        }

        string name = renderer == "images" ? Opt(o, "name") ?? "images" : renderer;

        string commit = Opt(o, "commit") ?? Path.GetFileName(Path.TrimEndingDirectorySeparator(Path.GetFullPath(wpt)));
        if (!ShaRegex().IsMatch(commit))
        {
            throw new ArgumentException("cannot tell the WPT commit; pass --commit");
        }

        var store = new ReftestStore(wpt);
        List<ModuleDef> all = ReftestStore.LoadModules(Opt(o, "modules") ?? "tools/wpt/modules.json");
        var wanted = o.TryGetValue("module", out var ml)
            ? ml.SelectMany(m => m.Split(',', StringSplitOptions.RemoveEmptyEntries)).ToHashSet(StringComparer.Ordinal)
            : null;
        string? setName = Opt(o, "set");
        List<ModuleDef> modules = (wanted is null ? all : all.Where(m => wanted.Contains(m.Id)).ToList())
            .Where(m => setName is null || m.Set == setName).ToList();
        if (wanted is not null && modules.Count != wanted.Count && setName is null)
        {
            throw new ArgumentException("unknown module in --module");
        }

        ScrollbarMode scrollbars = (Opt(o, "scrollbars") ?? "classic") switch
        {
            "classic" => ScrollbarMode.Classic,
            "hidden" => ScrollbarMode.Hidden,
            _ => throw new ArgumentException("--scrollbars must be classic or hidden"),
        };
        bool includeManual = o.ContainsKey("include-manual");
        int sample = int.Parse(Opt(o, "sample") ?? "0", CultureInfo.InvariantCulture);
        int parallel = int.Parse(Opt(o, "parallel") ?? (renderer == "chrome" ? "6" : "8"), CultureInfo.InvariantCulture);
        string? filter = Opt(o, "filter");
        int timeoutSeconds = int.Parse(Opt(o, "timeout") ?? "0", CultureInfo.InvariantCulture);
        string? outRoot = Opt(o, "out");
        bool resume = o.ContainsKey("resume");
        double budgetMin = double.Parse(Opt(o, "budget-min") ?? "0", CultureInfo.InvariantCulture);
        var clock = Stopwatch.StartNew();
        bool incomplete = false;

        StaticFileServer? server = null;
        ChromeRenderer? chrome = null;
        string rendererVersion = "OneRender " + typeof(OneRender.EngineInfo).Assembly.GetName().Version;
        IReftestRenderer impl;
        try
        {
            if (renderer == "chrome")
            {
                string cache = Environment.GetEnvironmentVariable("ONERENDER_CACHE")
                               ?? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "onerender", "cache");
                string exe = Opt(o, "chrome") ?? Path.Combine(cache, "chrome", "156.0.8078.47", "chrome-linux64", "chrome");
                server = new StaticFileServer(store.Root);
                string profile = Path.Combine(Path.GetTempPath(), "wptrunner-chrome-" + Environment.ProcessId.ToString(CultureInfo.InvariantCulture));
                chrome = ChromeRenderer.StartAsync(exe, profile, parallel, 800, 600, Opt(o, "fonts"), Opt(o, "fontconfig"), scrollbars == ScrollbarMode.Hidden).GetAwaiter().GetResult();
                rendererVersion = chrome.Version;
                impl = new ChromeAdapter(chrome, server.BaseUri);
            }
            else if (renderer == "images")
            {
                impl = new ImageDirectoryRenderer(Opt(o, "images") ?? throw new ArgumentException("--images is required"));
                rendererVersion = "external";
            }
            else
            {
                impl = new EngineRenderer(store, scrollbars);
            }

            rendererVersion = Opt(o, "renderer-version") ?? rendererVersion;
            string? dump = Opt(o, "dump");
            if (dump is not null)
            {
                impl = impl is IPagedReftestRenderer paged ? new DumpingPagedRenderer(paged, dump) : new DumpingRenderer(impl, dump);
            }

            var evaluator = new ReftestEvaluator(store, impl) { IncludeManualFlagged = includeManual };
            string? outDir = outRoot is null ? null : Path.Combine(outRoot, commit, name);

            // --test names tests one by one; --tests-file lists them, one per line, and judges them in parallel (output in list order).
            if (o.TryGetValue("test", out List<string>? single) || o.ContainsKey("tests-file"))
            {
                var named = new List<string>(single ?? []);
                if (Opt(o, "tests-file") is { } listFile)
                {
                    named.AddRange(File.ReadAllLines(listFile).Select(l => l.Trim()).Where(l => l.Length > 0));
                }

                var lines = new string[named.Count];
                Parallel.For(
                    0,
                    named.Count,
                    new ParallelOptions { MaxDegreeOfParallelism = parallel },
                    i =>
                    {
                        Verdict v = timeoutSeconds > 0 ? RunWithTimeout(evaluator, named[i], timeoutSeconds) : evaluator.Run(named[i]);
                        lines[i] = $"{v.Outcome.ToString().ToUpperInvariant()} {named[i]} {v.Reason}";
                    });
                foreach (string line in lines)
                {
                    Console.WriteLine(line);
                }

                return 0;
            }

            if (o.ContainsKey("rerun-failures"))
            {
                if (outDir is null)
                {
                    throw new ArgumentException("--rerun-failures needs --out");
                }

                HashSet<string>? only = Opt(o, "only") is { } onlyFile ? File.ReadAllLines(onlyFile).Select(l => l.Trim()).Where(l => l.Length > 0).ToHashSet(StringComparer.Ordinal) : null;
                return RerunFailures(evaluator, outDir, modules, int.Parse(Opt(o, "rerun-failures")!, CultureInfo.InvariantCulture), commit, name, rendererVersion, only);
            }

            if (o.ContainsKey("count-skips"))
            {
                return CountSkips(store, evaluator, modules);
            }

            foreach (ModuleDef m in modules)
            {
                if (resume && outDir is not null && File.Exists(Path.Combine(outDir, m.Id + ".json")))
                {
                    continue;
                }

                if (budgetMin > 0 && clock.Elapsed.TotalMinutes >= budgetMin)
                {
                    incomplete = true;
                    break;
                }

                var sw = Stopwatch.StartNew();
                List<string> tests = store.Discover(m);
                int discovered = tests.Count;
                if (filter is not null)
                {
                    tests = tests.Where(t => t.Contains(filter, StringComparison.Ordinal)).ToList();
                }

                int stride = 1;
                if (sample > 0 && tests.Count > sample)
                {
                    stride = (tests.Count + sample - 1) / sample;
                    tests = tests.Where((_, i) => i % stride == 0).ToList();
                }

                var verdicts = new ConcurrentDictionary<string, Verdict>(StringComparer.Ordinal);
                Parallel.ForEach(
                    tests,
                    new ParallelOptions { MaxDegreeOfParallelism = parallel },
                    t => verdicts[t] = timeoutSeconds > 0 ? RunWithTimeout(evaluator, t, timeoutSeconds) : evaluator.Run(t));

                var result = new ModuleResult
                {
                    Module = m.Id,
                    SampleStride = stride,
                    Discovered = discovered,
                    Tests = new SortedDictionary<string, Verdict>(verdicts, StringComparer.Ordinal),
                };
                Counts c = result.Counts;
                Console.WriteLine(
                    $"{m.Id,-18} total {c.Total,6} pass {c.Pass,6} fail {c.Fail,6} blank {c.Blank,6} skipped {c.Skipped,6} rate {ResultsWriter.Rate(c)}  ({sw.Elapsed.TotalSeconds:0.0}s)");
                if (outDir is not null)
                {
                    ResultsWriter.WriteModule(outDir, commit, name, rendererVersion, result);
                }
            }

            if (outDir is not null)
            {
                ResultsWriter.WriteSummary(outDir);
            }

            return incomplete ? 3 : 0;
        }
        finally
        {
            chrome?.Dispose();
            server?.Dispose();
        }
    }
}
