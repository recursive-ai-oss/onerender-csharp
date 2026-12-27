using RecursiveAI.OneHtml.Css;

namespace OneRender.Style;

/// <summary>How a source supplies the value of one property for one node.</summary>
internal enum ValueOrigin : byte
{
    /// <summary>Not declared: inherited properties inherit, the others take their initial value.</summary>
    Unset,

    /// <summary>A value to parse.</summary>
    Specified,

    /// <summary>The property's initial value (<c>initial</c>).</summary>
    Initial,

    /// <summary>The parent's computed value (<c>inherit</c>).</summary>
    Inherit,
}

/// <summary>
/// Where declared values come from. The OneHtml front end answers from the cascade (which has already resolved
/// <c>inherit</c>, <c>initial</c>, <c>unset</c> and <c>var()</c>); the builder front end answers from its own declarations.
/// </summary>
internal abstract class DeclarationSource
{
    /// <summary>The value of <paramref name="id"/>; <paramref name="value"/> is meaningful only for <see cref="ValueOrigin.Specified"/>.</summary>
    public abstract ValueOrigin Get(PropertyId id, out ComponentValueList value);

    /// <summary>Whether the element's own cascade gives <paramref name="id"/> a value, rather than inheritance.</summary>
    public virtual bool Declares(PropertyId id) => true;

    /// <summary>
    /// The URL of the style sheet that holds the declaration <see cref="Get"/> returned for <paramref name="id"/>, or null when it has none
    /// (inline style, presentational hints, the builder front end): a relative <c>url()</c> in a sheet is relative to that sheet
    /// (CSS Values 4 §4.5.1), anywhere else to the document.
    /// </summary>
    public virtual string? SheetUrl(PropertyId id) => null;

    /// <summary>
    /// The tree whose style sheets hold the declaration <see cref="Get"/> returned for <paramref name="id"/>, which anchor names are scoped to
    /// (CSS Scoping 1 section 3.5): 1 the document, the node number of its host plus 2 a shadow tree, 0 when the source cannot tell.
    /// </summary>
    public virtual int TreeOf(PropertyId id) => 0;

    /// <summary>
    /// How the winning declaration of <paramref name="id"/> wrote its value (a system color, a CSS-wide keyword, anything else), which CSS Color
    /// Adjust 1 §3.1 needs because a system color the author wrote survives forced colors and the same color arrived at any other way does not.
    /// A source that cannot tell answers <see cref="SpecifiedKind.None"/>, and the computed value alone decides.
    /// </summary>
    public virtual SpecifiedValue GetSpecified(PropertyId id) => default;

    /// <summary>
    /// Sets, in <paramref name="candidates"/> (one bit per <see cref="PropertyId"/> number, all clear on entry), every property whose answer
    /// from <see cref="Get"/> can change the computed values of an unzoomed element: anything but <see cref="ValueOrigin.Unset"/>, or
    /// <see cref="ValueOrigin.Initial"/> for a property that does not inherit (the result starts there). Returns false when the source cannot
    /// tell, and then every property is asked for.
    /// </summary>
    public virtual bool TryMarkCandidates(Span<ulong> candidates) => false;
}

/// <summary>What styles are computed against: the viewport (for <c>vw</c> and friends), the root element's font size (for <c>rem</c>) and the host's preferred color scheme.</summary>
internal readonly record struct ComputeEnvironment(double ViewportWidth, double ViewportHeight, double RootFontSize, double RootExRatio = 0, double RootCapRatio = 0, double RootChRatio = 0, double RootIcRatio = 0, bool PrefersDark = false, double DevicePixelRatio = 1, double RootLineHeight = 0, SystemColorPalette? Palette = null, bool ForcedColors = false, double RootGutterWidth = 0, double RootGutterHeight = 0);

/// <summary>
/// Turns declared values into <see cref="ComputedValues"/>: parses each property against its grammar and applies the
/// "Computed value" line of its definition. One instance is reused for many nodes; it is not thread-safe.
/// </summary>
internal sealed partial class StyleComputer
{
    /// <summary>Most space-separated parts a value may have; anything longer is invalid. Checked before any part is split out.</summary>
    public const int MaxParts = 256;

    /// <summary>Longest value text, in UTF-16 units, the builder accepts for one declaration.</summary>
    public const int MaxValueLength = 1 << 16;

    private const double MaxFontSize = 10_000;
    private readonly ComponentValue[] _parts = new ComponentValue[MaxParts];
    private readonly double[] _rawBorderWidth = new double[4];
    private ComputedValues _r;

    // display was -webkit-box or -webkit-inline-box: what it becomes depends on the legacy line clamp, known only once every declaration is in.
    private bool _webkitBox;
    private ComputedValues _parent;
    // The property whose declared value is being applied, so a url() in it can find its sheet; None while only validating.
    private PropertyId _applying;
    private bool _resolveUrls;
    private bool _hasParent;
    private DeclarationSource _source = null!;
    private LengthContext _ctx = LengthContext.Default;
    private LengthContext _parentCtx = LengthContext.Default;
    private ComputeEnvironment _env;
    private int _floatLogical;
    private int _clearLogical;
    // CSS Viewport 1 §4: the element's effective zoom, and the factor its own zoom adds to the parent's (what an inherited length is rescaled by).
    private double _zoom = 1;
    private double _zoomRatio = 1;

    /// <summary>
    /// The text service that answers font metrics for <c>ex</c>, <c>ch</c> and <c>ic</c> units, or null to use the fallbacks
    /// CSS Values 4 §6.1.1 gives (half an em for <c>ex</c> and <c>ch</c>, one em for <c>ic</c>).
    /// </summary>
    internal Layout.IFontProvider? Fonts { get; set; }

    // CSS Values 4 §6.1.1: ex is the x-height and ch the advance of "0" in the first available font of the element, ic the advance of
    // U+6C34; each falls back to the ratio the default context carries when the font has no such measure.
    private void ApplyFontRelativeRatios() => _ctx = WithFontRatios(_ctx, in _r);

