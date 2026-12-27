using RecursiveAI.OneHtml.Css;
using OneRender.Style;
using RecursiveAI.OneHtml;

namespace OneRender.Tree;

/// <summary>
/// The styled-node tree: elements, text and generated content with their computed styles, in struct-of-arrays columns.
/// It is the engine's front-end-neutral input. <see cref="HtmlFrontEnd"/> fills it from a OneHtml document and cascade;
/// the <c>Add…</c> methods fill it from C# with no HTML involved. Both go through the same computed-value code.
/// </summary>
/// <remarks>
/// The tree is retained: <see cref="Clear"/> keeps the columns, the style table and the interned names, so building the
/// same content again allocates nothing. Not thread-safe.
/// </remarks>
public sealed partial class StyledTree : IStyleHolder
{
    private static readonly string[] ReplacedTags = ["img", "video", "canvas", "iframe", "embed", "object", "svg"];

    private readonly StyleDeclaration.Source _builderSource = new();
    private readonly Dictionary<string, int> _tagIds = new(StringComparer.Ordinal);
    private readonly Dictionary<string, string> _sources = new(StringComparer.Ordinal);
    private readonly List<string> _tags = ["" ];
    private byte[] _kind;
    private int[] _parent;
    private int[] _first;
    private int[] _last;
    private int[] _next;
    private int[] _depth;
    private int[] _style;
    private int[] _source;
    private RecursiveAI.OneHtml.Css.ComputedStyle?[] _computed;
    private int[] _tsrc;
    private byte[] _pseudo; // the pseudo-element a generated scroll part stands for (as a PseudoElementKind value)
    private int[] _tag;
    private int[] _textStart;
    private int[] _textLength;
    private byte[] _replaced;
    private double[] _naturalW;
    private double[] _naturalH;
    private double[] _naturalRatio;
    private bool[] _naturalDefault;
    private int[] _span;
    private string?[] _src;
    private char[] _text;
    private int[] _sourceToNode = [];
    private int[] _gen;
    private int[] _free = new int[64];
    private int _freeCount;
    private int[] _dead = new int[16];
    private int _deadCount;
    private int _count;
    private int _textCount;

    // What each node's generated text counts towards Limits.MaxGeneratedTextLength, and the sum.
    private int[] _generatedLength;
    private int _generatedCount;
    private bool _generatedLimitReported;
    private bool _limitReported;
    private bool _textLimitReported;
    private Document? _document;

    /// <summary>Creates an empty tree.</summary>
    /// <param name="styles">The table to compute styles into; a new one when null. Trees may share a table.</param>
    /// <param name="limits">Size limits; <see cref="TreeLimits.Default"/> when null.</param>
    public StyledTree(StyleTable? styles = null, TreeLimits? limits = null)
    {
        Styles = styles ?? new StyleTable();
        Styles.AddHolder(this);
        Limits = limits ?? TreeLimits.Default;
        _kind = new byte[64];
        _gen = new int[64];
        _parent = new int[64];
        _first = new int[64];
        _last = new int[64];
        _next = new int[64];
        _depth = new int[64];
        _style = new int[64];
        _source = new int[64];
        _computed = new RecursiveAI.OneHtml.Css.ComputedStyle?[64];
        _tsrc = new int[64];
        _pseudo = new byte[64];
        _tag = new int[64];
        _textStart = new int[64];
        _textLength = new int[64];
        _generatedLength = new int[64];
        _replaced = new byte[64];
        _naturalW = new double[64];
        _naturalH = new double[64];
        _naturalRatio = new double[64];
        _naturalDefault = new bool[64];
        _span = new int[64];
        _src = new string?[64];
        _text = new char[256];
        _tagIds[""] = 0;
    }

    /// <summary>The computed styles of the nodes.</summary>
    public StyleTable Styles { get; }

    /// <summary>The size limits in force.</summary>
    public TreeLimits Limits { get; }

    /// <summary>What was dropped or ignored while building: limits hit, invalid values met. Cleared by <see cref="Clear"/>.</summary>
    public DiagnosticBag Diagnostics => Styles.Diagnostics;

    /// <summary>
    /// The number of node slots in use or waiting for reuse: one more than the largest <see cref="StyledNode.Index"/> ever handed out.
    /// Removed nodes give their slots back for later inserts, so this stays near the most nodes the tree held at once however long it
    /// lives. Index-keyed tables are sized by it; loops over it must skip free slots (<see cref="IsFreeSlot"/>).
    /// </summary>
    public int Count => _count;

    /// <summary>The size of the text arena in chars; it follows the live text, not the text ever stored.</summary>
    internal int TextCapacity => _text.Length;

    /// <summary>The number of nodes in the tree, including removed ones whose slots have not been reclaimed yet.</summary>
    public int LiveCount => _count - _freeCount;

    /// <summary>The number of slots the columns can hold before they grow.</summary>
    public int Capacity => _kind.Length;

    /// <summary>Slots ready for the next inserts.</summary>
    public int FreeSlots => _freeCount;

    /// <summary>The host's resource resolver, used for the natural size of replaced content. Null means no sizes are known.</summary>
    public IResourceResolver? Resolver { get; set; }

    /// <summary>The address of the document itself, which is its origin; a <c>base</c> element does not change it.</summary>
    internal string? DocumentAddress { get; set; }

    /// <summary>The <c>@position-try</c> rules of the document, or null when it has none.</summary>
    internal PositionTryRules? PositionTryRules { get; set; }

    /// <summary>The OneHtml document the tree was built from, or null for a builder tree.</summary>
    public Document? SourceDocument => _document;

    /// <summary>The root, or the null handle when the tree is empty.</summary>
    public StyledNode Root => _count == 0 ? default : new StyledNode(this, 0);

    internal const byte FreeKind = 255;

    internal int GenerationOf(int index) => (uint)index < (uint)_gen.Length ? _gen[index] : -1;

    /// <summary>True for a slot that holds no node (reclaimed, waiting for reuse).</summary>
    internal bool IsFreeSlot(int index) => _kind[index] == FreeKind;

    /// <summary>The <c>&lt;clipPath&gt;</c> elements of the document's inline svgs by id, for <c>clip-path: url(#id)</c>.</summary>
    internal Dictionary<string, ClipPathDef> ClipPaths { get; } = new(StringComparer.Ordinal);

