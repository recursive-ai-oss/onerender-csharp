using OneRender.Layout;
using OneRender.Style;
using OneRender.Tree;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;
using RecursiveAI.OneHtml.Css;
using HtmlStateChange = RecursiveAI.OneHtml.Css.ElementStateChange;

namespace OneRender.Interaction;

/// <summary>
/// A laid-out page that takes input: hit testing, DOM events, focus, hover and active states, wheel and keyboard scrolling and the
/// CSSOM View queries, over an <see cref="HtmlPage"/>. The host feeds it pointer, wheel and key inputs with its own timestamps;
/// listeners attach through <see cref="Events"/>, the same listener model a script runtime uses.
/// </summary>
/// <remarks>
/// <para>
/// After an input changed hover, active or focus the page restyles and lays out again as a whole, unless an
/// <see cref="IStateChangeHandler"/> takes over; <see cref="Generation"/> then counts up and <see cref="Page"/> is a new object, so the host
/// repaints. Inputs that change no state (pointer moves inside one element, events nobody listens to) allocate nothing.
/// </para>
/// <para>
/// The scroll positions live in <see cref="HtmlPage.Scroll"/> (kept across restyles); after an input reports
/// <see cref="InputOutcome.Scrolled"/> the host patches its display list with <c>Painter.PatchScroll</c>. Not thread-safe.
/// </para>
/// </remarks>
public sealed partial class InteractivePage : IDisposable
{
    private HtmlPageOptions _options;
    private readonly InteractionOptions _io;
    private readonly EventDispatcher _events;
    private readonly EventBridge _bridge;
    private HtmlPage _page;
    private HitTester _hits;
    private LayoutQueries _queries;
    private DocumentStyles _view;

    // The cascade that moves in place once an interaction or form state changes (hover, focus, a ticked box). Until then, and after an
    // edit makes a new snapshot, it is null and `_view` is the cascade; while it exists, `_view` is rebuilt from it when a snapshot is needed.
    private LiveDocumentStyles? _live;
    private bool _viewStale;
    private int _generation;
    private IStateChangeHandler? _handler;

    // Tests set it to compare the in-place restyle with building the page again.
    internal bool DisableInPlaceRestyle { get; set; }

    private InteractivePage(HtmlPage page, DocumentStyles styles, HtmlPageOptions options, InteractionOptions io, MutableDocument? mutable = null, WorkingSnapshot? snapshot = null)
    {
        _page = page;
        _view = styles;
        _options = options;
        _io = io;
        _bridge = mutable is not null ? new EventBridge(mutable, snapshot!) : new EventBridge(page.Document);
        _bridge.Page = this;
        _events = new EventDispatcher(_bridge) { ListenerExceptionHandler = io.ListenerExceptionHandler };
        _hits = NewHitTester(page);
        _queries = new LayoutQueries(page, _hits, this);
        if (mutable is not null)
        {
            // Joins the document's form state feed now, so changes made from here on reach this page whichever page flushes first.
            _ = Feed;
        }

        HookTopLayer();
        InitEvents();
        _fontFaces = []; // the faces the document starts with are changes too: each is added, with the status layout gave it
        NoteFontFaces();
        ResnapAll(0); // CSS Scroll Snap 1 §4.1.2: the first layout snaps
    }

    /// <summary>Parses, styles and lays out <paramref name="html"/> and makes it interactive.</summary>
    /// <param name="html">The document source.</param>
    /// <param name="options">Viewport, fonts and resource hooks, as for <see cref="HtmlPage.Create(string, HtmlPageOptions, CancellationToken)"/>.</param>
    /// <param name="interaction">Double-click timing, scroll step sizes and tab wrapping; null for the defaults.</param>
    /// <param name="cancellationToken">Cancels the work.</param>
    /// <returns>The interactive page.</returns>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    /// <exception cref="OperationCanceledException">Cancelled.</exception>
    public static InteractivePage Create(string html, HtmlPageOptions options, InteractionOptions? interaction = null, CancellationToken cancellationToken = default)
    {
        interaction ??= new InteractionOptions();
        HtmlPage page = HtmlPage.CreateWithStyles(html, options, out DocumentStyles styles, cancellationToken, incremental: true, animate: true, startTime: interaction.AnimationStartTime);
        styles = page.ContainerStyles ?? styles;
        var created = new InteractivePage(page, styles, options, interaction);
        created._motionNow = interaction.AnimationStartTime;
        // Events of the first frame (animationstart, transitionrun) stay queued until the first Advance, so listeners added after Create see them.
        return created;
    }

