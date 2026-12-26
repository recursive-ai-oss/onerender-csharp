using OneRender.Style;
using OneFont;

namespace OneRender.Text;

/// <summary>Which font measurement <c>font-size-adjust</c> compares (CSS Fonts 5, <c>font-size-adjust</c>).</summary>
public enum FontSizeAdjustMetric : byte
{
    /// <summary>The x-height (<c>ex-height</c>, the default metric).</summary>
    ExHeight,

    /// <summary>The cap height.</summary>
    CapHeight,

    /// <summary>The advance of the digit zero (<c>ch-width</c>).</summary>
    ChWidth,

    /// <summary>The advance of the water ideograph U+6C34 (<c>ic-width</c>).</summary>
    IcWidth,
}

/// <summary>
/// The measurements line layout needs from a face at one size, in CSS pixels. Vertical values are distances from the alphabetic
/// baseline, positive in the direction named. Computed from the font's own tables, or from the <c>@font-face</c> override
/// descriptors when the rule gave them.
/// </summary>
/// <remarks>
/// <see cref="Ascent"/>, <see cref="Descent"/> and <see cref="LineGap"/> come from the horizontal header, or from the OS/2
/// typographic metrics when the font sets USE_TYPO_METRICS or has no horizontal header values, or from the Windows metrics as
/// the last resort (CSS Inline 3, "Metrics from the font"). They are not rounded: a layout that wants whole pixels rounds them.
/// </remarks>
public readonly struct FontMetricsInfo
{
    internal FontMetricsInfo(float size, float ascent, float descent, float lineGap, float xHeight, float capHeight, float underlinePosition, float underlineThickness, float strikeoutPosition, float strikeoutThickness, float zeroAdvance, float ideographicAdvance, float verticalZeroAdvance = 0, float verticalIdeographicAdvance = 0)
    {
        VerticalZeroAdvance = verticalZeroAdvance;
        VerticalIdeographicAdvance = verticalIdeographicAdvance;
        Size = size;
        Ascent = ascent;
        Descent = descent;
        LineGap = lineGap;
        XHeight = xHeight;
        CapHeight = capHeight;
        UnderlinePosition = underlinePosition;
        UnderlineThickness = underlineThickness;
        StrikeoutPosition = strikeoutPosition;
        StrikeoutThickness = strikeoutThickness;
        ZeroAdvance = zeroAdvance;
        IdeographicAdvance = ideographicAdvance;
    }

    /// <summary>The font size the values are scaled to.</summary>
    public float Size { get; }

    /// <summary>The distance from the baseline up to the top of the face's line box. Positive.</summary>
    public float Ascent { get; }

    /// <summary>The distance from the baseline down to the bottom of the face's line box. Positive.</summary>
    public float Descent { get; }

    /// <summary>The extra space the font asks for between lines (<c>line-height: normal</c> adds it). Not negative.</summary>
    public float LineGap { get; }

    /// <summary>The height of a lower-case x above the baseline. Measured from the glyph when the font does not say.</summary>
    public float XHeight { get; }

    /// <summary>The height of a capital H above the baseline. Measured from the glyph when the font does not say.</summary>
    public float CapHeight { get; }

    /// <summary>The distance from the baseline down to the center of the underline. Positive below the baseline.</summary>
    public float UnderlinePosition { get; }

    /// <summary>The thickness of the underline.</summary>
    public float UnderlineThickness { get; }

    /// <summary>The distance from the baseline up to the center of the strikethrough. Positive above the baseline.</summary>
    public float StrikeoutPosition { get; }

    /// <summary>The thickness of the strikethrough.</summary>
    public float StrikeoutThickness { get; }

    /// <summary>The advance of the digit zero, the <c>ch</c> unit. 0 when the face has no zero glyph.</summary>
    public float ZeroAdvance { get; }

    /// <summary>The advance of the water ideograph U+6C34, the <c>ic</c> unit. 0 when the face has no such glyph.</summary>
    public float IdeographicAdvance { get; }

    /// <summary>The distance the digit zero takes along a vertical line when it stands upright (its vertical advance; ascent plus descent for a face without vertical metrics): the <c>ch</c> unit of upright vertical text.</summary>
    public float VerticalZeroAdvance { get; }

    /// <summary>The vertical advance of U+6C34: the <c>ic</c> unit in vertical text, where ideographs stand upright.</summary>
    public float VerticalIdeographicAdvance { get; }

    /// <summary>Ascent plus descent plus line gap: the content height <c>line-height: normal</c> uses.</summary>
    public float NormalLineHeight => Ascent + Descent + LineGap;

    /// <summary>The measurement for a <c>font-size-adjust</c> metric.</summary>
    /// <param name="metric">Which measurement.</param>
    /// <returns>The value in pixels at <see cref="Size"/>; 0 when the face lacks it.</returns>
    public float Measure(FontSizeAdjustMetric metric) => metric switch
    {
        FontSizeAdjustMetric.CapHeight => CapHeight,
        FontSizeAdjustMetric.ChWidth => ZeroAdvance,
        FontSizeAdjustMetric.IcWidth => IdeographicAdvance,
        _ => XHeight,
    };

    /// <summary>
    /// The size to use for <c>font-size-adjust: &lt;metric&gt; &lt;adjust&gt;</c>: the specified size times the adjust value divided by the
    /// face's aspect value (its measurement divided by its size). Returns <paramref name="size"/> when the face has no such measurement.
    /// </summary>
    /// <param name="metric">The metric named by the property.</param>
    /// <param name="adjust">The number from the property (for example 0.5).</param>
    /// <param name="size">The specified font size.</param>
    /// <returns>The adjusted size in pixels.</returns>
    public float AdjustedSize(FontSizeAdjustMetric metric, float adjust, float size)
    {
        float m = Measure(metric);
        if (!(m > 0) || !(Size > 0) || !(adjust > 0))
        {
            return size;
        }

        return size * adjust / (m / Size);
    }
}

