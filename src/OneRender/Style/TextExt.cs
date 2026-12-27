namespace OneRender.Style;

/// <summary>
/// Computed values of the CSS Text 4, Text Decoration 4 and Inline 3 properties that sit beside the long-standing text ones. They live in
/// one field so the cascade, equality and serialization hooks stay small.
/// </summary>
internal struct TextExt
{
    /// <summary><c>text-decoration-inset</c>, start side: a length, a percentage, or <see cref="Length.Auto"/>.</summary>
    public Length InsetStart;

    /// <summary><c>text-decoration-inset</c>, end side.</summary>
    public Length InsetEnd;

    /// <summary><c>word-space-transform</c>: 0 none, 1 space, 2 ideographic-space; <see cref="WordSpaceAutoPhrase"/> is added for auto-phrase.</summary>
    public byte WordSpaceTransform;

    /// <summary>The auto-phrase flag of <see cref="WordSpaceTransform"/>.</summary>
    public const byte WordSpaceAutoPhrase = 4;

    /// <summary><c>text-transform</c> keywords beyond the case ones: 1 full-width, 2 full-size-kana.</summary>
    public byte TransformFlags;

    /// <summary><c>reading-flow</c> (CSS Display 4 section 5): a <see cref="ReadingFlowKind"/>; 0 is <c>normal</c>.</summary>
    public byte ReadingFlow;

    /// <summary><c>reading-order</c> (CSS Display 4 section 5.1): the ordinal group of an item of a reading flow container; 0 initially.</summary>
    public int ReadingOrder;
    /// <summary>
    /// <c>text-emphasis-style</c> shape (CSS Text Decoration 3 §3.1): 0 none, 1 dot, 2 circle, 3 double-circle, 4 triangle, 5 sesame,
    /// 6 a string (<see cref="EmphasisString"/>), 7 neither shape nor string given (the shape then depends on the writing mode).
    /// </summary>
    public byte EmphasisShape;

    /// <summary>The <c>open</c> keyword of <c>text-emphasis-style</c>; false means filled.</summary>
    public bool EmphasisOpen;

    /// <summary>The string of a string emphasis mark, or null.</summary>
    public string? EmphasisString;

    /// <summary><c>-webkit-text-fill-color</c> (the compatibility standard, WHATWG Compat section 2): the fill of the glyphs; <c>currentcolor</c> unless declared.</summary>
    public ColorValue FillColor;

    /// <summary><c>text-emphasis-color</c>; <c>currentcolor</c> unless declared.</summary>
    public ColorValue EmphasisColor;

    /// <summary><c>text-emphasis-position</c>: bit 0 under, bit 1 left, bit 2 a left or right keyword was given.</summary>
    public byte EmphasisPosition;

    public const byte EmphasisUnder = 1;
    public const byte EmphasisLeft = 2;
    public const byte EmphasisSideGiven = 4;

    /// <summary><c>text-emphasis-position: auto</c>: under for Chinese text, over otherwise; the side is right.</summary>
    public const byte EmphasisAuto = 8;

    /// <summary><c>frame-sizing</c> (CSS Sizing 4 section 6): 0 is <c>auto</c>, 1 is <c>content-height</c>.</summary>
    public byte FrameSizing;

    /// <summary>The values of <c>frame-sizing</c> (CSS Sizing 4 §5.3); <see cref="FrameSizing"/> is an index into them.</summary>
    internal static readonly string[] FrameSizingWords = ["auto", "content-width", "content-height", "content-block-size", "content-inline-size"];
    /// <summary><c>scroll-marker-group</c> (CSS Overflow 5 section 3.2): 0 none, 1 before, 2 after; 4 is added for tabs, 0 for links.</summary>
    public byte ScrollMarkerGroup;

    /// <summary><c>container-type</c> (CSS Containment 3 section 3.1): 0 normal, 1 inline-size, 2 size.</summary>
    public byte ContainerType;

    /// <summary><c>block-step-size</c> (CSS Rhythm 1 section 2.1): the step unit in px; 0 is <c>none</c> (a zero length changes nothing either).</summary>
    public double BlockStepSize;

    /// <summary><c>block-step-insert</c> (section 2.2): 0 margin-box, 1 padding-box, 2 content-box.</summary>
    public byte BlockStepInsert;

    /// <summary><c>block-step-align</c> (section 2.3): 0 auto, 1 center, 2 start, 3 end.</summary>
    public byte BlockStepAlign;

    /// <summary><c>block-step-round</c> (section 2.4): 0 up, 1 down, 2 nearest.</summary>
    public byte BlockStepRound;

    /// <summary><c>text-decoration-skip-ink</c> (Text Decoration 4 section 3.2): 0 auto, 1 none, 2 all.</summary>
    public byte SkipInk;

    /// <summary><c>ruby-align</c> (CSS Ruby 1 section 4.2): 0 space-around (initial), 1 start, 2 center, 3 space-between.</summary>
    public byte RubyAlign;

    /// <summary><c>ruby-position</c> (section 4.1): 0 alternate, 1 alternate under, 2 over, 3 under, 4 inter-character.</summary>
    public byte RubyPosition;

    /// <summary><c>ruby-overhang</c> (section 4.4): 0 auto, 1 none, 2 spaces.</summary>
    public byte RubyOverhang;

    /// <summary><c>ruby-merge</c> (section 4.3): 0 separate, 1 merge, 2 auto.</summary>
    public byte RubyMerge;

    /// <summary><c>max-lines</c> (CSS Overflow 4 section 5.2): the integer, or 0 when none was given.</summary>
    public int MaxLines;

    /// <summary>Whether <c>max-lines</c> includes <c>auto</c> (the initial value is <c>auto</c> alone).</summary>
    public bool MaxLinesAuto;

    /// <summary><c>block-ellipsis</c> (section 4.2): 0 no-ellipsis, 1 ellipsis, 2 a string. Inherited.</summary>
    public byte BlockEllipsisKind;

    /// <summary>The string of <c>block-ellipsis</c> when <see cref="BlockEllipsisKind"/> is 2.</summary>
    public string? BlockEllipsisString;

    /// <summary><c>continue</c> (section 5.3): 0 normal, 1 discard, 2 collapse, 3 -webkit-legacy.</summary>
    public byte Continue;

    /// <summary>Whether <c>-webkit-box-orient</c> is <c>vertical</c> or <c>block-axis</c>.</summary>
    public bool BoxOrientVertical;
    /// <summary>
    /// <c>shape-outside</c> when it names a basic shape or a box (CSS Shapes 1 §6.1): the shape or box with its reference box, or null. The reference box
    /// is <see cref="GeometryBox.MarginBox"/> unless one was written.
    /// </summary>
    public ClipPathSpec? ShapeOutline;

