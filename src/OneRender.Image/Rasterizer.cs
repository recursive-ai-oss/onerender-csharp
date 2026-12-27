using System.Numerics;
using OneFont;
using OneRender.Painting;
using OneRender.Text;
using AlphaComposition = OneImage.AlphaComposition;
using Brush = OneImage.Drawing.Brush;
using Canvas = OneImage.Canvas;
using ImageRect = OneImage.ImageRect;
using IntersectionRule = OneImage.Drawing.IntersectionRule;
using OBlend = OneImage.BlendMode;
using Path = OneImage.Drawing.Path;
using PathBuilder = OneImage.Drawing.PathBuilder;
using PathBoolean = OneImage.Drawing.PathBoolean;
using PixelFormat = OneImage.PixelFormat;
using Rgba32 = OneImage.Rgba32;

namespace OneRender.Image;

/// <summary>Walks a display list once, front to back in paint order, keeping explicit stacks for transforms, clips and groups.</summary>
internal sealed partial class Rasterizer : IDisposable
{
    private const int MaxOpenGroups = 32;
    private const long MaxLayerPixels = 1L << 27;
    private const long MaxSvgTileBytes = 128L << 20;
    private const int DecodeWorkPerLimit = 8;

    private readonly DisplayList _list;
    private readonly RasterOptions _options;
    private readonly CancellationToken _ct;
    private readonly SvgWork _svgWork;
    private readonly EffectBudget _budget;

    // Plain painting is free up to this many times the pixels drawn into; large fills beyond that are work like an effect's.
    private const int FreePaintLayers = 64;
    private readonly long _largePaint;
    private long _freePaint;
    private readonly int _surfaceW;
    private readonly int _surfaceH;
    private int _width;
    private int _height;
    private readonly DiagnosticBag? _diagnostics;
    private (int X, int Y) _off;
    private bool _in3D;
    private int _skip;
    private int _next = -1;
    // Device pixels per CSS px of the current plane (the surface's ratio, or the scale a local plane is drawn at).
    private float _dpr;

    // Inside a local plane (a transformed group drawn flat, then transformed): the map from root space to the plane's CSS px.
    private bool _plane;
    private Matrix3x2 _planeInv;
    private int[]? _blendPrefix;
    private const int StackSize = DisplayListLimits.MaxNestingDepth + 1;

    // The frame stack of the last drawing on this thread, kept for the next: a viewer draws many small regions, each with its own
    // rasterizer. Taken while in use, so a drawing started from inside another (by an image resolver) makes its own.
    [ThreadStatic]
    private static Frame[]? s_spareStack;

    private Frame[] _stack = [];
    private int _deepest;
    private readonly Dictionary<int, RgbaImage?> _images = [];
    private readonly Dictionary<long, RgbaImage?> _svgTiles = [];
    private HashSet<int>? _failedSvg;
    private long _svgTileBytes;
    private Dictionary<int, WeakReference<RgbaImage>>? _seen; // store pictures that came through another resolver
    private long _heldBytes;
    private long _decodedBytes; // pixels decoded or drawn from vectors for this drawing
    private bool _saidReduced;
    private bool _saidRefused;
    private bool _saidTooMuch;

    private Canvas _target;
    private Canvas _root;
    private Matrix3x2 _ctm;
    private int _turns; // quarter turns among the open transforms: text inside them is positioned in a turned frame
    private ClipState _clip;
    private int _sp;
    private int _groups;
    private long _layerPixels;
    private RectF _visible;
    private readonly TransformOverrides? _overrides;

    private struct Frame
    {
        public ItemKind Kind;
        public Matrix3x2 Ctm;
        public int Turns;
        public ClipState Clip;
        public Canvas Target;
        public float Opacity;
        public OBlend Blend;
        public bool Plus;
        public (int X, int Y) Off;
        public int W;
        public int H;
        public RectF Visible;
        public bool In3D;
        public RectI Region;
        public int Item;
        public float Scale;
        public float[]? Coverage;
        public bool HasMaskLayer;
        public Matrix4x4 Proj;
        public float Dpr;
        public bool Plane;
        public Matrix3x2 PlaneInv;
    }

    // A clip in device pixels. Rectangles are kept as rectangles so that nested rectangular clips need no path booleans.
    private readonly struct ClipState
    {
        public ClipState(Path? path, bool isRect, RectF rect, bool empty)
        {
            Path = path;
            IsRect = isRect;
            Rect = rect;
            IsEmpty = empty;
        }

        public Path? Path { get; }

        public bool IsRect { get; }

        public RectF Rect { get; }

        public bool IsEmpty { get; }
    }

    /// <summary>
    /// Creates a rasterizer for a surface. With <paramref name="window"/> the canvas is only that device-pixel rectangle of the surface,
    /// drawn the way a layer is (an origin offset and a translated matrix), so a small redraw costs the size of the region.
    /// </summary>
    public Rasterizer(DisplayList list, int width, int height, RasterOptions options, CancellationToken ct, RectI? window = null, TransformOverrides? overrides = null)
    {
        _overrides = overrides;
        _list = list;
        _options = options;
        _diagnostics = options.Diagnostics;
        _ct = ct;
        _svgWork = options.SvgWork ?? new SvgWork(options.MaxSvgPathWork);
        _budget = options.Budget ?? EffectBudget.ForPicture(options.MaxEffectWork, (long)width * height);
        _width = _surfaceW = width;
        _height = _surfaceH = height;
        _dpr = options.DevicePixelRatio;
        if (window is RectI w)
        {
            _root = new Canvas(w.Width, w.Height, PixelFormat.Rgba8) { SrcOverArithmetic = OneImage.SrcOverArithmetic.Shift };
            _width = w.Width;
            _height = w.Height;
            _off = (w.X, w.Y);
            _ctm = Matrix3x2.CreateScale(_dpr) * Matrix3x2.CreateTranslation(-w.X, -w.Y);
            _visible = new RectF(w.X / _dpr, w.Y / _dpr, w.Width / _dpr, w.Height / _dpr);
        }
        else
        {
            _root = new Canvas(width, height, PixelFormat.Rgba8) { SrcOverArithmetic = OneImage.SrcOverArithmetic.Shift };
            _ctm = Matrix3x2.CreateScale(_dpr);
            _visible = new RectF(0, 0, width / _dpr, height / _dpr);
        }

        _target = _root;
        _clip = default;
        _freePaint = FreePaintLayers * (long)_width * _height;
        _largePaint = (long)_width * _height / 64;
        _stack = s_spareStack ?? new Frame[StackSize];
        s_spareStack = null;
    }

