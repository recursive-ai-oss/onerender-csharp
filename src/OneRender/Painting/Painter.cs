using System.Numerics;
using OneRender.Layout;
using OneRender.Style;
using OneRender.Tree;

namespace OneRender.Painting;

/// <summary>What the painter needs to know besides the fragment tree.</summary>
public readonly struct PaintOptions
{
    /// <summary>
    /// The viewport size in CSS px. The canvas background (Backgrounds 3 §2.11.2) covers at least this area, so a page
    /// shorter than the viewport still gets its background everywhere. Zero means "only as big as the content".
    /// </summary>
    public PaintOptions(double viewportWidth, double viewportHeight)
    {
        ViewportWidth = viewportWidth;
        ViewportHeight = viewportHeight;
    }

    /// <summary>
    /// The x coordinate in CSS px of the tree that becomes x = 0 of the list: the whole list is shifted left by this much, so a backend whose surface
    /// is narrower than the tree (many wide pages side by side) can draw one window of it. Default 0 (no shift); not finite means 0.
    /// </summary>
    public double OriginX { get; init; }

    /// <summary>
    /// The y coordinate in CSS px of the tree that becomes y = 0 of the list: the whole list is shifted up by this much, so a page whose content
    /// starts at a fractional offset can be drawn there. Default 0 (no shift); not finite means 0.
    /// </summary>
    public double OriginY { get; init; }

    // Paged output: the page areas of a list that holds all the pages. The canvas is painted in each of them and not between.
    internal RectF[]? PageAreas { get; init; }

    /// <summary>Viewport width in CSS px; 0 or less means unknown.</summary>
    public double ViewportWidth { get; }

    /// <summary>Viewport height in CSS px; 0 or less means unknown.</summary>
    public double ViewportHeight { get; }

    /// <summary>
    /// The host's scroll positions. When set, scroll containers that can scroll and the viewport get a translation item that
    /// <see cref="Painter.PatchScroll(RetainedDisplayList)"/> updates in place, sticky positioned boxes get theirs, and fixed boxes
    /// stay put in the viewport. Null paints everything at scroll position zero with no such items.
    /// </summary>
    public ScrollState? Scroll { get; init; }

    /// <summary>Resolves <c>url()</c> images and <c>img</c> sources to display-list handles. Null means every image is missing (a diagnostic each).</summary>
    public IImageSource? Images { get; init; }

    /// <summary>Shapes the text of list markers (<c>1.</c>, <c>a.</c>). Null draws only the marker shapes (disc, circle, square).</summary>
    public IFontProvider? Fonts { get; init; }

    /// <summary>
    /// Device pixels per CSS px, used only to snap box edges to whole device pixels (CSS px when 1). Default 1. The list itself stays in CSS px.
    /// </summary>
    public double DevicePixelRatio { get; init; } = 1;

    /// <summary>
    /// Emit <see cref="ItemKind.BeginTag"/> and <see cref="ItemKind.EndTag"/> items for the structure of the document (headings, paragraphs,
    /// lists, tables, figures, links), around the text and images they contain. Default false: tags allocate strings and walk the box
    /// tree, which an interactive frame does not want. A PDF backend sets it.
    /// </summary>
    public bool Tags { get; init; }

    /// <summary>The address links are resolved against when <see cref="Tags"/> is on. Default none (links keep their written form).</summary>
    public string? BaseUrl { get; init; }

    /// <summary>The editing state of the focused text control (selection, caret, preedit), or null when nothing is being edited. See <see cref="OneRender.Forms.TextEditView"/>.</summary>
    public OneRender.Forms.TextEditView? Editing { get; init; }

    /// <summary>The caret, selection and composition of an editing host (an element with <c>contenteditable</c>, or a document in design mode), or null when none is being edited. See <see cref="OneRender.Forms.HostEditView"/>.</summary>
    public OneRender.Forms.HostEditView? HostEditing { get; init; }

    // The misspelled ranges the page marked in editable text; null when there are none.
    internal Forms.SpellingView? Spelling { get; init; }

    // The nested documents (iframe, object, embed with an HTML resource) of the page being painted; null when the page has none.
    internal NestedFrames? Frames { get; init; }

    // The form and media state of an interactive page: what the controls of video and audio are painted from; null for a static paint.
    internal Forms.FormState? Form { get; init; }

    // For a nested document: whether the element it is shown in uses a dark color scheme; null for a top-level page.
    internal bool? EmbedderDarkScheme { get; init; }

    // Whether resize handles are drawn small, as phone browsers do: when the host has no fine pointer (Media Queries 4, any-pointer).
    internal bool SmallResizeHandle { get; init; }

    // Whether no resize handle is drawn at all (a host whose platform has none, see HtmlPageOptions.ResizeHandles).
    internal bool NoResizeHandle { get; init; }

    // How unstyled form controls look (see HtmlPageOptions.FormTheme).
    internal Forms.FormTheme FormTheme { get; init; }
}

/// <summary>
/// Turns a fragment tree into display-list items in CSS 2.2 Appendix E order. Reuse one painter for every frame: all of its
/// working storage is pooled, so painting an unchanged tree into a retained list allocates nothing.
/// </summary>
/// <remarks>
/// <para>
/// Item ids come from box identity (the box's index in the box tree, the kind of item, and the fragment's ordinal among the
/// fragments of its box), so painting the same tree twice gives the same ids and the list diff finds no change.
/// </para>
/// <para>
/// Known limits, each a documented simplification rather than silent drift: a box with <c>overflow</c> other than
/// <c>visible</c> that is not positioned paints as one unit (its floats and inline content are not interleaved with those
/// of the outside), and the clip of a positioned descendant is found by walking at most 4,096 containing blocks. Nesting
/// of clips and opacity groups beyond 240 levels is not applied, since the list allows 256 open scopes.
/// </para>
/// </remarks>
public sealed partial class Painter : IBoxMatrixSource
{
    // Phases of one stacking context (or one atomic unit), in paint order. CSS2 Appendix E §E.2 steps 3 to 10.
    private const int PhaseNegative = 0; // step 3: child stacking contexts with negative z-index
    private const int PhaseBlocks = 1; // step 4: in-flow, non-inline-level, non-positioned descendants
    private const int PhaseFloats = 2; // step 5: non-positioned floats
    private const int PhaseInlines = 3; // step 7: in-flow inline-level descendants, text
    private const int PhaseZero = 4; // step 8: positioned descendants with z-index auto or 0
    private const int PhasePositive = 5; // step 9: child stacking contexts with positive z-index
    private const int PhaseCount = 6;

    /// <summary>
    /// Told where painting is in the paint order, for consumers that relate display list items to fragments; null (the default)
    /// means nobody is told and painting does no extra work.
    /// </summary>
    public IPaintObserver? Observer { get; set; }

    private const int MaxScopes = 240;
    private bool _scopeLimitReported;

    // Room for `reserve` more scopes; running out is reported once per paint, since the box then paints without its group, clip or transform.
    private bool ScopeRoom(int reserve = 0)
    {
        if (_scopes < MaxScopes - reserve)
        {
            return true;
        }

        if (!_scopeLimitReported)
        {
            _scopeLimitReported = true;
            Diagnostics.Add(DiagnosticKind.LimitExceeded, "nesting deeper than " + MaxScopes + " clips, groups and transforms; the inner ones are not applied");
        }

        return false;
    }
    private const int MaxClipSteps = 4096;
    private const int MaxDeferredClips = 64;

    private const byte FlagAtomic = 1;
    private const byte FlagStackingContext = 2;
    private const byte FlagClips = 4;
    private const byte FlagIsText = 8;
    private const byte FlagAnchor = 128;
    private int _n;

    private FragmentTree _tree = null!;

    // The host's system colors, and the form-control colors for a scheme derived from them (the defaults when the host set none).
    private SystemColorPalette? HostColors => _boxes.Styled.Styles.SystemColors;

    private FormPalette Pal(bool dark) => HostColors is { IsDefault: false } host ? host.Forms(dark, _boxes.Styled.Styles.ForcedColors) : FormPalette.For(dark);
    private DisplayList _list = null!;
    private BoxTree _boxes = null!;

    private byte[] _flags = new byte[64];
    private byte[] _hid = new byte[64];

    // Block-level replaced boxes whose content is painted by a later entry (see VisitCore).
    private bool[] _contentLater = new bool[64];

    // A collapsed-borders table whose cells' and own borders are painted as one entry after its blocks (CSS Position 4 painting order).
    private bool[] _bordersLater = new bool[64];

    // Compositing 1 §3: a stacking context is an isolated group, which only shows when a descendant blends (mix-blend-mode).
    private bool[] _blendInside = new bool[64];
    private int[] _ownerFor = new int[64];
    private int[] _contextFor = new int[64];
    // The first and last entry of each phase of each fragment that owns entries: _listOf names the fragment's place in them, -1 for
    // the fragments that own none, which are nearly all.
    private int[] _listOf = new int[64];
    private int[] _head = new int[16 * PhaseCount];
    private int[] _tail = new int[16 * PhaseCount];
    private int _lists;
    private int[] _nextEntry = new int[64];
    private int[] _outlineHead = new int[64];
    private int[] _outlineTail = new int[64];
    private int[] _nextOutline = new int[64];
    private int[] _listIndex = new int[64];
    private int[] _listCount = new int[64];
    private int[] _ordinal = new int[64];

    internal int OrdinalOf(int fragment) => _ordinal[fragment];
    private int[] _fragBox = new int[64];
    private int[] _boxOrdinal = new int[64];
    private double[] _absX = new double[64];
    private double[] _absY = new double[64];
    private double[] _baseY = new double[64];

    private long[] _sortKeys = new long[64];
    private readonly ClipEscapes _escapes = new();
    private readonly OutOfFlowOrder _outOfFlowOrder = new();
    private int[] _sortFrags = new int[64];
    private int _sortCount;
    private int[] _deferOrder = new int[64];
    // 3D rendering contexts (Transforms 2 §4): for a participant and for the establishing element, the fragment of the latter, else 0;
    // and the depth of the fragment's plane.
    private int[] _planeRoot = new int[64];
    private int[] _planeDepth = new int[64];
    private bool _has3D;
    // Matrices under a scroll container with a perspective follow its scroll position, which patching the scroll items would miss.
    private bool _scrollingPerspective;

    private Frame[] _stack = new Frame[32];
    private readonly int[] _clipChain = new int[MaxDeferredClips];

    private float[] _gx = new float[256];
    private float[] _gy = new float[256];
    private int[] _gc = new int[256];

    private int _skipBackground = -1;
    private int _skipBox = -1;

    // The root clips its own background (clip-path), so the background is painted with the root's box and not on the canvas.
    private bool _rootPaintsBackground;
    private int _scopes;

    // Scrolling and sticky positioning: the items that move with the host's scroll positions, patched in place.
    private const byte FlagScroller = 16;
    private const byte FlagScrollable = 32;
    private const byte FlagSticky = 64;
    private ScrollState? _scroll;
    private double _vw;

    // Tiles drawn one by one since the last full paint began (DisplayListLimits.MaxTileFills). A partial repaint adds to it; going over
    // there adds a diagnostic, which makes the partial repaint give way to a full one.
    private int _tileFills;
    private double _vh;
    private int _vpSource = -1;
    private ScrollRange _vpRange;
    private int _vpEntry;
    private int[] _scrollerFor = new int[64];
    private int[] _stickyAbove = new int[64];
    private int[] _scrollEntryOf = new int[64];
    private int[] _stickyEntryOf = new int[64];
    private PatchEntry[] _patch = new PatchEntry[16];
    private int _patchCount;
    private FragmentTree? _lastTree;

    private const byte PatchScrollKind = 0;
    private const byte PatchStickyKind = 1;
    private const byte PatchFixedKind = 2;
    private const byte PatchViewportKind = 3;
    private const byte PatchThumbKind = 4;
    private const byte PatchAnimTransformKind = 5;
    private const byte PatchAnimOpacityKind = 6;
    private const byte PatchAnchorShiftKind = 7;
    private const byte PatchAnimSvgKind = 11;
    private const int PartAnchorShift = 36;
    private const int PartMovedFixed = 61;

    private struct PatchEntry
    {
        public byte Kind;
        public int Box;
        public int Node;
        public int Generation;
        public int Fragment;
        public ulong Id;
        public float LastX;
        public float LastY;
        public ScrollRange Range;
        public int ParentEntry;
        public int BlockEntry; // the sticky entry that carries a sticky box's containing block, -1 for none
        public int ScrollerEntry;
        public int ScrollerEntryY;
        public Rect BorderBox;
        public Rect Cb;
        public Rect Port;
        public double MarginTop;
        public double MarginRight;
        public double MarginBottom;
        public double MarginLeft;
        public double Top;
        public double Right;
        public double Bottom;
        public double Left;
        public bool EndWinsX;
        public bool EndWinsY;
        public bool Shifts; // a fixed entry that also carries the default scroll shift of its fragment
        public double TotalX;
        public double TotalY;
        public double KeptX;
        public double KeptY;

        // A scrollbar thumb: the axis it moves along (0 vertical, 1 horizontal), whether it belongs to the viewport, and its travel.
        public byte Axis;
        public bool OnViewport;
        public double TrackLength;
        public double ThumbLength;

        // A scroll entry whose scope left out content beyond a margin: how far it may move from where it was painted before that content is needed.
        public double CullMargin;
        public float CullTy;
    }

    private struct Frame
    {
        public int Fragment;
        public int Phase;
        public int Cursor;
        public int PreClips;
        public bool Group;
        public bool Clip;
        public bool Outer;
        public bool Scroll;
        public bool Bars;
        public bool Gutter;
        public bool Host;
        public bool ClipProp;
        public bool ClampClip;
        public byte FxOuter;
        public byte FxInner;
        public ulong PreMask;
        public bool PreUndo;

        // A scroll scope that culls: what lies outside [CullLo, CullHi] (content coordinates) is not painted; see Painter.Cull.
        public bool CullOn;
        public int CullEntry;
        public double CullLo;
        public double CullHi;
        public double CullMargin;
        public float CullTy;
    }

    /// <summary>Paints <paramref name="fragments"/> into <paramref name="list"/>, which is cleared first.</summary>
    /// <param name="fragments">The laid-out tree.</param>
    /// <param name="list">The list to fill. A caller that retains lists passes the back list of a <see cref="RetainedDisplayList"/>.</param>
    /// <param name="options">The viewport.</param>
    /// <param name="cancellationToken">Checked every few hundred fragments.</param>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    /// <exception cref="OperationCanceledException">Cancelled; <paramref name="list"/> is partly filled.</exception>
    public void Paint(FragmentTree fragments, DisplayList list, in PaintOptions options = default, CancellationToken cancellationToken = default)
    {
        _journalValid = false;
        PaintCore(fragments, list, in options, cancellationToken);
    }

    private void PaintCore(FragmentTree fragments, DisplayList list, in PaintOptions options, CancellationToken cancellationToken, bool clear = true)
    {
        ArgumentNullException.ThrowIfNull(fragments);
        ArgumentNullException.ThrowIfNull(list);
        if (clear)
        {
            list.Clear();
            ForgetPaintInputs();
        }

        if (fragments.Count == 0)
        {
            return;
        }

        _tree = fragments;
        _list = list;
        _boxes = fragments.Boxes;
        _lastTree = fragments;
        ShareSystemFonts(list, options.Fonts, options.Images);
        bool remapped = list.RemapClashes;
        list.RemapClashes = true;
        try
        {
            // The whole pixels of the x origin shift the list; what is left of it, and all of the y origin, move the boxes before their
            // edges snap to device pixels, so a page whose content starts at a fractional offset snaps in page space.
            double originX = double.IsFinite(options.OriginX) ? options.OriginX : 0;
            double wholeX = Math.Truncate(originX);
            _preShiftX = originX - wholeX;
            _preShiftY = double.IsFinite(options.OriginY) ? options.OriginY : 0;
            bool shifted = wholeX != 0;
            if (shifted)
            {
                list.PushTransform(ItemId.Of(uint.MaxValue, 1), System.Numerics.Matrix3x2.CreateTranslation(-(float)wholeX, 0));
            }

            _token = cancellationToken;
            try
            {
                Run(options, cancellationToken);
            }
            finally
            {
                // Patches made later between paints must not see a token that belonged to this one.
                _token = default;
            }
            if (shifted)
            {
                list.PopTransform();
            }
        }
        finally
        {
            list.RemapClashes = remapped;
            _tree = null!;
            _list = null!;
            _boxes = null!;
        }
    }