    /// <summary><c>shape-outside</c> when it names an image: the image, or null.</summary>
    public ImageSpec? ShapeImage;

    /// <summary><c>shape-margin</c> (CSS Shapes 1 §6.2): a length or percentage of the containing block's inline size; zero initially.</summary>
    public Length ShapeMargin;

    /// <summary><c>shape-image-threshold</c> (CSS Shapes 1 §6.3): the least alpha, 0 to 1, that counts as inside the shape; zero initially.</summary>
    public double ShapeImageThreshold;

    /// <summary>
    /// <c>font-size-adjust</c> (CSS Fonts 5 §2.5): the aspect value; 0 is <c>none</c> and -1 is <c>from-font</c>. Inherited. The value is computed and
    /// reported; the used font size does not follow it yet.
    /// </summary>
    public double FontSizeAdjust;

    /// <summary><c>margin-trim</c> (CSS Box 4 §3.3): the trimmed sides as bits, 1 block-start, 2 block-end, 4 inline-start, 8 inline-end; 0 is <c>none</c>. Not inherited.</summary>
    public byte MarginTrim;

    /// <summary><c>user-select</c> (CSS UI 4 §6.1) as computed, a <see cref="UserSelectKind"/>; 0 is <c>auto</c>. Not inherited.</summary>
    public byte UserSelect;

    /// <summary><c>forced-color-adjust</c> (CSS Color Adjust 1 §3.1): 0 auto, 1 none, 2 preserve-parent-color. Inherited.</summary>
    public byte ForcedColorAdjust;

    /// <summary><c>interactivity: inert</c> (CSS UI 4 §6.3). Inherited.</summary>
    public bool InteractivityInert;

    /// <summary><c>app-region</c> (non-standard, as shells use it): 0 none, 1 drag, 2 no-drag. Not inherited.</summary>
    public byte AppRegion;

    /// <summary><c>resize</c> (CSS UI 4 §5.1) as a <see cref="ResizeKind"/>; 0 is <c>none</c>. Not inherited.</summary>
    public byte Resize;

    /// <summary>The metric of <see cref="FontSizeAdjust"/>: 0 ex-height (the default), 1 cap-height, 2 ch-width, 3 ic-width, 4 ic-height.</summary>
    public byte FontSizeAdjustMetric;

    /// <summary>
    /// The written <c>font-variant-ligatures</c>, <c>-caps</c>, <c>-numeric</c>, <c>-east-asian</c>, <c>-position</c> and <c>font-feature-settings</c>
    /// (CSS Fonts 4 sections 6 and 7); null when all are <c>normal</c>. Inherited.
    /// </summary>
    public FontFeatureSet? Features;

    /// <summary><c>font-synthesis-position: none</c> (CSS Fonts 4 section 2.5): no synthesized sub- or superscript glyphs. Inherited.</summary>
    public bool NoPositionSynthesis;

    /// <summary><c>text-wrap-style</c> (CSS Text 4 section 5.2): 0 auto, 1 balance, 2 stable, 3 pretty. Inherited.</summary>
    public byte TextWrapStyle;

    /// <summary><c>text-box-trim</c> (CSS Inline 3 section 6.2): 0 none, 1 trim-start, 2 trim-end, 3 trim-both. Not inherited.</summary>
    public byte TextBoxTrim;

    /// <summary>
    /// <c>text-box-edge</c> (CSS Inline 3 section 6.3), the over metric: 0 auto, 1 text, 2 cap, 3 ex, 4 ideographic, 5 ideographic-ink. Inherited.
    /// </summary>
    public byte TextBoxOver;

    /// <summary>The under metric of <c>text-box-edge</c>: 0 auto, 1 text, 2 alphabetic, 3 ideographic, 4 ideographic-ink. Inherited.</summary>
    public byte TextBoxUnder;

    /// <summary><c>initial-letter</c> (CSS Inline 3 section 7.3), the size in lines; 0 is <c>normal</c>. Not inherited.</summary>
    public double InitialLetterSize;

    /// <summary>The sink of <c>initial-letter</c> in lines: the integer, 1 for raise, or the size floored for drop.</summary>
    public int InitialLetterSink;

    /// <summary>
    /// How far the first line of the box is pushed down so a raised initial letter fits above it, in px. Set by the front end on the block
    /// that owns an initial letter, never by a declaration.
    /// </summary>
    public double InitialLetterShift;

    /// <summary>True on a block whose <c>::first-letter</c> is an initial letter: the letter takes the first line's <c>text-indent</c>.</summary>
    public bool InitialLetterOwner;

    /// <summary><c>font-language-override</c> (CSS Fonts 4 section 6.12): the OpenType language system tag, or null for <c>normal</c>. Inherited.</summary>
    public string? LanguageOverride;

    /// <summary><c>font-palette</c> (CSS Fonts 4 §9.2): null for <c>normal</c>, else <c>light</c>, <c>dark</c> or the dashed name of a <c>@font-palette-values</c> rule. Inherited.</summary>
    public string? FontPalette;

    /// <summary><c>hyphenate-character</c> (CSS Text 4 section 6.3): the string drawn at a hyphenation break, or null for <c>auto</c> (a hyphen). Inherited.</summary>
    public string? HyphenString;

    /// <summary>text-autospace (CSS Text 4 section 8.4) as the spacings that are switched off: 1 ideograph-alpha, 2 ideograph-numeric. 0 is normal, the initial value.</summary>
    public byte Autospace;

    /// <summary>text-spacing-trim (CSS Text 4 section 8.6): 0 normal, the initial value, then in the order of <see cref="SpacingTrims"/>.</summary>
    public byte SpacingTrim;

    /// <summary><c>text-fit</c> (CSS Text 5 section 1.1): 0 none; else 1 grow or 2 shrink, plus 4 for per-line or 8 for per-line-all. Inherited.</summary>
    public byte TextFit;

    /// <summary>Whether <c>letter-spacing</c> was given as a percentage: it computes to a length, and <c>text-fit</c> still scales it. Inherited.</summary>
    public bool LetterSpacingRelative;

    /// <summary>The <c>text-fit</c> percentage as a factor, or 0 when there is none.</summary>
    public double TextFitLimit;