    public void Dispose()
    {
        while (_sp > 0)
        {
            Frame f = _stack[--_sp];
            if (f.Kind is ItemKind.PushGroup or ItemKind.PushFilter or ItemKind.PushMask or ItemKind.PushMaskLayer or ItemKind.PushTransform3D)
            {
                _target.Dispose();
                _target = f.Target;
            }
        }

        _root.Dispose();
        if (_stack.Length > 0)
        {
            // The frames hold canvases and clip paths: nothing of this drawing stays reachable from the kept array.
            Array.Clear(_stack, 0, _deepest);
            s_spareStack = _stack;
            _stack = [];
        }
    }

    /// <summary>Copies the whole windowed canvas into the same rectangle of the surface's pixels.</summary>
    public void StoreWindow(RgbaImage surface) =>
        CopyRows(0, 0, _width, _height, surface.Pixels, ((_off.Y * surface.Width) + _off.X) * 4, surface.Width * 4);

    /// <summary>Copies the part of the canvas that starts at (<paramref name="left"/>, <paramref name="top"/>) over the whole of <paramref name="target"/>.</summary>
    public void CopyOut(RgbaImage target, int left, int top) => CopyRows(left, top, target.Width, target.Height, target.Pixels, 0, target.Width * 4);

    private const int CopyPixels = 1 << 16;

    // A rectangle of the canvas into RGBA bytes, the first row at `offset` and the next ones `stride` apart.
    private void CopyRows(int left, int top, int width, int height, byte[] into, int offset, int stride)
    {
        // Every read of the canvas allocates a little, so rows are read in runs of up to CopyPixels, not one at a time.
        int rows = Math.Max(1, CopyPixels / width);
        Rgba32[] band = System.Buffers.ArrayPool<Rgba32>.Shared.Rent(width * rows);
        try
        {
            for (int y = 0; y < height; y += rows)
            {
                int count = Math.Min(rows, height - y);
                _root.CopyTo<Rgba32>(band.AsSpan(0, width * count), new ImageRect(left, top + y, width, count));
                for (int row = 0; row < count; row++)
                {
                    int o = offset + ((y + row) * stride);
                    foreach (Rgba32 p in band.AsSpan(row * width, width))
                    {
                        into[o++] = p.R;
                        into[o++] = p.G;
                        into[o++] = p.B;
                        into[o++] = p.A;
                    }
                }
            }
        }
        finally
        {
            System.Buffers.ArrayPool<Rgba32>.Shared.Return(band);
        }
    }

    // The copies below go a few rows at a time through a pooled buffer. A buffer of the whole surface for every drawn region lands on the large
    // object heap, and the full collections that empties it with stop a viewer for a long time.
    public void LoadPixels(RgbaImage surface)
    {
        byte[] b = surface.Pixels;
        Rgba32[] row = System.Buffers.ArrayPool<Rgba32>.Shared.Rent(_width);
        try
        {
            for (int y = 0, i = 0; y < _height; y++)
            {
                for (int x = 0; x < _width; x++, i += 4)
                {
                    row[x] = new Rgba32(b[i], b[i + 1], b[i + 2], b[i + 3]);
                }

                _root.CopyFrom<Rgba32>(row.AsSpan(0, _width), new ImageRect(0, y, _width, 1));
            }
        }
        finally
        {
            System.Buffers.ArrayPool<Rgba32>.Shared.Return(row);
        }
    }

    public void StorePixels(RgbaImage surface, RectI region) =>
        CopyRows(region.X, region.Y, region.Width, region.Height, surface.Pixels, ((region.Y * _width) + region.X) * 4, _width * 4);

    public RgbaImage ToImage()
    {
        byte[] bytes = new byte[_width * _height * 4];
        CopyRows(0, 0, _width, _height, bytes, 0, _width * 4);
        return new RgbaImage(_width, _height, bytes);
    }

    /// <summary>Draws the list, limited to a device-pixel region (the whole surface for a full render).</summary>
    public void Run(RectI region)
    {
        bool full = (region.X == 0 && region.Y == 0 && region.Width == _surfaceW && region.Height == _surfaceH) || (_off != (0, 0) || _width != _surfaceW || _height != _surfaceH);
        PaintColor bg = _options.Background;
        Path regionPath = RectPaths.Get(region.X, region.Y, region.Width, region.Height);
        if (full)
        {
            _root.Fill(ToRgba(bg), 1f, OBlend.Normal, AlphaComposition.Src);
        }
        else
        {
            // Clear only the region, replacing what was there.
            _root.Fill(OneImage.Drawing.Brush.Solid(ToRgba(bg)), regionPath, false, IntersectionRule.NonZero, 1f, OBlend.Normal, AlphaComposition.Src);
            _clip = new ClipState(regionPath, true, new RectF(region.X, region.Y, region.Width, region.Height), false);
            _visible = new RectF(region.X / _dpr, region.Y / _dpr, region.Width / _dpr, region.Height / _dpr);
        }

        int n = _list.Count;
        for (int i = 0; i < n; i++)
        {
            // Every item: one large picture or path can take tens of milliseconds.
            _ct.ThrowIfCancellationRequested();
            DisplayItem it = _list[i];
            _next = -1;
            try
            {
                DrawItem(i, in it);
            }
            catch (OneImage.ImageException) when (it.Kind is ItemKind.FillRect or ItemKind.FillRoundedRect or ItemKind.FillPath or ItemKind.Border or ItemKind.BoxShadow or ItemKind.Image or ItemKind.GlyphRun or ItemKind.SvgImage)
            {
                // Geometry beyond what the imaging library can draw: this one item is left out and the rest of the picture is drawn.
                _diagnostics?.Add(DiagnosticKind.LimitExceeded, "a shape is too large or too detailed to draw and is left out");
            }

            if (_next >= 0)
            {
                i = _next;
            }
        }
    }

