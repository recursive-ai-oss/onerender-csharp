using OneRender.Interaction;
using OneRender.Layout;
using OneRender.Painting;
using OneRender.Style;
using OneRender.Text;
using OneRender.Tree;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Css;

namespace OneRender;

/// <summary>What <see cref="HtmlPage.Create(string, HtmlPageOptions, CancellationToken)"/> needs to turn HTML into a laid-out page.</summary>
public sealed class HtmlPageOptions
{
    /// <summary>Creates options with the required font provider.</summary>
    /// <param name="fonts">Chooses the faces text is shaped with.</param>
    /// <exception cref="ArgumentNullException"><paramref name="fonts"/> is null.</exception>
    public HtmlPageOptions(IFontProvider fonts)
    {
        ArgumentNullException.ThrowIfNull(fonts);
        Fonts = fonts;
    }

    /// <summary>Chooses the faces text is shaped with.</summary>
    public IFontProvider Fonts { get; }

    /// <summary>Layout viewport width in CSS px, at least 1. Default 800.</summary>
    public double ViewportWidth { get; init; } = 800;

    /// <summary>Layout viewport height in CSS px, at least 1. Default 600. Media queries and viewport units see it.</summary>
    public double ViewportHeight { get; init; } = 600;

    /// <summary>The address the document is deemed to have; relative references in the document resolve against it. Null for none.</summary>
    public string? BaseUrl { get; init; }

    /// <summary>
    /// Returns the bytes of a linked or imported style sheet for an absolute address, or null when the host does not have it.
    /// The engine never fetches anything. Null means no sheet is available.
    /// </summary>
    public Func<string, byte[]?>? StylesheetBytes { get; init; }

    /// <summary>
    /// Asked when <see cref="StylesheetBytes"/> returns null for the file of an <c>@font-face</c> rule, with the same address: true means the
    /// file is not there yet. The face then stays loading (CSS Font Loading 3 section 2), text is set in the next family, and
    /// <see cref="Interaction.InteractivePage.FontArrived"/> asks for it again. Null (the default) means a missing file has failed.
    /// </summary>
    public Func<string, bool>? FontPending { get; init; }

    /// <summary>
    /// Asked about a file <see cref="FontPending"/> said is not there yet, with its address and the <c>font-display</c> of its rule: true
    /// while the block period of its font download timer lasts (CSS Fonts 4 section 4.9). Text that would come from it is then laid out in
    /// the fallback and not painted: glyphs, their shadows and emphasis marks; decorations, backgrounds and borders are. The engine has no
    /// clock, so the host measures the period from when it began the download (3 seconds is recommended for <c>block</c> and <c>auto</c>,
    /// 100 ms or less for <c>fallback</c> and <c>optional</c>; <c>swap</c> has none and is not asked) and calls
    /// <see cref="Interaction.InteractivePage.FontBlockEnded"/> when an answer turns false. Only an
    /// <see cref="Interaction.InteractivePage"/> asks; documents are rendered with all their text. Null (the default) paints the fallback
    /// at once.
    /// </summary>
    public Func<string, FontDisplay, bool>? FontBlocking { get; init; }

    /// <summary>
    /// Returns the <c>charset</c> of the transport's <c>Content-Type</c> for a sheet returned by <see cref="StylesheetBytes"/>, or null when there is none.
    /// Per CSS Syntax 3 §3.2 that label decides how the bytes are decoded ahead of an <c>@charset</c> rule and a byte order mark;
    /// without it the sheet's own <c>@charset</c>, then UTF-8, decide. Null (the default) gives no sheet a label.
    /// </summary>
    public Func<string, string?>? StylesheetEncodingLabel { get; init; }

    /// <summary>Tells the engine the natural size of replaced content such as images; null means unknown.</summary>
    public IResourceResolver? Replaced { get; init; }

    /// <summary>Supplies the images that <c>url()</c> values and <c>img</c> elements refer to when painting; null means every image is missing (a diagnostic each).</summary>
    public IImageSource? Images { get; init; }

    /// <summary>
    /// Measures the elements of inline svg documents with the code that draws them (see <see cref="ISvgGeometry"/>). Null (the default) estimates
    /// their boxes from the shapes and the font size.
    /// </summary>
    public ISvgGeometry? SvgGeometry { get; init; }

    /// <summary>Device pixels per CSS px, used to snap box edges to whole device pixels when painting. Default 1.</summary>
    public double DevicePixelRatio { get; init; } = 1;

    /// <summary>
    /// Whether scroll containers and the viewport get scrollbars: <see cref="ScrollbarMode.Classic"/> (the default) keeps a gutter of 15 px
    /// (10 px for <c>scrollbar-width: thin</c>) for each bar and paints a track and a thumb in it, as a desktop browser does;
    /// <see cref="ScrollbarMode.Hidden"/> gives boxes no bars and no space. A page rendered for print (<see cref="PrintMedia"/>) never has bars.
    /// </summary>
    public ScrollbarMode Scrollbars { get; init; } = ScrollbarMode.Classic;

    // How deep inside other documents this page is shown (0 for a top-level page); bounds nesting.
    internal int FrameDepth { get; init; }

    /// <summary>The host's source of the pages shown in <c>iframe</c>, <c>object</c> and <c>embed</c> elements, asked before <c>srcdoc</c> and
    /// <c>IResourceResolver.TryGetDocument</c>; null (the default) for none. Nested documents the engine makes itself do not ask it.</summary>
    public IFrameHost? FrameHost { get; init; }

    // True with a frame host, and in the documents the engine makes inside such a page, which do not ask the frame host themselves.
    internal bool HostRunsFrames
    {
        get => field || FrameHost is not null;
        init;
    }

    internal ScrollbarMode EffectiveScrollbars => PrintMedia ? ScrollbarMode.Hidden : Scrollbars;

    /// <summary>
    /// Whether the document is rendered as if scripting were enabled. Default true: a <c>canvas</c> is a replaced element sized by its <c>width</c> and
    /// <c>height</c> attributes (the engine draws no canvas content). False renders it as with scripting disabled (HTML §15.4.2): a <c>canvas</c> is an
    /// unknown inline element and its fallback content is shown.
    /// </summary>
    public bool ScriptingEnabled { get; init; } = true;

    /// <summary>
    /// Whether the host runs the document's scripts. Default false, as the engine runs none: a <c>noscript</c> element is drawn like any other,
    /// so the fallback content of a page that expects scripts shows. True makes <c>noscript</c> <c>display: none !important</c> (HTML §15.3.1).
    /// It also sets the <c>scripting</c> media feature: <c>enabled</c> when true, <c>none</c> otherwise, whatever <see cref="Media"/> says.
    /// </summary>
    public bool HostRunsScripts { get; init; }

    /// <summary>
    /// Which links the user has visited, from the first style pass: they paint with their <c>:visited</c> colors (HTML Standard 4.16.3,
    /// Selectors 4 section 8). Asked about <c>a</c> and <c>area</c> elements with an <c>href</c>; resolve the address against the page's base URL.
    /// The same privacy rules apply as for <see cref="Interaction.InteractivePage.SetVisitedLinks"/>, which replaces this later: only colors change, and
    /// queries, layout and hit testing answer as if no link were visited. The function must be deterministic between two calls of
    /// <see cref="Interaction.InteractivePage.SetVisitedLinks"/>. Documents inside frames are not asked. Default null: no link is visited.
    /// </summary>
    public Func<Node, bool>? VisitedLinks { get; init; }

    /// <summary>The layout to run; null uses <see cref="BlockLayoutEngine"/>.</summary>
    public ILayoutEngine? Layout { get; init; }

    /// <summary>Whether the user agent style sheet applies. Default true.</summary>
    public bool UserAgentStyles { get; init; } = true;

    // The size media queries see when it is not the layout viewport (print: the default page area, whatever @page size says).
    internal double? MediaWidth { get; init; }

    internal double? MediaHeight { get; init; }

    // Paged output of a document whose root is vertical cuts the root's flow in its own frame, so the layout leaves the root unturned.
    internal bool DeferRootFlowMap { get; init; }

    // Tests set it to have the reference an in-place pass over new container sizes is compared with.
    internal bool BuildAgainForContainers { get; init; }

    // Paged output whose pages differ in width: per box index, how much wider or narrower than the layout width the page a box starts on is.
    internal double[]? PageWidthDeltas { get; set; }

    /// <summary>Whether media queries see the <c>print</c> media type instead of <c>screen</c> (CSS Media Queries 5 §2.3). Default false.</summary>
    public bool PrintMedia { get; init; }