    /// <summary><c>hanging-punctuation</c> (CSS Text 4 section 9.2.1) as flags: 1 first, 2 last, 4 force-end, 8 allow-end; 0 is none, the initial value.</summary>
    public byte HangPunct;
    /// <summary><c>math-depth</c> (CSS Fonts 4 section 2.6, MathML Core): the script nesting depth, 0 initially. Inherited.</summary>
    public int MathDepth;
    /// <summary><c>math-style: compact</c>; false for <c>normal</c>. Inherited.</summary>
    public bool MathCompact;
    /// <summary><c>flex-line-count</c> (Flexbox 2 section 6.1) minus one, so the initial 1 is the default value of the field.</summary>
    public int FlexLineCountM1;

    /// <summary><c>-webkit-box-align</c> (Compatibility Standard section 3.4): 0 stretch (initial), 1 start, 2 center, 3 end, 4 baseline.</summary>
    public byte BoxAlign;

    /// <summary>Set on a box that is a <c>-webkit-box</c> laid out like a flex container: its items' <c>align-self</c> is ignored.</summary>
    public bool LegacyBox;

    /// <summary>The keywords of <see cref="TextWrapStyle"/>, in order.</summary>
    public static readonly string[] TextWrapStyleWords = ["auto", "balance", "stable", "pretty"];

    /// <summary>The keywords of <see cref="TextBoxTrim"/>, in order.</summary>
    public static readonly string[] TextBoxTrimWords = ["none", "trim-start", "trim-end", "trim-both"];

    /// <summary>The over keywords of <c>text-box-edge</c>, indexed by <see cref="TextBoxOver"/> (0 is auto).</summary>
    public static readonly string[] TextBoxOverWords = ["auto", "text", "cap", "ex", "ideographic", "ideographic-ink"];

    /// <summary>The under keywords of <c>text-box-edge</c>, indexed by <see cref="TextBoxUnder"/> (0 is auto).</summary>
    public static readonly string[] TextBoxUnderWords = ["auto", "text", "alphabetic", "ideographic", "ideographic-ink"];

    /// <summary>
    /// <c>corner-top-left-shape</c>, <c>-top-right-</c>, <c>-bottom-right-</c> and <c>-bottom-left-</c> (CSS Borders 4 section 3.7), each stored as the
    /// superellipse parameter K minus one so that the zero default is <c>round</c> (K = 1). K may be infinite (<c>square</c>, <c>notch</c>).
    /// </summary>
    public double CornerTopLeftK1, CornerTopRightK1, CornerBottomRightK1, CornerBottomLeftK1;

    /// <summary>The superellipse parameter of corner <paramref name="corner"/> (0 top-left, 1 top-right, 2 bottom-right, 3 bottom-left).</summary>
    public readonly double CornerK(int corner) => 1 + (corner switch { 0 => CornerTopLeftK1, 1 => CornerTopRightK1, 2 => CornerBottomRightK1, _ => CornerBottomLeftK1 });

    /// <summary>True when some corner is not <c>round</c>.</summary>
    public readonly bool HasCornerShape => CornerTopLeftK1 != 0 || CornerTopRightK1 != 0 || CornerBottomRightK1 != 0 || CornerBottomLeftK1 != 0;

    /// <summary><c>border-shape</c> (CSS Borders 4 section 7): the first (outer, or only) shape with its reference box, or null for <c>none</c>.</summary>
    public ClipPathSpec? BorderShapeOuter;

    /// <summary>The second (inner) shape of <c>border-shape</c>, or null when the property names one shape or none.</summary>
    public ClipPathSpec? BorderShapeInner;

    /// <summary>The metric keywords of <see cref="FontSizeAdjustMetric"/>, in order.</summary>
    public static readonly string[] AdjustMetrics = ["ex-height", "cap-height", "ch-width", "ic-width", "ic-height"];

    /// <summary><c>zoom</c> as computed (CSS Viewport 1 §4): a factor, 1 for <c>normal</c> and for 0. Not inherited, so it reads 1 on an element that sets none.</summary>
    public double OwnZoom;

    /// <summary>The element's effective zoom: the product of its own zoom and its flat-tree ancestors' (CSS Viewport 1 §4), clamped to a sane range. Every length in the element's computed values already includes it.</summary>
    public double EffZoom;

    /// <summary>
    /// The outline width before an outline style of <c>none</c> reduced it to 0 (CSS UI 4 §4.1). An element that says <c>outline-width: inherit</c>
    /// takes this value, as browsers do, so that giving the child an outline style shows the parent's declared width.
    /// </summary>
    public double OutlineWidthDeclared;

    /// <summary>The keywords of <c>forced-color-adjust</c>, indexed by <see cref="ForcedColorAdjustKind"/>.</summary>
    public static readonly string[] ForcedColorAdjustWords = ["auto", "none", "preserve-parent-color"];

    /// <summary>The keywords of <c>app-region</c>, indexed by <see cref="AppRegionKind"/>.</summary>
    public static readonly string[] AppRegionWords = ["none", "drag", "no-drag"];

    /// <summary>The keywords of <c>resize</c>, indexed by <see cref="ResizeKind"/>.</summary>
    public static readonly string[] ResizeWords = ["none", "both", "horizontal", "vertical", "block", "inline"];

    /// <summary>The keywords of <c>user-select</c>, indexed by <see cref="UserSelectKind"/>.</summary>
    public static readonly string[] UserSelectWords = ["auto", "text", "none", "contain", "all"];

    /// <summary>The initial values.</summary>
    public static TextExt Initial => new() { MaxLinesAuto = true, OwnZoom = 1, EffZoom = 1, InsetStart = Length.Zero, InsetEnd = Length.Zero, ShapeMargin = Length.Zero, EmphasisColor = new ColorValue(0, 0, 0, 1, true), FillColor = new ColorValue(0, 0, 0, 1, true) };

