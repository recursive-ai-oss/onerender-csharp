using System;
using System.Collections.Generic;
using OneRender.Style;
using RecursiveAI.OneHtml;

namespace OneRender.Tree;

public sealed partial class HtmlFrontEnd
{
    // Each image a style asked the host for (list-style-image, content) with the answer the boxes were made from. These leave no node
    // behind when the image is missing, so a changed answer means building the page again.
    private Dictionary<string, StyleImageAnswer>? _styleImages;
    private bool _styleImagesDisagree;

    private readonly record struct StyleImageAnswer(bool Supplied, double Width, double Height, bool Sized, double NaturalWidth, double NaturalHeight, double Ratio);

    private StyleImageAnswer AskStyleImage(string address, IResourceResolver? resolver)
    {
        Painting.ImageInfo info = default;
        bool supplied = Images is not null && Images.TryGetImage(address, out info);
        double width = 0, height = 0, ratio = 0;
        bool sized = resolver is not null && resolver.TryGetNaturalSize(ReplacedKind.Image, address, out width, out height);
        if (sized && !resolver!.TryGetNaturalRatio(ReplacedKind.Image, address, out ratio))
        {
            ratio = 0;
        }

        return new StyleImageAnswer(supplied, supplied ? info.Width : 0, supplied ? info.Height : 0, sized, sized ? width : 0, sized ? height : 0, ratio);
    }

    private void NoteStyleImage(string address)
    {
        StyleImageAnswer answer = AskStyleImage(address, _tree.Resolver);
        _styleImages ??= new Dictionary<string, StyleImageAnswer>(StringComparer.Ordinal);
        if (!_styleImages.TryAdd(address, answer) && !_styleImages[address].Equals(answer))
        {
            // Boxes made earlier saw another answer than this one.
            _styleImagesDisagree = true;
        }
    }

    /// <summary>True when the host now answers differently for an image some style asked for: the boxes made from it are stale.</summary>
    internal bool StyleImagesMoved(IResourceResolver resolver)
    {
        if (_styleImagesDisagree)
        {
            return true;
        }

        if (_styleImages is null)
        {
            return false;
        }

        foreach (KeyValuePair<string, StyleImageAnswer> asked in _styleImages)
        {
            if (!AskStyleImage(asked.Key, resolver).Equals(asked.Value))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Asks the host again about a video. False when its picture has another size than the box was made with; otherwise only what is
    /// painted can differ, and <paramref name="repaint"/> says whether it may.
    /// </summary>
    internal bool RefreshVideo(Node element, int idx, IResourceResolver resolver, out bool repaint)
    {
        repaint = false;
        if (_tree.ReplacedOf(idx) != ReplacedKind.Video)
        {
            return false;
        }

        bool hasFrame = TryVideoFrame(element, out Painting.ImageInfo frame);
        if (!TryVideoSize(element, hasFrame, in frame, out double width, out double height))
        {
            // Without a picture the poster gives the size, and without that the source or the default.
            if (element.GetAttribute("poster") is { Length: > 0 } poster && Images is not null && Images.TryGetImage(poster, true, out Painting.ImageInfo info)
                && info.Width > 0 && info.Height > 0)
            {
                (width, height) = (info.Width, info.Height);
                repaint = true;
            }
            else if (!(resolver.TryGetNaturalSize(ReplacedKind.Video, ImageSourceOf(element, ReplacedKind.Video), out width, out height) && width >= 0 && height >= 0))
            {
                (width, height) = (300, 150);
            }
        }

        if (!_tree.NaturalWidthOf(idx).Equals(width) || !_tree.NaturalHeightOf(idx).Equals(height))
        {
            return false;
        }

        repaint |= TakeHandle(idx, hasFrame ? frame.Handle : null) || element.GetAttribute("poster") is { Length: > 0 };
        return true;
    }

    /// <summary>
    /// Gives an img's box the picture the host now has, where the box stands: it was already replaced content, and no rule about a missing
    /// image shaped it. False when the box has to be made again. A box marked as broken still needs its style computed again.
    /// </summary>
    internal bool TryTakeImage(Node element, int idx, IResourceResolver resolver)
    {
        ref readonly ComputedValues v = ref _tree.Styles[_tree.StyleOf(idx)];
        if (_tree.ReplacedOf(idx) != ReplacedKind.Image || v.BrokenImage is not (0 or 1 or 4) || v.ImageOrientationNone || ShowsNothing(element))
        {
            return false;
        }

        ReadOnlySpan<char> source = ImageSourceOf(element, ReplacedKind.Image);
        if (!resolver.TryGetNaturalSize(ReplacedKind.Image, source, out double width, out double height) || width < 0 || height < 0)
        {
            return false;
        }

        _tree.SetDefaultNaturalSize(idx, ReplacedKind.Image, source);
        _tree.SetReplacedSource(idx, source);
        return true;
    }
}
