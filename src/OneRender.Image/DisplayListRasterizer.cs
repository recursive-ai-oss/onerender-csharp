using OneRender.Painting;
using OneRender.Text;

namespace OneRender.Image;

/// <summary>Supplies the pixels behind the <see cref="ImageHandle"/>s of a display list. The rasterizer never loads anything itself.</summary>
public interface IImageResolver
{
    /// <summary>Returns the image for a handle, or null when the host has none (the image item is then skipped).</summary>
    /// <param name="handle">The handle a list item carries.</param>
    /// <returns>The pixels, RGBA, straight alpha, or null.</returns>
    RgbaImage? Resolve(ImageHandle handle);
}

/// <summary>Settings for <see cref="DisplayListRasterizer"/>.</summary>
public sealed class RasterOptions
{
    /// <summary>
    /// Device pixels per CSS pixel; every list coordinate is multiplied by it. Default 1. Must be finite and between 0.01 and 64.
    /// </summary>
    public float DevicePixelRatio { get; set; } = 1f;

    /// <summary>What the surface is cleared to before drawing. Default opaque white; use <see cref="PaintColor.Transparent"/> for a transparent image.</summary>
    public PaintColor Background { get; set; } = PaintColor.White;

    /// <summary>Resolves image handles. Null means every image item is skipped.</summary>
    public IImageResolver? Images { get; set; }

    /// <summary>
    /// Font files (TrueType, OpenType, collections, WOFF or WOFF2) that the text of inline SVG may use, matched by family name, weight and
    /// slant, in addition to the default fonts of the fonts package. Null adds none. The engine never reads fonts from the machine.
    /// </summary>
    public IReadOnlyList<ReadOnlyMemory<byte>>? SvgFontFiles { get; set; }

    /// <summary>
    /// The page's font collection, so text in inline SVG resolves families as the page's own text does: the generic families and names such as
    /// <c>Arial</c> map to the same packaged faces, and the <c>@font-face</c> files the page has loaded are used for the families the SVG names.
    /// Null (the default) takes the collection the list was painted with, and without one uses the packaged faces under their own names.
    /// </summary>
    public FontCatalog? SvgFontCatalog { get; set; }

    /// <summary>Receives a diagnostic for content the rasterizer could not draw (an inline SVG that failed to render or is too large). Null drops them.</summary>
    public DiagnosticBag? Diagnostics { get; set; }

    /// <summary>
    /// The work one rendering may spend on the paths of its SVG documents, estimated from their markup: one for each pixel row a segment
    /// of a path crosses, eight in a document that strokes, and sixteen for each dash. It counts in CSS px, whatever the resolution. A
    /// document that does not fit in what is left is drawn without dashes, else without strokes, else left out, with a <see cref="DiagnosticKind.LimitExceeded"/> diagnostic. Default 16,000,000, some seconds of drawing.
    /// </summary>
    public long MaxSvgPathWork { get; set; } = SvgWork.Default;

    // A budget shared by several rasterizations of one document, such as the pictures of a PDF.
    internal SvgWork? SvgWork { get; set; }

    /// <summary>The default of <see cref="MaxEffectWork"/>: 2,147,483,648.</summary>
    public const long DefaultMaxEffectWork = 1L << 31;

    /// <summary>
    /// The most work one drawing call may spend on effects: filters, backdrop filters, blurred box and text shadows, masks, opacity and
    /// blend layers, projected transforms, SVG filters, and large fills stacked more than 64 deep. The unit is about one pixel through
    /// one simple pass: an effect costs the pixels it processes times a weight (a blur 12, a shadow 12, an opacity layer 4). A picture
    /// of more than 33,554,432 pixels is allowed proportionally more. When an effect does not fit in what is left, it is not applied:
    /// filtered, masked and faded content is drawn without the effect (content that is nearly invisible, opacity below 0.5, is left
    /// out), shadows, backdrop filters and projected content are left out, and one diagnostic says so. The call does not fail.
    /// Default <see cref="DefaultMaxEffectWork"/>; 0 applies no effects; <see cref="long.MaxValue"/> removes the limit.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is negative.</exception>
    public long MaxEffectWork
    {
        get;
        set
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            field = value;
        }
    } = DefaultMaxEffectWork;

    // The PDF writer draws many pictures for one document; they share one budget.
    internal EffectBudget? Budget { get; init; }
}

/// <summary>Rasterizing a display list failed for a reason in the list or the surface size, not in the caller's arguments.</summary>
public sealed class RasterizationException : Exception
{
    /// <summary>Creates the exception.</summary>
    public RasterizationException()
    {
    }

