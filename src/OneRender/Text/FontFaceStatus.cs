namespace OneRender.Text;

/// <summary>The status of an <c>@font-face</c> face (CSS Font Loading 3 §2.3, <c>FontFaceLoadStatus</c>).</summary>
public enum FontFaceStatus : byte
{
    /// <summary>No text has needed the face yet and nothing asked to load it.</summary>
    Unloaded,

    /// <summary>
    /// The file is being fetched. The engine reads font files through the host's resolver on the calling thread, so no caller ever observes
    /// this state; it exists so a runtime can map the full enumeration.
    /// </summary>
    Loading,

    /// <summary>The file was read and parsed.</summary>
    Loaded,

    /// <summary>No <c>src</c> entry could be used (a missing file, a damaged font, an unsupported format); see the diagnostics.</summary>
    Error,
}

/// <summary>One <c>@font-face</c> rule of a page as <c>document.fonts</c> lists it (CSS Font Loading 3 §2, the attributes of <c>FontFace</c>).</summary>
public sealed class PageFontFace
{
    private readonly FontFaceRule? _rule;
    private readonly FontDisplay _display;

    internal PageFontFace(int index, string family, string style, string weight, string stretch, string unicodeRange, FontDisplay display, IReadOnlyList<FontSource> sources, FontFaceStatus status, FontFaceRule? rule = null)
    {
        _rule = rule;
        _display = display;
        Index = index;
        Family = family;
        Style = style;
        Weight = weight;
        Stretch = stretch;
        UnicodeRange = unicodeRange;
        Display = display;
        Sources = sources;
        Status = status;
    }

    /// <summary>The position of the rule among the page's <c>@font-face</c> rules that were accepted, from 0, in document order. The same rule keeps its index until the style sheets change.</summary>
    public int Index { get; }

    /// <summary>The <c>font-family</c> descriptor.</summary>
    public string Family { get; }

    /// <summary>The <c>font-style</c> descriptor as text: <c>normal</c>, <c>italic</c>, <c>oblique</c> or <c>oblique 10deg 20deg</c>.</summary>
    public string Style { get; }

    /// <summary>The <c>font-weight</c> descriptor as text: <c>400</c> or a range such as <c>200 900</c>.</summary>
    public string Weight { get; }

    /// <summary>The <c>font-stretch</c> descriptor as text: <c>100%</c> or a range such as <c>75% 125%</c>.</summary>
    public string Stretch { get; }

    /// <summary>The <c>unicode-range</c> descriptor as text; <c>U+0-10FFFF</c> when the rule has none.</summary>
    public string UnicodeRange { get; }

    /// <summary>The <c>font-display</c> descriptor.</summary>
    public FontDisplay Display { get; }

    /// <summary>The <c>src</c> entries in order.</summary>
    public IReadOnlyList<FontSource> Sources { get; }

    /// <summary>
    /// The address of the style sheet that holds the rule, against which a relative <c>url()</c> in <see cref="Sources"/> resolves. Null for a rule
    /// in a <c>style</c> element, which resolves against the document's base address, and for a face that no style sheet made.
    /// </summary>
    public string? BaseUrl => _rule?.BaseUrl;

    /// <summary>The load status.</summary>
    public FontFaceStatus Status { get; }

    /// <summary>
    /// The text of a descriptor, as the <c>FontFace</c> attribute of the same name returns it (CSS Font Loading 3 §2.1). For a face made by a
    /// style sheet this is the descriptor as the rule wrote it, trimmed (<c>bold</c> stays <c>bold</c>); for other faces, and for a descriptor the
    /// rule leaves out, the engine's own text (<see cref="Style"/>, <see cref="Weight"/>, <see cref="Stretch"/>, <see cref="UnicodeRange"/>) or the
    /// initial value: <c>normal</c> for the override and settings descriptors and <c>auto</c> for <c>font-display</c>.
    /// </summary>
    /// <param name="descriptor">One of <c>font-family</c>, <c>font-style</c>, <c>font-weight</c>, <c>font-stretch</c>, <c>unicode-range</c>, <c>font-display</c>,
    /// <c>ascent-override</c>, <c>descent-override</c>, <c>line-gap-override</c>, <c>font-feature-settings</c> and <c>font-variation-settings</c> (ASCII case-insensitive).</param>
    /// <returns>The text, or null for any other name.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="descriptor"/> is null.</exception>
    public string? GetDescriptorText(string descriptor)
    {
        ArgumentNullException.ThrowIfNull(descriptor);
        string name = descriptor.ToLowerInvariant();
        if (name == "font-width")
        {
            name = "font-stretch";
        }

        if (_rule?.GetDescriptorText(name) is { } written)
        {
            return written;
        }

        // A face made by a rule that leaves out its style, weight or stretch reads "normal" for it, as the FontFace attributes do (CSS Font Loading 3 §2.1).
        if (_rule is not null && name is "font-style" or "font-weight" or "font-stretch")
        {
            return "normal";
        }

        return name switch
        {
            "font-family" => Family,
            "font-style" => Style,
            "font-weight" => Weight,
            "font-stretch" => Stretch,
            "unicode-range" => UnicodeRange,
            "font-display" => _display switch { FontDisplay.Block => "block", FontDisplay.Swap => "swap", FontDisplay.Fallback => "fallback", FontDisplay.Optional => "optional", _ => "auto" },
            "ascent-override" or "descent-override" or "line-gap-override" or "font-feature-settings" or "font-variation-settings" => "normal",
            _ => null,
        };
    }
}

/// <summary>What changed about a page's <c>@font-face</c> faces (CSS Font Loading 3 §4: the set changes, or a face's status does).</summary>
public enum FontFaceChangeKind : byte
{
    /// <summary>A face is now in the page's set (<c>document.fonts.add()</c>, or a style sheet gained a rule).</summary>
    Added,

    /// <summary>A face left the set.</summary>
    Removed,

    /// <summary>A face went from <see cref="FontFaceStatus.Unloaded"/> to <see cref="FontFaceStatus.Loaded"/> or <see cref="FontFaceStatus.Error"/>.</summary>
    StatusChanged,
}

/// <summary>One change of the page's font faces, as <c>InteractivePage.TryDequeueFontFaceChange</c> hands it out, oldest first.</summary>
public readonly struct FontFaceChange
{
    internal FontFaceChange(FontFaceChangeKind kind, PageFontFace face)
    {
        Kind = kind;
        Face = face;
    }

    /// <summary>What happened.</summary>
    public FontFaceChangeKind Kind { get; }

    /// <summary>The face: as it is now for <see cref="FontFaceChangeKind.Added"/> and <see cref="FontFaceChangeKind.StatusChanged"/>, as it was for <see cref="FontFaceChangeKind.Removed"/>.</summary>
    public PageFontFace Face { get; }
}
