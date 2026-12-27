using OneRender.Layout;
using OneRender.Painting;

namespace OneRender.Image;

/// <summary>Options for <see cref="HtmlRender"/>.</summary>
public sealed class HtmlRenderOptions
{
    /// <summary>Viewport width in CSS px, 1 to 16384. Default 800.</summary>
    public int Width { get; init; } = 800;

    /// <summary>Viewport height in CSS px, 1 to 16384. Default 600.</summary>
    public int Height { get; init; } = 600;

    /// <summary>Device pixels per CSS px, 0.01 to 64. The image is <c>Width * DevicePixelRatio</c> pixels wide. Default 1.</summary>
    public float DevicePixelRatio { get; init; } = 1f;

    /// <summary>The address the document is deemed to have, for resolving relative references. Default none.</summary>
    public string? BaseUrl { get; init; }

    /// <summary>
    /// Supplies the bytes of a style sheet, a font file or an image by absolute address, or null when the host does not have it. The
    /// renderer never fetches anything. Default none.
    /// </summary>
    public Func<string, byte[]?>? Resources { get; init; }

    /// <summary>The fonts to use; null uses <see cref="FontProviders.ForCurrentThread"/>.</summary>
    public IFontProvider? Fonts { get; init; }

    /// <summary>The layout to run; null uses the engine's default.</summary>
    public ILayoutEngine? Layout { get; init; }

    /// <summary>
    /// Whether the picture shows scrollbars like a browser window does: a scroll container whose content overflows, and the viewport when the
    /// document is taller or wider than it, get a gutter and a painted track and thumb. Default <see cref="ScrollbarMode.Hidden"/>: a one-shot
    /// picture has nobody to scroll it, so it shows the page alone and layout takes no room for bars; use <see cref="ScrollbarMode.Classic"/> for a
    /// window-like picture.
    /// </summary>
    public ScrollbarMode Scrollbars { get; init; } = ScrollbarMode.Hidden;

    /// <summary>The page color behind everything, painted where the document paints no background. Default opaque white.</summary>
    public PaintColor PageColor { get; init; } = PaintColor.White;

    /// <summary>
    /// The time in milliseconds on the host's clock at which CSS transitions and animations are shown. Null (the default) renders the
    /// cascaded styles with no animation applied. A value starts every animation of the document at 0 and shows the frame at that
    /// time, so an animation with a negative delay, or one sampled at a given time, renders as a browser's screenshot at that time would.
    /// </summary>
    public double? AnimationTime { get; init; }

    /// <summary>How unstyled form controls look. Default <see cref="OneRender.Forms.FormTheme.Desktop"/>; a phone theme draws them as that phone's browser does.</summary>
    public OneRender.Forms.FormTheme FormTheme { get; init; }

    /// <summary>
    /// Whether the host prefers a dark color scheme: the <c>prefers-color-scheme</c> media feature, and the scheme a <c>color-scheme: light dark</c>
    /// page uses. A page that does not opt in with <c>color-scheme</c> stays light. Default false.
    /// </summary>
    public bool PrefersDarkColorScheme { get; init; }

    /// <summary>The work one picture may spend on the paths of its SVG: see <see cref="RasterOptions.MaxSvgPathWork"/>. Default 16,000,000.</summary>
    public long MaxSvgPathWork { get; init; } = SvgWork.Default;

    /// <summary>The values the host gives <c>env()</c> (CSS Environment Variables 1), such as the safe-area insets. The default is the engine's own.</summary>
    public RecursiveAI.OneHtml.Css.EnvironmentValues Environment { get; init; } = RecursiveAI.OneHtml.Css.EnvironmentValues.Default;

    /// <summary>
    /// Whether the document is rendered as if scripting were enabled. Default true: a <c>canvas</c> is a replaced element sized by its <c>width</c> and
    /// <c>height</c> attributes (the engine draws no canvas content). False renders it as with scripting disabled (HTML §15.4.2): a <c>canvas</c> is an
    /// unknown inline element and its fallback content is shown.
    /// </summary>
    public bool ScriptingEnabled { get; init; } = true;