    // Paints a nested document's page into a list that already holds the page around it, between the caller's clip and translation.
    // The frame's ids carry the salt, so they cannot clash with the outer page's.
    internal void PaintNested(FragmentTree fragments, DisplayList list, in PaintOptions options, ulong salt, CancellationToken cancellationToken)
    {
        _journalValid = false;
        ulong saved = list.IdSalt;
        list.IdSalt = salt;
        try
        {
            PaintCore(fragments, list, in options, cancellationToken, clear: false);
        }
        finally
        {
            list.IdSalt = saved;
        }
    }

    /// <summary>Paints into the back list of <paramref name="retained"/> and commits it, so <see cref="RetainedDisplayList.Damage"/> holds what changed.</summary>
    /// <param name="fragments">The laid-out tree.</param>
    /// <param name="retained">The retained list.</param>
    /// <param name="options">The viewport.</param>
    /// <param name="cancellationToken">Checked every few hundred fragments.</param>
    public void Paint(FragmentTree fragments, RetainedDisplayList retained, in PaintOptions options = default, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(retained);
        _journalValid = false;
        _journalRecoverable = false;
        _journalPending = false;
        _caretValid = false;
        _edCaretItem = -1;
        _edSlotFirst = -1;
        _edSlotsOk = false;
        _edEmpty = false;
        _cullTree = null;
        _cullRetained = null;
        PaintCore(fragments, retained.Begin(), options, cancellationToken);
        if (_cullUsed)
        {
            _cullTree = fragments;
            _cullRetained = retained;
            _cullVersion = fragments.Version;
            _cullOptions = options;
        }

        retained.Commit();
        RecordCaret(fragments, retained, in options);
        if (_journalPending)
        {
            RecordJournal(fragments, retained, in options);
        }
    }

    // The classification a paint of the same tree can start from (see Run). Set only by the paint that follows a scroll past the cull margin.
    private bool _reuseNext, _prepassNoPatch, _prepassElAny, _prepassClean, _prepassTags;
    private int _prepassVersion, _prepassCount, _prepassElLine;
    private FragmentTree? _prepassFor;

    // Whether the last full paint reused the classification, for tests.
    internal bool LastPaintReused;

    private void Run(in PaintOptions options, CancellationToken ct)
    {
        int n = _tree.Count;
        _n = n;
        EnsureCapacity(n);
        // Entries past the fragments stand for a cell's anchor (tags) and for content painted later (frames, collapsed borders).
        EnsureEntries((options.Frames is not null && _boxes.Styled.HasEmbedded) || _tree.HasTableBorders ? n * 3 : options.Tags ? n * 2 : n);

        _noPatch = options.Tags || Observer is not null;
        _hasWhole = false;
        _hasSticky = false;
        _painted.Clear();
        ForgetStamps();
        _framesMissed.Clear();
        _frameMet = false;
        _journalPending = false;
        _elAny = false;
        _elLine = -1;
        // A paint of the same tree again (a scroll past the margin) finds the classification of the last one still in the working arrays: the
        // fragments' places in the paint order do not depend on where the scroll containers stand.
        bool reuse = _reuseNext && !_trimmed && ReferenceEquals(_prepassFor, _tree) && _prepassVersion == _tree.Version && _prepassCount == n && _prepassClean && _prepassTags == options.Tags && _hid.Length >= n;
        _reuseNext = false;
        _prepassFor = null;
        LastPaintReused = reuse;
        if (!reuse)
        {
            Array.Fill(_listOf, -1, 0, n);
            _lists = 0;
            Array.Fill(_outlineHead, -1, 0, n);
            Array.Fill(_outlineTail, -1, 0, n);
            int boxCount = _boxes.Count;
            if (_boxOrdinal.Length < boxCount)
            {
                _boxOrdinal = new int[Math.Max(boxCount, _boxOrdinal.Length * 2)];
            }

            Array.Clear(_boxOrdinal, 0, boxCount);
            _sortCount = 0;
            _escapes.Clear();
            _has3D = false;
            _scrollingPerspective = false;
        }
        else
        {
            // What the last paint recorded while it drew: where each fragment's items went, and its scroll and sticky entries.
            Array.Fill(_spanStart, -1, 0, n);
            Array.Fill(_scrollEntryOf, -1, 0, n);
            Array.Fill(_stickyEntryOf, -1, 0, n);
            _noPatch = _prepassNoPatch;
            _hasWhole = _prepassWhole;
            _hasSticky = _prepassSticky;
            _elAny = _prepassElAny;
            _elLine = _prepassElLine;
        }

        _skipBackground = -1;
        _skipBox = -1;
        _rootPaintsBackground = false;
        _scopes = 0;
        _scroll = options.Scroll;
        _images = options.Images;
        ForgetAsked();
        _form = options.Form;
        _fonts = options.Fonts;
        _frames = options.Frames;
        _embedderDark = options.EmbedderDarkScheme;
        _smallResizeHandle = options.SmallResizeHandle;
        _noResizeHandle = options.NoResizeHandle;
        _formTheme = options.FormTheme;
        _dpr = options.DevicePixelRatio > 0 && double.IsFinite(options.DevicePixelRatio) ? options.DevicePixelRatio : 1;
        Diagnostics.Clear();
        _scopeLimitReported = false;
        _tileFills = 0;
        _vw = options.ViewportWidth;
        _vh = options.ViewportHeight;
        _patchCount = 0;
        _trimmed = false;
        _vpEntry = -1;
        ViewportOverflow.Resolve(_boxes, out _, out _, out _vpSource);
        _vpRange = _scroll is null ? default : ScrollState.GetViewportRange(_tree, _vw, _vh);

        ResolveEditing(in options);
        ResolveHostEditing(in options);
        ResolveSpelling(in options);
        ResolveHighlights(in options);
        PrepareTags(in options);
        _cullOn = !DisableCulling && !options.Tags && Observer is null && _hostEdit is null && _highlights is null && !_tree.HasTableBorders && !_tree.HasGapRules;
        _cullUsed = false;
        _cullEditFirst = -2;
        if (!reuse)
        {
            Prepass(n, ct);
        }

        _canvasStart = _list.Count;
        _canvasInRoot = RootGroupsCanvas();
        if (_canvasInRoot)
        {
            // Compositing 1 §3 and Filter Effects 1 §5: opacity, a blend mode or a filter on the root element applies to the canvas background too.
            _canvasRect = CanvasRect(options.ViewportWidth, options.ViewportHeight);
        }
        else
        {
            PaintCanvas(options);
        }

        _canvasCount = _list.Count - _canvasStart;
        if (!reuse)
        {
            LinkSorted();
        }

        _prepassFor = _tree;
        _prepassVersion = _tree.Version;
        _prepassCount = n;
        _prepassNoPatch = _noPatch;
        _prepassWhole = _hasWhole;
        _prepassSticky = _hasSticky;
        _prepassElAny = _elAny;
        _prepassElLine = _elLine;
        _prepassTags = options.Tags;
        _prepassClean = Diagnostics.Items.Count == 0 && Diagnostics.Dropped == 0;
        _running = true;
        try
        {
            Execute(ct);
        }
        finally
        {
            _running = false;
        }

        while (_list.TopIsTag)
        {
            _list.EndTag();
        }

        _vbStart = _list.Count;
        _vbEntry = _patchCount;
        PaintViewportScrollbars();
        _vbCount = _list.Count - _vbStart;
        _vbEntries = _patchCount - _vbEntry;

        _journalPending = !_noPatch && _list.Clashes == 0 && Diagnostics.Items.Count == 0 && Diagnostics.Dropped == 0;
    }

    private void EnsureCapacity(int n)
    {
        if (_hid.Length >= n)
        {
            return;
        }

        AllocateScratch(Math.Max(n, _hid.Length * 2));
    }

    // _flags and _nextEntry are also indexed by the entries that lie past the fragments.
    private void EnsureEntries(int entries)
    {
        if (_flags.Length < entries)
        {
            Array.Resize(ref _flags, Math.Max(entries, _flags.Length * 2));
        }

        if (_nextEntry.Length < entries)
        {
            Array.Resize(ref _nextEntry, Math.Max(entries, _nextEntry.Length * 2));
        }
    }

    // The per-fragment working arrays, all sized together.
    private void AllocateScratch(int size)
    {
        _flags = new byte[size];
        _hid = new byte[size];
        _contentLater = new bool[size];
        _bordersLater = new bool[size];
        _blendInside = new bool[size];
        _ownerFor = new int[size];
        _contextFor = new int[size];
        _listOf = new int[size];
        _head = new int[Math.Min(size, 16) * PhaseCount];
        _tail = new int[Math.Min(size, 16) * PhaseCount];
        _lists = 0;
        _nextEntry = new int[size];
        _outlineHead = new int[size];
        _outlineTail = new int[size];
        _nextOutline = new int[size];
        _listIndex = new int[size];
        _listCount = new int[size];
        _ordinal = new int[size];
        _fragBox = new int[size];
        _absX = new double[size];
        _absY = new double[size];
        _baseY = new double[size];
        _scrollerFor = new int[size];
        _stickyAbove = new int[size];
        _scrollEntryOf = new int[size];
        _stickyEntryOf = new int[size];
        _spanStart = new int[size];
        _spanCount = new int[size];
        _olStart = new int[size];
        _olCount = new int[size];
        _barStart = new int[size];
        _barCount = new int[size];
        _unitEnd = new int[size];
        _jflags = new byte[size];
        _phaseOf = new long[size];
        _deferOrder = new int[size];
        _planeRoot = new int[size];
        _planeDepth = new int[size];
        _rMark = new int[size];
        _rDone = new int[size];
        _rList = new int[size];
        _chain = new int[size];
    }

    /// <summary>
    /// Frees the per-fragment working arrays and what the in-place update path remembers about the last paint. The next paint
    /// is a full one and allocates them again. Between paints only, on the thread that paints.
    /// </summary>
    internal void TrimMemory()
    {
        // The patch entries and the fragment positions they read were freed with the arrays; only a paint rebuilds them.
        _trimmed = true;
        _spareB = null;
        _spareF = null;
        _spareZ = null;
        _spareI = null;
        _spareL = null;
        _spareD = null;
        _caretValid = false;
        _journalValid = false;
        _journalPending = false;
        _journalTree = null;
        _journalRetained = null;
        _cullTree = null;
        _cullRetained = null;
        _cullOptions = default;
        AllocateScratch(64);
    }

    // ------------------------------------------------------------------ classification

    private void Prepass(int n, CancellationToken ct)
    {
        int i = 0;
        int visited = 0;
        while (i >= 0)
        {
            if ((++visited & 511) == 0)
            {
                ct.ThrowIfCancellationRequested();
            }

            Visit(i);
            int c = _tree.FirstChildOf(i);
            if (c >= 0)
            {
                i = c;
                continue;
            }

            while (i >= 0)
            {
                PostVisit(i);
                int next = _tree.NextSiblingOf(i);
                if (next >= 0)
                {
                    i = next;
                    break;
                }

                i = _tree.ParentOf(i);
            }
        }
    }

    // Runs once a fragment's subtree has been classified. CSS Position 4 (painting order) and CSS Tables 3 §6: the collapsed borders of a table
    // are painted in front of the borders of the blocks its cells hold, so they get an entry of their own after all of the table's block entries.
    private void PostVisit(int i)
    {
        if (_hid[i] != 0 || !_tree.HasTableBorders || (FragmentKind)_tree.KindOf(i) != FragmentKind.Box)
        {
            return;
        }

        int box = _tree.BoxOf(i);
        if (box < 0 || _boxes.Make(box).Context != FormattingContext.Table || _boxes.Make(box).Values.BorderCollapse != BorderCollapseKind.Collapse)
        {
            return;
        }

        int entry = (2 * _n) + i;
        _bordersLater[i] = true;
        _flags[entry] = 0;
        _nextEntry[entry] = -1;
        AddEntry(_ownerFor[i], PhaseBlocks, entry);
    }

    private void Visit(int i)
    {
        VisitCore(i, true);
        if (_hid[i] != 0)
        {
            return;
        }

        FragmentKind kind = (FragmentKind)_tree.KindOf(i);
        if (kind == FragmentKind.Column)
        {
            _hasWhole = true;
            _jflags[i] |= JWhole;
        }

        if (kind != FragmentKind.Box)
        {
            return;
        }

        Box b = _boxes.Make(_tree.BoxOf(i));
        ref readonly ComputedValues v = ref b.Values;
        if (v.TextOverflow != TextOverflowKind.Clip && v.OverflowX != OverflowKind.Visible)
        {
            _elAny = true;
        }

        _jflags[i] = JournalFlagsOf(b, in v);
        if (_frames is not null && b.Kind == BoxKind.Replaced && !b.IsAnonymous && b.Node.Replaced == ReplacedKind.Embedded)
        {
            // A change to the box that shows a document paints the page again; what is inside it is painted by RepaintFrames.
            _jflags[i] |= JSpecial;
        }

        AddAnchor(i);
        if (v.HasOutline && v.Visibility == VisibilityKind.Visible)
        {
            // CSS2 Appendix E step 10: outlines are painted over everything else of their paint unit, in tree order.
            int owner = _ownerFor[i];
            if (owner == i && (_flags[i] & (FlagClips | FlagStackingContext)) == FlagClips && v.Position == PositionKind.Static && v.Floating == FloatKind.None
                && b.Level == BoxLevel.Block && _tree.ParentOf(i) is int po && po >= 0 && _tree.BoxOf(po) >= 0
                && _boxes.Make(_tree.BoxOf(po)).Context is not (FormattingContext.Flex or FormattingContext.Grid))
            {
                // A block that only clips is atomic for its content, but its own outline is not part of that: the outline is drawn over the
                // positioned descendants of the paint unit around it, outside the clip.
                owner = _ownerFor[po];
            }

            int t = _outlineTail[owner];
            if (t < 0)
            {
                _outlineHead[owner] = i;
            }
            else
            {
                _nextOutline[t] = i;
            }

            _outlineTail[owner] = i;
        }

        if (b.Level == BoxLevel.Block && v.Display.IsListItem && _ordinal[i] == 0)
        {
            int p = _tree.ParentOf(i);
            if (p >= 0)
            {
                _listIndex[i] = ++_listCount[p];
            }
        }
    }

    // link: this is the full classification pass, which also links the fragment into its owner's phase lists and resets the per-fragment
    // counters; without it only the values that follow from geometry and style are recomputed (see TryPatch).
    private double _preShiftX, _preShiftY;

