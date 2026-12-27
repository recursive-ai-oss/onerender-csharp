using System.Collections.Generic;

namespace OneRender.Painting;

public sealed partial class Painter
{
    // What the image source answered for each address the list was painted with. An image that arrives or is replaced can sit behind a box
    // that did not change (a background, a list marker), which a patch of the changed boxes would miss.
    private const int MaxAsked = 4096;
    private readonly Dictionary<(string Address, bool Stored), ImageInfo> _asked = [];
    private bool _askedOverflow;

    private void ForgetAsked()
    {
        _asked.Clear();
        _askedOverflow = false;
    }

    private void NoteAsked(string address, bool stored, in ImageInfo answer)
    {
        if (_asked.Count < MaxAsked || _asked.ContainsKey((address, stored)))
        {
            _asked[(address, stored)] = answer;
        }
        else
        {
            _askedOverflow = true;
        }
    }

    // The frames an animated image moved between, old handle to new, for the call that is running.
    private readonly Dictionary<int, ImageHandle> _frameSwaps = [];
    private readonly List<((string Address, bool Stored) Key, ImageInfo Info)> _frameAsked = [];

    /// <summary>
    /// Writes the new frame of each animated image over the old one in the retained list (CSS Images 3 §5: the picture's size stays, so nothing else does). Each
    /// frame has a handle of its own, so this is all a full paint would change for them. False when that cannot be told; the caller paints in full.
    /// </summary>
    internal bool TrySwapImageFrames(RetainedDisplayList retained, IImageSource? images)
    {
        // Pictures inside frames are no concern here: the patch that follows paints each frame again, or the page is painted in full.
        if (images is null || _askedOverflow || !ReferenceEquals(_journalRetained, retained) || !_journalValid)
        {
            return false;
        }

        _frameSwaps.Clear();
        _frameAsked.Clear();
        foreach (KeyValuePair<(string Address, bool Stored), ImageInfo> asked in _asked)
        {
            // Something that arrived or changed its size is not a frame: ImagesMoved judges it.
            if (images.TryGetImage(asked.Key.Address, asked.Key.Stored, out ImageInfo now) && !now.Equals(asked.Value)
                && now.Equals(asked.Value with { Handle = now.Handle }))
            {
                _frameSwaps[asked.Value.Handle.Value] = now.Handle;
                _frameAsked.Add((asked.Key, now));
            }
        }

        if (_frameSwaps.Count == 0)
        {
            return true;
        }

        foreach (((string Address, bool Stored) key, ImageInfo info) in _frameAsked)
        {
            _asked[key] = info;
        }

        DisplayList list = retained.Current;
        for (int i = 0; i < list.Count; i++)
        {
            DisplayItem item = list[i];
            if (item.Kind == ItemKind.SvgImage && item.SvgImageCount > 0)
            {
                SwapSvgFrames(list, in item, retained.Damage);
                continue;
            }

            // A filter's picture cannot be swapped in place: the list is painted again.
            if (item.Kind is ItemKind.PushFilter or ItemKind.BackdropFilter && SwapsFilterPicture(in item))
            {
                _journalValid = false;
                return false;
            }

            if (item.Kind != ItemKind.Image || !_frameSwaps.TryGetValue(item.Image.Value, out ImageHandle next))
            {
                continue;
            }

            ItemId id = item.Id;
            RectF source = item.ImageSource, destination = item.ImageDestination, area = item.ImageTileArea;
            float gapX = item.ImageTileGapX, gapY = item.ImageTileGapY;
            bool tiled = item.IsTiledImage;
            ImageSampling sampling = item.Sampling;
            list.BeginRewrite(i, 1, retained.Damage);
            if (tiled)
            {
                list.DrawImageTiled(id, next, source, destination, area, gapX, gapY, sampling);
            }
            else
            {
                list.DrawImage(id, next, source, destination, sampling);
            }

            if (!list.EndRewrite())
            {
                _journalValid = false;
                return false;
            }
        }

        return true;
    }

    private bool SwapsFilterPicture(in DisplayItem item)
    {
        for (int op = 0; op < item.FilterOpCount; op++)
        {
            int count = item.GetFilterImageCount(op);
            for (int i = 0; i < count; i++)
            {
                if (item.GetFilterImage(op, i) is { } handle && _frameSwaps.ContainsKey(handle.Value))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private ImageHandle?[] _svgFrames = new ImageHandle?[4];

    // The same for the animated pictures an inline svg names.
    private void SwapSvgFrames(DisplayList list, in DisplayItem item, DamageRegion damage)
    {
        int count = item.SvgImageCount;
        if (_svgFrames.Length < count)
        {
            _svgFrames = new ImageHandle?[count];
        }

        bool swapped = false;
        for (int i = 0; i < count; i++)
        {
            ImageHandle? image = item.GetSvgImage(i);
            if (image is { } handle && _frameSwaps.TryGetValue(handle.Value, out ImageHandle next))
            {
                image = next;
                swapped = true;
            }

            _svgFrames[i] = image;
        }

        if (swapped)
        {
            list.PatchSvg(item.Id, item.SvgMarkup!, _svgFrames.AsSpan(0, count), damage);
        }
    }

    /// <summary>True when the source now answers differently for some address the list was painted with, or when that cannot be told.</summary>
    internal bool ImagesMoved(IImageSource? images)
    {
        // What a document in a frame was told is no matter here: a patch paints every frame again (see ShowsFrames).
        if (_askedOverflow)
        {
            return true;
        }

        foreach (KeyValuePair<(string Address, bool Stored), ImageInfo> asked in _asked)
        {
            ImageInfo now = default;
            if (images is null || !images.TryGetImage(asked.Key.Address, asked.Key.Stored, out now))
            {
                now = default;
            }

            if (!now.Equals(asked.Value))
            {
                return true;
            }
        }

        return false;
    }
}
