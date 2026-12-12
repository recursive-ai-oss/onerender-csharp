using OneRender.Painting;

namespace OneRender.Image;

public static partial class DisplayListRasterizer
{
    /// <summary>
    /// Brings a surface that shows the list as it was before a change up to date with the change, given the damage the change left. Where the damage
    /// holds a move (<see cref="DamageRegion.GetMove"/>, what a scroll leaves) the pixels are copied inside the surface and only the rest of the
    /// damage is drawn, so a scroll costs the strip that came into view. The result is the pixels of a full render of the list.
    /// </summary>
    /// <param name="list">The list after the change.</param>
    /// <param name="surface">The image that shows the list before the change; it is updated in place and its size is the surface size.</param>
    /// <param name="damage">What changed, in the list's root space; it is not cleared.</param>
    /// <param name="options">Device-pixel ratio, background and image resolver; null for the defaults.</param>
    /// <param name="cancellationToken">Cancels the drawing between items.</param>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The surface size or the device-pixel ratio is outside the allowed range.</exception>
    /// <exception cref="DisplayListException">The list has unclosed pushes.</exception>
    /// <exception cref="RasterizationException">The drawing failed.</exception>
    /// <exception cref="OperationCanceledException">The token was cancelled.</exception>
    public static void RenderDamage(DisplayList list, RgbaImage surface, DamageRegion damage, RasterOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(list);
        ArgumentNullException.ThrowIfNull(surface);
        ArgumentNullException.ThrowIfNull(damage);
        RasterOptions o = options ?? new RasterOptions();
        CheckArgs(surface.Width, surface.Height, o);
        float dpr = o.DevicePixelRatio;
        RectI copied = default;
        if (damage.MoveCount > 0 && damage.GetMove(0).TryToDevicePixels(dpr, out RectI dst, out int dx, out int dy))
        {
            // The part of the destination whose source is also on the surface.
            int x0 = Math.Max(Math.Max(dst.X, 0), dx), y0 = Math.Max(Math.Max(dst.Y, 0), dy);
            int x1 = Math.Min(Math.Min(dst.Right, surface.Width), surface.Width + dx), y1 = Math.Min(Math.Min(dst.Bottom, surface.Height), surface.Height + dy);
            if (x1 > x0 && y1 > y0)
            {
                CopyMoved(surface, new RectI(x0, y0, x1 - x0, y1 - y0), dx, dy);
                copied = new RectI(x0, y0, x1 - x0, y1 - y0);
            }
        }

        for (int i = 0; i < damage.Count; i++)
        {
            RectF r = damage[i];
            double rx0 = Math.Floor(Math.Max(r.X * (double)dpr, -1e9)) - 1, ry0 = Math.Floor(Math.Max(r.Y * (double)dpr, -1e9)) - 1;
            double rx1 = Math.Ceiling(Math.Min(r.Right * (double)dpr, 1e9)) + 1, ry1 = Math.Ceiling(Math.Min(r.Bottom * (double)dpr, 1e9)) + 1;
            RectI area = new((int)rx0, (int)ry0, (int)(rx1 - rx0), (int)(ry1 - ry0));
            if (copied.IsEmpty || !Overlaps(area, copied))
            {
                RenderRegion(list, surface, area, o, cancellationToken);
                continue;
            }

            // What the copy did not cover: the strips of the area around the copied part.
            int cx0 = Math.Max(area.X, copied.X), cy0 = Math.Max(area.Y, copied.Y), cx1 = Math.Min(area.Right, copied.Right), cy1 = Math.Min(area.Bottom, copied.Bottom);
            RenderStrip(list, surface, new RectI(area.X, area.Y, area.Width, cy0 - area.Y), o, cancellationToken);
            RenderStrip(list, surface, new RectI(area.X, cy1, area.Width, area.Bottom - cy1), o, cancellationToken);
            RenderStrip(list, surface, new RectI(area.X, cy0, cx0 - area.X, cy1 - cy0), o, cancellationToken);
            RenderStrip(list, surface, new RectI(cx1, cy0, area.Right - cx1, cy1 - cy0), o, cancellationToken);
        }

        // What changed after the move was recorded is drawn over the copy, whole: the copied pixels there are the old frame's.
        for (int i = 0; i < damage.AfterMoveCount && !copied.IsEmpty; i++)
        {
            RectF r = damage.GetAfterMove(i);
            double rx0 = Math.Floor(Math.Max(r.X * (double)dpr, -1e9)) - 1, ry0 = Math.Floor(Math.Max(r.Y * (double)dpr, -1e9)) - 1;
            double rx1 = Math.Ceiling(Math.Min(r.Right * (double)dpr, 1e9)) + 1, ry1 = Math.Ceiling(Math.Min(r.Bottom * (double)dpr, 1e9)) + 1;
            RectI area = new((int)rx0, (int)ry0, (int)(rx1 - rx0), (int)(ry1 - ry0));
            if (Overlaps(area, copied))
            {
                RenderRegion(list, surface, area, o, cancellationToken);
            }
        }
    }

    private static bool Overlaps(in RectI a, in RectI b) => a.X < b.Right && b.X < a.Right && a.Y < b.Bottom && b.Y < a.Bottom;

    private static void RenderStrip(DisplayList list, RgbaImage surface, RectI strip, RasterOptions o, CancellationToken ct)
    {
        if (!strip.IsEmpty)
        {
            RenderRegion(list, surface, strip, o, ct);
        }
    }

    // Copies the rows of the destination from where they were, (dx, dy) away, in an order that never reads a row already written.
    private static void CopyMoved(RgbaImage surface, RectI dst, int dx, int dy)
    {
        byte[] px = surface.Pixels;
        int stride = surface.Width * 4, bytes = dst.Width * 4;
        if (dy > 0)
        {
            for (int y = dst.Bottom - 1; y >= dst.Y; y--)
            {
                Array.Copy(px, ((y - dy) * stride) + ((dst.X - dx) * 4), px, (y * stride) + (dst.X * 4), bytes);
            }
        }
        else
        {
            for (int y = dst.Y; y < dst.Bottom; y++)
            {
                Array.Copy(px, ((y - dy) * stride) + ((dst.X - dx) * 4), px, (y * stride) + (dst.X * 4), bytes);
            }
        }
    }
}