    private void DrawItem(int i, in DisplayItem it)
    {
        switch (it.Kind)
        {
            case ItemKind.FillRect:
                if (Visible(it) && PayForPaint(it))
                {
                    RectF r = it.Rect;
                    if (!TryFillWholePixels(r, it.Paint))
                    {
                        DrawPath(MakeBrush(it), Path.Rectangle(r.X, r.Y, r.Width, r.Height), IntersectionRule.NonZero);
                    }
                }

                break;
            case ItemKind.FillRoundedRect:
                if (Visible(it) && PayForPaint(it))
                {
                    Brush b = MakeBrush(it);
                    DrawPath(b, Shapes.RoundedRect(it.Rect, it.Radii), IntersectionRule.NonZero);
                }

                break;
            case ItemKind.FillPath:
                if (Visible(it) && PayForPaint(it))
                {
                    Brush b = MakeBrush(it);
                    DrawPath(b, Shapes.FromItem(it), it.FillRule == FillRule.EvenOdd ? IntersectionRule.EvenOdd : IntersectionRule.NonZero);
                }

                break;
            case ItemKind.Border:
                if (Visible(it))
                {
                    DrawBorder(it);
                }

                break;
            case ItemKind.BoxShadow:
                if (Visible(it))
                {
                    DrawShadow(it);
                }

                break;
            case ItemKind.Image:
                if (Visible(it) && PayForPaint(it))
                {
                    DrawImage(it);
                }

                break;
            case ItemKind.GlyphRun:
                if (Visible(it))
                {
                    DrawGlyphs(it);
                }

                break;
            case ItemKind.PushClipRect:
                if (!SkipClipped(it))
                {
                    PushClip(it, null, true, it.Rect);
                }

                break;
            case ItemKind.PushClipRoundedRect:
                if (!SkipClipped(it))
                {
                    PushClip(it, Shapes.RoundedRect(it.Rect, it.Radii), false, default);
                }

                break;
            case ItemKind.PushClipPath:
                if (!SkipClipped(it))
                {
                    PushClip(it, Shapes.FromItem(it), false, default, it.FillRule == FillRule.EvenOdd);
                }

                break;
            case ItemKind.PopClip:
                Restore();
                break;
            case ItemKind.PopTransform:
                if (_sp > 0 && _stack[_sp - 1].Kind == ItemKind.PushTransform3D)
                {
                    PopProjection();
                }
                else
                {
                    Restore();
                }

                break;
            case ItemKind.PushTransform:
                {
                    if (NeedsLocalPlane(i, it))
                    {
                        PushLocalPlane(i, it);
                        break;
                    }

                    Save(ItemKind.PushTransform);
                    Matrix3x2 matrix = MatrixOf(it);
                    _ctm = matrix * _ctm;
                    if (matrix.M11 == 0f && matrix.M22 == 0f)
                    {
                        _turns++;
                    }

                    // A transform that cannot be inverted flattens its content to nothing, so nothing inside it is drawn. The same holds
                    // for one that is singular up to rounding: its shapes are lines, and the geometry code spends all its time on slivers
                    // thousands of pixels long and a fraction of a nanometre wide.
                    if (!Matrix3x2.Invert(_ctm, out _) || IsFlattening(_ctm))
                    {
                        _clip = EmptyClip;
                    }

                    break;
                }

            case ItemKind.PushGroup:
                PushGroup(i, it);
                break;
            case ItemKind.PopGroup:
                PopGroup();
                break;
            case ItemKind.PushFilter:
                PushFilter(i, it);
                break;
            case ItemKind.PopFilter:
                PopFilter();
                break;
            case ItemKind.PushMask:
                PushMask(i, it);
                break;
            case ItemKind.PopMask:
                PopMask();
                break;
            case ItemKind.PushMaskLayer:
                PushMaskLayer(i, it);
                break;
            case ItemKind.PopMaskLayer:
                PopMaskLayer();
                break;
            case ItemKind.PushTransform3D:
                PushProjection(i, it);
                break;
            case ItemKind.BackdropFilter:
                if (Visible(it))
                {
                    BackdropFilter(it);
                }

                break;
            case ItemKind.SvgImage:
                if (Visible(it) && PayForPaint(it))
                {
                    DrawSvg(it);
                }

                break;
            case ItemKind.PushHostScope:
            case ItemKind.PopHostScope:
                // A host scope names a pass for a host that draws the list itself; the reference rasterizer draws the content as it is.
                break;
            default:
                // Tags carry structure for other backends; they have no pixels.
                break;
        }
    }

    // Tests and measurements turn it off to compare with the walk that visits everything.
    internal static bool SkipClippedContent = true;

    // A clip whose shape (already cut by the clips around it) misses what is being drawn hides everything inside it, so the content up to its pop is not
    // visited. A redraw of a small region of a long list then costs the clips that reach it, not every row's clip and path.
    private bool SkipClipped(in DisplayItem it)
    {
        if (!SkipClippedContent || _plane || _in3D)
        {
            return false;
        }

        int match = it.MatchIndex;
        if (match <= it.Index)
        {
            return false;
        }

        // Under a replaced transform the recorded reach is elsewhere; the clip's own shape, where this drawing puts it, says as much.
        bool moved = _overrides is not null && _overrides.TryMove(it.Index, default, out _);
        RectF reach = moved ? it.LocalBounds.Transform(_ctm) : _list.ClipReachOf(it.Index);
        RectF seen = moved ? new RectF(0, 0, _width, _height) : _visible;
        if (!reach.IsEmpty && !RectF.Intersect(reach, seen).IsEmpty)
        {
            return false;
        }

        _next = match;
        return true;
    }

    private bool Visible(in DisplayItem it)
    {
        if (_clip.IsEmpty)
        {
            return false;
        }

        // Under a replaced transform the unclipped bounds are moved: the recorded clipped ones are cut where the item was. The clips still apply.
        RectF moved = default;
        bool replaced = _overrides is not null && _overrides.TryMove(it.Index, it.LayerBounds, out moved);
        RectF b = replaced ? moved : _plane || _in3D ? it.LayerBounds : it.RootBounds;
        b = _plane ? b.Transform(_planeInv) : b;
        return !b.IsEmpty && !RectF.Intersect(b, _visible).IsEmpty;
    }

    // Thousands of large fills stacked on one another cost as much as any effect. Small ones are never counted, and a page
    // would need more than FreePaintLayers full layers before a large one is.
    private bool PayForPaint(in DisplayItem it)
    {
        RectF b = it.RootBounds;
        if (!_plane && !_in3D)
        {
            b = RectF.Intersect(b, _visible);
        }

        long area = b.IsEmpty ? 0 : (long)Math.Min((double)b.Width * b.Height * _dpr * _dpr, (double)_width * _height);
        if (area <= _largePaint)
        {
            return true;
        }

        if (area <= _freePaint)
        {
            _freePaint -= area;
            return true;
        }

        long over = area - _freePaint;
        _freePaint = 0;
        return _budget.TryCharge(over, 1, _diagnostics);
    }

    private static Rgba32 ToRgba(in PaintColor c) =>
        new(PaintColor.ToByte(c.R), PaintColor.ToByte(c.G), PaintColor.ToByte(c.B), PaintColor.ToByte(c.A));

    // An opaque colour over a rectangle that ends on pixel edges, under no clip but such rectangles, replaces its pixels: they are written
    // row by row, many times as fast as filling a path (page and box backgrounds are most of what a scrolled strip paints). False when the
    // fill needs anti-aliasing or blending, and the path is filled instead, with the same pixels wherever both can draw.
    private bool TryFillWholePixels(in RectF rect, in Paint paint)
    {
        if (paint.Kind != PaintKind.Solid || _ctm.M12 != 0f || _ctm.M21 != 0f || (_clip.Path is not null && !_clip.IsRect))
        {
            return false;
        }

        Rgba32 color = ToRgba(paint.Color);
        if (color.A != 255)
        {
            return false;
        }

        if (_clip.IsEmpty)
        {
            return true;
        }

        RectF device = RectF.Intersect(rect.Transform(_ctm), new RectF(0, 0, _width, _height));
        if (_clip.Path is not null)
        {
            device = RectF.Intersect(device, _clip.Rect);
        }

        if (device.IsEmpty)
        {
            return true;
        }

        float left = device.X, top = device.Y, right = device.Right, bottom = device.Bottom;
        if (left != MathF.Floor(left) || top != MathF.Floor(top) || right != MathF.Floor(right) || bottom != MathF.Floor(bottom))
        {
            return false;
        }

        int x = (int)left, width = (int)right - x;
        Rgba32[] row = System.Buffers.ArrayPool<Rgba32>.Shared.Rent(width);
        try
        {
            row.AsSpan(0, width).Fill(color);
            for (int y = (int)top; y < (int)bottom; y++)
            {
                _target.CopyFrom<Rgba32>(row.AsSpan(0, width), new ImageRect(x, y, width, 1));
            }
        }
        finally
        {
            System.Buffers.ArrayPool<Rgba32>.Shared.Return(row);
        }

        return true;
    }

