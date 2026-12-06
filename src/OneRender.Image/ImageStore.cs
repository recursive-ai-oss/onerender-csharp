using OneImage;
using OneRender.Painting;
using OneRender.Tree;
using OneRender.Style;
using ImageInfo = OneRender.Painting.ImageInfo;

namespace OneRender.Image;

/// <summary>
/// Decodes the images a document refers to through oneimage, from bytes the host supplies, and answers all three questions the
/// engine and the rasterizer ask: how big is it (layout), what is its handle (painting), and what are its pixels (rasterizing).
/// Nothing is fetched here: <c>resources</c> is the host's lookup.
/// </summary>
/// <remarks>Each address is looked up and decoded once; a failure is remembered too. Not thread-safe.</remarks>
public sealed class ImageStore : IImageSource, IImageResolver, IResourceResolver
{
    private readonly Func<string, byte[]?> _resources;
    private readonly string? _baseUrl;
    private readonly Dictionary<string, int> _byAddress = new(StringComparer.Ordinal);
    private readonly List<RgbaImage?> _images = [];
    private readonly List<SvgImage?> _svg = [];

    /// <summary>Creates a store.</summary>
    /// <param name="resources">Returns the encoded bytes of an image by absolute address, or null when the host does not have it.</param>
    /// <param name="baseUrl">The document's address; relative references resolve against it before the host is asked. May be null.</param>
    /// <exception cref="ArgumentNullException"><paramref name="resources"/> is null.</exception>
    public ImageStore(Func<string, byte[]?> resources, string? baseUrl = null)
    {
        ArgumentNullException.ThrowIfNull(resources);
        _resources = resources;
        _baseUrl = baseUrl;
    }

    /// <summary>Registers decoded pixels for an address, replacing whatever the resolver would give.</summary>
    /// <param name="address">The address as written in the document.</param>
    /// <param name="image">The pixels.</param>
    public void Add(string address, RgbaImage image)
    {
        ArgumentNullException.ThrowIfNull(address);
        ArgumentNullException.ThrowIfNull(image);
        _byAddress[address] = _images.Count;
        _images.Add(image);
        _svg.Add(null);
    }

    /// <inheritdoc/>
    public bool TryGetImage(string address, out ImageInfo image) => TryGetImage(address, false, out image);

    /// <inheritdoc/>
    public bool TryGetImage(string address, bool storedOrientation, out ImageInfo image)
    {
        image = default;
        int index = Lookup(address, storedOrientation);
        if (_svg[index] is { } vector)
        {
            image = new ImageInfo(new ImageHandle(index), vector.Width, vector.Height);
            return true;
        }

        RgbaImage? img = _images[index];
        if (img is null)
        {
            return false;
        }

        image = new ImageInfo(new ImageHandle(index), img.Width, img.Height);
        return true;
    }