    // Set once by InteractivePage.LockInitialContainingBlock, and kept by every copy of the options.
    internal (double Width, double Height)? LockedIcb { get; set; }

    /// <summary>
    /// The value of the <c>prefers-reduced-motion</c> media feature: true for <c>reduce</c>, false (the default) for <c>no-preference</c>.
    /// The engine does not switch animations off by itself; a style sheet that wants less motion says so in a media query.
    /// </summary>
    public bool PrefersReducedMotion { get; init; }

    /// <summary>
    /// The value of the <c>prefers-color-scheme</c> media feature: true for <c>dark</c>, false (the default) for <c>light</c>. It also decides which scheme
    /// a <c>color-scheme</c> that lists both <c>light</c> and <c>dark</c> uses (CSS Color Adjust 1 §2.2). A page that sets no <c>color-scheme</c> stays light.
    /// </summary>
    public bool PrefersDarkColorScheme { get; init; }

    /// <summary>
    /// The host's media environment: the user-preference and interaction features of Media Queries 5 (<c>prefers-color-scheme</c>, <c>prefers-reduced-motion</c>,
    /// <c>prefers-reduced-transparency</c>, <c>prefers-reduced-data</c>, <c>prefers-contrast</c>, <c>forced-colors</c>, <c>hover</c>, <c>any-hover</c>, <c>pointer</c>,
    /// <c>any-pointer</c>, <c>color</c>) as OneHtml's <see cref="MediaFeatures"/>. Null (the default) uses <see cref="PrefersReducedMotion"/> and
    /// <see cref="PrefersDarkColorScheme"/> and the defaults of <see cref="MediaFeatures"/> for the rest: a light scheme, no preferences, a fine pointer that can hover.
    /// When set, it replaces those two properties. The size, ratio and media type in it are ignored: the viewport options, <see cref="DevicePixelRatio"/> and
    /// <see cref="PrintMedia"/> decide them. <c>ForcedColors</c> true also forces the page's colors to the system colors (CSS Color Adjust 1 §3.1), so pair it with
    /// <see cref="SystemColors"/> holding the palette the host enforces.
    /// </summary>
    public MediaFeatures? Media { get; init; }

    /// <summary>
    /// The pointing devices the host has, as a set, answering <c>any-pointer</c> and <c>any-hover</c> over what <see cref="Media"/> says about them (Media Queries 4 §5.3
    /// and §5.4): a mouse and a touchscreen together are <see cref="InputDevices.MouseAndTouch"/>. Null (the default) leaves them to <see cref="Media"/>. A page with no
    /// <see cref="PointerKinds.Fine"/> device gets the small resize handle.
    /// </summary>
    public InputDevices? InputDevices { get; init; }

    /// <summary>
    /// The values the host gives <c>env()</c> (CSS Environment Variables 1): the safe-area insets of a notch or rounded corners, the inset of an on-screen keyboard
    /// and the title bar area of a window with its controls overlaid. Values are CSS text such as <c>24px</c>, set with <see cref="EnvironmentValues.With(string, string)"/>.
    /// The default is the engine's own (insets of 0). The first style, layout and paint use them; <see cref="Interaction.InteractivePage.SetEnvironment"/> changes them later.
    /// A frame inside the page gets the same values.
    /// </summary>
    public EnvironmentValues Environment { get; init; } = EnvironmentValues.Default;

    /// <summary>
    /// The host's values for the CSS system colors (CSS Color 4 §6.2), including <c>AccentColor</c> and <c>AccentColorText</c> and, under forced colors, the enforced palette.
    /// Null (the default) uses the engine's own colors. See <see cref="SystemColorPalette"/>.
    /// </summary>
    public SystemColorPalette? SystemColors { get; init; }

    /// <summary>
    /// Whether text areas and boxes with <c>resize</c> draw a resize handle and can be resized by dragging it. Default true. Set false for a host
    /// whose platform shows none and offers no way to resize: iOS Safari draws no handle on a text area or on a box with <c>resize: both</c>
    /// (captured in the iOS simulator), where Chrome for Android draws a small one. A page with no fine pointer otherwise gets the small handle.
    /// </summary>
    public bool ResizeHandles { get; init; } = true;

    /// <summary>
    /// How unstyled form controls look. Default <see cref="Forms.FormTheme.Desktop"/>. A host on a phone sets the theme of the phone's browser so
    /// that controls the author did not style look like the ones the user knows from there. Author styles and <c>appearance: none</c> win.
    /// </summary>
    public Forms.FormTheme FormTheme { get; init; }

    // Resize handles are drawn and grabbed unless the host turned them off, or the theme is the iOS one (Safari draws none).
    internal bool HandlesResize => ResizeHandles && FormTheme != Forms.FormTheme.Ios;

    // Safari on iOS paints a page that asks for the dark scheme on black, where Chrome's canvas is #121212; the host's own colors win.
    private static readonly SystemColorPalette IosColors = SystemColorPalette.Default.With("Canvas", 0xFFFFFFFF, 0xFF000000);

    internal SystemColorPalette? EffectiveSystemColors => SystemColors ?? (FormTheme == Forms.FormTheme.Ios ? IosColors : null);

    // What the options say about the color scheme and forced colors, whichever of the two ways the host gave them.
    internal bool DarkScheme => Media is { } m ? m.ColorScheme == PrefersColorScheme.Dark : PrefersDarkColorScheme;

    internal bool HasFinePointer => InputDevices is { } d ? (d.Pointers & PointerKinds.Fine) != 0 : Media is not { } m || (m.AnyPointers & PointerCapabilities.Fine) != 0;

    internal bool ForcedColors => Media is { } m && m.ForcedColors;

    /// <summary>
    /// For a page rendered once (image or PDF): the time, in milliseconds on the animation clock, at which CSS animations and transitions
    /// are sampled. Animations start at time 0, so this is how far into them the picture is. Null (the default) renders the page without
    /// animations, as the cascade gives it. An <see cref="Interaction.InteractivePage"/> always runs animations and takes its time from the host.
    /// </summary>
    public double? AnimationTime { get; init; }

    // Tests lower it: reaching the real limit takes hundreds of megabytes.
    internal int KeyframeBlockLimit { get; init; } = Animation.AnimationController.MaxKeyframeBlocksHeld;

    // The same options with the document's own base address (HTML Standard, the base element) and image lookups that resolve against it.
    internal HtmlPageOptions WithBase(string baseUrl, IImageSource? images, IResourceResolver? replaced) => new(Fonts)
    {
        ViewportWidth = ViewportWidth,
        ViewportHeight = ViewportHeight,
        BaseUrl = baseUrl,
        StylesheetBytes = StylesheetBytes,
        FontPending = FontPending,
        FontBlocking = FontBlocking,
        StylesheetEncodingLabel = StylesheetEncodingLabel,
        Replaced = replaced,
        Images = images,
        DevicePixelRatio = DevicePixelRatio,
        Layout = Layout,
        UserAgentStyles = UserAgentStyles,
        PrintMedia = PrintMedia,
        LockedIcb = LockedIcb,
        DeferRootFlowMap = DeferRootFlowMap,
        PageWidthDeltas = PageWidthDeltas,
        Scrollbars = Scrollbars,
        PrefersReducedMotion = PrefersReducedMotion,
        PrefersDarkColorScheme = PrefersDarkColorScheme,
        Media = Media,
        InputDevices = InputDevices,
        Environment = Environment,
        SystemColors = SystemColors,
        AnimationTime = AnimationTime,
        SvgGeometry = SvgGeometry,
        FormTheme = FormTheme,
        FrameDepth = FrameDepth,
        FrameHost = FrameHost,
        HostRunsFrames = HostRunsFrames,
        VisitedLinks = VisitedLinks,
        ScriptingEnabled = ScriptingEnabled,
        HostRunsScripts = HostRunsScripts,
        MediaWidth = MediaWidth,
        MediaHeight = MediaHeight,
        BuildAgainForContainers = BuildAgainForContainers,
        ResizeHandles = ResizeHandles,
        KeyframeBlockLimit = KeyframeBlockLimit,
    };