    private void VisitCore(int i, bool link)
    {
        int parent = _tree.ParentOf(i);
        Rect bb = _tree.BorderBoxOf(i);
        if (parent < 0)
        {
            _absX[i] = bb.X - _preShiftX;
            _absY[i] = bb.Y - _preShiftY;
        }
        else
        {
            _absX[i] = _absX[parent] + bb.X;
            _absY[i] = _absY[parent] + bb.Y;
        }

        _flags[i] = 0;
        _fragBox[i] = _tree.BoxOf(i);
        _contentLater[i] = false;
        _bordersLater[i] = false;
        _blendInside[i] = false;
        _phaseOf[i] = 0;
        _deferOrder[i] = -1;
        _planeRoot[i] = 0;
        if ((FragmentKind)_tree.KindOf(i) == FragmentKind.Box && _boxes.Make(_tree.BoxOf(i)).Values is { Perspective: > 0, IsScrollContainer: true })
        {
            _scrollingPerspective = true;
        }

        if (link)
        {
            _nextEntry[i] = -1;
            _nextOutline[i] = -1;
            _listIndex[i] = 0;
            _listCount[i] = 0;
            _jflags[i] = 0;
            _spanStart[i] = -1;
            _spanCount[i] = 0;
            _olStart[i] = -1;
            _olCount[i] = 0;
            _barStart[i] = -1;
            _barCount[i] = 0;
        }

        FragmentKind kind = (FragmentKind)_tree.KindOf(i);
        int owner = parent < 0 ? i : _ownerFor[parent];
        int context = parent < 0 ? i : _contextFor[parent];
        _ownerFor[i] = owner;
        _contextFor[i] = context;
        _baseY[i] = parent < 0 ? _absY[i] : _baseY[parent];
        if (link)
        {
            _scrollEntryOf[i] = -1;
            _stickyEntryOf[i] = -1;
        }

        _scrollerFor[i] = parent < 0 ? -1 : ((_flags[parent] & FlagScroller) != 0 ? parent : _scrollerFor[parent]);
        _stickyAbove[i] = parent < 0 || (_flags[parent] & FlagScroller) != 0
            ? -1
            : ((_flags[parent] & FlagSticky) != 0 ? parent : _stickyAbove[parent]);

        // CSS Anchor Positioning 1 §6.6: a box hidden by position-visibility, and everything in it, takes no part in painting.
        _hid[i] = (byte)((parent >= 0 && _hid[parent] != 0) || (_tree.AnyHidden && (_tree.TraitsOf(i) & (byte)FragmentTraits.Hidden) != 0) ? 1 : 0);
        if (_hid[i] != 0)
        {
            return;
        }

        if (kind == FragmentKind.Line)
        {
            // A line cut into a column hangs under the column fragment: its frame is the multi-column container's.
            int frameParent = parent;
            while (frameParent >= 0 && (FragmentKind)_tree.KindOf(frameParent) == FragmentKind.Column)
            {
                frameParent = _tree.ParentOf(frameParent);
            }

            FlowFrame lineFrame = frameParent >= 0 && (FragmentKind)_tree.KindOf(frameParent) == FragmentKind.Box && _tree.BoxOf(frameParent) >= 0
                ? _boxes.Make(_tree.BoxOf(frameParent)).Values.OwnFrame
                : FlowFrame.HorizontalTb;
            if (lineFrame == FlowFrame.HorizontalTb)
            {
                _baseY[i] = _absY[i] + _tree.BaselineOf(i);
            }
            else
            {
                // A vertical line: _baseY holds the physical x of its baseline. Lines of vertical-lr are set like vertical-rl lines, with the
                // line-over side to the right (CSS Writing Modes 4 §7.5); sideways-lr has it on the left.
                _baseY[i] = lineFrame == FlowFrame.SidewaysLr ? _absX[i] + _tree.BaselineOf(i) : _absX[i] + bb.Width - _tree.BaselineOf(i);
            }

            return;
        }

        if (kind == FragmentKind.Column)
        {
            // A column holds no box: its content is painted by the multi-column container's stacking context in tree order.
            _ordinal[i] = 0;
            return;
        }

        int boxIndex = _tree.BoxOf(i);
        if (link)
        {
            _ordinal[i] = boxIndex >= 0 ? _boxOrdinal[boxIndex]++ : 0;
        }

        if (kind == FragmentKind.Text)
        {
            if (_tree.GlyphRunOf(i).IsValid)
            {
                _flags[i] = FlagIsText;
                if (link)
                {
                    AddEntry(owner, PhaseInlines, i);
                }
            }

            return;
        }

        Box box = _boxes.Make(boxIndex);
        ref readonly ComputedValues v = ref box.Values;
        if (box.Kind == BoxKind.Inline && v.Position == PositionKind.Relative && !double.IsNaN(_tree.BaselineOf(i)))
        {
            // CSS2 §9.4.3: a relatively positioned inline box is drawn shifted with its content, and the glyphs stand on that box's own
            // baseline (the fragment's line-over side plus its baseline offset), not on the line's, which stays where it was. In a
            // vertical line that is a physical x, as for the line itself.
            _baseY[i] = v.OwnFrame switch
            {
                FlowFrame.HorizontalTb => _absY[i] + _tree.BaselineOf(i),
                FlowFrame.SidewaysLr => _absX[i] + _tree.BaselineOf(i),
                _ => _absX[i] + bb.Width - _tree.BaselineOf(i),
            };
        }

        // CSS Overflow 3 §3.3: the box whose overflow went to the viewport neither clips nor scrolls.
        bool propagated = boxIndex == _vpSource;
        bool clips = !propagated && (v.OverflowX != OverflowKind.Visible || v.OverflowY != OverflowKind.Visible || v.HasPaintContainment);
        if (clips)
        {
            _flags[i] |= FlagClips;
        }

        if (v.Position == PositionKind.Sticky)
        {
            _flags[i] |= FlagSticky;
        }

        if (!propagated && v.IsScrollContainer)
        {
            _flags[i] |= FlagScroller;
            if (_scroll is not null && ScrollRange.Of(_tree, i, in v).CanScroll)
            {
                _flags[i] |= FlagScrollable;
            }
        }

        if (v.MixBlendMode != BlendMode.Normal && context >= 0)
        {
            _blendInside[context] = true;
        }

        if (!v.BackdropFilter.IsNone)
        {
            MarkBackdropRoot(parent);
        }

        if (parent < 0)
        {
            // The root element: a stacking context (CSS2 §9.9.1) painted first. Its background belongs to the canvas.
            _flags[i] |= FlagAtomic | FlagStackingContext;
            _ownerFor[i] = i;
            _contextFor[i] = i;
            return;
        }

        bool positioned = v.Position != PositionKind.Static;
        // Flexbox §4.3 and Grid 2 §9.1: flex and grid items paint like inline blocks, and z-index applies to them although they are not positioned.
        int parentBox = _tree.BoxOf(parent);
        bool item = parentBox >= 0 && v.Position != PositionKind.Absolute && v.Position != PositionKind.Fixed && v.Floating == FloatKind.None
            && _boxes.Make(parentBox).Context is FormattingContext.Flex or FormattingContext.Grid;
        bool zApplies = positioned || item;
        bool stacking = (positioned && (v.Position is PositionKind.Fixed or PositionKind.Sticky || !v.ZIndexAuto)) || (item && !v.ZIndexAuto) || ((positioned || item) && v.WillChangeZIndex) || (box.IsTransformable ? v.CreatesEffectContext : v.CreatesEffectContextOnInline || v.HasHostScope || v.WillChangePosition)
            || v.HasLayoutOrPaintContainment // Containment 2 §3.2, §3.3: layout and paint containment make a stacking context
            || v.TopLayerOrder > 0
            || SplitInlineEffects(boxIndex, out _, out _)
            // Transforms 2 §4.1.5: hiding the back face gives a participant in a 3D rendering context a plane of its own.
            || (v.BackfaceHidden && ThreeDimensional.Participates(this, i))
            // Transforms 2 §4.1.2: a positioned box of a 3D rendering context that no transform above it moves sorts among the planes, so it
            // keeps painting order with the coplanar ones; it is flat, and takes what it positions with it.
            || (_has3D && positioned && box.IsTransformable && ThreeDimensional.Participates(this, i) && ThreeDimensional.Unmoved(this, i))
            // The resize handle of a scroll container lies above its content, positioned and composited descendants included, as browsers
            // draw it: such a box paints them inside its own context.
            || (v.Ext.Resize != 0 && v.Control != Forms.ControlKind.TextArea && (_flags[i] & FlagScroller) != 0 && !_noResizeHandle);
        if (stacking)
        {
            // Compositing 1 §3: opacity below 1 paints like a positioned element with z-index 0 in a stacking context of its own.
            int z = zApplies && !v.ZIndexAuto ? v.ZIndex : 0;
            _has3D |= v.TransformStyle == TransformStyleKind.Preserve3D;
            bool backface = v.BackfaceHidden && ThreeDimensional.Participates(this, i);
            if ((box.IsTransformable && (v.HasTransform || v.WillChangeContainingBlock) || backface || (positioned && _has3D && ThreeDimensional.Unmoved(this, i))) && box.IsTransformable && v.TopLayerOrder == 0 && ThreeDimensional.Participates(this, i))
            {
                z = JoinContext(i, z);
            }

            _flags[i] |= FlagAtomic | FlagStackingContext;
            _ownerFor[i] = i;
            _contextFor[i] = i;
            _phaseOf[i] = (1L << 40) | (uint)z;
            if (link)
            {
                Defer(context, i, z);
            }

            return;
        }

        if (positioned)
        {
            // CSS2 §E.2 step 8: z-index auto is painted as if it made a stacking context, but its positioned descendants
            // belong to the parent's; they are found by this same walk and linked to the enclosing context.
            _flags[i] |= FlagAtomic;
            _ownerFor[i] = i;
            _phaseOf[i] = 1L << 40;
            if (link)
            {
                Defer(context, i, 0);
            }

            return;
        }

        if (v.Floating != FloatKind.None)
        {
            _flags[i] |= FlagAtomic;
            _ownerFor[i] = i;
            _phaseOf[i] = (2L << 40) | (uint)owner;
            if (link)
            {
                AddEntry(owner, PhaseFloats, i);
            }

            return;
        }

        if (box.Level == BoxLevel.Inline || item)
        {
            if (item || box.IsAtomicInline)
            {
                _flags[i] |= FlagAtomic;
                _ownerFor[i] = i;
            }

            _phaseOf[i] = (3L << 40) | (uint)owner;
            if (link)
            {
                AddEntry(owner, PhaseInlines, i);
            }

            return;
        }

        if (clips)
        {
            _flags[i] |= FlagAtomic;
            _ownerFor[i] = i;
        }

        _phaseOf[i] = (4L << 40) | (uint)owner;
        if (link)
        {
            AddEntry(owner, PhaseBlocks, i);
            if (_frames is not null && box.Kind == BoxKind.Replaced && box.Node.Replaced == ReplacedKind.Embedded)
            {
                // CSS2 Appendix E step 7: the content of a block-level replaced element is painted with the foreground, after the backgrounds
                // of later in-flow blocks, while its own background and border stay with step 4. Its content gets an entry of its own.
                int content = (2 * _n) + i;
                _contentLater[i] = true;
                _flags[content] = 0;
                _nextEntry[content] = -1;
                AddEntry(owner, PhaseInlines, content);
            }
        }
    }

    private int FirstEntry(int owner, int phase)
    {
        int list = _listOf[owner];
        return list < 0 ? -1 : _head[(list * PhaseCount) + phase];
    }

    private int AddList(int owner)
    {
        if ((_lists + 1) * PhaseCount > _head.Length)
        {
            Array.Resize(ref _head, _head.Length * 2);
            Array.Resize(ref _tail, _tail.Length * 2);
        }

        Array.Fill(_head, -1, _lists * PhaseCount, PhaseCount);
        Array.Fill(_tail, -1, _lists * PhaseCount, PhaseCount);
        _listOf[owner] = _lists;
        return _lists++;
    }

    private void AddEntry(int owner, int phase, int fragment)
    {
        int list = _listOf[owner];
        if (list < 0)
        {
            list = AddList(owner);
        }

        int slot = (list * PhaseCount) + phase;
        int t = _tail[slot];
        if (t < 0)
        {
            _head[slot] = fragment;
        }
        else
        {
            _nextEntry[t] = fragment;
        }

        _tail[slot] = fragment;
    }

    // Entries painted by a stacking context at its z-order steps are sorted by (z-index, tree order) once, globally, then linked
    // into their context's lists in that order. The key is unique, so the sort is deterministic.
    private void Defer(int context, int fragment, int z)
    {
        if (_sortCount == _sortKeys.Length)
        {
            Array.Resize(ref _sortKeys, _sortKeys.Length * 2);
            Array.Resize(ref _sortFrags, _sortFrags.Length * 2);
        }

        // CSS2 §9.4.2 / Appendix E: a positioned inline box split over lines paints at one place in tree order, so a later piece sorts
        // where its first piece does; a positioned box inside the later lines then still paints over the pieces, as it does over the first.
        int order = _sortCount;
        int box = (FragmentKind)_tree.KindOf(fragment) == FragmentKind.Box ? _tree.BoxOf(fragment) : -1;
        // Block-level boxes cut by a column or page break are not such pieces: each paints in its own fragmentainer, in tree order there
        // (CSS Break 3 §5), so a positioned block's later fragment must not sort before a sibling that first appears in an earlier column.
        int first = box >= 0 && _boxes.Make(box).Level == BoxLevel.Inline ? _tree.FirstFragmentOfBox(box) : -1;
        if (_planeRoot[fragment] > 0 && _deferOrder[_planeRoot[fragment]] >= 0)
        {
            // The planes of one context paint together where the establishing element does, ordered among themselves by depth.
            order = _deferOrder[_planeRoot[fragment]];
        }
        else if (first >= 0 && first != fragment && first < _deferOrder.Length && _deferOrder[first] >= 0)
        {
            order = _deferOrder[first];
        }
        else if (fragment < _deferOrder.Length)
        {
            _deferOrder[fragment] = order;
        }

        int rank = TopLayerRankOf(fragment);
        if (rank == 0 && ClipEscape(fragment) is var escape and >= 0)
        {
            _escapes.Add(fragment, escape);
        }

        if (rank > 0)
        {
            // The top layer sorts after every z-index, by its own ranking and then tree order.
            z = int.MaxValue;
            order = (rank << 24) | Math.Min(order, 0xFFFFFF);
        }

        _sortKeys[_sortCount] = (((long)z + 0x80000000L) << 32) | (uint)order;
        _sortFrags[_sortCount] = fragment;
        _sortCount++;
    }

    // Whether fragment a comes before fragment b in tree order. Fragment numbers follow tree order after a layout of the whole page, but a layout of one
    // box writes new fragments where it finds room, so pieces of one split box are compared by where they stand in the tree.
    private bool PrecedesInTree(int a, int b)
    {
        if (a == b)
        {
            return false;
        }

        int da = 0, db = 0;
        for (int x = a; (x = _tree.ParentOf(x)) >= 0;)
        {
            da++;
        }

        for (int x = b; (x = _tree.ParentOf(x)) >= 0;)
        {
            db++;
        }

        int ia = a, ib = b;
        int ca = -1, cb = -1;
        while (da > db)
        {
            ca = ia;
            ia = _tree.ParentOf(ia);
            da--;
        }

        while (db > da)
        {
            cb = ib;
            ib = _tree.ParentOf(ib);
            db--;
        }

        if (ia == ib)
        {
            // One holds the other: the outer one comes first.
            return ca < 0 && cb >= 0;
        }

        while (_tree.ParentOf(ia) != _tree.ParentOf(ib))
        {
            ia = _tree.ParentOf(ia);
            ib = _tree.ParentOf(ib);
        }

        for (int s = _tree.NextSiblingOf(ia); s >= 0; s = _tree.NextSiblingOf(s))
        {
            if (s == ib)
            {
                return true;
            }
        }

        return false;
    }

    private void LinkSorted()
    {
        _outOfFlowOrder.Apply(_tree, _boxes, _sortKeys, _sortFrags, _sortCount);
        _escapes.Apply(_tree, _contextFor, _sortKeys, _sortFrags, _sortCount);
        Array.Sort(_sortKeys, _sortFrags, 0, _sortCount);

        // The sort scrambles equal keys, and a box split over thousands of pages has thousands of pieces with one key. Pieces are
        // mostly made in tree order, so ordering each run by index first leaves the insertion sort below almost nothing to move.
        for (int start = 0, end = 1; end <= _sortCount; end++)
        {
            if (end == _sortCount || _sortKeys[end] != _sortKeys[start])
            {
                Array.Sort(_sortFrags, start, end - start);
                start = end;
            }
        }

        if (_has3D)
        {
            SortPlanes();
        }

        for (int k = 1; k < _sortCount; k++)
        {
            // Pieces of one split box share a key; keep them in the order they were made (insertion sort over each tiny run).
            for (int m = k; m > 0 && _sortKeys[m] == _sortKeys[m - 1] && _planeRoot[_sortFrags[m]] == 0 && PrecedesInTree(_sortFrags[m], _sortFrags[m - 1]); m--)
            {
                (_sortFrags[m], _sortFrags[m - 1]) = (_sortFrags[m - 1], _sortFrags[m]);
            }
        }

        for (int k = 0; k < _sortCount; k++)
        {
            int f = _sortFrags[k];
            int z = (int)((_sortKeys[k] >> 32) - 0x80000000L);
            int escape = _escapes.TargetOf(f);
            // A plane paints beside the element that establishes its 3D rendering context, not inside it.
            int plane = _planeRoot[f] > 0 ? _planeRoot[f] : f;
            int context = IsTopLayer(f) ? 0 : ContextOf(escape < 0 ? plane : escape);
            int phase = z < 0 ? PhaseNegative : (z == 0 ? PhaseZero : PhasePositive);
            AddEntry(context, phase, f);
        }
    }

