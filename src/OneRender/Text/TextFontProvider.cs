using OneFont;
using OneRender.Layout;
using OneRender.Style;

namespace OneRender.Text;

/// <summary>
/// The engine's <see cref="IFontProvider"/>: converts computed values to <see cref="FontRequest"/>s (cached per distinct
/// font properties), matches them with a <see cref="FontCatalog"/> and shapes through a <see cref="TextShaper"/>.
/// After the first use of a style, <see cref="Resolve"/>, <see cref="Shape"/> (cache hit) and <see cref="GetMetrics"/> allocate nothing.
/// Not thread-safe.
/// </summary>
public sealed class TextFontProvider : IFontProvider
{
    /// <summary>The most distinct font property sets remembered; past it the table is cleared and rebuilt on demand.</summary>
    public const int MaxRequests = 4096;

    private readonly Dictionary<RequestKey, FontRequest> _requests = new();

    /// <summary>Creates a provider with its own shaper over <paramref name="catalog"/>.</summary>
    /// <param name="catalog">The faces. Add the default fonts, <c>@font-face</c> rules and a resolver to it before layout.</param>
    /// <param name="cacheCapacity">Capacity of the shaped-run cache (see <see cref="TextShaper"/>). Default 4096.</param>
    /// <exception cref="ArgumentNullException"><paramref name="catalog"/> is null.</exception>
    public TextFontProvider(FontCatalog catalog, int cacheCapacity = 4096)
    {
        ArgumentNullException.ThrowIfNull(catalog);
        Catalog = catalog;
        Shaper = new TextShaper(catalog, cacheCapacity);
    }

    /// <inheritdoc/>
    public FontCatalog Catalog { get; }

    // Fonts for a document nested in one that uses this provider (see FontCatalog.ForNestedDocument).
    internal static TextFontProvider ForNestedDocument(Layout.IFontProvider outer) =>
        new(outer.Catalog.ForNestedDocument()) { Hyphenator = (outer as TextFontProvider)?.Hyphenator };

    /// <summary>
    /// The hyphenator that finds the break points of words under <c>hyphens: auto</c>. Null (the default) uses <see cref="PatternHyphenator.BuiltIn"/>, which
    /// serves the languages listed in <c>docs/text.md</c>; text in another language, or with none, is not hyphenated automatically. Set it before layout.
    /// </summary>
    public IHyphenator? Hyphenator { get; set; }

    /// <summary>The shaper behind <see cref="Shape"/>; use it for <see cref="TextShaper.ShapeInto(ShapedText, System.ReadOnlySpan{char}, FontRequest, bool, VerticalTextMode)"/> into retained buffers.</summary>
    public TextShaper Shaper { get; }

    private static readonly FontFeatureSettings NoKerning = new([], KerningMode.None);