    /// <summary>The values a child gets from its parent without declaring anything: the inherited properties only.</summary>
    public static TextExt Inherited(in TextExt parent)
    {
        TextExt t = Initial;
        t.WordSpaceTransform = parent.WordSpaceTransform;
        t.TransformFlags = parent.TransformFlags;
        t.EmphasisShape = parent.EmphasisShape;
        t.EmphasisOpen = parent.EmphasisOpen;
        t.EmphasisString = parent.EmphasisString;
        t.EmphasisColor = parent.EmphasisColor;
        t.FillColor = parent.FillColor;
        t.EmphasisPosition = parent.EmphasisPosition;
        t.SkipInk = parent.SkipInk;
        t.RubyAlign = parent.RubyAlign;
        t.RubyPosition = parent.RubyPosition;
        t.RubyOverhang = parent.RubyOverhang;
        t.RubyMerge = parent.RubyMerge;
        t.BlockEllipsisKind = parent.BlockEllipsisKind;
        t.BlockEllipsisString = parent.BlockEllipsisString;
        t.FontSizeAdjust = parent.FontSizeAdjust;
        t.FontSizeAdjustMetric = parent.FontSizeAdjustMetric;
        t.Features = parent.Features;
        t.NoPositionSynthesis = parent.NoPositionSynthesis;
        t.TextWrapStyle = parent.TextWrapStyle;
        t.TextBoxOver = parent.TextBoxOver;
        t.TextBoxUnder = parent.TextBoxUnder;
        t.LanguageOverride = parent.LanguageOverride;
        t.FontPalette = parent.FontPalette;
        t.HyphenString = parent.HyphenString;
        t.Autospace = parent.Autospace;
        t.SpacingTrim = parent.SpacingTrim;
        t.TextFit = parent.TextFit;
        t.LetterSpacingRelative = parent.LetterSpacingRelative;
        t.TextFitLimit = parent.TextFitLimit;
        t.HangPunct = parent.HangPunct;
        t.MathDepth = parent.MathDepth;
        t.MathCompact = parent.MathCompact;
        return t;
    }

    public readonly bool Equals(in TextExt o) => InsetStart.Equals(o.InsetStart) && InsetEnd.Equals(o.InsetEnd) && WordSpaceTransform == o.WordSpaceTransform && TransformFlags == o.TransformFlags && SkipInk == o.SkipInk && RubyAlign == o.RubyAlign && RubyPosition == o.RubyPosition && RubyOverhang == o.RubyOverhang && RubyMerge == o.RubyMerge
        && ReadingFlow == o.ReadingFlow && ReadingOrder == o.ReadingOrder && FrameSizing == o.FrameSizing
        && BlockStepSize.Equals(o.BlockStepSize) && BlockStepInsert == o.BlockStepInsert && BlockStepAlign == o.BlockStepAlign && BlockStepRound == o.BlockStepRound
        && ShapeMargin.Equals(o.ShapeMargin) && ShapeImageThreshold.Equals(o.ShapeImageThreshold) && Equals(ShapeOutline, o.ShapeOutline) && Equals(ShapeImage, o.ShapeImage)
        && EmphasisShape == o.EmphasisShape && EmphasisOpen == o.EmphasisOpen && string.Equals(EmphasisString, o.EmphasisString, StringComparison.Ordinal)
        && MaxLines == o.MaxLines && MaxLinesAuto == o.MaxLinesAuto && BlockEllipsisKind == o.BlockEllipsisKind && string.Equals(BlockEllipsisString, o.BlockEllipsisString, StringComparison.Ordinal)
        && Continue == o.Continue && BoxOrientVertical == o.BoxOrientVertical
        && EmphasisColor.Equals(o.EmphasisColor) && FillColor.Equals(o.FillColor) && EmphasisPosition == o.EmphasisPosition && ScrollMarkerGroup == o.ScrollMarkerGroup && ContainerType == o.ContainerType
        && FontSizeAdjust.Equals(o.FontSizeAdjust) && FontSizeAdjustMetric == o.FontSizeAdjustMetric && Equals(Features, o.Features) && NoPositionSynthesis == o.NoPositionSynthesis && TextWrapStyle == o.TextWrapStyle && TextBoxTrim == o.TextBoxTrim && TextBoxOver == o.TextBoxOver && TextBoxUnder == o.TextBoxUnder && InitialLetterSize.Equals(o.InitialLetterSize) && InitialLetterSink == o.InitialLetterSink && InitialLetterShift.Equals(o.InitialLetterShift) && InitialLetterOwner == o.InitialLetterOwner && string.Equals(LanguageOverride, o.LanguageOverride, StringComparison.Ordinal) && string.Equals(FontPalette, o.FontPalette, StringComparison.Ordinal) && string.Equals(HyphenString, o.HyphenString, StringComparison.Ordinal) && MathDepth == o.MathDepth && MathCompact == o.MathCompact && OwnZoom.Equals(o.OwnZoom) && EffZoom.Equals(o.EffZoom) && OutlineWidthDeclared.Equals(o.OutlineWidthDeclared) && Autospace == o.Autospace && SpacingTrim == o.SpacingTrim && TextFit == o.TextFit && LetterSpacingRelative == o.LetterSpacingRelative && TextFitLimit.Equals(o.TextFitLimit) && HangPunct == o.HangPunct && FlexLineCountM1 == o.FlexLineCountM1 && BoxAlign == o.BoxAlign && LegacyBox == o.LegacyBox
        && CornerTopLeftK1.Equals(o.CornerTopLeftK1) && CornerTopRightK1.Equals(o.CornerTopRightK1) && CornerBottomRightK1.Equals(o.CornerBottomRightK1) && CornerBottomLeftK1.Equals(o.CornerBottomLeftK1)
        && Equals(BorderShapeOuter, o.BorderShapeOuter) && Equals(BorderShapeInner, o.BorderShapeInner) && MarginTrim == o.MarginTrim && UserSelect == o.UserSelect && ForcedColorAdjust == o.ForcedColorAdjust && InteractivityInert == o.InteractivityInert && AppRegion == o.AppRegion && Resize == o.Resize;

    public readonly void Add(ref HashCode h)
    {
        h.Add(InsetStart);
        h.Add(InsetEnd);
        h.Add(WordSpaceTransform);
        h.Add(TransformFlags);
        h.Add(SkipInk);
        h.Add(RubyAlign);
        h.Add(RubyPosition);
        h.Add(RubyOverhang);
        h.Add(RubyMerge);
        h.Add(ReadingFlow);
        h.Add(ReadingOrder);
        h.Add(FrameSizing);
        h.Add(EmphasisShape);
        h.Add(EmphasisOpen);
        h.Add(EmphasisString, StringComparer.Ordinal);
        h.Add(EmphasisColor);
        h.Add(FillColor);
        h.Add(EmphasisPosition);
        h.Add(BlockStepSize);
        h.Add(BlockStepInsert);
        h.Add(BlockStepAlign);
        h.Add(BlockStepRound);
        h.Add(MaxLines);
        h.Add(MaxLinesAuto);
        h.Add(BlockEllipsisKind);
        h.Add(BlockEllipsisString, StringComparer.Ordinal);
        h.Add(Continue);
        h.Add(BoxOrientVertical);
        h.Add(ShapeMargin);
        h.Add(ShapeImageThreshold);
        h.Add(ShapeOutline);
        h.Add(ShapeImage);
        h.Add(ScrollMarkerGroup);
        h.Add(ContainerType);
        h.Add(FontSizeAdjust);
        h.Add(FontSizeAdjustMetric);
        h.Add(Features);
        h.Add(NoPositionSynthesis);
        h.Add(TextWrapStyle);
        h.Add(Autospace);
        h.Add(SpacingTrim);
        h.Add(TextFit);
        h.Add(LetterSpacingRelative);
        h.Add(TextFitLimit);
        h.Add(HangPunct);
        h.Add(TextBoxTrim);
        h.Add(TextBoxOver);
        h.Add(TextBoxUnder);
        h.Add(InitialLetterSize);
        h.Add(InitialLetterSink);
        h.Add(InitialLetterShift);
        h.Add(InitialLetterOwner);
        h.Add(LanguageOverride, StringComparer.Ordinal);
        h.Add(FontPalette, StringComparer.Ordinal);
        h.Add(HyphenString, StringComparer.Ordinal);
        h.Add(MathDepth);
        h.Add(MathCompact);
        h.Add(FlexLineCountM1);
        h.Add(BoxAlign);
        h.Add(LegacyBox);
        h.Add(EffZoom);
        h.Add(CornerTopLeftK1);
        h.Add(CornerTopRightK1);
        h.Add(CornerBottomRightK1);
        h.Add(CornerBottomLeftK1);
        h.Add(BorderShapeOuter);
        h.Add(BorderShapeInner);
        h.Add(MarginTrim);
        h.Add(UserSelect);
        h.Add(ForcedColorAdjust);
        h.Add(InteractivityInert);
        h.Add(AppRegion);
        h.Add(Resize);
    }

