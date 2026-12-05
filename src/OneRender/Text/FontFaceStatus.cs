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
    internal PageFontFace(int index, string family, string style, string weight, string stretch, string unicodeRange, FontDisplay display, IReadOnlyList<FontSource> sources, FontFaceStatus status)
    {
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

    /// <summary>The load status.</summary>
    public FontFaceStatus Status { get; }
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