    // Makes the fragment a plane of its 3D rendering context and returns the z-order step it paints at: the establishing element's.
    // A context established by the root element has nothing to paint beside, so its planes stay where they are.
    private int JoinContext(int f, int z)
    {
        int root = ThreeDimensional.Root(this, f);
        if (root <= 0 || (_flags[root] & FlagStackingContext) == 0 || (_phaseOf[root] >> 40) != 1)
        {
            return z;
        }

        if (_planeRoot[root] == 0)
        {
            _planeRoot[root] = root;
            _planeDepth[root] = DepthOfPlane(root);
        }

        _planeRoot[f] = root;
        _planeDepth[f] = DepthOfPlane(f);
        return (int)(uint)_phaseOf[root];
    }

    private int DepthOfPlane(int f)
    {
        if (!ThreeDimensional.Accumulated(this, f, out System.Numerics.Matrix4x4 m))
        {
            return 0;
        }

        Rect bb = _tree.BorderBoxOf(f);
        return ThreeDimensional.Depth(in m, _absX[f] + (bb.Width / 2), _absY[f] + (bb.Height / 2));
    }

    // Transforms 2 §4.1.2: back to front, coplanar planes in painting order. Planes that cross each other are not split: each is placed by
    // its centre.
    private void SortPlanes()
    {
        for (int start = 0, end = 1; end <= _sortCount; end++)
        {
            if (end == _sortCount || _sortKeys[end] != _sortKeys[start])
            {
                if (end - start > 1 && _planeRoot[_sortFrags[start]] > 0)
                {
                    // A span sorted with a delegate made once: Array.Sort with a comparer makes one for every call.
                    _planeOrder.Depth = _planeDepth;
                    _comparePlanes ??= _planeOrder.Compare;
                    _sortFrags.AsSpan(start, end - start).Sort(_comparePlanes);
                }

                start = end;
            }
        }
    }

    private readonly PlaneOrder _planeOrder = new();
    private Comparison<int>? _comparePlanes;

    // CSS Position 4 top layer (a modal dialog, a showing popover, the open drop-down list): painted last in the root stacking context, outside
    // the clips of its ancestors. The ranking orders them among themselves (TopLayerRank).
    private bool IsTopLayer(int f) => TopLayerRankOf(f) > 0;

    private int TopLayerRankOf(int f)
    {
        if ((FragmentKind)_tree.KindOf(f) != FragmentKind.Box)
        {
            return 0;
        }

        ref readonly ComputedValues v = ref _boxes.Make(_tree.BoxOf(f)).Values;
        return v.Control == Forms.ControlKind.SelectPopup ? TopLayerRank.Popup : v.TopLayerOrder;
    }

    // CSS Position 3 §3: a fixed box's containing block is the viewport, so the overflow clip of a scroller above its stacking context does not
    // clip it. A clip is one scope around everything its stacking context paints, so such a box is painted outside it: beside the outermost
    // stacking context that is clipped, at that context's z-order and after it in tree order, which keeps it above the context it is in
    // (CSS2 Appendix E: nothing of a stacking context is painted under its background). Returns that context, or -1 for a box that stays.
    private int ClipEscape(int f)
    {
        if ((FragmentKind)_tree.KindOf(f) != FragmentKind.Box || _boxes.Make(_tree.BoxOf(f)).Values.Position != PositionKind.Fixed)
        {
            return -1;
        }

        int context = ContextOf(f);
        if (context <= 0 || HasTransformedAncestor(f))
        {
            return -1;
        }

        int below = context, target = -1;
        for (int a = context, steps = 0; a > 0 && steps < MaxClipSteps; a = _tree.ParentOf(a), steps++)
        {
            if ((FragmentKind)_tree.KindOf(a) != FragmentKind.Box)
            {
                continue;
            }

            ref readonly ComputedValues av = ref _boxes.Make(_tree.BoxOf(a)).Values;
            if (av.CreatesEffectContext || av.CreatesFilterContainingBlock)
            {
                return -1;
            }

            if ((_flags[a] & FlagStackingContext) != 0)
            {
                below = a;
            }

            if ((_flags[a] & (FlagClips | FlagScroller)) != 0)
            {
                target = below;
            }
        }

        return target;
    }

    // The stacking context a deferred fragment paints in: its parent's context.
    private int ContextOf(int f)
    {
        int p = _tree.ParentOf(f);
        return p < 0 ? f : _contextFor[p];
    }

    // ------------------------------------------------------------------ canvas

    // The canvas covers the root's border box and overflow, and at least the viewport.
    private RectF CanvasRect(double viewportWidth, double viewportHeight)
    {
        Rect rb = _tree.BorderBoxOf(0);
        Rect ov = _tree.OverflowOf(0);
        double right = Math.Max(Math.Max(rb.Right, ov.Right), viewportWidth);
        double bottom = Math.Max(Math.Max(rb.Bottom, ov.Bottom), viewportHeight);
        double left = Math.Min(Math.Min(rb.X, ov.X), 0);
        double top = Math.Min(Math.Min(rb.Y, ov.Y), 0);
        return new RectF(C(left), C(top), C(right - left), C(bottom - top));
    }

    // Filter Effects 2 §2: the backdrop of a backdrop-filter stops at the nearest ancestor that is a backdrop root (opacity below 1, a filter,
    // a mask, a clip path, blending or a backdrop filter of its own). Those with a layer of their own already stop it; the others get one.
    private void MarkBackdropRoot(int parent)
    {
        for (int p = parent; p > 0; p = _tree.ParentOf(p))
        {
            if ((FragmentKind)_tree.KindOf(p) != FragmentKind.Box)
            {
                continue;
            }

            Box b = _boxes.Make(_tree.BoxOf(p));
            if (b.IsAnonymous)
            {
                continue;
            }

            ref readonly ComputedValues pv = ref b.Values;
            if (pv.CreatesEffectContext && (pv.ClipPath.Kind != ClipPathKind.None || !pv.BackdropFilter.IsNone))
            {
                _blendInside[p] = true;
                return;
            }

            if (pv.Opacity < 1.0 || !pv.Filter.IsNone || pv.Mask.HasImages || pv.MixBlendMode != BlendMode.Normal || pv.WillChangeEffects)
            {
                return;
            }
        }
    }

    // The values a box that split inline boxes is painted with; used up before the next box is entered.
    private ComputedValues _splitValues;

    // The opacity and mask of the inline boxes that hold a box painted apart from them: a block that splits them (CSS2 §9.2.1.1) or a float.
    private bool SplitInlineEffects(int box, out double opacity, out MaskSpec? mask)
    {
        opacity = 1;
        mask = null;
        int origin = _boxes.SplitOriginOf(box);
        if (origin < 0 && _boxes.Make(box) is { Values.Floating: not FloatKind.None, Parent: { IsNull: false, Kind: BoxKind.Inline } holder })
        {
            // A float does not split the inline box that holds it, but is painted apart from it all the same.
            origin = holder.Index;
        }

        for (int i = origin; i >= 0;)
        {
            Box inline = _boxes.Make(i);
            if (inline.Kind != BoxKind.Inline)
            {
                break;
            }

            ref readonly ComputedValues v = ref inline.Values;
            opacity *= Math.Clamp(v.Opacity, 0.0, 1.0);
            if (mask is null && v.Mask.HasImages)
            {
                mask = v.Mask;
            }

            i = inline.Parent.IsNull ? -1 : inline.Parent.Index;
        }

        return opacity < 1 || mask is not null;
    }

    private bool RootGroupsCanvas()
    {
        Box rootBox = _boxes.Make(_tree.BoxOf(0));
        if (rootBox.IsNull)
        {
            return false;
        }

        ref readonly ComputedValues rv = ref rootBox.Values;
        // The root group has a transparent backdrop (Compositing 1 §3): blends of its descendants meet the canvas background inside it.
        if (_blendInside[0])
        {
            return true;
        }

        return rv.CreatesEffectContext && (rv.Opacity < 1.0 || rv.AnimatesOpacity || rv.MixBlendMode != BlendMode.Normal || !rv.Filter.IsNone);
    }

    private void PaintCanvas(in PaintOptions options)
    {
        int root = 0;
        Box rootBox = _boxes.Make(_tree.BoxOf(root));
        if (rootBox.IsNull)
        {
            return;
        }

        _canvasRect = CanvasRect(_vw, _vh);

        ref readonly ComputedValues rv = ref rootBox.Values;
        ColorValue bg = rv.BackgroundColor;
        ComputedValues bgValues = rv;
        // Masking 1 §5.1 applies clip-path to the element and everything it paints; browsers include the root's background, which then
        // does not reach the canvas (Backgrounds 3 §2.11.2 leaves the propagation to the canvas for an unclipped root).
        if (rv.ClipPath.Kind != ClipPathKind.None && (bg.A > 0f || rv.Background.HasImages))
        {
            _rootPaintsBackground = true;
            return;
        }

        // Backgrounds 3 §2.11.2: a transparent HTML root takes the background of its body child.
        if (bg.A <= 0f && !rv.Background.HasImages && string.Equals(rootBox.Node.TagName, "html", StringComparison.Ordinal))
        {
            Box b = _boxes.BodyBox();
            if (!b.IsNull && ((rv.Contain | b.Values.Contain) & ViewportOverflow.PropagationBlockers) == 0)
            {
                bgValues = b.Values;
                bg = b.Values.BackgroundColor.Resolve(b.Values.Color);
                Fragment body = _tree.FragmentOf(b);
                if (!body.IsNull)
                {
                    _skipBackground = body.Index;
                    _skipBox = b.Index;
                }
            }
        }

        bool hasImages = bgValues.Background.HasImages;
        if (bg.A <= 0f && !hasImages)
        {
            // CSS Color Adjust 1 §2.3 (and Backgrounds 3 §2.11.2): a canvas with no background of its own takes the user agent's canvas color, which
            // follows the root's used color scheme. The light canvas is the surface the host draws on, so nothing is painted for it.
            // CSS Color Adjust 1 section 2.2: a document shown in an element of the same used color scheme has a transparent canvas; with
            // another scheme its canvas is opaque in its own scheme.
            // A host that gave the Canvas color (forced colors, an OS theme) has its own canvas, so that one is always drawn.
            bool hostCanvas = _embedderDark is null && HostColors?.TryGetValue("Canvas", rv.DarkScheme, out _) == true;
            if (hostCanvas || (_embedderDark is bool embedderDark ? embedderDark != rv.DarkScheme : rv.DarkScheme))
            {
                FillCanvas(in options, ToColor(Style.SystemColors.Canvas(rv.DarkScheme, HostColors), rv.Color));
            }

            return;
        }

        RectF canvas = _canvasRect;
        if (bg.A > 0f)
        {
            FillCanvas(in options, ToColor(bg, rv.Color));
        }

        if (hasImages)
        {
            // The layers are positioned against the root element's boxes and cover the whole canvas.
            BoxGeometry g = GeometryOf(root, in rv);
            var paint = new PaintColor(bgValues.Color.R, bgValues.Color.G, bgValues.Color.B, bgValues.Color.A);
            int firstPage = _tree.FirstChildOf(root);
            if ((_tree.DeferredRootFrame != FlowFrame.HorizontalTb || _tree.PageAreaHeights is not null) && firstPage >= 0 && (FragmentKind)_tree.KindOf(firstPage) == FragmentKind.Column)
            {
                // Paged output: each page's canvas shows its own slice of the root box taken whole, the pages end to end (down the page for a
                // horizontal root, from the left edge for a vertical one), so the layers are positioned over all the pages and clipped to the
                // one being painted.
                bool vertical = _tree.DeferredRootFrame != FlowFrame.HorizontalTb;
                int pages = 0;
                for (int c = firstPage; c >= 0; c = _tree.NextSiblingOf(c))
                {
                    pages++;
                }

                double[]? areaH = vertical ? null : _tree.PageAreaHeights;
                // The layers are placed against the root element's own box, which the pages cut into slices of their page areas' heights.
                double total = Math.Max(1, _tree.BorderBoxOf(root).Height);
                if (areaH is not null && areaH.Length > 1)
                {
                    // The root's box was laid out before the pages were cut and does not grow by what the cuts add (padding after a break, say),
                    // so the box the pages show is the earlier pages whole plus how far the last page's content reaches.
                    double used = 0;
                    int lastPage = firstPage;
                    for (int c = firstPage; c >= 0; c = _tree.NextSiblingOf(c))
                    {
                        lastPage = c;
                    }

                    for (int ch = _tree.FirstChildOf(lastPage); ch >= 0; ch = _tree.NextSiblingOf(ch))
                    {
                        Rect cb = _tree.BorderBoxOf(ch);
                        used = Math.Max(used, cb.Y + cb.Height);
                    }

                    double earlier = 0;
                    for (int i = 0; i < areaH.Length - 1; i++)
                    {
                        earlier += areaH[i];
                    }

                    total = Math.Max(total, earlier + Math.Min(used, areaH[^1]));
                }

                int index = 0;
                double before = 0;
                for (int c = firstPage; c >= 0; c = _tree.NextSiblingOf(c), index++)
                {
                    Rect pb = _tree.BorderBoxOf(c);
                    double ph = areaH is not null && index < areaH.Length ? areaH[index] : pb.Height;
                    var page = new RectF((float)_absX[c], (float)_absY[c], (float)pb.Width, (float)ph);
                    RectF whole = vertical
                        ? new RectF(page.X - (index * page.Width), page.Y, pages * page.Width, page.Height)
                        : new RectF(page.X, page.Y - (float)before, page.Width, (float)total);
                    before += ph;
                    BoxGeometry gp = g;
                    gp.Border = gp.Padding = gp.Content = whole;
                    PaintBackground(root, in bgValues, in gp, paint, true, in page);
                }
            }
            else
            {
                // One page, or a flow that was not cut into page fragments: the same layers, shown only inside the page areas.
                foreach (RectF area in options.PageAreas ?? [canvas])
                {
                    RectF shown = options.PageAreas is null ? area : Shifted(area);
                    PaintBackground(root, in bgValues, in g, paint, true, in shown);
                }
            }
        }
    }

    // CSS Paged Media 3 §3.1: the document canvas is painted in the page area, not in the page margins around it.
    private void FillCanvas(in PaintOptions options, PaintColor color)
    {
        if (options.PageAreas is not { } areas)
        {
            _list.FillRect(ItemId.Of(0, 5, 0), _canvasRect, color);
            return;
        }

        foreach (RectF area in areas)
        {
            _list.FillRect(ItemId.Of(0, 5, 0), Shifted(area), color);
        }
    }

    // A page area in the coordinates the boxes are painted in.
    private RectF Shifted(RectF area) => new(C(area.X - _preShiftX), C(area.Y - _preShiftY), area.Width, area.Height);

    // ------------------------------------------------------------------ execution

