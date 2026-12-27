using System.Runtime;
using OneImage;
using OneRender.Painting;

namespace OneRender.Image;

// The memory of decoded pixels. An encoded image of a few kilobytes can decode to a gigabyte, so what the store holds is counted: an
// image too large on its own is decoded smaller, and when the images together are over the limit the least recently used are dropped
// and decoded again when next drawn. Dropping never changes what is drawn.
public sealed partial class ImageStore
{
    /// <summary>The default of <see cref="MaxDecodedBytes"/>: 384 MiB.</summary>
    public const long DefaultMaxDecodedBytes = 384L << 20;

    // From this size on the decoder's output is read in bands, so no second copy of the whole picture exists while it is converted.
    private const long BandedPixels = 1L << 23;
    private const int BandPixels = 1 << 20;

    // The most pixels of a picture its decoder has to hold whole while reading it (interlaced PNG, progressive JPEG, GIF, WebP and
    // anything animated): 4 to 6 bytes each. Pictures read row by row go up to the decoder's own limit of 2^28.
    private const long MaxWholePixels = 1L << 27;

    private readonly LinkedList<Source> _used = [];
    private readonly HashSet<int> _drawnNow = [];
    private long _maxDecodedBytes = DefaultMaxDecodedBytes;
    private long _decodedBytes;
    private long _droppedBytes; // not yet reported (a host's store) or not yet collected (a private one)

    // A private store's buffers that hold nothing now, kept to decode the next images into.
    private readonly List<byte[]> _spare = [];
    private long _spareBytes;

    // The decodes now running, by picture, and their bytes: of the whole pictures being read, and of what will be held of them.
    private readonly Dictionary<object, Flight> _flights = [];
    private long _flyingWork;
    private long _flyingKept;
    private ManualResetEventSlim? _landing; // set when any of them ends; null while nobody waits

    /// <summary>
    /// True for a store that one of the one-call renders made for itself: it is used by one thread, and pixels leave it only as copies or
    /// are finished with before the next are asked for. Only such a store may decode into the buffer of an image it dropped, and ask for a
    /// collection. A host may still hold what its store handed out, and its process is its own.
    /// </summary>
    internal bool Private { get; init; }

    /// <summary>
    /// Told how many bytes of pixel memory the store has just left for the garbage collector, so that a host can collect when it chooses:
    /// the runtime may keep large arrays for a long while, and the store never collects for a host. The count is the images dropped for
    /// <see cref="MaxDecodedBytes"/> or <see cref="Forget"/>, and for each newly decoded picture its size again, for what decoding it left
    /// behind. Called on the thread whose call did it, after the store is done with that call's work. Null (the default) tells nobody.
    /// </summary>
    public Action<long>? PixelsDropped { get; set; }