    /// <summary>The current page. It is replaced when a state change restyles the whole document, so read it again after an input reports <see cref="InputOutcome.Relaid"/>.</summary>
    public HtmlPage Page
    {
        get
        {
            FlushPending();
            if (_spellViewStale)
            {
                RefreshSpellingView();
            }

            return _page;
        }
    }

    /// <summary>Counts the times the page was restyled and laid out again; starts at 0.</summary>
    public int Generation => _generation;

    /// <summary>The listener registry; its dispatcher is the one that delivers the engine's own input events.</summary>
    public EventDispatcher Events => _events;

    /// <summary>
    /// The mutable document OneHtml's event system dispatches in: the page's own document for a page made from a <see cref="MutableDocument"/>,
    /// otherwise a twin of the parsed document made the first time it is asked for (about a millisecond for 7,000 nodes). Listeners added to its
    /// nodes with OneHtml's <c>AddEventListener</c> see this page's events, and events dispatched at its nodes run the page's activation and
    /// focus hooks. A script runtime attaches here; C# code can use <see cref="Events"/> instead.
    /// </summary>
    public MutableDocument EventDocument
    {
        get
        {
            MutableDocument d = _bridge.Doc;
            d.EventHooks ??= _bridge;
            return d;
        }
    }

    /// <summary>The node of <see cref="EventDocument"/> for a node of the current page.</summary>
    /// <param name="node">A node of the current <see cref="Page"/> document, or of the snapshot a flush just replaced.</param>
    /// <returns>The event document's node; the null node for the null node.</returns>
    /// <exception cref="ArgumentException">The node is from another document.</exception>
    public MutableNode EventNodeOf(Node node) => _bridge.ToMutable(node);

    /// <summary>The node of the current page for a node of <see cref="EventDocument"/>.</summary>
    /// <param name="node">A node of the event document.</param>
    /// <returns>The page's node; the null node when it is not part of the page (removed, or not yet flushed).</returns>
    public Node NodeOfEventNode(MutableNode node) => _bridge.ToNode(node);

    /// <summary>The hit tester for the current page.</summary>
    public HitTester Hits
    {
        get
        {
            FlushPending();
            return _hits;
        }
    }

    /// <summary>
    /// The used <c>cursor</c> at a viewport point, so a native host can show the right pointer (CSS UI 4 §5.1). It is the <c>cursor</c> of the
    /// topmost element hit; <c>auto</c> becomes <see cref="CursorKind.Text"/> over text and editable text controls and
    /// <see cref="CursorKind.Default"/> elsewhere, and a point outside the viewport or over nothing gives <see cref="CursorKind.Default"/>.
    /// Links get <c>pointer</c> from the user agent style sheet. Allocates nothing.
    /// </summary>
    /// <param name="x">Viewport x in CSS px.</param>
    /// <param name="y">Viewport y in CSS px.</param>
    /// <returns>The keyword and, when the author gave one, the first image URL with its hotspot. The engine never fetches the image.</returns>
    public CursorInfo GetCursor(double x, double y)
    {
        FlushPending();
        CursorInfo info = _hits.CursorAt(x, y);
        // Over a resize handle the cursor says so, unless the author chose one (CSS UI 4 §5.1: the user agent's own cursors fill in for auto).
        if (info.Kind is CursorKind.Auto or CursorKind.Default or CursorKind.Text && IsOverResizeHandle(x, y))
        {
            return new CursorInfo(CursorKind.SeResize, null, false, 0, 0);
        }

        return info;
    }

    /// <summary>CSSOM View queries for the current page.</summary>
    public LayoutQueries Layout
    {
        get
        {
            FlushPending();
            return _queries;
        }
    }

    /// <summary>The scroll positions (shared with <see cref="Page"/>, and kept when it is replaced).</summary>
    public ScrollState Scroll => _page.Scroll;

    /// <summary>The document node as an event target.</summary>
    public EventTarget DocumentTarget => EventTarget.Of(_page.Document.Root);

    /// <summary>The handler that may take over restyling after a state change; null (the default) restyles the whole page.</summary>
    public IStateChangeHandler? StateChangeHandler
    {
        get => _handler;
        set => _handler = value;
    }