    /// <summary>The <c>&lt;filter&gt;</c> elements of the document's inline svgs by id, for <c>filter: url(#id)</c>.</summary>
    internal Dictionary<string, FilterDef> FilterDefs { get; } = new(StringComparer.Ordinal);

    /// <summary>Every clip path, mask and dependency of the document's inline svgs, in document order; the first definition of an id wins.</summary>
    internal List<SvgDef> SvgDefs { get; } = [];

    /// <summary>Reads the definitions of an SVG file that a url() with a fragment names (see <c>HtmlFrontEnd.ReferencedSvg</c>).</summary>
    internal Func<string, SvgReferenceFile?>? ReferencedSvg { get; set; }

    /// <summary>Shapes of the document's inline svgs by id, as path data, for <c>offset-path: url(#id)</c>.</summary>
    internal Dictionary<string, string> OffsetShapes { get; } = new(StringComparer.Ordinal);

    /// <summary>Removes every node and diagnostic; keeps all storage and cached styles.</summary>
    public void Clear()
    {
        _foreign.Clear();
        _paintSource.Clear();
        _foreignTail.Clear();
        _firstLine.Clear();
        _firstLineBackground.Clear();
        _lineOwners.Clear();
        _lang.Clear();
        _partOwner.Clear();
        _partHosts.Clear();
        _columnIndex.Clear();
        _columnHosts.Clear();
        // Handles from before the call stop being valid.
        for (int i = 0; i < _count; i++)
        {
            _gen[i]++;
            _kind[i] = FreeKind;
            _decl[i] = null;
            _src[i] = null;
            if (_focusDecl is not null)
            {
                _focusDecl[i] = null;
            }

            if (_hoverDecl is not null)
            {
                _hoverDecl[i] = null;
            }

            if (_activeDecl is not null)
            {
                _activeDecl[i] = null;
            }
        }

        _freeCount = 0;
        _deadCount = 0;
        _count = 0;
        _textCount = 0;
        _limitReported = false;
        _textLimitReported = false;
        Array.Clear(_generatedLength);
        _generatedCount = 0;
        _generatedLimitReported = false;
        _document = null;
        _cleared |= _tracking; // a live page must restyle and lay out the tree that is built next
        _tracking = false;
        _chgCount = 0;
        _chgOverflow = false;
        _structureEpoch++;
        ClipPaths.Clear();
        FilterDefs.Clear();
        SvgDefs.Clear();
        OffsetShapes.Clear();
        _nameToNode.Clear();
        _nodeToName.Clear();
        Styles.Diagnostics.Clear();
        ClearSvgMotion();
    }

    // ---- builder front end ----

    /// <summary>Adds the root element. The tree must be empty.</summary>
    /// <param name="tag">The element's local name, for example <c>div</c>. ASCII letters are lower-cased by the caller; names are compared ordinally.</param>
    /// <param name="style">Declared values; null for none.</param>
    /// <returns>The new node.</returns>
    /// <exception cref="InvalidOperationException">The tree already has a root.</exception>
    public StyledNode AddRoot(string tag, StyleDeclaration? style = null)
    {
        ArgumentNullException.ThrowIfNull(tag);
        if (_count != 0)
        {
            throw new InvalidOperationException("The tree already has a root; call Clear first.");
        }

        return AddBuilderElement(-1, tag, style);
    }

    /// <summary>Adds an element as the last child of <paramref name="parent"/>.</summary>
    /// <param name="parent">An element of this tree. A null handle or a node dropped by a limit adds nothing.</param>
    /// <param name="tag">The element's local name. <c>img</c>, <c>video</c>, <c>canvas</c>, <c>iframe</c>, <c>embed</c>, <c>object</c> and <c>svg</c> are replaced elements and take no children.</param>
    /// <param name="style">Declared values; null for none.</param>
    /// <returns>The new node, or the null handle when a limit stopped it (a diagnostic says which).</returns>
    /// <exception cref="ArgumentException"><paramref name="parent"/> belongs to another tree, or is a text node.</exception>
    public StyledNode AddElement(StyledNode parent, string tag, StyleDeclaration? style = null)
    {
        ArgumentNullException.ThrowIfNull(tag);
        if (parent.IsNull)
        {
            return default;
        }

        CheckParent(parent);
        return AddBuilderElement(parent.Index, tag, style);
    }

    /// <summary>Adds text as the last child of <paramref name="parent"/>. The text takes its parent's style.</summary>
    /// <param name="parent">An element of this tree.</param>
    /// <param name="text">The text, unprocessed: white space is collapsed by layout according to <c>white-space</c>. Empty text adds nothing.</param>
    /// <returns>The new node, or the null handle when nothing was added.</returns>
    /// <exception cref="ArgumentException"><paramref name="parent"/> belongs to another tree, or is a text node.</exception>
    public StyledNode AddText(StyledNode parent, ReadOnlySpan<char> text)
    {
        if (parent.IsNull || text.IsEmpty)
        {
            return default;
        }

        CheckParent(parent);
        int idx = AppendText(parent.Index, text);
        return Make(idx);
    }

    /// <summary>Sets the natural size of replaced content of a builder element.</summary>
    /// <param name="node">A replaced element of this tree.</param>
    /// <param name="width">Width in px; NaN for none.</param>
    /// <param name="height">Height in px; NaN for none.</param>
    public void SetNaturalSize(StyledNode node, double width, double height)
    {
        if (!node.IsValid || !ReferenceEquals(node.Tree, this))
        {
            throw new ArgumentException("The node does not belong to this tree, or it was removed and its slot reclaimed.", nameof(node));
        }

        double w = width < 0 ? double.NaN : width, h = height < 0 ? double.NaN : height;
        if (!_naturalW[node.Index].Equals(w) || !_naturalH[node.Index].Equals(h))
        {
            _naturalW[node.Index] = w;
            _naturalH[node.Index] = h;
            NoteReplaced(node.Index);
        }
    }

    /// <summary>Sets the address of replaced content of a builder element; the display list refers to it through the host's <see cref="Painting.IImageSource"/>.</summary>
    /// <param name="node">A replaced element of this tree.</param>
    /// <param name="source">The address the host's image source understands; null for none.</param>
    public void SetReplacedSource(StyledNode node, string? source)
    {
        if (!node.IsValid || !ReferenceEquals(node.Tree, this))
        {
            throw new ArgumentException("The node does not belong to this tree, or it was removed and its slot reclaimed.", nameof(node));
        }

        if (!string.Equals(_src[node.Index], source, StringComparison.Ordinal))
        {
            _src[node.Index] = source;
            NoteReplaced(node.Index);
        }
    }

