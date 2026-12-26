using System;
using OneImage.Drawing;

namespace OneRender.Image;

// The rectangles a drawing clips and fills with come back unchanged when a page or a strip of it is drawn again, and a path cannot be
// changed once built, so the last ones are kept: a few per thread, each a few hundred bytes, up to 256 of them.
internal static class RectPaths
{
    // A scrolled page draws several hundred different rectangles in turn.
    private const int Slots = 256;

    [ThreadStatic]
    private static (float X, float Y, float Width, float Height, Path? Path)[]? s_kept;

    public static Path Get(float x, float y, float width, float height)
    {
        var kept = s_kept ??= new (float, float, float, float, Path?)[Slots];
        ref var slot = ref kept[(HashCode.Combine(x, y, width, height) & int.MaxValue) % Slots];
        if (slot.Path is null || slot.X != x || slot.Y != y || slot.Width != width || slot.Height != height)
        {
            slot = (x, y, width, height, Path.Rectangle(x, y, width, height));
        }

        return slot.Path;
    }
}
