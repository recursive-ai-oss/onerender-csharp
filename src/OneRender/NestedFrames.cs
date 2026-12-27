using RecursiveAI.OneHtml.Css;
using OneRender.Layout;
using OneRender.Painting;
using OneRender.Style;
using OneRender.Tree;

namespace OneRender;

/// <summary>
/// The documents shown inside the page's <c>iframe</c>, <c>object</c> and <c>embed</c> elements (HTML Standard §4.8.5 to §4.8.7, rendering
/// §15.4.1). Each one is a page of its own: its viewport and media-query size are the element's content box, it keeps its own scroll state
/// and scrollbars, and it is painted into the page's display list inside that box. They are made when the page is first painted at a given
/// size, from the document the host's resolver supplies (the engine never fetches), and kept while the element's address and size stay.
/// </summary>
internal sealed class NestedFrames
{
    // A document can contain itself through its own frame; nesting stops here, and the number of frames of one page is bounded too.
    private const int MaxDepth = 4;
    private const int MaxFramesPerPage = 64;

    // Pages from the host's IFrameHost nest deeper; the bound ends a chain of pages that lead back to each other.
    internal const int MaxHostDepth = 10;
    private const double MaxViewport = 100_000;

    private Func<HtmlPageOptions> _options;
    private Func<RecursiveAI.OneHtml.Document?> _document;
    private int _depth;

    // Whether the embedding page is interactive: its frames then take input and run their own animations, on the clock of the embedding page.
    internal bool Interactive { get; init; }

    private double _now;
    private readonly Dictionary<int, Entry> _entries = [];

    // The interactive pages that show in elements, the engine's own and the host's, by element; what changes in one shows in the page around it.
    private readonly Dictionary<int, Interaction.InteractivePage> _livePages = [];

    // CSS Sizing 4 §5.3.1: the internal layout intrinsic size the host reported for an element's document, by element; NaN for no size.
    private const int MaxHostSizes = 4096;
    private readonly Dictionary<int, (double Width, double Height)> _hostSizes = [];

    internal bool TryGetHostSize(int source, bool width, out double size)
    {
        size = double.NaN;
        if (_hostSizes.Count != 0 && _hostSizes.TryGetValue(source, out (double Width, double Height) kept))
        {
            size = width ? kept.Width : kept.Height;
        }

        return !double.IsNaN(size);
    }

    // True when what is kept for the element changed.
    internal bool SetHostSize(int source, double width, double height)
    {
        bool had = _hostSizes.TryGetValue(source, out (double Width, double Height) kept);
        if (double.IsNaN(width) && double.IsNaN(height))
        {
            return had && _hostSizes.Remove(source);
        }

        if (had ? kept.Width.Equals(width) && kept.Height.Equals(height) : _hostSizes.Count >= MaxHostSizes)
        {
            return false;
        }

        _hostSizes[source] = (width, height);
        return true;
    }

    internal Dictionary<int, Interaction.InteractivePage> LivePages => _livePages;

    // The options of the embedding page and its document (null for a page built from a styled tree, which has no markup), read when a frame is made.
    internal NestedFrames(Func<HtmlPageOptions> options, Func<RecursiveAI.OneHtml.Document?> document, int depth)
    {
        _options = options;
        _document = document;
        _depth = depth;
    }

    // Layout asks for frame heights before the page object exists; once it does, the options and document are read from it.
    internal void Bind(Func<HtmlPageOptions> options, Func<RecursiveAI.OneHtml.Document?> document)
    {
        _options = options;
        _document = document;
    }

    private sealed class Entry
    {
        public int Generation;
        public string? Src;
        public string? SrcDoc;
        public bool NoScroll;
        public bool Dark;
        public double Width;
        public double Height;
        public HtmlPage? Page;
        public Interaction.HitTester? Hits;

        // Set when the embedding page takes input: the document is then an interactive page of its own, and Page is read from it each time.
        public Interaction.InteractivePage? Live;
    }

