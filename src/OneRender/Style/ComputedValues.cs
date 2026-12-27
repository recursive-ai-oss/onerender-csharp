using OneRender.Animation;
using OneRender.Painting;

namespace OneRender.Style;

/// <summary>An immutable <c>font-family</c> list: family names in order, generic keywords lower-cased (CSS Fonts 4 §2.1).</summary>
public sealed class FontFamilyList : IEquatable<FontFamilyList>
{
    private readonly string[] _names;
    private readonly bool[] _generic;
    private int _hash;

    internal FontFamilyList(string[] names, bool[] generic)
    {
        _names = names;
        _generic = generic;
    }

    /// <summary>The initial value: <c>serif</c>, the user agent's default family.</summary>
    public static FontFamilyList Default { get; } = new(["serif"], [true]);

    /// <summary>The number of entries; at least 1.</summary>
    public int Count => _names.Length;

    /// <summary>The family name or generic keyword at <paramref name="index"/>.</summary>
    /// <param name="index">0 up to <see cref="Count"/> exclusive.</param>
    public string this[int index] => _names[index];

    /// <summary>Whether the entry at <paramref name="index"/> is a generic family keyword.</summary>
    /// <param name="index">0 up to <see cref="Count"/> exclusive.</param>
    public bool IsGeneric(int index) => _generic[index];

    /// <summary>The list as CSS text.</summary>
    public string ToCss()
    {
        var parts = new string[_names.Length];
        for (int i = 0; i < parts.Length; i++)
        {
            parts[i] = _generic[i] || (IsPlainIdentifierRun(_names[i]) && !_names[i].Contains(' ', StringComparison.Ordinal)) ? _names[i] : "\"" + _names[i].Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal) + "\"";
        }

        return string.Join(", ", parts);
    }

    private static bool IsPlainIdentifierRun(string name)
    {
        if (name.Length == 0)
        {
            return false;
        }

        foreach (string word in name.Split(' '))
        {
            if (word.Length == 0 || char.IsAsciiDigit(word[0]) || (word[0] == '-' && (word.Length == 1 || char.IsAsciiDigit(word[1]))))
            {
                return false;
            }

            foreach (char c in word)
            {
                if (!(char.IsAsciiLetterOrDigit(c) || c is '-' or '_' || c > 0x7F))
                {
                    return false;
                }
            }
        }

        return true;
    }

    /// <inheritdoc />
    public bool Equals(FontFamilyList? other)
    {
        if (other is null || other._names.Length != _names.Length)
        {
            return false;
        }

        for (int i = 0; i < _names.Length; i++)
        {
            if (!string.Equals(_names[i], other._names[i], StringComparison.Ordinal) || _generic[i] != other._generic[i])
            {
                return false;
            }
        }

        return true;
    }

    /// <inheritdoc />
    public override bool Equals(object? obj) => Equals(obj as FontFamilyList);

    /// <inheritdoc />
    public override int GetHashCode()
    {
        // Every computed style that is looked up hashes its font list, and a utility framework lists a dozen names: hashed once.
        if (_hash == 0)
        {
            var h = new HashCode();
            foreach (string n in _names)
            {
                h.Add(n, StringComparer.Ordinal);
            }

            int code = h.ToHashCode();
            _hash = code == 0 ? 1 : code;
        }

        return _hash;
    }

    /// <inheritdoc />
    public override string ToString() => ToCss();
}

[System.Flags]
internal enum QuirkyMargin : byte
{
    None = 0,
    Start = 1,
    End = 2,
}

/// <summary>
/// The computed values of every property the engine reads, for one distinct style (CSS Cascade 5 §4.4 "computed value").
/// Lengths are CSS px; percentages, <c>auto</c> and calculations with percentages stay unresolved. Instances live in a
/// <see cref="StyleTable"/>, shared by every node with the same style; read them through <c>ref readonly</c>.
/// </summary>
public partial struct ComputedValues
{
    /// <summary>The initial values of all properties (the style of a node with no declarations and no parent).</summary>
    /// <remarks>
    /// Returned by reference so no copy is made; copy it to keep a modifiable value. It lives in a heap object, not in a static field: on
    /// 32-bit WebAssembly the Mono runtime does not keep the references held by a static field of a struct this large (about 127 words
    /// or more of statics per type) alive across a garbage collection, which left the style engine reading freed objects.
    /// </remarks>
    public static ref readonly ComputedValues Initial => ref s_initial.Value;

    private static readonly InitialBox s_initial = new();

    private sealed class InitialBox
    {
        public readonly ComputedValues Value = CreateInitial();
    }

    /// <summary><c>display</c>.</summary>
    public DisplayType Display { get; internal set; }

    /// <summary><c>position</c>.</summary>
    public PositionKind Position { get; internal set; }

    /// <summary><c>float</c>.</summary>
    public FloatKind Floating { get; internal set; }

    /// <summary><c>clear</c>.</summary>
    public ClearKind Clear { get; internal set; }

    /// <summary><c>box-sizing</c>.</summary>
    public BoxSizingKind BoxSizing { get; internal set; }

    /// <summary><c>top</c>.</summary>
    public Length Top { get; internal set; }

    /// <summary><c>right</c>.</summary>
    public Length Right { get; internal set; }

    /// <summary><c>bottom</c>.</summary>
    public Length Bottom { get; internal set; }

    /// <summary><c>left</c>.</summary>
    public Length Left { get; internal set; }

    /// <summary><c>width</c>.</summary>
    public Length Width { get; internal set; }

    /// <summary><c>height</c>.</summary>
    public Length Height { get; internal set; }

    /// <summary><c>min-width</c> (<c>auto</c> initially; layout resolves it by the box's formatting context).</summary>
    public Length MinWidth { get; internal set; }

    /// <summary><c>min-height</c>.</summary>
    public Length MinHeight { get; internal set; }

    /// <summary><c>max-width</c> (<c>none</c> initially).</summary>
    public Length MaxWidth { get; internal set; }

    /// <summary><c>max-height</c>.</summary>
    public Length MaxHeight { get; internal set; }

    /// <summary>True when <c>aspect-ratio</c> contains the keyword <c>auto</c>.</summary>
    public bool AspectRatioAuto { get; internal set; }

    /// <summary>The first number of the <c>aspect-ratio</c> ratio; 0 when the property is <c>auto</c> alone.</summary>
    public double AspectRatioWidth { get; internal set; }

    /// <summary>The second number of the <c>aspect-ratio</c> ratio (1 when only one number was written); 0 when the property is <c>auto</c> alone.</summary>
    public double AspectRatioHeight { get; internal set; }

    /// <summary>The preferred ratio of <c>aspect-ratio</c> as width divided by height; 0 when there is none (<c>auto</c> alone, or a ratio with a zero term, which is degenerate and counts as none).</summary>
    public readonly double AspectRatio => AspectRatioWidth > 0 && AspectRatioHeight > 0 && !IsInternalTableBox ? AspectRatioWidth / AspectRatioHeight : 0;

    // CSS Sizing 4 §4.1: aspect-ratio does not apply to internal table boxes (rows, cells, groups, columns).
    private readonly bool IsInternalTableBox => Display.Inside is InnerDisplay.TableRowGroup or InnerDisplay.TableHeaderGroup or InnerDisplay.TableFooterGroup
        or InnerDisplay.TableRow or InnerDisplay.TableCell or InnerDisplay.TableColumnGroup or InnerDisplay.TableColumn;

    /// <summary><c>margin-top</c>.</summary>
    public Length MarginTop { get; internal set; }

    /// <summary><c>margin-right</c>.</summary>
    public Length MarginRight { get; internal set; }

    /// <summary><c>margin-bottom</c>.</summary>
    public Length MarginBottom { get; internal set; }

    /// <summary><c>margin-left</c>.</summary>
    public Length MarginLeft { get; internal set; }

    /// <summary><c>padding-top</c>.</summary>
    public Length PaddingTop { get; internal set; }

    /// <summary><c>padding-right</c>.</summary>
    public Length PaddingRight { get; internal set; }

