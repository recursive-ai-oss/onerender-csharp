using OneRender.Style;
using System.Diagnostics.CodeAnalysis;
using OneFont;

namespace OneRender.Text;

/// <summary>
/// The host's way to supply font files for <c>@font-face</c> rules. The engine never fetches: it asks the resolver, which
/// may read a file, a bundle, a cache or the network, however the host likes.
/// </summary>
/// <remarks>
/// Layout of very deeply nested content may continue on a further thread while the calling thread waits, so this may be called on
/// another thread than the one that called the engine (see docs/untrusted-input.md).
/// </remarks>
public interface IFontResourceResolver
{
    /// <summary>Returns the bytes of a font resource.</summary>
    /// <param name="url">The URL exactly as written in the <c>src</c> descriptor (it may be relative).</param>
    /// <param name="baseUrl">The location of the stylesheet that holds the rule, or null. Resolve <paramref name="url"/> against it.</param>
    /// <returns>The file contents, or null when the resource does not exist or cannot be read. The array is not copied: it is read for as long
    /// as the font is in use, so do not change it after returning it.</returns>
    byte[]? LoadFont(string url, string? baseUrl);

    /// <summary>
    /// Asked when <see cref="LoadFont"/> returned null: true when the file is not there yet. The face then stays loading until
    /// <see cref="Interaction.InteractivePage.FontArrived"/>. The default is false: the file has failed.
    /// </summary>
    /// <param name="url">The URL as written in the <c>src</c> descriptor.</param>
    /// <param name="baseUrl">The location of the stylesheet that holds the rule, or null.</param>
    /// <returns>Whether to ask again later.</returns>
    bool IsPending(string url, string? baseUrl) => false;

    /// <summary>
    /// Asked about a file <see cref="IsPending"/> said is not there yet: true while the block period of its font download timer lasts
    /// (CSS Fonts 4 section 4.9), when text waiting for it takes its space and is not painted. Only an <see cref="Interaction.InteractivePage"/>
    /// asks, and never for <c>font-display: swap</c>. Call <see cref="Interaction.InteractivePage.FontBlockEnded"/> when an answer turns false.
    /// The default is false: the fallback is painted at once.
    /// </summary>
    /// <param name="url">The URL as written in the <c>src</c> descriptor.</param>
    /// <param name="baseUrl">The location of the stylesheet that holds the rule, or null.</param>
    /// <param name="display">The <c>font-display</c> of the rule, which says how long the block period is.</param>
    /// <returns>Whether the text is still to be left unpainted.</returns>
    bool IsBlocking(string url, string? baseUrl, FontDisplay display) => false;

    /// <summary>
    /// The key to ask for a file by when its <c>url()</c> carries request modifiers. The engine calls this only then, and passes what comes back
    /// to the other members unchanged: it is the host's own key for the address as modified. The default is the address itself, which loads
    /// the file as if there were no modifiers.
    /// </summary>
    /// <param name="address">The address the other members would be asked for without modifiers, its fragment included.</param>
    /// <param name="modifiers">What the modifiers ask of the request.</param>
    /// <returns>The host's key. Keep a fragment the address has at its end. A <c>data:</c> address that comes back is decoded by the engine itself.</returns>
    string AddressWithModifiers(string address, in UrlRequestModifiers modifiers) => address;
}

/// <summary>Maps generic keywords and well-known family names to a registered family. The fonts package supplies one for its fonts.</summary>
public interface IFontFamilyAliases
{
    /// <summary>Resolves a name.</summary>
    /// <param name="name">A family name or generic keyword (<c>sans-serif</c>, <c>system-ui</c>, <c>Arial</c>); compare ASCII case-insensitively.</param>
    /// <param name="family">The registered family that stands in for it.</param>
    /// <returns>True when there is a mapping.</returns>
    bool TryResolve(ReadOnlySpan<char> name, [NotNullWhen(true)] out string? family);
}

/// <summary>A font installed on the host system, as reported by an <see cref="ISystemFontProvider"/>.</summary>
public sealed class SystemFontFace
{
    private readonly Func<byte[]?> _load;