    // A matrix to canvas pixels made into one to surface pixels.
    private Matrix3x2 ToSurface(in Matrix3x2 m) => new(m.M11, m.M12, m.M21, m.M22, m.M31 + _off.X, m.M32 + _off.Y);

    private Brush MakeBrush(in DisplayItem it)
    {
        Paint p = it.Paint;
        if (p.Kind == PaintKind.Solid)
        {
            return Brush.Solid(ToRgba(p.Color));
        }

        return new GradientBrush(it.Gradient, ToSurface(_ctm), _off);
    }

    private void DrawPath(Brush brush, Path local, IntersectionRule rule, float opacity = 1f, OBlend blend = OBlend.Normal, AlphaComposition comp = AlphaComposition.SrcOver)
    {
        if (_clip.IsEmpty)
        {
            return;
        }

        _target.Fill(brush, local, true, rule, opacity, blend, comp, false, _ctm, _clip.Path, IntersectionRule.NonZero);
    }

    // ---------------------------------------------------------------- state stack

    // True when the matrix maps the plane onto (nearly) a line: the sine of the angle between its axes is below what a float can
    // tell from zero after a few multiplications, or the matrix is not finite.
    private static bool IsFlattening(in Matrix3x2 m)
    {
        float det = (m.M11 * m.M22) - (m.M12 * m.M21);
        float lengths = MathF.Sqrt(((m.M11 * m.M11) + (m.M12 * m.M12)) * ((m.M21 * m.M21) + (m.M22 * m.M22)));
        return !(MathF.Abs(det) > 1e-6f * lengths);
    }

    private void Save(ItemKind kind)
    {
        if (_sp >= _stack.Length)
        {
            throw new RasterizationException("Nesting is deeper than the display list limit.");
        }

        _stack[_sp++] = new Frame { Kind = kind, Ctm = _ctm, Turns = _turns, Clip = _clip, Target = _target, Off = _off, W = _width, H = _height, Visible = _visible, In3D = _in3D, Dpr = _dpr, Plane = _plane, PlaneInv = _planeInv };
        _deepest = Math.Max(_deepest, _sp);
    }

    private void Restore()
    {
        Frame f = _stack[--_sp];
        _ctm = f.Ctm;
        _turns = f.Turns;
        _clip = f.Clip;
    }

    // A rectangle comes without a path: most are cut as rectangles, and its own path is only wanted under a turned or shaped clip.
    private void PushClip(in DisplayItem it, Path? local, bool isRect, RectF rect, bool evenOdd = false)
    {
        _ = it;
        Save(ItemKind.PushClipRect);
        if (_clip.IsEmpty)
        {
            return;
        }

        bool axis = (_ctm.M12 == 0f && _ctm.M21 == 0f) || (_ctm.M11 == 0f && _ctm.M22 == 0f);
        if (isRect && axis)
        {
            RectF dev = rect.Transform(_ctm);
            if (_clip.Path is null)
            {
                _clip = dev.IsEmpty ? EmptyClip : new ClipState(RectPaths.Get(dev.X, dev.Y, dev.Width, dev.Height), true, dev, false);
                return;
            }

            if (_clip.IsRect)
            {
                RectF r = RectF.Intersect(_clip.Rect, dev);
                _clip = r.IsEmpty ? EmptyClip : new ClipState(RectPaths.Get(r.X, r.Y, r.Width, r.Height), true, r, false);
                return;
            }
        }

        Path devPath = (local ?? Shapes.Rect(rect)).Transform(_ctm);
        if (_clip.Path is null)
        {
            _clip = new ClipState(evenOdd ? PathBoolean.Resolve(devPath, IntersectionRule.EvenOdd) : devPath, false, default, false);
            return;
        }

        Path merged;
        try
        {
            merged = PathBoolean.Intersect(_clip.Path, devPath, IntersectionRule.NonZero, evenOdd ? IntersectionRule.EvenOdd : IntersectionRule.NonZero);
        }
        catch (OneImage.ImageLimitException)
        {
            // A clip shape with coordinates beyond the boolean engine's range (a hostile clip-path or transform) keeps the clip it had.
            return;
        }

        _clip = new ClipState(merged, false, default, merged.IsEmpty);
    }

    private static ClipState EmptyClip => new(Path.Empty, true, default, true);

    private static (OBlend Blend, bool Plus) MapBlend(BlendMode m) => m switch
    {
        BlendMode.Multiply => (OBlend.Multiply, false),
        BlendMode.Screen => (OBlend.Screen, false),
        BlendMode.Overlay => (OBlend.Overlay, false),
        BlendMode.Darken => (OBlend.Darken, false),
        BlendMode.Lighten => (OBlend.Lighten, false),
        BlendMode.ColorDodge => (OBlend.ColorDodge, false),
        BlendMode.ColorBurn => (OBlend.ColorBurn, false),
        BlendMode.HardLight => (OBlend.HardLight, false),
        BlendMode.SoftLight => (OBlend.SoftLight, false),
        BlendMode.Difference => (OBlend.Difference, false),
        BlendMode.Exclusion => (OBlend.Exclusion, false),
        BlendMode.Hue => (OBlend.Hue, false),
        BlendMode.Saturation => (OBlend.Saturation, false),
        BlendMode.Color => (OBlend.Color, false),
        BlendMode.Luminosity => (OBlend.Luminosity, false),
        BlendMode.PlusLighter => (OBlend.Normal, true),
        _ => (OBlend.Normal, false),
    };

    // ---------------------------------------------------------------- images and glyphs