    // Asks for a collection that runs beside the program. Where the runtime could only do it by stopping every thread (concurrent
    // collection switched off, or a browser), none is asked for: a full collection of a large heap can take many seconds.
    internal static void CollectInBackground()
    {
        if (GCSettings.LatencyMode != GCLatencyMode.Batch && !OperatingSystem.IsBrowser())
        {
            GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: false);
        }
    }

    // Called outside the lock, so that what a host does in its callback holds up no other drawing thread.
    private void Report()
    {
        if (Private)
        {
            if (Volatile.Read(ref _droppedBytes) >= Math.Max(_maxDecodedBytes / 2, 32L << 20))
            {
                Interlocked.Exchange(ref _droppedBytes, 0);
                CollectInBackground();
            }
        }
        else if (Volatile.Read(ref _droppedBytes) != 0 && Interlocked.Exchange(ref _droppedBytes, 0) is var bytes and > 0)
        {
            PixelsDropped?.Invoke(bytes);
        }
    }

    // A buffer that holds nothing any more: a private store keeps it for the next image while it fits the limit.
    private void Keep(byte[] pixels)
    {
        if (Private && _decodedBytes + _spareBytes + pixels.Length <= _maxDecodedBytes)
        {
            _spare.Add(pixels);
            _spareBytes += pixels.Length;
        }
        else
        {
            _droppedBytes += pixels.Length;
        }
    }

    // The rasterizer's own pictures of vector images come from the same buffers and go back to them.
    internal void GiveBack(IEnumerable<RgbaImage?> pictures)
    {
        lock (_gate)
        {
            foreach (RgbaImage? picture in pictures)
            {
                if (picture is not null)
                {
                    Keep(picture.Pixels);
                }
            }
        }

        Report();
    }

    // Drops pixels until the coming ones fit, and hands back a buffer of exactly their size if one of the dropped ones is.
    internal byte[] Rent(int length)
    {
        using Lock.Scope scope = _gate.EnterScope();
        if (!Private)
        {
            return new byte[length];
        }

        while (_decodedBytes + length > _maxDecodedBytes && _used.Count > 0)
        {
            Uncache(_used.First!.Value);
        }

        byte[]? found = null;
        for (int i = _spare.Count - 1; i >= 0 && found is null; i--)
        {
            if (_spare[i].Length == length)
            {
                found = _spare[i];
                _spare.RemoveAt(i);
                _spareBytes -= length;
            }
        }

        // Kept buffers count against the limit too.
        while (_spare.Count > 0 && _decodedBytes + _spareBytes + length > _maxDecodedBytes)
        {
            _spareBytes -= _spare[0].Length;
            _droppedBytes += _spare[0].Length;
            _spare.RemoveAt(0);
        }

        return found ?? new byte[length];
    }

    /// <summary>
    /// The most bytes of decoded pixels (4 per pixel) the store keeps for the images it decodes itself. Default
    /// <see cref="DefaultMaxDecodedBytes"/>. Past it, the pixels used least recently are dropped and decoded again when next drawn, which
    /// changes nothing on screen. One image may take two thirds of the limit (64 million pixels by default); a larger one is decoded at a
    /// half, a third, a quarter (and so on) of its size in each direction, while layout keeps its real size. Pixels registered with
    /// <see cref="Add"/> belong to the host and are neither counted nor reduced. Whatever this limit, an image of more than 2^28 pixels
    /// is not read, and one of more than 2^27 that can only be decoded whole (interlaced PNG, progressive JPEG, GIF, WebP, animations)
    /// is not drawn.
    /// </summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is not positive.</exception>
    public long MaxDecodedBytes
    {
        get => _maxDecodedBytes;
        set
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(value);
            lock (_gate)
            {
                _maxDecodedBytes = value;
                Trim(0);
            }

            Report();
        }
    }

    /// <summary>For tests: called on the decoding thread, outside the lock, before a picture is decoded.</summary>
    internal Action<ImageHandle>? DecodeStarting { get; set; }

    /// <summary>The bytes of the whole pictures being decoded now.</summary>
    internal long DecodingBytes
    {
        get
        {
            lock (_gate)
            {
                return _flyingWork;
            }
        }
    }

    /// <summary>The bytes of decoded pixels the store holds now.</summary>
    internal long DecodedBytes
    {
        get
        {
            lock (_gate)
            {
                return _decodedBytes;
            }
        }
    }

    /// <summary>
    /// <see cref="Resolve(ImageHandle)"/> with the scale of the pixels, for a caller that draws source rectangles itself (they are counted in
    /// the image's own pixels) and wants a long decode to be cancellable.
    /// </summary>
    /// <param name="handle">The image's handle.</param>
    /// <param name="scaleX">The width of the pixels over the image's width: 1, or less when it was decoded smaller for <see cref="MaxDecodedBytes"/>.</param>
    /// <param name="scaleY">The same for the height.</param>
    /// <param name="cancellationToken">Cancels the decoding.</param>
    /// <returns>The pixels, or null when the handle has none; both scales are 0 when the image is too large to decode.</returns>
    /// <exception cref="OperationCanceledException">Cancelled.</exception>
    public RgbaImage? Resolve(ImageHandle handle, out float scaleX, out float scaleY, CancellationToken cancellationToken = default)
    {
        RgbaImage? image = Resolve(handle, cancellationToken, out DrawnImage drawn);
        (scaleX, scaleY) = image is null ? drawn.Refused ? (0f, 0f) : (1f, 1f)
            : ((float)image.Width / image.NaturalWidth, (float)image.Height / image.NaturalHeight);
        return image;
    }

    /// <summary>
    /// The pixels to draw for a handle. <paramref name="info"/> says how many bytes of picture this call had to decode (0 when they were
    /// held) and whether the image is too large to decode.
    /// </summary>
    internal RgbaImage? Resolve(ImageHandle handle, CancellationToken cancellationToken, out DrawnImage info)
    {
        RgbaImage? image = ResolveShared(handle, cancellationToken, out info);
        if (image is { Vector: null } && GetSvg(handle) is { } vector)
        {
            image.Vector = vector;
        }

        Report();
        return image;
    }

    /// <summary>The bytes of picture a call to <see cref="Resolve(ImageHandle, CancellationToken, out DrawnImage)"/> would have to decode now.</summary>
    internal long PendingBytes(ImageHandle handle)
    {
        lock (_gate)
        {
            if (!_sources.TryGetValue(handle.Value, out Source? s) || s.Failed || s.Refused || _images[handle.Value] is not null)
            {
                return 0;
            }

            return 4L * s.Width * s.Height;
        }
    }

    // Pictures are decoded outside the lock, so several threads decode several pictures at once. What is being decoded is noted under the
    // lock: a picture (all the frames of an animation are one, they share the decoder's canvas) is decoded by one thread at a time, and a
    // thread that wants it meanwhile waits and takes the result. A decode also waits while the pictures being decoded together would be
    // over the byte limit; one alone always goes ahead.
    private RgbaImage? ResolveShared(ImageHandle handle, CancellationToken cancellationToken, out DrawnImage info)
    {
        int index = handle.Value;
        Flight? awaited = null;
        while (true)
        {
            Source? source;
            object key;
            Flight flight;
            ManualResetEventSlim landing;
            lock (_gate)
            {
                info = new DrawnImage(0);
                if ((uint)index >= (uint)_images.Count)
                {
                    return null;
                }

                if (!_sources.TryGetValue(index, out source))
                {
                    return _images[index];
                }

                if (source.Refused)
                {
                    info = new DrawnImage(0, true);
                    return null;
                }

                if (Held(index, source) is { } held)
                {
                    return held;
                }

                if (source.Failed)
                {
                    return null;
                }

                // What was waited for is this call's result even if the byte limit has dropped it again since.
                if (awaited is { Landed: true } && awaited.Handle == index)
                {
                    if (awaited.Result is { } result)
                    {
                        return result;
                    }

                    if (source.Owner is { } animation && animation.Handles[0] != index)
                    {
                        index = animation.Handles[0];
                        awaited = null;
                        continue;
                    }
                }

                key = (object?)source.Owner ?? source;
                long work = 4L * source.Width * source.Height;
                bool decoding = _flights.TryGetValue(key, out Flight? other);
                if (decoding || (_flights.Count > 0 && _flyingWork + work > _maxDecodedBytes))
                {
                    awaited = other ?? awaited;
                    landing = _landing ??= new ManualResetEventSlim();
                    flight = null!;
                }
                else
                {
                    landing = null!;
                    flight = new Flight(index, work, KeptBytes(source));
                    _flights.Add(key, flight);
                    _flyingWork += flight.Work;
                    _flyingKept += flight.Kept;
                    Trim(0);
                }
            }

            if (landing is not null)
            {
                // Only another thread's decode is waited for, so a host with one thread never gets here.
                landing.Wait(cancellationToken);
                continue;
            }

            RgbaImage? made = null;
            bool finished = false;
            try
            {
                DecodeStarting?.Invoke(new ImageHandle(index));
                made = Decode(source, cancellationToken);
                finished = true;
            }
            finally
            {
                // Also when cancelled: whoever waits then decodes it itself.
                lock (_gate)
                {
                    _flights.Remove(key);
                    _flyingWork -= flight.Work;
                    _flyingKept -= flight.Kept;
                    if (finished)
                    {
                        made = Land(index, source, made, ref info);
                        flight.Result = made;
                        flight.Landed = true;
                    }

                    _landing?.Set();
                    _landing = null;
                }
            }

            // A frame that cannot be decoded shows the first one, so a damaged file in the middle never blanks the picture.
            if (made is null && source.Owner is { } owner && owner.Handles[0] != index)
            {
                index = owner.Handles[0];
                awaited = null;
                continue;
            }

            return made;
        }
    }

    // The pixels held for a handle, now the most recently used. Under the lock.
    private RgbaImage? Held(int index, Source source)
    {
        RgbaImage? held = _images[index];
        if (held is not null && source.Node.List is not null)
        {
            _used.Remove(source.Node);
            _used.AddLast(source.Node);
        }

        return held;
    }

    // Publishes what a decode made. Under the lock.
    private RgbaImage? Land(int index, Source source, RgbaImage? made, ref DrawnImage info)
    {
        if (!_sources.TryGetValue(index, out Source? current) || current != source)
        {
            // Forgotten while it was decoded: the handle no longer resolves.
            if (made is not null)
            {
                Keep(made.Pixels);
            }

            return null;
        }

        if (made is null)
        {
            if (source.Owner is not { } owner || owner.Handles[0] == index)
            {
                source.Failed = true;
                if (source.OverLimit)
                {
                    source.Refused = true;
                    info = new DrawnImage(0, true);
                }
            }

            return null;
        }

        // The work is the whole picture's, however small it is kept.
        info = new DrawnImage(source.Vector is null ? 4L * source.Width * source.Height : made.Pixels.Length);
        _images[index] = made;
        _decodedBytes += made.Pixels.Length;
        _used.AddLast(source.Node);
        Trim(1);
        _droppedBytes += made.Pixels.Length; // decoding leaves about as much behind as it makes
        return made;
    }

    // The bytes a picture will be held in once decoded.
    private long KeptBytes(Source source)
    {
        if (source.Vector is { } vector)
        {
            double w = Math.Ceiling(vector.Width > 0 ? vector.Width : 300), h = Math.Ceiling(vector.Height > 0 ? vector.Height : 150);
            return w * h <= 1L << 24 ? 4 * (long)w * (long)h : 0; // a larger one is not rendered
        }

        (int width, int height) = DecodedSize(source.Width, source.Height);
        return 4L * width * height;
    }

    // Drops the least recently used pixels until the rest fit, keeping the last <paramref name="keep"/> in any case.
    private void Trim(int keep)
    {
        while (_decodedBytes + _flyingKept > _maxDecodedBytes && _used.Count > keep)
        {
            Uncache(_used.First!.Value);
        }
    }

    private void Uncache(Source source)
    {
        if (source.Node.List is null)
        {
            return;
        }

        _used.Remove(source.Node);
        if (_images[source.Handle] is { } held)
        {
            _decodedBytes -= held.Pixels.Length;
            _images[source.Handle] = null;
            Keep(held.Pixels);
        }
    }

    // Pixels of images that the newest display list no longer draws are given back.
    private void DropUndrawn(ReadOnlySpan<int> drawn)
    {
        lock (_gate)
        {
            if (_used.Count == 0)
            {
                return;
            }

            _drawnNow.Clear();
            foreach (int handle in drawn)
            {
                _drawnNow.Add(handle);
            }

            LinkedListNode<Source>? node = _used.First;
            while (node is not null)
            {
                LinkedListNode<Source>? next = node.Next;
                if (!_drawnNow.Contains(node.Value.Handle))
                {
                    Uncache(node.Value);
                }

                node = next;
            }
        }

        Report();
    }

    // The size an image is decoded at: its own, or divided by the smallest whole number that lets it fit what one image may take.
    private (int Width, int Height) DecodedSize(int width, int height)
    {
        long most = Math.Max(1, _maxDecodedBytes / 6); // two thirds of the limit, at 4 bytes a pixel
        long pixels = (long)width * height;
        if (pixels <= most)
        {
            return (width, height);
        }

        int k = Math.Max(2, (int)Math.Sqrt((double)pixels / most));
        while ((long)Math.Max(1, width / k) * Math.Max(1, height / k) > most)
        {
            k++;
        }

        return (Math.Max(1, width / k), Math.Max(1, height / k));
    }

    // Null for data whose headers read and whose pixels do not.
    private RgbaImage? Decode(Source source, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (source.Vector is { } vector)
        {
            // A vector image has pixels only for consumers that cannot draw vectors: its natural size, or 300 by 150 without one.
            double w = vector.Width > 0 ? vector.Width : 300, h = vector.Height > 0 ? vector.Height : 150;
            // It is drawn at the size it came out at, as its source rectangles are counted.
            return Made(SvgRaster.Render(vector.Markup, (float)w, (float)h, PaintColor.Black, 1f, cancellationToken, this));
        }

        (int width, int height) = DecodedSize(source.Width, source.Height);
        OneImage.Image? image = source.Still;
        try
        {
            image ??= source.Frame!.ToImage();
            if (width == source.Width && height == source.Height)
            {
                return Made(Read(image, source.ByBands, cancellationToken));
            }

            // Reduced as stored, row by row, then turned: turning first would need the whole picture.
            bool turned = source.Orientation >= 5;
            RgbaImage small = ReadReduced(image, turned ? height : width, turned ? width : height, cancellationToken);
            RgbaImage upright = Turn(small, source.Orientation);
            return Made(new RgbaImage(upright.Width, upright.Height, upright.Pixels) { NaturalWidth = source.Width, NaturalHeight = source.Height });
        }
        catch (ImageLimitException)
        {
            // Some limits are only found when the pixels are asked for, after the picture loaded and reported its size.
            source.OverLimit = true;
            return null;
        }
        catch (Exception ex) when (ex is ImageException or ArgumentException or OverflowException or InvalidOperationException)
        {
            return null;
        }
        finally
        {
            // The decoder keeps rows and tiles for a second read; the copy made here is the only one that counts.
            image?.ReleaseDecodedPixels();
        }
    }

    private RgbaImage? Made(RgbaImage? picture)
    {
        if (picture is not null)
        {
            picture.StoreLimit = _maxDecodedBytes;
        }

        return picture;
    }

    private RgbaImage Read(OneImage.Image image, bool banded, CancellationToken cancellationToken)
    {
        int width = image.Width, height = image.Height;
        byte[] raw = Rent(checked(width * height * 4));
        if (!banded || (long)width * height < BandedPixels)
        {
            image.CopyPixelsTo(raw, new ImageRect(0, 0, width, height), 0, cancellationToken);
        }
        else
        {
            int rows = Math.Max(1, BandPixels / width);
            for (int y = 0; y < height; y += rows)
            {
                cancellationToken.ThrowIfCancellationRequested();
                int n = Math.Min(rows, height - y);
                image.CopyPixelsTo(raw.AsSpan(y * width * 4, width * n * 4), new ImageRect(0, y, width, n), false, 0, cancellationToken);
            }
        }

        return new RgbaImage(width, height, raw);
    }

    // Averages the source pixels under each output pixel, colour weighted by alpha, from one band of the source at a time.
    private RgbaImage ReadReduced(OneImage.Image image, int width, int height, CancellationToken cancellationToken)
    {
        int sourceWidth = image.Width, sourceHeight = image.Height;
        byte[] raw = Rent(checked(width * height * 4));
        raw.AsSpan().Clear(); // transparent pixels are left unwritten below
        int rows = Math.Min(Math.Max(1, BandPixels / sourceWidth), sourceHeight);
        var band = new Rgba32[sourceWidth * rows];
        var sums = new long[width * 4];
        int first = 0, n = 0; // the band holds source rows first .. first + n
        for (int y = 0; y < height; y++)
        {
            int top = (int)((long)y * sourceHeight / height), bottom = (int)((long)(y + 1) * sourceHeight / height);
            Array.Clear(sums);
            for (int sy = top; sy < bottom; sy++)
            {
                if (sy >= first + n)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    first = sy;
                    n = Math.Min(rows, sourceHeight - sy);
                    image.CopyPixelsTo<Rgba32>(band.AsSpan(0, sourceWidth * n), new ImageRect(0, first, sourceWidth, n), false, 0, cancellationToken);
                }

                ReadOnlySpan<Rgba32> row = band.AsSpan((sy - first) * sourceWidth, sourceWidth);
                for (int x = 0, sx = 0; x < width; x++)
                {
                    int right = (int)((long)(x + 1) * sourceWidth / width);
                    long r = 0, g = 0, b = 0, a = 0;
                    for (; sx < right; sx++)
                    {
                        Rgba32 p = row[sx];
                        r += p.R * p.A;
                        g += p.G * p.A;
                        b += p.B * p.A;
                        a += p.A;
                    }

                    sums[x * 4] += r;
                    sums[(x * 4) + 1] += g;
                    sums[(x * 4) + 2] += b;
                    sums[(x * 4) + 3] += a;
                }
            }

            for (int x = 0; x < width; x++)
            {
                long a = sums[(x * 4) + 3];
                if (a == 0)
                {
                    continue;
                }

                int count = (bottom - top) * (int)(((long)(x + 1) * sourceWidth / width) - ((long)x * sourceWidth / width));
                int i = ((y * width) + x) * 4;
                raw[i] = (byte)((sums[x * 4] + (a / 2)) / a);
                raw[i + 1] = (byte)((sums[(x * 4) + 1] + (a / 2)) / a);
                raw[i + 2] = (byte)((sums[(x * 4) + 2] + (a / 2)) / a);
                raw[i + 3] = (byte)((a + (count / 2)) / count);
            }
        }

        return new RgbaImage(width, height, raw);
    }

    // The stored picture brought upright, by the EXIF orientation 1 to 8 (CSS Images 3 section 6.2, image-orientation: from-image).
    private static RgbaImage Turn(RgbaImage stored, int orientation)
    {
        if (orientation is < 2 or > 8)
        {
            return stored;
        }

        int w = stored.Width, h = stored.Height;
        int width = orientation >= 5 ? h : w, height = orientation >= 5 ? w : h;
        byte[] from = stored.Pixels, to = new byte[from.Length];
        for (int y = 0; y < height; y++)
        {
            for (int x = 0; x < width; x++)
            {
                (int sx, int sy) = orientation switch
                {
                    2 => (w - 1 - x, y),
                    3 => (w - 1 - x, h - 1 - y),
                    4 => (x, h - 1 - y),
                    5 => (y, x),
                    6 => (y, h - 1 - x),
                    7 => (w - 1 - y, h - 1 - x),
                    _ => (w - 1 - y, x),
                };
                from.AsSpan(((sy * w) + sx) * 4, 4).CopyTo(to.AsSpan(((y * width) + x) * 4));
            }
        }

        return new RgbaImage(width, height, to);
    }

    // What loading the bytes finds out without decoding them: the orientation loading applies (the decoder's own, or the one in the EXIF
    // block) and whether the picture can be read row by row.
    private static (int Orientation, bool ByRows) Describe(byte[] bytes)
    {
        if (!OneImage.Image.TryIdentify(bytes, out OneImage.ImageInfo? info))
        {
            return (1, false);
        }

        int orientation = info.Metadata.Orientation > 1
            ? info.Metadata.Orientation
            : info.Metadata.TryReadExif(out ExifData? exif) && exif?.Orientation is { } stored ? (int)stored : 1;
        bool byRows = info.Frames.Count == 1 && bytes.Length > 30
            && ((bytes[0] == 0x89 && bytes[1] == (byte)'P' && bytes[28] == 0) // IHDR: interlace method 0
                || (bytes[0] == (byte)'B' && bytes[1] == (byte)'M')
                || (bytes[0] == 0xFF && bytes[1] == 0xD8 && IsSequentialJpeg(bytes)));
        return (orientation is >= 1 and <= 8 ? orientation : 1, byRows);
    }

    // CSS Images 3 §5.2: orientation data that follows the image data is ignored, so that a picture does not turn over once its end
    // arrives. In a PNG that is an eXIf chunk after the first IDAT.
    private static bool HasLateOrientation(ReadOnlySpan<byte> png)
    {
        if (png.Length < 8 || png[0] != 0x89 || !png[1..4].SequenceEqual("PNG"u8))
        {
            return false;
        }

        bool data = false;
        for (long at = 8; at + 8 <= png.Length;)
        {
            int p = (int)at;
            uint length = ((uint)png[p] << 24) | ((uint)png[p + 1] << 16) | ((uint)png[p + 2] << 8) | png[p + 3];
            ReadOnlySpan<byte> type = png.Slice(p + 4, 4);
            if (type.SequenceEqual("eXIf"u8))
            {
                return data;
            }

            data |= type.SequenceEqual("IDAT"u8);
            at += 12L + length;
        }

        return false;
    }

    // ITU-T T.81 table B.1: the first frame header is SOF0 or SOF1 in a sequential JPEG.
    private static bool IsSequentialJpeg(ReadOnlySpan<byte> jpeg)
    {
        int i = 2;
        while (i + 4 <= jpeg.Length && jpeg[i] == 0xFF)
        {
            byte marker = jpeg[i + 1];
            if (marker is >= 0xC0 and <= 0xCF and not 0xC4 and not 0xC8 and not 0xCC)
            {
                return marker is 0xC0 or 0xC1;
            }

            if (marker == 0xFF)
            {
                i++; // fill byte
                continue;
            }

            i += 2 + ((jpeg[i + 2] << 8) | jpeg[i + 3]);
        }

        return false;
    }

    // A still image over the size one may take is reduced as its file stores it, so one that carries an orientation is loaded without it.
    private Source StillSource(int handle, OneImage.Image still, byte[] bytes, bool storedOrientation)
    {
        (int orientation, bool byRows) = Describe(bytes);
        long pixels = (long)still.Width * still.Height;
        bool refused = !byRows && pixels > MaxWholePixels;
        int turn = 1;
        if (!storedOrientation && orientation > 1 && !refused && DecodedSize(still.Width, still.Height) != (still.Width, still.Height))
        {
            turn = orientation;
        }

        // Turned or not as it is read, the size is the upright one.
        return new Source(handle, still.Width, still.Height)
        {
            Still = turn == 1 ? still : OneImage.Image.Load(bytes, new OneImage.LoadOptions { AutoOrient = false }),
            Orientation = turn,
            ByBands = storedOrientation || orientation == 1 || turn != 1,
            Refused = refused,
        };
    }

    private sealed class Flight(int handle, long work, long kept)
    {
        public int Handle { get; } = handle;

        public long Work { get; } = work;

        public long Kept { get; } = kept;

        public RgbaImage? Result { get; set; }

        public bool Landed { get; set; }
    }

    // What a handle decodes from: a still image or one frame of an animation. Width and height are the image's own.
    private sealed class Source
    {
        public Source(int handle, int width, int height)
        {
            Handle = handle;
            Width = width;
            Height = height;
            Node = new LinkedListNode<Source>(this);
        }

        public int Handle { get; }

        public int Width { get; }

        public int Height { get; }

        public LinkedListNode<Source> Node { get; }

        public OneImage.Image? Still { get; init; }

        public OneImage.ImageFrame? Frame { get; init; }

        public Animation? Owner { get; init; }

        public SvgImage? Vector { get; init; }

        /// <summary>The EXIF orientation still to apply to <see cref="Still"/>, for one too large to be turned before it is reduced.</summary>
        public int Orientation { get; init; } = 1;

        /// <summary>No rotation lies between <see cref="Still"/> and its decoder, so reading it in bands decodes it once.</summary>
        public bool ByBands { get; init; } = true;

        /// <summary>Too large to decode.</summary>
        /// <summary>Too large, or over one of the decoder's limits: it is not tried again.</summary>
        public bool Refused { get; set; }

        public bool Failed { get; set; }

        public bool OverLimit { get; set; }
    }
}

/// <summary>What getting a picture out of a store took.</summary>
internal readonly record struct DrawnImage(long DecodedBytes, bool Refused = false);