    /// <summary>Copies one property (all the fields that make it up) from <paramref name="s"/>.</summary>
    public static void Copy(PropertyId id, ref TextExt d, in TextExt s)
    {
        switch (id)
        {
            case PropertyId.TextDecorationInset: d.InsetStart = s.InsetStart; d.InsetEnd = s.InsetEnd; break;
            case PropertyId.WordSpaceTransform: d.WordSpaceTransform = s.WordSpaceTransform; break;
            case PropertyId.TextDecorationSkipInk: d.SkipInk = s.SkipInk; break;
            case PropertyId.RubyAlign: d.RubyAlign = s.RubyAlign; break;
            case PropertyId.RubyPosition: d.RubyPosition = s.RubyPosition; break;
            case PropertyId.RubyOverhang: d.RubyOverhang = s.RubyOverhang; break;
            case PropertyId.RubyMerge: d.RubyMerge = s.RubyMerge; break;
            case PropertyId.ReadingFlow: d.ReadingFlow = s.ReadingFlow; break;
            case PropertyId.ReadingOrder: d.ReadingOrder = s.ReadingOrder; break;
            case PropertyId.FrameSizing: d.FrameSizing = s.FrameSizing; break;
            case PropertyId.TextEmphasisStyle: d.EmphasisShape = s.EmphasisShape; d.EmphasisOpen = s.EmphasisOpen; d.EmphasisString = s.EmphasisString; break;
            case PropertyId.TextEmphasisColor: d.EmphasisColor = s.EmphasisColor; break;
            case PropertyId.TextFillColor: d.FillColor = s.FillColor; break;
            case PropertyId.TextEmphasisPosition: d.EmphasisPosition = s.EmphasisPosition; break;
            case PropertyId.BlockStepSize: d.BlockStepSize = s.BlockStepSize; break;
            case PropertyId.BlockStepInsert: d.BlockStepInsert = s.BlockStepInsert; break;
            case PropertyId.BlockStepAlign: d.BlockStepAlign = s.BlockStepAlign; break;
            case PropertyId.BlockStepRound: d.BlockStepRound = s.BlockStepRound; break;
            case PropertyId.MaxLines: d.MaxLines = s.MaxLines; d.MaxLinesAuto = s.MaxLinesAuto; break;
            case PropertyId.BlockEllipsis: d.BlockEllipsisKind = s.BlockEllipsisKind; d.BlockEllipsisString = s.BlockEllipsisString; break;
            case PropertyId.Continue: d.Continue = s.Continue; break;
            case PropertyId.WebkitBoxOrient: d.BoxOrientVertical = s.BoxOrientVertical; break;
            case PropertyId.ShapeOutside: d.ShapeOutline = s.ShapeOutline; d.ShapeImage = s.ShapeImage; break;
            case PropertyId.ShapeMargin: d.ShapeMargin = s.ShapeMargin; break;
            case PropertyId.ShapeImageThreshold: d.ShapeImageThreshold = s.ShapeImageThreshold; break;
            case PropertyId.ScrollMarkerGroup: d.ScrollMarkerGroup = s.ScrollMarkerGroup; break;
            case PropertyId.ContainerType: d.ContainerType = s.ContainerType; break;
            case PropertyId.MarginTrim: d.MarginTrim = s.MarginTrim; break;
            case PropertyId.UserSelect: d.UserSelect = s.UserSelect; break;
            case PropertyId.ForcedColorAdjust: d.ForcedColorAdjust = s.ForcedColorAdjust; break;
            case PropertyId.Interactivity: d.InteractivityInert = s.InteractivityInert; break;
            case PropertyId.AppRegion: d.AppRegion = s.AppRegion; break;
            case PropertyId.Resize: d.Resize = s.Resize; break;
            case PropertyId.FontSizeAdjust: d.FontSizeAdjust = s.FontSizeAdjust; d.FontSizeAdjustMetric = s.FontSizeAdjustMetric; break;
            case PropertyId.FontVariantLigatures: d.Features = (d.Features ?? FontFeatureSet.Empty).With(FontFeatureSet.Ligatures, s.Features?.Get(FontFeatureSet.Ligatures)); break;
            case PropertyId.FontVariantCaps: d.Features = (d.Features ?? FontFeatureSet.Empty).With(FontFeatureSet.Caps, s.Features?.Get(FontFeatureSet.Caps)); break;
            case PropertyId.FontVariantNumeric: d.Features = (d.Features ?? FontFeatureSet.Empty).With(FontFeatureSet.Numeric, s.Features?.Get(FontFeatureSet.Numeric)); break;
            case PropertyId.FontVariantEastAsian: d.Features = (d.Features ?? FontFeatureSet.Empty).With(FontFeatureSet.EastAsian, s.Features?.Get(FontFeatureSet.EastAsian)); break;
            case PropertyId.FontVariantPosition: d.Features = (d.Features ?? FontFeatureSet.Empty).With(FontFeatureSet.Position, s.Features?.Get(FontFeatureSet.Position)); break;
            case PropertyId.FontSynthesisPosition: d.NoPositionSynthesis = s.NoPositionSynthesis; break;
            case PropertyId.TextWrapStyle: d.TextWrapStyle = s.TextWrapStyle; break;
            case PropertyId.TextBoxTrim: d.TextBoxTrim = s.TextBoxTrim; break;
            case PropertyId.InitialLetter: d.InitialLetterSize = s.InitialLetterSize; d.InitialLetterSink = s.InitialLetterSink; break;
            case PropertyId.TextBoxEdge: d.TextBoxOver = s.TextBoxOver; d.TextBoxUnder = s.TextBoxUnder; break;
            case PropertyId.FontLanguageOverride: d.LanguageOverride = s.LanguageOverride; break;
            case PropertyId.FontPalette: d.FontPalette = s.FontPalette; break;
            case PropertyId.HyphenateCharacter: d.HyphenString = s.HyphenString; break;
            case PropertyId.TextAutospace: d.Autospace = s.Autospace; break;
            case PropertyId.TextSpacingTrim: d.SpacingTrim = s.SpacingTrim; break;
            case PropertyId.TextFit: d.TextFit = s.TextFit; d.TextFitLimit = s.TextFitLimit; break;
            case PropertyId.HangingPunctuation: d.HangPunct = s.HangPunct; break;
            case PropertyId.MathDepth: d.MathDepth = s.MathDepth; break;
            case PropertyId.MathStyle: d.MathCompact = s.MathCompact; break;
            case PropertyId.FontVariantEmoji: d.Features = (d.Features ?? FontFeatureSet.Empty).With(FontFeatureSet.Emoji, s.Features?.Get(FontFeatureSet.Emoji)); break;
            case PropertyId.FlexLineCount: d.FlexLineCountM1 = s.FlexLineCountM1; break;
            case PropertyId.WebkitBoxAlign: d.BoxAlign = s.BoxAlign; break;
            case PropertyId.FontVariantAlternates: d.Features = (d.Features ?? FontFeatureSet.Empty).With(FontFeatureSet.Alternates, s.Features?.Get(FontFeatureSet.Alternates)); break;
            case PropertyId.FontFeatureSettings: d.Features = (d.Features ?? FontFeatureSet.Empty).With(FontFeatureSet.Settings, s.Features?.Get(FontFeatureSet.Settings)); break;
            case PropertyId.Zoom: d.OwnZoom = s.OwnZoom; break;
            case PropertyId.CornerTopLeftShape: d.CornerTopLeftK1 = s.CornerTopLeftK1; break;
            case PropertyId.CornerTopRightShape: d.CornerTopRightK1 = s.CornerTopRightK1; break;
            case PropertyId.CornerBottomRightShape: d.CornerBottomRightK1 = s.CornerBottomRightK1; break;
            case PropertyId.CornerBottomLeftShape: d.CornerBottomLeftK1 = s.CornerBottomLeftK1; break;
            case PropertyId.BorderShape: d.BorderShapeOuter = s.BorderShapeOuter; d.BorderShapeInner = s.BorderShapeInner; break;
        }
    }