    // A vector image is drawn at the size it is shown at (CSS Images 3 §5.3), so scaling it never blurs it. It comes from the store
    // itself, or with the picture another resolver handed on.
    private void DrawVector(in DisplayItem it, SvgImage vector, ImageStore? store, RgbaImage? carrier)
    {
        ImageHandle h = it.Image;
        RectF dst = it.ImageDestination;
        if (dst.IsEmpty)
        {
            return;
        }

        if (!it.IsTiledImage)
        {
            dst = SnapToDevicePixels(dst);
        }

        float scale = ScaleOf(_ctm);
        long key = ((long)h.Value << 40) ^ ((long)Math.Ceiling((dst.Width * scale) - 1e-3) << 20) ^ (long)Math.Ceiling((dst.Height * scale) - 1e-3);
        if (!_svgTiles.TryGetValue(key, out RgbaImage? tile))
        {
            if (carrier?.LastDrawing is { } last && last.Width == dst.Width && last.Height == dst.Height && last.Scale == scale)
            {
                tile = last.Pixels;
            }
            else
            {
                if (store is not null ? OverDecodeWork(store, 0) : _decodedBytes > MaxCarriedSvgWork)
                {
                    return;
                }

                _ct.ThrowIfCancellationRequested();
                tile = SvgRaster.Render(vector.Markup, dst.Width, dst.Height, PaintColor.Black, scale, _svgWork, _diagnostics, _ct, store, _list.SystemFonts ?? _options.SvgFontCatalog?.SystemFonts);
                _decodedBytes += tile?.Pixels.Length ?? 0;
                if (carrier is not null && tile is not null && tile.Pixels.Length <= MaxKeptDrawingBytes)
                {
                    carrier.LastDrawing = new VectorDrawing(dst.Width, dst.Height, scale, tile);
                }
            }

            // Only a store's own drawings are in its buffers, to be given back.
            int bytes = store is null ? 0 : tile?.Pixels.Length ?? 0;
            if (_svgTileBytes + bytes > MaxSvgTileBytes)
            {
                store?.GiveBack(_svgTiles.Values);
                _svgTiles.Clear();
                _svgTileBytes = 0;
            }

            _svgTiles[key] = tile;
            _svgTileBytes += bytes;
        }

        if (tile is null)
        {
            if ((_failedSvg ??= []).Add(h.Value))
            {
                _diagnostics?.Add(DiagnosticKind.Unsupported, "an SVG image could not be drawn");
            }

            return;
        }

        float tkx = dst.Width / tile.Width, tky = dst.Height / tile.Height;
        if (it.IsTiledImage)
        {
            RectF area = it.ImageTileArea;
            if (!area.IsEmpty)
            {
                DrawPath(new ImageSamplerBrush(tile, default, dst, it.ImageTileGapX, it.ImageTileGapY, ToSurface(_ctm), true, _off), Shapes.Rect(area), IntersectionRule.NonZero);
            }

            return;
        }

        var toLocal = new Matrix3x2(tkx, 0, 0, tky, dst.X, dst.Y);
        DrawPath(new ImageSamplerBrush(tile, default, ToSurface(toLocal * _ctm), true, _off), Shapes.Rect(dst), IntersectionRule.NonZero);
    }

    private const int MaxKeptDrawingBytes = 256 * 1024;
    private const long MaxCarriedSvgWork = 256L * 1024 * 1024;

    private void DrawImage(in DisplayItem it)
    {
        ImageHandle h = it.Image;
        RectF dst = it.ImageDestination;
        if (it.ImageSource.IsEmpty && _options.Images is ImageStore store && store.GetSvg(h) is { } vector)
        {
            DrawVector(in it, vector, store, null);
            return;
        }

        RgbaImage? img;
        if (_options.Images is ImageStore held)
        {
            // The store is asked every time: it decides what stays in memory, so nothing is held on to here.
            if (OverDecodeWork(held, held.PendingBytes(h)))
            {
                return;
            }

            img = held.Resolve(h, _ct, out DrawnImage drawn);
            _decodedBytes += drawn.DecodedBytes;
            if (drawn.Refused && !_saidRefused)
            {
                _saidRefused = true;
                _diagnostics?.Add(DiagnosticKind.LimitExceeded, "an image is too large to decode and is not drawn");
            }

        }
        else if (!_images.TryGetValue(h.Value, out img))
        {
            if (_saidTooMuch)
            {
                return;
            }

            img = _options.Images?.Resolve(h);
            if (img is { StoreLimit: > 0 })
            {
                HoldFromStore(h.Value, img);
            }

            _images[h.Value] = img;
        }

        if (img is null || dst.IsEmpty)
        {
            return;
        }

        if (it.ImageSource.IsEmpty && img.Vector is { } carried)
        {
            DrawVector(in it, carried, null, img);
            return;
        }

        // A resolver may hand out fewer pixels than the image has.
        float scaleX = (float)img.Width / img.NaturalWidth, scaleY = (float)img.Height / img.NaturalHeight;
        if ((scaleX < 1f || scaleY < 1f) && !_saidReduced)
        {
            _saidReduced = true;
            _diagnostics?.Add(DiagnosticKind.LimitExceeded, "an image is too large for the decoded-image limit and is drawn at a lower resolution");
        }

        RectF src = it.ImageSource;
        if (!src.IsEmpty)
        {
            // The list counts source rectangles in the image's own pixels.
            src = new RectF(src.X * scaleX, src.Y * scaleY, src.Width * scaleX, src.Height * scaleY);
        }

        if (it.IsTiledImage)
        {
            RectF area = it.ImageTileArea;
            if (area.IsEmpty)
            {
                return;
            }

            Brush tiled = new ImageSamplerBrush(img, src, dst, it.ImageTileGapX, it.ImageTileGapY, ToSurface(_ctm), it.Sampling == ImageSampling.Smooth, _off);
            DrawPath(tiled, Shapes.Rect(area), IntersectionRule.NonZero);
            return;
        }

        float sw = src.IsEmpty ? img.Width : src.Width;
        float sh = src.IsEmpty ? img.Height : src.Height;
        float sx = src.IsEmpty ? 0f : src.X;
        float sy = src.IsEmpty ? 0f : src.Y;
        float kx = dst.Width / sw, ky = dst.Height / sh;
        Matrix3x2 srcToLocal = new(kx, 0, 0, ky, dst.X - (kx * sx), dst.Y - (ky * sy));
        Brush brush = new ImageSamplerBrush(img, src, ToSurface(srcToLocal * _ctm), it.Sampling == ImageSampling.Smooth, _off);
        DrawPath(brush, Shapes.Rect(dst), IntersectionRule.NonZero);
    }

    // Images that do not fit in memory together are decoded again each time they are drawn, so what one drawing may decode is bounded
    // too; the count is of bytes, never of time, so the same page draws the same way everywhere.
    private bool OverDecodeWork(ImageStore store, long next)
    {
        if (_decodedBytes + next <= store.MaxDecodedBytes * DecodeWorkPerLimit)
        {
            return false;
        }

        SayTooMuch();
        return true;
    }

    private void SayTooMuch()
    {
        if (!_saidTooMuch)
        {
            _saidTooMuch = true;
            _diagnostics?.Add(DiagnosticKind.LimitExceeded, "the images of the page need more decoding than the limit allows; some are not drawn");
        }
    }

