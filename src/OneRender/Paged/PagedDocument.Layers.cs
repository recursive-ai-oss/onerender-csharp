using System.Globalization;
using System.Text;
using OneRender.Layout;
using OneRender.Painting;
using OneRender.Text;
using OneRender.Tree;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Css;

namespace OneRender.Paged;

public sealed partial class PagedDocument
{
    private const int MaxLayerCache = 32;

    // CSS Paged Media 3 §4.2: the UA defaults of the sixteen margin boxes, in PageRuleSet.BoxNames order.
    private static readonly string[] DefaultTextAlign =
    [
        "right", "left", "center", "right", "left",
        "center", "center", "center",
        "left", "right", "center", "left", "right",
        "center", "center", "center",
    ];

    private static readonly string[] DefaultVerticalAlign =
    [
        "middle", "middle", "middle", "middle", "middle",
        "top", "middle", "bottom",
        "middle", "middle", "middle", "middle", "middle",
        "bottom", "middle", "top",
    ];

    /// <summary>
    /// The page layer of a page: its background and page-margin boxes, drawn in page coordinates (the page's top-left is the origin), or
    /// null when the page has none. Lists are cached and shared between pages that look the same, so treat the result as read-only.
    /// </summary>
    /// <param name="index">The 0-based page.</param>
    /// <param name="cancellationToken">Cancels the layout of the boxes.</param>
    /// <returns>A finished display list of the page's size, or null.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="index"/> is out of range.</exception>
    /// <exception cref="OperationCanceledException">Cancelled.</exception>
    public DisplayList? GetPageLayer(int index, CancellationToken cancellationToken = default)
    {
        PageInfo info = GetPage(index);
        if (_rootHidden)
        {
            return null;
        }

        PageStyle style = _rules.Resolve(info.Name, index, info.IsRight, info.IsBlank);
        bool background = style.Css.Contains("background", StringComparison.Ordinal) || style.BoxCss.Length > 0;
        if (!style.HasBoxes && !background)
        {
            return null;
        }

        // The boxes' text for this page.
        var texts = new string?[16];
        var key = new StringBuilder();
        _usedRunning = false;
        if (!_styleIds.TryGetValue(style, out int sid))
        {
            sid = _styleIds.Count;
            _styleIds[style] = sid;
        }

        key.Append(sid.ToString(CultureInfo.InvariantCulture));
        for (int b = 0; b < 16; b++)
        {
            MarginBoxStyle? mb = style.Boxes[b];
            if (mb?.Content is { } content)
            {
                texts[b] = EvaluateMarginContent(content, index, mb.Quotes, mb, style);
                key.Append('\u0001').Append(texts[b]);
            }
            else
            {
                key.Append('\u0002');
            }
        }

        if (_usedRunning)
        {
            // Running elements show the page counters of their page through the layer's own counters.
            key.Append('\u0003').Append(index.ToString(CultureInfo.InvariantCulture));
        }

        string cacheKey = key.ToString();
        if (_layerCache.TryGetValue(cacheKey, out DisplayList? cached))
        {
            return cached;
        }

        DisplayList list = RenderLayer(style, texts, index, cancellationToken);
        if (_layerCache.Count >= MaxLayerCache)
        {
            _layerCache.Clear();
        }

        _layerCache[cacheKey] = list;
        return list;
    }

    private bool _usedRunning;
    private int[]? _pageCounters;

    // Paged Media 3 section 8.1: the page counter is 0 before the first page and takes counter-reset, counter-increment and counter-set (Lists 3 section 4.4 order) of
    // each page's context in turn; without a declared increment it grows by one per page.
    private int PageCounter(int index)
    {
        if (_pageCounters is null)
        {
            var counters = new int[_pages.Length];
            long value = 0;
            for (int i = 0; i < counters.Length; i++)
            {
                PageInfo info = GetPage(i);
                PageStyle ps = _rules.Resolve(info.Name, i, info.IsRight, info.IsBlank);
                if (PageCounterOp(ps.CounterReset, 0, out int reset))
                {
                    value = reset;
                }

                int increment = 1;
                if (ps.CounterIncrement is not null)
                {
                    increment = PageCounterOp(ps.CounterIncrement, 1, out int n) ? n : 0;
                }

                value = Math.Clamp(value + increment, int.MinValue, int.MaxValue);

                if (PageCounterOp(ps.CounterSet, 0, out int set))
                {
                    value = set;
                }

                counters[i] = (int)value;
            }

            _pageCounters = counters;
        }

        return index >= 0 && index < _pageCounters.Length ? _pageCounters[index] : index + 1;
    }