    /// <summary>The elements whose states changed in the last input that changed any, valid until the next input.</summary>
    public ReadOnlySpan<ElementStateChange> LastStateChanges => new(_changes, 0, _changeCount);

    /// <summary>The style context the document is currently styled under.</summary>
    public StyleContext StyleContext => _live is null ? _view.Context : _live.GetContext();

    /// <summary>The element under the pointer, or the null node.</summary>
    public Node HoveredElement => _hovered;

    /// <summary>The element being pressed, or the null node.</summary>
    public Node ActiveElement => _active;

    /// <summary>
    /// The focused element, or the null node. While <c>blur</c> and <c>focusout</c> run the old element has already lost focus and the new one is
    /// not yet designated (HTML §6.6.4 focus update steps), so this is the null node there.
    /// </summary>
    public Node FocusedElement => _focusLeaving ? default : _focused;

    // True from the old element losing the focus until the new one is designated, so listeners of blur and focusout see nothing focused.
    internal bool _focusLeaving;

    // True while the page moves the focus to an element the document has not designated yet.
    internal bool _focusPending;

    /// <summary>The topmost element at a viewport point (<c>document.elementFromPoint</c>).</summary>
    /// <param name="x">Viewport x in CSS px.</param>
    /// <param name="y">Viewport y in CSS px.</param>
    /// <returns>The element, or the null node when the point is outside the viewport.</returns>
    public Node ElementFromPoint(double x, double y) => ElementFromPoint(x, y, default);

    /// <summary>
    /// <c>shadowRoot.elementFromPoint</c> and <c>document.elementFromPoint</c> (CSSOM View 1 section 6.1): the topmost element at a viewport
    /// point, retargeted against the root the query is made on, so content of a shadow tree that contains <paramref name="root"/> is
    /// reported as it is and content of any other shadow tree as its host in the document or in the nearest enclosing tree that sees it.
    /// </summary>
    /// <param name="x">Viewport x in CSS px.</param>
    /// <param name="y">Viewport y in CSS px.</param>
    /// <param name="root">The shadow root the query is made on; the null node means the document.</param>
    /// <returns>The element, or the null node when the point is outside the viewport.</returns>
    public Node ElementFromPoint(double x, double y, Node root)
    {
        FlushPending();
        return _hits.HitTest(x, y, out HitResult r) ? Retarget(r.Node, root) : default;
    }

    // DOM 4.2.2 "retarget": while A's root is a shadow root that is not a shadow-including inclusive ancestor of B, A becomes that root's host.
    // B is the shadow root the query was made on, or the document when none was given.
    internal static Node Retarget(Node a, Node b)
    {
        while (!a.IsNull)
        {
            Node root = a;
            while (!root.Parent.IsNull)
            {
                root = root.Parent;
            }

            if (!root.IsShadowRoot || root.Host.IsNull || ContainsShadowIncluding(root, b))
            {
                break;
            }

            a = root.Host;
        }

        return a;
    }

    // Whether <paramref name="ancestor"/> is a shadow-including inclusive ancestor of <paramref name="node"/>: its parent chain, jumping from a shadow root to its host.
    private static bool ContainsShadowIncluding(Node ancestor, Node node)
    {
        for (int guard = 0; !node.IsNull && guard < 4096; guard++)
        {
            if (node.Equals(ancestor))
            {
                return true;
            }

            node = !node.Parent.IsNull ? node.Parent : node.IsShadowRoot ? node.Host : default;
        }

        return false;
    }

