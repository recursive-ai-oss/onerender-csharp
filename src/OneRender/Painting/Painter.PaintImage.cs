using System;
using System.Collections.Generic;
using OneRender.Style;
using OneRender.Tree;

namespace OneRender.Painting;

// CSS Painting API 1: paint() images are bitmaps the host draws for the size of the area; the painter only says what it needs.
public sealed partial class Painter
{
    // A page cannot make the list of remembered values grow without end; past this every later paint is a full one.
    private const int MaxPaintInputs = 8192;
    private readonly Dictionary<(StyledNode Node, string Property), string?> _paintInputs = [];
    private bool _paintInputsOverflow;

    private bool TryPaintImage(int f, ImageSpec image, double width, double height, in ComputedValues v, out ImageInfo info)
    {
        info = default;
        double zoom = v.Zoom > 0 ? v.Zoom : 1;
        if (_images is null || image.Painted is not { } function || !(width > 0) || !(height > 0) || !double.IsFinite(width + height))
        {
            return false;
        }

        Box box = _boxes.Make(_tree.BoxOf(f));
        while (box.Node.IsNull && !box.Parent.IsNull)
        {
            box = box.Parent;
        }

        var request = new PaintImageRequest(this, box.Node, function.Name, function.Arguments, width / zoom, height / zoom, zoom, _dpr);
        return _images.TryGetPaintImage(in request, out info) && info.Width > 0 && info.Height > 0;
    }

    internal bool ReadPaintPicture(string address, out ImageInfo image)
    {
        ArgumentNullException.ThrowIfNull(address);
        return TryImage(address, out image);
    }

    internal string? ReadPaintInput(StyledNode node, string property)
    {
        ArgumentNullException.ThrowIfNull(property);
        string? value = ComputedStyleSerializer.Get(node, property);
        if (_paintInputs.Count < MaxPaintInputs || _paintInputs.ContainsKey((node, property)))
        {
            _paintInputs[(node, property)] = value;
        }
        else
        {
            _paintInputsOverflow = true;
        }

        return value;
    }

    /// <summary>True when a value a paint worklet read is no longer what it was; its boxes may not have changed otherwise.</summary>
    internal bool PaintInputsChanged()
    {
        if (_paintInputsOverflow)
        {
            return true;
        }

        if (_paintInputs.Count == 0)
        {
            return false;
        }

        foreach (KeyValuePair<(StyledNode Node, string Property), string?> read in _paintInputs)
        {
            if (read.Key.Node.IsValid && !string.Equals(ComputedStyleSerializer.Get(read.Key.Node, read.Key.Property), read.Value, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private void ForgetPaintInputs()
    {
        _paintInputs.Clear();
        _paintInputsOverflow = false;
    }
}