    // A store's picture that came through another resolver: the store cannot be asked about this drawing, so the drawing keeps to the
    // store's limit itself. It holds on to a third of the limit at most, and counts every picture it had not seen before as decoded.
    private void HoldFromStore(int handle, RgbaImage img)
    {
        _seen ??= [];
        if (!(_seen.TryGetValue(handle, out WeakReference<RgbaImage>? last) && last.TryGetTarget(out RgbaImage? before) && before == img))
        {
            _seen[handle] = new WeakReference<RgbaImage>(img);
            _decodedBytes += 4L * img.NaturalWidth * img.NaturalHeight;
            if (_decodedBytes > img.StoreLimit * DecodeWorkPerLimit)
            {
                SayTooMuch();
            }
        }

        if (_heldBytes + img.Pixels.Length > img.StoreLimit / 3)
        {
            foreach ((int key, RgbaImage? kept) in _images)
            {
                if (kept is { StoreLimit: > 0 })
                {
                    _images.Remove(key);
                }
            }

            _heldBytes = 0;
        }

        _heldBytes += img.Pixels.Length;
    }

    // A single vector image is rasterized at the size it is shown at, so its edges sit on the pixel grid: a tile of 80 x 53.33 px drawn from
    // a 54 px bitmap would letterbox its own ratio and blend the first and last rows with what is behind it. Under a plain scale and
    // translation the rectangle's edges round to device pixels (CSS Images 3 section 5.3: the concrete object size is the viewport).
    private RectF SnapToDevicePixels(RectF r)
    {
        Matrix3x2 m = _ctm;
        if (m.M12 != 0 || m.M21 != 0 || !(m.M11 > 0) || !(m.M22 > 0))
        {
            return r;
        }

        // Rounded in surface pixels: a half rounds away from zero, which is another way on the far side of a canvas's own origin.
        Matrix3x2 s = ToSurface(m);
        float x0 = MathF.Round(s.M31 + (r.X * m.M11), MidpointRounding.AwayFromZero) - _off.X, x1 = MathF.Round(s.M31 + (r.Right * m.M11), MidpointRounding.AwayFromZero) - _off.X;
        float y0 = MathF.Round(s.M32 + (r.Y * m.M22), MidpointRounding.AwayFromZero) - _off.Y, y1 = MathF.Round(s.M32 + (r.Bottom * m.M22), MidpointRounding.AwayFromZero) - _off.Y;
        if (x1 <= x0 || y1 <= y0)
        {
            return r;
        }

        return new RectF((x0 - m.M31) / m.M11, (y0 - m.M32) / m.M22, (x1 - x0) / m.M11, (y1 - y0) / m.M22);
    }

    private void DrawGlyphs(in DisplayItem it)
    {
        GlyphRunView run = it.GlyphRun;
        ReadOnlySpan<int> ids = run.GlyphIds;
        if (ids.Length == 0 || run.Color.IsTransparent)
        {
            return;
        }

        FontFace face = run.Face;
        if (ColorBitmapGlyphs.HasBitmaps(face))
        {
            DrawColorBitmapGlyphs(in it);
            return;
        }

        float scale = run.FontSize / Math.Max(1, face.UnitsPerEm);
        bool svgFont = run.Blur <= 0f && SvgGlyphs.HasDocuments(face);
        if (!svgFont && run.Blur <= 0f && !run.SyntheticBold && IsUnitScaleTurn(in _ctm))
        {
            DrawGlyphsTurned(in run, face, scale);
            return;
        }

        // Where every glyph lands decides its outline: with the face and size it is the key the built paths are kept under.
        PlacedGlyph[] placed = System.Buffers.ArrayPool<PlacedGlyph>.Shared.Rent(ids.Length);
        try
        {
            ReadOnlySpan<float> xs = run.X, ys = run.Y;
            for (int i = 0; i < ids.Length; i++)
            {
                SnapGlyphOrigin(run.OriginX + xs[i], run.OriginY + ys[i], out float x, out float y);
                placed[i] = new PlacedGlyph(ids[i], x, y);
            }

            ReadOnlySpan<PlacedGlyph> glyphs = placed.AsSpan(0, ids.Length);
            Brush brush = SolidBrush(run.Color);
            // A font with SVG glyphs draws some of them between the outlines, so its runs are built each time.
            bool keep = !svgFont && ids.Length <= GlyphPathCache.MaxGlyphs;
            GlyphRunKey key = default;
            int hash = 0;
            GlyphPaths? paths = null;
            if (keep)
            {
                key = new GlyphRunKey(GlyphPathCache.FaceId(face), scale, run.SyntheticBold ? run.BoldExtra : 0f, run.SyntheticBold, run.Blur > 0f, false);
                hash = GlyphPathCache.Hash(in key, glyphs);
                paths = GlyphPathCache.Find(hash, in key, glyphs);
            }

            if (paths is null)
            {
                paths = BuildGlyphs(in run, face, scale, svgFont, glyphs, brush, out long pathBytes);
                if (keep)
                {
                    GlyphPathCache.Store(hash, in key, glyphs, paths, pathBytes);
                }
            }
            else
            {
                for (int i = 0; i < paths.Batches.Length - 1; i++)
                {
                    DrawPath(brush, paths.Batches[i], IntersectionRule.NonZero);
                }
            }

            if (paths.Batches.Length == 0)
            {
                return;
            }

            Path path = paths.Batches[^1];
            if (run.Blur > 0f)
            {
                // A text shadow: the glyph shapes blurred into a coverage mask, as box shadows are (Text Decoration 4 / Backgrounds 3 §7.2).
                float sigma = Math.Min(run.Blur * 0.5f * _dpr, MaxSigma);
                int margin = (int)MathF.Ceiling(3f * sigma);
                RectI region = LayerRegion(it.LocalBounds.Transform(_ctm), margin);
                if (region.IsEmpty)
                {
                    return;
                }

                Path clip = _clip.Path ?? RectPaths.Get(region.X, region.Y, region.Width, region.Height);
                if (!PayForBlurredShape(region))
                {
                    return;
                }

                byte[] mask = BlurredMask(region, sigma, white: false, path, _ctm);
                FillMask(run.Color, mask, region, clip);
                return;
            }

            DrawPath(brush, path, IntersectionRule.NonZero);
            if (paths.Bold is Path bold)
            {
                DrawPath(brush, bold, IntersectionRule.NonZero);
            }
        }
        finally
        {
            System.Buffers.ArrayPool<PlacedGlyph>.Shared.Return(placed);
        }
    }