    private readonly Dictionary<int, byte> _mediaFlags = [];

    internal void SetMediaFlags(int i, byte flags) => _mediaFlags[i] = flags;

    // Bit 0: the element shows its built-in controls. Bit 1: it is an audio element.
    internal byte MediaFlagsOf(int i) => _mediaFlags.TryGetValue(i, out byte b) ? b : (byte)0;

    private readonly Dictionary<int, Painting.ImageHandle> _canvas = [];

    /// <summary>Sets the bitmap a <c>canvas</c> element shows, or the frame of a <c>video</c> element. The host draws into the pixels behind the handle and tells the page when they change (<see cref="LivePage.InvalidateImage(Painting.ImageHandle)"/>).</summary>
    /// <param name="node">A <c>canvas</c> or <c>video</c> element of this tree.</param>
    /// <param name="image">The handle the display list draws; null removes the bitmap (zero is a valid handle).</param>
    /// <exception cref="ArgumentException">The node does not belong to this tree.</exception>
    public void SetCanvasImage(StyledNode node, Painting.ImageHandle? image)
    {
        if (!node.IsValid || !ReferenceEquals(node.Tree, this))
        {
            throw new ArgumentException("The node does not belong to this tree, or it was removed and its slot reclaimed.", nameof(node));
        }

        SetCanvasHandle(node.Index, image);
    }

    internal void SetCanvasHandle(int i, Painting.ImageHandle? image)
    {
        if (image is { } h)
        {
            _canvas[i] = h;
        }
        else
        {
            _canvas.Remove(i);
        }
    }

    internal bool TryGetCanvasHandle(int i, out Painting.ImageHandle image) => _canvas.TryGetValue(i, out image);

    // foreignObject elements that have a box inside an inline svg (SVG 2 section 13.5).
    private readonly HashSet<int> _foreign = [];

    internal void MarkForeign(int i) => _foreign.Add(i);

    // The drawing of an svg that holds foreignObject elements comes in pieces so the objects sit in the paint order of the document (SVG 2 §13.5):
    // the svg's own box draws up to the first object, and each object, once drawn, draws the piece that follows it.
    private readonly Dictionary<int, string> _paintSource = [];
    private readonly Dictionary<int, string> _foreignTail = [];

    internal void SetPaintSource(int i, string? markup)
    {
        if (markup is null)
        {
            _paintSource.Remove(i);
        }
        else
        {
            _paintSource[i] = markup;
        }
    }

    internal string? PaintSourceOf(int i) => _paintSource.Count > 0 && _paintSource.TryGetValue(i, out string? m) ? m : null;

    internal void SetForeignTail(int sourceIndex, string? markup)
    {
        if (markup is null)
        {
            _foreignTail.Remove(sourceIndex);
        }
        else
        {
            _foreignTail[sourceIndex] = markup;
        }
    }

    internal string? ForeignTailOf(int sourceIndex) => _foreignTail.Count > 0 && _foreignTail.TryGetValue(sourceIndex, out string? m) ? m : null;

    /// <summary>True when some foreignObject has a box, so layout looks for the svg boxes that hold them.</summary>
    internal bool HasForeign => _foreign.Count > 0;

    private void CheckParent(StyledNode parent)
    {
        if (!parent.IsValid || !ReferenceEquals(parent.Tree, this))
        {
            throw new ArgumentException("The parent belongs to another tree, or it was removed and its slot reclaimed.", nameof(parent));
        }

        if (_kind[parent.Index] != (byte)StyledNodeKind.Element)
        {
            throw new ArgumentException("Only elements can have children.", nameof(parent));
        }
    }

    /// <summary>The style a declaration gives a box below <paramref name="parentStyle"/>, cached by declaration and parent (the front end's own parts, such as the bars of a base-appearance meter, are written as declarations).</summary>
    internal StyleId StyleFromDeclaration(StyleDeclaration declaration, StyleId parentStyle)
    {
        if (!Styles.TryGetCached(declaration, declaration.Version, parentStyle, out StyleId style))
        {
            _builderSource.Declaration = declaration;
            style = Styles.Compute(declaration, declaration.Version, _builderSource, parentStyle, true, false);
        }

        return style;
    }

    private StyledNode AddBuilderElement(int parent, string tag, StyleDeclaration? declaration)
    {
        StyleId parentStyle = parent < 0 ? default : new StyleId(_style[parent]);
        if (parent >= 0 && _replaced[parent] != (byte)ReplacedKind.None)
        {
            return default; // replaced elements take no children
        }

        StyleId style;
        object key = (object?)declaration ?? NoDeclaration;
        int version = declaration?.Version ?? 0;
        bool weak = declaration is not null; // a shared "no declaration" key is one key; a declaration a host made for a node may die with it
        if (!(weak ? Styles.TryGetCachedWeak(key, version, parentStyle, out style) : Styles.TryGetCached(key, version, parentStyle, out style)))
        {
            _builderSource.Declaration = declaration;
            style = Styles.Compute(key, version, _builderSource, parentStyle, parent >= 0, parent < 0, weak);
        }

        if (parent < 0)
        {
            Styles.NoteRoot(style);
        }

        int idx = NewNode(StyledNodeKind.Element, parent, style, -1);
        if (idx < 0)
        {
            return default;
        }

        _decl[idx] = declaration;
        int tagId = InternTag(tag);
        _tag[idx] = tagId;
        ReplacedKind rk = ReplacedKindOf(tag);
        _replaced[idx] = (byte)rk;
        if (rk != ReplacedKind.None)
        {
            SetDefaultNaturalSize(idx, rk, default);
        }

        if (Styles[style].Display.IsListItem)
        {
            AddMarker(idx, default);
        }

        return Make(idx);
    }

    private static readonly object NoDeclaration = new();

    // ---- primitives shared with the front ends ----

    internal StyledNode Make(int index) => index < 0 ? default : new StyledNode(this, index);

    internal byte KindOf(int i) => _kind[i];

    internal int ParentOf(int i) => _parent[i];

    internal int FirstChildOf(int i) => _first[i];

    internal int LastChildOf(int i) => _last[i];

    internal int NextSiblingOf(int i) => _next[i];

    internal StyleId StyleOf(int i) => new(_style[i]);