    /// <summary>
    /// HTML §4.8.4.3, reduced to what needs no viewport or network: an <c>img</c> inside a <c>picture</c> shows the first preceding
    /// <c>source</c> sibling that has a <c>srcset</c>, no <c>media</c> condition (or <c>all</c>) and an image type this store can decode;
    /// an <c>img</c> with a <c>srcset</c> and no <c>src</c> shows the first candidate of the <c>srcset</c>. Density and width descriptors
    /// are ignored: the first candidate wins.
    /// </summary>
    /// <param name="element">The <c>img</c> element.</param>
    /// <param name="address">The chosen address as written in the document.</param>
    /// <returns>False when the <c>src</c> attribute applies.</returns>
    public bool TryGetElementSource(RecursiveAI.OneHtml.Node element, out string address)
    {
        address = string.Empty;
        RecursiveAI.OneHtml.Node parent = element.Parent;
        if (!parent.IsNull && parent.IsElement && parent.LocalName.Equals("picture", StringComparison.Ordinal))
        {
            for (RecursiveAI.OneHtml.Node s = parent.FirstChild; !s.IsNull && s.Index != element.Index; s = s.NextSibling)
            {
                if (!s.IsElement || !s.LocalName.Equals("source", StringComparison.Ordinal))
                {
                    continue;
                }

                string? media = s.GetAttribute("media");
                if (media is { Length: > 0 } && !media.AsSpan().Trim().Equals("all", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                string? type = s.GetAttribute("type");
                if (type is { Length: > 0 } && !IsImageType(type.AsSpan().Trim()))
                {
                    continue;
                }

                if (FirstCandidate(s.GetAttribute("srcset"), out address))
                {
                    return true;
                }
            }
        }

        return element.GetAttribute("src") is not { Length: > 0 } && FirstCandidate(element.GetAttribute("srcset"), out address);
    }

    private static bool IsImageType(ReadOnlySpan<char> type) =>
        type.Equals("image/png", StringComparison.OrdinalIgnoreCase) || type.Equals("image/jpeg", StringComparison.OrdinalIgnoreCase)
        || type.Equals("image/gif", StringComparison.OrdinalIgnoreCase) || type.Equals("image/webp", StringComparison.OrdinalIgnoreCase)
        || type.Equals("image/bmp", StringComparison.OrdinalIgnoreCase) || type.Equals("image/svg+xml", StringComparison.OrdinalIgnoreCase);

    private static bool FirstCandidate(string? srcset, out string url)
    {
        url = string.Empty;
        if (srcset is null)
        {
            return false;
        }

        ReadOnlySpan<char> s = srcset.AsSpan().Trim();
        int end = 0;
        while (end < s.Length && !char.IsWhiteSpace(s[end]))
        {
            end++;
        }

        ReadOnlySpan<char> u = s[..end].TrimEnd(',');
        if (u.IsEmpty)
        {
            return false;
        }

        url = u.ToString();
        return true;
    }

    /// <inheritdoc/>
    public RgbaImage? Resolve(ImageHandle handle)
    {
        if ((uint)handle.Value >= (uint)_images.Count)
        {
            return null;
        }

        // A vector image has pixels only for consumers that cannot draw vectors: its natural size, or 300 by 150 without one.
        if (_images[handle.Value] is null && _svg[handle.Value] is { } vector)
        {
            double w = vector.Width > 0 ? vector.Width : 300, h = vector.Height > 0 ? vector.Height : 150;
            _images[handle.Value] = SvgRaster.Render(vector.Markup, (float)w, (float)h, PaintColor.Black, 1f);
        }

        return _images[handle.Value];
    }

    /// <summary>The vector source of an SVG image, or null for a bitmap, so the rasterizer can draw it at the size it is shown at.</summary>
    internal SvgImage? GetSvg(ImageHandle handle) => (uint)handle.Value < (uint)_svg.Count ? _svg[handle.Value] : null;

    /// <inheritdoc/>
    public bool TryGetNaturalSize(ReplacedKind kind, ReadOnlySpan<char> source, out double width, out double height)
    {
        width = height = 0;
        if ((kind != ReplacedKind.Image && kind != ReplacedKind.Embedded && kind != ReplacedKind.Video) || source.IsEmpty || !TryGetImage(source.ToString(), out ImageInfo info))
        {
            return false;
        }

        width = info.Width;
        height = info.Height;
        if (kind == ReplacedKind.Embedded && (!(width > 0) && !(height > 0) || GetSvg(info.Handle) is { RatioOnly: true }))
        {
            // An SVG document with no size of its own is 100% by 100% (SVG 2 §8.2): infinity tells layout to use the available width.
            width = height = double.PositiveInfinity;
        }
        else if (kind == ReplacedKind.Image && GetSvg(info.Handle) is { RatioOnly: true })
        {
            // CSS Images 3 §5.1: an SVG image with a viewBox and no width or height has a ratio and no natural size.
            width = height = double.PositiveInfinity;
        }

        return true;
    }

    /// <inheritdoc/>
    public bool TryGetNaturalRatio(ReplacedKind kind, ReadOnlySpan<char> source, out double ratio)
    {
        ratio = 0;
        if ((kind != ReplacedKind.Embedded && kind != ReplacedKind.Image) || source.IsEmpty || !TryGetImage(source.ToString(), out ImageInfo info) || GetSvg(info.Handle) is not { RatioOnly: true, Height: > 0 } svg)
        {
            return false;
        }

        ratio = svg.Width / svg.Height;
        return true;
    }

    private readonly Dictionary<int, byte[]> _alpha = [];

    /// <inheritdoc/>
    public bool TryGetImageAlpha(ReadOnlySpan<char> address, out int width, out int height, out ReadOnlyMemory<byte> alpha)
    {
        width = height = 0;
        alpha = default;
        if (address.IsEmpty || !TryGetImage(address.ToString(), out ImageInfo info))
        {
            return false;
        }

        RgbaImage? image = Resolve(info.Handle);
        if (image is null || (long)image.Width * image.Height > 16_000_000)
        {
            return false;
        }

        if (!_alpha.TryGetValue(info.Handle.Value, out byte[]? plane))
        {
            plane = new byte[image.Width * image.Height];
            byte[] px = image.Pixels;
            for (int i = 0; i < plane.Length; i++)
            {
                plane[i] = px[(i * 4) + 3];
            }

            _alpha[info.Handle.Value] = plane;
        }

        width = image.Width;
        height = image.Height;
        alpha = plane;
        return true;
    }

    /// <summary>Answers the engine's request for the source of a nested HTML document from the host's lookup; images and vector images are not documents.</summary>
    /// <param name="address">The absolute address.</param>
    /// <param name="html">The document source, decoded as UTF-8 (a byte order mark is dropped).</param>
    /// <returns>True when the host has bytes at the address that are not an image.</returns>
    public bool TryGetDocument(string address, out string? html)
    {
        html = null;
        ArgumentNullException.ThrowIfNull(address);
        byte[]? bytes = _resources(address);
        if (bytes is null || bytes.Length == 0 || SvgMarkup.LooksLikeSvg(bytes) || !IsText(bytes))
        {
            return false;
        }

        int start = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF ? 3 : 0;
        html = System.Text.Encoding.UTF8.GetString(bytes, start, bytes.Length - start);
        return true;
    }

    // Not one of the image formats the store decodes, and no NUL bytes.
    private static bool IsText(byte[] b)
    {
        if (b.Length >= 4 && ((b[0] == 0x89 && b[1] == (byte)'P') || (b[0] == 0xFF && b[1] == 0xD8) || (b[0] == (byte)'G' && b[1] == (byte)'I' && b[2] == (byte)'F')
            || (b[0] == (byte)'R' && b[1] == (byte)'I' && b[2] == (byte)'F' && b[3] == (byte)'F') || (b[0] == (byte)'B' && b[1] == (byte)'M')))
        {
            return false;
        }

        return Array.IndexOf(b, (byte)0) < 0;
    }

    private const long MaxColourlessPixels = 1L << 26;

    private static bool IsGif(byte[] b) => b.Length >= 6 && b[0] == (byte)'G' && b[1] == (byte)'I' && b[2] == (byte)'F' && b[3] == (byte)'8';

    private int Lookup(string address, bool storedOrientation = false)
    {
        // A second entry per address holds the pixels as stored in the file, for image-orientation: none. It is only made when asked for
        // and only differs from the upright one for a file with an EXIF orientation.
        string key = storedOrientation ? "\u0001stored:" + address : address;
        if (_byAddress.TryGetValue(key, out int index))
        {
            return index;
        }

        RgbaImage? decoded = null;
        SvgImage? vector = null;
        byte[]? bytes = _resources(ResourceAddress.Resolve(_baseUrl, address)) ?? ResourceAddress.DecodeDataUrl(address);
        if (bytes is null && storedOrientation && _byAddress.TryGetValue(address, out int upright))
        {
            return upright; // pixels the host registered itself have no orientation to ignore
        }

        if (bytes is not null && SvgMarkup.LooksLikeSvg(bytes))
        {
            // SVG as an image (CSS Images 3 §5): kept as markup and drawn at the size it is shown at, never as a stretched bitmap.
            string markup = System.Text.Encoding.UTF8.GetString(bytes);
            if (SvgMarkup.Intrinsic(markup, out double iw, out double ih, out bool ratioOnly))
            {
                vector = new SvgImage(markup, iw, ih) { RatioOnly = ratioOnly };
            }
        }
        else if (bytes is not null)
        {
            try
            {
                OneImage.Image img = storedOrientation ? OneImage.Image.Load(bytes, new OneImage.LoadOptions { AutoOrient = false }) : OneImage.Image.Load(bytes);
                byte[] raw;
                try
                {
                    Rgba32[] px = img.ToArray<Rgba32>();
                    raw = new byte[px.Length * 4];
                    for (int i = 0; i < px.Length; i++)
                    {
                        raw[i * 4] = px[i].R;
                        raw[(i * 4) + 1] = px[i].G;
                        raw[(i * 4) + 2] = px[i].B;
                        raw[(i * 4) + 3] = px[i].A;
                    }
                }
                catch (ImageFormatException) when (IsGif(bytes) && img.Width > 0 && img.Height > 0 && (long)img.Width * img.Height <= MaxColourlessPixels)
                {
                    // GIF89a lets a stream carry no global or local colour table. The header still gives the size, so the image is
                    // complete (HTML 4.8.4.3) and, with no colours to draw, shows nothing: all pixels transparent.
                    raw = new byte[img.Width * img.Height * 4];
                }

                decoded = new RgbaImage(img.Width, img.Height, raw);
            }
            catch (ImageException)
            {
                decoded = null; // an undecodable image is a missing one
            }
        }

        index = _images.Count;
        _images.Add(decoded);
        _svg.Add(vector);
        _byAddress[key] = index;
        return index;
    }
}

/// <summary>An SVG file used as an image: its markup and the intrinsic size in CSS px (0 or less for an axis it does not have).</summary>
internal sealed record SvgImage(string Markup, double Width, double Height)
{
    /// <summary>True when the size is only a stand-in for the ratio of a <c>viewBox</c> (the document has no <c>width</c> or <c>height</c>).</summary>
    public bool RatioOnly { get; init; }
}