    // Builds the outlines of a run, filling each batch but the last as it is closed; the caller fills the last one and the bold copy.
    private GlyphPaths BuildGlyphs(in GlyphRunView run, FontFace face, float scale, bool svgFont, ReadOnlySpan<PlacedGlyph> glyphs, Brush brush, out long pathBytes)
    {
        GlyphSink sink = GlyphSink.Take();
        PathBuilder pb = sink.Builder;
        List<Path>? batches = null;
        OneFont.FontMetrics fm = face.Metrics;
        float ascentUnits = fm.Ascender, descentUnits = -fm.Descender;
        ReadOnlySpan<float> xs = run.X, ys = run.Y;
        // Glyphs that overlap are composited one after the other, as a browser draws them, rather than as one union: where joined letters
        // of a cursive script overlap, the edge pixels then come out the same whether the letters share a run or sit in neighbouring runs.
        // Glyphs that merely touch (a monospaced test font's boxes) stay in one path.
        float bx0 = float.PositiveInfinity, bx1 = float.NegativeInfinity, by0 = float.PositiveInfinity, by1 = float.NegativeInfinity;
        for (int i = 0; i < glyphs.Length; i++)
        {
            PlacedGlyph g = glyphs[i];
            if (g.Id == 0)
            {
                continue; // .notdef is never drawn: a character no face has keeps its advance and shows nothing, as in the PDF output
            }

            if (svgFont && DrawSvgGlyph(in run, face, g.Id, xs[i], ys[i]))
            {
                continue;
            }

            GlyphOutline outline = face.GetOutline(g.Id);
            if (outline.IsEmpty)
            {
                continue;
            }

            // Font units have y up; the screen has y down.
            Matrix3x2 m = new(scale, 0, 0, -scale, g.X, g.Y);
            sink.BeginMeasure();
            outline.Write(sink, m);
            sink.EndMeasure();
            if (run.Blur <= 0f && Math.Min(bx1, sink.MaxX) - Math.Max(bx0, sink.MinX) > 0.05f && Math.Min(by1, sink.MaxY) - Math.Max(by0, sink.MinY) > 0.05f)
            {
                Path batch = pb.Build();
                if (!batch.IsEmpty)
                {
                    DrawPath(brush, batch, IntersectionRule.NonZero);
                    (batches ??= []).Add(batch);
                }

                pb.Clear();
                bx0 = float.PositiveInfinity;
                bx1 = float.NegativeInfinity;
                by0 = float.PositiveInfinity;
                by1 = float.NegativeInfinity;
            }

            bx0 = Math.Min(bx0, sink.MinX);
            bx1 = Math.Max(bx1, sink.MaxX);
            by0 = Math.Min(by0, sink.MinY);
            by1 = Math.Max(by1, sink.MaxY);
            sink.SetZones(g.Y, ascentUnits * scale, descentUnits * scale);
            outline.Write(sink, m);
        }

        Path path = pb.Build();
        Path? bold = null;
        if (run.SyntheticBold && run.Blur <= 0f && !path.IsEmpty)
        {
            // The outline grows by BoldExtra; a copy shifted by that much thickens every horizontal stroke by it.
            pb.Clear();
            sink.NoFit();
            float dx = run.BoldExtra;
            foreach (PlacedGlyph g in glyphs)
            {
                if (g.Id == 0)
                {
                    continue;
                }

                GlyphOutline outline = face.GetOutline(g.Id);
                if (!outline.IsEmpty)
                {
                    outline.Write(sink, new Matrix3x2(scale, 0, 0, -scale, g.X + dx, g.Y));
                }
            }

            Path built = pb.Build();
            bold = built.IsEmpty ? null : built;
        }

        if (!path.IsEmpty)
        {
            (batches ??= []).Add(path);
        }

        pathBytes = sink.PathBytes;
        sink.Return();
        return new GlyphPaths(batches?.ToArray() ?? [], bold);
    }

    // Brushes do not change, and a page sets most of its text in a few colours.
    private static Brush SolidBrush(PaintColor color)
    {
        if (s_brush is null || s_brushColor != color)
        {
            s_brush = Brush.Solid(ToRgba(color));
            s_brushColor = color;
        }

        return s_brush;
    }

    [ThreadStatic]
    private static Brush? s_brush;

    [ThreadStatic]
    private static PaintColor s_brushColor;

    // Where a glyph's origin lands on the device grid when the text is upright. A browser positions glyphs on a quarter pixel across and a whole
    // pixel down, so an origin within an eighth of a pixel of a whole pixel (layout's 1/64 steps leave such residue: 45.3% of 106px is 48.018px)
    // is drawn on that pixel, and text that layout put on the same pixel by two routes covers the same pixels. Other positions are kept as they
    // are. A matrix that turns, shears or scales the text leaves the origin alone.
    private void SnapGlyphOrigin(float x, float y, out float snappedX, out float snappedY)
    {
        snappedX = x;
        snappedY = y;
        Matrix3x2 m = _ctm;
        // A turn by a whole number of revolutions leaves a residue in the off-diagonal terms; it is still upright.
        if (MathF.Abs(m.M12) > 1e-5f || MathF.Abs(m.M21) > 1e-5f || MathF.Abs(m.M11 - _dpr) > 1e-4f || MathF.Abs(m.M22 - _dpr) > 1e-4f)
        {
            return;
        }

        float dx = (m.M11 * x) + m.M31, dy = (m.M22 * y) + m.M32;
        float rx = MathF.Round(dx), ry = MathF.Round(dy);
        if (MathF.Abs(dx - rx) <= 0.125f)
        {
            snappedX = (rx - m.M31) / m.M11;
        }

        if (MathF.Abs(dy - ry) <= 0.125f)
        {
            snappedY = (ry - m.M32) / m.M22;
        }
    }

    // Whether the matrix only moves, scales by the device ratio and turns by quarters: then offsets that are exact in a float stay exact
    // through it. A squeeze or a shear rounds at every step whichever way the sum is split, so there is nothing to gain from splitting it.
    private bool IsUnitScaleTurn(in Matrix3x2 m)
    {
        float d = _dpr;
        // A 45 degree shear has entries of exactly 0 and 1 too, so the columns must also be at right angles: a shear is not a turn, and
        // glyphs drawn one by one under it would show AA seams where abutting glyph boxes meet along the slanted edge.
        return _turns > 0 && (m.M11 == 0f || MathF.Abs(m.M11) == d) && (m.M12 == 0f || MathF.Abs(m.M12) == d) && (m.M21 == 0f || MathF.Abs(m.M21) == d) && (m.M22 == 0f || MathF.Abs(m.M22) == d)
            && (m.M11 * m.M21) + (m.M12 * m.M22) == 0f;
    }