    /// <summary><c>padding-bottom</c>.</summary>
    public Length PaddingBottom { get; internal set; }

    /// <summary><c>padding-left</c>.</summary>
    public Length PaddingLeft { get; internal set; }

    /// <summary><c>border-top-width</c> in px; 0 when the style is <c>none</c> or <c>hidden</c> (CSS Backgrounds 3 §4.1).</summary>
    public double BorderTopWidth { get; internal set; }

    /// <summary><c>border-right-width</c> in px.</summary>
    public double BorderRightWidth { get; internal set; }

    /// <summary>
    /// The four border widths as specified (top, right, bottom, left), whatever the border styles: the used widths above are 0 for a none or
    /// hidden style. Transitions of <c>border-width</c> run between these, so a width changes smoothly when the style changes with it
    /// (CSS Backgrounds and Borders 4 §4: the style does not change the computed width, only the used one).
    /// </summary>
    internal double SpecifiedBorderTopWidth, SpecifiedBorderRightWidth, SpecifiedBorderBottomWidth, SpecifiedBorderLeftWidth;

    /// <summary><c>border-bottom-width</c> in px.</summary>
    public double BorderBottomWidth { get; internal set; }

    /// <summary><c>border-left-width</c> in px.</summary>
    public double BorderLeftWidth { get; internal set; }

    /// <summary><c>border-top-style</c>.</summary>
    public BorderStyleKind BorderTopStyle { get; internal set; }

    /// <summary><c>border-right-style</c>.</summary>
    public BorderStyleKind BorderRightStyle { get; internal set; }

    /// <summary><c>border-bottom-style</c>.</summary>
    public BorderStyleKind BorderBottomStyle { get; internal set; }

    /// <summary><c>border-left-style</c>.</summary>
    public BorderStyleKind BorderLeftStyle { get; internal set; }

    /// <summary><c>border-top-color</c> (initially <c>currentcolor</c>).</summary>
    public ColorValue BorderTopColor { get; internal set; }

    /// <summary><c>border-right-color</c>.</summary>
    public ColorValue BorderRightColor { get; internal set; }

    /// <summary><c>border-bottom-color</c>.</summary>
    public ColorValue BorderBottomColor { get; internal set; }

    /// <summary><c>border-left-color</c>.</summary>
    public ColorValue BorderLeftColor { get; internal set; }

    /// <summary><c>border-top-left-radius</c>.</summary>
    public CornerRadius BorderTopLeftRadius { get; internal set; }

    /// <summary><c>border-top-right-radius</c>.</summary>
    public CornerRadius BorderTopRightRadius { get; internal set; }

    /// <summary><c>border-bottom-right-radius</c>.</summary>
    public CornerRadius BorderBottomRightRadius { get; internal set; }

    /// <summary><c>border-bottom-left-radius</c>.</summary>
    public CornerRadius BorderBottomLeftRadius { get; internal set; }

    /// <summary><c>overflow-x</c>, after the visible/clip adjustment of CSS Overflow 3 §3.1.</summary>
    public OverflowKind OverflowX { get; internal set; }

    /// <summary><c>overflow-y</c>.</summary>
    public OverflowKind OverflowY { get; internal set; }

    /// <summary>The length of <c>overflow-clip-margin</c> in px (CSS Overflow 4 §3.2); 0 initially.</summary>
    public double OverflowClipMarginPx { get; internal set; }

    /// <summary>True when a style rule gave <c>overflow</c> the value <c>visible</c> on an axis explicitly. A replaced element then lets its content paint outside its box instead of clipping it.</summary>
    public bool OverflowVisibleDeclared { get; internal set; }

    /// <summary>The reference box of <c>overflow-clip-margin</c>; padding-box when the property omits it.</summary>
    public ClipMarginBoxKind OverflowClipMarginBox { get; internal set; }

    /// <summary>True when <c>z-index</c> is <c>auto</c>.</summary>
    public bool ZIndexAuto { get; internal set; }

    /// <summary>The integer <c>z-index</c>; 0 when <see cref="ZIndexAuto"/>.</summary>
    public int ZIndex { get; internal set; }

    /// <summary><c>visibility</c>.</summary>
    public VisibilityKind Visibility { get; internal set; }

    /// <summary><c>font-family</c>.</summary>
    public FontFamilyList FontFamily { get; internal set; }

    /// <summary><c>font-size</c> in px.</summary>
    public double FontSize { get; internal set; }

    /// <summary>
    /// The absolute-size keyword the font size came from, 1 (<c>xx-small</c>) to 8 (<c>xxx-large</c>), or 0 when it did not come from
    /// one. It inherits, and decides whether an element that switches into or out of a bare <c>monospace</c> family list takes a
    /// different size (<see cref="StyleComputer.MonospaceScale"/>).
    /// </summary>
    internal byte FontSizeKeyword { get; set; }

    /// <summary>True while the size derives from a keyword (the initial <c>medium</c> included) through keywords, percentages and em only; such a size is raised to the 6 px minimum logical size. A size written in an absolute length ends it. It inherits.</summary>
    internal bool FontSizeRelative { get; set; }

    /// <summary><c>font-weight</c> as a number from 1 to 1000.</summary>
    public double FontWeight { get; internal set; }

    /// <summary><c>font-style</c>.</summary>
    public FontStyleKind FontStyle { get; internal set; }

    /// <summary>The slant angle in degrees when <see cref="FontStyle"/> is <see cref="FontStyleKind.Oblique"/> (14 when the keyword was written alone).</summary>
    public double ObliqueAngle { get; internal set; }

    /// <summary><c>font-stretch</c> as a percentage (<c>condensed</c> is 75, <c>normal</c> 100, <c>expanded</c> 125).</summary>
    public double FontStretch { get; internal set; }

    /// <summary><c>line-height</c>: <see cref="LengthKind.Normal"/>, a <see cref="LengthKind.Number"/> factor, or an absolute <see cref="LengthKind.Px"/> length (percentages are resolved against the font size).</summary>
    public Length LineHeight { get; internal set; }

    /// <summary>The keyword of <c>vertical-align</c>, or <see cref="VerticalAlignKind.Length"/>.</summary>
    public VerticalAlignKind VerticalAlign { get; internal set; }

    /// <summary>The length or percentage of <c>vertical-align</c> when it is not a keyword.</summary>
    public Length VerticalAlignOffset { get; internal set; }

    /// <summary><c>white-space-collapse</c>.</summary>
    public WhiteSpaceCollapseKind WhiteSpaceCollapse { get; internal set; }

    /// <summary><c>text-wrap-mode</c>.</summary>
    public TextWrapModeKind TextWrapMode { get; internal set; }

    /// <summary><c>text-align</c>.</summary>
    public TextAlignKind TextAlign { get; internal set; }

    // Set by text-align: -webkit-center, -webkit-left and -webkit-right and by the align attribute, which also align the block-level
    // children that have no auto margin (HTML section 15.3.2, the align attribute on div, center and table cells). Inherited with text-align.
    internal bool TextAlignBlocks { get; set; }

    /// <summary><c>text-indent</c> length or percentage.</summary>
    public Length TextIndent { get; internal set; }

    /// <summary>True when <c>text-indent</c> has <c>hanging</c>.</summary>
    public bool TextIndentHanging { get; internal set; }

    /// <summary>True when <c>text-indent</c> has <c>each-line</c>.</summary>
    public bool TextIndentEachLine { get; internal set; }

    /// <summary><c>letter-spacing</c>: <see cref="LengthKind.Normal"/> or an absolute length.</summary>
    public Length LetterSpacing { get; internal set; }

    /// <summary><c>word-spacing</c>: <see cref="LengthKind.Normal"/>, an absolute length or a percentage.</summary>
    public Length WordSpacing { get; internal set; }

    /// <summary><c>direction</c>.</summary>
    public DirectionKind Direction { get; internal set; }

    /// <summary>The frame the physical properties of this row are expressed in; <see cref="FlowFrame.HorizontalTb"/> for a style straight from the cascade.</summary>
    internal FlowFrame Frame { get; set; }