    /// <summary>Creates the exception with a message.</summary>
    /// <param name="message">What went wrong.</param>
    public RasterizationException(string message)
        : base(message)
    {
    }

    /// <summary>Creates the exception with a message and the underlying failure.</summary>
    /// <param name="message">What went wrong.</param>
    /// <param name="innerException">The cause.</param>
    public RasterizationException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>
/// The requested surface is larger than the rasterizer draws: an edge over <see cref="DisplayListRasterizer.MaxDimension"/> device pixels, or more than
/// <see cref="DisplayListRasterizer.MaxPixels"/> in all. It is an <see cref="ArgumentOutOfRangeException"/>, so existing handlers still catch it. A caller with a
/// wider picture, for example the page strip of a paged document, draws it in windows: <c>PagedDocument.PaintContent(list, originX)</c> paints the
/// pages from an origin, and each window is rasterized on its own.
/// </summary>
public sealed class SurfaceTooLargeException : ArgumentOutOfRangeException
{
    /// <summary>Creates the exception.</summary>
    public SurfaceTooLargeException()
    {
    }

    /// <summary>Creates the exception with a message.</summary>
    /// <param name="message">What went wrong.</param>
    public SurfaceTooLargeException(string message)
        : base(null, message)
    {
    }

    /// <summary>Creates the exception with a message and the underlying failure.</summary>
    /// <param name="message">What went wrong.</param>
    /// <param name="innerException">The cause.</param>
    public SurfaceTooLargeException(string message, Exception innerException)
        : base(message, innerException)
    {
    }

    /// <summary>Creates the exception for a surface size.</summary>
    /// <param name="width">The requested width in device pixels.</param>
    /// <param name="height">The requested height in device pixels.</param>
    public SurfaceTooLargeException(long width, long height)
        : base(null, "A " + width + " x " + height + " px surface is larger than the rasterizer draws (at most " + DisplayListRasterizer.MaxDimension + " px on an edge and " + DisplayListRasterizer.MaxPixels + " px in all); draw it in windows.")
    {
        Width = width;
        Height = height;
    }

    /// <summary>The requested width in device pixels, or 0 when not known.</summary>
    public long Width { get; }

    /// <summary>The requested height in device pixels, or 0 when not known.</summary>
    public long Height { get; }
}

/// <summary>
/// The reference rasterizer: draws a <see cref="DisplayList"/> into pixels through oneimage. Every test of the engine's
/// output looks at pixels made here. See docs/display-list.md for what each item means; the notes below say how this
/// backend realizes them.
/// <list type="bullet">
/// <item>No pixel snapping: coordinates are scaled by the device-pixel ratio and anti-aliased as given. A painter that wants crisp
/// edges snaps its rectangles before putting them in the list.</item>
/// <item>Blending is done on encoded sRGB values, as CSS specifies.</item>
/// <item>A group (opacity, blend mode) gets a transparent layer the size of the surface; at most 16 groups may be open at
/// once and live layers may not exceed 128 Mpixel in total.</item>
/// <item>Blurs are clamped to a standard deviation of 256 device pixels.</item>
/// </list>
/// </summary>
public static partial class DisplayListRasterizer
{
    /// <summary>Largest surface edge in device pixels.</summary>
    public const int MaxDimension = 16384;

    /// <summary>Most device pixels a surface may have (64 Mpixel).</summary>
    public const long MaxPixels = 1L << 26;

    /// <summary>Draws the list into a new image.</summary>
    /// <param name="list">The list to draw; it must have no open pushes.</param>
    /// <param name="width">Image width in device pixels, 1 to <see cref="MaxDimension"/>.</param>
    /// <param name="height">Image height in device pixels, 1 to <see cref="MaxDimension"/>.</param>
    /// <param name="options">Device-pixel ratio, background and image resolver; null for the defaults.</param>
    /// <param name="cancellationToken">Cancels the drawing between items.</param>
    /// <returns>An RGBA image, straight alpha, rows top to bottom.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="list"/> is null.</exception>
    /// <exception cref="SurfaceTooLargeException">The size is over <see cref="MaxDimension"/> on an edge or <see cref="MaxPixels"/> in all (an <see cref="ArgumentOutOfRangeException"/>, so it is caught as one).</exception>
    /// <exception cref="ArgumentOutOfRangeException">The size is under 1 or the device-pixel ratio is outside the allowed range.</exception>
    /// <exception cref="DisplayListException">The list has unclosed pushes.</exception>
    /// <exception cref="RasterizationException">The drawing failed, for example because a layer would be too large; a failure inside the imaging library is reported this way, never as its own exception.</exception>
    /// <exception cref="OperationCanceledException">The token was cancelled.</exception>
    public static RgbaImage Render(DisplayList list, int width, int height, RasterOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(list);
        RasterOptions o = options ?? new RasterOptions();
        CheckArgs(width, height, o);
        list.Validate();
        try
        {
            using Rasterizer r = new(list, width, height, o, cancellationToken);
            r.Run(new RectI(0, 0, width, height));
            return r.ToImage();
        }
        catch (Exception ex) when (ex is OneImage.ImageException or OverflowException or ArgumentException or InvalidOperationException or OutOfMemoryException)
        {
            throw new RasterizationException("The display list could not be rasterized: " + ex.Message, ex);
        }
    }