    /// <summary>
    /// CSS Sizing 4 section 6: the height of the document shown in the element when it is laid out at <paramref name="width"/> and has opted in
    /// with <c>&lt;meta name="responsive-embedded-sizing"&gt;</c> in its head; false when there is no document or it has not opted in.
    /// </summary>
    internal bool TryGetContentHeight(StyledNode node, double width, out double height)
    {
        height = 0;
        // Layout does not ask the host: it reports the sizes of the frames it runs itself (SetHostSize).
        if (_options().FrameHost is not null || TryGetHostSize(node.SourceIndex, width: false, out _)
            || !Resolve(node, width, 150, false, out HtmlPage? page, out _, out _) || page is null || !OptsIn(page.Document, _options().BaseUrl, page.Options.BaseUrl))
        {
            return false;
        }

        height = Math.Ceiling(Math.Max(0, page.Fragments.OverflowOf(0).Bottom));
        return true;
    }

    // HTML, the responsive-embedded-sizing meta name: a meta element in the head whose content is "allow-origins=" and a source list that
    // names the embedding document's origin. Without it nothing of the embedded document's size reaches the page around it.
    private static bool OptsIn(RecursiveAI.OneHtml.Document document, string? embedder, string? embedded)
    {
        RecursiveAI.OneHtml.Node root = document.DocumentElement;
        if (root.IsNull)
        {
            return false;
        }

        for (RecursiveAI.OneHtml.Node head = root.FirstChild; !head.IsNull; head = head.NextSibling)
        {
            if (!head.IsElement || !head.LocalName.Equals("head", StringComparison.Ordinal))
            {
                continue;
            }

            int seen = 0;
            for (RecursiveAI.OneHtml.Node m = head.FirstChild; !m.IsNull && seen < 4096; m = m.NextSibling, seen++)
            {
                if (m.IsElement && m.LocalName.Equals("meta", StringComparison.Ordinal)
                    && string.Equals(m.GetAttribute("name"), "responsive-embedded-sizing", StringComparison.OrdinalIgnoreCase)
                    && AllowOrigins.Permits(m.GetAttribute("content"), embedder, embedded))
                {
                    return true;
                }
            }

            return false;
        }

        return false;
    }

    // A document belongs to its element, which keeps its index in the document however often the page is built again. An element of a tree
    // built without a document is named by its styled node (negative, so the two never meet).
    private static int KeyOf(StyledNode node, out int generation)
    {
        int source = node.SourceIndex;
        generation = source >= 0 ? 0 : node.Generation;
        return source >= 0 ? source : ~node.Index;
    }

    // The embedding document's nodes were numbered anew. The documents of elements that are gone, or in <paramref name="left"/> (old
    // numbers), end: a frame removed from the document loads again when it is put back (HTML, the iframe element's removing steps).
    internal void Renumber(ReadOnlySpan<int> oldToNew, HashSet<int>? left)
    {
        // The engine's own documents that do not come along end here; the host's pages are the host's to end.
        foreach (KeyValuePair<int, Entry> pair in _entries)
        {
            if (pair.Key >= 0 && (pair.Key >= oldToNew.Length || oldToNew[pair.Key] < 0 || left?.Contains(pair.Key) == true))
            {
                pair.Value.Live?.Dispose();
            }
        }

        Renumber(_entries, oldToNew, left);
        Renumber(_livePages, oldToNew, left);
        Renumber(_hostSizes, oldToNew, left);
    }

    // Forgets the engine's own document for an element and lets go of what it holds outside the page, such as media players.
    private bool Drop(int key)
    {
        if (!_entries.Remove(key, out Entry? entry))
        {
            return false;
        }

        entry.Live?.Dispose();
        return true;
    }

    // The page that embeds these is disposed: their media players and listeners go too. They keep their last frame, as it does.
    internal void DisposeDocuments()
    {
        foreach (KeyValuePair<int, Entry> pair in _entries)
        {
            pair.Value.Live?.Dispose();
        }
    }

    // Lets go of every nested page: the engine's own documents end as when their element leaves, the host's pages are only forgotten. The next
    // paint asks for them again.
    internal void Release()
    {
        DisposeDocuments();
        _entries.Clear();
        _livePages.Clear();
    }

    // A disposed page keeps the last frame of its own documents, but no hold on the pages that showed in it.
    internal void ForgetLivePages() => _livePages.Clear();

    // Whether a page is still the one shown in some element. Past the bound on registered pages the answer for a host's page is the caller's to find.
    internal bool Holds(Interaction.InteractivePage page)
    {
        foreach (KeyValuePair<int, Interaction.InteractivePage> pair in _livePages)
        {
            if (ReferenceEquals(pair.Value, page))
            {
                return true;
            }
        }

        foreach (KeyValuePair<int, Entry> pair in _entries)
        {
            if (ReferenceEquals(pair.Value.Live, page))
            {
                return true;
            }
        }

        return false;
    }