    internal string TagNameOf(int i) => _tags[_tag[i]];

    internal ReadOnlySpan<char> TextOf(int i) => new(_text, _textStart[i], _textLength[i]);

    internal ReplacedKind ReplacedOf(int i) => (ReplacedKind)_replaced[i];

    internal string? ReplacedSourceOf(int i) => _src[i];

    // Source addresses repeat from build to build; the same string object is reused so a rebuild allocates nothing once warm.
    internal void SetReplacedSource(int i, ReadOnlySpan<char> source)
    {
        if (source.IsEmpty)
        {
            _src[i] = null;
            return;
        }

        Dictionary<string, string>.AlternateLookup<ReadOnlySpan<char>> lookup = _sources.GetAlternateLookup<ReadOnlySpan<char>>();
        if (!lookup.TryGetValue(source, out string? s))
        {
            s = source.ToString();
            if (_sources.Count < 1 << 14)
            {
                _sources[s] = s;
            }
        }

        _src[i] = s;
    }

    internal void SetReplacedSource(int i, string? source) => _src[i] = source;

    internal double NaturalWidthOf(int i) => _naturalW[i];

    private const int DefaultSpan = 1 | (1 << 11);

    /// <summary>The most columns a <c>colspan</c> or <c>span</c> may cover (HTML Standard §4.9.11 clamps to 1000).</summary>
    public const int MaxColumnSpan = 1000;

    /// <summary>The most rows a <c>rowspan</c> may cover (HTML Standard §4.9.11 clamps to 65534).</summary>
    public const int MaxRowSpan = 65534;

    /// <summary>
    /// Sets the table spans of a cell (<c>colspan</c>, <c>rowspan</c>) or the <c>span</c> of a column or column group. The values are
    /// clamped to the HTML limits; a column span below 1 counts as 1. A row span of 0 means "to the end of the row group".
    /// </summary>
    /// <param name="node">The element.</param>
    /// <param name="columns">The column span (or the <c>span</c> of a column), at least 1.</param>
    /// <param name="rows">The row span, 0 for the rest of the row group.</param>
    public void SetTableSpans(StyledNode node, int columns, int rows)
    {
        CheckNode(node, nameof(node));
        int before = _span[node.Index];
        SetSpans(node.Index, columns, rows);
        if (_span[node.Index] != before)
        {
            // A span changes the table's grid, which the table lays out again from its cells.
            NoteReplaced(node.Index);
        }
    }

    internal void SetSpans(int i, int columns, int rows)
    {
        int c = Math.Clamp(columns, 1, MaxColumnSpan);
        int r = Math.Clamp(rows, 0, MaxRowSpan);
        _span[i] = c | (r << 11);
    }

    internal void ReplaceStyle(int i, StyleId style) => _style[i] = style.Index;

    // The same as a change of the node's style that a restyle found, so the boxes are patched from it.
    internal void ReplaceStyleRecorded(int i, StyleId style)
    {
        if ((_chg[i] & (byte)NodeChanges.Style) == 0)
        {
            _oldStyle[i] = _style[i];
            _oldCustom[i] = _custom[i];
        }

        _style[i] = style.Index;
        Note(i, (byte)NodeChanges.Style);
    }

    private Dictionary<int, StyleId>? _unvisited;

    /// <summary>The style a node had before its visited-link colors were put on it; queries answer from it so the history cannot be read back.</summary>
    internal bool TryGetUnvisitedStyle(int i, out StyleId style)
    {
        if (_unvisited is not null && _unvisited.TryGetValue(i, out style))
        {
            return true;
        }

        style = default;
        return false;
    }

    internal void SetUnvisitedStyle(int i, StyleId style)
    {
        if (style.IsNone)
        {
            _unvisited?.Remove(i);
        }
        else
        {
            (_unvisited ??= new())[i] = style;
        }
    }

    internal int ColumnSpanOf(int i) => _span[i] & 0x7FF;

    internal int RowSpanOf(int i) => _span[i] >> 11;

    internal double NaturalHeightOf(int i) => _naturalH[i];

    internal double NaturalRatioOf(int i) => _naturalRatio[i];

    // True when the natural size is the 300 by 150 of HTML Standard section 15.4 rather than the resource's own.
    internal bool NaturalIsDefaultOf(int i) => _naturalDefault[i];

    internal void SetNaturalRatio(int idx, double ratio) => _naturalRatio[idx] = ratio > 0 && double.IsFinite(ratio) ? ratio : 0;

    internal int SourceIndexOf(int i) => _source[i];

    // The OneHtml computed style a node came from. It is kept per node, not in the shared style row: rows are shared between nodes with
    // equal engine values, and the written form (custom properties, properties with no layout effect) differs between those nodes.
    internal RecursiveAI.OneHtml.Css.ComputedStyle? ComputedSourceOf(int i) => _computed[i];

    internal RecursiveAI.OneHtml.Css.PseudoElementKind PseudoOf(int i) => (RecursiveAI.OneHtml.Css.PseudoElementKind)_pseudo[i];

    internal void SetPseudo(int i, RecursiveAI.OneHtml.Css.PseudoElementKind k) => _pseudo[i] = (byte)k;

    internal void SetComputedSource(int i, RecursiveAI.OneHtml.Css.ComputedStyle? cs) => _computed[i] = cs;

    /// <summary>The address relative references in computed values resolve against: the document address, or the <c>&lt;base href&gt;</c> of its head. Null when the page has none.</summary>
    internal string? DocumentBaseUrl { get; set; }

    private readonly Dictionary<int, string> _lang = [];

    // The generated scroll parts (buttons, marker groups, markers) and the element each one belongs to: a part is not always inside its element
    // (a button follows its container, a marker sits in the group of the scroller above its element), so the element is kept by source index.
    private readonly Dictionary<int, int> _partOwner = [];

    // The elements that have buttons or a marker group of their own: the ones a keyboard user steps through.
    private readonly HashSet<int> _partHosts = [];

    internal void SetPartOwner(int node, int sourceIndex) => _partOwner[node] = sourceIndex;

    internal void NoteScrollPartHost(int sourceIndex) => _partHosts.Add(sourceIndex);

    // CSS Multicol 2: the column scroll markers of a multicol container, one per column, so a marker is told apart from its siblings (all made
    // for the same container) by the column it stands for. The hosts are the containers that asked for them, with how many were made.
    private readonly Dictionary<int, int> _columnIndex = [];
    private readonly Dictionary<int, int> _columnHosts = [];

