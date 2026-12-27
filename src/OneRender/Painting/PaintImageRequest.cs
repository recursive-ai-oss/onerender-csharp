using System.Collections.Generic;
using OneRender.Tree;

namespace OneRender.Painting;

/// <summary>
/// What a paint worklet is asked to draw for one <c>paint()</c> image (CSS Painting API 1 section 5, "draw a paint image"). Valid only during
/// the <see cref="IImageSource.TryGetPaintImage"/> call that receives it.
/// </summary>
public readonly struct PaintImageRequest
{
    private readonly Painter? _painter;
    private readonly StyledNode _node;

    internal PaintImageRequest(Painter painter, StyledNode node, string name, IReadOnlyList<string> arguments, double width, double height, double zoom, double devicePixelRatio)
    {
        _painter = painter;
        _node = node;
        Name = name;
        Arguments = arguments;
        Width = width;
        Height = height;
        Zoom = zoom;
        DevicePixelRatio = devicePixelRatio;
    }

    /// <summary>The box being painted (a pseudo-element's own node): a key under which a host may keep the bitmap it drew.</summary>
    public StyledNode Node => _node;

    /// <summary>The name the function gives, which a worklet registers.</summary>
    public string Name { get; }

    /// <summary>The arguments after the name, split at top-level commas, as their trimmed CSS text; not empty strings. At most 64.</summary>
    public IReadOnlyList<string> Arguments { get; }

    /// <summary>The width of the concrete object size in CSS px without <c>zoom</c>: the width the worklet's <c>paint()</c> is given. Above 0.</summary>
    public double Width { get; }

    /// <summary>The height of the concrete object size in CSS px without <c>zoom</c>. Above 0.</summary>
    public double Height { get; }

    /// <summary>The effective <c>zoom</c> of the box; 1 when none. The drawing covers <see cref="Width"/> times this.</summary>
    public double Zoom { get; }

    /// <summary>Device pixels per CSS px of the paint.</summary>
    public double DevicePixelRatio { get; }

    /// <summary>
    /// A picture the page's image source supplies, for a worklet that draws an image property. The painter remembers the question, and the page is
    /// painted again when the answer changes, as when the picture arrives.
    /// </summary>
    /// <param name="address">The picture's address as the property's value gives it.</param>
    /// <param name="image">The picture, as <see cref="IImageSource.TryGetImage(string, out ImageInfo)"/> answers.</param>
    /// <returns>False when the source has no picture there now.</returns>
    public bool TryGetImage(string address, out ImageInfo image)
    {
        image = default;
        return _painter is not null && _painter.ReadPaintPicture(address, out image);
    }

    /// <summary>
    /// The computed value of a property on the box being painted, a pseudo-element's own included, as <c>getComputedStyle()</c> writes it;
    /// a running animation's value is the one returned. The painter remembers what was read, and a page whose value of it changed is painted again.
    /// </summary>
    /// <param name="property">A longhand name in lower case, or a custom property as written.</param>
    /// <returns>The value; the empty string for an unset custom property; null when the property is not known.</returns>
    public string? GetPropertyValue(string property) => _painter?.ReadPaintInput(_node, property);
}