    // The same options with other env() values.
    internal HtmlPageOptions WithEnvironmentValues(EnvironmentValues environment, bool? hostRunsScripts = null) => new(Fonts)
    {
        ViewportWidth = ViewportWidth,
        ViewportHeight = ViewportHeight,
        BaseUrl = BaseUrl,
        StylesheetBytes = StylesheetBytes,
        FontPending = FontPending,
        FontBlocking = FontBlocking,
        StylesheetEncodingLabel = StylesheetEncodingLabel,
        Replaced = Replaced,
        Images = Images,
        DevicePixelRatio = DevicePixelRatio,
        Layout = Layout,
        UserAgentStyles = UserAgentStyles,
        PrintMedia = PrintMedia,
        LockedIcb = LockedIcb,
        Scrollbars = Scrollbars,
        ScriptingEnabled = ScriptingEnabled,
        HostRunsScripts = hostRunsScripts ?? HostRunsScripts,
        PrefersReducedMotion = PrefersReducedMotion,
        PrefersDarkColorScheme = PrefersDarkColorScheme,
        Media = Media,
        InputDevices = InputDevices,
        Environment = environment,
        SystemColors = SystemColors,
        AnimationTime = AnimationTime,
        SvgGeometry = SvgGeometry,
        FormTheme = FormTheme,
        FrameDepth = FrameDepth,
        FrameHost = FrameHost,
        HostRunsFrames = HostRunsFrames,
        VisitedLinks = VisitedLinks,
    };

    // The same options for another viewport and device pixel ratio; every other setting is carried over.
    // With `replaceEnvironment`, `media` and `colors` (either may be null) replace the host's environment.
    internal HtmlPageOptions WithViewport(double width, double height, double devicePixelRatio, MediaFeatures? media = null, SystemColorPalette? colors = null, bool replaceEnvironment = false) => new(Fonts)
    {
        ViewportWidth = width,
        ViewportHeight = height,
        BaseUrl = BaseUrl,
        StylesheetBytes = StylesheetBytes,
        FontPending = FontPending,
        FontBlocking = FontBlocking,
        StylesheetEncodingLabel = StylesheetEncodingLabel,
        Replaced = Replaced,
        Images = Images,
        DevicePixelRatio = devicePixelRatio,
        Layout = Layout,
        UserAgentStyles = UserAgentStyles,
        PrintMedia = PrintMedia,
        LockedIcb = LockedIcb,
        Scrollbars = Scrollbars,
        ScriptingEnabled = ScriptingEnabled,
        HostRunsScripts = HostRunsScripts,
        PrefersReducedMotion = PrefersReducedMotion,
        PrefersDarkColorScheme = PrefersDarkColorScheme,
        Media = replaceEnvironment ? media : Media,
        InputDevices = replaceEnvironment ? null : InputDevices,
        Environment = Environment,
        SystemColors = replaceEnvironment ? colors : SystemColors,
        AnimationTime = AnimationTime,
        SvgGeometry = SvgGeometry,
        FormTheme = FormTheme,
        FrameDepth = FrameDepth,
        FrameHost = FrameHost,
        HostRunsFrames = HostRunsFrames,
        VisitedLinks = VisitedLinks,
    };
}

/// <summary>
/// HTML in, fragment tree and display list out: the engine's whole pipeline behind one object, built only from the public
/// low-level pieces (OneHtml parse and cascade, <see cref="HtmlFrontEnd"/>, <see cref="BoxTree"/>, <see cref="ILayoutEngine"/>,
/// <see cref="Painter"/>). The images and PDF backends and the test harnesses are all built on it.
/// </summary>
public sealed partial class HtmlPage : Animation.IReferenceBoxes
{
    private HtmlFrontEnd? _front;
    private PipelineUpdater? _updater;

    private HtmlPage(Document document, StyledTree styled, BoxTree boxes, FragmentTree fragments, HtmlPageOptions options)
    {
        Document = document;
        Styled = styled;
        Boxes = boxes;
        Fragments = fragments;
        Options = options;
    }

    // HTML Standard §2.4.1 (document base URL): the href of the first base element that has one, resolved against the document's address.
    internal static string? DocumentBase(Document document, string? address) =>
        FirstBaseHref(document) is { } href ? ResourceAddress.Resolve(address, href.Trim()) : address;

    // The first base element with an href attribute in tree order, wherever it is; walked by the links so depth does not matter.
    private static string? FirstBaseHref(Document document)
    {
        Node root = document.DocumentElement;
        Node node = root;
        while (!node.IsNull)
        {
            if (node.IsElement && node.Namespace == ElementNamespace.Html && node.LocalName.Equals("base", StringComparison.Ordinal) && node.GetAttribute("href") is { } href)
            {
                return href;
            }

            Node next = node.FirstChild;
            while (next.IsNull && !node.IsNull && node != root)
            {
                next = node.NextSibling;
                if (next.IsNull)
                {
                    node = node.Parent;
                }
            }

            node = next;
        }

        return null;
    }

    /// <summary>The parsed document.</summary>
    public Document Document { get; internal set; }

    // What the user changed in the form controls; carried to every page built for the same document.
    internal Forms.FormState Form { get; private set; } = new();

    // Text set after creation (InteractivePage.SetTextContent), by the index of the text node in the document; read when the tree is built.
    internal Dictionary<int, string>? TextOverrides { get; set; }

    // Elements (by node index) whose children were replaced by one text node holding the string, or by nothing when it is empty
    // (InteractivePage.SetTextContent). The document keeps the removed nodes; the tree is built as if they were not there.
    internal Dictionary<int, string>? ContentOverrides { get; set; }