    // The used line height in px: a number scales the font size, a length is itself, and normal is the font's ascent, descent and line gap.
    private double UsedLineHeight(in ComputedValues v)
    {
        Length lh = v.LineHeight;
        switch (lh.Kind)
        {
            case LengthKind.Number: return lh.Value * v.FontSize;
            case LengthKind.Px: return lh.Value;
            case LengthKind.Percent: return lh.Value / 100 * v.FontSize;
            case LengthKind.Calc: return lh.Resolve(v.FontSize);
            default:
                if (Fonts is null || !(v.FontSize > 0))
                {
                    return v.FontSize * 1.2;
                }

                Text.FontMetricsInfo m = Fonts.GetMetrics(in v);
                // line-height: normal is the line box's own whole-pixel ascent + descent + gap, so the lh unit equals the lines it measures.
                Layout.InlineWorker.RoundMetrics(m, _env.DevicePixelRatio, out double asc, out double desc, out double gap);
                return asc + desc + gap;
        }
    }

    private LengthContext WithFontRatios(LengthContext ctx, in ComputedValues font)
    {
        if (Fonts is null || !(font.FontSize > 0))
        {
            return ctx;
        }

        Text.FontMetricsInfo m = Fonts.GetMetrics(in font);
        double size = font.FontSize;
        // CSS Values 4 section 5.1.1: ch and ic are advance measures along the inline axis. In a vertical line the zero stands upright only with
        // text-orientation: upright (mixed sets it sideways), and an ideograph stands upright in mixed and upright text.
        bool vertical = Text.TextFontProvider.VerticalOrientation && font.WritingMode is WritingModeKind.VerticalRl or WritingModeKind.VerticalLr;
        float zero = vertical && font.TextOrientation == TextOrientationKind.Upright ? m.VerticalZeroAdvance : m.ZeroAdvance;
        float ideo = vertical && font.TextOrientation != TextOrientationKind.Sideways ? m.VerticalIdeographicAdvance : m.IdeographicAdvance;
        return ctx with
        {
            ExRatio = m.XHeight > 0 ? m.XHeight / size : LengthContext.Default.ExRatio,
            // CSS Values 4 section 5.1.1: when the zero's advance cannot be measured, ch is 0.5em, or 1em where the zero would stand upright.
            ChRatio = zero > 0 ? zero / size : vertical && font.TextOrientation == TextOrientationKind.Upright ? 1 : LengthContext.Default.ChRatio,
            IcRatio = ideo > 0 ? ideo / size : LengthContext.Default.IcRatio,
            CapRatio = m.CapHeight > 0 ? m.CapHeight / size : LengthContext.Default.CapRatio,
        };
    }

    /// <summary>The font ratios of a root style, for <see cref="ComputeEnvironment"/>.</summary>
    internal ComputeEnvironment WithRootFont(ComputeEnvironment env, in ComputedValues root)
    {
        LengthContext c = WithFontRatios(LengthContext.Default, in root);
        double rz = root.Zoom;
        return env with { RootFontSize = root.FontSize / rz, RootExRatio = c.ExRatio, RootCapRatio = c.CapRatio, RootChRatio = c.ChRatio, RootIcRatio = c.IcRatio, RootLineHeight = UsedLineHeight(in root) / rz };
    }

    /// <summary>Counts declarations that did not parse, in the last <see cref="Compute"/>.</summary>
    public int InvalidCount { get; private set; }

    /// <summary>The first property that did not parse in the last <see cref="Compute"/>, or null.</summary>
    public string? FirstInvalid { get; private set; }

