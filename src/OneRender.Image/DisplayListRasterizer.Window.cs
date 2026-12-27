using OneRender.Painting;

namespace OneRender.Image;

public static partial class DisplayListRasterizer
{
    // How far past the window a drawing reaches to give a backdrop filter or a projection the pixels it reads.
    private const int MaxReadReach = 4096;

    /// <summary>
    /// Draws the part of a list that starts at a device-pixel position into an image of that part's size, optionally with other matrices for some
    /// of its transforms, for example the scroll transforms of <c>Painter.GetScrollTransforms</c>. Pixel (x, y) of <paramref name="target"/> is pixel
    /// (<paramref name="sourceX"/> + x, <paramref name="sourceY"/> + y) of a full render of the list (after
    /// <see cref="DisplayList.PatchTransform"/> with the same matrices). The part may lie anywhere, also past the viewport or at negative positions.
    /// The cost and the memory follow the size of the part, not of the page. A backdrop filter or 3D transform that meets the part makes the drawing
    /// also cover its box, to the right and downwards without a surface edge to stop at.
    /// </summary>
    /// <remarks>
    /// The list is only read, so any number of threads may draw the same list at once, each into its own <paramref name="target"/>. While a call runs
    /// the list must not be changed: no painting or repainting into it, no <c>PatchScroll</c>, <c>PatchTransform</c>, <c>PatchOpacity</c>, clearing
    /// or buffer swap that hands it out as the back list of a <see cref="RetainedDisplayList"/>. Font faces and their glyph outlines are shared and
    /// safe. <see cref="ImageStore"/> is safe to share, also while the page goes on loading images into it; another
    /// <see cref="IImageResolver"/> must allow calls from all the threads and must not change the pixels it gave out. SVG tiles are made per call.
    /// <see cref="RasterOptions.Diagnostics"/> and <see cref="RasterOptions.SvgFontCatalog"/> are not thread-safe: give each thread its own, or none.
    /// </remarks>
    /// <param name="list">The list to draw; it must have no open pushes.</param>
    /// <param name="target">Receives the pixels; its size is the size of the part. All of it is written, background first.</param>
    /// <param name="sourceX">Left edge of the part in device pixels (root space times the pixel ratio), -16777216 to 16777216.</param>
    /// <param name="sourceY">Top edge of the part in device pixels, -16777216 to 16777216.</param>
    /// <param name="transforms">Matrices to use in place of those of the named transform items; of two for one id the later counts. Empty draws the list as it is.</param>
    /// <param name="options">Device-pixel ratio, background and image resolver; null for the defaults.</param>
    /// <param name="cancellationToken">Cancels the drawing between items.</param>
    /// <exception cref="ArgumentNullException"><paramref name="list"/> or <paramref name="target"/> is null.</exception>
    /// <exception cref="ArgumentException">An override names no closed transform item of the list, or its matrix is out of range.</exception>
    /// <exception cref="ArgumentOutOfRangeException">The size, the position or the device-pixel ratio is outside the allowed range.</exception>
    /// <exception cref="DisplayListException">The list has unclosed pushes.</exception>
    /// <exception cref="RasterizationException">The drawing failed.</exception>
    /// <exception cref="OperationCanceledException">The token was cancelled.</exception>
    public static void RenderWindow(DisplayList list, RgbaImage target, int sourceX, int sourceY, ReadOnlySpan<TransformOverride> transforms = default, RasterOptions? options = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(list);
        ArgumentNullException.ThrowIfNull(target);
        RasterOptions o = options ?? new RasterOptions();
        CheckArgs(target.Width, target.Height, o);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(Math.Abs((long)sourceX), 1L << 24, nameof(sourceX));
        ArgumentOutOfRangeException.ThrowIfGreaterThan(Math.Abs((long)sourceY), 1L << 24, nameof(sourceY));
        list.Validate();
        TransformOverrides? overrides = transforms.IsEmpty ? null : new TransformOverrides(list, transforms);

        try
        {
            RectI window = new(sourceX, sourceY, target.Width, target.Height);
            RectI canvas = list.ReadsAroundRegion ? ReadArea(list, window, o.DevicePixelRatio, overrides, cancellationToken) : window;
            using Rasterizer r = new(list, canvas.Width, canvas.Height, o, cancellationToken, canvas, overrides);
            r.Run(new RectI(0, 0, canvas.Width, canvas.Height));
            r.CopyOut(target, window.X - canvas.X, window.Y - canvas.Y);
        }
        catch (Exception ex) when (ex is OneImage.ImageException or OverflowException or ArgumentException or InvalidOperationException or OutOfMemoryException)
        {
            throw new RasterizationException("The display list could not be rasterized: " + ex.Message, ex);
        }
    }

    // The window, grown until it holds the box of every backdrop filter and projection that meets it: those read pixels around what they write.
    // Left of and above the surface there is nothing to read, as in a full render.
    private static RectI ReadArea(DisplayList list, RectI window, float dpr, TransformOverrides? overrides, CancellationToken ct)
    {
        RectI area = window;
        bool grown = true;
        for (int pass = 0; grown && pass < 4; pass++)
        {
            grown = false;
            for (int i = 0; i < list.Count; i++)
            {
                if ((i & 1023) == 0)
                {
                    ct.ThrowIfCancellationRequested();
                }

                DisplayItem it = list[i];
                RectF box = default;
                if (it.Kind == ItemKind.BackdropFilter)
                {
                    box = it.LayerBounds;
                    overrides?.TryMove(i, box, out box);
                }
                else if (it.Kind == ItemKind.PushTransform3D)
                {
                    for (int j = i + 1; j < it.MatchIndex; j++)
                    {
                        RectF b = list[j].RootBounds;
                        box = b.IsEmpty ? box : box.IsEmpty ? b : RectF.Union(box, b);
                    }

                    overrides?.TryMove(i, box, out box);
                }

                if (box.IsEmpty)
                {
                    continue;
                }

                int x0 = (int)Math.Clamp(Math.Floor(box.X * (double)dpr), Math.Max(0, window.X - MaxReadReach), window.Right + MaxReadReach);
                int y0 = (int)Math.Clamp(Math.Floor(box.Y * (double)dpr), Math.Max(0, window.Y - MaxReadReach), window.Bottom + MaxReadReach);
                int x1 = (int)Math.Clamp(Math.Ceiling(box.Right * (double)dpr), window.X - MaxReadReach, window.Right + MaxReadReach);
                int y1 = (int)Math.Clamp(Math.Ceiling(box.Bottom * (double)dpr), window.Y - MaxReadReach, window.Bottom + MaxReadReach);
                if (x1 <= x0 || y1 <= y0 || x0 >= area.Right || x1 <= area.X || y0 >= area.Bottom || y1 <= area.Y)
                {
                    continue;
                }

                int left = Math.Min(area.X, x0), top = Math.Min(area.Y, y0);
                RectI next = new(left, top, Math.Max(area.Right, x1) - left, Math.Max(area.Bottom, y1) - top);
                if (next != area && next.Width <= MaxDimension && next.Height <= MaxDimension && (long)next.Width * next.Height <= MaxPixels)
                {
                    area = next;
                    grown = true;
                }
            }
        }

        return area;
    }
}