    // The integer that a counter-increment, counter-set or counter-reset value gives the counter named page (the property's default
    // when only the name is written); false when the value does not mention it.
    private static bool PageCounterOp(string? raw, int whenBare, out int amount)
    {
        amount = 0;
        if (raw is null)
        {
            return false;
        }

        string[] parts = raw.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        for (int i = 0; i < parts.Length; i++)
        {
            if (!parts[i].Equals("page", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            amount = i + 1 < parts.Length && int.TryParse(parts[i + 1], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int n) ? n : whenBare;
            return true;
        }

        return false;
    }

    private static bool IsPageCounterName(string name) => name.Equals("page", StringComparison.OrdinalIgnoreCase) || name.Equals("pages", StringComparison.OrdinalIgnoreCase);

    // The counters the document leaves, from the root's counter-reset (the values its content starts the pages from); set once after the layout.
    internal SortedDictionary<string, int> DocumentCounters { get; } = new(StringComparer.Ordinal);

    private List<SortedDictionary<string, int>>? _pageCounterSets;

    // Paged Media 3 section 8.1 with Lists 3 section 4.4: counters other than page and pages in the page context. The values the document
    // leaves carry from page to page and take the page context's increments and sets; a counter-reset on the page context makes a counter
    // of that page alone, so the increments of the next page that does not reset it go on from the document's value.
    private SortedDictionary<string, int> PageCounterSet(int index)
    {
        if (_pageCounterSets is null)
        {
            var sets = new List<SortedDictionary<string, int>>(_pages.Length);
            var carried = new SortedDictionary<string, int>(DocumentCounters, StringComparer.Ordinal);
            for (int i = 0; i < _pages.Length; i++)
            {
                PageInfo info = GetPage(i);
                PageStyle ps = _rules.Resolve(info.Name, i, info.IsRight, info.IsBlank);
                var local = new SortedDictionary<string, int>(StringComparer.Ordinal);
                foreach ((string name, int amount) in CounterOps(ps.CounterReset, 0))
                {
                    local[name] = amount;
                }

                foreach ((string name, int amount) in CounterOps(ps.CounterIncrement, 1))
                {
                    Add(name, amount);
                }

                foreach ((string name, int amount) in CounterOps(ps.CounterSet, 0))
                {
                    if (local.ContainsKey(name))
                    {
                        local[name] = amount;
                    }
                    else
                    {
                        carried[name] = amount;
                    }
                }

                var view = new SortedDictionary<string, int>(carried, StringComparer.Ordinal);
                foreach (KeyValuePair<string, int> kv in local)
                {
                    view[kv.Key] = kv.Value;
                }

                sets.Add(view);

                void Add(string name, int amount)
                {
                    if (local.TryGetValue(name, out int v))
                    {
                        local[name] = (int)Math.Clamp((long)v + amount, int.MinValue, int.MaxValue);
                    }
                    else
                    {
                        carried[name] = (int)Math.Clamp((long)carried.GetValueOrDefault(name, 0) + amount, int.MinValue, int.MaxValue);
                    }
                }
            }

            _pageCounterSets = sets;
        }

        return index >= 0 && index < _pageCounterSets.Count ? _pageCounterSets[index] : new SortedDictionary<string, int>(StringComparer.Ordinal);
    }

    // The counters a margin box reads: the page's, then the box's own reset (inherit takes the page context's), increment and set.
    private SortedDictionary<string, int> BoxCounters(int pageIndex, MarginBoxStyle? box, PageStyle? pageStyle)
    {
        var counters = new SortedDictionary<string, int>(PageCounterSet(pageIndex), StringComparer.Ordinal);
        if (box is null)
        {
            return counters;
        }

        string? reset = box.CounterReset is not null && box.CounterReset.Trim().Equals("inherit", StringComparison.OrdinalIgnoreCase) ? pageStyle?.CounterReset : box.CounterReset;
        foreach ((string name, int amount) in CounterOps(reset, 0))
        {
            counters[name] = amount;
        }

        foreach ((string name, int amount) in CounterOps(box.CounterIncrement, 1))
        {
            counters[name] = (int)Math.Clamp((long)counters.GetValueOrDefault(name, 0) + amount, int.MinValue, int.MaxValue);
        }

        foreach ((string name, int amount) in CounterOps(box.CounterSet, 0))
        {
            counters[name] = amount;
        }

        return counters;
    }

    // The (name, amount) pairs of a counter-reset, counter-increment or counter-set value; a name alone takes bareDefault. page and pages are left out.
    private static List<(string Name, int Amount)> CounterOps(string? raw, int bareDefault)
    {
        var list = new List<(string, int)>();
        if (raw is null)
        {
            return list;
        }

        string[] parts = raw.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        for (int i = 0; i < parts.Length && list.Count < 64; i++)
        {
            string name = parts[i];
            if (name.Equals("none", StringComparison.OrdinalIgnoreCase) || name.Equals("inherit", StringComparison.OrdinalIgnoreCase) || int.TryParse(name, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out _))
            {
                continue;
            }

            int amount = bareDefault;
            if (i + 1 < parts.Length && int.TryParse(parts[i + 1], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int n))
            {
                amount = n;
                i++;
            }

            if (!IsPageCounterName(name))
            {
                list.Add((name, amount));
            }
        }

        return list;
    }

    // The content of a margin box as markup: text is escaped, and element() inserts the markup of a running element.
    private string EvaluateMarginContent(string raw, int pageIndex, string? quotes, MarginBoxStyle? box = null, PageStyle? pageStyle = null)
    {
        SortedDictionary<string, int>? boxCounters = null;
        string[]? pairs = ParseQuotePairs(quotes);
        int depth = 0;
        if (!_contentCache.TryGetValue(raw, out ContentList? cv))
        {
            cv = ContentList.Parse(raw);
            if (_contentCache.Count < 1024)
            {
                _contentCache[raw] = cv;
            }
        }

        var sb = new StringBuilder();
        foreach (GeneratedItem it in cv.Items)
        {
            if (sb.Length > (1 << 14))
            {
                break;
            }

            switch (it.Kind)
            {
                case GeneratedItemKind.Text:
                    sb.Append(Escape(it.A));
                    break;
                case GeneratedItemKind.Counters when !IsPageCounterName(it.A):
                case GeneratedItemKind.Counter when !IsPageCounterName(it.A):
                    boxCounters ??= BoxCounters(pageIndex, box, pageStyle);
                    CounterStyles.Append(sb, boxCounters.GetValueOrDefault(it.A, 0), it.Kind == GeneratedItemKind.Counter ? it.B : it.C);
                    break;
                case GeneratedItemKind.Counter:
                case GeneratedItemKind.Counters:
                    if (it.A.Equals("page", StringComparison.OrdinalIgnoreCase))
                    {
                        CounterStyles.Append(sb, PageCounter(pageIndex), it.Kind == GeneratedItemKind.Counter ? it.B : it.C);
                    }
                    else if (it.A.Equals("pages", StringComparison.OrdinalIgnoreCase))
                    {
                        CounterStyles.Append(sb, _pages.Length, it.Kind == GeneratedItemKind.Counter ? it.B : it.C);
                    }

                    break;
                case GeneratedItemKind.StringRef:
                    sb.Append(Escape(Lookup(_strings, it.A, it.B, pageIndex)));
                    break;
                case GeneratedItemKind.ElementRef:
                    _usedRunning = true;
                    sb.Append(Lookup(_running, it.A, it.B, pageIndex));
                    break;
                case GeneratedItemKind.OpenQuote:
                    AppendQuote(sb, pairs, depth, false);
                    depth++;
                    break;
                case GeneratedItemKind.CloseQuote:
                    // CSS2 section 12.3.1: a close-quote at depth 0 leaves the depth at 0 and draws nothing.
                    if (depth > 0)
                    {
                        depth--;
                        AppendQuote(sb, pairs, depth, true);
                    }

                    break;
                case GeneratedItemKind.Leader:
                    sb.Append(' ');
                    break;
            }
        }

        return sb.ToString();
    }

    // Generated Content 3 section 3: the strings of quotes: [<string> <string>]+ ; null for auto, an empty array for none.
    private static string[]? ParseQuotePairs(string? raw)
    {
        if (raw is null || raw.Trim().Equals("auto", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var list = new List<string>();
        int i = 0;
        while (i < raw.Length && list.Count < 64)
        {
            char q = raw[i];
            if (q != '"' && q != '\'')
            {
                i++;
                continue;
            }

            var sb = new StringBuilder();
            i++;
            while (i < raw.Length && raw[i] != q)
            {
                if (raw[i] == '\\' && i + 1 < raw.Length)
                {
                    i++;
                }

                sb.Append(raw[i]);
                i++;
            }

            i++;
            list.Add(sb.ToString());
        }

        return list.Count >= 2 && (list.Count & 1) == 0 ? list.ToArray() : (raw.Trim().Equals("none", StringComparison.OrdinalIgnoreCase) ? [] : null);
    }

    private static void AppendQuote(StringBuilder sb, string[]? pairs, int depth, bool close)
    {
        if (pairs is null)
        {
            sb.Append(QuoteMarks.Get(string.Empty, depth, close));
        }
        else if (pairs.Length > 0)
        {
            int pair = Math.Min(depth, (pairs.Length / 2) - 1);
            sb.Append(pairs[(pair * 2) + (close ? 1 : 0)]);
        }
    }

    // GCPM 3 §2.2 and §3.2: the value string(name, keyword) or element(name, keyword) takes on a page.
    private static string Lookup(Dictionary<string, List<StringEntry>> entries, string name, string keyword, int page)
    {
        if (!entries.TryGetValue(name, out List<StringEntry>? list))
        {
            return string.Empty;
        }

        // Entries are in document order, so pages never decrease: the last entry before this page is the carried-in value.
        string carried = string.Empty;
        int firstOn = -1, lastOn = -1;
        for (int i = 0; i < list.Count; i++)
        {
            StringEntry e = list[i];
            if (e.Page < page)
            {
                carried = e.Value;
            }
            else if (e.Page == page)
            {
                if (firstOn < 0)
                {
                    firstOn = i;
                }

                lastOn = i;
            }
            else
            {
                break;
            }
        }

        switch (keyword)
        {
            case "start":
                return firstOn >= 0 && list[firstOn].AtTop ? list[firstOn].Value : carried;
            case "last":
                return lastOn >= 0 ? list[lastOn].Value : carried;
            case "first-except":
                return firstOn >= 0 ? string.Empty : carried;
            default:
                return firstOn >= 0 ? list[firstOn].Value : carried;
        }
    }

    private DisplayList RenderLayer(PageStyle style, string?[] texts, int pageIndex, CancellationToken ct)
    {
        PageGeometry g = style.Geometry;
        RectF[] rects = ComputeBoxRects(style, texts, pageIndex, ct);
        string prelude = Prelude(style, pageIndex);
        var sb = new StringBuilder(prelude);
        sb.Append("<div class=\"orpg\">");
        if (style.BoxCss.Length > 0)
        {
            // The page box: its border and padding sit inside the margins; the page area is what is left.
            sb.Append("<div class=\"orbox\" style=\"left:").Append(Px(g.MarginLeft - g.InsetLeft)).Append(";top:").Append(Px(g.MarginTop - g.InsetTop))
                .Append(";width:").Append(Px(g.Width - (g.MarginLeft - g.InsetLeft) - (g.MarginRight - g.InsetRight)))
                .Append(";height:").Append(Px(g.Height - (g.MarginTop - g.InsetTop) - (g.MarginBottom - g.InsetBottom))).Append(';').Append(Attr(style.BoxCss)).Append(Attr(_canvasCss)).Append("\"></div>");
        }

        for (int b = 0; b < 16; b++)
        {
            if (texts[b] is null || rects[b].IsEmpty)
            {
                continue;
            }

            MarginBoxStyle mb = style.Boxes[b]!;
            string vertical = (mb.VerticalAlign ?? DefaultVerticalAlign[b]) switch { "top" => "flex-start", "bottom" => "flex-end", _ => "center" };
            sb.Append("<div class=\"ormb\" style=\"left:").Append(Px(rects[b].X)).Append(";top:").Append(Px(rects[b].Y))
                .Append(";width:").Append(Px(rects[b].Width)).Append(";height:").Append(Px(rects[b].Height))
                .Append(";justify-content:").Append(vertical).Append(";text-align:").Append(DefaultTextAlign[b]).Append(';')
                .Append(Attr(mb.Css)).Append("\"><div>").Append(texts[b]!).Append("</div></div>");
        }

        sb.Append("</div></body></html>");
        HtmlPage page = HtmlPage.CreateForLayer(sb.ToString(), LayerOptions(g.Width, g.Height), PageCounter(pageIndex), _pages.Length, ct);
        var list = new DisplayList();
        new Painter().Paint(page.Fragments, list, new PaintOptions(g.Width, g.Height) { Scroll = page.Scroll, Images = _options.Images, Fonts = _options.Fonts, DevicePixelRatio = 1, BaseUrl = _options.BaseUrl }, ct);
        return list;
    }

    private HtmlPageOptions LayerOptions(double w, double h) => new(_options.Fonts)
    {
        ViewportWidth = Math.Max(1, w),
        ViewportHeight = Math.Max(1, h),
        BaseUrl = _options.BaseUrl,
        StylesheetBytes = _options.Resources,
        Replaced = _options.Replaced,
        Images = _options.Images,
        DevicePixelRatio = 1,
        Layout = _options.Layout,
        ScriptingEnabled = _options.ScriptingEnabled,
        HostRunsScripts = _options.HostRunsScripts,
        Environment = _options.Environment,
        PrintMedia = true,
    };

    // The shared head of a layer document: the web fonts of the content, the root's text properties, and the page context's own.
    private string Prelude(PageStyle style, int pageIndex)
    {
        var sb = new StringBuilder("<!DOCTYPE html><html><head><meta charset=\"utf-8\"><style>");
        sb.Append(_fontFaceCss);
        sb.Append(_authorCss);
        sb.Append("html,body{margin:0;padding:0;background:transparent}");
        sb.Append(".orbox{position:absolute;box-sizing:border-box;margin:0;border:0 solid;background:transparent;color:inherit}.orpg{margin:0;padding:0;border:0;position:relative;overflow:hidden;box-sizing:border-box;width:").Append(Px(style.Geometry.Width)).Append(";height:").Append(Px(style.Geometry.Height)).Append(';');
        sb.Append(_rootCss);

        sb.Append(Attr(style.Css));
        sb.Append("}.ormb{margin:0;padding:0;border:0;position:absolute;box-sizing:border-box;display:flex;flex-direction:column}</style></head><body>");
        return sb.ToString();
    }

    private static readonly string[] InheritedRootProperties = ["font-family", "font-size", "font-weight", "font-style", "line-height", "color", "direction"];

    // Style attribute and <style> text must not be able to close their container.
    private static string Attr(string css) => css.Replace("&", "&amp;", StringComparison.Ordinal).Replace("\"", "&quot;", StringComparison.Ordinal).Replace("<", "&lt;", StringComparison.Ordinal);

    private static string Escape(string text) => text.Replace("&", "&amp;", StringComparison.Ordinal).Replace("<", "&lt;", StringComparison.Ordinal).Replace(">", "&gt;", StringComparison.Ordinal);

    private static string Px(double v) => v.ToString("0.####", CultureInfo.InvariantCulture) + "px";

    // ---- CSS Paged Media 3 §4.2 and §5.3: where the margin boxes go and how big they are ----

    // Resolves a length of a margin box against a basis; null when absent, auto or not a length.
    private static double? Len(string? raw, double basis) =>
        raw is not null && PageRuleSet.TryParseLength(raw, 16, basis, out double px) ? px : null;

    // A margin: absent is zero, auto is null.
    private static double? MarginOf(string? raw, double basis) =>
        raw is null ? 0 : raw.Trim().Equals("auto", StringComparison.OrdinalIgnoreCase) ? null : Len(raw, basis) ?? 0;

    /// <summary>
    /// Paged Media 3 §5.3.3, the fixed dimension of a margin box: <c>margin-start + border + padding + size + margin-end = avail</c>.
    /// Auto margins become zero when the box does not fit; a fully specified box is over-constrained and the margin at
    /// <paramref name="ignoreStart"/> is dropped in favour of the equality; an auto size absorbs the rest; two auto margins are equal.
    /// </summary>
    internal static void ResolveFixed(double avail, double borderPadding, double? size, double? marginStart, double? marginEnd, bool ignoreStart, out double offset, out double borderBoxSize) =>
        ResolveFixed(avail, borderPadding, size, marginStart, marginEnd, ignoreStart, 0, 0, 0, out offset, out borderBoxSize);

    /// <summary>
    /// As the other overload, then Paged Media 3 section 7.6: <paramref name="safety"/> (1 clamp, 2 add) raises the start margin by
    /// <paramref name="safeStart"/> and the end margin by <paramref name="safeEnd"/>, the insets of the sides that face the sheet's edge. An
    /// auto size, or an auto margin, takes up what the raised margins leave.
    /// </summary>
    internal static void ResolveFixed(double avail, double borderPadding, double? size, double? marginStart, double? marginEnd, bool ignoreStart, double safeStart, double safeEnd, int safety, out double offset, out double borderBoxSize)
    {
        bool autoStart = marginStart is null || (size is not null && marginEnd is not null && ignoreStart);
        bool autoEnd = marginEnd is null || (size is not null && marginStart is not null && !ignoreStart);
        ResolveFixedCore(avail, borderPadding, size, marginStart, marginEnd, ignoreStart, out offset, out borderBoxSize);
        if (safety == 0 || (safeStart <= 0 && safeEnd <= 0))
        {
            return;
        }

        double Raise(double m, double inset) => inset <= 0 ? m : safety == 2 ? m + inset : Math.Max(m, inset);
        double ms = Raise(offset, safeStart), me = Raise(avail - offset - borderBoxSize, safeEnd);
        if (size is null)
        {
            offset = ms;
            borderBoxSize = Math.Max(borderPadding, avail - ms - me);
            return;
        }

        double room = Math.Max(0, avail - borderBoxSize);
        if (autoStart && autoEnd)
        {
            if (safeStart > 0)
            {
                ms = Math.Min(ms, room);
                me = room - ms;
            }
            else
            {
                me = Math.Min(me, room);
                ms = room - me;
            }
        }
        else if (autoEnd)
        {
            me = Math.Max(0, avail - borderBoxSize - ms);
        }
        else if (autoStart)
        {
            ms = Math.Max(0, avail - borderBoxSize - me);
        }

        offset = ms;
    }

    private static void ResolveFixedCore(double avail, double borderPadding, double? size, double? marginStart, double? marginEnd, bool ignoreStart, out double offset, out double borderBoxSize)
    {
        double sum = borderPadding + (size ?? 0) + (marginStart ?? 0) + (marginEnd ?? 0);
        if (sum > avail)
        {
            marginStart ??= 0;
            marginEnd ??= 0;
        }

        if (size is not null && marginStart is not null && marginEnd is not null)
        {
            if (ignoreStart)
            {
                marginStart = null;
            }
            else
            {
                marginEnd = null;
            }
        }

        double s;
        if (size is null)
        {
            marginStart ??= 0;
            marginEnd ??= 0;
            s = Math.Max(0, avail - borderPadding - marginStart.Value - marginEnd.Value);
        }
        else
        {
            s = size.Value;
            if (marginStart is null && marginEnd is null)
            {
                marginStart = marginEnd = (avail - borderPadding - s) / 2;
            }
            else if (marginStart is null)
            {
                marginStart = avail - borderPadding - s - marginEnd!.Value;
            }
        }

        offset = marginStart ?? (avail - borderPadding - s - (marginEnd ?? 0));
        borderBoxSize = borderPadding + s;
    }

    private RectF[] ComputeBoxRects(PageStyle style, string?[] texts, int pageIndex, CancellationToken ct)
    {
        PageGeometry g = style.Geometry.WithoutInsets();
        var rects = new RectF[16];
        double w = g.Width, h = g.Height;

        // Corners: the rectangle where two margins meet; both dimensions follow the fixed-dimension rules.
        (int Box, double X, double Y, double W, double H)[] corners =
        [
            (0, 0, 0, g.MarginLeft, g.MarginTop),
            (4, w - g.MarginRight, 0, g.MarginRight, g.MarginTop),
            (8, w - g.MarginRight, h - g.MarginBottom, g.MarginRight, g.MarginBottom),
            (12, 0, h - g.MarginBottom, g.MarginLeft, g.MarginBottom),
        ];
        foreach ((int box, double cx, double cy, double cw, double ch) in corners)
        {
            if (texts[box] is null || !(cw > 0) || !(ch > 0))
            {
                continue;
            }

            MarginBoxStyle mb = style.Boxes[box]!;
            double? cwSize = Len(mb.Width, cw);
            double? cmL = MarginOf(mb.Margin[3], cw), cmR = MarginOf(mb.Margin[1], cw);
            if (IsContentKeyword(mb.Width))
            {
                cwSize = ContentSize(style, texts, pageIndex, box, mb.Width!, mb.BoxH, cw - mb.BoxH - (cmL ?? 0) - (cmR ?? 0), ct);
            }

            double inset = _rules.SafeInsetFor(g.Width, g.Height);
            ResolveFixed(cw, mb.BoxH, cwSize, cmL, cmR, box is 0 or 12, box is 0 or 12 ? inset : 0, box is 4 or 8 ? inset : 0, mb.Safety, out double ox, out double bw);
            double? chSize = Len(mb.Height, ch);
            if (IsContentKeyword(mb.Height))
            {
                // The height a keyword gives is that of the text wrapped to the width the box ended up with.
                chSize = Math.Max(0, ProbeBox(style, texts, pageIndex, box, "width:" + Px(bw) + ";height:max-content", ct).H - mb.BoxV);
            }

            ResolveFixed(ch, mb.BoxV, chSize, MarginOf(mb.Margin[0], ch), MarginOf(mb.Margin[2], ch), box is 0 or 4, box is 0 or 4 ? inset : 0, box is 8 or 12 ? inset : 0, mb.Safety, out double oy, out double bh);
            if (bw > 0 && bh > 0)
            {
                rects[box] = new RectF((float)(cx + ox), (float)(cy + oy), (float)bw, (float)bh);
            }
        }

        // Sides: top and bottom run left to right, the sides top to bottom. Bottom boxes are listed right to left in BoxNames, so a side's
        // three slots (start, middle, end) map to box indices below.
        var sides = new (bool Horizontal, double Fixed, double Avail, double Origin, double Cross, bool IgnoreStart)[]
        {
            (true, g.MarginTop, g.ContentWidth, g.MarginLeft, 0, true),
            (true, g.MarginBottom, g.ContentWidth, g.MarginLeft, h - g.MarginBottom, false),
            (false, g.MarginRight, g.ContentHeight, g.MarginTop, w - g.MarginRight, false),
            (false, g.MarginLeft, g.ContentHeight, g.MarginTop, 0, true),
        };
        int[][] slots = [[1, 2, 3], [11, 10, 9], [5, 6, 7], [15, 14, 13]];

        // The cross dimension first: a side box wraps its text to its own width, so the measurement needs it.
        var crossOff = new double[16];
        var crossSize = new double[16];
        var crossKeyword = new string?[16];
        bool anyGenerated = false;
        for (int s = 0; s < 4; s++)
        {
            for (int k = 0; k < 3; k++)
            {
                int bi = slots[s][k];
                if (texts[bi] is null)
                {
                    continue;
                }

                anyGenerated = true;
                MarginBoxStyle mb = style.Boxes[bi]!;
                (string? size, string? min, string? max, double bp, string? m0, string? m1) = sides[s].Horizontal
                    ? (mb.Height, mb.MinHeight, mb.MaxHeight, mb.BoxV, mb.Margin[0], mb.Margin[2])
                    : (mb.Width, mb.MinWidth, mb.MaxWidth, mb.BoxH, mb.Margin[3], mb.Margin[1]);
                double fx = sides[s].Fixed;
                double? mS = MarginOf(m0, fx), mE = MarginOf(m1, fx);
                double? sz = Len(size, fx);
                if (IsContentKeyword(size))
                {
                    if (sides[s].Horizontal)
                    {
                        // The height of a top or bottom box depends on the width it gets, which is not known yet: it is resolved after the widths.
                        crossKeyword[bi] = size;
                    }
                    else
                    {
                        sz = ContentSize(style, texts, pageIndex, bi, size!, bp, fx - bp - (mS ?? 0) - (mE ?? 0), ct);
                    }
                }

                // Paged Media 3 section 7.6: the margin that faces the sheet's edge (top for top boxes, left for left boxes, and so on).
                double sheetInset = _rules.SafeInsetFor(g.Width, g.Height);
                double safeStart = s is 0 or 3 ? sheetInset : 0, safeEnd = s is 1 or 2 ? sheetInset : 0;
                ResolveFixed(fx, bp, sz, mS, mE, sides[s].IgnoreStart, safeStart, safeEnd, mb.Safety, out double off, out double bb);
                // min-height / max-height (or the widths of side boxes) clamp the content size and the equality is solved again.
                if (Len(max, fx) is { } mx && bb - bp > mx)
                {
                    ResolveFixed(fx, bp, mx, mS, mE, sides[s].IgnoreStart, safeStart, safeEnd, mb.Safety, out off, out bb);
                }

                if (Len(min, fx) is { } mn && bb - bp < mn)
                {
                    ResolveFixed(fx, bp, mn, mS, mE, sides[s].IgnoreStart, safeStart, safeEnd, mb.Safety, out off, out bb);
                }

                crossOff[bi] = off;
                crossSize[bi] = Math.Max(0, bb);
            }
        }

        if (!anyGenerated)
        {
            return rects;
        }

        // Content sizes of the boxes whose main size is auto.
        var maxContent = new double[16];
        var minContent = new double[16];
        bool needMeasure = false;
        for (int s = 0; s < 4 && !needMeasure; s++)
        {
            for (int k = 0; k < 3; k++)
            {
                int bi = slots[s][k];
                MarginBoxStyle? mb = style.Boxes[bi];
                if (texts[bi] is not null && mb is not null && (sides[s].Horizontal ? mb.Width : mb.Height) is null ||
                    texts[bi] is not null && mb is not null && (sides[s].Horizontal ? mb.MinWidth ?? mb.MaxWidth : mb.MinHeight ?? mb.MaxHeight) is not null)
                {
                    needMeasure = true;
                    break;
                }
            }
        }

        if (needMeasure)
        {
            Measure(style, texts, pageIndex, slots, [true, true, false, false], crossSize, maxContent, minContent, ct);
        }

        for (int s = 0; s < 4; s++)
        {
            double avail = sides[s].Avail;
            var gen = new bool[3];
            var auto = new bool[3];
            var oMin = new double[3];
            var oMax = new double[3];
            var oFix = new double[3];
            var ov = new double?[3];
            var bpMain = new double[3];
            var mS = new double[3];
            var mE = new double[3];
            var cmin = new double?[3];
            var cmax = new double?[3];
            double?[] declared = new double?[3];
            for (int k = 0; k < 3; k++)
            {
                int bi = slots[s][k];
                if (texts[bi] is null)
                {
                    continue;
                }

                gen[k] = true;
                MarginBoxStyle mb = style.Boxes[bi]!;
                bool hz = sides[s].Horizontal;
                bpMain[k] = hz ? mb.BoxH : mb.BoxV;
                mS[k] = MarginOf(hz ? mb.Margin[3] : mb.Margin[0], avail) ?? 0;
                mE[k] = MarginOf(hz ? mb.Margin[1] : mb.Margin[2], avail) ?? 0;
                string? mainRaw = hz ? mb.Width : mb.Height;
                declared[k] = Len(mainRaw, avail);
                if (hz && IsContentKeyword(mainRaw))
                {
                    declared[k] = ContentSize(style, texts, pageIndex, bi, mainRaw!, bpMain[k], avail - bpMain[k] - mS[k] - mE[k], ct);
                }
                cmin[k] = Len(hz ? mb.MinWidth : mb.MinHeight, avail);
                cmax[k] = Len(hz ? mb.MaxWidth : mb.MaxHeight, avail);
                oMin[k] = minContent[bi] + mS[k] + mE[k];
                oMax[k] = maxContent[bi] + mS[k] + mE[k];
            }

            var outer = new double[3];
            void Solve()
            {
                for (int k = 0; k < 3; k++)
                {
                    double? size = ov[k] ?? declared[k];
                    auto[k] = size is null;
                    oFix[k] = (size ?? 0) + bpMain[k] + mS[k] + mE[k];
                }

                Distribute(avail, gen, auto, oMin, oMax, oFix, outer);
            }

            // §5.3.2.3: a used width over max-width is resolved again with max-width as the width; then one under min-width with min-width.
            bool Clamp(bool upper)
            {
                bool changed = false;
                for (int k = 0; k < 3; k++)
                {
                    double content = outer[k] - mS[k] - mE[k] - bpMain[k];
                    double? lim = upper ? cmax[k] : cmin[k];
                    if (gen[k] && lim is { } l && (upper ? content > l : content < l))
                    {
                        ov[k] = l;
                        changed = true;
                    }
                }

                return changed;
            }

            Solve();
            if (Clamp(true))
            {
                Solve();
            }

            if (Clamp(false))
            {
                Solve();
            }

            double[] pos = [0, (avail - outer[1]) / 2, avail - outer[2]];
            for (int k = 0; k < 3; k++)
            {
                int bi = slots[s][k];
                double ext = outer[k] - mS[k] - mE[k];
                if (gen[k] && ext > 0 && crossKeyword[bi] is not null)
                {
                    // A top or bottom box's height keyword: the text wrapped to the box's width.
                    MarginBoxStyle kb = style.Boxes[bi]!;
                    double fxs = sides[s].Fixed;
                    double hgt = Math.Max(0, ProbeBox(style, texts, pageIndex, bi, "width:" + Px(ext) + ";height:max-content", ct).H - kb.BoxV);
                    ResolveFixed(fxs, kb.BoxV, hgt, MarginOf(kb.Margin[0], fxs), MarginOf(kb.Margin[2], fxs), sides[s].IgnoreStart, s is 0 ? _rules.SafeInsetFor(g.Width, g.Height) : 0, s is 1 ? _rules.SafeInsetFor(g.Width, g.Height) : 0, kb.Safety, out double koff, out double kbb);
                    crossOff[bi] = koff;
                    crossSize[bi] = Math.Max(0, kbb);
                }

                if (!gen[k] || !(ext > 0) || !(crossSize[bi] > 0))
                {
                    continue;
                }

                double along = sides[s].Origin + pos[k] + mS[k];
                double across = sides[s].Cross + crossOff[bi];
                rects[bi] = sides[s].Horizontal
                    ? new RectF((float)along, (float)across, (float)ext, (float)crossSize[bi])
                    : new RectF((float)across, (float)along, (float)crossSize[bi], (float)ext);
            }
        }

        return rects;
    }

    private static bool IsContentKeyword(string? raw) =>
        raw is not null && (raw.StartsWith("max-content", StringComparison.OrdinalIgnoreCase) || raw.StartsWith("min-content", StringComparison.OrdinalIgnoreCase) || raw.StartsWith("fit-content", StringComparison.OrdinalIgnoreCase));

    // CSS Sizing 3: the content-box size a sizing keyword gives, from the box's max- and min-content sizes and the room it has (fit-content
    // is the max-content size, but no larger than the room and no smaller than the min-content size).
    private static double KeywordSize(string raw, double maxContent, double minContent, double room) =>
        raw.StartsWith("max-content", StringComparison.OrdinalIgnoreCase) ? maxContent
        : raw.StartsWith("min-content", StringComparison.OrdinalIgnoreCase) ? minContent
        : Math.Max(minContent, Math.Min(maxContent, room));

    // The content-box size along one axis that a sizing keyword gives a margin box (see KeywordSize), measured by laying the box out alone.
    private double ContentSize(PageStyle style, string?[] texts, int pageIndex, int bi, string keyword, double borderPadding, double room, CancellationToken ct)
    {
        (double mxW, _) = ProbeBox(style, texts, pageIndex, bi, "width:max-content", ct);
        (double mnW, _) = ProbeBox(style, texts, pageIndex, bi, "width:min-content", ct);
        return Math.Max(0, KeywordSize(keyword, mxW - borderPadding, mnW - borderPadding, room));
    }

    // The border-box size of one margin box laid out alone with the given size declarations (for example "width:max-content").
    private (double W, double H) ProbeBox(PageStyle style, string?[] texts, int pageIndex, int bi, string sizeCss, CancellationToken ct)
    {
        MarginBoxStyle mb = style.Boxes[bi]!;
        var sb = new StringBuilder(Prelude(style, pageIndex));
        sb.Append("<div class=\"orpg\"><div id=\"p\" style=\"position:absolute;left:0;top:0;box-sizing:border-box;").Append(sizeCss)
            .Append(";text-align:").Append(DefaultTextAlign[bi]).Append(';').Append(Attr(mb.Css)).Append("\">").Append(texts[bi]!).Append("</div></div></body></html>");
        PageGeometry g = style.Geometry.WithoutInsets();
        HtmlPage probe = HtmlPage.CreateForLayer(sb.ToString(), LayerOptions(g.Width, g.Height), PageCounter(pageIndex), _pages.Length, ct);
        Node n = probe.Document.GetElementById("p");
        return !n.IsNull && probe.Fragments.TryGetBorderBox(n, out Rect r) ? (r.Width, r.Height) : (0, 0);
    }

    // Min- and max-content main extents (border box) of each box with a generated text: widths of top and bottom boxes, and for side boxes
    // the height when wrapped to the box's width, which is the same for both.
    private void Measure(PageStyle style, string?[] texts, int pageIndex, int[][] slots, bool[] horizontal, double[] crossSize, double[] maxContent, double[] minContent, CancellationToken ct)
    {
        var sb = new StringBuilder(Prelude(style, pageIndex));
        sb.Append("<div class=\"orpg\">");
        for (int s = 0; s < 4; s++)
        {
            for (int k = 0; k < 3; k++)
            {
                int bi = slots[s][k];
                if (texts[bi] is null)
                {
                    continue;
                }

                MarginBoxStyle mb = style.Boxes[bi]!;
                string id = bi.ToString(CultureInfo.InvariantCulture);
                string[] sizes = horizontal[s] ? ["width:max-content", "width:min-content"] : ["width:" + Px(crossSize[bi]) + ";height:max-content", "width:" + Px(crossSize[bi]) + ";height:min-content"];
                for (int v = 0; v < 2; v++)
                {
                    sb.Append("<div id=\"").Append(v == 0 ? 'm' : 'n').Append(id).Append("\" style=\"position:absolute;left:0;top:0;box-sizing:border-box;").Append(sizes[v])
                        .Append(";text-align:").Append(DefaultTextAlign[bi]).Append(';').Append(Attr(mb.Css)).Append("\">").Append(texts[bi]!).Append("</div>");
                }
            }
        }

        sb.Append("</div></body></html>");
        PageGeometry g = style.Geometry.WithoutInsets();
        HtmlPage probe = HtmlPage.CreateForLayer(sb.ToString(), LayerOptions(g.Width, g.Height), PageCounter(pageIndex), _pages.Length, ct);
        for (int s = 0; s < 4; s++)
        {
            for (int k = 0; k < 3; k++)
            {
                int bi = slots[s][k];
                if (texts[bi] is null)
                {
                    continue;
                }

                string id = bi.ToString(CultureInfo.InvariantCulture);
                Node n = probe.Document.GetElementById("m" + id);
                if (!n.IsNull && probe.Fragments.TryGetBorderBox(n, out Rect r))
                {
                    maxContent[bi] = horizontal[s] ? r.Width : r.Height;
                }

                Node n2 = probe.Document.GetElementById("n" + id);
                if (!n2.IsNull && probe.Fragments.TryGetBorderBox(n2, out Rect r2))
                {
                    minContent[bi] = horizontal[s] ? r2.Width : r2.Height;
                }
            }
        }
    }

    /// <summary>
    /// Paged Media 3 §5.3.2.2: shares <paramref name="avail"/> among the three boxes of a side (start, middle, end), in outer extents
    /// (margins included). Boxes with a size keep it. With a middle box, its extent comes from sharing against an imaginary box twice
    /// the larger of the other two, which keeps it centred, and each auto side box then takes half of what is left. Without one, two
    /// auto boxes share by max-content when the space is enough, else by min-content, else shrink in proportion to min-content.
    /// </summary>
    internal static void Distribute(double avail, bool[] gen, bool[] auto, double[] outerMin, double[] outerMax, double[] fixedOuter, double[] outer)
    {
        outer[0] = outer[1] = outer[2] = 0;
        for (int k = 0; k < 3; k++)
        {
            if (gen[k] && !auto[k])
            {
                outer[k] = fixedOuter[k];
            }
        }

        if (gen[1])
        {
            if (auto[1])
            {
                // Each side box is doubled and shared against the middle box on its own; the larger doubled extent decides, and the
                // middle box takes the extent that sharing gave it (the reading that centres the middle box and overflows least). A
                // side box with a size does not flex: its double is fixed and the middle box gets what is left.
                Doubled(avail, gen, auto, outerMin, outerMax, fixedOuter, 0, out double bLeft, out double dLeft);
                Doubled(avail, gen, auto, outerMin, outerMax, fixedOuter, 2, out double bRight, out double dRight);
                outer[1] = dRight > dLeft ? bRight : bLeft;
            }

            double side = (avail - outer[1]) / 2;
            if (gen[0] && auto[0])
            {
                outer[0] = side;
            }

            if (gen[2] && auto[2])
            {
                outer[2] = side;
            }

            return;
        }

        bool aAuto = gen[0] && auto[0], cAuto = gen[2] && auto[2];
        if (aAuto && cAuto)
        {
            Share(avail, outerMin[0], outerMax[0], outerMin[2], outerMax[2], out outer[0], out outer[2]);
        }
        else if (aAuto)
        {
            outer[0] = avail - outer[2];
        }
        else if (cAuto)
        {
            outer[2] = avail - outer[0];
        }
    }

    private static void Doubled(double avail, bool[] gen, bool[] auto, double[] outerMin, double[] outerMax, double[] fixedOuter, int side, out double bExt, out double dExt)
    {
        if (gen[side] && !auto[side])
        {
            dExt = 2 * fixedOuter[side];
            bExt = Math.Max(0, avail - dExt);
            return;
        }

        double mn = gen[side] ? outerMin[side] : 0, mx = gen[side] ? outerMax[side] : 0;
        Share(avail, outerMin[1], outerMax[1], 2 * mn, 2 * mx, out bExt, out dExt, 2);
    }

    private static void Share(double avail, double minA, double maxA, double minB, double maxB, out double a, out double b, double zeroWeightB = 1)
    {
        double baseA, baseB, space, fa, fb;
        if (maxA + maxB < avail)
        {
            baseA = maxA;
            baseB = maxB;
            space = avail - maxA - maxB;
            fa = maxA;
            fb = maxB;
        }
        else if (minA + minB < avail)
        {
            baseA = minA;
            baseB = minB;
            space = avail - minA - minB;
            fa = maxA - minA;
            fb = maxB - minB;
        }
        else
        {
            baseA = minA;
            baseB = minB;
            space = avail - minA - minB;
            fa = minA;
            fb = minB;
        }

        double sum = fa + fb;
        if (!(sum > 0))
        {
            fa = 1;
            fb = zeroWeightB;
            sum = fa + fb;
        }

        a = baseA + (space * fa / sum);
        b = baseB + (space * fb / sum);
    }
}