    /// <summary>Computes one node's style.</summary>
    /// <param name="source">The declared values.</param>
    /// <param name="parent">The parent's computed values; ignored when <paramref name="hasParent"/> is false.</param>
    /// <param name="hasParent">False for the root.</param>
    /// <param name="env">Viewport and root font size.</param>
    /// <param name="isRoot">True for the document's root element (its display is blockified).</param>
    public ComputedValues Compute(DeclarationSource source, in ComputedValues parent, bool hasParent, in ComputeEnvironment env, bool isRoot)
    {
        InvalidCount = 0;
        FirstInvalid = null;
        _env = env;
        _hasParent = hasParent;
        _source = source;
        _parent = hasParent ? parent : ComputedValues.Initial;
        _r = hasParent ? InheritedFrom(in parent) : ComputedValues.Initial;
        _webkitBox = false;
        _floatLogical = 0;
        _clearLogical = 0;
        ApplyZoom(hasParent);
        _rawBorderWidth[0] = _rawBorderWidth[1] = _rawBorderWidth[2] = _rawBorderWidth[3] = 3 * _zoom;
        _parentCtx = LengthContext.Default with
        {
            // Lengths resolve against unzoomed font sizes and are scaled by the zoom afterwards (see Px).
            FontSize = _parent.FontSize / _parent.Zoom,
            RootFontSize = env.RootFontSize,
            // CSS Values 4 §6.1.2: rex, rcap, rch and ric use the root element's font, not the element's.
            RootExRatio = env.RootExRatio,
            RootCapRatio = env.RootCapRatio,
            RootChRatio = env.RootChRatio,
            RootIcRatio = env.RootIcRatio,
            RootLineHeight = env.RootLineHeight,
            // CSS Values 4 §6.1.2: scrollbars the root shows or keeps room for unconditionally come off the viewport-percentage lengths.
            ViewportWidth = Math.Max(0, env.ViewportWidth - env.RootGutterWidth),
            ViewportHeight = Math.Max(0, env.ViewportHeight - env.RootGutterHeight),
        };
        // font-size itself is computed in the parent's font, so its ex and ch come from the parent's face (CSS Values 4 §6.1.1).
        _parentCtx = WithFontRatios(_parentCtx, in _parent);
        if (_r.ContainerW >= 0 || _r.ContainerH >= 0)
        {
            // CSS Containment 3 section 4.1: cq units use the nearest ancestor container that exposes the axis, else the small viewport.
            _parentCtx = _parentCtx with
            {
                HasContainer = true,
                ContainerWidth = _r.ContainerW >= 0 ? _r.ContainerW : _parentCtx.ViewportWidth,
                ContainerHeight = _r.ContainerH >= 0 ? _r.ContainerH : _parentCtx.ViewportHeight,
            };
        }

        _ctx = _parentCtx;
        // color-scheme is resolved first because every color keyword and light-dark() below reads the used scheme (CSS Color Adjust 1 §2.2).
        Step(PropertyId.ColorScheme, hasParent);
        if (env.ForcedColors)
        {
            // CSS Color Adjust 1 §3.1: color-scheme computes to `light dark`, so the host's preferred scheme decides.
            _r.ColorScheme = ColorSchemes.Light | ColorSchemes.Dark;
        }

        _r.DarkScheme = UsedDark(_r.ColorScheme, env.PrefersDark);
        // CSS Color Adjust 1 §2.2: the initial `color` is CanvasText of the root's scheme; every other element inherits the computed value.
        if (!hasParent)
        {
            _r.Color = SystemColors.CanvasText(_r.DarkScheme, _env.Palette);
        }

        // The writing mode comes before the font: vi and vb (CSS Values 4 section 6.1.2) follow the element's own writing mode, font-size
        // included, and ch and ic depend on it and on the text orientation (section 5.1.1).
        Step(PropertyId.WritingMode, hasParent);
        Step(PropertyId.TextOrientation, hasParent);
        // cqi and cqb follow the element's own writing mode too (CSS Conditional 5, container query length units).
        _parentCtx = _parentCtx with { VerticalWritingMode = _r.WritingMode != WritingModeKind.HorizontalTb };

        _ctx = _parentCtx;
        // font-family is resolved first because the size of a generic `monospace` list depends on it (see MonospaceScale).
        Step(PropertyId.FontFamily, hasParent);
        // font-size: math reads the element's math-depth, so the math properties are resolved first.
        Step(PropertyId.MathStyle, hasParent);
        Step(PropertyId.MathDepth, hasParent);
        Step(PropertyId.FontSize, hasParent);
        // Everything after font-size resolves em against the element's own size (CSS Values 4 §6.1.1).
        // The largest size that is used, as browsers cap it: beyond it a few words make tens of thousands of pages.
        _r.FontSize = Math.Clamp(_r.FontSize, 0, MaxFontSize);
        // Absolute units (in, cm, mm, pt, pc) reach a whole size only up to the rounding of the conversion factor (0.625in is 60.00000000000001px);
        // the used line height and glyph positions are laid out on a 1/64 px grid, where that residue would shift whole lines by a step.
        double snapped = Math.Round(_r.FontSize * 64) / 64;
        if (Math.Abs(snapped - _r.FontSize) < 1e-9 * Math.Max(1, _r.FontSize))
        {
            _r.FontSize = snapped;
        }

        _ctx = _parentCtx with { FontSize = _r.FontSize / _zoom, RootFontSize = isRoot ? _r.FontSize / _zoom : _parentCtx.RootFontSize };
        Step(PropertyId.FontWeight, hasParent);
        Step(PropertyId.FontStyle, hasParent);
        Step(PropertyId.FontStretch, hasParent);
        // font-size-adjust changes the used size the ex, cap, ch and ic units measure, whatever order the declarations came in.
        Step(PropertyId.FontSizeAdjust, hasParent);
        ApplyFontRelativeRatios();
        // line-height comes right after the font because the lh unit (CSS Values 4 §6.1.2) is the element's own computed line height
        // everywhere except in line-height itself, where it is the parent's.
        _ctx = _ctx with { LineHeight = hasParent ? UsedLineHeight(in _parent) / _parent.Zoom : 0 };
        Step(PropertyId.LineHeight, hasParent);
        double ownLineHeight = UsedLineHeight(in _r) / _zoom;
        _ctx = _ctx with { LineHeight = ownLineHeight, RootLineHeight = isRoot ? ownLineHeight : _ctx.RootLineHeight };
        ApplyTheRest(hasParent);

        Finalize(isRoot);
        if (env.ForcedColors)
        {
            ApplyForcedColors(hasParent);
        }

        return _r;
    }

    // Every property the steps above have not applied, in the order of their numbers. Of the several hundred an element declares or inherits a
    // dozen or two, so a source that knows which those are is asked for no others. A zoomed element scales its initial values too, and a test
    // that has every initial value written asks for every property.
    private void ApplyTheRest(bool hasParent)
    {
        Span<ulong> candidates = stackalloc ulong[(Properties.Count + 63) / 64];
        if (_zoom != 1 || !ReferenceEquals(Unwritten, s_unwritten) || !_source.TryMarkCandidates(candidates))
        {
            for (int i = 0; i < Properties.Count; i++)
            {
                StepUnlessAppliedFirst((PropertyId)i, hasParent);
            }

            return;
        }

        for (int word = 0; word < candidates.Length; word++)
        {
            for (ulong bits = candidates[word]; bits != 0; bits &= bits - 1)
            {
                StepUnlessAppliedFirst((PropertyId)((word * 64) + System.Numerics.BitOperations.TrailingZeroCount(bits)), hasParent);
            }
        }
    }

    private void StepUnlessAppliedFirst(PropertyId id, bool hasParent)
    {
        if (id is not (PropertyId.FontFamily or PropertyId.FontSize or PropertyId.FontWeight or PropertyId.FontStyle or PropertyId.FontStretch or PropertyId.FontSizeAdjust or PropertyId.WritingMode or PropertyId.TextOrientation or PropertyId.LineHeight or PropertyId.ColorScheme or PropertyId.Zoom or PropertyId.MathStyle or PropertyId.MathDepth))
        {
            Step(id, hasParent);
        }
    }

    /// <summary>
    /// Whether <paramref name="value"/> parses for <paramref name="id"/>. Validity never depends on the element, so this runs against
    /// initial values with no parent. It reuses this instance's scratch state and is not thread-safe.
    /// </summary>
    public bool IsValid(PropertyId id, ComponentValueList value)
    {
        _resolveUrls = false;
        _env = new ComputeEnvironment(800, 600, 16);
        _hasParent = false;
        _parent = ComputedValues.Initial;
        _r = ComputedValues.Initial;
        _floatLogical = 0;
        _clearLogical = 0;
        _rawBorderWidth[0] = _rawBorderWidth[1] = _rawBorderWidth[2] = _rawBorderWidth[3] = 3;
        _parentCtx = LengthContext.Default;
        _ctx = _parentCtx;
        _zoom = 1;
        _zoomRatio = 1;
        return Apply(id, value);
    }