    private void Execute(CancellationToken ct, int root = 0)
    {
        int sp = 0;
        PushFrame(ref sp, root, 0);
        int steps = 0;
        while (sp > 0)
        {
            if ((++steps & 511) == 0)
            {
                ct.ThrowIfCancellationRequested();
            }

            int top = sp - 1;
            if (_stack[top].Phase < 0)
            {
                int enterStart = _list.Count;
                int entries = _patchCount;
                Enter(top);
                RecordEnter(top, enterStart, entries);
                _stack[top].Phase = 0;
                _stack[top].Cursor = FirstEntry(_stack[top].Fragment, 0);
                continue;
            }

            if (_stack[top].Phase >= PhaseCount)
            {
                int unit = _stack[top].Fragment;
                Exit(top);
                _unitEnd[unit] = _list.Count;
                sp--;
                continue;
            }

            int entry = _stack[top].Cursor;
            if (entry < 0)
            {
                int phase = ++_stack[top].Phase;
                if (phase < PhaseCount)
                {
                    _stack[top].Cursor = FirstEntry(_stack[top].Fragment, phase);
                }

                continue;
            }

            int phaseNow = _stack[top].Phase;
            _stack[top].Cursor = _nextEntry[entry];
            if ((_flags[entry] & FlagAtomic) != 0)
            {
                if (_elAny && AtomicHiddenByEllipsis(entry))
                {
                    continue;
                }

                if (_cullOn && !_elAny && phaseNow is PhaseBlocks or PhaseFloats or PhaseInlines && TryCullAtomic(entry, top))
                {
                    continue;
                }

                // Stacking-context children come from further up the tree than their parent, so the clips of the
                // containing blocks between are applied around them.
                ulong mask = 0;
                bool deferred = phaseNow is PhaseNegative or PhaseZero or PhasePositive && !IsTopLayer(entry);
                // Before the clips: they belong to the fixed box around the entry, which stays put too.
                bool undone = deferred && MovedIntoFixed(entry) && PushFixedTransform(Id2(entry, PartMovedFixed, 0));
                int clips = deferred ? PushDeferredClips(entry, _stack[top].Fragment, out mask) : 0;
                PushFrame(ref sp, entry, clips);
                _stack[sp - 1].PreUndo = undone;
                _stack[sp - 1].PreMask = mask;
            }
            else if (entry >= 2 * _n)
            {
                PaintDeferredContent(entry - (2 * _n));
            }
            else if ((_flags[entry] & FlagAnchor) != 0)
            {
                PaintAnchor(entry - _n);
            }
            else if ((_flags[entry] & FlagIsText) != 0)
            {
                SyncTags(entry, true);
                int start = _list.Count;
                if (!(_cullOn && !_elAny && TryCullText(entry, top)))
                {
                    PaintText(entry);
                }

                _spanStart[entry] = start;
                _spanCount[entry] = _list.Count - start;
            }
            else
            {
                SyncTags(entry, false);
                int start = _list.Count;
                if (!(_cullOn && !_elAny && TryCullBox(entry, top)))
                {
                    PaintBoxDecoration(entry);
                }

                _spanStart[entry] = start;
                _spanCount[entry] = _list.Count - start;
            }
        }
    }

    private void PushFrame(ref int sp, int fragment, int preClips)
    {
        if (sp == _stack.Length)
        {
            Array.Resize(ref _stack, _stack.Length * 2);
        }

        _stack[sp++] = new Frame { Fragment = fragment, Phase = -1, Cursor = -1, PreClips = preClips };
    }

    private void Enter(int top)
    {
        int f = _stack[top].Fragment;
        SyncTags(f, false);
        Box box = _boxes.Make(_tree.BoxOf(f));
        ref readonly ComputedValues v = ref box.Values;
        if (Observer is { } observer)
        {
            bool stackingContext = (_flags[f] & FlagStackingContext) != 0;
            observer.EnterUnit(_tree.Make(f), stackingContext || v.Position != PositionKind.Static || (_flags[f] & FlagClips) != 0, stackingContext, _list.Count);
        }

        // CSS Overflow 4 section 5.3.1: a float in a line-clamp container is clipped to the container's block-end content edge. The clip
        // is in the container's space, so it goes on before the float's own transform.
        if (v.Floating != FloatKind.None && _scopes < MaxScopes && ClampContainerBottom(f, out double clampBottom))
        {
            _list.PushClipRect(Id2(f, PartClampClip, 0), new RectF(C(-1e6), C(-1e6), C(2e6), C(Snap(clampBottom) + 1e6)));
            _scopes++;
            _stack[top].ClampClip = true;
        }

        // The opacity and mask of an inline box also cover the blocks that split it (CSS2 §9.2.1.1) and the floats in it. No patch of the
        // list follows a change of them from the inline box to those.
        if (SplitInlineEffects(_tree.BoxOf(f), out double splitOpacity, out MaskSpec? splitMask))
        {
            _splitValues = v;
            _splitValues.Opacity *= splitOpacity;
            if (splitMask is not null && !_splitValues.Mask.HasImages)
            {
                _splitValues.Mask = splitMask;
            }

            v = ref _splitValues;
            _noPatch = true;
        }

        if (_scroll is not null && PushOuterTransform(f, in v))
        {
            _stack[top].Outer = true;
        }

        if ((v.CreatesEffectContext || v.BackfaceHidden) && (_flags[f] & FlagStackingContext) != 0)
        {
            _stack[top].FxOuter = EnterTransform(f, in v);
        }

        // Filter Effects 2 §2: an element with a backdrop filter is a backdrop root, so what it contains composites as one unit even when
        // no descendant reads the backdrop. That is only visible where the element clips what it contains (the antialiased edge of a
        // rounded overflow clip rasterizes through the group), so the group is made there and a plain backdrop filter keeps drawing directly.
        bool backdropRoot = !v.BackdropFilter.IsNone && (_flags[f] & FlagClips) != 0 && _tree.FirstChildOf(f) >= 0 && _tree.ParentOf(f) >= 0;
        if ((v.Opacity < 1.0 || v.AnimatesOpacity || v.MixBlendMode != BlendMode.Normal || v.Isolate || v.WillChangeGroup || _blendInside[f] || backdropRoot) && (_flags[f] & FlagStackingContext) != 0 && ScopeRoom())
        {
            ItemId gid = Id(f, 4);
            _list.PushGroup(gid, (float)Math.Clamp(v.Opacity, 0.0, 1.0), v.MixBlendMode);
            if (v.AnimatesOpacity)
            {
                AddAnimEntry(PatchAnimOpacityKind, f, gid);
            }

            _scopes++;
            _stack[top].Group = true;
        }

        // Masking 1 Appendix A: the clip property clips an absolutely positioned box and what it contains; it sits outside the filter
        // (Filter Effects 1 §3: filter, then clip) and inside the element's transform.
        if (v.ClipRect is { } clipRect && v.Position is PositionKind.Absolute or PositionKind.Fixed && _scopes < MaxScopes)
        {
            _list.PushClipRect(Id2(f, PartClipProperty, 0), ClipPropertyRect(f, clipRect));
            _scopes++;
            _stack[top].ClipProp = true;
        }

        if (v.CreatesEffectContext && (_flags[f] & FlagStackingContext) != 0)
        {
            byte inner = EnterFx(f, in v, 0);
            _stack[top].FxInner = inner;
            if (!v.BackdropFilter.IsNone && _scopes < MaxScopes - 1 && _tree.ParentOf(f) >= 0)
            {
                // Filter Effects 2 §2: the element's group, filter and mask apply to the filtered backdrop, which lies below them.
                int through = (_stack[top].Group ? 1 : 0) + ((inner & FxMask) != 0 ? 1 : 0) + ((inner & FxClipMask) != 0 ? 1 : 0) + ((inner & FxFilter) != 0 ? 1 : 0);
                for (int k = top - 1; k >= 0 && through < 8; k--)
                {
                    // Ancestors whose group exists only to isolate blending (isolation, a blending descendant) are not backdrop roots: look through.
                    ref Frame af = ref _stack[k];
                    if ((af.FxInner & (FxMask | FxClipMask | FxFilter)) != 0)
                    {
                        break;
                    }

                    if (!af.Group)
                    {
                        continue;
                    }

                    ref readonly ComputedValues av = ref _boxes.Make(_tree.BoxOf(af.Fragment)).Values;
                    if (af.Fragment == 0 || av.Opacity < 1.0 || av.AnimatesOpacity || av.MixBlendMode != BlendMode.Normal || av.WillChangeEffects
                        || av.ClipPath.Kind != ClipPathKind.None || !av.BackdropFilter.IsNone)
                    {
                        break;
                    }

                    through++;
                }
                PaintBackdropFilter(f, in v, through);
            }
        }

        // The host scope sits inside the element's transform, opacity group, mask and filter and around its own box decoration, overflow
        // clip and descendants, so a host that splits the list by scope draws the element's effects around the whole pass.
        if (v.HasHostScope && (_flags[f] & FlagStackingContext) != 0 && _scopes < MaxScopes)
        {
            _list.PushHostScope(Id2(f, PartHostScope, 0), v.HostScope);
            _scopes++;
            _stack[top].Host = true;
        }

        if (f == 0 && _canvasInRoot)
        {
            PaintCanvas(_journalOptions);
        }

        // The root's background went to the canvas (Backgrounds 3 §2.11.2); its border is its own.
        PaintBoxDecoration(f);

        if ((_flags[f] & FlagClips) != 0 && ScopeRoom())
        {
            PushOverflowClip(f, in v, Id(f, 5));
            _scopes++;
            _stack[top].Clip = true;
            if (ScrollbarBits.Applies(in v) && _scopes < MaxScopes)
            {
                // Overflow 3 §3: the scrollbars take room from the scrollport, so content never paints under them (the bars themselves are
                // drawn after this inner clip is gone).
                ScrollbarBits.PhysicalGuttersOf(_boxes, _tree.BoxOf(f), in v, out double gl, out double gr, out double gb);
                if (gl != 0 || gr != 0 || gb != 0)
                {
                    Rect gbb = _tree.BorderBoxOf(f);
                    Insets gborder = _tree.BorderOf(f);
                    double gx = _absX[f] + gborder.Left + gl, gy = _absY[f] + gborder.Top;
                    double gw = Math.Max(0, gbb.Width - gborder.Horizontal - gl - gr), gh = Math.Max(0, gbb.Height - gborder.Vertical - gb);
                    _list.PushClipRect(Id(f, 58), new RectF(C(gx), C(gy), C(gw), C(gh)));
                    _scopes++;
                    _stack[top].Gutter = true;
                }
            }

            if ((_flags[f] & FlagScrollable) != 0 && _scopes < MaxScopes)
            {
                // The content scrolls inside the clip, which stays put.
                PushScrollTransform(f, Id(f, 6), in v);
                _stack[top].Scroll = true;
                if (_cullOn)
                {
                    BeginCull(top, f);
                }
            }

            _stack[top].Bars = _boxes.BarsOf(_tree.BoxOf(f)) != 0;
        }

        // CSS Gaps 1 §3: decorations sit just above the container's border and background, below its items, and they scroll with the
        // content of a scroll container, so they are drawn inside its clip and scroll transform.
        if (_tree.HasGapRules)
        {
            PaintGapRules(f, in v);
        }
    }

    private void Exit(int top)
    {
        int frag = _stack[top].Fragment;
        PaintOutlines(frag, false);
        if (_stack[top].Scroll)
        {
            _list.PopTransform();
            _scopes--;
        }

        if (_stack[top].Gutter)
        {
            _list.PopClip();
            _scopes--;
        }

        if (_stack[top].Clip)
        {
            // The scrollbars sit above the content, still inside the clip, and stay put while the content scrolls.
            if (_stack[top].Bars)
            {
                int barsAt = _list.Count;
                PaintBoxScrollbars(frag, in _boxes.Make(_tree.BoxOf(frag)).Values);
                _barStart[frag] = barsAt;
                _barCount[frag] = _list.Count - barsAt;
            }

            PaintBoxResizer(frag, in _boxes.Make(_tree.BoxOf(frag)).Values);

            _list.PopClip();
            _scopes--;
        }

        PaintOutlines(frag, true);
        if (_stack[top].Host)
        {
            _list.PopHostScope();
            _scopes--;
        }

        ExitFx(_stack[top].FxInner);
        if (_stack[top].ClipProp)
        {
            _list.PopClip();
            _scopes--;
        }

        if (_stack[top].Group)
        {
            _list.PopGroup();
            _scopes--;
        }

        ExitTransform(_stack[top].FxOuter);

        if (_stack[top].Outer)
        {
            _list.PopTransform();
            _scopes--;
        }

        if (_boxes.Styled.HasForeign && _boxes.Make(_tree.BoxOf(frag)).Node is { IsNull: false } foreign && foreign.ForeignTail is { } tail)
        {
            PaintForeignTail(frag, tail);
        }

        if (_stack[top].ClampClip)
        {
            _list.PopClip();
            _scopes--;
        }

        ulong mask = _stack[top].PreMask;
        for (int k = _stack[top].PreClips; k > 0; k--)
        {
            if ((mask & (1UL << (k - 1))) != 0)
            {
                _list.PopTransform();
                _scopes--;
            }

            _list.PopClip();
            _scopes--;
        }

        if (_stack[top].PreUndo)
        {
            _list.PopTransform();
            _scopes--;
        }

        Observer?.ExitUnit(_tree.Make(frag), _list.Count);
    }

    // ------------------------------------------------------------------ scroll and sticky patch items

    private int AddEntry(byte kind, int box, ulong id)
    {
        if (_patchCount == _patch.Length)
        {
            Array.Resize(ref _patch, _patch.Length * 2);
        }

        int scrollNode = box >= 0 ? _boxes.NodeIndexOf(box) : -1;
        _patch[_patchCount] = new PatchEntry { Kind = kind, Box = box, Node = scrollNode, Generation = scrollNode >= 0 ? _boxes.Styled.GenerationOf(scrollNode) : -1, Id = id, ParentEntry = -1, BlockEntry = -1, ScrollerEntry = -1, ScrollerEntryY = -1 };
        return _patchCount++;
    }

    private void PushScrollTransform(int f, ItemId id, in ComputedValues v)
    {
        int k = AddEntry(PatchScrollKind, _tree.BoxOf(f), id.Value);
        _patch[k].Range = ScrollRange.Of(_tree, f, in v);
        if (_scrollEntryOf[f] < 0)
        {
            _scrollEntryOf[f] = k;
        }

        ComputeEntry(k, out float tx, out float ty);
        _patch[k].LastX = tx;
        _patch[k].LastY = ty;
        _list.PushTransform(id, Matrix3x2.CreateTranslation(tx, ty));
        _scopes++;
    }

    // The viewport's scroll (around everything), the counter-scroll of fixed boxes, and the shift of sticky boxes.
    private bool PushOuterTransform(int f, in ComputedValues v)
    {
        if (_scopes >= MaxScopes)
        {
            return false;
        }

        int k;
        ItemId id;
        if (f == 0)
        {
            if (!_vpRange.CanScroll)
            {
                return false;
            }

            id = ItemId.Of(0, 6, 0);
            k = AddEntry(PatchViewportKind, -1, id.Value);
            _vpEntry = k;
            _patch[k].Range = _vpRange;
        }
        else if (v.Position == PositionKind.Fixed && !HasTransformedAncestor(f) && !ScrollUndoneAround(f))
        {
            if (!_vpRange.CanScroll)
            {
                return false;
            }

            id = Id(f, 8);
            k = AddEntry(PatchFixedKind, _tree.BoxOf(f), id.Value);
            _patch[k].Range = _vpRange;
            if (_tree.AnyScrollShift && _tree.ScrollShiftBoxOf(f) >= 0)
            {
                _patch[k].Fragment = f;
                _patch[k].Shifts = true;
            }
        }
        else if (v.Position is PositionKind.Absolute or PositionKind.Fixed && _tree.AnyScrollShift && _tree.ScrollShiftBoxOf(f) >= 0)
        {
            id = Id2(f, PartAnchorShift, 0);
            k = AddEntry(PatchAnchorShiftKind, _tree.BoxOf(f), id.Value);
            _patch[k].Fragment = f;
        }
        else if (v.Position == PositionKind.Sticky)
        {
            k = AddSticky(f, in v, out id);
            if (k < 0)
            {
                return false;
            }
        }
        else
        {
            return false;
        }

        ComputeEntry(k, out float tx, out float ty);
        _patch[k].LastX = tx;
        _patch[k].LastY = ty;
        _list.PushTransform(id, Matrix3x2.CreateTranslation(tx, ty));
        _scopes++;
        return true;
    }

    private int AddSticky(int f, in ComputedValues v, out ItemId id)
    {
        id = default;
        var geometry = default(PatchEntry);
        if (!MeasureSticky(f, in v, ref geometry))
        {
            return -1;
        }

        id = Id(f, 7);
        int k = AddEntry(PatchStickyKind, _tree.BoxOf(f), id.Value);
        ref PatchEntry e = ref _patch[k];
        MeasureSticky(f, in v, ref e);
        e.Fragment = f;
        // A box inside a fixed box does not move when the viewport scrolls, so it sticks as if the viewport were not scrolled.
        int sx = StickyScrollerOf(f, vertical: false), sy = StickyScrollerOf(f, vertical: true);
        e.ScrollerEntry = sx >= 0 ? _scrollEntryOf[sx] : ScrollUndoneAround(f) ? -1 : _vpEntry;
        e.ScrollerEntryY = sy >= 0 ? _scrollEntryOf[sy] : ScrollUndoneAround(f) ? -1 : _vpEntry;
        int above = _stickyAbove[f];
        e.ParentEntry = above >= 0 ? _stickyEntryOf[above] : -1;
        int holder = StickyPositioning.ContainingBlockOf(_tree, f);
        while (above >= 0 && holder >= 0 && !IsAncestorOrSelf(above, holder))
        {
            above = _stickyAbove[above];
        }

        e.BlockEntry = above >= 0 && holder >= 0 ? _stickyEntryOf[above] : -1;
        _stickyEntryOf[f] = k;
        return k;
    }

