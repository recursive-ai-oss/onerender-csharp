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

    // Animated images (GIF, animated WebP): every frame has a handle of its own, so a frame change is an ordinary change of the display list
    // and a host that keeps textures by handle needs nothing more. _owner maps any frame's handle to its animation; frames after the
    // first are decoded when first drawn.
    private readonly List<Animation?> _owner = [];
    private readonly List<OneImage.ImageFrame?> _lazy = [];
    private readonly List<Animation> _animations = [];

    // Still images whose pixels have not been asked for: layout and painting need only the size, which the headers give, and most
    // images of a long page are never drawn.
    private readonly Dictionary<int, OneImage.Image> _undecoded = [];
    private double _clock = double.NaN;

    // Threads drawing one list at once resolve its handles here, which decodes on first use, while the page may still be loading images.
    private readonly Lock _gate = new();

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
        lock (_gate)
        {
            _byAddress[address] = _images.Count;
            _images.Add(image);
            _svg.Add(null);
            _owner.Add(null);
            _lazy.Add(null);
        }
    }

    /// <summary>
    /// Drops what the store holds for an image, a remembered miss included, so that the next request for it asks the host again. Call it when
    /// the bytes behind an address have arrived or changed, then <c>ImageAvailable()</c> on the page.
    /// </summary>
    /// <param name="address">The address as written in the document, or its absolute form: every way of writing it that resolves to the
    /// same address is dropped. Pixels registered with <see cref="Add"/> are dropped too. An address the store does not hold changes nothing.</param>
    /// <remarks>Handles given out for the image are not used again and stop resolving, so a display list painted before draws nothing there
    /// until it is painted again.</remarks>
    /// <exception cref="ArgumentNullException"><paramref name="address"/> is null.</exception>
    public void Forget(string address)
    {
        ArgumentNullException.ThrowIfNull(address);
        const string Stored = "\u0001stored:";
        string absolute = ResourceAddress.Resolve(_baseUrl, address);
        List<string> keys = [];
        foreach (string key in _byAddress.Keys)
        {
            string written = key.StartsWith(Stored, StringComparison.Ordinal) ? key[Stored.Length..] : key;
            if (written == address || ResourceAddress.Resolve(_baseUrl, written) == absolute)
            {
                keys.Add(key);
            }
        }

        foreach (string key in keys)
        {
            _byAddress.Remove(key, out int index);
            if (_owner[index] is { } animation)
            {
                _animations.Remove(animation);
                foreach (int handle in animation.Handles)
                {
                    Release(handle);
                }
            }
            else
            {
                Release(index);
            }
        }
    }

    private void Release(int handle)
    {
        lock (_gate)
        {
            _images[handle] = null;
            _svg[handle] = null;
            _owner[handle] = null;
            _lazy[handle] = null;
            _undecoded.Remove(handle);
        }
    }

    /// <inheritdoc/>
    public bool TryGetImage(string address, out ImageInfo image) => TryGetImage(address, false, out image);

    /// <inheritdoc/>
    public bool TryGetImage(string address, bool storedOrientation, out ImageInfo image)
    {
        image = default;
        int index = Lookup(address, storedOrientation);
        lock (_gate)
        {
            return TryDescribe(index, out image);
        }
    }

    private bool TryDescribe(int index, out ImageInfo image)
    {
        image = default;
        if (_owner[index] is { } animation)
        {
            image = new ImageInfo(new ImageHandle(animation.Handles[animation.Current]), animation.Width, animation.Height);
            return true;
        }

        if (_svg[index] is { } vector)
        {
            image = new ImageInfo(new ImageHandle(index), vector.Width, vector.Height);
            return true;
        }

        if (_undecoded.TryGetValue(index, out OneImage.Image? pending))
        {
            image = new ImageInfo(new ImageHandle(index), pending.Width, pending.Height);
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
        lock (_gate)
        {
            return ResolveLocked(handle);
        }
    }

    private RgbaImage? ResolveLocked(ImageHandle handle)
    {
        if ((uint)handle.Value >= (uint)_images.Count)
        {
            return null;
        }

        if (_images[handle.Value] is null && _lazy[handle.Value] is { } frame && _owner[handle.Value] is { } owner)
        {
            _images[handle.Value] = DecodeFrame(frame, owner);
            _lazy[handle.Value] = null;
        }

        if (_images[handle.Value] is null && _undecoded.Remove(handle.Value, out OneImage.Image? still))
        {
            _images[handle.Value] = Decode(still);
        }

        // A vector image has pixels only for consumers that cannot draw vectors: its natural size, or 300 by 150 without one.
        if (_images[handle.Value] is null && _svg[handle.Value] is { } vector)
        {
            double w = vector.Width > 0 ? vector.Width : 300, h = vector.Height > 0 ? vector.Height : 150;
            _images[handle.Value] = SvgRaster.Render(vector.Markup, (float)w, (float)h, PaintColor.Black, 1f, new SvgWork(SvgWork.Default), null, default);
        }

        return _images[handle.Value];
    }

    /// <summary>The vector source of an SVG image, or null for a bitmap, so the rasterizer can draw it at the size it is shown at.</summary>
    internal SvgImage? GetSvg(ImageHandle handle)
    {
        lock (_gate)
        {
            return (uint)handle.Value < (uint)_svg.Count ? _svg[handle.Value] : null;
        }
    }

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

    /// <inheritdoc/>
    public bool TryGetImageRatio(string address, out double ratio)
    {
        ratio = 0;
        if (!TryGetImage(address, out ImageInfo info) || GetSvg(info.Handle) is not { RatioOnly: true, Height: > 0 } svg)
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

    /// <summary>The source of an SVG file for a <c>use</c> element that names it, from the same byte lookup as images.</summary>
    /// <param name="address">The address of the file.</param>
    /// <param name="svg">The source, decoded as UTF-8 (a byte order mark is dropped).</param>
    /// <returns>True when the host has an SVG document at the address.</returns>
    public bool TryGetSvg(string address, out string? svg)
    {
        svg = null;
        ArgumentNullException.ThrowIfNull(address);
        byte[]? bytes = _resources(address);
        if (bytes is null || bytes.Length == 0 || !SvgMarkup.LooksLikeSvg(bytes))
        {
            return false;
        }

        int start = bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF ? 3 : 0;
        svg = System.Text.Encoding.UTF8.GetString(bytes, start, bytes.Length - start);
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
        Animation? animation = null;
        OneImage.Image? still = null;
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
                if (img.FrameCount > 1)
                {
                    decoded = ToRgba(img.ToArray<Rgba32>(), img.Width, img.Height);
                    animation = new Animation(img);
                }
                else
                {
                    still = img;
                }
            }
            catch (Exception ex) when (ex is ImageException or ArgumentException or OverflowException or InvalidOperationException)
            {
                decoded = null; // an undecodable image, or one whose size the decoder refuses, is a missing one
            }
        }

        lock (_gate)
        {
            index = _images.Count;
            _images.Add(decoded);
            _svg.Add(vector);
            _owner.Add(null);
            _lazy.Add(null);
            _byAddress[key] = index;
            if (still is not null)
            {
                _undecoded[index] = still;
            }

            if (animation is not null && decoded is not null)
            {
                // The first frame is already decoded and keeps the handle the lookup made; the others are decoded when first drawn.
                animation.Handles[0] = index;
                _owner[index] = animation;
                for (int i = 1; i < animation.Handles.Length; i++)
                {
                    animation.Handles[i] = _images.Count;
                    _images.Add(null);
                    _svg.Add(null);
                    _owner.Add(animation);
                    _lazy.Add(animation.Frames[i]);
                }

                _animations.Add(animation);
            }
        }

        return index;
    }

    // Null for data whose headers read and whose pixels do not.
    private static RgbaImage? Decode(OneImage.Image image)
    {
        try
        {
            return ToRgba(image.ToArray<Rgba32>(), image.Width, image.Height);
        }
        catch (Exception ex) when (ex is ImageException or ArgumentException or OverflowException or InvalidOperationException)
        {
            return null;
        }
    }

    private static RgbaImage ToRgba(Rgba32[] px, int width, int height)
    {
        byte[] raw = new byte[px.Length * 4];
        for (int i = 0; i < px.Length; i++)
        {
            raw[i * 4] = px[i].R;
            raw[(i * 4) + 1] = px[i].G;
            raw[(i * 4) + 2] = px[i].B;
            raw[(i * 4) + 3] = px[i].A;
        }

        return new RgbaImage(width, height, raw);
    }

    // A frame that cannot be decoded shows the first one, so a damaged file in the middle never blanks the picture.
    private RgbaImage? DecodeFrame(OneImage.ImageFrame frame, Animation owner)
    {
        try
        {
            OneImage.Image single = frame.ToImage();
            return ToRgba(single.ToArray<Rgba32>(), single.Width, single.Height);
        }
        catch (Exception ex) when (ex is ImageException or ArgumentException or OverflowException or InvalidOperationException)
        {
            return _images[owner.Handles[0]];
        }
    }

    /// <inheritdoc/>
    public bool AdvanceAnimatedImages(double nowMs, bool paused, out double nextMs)
    {
        nextMs = double.PositiveInfinity;
        if (_animations.Count == 0)
        {
            return false;
        }

        double dt = double.IsNaN(_clock) ? 0 : Math.Max(0, nowMs - _clock);
        if (double.IsNaN(_clock) || nowMs > _clock)
        {
            _clock = nowMs;
        }

        bool changed = false;
        foreach (Animation a in _animations)
        {
            if (a.Visible && !a.Finished && !paused)
            {
                changed |= a.Advance(dt);
            }

            if (a.Visible && !a.Finished && !paused)
            {
                nextMs = Math.Min(nextMs, _clock + a.UntilNextFrame);
            }
        }

        return changed;
    }

    /// <inheritdoc/>
    public void NoteImageVisibility(ReadOnlySpan<int> drawn, ReadOnlySpan<int> inView)
    {
        foreach (Animation a in _animations)
        {
            bool isDrawn = false, visible = false;
            foreach (int h in a.Handles)
            {
                isDrawn |= drawn.Contains(h);
                visible |= inView.Contains(h);
            }

            // An image no list draws (display: none, a hidden ancestor, another document) keeps its place too; only one drawn outside the view waits.
            a.Visible = isDrawn ? visible : a.Visible;
        }
    }

    // The frames of an animated image, their display times and how many times they play. Time only runs while the image is on screen.
    private sealed class Animation
    {
        // A frame whose file asks for this much or less shows for ClampedDelayMs instead, as in browsers (measured: 0, 10 and 20 ms all play
        // at 100 ms, 50 ms plays as written); GIF writers leave 0 or 1 centisecond for "as fast as possible".
        private const double MinimumDelayMs = 20;
        private const double ClampedDelayMs = 100;

        private readonly double[] _ends;
        private readonly int _loops;
        private double _elapsed;

        public Animation(OneImage.Image image)
        {
            Frames = [.. image.Frames];
            Handles = new int[Frames.Length];
            Width = image.Width;
            Height = image.Height;
            _loops = image.LoopCount;
            _ends = new double[Frames.Length];
            double sum = 0;
            for (int i = 0; i < Frames.Length; i++)
            {
                double d = Frames[i].Delay.TotalMilliseconds;
                sum += d <= MinimumDelayMs ? ClampedDelayMs : d;
                _ends[i] = sum;
            }
        }

        public OneImage.ImageFrame[] Frames { get; }

        public int[] Handles { get; }

        public int Width { get; }

        public int Height { get; }

        public int Current { get; private set; }

        public bool Visible { get; set; } = true;

        public bool Finished { get; private set; }

        public double UntilNextFrame => _ends[Current] - (_elapsed % _ends[^1]);

        // Moves the animation on by dt of visible time; true when the frame shown changed.
        public bool Advance(double dt)
        {
            _elapsed += dt;
            double total = _ends[^1];
            double within = _elapsed;
            if (_loops > 0 && _elapsed >= total * _loops)
            {
                Finished = true;
                within = total; // a finished animation rests on its last frame
            }
            else
            {
                within = _elapsed % total;
            }

            int frame = 0;
            while (frame < _ends.Length - 1 && within >= _ends[frame])
            {
                frame++;
            }

            bool changed = frame != Current;
            Current = frame;
            return changed;
        }
    }
}

/// <summary>An SVG file used as an image: its markup and the intrinsic size in CSS px (0 or less for an axis it does not have).</summary>
internal sealed record SvgImage(string Markup, double Width, double Height)
{
    /// <summary>True when the size is only a stand-in for the ratio of a <c>viewBox</c> (the document has no <c>width</c> or <c>height</c>).</summary>
    public bool RatioOnly { get; init; }
}
