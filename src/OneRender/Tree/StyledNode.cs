using OneRender.Style;

namespace OneRender.Tree;

/// <summary>What a <see cref="StyledNode"/> stands for.</summary>
public enum StyledNodeKind : byte
{
    /// <summary>An element.</summary>
    Element,

    /// <summary>A run of text. Its style is its parent's.</summary>
    Text,

    /// <summary>The <c>::marker</c> of a list item (CSS Lists 3 §3). A list item's first child; the box tree turns it into a marker placeholder.</summary>
    Marker,

    /// <summary>The <c>::before</c> of an element (CSS Pseudo-Elements 4 §4); only present when its <c>content</c> generates a box. Its text is the generated string.</summary>
    Before,

    /// <summary>The <c>::after</c> of an element; see <see cref="Before"/>.</summary>
    After,

    /// <summary>The box that holds the track of an <c>input type=range</c> (its shadow container): a flex container that centers the track in the input.</summary>
    SliderContainer,

    /// <summary>The track of a range (<c>::slider-track</c>, CSS Forms 1): a child of the <see cref="SliderContainer"/>, styled from the cascade.</summary>
    SliderTrack,

    /// <summary>The thumb of a range (<c>::slider-thumb</c>): the track's only child, styled from the cascade.</summary>
    SliderThumb,

    /// <summary>The <c>::first-letter</c> of a block container (CSS Pseudo-Elements 4 §2.2): an inline (or floated) box holding the first letter of the container's first formatted line, with the punctuation around it. Its text is that part of the source text.</summary>
    FirstLetter,

    /// <summary>A <c>::scroll-button()</c> of a scroll container (CSS Overflow 5 section 3.2): a child after the container's <c>::after</c>, generated when its <c>content</c> is not none.</summary>
    ScrollButton,

    /// <summary>The <c>::scroll-marker-group</c> of a scroll container (CSS Overflow 5 section 3.1.4): a sibling that follows the container.</summary>
    ScrollMarkerGroup,

    /// <summary>A <c>::scroll-button()</c> of a scroll container that has a parent: a sibling that follows the container (and precedes its <c>::scroll-marker-group</c>), so it takes part in the parent's layout, a flex container's included. The root element's buttons are <see cref="ScrollButton"/> children.</summary>
    ScrollButtonSibling,

    /// <summary>The <c>::scroll-marker</c> of an element (CSS Overflow 5 section 3.3): a child of the <see cref="ScrollMarkerGroup"/> of the nearest scroll container above the element that has one, generated when its <c>content</c> is not none.</summary>
    ScrollMarker,
}

/// <summary>Size limits for building a tree from untrusted input. Checked before anything is stored.</summary>
public sealed class TreeLimits
{
    /// <summary>The defaults: 2 million nodes, depth 1,048,576, 32 million characters of text.</summary>
    public static TreeLimits Default { get; } = new();

    /// <summary>The most nodes in one tree; later nodes are dropped with a diagnostic. Default 2,000,000.</summary>
    public int MaxNodes { get; init; } = 2_000_000;

    /// <summary>The deepest nesting; deeper nodes are dropped with a diagnostic. Default 1,048,576. Nothing in the engine recurses on tree depth.</summary>
    public int MaxDepth { get; init; } = 1 << 20;

    /// <summary>The most UTF-16 units of text in one tree. Default 33,554,432.</summary>
    public int MaxTextLength { get; init; } = 32 * 1024 * 1024;

    /// <summary>
    /// The most UTF-16 units of generated text (the text of <c>::before</c>, <c>::after</c> and <c>::marker</c>) a tree built from a
    /// document holds; a piece that does not fit is left empty, with a diagnostic. One rule on many elements repeats its text for each,
    /// so this is far below <see cref="MaxTextLength"/>. Text a host sets itself does not count. Default 4,194,304.
    /// </summary>
    public int MaxGeneratedTextLength { get; init; } = 4 * 1024 * 1024;
}