    // The scroll container a sticky box sticks to on one axis is the nearest one on its containing block chain that scrolls that way: a
    // fixed or absolutely positioned box around it may leave a scroll container it is written in. -1 for the viewport.
    private int StickyScrollerOf(int f, bool vertical)
    {
        if (_scrollerFor[f] < 0)
        {
            return -1;
        }

        int s = ContainingBlockOf(f);
        for (int steps = 0; s >= 0 && steps < MaxClipSteps; steps++)
        {
            if ((_flags[s] & FlagScroller) != 0 && StickyPositioning.ScrollsAlong(in _boxes.Make(_tree.BoxOf(s)).Values, vertical))
            {
                break;
            }

            s = ContainingBlockOf(s);
        }

        return s;
    }

    // The view a box sticks within, from one of its scroll containers, or the viewport.
    private Rect StickyPortOf(int s)
    {
        if (s < 0)
        {
            return new Rect(0, 0, _vw, _vh);
        }

        Rect sb = _tree.BorderBoxOf(s);
        Insets si = _tree.BorderOf(s);
        // The insets are measured from the scroll container's content edges, as the hit tester does (CSS Position 3 section 3.4).
        Insets sPad = _tree.PaddingOf(s);
        ScrollbarBits.PhysicalGuttersOf(_boxes, _tree.BoxOf(s), in _boxes.Make(_tree.BoxOf(s)).Values, out double gl, out double gr, out double gb);
        return new Rect(_absX[s] + si.Left + gl + sPad.Left, _absY[s] + si.Top + sPad.Top, Math.Max(0, sb.Width - si.Horizontal - gl - gr - sPad.Horizontal), Math.Max(0, sb.Height - si.Vertical - gb - sPad.Vertical));
    }

    // CSS Position 3 §3.4: everything the shift needs is recorded in document space, so a scroll change is arithmetic only. False when the box cannot stick.
    private bool MeasureSticky(int f, in ComputedValues v, ref PatchEntry e)
    {
        int p = StickyPositioning.ContainingBlockOf(_tree, f);
        if (p < 0)
        {
            return false;
        }

        int sx = StickyScrollerOf(f, vertical: false), sy = StickyScrollerOf(f, vertical: true);
        if ((sx < 0 || sy < 0) && (!(_vw > 0) || !(_vh > 0)))
        {
            return false;
        }

        Rect across = StickyPortOf(sx), down = sy == sx ? across : StickyPortOf(sy);
        var port = new Rect(across.X, down.Y, across.Width, down.Height);

        double top = InsetOf(v.Top, port.Height), bottom = InsetOf(v.Bottom, port.Height);
        double left = InsetOf(v.Left, port.Width), right = InsetOf(v.Right, port.Width);
        if (double.IsNaN(top) && double.IsNaN(bottom) && double.IsNaN(left) && double.IsNaN(right))
        {
            return false;
        }

        Rect pb = _tree.BorderBoxOf(p);
        Insets pBorder = _tree.BorderOf(p);
        Insets pPad = _tree.PaddingOf(p);
        double cbW = Math.Max(0, pb.Width - pBorder.Horizontal - pPad.Horizontal);
        double cbH = Math.Max(0, pb.Height - pBorder.Vertical - pPad.Vertical), cbRectW = cbW;
        double fromX = 0, fromY = 0;
        // A box whose containing block is the scroll container itself is held to the container's scrollable overflow, not to the content
        // box that scrolls away under it: a header at the top of a fixed-height scroller keeps sticking through all of its content.
        // The overflow of a reversed scroller lies before its content box.
        if (p == sx && sx >= 0)
        {
            ScrollRange pr = ScrollRange.Of(_tree, sx, in _boxes.Make(_tree.BoxOf(sx)).Values);
            cbRectW = Math.Max(cbW, port.Width + (pr.MaxX - pr.MinX));
            fromX = pr.MinX;
        }

        if (p == sy && sy >= 0)
        {
            ScrollRange pr = ScrollRange.Of(_tree, sy, in _boxes.Make(_tree.BoxOf(sy)).Values);
            cbH = Math.Max(cbH, port.Height + (pr.MaxY - pr.MinY));
            fromY = pr.MinY;
        }

        var cb = new Rect(
            _absX[p] + pBorder.Left + pPad.Left + fromX,
            _absY[p] + pBorder.Top + pPad.Top + fromY,
            cbRectW,
            cbH);
        Rect bb = _tree.BorderBoxOf(f);

        e.BorderBox = new Rect(_absX[f], _absY[f], bb.Width, bb.Height);
        e.Cb = cb;
        e.Port = port;
        e.MarginTop = MarginOf(v.MarginTop, cbW);
        e.MarginRight = MarginOf(v.MarginRight, cbW);
        e.MarginBottom = MarginOf(v.MarginBottom, cbW);
        e.MarginLeft = MarginOf(v.MarginLeft, cbW);
        e.Top = top;
        e.Right = right;
        e.Bottom = bottom;
        e.Left = left;
        StickyPositioning.ReversedAxes(in _boxes.Make(_tree.BoxOf(p)).Values, out e.EndWinsX, out e.EndWinsY);
        return true;
    }

    // A layout may move or resize what holds a sticky box (its containing block, its scroll container) while the box itself stands: the entries take the
    // new measures, and the scroll patch that follows moves what is now stuck elsewhere. False when an entry cannot be measured again.
    private bool RemeasureStickies()
    {
        for (int k = 0; k < _patchCount; k++)
        {
            if (_patch[k].Kind != PatchStickyKind)
            {
                continue;
            }

            int f = _patch[k].Fragment;
            int box = f >= 0 && f < _n ? _tree.BoxOf(f) : -1;
            if (box != _patch[k].Box || !MeasureSticky(f, in _boxes.Make(box).Values, ref _patch[k]))
            {
                return false;
            }
        }

        return true;
    }

    private static double InsetOf(Length l, double basis) =>
        l.Kind is LengthKind.Px or LengthKind.Percent or LengthKind.Calc ? l.Resolve(basis) : double.NaN;

    private static double MarginOf(Length l, double basis)
    {
        double m = l.Kind is LengthKind.Px or LengthKind.Percent or LengthKind.Calc ? l.Resolve(basis) : 0;
        return double.IsNaN(m) ? 0 : m;
    }

    private double ShiftSnapped(double from, double shift) =>
        shift == 0 ? 0 : (Math.Floor(((from + shift) * _dpr) + 0.5) - Math.Floor((from * _dpr) + 0.5)) / _dpr;

    private void OffsetOf(int entry, out double x, out double y)
    {
        x = y = 0;
        if (entry < 0 || _scroll is null)
        {
            return;
        }

        ref PatchEntry e = ref _patch[entry];
        if (e.Kind == PatchViewportKind)
        {
            x = e.Range.ClampX(_scroll.ViewportX);
            y = e.Range.ClampY(_scroll.ViewportY);
        }
        else
        {
            x = e.Range.ClampX(_scroll.RequestedX(e.Node, e.Generation));
            y = e.Range.ClampY(_scroll.RequestedY(e.Node, e.Generation));
        }
    }

    // CSS Anchor Positioning 1 §3.5, default scroll shift: a box aligned to its default anchor follows the anchor when a scroll container
    // that holds the anchor but not the box scrolls (and, for a fixed box, when the viewport does), as if it were transformed by the
    // anchor's own scroll. The scroll containers are found from the fragments, so the entry needs no list of them.
    private void AnchorShiftOf(int f, out double dx, out double dy)
    {
        dx = dy = 0;
        int box = _tree.ScrollShiftBoxOf(f);
        int a = box < 0 || _scroll is null ? -1 : _tree.FirstFragmentOfBox(box);
        if (a < 0)
        {
            return;
        }

        bool isFixed = _boxes.Make(_tree.BoxOf(f)).Values.Position == PositionKind.Fixed && !HasTransformedAncestor(f);
        AnchorScroll.Of(_tree, _scroll!, a, AnchorScroll.ContainingBlockOf(_tree, f, _boxes.Make(_tree.BoxOf(f)).Values.Position), isFixed, _vpSource, _vw, _vh, out double sx, out double sy);
        (double usedX, double usedY) = _tree.ScrollShiftUsedOf(f);
        int axes = _tree.ScrollShiftAxesOf(f);
        dx = (axes & 1) != 0 ? sx - usedX : 0;
        dy = (axes & 2) != 0 ? sy - usedY : 0;
    }

    private bool IsFixedBox(int f) =>
        (FragmentKind)_tree.KindOf(f) == FragmentKind.Box && _boxes.Make(_tree.BoxOf(f)).Values.Position == PositionKind.Fixed;

    // Whether a fixed box around this one already undoes the viewport's scroll for it: one scroll must be undone once. Its transform is
    // around everything painted in it, but not around a box painted elsewhere (the top layer, or a fixed box moved out of a clip).
    private bool ScrollUndoneAround(int f)
    {
        if (!_vpRange.CanScroll)
        {
            return false;
        }

        for (int x = f, steps = 0; steps < MaxClipSteps; steps++)
        {
            if (IsTopLayer(x))
            {
                return false;
            }

            if (MovedIntoFixed(x))
            {
                return true;
            }

            int beside = _escapes.TargetOf(x);
            x = _tree.ParentOf(beside < 0 ? x : beside);
            if (x < 0)
            {
                return false;
            }

            if (IsFixedBox(x) && !HasTransformedAncestor(x))
            {
                return true;
            }
        }

        return false;
    }

    // A box drawn outside the fixed box that holds it (see ClipEscapes) has to undo the viewport's scroll itself. A fixed box does that anyway.
    private bool MovedIntoFixed(int f)
    {
        if (_escapes.TargetOf(f) < 0 || IsFixedBox(f))
        {
            return false;
        }

        for (int c = ContainingBlockOf(f), steps = 0; c >= 0 && steps < MaxClipSteps; c = ContainingBlockOf(c), steps++)
        {
            if (IsFixedBox(c) && !HasTransformedAncestor(c))
            {
                return true;
            }
        }

        return false;
    }

    private bool IsAncestorOrSelf(int ancestor, int f)
    {
        for (int p = f, steps = 0; p >= 0 && steps < 4096; p = _tree.ParentOf(p), steps++)
        {
            if (p == ancestor)
            {
                return true;
            }
        }

        return false;
    }

    // The translation an entry's transform item should have for the host's current scroll positions.
    private void ComputeEntry(int k, out float tx, out float ty)
    {
        ref PatchEntry e = ref _patch[k];
        double x, y;
        switch (e.Kind)
        {
            case PatchStickyKind:
                double bx = 0, by = 0;
                if (e.ParentEntry >= 0)
                {
                    bx = _patch[e.ParentEntry].TotalX;
                    by = _patch[e.ParentEntry].TotalY;
                }

                double cbx = 0, cby = 0;
                if (e.BlockEntry >= 0)
                {
                    cbx = _patch[e.BlockEntry].TotalX;
                    cby = _patch[e.BlockEntry].TotalY;
                }

                OffsetOf(e.ScrollerEntry, out double sx, out double sy);
                if (e.ScrollerEntryY != e.ScrollerEntry)
                {
                    OffsetOf(e.ScrollerEntryY, out _, out sy);
                }

                StickyPositioning.Offset(
                    e.BorderBox.Translate(bx, by), e.MarginTop, e.MarginRight, e.MarginBottom, e.MarginLeft,
                    e.Cb.Translate(cbx, cby), e.Port, sx, sy, e.Top, e.Right, e.Bottom, e.Left, out x, out y, e.EndWinsX, e.EndWinsY);
                // The box was painted snapped where it stands, so it moves by whole device pixels to land snapped where it sticks.
                x = ShiftSnapped(e.BorderBox.X + bx, x);
                y = ShiftSnapped(e.BorderBox.Y + by, y);
                e.TotalX = bx + x;
                e.TotalY = by + y;
                break;
            case PatchFixedKind:
                x = e.Range.ClampX(_scroll!.ViewportX);
                y = e.Range.ClampY(_scroll.ViewportY);
                if (e.Shifts)
                {
                    AnchorShiftOf(e.Fragment, out double fx, out double fy);
                    x += fx;
                    y += fy;
                }

                break;
            case PatchAnchorShiftKind:
                AnchorShiftOf(e.Fragment, out x, out y);
                break;
            case PatchThumbKind:
            {
                // The thumb's offset along its track follows where the scroll position sits in its range; whole pixels, rounded down.
                bool vertical = e.Axis == 0;
                double min = vertical ? e.Range.MinY : e.Range.MinX, max = vertical ? e.Range.MaxY : e.Range.MaxX;
                double pos;
                if (e.OnViewport)
                {
                    pos = vertical ? e.Range.ClampY(_scroll!.ViewportY) : e.Range.ClampX(_scroll!.ViewportX);
                }
                else
                {
                    pos = vertical ? e.Range.ClampY(_scroll!.RequestedY(e.Node, e.Generation)) : e.Range.ClampX(_scroll!.RequestedX(e.Node, e.Generation));
                }

                double fraction = max > min ? (pos - min) / (max - min) : 0;
                double d = Math.Floor((Math.Clamp(fraction, 0, 1) * (e.TrackLength - e.ThumbLength)) + 1e-9);
                x = vertical ? 0 : d;
                y = vertical ? d : 0;
                break;
            }

            default:
                OffsetOf(k, out x, out y);
                x = 0.0 - x;
                y = 0.0 - y;
                break;
        }

        tx = (float)Math.Clamp(x, -5e8, 5e8);
        ty = (float)Math.Clamp(y, -5e8, 5e8);
    }

    /// <summary>
    /// Brings the scroll and sticky items of the last paint up to date with the host's scroll positions, in place: no relayout, no
    /// repaint, no allocation. Only the items whose translation changed are patched, so the damage covers just the scrolled areas.
    /// Call it after changing a position on the <see cref="ScrollState"/> the last paint used, with the list that paint produced.
    /// </summary>
    /// <param name="retained">The retained list holding the last painted frame.</param>
    /// <remarks>
    /// A paint leaves out text and box decorations that lie further than a page outside a scroll container's visible band, so painting and
    /// repainting a very long list or textarea costs what is in view. A scroll that moves a container further than that margin
    /// paints the list again from the last layout, inside this call, so what the list shows always equals a fresh paint at the new position.
    /// </remarks>
    /// <returns>The number of items that changed (the item count when the list was painted again), or -1 when the painter's memory was freed since the last paint (<c>InteractivePage.TrimMemory</c>) and the list must be painted again.</returns>
    public int PatchScroll(RetainedDisplayList retained)
    {
        ArgumentNullException.ThrowIfNull(retained);
        int changed = PatchScrollChecked(retained.Current, retained.Damage);
        if (changed == CullExceeded)
        {
            return RepaintForScroll(retained);
        }

        if (changed > 0)
        {
            retained.SpreadDamage();
        }

        if (changed >= 0 && _journalValid && ReferenceEquals(_journalRetained, retained))
        {
            // What scrolled into view or out of it decides which animated images play.
            ReportImages(retained.Current, _journalOptions.Images, _journalOptions.ViewportWidth, _journalOptions.ViewportHeight);
        }

        return changed;
    }

    private readonly List<int> _drawnImages = [];
    private readonly List<int> _visibleImages = [];