    internal bool Full => _livePages.Count >= MaxFramesPerPage;

    // For a page built from a styled tree, whose elements are named by their node: drops the documents of the nodes that left the tree.
    internal void ReleaseDetached(StyledTree tree)
    {
        if (_entries.Count == 0)
        {
            return;
        }

        List<int>? gone = null;
        foreach (KeyValuePair<int, Entry> pair in _entries)
        {
            int index = ~pair.Key;
            if (pair.Key < 0 && (tree.GenerationOf(index) != pair.Value.Generation || !tree.IsAttached(index)))
            {
                (gone ??= []).Add(pair.Key);
            }
        }

        if (gone is not null)
        {
            foreach (int key in gone)
            {
                Drop(key);
                _livePages.Remove(key);
            }
        }
    }

    // The same without new numbers, for elements taken out and put back where they were. True when a document ended.
    internal bool Forget(HashSet<int> left)
    {
        bool any = false;
        foreach (int source in left)
        {
            any |= Drop(source);
            any |= _livePages.Remove(source);
            any |= _hostSizes.Remove(source);
        }

        return any;
    }

    private static void Renumber<T>(Dictionary<int, T> map, ReadOnlySpan<int> oldToNew, HashSet<int>? left)
    {
        if (map.Count == 0)
        {
            return;
        }

        var old = new List<KeyValuePair<int, T>>(map);
        map.Clear();
        foreach ((int key, T value) in old)
        {
            if (key < 0)
            {
                map[key] = value;
            }
            else if (key < oldToNew.Length && oldToNew[key] >= 0 && left?.Contains(key) != true)
            {
                map[oldToNew[key]] = value;
            }
        }
    }

    /// <summary>The page shown in the element, laid out for the given content box; false when the element shows no HTML document.</summary>
    // The srcdoc attribute, as the string kept from the last look when it still says the same, so that asking again allocates nothing.
    private static string? SrcDocOf(RecursiveAI.OneHtml.Node element, string? kept)
    {
        foreach (var a in element.Attributes)
        {
            if (a.LocalName == "srcdoc")
            {
                return kept is not null && a.Value.SequenceEqual(kept) ? kept : a.Value.ToString();
            }
        }

        return null;
    }

    internal bool TryGet(StyledNode node, double width, double height, out HtmlPage? page) => Resolve(node, width, height, true, out page, out _, out _);

    /// <summary>The same, with the interactive page that holds the document when there is one.</summary>
    internal bool TryGet(StyledNode node, double width, double height, out HtmlPage? page, out Interaction.InteractivePage? live) =>
        Resolve(node, width, height, true, out page, out live, out _);