/// <summary>
/// Lets the host tell the engine what it cannot know itself: the natural size of replaced content such as images.
/// The engine never loads, decodes or fetches anything.
/// </summary>
/// <remarks>
/// Layout of very deeply nested content may continue on a further thread while the calling thread waits, so this may be called on
/// another thread than the one that called the engine (see docs/untrusted-input.md).
/// </remarks>
public interface IResourceResolver
{
    /// <summary>Looks up the natural size of replaced content.</summary>
    /// <param name="kind">What kind of element asks.</param>
    /// <param name="source">The element's source attribute (<c>src</c>, or <c>data</c> for <c>object</c>); empty when it has none.</param>
    /// <param name="width">The natural width in CSS px, 0 or more.</param>
    /// <param name="height">The natural height in CSS px, 0 or more.</param>
    /// <returns>False when the size is unknown; the engine then uses the defaults of HTML Standard §15.4 (300 by 150 for canvas, video, iframe and embedded objects, no natural size for an image).</returns>
    bool TryGetNaturalSize(ReplacedKind kind, ReadOnlySpan<char> source, out double width, out double height);

    /// <summary>
    /// The same question as <see cref="Painting.IImageSource.AllowsEmbeddedResource"/>, asked of the resolver, so that a page without an image
    /// source can refuse too. A class that is both is asked once. A class that wraps another resolver must forward it.
    /// </summary>
    /// <param name="element">The <c>iframe</c>, <c>object</c> or <c>embed</c> element.</param>
    /// <param name="address">The attribute's value; made absolute in a nested document or one with a <c>base</c> element.</param>
    /// <returns>True (the default) to let the element use the address.</returns>
    bool AllowsEmbeddedResource(RecursiveAI.OneHtml.Node element, string address) => true;

    /// <summary>
    /// Supplies the source text of an HTML document that an <c>iframe</c>, <c>object</c> or <c>embed</c> shows (HTML Standard §4.8.5 to §4.8.7).
    /// The engine lays the document out in the element's content box and paints it into the page's display list.
    /// </summary>
    /// <param name="address">The absolute address of the resource: the element's <c>src</c> (or <c>data</c>) resolved against the address of the document that contains it, without a fragment.</param>
    /// <param name="html">The document's source decoded to text.</param>
    /// <returns>False when the host has no HTML document at the address (it may be an image, or missing); the element then shows what its resource is, if anything. The default implementation returns false, so an element shows no nested document.</returns>
    bool TryGetDocument(string address, out string? html)
    {
        html = null;
        return false;
    }

    /// <summary>
    /// Supplies the source of an SVG file that a <c>use</c> element of an inline svg names (<c>href="icons.svg#name"</c>). The engine asks only for
    /// files of the document's own origin, never for <c>data:</c> addresses, and asks while it builds the page.
    /// </summary>
    /// <param name="address">The reference resolved against the document's base address, without its fragment; as written when there is no base.</param>
    /// <param name="svg">The file's source decoded to text; at most 2,097,152 characters are read.</param>
    /// <returns>False when the host has no SVG file at the address. The default implementation returns false, so such a <c>use</c> draws nothing.</returns>
    bool TryGetSvg(string address, out string? svg)
    {
        svg = null;
        return false;
    }

    /// <summary>
    /// Looks up the aspect ratio of embedded content that has a ratio but no size of its own, such as an SVG document with a <c>viewBox</c> and no
    /// <c>width</c> or <c>height</c>. The host then answers <see cref="double.PositiveInfinity"/> from <see cref="TryGetNaturalSize"/> for that content.
    /// </summary>
    /// <param name="kind">What kind of element asks.</param>
    /// <param name="source">The element's source attribute.</param>
    /// <param name="ratio">The width divided by the height.</param>
    /// <returns>False when the content has no ratio of its own; the default implementation returns false.</returns>
    bool TryGetNaturalRatio(ReplacedKind kind, ReadOnlySpan<char> source, out double ratio)
    {
        ratio = 0;
        return false;
    }

    /// <summary>
    /// Looks up the alpha channel of an image, for <c>shape-outside</c> (CSS Shapes 1 §5, "Shapes from Image"): the float area is where the
    /// image is more opaque than <c>shape-image-threshold</c>. The engine never decodes images itself.
    /// </summary>
    /// <param name="address">The address as written in the <c>url()</c> of the style sheet.</param>
    /// <param name="width">The width of the alpha grid in pixels, 1 or more.</param>
    /// <param name="height">The height of the alpha grid in pixels, 1 or more.</param>
    /// <param name="alpha">One byte per pixel, 0 transparent to 255 opaque, row by row from the top left, at least <paramref name="width"/> × <paramref name="height"/> bytes. Pixels of an image with no alpha channel are all 255. At most 16 million pixels are read; larger grids are refused.</param>
    /// <returns>False when the host has no such image (the float then wraps by its margin box); the default implementation returns false.</returns>
    bool TryGetImageAlpha(ReadOnlySpan<char> address, out int width, out int height, out ReadOnlyMemory<byte> alpha)
    {
        width = height = 0;
        alpha = default;
        return false;
    }