    /// <summary>Describes an installed face.</summary>
    /// <param name="family">The family name.</param>
    /// <param name="weight">The weight, 1 to 1000.</param>
    /// <param name="style">The style kind.</param>
    /// <param name="stretch">The stretch as a percentage.</param>
    /// <param name="fullName">The full font name, used by <c>local()</c>; may be null.</param>
    /// <param name="postScriptName">The PostScript name, used by <c>local()</c>; may be null.</param>
    /// <param name="load">Reads the font file; returns null when it cannot be read.</param>
    public SystemFontFace(string family, float weight, FontStyleKind style, float stretch, string? fullName, string? postScriptName, Func<byte[]?> load)
        : this(family, weight, style, stretch, fullName, postScriptName, load, 0)
    {
    }

    /// <summary>Describes an installed face that may sit in a font collection (<c>.ttc</c>/<c>.otc</c>).</summary>
    /// <param name="family">The family name.</param>
    /// <param name="weight">The weight, 1 to 1000.</param>
    /// <param name="style">The style kind.</param>
    /// <param name="stretch">The stretch as a percentage.</param>
    /// <param name="fullName">The full font name, used by <c>local()</c>; may be null.</param>
    /// <param name="postScriptName">The PostScript name, used by <c>local()</c>; may be null.</param>
    /// <param name="load">Reads the whole font file (the collection when it is one); returns null when it cannot be read.</param>
    /// <param name="faceIndex">The zero-based face within a collection; ignored for a single-font file. A negative value is treated as 0.</param>
    public SystemFontFace(string family, float weight, FontStyleKind style, float stretch, string? fullName, string? postScriptName, Func<byte[]?> load, int faceIndex)
    {
        FaceIndex = Math.Max(0, faceIndex);
        ArgumentNullException.ThrowIfNull(family);
        ArgumentNullException.ThrowIfNull(load);
        Family = family;
        Weight = weight;
        Style = style;
        Stretch = stretch;
        FullName = fullName;
        PostScriptName = postScriptName;
        _load = load;
    }

    /// <summary>The family name.</summary>
    public string Family { get; }

    /// <summary>The weight.</summary>
    public float Weight { get; }

    /// <summary>The style kind.</summary>
    public FontStyleKind Style { get; }

    /// <summary>The stretch as a percentage.</summary>
    public float Stretch { get; }

    /// <summary>The full name.</summary>
    public string? FullName { get; }

    /// <summary>The PostScript name.</summary>
    public string? PostScriptName { get; }

    /// <summary>The face within a font collection; 0 for a single-font file.</summary>
    public int FaceIndex { get; }

    /// <summary>
    /// Names the font file the face is in (its path, for example). Faces of one catalog that share a non-null key share one in-memory copy of
    /// the file while any of them is alive, so a collection of many faces (Apple Color Emoji is 190 MB) is read once, not once per face.
    /// Default null: every face reads its own copy.
    /// </summary>
    public string? FileKey { get; init; }

    internal byte[]? Load() => _load();
}

/// <summary>
/// Opt-in access to the fonts installed on the host. Off by default: output that uses only the packaged fonts is identical on
/// every machine, and a provider gives that up. The host implements this; the engine never reads the file system itself.
/// </summary>
/// <remarks>
/// Layout of very deeply nested content may continue on a further thread while the calling thread waits, so this may be called on
/// another thread than the one that called the engine (see docs/untrusted-input.md). A drawing backend asks it too, for the characters of
/// SVG text that the packaged fonts lack, from the thread that draws, which may be several at once
/// (<c>ImageStore.ResolveAll</c>).
/// </remarks>
public interface ISystemFontProvider
{
    /// <summary>Lists the installed faces of a family.</summary>
    /// <param name="family">The family name as written in <c>font-family</c>.</param>
    /// <returns>The faces; empty when the family is not installed.</returns>
    IReadOnlyList<SystemFontFace> GetFaces(string family);

    /// <summary>Finds an installed face by full name or PostScript name, for <c>local()</c>.</summary>
    /// <param name="name">The name inside <c>local()</c>.</param>
    /// <returns>The face, or null.</returns>
    SystemFontFace? FindByName(string name);

    /// <summary>Finds an installed face that has a glyph for a character none of the requested families covers.</summary>
    /// <param name="codePoint">The Unicode scalar value.</param>
    /// <returns>A face, or null.</returns>
    SystemFontFace? FindFallback(int codePoint);