    // Text turned a quarter by the current matrix (vertical writing modes): every glyph is built around its own origin, which the matrix
    // carries, so a glyph rasterizes the same wherever it sits in its run and however the position is split between the run and the
    // transforms around it. Summing a large offset into the outline points first would round them at a coarser step than the same
    // glyph drawn on its own, and an edge that falls exactly on a coverage boundary would flip by one level.
    private void DrawGlyphsTurned(in GlyphRunView run, FontFace face, float scale)
    {
        ReadOnlySpan<int> ids = run.GlyphIds;
        ReadOnlySpan<float> xs = run.X, ys = run.Y;
        OneFont.FontMetrics fm = face.Metrics;
        float ascentUnits = fm.Ascender, descentUnits = -fm.Descender;
        Brush brush = SolidBrush(run.Color);
        int faceId = GlyphPathCache.FaceId(face);
        Matrix3x2 saved = _ctm;
        Matrix3x2 local = new(scale, 0, 0, -scale, 0, 0);
        try
        {
            for (int i = 0; i < ids.Length; i++)
            {
                if (ids[i] == 0)
                {
                    continue; // .notdef is never drawn, as in DrawGlyphs
                }

                float ox = run.OriginX + xs[i], oy = run.OriginY + ys[i];
                PlacedGlyph glyph = new(ids[i], 0, oy);
                ReadOnlySpan<PlacedGlyph> one = new(in glyph);
                GlyphRunKey key = new(faceId, scale, 0f, false, false, true);
                int hash = GlyphPathCache.Hash(in key, one);
                GlyphPaths? paths = GlyphPathCache.Find(hash, in key, one);
                if (paths is null)
                {
                    GlyphOutline outline = face.GetOutline(ids[i]);
                    GlyphSink sink = GlyphSink.Take();
                    sink.OffY = oy;
                    sink.BeginMeasure();
                    outline.Write(sink, local);
                    sink.EndMeasure();
                    sink.SetZones(oy, ascentUnits * scale, descentUnits * scale);
                    outline.Write(sink, local);
                    Path built = sink.Builder.Build();
                    paths = new GlyphPaths(built.IsEmpty ? [] : [built], null);
                    GlyphPathCache.Store(hash, in key, one, paths, sink.PathBytes);
                    sink.Return();
                }

                if (paths.Batches.Length == 0)
                {
                    continue;
                }

                _ctm = Matrix3x2.CreateTranslation(ox, oy) * saved;
                DrawPath(brush, paths.Batches[0], IntersectionRule.NonZero);
            }
        }
        finally
        {
            _ctm = saved;
        }
    }

    /// <summary>
    /// Collects outline points. A glyph whose outline spans exactly from the font's ascent line to its descent line (the test font
    /// Ahem draws every glyph as a full em box) is stretched slightly so those two lines fall on the whole-pixel distances from the
    /// baseline that line boxes use (ascent and descent each rounded to a pixel), the way a grid-fitted raster puts such a glyph's
    /// edges on pixel rows: it then covers its line box exactly instead of spilling a fraction of a pixel into the border below.
    /// Other glyphs are left alone.
    /// </summary>
    private sealed class GlyphSink : IOutlineSink
    {
        // A builder grown past this by a huge outline is not kept for the next run.
        private const long MaxKeptBytes = 256 << 10;

        // The builder keeps its arrays from run to run, so building makes only the finished path. Taken while in use: a run drawn from
        // inside another (an SVG glyph) makes its own.
        [ThreadStatic]
        private static GlyphSink? s_spare;

        private readonly PathBuilder b = new();

        public PathBuilder Builder => b;

        /// <summary>What the verbs and coordinates written since <see cref="Take"/> take.</summary>
        public long PathBytes { get; private set; }

        public static GlyphSink Take()
        {
            GlyphSink sink = s_spare ?? new GlyphSink();
            s_spare = null;
            sink.b.Clear();
            sink.PathBytes = 0;
            sink.OffY = 0;
            sink._measure = false;
            sink._fit = false;
            return sink;
        }

        public void Return()
        {
            if (PathBytes <= MaxKeptBytes)
            {
                s_spare = this;
            }
        }

        public void NoFit() => _fit = false;

        private bool _fit;
        private float _top, _topTo, _bottom, _bottomTo;

        public float MinY = float.PositiveInfinity, MaxY = float.NegativeInfinity, MinX = float.PositiveInfinity, MaxX = float.NegativeInfinity;

        /// <summary>The y of the points' origin: points arrive relative to it and the grid fitting works on absolute rows.</summary>
        public float OffY;
        private bool _measure;

        /// <summary>Starts measuring the vertical extent of the next outline instead of collecting it.</summary>
        public void BeginMeasure()
        {
            _measure = true;
            MinY = float.PositiveInfinity;
            MaxY = float.NegativeInfinity;
            MinX = float.PositiveInfinity;
            MaxX = float.NegativeInfinity;
        }

        private void TrackX(float x)
        {
            if (_measure)
            {
                MinX = MathF.Min(MinX, x);
                MaxX = MathF.Max(MaxX, x);
            }
        }

        public void EndMeasure() => _measure = false;

        public void SetZones(float baseline, float ascent, float descent)
        {
            _fit = false;
            if (MathF.Abs(baseline - MathF.Round(baseline)) > 0.25f)
            {
                // A baseline half way between pixel rows (a central baseline in vertical text, say) has no grid to fit the glyph to; one
                // that lies a little off a row (a line box at a fractional offset) is fitted like any other.
                return;
            }

            _top = baseline - ascent;
            _bottom = baseline + descent;
            if (MathF.Abs(MinY - _top) > 0.002f || MathF.Abs(MaxY - _bottom) > 0.002f)
            {
                return;
            }

            _topTo = baseline - MathF.Round(ascent, MidpointRounding.AwayFromZero);
            _bottomTo = baseline + MathF.Round(descent, MidpointRounding.AwayFromZero);
            _fit = _topTo != _top || _bottomTo != _bottom;
        }

        private float Y(float local)
        {
            float y = local + OffY;
            if (_measure)
            {
                MinY = MathF.Min(MinY, y);
                MaxY = MathF.Max(MaxY, y);
                return local;
            }

            return _fit ? _topTo + ((y - _top) * (_bottomTo - _topTo) / (_bottom - _top)) - OffY : local;
        }

        public void MoveTo(float x, float y)
        {
            float t = Y(y);
            TrackX(x);
            if (!_measure)
            {
                b.MoveTo(x, t);
                PathBytes += 9;
            }
        }

        public void LineTo(float x, float y)
        {
            float t = Y(y);
            TrackX(x);
            if (!_measure)
            {
                b.LineTo(x, t);
                PathBytes += 9;
            }
        }

        public void QuadTo(float cx, float cy, float x, float y)
        {
            float c = Y(cy), t = Y(y);
            TrackX(cx);
            TrackX(x);
            if (!_measure)
            {
                b.QuadraticBezierTo(cx, c, x, t);
                PathBytes += 17;
            }
        }

        public void CubicTo(float c1x, float c1y, float c2x, float c2y, float x, float y)
        {
            float c1 = Y(c1y), c2 = Y(c2y), t = Y(y);
            TrackX(c1x);
            TrackX(c2x);
            TrackX(x);
            if (!_measure)
            {
                b.CubicBezierTo(c1x, c1, c2x, c2, x, t);
                PathBytes += 25;
            }
        }

        public void Close()
        {
            if (!_measure)
            {
                b.Close();
                PathBytes += 1;
            }
        }
    }
}