    /// <summary>
    /// The request for a style: <c>font-family</c> (generic keywords as generics), weight, style, oblique angle, stretch and size.
    /// A <c>font-size</c> of 0 or less is raised to 0.001 px, since a request needs a positive size; weight is clamped to 1..1000.
    /// Equal font properties return the same object.
    /// </summary>
    /// <param name="style">The computed values.</param>
    /// <returns>The cached request.</returns>
    public FontRequest GetRequest(in ComputedValues style)
    {
        // font-language-override names the language system itself; without it the content language of the text (the lang attribute) picks the
        // font's language-specific forms (CSS Fonts 4 §6.12, font-language-override: normal).
        string? language = style.Ext.LanguageOverride ?? (string.IsNullOrEmpty(ContentLanguage) ? null : ContentLanguage);
        var key = new RequestKey(style.FontFamily, style.FontWeight, style.FontStyle, style.ObliqueAngle, style.FontStretch, style.FontSize, style.FontVariationSettings, style.FontOpticalSizingNone, style.FontSynthesisOff, style.FontKerningNone, style.Ext.Features, Spaced(in style), style.Ext.FontSizeAdjust, style.Ext.FontSizeAdjustMetric, language, style.Ext.Features?.Get(FontFeatureSet.Alternates) is null ? null : Catalog.FeatureValues);
        if (_requests.TryGetValue(key, out FontRequest? hit))
        {
            return hit;
        }

        if (_requests.Count >= MaxRequests)
        {
            _requests.Clear();
        }

        FontFamilyList list = style.FontFamily ?? FontFamilyList.Default;
        // CSS Fonts 4 section 5.1: when no listed family is available the user agent's default font is used, and that is a serif. A list
        // without a generic family therefore ends in one; script fallback for characters the list lacks still walks the catalog's defaults.
        bool hasGeneric = false;
        for (int i = 0; i < list.Count; i++)
        {
            if (list.IsGeneric(i) && FontFamilyName.GenericFromKeyword(list[i]) != GenericFamily.None)
            {
                hasGeneric = true;
                break;
            }
        }

        var names = new FontFamilyName[hasGeneric ? list.Count : list.Count + 1];
        var family0 = new string[list.Count];
        for (int i = 0; i < list.Count; i++)
        {
            GenericFamily g = list.IsGeneric(i) ? FontFamilyName.GenericFromKeyword(list[i]) : GenericFamily.None;
            family0[i] = list[i];
            names[i] = g != GenericFamily.None ? FontFamilyName.OfGeneric(g) : new FontFamilyName(list[i]);
        }

        if (!hasGeneric)
        {
            names[list.Count] = FontFamilyName.OfGeneric(GenericFamily.Serif);
        }

        // A size or stretch beyond what a float holds (or one that rounds to 0) would be rejected by the request; clamp it first.
        double size = style.FontSize > 0 && double.IsFinite(style.FontSize) ? Math.Clamp(style.FontSize, 0.001, 1_000_000) : style.FontSize > 0 ? 1_000_000 : 0.001;
        // Browsers shape and measure at the size cut down to 1/64 px (14.4px text is as wide as 14.390625px text), which decides where lines
        // break when one only just fits.
        double grid = Math.Floor((float)size * 64.0) / 64;
        size = grid > 0 ? grid : size;
        double weight = double.IsNaN(style.FontWeight) ? 400 : Math.Clamp(style.FontWeight, 1, 1000);
        double stretch = style.FontStretch > 0 && double.IsFinite(style.FontStretch) ? Math.Clamp(style.FontStretch, 0.01, 10_000) : 100;
        double angle = double.IsNaN(style.ObliqueAngle) ? 14 : Math.Clamp(style.ObliqueAngle, -90, 90);
        var request = new FontRequest(names, (float)size, (float)weight, style.FontStyle, (float)angle, (float)stretch, (FontSynthesis.All & ~(((style.FontSynthesisOff & 1) != 0 ? FontSynthesis.Weight : FontSynthesis.None) | ((style.FontSynthesisOff & 2) != 0 ? FontSynthesis.Style : FontSynthesis.None))) | ((style.FontSynthesisOff & 8) != 0 && (style.FontSynthesisOff & 2) == 0 ? FontSynthesis.ObliqueOnly : FontSynthesis.None), Features(in style, style.FontKerningNone, Spaced(in style), Catalog.FeatureValues, family0), language, style.FontVariationSettings, !style.FontOpticalSizingNone);
        if (style.Ext.FontSizeAdjust != 0 && style.FontSize > 0)
        {
            request = request.WithAdjust(style.Ext.FontSizeAdjust < 0 ? -1f : Math.Max((float)style.Ext.FontSizeAdjust, float.Epsilon), (byte)Math.Min(style.Ext.FontSizeAdjustMetric, (byte)3));
        }

        _requests[key] = request;
        return request;
    }

    // CSS Text 3 section 7.3 and 8.4.1: when letter-spacing is not zero, or justification may add space between any two letters, the optional
    // ligatures are not used.
    internal static bool Spaced(in ComputedValues style) =>
        style.LetterSpacing is { Kind: not LengthKind.Normal, Value: not 0 }
        || (style.TextJustify == TextJustifyKind.InterCharacter && (style.TextAlign == TextAlignKind.Justify || style.TextAlignLast == TextAlignLastKind.Justify));

    private static FontFeatureSettings? Features(in ComputedValues style, bool kerningNone, bool spaced, FontFeatureValues? values, string[] families)
    {
        if (style.Ext.Features is { } set)
        {
            return set.Resolve(kerningNone, spaced, values, families);
        }

        return spaced ? FontFeatureSet.Empty.Resolve(kerningNone, true) : kerningNone ? NoKerning : null;
    }

    /// <inheritdoc/>
    public ResolvedFontList Resolve(in ComputedValues style) => Catalog.Resolve(GetRequest(in style));

    // Upright and mixed orientation in vertical lines is built but not yet on: it loses css-writing-modes tests (see the notes in the repo history).
    internal const bool VerticalOrientation = true;

    /// <summary>
    /// The content language (a BCP 47 tag from the <c>lang</c> attribute) of the text about to be shaped, or null. The inline layout sets it around
    /// each shaping call; it applies only when <c>font-language-override</c> is <c>normal</c>.
    /// </summary>
    internal string? ContentLanguage { get; set; }