    /// <summary>
    /// The key to ask for a file by when its <c>url()</c> carries request modifiers. The engine calls this only then, and passes what comes back
    /// to the other members unchanged: it is the host's own key for the address as modified. The default is the address itself, which loads
    /// the file as if there were no modifiers.
    /// </summary>
    /// <param name="address">The address the other members would be asked for without modifiers, its fragment included.</param>
    /// <param name="modifiers">What the modifiers ask of the request.</param>
    /// <returns>The host's key. Keep a fragment the address has at its end.</returns>
    string AddressWithModifiers(string address, in UrlRequestModifiers modifiers) => address;
}

/// <summary>A handle to a node of a <see cref="StyledTree"/>. Cheap to copy; valid until the node is removed and its slot reclaimed, or the tree is cleared (see <see cref="IsValid"/>).</summary>
public readonly struct StyledNode : IEquatable<StyledNode>
{
    // Field order matters on arm64: the two ints of a handle passed by value share one register, and .NET 10's JIT
    // (10.0.14) addresses arrays with that whole register when the *low* half is the index, so a non-zero generation
    // sent array stores to a wild address. Keeping Index in the high half makes the JIT shift it out first. Do not reorder.
    internal StyledNode(StyledTree tree, int index)
    {
        Tree = tree;
        Generation = tree.GenerationOf(index);
        Index = index;
    }

    /// <summary>The tree the node belongs to; null for the default value.</summary>
    public StyledTree? Tree { get; }

    /// <summary>Counts how often the slot at <see cref="Index"/> has been given back; a handle whose count differs from the slot's refers to a node that no longer exists.</summary>
    internal int Generation { get; }

    /// <summary>The node's position in the tree's columns. Stable for as long as the node exists; the position of a removed node is reused by later nodes, so check <see cref="IsValid"/> before trusting an old handle.</summary>
    public int Index { get; }

    /// <summary>
    /// True while the handle refers to the node it was made for. It becomes false once the node was removed and the tree reclaimed its
    /// slot (at the next flush of the page that owns the tree, or at the next insert of a tree no page tracks), and after <see cref="StyledTree.Clear"/>.
    /// The null handle is not valid. Every other member throws <see cref="InvalidOperationException"/> on an invalid handle.
    /// </summary>
    public bool IsValid => Tree is not null && Tree.GenerationOf(Index) == Generation;

    private StyledTree T
    {
        get
        {
            StyledTree t = Tree!;
            if (t.GenerationOf(Index) != Generation)
            {
                throw new InvalidOperationException("The node was removed from the tree; its slot may belong to another node now.");
            }

            return t;
        }
    }

    /// <summary>True for the default value, which refers to no node.</summary>
    public bool IsNull => Tree is null;

    /// <summary>What the node stands for.</summary>
    public StyledNodeKind Kind => (StyledNodeKind)T.KindOf(Index);

    /// <summary>The parent, or the null handle for the root.</summary>
    public StyledNode Parent => T.Make(T.ParentOf(Index));

    /// <summary>The first child, or the null handle.</summary>
    public StyledNode FirstChild => T.Make(T.FirstChildOf(Index));

    /// <summary>The last child, or the null handle.</summary>
    public StyledNode LastChild => T.Make(T.LastChildOf(Index));

    /// <summary>The next sibling, or the null handle.</summary>
    public StyledNode NextSibling => T.Make(T.NextSiblingOf(Index));

    /// <summary>The style row of the node.</summary>
    public StyleId Style => T.StyleOf(Index);

    /// <summary>The computed values of the node.</summary>
    public ref readonly ComputedValues Values => ref T.Styles[T.StyleOf(Index)];

    /// <summary>The lower-case local name of an element (<c>div</c>); empty for other kinds.</summary>
    public string TagName => T.TagNameOf(Index);

    /// <summary>The text of a <see cref="StyledNodeKind.Text"/>, <see cref="StyledNodeKind.Before"/> or <see cref="StyledNodeKind.After"/> node; empty otherwise. Valid until the tree is cleared or grows.</summary>
    public ReadOnlySpan<char> Text => T.TextOf(Index);

    /// <summary>The address of replaced content (<c>src</c> of an image, <c>data</c> of an object) as written, or null when there is none.</summary>
    public string? ReplacedSource => T.ReplacedSourceOf(Index);

    /// <summary>What an svg draws itself when it holds foreignObject elements: the part of its markup before the first one (see <c>StyledTree.SetPaintSource</c>); null draws <see cref="ReplacedSource"/>.</summary>
    internal string? PaintSource => T.PaintSourceOf(Index);

    /// <summary>For a foreignObject, the part of its svg's markup that is drawn above it; null when there is none.</summary>
    internal string? ForeignTail => T.ForeignTailOf(SourceIndex);

    /// <summary>The kind of replaced content an element carries, or <see cref="ReplacedKind.None"/>.</summary>
    public ReplacedKind Replaced => T.ReplacedOf(Index);

    /// <summary>The natural width of replaced content in px, or NaN when it has none.</summary>
    public double NaturalWidth => T.NaturalWidthOf(Index);

    /// <summary>The natural height of replaced content in px, or NaN when it has none.</summary>
    public double NaturalHeight => T.NaturalHeightOf(Index);

    /// <summary>The natural width times the element's effective zoom: CSS Viewport 1 §4 multiplies the natural size of replaced elements by the used zoom. NaN when there is no natural size.</summary>
    internal double ScaledNaturalWidth => ViewBoxed(SizingNaturalWidth * Values.Zoom, width: true);

    /// <summary>The natural height times the element's effective zoom; see <see cref="ScaledNaturalWidth"/>.</summary>
    internal double ScaledNaturalHeight => ViewBoxed(SizingNaturalHeight * Values.Zoom, width: false);

    // CSS Sizing 4 §5.3: frame-sizing takes a dimension of a frame's natural size from what the host reported for its document.
    private double SizingNaturalWidth => T.Frames is { } f && Values.FrameSizingTakes(true) && f.TryGetHostSize(SourceIndex, width: true, out double w) ? w : NaturalWidth;

    private double SizingNaturalHeight => T.Frames is { } f && Values.FrameSizingTakes(false) && f.TryGetHostSize(SourceIndex, width: false, out double h) ? h : NaturalHeight;

    // The natural size without the view box, for painting, which maps the box's part of the content itself.
    internal double WholeNaturalWidth => NaturalWidth * Values.Zoom;

    internal double WholeNaturalHeight => NaturalHeight * Values.Zoom;

    // CSS Images 4 `object-view-box`: content with a view box has that box's size as its natural size.
    private double ViewBoxed(double side, bool width)
    {
        ref readonly ComputedValues v = ref Values;
        if (v.ObjectViewBox.Kind == ViewBoxKind.None)
        {
            return side;
        }

        return v.ObjectViewBox.TryResolve(NaturalWidth * v.Zoom, NaturalHeight * v.Zoom, out var box) ? (width ? box.Width : box.Height) : side;
    }

    /// <summary>The natural aspect ratio (width over height) of replaced content that has a ratio but no size (an <c>svg</c> with only a <c>viewBox</c>), or 0.</summary>
    public double NaturalRatio => T.NaturalRatioOf(Index);

    // True when the natural size is the HTML default of 300 by 150, which carries no aspect ratio of its own.
    internal bool NaturalIsDefault => T.NaturalIsDefaultOf(Index);

    /// <summary>
    /// The index of the OneHtml node this node was made from (<c>Node.Index</c>), or -1 for a builder node and for generated nodes.
    /// Pair it with the tree's <see cref="StyledTree.SourceDocument"/> to get the OneHtml node back.
    /// </summary>
    public int SourceIndex => T.SourceIndexOf(Index);

    /// <inheritdoc />
    public bool Equals(StyledNode other) => ReferenceEquals(Tree, other.Tree) && Index == other.Index && Generation == other.Generation;

    /// <inheritdoc />
    public override bool Equals(object? obj) => obj is StyledNode n && Equals(n);

    /// <inheritdoc />
    public override int GetHashCode() => Index;

    /// <summary>Equality.</summary>
    public static bool operator ==(StyledNode left, StyledNode right) => left.Equals(right);

    /// <summary>Inequality.</summary>
    public static bool operator !=(StyledNode left, StyledNode right) => !left.Equals(right);

    /// <inheritdoc />
    public override string ToString() => Tree is null ? "(null)" : (IsValid ? Kind.ToString() : "Stale") + "#" + Index.ToString(System.Globalization.CultureInfo.InvariantCulture);
}
