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

    /// <summary>True when the source now answers differently for some address the list was painted with, or when that cannot be told.</summary>
    internal bool ImagesMoved(IImageSource? images)
    {
        // A document shown in a frame asks through a painter of its own.
        if (_askedOverflow || _painted.Count != 0)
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