    /// <inheritdoc/>
    public ShapedText Shape(ReadOnlySpan<char> text, in ComputedValues style, bool rightToLeft = false)
    {
        FontRequest request = GetRequest(in style);
        // The own frame, not the declared mode: the one-em cell of combined text is horizontal inside a vertical line.
        VerticalTextMode vertical = VerticalOrientation && style.OwnFrame is Style.FlowFrame.VerticalRl or Style.FlowFrame.VerticalLr && style.WritingMode is Style.WritingModeKind.VerticalRl or Style.WritingModeKind.VerticalLr
            ? style.TextOrientation switch { Style.TextOrientationKind.Upright => VerticalTextMode.Upright, Style.TextOrientationKind.Mixed => VerticalTextMode.Mixed, _ => VerticalTextMode.None }
            : VerticalTextMode.None;
        ShapedText shaped = Shaper.Shape(text, request, rightToLeft, vertical);
        if (!(style.FontSize > 0))
        {
            shaped.ZeroAdvances();
        }
        else if (style.Ext.Features?.Get(FontFeatureSet.Position) is { } position && !style.Ext.NoPositionSynthesis)
        {
            shaped = SynthesizePosition(text, in style, request, shaped, position.Equals("sub", StringComparison.OrdinalIgnoreCase), rightToLeft);
        }
        else if (!rightToLeft && style.Ext.Features?.Get(FontFeatureSet.Caps) is { } caps && IsSmallCapsKeyword(caps) && (style.FontSynthesisOff & 4) == 0)
        {
            shaped = SynthesizeSmallCaps(text, in style, request, shaped, caps.StartsWith("all-", StringComparison.OrdinalIgnoreCase), caps.Equals("unicase", StringComparison.OrdinalIgnoreCase));
        }

        return shaped;
    }

    // CSS Fonts 4 section 6.3 (font-variant-position): where the font has no subscript or superscript glyph for some character of the run, the
    // whole run is synthesized from the ordinary glyphs, drawn smaller and shifted. A font that has a glyph for every character is used as it is.
    private ShapedText SynthesizePosition(ReadOnlySpan<char> text, in ComputedValues style, FontRequest request, ShapedText shaped, bool sub, bool rightToLeft)
    {
        ComputedValues plainStyle = style;
        plainStyle.Ext.Features = style.Ext.Features!.With(FontFeatureSet.Position, null);
        FontRequest plainRequest = GetRequest(in plainStyle);
        ShapedText plain = Shaper.Shape(text, plainRequest, rightToLeft);
        ReadOnlySpan<int> a = shaped.GlyphIds, b = plain.GlyphIds;
        if (a.Length == 0 || a.Length != b.Length)
        {
            return shaped; // nothing to draw, or the font replaced glyphs one to many: it has its own forms
        }

        bool lacking = false;
        for (int i = 0; i < a.Length && !lacking; i++)
        {
            lacking = a[i] == b[i];
        }

        if (!lacking)
        {
            return shaped;
        }

        // Proportions (the specification leaves them open): 0.7 of the size, raised by 0.35 em or lowered by 0.14 em.
        float size = request.Size;
        var run = new ShapedText();
        Shaper.ShapeInto(run, text, plainRequest.WithSize(size * 0.7f), rightToLeft);
        run.ShiftY(sub ? size * 0.14f : -size * 0.35f);
        return run;
    }

    private static bool IsSmallCapsKeyword(string caps) =>
        caps.Equals("small-caps", StringComparison.OrdinalIgnoreCase) || caps.Equals("all-small-caps", StringComparison.OrdinalIgnoreCase)
        || caps.Equals("petite-caps", StringComparison.OrdinalIgnoreCase) || caps.Equals("all-petite-caps", StringComparison.OrdinalIgnoreCase)
        || caps.Equals("unicase", StringComparison.OrdinalIgnoreCase);

    // The size of synthesized small capitals relative to the font size (the specification leaves it to the user agent).
    private const float SmallCapsScale = 0.7f;