    internal void SetColumnIndex(int node, int column) => _columnIndex[node] = column;

    /// <summary>The column a column scroll marker stands for, or -1 for any other node.</summary>
    internal int ColumnIndexOf(int node) => _columnIndex.Count > 0 && _columnIndex.TryGetValue(node, out int c) ? c : -1;

    internal void NoteColumnMarkerHost(int sourceIndex, int made) => _columnHosts[sourceIndex] = made;

    /// <summary>The multicol containers with column scroll markers (source index) and the number of markers made for each.</summary>
    internal Dictionary<int, int> ColumnMarkerHosts => _columnHosts;

    /// <summary>Whether the element has scroll buttons or a scroll marker group.</summary>
    internal bool HasScrollPartHost(int sourceIndex) => _partHosts.Count > 0 && _partHosts.Contains(sourceIndex);

    /// <summary>The source index of the element a scroll button, marker group or marker was generated for, or -1 for any other node.</summary>
    internal int PartOwnerOf(int node) => _partOwner.TryGetValue(node, out int s) ? s : -1;

    /// <summary>The nodes that are scroll parts, with the source index of their element, in no particular order.</summary>
    internal Dictionary<int, int> ScrollParts => _partOwner;


    // Null: the node has no language of its own (an empty string is an unknown language, and stops inheritance).
    internal void SetLanguage(int idx, string? language)
    {
        if (language is not null)
        {
            _lang[idx] = language;
        }
        else
        {
            _lang.Remove(idx);
        }
    }

    /// <summary>The language (a BCP 47 tag) of a node: its own <c>lang</c>, else its nearest ancestor's; empty when none is known.</summary>
    internal string LanguageOf(int i)
    {
        if (_lang.Count == 0)
        {
            return string.Empty;
        }

        for (int steps = 0; i >= 0 && steps < 1 << 20; steps++, i = _parent[i])
        {
            if (_lang.TryGetValue(i, out string? l))
            {
                return l;
            }
        }

        return string.Empty;
    }

    // The index of the document text node a text node was made from, or -1 (generated text, replaced content, a builder tree).
    internal int TextSourceOf(int i) => _tsrc[i];

    // ::first-letter cuts a text node into up to three nodes: where each one's text starts in the document's node.
    private readonly Dictionary<int, (int Source, int Offset)> _cutText = [];

    /// <summary>The document's text node the node's text comes from, or -1, and where in that node's text it starts.</summary>
    internal (int Source, int Offset) TextOriginOf(int i) => _cutText.Count > 0 && _cutText.TryGetValue(i, out var cut) ? cut : (_tsrc[i], 0);

    // After the document changed to a snapshot with other node indices (a mutable document): every node's source index moves to its new
    // value, and the lookup from source to node is made again. A node whose source is gone, or a removed node, has none.
    internal void RemapSource(Document document, ReadOnlySpan<int> oldToNew, int newCount)
    {
        if (_cutText.Count > 0)
        {
            RemapCutText(oldToNew);
        }

        _document = document;
        if (_sourceToNode.Length < newCount)
        {
            _sourceToNode = new int[Math.Max(newCount, _sourceToNode.Length * 2)];
        }

        Array.Fill(_sourceToNode, -1);
        for (int i = 0; i < _count; i++)
        {
            if (_kind[i] == FreeKind)
            {
                continue;
            }

            bool isText = _kind[i] == (byte)StyledNodeKind.Text;
            int old = isText ? _tsrc[i] : _source[i];
            int moved = old >= 0 && old < oldToNew.Length ? oldToNew[old] : -1;
            if (isText)
            {
                _tsrc[i] = moved;
            }
            else
            {
                _source[i] = moved;
            }

            // A node that was removed and awaits reclaiming has left the tree: the element built again in its place owns the source.
            if (moved >= 0 && moved < _sourceToNode.Length && (_parent[i] >= 0 || i == 0) && _kind[i] != SvgMotionKind)
            {
                _sourceToNode[moved] = i;
            }
        }

        RemapSvgMotion();
        if (_partOwner.Count > 0 || _partHosts.Count > 0 || _columnHosts.Count > 0)
        {
            RemapScrollPartSources(oldToNew);
        }
    }

    // The scroll parts name their elements by source index, so those move with the nodes too; an element that is gone becomes -1.
    private void RemapScrollPartSources(ReadOnlySpan<int> oldToNew)
    {
        foreach ((int node, int old) in new List<KeyValuePair<int, int>>(_partOwner))
        {
            _partOwner[node] = (uint)old < (uint)oldToNew.Length ? oldToNew[old] : -1;
        }

        int[] hosts = [.. _partHosts];
        _partHosts.Clear();
        foreach (int old in hosts)
        {
            if ((uint)old < (uint)oldToNew.Length && oldToNew[old] >= 0)
            {
                _partHosts.Add(oldToNew[old]);
            }
        }

        KeyValuePair<int, int>[] columns = [.. _columnHosts];
        _columnHosts.Clear();
        foreach ((int old, int made) in columns)
        {
            if ((uint)old < (uint)oldToNew.Length && oldToNew[old] >= 0)
            {
                _columnHosts[oldToNew[old]] = made;
            }
        }
    }

    private void RemapCutText(ReadOnlySpan<int> oldToNew)
    {
        foreach (int i in new List<int>(_cutText.Keys))
        {
            (int old, int offset) = _cutText[i];
            _cutText[i] = (old >= 0 && old < oldToNew.Length ? oldToNew[old] : -1, offset);
        }
    }

    // The text node of the document that a text node of this tree stands for is another one now, with the same place in the tree.
    internal void RebindText(int i, int sourceIndex)
    {
        if (_cutText.TryGetValue(i, out var cut))
        {
            _cutText[i] = (sourceIndex, cut.Offset);
        }

        _tsrc[i] = sourceIndex;
        _sourceToNode[sourceIndex] = i;
    }

    internal int DepthOf(int i) => _depth[i];

    internal void SetDocument(Document? document, int sourceNodeCount)
    {
        _document = document;
        if (_sourceToNode.Length < sourceNodeCount)
        {
            _sourceToNode = new int[Math.Max(sourceNodeCount, _sourceToNode.Length * 2)];
        }

        Array.Fill(_sourceToNode, -1, 0, sourceNodeCount);

        // A big document gets its columns at once: doubling up to tens of thousands of nodes allocates them twice over. An element or a
        // text of the document makes at most one node, so only generated content can ask for more.
        if (sourceNodeCount >= ColumnCapacity.Large && _kind.Length < sourceNodeCount)
        {
            Grow(sourceNodeCount + (sourceNodeCount / 8));
        }
    }