    /// <summary>Finds an installed face for a character, preferring the face that suits a language (for Han characters, Japanese against Chinese or Korean forms).</summary>
    /// <param name="codePoint">The Unicode scalar value.</param>
    /// <param name="language">The BCP 47 language tag of the text (<c>ja</c>, <c>zh-Hans</c>), or null when none is known.</param>
    /// <returns>A face, or null. The default implementation ignores the language and calls <see cref="FindFallback(int)"/>.</returns>
    SystemFontFace? FindFallback(int codePoint, string? language) => FindFallback(codePoint);

    /// <summary>
    /// Finds an installed face for a character, preferring the one closest to the weight and style of the text (a bold Chinese face for bold
    /// text). The engine calls this overload. A face lighter than a bold request is emboldened, and an upright one slanted for italic or
    /// oblique, as <c>font-synthesis</c> allows; a variable face has its weight and slant axes set. None of that applies to a colour font.
    /// </summary>
    /// <param name="codePoint">The Unicode scalar value.</param>
    /// <param name="language">The BCP 47 language tag of the text, or null when none is known.</param>
    /// <param name="weight">The computed <c>font-weight</c> of the text, 1 to 1000.</param>
    /// <param name="style">The computed <c>font-style</c> of the text.</param>
    /// <returns>A face, or null. Return the same instance for the same installed face. The default implementation ignores the weight and
    /// style and calls <see cref="FindFallback(int, string?)"/>.</returns>
    SystemFontFace? FindFallback(int codePoint, string? language, float weight, FontStyleKind style) => FindFallback(codePoint, language);

    /// <summary>
    /// Names the installed colour emoji font (Segoe UI Emoji, Apple Color Emoji, Noto Color Emoji), or null when the host has none.
    /// The engine asks for it the first time a cluster in emoji presentation (UTS #51 section 4: <c>Emoji_Presentation</c>, a following U+FE0F,
    /// or an emoji sequence) is shaped and then uses it before any registered text or symbol face that also covers the character; a registered
    /// colour face is used when this returns null or the face lacks the cluster. A font the author names in <c>font-family</c> still wins.
    /// </summary>
    /// <remarks>
    /// The face may be lazy: <see cref="SystemFontFace"/> reads its file only when the engine first needs a glyph from it, so a host can return a
    /// description of a 190 MB collection without reading it and an app that never shows an emoji never pays for it. The result is asked for once
    /// per catalog and kept. The default implementation returns null.
    /// </remarks>
    /// <returns>The face, or null.</returns>
    SystemFontFace? FindColorEmojiFace() => null;
}

internal enum FaceOrigin : byte
{
    Registered,
    WebFont,
    System,
}

// The pending faces some text waits for: it is not painted while one of them is in its block period (CSS Fonts 4 section 4.9).
internal sealed class FontWait(FaceEntry[] faces)
{
    public readonly FaceEntry[] Faces = faces;

    public bool Blocked
    {
        get
        {
            foreach (FaceEntry e in Faces)
            {
                if (e.Blocked)
                {
                    return true;
                }
            }

            return false;
        }
    }
}

internal sealed class FaceEntry
{
    private enum LoadState : byte
    {
        Unloaded,
        Loaded,
        Failed,
        Pending,
    }

    private LoadState _state;
    private byte[]? _data;
    private FontFaceRule? _rule;
    private SystemFontFace? _system;
    private FontMetricsBase? _metrics;

    public FaceEntry(int id, string family, FaceOrigin origin)
    {
        Id = id;
        Family = family;
        Origin = origin;
    }

    public int Id { get; }

    public string Family { get; }

    public FaceOrigin Origin { get; }

    public float WeightMin = 400;
    public float WeightMax = 400;
    public bool WeightAuto;
    public bool StretchAuto;
    public bool StyleAuto;

    /// <summary>The <c>font-variation-settings</c> descriptor (CSS Fonts 4 §4.7): axis values applied before the property's own; null when there are none.</summary>
    public FontVariationSettings? DescriptorVariations;
    public float StretchMin = 100;
    public float StretchMax = 100;
    public FontStyleKind Style;
    public float ObliqueMin = 14;
    public float ObliqueMax = 14;
    public CodePointRange[]? Ranges;
    public float SizeAdjust = 1;

    /// <summary>The features of the <c>font-feature-settings</c> descriptor (CSS Fonts 4 section 4.7), applied under the request's own; null when there are none.</summary>
    public OneFont.FontFeature[]? DescriptorFeatures;

