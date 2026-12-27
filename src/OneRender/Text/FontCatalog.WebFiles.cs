using OneRender.Style;

namespace OneRender.Text;

/// <summary>The file behind a loaded <c>@font-face</c> face, as <see cref="FontCatalog.GetLoadedWebFonts"/> lists it.</summary>
/// <param name="Family">The family name the rule defines.</param>
/// <param name="Weight">The weight the face is for, 1 to 1000; the nearest to 400 inside the rule's range when it gives one.</param>
/// <param name="Italic">True when the face is italic or oblique.</param>
/// <param name="Data">The file's bytes as the resource resolver returned them; not copied, so do not change them.</param>
public readonly record struct WebFontFile(string Family, int Weight, bool Italic, ReadOnlyMemory<byte> Data)
{
    // The array behind Data, for a drawing backend that can read a font where it is.
    internal byte[]? Bytes { get; init; }
}

public sealed partial class FontCatalog
{
    /// <summary>
    /// The <c>@font-face</c> faces that have loaded from a file so far, in the order their rules were added. A face loads the first time text
    /// needs it, so a face nothing has used yet is not listed, nor is a face from a <c>local()</c> source or an installed font. A drawing backend
    /// that draws text on its own (inline SVG) takes these to draw with the same files as the page.
    /// </summary>
    /// <returns>A new list; empty when there are none.</returns>
    public IReadOnlyList<WebFontFile> GetLoadedWebFonts()
    {
        var list = new List<WebFontFile>();
        foreach (List<FaceEntry> entries in _web.Values)
        {
            foreach (FaceEntry e in entries)
            {
                if (e.Source is { } bytes && e.Face is not null)
                {
                    // A weight range is one variable face: it is registered at the weight nearest 400 and the drawing backend sets the axis.
                    int weight = (int)Math.Round(Math.Clamp(400f, e.WeightMin, e.WeightMax));
                    list.Add(new WebFontFile(e.Family, Math.Clamp(weight, 1, 1000), e.Style != FontStyleKind.Normal, bytes) { Bytes = bytes });
                }
            }
        }

        return list;
    }

    // Whether GetLoadedWebFonts has a family the markup names, without making the list: asked each time a drawing with text is drawn.
    internal bool NamesLoadedWebFont(string markup)
    {
        foreach (List<FaceEntry> entries in _web.Values)
        {
            foreach (FaceEntry e in entries)
            {
                if (e.Source is not null && e.Face is not null && markup.Contains(e.Family, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }
        }

        return false;
    }
}