    /// <summary>The styled node made from the OneHtml node with the given <c>Node.Index</c>, or the null handle.</summary>
    /// <param name="sourceIndex">A <c>RecursiveAI.OneHtml.Node.Index</c> of <see cref="SourceDocument"/>.</param>
    public StyledNode FindBySource(int sourceIndex) =>
        (uint)sourceIndex < (uint)_sourceToNode.Length && sourceIndex >= 0 && _sourceToNode[sourceIndex] is var i and >= 0 && _kind[i] != FreeKind ? Make(i) : default;

    internal int NewNode(StyledNodeKind kind, int parent, StyleId style, int sourceIndex, bool detached = false)
    {
        if (_freeCount == 0 && _deadCount > 0 && !_tracking && !detached)
        {
            ReclaimRemoved(); // nothing watches this tree's changes, so removed nodes can go at once
        }

        // The limit bounds the nodes in the tree, not the slots ever used: a free slot is always available.
        if (_freeCount == 0 && _count >= Limits.MaxNodes)
        {
            ReportLimit("node count limit of " + Limits.MaxNodes.ToString(System.Globalization.CultureInfo.InvariantCulture) + " reached; later nodes are dropped");
            return -1;
        }

        int depth = parent < 0 ? 0 : _depth[parent] + 1;
        if (depth > Limits.MaxDepth)
        {
            ReportLimit("depth limit of " + Limits.MaxDepth.ToString(System.Globalization.CultureInfo.InvariantCulture) + " reached; deeper nodes are dropped");
            return -1;
        }

        int i;
        if (_freeCount > 0)
        {
            i = _free[--_freeCount];
        }
        else
        {
            if (_count == _kind.Length)
            {
                Grow();
            }

            i = _count++;
        }

        _kind[i] = (byte)kind;
        _parent[i] = parent;
        _first[i] = -1;
        _last[i] = -1;
        _next[i] = -1;
        _depth[i] = depth;
        _style[i] = style.Index;
        _custom[i] = null;
        bool isText = kind == StyledNodeKind.Text;
        _source[i] = isText ? -1 : sourceIndex;
        _computed[i] = null;
        _pseudo[i] = 0;
        _tsrc[i] = isText ? sourceIndex : -1;
        if (_cutText.Count > 0)
        {
            _cutText.Remove(i);
        }

        _tag[i] = 0;
        if (_lang.Count > 0)
        {
            _lang.Remove(i);
        }

        if (_partOwner.Count > 0)
        {
            _partOwner.Remove(i);
            _columnIndex.Remove(i);
        }

        if (_lineOwners.Count > 0 || _firstLine.Count > 0)
        {
            _lineOwners.Remove(i);
            _firstLine.Remove(i);
            _firstLineBackground.Remove(i);
        }

        _textStart[i] = 0;
        _textLength[i] = 0;
        _replaced[i] = 0;
        _naturalW[i] = double.NaN;
        _naturalH[i] = double.NaN;
        _naturalRatio[i] = 0;
        _naturalDefault[i] = false;
        _span[i] = DefaultSpan;
        _src[i] = null;
        _decl[i] = null;
        if (_focusDecl is not null)
        {
            _focusDecl[i] = null;
        }

        if (_hoverDecl is not null)
        {
            _hoverDecl[i] = null;
        }

        if (_activeDecl is not null)
        {
            _activeDecl[i] = null;
        }

        _states[i] = 0;
        if (_control is not null)
        {
            _control[i] = default;
        }

        _textCap[i] = 0;
        _chg[i] = 0;
        if (parent >= 0)
        {
            if (_last[parent] >= 0)
            {
                _next[_last[parent]] = i;
            }
            else
            {
                _first[parent] = i;
            }

            _last[parent] = i;
        }

        if (sourceIndex >= 0 && sourceIndex < _sourceToNode.Length)
        {
            _sourceToNode[sourceIndex] = i;
        }

        if (_tracking && !detached)
        {
            Note(i, (byte)NodeChanges.Added);
            if (parent >= 0)
            {
                Note(parent, (byte)NodeChanges.Children);
            }

            _structureEpoch++;
        }

        return i;
    }

    internal int AppendText(int parent, ReadOnlySpan<char> text, int source = -1)
    {
        if (text.Length > Limits.MaxTextLength - _textCount)
        {
            CompactText(text.Length, force: true); // holes left by removed and rewritten texts are not text
        }

        if (text.Length > Limits.MaxTextLength - _textCount)
        {
            if (!_textLimitReported)
            {
                _textLimitReported = true;
                Styles.Diagnostics.Add(DiagnosticKind.LimitExceeded, "text limit of " + Limits.MaxTextLength.ToString(System.Globalization.CultureInfo.InvariantCulture) + " characters reached; later text is dropped");
            }

            return -1;
        }

        int idx = NewNode(StyledNodeKind.Text, parent, new StyleId(_style[parent]), source);
        if (idx < 0)
        {
            return -1;
        }

        SetText(idx, text);
        return idx;
    }

    // Splits the text node `t` at a ::first-letter: the part before and the letter become new nodes in front of it, and `t` keeps the rest,
    // so the source text node still maps to the text that follows the letter.
    internal void SplitFirstLetter(int t, int start, int length, StyleId letterStyle, bool generated)
    {
        if (generated)
        {
            // ::before and ::after hold their string themselves; it moves into children so the letter can be a box of its own.
            string text = TextOf(t).ToString();
            SetText(t, default);
            if (start > 0)
            {
                AppendText(t, text.AsSpan(0, start));
            }

            int g = NewNode(StyledNodeKind.FirstLetter, t, letterStyle, -1);
            if (g >= 0)
            {
                SetText(g, text.AsSpan(start, length));
            }

            if (start + length < text.Length)
            {
                AppendText(t, text.AsSpan(start + length));
            }

            return;
        }

        string whole = TextOf(t).ToString();
        int parent = _parent[t];
        (int source, int offset) = TextOriginOf(t);
        if (start > 0)
        {
            int before = NewNodeBefore(StyledNodeKind.Text, parent, new StyleId(_style[parent]), t);
            if (before >= 0)
            {
                SetText(before, whole.AsSpan(0, start));
                _cutText[before] = (source, offset);
            }
        }

        int fl = NewNodeBefore(StyledNodeKind.FirstLetter, parent, letterStyle, t);
        if (fl >= 0)
        {
            SetText(fl, whole.AsSpan(start, length));
            _cutText[fl] = (source, offset + start);
        }

        SetText(t, whole.AsSpan(start + length));
        _cutText[t] = (source, offset + start + length);
    }