    /// <summary>
    /// Parses a <c>clip-path</c> value written outside any element's cascade, for a CSS shape on an SVG element that is lowered into a
    /// <c>&lt;clipPath&gt;</c>. Lengths keep their units so the caller can resolve them against the reference box.
    /// </summary>
    internal bool TryParseClipPath(string text, out ClipPathSpec spec)
    {
        spec = ClipPathSpec.None;
        if (text.Length is 0 or > MaxValueLength)
        {
            return false;
        }

        ComponentValueList list = CssTree.ParseComponentValueList(text).Values;
        if (list.IsEmpty || !IsValid(PropertyId.ClipPath, list))
        {
            return false;
        }

        spec = _r.ClipPath;
        return true;
    }

    // A property that is not inherited starts at its initial value (InheritedFrom), and the cascade answers "initial" for most of them on
    // every element, so writing that value again is time spent on nothing. Two pairs write the same computed fields, where writing the second
    // one's initial value would take back what the first declared: Step never does (baseline-shift and fit-tolerance).
    // StyleComputerInitialsTests compares with writing everything, so that a new property that shares a field is noticed.
    private static readonly bool[] s_unwritten = UnwrittenInitials();

    /// <summary>By property number, the properties whose initial value is left unwritten; a test replaces it to compare with writing all of them.</summary>
    internal bool[] Unwritten { get; set; } = s_unwritten;

    private static bool[] UnwrittenInitials()
    {
        var unwritten = new bool[Properties.Count];
        for (int i = 0; i < unwritten.Length; i++)
        {
            unwritten[i] = !Properties.IsInherited((PropertyId)i);
        }

        return unwritten;
    }

    /// <summary>Applies one property's declared value (or its absence) to the result under construction.</summary>
    private void Step(PropertyId id, bool hasParent)
    {
        ValueOrigin origin = _source.Get(id, out ComponentValueList value);
        // baseline-shift shares vertical-align's computed fields (CSS Inline 3 section 4.3), and fit-tolerance those of flow-tolerance, so
        // one that is not declared must not reset what the other just set.
        if (id is PropertyId.BaselineShift or PropertyId.FitTolerance && origin is ValueOrigin.Unset or ValueOrigin.Initial)
        {
            return;
        }

        switch (origin)
        {
            case ValueOrigin.Unset:
                if (id == PropertyId.FontSize && hasParent)
                {
                    InheritFontSize();
                }

                break;
            case ValueOrigin.Initial:
                if (_zoom == 1 && Unwritten[(int)id])
                {
                    break;
                }

                SetFromInitial(id);
                if (id == PropertyId.FontSize)
                {
                    _r.FontSizeKeyword = MediumKeyword;
                    _r.FontSizeRelative = true;
                    if (IsMonospaceOnly(_r.FontFamily))
                    {
                        _r.FontSize *= MonospaceScale;
                    }
                }

                break;
            case ValueOrigin.Inherit:
                CopyFromParent(id);
                if (id == PropertyId.FontSize)
                {
                    InheritFontSize();
                }

                break;
            default:
                _resolveUrls = true;
                _applying = id;
                if (!Apply(id, value))
                {
                    // Invalid at computed-value time: behaves as `unset` (CSS Variables 1 §3.2). Plain values the engine parses are dropped
                    // earlier, in the cascade, by StyleValidation; what gets here is a var() substitution, a property OneHtml types itself,
                    // or a value from a cascade created without the validator.
                    InvalidCount++;
                    FirstInvalid ??= Properties.NameOf(id);
                    if (Properties.IsInherited(id) && hasParent)
                    {
                        CopyFromParent(id);
                    }
                    else
                    {
                        SetFromInitial(id);
                    }
                }

                break;
        }
    }

    /// <summary>Absolute-size keyword sizes for a 16px medium (CSS Fonts 4 §2.5 leaves the table to the user agent), indexed by keyword 1 to 8.</summary>
    private static readonly double[] KeywordPx = [0, 9, 10, 13, 16, 18, 24, 32, 48];

    /// <summary>The keyword number of <c>medium</c>.</summary>
    internal const byte MediumKeyword = 4;

    /// <summary>
    /// An inherited font size. When it came from an absolute-size keyword, it is that keyword's size in the element's own family: a
    /// bare <c>monospace</c> list scales it by <see cref="MonospaceScale"/>. A size that was given as a length is inherited as is.
    /// </summary>
    private void InheritFontSize()
    {
        byte kw = _parent.FontSizeKeyword;
        _r.FontSizeKeyword = kw;
        _r.FontSizeRelative = _parent.FontSizeRelative;
        if (kw != 0)
        {
            _r.FontSize = KeywordPx[kw] * (IsMonospaceOnly(_r.FontFamily) ? MonospaceScale : 1) * _zoom;
        }
        else if (MonospaceRebase() is var rebase && rebase != 1)
        {
            _r.FontSize *= rebase;
        }
    }

    /// <summary>
    /// Browsers size a family list that is exactly the generic <c>monospace</c> from a smaller default (13px where <c>medium</c> is 16px)
    /// and keep that ratio for sizes that came from a keyword, including the default <c>medium</c>. CSS Fonts 4 §2.5 leaves the
    /// keyword table to the user agent; the ratio is what Chrome's black-box output shows (<c>docs/layout-conventions.md</c>).
    /// </summary>
    internal const double MonospaceScale = 13.0 / 16.0;

    // A size that is still relative to a keyword (a percentage or em of it) follows the family across the bare-monospace boundary, both
    // when it is inherited and when em and percentages resolve against it; a length-based size does not.
    private double MonospaceRebase()
    {
        if (!_parent.FontSizeRelative)
        {
            return 1;
        }

        bool mono = IsMonospaceOnly(_r.FontFamily);
        return mono == IsMonospaceOnly(_parent.FontFamily) ? 1 : mono ? MonospaceScale : 1 / MonospaceScale;
    }

    private static bool IsMonospaceOnly(FontFamilyList f) => f.Count == 1 && f.IsGeneric(0) && string.Equals(f[0], "monospace", StringComparison.Ordinal);

    /// <summary>
    /// The style of an anonymous box: the inherited properties of <paramref name="parent"/>, every other property initial,
    /// and the given <paramref name="display"/> (CSS2 §9.2.1.1).
    /// </summary>
    public static ComputedValues Anonymous(in ComputedValues parent, DisplayType display)
    {
        ComputedValues v = InheritedFrom(in parent);
        v.Ext.EffZoom = parent.Zoom;
        v.Display = display;
        if (v.TextAlign == TextAlignKind.MatchParent)
        {
            v.TextAlign = TextAlignKind.Start;
        }

        return v;
    }