    /// <summary><c>writing-mode</c>; inherited.</summary>
    public WritingModeKind WritingMode { get; internal set; }

    /// <summary><c>text-orientation</c>; inherited.</summary>
    public TextOrientationKind TextOrientation { get; internal set; }

    /// <summary><c>text-combine-upright</c>; inherited.</summary>
    public TextCombineKind TextCombineUpright { get; internal set; }

    /// <summary><c>unicode-bidi</c>.</summary>
    public UnicodeBidiKind UnicodeBidi { get; internal set; }

    /// <summary><c>color</c>; never <c>currentcolor</c> (it inherits).</summary>
    public ColorValue Color { get; internal set; }

    /// <summary>
    /// True when the computed <c>display</c> was inline-level before positioning made it block-level. An absolutely positioned box
    /// like that has the static position it would have had on a line, so it follows <c>text-align</c> (CSS Position 3 §4).
    /// </summary>
    public bool DisplayWasInlineLevel { get; internal set; }

    /// <summary><c>pointer-events</c>; inherited.</summary>
    public PointerEventsKind PointerEvents { get; internal set; }

    /// <summary><c>cursor</c> (CSS UI 4 §5.1): the trailing keyword; inherited. <see cref="CursorKind.Auto"/> is resolved at a point by the page.</summary>
    public CursorKind Cursor { get; internal set; }

    /// <summary>The first <c>url()</c> of <c>cursor</c> as written (the host resolves and fetches it), or null when there is none; inherited.</summary>
    public string? CursorUrl { get; internal set; }

    /// <summary><c>scrollbar-width</c> (CSS Scrollbars 1 §3); not inherited.</summary>
    public ScrollbarWidthKind ScrollbarWidth { get; internal set; }

    /// <summary>True for <c>scrollbar-color: auto</c> (the default look of the color scheme); inherited.</summary>
    public bool ScrollbarColorAuto { get; internal set; }

    // What the ::-webkit-scrollbar rules make of this element's scrollbars; null for the ordinary ones. Not inherited.
    internal CustomScrollbar? CustomScrollbar { get; set; }

    /// <summary>The thumb color of <c>scrollbar-color</c> (CSS Scrollbars 1 §2) when <see cref="ScrollbarColorAuto"/> is false; inherited. The arrows take it too.</summary>
    public ColorValue ScrollbarThumbColor { get; internal set; }

    /// <summary>The track color of <c>scrollbar-color</c> when <see cref="ScrollbarColorAuto"/> is false; inherited.</summary>
    public ColorValue ScrollbarTrackColor { get; internal set; }

    /// <summary><c>scrollbar-gutter</c> (CSS Overflow 4 §3); not inherited.</summary>
    public ScrollbarGutterKind ScrollbarGutter { get; internal set; }

    /// <summary><c>content-visibility</c> (CSS Containment 2); not inherited. <c>hidden</c> keeps the contents laid out but sizes the box as empty and never shows them.</summary>
    public ContentVisibilityKind ContentVisibility { get; internal set; }

    /// <summary>True for an element, text or generated box inside the contents of a <c>content-visibility: hidden</c> element (Containment 2 §3.2): it is laid out so geometry can be read, but is never painted, hit or focused, so its visibility is forced to hidden.</summary>
    internal bool InSkippedSubtree { get; set; }

    /// <summary>True for the content box of a closed <c>details</c> element (HTML rendering section 15.5.4): its contents are not rendered at all, so they get no boxes, unlike <c>content-visibility: hidden</c> set by an author, which keeps them laid out.</summary>
    internal bool DetailsClosed { get; set; }

    /// <summary>The content-box width in px of the nearest ancestor query container that exposes its width, which <c>cqw</c> and <c>cqi</c> resolve against; -1 when none is known. Inherited through the container chain, not through the cascade.</summary>
    internal double ContainerW { get; set; }

    /// <summary>As <see cref="ContainerW"/> for the height (<c>cqh</c>, <c>cqb</c>); -1 when none is known.</summary>
    internal double ContainerH { get; set; }

    /// <summary>The content-box width of this element when it is a query container whose size the page measured; -1 otherwise. What its descendants see as <see cref="ContainerW"/>.</summary>
    internal double OwnContainerW { get; set; }

    /// <summary>As <see cref="OwnContainerW"/> for the height.</summary>
    internal double OwnContainerH { get; set; }

    /// <summary>True when a declaration names a unit that is measured from a font (CSS Values 4 section 6.1.1): only such a style can come out
    /// otherwise when faces come or go. Not inherited, since what is inherited is the computed length.</summary>
    internal bool ReadsFontMetrics { get; set; }

    /// <summary><c>touch-action</c>; not inherited. The gestures the element itself allows; the effective set of a touch is the intersection up the ancestors to the scroller.</summary>
    public TouchActionKinds TouchAction { get; internal set; }
    internal bool ScrollInitialTarget { get; set; }

    /// <summary><c>overflow-anchor</c> (CSS Scroll Anchoring 1 §3); not inherited.</summary>
    public OverflowAnchorKind OverflowAnchor { get; internal set; }

    /// <summary><c>scroll-behavior</c>; not inherited.</summary>
    public ScrollBehaviorKind ScrollBehavior { get; internal set; }

    /// <summary>The anchor-positioning properties of the style, or null when none is set (every property has its initial value).</summary>
    internal AnchorStyle? AnchorData { get; set; }

    /// <summary>The axis of <c>scroll-snap-type</c>; <see cref="ScrollSnapAxis.None"/> for <c>none</c>.</summary>
    public ScrollSnapAxis ScrollSnapType { get; internal set; }

    /// <summary>The strictness of <c>scroll-snap-type</c>; <see cref="ScrollSnapStrictness.Proximity"/> when not written.</summary>
    public ScrollSnapStrictness ScrollSnapStrictness { get; internal set; }

    /// <summary>The block-axis value of <c>scroll-snap-align</c>.</summary>
    public ScrollSnapAlignKind ScrollSnapAlignBlock { get; internal set; }

    /// <summary>The inline-axis value of <c>scroll-snap-align</c>; equal to the block value when one value was written.</summary>
    public ScrollSnapAlignKind ScrollSnapAlignInline { get; internal set; }

    internal OverscrollKind OverscrollX { get; set; }

    internal OverscrollKind OverscrollY { get; set; }

    /// <summary><c>scroll-snap-stop</c>.</summary>
    public ScrollSnapStopKind ScrollSnapStop { get; internal set; }

    /// <summary><c>scroll-margin-top</c> in px.</summary>
    public double ScrollMarginTop { get; internal set; }

    /// <summary><c>scroll-margin-right</c> in px.</summary>
    public double ScrollMarginRight { get; internal set; }

    /// <summary><c>scroll-margin-bottom</c> in px.</summary>
    public double ScrollMarginBottom { get; internal set; }

    /// <summary><c>scroll-margin-left</c> in px.</summary>
    public double ScrollMarginLeft { get; internal set; }

    /// <summary><c>scroll-padding-top</c>: <c>auto</c> or a length or percentage of the scrollport.</summary>
    public Length ScrollPaddingTop { get; internal set; }

    /// <summary><c>scroll-padding-right</c>.</summary>
    public Length ScrollPaddingRight { get; internal set; }

    /// <summary><c>scroll-padding-bottom</c>.</summary>
    public Length ScrollPaddingBottom { get; internal set; }

    /// <summary><c>scroll-padding-left</c>.</summary>
    public Length ScrollPaddingLeft { get; internal set; }

    /// <summary>True when the first <c>cursor</c> image gave a hotspot (<see cref="CursorHotspotX"/>, <see cref="CursorHotspotY"/>).</summary>
    public bool CursorHasHotspot { get; internal set; }

    /// <summary>The hotspot x of the first <c>cursor</c> image, in image pixels.</summary>
    public float CursorHotspotX { get; internal set; }

    /// <summary>The hotspot y of the first <c>cursor</c> image, in image pixels.</summary>
    public float CursorHotspotY { get; internal set; }