/// <summary>
/// A face chosen for a request: the font, plus what the paint step has to fake because the family lacked the exact face
/// (synthetic bold and slant, CSS Fonts 4 §5.2 and the <c>font-synthesis</c> property).
/// </summary>
public sealed class ResolvedFace
{
    private readonly FontFace? _instance;
    private readonly FontRequest? _request;
    private FontMetricsBase? _instanceMetrics;
    private VariationPlan? _plan;
    private bool _planned;
    private float _lastKey = float.NaN;
    private ResolvedFace? _lastInstance;
    private Dictionary<float, ResolvedFace>? _instances;

    internal ResolvedFace(FaceEntry entry, bool syntheticBold, bool syntheticItalic, float slant, FontRequest? request = null, FontFace? instance = null)
    {
        _request = request;
        _instance = instance;
        Entry = entry;
        _syntheticBold = syntheticBold;
        SyntheticItalic = syntheticItalic;
        SyntheticSlant = syntheticItalic ? slant : 0;
    }

    internal FaceEntry Entry { get; }

    /// <summary>The font. Never null for a face that appears in a <see cref="ShapedText"/>.</summary>
    /// <remarks>For the face of a shaped segment of a variable font, the instance the request's weight, stretch, style, optical size and <c>font-variation-settings</c> chose.</remarks>
    public FontFace Face => _instance ?? Entry.Face ?? throw new InvalidOperationException("The face has not been loaded.");

    /// <summary>The family name the face was registered under.</summary>
    public string FamilyName => Entry.Family;

    /// <summary>A number that identifies the face within its collection; stable for the life of the collection.</summary>
    public int FaceId => Entry.Id;

    /// <summary>The weight range the face declares (for a plain font, its single weight).</summary>
    public (float Min, float Max) WeightRange => (Entry.WeightMin, Entry.WeightMax);