    /// <summary>
    /// <c>elementFromPoint</c> through nested documents: when the topmost element at the point is an <c>iframe</c>, <c>object</c> or <c>embed</c>
    /// showing an HTML document, the deepest element of that document under the point (through frames inside frames, to a depth of 10).
    /// </summary>
    /// <param name="x">Viewport x in CSS px.</param>
    /// <param name="y">Viewport y in CSS px.</param>
    /// <param name="page">Receives the nested page the element belongs to.</param>
    /// <param name="element">Receives the element in <paramref name="page"/>'s document; the document element when the point is on the page's canvas.</param>
    /// <returns>False when the point is outside every nested document (<see cref="ElementFromPoint(double, double)"/> answers it).</returns>
    public bool TryElementFromPointInFrame(double x, double y, out HtmlPage? page, out Node element)
    {
        FlushPending();
        page = null;
        element = default;
        if (!_hits.HitTest(x, y, out HitResult cur))
        {
            return false;
        }

        NestedFrames frames = _page.NestedFrames;
        for (int depth = 0; depth < NestedFrames.MaxHostDepth; depth++)
        {
            StyledNode el = cur.Element;
            Fragment f = cur.Fragment;
            if (el.IsNull || el.Replaced != ReplacedKind.Embedded || f.IsNull || f.Kind != FragmentKind.Box)
            {
                break;
            }

            Rect bb = f.BorderBox;
            Insets b = f.Border, p = f.Padding;
            double w = bb.Width - b.Horizontal - p.Horizontal, h = bb.Height - b.Vertical - p.Vertical;
            double cx = cur.LocalX - b.Left - p.Left, cy = cur.LocalY - b.Top - p.Top;
            if (cx < 0 || cy < 0 || cx >= w || cy >= h || !frames.TryGetHits(el, w, h, out HtmlPage? child, out HitTester? tester) || child is null || tester is null)
            {
                break;
            }

            page = child;
            frames = child.NestedFrames;
            if (!tester.HitTest(cx, cy, out cur))
            {
                element = child.Document.DocumentElement;
                break;
            }

            element = cur.Node;
        }

        return page is not null;
    }

    /// <summary>
    /// All elements at a viewport point, topmost first (<c>document.elementsFromPoint</c>, CSSOM View §5): the deepest element of each hit box in
    /// paint order, honouring <c>visibility</c>, <c>pointer-events</c>, clips and transforms like <see cref="ElementFromPoint(double, double)"/>. Elements inside
    /// shadow trees are reported as they are: the caller retargets for the tree it reads from.
    /// </summary>
    /// <param name="x">Viewport x in CSS px.</param>
    /// <param name="y">Viewport y in CSS px.</param>
    /// <param name="results">Receives the elements.</param>
    /// <returns>How many were written.</returns>
    public int ElementsFromPoint(double x, double y, Span<Node> results)
    {
        FlushPending();
        HitResult[] buffer = _hitBuffer;
        int n = _hits.HitTestAll(x, y, buffer.AsSpan(0, Math.Min(buffer.Length, results.Length)));
        for (int i = 0; i < n; i++)
        {
            results[i] = buffer[i].Node;
            buffer[i] = default;
        }

        return n;
    }

    /// <summary>
    /// The text position under a viewport point (<c>document.caretPositionFromPoint</c>, CSSOM View §5): the text node and the UTF-16 offset where
    /// a caret placed at the point would sit, from the same hit test as <see cref="ElementFromPoint(double, double)"/>.
    /// </summary>
    /// <param name="x">Viewport x in CSS px.</param>
    /// <param name="y">Viewport y in CSS px.</param>
    /// <param name="node">The text node; the null node when the point is not on text.</param>
    /// <param name="offset">The offset into the node's data; 0 when there is none.</param>
    /// <returns>True when the point is on text that belongs to a document node.</returns>
    public bool CaretPositionFromPoint(double x, double y, out Node node, out int offset)
    {
        FlushPending();
        node = default;
        offset = 0;
        if (!_hits.CaretHit(x, y, out HitResult r) || !r.IsText || r.TextNode.IsNull)
        {
            return false;
        }

        Document? doc = r.TextNode.Tree!.SourceDocument;
        int src = r.TextNode.Tree!.TextSourceOf(r.TextNode.Index);
        if (doc is null || src < 0)
        {
            return false;
        }

        node = doc.GetNode(src);
        offset = r.TextOffset;
        return !node.IsNull;
    }

    private readonly HitResult[] _hitBuffer = new HitResult[HitBufferSize];
    private const int HitBufferSize = 256;

    private HitTester NewHitTester(HtmlPage page)
    {
        var h = new HitTester(page.Fragments, page.Scroll, _options.ViewportWidth, _options.ViewportHeight) { Fonts = page.Options.Fonts, SvgGeometry = page.Options.SvgGeometry };
        h.Rebuild();
        return h;
    }

    // ------------------------------------------------------------------ states and the restyle seam

    private Node _hovered;
    private Node _active;
    private Node _focused;
    private FocusReason _focusReason;
    private bool _focusVisible;
    private bool _lastInputWasPointer;

