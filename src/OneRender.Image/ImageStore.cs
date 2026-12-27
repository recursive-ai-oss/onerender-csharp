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
/// <remarks>
/// Each address is looked up once; a failure is remembered too. A fragment on the address of an SVG image selects what the drawing shows
/// (<c>:target</c>, a <c>view</c> element or <c>svgView()</c>); the addresses of one file that differ only in their fragments share its
/// bytes. The host is asked for the address with its fragment and, having no such entry, for the address without it. Pixels are decoded when first asked for and kept while they fit
/// <see cref="MaxDecodedBytes"/>; the least recently used are dropped first and decoded again when needed. Not thread-safe, except that
/// several threads may resolve handles at once (<see cref="ResolveAll"/> among them), which decodes different pictures at the same time.
/// </remarks>
public sealed partial class ImageStore : IImageSource, IImageResolver, IResourceResolver, ISystemFontSink
{
    // The installed fonts of the page that paints with this store, for the text of its SVG pictures.
    internal OneRender.Text.ISystemFontProvider? SystemFonts { get; private set; }

    OneRender.Text.ISystemFontProvider? ISystemFontSink.SystemFonts { set => SystemFonts = value; }

    private readonly Func<string, byte[]?> _resources;
    private readonly string? _baseUrl;
    private readonly Dictionary<string, int> _byAddress = new(StringComparer.Ordinal);

    // The pixels as stored in the file, for image-orientation: none. A map of its own: a joined key would copy the address, all of a data: one.
    private readonly Dictionary<string, int> _storedByAddress = new(StringComparer.Ordinal);
    // SVG files asked for with a fragment, by address without it: one copy of the markup however many parts of it a page shows.
    private readonly Dictionary<string, SvgFile> _files = new(StringComparer.Ordinal);

    private readonly List<RgbaImage?> _images = [];
    private readonly List<SvgImage?> _svg = [];

    // Animated images (GIF, animated WebP): every frame has a handle of its own, so a frame change is an ordinary change of the display list
    // and a host that keeps textures by handle needs nothing more. _owner maps any frame's handle to its animation; frames after the
    // first are decoded when first drawn.
    private readonly List<Animation?> _owner = [];
    private readonly List<Animation> _animations = [];