    // CSS Fonts 4 section 6.5 (font-variant-caps, "Synthesized small caps"): where the font has no small-capital glyphs for the lowercase letters
    // of the run, they are drawn as capital letters scaled down; with the all- keywords every character of the run is drawn scaled, spaces
    // and punctuation too, as Chrome does. Uppercase mapping is done one character to one character, so a character whose capital is longer
    // (the sharp s) stays as it is. With unicase (section 6.5) every character that is not a lowercase letter is the scaled one and the lowercase letters stay as they are.
    private ShapedText SynthesizeSmallCaps(ReadOnlySpan<char> text, in ComputedValues style, FontRequest request, ShapedText shaped, bool all, bool unicase)
    {
        ComputedValues plainStyle = style;
        plainStyle.Ext.Features = style.Ext.Features!.With(FontFeatureSet.Caps, null);
        FontRequest plainRequest = GetRequest(in plainStyle);
        ShapedText plain = Shaper.Shape(text, plainRequest, false);
        ReadOnlySpan<int> a = shaped.GlyphIds, b = plain.GlyphIds;
        bool anyLower = false, lacking = false;
        if (a.Length != b.Length)
        {
            return shaped; // the font substitutes glyphs many to one: it has its own forms
        }

        for (int i = 0; i < text.Length; i++)
        {
            if (IsSmall(text[i], all, unicase))
            {
                anyLower = true;
            }
        }

        if (!anyLower)
        {
            return shaped;
        }

        // A font that changes any glyph for the feature has small caps of its own (it may have them for only some letters).
        lacking = true;
        for (int i = 0; i < a.Length && lacking; i++)
        {
            lacking = a[i] == b[i];
        }

        if (!lacking)
        {
            return shaped;
        }

        float size = request.Size;
        var result = new ShapedText();
        result.Begin(text, size, false);
        var part = new ShapedText();
        char[] buffer = new char[text.Length];
        int start = 0;
        while (start < text.Length)
        {
            bool small = IsSmall(text[start], all, unicase);
            int end = start + 1;
            while (end < text.Length && IsSmall(text[end], all, unicase) == small)
            {
                end++;
            }

            for (int i = start; i < end; i++)
            {
                buffer[i - start] = small && !unicase && IsLowerWithCapital(text[i], out char upper) ? upper : text[i];
            }

            Shaper.ShapeInto(part, buffer.AsSpan(0, end - start), small ? plainRequest.WithSize(size * SmallCapsScale) : plainRequest, false);
            result.AppendFrom(part, start, small ? SmallCapsScale : 1f);
            start = end;
        }

        result.Finish(false);
        return result;
    }

    // Unicase draws everything that is not a lowercase letter scaled down, digits, spaces and punctuation included (Chrome 156 does).
    private static bool IsSmall(char c, bool all, bool unicase) => unicase ? !char.IsLower(c) : all || IsLowerWithCapital(c, out _);

    private static bool IsLowerWithCapital(char c, out char upper)
    {
        upper = char.ToUpperInvariant(c);
        return upper != c && char.IsLower(c);
    }

    /// <inheritdoc/>
    public FontMetricsInfo GetMetrics(in ComputedValues style) => Resolve(in style).GetMetrics((float)GetRequest(in style).Size);

    private readonly struct RequestKey(FontFamilyList? families, double weight, FontStyleKind style, double angle, double stretch, double size, FontVariationSettings? variations, bool opticalNone, byte synthesisOff, bool kerningNone, FontFeatureSet? features, bool spaced, double adjust, byte adjustMetric, string? language, FontFeatureValues? values) : IEquatable<RequestKey>
    {
        private readonly FontFamilyList? _families = families;
        private readonly double _weight = weight;
        private readonly double _angle = angle;
        private readonly double _stretch = stretch;
        private readonly double _size = size;
        private readonly FontStyleKind _style = style;
        private readonly FontVariationSettings? _variations = variations;
        private readonly bool _opticalNone = opticalNone;
        private readonly byte _synthesisOff = synthesisOff;
        private readonly bool _kerningNone = kerningNone;
        private readonly FontFeatureSet? _features = features;
        private readonly bool _spaced = spaced;
        private readonly double _adjust = adjust;
        private readonly byte _adjustMetric = adjustMetric;
        private readonly string? _language = language;
        private readonly FontFeatureValues? _values = values;

        public bool Equals(RequestKey o) =>
            (ReferenceEquals(_families, o._families) || (_families is not null && _families.Equals(o._families)))
            && _weight.Equals(o._weight) && _style == o._style && _angle.Equals(o._angle) && _stretch.Equals(o._stretch) && _size.Equals(o._size)
            && _opticalNone == o._opticalNone && _synthesisOff == o._synthesisOff && _kerningNone == o._kerningNone && Equals(_variations, o._variations) && Equals(_features, o._features) && _spaced == o._spaced && _adjust.Equals(o._adjust) && _adjustMetric == o._adjustMetric && string.Equals(_language, o._language, StringComparison.Ordinal) && ReferenceEquals(_values, o._values);

        public override bool Equals(object? obj) => obj is RequestKey k && Equals(k);

        public override int GetHashCode() => HashCode.Combine(_families?.GetHashCode() ?? 0, _weight, (int)_style, _angle, _stretch, _size, _variations, HashCode.Combine(_opticalNone, _synthesisOff, _kerningNone, _features, _spaced, _adjust, _adjustMetric, _language));
    }
}