    /// <summary>
    /// The most work the render may spend on effects (filters, shadows, masks, layers), as <see cref="RasterOptions.MaxEffectWork"/>
    /// describes. Effects beyond it are not applied. Default <see cref="RasterOptions.DefaultMaxEffectWork"/>.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is negative.</exception>
    public long MaxEffectWork
    {
        get;
        init
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            field = value;
        }
    } = RasterOptions.DefaultMaxEffectWork;

    /// <summary>
    /// The most bytes of decoded image pixels held for the page, as <see cref="ImageStore.MaxDecodedBytes"/>. Default
    /// <see cref="ImageStore.DefaultMaxDecodedBytes"/> (384 MiB). Must be positive.
    /// </summary>
    public long MaxDecodedImageBytes { get; init; } = ImageStore.DefaultMaxDecodedBytes;
}

/// <summary>
/// The happy path: HTML in, pixels out, in one call. It is built only on the public low level (<see cref="HtmlPage"/>,
/// <see cref="Painter"/>, <see cref="DisplayListRasterizer"/>); a caller who needs control uses those directly.
/// </summary>
public static class HtmlRender
{
    

    /// <summary>Renders <paramref name="html"/> to an RGBA image of the viewport.</summary>
    /// <param name="html">The document source, decoded to text.</param>
    /// <param name="options">Viewport, device-pixel ratio and hooks; null for the defaults.</param>
    /// <param name="cancellationToken">Cancels the render.</param>
    /// <returns>An image of <c>Width * DevicePixelRatio</c> by <c>Height * DevicePixelRatio</c> pixels (rounded up).</returns>
    /// <exception cref="ArgumentNullException"><paramref name="html"/> is null.</exception>
    /// <exception cref="SurfaceTooLargeException">The viewport times the device-pixel ratio is over the rasterizer's surface limits (see <see cref="DisplayListRasterizer.MaxDimension"/>).</exception>
    /// <exception cref="ArgumentOutOfRangeException">The viewport or the device-pixel ratio is out of range.</exception>
    /// <exception cref="RasterizationException">The page holds more than a display list can (<see cref="DisplayListLimits"/>), or drawing it failed.</exception>
    /// <exception cref="OperationCanceledException">Cancelled.</exception>
    public static RgbaImage ToImage(string html, HtmlRenderOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(html);
        options ??= new HtmlRenderOptions();
        ArgumentOutOfRangeException.ThrowIfLessThan(options.Width, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(options.Width, 16384);
        ArgumentOutOfRangeException.ThrowIfLessThan(options.Height, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(options.Height, 16384);
        // The device size is known now: a ratio that pushes the image past the surface limit fails before any layout work.
        double dpr = options.DevicePixelRatio;
        if (double.IsFinite(dpr) && dpr >= 0.01 && dpr <= 64)
        {
            DisplayListRasterizer.CheckSurface((long)Math.Ceiling(options.Width * dpr), (long)Math.Ceiling(options.Height * dpr));
        }

        var images = new ImageStore(options.Resources ?? (static _ => null), options.BaseUrl) { MaxDecodedBytes = options.MaxDecodedImageBytes, Private = true }; // a data: address needs no host
        var pageOptions = new HtmlPageOptions(options.Fonts ?? FontProviders.ForCurrentThread())
        {
            Images = images,
            Replaced = images,
            DevicePixelRatio = options.DevicePixelRatio,
            ViewportWidth = options.Width,
            ViewportHeight = options.Height,
            BaseUrl = options.BaseUrl,
            StylesheetBytes = options.Resources,
            Layout = options.Layout,
            AnimationTime = options.AnimationTime,
            PrefersDarkColorScheme = options.PrefersDarkColorScheme,
            Environment = options.Environment,
            Scrollbars = options.Scrollbars,
            ScriptingEnabled = options.ScriptingEnabled,
            FormTheme = options.FormTheme,
        };
        HtmlPage page = HtmlPage.Create(html, pageOptions, cancellationToken);
        var list = new DisplayList();
        try
        {
            page.Paint(list, null, cancellationToken);
        }
        catch (DisplayListLimitException ex)
        {
            throw new RasterizationException("The page is too large to draw: " + ex.Message, ex);
        }

        int w = (int)Math.Ceiling(options.Width * options.DevicePixelRatio);
        int h = (int)Math.Ceiling(options.Height * options.DevicePixelRatio);
        return DisplayListRasterizer.Render(list, w, h, new RasterOptions { DevicePixelRatio = options.DevicePixelRatio, Background = options.PageColor, Images = images, SvgFontCatalog = pageOptions.Fonts.Catalog, MaxSvgPathWork = options.MaxSvgPathWork, MaxEffectWork = options.MaxEffectWork }, cancellationToken);
    }
}