    /// <summary>
    /// True for a checkbox, radio button or slider drawn natively: as an inline-level box it sits on its border-box bottom edge, not on its
    /// bottom margin edge, so the margin below it hangs under the baseline. Set by the HTML front end; not a CSS property.
    /// </summary>
    internal bool BaselineAtBorderEdge { get; set; }

    /// <summary>
    /// For a text field, input button or drop-down: the distance from the top of the content box to the baseline of the text it shows,
    /// used as the box's baseline when it holds no line (an empty field still has one). NaN for every other box. Set by the HTML front end.
    /// </summary>
    internal double InnerBaseline { get; set; }

    /// <summary>
    /// The content width in px that a natively drawn control would have if its width were auto (NaN for every other box). It is the
    /// control's intrinsic width for sizing contributions even when the author gave a width, so that a percentage width contributes zero
    /// to a minimum and the widget size to a maximum, as for a replaced element. Set by the HTML front end.
    /// </summary>
    internal double ControlWidth { get; set; }

    /// <summary>
    /// True when <see cref="Width"/> is the widget width the front end filled in for an auto width, not an author's value. Grid and flex
    /// stretch such a width like an auto one: a control in a stretched grid area or a column flex container fills it (probe: a select and a
    /// checkbox in a grid column are as wide as the column).
    /// </summary>
    internal bool WidthIsIntrinsic { get; set; }

    /// <summary>True when <see cref="Height"/> is the control's widget height filled in for <c>auto</c>, so that stretching and both-inset positioning still apply.</summary>
    internal bool HeightIsIntrinsic { get; set; }

    /// <summary>True for <c>align=middle</c> on an image (HTML §15.4.3): the element's vertical middle sits on the parent's baseline. Set by the HTML front end.</summary>
    internal bool VerticalAlignBaselineMiddle { get; set; }

    /// <summary>CSS Images 4 <c>object-view-box</c>: the part of replaced content that stands for the whole of it.</summary>
    internal ViewBoxSpec ObjectViewBox { get; set; }

    /// <summary>CSS Sizing 4 §6 <c>contain-intrinsic-width</c> in px: the width size containment gives the box, NaN for <c>none</c>. After <c>auto</c>, this is the length used while no last remembered size applies.</summary>
    public double ContainIntrinsicWidth { get; internal set; }

    /// <summary>CSS Sizing 4 §6 <c>contain-intrinsic-height</c> in px, NaN for <c>none</c>.</summary>
    public double ContainIntrinsicHeight { get; internal set; }

    /// <summary>Which of the two were written with <c>auto</c>: bit 1 the width, bit 2 the height.</summary>
    internal byte ContainIntrinsicAuto { get; set; }

    // CSS Sizing 4 §6.1: content-visibility: auto makes both behave as written with auto.
    internal readonly int RemembersSize => ContentVisibility == ContentVisibilityKind.Auto ? 3 : ContainIntrinsicAuto;

    /// <summary>True when the extra height of a control was already moved into its top padding to center its text, so layout need not center it again.</summary>
    internal bool ContentCenteredByPadding { get; set; }

    /// <summary>
    /// For the rendered legend of a fieldset: the fieldset's top padding, which follows the legend as space that does not collapse with
    /// the margin of the box after it. 0 for every other box. Set by the HTML front end.
    /// </summary>
    internal double LegendGap { get; set; }

    /// <summary>Which form control the element is, for painting it natively; <see cref="Forms.ControlKind.None"/> for everything else. Set by the front end.</summary>
    internal Forms.ControlKind Control { get; set; }

    /// <summary>
    /// A control made with the tree builder whose border and background are unset: it is drawn with the native frame of its kind, as the
    /// user agent style sheet would give an HTML control (see <see cref="Forms.ControlKind"/>). Not a CSS property.
    /// </summary>
    internal bool NativeFrame { get; set; }

    /// <summary>
    /// What a broken <c>img</c> draws (HTML rendering §15.4.1): 0 nothing, 1 a box of its own size with a 1 px border and the icon, 2 the icon alone
    /// (an axis was left to the icon's own 16 px), 3 the icon at the start of the box that holds the alt text, 4 nothing, with a natural
    /// size of 0 by 0 (no source and no alt text), 5 nothing, in a box that is not replaced content (empty alt text). An image button with no image to show is 3 or 4 too. Set by the front end.
    /// </summary>
    internal byte BrokenImage { get; set; }

    /// <summary>The element's own <c>contenteditable</c> state is true or plaintext-only: empty, its box still keeps one line. Set by the front end.</summary>
    internal bool EditingHost { get; set; }

    /// <summary>
    /// An author declaration of one of the appearance-disabling properties (CSS UI 4 §6.1.1) won the cascade for this button, text field, text area,
    /// list box, meter or progress element, so it is drawn as a plain box and not with its native look, as if <c>appearance</c> were <c>none</c>.
    /// Set by the front end; not a CSS property, and <see cref="Appearance"/> keeps the declared keyword.
    /// </summary>
    internal bool AppearanceDisabled { get; set; }

    /// <summary>True when the element is drawn with its native widget look: <c>appearance</c> is not <c>none</c> and no author declaration disabled it.</summary>
    internal bool NativeWidget => Appearance != AppearanceKind.None && (!AppearanceDisabled || Control is Forms.ControlKind.SelectMenu or Forms.ControlKind.Checkbox or Forms.ControlKind.Radio);

    /// <summary>
    /// Whether a drop-down select is drawn as <c>menulist-button</c>: it asked for it, or an author declaration of an appearance-disabling
    /// property took it off the plain <c>auto</c> look (CSS UI 4 §6.1.1: a drop-down falls back to menulist-button, not to a plain box).
    /// </summary>
    internal bool MenulistFace => Appearance == AppearanceKind.MenulistButton || (AppearanceDisabled && Control == Forms.ControlKind.SelectMenu);

    /// <summary>The state flags of the control that its native look depends on. Set by the front end; not a CSS property.</summary>
    internal Forms.ControlStates ControlState { get; set; }

    /// <summary>
    /// For the thumb of a range (<see cref="Forms.ControlKind.RangeThumb"/> or a thumb the author styled): where along its track the thumb sits, 0 to 1 from
    /// the start edge (already mirrored for a right-to-left input). Layout shifts the thumb by this share of the room the track has left beside it.
    /// It lives apart from <see cref="ControlFraction"/> because it moves the box, where that one only changes what is painted.
    /// </summary>
    internal double ThumbFraction { get; set; }

    /// <summary>A textarea whose <c>resize</c> is <c>none</c> draws no resize handle (CSS UI 4 §6.1).</summary>
    internal bool ResizeNone { get; set; }

    /// <summary>
    /// In quirks mode, which of a box's block margins are the default ones the margin collapsing quirk may drop (HTML rendering section).
    /// Set by the front end.
    /// </summary>
    internal QuirkyMargin QuirkyMargins { get; set; }

    /// <summary>For a range, progress or meter: how far along the track the value is, 0 to 1 (NaN for a progress bar without a value). Set by the front end.</summary>
    internal double ControlFraction { get; set; }

    /// <summary>
    /// The horizontal padding in px that the front end added inside a drop-down select for its arrow and text inset. It is part of the
    /// widget, not of the author's box, so a percentage width does not count it toward a minimum size. 0 for every other box.
    /// </summary>
    internal double ControlInnerPadding { get; set; }

    /// <summary>
    /// 0 for an element outside the top layer. For an element in the top layer (a modal <c>dialog</c>, a showing popover; HTML §6.12.1 and
    /// CSS Position 4 §top layer) its place among them, 1 for the one added first: higher numbers paint and hit-test above lower ones, and all
    /// above the page. Set by the front end from the host-fed form state; never from a style declaration.
    /// </summary>
    internal int TopLayerOrder { get; set; }

    /// <summary>
    /// Whether the element or an ancestor has the <c>inert</c> attribute (HTML §6.6.3). Set by the front end; never from a style declaration.
    /// </summary>
    internal bool InertAttribute { get; set; }