    /// <summary>
    /// Redraws only a region of an existing surface: the region is cleared to the background and every item that touches it is
    /// drawn again, clipped to the region. Pixels outside it are untouched. Use it with <see cref="DamageRegion.ToDevicePixels"/>.
    /// </summary>
    /// <param name="list">The list to draw.</param>
    /// <param name="surface">The image to update in place; its size is the surface size.</param>
    /// <param name="region">The device-pixel rectangle to redraw; it is clamped to the surface.</param>
    /// <param name="options">Device-pixel ratio, background and image resolver; null for the defaults.</param>
    /// <param name="cancellationToken">Cancels the drawing between items.</param>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The surface size or the device-pixel ratio is outside the allowed range.</exception>
    /// <exception cref="DisplayListException">The list has unclosed pushes.</exception>
    /// <exception cref="RasterizationException">The drawing failed.</exception>
    /// <exception cref="OperationCanceledException">The token was cancelled.</exception>
    public static void RenderRegion(DisplayList list, RgbaImage surface, RectI region, RasterOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(list);
        ArgumentNullException.ThrowIfNull(surface);
        RasterOptions o = options ?? new RasterOptions();
        CheckArgs(surface.Width, surface.Height, o);
        list.Validate();
        int x0 = Math.Clamp(region.X, 0, surface.Width), y0 = Math.Clamp(region.Y, 0, surface.Height);
        int x1 = Math.Clamp(region.Right, 0, surface.Width), y1 = Math.Clamp(region.Bottom, 0, surface.Height);
        if (x1 <= x0 || y1 <= y0)
        {
            return;
        }

        try
        {
            RectI area = new(x0, y0, x1 - x0, y1 - y0);
            // The region is cleared before anything is drawn, so no pixel of the surface is read. Items that read pixels around the
            // region (3D projection, backdrop filters) need the whole surface and take the full-size canvas.
            bool windowed = !list.ReadsAroundRegion;
            using Rasterizer r = new(list, surface.Width, surface.Height, o, cancellationToken, windowed ? area : null);
            if (windowed)
            {
                r.Run(new RectI(0, 0, area.Width, area.Height));
                r.StoreWindow(surface);
            }
            else
            {
                r.LoadPixels(surface);
                r.Run(area);
                r.StorePixels(surface, area);
            }
        }
        catch (Exception ex) when (ex is OneImage.ImageException or OverflowException or ArgumentException or InvalidOperationException or OutOfMemoryException)
        {
            throw new RasterizationException("The display list could not be rasterized: " + ex.Message, ex);
        }
    }

    private static void CheckArgs(int width, int height, RasterOptions o)
    {
        CheckSurface(width, height);
        if (!float.IsFinite(o.DevicePixelRatio) || o.DevicePixelRatio < 0.01f || o.DevicePixelRatio > 64f)
        {
            throw new ArgumentOutOfRangeException(nameof(o), "The device-pixel ratio must be between 0.01 and 64.");
        }
    }

    // A surface from 1 x 1 up to MaxDimension on an edge and MaxPixels in all; anything above is the typed SurfaceTooLargeException, before any allocation.
    internal static void CheckSurface(long width, long height)
    {
        if (width < 1 || height < 1)
        {
            throw new ArgumentOutOfRangeException(width < 1 ? nameof(width) : nameof(height), "The surface size must be at least 1 x 1.");
        }

        if (width > MaxDimension || height > MaxDimension || width * height > MaxPixels)
        {
            throw new SurfaceTooLargeException(width, height);
        }
    }
}