    // The options built from the descriptor and the request options they were merged with, kept so a run does not rebuild them.
    public OneFont.ShapingOptions? MergedFor;
    public OneFont.ShapingOptions? Merged;
    public float AscentOverride = float.NaN;
    public float DescentOverride = float.NaN;
    public float LineGapOverride = float.NaN;
    public bool RoundLineMetricsUp;
    public FontDisplay Display;

    public FontFace? Face { get; private set; }

    // Text that would come from this pending face is kept apart from other text (Held), and is not painted while its block period
    // lasts (Blocked). Held stays until the face is asked for again, so that a period ending changes paint only, never shaping.
    public bool Held;
    public bool Blocked;
    public string? WaitUrl;
    public string? WaitBase;

    /// <summary>The bytes an <c>@font-face</c> source supplied, kept so a drawing backend can load the same file; null for other faces.</summary>
    public byte[]? Source;

    // The @font-face rule the face came from, with the address its URLs are read against.
    public string? RuleText;

    public static FaceEntry FromFace(int id, string family, FontFace face, float weight, FontStyleKind style, float stretch)
    {
        var e = new FaceEntry(id, family, FaceOrigin.Registered) { Face = face, _state = LoadState.Loaded };
        e.SetDescriptors(weight, style, stretch);
        return e;
    }

    public static FaceEntry FromBytes(int id, string family, byte[] data, float weight, FontStyleKind style, float stretch)
    {
        var e = new FaceEntry(id, family, FaceOrigin.Registered) { _data = data };
        e.SetDescriptors(weight, style, stretch);
        return e;
    }

    public static FaceEntry FromRule(int id, FontFaceRule rule)
    {
        var e = new FaceEntry(id, rule.Family, FaceOrigin.WebFont)
        {
            _rule = rule,
            WeightMin = rule.WeightMin,
            WeightMax = rule.WeightMax,
            WeightAuto = rule.WeightAuto,
            StretchAuto = rule.StretchAuto,
            StyleAuto = rule.StyleAuto,
            StretchMin = rule.StretchMin,
            StretchMax = rule.StretchMax,
            Style = rule.Style,
            ObliqueMin = rule.ObliqueMin,
            ObliqueMax = rule.ObliqueMax,
            SizeAdjust = rule.SizeAdjust,
            DescriptorVariations = rule.GetDescriptorText("font-variation-settings") is { } fv ? FontVariationSettings.Parse(fv) : null,
            DescriptorFeatures = rule.GetDescriptorText("font-feature-settings") is { } ft ? FontVariantParser.ParseSettings(ft) : null,
            AscentOverride = rule.AscentOverride,
            DescentOverride = rule.DescentOverride,
            LineGapOverride = rule.LineGapOverride,
            Display = rule.Display,
        };
        if (rule.UnicodeRanges.Count > 0)
        {
            e.Ranges = [.. rule.UnicodeRanges];
        }

        return e;
    }

    public static FaceEntry FromSystem(int id, SystemFontFace face)
    {
        var e = new FaceEntry(id, face.Family, FaceOrigin.System) { _system = face };
        e.SetDescriptors(face.Weight, face.Style, face.Stretch);
        return e;
    }

    private void SetDescriptors(float weight, FontStyleKind style, float stretch)
    {
        WeightMin = WeightMax = Math.Clamp(weight, 1, 1000);
        StretchMin = StretchMax = stretch > 0 ? stretch : 100;
        Style = style;
        StyleAuto = true;
    }

    public bool InRange(int cp)
    {
        if (Ranges is null)
        {
            return true;
        }

        foreach (CodePointRange r in Ranges)
        {
            if (cp >= r.Start && cp <= r.End)
            {
                return true;
            }
        }

        return false;
    }

    // Loads the font on first use. A failure is sticky: the entry is skipped from then on and the owner starts matching afresh.
    public bool EnsureLoaded(FontCatalog owner)
    {
        if (_state == LoadState.Loaded)
        {
            return true;
        }

        if (_state is LoadState.Failed or LoadState.Pending)
        {
            return false;
        }

        Waiting = false;
        FontFace? face = owner.LoadFace(this, _data, _rule, _system);
        _data = null;
        if (face is null)
        {
            _state = Waiting ? LoadState.Pending : LoadState.Failed;
            owner.NoteFaceFailed();
            return false;
        }

        Face = face;
        _state = LoadState.Loaded;
        WidenToWeightAxis(face);
        owner.NoteFaceLoaded();
        return true;
    }