    /// <summary>True when the node is a descendant of an element whose children were replaced, so it is not part of the page any more.</summary>
    internal bool IsRemoved(Node node)
    {
        if (ContentOverrides is not { Count: > 0 } map || node.IsNull)
        {
            return false;
        }

        for (Node a = node.Parent; !a.IsNull; a = a.Parent)
        {
            if (map.ContainsKey(a.Index))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>The styled-node tree.</summary>
    public StyledTree Styled { get; }

    /// <summary>The box tree.</summary>
    public BoxTree Boxes { get; }

    /// <summary>The fragment tree produced by layout.</summary>
    public FragmentTree Fragments { get; }

    bool Animation.IReferenceBoxes.TryGetSize(int node, out double width, out double height)
    {
        Box box = node < 0 || node >= Styled.Count ? default : Boxes.PrincipalBox(Styled.Make(node));
        Fragment f = box.IsNull ? default : Fragments.FragmentOf(box);
        if (f.IsNull)
        {
            width = height = 0;
            return false;
        }

        width = f.BorderBox.Width;
        height = f.BorderBox.Height;
        return true;
    }

    // The documents shown in this page's iframe, object and embed elements.
    private NestedFrames? _nested;

    // Kept on the styled tree, where input looks for it: an interactive page that gains its first frame after it was built still routes into it.
    internal NestedFrames NestedFrames => _nested ??= Styled.Frames ??= new NestedFrames(() => Options, () => Document, Options.FrameDepth) { Interactive = _updater is not null };

    /// <summary>The options the page was created with; for a page owned by an <see cref="Interaction.InteractivePage"/>, the viewport size and device pixel ratio follow its resizes.</summary>
    public HtmlPageOptions Options { get; internal set; }

    // Whether generated content read page numbers, so a second build with known pages can change the text.
    internal bool UsedPageReferences { get; private init; }
    // The transitions and animations of this page; null for a page rendered without a clock.
    internal Animation.AnimationController? Motion { get; private set; }

    /// <summary>
    /// The scroll positions of the viewport and of scroll containers. <see cref="Paint"/> applies them; change them and call
    /// <see cref="Painter.PatchScroll(RetainedDisplayList)"/> to update a painted list without relayout.
    /// </summary>
    public ScrollState Scroll { get; private set; } = new();

    /// <summary>
    /// Defaults the HTML rendering section asks for that the family's user-agent sheet does not carry as rules. It is applied as a
    /// user-origin sheet, so author rules and presentational hints override it and the user-agent sheet does not.
    /// <para>HTML §15.3.2 (The page): when no <c>marginwidth</c>/<c>leftmargin</c>/<c>marginheight</c>/<c>topmargin</c> attribute gives
    /// the body's margins, "a default value of 8px is expected to be used".</para>
    /// <para>HTML §15.5.5 (The details and summary elements) is not here: the front end builds the <c>::details-content</c> box itself, with
    /// <c>content-visibility: hidden</c> while the details is closed.</para>
    /// </summary>
    // sub and sup keep the line-height they inherit: the reference browser's default sheet has no `line-height: normal` for them, so a
    // fixed line height on the paragraph also sizes the line around raised and lowered text.
    private const string QuirksSupplement = "input:not([type=image i]), textarea { box-sizing: border-box; }";

    internal const string UserAgentSupplement = "@namespace url(http://www.w3.org/1999/xhtml); body { margin: 8px; } sub, sup { line-height: inherit; } marquee { width: stretch; } @media print { thead, tfoot { break-inside: avoid; } } " + HiddenTableParts + RubyDefaults + OneRender.Forms.FormDefaults.Css + ScrollMarkerDefaults;

    // CSS Overflow 5 section 3.1: a scroll marker has the default style of a link. The group is generated whether or not an author rule names it,
    // which the cascade knows from a rule of ours.
    private const string ScrollMarkerDefaults = " ::scroll-marker, ::column::scroll-marker { color: LinkText; text-decoration: underline; cursor: pointer; }"
        + " ::scroll-marker-group, ::column::scroll-marker-group { display: block; }"
        // A disabled scroll button is greyed as a disabled button is (see the form controls sheet).
        + " ::scroll-button(*):disabled { color: light-dark(rgba(16,16,16,.35), rgba(255,255,255,.3)); background-color: light-dark(#eee, #363636); border-color: light-dark(rgba(118,118,118,.3), #363636); }";

    // HTML §15.3.8 keeps a hidden row, row group or column as a collapsed table part; the reference browser does not render it at all,
    // and one that an author gives another display (or hidden=until-found) is visible.
    private const string HiddenTableParts = "colgroup[hidden], col[hidden], thead[hidden], tbody[hidden], tfoot[hidden], tr[hidden] { visibility: inherit; } "
        + ":is(colgroup, col, thead, tbody, tfoot, tr)[hidden]:not([hidden=until-found i]) { display: none; } ";

    private const string HiddenElementsSheet = "area, base, basefont, datalist, head, link, meta, noembed, noframes, param, rp, script, style, template, title { display: none }";

    // CSS Ruby 1 appendix A.1 (the default style sheet for HTML ruby markup), with the annotation font size and the white-space rule the
    // reference browser applies; rp is hidden as the HTML rendering section asks.
    private const string RubyDefaults = "rp { display: none; } rbc { display: ruby-base-container; } rtc { display: ruby-text-container; } rb { display: ruby-base; white-space: nowrap; } "
        + "ruby, rb, rt, rbc, rtc { unicode-bidi: isolate; } "
        + "rtc, rt { font-variant-east-asian: ruby; text-emphasis: none; white-space: nowrap; line-height: 1; text-indent: 0; } "
        + "rtc, :not(rtc) > rt { font-size: 50%; } ";

    /// <summary>Parses <paramref name="html"/>, cascades, builds the box tree and lays it out.</summary>
    /// <param name="html">The document source, decoded to text.</param>
    /// <param name="options">Viewport, fonts, resource hooks and layout.</param>
    /// <param name="cancellationToken">Cancels the work.</param>
    /// <returns>The laid-out page.</returns>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException">A viewport dimension is below 1.</exception>
    /// <exception cref="OperationCanceledException">Cancelled.</exception>
    public static HtmlPage Create(string html, HtmlPageOptions options, CancellationToken cancellationToken = default) =>
        CreateWithStyles(html, options, out _, cancellationToken);

    // Create, also handing back the cascade so an interactive page can restyle it for a new hover, focus or active element.
    internal static HtmlPage CreateWithStyles(string html, HtmlPageOptions options, out DocumentStyles styles, CancellationToken cancellationToken, bool incremental = false, bool animate = false, double startTime = 0)
    {
        ArgumentNullException.ThrowIfNull(html);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentOutOfRangeException.ThrowIfLessThan(options.ViewportWidth, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(options.ViewportHeight, 1);
        cancellationToken.ThrowIfCancellationRequested();

        return CreateWithStyles(Document.Parse(html, null, cancellationToken), options, out styles, cancellationToken, incremental, animate, startTime);
    }

    // A page-margin layer: counter(page) and counter(pages) inside the layer's content (running elements) read these numbers.
    internal static HtmlPage CreateForLayer(string html, HtmlPageOptions options, int pageNumber, int pageCount, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(html);
        ArgumentNullException.ThrowIfNull(options);
        Document document = Document.Parse(html, null, cancellationToken);
        DocumentStyles styles = CreateStyles(document, options, cancellationToken);
        var refs = new ReferenceTable { Pages = pageCount, PageNumber = pageNumber };
        return BuildFromStyles(document, styles, options, refs, cancellationToken);
    }

    /// <summary>Cascades, builds the box tree and lays out a document the host has already parsed.</summary>
    /// <param name="document">The parsed document. The page keeps it and never changes it.</param>
    /// <param name="options">Viewport, fonts, resource hooks and layout.</param>
    /// <param name="cancellationToken">Cancels the work.</param>
    /// <returns>The laid-out page; <see cref="Document"/> is <paramref name="document"/>.</returns>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException">A viewport dimension is below 1.</exception>
    /// <exception cref="OperationCanceledException">Cancelled.</exception>
    public static HtmlPage Create(Document document, HtmlPageOptions options, CancellationToken cancellationToken = default) =>
        CreateWithStyles(document, options, out _, cancellationToken);

    // styleSources lets a mutable document add what only it knows (the style sheets its nodes adopted) to the cascade's options.
    internal static HtmlPage CreateWithStyles(Document document, HtmlPageOptions options, out DocumentStyles styles, CancellationToken cancellationToken, bool incremental = false, bool animate = false, double startTime = 0, Func<StyleSourceOptions, StyleSourceOptions>? styleSources = null, Node target = default)
    {
        styles = CreateStyles(document, options, cancellationToken, styleSources, target);
        HtmlPage page = BuildFromStyles(document, styles, options, null, cancellationToken, incremental, animate, startTime);
        styles = page.ContainerStyles ?? styles;
        return page;
    }

    // HTML Standard, the base element: the first base element with an href attribute sets the address relative references resolve
    // against. Without one the options are used as given.
    internal static HtmlPageOptions WithDocumentBase(Document document, HtmlPageOptions options)
    {
        if (FirstBaseHref(document) is not { } href || href.Trim().Length == 0)
        {
            return options;
        }

        string baseUrl = ResourceAddress.Resolve(options.BaseUrl, href.Trim());
        if (string.Equals(baseUrl, options.BaseUrl, StringComparison.Ordinal) || !Uri.TryCreate(baseUrl, UriKind.Absolute, out _))
        {
            return options;
        }

        var resolving = new DocumentHostLookups(baseUrl, options.Images, options.Replaced, nested: false);
        return options.WithBase(baseUrl, options.Images is null ? null : resolving, options.Replaced is null ? null : resolving);
    }

    // Media Queries 5 (the resolution feature): a printer's resolution is the device's, not the screen's pixel ratio. Print media reports 300 dpi,
    // the usual printer resolution, which is also what the browsers' print output answers (`min-resolution: 2dppx` holds, `resolution: 1dppx` does not).
    private const double PrintResolutionDppx = 300.0 / 96.0;

    // The media features the cascade sees: the host's environment (or the two preference options over OneHtml's defaults) with the viewport, ratio and media type of the options.
    internal static MediaFeatures StyleMedia(HtmlPageOptions options) => (options.Media ?? new MediaFeatures
    {
        ReducedMotion = options.PrefersReducedMotion ? PrefersReduced.Reduce : PrefersReduced.NoPreference,
        ColorScheme = options.PrefersDarkColorScheme ? PrefersColorScheme.Dark : PrefersColorScheme.Light,
    }) with
    {
        AnyPointers = options.InputDevices is { } dev ? dev.ApplyTo(options.Media ?? MediaFeatures.Default).AnyPointers : (options.Media ?? MediaFeatures.Default).AnyPointers,
        AnyHover = options.InputDevices is { } dev2 ? dev2.ApplyTo(options.Media ?? MediaFeatures.Default).AnyHover : (options.Media ?? MediaFeatures.Default).AnyHover,
        Width = options.MediaWidth ?? options.ViewportWidth,
        Height = options.MediaHeight ?? options.ViewportHeight,
        DevicePixelRatio = options.PrintMedia ? PrintResolutionDppx : options.DevicePixelRatio > 0 && double.IsFinite(options.DevicePixelRatio) ? options.DevicePixelRatio : 1,
        Type = options.PrintMedia ? MediaType.Print : MediaType.Screen,
        Scripting = Scripting(options.HostRunsScripts),
    };

    // Media Queries 5 section scripting: "enabled" exactly when the host runs the page's scripts.
    internal static string Scripting(bool hostRunsScripts) => hostRunsScripts ? "enabled" : "none";

    // The cascade of a document for the given viewport and media; @property initial values are fed back as a user sheet.
    internal static DocumentStyles CreateStyles(Document document, HtmlPageOptions options, CancellationToken cancellationToken, Func<StyleSourceOptions, StyleSourceOptions>? styleSources = null, Node target = default)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentOutOfRangeException.ThrowIfLessThan(options.ViewportWidth, 1);
        ArgumentOutOfRangeException.ThrowIfLessThan(options.ViewportHeight, 1);
        cancellationToken.ThrowIfCancellationRequested();
        options = WithDocumentBase(document, options);
        var context = new StyleContext { Media = StyleMedia(options), Environment = options.Environment, Target = target }.WithVisitedLinks(options.VisitedLinks);
        Func<string, byte[]?>? bytes = options.StylesheetBytes;
        StyleSourceOptions MakeOptions()
        {
            var sheets = new List<Stylesheet>(2);
            if (options.UserAgentStyles)
            {
                sheets.Add(s_supplement.Value);
                if (options.FormTheme == Forms.FormTheme.Android)
                {
                    sheets.Add(s_android.Value);
                }
                else if (options.FormTheme == Forms.FormTheme.Ios)
                {
                    sheets.Add(s_ios.Value);
                }
            }
            else
            {
                // HTML Standard §15.3.1 (hidden elements): the elements that are never rendered stay hidden even with no user agent sheet.
                sheets.Add(s_hiddenElements.Value);
            }

            if (options.UserAgentStyles && document.Mode == QuirksMode.Quirks)
            {
                // HTML rendering section, quirks mode: text fields are sized by their border boxes.
                sheets.Add(s_quirks.Value);
            }

            if (MetaColorScheme(document) is { } scheme)
            {
                // HTML Standard section 4.2.5 (meta name=color-scheme): the document's supported color schemes, applied to the root below author rules.
                sheets.Add(Stylesheet.Parse(":root { color-scheme: " + scheme + " }", null, null, cancellationToken));
            }

            var made = new StyleSourceOptions
            {
                IncludeUserAgentSheet = options.UserAgentStyles,
                UserSheets = sheets.Count > 0 ? sheets : null,
                BaseUrl = options.BaseUrl,
                DeclarationValidator = document.Mode == QuirksMode.Quirks ? StyleValidation.QuirksValidator : StyleValidation.Validator,
                Resolver = bytes is null ? null : url =>
                {
                    byte[]? b = bytes(url);
                    return b is null ? null : new StylesheetResource(b, options.StylesheetEncodingLabel?.Invoke(url));
                },
            };
            return styleSources is null ? made : styleSources(made);
        }

        return DocumentStyles.Create(document, context, MakeOptions(), cancellationToken);
    }

    // The engine's own sheets never change, so each is parsed once and the same instance is handed to every cascade.
    private static readonly Lazy<Stylesheet> s_supplement = OwnSheet(UserAgentSupplement);
    private static readonly Lazy<Stylesheet> s_android = OwnSheet(Forms.FormDefaults.AndroidCss);
    private static readonly Lazy<Stylesheet> s_ios = OwnSheet(Forms.FormDefaults.IosCss);
    private static readonly Lazy<Stylesheet> s_hiddenElements = OwnSheet(HiddenElementsSheet);
    private static readonly Lazy<Stylesheet> s_quirks = OwnSheet(QuirksSupplement);

    private static Lazy<Stylesheet> OwnSheet(string css) => new(() => Stylesheet.Parse(css), LazyThreadSafetyMode.PublicationOnly);

    // The value of the first <meta name="color-scheme"> in the head when it is a list of the keywords normal, light, dark and only; null otherwise.
    private static string? MetaColorScheme(Document document)
    {
        Node root = document.DocumentElement;
        if (root.IsNull)
        {
            return null;
        }

        for (Node head = root.FirstChild; !head.IsNull; head = head.NextSibling)
        {
            if (!head.IsElement || !head.LocalName.Equals("head", StringComparison.Ordinal))
            {
                continue;
            }

            int seen = 0;
            for (Node m = head.FirstChild; !m.IsNull && seen < 4096; m = m.NextSibling, seen++)
            {
                if (!m.IsElement || !m.LocalName.Equals("meta", StringComparison.Ordinal)
                    || !string.Equals(m.GetAttribute("name")?.Trim(), "color-scheme", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                string? content = m.GetAttribute("content");
                if (content is null || content.Length > 64)
                {
                    return null;
                }

                foreach (string token in content.Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                {
                    if (!(token.Equals("normal", StringComparison.OrdinalIgnoreCase) || token.Equals("light", StringComparison.OrdinalIgnoreCase)
                        || token.Equals("dark", StringComparison.OrdinalIgnoreCase) || token.Equals("only", StringComparison.OrdinalIgnoreCase)))
                    {
                        return null;
                    }
                }

                return content.Trim().Length == 0 ? null : content.Trim();
            }
        }

        return null;
    }

    // Builds the trees of a cascaded document; the references carry targets between the passes of a paged document.
    internal static HtmlPage BuildFromStyles(Document document, DocumentStyles styles, HtmlPageOptions options, ReferenceTable? references, CancellationToken cancellationToken, bool incremental = false, bool animate = false, double startTime = 0)
    {
        options = WithDocumentBase(document, options);
        Func<string, byte[]?>? bytes = options.StylesheetBytes;
        var media = styles.Context.Media;

        // @font-face rules of the document's sheets belong to this document only; the files come through the same host lookup as sheets.
        FontCatalog catalog = options.Fonts.Catalog;
        IFontResourceResolver? savedResolver = catalog.Resolver;
        catalog.ClearFontFaces();
        catalog.StartDocument(incremental);
        if (bytes is not null)
        {
            var fonts = new PageFontResolver(bytes, options.BaseUrl, options.FontPending, options.FontBlocking, options.Replaced);
            catalog.ScopeResolver(fonts);
            catalog.SetRequestKeys(options.Replaced is null ? null : fonts);
        }

        try
        {
            AddFontFaces(styles, catalog, media, cancellationToken);
            Animation.AnimationController? motion = null;
            if (animate || options.AnimationTime.HasValue)
            {
                motion = new Animation.AnimationController { KeyframeBlockLimit = options.KeyframeBlockLimit };
            }

            // Animations and transitions begin at the clock's start; a page rendered once at a later time is that far into them.
            return Build(document, styles, options, null, references, cancellationToken, incremental, motion, null, startTime, options.AnimationTime ?? startTime);
        }
        finally
        {
            catalog.ScopeResolver(savedResolver);
        }
    }

    // Builds the page, and styles it again under the container sizes it measured until the container queries settle (CSS Conditional 5
    // section 5: the cascade has no layout, so the page hands it the sizes): in place where it can, else by building it again. A page with no
    // query container is built once.
    private static HtmlPage Build(Document document, DocumentStyles styles, HtmlPageOptions options, ScrollState? scroll, ReferenceTable? references, CancellationToken cancellationToken,
        bool incremental = false, Animation.AnimationController? motion = null, StyledTree? previous = null, double now = 0, double sampleAt = double.NaN, Forms.FormState? form = null, Dictionary<int, string>? textOverrides = null, Dictionary<int, string>? contentOverrides = null)
    {
        scroll ??= new ScrollState();
        HtmlPage page = BuildOnce(document, styles, options, scroll, references, cancellationToken, incremental, motion, previous, now, sampleAt, form, textOverrides, contentOverrides);
        // Styles that already hold the sizes this layout measures (a page built again from the cascade it showed) need no second pass.
        int depth = -1;
        for (int pass = 0; page.MayHaveContainers || !styles.Context.ContainerSizes.IsEmpty; pass++)
        {
            page.MeasureContainers();
            if (page.ContainersMatch(styles.Context.ContainerSizes) || !page.MaySettleContainers(pass, styles.Context.ContainerSizes, ref depth))
            {
                break;
            }

            cancellationToken.ThrowIfCancellationRequested();
            page.AddUnmatchedContainers(styles.Context.ContainerSizes);
            styles = styles.WithContext(styles.Context.WithContainerSizes(page.RememberedContainerSizes()), cancellationToken);
            page.Boxes.HoldScrollbars = pass >= ScrollbarHoldPass;
            bool inPlace = !options.BuildAgainForContainers && page.CanSettleContainersInPlace(motion, previous) && page.TryRestyleForContainers(styles, firstLoad: true, now, cancellationToken);
            page.Boxes.HoldScrollbars = false;
            if (inPlace)
            {
                page.ContainerStyles = styles;
                continue;
            }

            HtmlPage next = BuildOnce(document, styles, options, scroll, references, cancellationToken, incremental, motion, previous, now, sampleAt, form, textOverrides, contentOverrides);
            next._cqNode = page._cqNode;
            next._cqW = page._cqW;
            next._cqH = page._cqH;
            next._cqCount = page._cqCount;
            page = next;
            page.ContainerStyles = styles;
        }

        // CSS Multicol 2: the column scroll markers of a multicol container are as many as the columns the layout made, which only the layout knows.
        for (int pass = 0; pass < MaxColumnMarkerPasses && page.SyncColumnMarkers(); pass++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            HtmlPage next = BuildOnce(document, styles, options, scroll, references, cancellationToken, incremental, motion, previous, now, sampleAt, form, textOverrides, contentOverrides);
            next._cqNode = page._cqNode;
            next._cqW = page._cqW;
            next._cqH = page._cqH;
            next._cqCount = page._cqCount;
            next.ContainerStyles = page.ContainerStyles;
            page = next;
        }

        // A first build is no change: nothing later compares with what its elements were before it.
        if (previous is null)
        {
            motion?.ForgetBeforeContainers();
        }

        return page;
    }

    /// <summary>The cascade the page was finally built from when container sizes changed it (the one to restyle from), or null when the page was built from the one it was given.</summary>
    internal DocumentStyles? ContainerStyles { get; private set; }

    /// <summary>Makes the markup of the inline svgs whose animated values changed again; <paramref name="noteChange"/> records it for the update in progress.</summary>
    internal bool RemakeSvgs(bool noteChange) => _front?.RemakeSvgs(Styled, noteChange) == true;

    private static HtmlPage BuildOnce(Document document, DocumentStyles styles, HtmlPageOptions options, ScrollState? scroll, ReferenceTable? references, CancellationToken cancellationToken,
        bool incremental = false, Animation.AnimationController? motion = null, StyledTree? previous = null, double now = 0, double sampleAt = double.NaN, Forms.FormState? form = null, Dictionary<int, string>? textOverrides = null, Dictionary<int, string>? contentOverrides = null)
    {
        var table = new StyleTable(previous?.Styles.Count ?? 0);
        table.SetUrlHosts(options.Images, options.Replaced);
        table.SetViewport(options.ViewportWidth, options.ViewportHeight);
        table.ScrollbarsTakeSpace = options.EffectiveScrollbars == ScrollbarMode.Classic;
        table.PrefersDarkScheme = options.DarkScheme;
        table.SystemColors = options.EffectiveSystemColors;
        table.ForcedColors = options.ForcedColors;
        table.DevicePixelRatio = options.DevicePixelRatio;
        table.Fonts = options.Fonts;
        var styled = new StyledTree(table) { Resolver = options.Replaced, DocumentBaseUrl = DocumentBase(document, options.BaseUrl), DocumentAddress = options.BaseUrl, HostRunsFrames = options.HostRunsFrames, PositionTryRules = PositionTryRules.Scan(styles, styles.Context.Media, cancellationToken) };
        var front = new HtmlFrontEnd(styled) { Columns = scroll?.Columns, ScriptingEnabled = options.ScriptingEnabled, HostRunsScripts = options.HostRunsScripts, Images = options.Images, References = references, Form = form ??= new Forms.FormState(), TextOverrides = textOverrides, ContentOverrides = contentOverrides, VisitedLinks = styles.Context.VisitedLinks, FormTheme = options.FormTheme };
        front.BuildFor(styles, document, cancellationToken);

        // Transitions and animations are applied to the styled tree before boxes are made from it, so the box tree, layout and paint all see
        // the animated values for this time.
        if (motion is not null)
        {
            motion.Cancellation = cancellationToken;
            try
            {
                motion.Recalc(styled, previous, now, styles);
            }
            finally
            {
                motion.Cancellation = default;
            }
        }

        if (motion is not null && sampleAt > now)
        {
            motion.Tick(sampleAt);
        }

        // The drawings were written before their effects were known.
        front.RemakeSvgs(styled, noteChange: false);

        var boxes = new BoxTree(styled);
        boxes.Build(cancellationToken);
        var fragments = new FragmentTree(boxes) { DeferRootMap = options.DeferRootFlowMap, PageWidthDeltas = options.PageWidthDeltas };
        // An interactive page keeps what it needs to restyle and lay out only what a state change reaches.
        BlockLayoutEngine? reusing = incremental && options.Layout is null ? new BlockLayoutEngine() : null;
        ILayoutEngine engine = options.Layout ?? reusing ?? new BlockLayoutEngine();
        scroll ??= new ScrollState();
        boxes.Remembered = scroll.Remembered;
        if (engine is BlockLayoutEngine block)
        {
            block.AnchorScrollState = scroll;
        }

        // An interactive page that is built again for a new hover or focus keeps its frames, so their scroll positions and animations stay, also
        // those of frames that have no box for now.
        styled.Frames ??= incremental ? previous?.Frames : null;
        if (styled.HasEmbedded)
        {
            styled.Frames ??= new NestedFrames(() => options, () => document, options.FrameDepth) { Interactive = incremental };
        }

        engine.Layout(boxes, new LayoutInput(options.ViewportWidth, options.ViewportHeight, options.Fonts) { Reuse = reusing is not null, Scrollbars = options.EffectiveScrollbars, LockedIcb = options.LockedIcb }, fragments, cancellationToken);
        var page = new HtmlPage(document, styled, boxes, fragments, options) { Motion = motion, UsedPageReferences = front.UsedPageReferences, Form = form, TextOverrides = textOverrides, ContentOverrides = contentOverrides };
        styled.Frames?.Bind(() => page.Options, () => page.Document);
        if (motion is not null)
        {
            motion.ReferenceBoxes = page;
            motion.Anchored = scroll.Anchored;
        }
        page.ReadPseudoRules(new StyleSource(styles));
        if (reusing is not null)
        {
            boxes.ClearDirty();
            styled.Tracking = true;
            page._front = front;
            page._updater = new PipelineUpdater(styled, boxes, fragments, reusing, options.Fonts, options.ViewportWidth, options.ViewportHeight) { LockedIcb = options.LockedIcb, Scrollbars = options.EffectiveScrollbars };
        }
        else
        {
            // A page that is never restyled does not keep the cascade alive through the front end.
            styled.Styler = null;
        }

        page.Scroll = scroll;

        return page;
    }

    private const int MaxFontFaceRules = 1024;

    // CSS Conditional 3 section 6: the rules of an @supports block count only when its condition holds, also those the cascade does not read.
    internal static bool SupportsHolds(CssNode node) => SupportsCondition.Parse(node.Prelude.Trimmed()).Evaluate();
    private const int MaxRuleDepth = 32;

    // CSS Fonts 4 §4.1: @font-face may sit at the top level or inside conditional group rules. Groups whose condition fails are skipped.
    private static void AddFontFaces(DocumentStyles styles, FontCatalog catalog, MediaFeatures media, CancellationToken cancellationToken)
    {
        int added = 0;
        // Cascade layers order the @font-feature-values rules: a rule in a later layer wins over an earlier one, and a rule outside any layer
        // over all of them (CSS Cascade 5 section 6.4), whatever order the sheet wrote them in. Only top-level layer names are ranked.
        var layerOrder = new List<string>();
        var featureRules = new List<(int Rank, CssNode Node)>();
        const int Unlayered = int.MaxValue;
        var stack = new Stack<(IEnumerator<CssNode> Rules, string? BaseUrl, int Rank)>();
        foreach (StyleSheetInfo info in styles.Sheets)
        {
            stack.Push((((IEnumerable<CssNode>)info.Sheet.Rules).GetEnumerator(), info.Url, Unlayered));
            while (stack.Count > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                (IEnumerator<CssNode> rules, string? baseUrl, int rank) = stack.Peek();
                if (!rules.MoveNext())
                {
                    rules.Dispose();
                    stack.Pop();
                    continue;
                }

                CssNode node = rules.Current;
                if (node.Kind != CssNodeKind.AtRule)
                {
                    continue;
                }

                switch (node.AtRuleKind)
                {
                    case AtRuleKind.FontFace:
                        if (added < MaxFontFaceRules && FontFaceRule.FromNode(node, baseUrl, catalog.Diagnostics) is { } rule && catalog.AddFontFace(rule, string.Concat(baseUrl, "\n", node.Raw)))
                        {
                            added++;
                        }

                        break;
                    case AtRuleKind.Unknown:
                        if (node.HasBlock && node.NameEqualsIgnoreCase("font-feature-values"))
                        {
                            if (featureRules.Count < 4096)
                            {
                                featureRules.Add((rank, node));
                            }
                        }
                        else if (node.HasBlock && node.NameEqualsIgnoreCase("font-palette-values"))
                        {
                            AddPaletteValues(node, catalog);
                        }

                        break;
                    case AtRuleKind.Media:
                        if (node.HasBlock && stack.Count < MaxRuleDepth && MediaQueryList.Parse(node.Prelude.Trimmed()).Matches(media))
                        {
                            stack.Push((node.Rules.GetEnumerator(), baseUrl, rank));
                        }

                        break;
                    case AtRuleKind.Layer:
                        // @layer a, b; fixes the order of the names; @layer a { } puts its rules in that layer.
                        LayerRule layerRule = node.AsLayer()!.Value;
                        foreach (string layerName in layerRule.Names)
                        {
                            string trimmed = layerName.Trim();
                            if (trimmed.Length > 0 && layerOrder.IndexOf(trimmed) < 0 && layerOrder.Count < 1024)
                            {
                                layerOrder.Add(trimmed);
                            }
                        }

                        if (node.HasBlock && stack.Count < MaxRuleDepth)
                        {
                            string blockName = layerRule.Names.Count > 0 ? layerRule.Names[0].Trim() : string.Empty;
                            int blockRank = rank != Unlayered ? rank : blockName.Length > 0 ? layerOrder.IndexOf(blockName) : layerOrder.Count;
                            stack.Push((node.Rules.GetEnumerator(), baseUrl, blockRank < 0 ? Unlayered : blockRank));
                        }

                        break;
                    case AtRuleKind.Supports:
                        if (node.HasBlock && stack.Count < MaxRuleDepth && SupportsHolds(node))
                        {
                            stack.Push((node.Rules.GetEnumerator(), baseUrl, rank));
                        }

                        break;
                }
            }
        }

        // Stable by layer rank: rules of the same layer keep their source order.
        for (int i = 1; i < featureRules.Count; i++)
        {
            (int Rank, CssNode Node) item = featureRules[i];
            int j = i - 1;
            while (j >= 0 && featureRules[j].Rank > item.Rank)
            {
                featureRules[j + 1] = featureRules[j];
                j--;
            }

            featureRules[j + 1] = item;
        }

        foreach ((int _, CssNode featureNode) in featureRules)
        {
            AddFeatureValues(featureNode, catalog);
        }
    }

    private const int MaxPaletteRules = 1024;
    private const int MaxPaletteOverrides = 4096;

    // CSS Fonts 4 §9.3: @font-palette-values <dashed-ident> { font-family: <family-name>#; base-palette: <integer> | light | dark;
    // override-colors: [<integer> <color>]#; }. A rule without a dashed name or a font-family does nothing.
    private static void AddPaletteValues(CssNode node, FontCatalog catalog)
    {
        string name = node.PreludeText.ToString().Trim();
        if (name.Length < 3 || !name.StartsWith("--", StringComparison.Ordinal) || name.AsSpan().IndexOfAny(" \t\n,") >= 0)
        {
            return;
        }

        var rule = new PaletteRule { Name = name };
        bool hasFamily = false;
        foreach (CssNode decl in node.Declarations)
        {
            if (decl.Kind != CssNodeKind.Declaration)
            {
                continue;
            }

            string value = decl.ValueText.ToString().Trim();
            switch (decl.Name.ToLowerInvariant())
            {
                case "font-family":
                    if (FontFeatureValues.ParseFamilies(value) is { } families)
                    {
                        rule.Families = families.ConvertAll(static f => f.ToLowerInvariant()).ToArray();
                        hasFamily = true;
                    }

                    break;
                case "base-palette":
                    if (value.Equals("light", StringComparison.OrdinalIgnoreCase))
                    {
                        rule.BasePalette = PaletteRule.BaseLight;
                    }
                    else if (value.Equals("dark", StringComparison.OrdinalIgnoreCase))
                    {
                        rule.BasePalette = PaletteRule.BaseDark;
                    }
                    else if (int.TryParse(value, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int index))
                    {
                        rule.BasePalette = index;
                    }

                    break;
                case "override-colors":
                    ParseOverrideColors(value, rule.Overrides);
                    break;
            }
        }

        if (!hasFamily)
        {
            return;
        }

        List<PaletteRule> rules = catalog.PaletteRules ??= [];
        if (rules.Count < MaxPaletteRules)
        {
            rules.Add(rule);
        }
    }

    private static bool TryIndex(string text, out int index)
    {
        if (int.TryParse(text, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out index))
        {
            return true;
        }

        index = 0;
        if (!CssQuantity.TryParse(CssTree.ParseComponentValueList(text).Values, QuantityKinds.Number, out CssQuantity q))
        {
            return false;
        }

        LengthContext context = LengthContext.Default;
        double v = q.Calc is not null ? q.Calc.Resolve(in context, 0) : q.Value;
        if (!(v >= 0) || v > int.MaxValue || v != Math.Floor(v))
        {
            return false;
        }

        index = (int)v;
        return true;
    }

    // <integer [0,inf)> <color>, separated by top-level commas; an invalid pair makes the whole descriptor invalid.
    private static void ParseOverrideColors(string text, List<(int Entry, PaintColor Color)> into)
    {
        var found = new List<(int, PaintColor)>();
        int depth = 0, start = 0;
        for (int i = 0; i <= text.Length; i++)
        {
            char c = i < text.Length ? text[i] : ',';
            if (c == '(')
            {
                depth++;
            }
            else if (c == ')')
            {
                depth--;
            }
            else if (c == ',' && depth == 0)
            {
                string pair = text.Substring(start, i - start).Trim();
                start = i + 1;
                // The index is an integer or a calc() of numbers (CSS Values 4 section 10), up to the first space outside parentheses.
                int space = -1, level = 0;
                for (int q = 0; q < pair.Length && space < 0; q++)
                {
                    level += pair[q] == '(' ? 1 : pair[q] == ')' ? -1 : 0;
                    space = pair[q] == ' ' && level == 0 ? q : -1;
                }

                if (space < 0 || !TryIndex(pair.Substring(0, space), out int entry)
                    || !CssColor.TryParse(CssTree.ParseComponentValueList(pair.Substring(space + 1)).Values, out CssColor color, ColorParseOptions.Default) || color.IsCurrentColor
                    || found.Count >= MaxPaletteOverrides)
                {
                    return;
                }

                (double r, double g, double b, double a) = color.ToSrgb();
                found.Add((entry, new PaintColor((float)r, (float)g, (float)b, (float)a)));
            }
        }

        into.Clear();
        into.AddRange(found);
    }

    // CSS Fonts 4 section 6.4.2: @font-feature-values <family>#  { @styleset { name: n n; } @swash { ... } ... }.
    private static void AddFeatureValues(CssNode node, FontCatalog catalog)
    {
        List<string>? families = FontFeatureValues.ParseFamilies(node.PreludeText.ToString());
        if (families is null)
        {
            return;
        }

        FontFeatureValues table = catalog.FeatureValues ??= new FontFeatureValues();
        foreach (CssNode block in node.Rules)
        {
            if (block.Kind != CssNodeKind.AtRule || !block.HasBlock)
            {
                continue;
            }

            string kind = block.Name.ToLowerInvariant();
            if (kind is not ("stylistic" or "styleset" or "character-variant" or "swash" or "ornaments" or "annotation"))
            {
                continue;
            }

            foreach (CssNode decl in block.Declarations)
            {
                if (decl.Kind != CssNodeKind.Declaration || decl.Name.Length == 0)
                {
                    continue;
                }

                // <integer [0,infinity)>+; stylistic, swash, ornaments and annotation take exactly one, character-variant one or two.
                string[] parts = decl.ValueText.ToString().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
                int max = kind == "styleset" ? 64 : kind == "character-variant" ? 2 : 1;
                if (parts.Length == 0 || parts.Length > max)
                {
                    continue;
                }

                var values = new int[parts.Length];
                bool ok = true;
                for (int i = 0; i < parts.Length && ok; i++)
                {
                    ok = int.TryParse(parts[i], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out values[i]);
                }

                if (!ok)
                {
                    continue;
                }

                foreach (string family in families)
                {
                    table.Add(family, kind, decl.Name, values);
                }
            }
        }
    }

    internal sealed class PageFontResolver(Func<string, byte[]?> bytes, string? documentBase, Func<string, bool>? pending, Func<string, FontDisplay, bool>? blocking, Tree.IResourceResolver? keys = null) : IFontResourceResolver
    {
        // The page host names a file asked with modifiers, as it does for the other resources of the page.
        public string AddressWithModifiers(string address, in UrlRequestModifiers modifiers)
        {
            string asked = ResourceAddress.Resolve(documentBase, address);
            return keys?.AddressWithModifiers(asked, modifiers) ?? asked;
        }

        public bool CanBlock => blocking is not null;

        public bool IsBlocking(string url, string? baseUrl, FontDisplay display) => blocking?.Invoke(ResourceAddress.Resolve(baseUrl ?? documentBase, url), display) == true;

        public byte[]? LoadFont(string url, string? baseUrl) => bytes(ResourceAddress.Resolve(baseUrl ?? documentBase, url));

        public bool IsPending(string url, string? baseUrl) => pending?.Invoke(ResourceAddress.Resolve(baseUrl ?? documentBase, url)) == true;
    }

    /// <summary>Paints the page into <paramref name="list"/>, which is cleared first.</summary>
    /// <param name="list">The list to fill.</param>
    /// <param name="painter">A painter to reuse; null makes a new one.</param>
    /// <param name="cancellationToken">Cancels the painting.</param>
    public void Paint(DisplayList list, Painter? painter = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(list);
        (painter ?? new Painter()).Paint(Fragments, list, new PaintOptions(Options.ViewportWidth, Options.ViewportHeight) { Scroll = Scroll, Images = Options.Images, Fonts = Options.Fonts, DevicePixelRatio = Options.DevicePixelRatio, Editing = Form.ActiveView, HostEditing = Form.HostView, Spelling = Form.Spelling, Frames = NestedFrames, SmallResizeHandle = !Options.HasFinePointer || Options.FormTheme == Forms.FormTheme.Android, NoResizeHandle = !Options.HandlesResize, FormTheme = Options.FormTheme, Form = Form }, cancellationToken);
    }

    /// <summary>
    /// The border box of every element that generated one, keyed by element path (see <see cref="ElementBox"/>), in document order.
    /// </summary>
    /// <remarks>
    /// These are layout boxes: <c>transform</c> (own or inherited from an ancestor) and sticky offsets are not applied, as for
    /// <c>offsetLeft</c>. Elements inside an inline <c>svg</c> are included, in the svg's own box space (see <see cref="HtmlPageOptions.SvgGeometry"/>). A host that wants the boxes a browser's bounding-rectangle query reports asks
    /// <c>GetBoundingClientRect</c> of the interactive page's layout instead.
    /// </remarks>
    /// <param name="cancellationToken">Cancels the walk.</param>
    /// <returns>The boxes.</returns>
    public IReadOnlyList<ElementBox> ElementBoxes(CancellationToken cancellationToken = default)
    {
        var result = new List<ElementBox>();
        Node root = Document.DocumentElement;
        if (root.IsNull)
        {
            return result;
        }

        // Depth-first over elements with an explicit stack of (node, its path).
        var stack = new Stack<(Node Node, string Path)>();
        HitTester? svgHits = null;
        var svgScenes = new Dictionary<int, (SvgHitScene? Scene, double X, double Y, bool Drawn)>();
        stack.Push((root, "0"));
        int visited = 0;
        while (stack.Count > 0)
        {
            if ((++visited & 255) == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            (Node node, string path) = stack.Pop();
            if (Fragments.TryGetBorderBox(node, out Rect r))
            {
                if (Styled.HasForeign && IsInForeignObject(node) && TryForeignObjectBox(node, ref svgHits, out Rect mapped))
                {
                    r = mapped;
                }

                result.Add(new ElementBox(path, node.LocalName, r.X, r.Y, r.Width, r.Height));
            }
            else if (TrySvgElementBox(node, ref svgHits, svgScenes, out Rect sr))
            {
                result.Add(new ElementBox(path, node.LocalName, sr.X, sr.Y, sr.Width, sr.Height));
            }

            // Children are pushed in reverse so they pop in document order.
            int count = 0;
            for (Node c = node.FirstChild; !c.IsNull; c = c.NextSibling)
            {
                if (c.IsElement)
                {
                    count++;
                }
            }

            var kids = new (Node, string)[count];
            int k = 0;
            for (Node c = node.FirstChild; !c.IsNull; c = c.NextSibling)
            {
                if (c.IsElement)
                {
                    kids[k] = (c, path + "/" + k.ToString(System.Globalization.CultureInfo.InvariantCulture));
                    k++;
                }
            }

            for (int j = kids.Length - 1; j >= 0; j--)
            {
                stack.Push(kids[j]);
            }
        }

        return result;
    }

    private static bool IsInForeignObject(Node node)
    {
        for (Node a = node; !a.IsNull && a.IsElement; a = a.Parent)
        {
            if (a.Namespace == ElementNamespace.Svg && a.LocalName.Equals("foreignObject", StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    // SVG 2 §13.5: a foreignObject and what is inside it sit where the svg's user space puts them, not at the viewport-sized box the content is
    // laid out in. Like the other elements of an svg, they report the box the drawing shows, which is the bounding box of the transformed box.
    private bool TryForeignObjectBox(Node element, ref HitTester? hits, out Rect rect)
    {
        rect = default;
        StyledNode s = Styled.FindBySource(element.Index);
        if (s.IsNull)
        {
            return false;
        }

        Fragment first = Fragments.FragmentOf(Fragments.Boxes.PrincipalBox(s));
        if (first.IsNull)
        {
            return false;
        }

        hits ??= new HitTester(Fragments) { Fonts = Options.Fonts, SvgGeometry = Options.SvgGeometry };
        rect = hits.ToViewport(first, hits.AbsoluteBox(first.Index));
        return true;
    }

    private static bool NeverRendered(string name) =>
        name is "defs" or "symbol" or "clipPath" or "mask" or "marker" or "pattern" or "linearGradient" or "radialGradient" or "filter"
        || name.StartsWith("fe", StringComparison.Ordinal);

    // An element inside an inline svg has no box of its own: its box is where the svg's drawing puts it (CSSOM View: the bounding box of the
    // element's geometry), in the svg's content box and so in layout space. The nearest svg that is a replaced element answers.
    private bool TrySvgElementBox(Node element, ref HitTester? hits, Dictionary<int, (SvgHitScene? Scene, double X, double Y, bool Drawn)> scenes, out Rect rect)
    {
        rect = default;
        if (!element.IsElement || element.Namespace != ElementNamespace.Svg)
        {
            return false;
        }

        for (Node a = element.Parent; !a.IsNull; a = a.Parent)
        {
            if (!a.IsElement || a.Namespace != ElementNamespace.Svg || !a.LocalName.Equals("svg", StringComparison.Ordinal))
            {
                continue;
            }

            if (NeverRendered(element.LocalName))
            {
                // SVG 2 §5.5: definitions are never rendered; browsers report an empty box at the origin for them.
                StyledNode owner = Fragments.Boxes.Styled.FindBySource(a.Index);
                rect = default;
                return !owner.IsNull && !Fragments.FragmentOf(Fragments.Boxes.PrincipalBox(owner)).IsNull;
            }

            if (!scenes.TryGetValue(a.Index, out (SvgHitScene? Scene, double X, double Y, bool Drawn) ctx))
            {
                ctx = default;
                StyledNode svg = Fragments.Boxes.Styled.FindBySource(a.Index);
                if (!svg.IsNull && svg.Replaced == ReplacedKind.Svg)
                {
                    Fragment first = Fragments.FragmentOf(Fragments.Boxes.PrincipalBox(svg));
                    if (!first.IsNull)
                    {
                        hits ??= new HitTester(Fragments) { Fonts = Options.Fonts, SvgGeometry = Options.SvgGeometry };
                        if (hits.SvgSceneOf(first.Index, svg, out double ox, out double oy) is { } scene)
                        {
                            Rect box = Fragments.AbsoluteBorderBox(first);
                            ctx = (scene, box.X + ox, box.Y + oy, true);
                        }
                        else
                        {
                            Rect box = Fragments.AbsoluteBorderBox(first);
                            ctx = (null, box.X, box.Y, true);
                        }

                    }
                }

                scenes[a.Index] = ctx;
            }

            if (!ctx.Drawn)
            {
                continue;
            }

            if (ctx.Scene is not null && ctx.Scene.TryBounds(element, out double x, out double y, out double w, out double h))
            {
                rect = new Rect(ctx.X + x, ctx.Y + y, w, h);
                return true;
            }

            // A graphics element that draws nothing (a use whose target is missing, an empty group) still has an empty box at the
            // origin of its svg.
            rect = new Rect(ctx.X, ctx.Y, 0, 0);
            return element.LocalName is "use" or "g" || (element.LocalName == "path" && element.GetAttribute("d") is null);
        }

        return false;
    }
}
