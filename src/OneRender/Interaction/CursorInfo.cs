using OneRender.Style;

namespace OneRender.Interaction;

/// <summary>
/// The used <c>cursor</c> at a point (CSS UI 4 §5.1): the keyword to show, and the first <c>url()</c> the author gave, if any. The host
/// fetches the image itself and falls back to <see cref="Kind"/> when it cannot use it.
/// </summary>
/// <remarks>Reading the keyword allocates nothing; <see cref="Url"/> is the string stored in the computed style.</remarks>
public readonly struct CursorInfo : IEquatable<CursorInfo>
{
    internal CursorInfo(CursorKind kind, string? url, bool hasHotspot, float hotspotX, float hotspotY)
    {
        Kind = kind;
        Url = url;
        HasHotspot = hasHotspot;
        HotspotX = hotspotX;
        HotspotY = hotspotY;
    }

    /// <summary>
    /// The cursor keyword. Never <see cref="CursorKind.Auto"/>: <c>auto</c> is resolved to <see cref="CursorKind.Text"/> over text and
    /// editable text controls and to <see cref="CursorKind.Default"/> elsewhere. With a <see cref="Url"/> it is the fallback keyword.
    /// </summary>
    public CursorKind Kind { get; }

    /// <summary>The first <c>url()</c> of the declaration as an absolute address when it was written in a linked or imported style sheet (relative to that sheet, CSS Values 4 §4.5.1), otherwise exactly as written (the host resolves it against the document), or null when it has none.</summary>
    public string? Url { get; }

    /// <summary>True when the first <c>url()</c> was followed by a hotspot; otherwise the image's own hotspot, or its top-left corner, applies.</summary>
    public bool HasHotspot { get; }

    /// <summary>The hotspot's x offset from the image's left edge, in image pixels; 0 without <see cref="HasHotspot"/>.</summary>
    public float HotspotX { get; }

    /// <summary>The hotspot's y offset from the image's top edge, in image pixels; 0 without <see cref="HasHotspot"/>.</summary>
    public float HotspotY { get; }

    /// <inheritdoc />
    public bool Equals(CursorInfo other) =>
        Kind == other.Kind && string.Equals(Url, other.Url, StringComparison.Ordinal) && HasHotspot == other.HasHotspot && HotspotX.Equals(other.HotspotX) && HotspotY.Equals(other.HotspotY);

    /// <inheritdoc />
    public override bool Equals(object? obj) => obj is CursorInfo other && Equals(other);

    /// <inheritdoc />
    public override int GetHashCode() => HashCode.Combine(Kind, Url, HasHotspot, HotspotX, HotspotY);

    /// <summary>Whether two values are equal.</summary>
    public static bool operator ==(CursorInfo left, CursorInfo right) => left.Equals(right);

    /// <summary>Whether two values differ.</summary>
    public static bool operator !=(CursorInfo left, CursorInfo right) => !left.Equals(right);
}
