using OneRender.Layout;
using OneRender.Text;

namespace OneRender.Painting;

// SVG text is drawn by the backend's SVG engine, not from shaped glyph runs, so the backend needs the page's fonts itself. The painter
// leaves the installed ones on the list, for inline SVG, and with the image source, for SVG pictures, and the page's catalog on the list,
// for the @font-face files of inline SVG (a picture cannot use them), so a host has nothing to set.
internal interface ISystemFontSink
{
    ISystemFontProvider? SystemFonts { set; }
}

public sealed partial class DisplayList
{
    internal ISystemFontProvider? SystemFonts { get; set; }

    internal FontCatalog? PageFonts { get; set; }
}

public sealed partial class Painter
{
    private static void ShareSystemFonts(DisplayList list, IFontProvider? fonts, IImageSource? images)
    {
        list.PageFonts = (fonts as TextFontProvider)?.Catalog;
        list.SystemFonts = list.PageFonts?.SystemFonts;
        if (images is ISystemFontSink sink)
        {
            sink.SystemFonts = list.SystemFonts;
        }
    }
}