    // An installed variable font is listed as one face at the weight and width of its default instance, but its axes serve every value
    // they cover (CSS Fonts 4 section 4.4 and 5.3, font-weight and font-stretch: auto). Without this the request's weight and stretch
    // were clamped to the listed ones, so a bold request drew the regular instance and every stretch the default width.
    private void WidenToWeightAxis(FontFace face)
    {
        if (Origin != FaceOrigin.System || !face.IsVariable)
        {
            return;
        }

        for (int i = 0; i < face.Axes.Count; i++)
        {
            if (face.Axes[i].Tag == "wght")
            {
                WeightAuto = true;
            }
            else if (face.Axes[i].Tag == "wdth")
            {
                StretchAuto = true;
            }
        }
    }

    public bool IsFailed => _state == LoadState.Failed;

    // Set while loading when the file is not there yet.
    public bool Waiting;

    // Lets a face that waits for its file ask again; false when it was not waiting.
    public bool Retry()
    {
        if (_state != LoadState.Pending)
        {
            return false;
        }

        _state = LoadState.Unloaded;
        Held = Blocked = false;
        return true;
    }

    public FontFaceRule? Rule => _rule;

    public FontFaceStatus Status => _state switch
    {
        LoadState.Loaded => FontFaceStatus.Loaded,
        LoadState.Failed => FontFaceStatus.Error,
        LoadState.Pending => FontFaceStatus.Loading,
        _ => FontFaceStatus.Unloaded,
    };

    private Dictionary<string, FontFace>? _instances;

    // One FontFace per distinct axis values, shared by every request that lands on them, so equal instances are one object everywhere
    // (shaped runs, display lists, PDF fonts). The table is bounded; past the bound it is rebuilt.
    public FontFace Instance(FontFace baseFace, string key, FontVariation[] values)
    {
        _instances ??= new Dictionary<string, FontFace>(StringComparer.Ordinal);
        if (_instances.TryGetValue(key, out FontFace? hit))
        {
            return hit;
        }

        if (_instances.Count >= MaxInstances)
        {
            _instances.Clear();
        }

        FontFace made = baseFace.WithVariations(values);
        _instances[key] = made;
        return made;
    }

    private const int MaxInstances = 256;

    // Glyph coverage that survives damaged tables: a font whose cmap is corrupt loads fine (tables are read lazily) and then
    // throws on first lookup. That marks the face failed, reports it, and counts as "no glyph".
    public bool HasGlyph(int codePoint, FontCatalog owner)
    {
        if (_state != LoadState.Loaded)
        {
            return false;
        }

        try
        {
            // A face with a space sets the no-break spaces with it, and one with a hyphen the non-breaking hyphen (OneFont shows them
            // with those glyphs), so it covers those characters too and the text keeps its own font.
            return Face!.HasGlyph(codePoint) || (codePoint is 0x00A0 or 0x2007 or 0x202F && Face.HasGlyph(0x20)) || (codePoint == 0x2011 && Face.HasGlyph(0x2010));
        }
        catch (FontFormatException)
        {
            _state = LoadState.Failed;
            owner.Diagnostics.Report(new TextDiagnostic(TextDiagnosticKind.FontLoadFailed, Subject: Family, Detail: "The font data is damaged."));
            owner.NoteFaceFailed();
            return false;
        }
    }

    private static FontMetricsBase ReadMetricsOrDefault(FontFace face)
    {
        try
        {
            return FontMetricsBase.Read(face);
        }
        catch (FontFormatException)
        {
            // Damaged header tables: plausible fixed metrics so layout still gets a line height.
            return new FontMetricsBase { UnitsPerEm = 1000, Ascent = 800, Descent = 200, UnderlinePosition = 100, UnderlineThickness = 70, StrikeoutPosition = 250, StrikeoutThickness = 70 };
        }
    }

    public FontMetricsInfo GetMetrics(float size) => GetMetrics(size, null, ref _metrics);

