namespace OneRender.Painting;

/// <summary>
/// An area of the new frame that is the previous frame's picture moved: what a scroll leaves. A host that keeps the pixels of the last frame copies
/// them by (<see cref="Dx"/>, <see cref="Dy"/>) into <see cref="Destination"/> and draws only the rest of the damage, which is the strip that scrolled
/// into view and the margins that moved content does not reach. A host that ignores moves redraws the damage rectangles, which cover the destination
/// as well, and is right too.
/// </summary>
/// <param name="Destination">The area of the new frame, in root space (CSS pixels), whose pixels are those of the previous frame at <c>Destination - (Dx, Dy)</c>.</param>
/// <param name="Dx">How far the content moved to the right, in CSS pixels.</param>
/// <param name="Dy">How far the content moved down, in CSS pixels.</param>
public readonly record struct DamageMove(RectF Destination, float Dx, float Dy)
{
    /// <summary>
    /// Converts the move to device pixels at a scale. The destination shrinks to whole pixels with one pixel of margin (the edge of a clip is
    /// anti-aliased differently where the content ends), and the move is refused when it is not a whole number of pixels, because content moved by a fraction
    /// of a pixel is drawn differently from content copied.
    /// </summary>
    /// <param name="devicePixelRatio">Device pixels per CSS pixel, greater than 0.</param>
    /// <param name="destination">Receives the destination in device pixels.</param>
    /// <param name="dx">Receives the move to the right in device pixels.</param>
    /// <param name="dy">Receives the move down in device pixels.</param>
    /// <returns>True when the pixels can be copied: the move is whole pixels and the destination is not empty.</returns>
    public bool TryToDevicePixels(float devicePixelRatio, out RectI destination, out int dx, out int dy)
    {
        destination = default;
        dx = 0;
        dy = 0;
        if (!(devicePixelRatio > 0f) || !float.IsFinite(Dx) || !float.IsFinite(Dy) || Destination.IsEmpty)
        {
            return false;
        }

        double sx = Dx * (double)devicePixelRatio, sy = Dy * (double)devicePixelRatio;
        if (Math.Abs(sx) > 1e8 || Math.Abs(sy) > 1e8 || Math.Abs(sx - Math.Round(sx)) > 1e-3 || Math.Abs(sy - Math.Round(sy)) > 1e-3)
        {
            return false;
        }

        double x0 = Math.Ceiling(Destination.X * (double)devicePixelRatio) + 1, y0 = Math.Ceiling(Destination.Y * (double)devicePixelRatio) + 1;
        double x1 = Math.Floor(Destination.Right * (double)devicePixelRatio) - 1, y1 = Math.Floor(Destination.Bottom * (double)devicePixelRatio) - 1;
        if (!(x1 > x0) || !(y1 > y0) || Math.Abs(x0) > 1e8 || Math.Abs(y0) > 1e8 || Math.Abs(x1) > 1e8 || Math.Abs(y1) > 1e8)
        {
            return false;
        }

        destination = new RectI((int)x0, (int)y0, (int)(x1 - x0), (int)(y1 - y0));
        dx = (int)Math.Round(sx);
        dy = (int)Math.Round(sy);
        return dx != 0 || dy != 0;
    }
}