    /// <summary>The serialized <c>text-transform</c>: the case keyword (omitted when none and a flag follows), then the flags.</summary>
    public static string TransformText(in ComputedValues v)
    {
        string kase = v.TextTransform switch
        {
            TextTransformKind.Capitalize => "capitalize",
            TextTransformKind.Uppercase => "uppercase",
            TextTransformKind.Lowercase => "lowercase",
            _ => "none",
        };
        int f = v.Ext.TransformFlags;
        if (f == 0)
        {
            return kase;
        }

        string flags = (f & 1) != 0 ? ((f & 2) != 0 ? "full-width full-size-kana" : "full-width") : "full-size-kana";
        return v.TextTransform == TextTransformKind.None ? flags : kase + " " + flags;
    }

    /// <summary>The computed value as CSS text, or null when <paramref name="id"/> is not one of these properties.</summary>
    public static string? Text(PropertyId id, in ComputedValues v)
    {
        switch (id)
        {
            case PropertyId.TextDecorationInset:
                return v.Ext.InsetStart.Equals(v.Ext.InsetEnd) ? v.Ext.InsetStart.ToCss() : v.Ext.InsetStart.ToCss() + " " + v.Ext.InsetEnd.ToCss();
            case PropertyId.BaselineShift:
                return v.VerticalAlign switch
                {
                    VerticalAlignKind.Length => v.VerticalAlignOffset.ToCss(),
                    VerticalAlignKind.Sub => "sub",
                    VerticalAlignKind.Super => "super",
                    VerticalAlignKind.Top => "top",
                    VerticalAlignKind.Bottom => "bottom",
                    VerticalAlignKind.Center => "center",
                    _ => "0px",
                };
            case PropertyId.WordSpaceTransform:
            {
                int k = v.Ext.WordSpaceTransform & 3;
                string ap = (v.Ext.WordSpaceTransform & WordSpaceAutoPhrase) != 0 ? " auto-phrase" : string.Empty;
                return k == 0 ? "none" : (k == 1 ? "space" : "ideographic-space") + ap;
            }

            case PropertyId.TextDecorationSkipInk:
                return SkipInkWords[Math.Min(v.Ext.SkipInk, (byte)2)];
            case PropertyId.RubyAlign:
                return RubyAlignWords[Math.Min(v.Ext.RubyAlign, (byte)3)];
            case PropertyId.RubyPosition:
                return RubyPositionWords[Math.Min(v.Ext.RubyPosition, (byte)4)];
            case PropertyId.RubyOverhang:
                return RubyOverhangWords[Math.Min(v.Ext.RubyOverhang, (byte)2)];
            case PropertyId.RubyMerge:
                return RubyMergeWords[Math.Min(v.Ext.RubyMerge, (byte)2)];
            case PropertyId.ReadingFlow:
                return ReadingFlowWords[Math.Min(v.Ext.ReadingFlow, (byte)(ReadingFlowWords.Length - 1))];
            case PropertyId.ReadingOrder:
                return v.Ext.ReadingOrder.ToString(System.Globalization.CultureInfo.InvariantCulture);
            case PropertyId.FrameSizing:
                return FrameSizingWords[v.Ext.FrameSizing];
            case PropertyId.TextEmphasisStyle:
            {
                byte shape = v.Ext.EmphasisShape;
                if (shape == 0)
                {
                    return "none";
                }

                if (shape == 6)
                {
                    return "\"" + (v.Ext.EmphasisString ?? string.Empty).Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal) + "\"";
                }

                string fill = v.Ext.EmphasisOpen ? "open" : "filled";
                return shape == 7 ? fill : fill + " " + EmphasisShapeNames[shape - 1];
            }

            case PropertyId.TextEmphasisColor:
                return v.Ext.EmphasisColor.ToCss();
            case PropertyId.TextFillColor:
                return v.Ext.FillColor.ToCss();
            case PropertyId.TextEmphasisPosition:
            {
                int p = v.Ext.EmphasisPosition;
                if ((p & EmphasisAuto) != 0)
                {
                    return "auto";
                }

                string vert = (p & EmphasisUnder) != 0 ? "under" : "over";
                return (p & EmphasisSideGiven) == 0 ? vert + " right" : vert + ((p & EmphasisLeft) != 0 ? " left" : " right");
            }

            case PropertyId.BlockStepSize:
                return v.Ext.BlockStepSize > 0 ? Length.FromPx(v.Ext.BlockStepSize).ToCss() : "none";
            case PropertyId.BlockStepInsert:
                return BlockStepInsertWords[Math.Min(v.Ext.BlockStepInsert, (byte)2)];
            case PropertyId.BlockStepAlign:
                return BlockStepAlignWords[Math.Min(v.Ext.BlockStepAlign, (byte)3)];
            case PropertyId.BlockStepRound:
                return BlockStepRoundWords[Math.Min(v.Ext.BlockStepRound, (byte)2)];
            case PropertyId.MaxLines:
                return v.Ext.MaxLines == 0 ? "auto" : v.Ext.MaxLinesAuto ? v.Ext.MaxLines.ToString(System.Globalization.CultureInfo.InvariantCulture) + " auto" : v.Ext.MaxLines.ToString(System.Globalization.CultureInfo.InvariantCulture);
            case PropertyId.BlockEllipsis:
                return v.Ext.BlockEllipsisKind == 0 ? "no-ellipsis" : v.Ext.BlockEllipsisKind == 1 ? "ellipsis" : "\"" + (v.Ext.BlockEllipsisString ?? string.Empty).Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal) + "\"";
            case PropertyId.Continue:
                return ContinueWords[Math.Min(v.Ext.Continue, (byte)3)];
            case PropertyId.WebkitBoxOrient:
                return v.Ext.BoxOrientVertical ? "vertical" : "horizontal";
            case PropertyId.ShapeOutside:
                return v.Ext.ShapeOutline is { } outline ? ComputedValueText.ShapeOutsideText(outline) : v.Ext.ShapeImage is { } image ? ComputedValueText.ImageText(image) : "none";
            case PropertyId.ShapeMargin:
                return v.Ext.ShapeMargin.ToCss();
            case PropertyId.ShapeImageThreshold:
                return v.Ext.ShapeImageThreshold.ToString("R", System.Globalization.CultureInfo.InvariantCulture);
            case PropertyId.MarginTrim:
                return MarginTrimText(v.Ext.MarginTrim);
            case PropertyId.Interactivity:
                return v.Ext.InteractivityInert ? "inert" : "auto";
            case PropertyId.ForcedColorAdjust:
                return ForcedColorAdjustWords[Math.Min((int)v.Ext.ForcedColorAdjust, ForcedColorAdjustWords.Length - 1)];
            case PropertyId.AppRegion:
                return AppRegionWords[Math.Min((int)v.Ext.AppRegion, AppRegionWords.Length - 1)];
            case PropertyId.Resize:
                return ResizeWords[Math.Min((int)v.Ext.Resize, ResizeWords.Length - 1)];
            case PropertyId.UserSelect:
                return UserSelectWords[Math.Min((int)v.Ext.UserSelect, UserSelectWords.Length - 1)];
            case PropertyId.ContainerType:
                return v.Ext.ContainerType == 2 ? "size" : (v.Ext.ContainerType == 1 ? "inline-size" : "normal");
            case PropertyId.ScrollMarkerGroup:
            {
                int g = v.Ext.ScrollMarkerGroup;
                return (g & 3) == 0 ? "none" : ((g & 3) == 1 ? "before" : "after") + ((g & 4) != 0 ? " tabs" : " links");
            }