    /// <summary>
    /// Whether the element is inert: it or an ancestor has the <c>inert</c> attribute, or a modal dialog blocks it. An inert element is not
    /// hit, cannot be focused and its text cannot be selected. Set by the front end; never from a style declaration.
    /// </summary>
    internal bool Inert { get; set; }

    /// <summary><c>appearance</c> (CSS UI 4 §6.1): <see cref="AppearanceKind.None"/> draws a form control as an ordinary box; every other keyword is the native look. Not inherited.</summary>
    public AppearanceKind Appearance { get; internal set; }

    /// <summary>The host scope number of the element when <see cref="HasHostScope"/> is true: the value of the <c>--host-scope</c> custom property. Not inherited.</summary>
    public int HostScope { get; internal set; }

    /// <summary>True when the element declares a <c>--host-scope</c> integer, which makes it paint inside a host scope item (display list 1.3).</summary>
    public bool HasHostScope { get; internal set; }

    /// <summary><c>accent-color</c> (CSS UI 4 §6.2) when <see cref="AccentColorAuto"/> is false; inherited.</summary>
    public ColorValue AccentColor { get; internal set; }

    /// <summary><c>caret-color</c> (CSS UI 4 §5.2) when <see cref="CaretColorAuto"/> is false; inherited.</summary>
    public ColorValue CaretColor { get; internal set; }

    /// <summary>True for <c>caret-color: auto</c>, which draws the caret in the text color. Inherited.</summary>
    public bool CaretColorAuto { get; internal set; }

    /// <summary>True for <c>accent-color: auto</c>, the user agent's accent. Inherited.</summary>
    public bool AccentColorAuto { get; internal set; }

    /// <summary>The computed <c>text-overflow</c> (CSS Overflow 3 §3). Not inherited. It changes only how overflowing inline content is drawn, never a size.</summary>
    public TextOverflowKind TextOverflow { get; internal set; }

    /// <summary>The string of <c>text-overflow</c> when <see cref="TextOverflow"/> is <see cref="TextOverflowKind.Custom"/>; otherwise null.</summary>
    public string? TextOverflowString { get; internal set; }

    /// <summary>The computed <c>color-scheme</c> (CSS Color Adjust 1 §2.1); <see cref="ColorSchemes.Normal"/> when it is <c>normal</c>. Inherited.</summary>
    public ColorSchemes ColorScheme { get; internal set; }

    /// <summary>
    /// True when the element's used color scheme is dark (CSS Color Adjust 1 §2.2): the list names <c>dark</c> and either not <c>light</c> or
    /// the host prefers a dark scheme (<see cref="StyleTable.PrefersDarkScheme"/>). Controls, system colors and <c>light-dark()</c> follow it. Inherited.
    /// </summary>
    public bool DarkScheme { get; internal set; }

    /// <summary><c>opacity</c>, clamped to 0 to 1.</summary>
    public double Opacity { get; internal set; }

    /// <summary><c>background-color</c>.</summary>
    public ColorValue BackgroundColor { get; internal set; }

    /// <summary>How <c>content</c> generates boxes.</summary>
    public ContentKind Content { get; internal set; }

    /// <summary>The concatenated strings of <c>content</c> when <see cref="Content"/> is <see cref="ContentKind.Text"/>; the value as written when it is <see cref="ContentKind.Other"/>; otherwise empty.</summary>
    public string ContentText { get; internal set; }

    /// <summary>The alternative text after the <c>/</c> of <c>content: "x" / "alt"</c> as written (CSS Generated Content 3 section 2), read back by <c>getComputedStyle()</c>; empty when there is none. Only kept for <see cref="ContentKind.Text"/>.</summary>
    public string ContentAlt { get; internal set; }

    /// <summary>The image of <c>content</c> when it is a single <c>&lt;image&gt;</c> (<c>url()</c>, <c>image-set()</c>, a gradient), which replaces the element or fills an anonymous replaced box inside a pseudo-element (CSS Generated Content 3 section 2); <see cref="ImageSpec.None"/> otherwise.</summary>
    public ImageSpec ContentImage { get; internal set; }

    /// <summary><c>list-style-type</c>: a counter-style name, <c>none</c>, or the text of a string value when <see cref="ListStyleTypeIsString"/>.</summary>
    public string ListStyleType { get; internal set; }

    /// <summary>True when <see cref="ListStyleType"/> holds the text of a string value rather than a keyword.</summary>
    public bool ListStyleTypeIsString { get; internal set; }

    /// <summary><c>list-style-position</c>.</summary>
    public ListStylePositionKind ListStylePosition { get; internal set; }

    /// <summary><c>quotes</c> (CSS Generated Content 3 section 3): <c>auto</c>, <c>none</c>, or the string pairs joined by U+0001 (open, close, open, close, ...). Inherited.</summary>
    public string Quotes { get; internal set; }

    /// <summary>Bit 0: <c>font-synthesis-weight: none</c>; bit 1: <c>font-synthesis-style: none</c> (CSS Fonts 4 section 2.5). Both faking modes are on in the initial value. Inherited.</summary>
    public byte FontSynthesisOff { get; internal set; }

    /// <summary>True for <c>font-kerning: none</c> (CSS Fonts 4 section 6.2); <c>auto</c> and <c>normal</c> both apply the font's pair kerning. Inherited.</summary>
    public bool FontKerningNone { get; internal set; }

    /// <summary><c>text-transform</c>; inherited.</summary>
    public TextTransformKind TextTransform { get; internal set; }

    /// <summary><c>word-break</c>.</summary>
    public WordBreakKind WordBreak { get; internal set; }

    /// <summary><c>overflow-wrap</c> (and its alias <c>word-wrap</c>).</summary>
    public OverflowWrapKind OverflowWrap { get; internal set; }

    /// <summary><c>line-break</c>.</summary>
    public LineBreakKind LineBreak { get; internal set; }

    /// <summary><c>hyphens</c>.</summary>
    public HyphensKind Hyphens { get; internal set; }

    /// <summary><c>tab-size</c>: a <see cref="LengthKind.Number"/> of space widths or an absolute <see cref="LengthKind.Px"/> length.</summary>
    public Length TabSize { get; internal set; }

    /// <summary><c>text-align-last</c>.</summary>
    public TextAlignLastKind TextAlignLast { get; internal set; }

    /// <summary><c>text-justify</c>.</summary>
    public TextJustifyKind TextJustify { get; internal set; }
    /// <summary><c>grid-template-columns</c>.</summary>
    public GridTrackList GridTemplateColumns { get; internal set; }

    /// <summary><c>grid-template-rows</c>.</summary>
    public GridTrackList GridTemplateRows { get; internal set; }

    /// <summary><c>grid-template-areas</c>.</summary>
    public GridAreas GridTemplateAreas { get; internal set; }

    /// <summary><c>grid-auto-columns</c>: the pattern of implicit column sizes; never empty.</summary>
    public GridTrackSize[] GridAutoColumns { get; internal set; }

    /// <summary><c>grid-auto-rows</c>: the pattern of implicit row sizes; never empty.</summary>
    public GridTrackSize[] GridAutoRows { get; internal set; }

    /// <summary>The <c>column-rule-width</c>, <c>-style</c> and <c>-color</c> lists (CSS Gaps 1 §4).</summary>
    internal GapRuleSet ColumnRules { get; set; }

    /// <summary>The <c>row-rule-width</c>, <c>-style</c> and <c>-color</c> lists.</summary>
    internal GapRuleSet RowRules { get; set; }

    internal RuleBreakKind ColumnRuleBreak { get; set; }

    internal RuleBreakKind RowRuleBreak { get; set; }

    internal RuleVisibilityKind ColumnRuleVisibility { get; set; }

    internal RuleVisibilityKind RowRuleVisibility { get; set; }

    internal RuleInsets ColumnRuleInsets { get; set; }

    internal RuleInsets RowRuleInsets { get; set; }

    /// <summary><c>rule-overlap: column-over-row</c>; false for the initial <c>row-over-column</c>.</summary>
    internal bool RuleColumnOverRow { get; set; }