    private static ComputedValues InheritedFrom(in ComputedValues p)
    {
        ComputedValues v = ComputedValues.Initial;
        v.Visibility = p.Visibility;
        v.ContainerW = p.OwnContainerW >= 0 ? p.OwnContainerW : p.ContainerW;
        v.ContainerH = p.OwnContainerH >= 0 ? p.OwnContainerH : p.ContainerH;
        if (p.InSkippedSubtree || p.SkipsContents)
        {
            v.InSkippedSubtree = true;
            v.Visibility = VisibilityKind.Hidden;
        }

        v.PointerEvents = p.PointerEvents;
        v.Cursor = p.Cursor;
        v.CursorUrl = p.CursorUrl;
        v.CursorHasHotspot = p.CursorHasHotspot;
        v.CursorHotspotX = p.CursorHotspotX;
        v.CursorHotspotY = p.CursorHotspotY;
        v.ScrollbarColorAuto = p.ScrollbarColorAuto;
        v.ScrollbarThumbColor = p.ScrollbarThumbColor;
        v.ScrollbarTrackColor = p.ScrollbarTrackColor;
        v.AccentColor = p.AccentColor;
        v.AccentColorAuto = p.AccentColorAuto;
        v.CaretColor = p.CaretColor;
        v.CaretColorAuto = p.CaretColorAuto;
        v.ColorScheme = p.ColorScheme;
        v.DarkScheme = p.DarkScheme;
        v.FontFamily = p.FontFamily;
        v.FontSize = p.FontSize;
        v.FontSizeKeyword = p.FontSizeKeyword;
        v.FontSizeRelative = p.FontSizeRelative;
        v.FontWeight = p.FontWeight;
        v.FontStyle = p.FontStyle;
        v.ObliqueAngle = p.ObliqueAngle;
        v.FontStretch = p.FontStretch;
        v.LineHeight = p.LineHeight;
        v.WhiteSpaceCollapse = p.WhiteSpaceCollapse;
        v.TextWrapMode = p.TextWrapMode;
        v.TextAlign = p.TextAlign;
        v.TextAlignBlocks = p.TextAlignBlocks;
        v.TextIndent = p.TextIndent;
        v.TextIndentHanging = p.TextIndentHanging;
        v.TextIndentEachLine = p.TextIndentEachLine;
        v.LetterSpacing = p.LetterSpacing;
        v.WordSpacing = p.WordSpacing;
        v.Direction = p.Direction;
        v.Color = p.Color;
        v.ListStyleType = p.ListStyleType;
        v.ListStyleTypeIsString = p.ListStyleTypeIsString;
        v.ListStylePosition = p.ListStylePosition;
        v.Quotes = p.Quotes;
        v.FontSynthesisOff = p.FontSynthesisOff;
        v.FontKerningNone = p.FontKerningNone;
        v.TextShadow = p.TextShadow;
        v.ImageRendering = p.ImageRendering;
        v.ImageOrientationNone = p.ImageOrientationNone;
        v.FontVariationSettings = p.FontVariationSettings;
        v.FontOpticalSizingNone = p.FontOpticalSizingNone;
        v.WritingMode = p.WritingMode;
        v.TextOrientation = p.TextOrientation;
        v.TextCombineUpright = p.TextCombineUpright;
        v.TextUnderlineOffset = p.TextUnderlineOffset;
        v.TextUnderlinePosition = p.TextUnderlinePosition;
        v.Ext = TextExt.Inherited(in p.Ext);
        v.ListStyleImage = p.ListStyleImage;
        v.Orphans = p.Orphans;
        v.Widows = p.Widows;
        v.PageName = p.PageName;
        v.WordBreak = p.WordBreak;
        v.TextTransform = p.TextTransform;
        v.OverflowWrap = p.OverflowWrap;
        v.LineBreak = p.LineBreak;
        v.Hyphens = p.Hyphens;
        v.TabSize = p.TabSize;
        v.TextAlignLast = p.TextAlignLast;
        v.TextJustify = p.TextJustify;
        v.BorderCollapse = p.BorderCollapse;
        v.BorderSpacingH = p.BorderSpacingH;
        v.BorderSpacingV = p.BorderSpacingV;
        v.EmptyCells = p.EmptyCells;
        v.CaptionSide = p.CaptionSide;
        return v;
    }

    // ---- inherit / initial ----

    private void CopyFromParent(PropertyId id)
    {
        CopyProperty(id, ref _r, in _parent, true);
        if (_zoomRatio != 1)
        {
            ScaleProperty(id, ref _r, _zoomRatio);
        }
    }

    private void SetFromInitial(PropertyId id)
    {
        CopyProperty(id, ref _r, in ComputedValues.Initial, false);
        if (_zoom != 1)
        {
            ScaleProperty(id, ref _r, _zoom);
        }

        if (id == PropertyId.Color)
        {
            // `color: initial` is CanvasText under the element's own used scheme (CSS Color Adjust 1 §2.2).
            _r.Color = SystemColors.CanvasText(_r.DarkScheme, _env.Palette);
        }
    }

    // CSS Color Adjust 1 §2.2: with both schemes listed the host's preference decides; with one, that one; with neither (normal, or
    // names the engine does not know) the page is light.
    private static bool UsedDark(ColorSchemes s, bool prefersDark) => (s & ColorSchemes.Dark) != 0 && ((s & ColorSchemes.Light) == 0 || prefersDark);