    private readonly Dictionary<int, int> _firstLine = [];
    private readonly Dictionary<int, int> _firstLineBackground = [];

    /// <summary>The style of the anonymous inline box that paints the background of a container's first line, or the default value.</summary>
    internal StyleId FirstLineBackgroundOf(int i) => _firstLineBackground.TryGetValue(i, out int s) ? new StyleId(s) : default;

    internal void SetFirstLineBackground(int i, StyleId style) => _firstLineBackground[i] = style.Index;

    internal bool HasFirstLine(int i) => _firstLine.ContainsKey(i);

    /// <summary>The style the node has on the first line of its block container (CSS2 section 5.12.1), or the default value when it has none.</summary>
    internal StyleId FirstLineOf(int i) => _firstLine.TryGetValue(i, out int s) ? new StyleId(s) : default;

    internal void SetFirstLine(int i, StyleId style)
    {
        _firstLine[i] = style.Index;
    }

    /// <summary>The counter styles the document's own <c>@counter-style</c> rules define, which the painter uses for a list marker whose type an animation changed; null when there are none.</summary>
    internal CounterStyles.UserSet? AuthorCounterStyles { get; set; }

    // The elements that asked for a ::first-line or ::first-letter rule when they were built, with what the rules said then. What is split or styled apart for one of
    // them is inside its subtree, so a change anywhere else can be applied in place.
    private readonly Dictionary<int, (ComputedStyle? Letter, ComputedStyle? Line)> _lineOwners = [];

    internal bool HasLineSplit => _lineOwners.Count > 0;

    internal void AddLineOwner(int i, ComputedStyle? letter, ComputedStyle? line) => _lineOwners[i] = (letter, line);

    internal Dictionary<int, (ComputedStyle? Letter, ComputedStyle? Line)> LineOwners => _lineOwners;

    /// <summary>The highest node at or above <paramref name="i"/> that has a first-line or first-letter rule, or -1.</summary>
    internal int OutermostLineOwner(int i)
    {
        int found = -1;
        for (; i >= 0 && _lineOwners.Count > 0; i = ParentOf(i))
        {
            if (_lineOwners.ContainsKey(i))
            {
                found = i;
            }
        }

        return found;
    }

    /// <summary>True when a text node was split into parts while building (pictures in generated content, scroll parts), so edits to that text go through a full rebuild.</summary>
    internal bool HasSplitText
    {
        get => _hasSplitText;
        set
        {
            _hasSplitText = value;
            if (value)
            {
                _splitByScrollPartsOnly = false;
            }
        }
    }

    private bool _hasSplitText, _splitByScrollPartsOnly;

    /// <summary>True when a list marker holds generated text (a number, a string): the in-place restyle and text paths leave such pages alone, and a change to a list is applied by building the list again where it stands.</summary>
    internal bool HasMarkerText { get; set; }

    /// <summary>True when something the in-place restyle and text paths do not track was made while building: split text or marker text.</summary>
    internal bool HasUntrackedText => _hasSplitText || HasLineSplit || HasMarkerText;

    /// <summary>Records that scroll parts (buttons, groups, markers) are what keeps edits from being applied in place. Keeps that distinction only while nothing else split the text.</summary>
    internal void NoteScrollPartsSplit()
    {
        if (!_hasSplitText)
        {
            _hasSplitText = true;
            _splitByScrollPartsOnly = true;
        }
    }

    /// <summary>True when <see cref="HasSplitText"/> holds only because of scroll parts, so a restyle of the parts themselves can still run in place.</summary>
    /// <summary>The scroll part that has keyboard focus, as (element index * 64 + pseudo kind), or -1; a focused button draws the focus ring.</summary>
    internal long FocusedPartKey { get; set; } = -1;

    internal bool SplitByScrollPartsOnly => _hasSplitText && _splitByScrollPartsOnly;

    internal int NewNodeBefore(StyledNodeKind kind, int parent, StyleId style, int before)
    {
        int i = NewNode(kind, parent, style, -1);
        if (i < 0 || before < 0)
        {
            return i;
        }

        // NewNode appended it as the last child; move it in front of `before`.
        int pred = -1;
        for (int c = _first[parent]; c >= 0 && c != i; c = _next[c])
        {
            if (_next[c] == i)
            {
                pred = c;
            }
        }

        if (pred >= 0)
        {
            _next[pred] = -1;
            _last[parent] = pred;
        }
        else
        {
            _first[parent] = -1;
            _last[parent] = -1;
        }

        int before2 = -1;
        for (int c = _first[parent]; c >= 0; c = _next[c])
        {
            if (c == before)
            {
                break;
            }

            before2 = c;
        }

        _next[i] = before;
        if (before2 >= 0)
        {
            _next[before2] = i;
        }
        else
        {
            _first[parent] = i;
        }

        return i;
    }

    internal void SetText(int idx, ReadOnlySpan<char> text)
    {
        if (IsGeneratedText(idx))
        {
            int held = _generatedCount - _generatedLength[idx];
            if (text.Length > Limits.MaxGeneratedTextLength - held)
            {
                if (!_generatedLimitReported)
                {
                    _generatedLimitReported = true;
                    Styles.Diagnostics.Add(DiagnosticKind.LimitExceeded, "generated text limit of " + Limits.MaxGeneratedTextLength.ToString(System.Globalization.CultureInfo.InvariantCulture) + " characters reached; further generated text is left out");
                }

                text = default;
            }

            _generatedCount = held + text.Length;
            _generatedLength[idx] = text.Length;
        }

        if (_textCount + text.Length > _text.Length)
        {
            CompactText(text.Length);
        }

        if (_textCount + text.Length > _text.Length)
        {
            Array.Resize(ref _text, (int)Math.Min(Array.MaxLength, Math.Max((long)_text.Length * 2, (long)_textCount + text.Length)));
        }

        text.CopyTo(_text.AsSpan(_textCount));
        _textStart[idx] = _textCount;
        _textLength[idx] = text.Length;
        _textCap[idx] = text.Length;
        _textCount += text.Length;
    }