    /// <summary>True when the request asked for bold and the face is lighter: the painter should embolden the outlines.</summary>
    /// <remarks>
    /// Not when the file is bold itself (a bold web font declared without a weight is not emboldened twice, CSS Fonts 4 §5.2.1) or has a
    /// weight axis that the rule leaves to the font (an out-of-range weight is clamped to the axis, CSS Fonts 4 §5.2 and the resolution of csswg-drafts issue 7999).
    /// </remarks>
    public bool SyntheticBold => _syntheticBold && !(Entry.Face is { } f && (f.IsBold || f.Weight >= 600 || (Entry.WeightAuto && HasWeightAxis(f))));

    private readonly bool _syntheticBold;

    private static bool HasWeightAxis(FontFace f)
    {
        if (!f.IsVariable)
        {
            return false;
        }

        for (int i = 0; i < f.Axes.Count; i++)
        {
            if (f.Axes[i].Tag == "wght")
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>True when the request asked for italic or oblique and the face is upright: the painter should shear the outlines.</summary>
    public bool SyntheticItalic { get; }

    /// <summary>The shear angle in degrees to the right when <see cref="SyntheticItalic"/>; otherwise 0.</summary>
    public float SyntheticSlant { get; }

    /// <summary>The <c>size-adjust</c> factor applied to glyphs and metrics (1 for fonts not from <c>@font-face</c>).</summary>
    public float SizeAdjust => Entry.SizeAdjust;

    /// <summary>The <c>font-display</c> value of the <c>@font-face</c> rule; recorded only.</summary>
    public FontDisplay Display => Entry.Display;

    /// <summary>Whether the face came from an <c>@font-face</c> rule.</summary>
    public bool IsWebFont => Entry.Origin == FaceOrigin.WebFont;

    /// <summary>The face's measurements at a size.</summary>
    /// <param name="size">The font size in CSS pixels.</param>
    /// <returns>The scaled metrics.</returns>
    public FontMetricsInfo GetMetrics(float size)
    {
        ResolvedFace at = At(size);
        return at._instance is null ? Entry.GetMetrics(size) : Entry.GetMetrics(size, at._instance, ref at._instanceMetrics);
    }

    /// <summary>
    /// The face to shape and draw with at a font size (CSS Fonts 4 §2.2 to §2.4, §7.1, §7.2): for a variable font, the instance whose axes
    /// follow the request; otherwise this face. Instances are made once and then looked up, so asking again allocates nothing.
    /// </summary>
    /// <param name="size">The font size in CSS pixels.</param>
    /// <returns>This face, or the instance's face with the same family, id and size adjustment.</returns>
    public ResolvedFace At(float size)
    {
        try
        {
            return AtCore(size);
        }
        catch (FontFormatException)
        {
            // Damaged variation tables: the face stays at its default instance.
            _plan = null;
            _planned = true;
            return this;
        }
    }

    private ResolvedFace AtCore(float size)
    {
        if (_request is null || _instance is not null || Entry.Face is not { IsVariable: true } baseFace)
        {
            return this;
        }

        if (!_planned)
        {
            _plan = VariationPlan.Make(Entry, _request, baseFace);
            _planned = true;
        }

        if (_plan is null)
        {
            return this;
        }

        float key = _plan.KeyFor(size);
        if (key == _lastKey && _lastInstance is not null)
        {
            return _lastInstance;
        }

        _instances ??= new Dictionary<float, ResolvedFace>();
        if (!_instances.TryGetValue(key, out ResolvedFace? made))
        {
            if (_instances.Count >= MaxInstances)
            {
                _instances.Clear();
            }

            made = _plan.Make(this, Entry, baseFace, key);
            _instances[key] = made;
        }

        _lastKey = key;
        _lastInstance = made;
        return made;
    }

    private const int MaxInstances = 64;

    // The same choice made by the same request, over an instance's outlines. Weight and slant the axes provide are not faked again.
    internal ResolvedFace WithInstance(FontFace instance, bool italicFromAxis) =>
        new(Entry, _syntheticBold, SyntheticItalic && !italicFromAxis, _request?.SyntheticSlant ?? SyntheticSlant, _request, instance) { Wait = Wait };

    // The pending faces the text set in this one waits for; null for none.
    internal FontWait? Wait { get; private init; }

    private Dictionary<FontWait, ResolvedFace>? _waiting;

    internal ResolvedFace Waiting(FontWait wait)
    {
        _waiting ??= [];
        if (!_waiting.TryGetValue(wait, out ResolvedFace? face))
        {
            face = new ResolvedFace(Entry, _syntheticBold, SyntheticItalic, SyntheticSlant, _request, _instance) { Wait = wait };
            _waiting[wait] = face;
        }

        return face;
    }
}

/// <summary>
/// The faces that match one <see cref="FontRequest"/> (ignoring size), in order of preference, ready for per-character
/// fallback. Obtained from <see cref="FontCatalog.Resolve"/>; equal requests give the same object until the collection
/// changes.
/// </summary>
public sealed class ResolvedFontList
{
    internal ResolvedFontList(FontCatalog owner, FontRequest request, FontSlot[] slots, int listedSlots, int id)
    {
        ListedSlots = listedSlots;
        Owner = owner;
        Request = request;
        Slots = slots;
        Id = id;
        Options = request.Features.Features.Length == 0 && request.Features.Kerning == KerningMode.Normal && request.Language is null
            ? null
            : BuildOptions(request);
    }

    internal FontCatalog Owner { get; }

    internal FontRequest Request { get; }

    internal FontSlot[] Slots { get; }

    internal int Id { get; }

    // The first slots come from the request's own family list; the rest are the default faces.
    internal int ListedSlots { get; }

    internal ShapingOptions? Options { get; }

    /// <summary>
    /// True when a font file turned out to be unusable after this list was made. The list still works (the bad face is skipped),
    /// but <see cref="FontCatalog.Resolve"/> now returns a fresh list that matches without the bad face.
    /// </summary>
    public bool IsStale { get; internal set; }

    private Dictionary<FaceEntry, ResolvedFace>? _installed;

    // A fallback face of the host's as this request uses it: emboldened, slanted or set on its axes as a listed face would be. A colour
    // font's pictures are left as they are.
    internal ResolvedFace Installed(FaceEntry entry)
    {
        _installed ??= [];
        if (!_installed.TryGetValue(entry, out ResolvedFace? face))
        {
            face = new ResolvedFace(entry, false, false, 0);
            if (!TextShaper.IsColorFace(face))
            {
                face = FontCatalog.Matched(entry, Request);
            }

            _installed[entry] = face;
        }

        return face;
    }

    private ResolvedFace? _primary;
    private bool _primaryDone;

    /// <summary>
    /// The first available face (CSS Fonts 4 §5.1): the first listed family with a usable face whose <c>unicode-range</c> includes
    /// U+0020, so a family limited to other characters is skipped. When no listed family qualifies, the first family that has a glyph
    /// for a space or any usable face. Null when no family matched and the collection is empty.
    /// </summary>
    public ResolvedFace? PrimaryFace
    {
        get
        {
            if (!_primaryDone)
            {
                _primary = FindPrimary();
                _primaryDone = !IsStale || _primary is not null;
            }

            return _primary;
        }
    }

    /// <summary>The measurements of the first available face at a size; all zeros when there is none.</summary>
    /// <param name="size">The font size in CSS pixels.</param>
    /// <returns>The metrics.</returns>
    public FontMetricsInfo GetMetrics(float size)
    {
        ResolvedFace? face = PrimaryFace;
        if (face is null)
        {
            return default;
        }

        // CSS Fonts 5 section 2.5: font-size-adjust changes the used font size, so the line-box metrics (ascent, descent, gap) are those of the adjusted size.
        float adjust = AdjustFactor(face, size);
        if (adjust == 0)
        {
            // font-size-adjust: 0 gives a used size of 0, whose line metrics are all 0; the face cannot be sized at 0.
            return default;
        }

        return face.GetMetrics(adjust == 1 ? size : (float)Math.Round(size * adjust, 3));
    }

    // CSS Fonts 5 section 2.5: the factor that makes this face's chosen metric, over its size, equal the request's aspect value; from-font takes the
    // aspect value of the first available font. 1 when the request has none or the face has no such metric.
    internal float AdjustFactor(ResolvedFace face, float size)
    {
        float aspect = Request.AdjustAspect;
        if (aspect == 0 || !(size > 0))
        {
            return 1;
        }

        // font-size-adjust: 0 makes the used size 0 (CSS Fonts 5 §2.5); the request holds it as the smallest positive aspect value.
        if (aspect == float.Epsilon)
        {
            return 0;
        }

        var metric = (FontSizeAdjustMetric)Request.AdjustMetric;
        if (aspect < 0)
        {
            ResolvedFace? primary = PrimaryFace;
            if (primary is null)
            {
                return 1;
            }

            float pm = MeasureOrFallback(primary.GetMetrics(size), metric, size);
            if (!(pm > 0))
            {
                return 1;
            }

            aspect = pm / size;
        }

        float m = MeasureOrFallback(face.GetMetrics(size), metric, size);
        return m > 0 ? aspect * size / m : 1;
    }

    // CSS Values 4 §6.1.1: a face with no zero glyph has a ch of half an em, and one with no U+6C34 an ic of one em; the same stand-ins measure
    // font-size-adjust's ch-width and ic-width.
    private static float MeasureOrFallback(in FontMetricsInfo m, FontSizeAdjustMetric metric, float size)
    {
        float v = m.Measure(metric);
        if (v > 0)
        {
            return v;
        }

        return metric == FontSizeAdjustMetric.IcWidth ? size : metric == FontSizeAdjustMetric.ChWidth ? size * 0.5f : 0;
    }

    private ResolvedFace? FindPrimary()
    {
        // CSS Fonts 4 §5.1: a listed family whose faces all leave U+0020 outside their unicode-range is not the first available
        // font, even when it comes first in the list. Only the author's own families count here, not the default faces after them.
        for (int i = 0; i < ListedSlots && i < Slots.Length; i++)
        {
            ResolvedFace? f = Slots[i].InRangeFor(' ', this);
            if (f is not null)
            {
                return f;
            }
        }

        foreach (FontSlot slot in Slots)
        {
            ResolvedFace? f = slot.Select(' ', this);
            if (f is not null)
            {
                return f;
            }

            // A family whose faces lack a space: take any usable face of the family.
            f = slot.AnyUsable(this);
            if (f is not null)
            {
                return f;
            }
        }

        return null;
    }

    private static ShapingOptions BuildOptions(FontRequest request)
    {
        var o = new ShapingOptions { Language = request.Language, Kerning = request.Features.Kerning };
        foreach (FontFeature f in request.Features.Features)
        {
            o.Features.Add(f);
        }

        return o;
    }
}

// One family of a request, narrowed to the faces that can serve it (the composite face of CSS Fonts 4 §5.2).
internal sealed class FontSlot(FaceEntry[] group, ResolvedFace[] faces, bool isGeneric)
{
    public readonly FaceEntry[] Group = group;
    public readonly ResolvedFace[] Faces = faces;
    public readonly bool IsGeneric = isGeneric;

    // The face for one code point: the last-defined face whose unicode-range contains it and whose font has a glyph.
    public ResolvedFace? Select(int codePoint, ResolvedFontList list)
    {
        for (int i = 0; i < Group.Length; i++)
        {
            FaceEntry e = Group[i];
            if (!e.InRange(codePoint))
            {
                continue;
            }

            if (!e.EnsureLoaded(list.Owner))
            {
                list.IsStale = true;
                continue;
            }

            if (e.HasGlyph(codePoint, list.Owner))
            {
                return Faces[i];
            }
        }

        return null;
    }

    // The face whose unicode-range includes the code point and that loads, whether or not it has a glyph for it.
    public ResolvedFace? InRangeFor(int codePoint, ResolvedFontList list)
    {
        for (int i = 0; i < Group.Length; i++)
        {
            if (!Group[i].InRange(codePoint))
            {
                continue;
            }

            if (Group[i].EnsureLoaded(list.Owner))
            {
                // The answer doesn't matter here, but a lookup exposes a face whose tables turn out damaged and marks it failed.
                _ = Group[i].HasGlyph(codePoint, list.Owner);
                if (Group[i].EnsureLoaded(list.Owner))
                {
                    return Faces[i];
                }
            }

            list.IsStale = true;
        }

        return null;
    }

    public ResolvedFace? AnyUsable(ResolvedFontList list)
    {
        for (int i = 0; i < Group.Length; i++)
        {
            if (Group[i].EnsureLoaded(list.Owner))
            {
                return Faces[i];
            }

            list.IsStale = true;
        }

        return null;
    }
}

// What a request makes of a variable face's axes. The values that do not depend on the font size are fixed once; the optical size, when
// it follows the font size, is the one axis that varies with the key.
internal sealed class VariationPlan
{
    private readonly string[] _tags;
    private readonly float[] _values;
    private readonly int _opsz;
    private readonly float _opszMin;
    private readonly float _opszMax;
    private readonly bool _italicFromAxis;

    private VariationPlan(string[] tags, float[] values, int opsz, float opszMin, float opszMax, bool italicFromAxis)
    {
        _tags = tags;
        _values = values;
        _opsz = opsz;
        _opszMin = opszMin;
        _opszMax = opszMax;
        _italicFromAxis = italicFromAxis;
    }

    // CSS Fonts 4 §2.2 to §2.4: weight, stretch and style map to wght, wdth, ital and slnt, each clamped to the range the @font-face
    // rule declares; §7.2 sets opsz to the font size; §7.1 font-variation-settings is applied last and wins.
    public static VariationPlan? Make(FaceEntry e, FontRequest r, FontFace face)
    {
        IReadOnlyList<FontAxis> axes = face.Axes;
        if (axes.Count == 0)
        {
            return null;
        }

        var tags = new string[axes.Count];
        var values = new float[axes.Count];
        int opsz = -1;
        bool hasItal = false, hasSlnt = false;
        for (int i = 0; i < axes.Count; i++)
        {
            hasItal |= axes[i].Tag == "ital";
            hasSlnt |= axes[i].Tag == "slnt";
        }

        bool italicFromAxis = false;
        for (int i = 0; i < axes.Count; i++)
        {
            FontAxis a = axes[i];
            tags[i] = a.Tag;
            float v = a.Default;
            switch (a.Tag)
            {
                case "wght":
                    // font-weight: auto lets the font's own weight axis serve every weight it covers (CSS Fonts 4 §4.4).
                    v = e.WeightAuto ? Math.Clamp(r.Weight, a.Minimum, a.Maximum) : Math.Clamp(r.Weight, e.WeightMin, e.WeightMax);
                    break;
                case "wdth":
                    v = e.StretchAuto ? Math.Clamp(r.Stretch, a.Minimum, a.Maximum) : Math.Clamp(r.Stretch, e.StretchMin, e.StretchMax);
                    break;
                case "ital":
                    // CSS Fonts 4 §2.3: italic turns the ital axis on, in a face the rule calls upright or italic alike.
                    if (r.Style == FontStyleKind.Italic && (e.Style == FontStyleKind.Italic || (e.Style == FontStyleKind.Normal && e.StyleAuto)))
                    {
                        v = 1;
                        italicFromAxis = true;
                    }
                    else if (r.Style != FontStyleKind.Italic && e.Style == FontStyleKind.Oblique)
                    {
                        // A rule that offers a slant range serves non-italic requests with the upright forms.
                        v = Math.Clamp(0f, a.Minimum, a.Maximum);
                    }

                    break;
                case "slnt":
                    if (r.Style == FontStyleKind.Oblique && (e.Style == FontStyleKind.Oblique || (e.Style == FontStyleKind.Normal && e.StyleAuto)))
                    {
                        float angle = e.Style == FontStyleKind.Oblique ? Math.Clamp(r.ObliqueAngle, e.ObliqueMin, e.ObliqueMax) : r.ObliqueAngle;
                        v = -angle;
                        italicFromAxis = true;
                    }
                    else if (r.Style == FontStyleKind.Italic && !hasItal && (e.Style == FontStyleKind.Oblique || (e.Style == FontStyleKind.Normal && e.StyleAuto)))
                    {
                        // No italic axis: the slant axis stands in at the default oblique angle (CSS Fonts 4 §2.3), kept within the rule's range.
                        v = -(e.Style == FontStyleKind.Oblique ? Math.Clamp(14f, e.ObliqueMin, e.ObliqueMax) : 14f);
                        italicFromAxis = true;
                    }

                    break;
                case "opsz":
                    if (r.OpticalSizingAuto)
                    {
                        opsz = i;
                    }

                    break;
            }

            values[i] = v;
        }

        // CSS Fonts 4 §4.7: the descriptor's settings come after the values the other properties map to and before the property's own.
        if (e.DescriptorVariations is { } ds)
        {
            for (int k = 0; k < ds.Count; k++)
            {
                for (int i = 0; i < tags.Length; i++)
                {
                    if (string.Equals(tags[i], ds.TagAt(k), StringComparison.Ordinal))
                    {
                        values[i] = ds.ValueAt(k);
                        if (i == opsz)
                        {
                            opsz = -1;
                        }
                    }
                }
            }
        }

        if (r.Variations is { } s)
        {
            for (int k = 0; k < s.Count; k++)
            {
                for (int i = 0; i < tags.Length; i++)
                {
                    if (string.Equals(tags[i], s.TagAt(k), StringComparison.Ordinal))
                    {
                        values[i] = s.ValueAt(k);
                        if (i == opsz)
                        {
                            opsz = -1;
                        }
                    }
                }
            }
        }

        return new VariationPlan(tags, values, opsz, opsz >= 0 ? axes[opsz].Minimum : 0, opsz >= 0 ? axes[opsz].Maximum : 0, italicFromAxis);
    }

    // The cache key: the optical size the font size maps to (clamped to the axis, so sizes past its range share one instance), else 0.
    public float KeyFor(float size) => _opsz < 0 ? 0 : Math.Clamp(size, _opszMin, _opszMax);

    public ResolvedFace Make(ResolvedFace owner, FaceEntry e, FontFace baseFace, float key)
    {
        var vars = new FontVariation[_tags.Length];
        var text = new System.Text.StringBuilder();
        for (int i = 0; i < vars.Length; i++)
        {
            float v = i == _opsz ? key : _values[i];
            vars[i] = new FontVariation(_tags[i], v);
            text.Append(_tags[i]).Append('=').Append(v.ToString("R", System.Globalization.CultureInfo.InvariantCulture)).Append(';');
        }

        FontFace face = e.Instance(baseFace, text.ToString(), vars);
        if (ReferenceEquals(face, baseFace) && !_italicFromAxis)
        {
            return owner;
        }

        return owner.WithInstance(face, _italicFromAxis);
    }
}