    /// <summary>Copies one property (all the fields that make it up) from <paramref name="s"/> to <paramref name="d"/>.</summary>
    internal void CopyProperty(PropertyId id, ref ComputedValues d, in ComputedValues s, bool fromParent)
    {
        CopyAnchorProperty(id, ref d, in s);
        switch (id)
        {
            case PropertyId.FontSize: d.FontSize = s.FontSize; break;

            // Declarations do not set overlay; only a copy between computed styles (a transition) carries it.
            case PropertyId.Overlay when !fromParent: d.TopLayerOrder = s.TopLayerOrder; break;
            case PropertyId.Overlay: break;
            case PropertyId.Display: d.Display = s.Display; break;
            case PropertyId.Position: d.Position = s.Position; break;
            case PropertyId.Float: d.Floating = s.Floating; _floatLogical = 0; break;
            case PropertyId.Clear: d.Clear = s.Clear; _clearLogical = 0; break;
            case PropertyId.BoxSizing: d.BoxSizing = s.BoxSizing; break;
            case PropertyId.Top: d.Top = s.Top; break;
            case PropertyId.Right: d.Right = s.Right; break;
            case PropertyId.Bottom: d.Bottom = s.Bottom; break;
            case PropertyId.Left: d.Left = s.Left; break;
            case PropertyId.Width: d.Width = s.Width; break;
            case PropertyId.Height: d.Height = s.Height; break;
            case PropertyId.MinWidth: d.MinWidth = s.MinWidth; break;
            case PropertyId.MinHeight: d.MinHeight = s.MinHeight; break;
            case PropertyId.MaxWidth: d.MaxWidth = s.MaxWidth; break;
            case PropertyId.MaxHeight: d.MaxHeight = s.MaxHeight; break;
            case PropertyId.AspectRatio: d.AspectRatioAuto = s.AspectRatioAuto; d.AspectRatioWidth = s.AspectRatioWidth; d.AspectRatioHeight = s.AspectRatioHeight; break;
            case PropertyId.MarginTop: d.MarginTop = s.MarginTop; break;
            case PropertyId.MarginRight: d.MarginRight = s.MarginRight; break;
            case PropertyId.MarginBottom: d.MarginBottom = s.MarginBottom; break;
            case PropertyId.MarginLeft: d.MarginLeft = s.MarginLeft; break;
            case PropertyId.PaddingTop: d.PaddingTop = s.PaddingTop; break;
            case PropertyId.PaddingRight: d.PaddingRight = s.PaddingRight; break;
            case PropertyId.PaddingBottom: d.PaddingBottom = s.PaddingBottom; break;
            case PropertyId.PaddingLeft: d.PaddingLeft = s.PaddingLeft; break;
            case PropertyId.BorderTopWidth: _rawBorderWidth[0] = fromParent ? s.SpecifiedBorderTopWidth * _zoomRatio : 3 * _zoom; break;
            case PropertyId.BorderRightWidth: _rawBorderWidth[1] = fromParent ? s.SpecifiedBorderRightWidth * _zoomRatio : 3 * _zoom; break;
            case PropertyId.BorderBottomWidth: _rawBorderWidth[2] = fromParent ? s.SpecifiedBorderBottomWidth * _zoomRatio : 3 * _zoom; break;
            case PropertyId.BorderLeftWidth: _rawBorderWidth[3] = fromParent ? s.SpecifiedBorderLeftWidth * _zoomRatio : 3 * _zoom; break;
            case PropertyId.BorderTopStyle: d.BorderTopStyle = s.BorderTopStyle; break;
            case PropertyId.BorderRightStyle: d.BorderRightStyle = s.BorderRightStyle; break;
            case PropertyId.BorderBottomStyle: d.BorderBottomStyle = s.BorderBottomStyle; break;
            case PropertyId.BorderLeftStyle: d.BorderLeftStyle = s.BorderLeftStyle; break;
            case PropertyId.BorderTopColor: d.BorderTopColor = s.BorderTopColor; break;
            case PropertyId.BorderRightColor: d.BorderRightColor = s.BorderRightColor; break;
            case PropertyId.BorderBottomColor: d.BorderBottomColor = s.BorderBottomColor; break;
            case PropertyId.BorderLeftColor: d.BorderLeftColor = s.BorderLeftColor; break;
            case PropertyId.BorderTopLeftRadius: d.BorderTopLeftRadius = s.BorderTopLeftRadius; break;
            case PropertyId.BorderTopRightRadius: d.BorderTopRightRadius = s.BorderTopRightRadius; break;
            case PropertyId.BorderBottomRightRadius: d.BorderBottomRightRadius = s.BorderBottomRightRadius; break;
            case PropertyId.BorderBottomLeftRadius: d.BorderBottomLeftRadius = s.BorderBottomLeftRadius; break;
            case PropertyId.OverflowX: d.OverflowX = s.OverflowX; d.OverflowVisibleDeclared = s.OverflowVisibleDeclared; break;
            case PropertyId.OverflowY: d.OverflowY = s.OverflowY; break;
            case PropertyId.ZIndex: d.ZIndexAuto = s.ZIndexAuto; d.ZIndex = s.ZIndex; break;
            case PropertyId.Visibility: d.Visibility = s.Visibility; break;
            case PropertyId.FontFamily: d.FontFamily = s.FontFamily; break;
            case PropertyId.FontWeight: d.FontWeight = s.FontWeight; break;
            case PropertyId.FontStyle: d.FontStyle = s.FontStyle; d.ObliqueAngle = s.ObliqueAngle; break;
            case PropertyId.FontStretch: d.FontStretch = s.FontStretch; break;
            case PropertyId.LineHeight: d.LineHeight = s.LineHeight; break;
            case PropertyId.VerticalAlign:
            case PropertyId.BaselineShift: d.VerticalAlign = s.VerticalAlign; d.VerticalAlignOffset = s.VerticalAlignOffset; break;
            case PropertyId.WhiteSpaceCollapse: d.WhiteSpaceCollapse = s.WhiteSpaceCollapse; break;
            case PropertyId.TextWrapMode: d.TextWrapMode = s.TextWrapMode; break;
            case PropertyId.TextAlign: d.TextAlign = s.TextAlign; d.TextAlignBlocks = s.TextAlignBlocks; break;
            case PropertyId.TextIndent: d.TextIndent = s.TextIndent; d.TextIndentHanging = s.TextIndentHanging; d.TextIndentEachLine = s.TextIndentEachLine; break;
            case PropertyId.LetterSpacing: d.LetterSpacing = s.LetterSpacing; d.Ext.LetterSpacingRelative = s.Ext.LetterSpacingRelative; break;
            case PropertyId.WordSpacing: d.WordSpacing = s.WordSpacing; break;
            case PropertyId.Direction: d.Direction = s.Direction; break;
            case PropertyId.UnicodeBidi: d.UnicodeBidi = s.UnicodeBidi; break;
            case PropertyId.Color: d.Color = s.Color; break;
            case PropertyId.Opacity: d.Opacity = s.Opacity; break;
            case PropertyId.BackgroundColor: d.BackgroundColor = s.BackgroundColor; break;
            case PropertyId.Content: d.Content = s.Content; d.ContentText = s.ContentText; d.ContentAlt = s.ContentAlt; d.ContentImage = s.ContentImage; break;
            case PropertyId.ListStyleType: d.ListStyleType = s.ListStyleType; d.ListStyleTypeIsString = s.ListStyleTypeIsString; break;
            case PropertyId.ListStylePosition: d.ListStylePosition = s.ListStylePosition; break;
            case PropertyId.Quotes: d.Quotes = s.Quotes; break;
            case PropertyId.FontKerning: d.FontKerningNone = s.FontKerningNone; break;
            case PropertyId.FontSynthesisWeight: d.FontSynthesisOff = (byte)((d.FontSynthesisOff & ~1) | (s.FontSynthesisOff & 1)); break;
            case PropertyId.FontSynthesisStyle: d.FontSynthesisOff = (byte)((d.FontSynthesisOff & ~10) | (s.FontSynthesisOff & 10)); break;
            case PropertyId.FontSynthesisSmallCaps: d.FontSynthesisOff = (byte)((d.FontSynthesisOff & ~4) | (s.FontSynthesisOff & 4)); break;
            case PropertyId.WordBreak: d.WordBreak = s.WordBreak; break;
            case PropertyId.TextTransform: d.TextTransform = s.TextTransform; d.Ext.TransformFlags = s.Ext.TransformFlags; break;
            case PropertyId.OverflowWrap: d.OverflowWrap = s.OverflowWrap; break;
            case PropertyId.LineBreak: d.LineBreak = s.LineBreak; break;
            case PropertyId.Hyphens: d.Hyphens = s.Hyphens; break;
            case PropertyId.TabSize: d.TabSize = s.TabSize; break;
            case PropertyId.TextAlignLast: d.TextAlignLast = s.TextAlignLast; break;
            case PropertyId.TextJustify: d.TextJustify = s.TextJustify; break;
            case PropertyId.OverflowClipMargin: d.OverflowClipMarginPx = s.OverflowClipMarginPx; d.OverflowClipMarginBox = s.OverflowClipMarginBox; break;
            default: CopyFlexProperty(id, ref d, in s, fromParent); CopyGridProperty(id, ref d, in s); CopyPaintProperty(id, ref d, in s, fromParent); CopyTableProperty(id, ref d, in s); CopyInteractionProperty(id, ref d, in s); CopyMotionProperty(id, ref d, in s); CopyEffectsProperty(id, ref d, in s); CopyGapProperty(id, ref d, in s); break;
        }
    }