    /// <summary>Tells an image source which images the list draws and which of them are in the viewport (animated images wait while out of view).</summary>
    internal void ReportImages(DisplayList list, IImageSource? images, double viewWidth, double viewHeight)
    {
        if (images is null)
        {
            return;
        }

        _drawnImages.Clear();
        _visibleImages.Clear();
        list.CollectImageHandles(viewWidth, viewHeight, _drawnImages, _visibleImages);
        images.NoteImageVisibility(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_drawnImages), System.Runtime.InteropServices.CollectionsMarshal.AsSpan(_visibleImages));
    }

    /// <summary>The same as <see cref="PatchScroll(RetainedDisplayList)"/> for a plain list.</summary>
    /// <param name="list">The list the last paint produced.</param>
    /// <param name="damage">Receives the changed areas; may be null.</param>
    /// <returns>The number of items that changed, or -1 when the list must be painted again: the painter's memory was freed since the last paint, or a scroll container moved further than the margin the paint left content out for.</returns>
    public int PatchScroll(DisplayList list, DamageRegion? damage = null)
    {
        int changed = PatchScrollChecked(list, damage);
        if (changed > 0 && damage is not null)
        {
            list.Spread(damage);
        }

        return changed == CullExceeded ? -1 : changed;
    }

    private int PatchScrollChecked(DisplayList list, DamageRegion? damage)
    {
        ArgumentNullException.ThrowIfNull(list);
        if (_scrollingPerspective || (_trimmed && _patchCount > 0))
        {
            // The fragment positions the scroll entries read were freed with the painter's arrays; a paint rebuilds them.
            return -1;
        }

        // Default scroll shifts read the fragment tree of the last paint, which was released when that paint ended.
        if (_tree is null && _lastTree is not null)
        {
            _tree = _lastTree;
            _boxes = _lastTree.Boxes;
            try
            {
                return PatchScrollCore(list, damage);
            }
            finally
            {
                _tree = null!;
                _boxes = null!;
            }
        }

        return PatchScrollCore(list, damage);
    }

    private const int MaxCompanions = 4096;
    private ItemId[] _companions = new ItemId[16];
    private int[] _companionEntries = new int[16];
    private int _companionCount;
    private ItemId[] _counters = new ItemId[16];
    private int[] _counterEntries = new int[16];
    private int _counterCount;

    private int PatchScrollCore(DisplayList list, DamageRegion? damage)
    {
        if (_cullUsed && !ScrollWithinCull())
        {
            return CullExceeded;
        }

        // One scroll that changes and nothing else but scroll bar thumbs: the picture it leaves may be the last one moved (DamageRegion moves). The
        // thumbs are patched first so what is painted around the content is as the new frame has it when that is decided.
        int primary = -1;
        _companionCount = 0;
        _counterCount = 0;
        bool alone = damage is not null && damage.IsEmpty;
        for (int k = 0; k < _patchCount && alone; k++)
        {
            byte kind = _patch[k].Kind;
            if (kind is PatchAnimTransformKind or PatchAnimOpacityKind or PatchAnimSvgKind)
            {
                continue;
            }

            ComputeEntry(k, out float tx, out float ty);
            if (tx == _patch[k].LastX && ty == _patch[k].LastY)
            {
                continue;
            }

            if (kind is PatchScrollKind or PatchViewportKind && primary < 0)
            {
                primary = k;
            }
            else if (kind == PatchScrollKind && _patch[primary].Kind == PatchScrollKind && _patch[k].Box == _patch[primary].Box && _companionCount < MaxCompanions)
            {
                // The same scroller's content painted again apart from it (positioned boxes inside it): it moves by the same amount.
                if (_companionCount == _companions.Length)
                {
                    Array.Resize(ref _companions, _companionCount * 2);
                    Array.Resize(ref _companionEntries, _companionCount * 2);
                }

                _companions[_companionCount] = new ItemId(_patch[k].Id);
                _companionEntries[_companionCount++] = k;
            }
            else if (kind is PatchFixedKind or PatchStickyKind && _counterCount < MaxCompanions)
            {
                // A fixed box, or a sticky box that is stuck, cancels the scroll: checked below once the primary entry is known.
                if (_counterCount == _counters.Length)
                {
                    Array.Resize(ref _counters, _counterCount * 2);
                    Array.Resize(ref _counterEntries, _counterCount * 2);
                }

                _counterEntries[_counterCount++] = k;
            }
            else if (kind != PatchThumbKind)
            {
                alone = false;
            }
        }

        for (int c = 0; c < _counterCount && alone && primary >= 0; c++)
        {
            int k = _counterEntries[c];
            ref PatchEntry ce = ref _patch[k];
            ComputeEntry(k, out float ctx, out float cty);
            ComputeEntry(primary, out float ptx0, out float pty0);
            bool cancels = Math.Abs((ctx - ce.LastX) + (ptx0 - _patch[primary].LastX)) < 1e-3f && Math.Abs((cty - ce.LastY) + (pty0 - _patch[primary].LastY)) < 1e-3f;
            bool placed = ce.Kind == PatchFixedKind
                ? _patch[primary].Kind == PatchViewportKind && !ce.Shifts
                : ce.ParentEntry < 0 && ce.ScrollerEntry == primary && ce.ScrollerEntryY == primary;
            if (!cancels || !placed)
            {
                alone = false;
                break;
            }

            _counters[c] = new ItemId(ce.Id);
        }

        int changed = 0;
        if (alone && primary >= 0)
        {
            for (int k = 0; k < _patchCount; k++)
            {
                if (_patch[k].Kind == PatchThumbKind)
                {
                    changed += PatchEntryAt(list, k, damage);
                }
            }

            ComputeEntry(primary, out float ptx, out float pty);
            float mdx = ptx - _patch[primary].LastX, mdy = pty - _patch[primary].LastY;
            RectF dest = default;
            bool movable = _vw > 0 && _vh > 0 && list.TryScrollMove(new ItemId(_patch[primary].Id), new ReadOnlySpan<ItemId>(_companions, 0, _companionCount), new ReadOnlySpan<ItemId>(_counters, 0, _counterCount), mdx, mdy, new RectF(0f, 0f, (float)_vw, (float)_vh), out dest);
            // The thumbs' old and new places are in the damage now; the copied area must not meet them.
            for (int r = 0; movable && r < damage!.Count; r++)
            {
                movable = !damage[r].Touches(dest);
            }

            changed += PatchEntryAt(list, primary, damage);
            for (int c = 0; c < _companionCount; c++)
            {
                changed += PatchEntryAt(list, _companionEntries[c], damage);
            }

            if (movable)
            {
                damage!.SetMove(new DamageMove(dest, mdx, mdy));
            }
        }

        for (int k = 0; k < _patchCount; k++)
        {
            changed += PatchEntryAt(list, k, damage);
        }

        return changed;
    }

    // Brings one entry's transform to where the scroll positions put it; 1 when it moved, 0 when it already stood there or is not a scroll-driven entry.
    private int PatchEntryAt(DisplayList list, int k, DamageRegion? damage)
    {
        if (_patch[k].Kind is PatchAnimTransformKind or PatchAnimOpacityKind or PatchAnimSvgKind)
        {
            return 0;
        }

        ComputeEntry(k, out float tx, out float ty);
        if (tx == _patch[k].LastX && ty == _patch[k].LastY)
        {
            return 0;
        }

        list.PatchTransform(new ItemId(_patch[k].Id), Matrix3x2.CreateTranslation(tx, ty), damage);
        _patch[k].LastX = tx;
        _patch[k].LastY = ty;
        return 1;
    }

    // True from TrimMemory until the next paint: the per-fragment arrays are empty, so nothing painted before can be patched.
    private bool _trimmed;

    private int[] _animStamp = new int[64];
    private int _animStampValue;

    /// <summary>
    /// Updates the transforms and group opacities of animated boxes in place, from their current computed values: no layout, no repaint, no
    /// allocation. Only boxes that were painted with an animated transform or opacity (<c>AnimatesTransform</c> / <c>AnimatesOpacity</c> in
    /// their style) have items to patch; the host calls this after the animation controller changed their style rows.
    /// </summary>
    /// <param name="retained">The retained list holding the last painted frame.</param>
    /// <param name="boxes">Indexes of the boxes whose animated values changed.</param>
    /// <returns>The number of items patched, or -1 when an animated transform changed between planar and perspective and the list must be painted again.</returns>
    public int PatchAnimated(RetainedDisplayList retained, ReadOnlySpan<int> boxes) => PatchAnimated(retained, boxes, default);

    // The same, where `quiet` lists boxes among them whose items are kept up to date without damage: what they changed cannot show.
    internal int PatchAnimated(RetainedDisplayList retained, ReadOnlySpan<int> boxes, ReadOnlySpan<int> quiet)
    {
        ArgumentNullException.ThrowIfNull(retained);
        if (_lastTree is null || _patchCount == 0)
        {
            return 0;
        }

        if (_trimmed)
        {
            // The positions the matrices are computed from were freed; the caller paints the page again, which rebuilds them.
            return -1;
        }

        // The matrices are computed from the trees of the last paint, which were released when that paint ended.
        _tree = _lastTree;
        _boxes = _lastTree.Boxes;
        try
        {
            return PatchAnimatedCore(retained, boxes, quiet);
        }
        finally
        {
            _tree = null!;
            _boxes = null!;
        }
    }

    private int PatchAnimatedCore(RetainedDisplayList retained, ReadOnlySpan<int> boxes, ReadOnlySpan<int> quiet)
    {
        _animStampValue++;
        for (int i = 0; i < boxes.Length; i++)
        {
            int b = boxes[i];
            if ((uint)b >= (uint)_animStamp.Length)
            {
                Array.Resize(ref _animStamp, Math.Max(b + 1, _animStamp.Length * 2));
            }

            _animStamp[b] = _animStampValue;
        }

        // A box marked with the negative stamp is patched without damage.
        foreach (int b in quiet)
        {
            if ((uint)b < (uint)_animStamp.Length && _animStamp[b] == _animStampValue)
            {
                _animStamp[b] = -_animStampValue;
            }
        }

        int changed = 0;
        bool needsRepaint = false;
        for (int k = 0; k < _patchCount; k++)
        {
            ref PatchEntry e = ref _patch[k];
            if (e.Kind is not (PatchAnimTransformKind or PatchAnimOpacityKind or PatchAnimSvgKind) || (uint)e.Box >= (uint)_animStamp.Length || Math.Abs(_animStamp[e.Box]) != _animStampValue)
            {
                continue;
            }

            DamageRegion? damage = _animStamp[e.Box] < 0 ? null : retained.Damage;

            ref readonly ComputedValues v = ref _boxes.Make(e.Box).Values;
            if (e.Kind == PatchAnimSvgKind)
            {
                if (!PatchSvg(retained, in e, damage))
                {
                    needsRepaint = true;
                    continue;
                }
            }
            else if (e.Kind == PatchAnimTransformKind)
            {
                if (_has3D)
                {
                    needsRepaint = true;
                    continue;
                }

                ComputeBoxMatrix(e.Fragment, in v, out Matrix4x4 m);
                bool perspective = m.M14 != 0f || m.M24 != 0f;
                if (perspective != (e.LastX != 0f) || (!perspective && !(m.M44 > 0f)) || !MatrixFitsList(in m, !perspective))
                {
                    // The item was written as the other kind of transform (planar or with perspective); it cannot be patched into that shape.
                    needsRepaint = true;
                    continue;
                }

                if (perspective)
                {
                    retained.Current.PatchTransform3D(new ItemId(e.Id), m, damage);
                }
                else
                {
                    float w = m.M44;
                    retained.Current.PatchTransform(new ItemId(e.Id), new Matrix3x2(m.M11 / w, m.M12 / w, m.M21 / w, m.M22 / w, m.M41 / w, m.M42 / w), damage);
                }
            }
            else
            {
                retained.Current.PatchOpacity(new ItemId(e.Id), (float)Math.Clamp(v.Opacity, 0.0, 1.0), damage);
            }

            changed++;
        }

        if (changed > 0)
        {
            retained.SpreadDamage();
        }

        return needsRepaint ? -1 : changed;
    }

    // The containing-block chain of a positioned (or opacity) fragment up to its stacking context: every ancestor on it that clips
    // its overflow clips this fragment too (CSS Overflow 3 §3; CSS2 §11.1.1).
    private int PushDeferredClips(int entry, int context, out ulong mask)
    {
        mask = 0;
        int count = 0;
        int cur = entry;
        for (int steps = 0; steps < MaxClipSteps && count < MaxDeferredClips; steps++)
        {
            int cb = ContainingBlockOf(cur);
            if (cb < 0 || cb == context)
            {
                break;
            }

            if ((_flags[cb] & FlagClips) != 0)
            {
                _clipChain[count++] = cb;
            }

            cur = cb;
        }

        // Masking 1 Appendix A: the clip property clips everything inside its element, including a box that paints later in the stacking
        // context (a fixed box, say), whose containing block is elsewhere. Each goes outside the overflow clip and scrolling of its own element
        // and of the boxes below it: scrolling moves the content, not the clip rectangle.
        Span<int> clipped = stackalloc int[16];
        int nc = 0;
        for (int a = _tree.ParentOf(entry), steps = 0; a >= 0 && a != context && steps < MaxClipSteps && nc < clipped.Length; a = _tree.ParentOf(a), steps++)
        {
            if ((FragmentKind)_tree.KindOf(a) == FragmentKind.Box)
            {
                ref readonly ComputedValues av = ref _boxes.Make(_tree.BoxOf(a)).Values;
                if (av.ClipRect is not null && av.Position is PositionKind.Absolute or PositionKind.Fixed)
                {
                    clipped[nc++] = a;
                }
            }
        }

        int pushed = 0;
        for (int k = count - 1; k >= 0 && _scopes < MaxScopes; k--)
        {
            int a = _clipChain[k];
            while (nc > 0 && _scopes < MaxScopes && IsSelfOrAncestor(clipped[nc - 1], a))
            {
                nc--;
                PushDeferredClipProperty(entry, clipped[nc], nc);
                pushed++;
            }

            if (_scopes >= MaxScopes)
            {
                break;
            }

            Box box = _boxes.Make(_tree.BoxOf(a));
            ref readonly ComputedValues av = ref box.Values;
            ItemId id = ItemId.Of((uint)(_tree.BoxOf(entry) + 1), (ushort)(3 | (k << 4)), (ushort)_ordinal[entry]);
            // CSS Overflow 3 §3: the scroll bars lie between the border and the scrollport, so nothing the box scrolls paints over them, whether it is
            // painted in the box's own scope or later, as a positioned or transformed box is.
            PushOverflowClip(a, in av, id, excludeGutters: true);
            _scopes++;
            int slot = pushed++;
            if ((_flags[a] & FlagScrollable) != 0 && _scopes < MaxScopes)
            {
                // The containing block scrolls, and so does this box with it, although it is painted outside that block's own scope.
                ItemId sid = Free(ItemId.Of((uint)(_tree.BoxOf(entry) + 1), (ushort)(9 | (slot << 4)), (ushort)_ordinal[entry]));
                PushScrollTransform(a, sid, in av);
                mask |= 1UL << slot;
            }
        }

        while (nc > 0 && _scopes < MaxScopes)
        {
            nc--;
            PushDeferredClipProperty(entry, clipped[nc], nc);
            pushed++;
        }

        return pushed;
    }

    private void PushDeferredClipProperty(int entry, int a, int k)
    {
        ClipRectSpec cr = _boxes.Make(_tree.BoxOf(a)).Values.ClipRect!;
        _list.PushClipRect(ItemId.Of((uint)(_tree.BoxOf(entry) + 1), (ushort)(12 | (k << 4)), (ushort)_ordinal[entry]), ClipPropertyRect(a, cr));
        _scopes++;
    }

    private bool IsSelfOrAncestor(int ancestor, int f)
    {
        for (int a = f, steps = 0; a >= 0 && steps < MaxClipSteps; a = _tree.ParentOf(a), steps++)
        {
            if (a == ancestor)
            {
                return true;
            }
        }

        return false;
    }

    // Transforms 1 §2: inside a transformed box a fixed box is positioned against that box and scrolls with it.
    private bool HasTransformedAncestor(int f)
    {
        for (int a = f; a >= 0; a = _tree.ParentOf(a))
        {
            if (a != f && (FragmentKind)_tree.KindOf(a) == FragmentKind.Box && FormsFixedBlock(a))
            {
                return true;
            }

            // A filter on an inline box holds fixed boxes too, and their fragments do not sit in the inline box's (Filter Effects 1 section 5).
            if (_tree.BoxOf(a) is int box and >= 0)
            {
                for (Box p = _boxes.Make(box).Parent; !p.IsNull && p.Kind == BoxKind.Inline; p = p.Parent)
                {
                    if (p.Values.CreatesFilterContainingBlockOnInline)
                    {
                        return true;
                    }
                }
            }
        }

        return false;
    }

    private bool IsTransformed(int f)
    {
        for (int a = f; a >= 0; a = _tree.ParentOf(a))
        {
            if ((FragmentKind)_tree.KindOf(a) == FragmentKind.Box && (_boxes.Make(_tree.BoxOf(a)).Values.CreatesTransformContext || _boxes.Make(_tree.BoxOf(a)).Values.WillChangeContainingBlock))
            {
                return true;
            }
        }

        return false;
    }

    // A transform, perspective or filter makes its box the containing block of fixed (and absolute) descendants; the root is excepted for filters.
    private bool FormsFixedBlock(int a)
    {
        ref readonly ComputedValues av = ref _boxes.Make(_tree.BoxOf(a)).Values;
        return av.CreatesTransformContext || (av.CreatesFilterContainingBlock && a != 0);
    }

    private int ContainingBlockOf(int f)
    {
        Box box = _boxes.Make(_tree.BoxOf(f));
        PositionKind p = box.Values.Position;
        int a = _tree.ParentOf(f);
        if (p == PositionKind.Fixed && !HasTransformedAncestor(f))
        {
            return -1;
        }

        while (a >= 0)
        {
            if ((FragmentKind)_tree.KindOf(a) == FragmentKind.Box)
            {
                if (p == PositionKind.Fixed)
                {
                    if (FormsFixedBlock(a))
                    {
                        return a;
                    }
                }
                else if (p != PositionKind.Absolute || _boxes.Make(_tree.BoxOf(a)).Values.Position != PositionKind.Static
                    || FormsFixedBlock(a) || a == 0)
                {
                    return a;
                }
            }

            a = _tree.ParentOf(a);
        }

        return -1;
    }

    private void PushOverflowClip(int f, in ComputedValues v, ItemId id, bool excludeGutters = false)
    {
        Rect bb = _tree.BorderBoxOf(f);
        Insets border = _tree.BorderOf(f);
        double x = _absX[f] + border.Left;
        double y = _absY[f] + border.Top;
        double w = Math.Max(0, bb.Width - border.Horizontal);
        double h = Math.Max(0, bb.Height - border.Vertical);
        if (excludeGutters && ScrollbarBits.Applies(in v))
        {
            // A box painted after this one's own scope (a stacking context inside it) must not cover the scroll bars the box painted.
            ScrollbarBits.PhysicalGuttersOf(_boxes, _tree.BoxOf(f), in v, out double gutL, out double gutR, out double gutB);
            x += gutL;
            w = Math.Max(0, w - gutL - gutR);
            h = Math.Max(0, h - gutB);
        }

        // Overflow 4 §3.2: on an axis with overflow: clip the clip edge can sit at another box edge and be pushed outward.
        bool clipX = v.ClipMarginAppliesX, clipY = v.ClipMarginAppliesY;
        bool marginApplies = (clipX || clipY) && (v.OverflowClipMarginPx != 0 || v.OverflowClipMarginBox != ClipMarginBoxKind.PaddingBox);
        if (marginApplies)
        {
            Insets pad = _tree.PaddingOf(f);
            v.ClipMarginFor(v.OverflowX, out ClipMarginBoxKind bx, out double mx);
            v.ClipMarginFor(v.OverflowY, out ClipMarginBoxKind by, out double my);
            if (clipX)
            {
                switch (bx)
                {
                    case ClipMarginBoxKind.BorderBox:
                        x = _absX[f];
                        w = bb.Width;
                        break;
                    case ClipMarginBoxKind.ContentBox:
                        x += pad.Left;
                        w = Math.Max(0, w - pad.Horizontal);
                        break;
                }

                x -= mx;
                w += 2 * mx;
            }

            if (clipY)
            {
                switch (by)
                {
                    case ClipMarginBoxKind.BorderBox:
                        y = _absY[f];
                        h = bb.Height;
                        break;
                    case ClipMarginBoxKind.ContentBox:
                        y += pad.Top;
                        h = Math.Max(0, h - pad.Vertical);
                        break;
                }

                y -= my;
                h += 2 * my;
            }
        }

        if (_boxes.Make(_tree.BoxOf(f)).Context == FormattingContext.Table && !marginApplies && !v.HasPaintContainment)
        {
            // CSS 2.2 errata for §11.1.1 (WPT css21-errata s-11-1-1b): overflow on a table clips at the table box, which excludes its captions (paint containment clips the whole wrapper, CSS Containment 1 section 3.2).
            double top = 0, bottom = bb.Height;
            for (int c = _tree.FirstChildOf(f); c >= 0; c = _tree.NextSiblingOf(c))
            {
                if ((FragmentKind)_tree.KindOf(c) != FragmentKind.Box || _tree.BoxOf(c) < 0)
                {
                    continue;
                }

                Box cb = _boxes.Make(_tree.BoxOf(c));
                if (cb.Context != FormattingContext.TableCaption)
                {
                    continue;
                }

                Rect cr = _tree.BorderBoxOf(c);
                double mt = cb.Values.MarginTop.Resolve(bb.Width), mb = cb.Values.MarginBottom.Resolve(bb.Width);
                if (double.IsNaN(mt))
                {
                    mt = 0;
                }

                if (double.IsNaN(mb))
                {
                    mb = 0;
                }

                if (cb.Values.CaptionSide == CaptionSideKind.Top)
                {
                    top = Math.Max(top, cr.Y + cr.Height + mb);
                }
                else
                {
                    bottom = Math.Min(bottom, cr.Y - mt);
                }
            }

            if (top > 0 || bottom < bb.Height)
            {
                double y0 = _absY[f] + top + border.Top;
                double y1 = _absY[f] + bottom - border.Bottom;
                y = y0;
                h = Math.Max(0, y1 - y0);
            }
        }

        // Only the axes that clip are bounded; a visible axis stays open (Overflow 3 §3.1, overflow: clip with a visible other axis).
        if (v.OverflowX == OverflowKind.Visible && !v.HasPaintContainment)
        {
            x = -1e6;
            w = 2e6;
        }

        if (v.OverflowY == OverflowKind.Visible && !v.HasPaintContainment)
        {
            y = -1e6;
            h = 2e6;
        }

        RectF rect = SnapRect(x, y, w, h);
        if ((v.Ext.BorderShapeOuter is not null || v.Ext.HasCornerShape) && v.OverflowX != OverflowKind.Visible && v.OverflowY != OverflowKind.Visible)
        {
            // CSS Borders 4 §3.9.4 and §7.5.3: the clip follows the inner contour, or the contour moved to the clip margin edge.
            BoxGeometry sg = GeometryOf(f, in v);
            if (sg.Shape == 2)
            {
                // A single rounded-rectangle shape is drawn as a box border, so its content clip is the same rounded rectangle: a polygon
                // approximation of the circle would put the clip's anti-aliased edge a fraction of a pixel off the border's inner edge.
                RectF pe = EdgeRect(in sg, EdgeKind.Padding);
                double extra = (rect.X - pe.X + (pe.Right - rect.Right) + (rect.Y - pe.Y) + (pe.Bottom - rect.Bottom)) / 4;
                if (EdgeRoundRect(f, in sg, EdgeKind.Padding, extra, out RectF rr, out CornerRadii rrad))
                {
                    _list.PushClipRoundedRect(id, rr, rrad);
                    return;
                }
            }

            if (sg.Shape != 0)
            {
                _shC.Clear();
                RectPath(f, in sg, EdgeKind.Padding, rect, _shC);
                _list.PushClipPath(id, _shC, sg.Shape == 1 ? FillRule.EvenOdd : FillRule.NonZero);
                return;
            }
        }

        CornerRadii outer = ResolveRadii(in v, bb.Width, bb.Height, 0);
        if (marginApplies && !outer.IsZero && clipX && clipY)
        {
            // Overflow 4 §3.2: the clip edge is the chosen box's edge moved out by the margin; its corners are the box's radii grown by
            // the margin the way a shadow's spread grows them, and square corners stay square.
            v.ClipMarginFor(v.OverflowX, out ClipMarginBoxKind kb, out double km);
            Insets pad2 = _tree.PaddingOf(f);
            double l = kb == ClipMarginBoxKind.BorderBox ? 0 : border.Left + (kb == ClipMarginBoxKind.ContentBox ? pad2.Left : 0);
            double t = kb == ClipMarginBoxKind.BorderBox ? 0 : border.Top + (kb == ClipMarginBoxKind.ContentBox ? pad2.Top : 0);
            double rr = kb == ClipMarginBoxKind.BorderBox ? 0 : border.Right + (kb == ClipMarginBoxKind.ContentBox ? pad2.Right : 0);
            double b2 = kb == ClipMarginBoxKind.BorderBox ? 0 : border.Bottom + (kb == ClipMarginBoxKind.ContentBox ? pad2.Bottom : 0);
            double ew = Math.Max(0, w - (2 * km)), eh = Math.Max(0, h - (2 * km));
            Grow(outer.TopLeftX, outer.TopLeftY, l, t, km, ew, eh, out float tlx, out float tly);
            Grow(outer.TopRightX, outer.TopRightY, rr, t, km, ew, eh, out float trx, out float try_);
            Grow(outer.BottomRightX, outer.BottomRightY, rr, b2, km, ew, eh, out float brx, out float bry);
            Grow(outer.BottomLeftX, outer.BottomLeftY, l, b2, km, ew, eh, out float blx, out float bly);
            var grown = new CornerRadii(tlx, tly, trx, try_, brx, bry, blx, bly);
            _list.PushClipRoundedRect(id, rect, grown);
            return;
        }

        if (outer.IsZero || marginApplies)
        {
            _list.PushClipRect(id, rect);
            return;
        }

        // Backgrounds 3 §5.2: the padding edge's radii are the border-box radii reduced by the border widths.
        var inner = new CornerRadii(
            Shrink(outer.TopLeftX, border.Left), Shrink(outer.TopLeftY, border.Top),
            Shrink(outer.TopRightX, border.Right), Shrink(outer.TopRightY, border.Top),
            Shrink(outer.BottomRightX, border.Right), Shrink(outer.BottomRightY, border.Bottom),
            Shrink(outer.BottomLeftX, border.Left), Shrink(outer.BottomLeftY, border.Bottom));
        _list.PushClipRoundedRect(id, rect, inner);
    }

    // The list rejects coordinates beyond 1e9; hostile or overflowing geometry is pulled inside instead of failing the paint.
    private static float C(double v) => double.IsNaN(v) ? 0f : (float)Math.Clamp(v, -5e8, 5e8);

    // Borders 4 (outset-adjusted border radius): the clip edge is the border edge moved in by insetX/insetY (to the padding or content box) and out by
    // the margin m, and its corner is the box-shadow corner of that cumulative offset. A corner that is square on the border box stays square. Where
    // the radius left after the inset is positive and the margin grows it, a corner is r + m when r is greater than m or covers more than half the
    // edge, and otherwise r + m * (1 - (1 - r/m)^3 * (1 - coverage^3)) per dimension, so a small radius with a big outset is not made
    // disproportionally round; otherwise the offsets just add and floor at zero.
    private static void Grow(float rx, float ry, double insetX, double insetY, double m, double edgeW, double edgeH, out float gx, out float gy)
    {
        gx = gy = 0f;
        if (rx <= 0 || ry <= 0)
        {
            return;
        }

        double ax = rx - insetX, ay = ry - insetY;
        if (m > 0 && ax > 0 && ay > 0)
        {
            double coverage = 2 * Math.Min(edgeW > 0 ? ax / edgeW : 1, edgeH > 0 ? ay / edgeH : 1);
            gx = (float)GrowDimension(coverage, ax, m);
            gy = (float)GrowDimension(coverage, ay, m);
            return;
        }

        gx = (float)Math.Max(0, ax + m);
        gy = (float)Math.Max(0, ay + m);
    }

    private static double GrowDimension(double coverage, double radius, double m)
    {
        if (radius > m || coverage > 1)
        {
            return radius + m;
        }

        double q = 1 - (radius / m);
        return radius + (m * (1 - (q * q * q * (1 - (coverage * coverage * coverage)))));
    }

    private static float Shrink(float radius, double border) => (float)Math.Max(0, radius - border);

    // ------------------------------------------------------------------ box decoration: background-color and borders

    // CSS2 §8.5.3: a side whose style is none or hidden has a used width of zero.
    private static double SideWidth(double width, BorderStyleKind style) =>
        style is BorderStyleKind.None or BorderStyleKind.Hidden || !(width > 0) ? 0 : width;

    private static BorderStyle MapStyle(BorderStyleKind s) => s switch
    {
        BorderStyleKind.Hidden => BorderStyle.Hidden,
        BorderStyleKind.Dotted => BorderStyle.Dotted,
        BorderStyleKind.Dashed => BorderStyle.Dashed,
        BorderStyleKind.Solid => BorderStyle.Solid,
        BorderStyleKind.DoubleLine => BorderStyle.DoubleLine,
        BorderStyleKind.Groove => BorderStyle.Groove,
        BorderStyleKind.Ridge => BorderStyle.Ridge,
        BorderStyleKind.Inset => BorderStyle.Inset,
        BorderStyleKind.Outset => BorderStyle.Outset,
        _ => BorderStyle.None,
    };

    // Backgrounds 3 §5.1: percentages refer to the border box. slice bit 1: the start of the box continues from an earlier piece (left
    // corners square), bit 2: it continues in a later one (right corners square), as box-decoration-break: slice does (§6).
    private static CornerRadii ResolveRadii(in ComputedValues v, double width, double height, int slice)
    {
        float tlx = Radius(v.BorderTopLeftRadius.Horizontal, width);
        float tly = Radius(v.BorderTopLeftRadius.Vertical, height);
        float trx = Radius(v.BorderTopRightRadius.Horizontal, width);
        float tryy = Radius(v.BorderTopRightRadius.Vertical, height);
        float brx = Radius(v.BorderBottomRightRadius.Horizontal, width);
        float bry = Radius(v.BorderBottomRightRadius.Vertical, height);
        float blx = Radius(v.BorderBottomLeftRadius.Horizontal, width);
        float bly = Radius(v.BorderBottomLeftRadius.Vertical, height);
        if ((slice & 1) != 0)
        {
            tlx = tly = blx = bly = 0;
        }

        if ((slice & 2) != 0)
        {
            trx = tryy = brx = bry = 0;
        }

        if ((slice & 4) != 0)
        {
            tlx = tly = trx = tryy = 0;
        }

        if ((slice & 8) != 0)
        {
            blx = bly = brx = bry = 0;
        }

        // Shortened to fit the box (Backgrounds 3 §5.5) before any inner curve is derived from them (§5.2).
        return new CornerRadii(tlx, tly, trx, tryy, brx, bry, blx, bly).Constrained((float)width, (float)height);
    }

    private static float Radius(Length l, double basis)
    {
        double r = l.Kind is LengthKind.Px or LengthKind.Percent or LengthKind.Calc ? l.Resolve(basis) : 0;
        return r > 0 && r < 1e8 ? (float)r : 0f;
    }

    private static PaintColor ToColor(ColorValue c, ColorValue current)
    {
        ColorValue r = c.Resolve(current);
        return new PaintColor(r.R, r.G, r.B, r.A);
    }

    private static PaintColor ToColor(ColorValue c, PaintColor current)
    {
        if (c.IsCurrentColor)
        {
            return current;
        }

        if (c.IsFunctionOfCurrentColor)
        {
            c = c.Resolve(new ColorValue(current.R, current.G, current.B, current.A));
        }

        return new PaintColor(c.R, c.G, c.B, c.A);
    }

    // ------------------------------------------------------------------ ids

    // Owner: the box (index + 1, so zero stays "no id"); part: what is painted, plus the high bits of the fragment ordinal; sub: the
    // low 16 bits of the ordinal of the fragment among its box's fragments.
    private ItemId Id(int fragment, int kind)
    {
        int ordinal = _ordinal[fragment];
        return Free(ItemId.Of((uint)(_tree.BoxOf(fragment) + 1), (ushort)(kind | ((ordinal >> 16) << 4)), (ushort)ordinal));
    }

    // Ids the patch path records must be the ones the list really uses, so a clash is settled before the item is added.
    private ItemId Free(ItemId id) => _list.IsTaken(id) ? _list.Unclashed(id) : id;
}