    // The measurements of a variable instance come from the instance's own tables (MVAR), cached by the caller.
    public FontMetricsInfo GetMetrics(float size, FontFace? instance, ref FontMetricsBase? cache)
    {
        FontFace face = instance ?? Face ?? throw new InvalidOperationException("The face has not been loaded.");
        cache ??= ReadMetricsOrDefault(face);
        FontMetricsBase m = cache;
        float scale = size * SizeAdjust / m.UnitsPerEm;
        float ascent = float.IsNaN(AscentOverride) ? m.Ascent * scale : AscentOverride * size;
        float descent = float.IsNaN(DescentOverride) ? m.Descent * scale : DescentOverride * size;
        float gap = float.IsNaN(LineGapOverride) ? m.LineGap * scale : LineGapOverride * size;
        if (RoundLineMetricsUp)
        {
            ascent = MathF.Ceiling(ascent);
            descent = MathF.Ceiling(descent);
            gap = MathF.Ceiling(gap);
        }

        return new FontMetricsInfo(
            size, ascent, descent, gap,
            m.XHeight * scale, m.CapHeight * scale,
            m.UnderlinePosition * scale, m.UnderlineThickness * scale,
            m.StrikeoutPosition * scale, m.StrikeoutThickness * scale,
            m.ZeroAdvance * scale, m.IdeographicAdvance * scale, m.ZeroAdvanceV * scale, m.IdeographicAdvanceV * scale);
    }
}

// Unscaled metrics read once per face, in design units.
internal sealed class FontMetricsBase
{
    public int UnitsPerEm;
    public float Ascent;
    public float Descent;
    public float LineGap;
    public float XHeight;
    public float CapHeight;
    public float UnderlinePosition;
    public float UnderlineThickness;
    public float StrikeoutPosition;
    public float StrikeoutThickness;
    public float ZeroAdvance;
    public float IdeographicAdvance;
    public float ZeroAdvanceV;
    public float IdeographicAdvanceV;

    public static FontMetricsBase Read(FontFace face)
    {
        OneFont.FontMetrics fm = face.Metrics;
        int asc = fm.Ascender;
        int desc = -fm.Descender;
        int gap = fm.LineGap;
        if (asc == 0 && desc == 0)
        {
            // Neither the horizontal header nor the typographic metrics gave anything: use the Windows metrics (OS/2 usWinAscent/usWinDescent).
            ReadOnlySpan<byte> os2 = face.GetTable("OS/2").Span;
            if (os2.Length >= 78)
            {
                asc = (os2[74] << 8) | os2[75];
                desc = (os2[76] << 8) | os2[77];
            }
        }

        int upem = Math.Max(fm.UnitsPerEm, 1);
        var m = new FontMetricsBase
        {
            UnitsPerEm = upem,
            Ascent = asc,
            Descent = Math.Max(desc, 0),
            LineGap = Math.Max(gap, 0),
            UnderlinePosition = -fm.UnderlinePosition,
            UnderlineThickness = fm.UnderlineThickness,
            StrikeoutPosition = fm.StrikeoutPosition,
            StrikeoutThickness = fm.StrikeoutSize,
            XHeight = fm.XHeight > 0 ? fm.XHeight : GlyphTop(face, 'x'),
            CapHeight = fm.CapHeight > 0 ? fm.CapHeight : GlyphTop(face, 'H'),
        };
        int zero = face.GetGlyphIndex('0');
        m.ZeroAdvance = zero != 0 ? face.GetAdvance(zero) : 0;
        int water = face.GetGlyphIndex(0x6C34);
        m.IdeographicAdvance = water != 0 ? face.GetAdvance(water) : 0;
        m.ZeroAdvanceV = zero != 0 ? face.GetVerticalAdvance(zero) : 0;
        m.IdeographicAdvanceV = water != 0 ? face.GetVerticalAdvance(water) : 0;
        if (m.UnderlineThickness <= 0)
        {
            m.UnderlineThickness = upem / 14f;
        }

        if (m.StrikeoutThickness <= 0)
        {
            m.StrikeoutThickness = m.UnderlineThickness;
        }

        if (m.StrikeoutPosition == 0)
        {
            m.StrikeoutPosition = m.XHeight / 2;
        }

        return m;
    }

    // Older fonts leave the OS/2 height fields at zero; measure the glyph's outline instead.
    private static float GlyphTop(FontFace face, char c)
    {
        int g = face.GetGlyphIndex(c);
        if (g == 0)
        {
            return 0;
        }

        try
        {
            GlyphOutline outline = face.GetOutline(g);
            return outline.IsEmpty ? 0 : outline.TightBox().MaxY;
        }
        catch (FontFormatException)
        {
            return 0;
        }
    }
}