    // The states as they were when the page was last brought up to date.
    private Node _appliedHover;
    private Node _appliedActive;
    private Node _appliedFocus;
    private bool _appliedFocusVisible;

    // The container's own ring shows only while no scroll part (a button or marker it generated) has the keyboard focus.
    private bool FocusRingVisible => _focusVisible && _focusPartKey < 0;
    private bool _statesDirty;

    private ElementStateChange[] _changes = new ElementStateChange[16];
    private int _changeCount;
    private int[] _mark = new int[64];
    private int _markStamp;

    private void MarkDirty() => _statesDirty = true;

    // The same element in the document the cascade is made for (node indices are the same in every snapshot of a page).
    private Node InSnapshot(Node n) => n.IsNull || _snapshot is null ? n : _snapshot.GetNode(n.Index);

    // The cascade as an immutable view of what the page shows now (for a rebuild, an edit or a handler).
    private DocumentStyles CurrentView()
    {
        if (_live is not null && _viewStale)
        {
            _view = _live.ToSnapshot();
            _viewStale = false;
        }

        return _view;
    }

    // Starts the cascade that moves in place; `_view` must be current.
    private LiveDocumentStyles EnsureLive() => _live ??= LiveDocumentStyles.Create(_view);

    private void MirrorFocusState(Node n, bool focused, bool visible)
    {
        if (n.IsNull)
        {
            return;
        }

        StyledNode styled = _page.Styled.FindBySource(n.Index);
        if (styled.IsNull)
        {
            return;
        }

        ElementStates states = _page.Styled.GetStates(styled) & ~(ElementStates.Focus | ElementStates.FocusVisible);
        if (focused)
        {
            states |= ElementStates.Focus | (visible ? ElementStates.FocusVisible : ElementStates.None);
        }

        _page.Styled.SetStates(styled, states);
    }

    private static ElementStates StatesOf(Node e, Node hover, Node active, Node focus, bool focusVisible)
    {
        ElementStates s = ElementStates.None;
        if (IsInclusiveAncestor(e, hover))
        {
            s |= ElementStates.Hover;
        }

        if (IsInclusiveAncestor(e, active))
        {
            s |= ElementStates.Active;
        }

        if (!focus.IsNull && e.Equals(focus))
        {
            s |= ElementStates.Focus;
            if (focusVisible)
            {
                s |= ElementStates.FocusVisible;
            }
        }

        if (IsInclusiveAncestor(e, focus))
        {
            s |= ElementStates.FocusWithin;
        }

        return s;
    }

    private static bool IsInclusiveAncestor(Node ancestor, Node node)
    {
        // Flat tree ancestors: :hover and :focus-within reach a shadow host through the slot or root the node is in.
        for (Node n = node; !n.IsNull; n = n.FlatParent)
        {
            if (n.Equals(ancestor))
            {
                return true;
            }
        }

        return false;
    }

    // Brings the document up to date with the hover, active and focus the inputs left behind. Returns what changed on the page.
    private InputOutcome FlushStates(CancellationToken ct = default)
    {
        // What an earlier flush inside a boundary run reported goes to whoever flushes next.
        InputOutcome carried = _carriedStates;
        _carriedStates = InputOutcome.None;
        return carried | FlushStatesCore(ct);
    }

    private InputOutcome _carriedStates;

    /// <summary>
    /// A node that stands for a hover, press or focus state, as an element of the page's current document: the node itself when it is one, its
    /// image after a commit that renumbered the page, otherwise the nearest ancestor (shadow host included) that is still in the document, or
    /// the null node. Hover and press retarget the way HTML says for a node that left; nothing throws.
    /// </summary>
    internal Node FreshState(Node n)
    {
        if (n.IsNull || _mutable is null || _snap is null)
        {
            return n;
        }

        Node current = ReferenceEquals(n.Document, _snap.Document) ? n : Renode(n);
        if (!current.IsNull && ReferenceEquals(current.Document, _snap.Document))
        {
            for (Node e = current; !e.IsNull; e = e.FlatParent)
            {
                if (e.IsElement)
                {
                    return e;
                }
            }

            return default;
        }

        if (TryMutableOfOlder(n, out MutableNode m))
        {
            for (int guard = 0; !m.IsNull && guard < 1_000_000; guard++)
            {
                if (_snap.Contains(m) && _snap.ToNode(m) is { IsElement: true } e)
                {
                    return e;
                }

                MutableNode up = m.Parent;
                m = up.IsNull ? m.Host : up;
            }
        }

        return default;
    }