    // Everything that can be decoded, by handle. Layout and painting need only the size, which the headers give, and most images of a
    // long page are never drawn. The encoded source is kept so that pixels dropped for the memory limit can be decoded again.
    private readonly Dictionary<int, Source> _sources = [];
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
        }
    }

    /// <summary>
    /// Drops what the store holds for an image, a remembered miss included, so that the next request for it asks the host again. Call it when
    /// the bytes behind an address have arrived or changed, then <c>ImageAvailable()</c> on the page.
    /// </summary>
    /// <param name="address">The address as written in the document, or its absolute form: every way of writing it that resolves to the
    /// same address is dropped, with any fragment. Pixels registered with <see cref="Add"/> are dropped too. An address the store does not
    /// hold changes nothing.</param>
    /// <remarks>Handles given out for the image are not used again and stop resolving, so a display list painted before draws nothing there
    /// until it is painted again.</remarks>
    /// <exception cref="ArgumentNullException"><paramref name="address"/> is null.</exception>
    public void Forget(string address)
    {
        ArgumentNullException.ThrowIfNull(address);
        string absolute = FileAddress(address);
        lock (_gate)
        {
            _files.Remove(absolute);
        }

        _embedded.Clear();
        ForgetIn(_byAddress, address, absolute);
        ForgetIn(_storedByAddress, address, absolute);
        Report();
    }

    private void ForgetIn(Dictionary<string, int> map, string address, string absolute)
    {
        List<string> keys = [];
        foreach (string written in map.Keys)
        {
            if (written == address || FileAddress(written) == absolute)
            {
                keys.Add(written);
            }
        }

        foreach (string key in keys)
        {
            map.Remove(key, out int index);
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

    // The absolute address of the file, which one fragment or another does not change.
    private string FileAddress(string address) => ResourceAddress.Resolve(_baseUrl, SvgFragment.TrySplit(address, out string bare, out _) ? bare : address);

    private void Release(int handle)
    {
        lock (_gate)
        {
            _images[handle] = null;
            _svg[handle] = null;
            _owner[handle] = null;
            _alpha.Remove(handle, out byte[]? plane);
            _alphaBytes -= plane?.Length ?? 0;
            if (_sources.Remove(handle, out Source? source))
            {
                Uncache(source);
            }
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

    // The engine asks with a span at every layout. A known address is found without making a string of it.
    private bool TryGetImage(ReadOnlySpan<char> address, out ImageInfo image)
    {
        lock (_gate)
        {
            if (_byAddress.GetAlternateLookup<ReadOnlySpan<char>>().TryGetValue(address, out int index))
            {
                return TryDescribe(index, out image);
            }
        }

        return TryGetImage(address.ToString(), out image);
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

        if (_sources.TryGetValue(index, out Source? source))
        {
            if (source.Failed)
            {
                return false;
            }

            image = new ImageInfo(new ImageHandle(index), source.Width, source.Height);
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
    /// <remarks>
    /// Decodes on first use, and again after the pixels were dropped for <see cref="MaxDecodedBytes"/>. An image larger than one image may
    /// be is returned smaller than the size layout uses (see <see cref="MaxDecodedBytes"/>). Pixels registered with <see cref="Add"/> are
    /// returned as they are.
    /// </remarks>
    public RgbaImage? Resolve(ImageHandle handle)
    {
        return Resolve(handle, default, out _);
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
        if ((kind != ReplacedKind.Image && kind != ReplacedKind.Embedded && kind != ReplacedKind.Video) || source.IsEmpty || !TryGetImage(source, out ImageInfo info))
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
        if ((kind != ReplacedKind.Embedded && kind != ReplacedKind.Image) || source.IsEmpty || !TryGetImage(source, out ImageInfo info) || GetSvg(info.Handle) is not { RatioOnly: true, Height: > 0 } svg)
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
    private long _alphaBytes;

    /// <inheritdoc/>
    public bool TryGetImageAlpha(ReadOnlySpan<char> address, out int width, out int height, out ReadOnlyMemory<byte> alpha)
    {
        width = height = 0;
        alpha = default;
        if (address.IsEmpty || !TryGetImage(address, out ImageInfo info))
        {
            return false;
        }

        // The size is known before any decoding.
        if ((long)info.Width * info.Height > 16_000_000)
        {
            return false;
        }

        RgbaImage? image = Resolve(info.Handle);
        if (image is null)
        {
            return false;
        }

        if (!_alpha.TryGetValue(info.Handle.Value, out byte[]? plane))
        {
            // The planes stay as long as the images do, so together they are held to a quarter of the pixel limit.
            if (_alphaBytes + ((long)image.Width * image.Height) > _maxDecodedBytes / 4)
            {
                return false;
            }

            plane = new byte[image.Width * image.Height];
            byte[] px = image.Pixels;
            for (int i = 0; i < plane.Length; i++)
            {
                plane[i] = px[(i * 4) + 3];
            }

            _alpha[info.Handle.Value] = plane;
            _alphaBytes += plane.Length;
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
        Dictionary<string, int> known = storedOrientation ? _storedByAddress : _byAddress;
        if (known.TryGetValue(address, out int index))
        {
            return index;
        }

        SvgImage? vector = null;
        Animation? animation = null;
        OneImage.Image? still = null;
        SvgFile? file = null;
        string? fileAddress = null;
        byte[]? bytes = null;
        if (SvgFragment.TrySplit(address, out string bare, out string fragment))
        {
            fileAddress = ResourceAddress.Resolve(_baseUrl, bare);
            lock (_gate)
            {
                _files.TryGetValue(fileAddress, out file);
            }

            if (file is null)
            {
                bytes = _resources(ResourceAddress.Resolve(_baseUrl, address)) ?? _resources(fileAddress) ?? ResourceAddress.DecodeDataUrl(bare);
            }
        }
        else
        {
            bytes = _resources(ResourceAddress.Resolve(_baseUrl, address)) ?? ResourceAddress.DecodeDataUrl(address);
        }

        if (bytes is null && file is null && storedOrientation && _byAddress.TryGetValue(address, out int upright))
        {
            return upright; // pixels the host registered itself have no orientation to ignore
        }

        if (bytes is not null && SvgMarkup.LooksLikeSvg(bytes))
        {
            // SVG as an image (CSS Images 3 §5): kept as markup and drawn at the size it is shown at, never as a stretched bitmap.
            string markup = System.Text.Encoding.UTF8.GetString(bytes);
            if (fileAddress is not null)
            {
                file = new SvgFile(markup);
                lock (_gate)
                {
                    _files[fileAddress] = file;
                }
            }
            else
            {
                vector = SvgImage.Of(markup);
            }
        }
        else if (bytes is not null)
        {
            try
            {
                bool asStored = storedOrientation || HasLateOrientation(bytes);
                OneImage.Image img = asStored ? OneImage.Image.Load(bytes, new OneImage.LoadOptions { AutoOrient = false }) : OneImage.Image.Load(bytes);
                if (img.FrameCount > 1)
                {
                    animation = new Animation(img);
                }
                else
                {
                    still = img;
                }
            }
            catch (Exception ex) when (ex is ImageException or ArgumentException or OverflowException or InvalidOperationException)
            {
                still = null; // an undecodable image, or one whose size the decoder refuses, is a missing one
                animation = null;
            }
        }

        lock (_gate)
        {
            vector ??= file?.Show(fragment);
            index = _images.Count;
            _images.Add(null);
            _svg.Add(vector);
            _owner.Add(null);
            known[address] = index;
            if (vector is not null)
            {
                _sources[index] = new Source(index, (int)Math.Ceiling(Math.Max(1, vector.Width)), (int)Math.Ceiling(Math.Max(1, vector.Height))) { Vector = vector };
            }

            if (still is not null)
            {
                _sources[index] = StillSource(index, still, bytes!, storedOrientation || HasLateOrientation(bytes!));
            }

            if (animation is not null)
            {
                // The first frame keeps the handle the lookup made; every frame is decoded when first drawn.
                animation.Handles[0] = index;
                _owner[index] = animation;
                bool refused = (long)animation.Width * animation.Height > MaxWholePixels;
                _sources[index] = new Source(index, animation.Width, animation.Height) { Frame = animation.Frames[0], Owner = animation, Refused = refused };
                for (int i = 1; i < animation.Handles.Length; i++)
                {
                    animation.Handles[i] = _images.Count;
                    _images.Add(null);
                    _svg.Add(null);
                    _owner.Add(animation);
                    _sources[animation.Handles[i]] = new Source(animation.Handles[i], animation.Width, animation.Height) { Frame = animation.Frames[i], Owner = animation, Refused = refused };
                }

                _animations.Add(animation);
            }
        }

        return index;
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
        DropUndrawn(drawn);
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

// An SVG file and the parts of it asked for so far.
internal sealed class SvgFile(string markup)
{
    // Each part is read from the whole file and drawn from the whole file, so a file's parts may together be this many characters of it;
    // a fragment past that is ignored.
    internal const long MaxPartCharacters = 128L << 20;

    private long _characters;

    public SvgImage? Show(string fragment)
    {
        if (_characters + markup.Length > MaxPartCharacters)
        {
            return SvgImage.Of(markup);
        }

        _characters += markup.Length;
        return SvgImage.Of(markup, fragment);
    }
}

/// <summary>An SVG file used as an image: its markup and the intrinsic size in CSS px (0 or less for an axis it does not have).</summary>
internal sealed record SvgImage(string Document, double Width, double Height)
{
    /// <summary>True when the size is only a stand-in for the ratio of a <c>viewBox</c> (the document has no <c>width</c> or <c>height</c>).</summary>
    public bool RatioOnly { get; init; }

    /// <summary>The fragment that changes what the document shows, or null.</summary>
    public string? Fragment { get; init; }

    // Made when the picture is drawn and not kept: a page may show many parts of one large file.
    public string Markup => Fragment is null ? Document : SvgFragment.Apply(Document, Fragment);

    public static SvgImage? Of(string document, string? fragment = null)
    {
        string shown = fragment is null ? document : SvgFragment.Apply(document, fragment);
        return SvgMarkup.Intrinsic(shown, out double width, out double height, out bool ratioOnly)
            ? new SvgImage(document, width, height) { RatioOnly = ratioOnly, Fragment = ReferenceEquals(shown, document) ? null : fragment }
            : null;
    }
}
