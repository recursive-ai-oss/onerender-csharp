using OneRender.Style;

namespace OneRender.Painting;

// CSS Images 4 section 2.6: cross-fade() is the weighted average of its arguments in premultiplied color, which is what the sum of
// plus-lighter groups at each argument's weight as opacity computes (Compositing 2: plus-lighter adds premultiplied colors).
public sealed partial class Painter
{
    private const int PartCrossFade = 50;
    private const int MaxCrossFadeParts = 256;

    /// <summary>
    /// The natural size of a cross-fade (section 2.6.1): the average of the natural sizes of its image arguments weighted by their
    /// percentages (normalized over those arguments); colors and images without a size take no part. False when no argument has a size.
    /// </summary>
    internal static bool CrossFadeNaturalSize(ImageSpec fade, IImageSource? images, bool storedOrientation, out double width, out double height)
    {
        width = height = 0;
        double weight = 0;
        if (images is null || fade.FadeItems is not { } items)
        {
            return false;
        }

        foreach (CrossFadeItem item in items)
        {
            if (item.Image is not { Kind: ImageSourceKind.Url } img || item.Percent <= 0 || !images.TryGetImage(img.Url!, storedOrientation, out ImageInfo info) || !(info.Width > 0) || !(info.Height > 0))
            {
                continue;
            }

            width += item.Percent * info.Width / img.Resolution;
            height += item.Percent * info.Height / img.Resolution;
            weight += item.Percent;
        }

        if (!(weight > 0))
        {
            return false;
        }

        width /= weight;
        height /= weight;
        return true;
    }

    // Draws the cross-fade into the tile, each argument rescaled to the tile (section 2.6.2). Percentages that sum past 100% are rescaled
    // to 100%; a shortfall is transparent black, which adds nothing. `salt` keeps the item ids of different tiles and layers apart.
    private void PaintCrossFade(int f, int salt, ImageSpec fade, in RectF tile, PaintColor cur, bool storedOrientation, ImageSampling sampling)
    {
        if (fade.FadeItems is not { } items || tile.IsEmpty || _scopes + 3 >= MaxScopes)
        {
            return;
        }

        double sum = 0;
        foreach (CrossFadeItem item in items)
        {
            sum += item.Percent;
        }

        double scale = sum > 100 ? 100 / sum : 1;
        if (AverageColors(items, scale, cur, out PaintColor average))
        {
            // Only colors: their premultiplied average is one color, computed once instead of through 8-bit layers.
            if (!average.IsTransparent)
            {
                _list.FillRect(CrossFadeId(f, salt, 0), tile, average);
            }

            return;
        }

        _list.PushGroup(CrossFadeId(f, salt, 0), 1f);
        _scopes++;
        for (int k = 0; k < items.Length; k++)
        {
            CrossFadeItem item = items[k];
            float opacity = (float)(item.Percent * scale / 100);
            if (!(opacity > 0) || _scopes + 2 >= MaxScopes)
            {
                continue;
            }

            _list.PushGroup(CrossFadeId(f, salt, 1 + k), opacity, BlendMode.PlusLighter);
            _scopes++;
            ItemId drawId = CrossFadeId(f, salt, 1 + k + MaxCrossFadeParts);
            if (item.Image is null)
            {
                _list.FillRect(drawId, tile, ToColor(item.Color, cur));
            }
            else if (item.Image.Kind == ImageSourceKind.Url)
            {
                if (TryImage(item.Image.Url!, out ImageInfo info, storedOrientation))
                {
                    _list.DrawImage(drawId, info.Handle, default, tile, sampling);
                }
            }
            else if (item.Image.Kind == ImageSourceKind.Gradient)
            {
                _list.FillRect(drawId, tile, MakeGradient(item.Image.Gradient!, tile.X, tile.Y, tile.Width, tile.Height, cur));
            }

            _list.PopGroup();
            _scopes--;
        }

        _list.PopGroup();
        _scopes--;
    }

    private static bool AverageColors(CrossFadeItem[] items, double scale, PaintColor cur, out PaintColor average)
    {
        average = default;
        double a = 0, r = 0, g = 0, b = 0;
        foreach (CrossFadeItem item in items)
        {
            if (item.Image is not null)
            {
                return false;
            }

            PaintColor c = ToColor(item.Color, cur);
            double w = item.Percent * scale / 100;
            a += w * c.A;
            r += w * c.A * c.R;
            g += w * c.A * c.G;
            b += w * c.A * c.B;
        }

        average = a > 0 ? new PaintColor((float)(r / a), (float)(g / a), (float)(b / a), (float)Math.Min(a, 1)) : default;
        return true;
    }

    private ItemId CrossFadeId(int f, int salt, int part) => Id2(f, PartCrossFade, (ushort)(((salt * 521) + part) & 0xFFFF));
}
