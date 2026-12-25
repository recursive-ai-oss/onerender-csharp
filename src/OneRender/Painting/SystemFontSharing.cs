using OneRender.Layout;
using OneRender.Text;

namespace OneRender.Painting;

// SVG text is drawn by the backend's SVG engine, not from shaped glyph runs, so the backend needs the page's installed fonts itself. The
// painter leaves them on the list, for inline SVG, and with the image source, for SVG pictures, so a host has nothing to set.
internal interface ISystemFontSink
{
    ISystemFontProvider? SystemFonts { set; }
}

public sealed partial class DisplayList
{
    internal ISystemFontProvider? SystemFonts { get; set; }
}

public sealed partial class Painter
{
    private static void ShareSystemFonts(DisplayList list, IFontProvider? fonts, IImageSource? images)
    {
        list.SystemFonts = (fonts as TextFontProvider)?.Catalog.SystemFonts;
        if (images is ISystemFontSink sink)
        {
            sink.SystemFonts = list.SystemFonts;
        }
    }
}