    /// <summary><c>flow-tolerance</c> / <c>fit-tolerance</c>: <c>normal</c>, a length, or a percentage of the grid-axis content size.</summary>
    internal Length FlowTolerance { get; set; }

    /// <summary><c>flow-tolerance: infinite</c>.</summary>
    internal bool FlowToleranceInfinite { get; set; }

    /// <summary>The orientation of a grid lanes container (<c>grid-lanes-direction</c>).</summary>
    internal LanesAxis GridLanesAxis { get; set; }

    /// <summary><c>fill-reverse</c>: items stack from the end of the stacking axis.</summary>
    internal bool GridLanesFillReverse { get; set; }

    /// <summary><c>track-reverse</c>: tracks are visited from the end of the grid axis.</summary>
    internal bool GridLanesTrackReverse { get; set; }

    /// <summary><c>grid-lanes-pack: dense</c>.</summary>
    internal bool GridLanesDense { get; set; }

    /// <summary>The <c>row</c> or <c>column</c> part of <c>grid-auto-flow</c>.</summary>
    public GridAutoFlowKind GridAutoFlow { get; internal set; }

    /// <summary>True when <c>grid-auto-flow</c> has <c>dense</c>.</summary>
    public bool GridAutoFlowDense { get; internal set; }

    /// <summary><c>grid-row-start</c>.</summary>
    public GridLine GridRowStart { get; internal set; }

    /// <summary><c>grid-row-end</c>.</summary>
    public GridLine GridRowEnd { get; internal set; }

    /// <summary><c>grid-column-start</c>.</summary>
    public GridLine GridColumnStart { get; internal set; }

    /// <summary><c>grid-column-end</c>.</summary>
    public GridLine GridColumnEnd { get; internal set; }

    /// <summary><c>justify-items</c> (<c>legacy</c> computes to <c>normal</c>).</summary>
    public AlignKind JustifyItems { get; internal set; }

    /// <summary>The <c>safe</c> or <c>unsafe</c> keyword of <c>justify-items</c>.</summary>
    public AlignOverflowKind JustifyItemsOverflow { get; internal set; }

    /// <summary><c>justify-self</c>.</summary>
    public AlignKind JustifySelf { get; internal set; }

    /// <summary>The <c>safe</c> or <c>unsafe</c> keyword of <c>justify-self</c>.</summary>
    public AlignOverflowKind JustifySelfOverflow { get; internal set; }

    /// <summary>The left and right border widths added.</summary>
    public readonly double BorderHorizontal => BorderLeftWidth + BorderRightWidth;

    /// <summary>The top and bottom border widths added.</summary>
    public readonly double BorderVertical => BorderTopWidth + BorderBottomWidth;

    /// <summary>True when overflow-clip-margin moves the clip edge on the horizontal axis: it clips by <c>clip</c> or <c>hidden</c>, or by paint containment (CSS Overflow 4 §3.2, Containment 2 §3.3).</summary>
    public readonly bool ClipMarginAppliesX => OverflowX is OverflowKind.Clip or OverflowKind.Hidden || (HasPaintContainment && OverflowX == OverflowKind.Visible);

    /// <summary>
    /// The overflow clip edge origin and offset for one axis. A scroll container (<c>hidden</c> here) keeps its clip edge at or inside the padding edge:
    /// <c>border-box</c> is ignored together with its offset, and a positive offset is dropped (CSS Overflow 4 §3.2).
    /// </summary>
    public readonly void ClipMarginFor(OverflowKind axis, out ClipMarginBoxKind box, out double px)
    {
        box = OverflowClipMarginBox;
        px = OverflowClipMarginPx;
        if (axis == OverflowKind.Hidden)
        {
            if (box == ClipMarginBoxKind.BorderBox)
            {
                box = ClipMarginBoxKind.PaddingBox;
                px = 0;
            }
            else if (px > 0)
            {
                px = 0;
            }
        }
    }

    /// <summary>The vertical counterpart of <see cref="ClipMarginAppliesX"/>.</summary>
    public readonly bool ClipMarginAppliesY => OverflowY is OverflowKind.Clip or OverflowKind.Hidden || (HasPaintContainment && OverflowY == OverflowKind.Visible);

    /// <summary>True when the style establishes a scroll container on either axis (CSS Overflow 3 §3).</summary>
    public readonly bool IsScrollContainer => OverflowX is not (OverflowKind.Visible or OverflowKind.Clip) || OverflowY is not (OverflowKind.Visible or OverflowKind.Clip);

    /// <summary>True when the box is out of flow: floated, absolutely or fixed positioned (CSS2 §9.3.1 and §9.5).</summary>
    public readonly bool IsOutOfFlow => Floating != FloatKind.None || Position is PositionKind.Absolute or PositionKind.Fixed;

    /// <summary><c>flex-direction</c>.</summary>
    public FlexDirectionKind FlexDirection { get; internal set; }

    /// <summary><c>flex-wrap</c>.</summary>
    public FlexWrapKind FlexWrap { get; internal set; }

    /// <summary><c>flex-grow</c>: a non-negative number, 0 initially.</summary>
    public double FlexGrow { get; internal set; }

    /// <summary><c>flex-shrink</c>: a non-negative number, 1 initially.</summary>
    public double FlexShrink { get; internal set; }

    /// <summary><c>flex-basis</c> when it is not <c>content</c>: <c>auto</c>, a length or percentage, or a sizing keyword.</summary>
    public Length FlexBasis { get; internal set; }

    /// <summary>True when <c>flex-basis</c> is <c>content</c> (CSS Flexible Box 1 §7.1.1).</summary>
    public bool FlexBasisContent { get; internal set; }

    /// <summary><c>order</c> (CSS Flexible Box 1 §5.4), 0 initially.</summary>
    public int Order { get; internal set; }

    /// <summary><c>justify-content</c>.</summary>
    public AlignKind JustifyContent { get; internal set; }

    /// <summary>The <c>safe</c> or <c>unsafe</c> keyword of <c>justify-content</c>.</summary>
    public AlignOverflowKind JustifyContentOverflow { get; internal set; }

    /// <summary><c>align-content</c>.</summary>
    public AlignKind AlignContent { get; internal set; }

    /// <summary>The <c>safe</c> or <c>unsafe</c> keyword of <c>align-content</c>.</summary>
    public AlignOverflowKind AlignContentOverflow { get; internal set; }

    /// <summary><c>align-items</c>.</summary>
    public AlignKind AlignItems { get; internal set; }

    /// <summary>The <c>safe</c> or <c>unsafe</c> keyword of <c>align-items</c>.</summary>
    public AlignOverflowKind AlignItemsOverflow { get; internal set; }

    /// <summary><c>align-self</c>.</summary>
    public AlignKind AlignSelf { get; internal set; }

    /// <summary>The <c>safe</c> or <c>unsafe</c> keyword of <c>align-self</c>.</summary>
    public AlignOverflowKind AlignSelfOverflow { get; internal set; }

    /// <summary><c>row-gap</c>: <c>normal</c> (0 in flex containers), a length or a percentage.</summary>
    public Length RowGap { get; internal set; }

    /// <summary><c>column-gap</c>.</summary>
    public Length ColumnGap { get; internal set; }

    /// <summary>The layered <c>background-*</c> longhands other than the color.</summary>
    public BackgroundSpec Background { get; internal set; }

    /// <summary>The <c>border-image-*</c> longhands.</summary>
    public BorderImageSpec BorderImage { get; internal set; }

    /// <summary><c>box-shadow</c>.</summary>
    public ShadowList BoxShadow { get; internal set; }

    /// <summary><c>text-shadow</c> (inherited).</summary>
    public ShadowList TextShadow { get; internal set; }

    /// <summary><c>outline-width</c> in px; 0 when the style is <c>none</c> (CSS UI 4 §4.1).</summary>
    public double OutlineWidth { get; internal set; }

    /// <summary><c>outline-style</c> other than <c>auto</c>; see <see cref="OutlineAuto"/>.</summary>
    public BorderStyleKind OutlineStyle { get; internal set; }