            case PropertyId.FontSizeAdjust:
            {
                double a = v.Ext.FontSizeAdjust;
                string value = a == 0 ? "none" : a < 0 ? "from-font" : a < 1e-300 ? "0" : CssText.Number(a);
                return a != 0 && v.Ext.FontSizeAdjustMetric != 0 ? AdjustMetrics[Math.Min((int)v.Ext.FontSizeAdjustMetric, AdjustMetrics.Length - 1)] + " " + value : value;
            }
            case PropertyId.HyphenateCharacter:
                return v.Ext.HyphenString is null ? "auto" : "\"" + v.Ext.HyphenString.Replace("\\", "\\\\", StringComparison.Ordinal).Replace("\"", "\\\"", StringComparison.Ordinal) + "\"";
            case PropertyId.FontPalette:
                return v.Ext.FontPalette ?? "normal";
            case PropertyId.MathDepth:
                return v.Ext.MathDepth.ToString(System.Globalization.CultureInfo.InvariantCulture);
            case PropertyId.MathStyle:
                return v.Ext.MathCompact ? "compact" : "normal";
            case PropertyId.WebkitBoxAlign:
                return v.Ext.BoxAlign switch { 1 => "start", 2 => "center", 3 => "end", 4 => "baseline", _ => "stretch" };
            case PropertyId.FlexLineCount:
                return (v.Ext.FlexLineCountM1 + 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
            case PropertyId.FontLanguageOverride:
                return v.Ext.LanguageOverride is null ? "normal" : "\"" + v.Ext.LanguageOverride + "\"";
            case PropertyId.TextSpacingTrim:
                return SpacingTrims.Names[v.Ext.SpacingTrim];
            case PropertyId.TextFit:
            {
                int fit = v.Ext.TextFit;
                if (fit == 0)
                {
                    return "none";
                }

                string text = ((fit & 3) == 1 ? "grow" : "shrink") + ((fit >> 2) switch { 1 => " per-line", 2 => " per-line-all", _ => "" });
                return v.Ext.TextFitLimit > 0 ? text + " " + (v.Ext.TextFitLimit * 100).ToString("0.######", System.Globalization.CultureInfo.InvariantCulture) + "%" : text;
            }

            case PropertyId.TextAutospace:
            {
                int off = v.Ext.Autospace;
                return off == 0 ? "normal" : off == 3 ? "no-autospace" : off == 1 ? "ideograph-numeric" : "ideograph-alpha";
            }
            case PropertyId.HangingPunctuation:
            {
                int hp = v.Ext.HangPunct;
                if (hp == 0)
                {
                    return "none";
                }

                string r = (hp & 1) != 0 ? "first" : "";
                if ((hp & 12) != 0)
                {
                    r += (r.Length > 0 ? " " : "") + ((hp & 4) != 0 ? "force-end" : "allow-end");
                }

                return (hp & 2) != 0 ? r + (r.Length > 0 ? " " : "") + "last" : r;
            }
            case PropertyId.TextWrapStyle:
                return TextWrapStyleWords[Math.Min(v.Ext.TextWrapStyle, (byte)3)];
            case PropertyId.InitialLetter:
                return v.Ext.InitialLetterSize == 0 ? "normal" : CssText.Number(v.Ext.InitialLetterSize) + " " + CssText.Number(v.Ext.InitialLetterSink);
            case PropertyId.TextBoxTrim:
                return TextBoxTrimWords[Math.Min(v.Ext.TextBoxTrim, (byte)3)];
            case PropertyId.TextBoxEdge:
            {
                byte o = v.Ext.TextBoxOver, u = v.Ext.TextBoxUnder;
                if (o == 0)
                {
                    return "auto";
                }

                if (o == 1 && u == 1)
                {
                    return "text";
                }

                return TextBoxOverWords[Math.Min((int)o, 5)] + " " + TextBoxUnderWords[Math.Min((int)u, 4)];
            }

            case PropertyId.Zoom:
                return CssText.Number(v.Ext.OwnZoom);
            case PropertyId.CornerTopLeftShape: return CornerText(v.Ext.CornerTopLeftK1);
            case PropertyId.CornerTopRightShape: return CornerText(v.Ext.CornerTopRightK1);
            case PropertyId.CornerBottomRightShape: return CornerText(v.Ext.CornerBottomRightK1);
            case PropertyId.CornerBottomLeftShape: return CornerText(v.Ext.CornerBottomLeftK1);
            case PropertyId.BorderShape:
                return v.Ext.BorderShapeOuter is null ? "none" : CssText.UnscaleText(v.Ext.BorderShapeInner is null ? v.Ext.BorderShapeOuter.Text : v.Ext.BorderShapeOuter.Text + " " + v.Ext.BorderShapeInner.Text);
            default:
                return null;
        }
    }

    // CSS Borders 4 section 3.7: the computed value of a corner shape is its superellipse() form.
    private static string CornerText(double k1)
    {
        double k = 1 + k1;
        return "superellipse(" + (double.IsPositiveInfinity(k) ? "infinity" : double.IsNegativeInfinity(k) ? "-infinity" : CssText.Number(k)) + ")";
    }

    // CSS Box 4 section 3.3: both sides of an axis serialize as the axis keyword; none when nothing is trimmed.
    private static string MarginTrimText(byte bits)
    {
        if (bits == 0)
        {
            return "none";
        }

        string block = (bits & 3) == 3 ? "block" : (bits & 1) != 0 ? "block-start" : (bits & 2) != 0 ? "block-end" : string.Empty;
        string inline = (bits & 12) == 12 ? "inline" : (bits & 4) != 0 ? "inline-start" : (bits & 8) != 0 ? "inline-end" : string.Empty;
        return block.Length == 0 ? inline : inline.Length == 0 ? block : block + " " + inline;
    }

    internal static readonly string[] BlockStepInsertWords = ["margin-box", "padding-box", "content-box"];
    internal static readonly string[] BlockStepAlignWords = ["auto", "center", "start", "end"];
    internal static readonly string[] ContinueWords = ["normal", "discard", "collapse", "-webkit-legacy"];
    internal static readonly string[] BlockStepRoundWords = ["up", "down", "nearest"];
    internal static readonly string[] SkipInkWords = ["auto", "none", "all"];
    internal static readonly string[] RubyAlignWords = ["space-around", "start", "center", "space-between"];
    internal static readonly string[] RubyPositionWords = ["alternate", "alternate under", "over", "under", "inter-character"];
    internal static readonly string[] RubyOverhangWords = ["auto", "none", "spaces"];
    internal static readonly string[] RubyMergeWords = ["separate", "merge", "auto"];

    /// <summary>The keywords of <c>reading-flow</c>, indexed by <see cref="ReadingFlowKind"/>.</summary>
    internal static readonly string[] ReadingFlowWords = ["normal", "source-order", "flex-visual", "flex-flow", "grid-rows", "grid-columns", "grid-order"];

    private static readonly string[] EmphasisShapeNames = ["dot", "circle", "double-circle", "triangle", "sesame"];

    /// <summary>
    /// Whether the marks of the style sit on the flow-frame "over" side (CSS Text Decoration 3 §3.3). Horizontal text uses over and under;
    /// vertical text uses right and left, with the side defaulting to right when no side keyword is given. Sideways-lr
    /// text is turned a quarter turn the other way, so its right side is the flow frame's under side.
    /// </summary>
    public static bool EmphasisOver(in ComputedValues v, bool chinese = false)
    {
        int p = v.Ext.EmphasisPosition;
        bool under = (p & EmphasisAuto) != 0 ? chinese : (p & EmphasisUnder) != 0;
        FlowFrame frame = v.OwnFrame;
        if (frame == FlowFrame.HorizontalTb)
        {
            return !under;
        }

        bool left = (p & EmphasisSideGiven) != 0 && (p & EmphasisLeft) != 0; // CSS Text Decoration 4 section 3.4: right when no side keyword is given
        return frame == FlowFrame.SidewaysLr ? left : !left;
    }
}

/// <summary><c>reading-flow</c> keywords (CSS Display 4 section 5).</summary>
internal enum ReadingFlowKind : byte
{
    /// <summary>Follow the order of elements in the DOM; the container is not a reading flow container.</summary>
    Normal,

    /// <summary>DOM order, but <c>reading-order</c> applies to the container's children.</summary>
    SourceOrder,

    /// <summary>The visual reading order of flex items.</summary>
    FlexVisual,

    /// <summary>The flex-flow direction: <c>order</c>-modified document order.</summary>
    FlexFlow,

    /// <summary>The visual order of grid items by row.</summary>
    GridRows,

    /// <summary>The visual order of grid items by column.</summary>
    GridColumns,

    /// <summary>The <c>order</c>-modified document order.</summary>
    GridOrder,
}

// CSS Text 4 section 8.6: the values of text-spacing-trim, indexed by the computed byte.
internal static class SpacingTrims
{
    public const byte Normal = 0, SpaceAll = 1, TrimStart = 2, SpaceFirst = 3, TrimBoth = 4, TrimAll = 5, Auto = 6;

    public static readonly string[] Names = ["normal", "space-all", "trim-start", "space-first", "trim-both", "trim-all", "auto"];
}