    private bool IsGeneratedText(int i) =>
        IsPseudoKind(_kind[i]) || (_parent[i] >= 0 && IsPseudoKind(_kind[_parent[i]]));

    private static bool IsPseudoKind(byte kind) =>
        kind is (byte)StyledNodeKind.Before or (byte)StyledNodeKind.After or (byte)StyledNodeKind.Marker;

    internal void SetElementInfo(int idx, string tag, ReplacedKind replaced)
    {
        _tag[idx] = InternTag(tag);
        _replaced[idx] = (byte)replaced;
        if (replaced == ReplacedKind.Embedded)
        {
            HasEmbedded = true;
        }
    }

    // Set for a page whose host runs frames (HtmlPageOptions.FrameHost) and for the documents inside it: the address of an iframe is then
    // a document for the frame host alone and is never asked for as a picture.
    internal bool HostRunsFrames { get; set; }

    // Whether any element of this tree was an iframe, embed or object; the painter then makes room for their deferred content.
    internal bool HasEmbedded { get; private set; }

    // The documents of this tree's frames, when the tree belongs to a page with markup; layout asks it for the content height of a frame.
    internal NestedFrames? Frames { get; set; }

    // The default size of an audio element: 300 by 54 with no ratio, so a width alone leaves it 54 px tall (as in Chrome).
    internal void SetNaturalWithoutRatio(int idx, double w, double h)
    {
        _naturalW[idx] = w;
        _naturalH[idx] = h;
        _naturalDefault[idx] = true;
    }

    // A missing side stays missing (NaN divided is NaN).
    internal void DivideNatural(int idx, double by)
    {
        _naturalW[idx] /= by;
        _naturalH[idx] /= by;
    }

    internal void SetNatural(int idx, double w, double h)
    {
        _naturalW[idx] = w;
        _naturalH[idx] = h;
        _naturalDefault[idx] = false;
    }

    /// <summary>Gives replaced content its natural size: the host's answer, else the HTML defaults.</summary>
    internal bool SetDefaultNaturalSize(int idx, ReplacedKind kind, ReadOnlySpan<char> source, bool askHost = true)
    {
        double w = double.NaN, h = double.NaN;
        bool known = false;
        if (askHost && Resolver is not null && Resolver.TryGetNaturalSize(kind, source, out double rw, out double rh) && rw >= 0 && rh >= 0)
        {
            w = rw;
            h = rh;
            known = true;
        }
        else if (kind != ReplacedKind.Image)
        {
            // HTML Standard §15.4: canvas, video, iframe, embed and object without a known size are 300 by 150.
            w = 300;
            h = 150;
        }

        _naturalW[idx] = w;
        _naturalH[idx] = h;
        _naturalDefault[idx] = !known && kind == ReplacedKind.Embedded;
        _naturalRatio[idx] = known && Resolver is not null && Resolver.TryGetNaturalRatio(kind, source, out double rr) && rr > 0 && double.IsFinite(rr) ? rr : 0;
        return known;
    }

    internal int AddMarker(int listItem, StyleId markerStyle)
    {
        StyleId style = markerStyle.IsNone ? Styles.GetAnonymous(new StyleId(_style[listItem]), DisplayType.Inline) : markerStyle;
        return NewNode(StyledNodeKind.Marker, listItem, style, -1);
    }

    internal static ReplacedKind ReplacedKindOf(ReadOnlySpan<char> tag)
    {
        for (int i = 0; i < ReplacedTags.Length; i++)
        {
            if (tag.Equals(ReplacedTags[i], StringComparison.Ordinal))
            {
                return i switch
                {
                    0 => ReplacedKind.Image,
                    1 => ReplacedKind.Video,
                    2 => ReplacedKind.Canvas,
                    6 => ReplacedKind.Svg,
                    _ => ReplacedKind.Embedded,
                };
            }
        }

        return ReplacedKind.None;
    }

    internal int InternTag(string tag)
    {
        if (_tagIds.TryGetValue(tag, out int id))
        {
            return id;
        }

        if (_tags.Count >= 1 << 16)
        {
            return 0; // hostile input with endless distinct tag names: later ones are anonymous
        }

        id = _tags.Count;
        _tags.Add(tag);
        _tagIds[tag] = id;
        return id;
    }

    internal void ReportLimit(string message)
    {
        if (!_limitReported)
        {
            _limitReported = true;
            Styles.Diagnostics.Add(DiagnosticKind.LimitExceeded, message);
        }
    }

    private void Grow() => Grow(_kind.Length * 2);

    private void Grow(int n)
    {
        Array.Resize(ref _kind, n);
        Array.Resize(ref _gen, n);
        Array.Resize(ref _parent, n);
        Array.Resize(ref _first, n);
        Array.Resize(ref _last, n);
        Array.Resize(ref _next, n);
        Array.Resize(ref _depth, n);
        Array.Resize(ref _style, n);
        Array.Resize(ref _source, n);
        Array.Resize(ref _computed, n);
        Array.Resize(ref _tsrc, n);
        Array.Resize(ref _pseudo, n);
        Array.Resize(ref _tag, n);
        Array.Resize(ref _textStart, n);
        Array.Resize(ref _textLength, n);
        Array.Resize(ref _generatedLength, n);
        Array.Resize(ref _replaced, n);
        Array.Resize(ref _naturalW, n);
        Array.Resize(ref _span, n);
        Array.Resize(ref _naturalH, n);
        Array.Resize(ref _naturalRatio, n);
        Array.Resize(ref _naturalDefault, n);
        Array.Resize(ref _src, n);
        Array.Resize(ref _decl, n);
        Array.Resize(ref _states, n);
        if (_control is not null)
        {
            Array.Resize(ref _control, n);
        }

        Array.Resize(ref _textCap, n);
        Array.Resize(ref _oldStyle, n);
        Array.Resize(ref _custom, n);
        Array.Resize(ref _oldCustom, n);
        Array.Resize(ref _chg, n);
        if (_focusDecl is not null)
        {
            Array.Resize(ref _focusDecl, n);
        }

        if (_hoverDecl is not null)
        {
            Array.Resize(ref _hoverDecl, n);
        }

        if (_activeDecl is not null)
        {
            Array.Resize(ref _activeDecl, n);
        }
    }
}