    // ---- computed-value fix-ups that depend on several properties ----

    /// <summary>The width rounded down to whole device pixels, at least one when it is above 0. A width already snapped stays as it is (the small slack absorbs division rounding).</summary>
    internal static double SnapBorderWidth(double width, double dpr)
    {
        if (!(width > 0) || !(dpr > 0))
        {
            return width;
        }

        return Math.Max(1.0, Math.Floor((width * dpr) + 1e-6)) / dpr;
    }

    /// <summary>
    /// When set, border and outline widths come out as written whatever the style (no zero for a none style, no device-pixel snapping): a
    /// keyframe is computed without the element's border styles, and the widths are resolved against the element's styles when sampled.
    /// </summary>
    internal bool KeepWidthsUnresolved { get; set; }

    private void Finalize(bool isRoot)
    {
        // Containment 2 §3.2: what a content-visibility: hidden element holds stays laid out (so geometry queries answer) but is not shown,
        // whatever visibility the descendant declares.
        if (_hasParent && (_parent.InSkippedSubtree || _parent.SkipsContents))
        {
            _r.InSkippedSubtree = true;
            _r.Visibility = VisibilityKind.Hidden;
        }

        // CSS Containment 3 section 3.1: a size container has style and size containment (no layout containment), an inline-size container the
        // inline-size kind in place of size; these come on top of whatever contain says and cannot be switched off by it.
        if (_r.Ext.ContainerType != 0)
        {
            _r.Contain |= ContainParts.Style | (_r.Ext.ContainerType == 2 ? ContainParts.Size : ContainParts.InlineSize);
        }

        // CSS Backgrounds 3 §4.1: a border whose style is none or hidden has a computed width of 0.
        // The scalar column-rule values are the first item of each list; multi-column layout and its single rule read them.
        // CSS Backgrounds 4 §4.2 (line width snapping): a border width is a whole number of device pixels, rounded down, and a visible
        // border is at least one device pixel wide. It is part of the computed value, so layout sees the snapped width.
        double dpr = _env.DevicePixelRatio;
        _r.SpecifiedBorderTopWidth = SnapBorderWidth(_rawBorderWidth[0], dpr);
        _r.SpecifiedBorderRightWidth = SnapBorderWidth(_rawBorderWidth[1], dpr);
        _r.SpecifiedBorderBottomWidth = SnapBorderWidth(_rawBorderWidth[2], dpr);
        _r.SpecifiedBorderLeftWidth = SnapBorderWidth(_rawBorderWidth[3], dpr);
        if (KeepWidthsUnresolved)
        {
            _r.BorderTopWidth = _rawBorderWidth[0];
            _r.BorderRightWidth = _rawBorderWidth[1];
            _r.BorderBottomWidth = _rawBorderWidth[2];
            _r.BorderLeftWidth = _rawBorderWidth[3];
        }
        else
        {
            _r.BorderTopWidth = VisibleBorder(_r.BorderTopStyle) ? SnapBorderWidth(_rawBorderWidth[0], dpr) : 0;
            _r.BorderRightWidth = VisibleBorder(_r.BorderRightStyle) ? SnapBorderWidth(_rawBorderWidth[1], dpr) : 0;
            _r.BorderBottomWidth = VisibleBorder(_r.BorderBottomStyle) ? SnapBorderWidth(_rawBorderWidth[2], dpr) : 0;
            _r.BorderLeftWidth = VisibleBorder(_r.BorderLeftStyle) ? SnapBorderWidth(_rawBorderWidth[3], dpr) : 0;
        }

        _r.Ext.OutlineWidthDeclared = _r.OutlineWidth;

        // CSS UI 4 §4.1: an outline whose style is none has a computed width of 0.
        if (_r.OutlineStyle == BorderStyleKind.None && !_r.OutlineAuto && !KeepWidthsUnresolved)
        {
            _r.OutlineWidth = 0;
        }

        // CSS Logical 1 §3.3: inline-start / inline-end of float and clear are left or right by the element's direction.
        bool rtl = _r.Direction == DirectionKind.Rtl;
        if (_floatLogical != 0)
        {
            _r.Floating = (_floatLogical == 1) == rtl ? FloatKind.Right : FloatKind.Left;
        }

        if (_clearLogical != 0)
        {
            _r.Clear = (_clearLogical == 1) == rtl ? ClearKind.Right : ClearKind.Left;
        }

        // CSS Text 3 §7.1: match-parent computes against the parent's direction.
        if (_r.TextAlign == TextAlignKind.MatchParent)
        {
            bool parentRtl = _parent.Direction == DirectionKind.Rtl;
            _r.TextAlignBlocks = _hasParent && _parent.TextAlignBlocks;
            _r.TextAlign = !_hasParent ? TextAlignKind.Start : _parent.TextAlign switch
            {
                TextAlignKind.Start => parentRtl ? TextAlignKind.Right : TextAlignKind.Left,
                TextAlignKind.End => parentRtl ? TextAlignKind.Left : TextAlignKind.Right,
                TextAlignKind.MatchParent => TextAlignKind.Start,
                TextAlignKind.JustifyAll => TextAlignKind.Justify,
                TextAlignKind other => other,
            };
        }

        // CSS Text 3 §7.2: text-align-last: match-parent computes like text-align.
        if (_r.TextAlignLast == TextAlignLastKind.MatchParent)
        {
            bool parentRtl = _parent.Direction == DirectionKind.Rtl;
            _r.TextAlignLast = !_hasParent ? TextAlignLastKind.Start : _parent.TextAlignLast switch
            {
                TextAlignLastKind.Start => parentRtl ? TextAlignLastKind.Right : TextAlignLastKind.Left,
                TextAlignLastKind.End => parentRtl ? TextAlignLastKind.Left : TextAlignLastKind.Right,
                TextAlignLastKind.MatchParent => TextAlignLastKind.Start,
                TextAlignLastKind other => other,
            };
        }

        // CSS2 §9.7: absolute and fixed positioning force float to none, and any float or out-of-flow box,
        // and the root, has a blockified display (CSS Display 3 §2.7).
        if (_r.Position is PositionKind.Absolute or PositionKind.Fixed)
        {
            _r.Floating = FloatKind.None;
        }

        _r.DisplayWasInlineLevel = _r.Position is PositionKind.Absolute or PositionKind.Fixed && _r.Display.IsInlineLevel;
        if ((_r.Floating != FloatKind.None || _r.Position is PositionKind.Absolute or PositionKind.Fixed || isRoot) && !_r.Display.IsNone && !_r.Display.IsContents)
        {
            _r.Display = _r.Display.Blockified();
        }

        if (_webkitBox && !_r.Display.IsNone && !_r.Display.IsContents)
        {
            // Compatibility Standard §5.2: a -webkit-box that clamps its lines (an integer -webkit-line-clamp or a line-clamp over a vertical
            // -webkit-box-orient) stays the block container it parsed as, and the clamp makes it a formatting context root; any other
            // -webkit-box lays its children out like a flex container.
            bool legacyClamp = _r.Ext.BoxOrientVertical && _r.Ext.Continue is 2 or 3;
            if (!legacyClamp)
            {
                _r.Display = new DisplayType(_r.Display.Outside, InnerDisplay.Flex);
                // -webkit-box-align is the legacy box's cross-axis alignment, and its children's align-self does not apply (Compatibility
                // Standard section 3.4.2).
                _r.Ext.LegacyBox = true;
                _r.AlignItems = _r.Ext.BoxAlign switch { 1 => AlignKind.FlexStart, 2 => AlignKind.Center, 3 => AlignKind.FlexEnd, 4 => AlignKind.Baseline, _ => AlignKind.Stretch };
                _r.AlignItemsOverflow = AlignOverflowKind.Default;
                // The legacy box never wraps its children onto lines, whatever flex-wrap says (Compatibility Standard section 3.4).
                _r.FlexWrap = FlexWrapKind.NoWrap;
                // -webkit-box-orient is the legacy box's axis (Compatibility Standard section 3.4.4); only a legacy box reads it.
                if (_r.Ext.BoxOrientVertical)
                {
                    _r.FlexDirection = FlexDirectionKind.Column;
                }
            }
            else if (_r.Display.Outside == OuterDisplay.Inline)
            {
                // -webkit-inline-box: an inline-level block container, as inline-block.
                _r.Display = new DisplayType(OuterDisplay.Inline, InnerDisplay.FlowRoot);
            }
        }

        // CSS Overflow 3 §2: overflow applies to block containers, flex containers and grid containers, so rows, row groups and columns
        // ignore it (a table cell is a block container and keeps it).
        if (_r.Display.Outside == OuterDisplay.TableInternal && _r.Display.Inside is InnerDisplay.TableRow or InnerDisplay.TableRowGroup or InnerDisplay.TableHeaderGroup
            or InnerDisplay.TableFooterGroup or InnerDisplay.TableColumn or InnerDisplay.TableColumnGroup)
        {
            _r.OverflowX = OverflowKind.Visible;
            _r.OverflowY = OverflowKind.Visible;
        }

        // CSS Overflow 4 §3.1: visible cannot be combined with a scrolling value on the other axis and computes to auto.
        // clip stays clip: the box is then a single-axis scroll container whose clip axis never scrolls.
        bool xScroll = _r.OverflowX is not (OverflowKind.Visible or OverflowKind.Clip);
        bool yScroll = _r.OverflowY is not (OverflowKind.Visible or OverflowKind.Clip);
        if (xScroll != yScroll)
        {
            if (xScroll)
            {
                if (_r.OverflowY == OverflowKind.Visible)
                {
                    _r.OverflowY = OverflowKind.Auto;
                }
            }
            else
            {
                if (_r.OverflowX == OverflowKind.Visible)
                {
                    _r.OverflowX = OverflowKind.Auto;
                }
            }
        }
    }

    internal static bool VisibleBorder(BorderStyleKind s) => s is not (BorderStyleKind.None or BorderStyleKind.Hidden);

    private void Invalid(PropertyId id)
    {
        InvalidCount++;
        FirstInvalid ??= Properties.NameOf(id);
    }
}