    /// <summary>True for <c>outline-style: auto</c> (a focus-ring look).</summary>
    public bool OutlineAuto { get; internal set; }

    /// <summary><c>outline-color</c>; <c>invert</c> computes to <c>currentcolor</c>.</summary>
    public ColorValue OutlineColor { get; internal set; }

    /// <summary><c>outline-offset</c> in px.</summary>
    public double OutlineOffset { get; internal set; }

    /// <summary>Whether an outline is drawn: <c>auto</c> ignores the width (CSS UI 4 section 4.1), the other styles need a visible one.</summary>
    internal bool HasOutline => OutlineAuto || (OutlineWidth > 0 && OutlineStyle != BorderStyleKind.None);

    /// <summary><c>outline-offset: inset</c> (CSS UI 4 section 4.3): the outline sits inside the border edge, as far in as its own width (an <c>auto</c> outline lies wholly inside).</summary>
    public bool OutlineOffsetInset { get; internal set; }

    /// <summary><c>text-decoration-line</c>. Not inherited, but it decorates descendant text (Text Decoration 4 §2.1).</summary>
    public TextDecorationLines TextDecorationLine { get; internal set; }

    /// <summary><c>text-decoration-style</c>.</summary>
    public TextDecorationStyleKind TextDecorationStyle { get; internal set; }

    /// <summary><c>text-decoration-color</c>.</summary>
    public ColorValue TextDecorationColor { get; internal set; }

    /// <summary><c>text-decoration-thickness</c>: <see cref="Length.Auto"/>, <see cref="Length.Normal"/> for <c>from-font</c>, or a length or percentage of 1em.</summary>
    public Length TextDecorationThickness { get; internal set; }

    /// <summary><c>text-underline-offset</c>: <see cref="Length.Auto"/> or a length or percentage of 1em.</summary>
    public Length TextUnderlineOffset { get; internal set; }

    /// <summary>The CSS Text 4, Text Decoration 4 and Inline 3 values that are not one of the fields above.</summary>
    internal TextExt Ext;

    /// <summary><c>text-underline-position</c>.</summary>
    public TextUnderlinePositionKind TextUnderlinePosition { get; internal set; }

    /// <summary><c>object-fit</c>.</summary>
    public ObjectFitKind ObjectFit { get; internal set; }

    /// <summary><c>object-position</c>.</summary>
    public PositionSpec ObjectPosition { get; internal set; }

    /// <summary><c>image-rendering</c> (inherited).</summary>
    public ImageRenderingKind ImageRendering { get; internal set; }

    /// <summary><c>list-style-image</c> (inherited).</summary>
    public ImageSpec ListStyleImage { get; internal set; }

    /// <summary><c>transform</c>.</summary>
    internal TransformSpec Transform { get; set; }

    /// <summary>The individual <c>translate</c> property.</summary>
    internal TransformSpec Translate { get; set; }

    /// <summary>The individual <c>rotate</c> property.</summary>
    internal TransformSpec Rotate { get; set; }

    /// <summary>The individual <c>scale</c> property.</summary>
    internal TransformSpec Scale { get; set; }

    /// <summary><c>transform-origin</c> x and y; percentages are of the reference box.</summary>
    internal PositionSpec TransformOrigin { get; set; }

    /// <summary>The z offset of <c>transform-origin</c> in px.</summary>
    internal double TransformOriginZ { get; set; }

    /// <summary><c>transform-box</c>.</summary>
    internal TransformBoxKind TransformBox { get; set; }

    /// <summary><c>offset-path</c> (CSS Motion Path 1 §2.1).</summary>
    internal OffsetPathSpec OffsetPath { get; set; }

    /// <summary><c>offset-distance</c>: a length or a percentage of the path length (§2.2).</summary>
    internal Length OffsetDistance { get; set; }

    /// <summary><c>offset-rotate</c> (§2.5).</summary>
    internal OffsetRotateSpec OffsetRotate { get; set; }

    /// <summary><c>offset-position</c> (§2.3).</summary>
    internal OffsetPositionSpec OffsetPosition { get; set; }

    /// <summary><c>offset-anchor</c> (§2.4).</summary>
    internal OffsetAnchorSpec OffsetAnchor { get; set; }

    /// <summary><c>perspective</c> in px; 0 for <c>none</c>.</summary>
    internal double Perspective { get; set; }

    /// <summary><c>perspective-origin</c>.</summary>
    internal PositionSpec PerspectiveOrigin { get; set; }

    /// <summary><c>transform-style</c>.</summary>
    internal TransformStyleKind TransformStyle { get; set; }

    /// <summary>True for <c>backface-visibility: hidden</c>.</summary>
    internal bool BackfaceHidden { get; set; }

    /// <summary><c>filter</c>.</summary>
    internal FilterSpec Filter { get; set; }

    /// <summary><c>backdrop-filter</c>.</summary>
    internal FilterSpec BackdropFilter { get; set; }

    /// <summary><c>clip-path</c>.</summary>
    internal ClipPathSpec ClipPath { get; set; }

    /// <summary><c>clip</c>: null for <c>auto</c>.</summary>
    internal ClipRectSpec? ClipRect { get; set; }

    /// <summary>The <c>mask-*</c> layer longhands.</summary>
    internal MaskSpec Mask { get; set; }

    /// <summary><c>mix-blend-mode</c>.</summary>
    internal BlendMode MixBlendMode { get; set; }

    /// <summary>True for <c>isolation: isolate</c>.</summary>
    internal bool Isolate { get; set; }

    /// <summary>The computed <c>will-change</c> list as written (lower case), or null for <c>auto</c>.</summary>
    internal string? WillChange { get; set; }

    /// <summary>True when <c>will-change</c> names opacity, a filter, a mask, a clip path, blending or isolation: the element then paints as an isolated group and is a backdrop root (CSS Will Change 1 §3, Filter Effects 2 §2).</summary>
    internal bool WillChangeEffects { get; set; }

    /// <summary>True when <c>will-change</c> names a transform, perspective, filter or backdrop filter: a containing block for fixed and absolute descendants.</summary>
    internal bool WillChangeContainingBlock { get; set; }

    /// <summary>True when <c>will-change</c> names a filter, a backdrop filter or containment: the part of <see cref="WillChangeContainingBlock"/> that also holds for a non-atomic inline box, to which transforms do not apply (CSS Will Change 1 §3).</summary>
    internal bool WillChangeFilterContainingBlock { get; set; }

    /// <summary>True when <c>will-change</c> names a property whose value makes an isolated group (opacity, filters, masks, clip-path, blending); a name that only makes a stacking context (transforms) does not need one.</summary>
    internal bool WillChangeGroup { get; set; }

    /// <summary>True when <c>will-change</c> names <c>z-index</c>: a positioned box, flex item or grid item then makes a stacking context as if z-index were not auto (CSS Will Change 1 §3).</summary>
    internal bool WillChangeZIndex { get; set; }

    /// <summary>True when <c>will-change</c> names <c>position</c>: the element is then a containing block for absolutely positioned boxes (as <c>position: relative</c> would make it), and a stacking context (as fixed or sticky would).</summary>
    internal bool WillChangePosition { get; set; }

    /// <summary><c>background-blend-mode</c> list; layer <i>i</i> takes entry <c>i mod Length</c>.</summary>
    internal BlendMode[] BackgroundBlendModes { get; set; }

    /// <summary>True for <c>image-orientation: none</c>: images are drawn with the pixel layout stored in the file, ignoring EXIF orientation. Inherited.</summary>
    internal bool ImageOrientationNone { get; set; }

    /// <summary><c>font-variation-settings</c> (CSS Fonts 4 §7.1): null for <c>normal</c>. Inherited.</summary>
    public Text.FontVariationSettings? FontVariationSettings { get; internal set; }

    /// <summary>True for <c>font-optical-sizing: none</c> (CSS Fonts 4 §7.2); false for <c>auto</c>, the initial value. Inherited.</summary>
    public bool FontOpticalSizingNone { get; internal set; }