    // The host's page for the element when it has one, else the engine's own document: "live" when input reaches it, "entry" for the engine's own.
    private bool Resolve(StyledNode node, double width, double height, bool askHost, out HtmlPage? page, out Interaction.InteractivePage? live, out Entry? entry)
    {
        page = null;
        live = null;
        entry = null;
        if (!(width > 0) || !(height > 0))
        {
            return false;
        }

        width = Math.Min(width, MaxViewport);
        height = Math.Min(height, MaxViewport);
        string? src = node.ReplacedSource;
        string? srcDoc = null;
        bool noScroll = false;
        int source = node.SourceIndex;
        int key = KeyOf(node, out int generation);
        if (source >= 0 && _document() is { } document && document.GetNode(source) is { IsNull: false } element)
        {
            if (askHost && _depth < MaxHostDepth && element.LocalName is "iframe" or "object" or "embed" && _options().FrameHost is { } host
                && host.TryGetFrame(element, width, height, out Interaction.InteractivePage hosted) && hosted is not null
                && !ReferenceEquals(hosted.Page.NestedFrames, this))
            {
                Drop(key); // the engine's own document for the element, if it had one, is over
                page = hosted.Page;
                page.NestedFrames._depth = _depth + 1;
                live = hosted;
                if (_livePages.ContainsKey(key) || _livePages.Count < MaxFramesPerPage)
                {
                    _livePages[key] = hosted;
                }

                return true;
            }

            if (element.LocalName.Equals("iframe", StringComparison.Ordinal))
            {
                srcDoc = SrcDocOf(element, _entries.GetValueOrDefault(key)?.SrcDoc);
                // HTML Standard §15.4.1: scrolling="no" (the legacy attribute) turns the frame's scrolling mechanism off.
                noScroll = string.Equals(element.GetAttribute("scrolling")?.Trim(), "no", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(element.GetAttribute("scrolling")?.Trim(), "noscroll", StringComparison.OrdinalIgnoreCase);
            }
        }

        // CSS Color Adjust 1 section 2.2: the document inside prefers the color scheme the embedding element uses.
        // An element whose color-scheme is normal has no preference of its own, so the embedding document's root decides.
        StyledTree tree = node.Tree!;
        ref readonly Style.ComputedValues cv = ref tree.Styles[tree.StyleOf(node.Index)];
        bool dark = cv.DarkScheme;
        if (cv.ColorScheme == ColorSchemes.Normal)
        {
            int root = node.Index;
            for (int p = tree.ParentOf(root); p >= 0; p = tree.ParentOf(p))
            {
                root = p;
            }

            dark = tree.Styles[tree.StyleOf(root)].DarkScheme;
        }

        if (_depth >= MaxDepth || (srcDoc is null && string.IsNullOrWhiteSpace(src)))
        {
            return false;
        }

        if (_entries.TryGetValue(key, out Entry? e) && e.Generation == generation && e.Width == width && e.Height == height
            && e.NoScroll == noScroll && e.Dark == dark && string.Equals(e.Src, src, StringComparison.Ordinal) && string.Equals(e.SrcDoc, srcDoc, StringComparison.Ordinal))
        {
            live = e.Live;
            entry = e;
            page = live is not null ? live.Page : e.Page;
            return page is not null;
        }

        if (e is null)
        {
            if (_entries.Count >= MaxFramesPerPage)
            {
                return false;
            }

            e = new Entry();
            _entries[key] = e;
        }

        e.Generation = generation;
        e.Src = src;
        e.SrcDoc = srcDoc;
        e.NoScroll = noScroll;
        e.Dark = dark;
        e.Width = width;
        e.Height = height;
        e.Live?.Dispose(); // the document shown before is over
        e.Page = Make(src, srcDoc, noScroll, dark, width, height, out e.Live);
        e.Hits = null;
        live = e.Live;
        entry = e;
        page = e.Page;
        if (live is not null)
        {
            _livePages[key] = live;
        }
        else
        {
            _livePages.Remove(key);
        }

        return page is not null;
    }

    /// <summary>
    /// Gives the frames that exist the embedding page's new <c>env()</c> values: an interactive frame follows in place (its state carries over), any other is dropped
    /// and made again when asked for. True when a frame's content may look different.
    /// </summary>
    internal bool ApplyEnvironment(RecursiveAI.OneHtml.Css.EnvironmentValues environment, CancellationToken cancellationToken)
    {
        bool changed = false;
        List<int>? drop = null;
        foreach (KeyValuePair<int, Entry> pair in _entries)
        {
            if (pair.Value.Live is { } live)
            {
                changed |= live.SetEnvironment(environment, cancellationToken) != Interaction.InputOutcome.None;
            }
            else if (pair.Value.Page is not null)
            {
                (drop ??= []).Add(pair.Key);
                changed = true;
            }
        }

        if (drop is not null)
        {
            foreach (int key in drop)
            {
                Drop(key);
                _livePages.Remove(key);
            }
        }

        return changed;
    }

    /// <summary>The page shown in the element and a hit tester over it, for a content box of the given size.</summary>
    internal bool TryGetHits(StyledNode node, double width, double height, out HtmlPage? page, out Interaction.HitTester? hits)
    {
        hits = null;
        if (!Resolve(node, width, height, true, out page, out Interaction.InteractivePage? live, out Entry? e) || page is null)
        {
            return false;
        }

        // An interactive frame keeps its own hit tester, which follows its restyles.
        hits = live is not null ? live.Hits : e!.Hits ??= new Interaction.HitTester(page.Fragments, page.Scroll, Math.Min(width, MaxViewport), Math.Min(height, MaxViewport));
        return true;
    }

    /// <summary>The interactive page shown in the element for a content box of the given size; false when the embedding page is not interactive or the element shows no document.</summary>
    internal bool TryGetLive(StyledNode node, double width, double height, out Interaction.InteractivePage? live)
    {
        live = null;
        return Interactive && Resolve(node, width, height, true, out _, out live, out _) && live is not null;
    }

    /// <summary>The interactive page already made for the element, whatever its size; false when there is none.</summary>
    internal bool TryFindLive(StyledNode node, out Interaction.InteractivePage? live)
    {
        live = _entries.TryGetValue(KeyOf(node, out int generation), out Entry? e) && e.Generation == generation ? e.Live : null;
        return live is not null;
    }

    /// <summary>
    /// Forgets the documents of the frames whose address is <paramref name="address"/> (every frame when null), so the next paint asks the
    /// host's resolver again. Frames inside the frames that stay are asked too. True when any frame was forgotten.
    /// </summary>
    internal bool Reload(string? address)
    {
        string? wanted = address is null ? null : Normalize(_options().BaseUrl, address);
        bool any = false;
        List<int>? gone = null;
        foreach (KeyValuePair<int, Entry> kv in _entries)
        {
            Entry e = kv.Value;
            bool match = wanted is null || (e.Src is not null && string.Equals(Normalize(_options().BaseUrl, e.Src), wanted, StringComparison.Ordinal));
            if (match)
            {
                (gone ??= []).Add(kv.Key);
            }
            else if (e.Live is { } live)
            {
                any |= live.ReloadFrames(address) != Interaction.InputOutcome.None;
            }
        }

        if (gone is not null)
        {
            foreach (int key in gone)
            {
                Drop(key);
                _livePages.Remove(key);
            }

            any = true;
        }

        return any;
    }

    // An address as the resolver sees it: absolute, without the fragment.
    private static string Normalize(string? baseUrl, string address)
    {
        address = address.Trim();
        int hash = address.IndexOf('#', StringComparison.Ordinal);
        if (hash >= 0 && !address.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
        {
            address = address[..hash];
        }

        return address.StartsWith("data:", StringComparison.OrdinalIgnoreCase) ? address : ResourceAddress.Resolve(baseUrl, address);
    }

    /// <summary>Lets every nested document ask again for the font files it waits for; true when one of them changed.</summary>
    internal bool FontArrived(CancellationToken cancellationToken)
    {
        bool changed = false;
        foreach (KeyValuePair<int, Entry> kv in _entries)
        {
            if (kv.Value.Live is { } live)
            {
                changed |= live.FontArrived(cancellationToken) != Interaction.InputOutcome.None;
            }
        }

        return changed;
    }

    // Tells the nested documents that a block period ended; true when one of them has more text to paint.
    internal bool FontBlockEnded(CancellationToken cancellationToken)
    {
        bool changed = false;
        foreach (KeyValuePair<int, Entry> kv in _entries)
        {
            if (kv.Value.Live is { } live)
            {
                changed |= live.FontBlockEnded(cancellationToken) != Interaction.InputOutcome.None;
            }
        }

        return changed;
    }

    /// <summary>True while a nested document still changes over time.</summary>
    internal bool IsAnimating
    {
        get
        {
            foreach (KeyValuePair<int, Entry> kv in _entries)
            {
                if (kv.Value.Live is { IsAnimating: true })
                {
                    return true;
                }
            }

            return false;
        }
    }

    /// <summary>Moves the animations of every nested document to the time; the outcomes are merged.</summary>
    internal Interaction.InputOutcome Advance(double nowMs, CancellationToken cancellationToken)
    {
        _now = Math.Max(_now, nowMs);
        Interaction.InputOutcome outcome = Interaction.InputOutcome.None;
        foreach (KeyValuePair<int, Entry> kv in _entries)
        {
            if (kv.Value.Live is { } live)
            {
                outcome |= live.Advance(nowMs, cancellationToken);
            }
        }

        return outcome;
    }

    private HtmlPage? Make(string? src, string? srcDoc, bool noScroll, bool dark, double width, double height, out Interaction.InteractivePage? live)
    {
        live = null;
        HtmlPageOptions parent = _options();
        string? html;
        string? fragment = null;
        string? baseUrl = parent.BaseUrl;
        if (srcDoc is not null)
        {
            // HTML Standard §4.8.5: srcdoc is the document's source; its base URL is the embedder's.
            html = srcDoc;
        }
        else
        {
            string address = src!.Trim();
            int hash = address.IndexOf('#', StringComparison.Ordinal);
            if (hash >= 0 && !address.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
            {
                fragment = address[(hash + 1)..];
                address = address[..hash];
            }

            if (address.Length == 0 || address.StartsWith("about:", StringComparison.OrdinalIgnoreCase))
            {
                return null;
            }

            html = null;
            if (address.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
            {
                if (!IsHtmlDataUrl(address))
                {
                    return null;
                }

                byte[]? bytes = ResourceAddress.DecodeDataUrl(address, 4 << 20);
                if (bytes is not null && LooksLikeHtml(bytes))
                {
                    html = System.Text.Encoding.UTF8.GetString(bytes);
                }
            }
            else
            {
                string absolute = ResourceAddress.Resolve(parent.BaseUrl, address);
                if (parent.Replaced is { } resolver && resolver.TryGetDocument(absolute, out string? text) && text is not null)
                {
                    html = text;
                    baseUrl = absolute;
                }
            }

            if (html is null)
            {
                return null;
            }
        }

        var resources = new DocumentHostLookups(baseUrl, parent.Images, parent.Replaced, nested: true);
        var options = new HtmlPageOptions(Text.TextFontProvider.ForNestedDocument(parent.Fonts))
        {
            ViewportWidth = Math.Max(1, width),
            ViewportHeight = Math.Max(1, height),
            BaseUrl = baseUrl,
            StylesheetBytes = parent.StylesheetBytes,
            FontPending = parent.FontPending,
            FontBlocking = parent.FontBlocking,
            StylesheetEncodingLabel = parent.StylesheetEncodingLabel,
            Replaced = parent.Replaced is null ? null : resources,
            Images = parent.Images is null ? null : resources,
            DevicePixelRatio = parent.DevicePixelRatio,
            Scrollbars = noScroll ? ScrollbarMode.Hidden : parent.Scrollbars,
            UserAgentStyles = parent.UserAgentStyles,
            PrintMedia = parent.PrintMedia,
            PrefersReducedMotion = parent.PrefersReducedMotion,
            PrefersDarkColorScheme = dark,
            Media = parent.Media is null ? null : parent.Media with { ColorScheme = dark ? PrefersColorScheme.Dark : PrefersColorScheme.Light },
            Environment = parent.Environment,
            SystemColors = parent.SystemColors,
            AnimationTime = parent.AnimationTime,
            SvgGeometry = parent.SvgGeometry,
            FrameDepth = _depth + 1,
            HostRunsFrames = parent.HostRunsFrames,
        };
        if (!string.IsNullOrEmpty(fragment))
        {
            // HTML Standard section 7.4.6 (scroll to the fragment): the document opens scrolled to the element the fragment names, aligned to the top
            // of the scrollport with the element's scroll-margin and the container's scroll-padding, and snapped where scroll-snap-align asks.
            var interactive = Interaction.InteractivePage.Create(html, options, new Interaction.InteractionOptions { AnimationStartTime = _now });
            RecursiveAI.OneHtml.Node target = interactive.Page.Document.GetElementById(Uri.UnescapeDataString(fragment));
            if (!target.IsNull)
            {
                interactive.ScrollToFragment(target);
            }

            if (Interactive)
            {
                live = interactive;
            }

            return interactive.Page;
        }

        if (Interactive)
        {
            live = Interaction.InteractivePage.Create(html, options, new Interaction.InteractionOptions { AnimationStartTime = _now });
            return live.Page;
        }

        return HtmlPage.Create(html, options);
    }

    // A data: address shows a document only for an HTML media type; images (SVG included) are drawn as images.
    private static bool IsHtmlDataUrl(string address)
    {
        ReadOnlySpan<char> head = address.AsSpan(5);
        int end = head.IndexOfAny(';', ',');
        ReadOnlySpan<char> mime = (end < 0 ? head : head[..end]).Trim();
        return mime.Equals("text/html", StringComparison.OrdinalIgnoreCase) || mime.Equals("application/xhtml+xml", StringComparison.OrdinalIgnoreCase);
    }

    // A resource that is not text a document can be: the magic numbers of the image formats the host decodes.
    internal static bool LooksLikeHtml(ReadOnlySpan<byte> b)
    {
        if (b.Length >= 4 && ((b[0] == 0x89 && b[1] == 'P') || (b[0] == 0xFF && b[1] == 0xD8) || (b[0] == 'G' && b[1] == 'I' && b[2] == 'F')
            || (b[0] == 'R' && b[1] == 'I' && b[2] == 'F' && b[3] == 'F') || (b[0] == 'B' && b[1] == 'M')))
        {
            return false;
        }

        foreach (byte c in b)
        {
            if (c == 0)
            {
                return false;
            }
        }

        return true;
    }
}
