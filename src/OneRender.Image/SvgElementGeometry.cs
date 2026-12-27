using System.Text;
using OneImage.Svg;
using OneRender.Painting;
using OneRender.Text;

namespace OneRender.Image;

/// <summary>
/// Measures the elements of inline SVG with the SVG engine that draws them, so the boxes a page reports for elements inside an
/// <c>svg</c> (<see cref="HtmlPageOptions.SvgGeometry"/>) are the ones in the picture, text included. The box of an element is its object
/// bounding box (SVG 2 section 8.9: fill geometry, no stroke, markers, filter or clip), carried through every transform and the
/// <c>viewBox</c> into the svg's content box.
/// </summary>
public sealed class SvgElementGeometry : ISvgGeometry
{
    private static readonly Lazy<SvgFormat> s_plain = new(() => new SvgFormat(Rasterizer.SvgBoundsLimits, null, new SvgFontOptions { UseSystemFonts = false }), LazyThreadSafetyMode.ExecutionAndPublication);
    private static Lazy<SvgFormat> s_text = NewText();

    private static Lazy<SvgFormat> NewText() => new(() => Rasterizer.BuildSvgTextFormat(null, null, null), LazyThreadSafetyMode.ExecutionAndPublication);

    // Lets go of the format that holds parsed fonts.
    internal static void ReleaseFonts() => Volatile.Write(ref s_text, NewText());

    private readonly FontCatalog? _catalog;
    private readonly IReadOnlyList<ReadOnlyMemory<byte>>? _files;

    /// <summary>Creates a measurer that lays text out with the packaged default fonts.</summary>
    public SvgElementGeometry()
    {
    }

    /// <summary>
    /// Creates a measurer whose text resolves families as the page's does: through <paramref name="catalog"/> (generic families, names such as
    /// <c>Arial</c>, the <c>@font-face</c> files it has loaded) and the extra font files, as <see cref="DisplayListRasterizer"/> draws it.
    /// </summary>
    /// <param name="catalog">The page's font collection; null uses the packaged faces under their own names.</param>
    /// <param name="fontFiles">Font files that SVG text may use in addition to the packaged fonts; null adds none.</param>
    public SvgElementGeometry(FontCatalog? catalog, IReadOnlyList<ReadOnlyMemory<byte>>? fontFiles = null)
    {
        _catalog = catalog;
        _files = fontFiles is { Count: > 0 } ? fontFiles : null;
    }

    /// <inheritdoc/>
    public bool TryMeasure(string markup, double width, double height, List<SvgElementRect> into)
    {
        ArgumentNullException.ThrowIfNull(markup);
        ArgumentNullException.ThrowIfNull(into);
        if (!(width > 0) || !(height > 0))
        {
            return false;
        }

        try
        {
            string sized = SvgMarkup.WithSize(markup, (float)width, (float)height, default);
            SvgFormat format = !markup.Contains("<text", StringComparison.Ordinal) ? s_plain.Value
                : _files is null && _catalog?.GetLoadedWebFonts().Count is null or 0 ? Volatile.Read(ref s_text).Value
                : Rasterizer.BuildSvgTextFormat(_files, _catalog, markup);
            SvgElementBounds bounds = SvgElementBounds.Load(Encoding.UTF8.GetBytes(sized), format);
            foreach (SvgBoundedElement e in bounds.Elements)
            {
                if (bounds.TryGetBox(e.Node, out SvgBox box))
                {
                    SvgRect v = box.Viewport;
                    into.Add(new SvgElementRect(e.Node, e.Name, v.X, v.Y, v.Width, v.Height));
                }
            }

            return true;
        }
        catch (Exception ex) when (ex is OneImage.ImageException or ArgumentException or InvalidOperationException or FormatException)
        {
            return false;
        }
    }
}