    private int[] _stateRoots = [];

    private InputOutcome FlushStatesCore(CancellationToken ct)
    {
        if (!_statesDirty)
        {
            return InputOutcome.None;
        }

        _statesDirty = false;
        _changeCount = 0;
        // Pointer, press and focus nodes a listener's commit renumbered or removed are brought to the cascade's document first (or let go),
        // so a component that re-renders its shadow tree while input runs can never make the cascade refuse the state.
        _hovered = FreshState(_hovered);
        _active = FreshState(_active);
        _focused = FreshState(_focused);
        _appliedHover = FreshState(_appliedHover);
        _appliedActive = FreshState(_appliedActive);
        _appliedFocus = FreshState(_appliedFocus);
        if (_appliedHover.Equals(_hovered) && _appliedActive.Equals(_active) && _appliedFocus.Equals(_focused) && _appliedFocusVisible == FocusRingVisible)
        {
            return InputOutcome.None;
        }

        if (_mark.Length < _page.Document.NodeCount)
        {
            _mark = new int[Math.Max(_page.Document.NodeCount, _mark.Length * 2)];
        }

        _markStamp++;
        CollectChanges(_appliedHover);
        CollectChanges(_hovered);
        CollectChanges(_appliedActive);
        CollectChanges(_active);
        CollectChanges(_appliedFocus);
        CollectChanges(_focused);

        // The cascade belongs to the latest edited snapshot (see SetTextContent), so it names that snapshot's nodes. Only the parts that
        // moved are named; the live cascade restyles from them without allocating.
        FocusSource source = _focusPartKey >= 0 ? FocusSource.PointingDevice : (FocusRingVisible || _focusReason == FocusReason.Keyboard ? FocusSource.Keyboard : FocusSource.PointingDevice);
        HtmlStateChange change = default;
        if (!_appliedHover.Equals(_hovered))
        {
            change = change.WithHover(InSnapshot(_hovered));
        }

        if (!_appliedActive.Equals(_active))
        {
            change = change.WithActive(InSnapshot(_active));
        }

        if (!_appliedFocus.Equals(_focused) || _appliedFocusVisible != FocusRingVisible)
        {
            change = change.WithFocus(InSnapshot(_focused), source);
            // The styled tree records which element has focus and whether it shows the ring, so a reader of the tree's states sees them.
            MirrorFocusState(_appliedFocus, false, false);
            MirrorFocusState(_focused, true, FocusRingVisible);
        }

        _appliedHover = _hovered;
        _appliedActive = _active;
        _appliedFocus = _focused;
        _appliedFocusVisible = FocusRingVisible;
        LiveDocumentStyles live = EnsureLive();
        live.ApplyState(change);
        _viewStale = true;
        InputOutcome outcome = InputOutcome.StatesChanged;
        if (_changeCount == 0)
        {
            return outcome;
        }

        if (_handler is not null && _handler.ElementStatesChanged(this, LastStateChanges, live.GetContext()))
        {
            return outcome;
        }

        if (live.ChangedElementCount > 0 || live.HasInteractivePseudoElementRules)
        {
            // Rules for ::before and the like that read a state can move boxes the cascade does not list: they are looked for around these elements.
            ReadOnlySpan<int> roots = default;
            if (live.HasInteractivePseudoElementRules)
            {
                if (_stateRoots.Length < _changeCount)
                {
                    _stateRoots = new int[_changes.Length];
                }

                for (int i = 0; i < _changeCount; i++)
                {
                    _stateRoots[i] = _changes[i].Element.Index;
                }

                roots = new ReadOnlySpan<int>(_stateRoots, 0, _changeCount);
            }

            outcome |= ShowStyles(new StyleSource(live), live.ChangedElementIndices, false, false, -1, null, ct, stateRoots: roots);
        }

        return outcome;
    }