    /// <summary><c>break-before</c>.</summary>
    public BreakKind BreakBefore { get; internal set; }

    /// <summary><c>break-after</c>.</summary>
    public BreakKind BreakAfter { get; internal set; }

    /// <summary><c>contain</c> (not inherited, initially none).</summary>
    public ContainParts Contain { get; internal set; }

    /// <summary><c>break-inside</c>.</summary>
    public BreakInsideKind BreakInside { get; internal set; }

    /// <summary><c>orphans</c>: the fewest lines left before a break (inherited, at least 1, initially 2).</summary>
    public int Orphans { get; internal set; }

    /// <summary><c>widows</c>: the fewest lines carried over a break (inherited, at least 1, initially 2).</summary>
    public int Widows { get; internal set; }

    /// <summary>The page name <c>page</c> gives the box (Paged Media 3 §7.3), or null for <c>auto</c> all the way up. Inherited, because <c>auto</c> means the parent's name.</summary>
    public string? PageName { get; internal set; }

    /// <summary><c>box-decoration-break</c>.</summary>
    public BoxDecorationBreakKind BoxDecorationBreak { get; internal set; }

    /// <summary><c>column-count</c>: 0 stands for <c>auto</c>.</summary>
    public int ColumnCount { get; internal set; }

    /// <summary><c>column-width</c>: <c>auto</c> or a length in px.</summary>
    public Length ColumnWidth { get; internal set; }

    /// <summary><c>column-height</c> (Multicol 2 §4.2): <c>auto</c> or a length in px.</summary>
    public Length ColumnHeight { get; internal set; }

    /// <summary><c>column-wrap</c> (Multicol 2 §4.4).</summary>
    public ColumnWrapKind ColumnWrap { get; internal set; }

    /// <summary><c>column-fill</c>.</summary>
    public ColumnFillKind ColumnFill { get; internal set; }

    /// <summary><c>column-span</c>.</summary>
    public ColumnSpanKind ColumnSpan { get; internal set; }

    /// <summary><c>border-collapse</c> (inherited).</summary>
    public BorderCollapseKind BorderCollapse { get; internal set; }

    /// <summary>The horizontal component of <c>border-spacing</c> in px (inherited; initial 0).</summary>
    public double BorderSpacingH { get; internal set; }

    /// <summary>The vertical component of <c>border-spacing</c> in px (inherited; initial 0).</summary>
    public double BorderSpacingV { get; internal set; }

    /// <summary><c>empty-cells</c> (inherited).</summary>
    public EmptyCellsKind EmptyCells { get; internal set; }

    /// <summary><c>caption-side</c> (inherited).</summary>
    public CaptionSideKind CaptionSide { get; internal set; }

    /// <summary><c>table-layout</c>.</summary>
    public TableLayoutKind TableLayout { get; internal set; }

    /// <summary><c>column-rule-width</c> in px; 0 when the rule style is <c>none</c> or <c>hidden</c>.</summary>
    public readonly double ColumnRuleWidth => ColumnRules.WidthOf(0, 1);

    /// <summary><c>column-rule-style</c>.</summary>
    public readonly BorderStyleKind ColumnRuleStyle => ColumnRules.Styles.First;

    /// <summary><c>column-rule-color</c>; <c>currentcolor</c> by default.</summary>
    public readonly ColorValue ColumnRuleColor => ColumnRules.Colors.First;

    /// <summary><c>transition-property</c>, one entry per transition (CSS Transitions 1 §2.1). Initially <c>all</c>.</summary>
    internal TransitionTarget[] TransitionProperty { get; set; }

    /// <summary><c>transition-duration</c> in seconds, repeated to the length of <see cref="TransitionProperty"/> when used.</summary>
    internal double[] TransitionDuration { get; set; }

    /// <summary><c>transition-timing-function</c>.</summary>
    internal EasingFunction[] TransitionTimingFunction { get; set; }

    /// <summary><c>transition-delay</c> in seconds.</summary>
    internal double[] TransitionDelay { get; set; }

    /// <summary><c>transition-behavior</c>: true for <c>allow-discrete</c>.</summary>
    internal bool[] TransitionBehavior { get; set; }

    /// <summary><c>animation-name</c>, one entry per animation; null for <c>none</c>.</summary>
    internal string?[] AnimationName { get; set; }

    /// <summary><c>animation-duration</c> in seconds; NaN for <c>auto</c>, which behaves as 0s on the document timeline.</summary>
    internal double[] AnimationDuration { get; set; }

    /// <summary><c>animation-timing-function</c>.</summary>
    internal EasingFunction[] AnimationTimingFunction { get; set; }

    /// <summary><c>animation-delay</c> in seconds.</summary>
    internal double[] AnimationDelay { get; set; }

    /// <summary><c>animation-iteration-count</c>; infinity for <c>infinite</c>.</summary>
    internal double[] AnimationIterationCount { get; set; }

    /// <summary><c>animation-direction</c>.</summary>
    internal AnimationDirectionKind[] AnimationDirection { get; set; }

    /// <summary><c>animation-fill-mode</c>.</summary>
    internal AnimationFillKind[] AnimationFillMode { get; set; }

    /// <summary><c>animation-play-state</c>: true for <c>running</c>.</summary>
    internal bool[] AnimationPlayState { get; set; }

    /// <summary>
    /// True while an animation or transition drives <c>transform</c>, <c>translate</c>, <c>rotate</c> or <c>scale</c> on this element. The
    /// element then has a transform context even when the current matrix is the identity, so the painter emits a transform scope the host can
    /// patch in place (CSS Transforms 1 §2: an element with an animated transform is a stacking context for the animation's duration).
    /// </summary>
    internal bool AnimatesTransform { get; set; }

    /// <summary>True while an animation or transition drives <c>opacity</c>; the element is a stacking context with a group the host can patch.</summary>
    internal bool AnimatesOpacity { get; set; }

    private static ComputedValues CreateInitial()
    {
        var v = default(ComputedValues);
        v.Display = DisplayType.Inline;
        v.Top = v.Right = v.Bottom = v.Left = Length.Auto;
        v.Width = v.Height = v.MinWidth = v.MinHeight = Length.Auto;
        v.MaxWidth = v.MaxHeight = Length.None;
        v.MarginTop = v.MarginRight = v.MarginBottom = v.MarginLeft = Length.Zero;
        v.PaddingTop = v.PaddingRight = v.PaddingBottom = v.PaddingLeft = Length.Zero;
        v.BorderTopColor = v.BorderRightColor = v.BorderBottomColor = v.BorderLeftColor = ColorValue.CurrentColor;
        var zero = new CornerRadius(Length.Zero, Length.Zero);
        v.BorderTopLeftRadius = v.BorderTopRightRadius = v.BorderBottomRightRadius = v.BorderBottomLeftRadius = zero;
        v.ZIndexAuto = true;
        v.FontFamily = FontFamilyList.Default;
        v.FontSize = 16;
        v.FontSizeKeyword = StyleComputer.MediumKeyword;
        v.FontSizeRelative = true;
        v.FontWeight = 400;
        v.ObliqueAngle = 14;
        v.FontStretch = 100;
        v.LineHeight = Length.Normal;
        v.VerticalAlignOffset = Length.Zero;
        v.TextIndent = Length.Zero;
        v.LetterSpacing = Length.Normal;
        v.WordSpacing = Length.Normal;
        v.Color = ColorValue.Black;
        v.Opacity = 1;
        v.BackgroundColor = ColorValue.Transparent;
        v.ContentText = string.Empty;
        v.ContentAlt = string.Empty;
        v.ContentImage = ImageSpec.None;
        v.ListStyleType = "disc";
        v.Quotes = "auto";
        v.TabSize = new Length(LengthKind.Number, 8);
        InitFlex(ref v);
        InitFragmentation(ref v);
        InitGaps(ref v);
        InitGrid(ref v);
        InitPaint(ref v);
        InitInteraction(ref v);
        InitMotion(ref v);
        return v;
    }
}