    // Brings the page up to date with a new view of the cascade, in place when the change allows it, else by building the page again.
    // `textElement` (a node index, or -1) names an element whose single text child takes `text` in the same pass.
    private InputOutcome ShowStyles(DocumentStyles styles, bool all, bool edit, int textElement, string? text, CancellationToken ct, bool rebuild = false) =>
        ShowStyles(new StyleSource(styles), all ? [] : [.. styles.ChangedElements], all, edit, textElement, text, ct, rebuild);

    private InputOutcome ShowStyles(StyleSource styles, ReadOnlySpan<int> changed, bool all, bool edit, int textElement, string? text, CancellationToken ct, bool rebuild = false, ReadOnlySpan<int> stateRoots = default)
    {
        _motionNow = Math.Max(_motionNow, _lastTime);
        if (!rebuild && !DisableInPlaceRestyle && _page.CanRestyleInPlace && _page.TryRestyle(styles, changed, all, ct, _motionNow, edit, textElement, text, stateRoots: stateRoots))
        {
            // The page object stays; its trees were updated in place, so the hit tester reads the new fragments. A restyle that changed only what
            // paint reads (a background on :hover) left every fragment where it was, and the index with it, unless the stacking order moved.
            if (_page.LastRestyleRelaid)
            {
                _hits.Invalidate();
            }
            else
            {
                _hits.StylesMoved();
            }
        }
        else
        {
            HtmlPage before = _page;
            _page = Rebuilt(_page, _live is not null ? CurrentView() : styles.ToSnapshot(), edit ? "edit" : "state change", ct);
            if (edit)
            {
                // Scroll positions follow their elements into the new tree.
                _page.Scroll.Remap(before.Styled, _page.Styled);
            }

            _hits = NewHitTester(_page);
            _queries = new LayoutQueries(_page, _hits, this);
            CarryPartFocusRing();
        }

        SettleContainers(ct);
        _generation++;
        if (_page.Motion is { } motion)
        {
            DispatchMotionEvents(motion);
        }

        return InputOutcome.Relaid;
    }

    // A text-only change: the page shows `text` in the element without a restyle (the cascade does not read text), or is built again.
    private InputOutcome ShowText(int sourceIndex, string text, CancellationToken ct)
    {
        _motionNow = Math.Max(_motionNow, _lastTime);
        if (!DisableInPlaceRestyle && _page.CanRestyleInPlace && _page.TryApplyText(sourceIndex, text, ct))
        {
            _hits.RebuildAfterSplice();
        }
        else
        {
            HtmlPage before = _page;
            _page = Rebuilt(_page, CurrentView(), "text change", ct);
            _page.Scroll.Remap(before.Styled, _page.Styled);
            _hits = NewHitTester(_page);
            _queries = new LayoutQueries(_page, _hits, this);
        }

        SettleContainers(ct);
        _generation++;
        return InputOutcome.Relaid;
    }

    private void CollectChanges(Node start)
    {
        for (Node e = start; e.IsElement; e = e.FlatParent)
        {
            int idx = e.Index;
            if (_mark[idx] == _markStamp)
            {
                // Already visited, so every ancestor above is too.
                return;
            }

            _mark[idx] = _markStamp;
            ElementStates before = StatesOf(e, _appliedHover, _appliedActive, _appliedFocus, _appliedFocusVisible);
            ElementStates after = StatesOf(e, _hovered, _active, _focused, FocusRingVisible);
            if (before != after)
            {
                if (_changeCount == _changes.Length)
                {
                    Array.Resize(ref _changes, _changes.Length * 2);
                }

                _changes[_changeCount++] = new ElementStateChange(e, before, after);
            }
        }
    }

    /// <summary>
    /// Replaces the page after the document's styles, layout or scroll content changed outside the engine's own state handling (for
    /// instance a handler that relaid out the page itself). The hit tester and layout queries are rebuilt for it.
    /// </summary>
    /// <param name="page">The new page; it must be built from the same document.</param>
    /// <exception cref="ArgumentNullException"><paramref name="page"/> is null.</exception>
    /// <exception cref="ArgumentException">The page is for another document.</exception>
    public void Adopt(HtmlPage page)
    {
        ArgumentNullException.ThrowIfNull(page);
        if (!ReferenceEquals(page.Document, _page.Document))
        {
            throw new ArgumentException("The page is built from another document.", nameof(page));
        }

        _page = page;
        HookTopLayer();
        _hits = NewHitTester(page);
        _queries = new LayoutQueries(page, _hits, this);
        _generation++;
    }
}
