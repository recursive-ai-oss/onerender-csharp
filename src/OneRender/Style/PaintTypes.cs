using OneRender.Layout;

namespace OneRender.Style;

/// <summary>What a CSS <c>&lt;image&gt;</c> value is.</summary>
public enum ImageSourceKind : byte
{
    /// <summary><c>none</c>, or an image the engine does not understand.</summary>
    None,

    /// <summary>A <c>url()</c> the host resolves.</summary>
    Url,

    /// <summary>A linear, radial or conic gradient, repeating or not.</summary>
    Gradient,

    /// <summary>A <c>filter()</c> image: another image with a filter list applied to it (Filter Effects 1 §6).</summary>
    Filter,

    /// <summary>A <c>cross-fade()</c> image: a weighted average of images and colors (CSS Images 4 §2.6).</summary>
    CrossFade,

    /// <summary><c>paint()</c>: drawn by the host's paint worklet (CSS Painting API 1).</summary>
    Paint,
}

/// <summary>The shape of a gradient (CSS Images 3 §3).</summary>
public enum GradientKind : byte
{
    /// <summary><c>linear-gradient()</c>.</summary>
    Linear,

    /// <summary><c>radial-gradient()</c>.</summary>
    Radial,

    /// <summary><c>conic-gradient()</c>.</summary>
    Conic,
}

/// <summary>The ending-shape size keyword of a radial gradient (CSS Images 3 §3.2).</summary>
public enum RadialExtent : byte
{
    /// <summary><c>farthest-corner</c> (initial).</summary>
    FarthestCorner,

    /// <summary><c>closest-corner</c>.</summary>
    ClosestCorner,

    /// <summary><c>farthest-side</c>.</summary>
    FarthestSide,

    /// <summary><c>closest-side</c>.</summary>
    ClosestSide,

    /// <summary>Explicit radii in <see cref="GradientSpec.RadiusX"/> and <see cref="GradientSpec.RadiusY"/>.</summary>
    Explicit,
}

/// <summary>One color stop or transition hint of a gradient, as written (positions are resolved when painting).</summary>
public readonly struct GradientStopSpec : IEquatable<GradientStopSpec>
{
    internal GradientStopSpec(ColorValue color, Length position, bool isHint)
    {
        Color = color;
        Position = position;
        IsHint = isHint;
    }

    /// <summary>The stop color; unused for a hint.</summary>
    public ColorValue Color { get; }

    /// <summary>A length or percentage (an angle in radians stored as <see cref="LengthKind.Number"/> for conic gradients, a percentage as <see cref="LengthKind.Percent"/>), or <see cref="Length.Auto"/> when omitted.</summary>
    public Length Position { get; }

    /// <summary>True for a color hint (a position with no color).</summary>
    public bool IsHint { get; }

    /// <inheritdoc/>
    public bool Equals(GradientStopSpec other) => Color.Equals(other.Color) && Position.Equals(other.Position) && IsHint == other.IsHint;

    /// <inheritdoc/>
    public override bool Equals(object? obj) => obj is GradientStopSpec s && Equals(s);

    /// <inheritdoc/>
    public override int GetHashCode() => HashCode.Combine(Color, Position, IsHint);

    /// <summary>Equality.</summary>
    public static bool operator ==(GradientStopSpec left, GradientStopSpec right) => left.Equals(right);

    /// <summary>Inequality.</summary>
    public static bool operator !=(GradientStopSpec left, GradientStopSpec right) => !left.Equals(right);
}

/// <summary>A gradient as computed: shape, direction or center, and stops. Immutable.</summary>
public sealed class GradientSpec : IEquatable<GradientSpec>
{
    internal GradientSpec(GradientKind kind, bool repeating, GradientStopSpec[] stops)
    {
        Kind = kind;
        Repeating = repeating;
        Stops = stops;
    }

    /// <summary>Linear, radial or conic.</summary>
    public GradientKind Kind { get; }

    /// <summary>Whether the gradient repeats (<c>repeating-*-gradient()</c>).</summary>
    public bool Repeating { get; }

    /// <summary>The stops and hints in order.</summary>
    public GradientStopSpec[] Stops { get; }

    /// <summary>The direction, shape, position and interpolation words as written (for example <c>to right</c> or <c>circle at 10px 20px in oklch</c>), or null when none were; the computed value keeps them.</summary>
    internal string? Header { get; set; }

    /// <summary>The color space stops are interpolated in (CSS Images 4 §3.5): 0 for sRGB as written by default, else a OneHtml <c>ColorSpace</c> value plus one.</summary>
    internal byte InterpolationSpace { get; set; }

    /// <summary>The hue interpolation method of a polar space: 0 shorter, 1 longer, 2 increasing, 3 decreasing (CSS Color 4 §12.4).</summary>
    internal byte HueMethod { get; set; }

    /// <summary>Linear: the angle in radians clockwise from "up" (valid when <see cref="CornerKeyword"/> is false). Conic: the <c>from</c> angle.</summary>
    public double Angle { get; internal set; }

    /// <summary>Linear <c>to &lt;corner&gt;</c>: the corner is the direction signs <see cref="CornerX"/>, <see cref="CornerY"/>, and the angle depends on the box (CSS Images 3 §3.1.1).</summary>
    public bool CornerKeyword { get; internal set; }

    /// <summary>With <see cref="CornerKeyword"/>: -1 for left, 1 for right.</summary>
    public int CornerX { get; internal set; }

    /// <summary>With <see cref="CornerKeyword"/>: -1 for top, 1 for bottom.</summary>
    public int CornerY { get; internal set; }

    /// <summary>Radial: true for a circle, false for an ellipse.</summary>
    public bool Circle { get; internal set; }

    /// <summary>Radial: the size keyword or explicit radii.</summary>
    public RadialExtent Extent { get; internal set; }

    /// <summary>Radial with explicit size: the horizontal radius (a circle's radius, or a percentage of the box width).</summary>
    public Length RadiusX { get; internal set; }

    /// <summary>Radial with explicit size: the vertical radius (percentage of the box height).</summary>
    public Length RadiusY { get; internal set; }

    /// <summary>Radial and conic: the center, horizontal part. A percentage refers to the gradient box width; resolve with the box width as the free space.</summary>
    public PositionAxis CenterX { get; internal set; } = new(Length.FromPercent(50), false);

    /// <summary>Radial and conic: the center, vertical part.</summary>
    public PositionAxis CenterY { get; internal set; } = new(Length.FromPercent(50), false);

    /// <summary>The gradient with every length (stop positions, radii, centre) multiplied by <paramref name="f"/> (CSS Viewport 1 section 4).</summary>
    internal GradientSpec Scaled(double f)
    {
        var stops = new GradientStopSpec[Stops.Length];
        for (int i = 0; i < stops.Length; i++)
        {
            GradientStopSpec st = Stops[i];
            stops[i] = new GradientStopSpec(st.Color, st.Position.Scaled(f), st.IsHint);
        }

        return new GradientSpec(Kind, Repeating, stops)
        {
            Header = Header,
            InterpolationSpace = InterpolationSpace,
            HueMethod = HueMethod,
            Angle = Angle,
            CornerKeyword = CornerKeyword,
            CornerX = CornerX,
            CornerY = CornerY,
            Circle = Circle,
            Extent = Extent,
            RadiusX = RadiusX.Scaled(f),
            RadiusY = RadiusY.Scaled(f),
            CenterX = CenterX.Scaled(f),
            CenterY = CenterY.Scaled(f),
        };
    }

    /// <inheritdoc/>
    public bool Equals(GradientSpec? other)
    {
        if (other is null || Kind != other.Kind || Repeating != other.Repeating || Stops.Length != other.Stops.Length
            || !Angle.Equals(other.Angle) || CornerKeyword != other.CornerKeyword || CornerX != other.CornerX || CornerY != other.CornerY
            || Circle != other.Circle || Extent != other.Extent || !RadiusX.Equals(other.RadiusX) || !RadiusY.Equals(other.RadiusY)
            || !CenterX.Equals(other.CenterX) || !CenterY.Equals(other.CenterY) || !string.Equals(Header, other.Header, StringComparison.Ordinal) || InterpolationSpace != other.InterpolationSpace || HueMethod != other.HueMethod)
        {
            return false;
        }

        for (int i = 0; i < Stops.Length; i++)
        {
            if (!Stops[i].Equals(other.Stops[i]))
            {
                return false;
            }
        }

        return true;
    }

    /// <inheritdoc/>
    public override bool Equals(object? obj) => Equals(obj as GradientSpec);

    /// <inheritdoc/>
    public override int GetHashCode() => HashCode.Combine(Kind, Repeating, Stops.Length, Angle, Circle, Extent);
}

/// <summary>The name and arguments of a <c>paint()</c> image; the arguments are their text as written, split at top-level commas.</summary>
internal sealed record PaintFunction(string Name, string[] Arguments)
{
    public bool Equals(PaintFunction? other) => other is not null && Name == other.Name && Arguments.AsSpan().SequenceEqual(other.Arguments);

    public override int GetHashCode() => HashCode.Combine(Name, Arguments.Length);
}

/// <summary>A computed <c>&lt;image&gt;</c>: nothing, a host-resolved address or a gradient. Immutable.</summary>
public sealed class ImageSpec : IEquatable<ImageSpec>
{
    private ImageSpec(ImageSourceKind kind, string? url, GradientSpec? gradient, ImageSpec? inner = null, FilterSpec? filter = null, double resolution = 1, ImageSetItem[]? set = null, CrossFadeItem[]? fade = null, PaintFunction? paint = null)
    {
        Painted = paint;
        Set = set;
        FadeItems = fade;
        Resolution = resolution;
        Kind = kind;
        Url = url;
        Gradient = gradient;
        FilterInner = inner;
        FilterOps = filter;
    }

    /// <summary><c>none</c>.</summary>
    public static ImageSpec None { get; } = new(ImageSourceKind.None, null, null);

    /// <summary>What this image is.</summary>
    public ImageSourceKind Kind { get; }

    /// <summary>The address of <c>url()</c>: absolute when it was written in a linked or imported style sheet, otherwise as written; or null.</summary>
    public string? Url { get; }

    // A url() with request modifiers: the address as written and they, for serialization. Url is then the host's key.
    internal (string Written, UrlRequestModifiers Modifiers)? Request { get; init; }

    /// <summary>The gradient, or null.</summary>
    public GradientSpec? Gradient { get; }

    /// <summary>The function of a <see cref="ImageSourceKind.Paint"/> image, or null.</summary>
    internal PaintFunction? Painted { get; }

    internal static ImageSpec FromPaint(PaintFunction paint) => new(ImageSourceKind.Paint, null, null, paint: paint);

    /// <summary>The image a <see cref="ImageSourceKind.Filter"/> image filters, or null.</summary>
    internal ImageSpec? FilterInner { get; }

    /// <summary>The filter list of a <see cref="ImageSourceKind.Filter"/> image, or null.</summary>
    internal FilterSpec? FilterOps { get; }

    /// <summary>The candidates of an <c>image-set()</c> this image was chosen from (CSS Images 4 §2.4), or null; the image itself is the chosen candidate.</summary>
    internal ImageSetItem[]? Set { get; }

    /// <summary>The image with the lengths of a gradient or of a filter multiplied by <paramref name="f"/> (CSS Viewport 1 section 4); this one when it has none.</summary>
    internal ImageSpec Scaled(double f)
    {
        if (f == 1 || (Gradient is null && FilterOps is null))
        {
            return this;
        }

        return new ImageSpec(Kind, Url, Gradient?.Scaled(f), FilterInner?.Scaled(f), FilterOps?.Scaled(f), Resolution, Set, FadeItems, Painted) { Request = Request };
    }

    internal static ImageSpec FromSet(ImageSpec chosen, double resolution, ImageSetItem[] set) => new(chosen.Kind, chosen.Url, chosen.Gradient, chosen.FilterInner, chosen.FilterOps, chosen.Kind == ImageSourceKind.Url ? resolution : 1, set, chosen.FadeItems, chosen.Painted) { Request = chosen.Request };

    /// <summary>The arguments of a <see cref="ImageSourceKind.CrossFade"/> image with their computed percentages, or null.</summary>
    internal CrossFadeItem[]? FadeItems { get; }

    internal static ImageSpec FromCrossFade(CrossFadeItem[] items) => new(ImageSourceKind.CrossFade, null, null, fade: items);

    internal static ImageSpec FromFilter(ImageSpec inner, FilterSpec filter) => new(ImageSourceKind.Filter, null, null, inner, filter);

    /// <summary>The resolution in image pixels per CSS px an <c>image-set()</c> candidate was chosen with (Images 4 §2.4); 1 otherwise. The natural size is the image's size divided by it.</summary>
    public double Resolution { get; }

    internal static ImageSpec FromUrl(string url, double resolution = 1) => new(ImageSourceKind.Url, url, null, null, null, resolution);

    internal static ImageSpec FromRequest(string key, string written, UrlRequestModifiers modifiers) => new(ImageSourceKind.Url, key, null) { Request = (written, modifiers) };

    internal static ImageSpec FromGradient(GradientSpec g) => new(ImageSourceKind.Gradient, null, g);

    /// <inheritdoc/>
    public bool Equals(ImageSpec? other) =>
        other is not null && Kind == other.Kind && string.Equals(Url, other.Url, StringComparison.Ordinal) && Resolution == other.Resolution && Equals(Gradient, other.Gradient)
        && Equals(FilterInner, other.FilterInner) && Equals(FilterOps, other.FilterOps) && SameSet(Set, other.Set) && SameFade(FadeItems, other.FadeItems) && Equals(Painted, other.Painted) && Request == other.Request;

    private static bool SameFade(CrossFadeItem[]? a, CrossFadeItem[]? b)
    {
        if (a is null || b is null)
        {
            return a is null && b is null;
        }

        if (a.Length != b.Length)
        {
            return false;
        }

        for (int i = 0; i < a.Length; i++)
        {
            if (!a[i].Equals(b[i]))
            {
                return false;
            }
        }

        return true;
    }

    private static bool SameSet(ImageSetItem[]? a, ImageSetItem[]? b)
    {
        if (a is null || b is null)
        {
            return a is null && b is null;
        }

        if (a.Length != b.Length)
        {
            return false;
        }

        for (int i = 0; i < a.Length; i++)
        {
            if (!a[i].Equals(b[i]))
            {
                return false;
            }
        }

        return true;
    }

    /// <inheritdoc/>
    public override bool Equals(object? obj) => Equals(obj as ImageSpec);

    /// <inheritdoc/>
    public override int GetHashCode() => HashCode.Combine(Kind, Url, Gradient, FilterInner, FilterOps, Resolution);
}

/// <summary><c>background-repeat</c> for one axis (Backgrounds 3 §3.4).</summary>
public enum BackgroundRepeatKind : byte
{
    /// <summary><c>repeat</c> (initial).</summary>
    Repeat,

    /// <summary><c>no-repeat</c>.</summary>
    NoRepeat,

    /// <summary><c>space</c>.</summary>
    Space,

    /// <summary><c>round</c>.</summary>
    Round,
}

/// <summary>A box edge for <c>background-origin</c> and <c>background-clip</c>.</summary>
public enum BackgroundBoxKind : byte
{
    /// <summary><c>border-box</c>.</summary>
    BorderBox,

    /// <summary><c>padding-box</c>.</summary>
    PaddingBox,

    /// <summary><c>content-box</c>.</summary>
    ContentBox,

    /// <summary><c>text</c> (clip only).</summary>
    Text,

    /// <summary><c>border-area</c> (clip only): the border itself, without the padding box.</summary>
    BorderArea,

    /// <summary><c>margin-box</c> (<c>mask-origin</c> and <c>mask-clip</c> only).</summary>
    MarginBox,

    /// <summary><c>no-clip</c> (<c>mask-clip</c> only): the mask paints beyond every box.</summary>
    NoClip,

    /// <summary><c>border-area text</c> (<c>background-clip</c> only): the union of the border and the text.</summary>
    BorderAreaText,
}

/// <summary><c>background-attachment</c> (Backgrounds 3 §3.8).</summary>
public enum BackgroundAttachmentKind : byte
{
    /// <summary><c>scroll</c> (initial).</summary>
    Scroll,

    /// <summary><c>fixed</c>: relative to the viewport.</summary>
    Fixed,

    /// <summary><c>local</c>: scrolls with the element's content.</summary>
    Local,
}

/// <summary>How a <c>background-size</c> layer sizes its image.</summary>
public enum BackgroundSizeKind : byte
{
    /// <summary><c>auto auto</c> (initial) or explicit values in <see cref="BackgroundSizeSpec.Width"/> and <see cref="BackgroundSizeSpec.Height"/>.</summary>
    Explicit,

    /// <summary><c>cover</c>.</summary>
    Cover,

    /// <summary><c>contain</c>.</summary>
    Contain,
}

/// <summary>A computed <c>background-size</c> layer.</summary>
public readonly record struct BackgroundSizeSpec(BackgroundSizeKind Kind, Length Width, Length Height)
{
    /// <summary><c>auto</c>.</summary>
    public static BackgroundSizeSpec Auto { get; } = new(BackgroundSizeKind.Explicit, Length.Auto, Length.Auto);

    /// <summary>The size with its lengths multiplied by <paramref name="f"/> (CSS Viewport 1 section 4).</summary>
    internal BackgroundSizeSpec Scaled(double f) => Kind == BackgroundSizeKind.Explicit ? new(Kind, Width.Scaled(f), Height.Scaled(f)) : this;
}

/// <summary>
/// One axis of a <c>background-position</c> or <c>object-position</c>: an offset from the start edge or, when
/// <see cref="FromEnd"/>, from the end edge. A percentage refers to the free space (container minus image), CSS Backgrounds 3 §3.6.
/// </summary>
public readonly record struct PositionAxis(Length Offset, bool FromEnd)
{
    /// <summary>The initial value for the two axes of <c>background-position</c>: 0%.</summary>
    public static PositionAxis Start { get; } = new(Length.FromPercent(0), false);

    /// <summary>The axis with its offset multiplied by <paramref name="f"/> (CSS Viewport 1 section 4).</summary>
    internal PositionAxis Scaled(double f) => new(Offset.Scaled(f), FromEnd);

    /// <summary>The offset in px for a free space of <paramref name="free"/> px.</summary>
    /// <param name="free">Container size minus image size.</param>
    public double Resolve(double free)
    {
        double o = Offset.ResolveOr(free, 0);
        return FromEnd ? free - o : o;
    }
}

/// <summary>A computed two-axis position.</summary>
public readonly record struct PositionSpec(PositionAxis X, PositionAxis Y)
{
    /// <summary><c>0% 0%</c>.</summary>
    public static PositionSpec Origin { get; } = new(PositionAxis.Start, PositionAxis.Start);

    /// <summary>The position with its offsets multiplied by <paramref name="f"/> (CSS Viewport 1 section 4).</summary>
    internal PositionSpec Scaled(double f) => new(X.Scaled(f), Y.Scaled(f));

    /// <summary><c>50% 50%</c>.</summary>
    public static PositionSpec Center { get; } = new(new PositionAxis(Length.FromPercent(50), false), new PositionAxis(Length.FromPercent(50), false));
}

/// <summary>The layered longhands of <c>background</c> other than the color. Layer <i>i</i> takes entry <c>i mod Length</c> of each list (Backgrounds 3 §3.1). Immutable.</summary>
public sealed class BackgroundSpec : IEquatable<BackgroundSpec>
{
    internal BackgroundSpec(
        ImageSpec[] images,
        (BackgroundRepeatKind X, BackgroundRepeatKind Y)[] repeats,
        PositionAxis[] positionsX,
        PositionAxis[] positionsY,
        BackgroundSizeSpec[] sizes,
        BackgroundBoxKind[] origins,
        BackgroundBoxKind[] clips,
        BackgroundAttachmentKind[] attachments)
    {
        Images = images;
        Repeats = repeats;
        PositionsX = positionsX;
        PositionsY = positionsY;
        Sizes = sizes;
        Origins = origins;
        Clips = clips;
        Attachments = attachments;
    }

    /// <summary>The initial value: one layer with no image.</summary>
    public static BackgroundSpec Default { get; } = new(
        [ImageSpec.None],
        [(BackgroundRepeatKind.Repeat, BackgroundRepeatKind.Repeat)],
        [PositionAxis.Start],
        [PositionAxis.Start],
        [BackgroundSizeSpec.Auto],
        [BackgroundBoxKind.PaddingBox],
        [BackgroundBoxKind.BorderBox],
        [BackgroundAttachmentKind.Scroll]);

    /// <summary><c>background-image</c> per layer; its length is the number of layers.</summary>
    public ImageSpec[] Images { get; }

    /// <summary><c>background-repeat</c> (x, y).</summary>
    public (BackgroundRepeatKind X, BackgroundRepeatKind Y)[] Repeats { get; }

    /// <summary><c>background-position-x</c>.</summary>
    public PositionAxis[] PositionsX { get; }

    /// <summary><c>background-position-y</c>.</summary>
    public PositionAxis[] PositionsY { get; }

    /// <summary><c>background-size</c>.</summary>
    public BackgroundSizeSpec[] Sizes { get; }

    /// <summary><c>background-origin</c>.</summary>
    public BackgroundBoxKind[] Origins { get; }

    /// <summary><c>background-clip</c>.</summary>
    public BackgroundBoxKind[] Clips { get; }

    /// <summary><c>background-attachment</c>.</summary>
    public BackgroundAttachmentKind[] Attachments { get; }

    /// <summary>The number of layers.</summary>
    public int LayerCount => Images.Length;

    internal static T[] MapAll<T>(T[] a, double f, Func<T, double, T> scale)
    {
        var r = new T[a.Length];
        for (int i = 0; i < r.Length; i++)
        {
            r[i] = scale(a[i], f);
        }

        return r;
    }

    /// <summary>True when some layer has an image.</summary>
    public bool HasImages
    {
        get
        {
            foreach (ImageSpec i in Images)
            {
                if (i.Kind != ImageSourceKind.None)
                {
                    return true;
                }
            }

            return false;
        }
    }

    internal BackgroundSpec With(
        ImageSpec[]? images = null,
        (BackgroundRepeatKind X, BackgroundRepeatKind Y)[]? repeats = null,
        PositionAxis[]? positionsX = null,
        PositionAxis[]? positionsY = null,
        BackgroundSizeSpec[]? sizes = null,
        BackgroundBoxKind[]? origins = null,
        BackgroundBoxKind[]? clips = null,
        BackgroundAttachmentKind[]? attachments = null) =>
        // Copying a longhand that is already there (the initial value onto the initial value, most often) needs no new object.
        Keeps(images, Images) && Keeps(repeats, Repeats) && Keeps(positionsX, PositionsX) && Keeps(positionsY, PositionsY)
        && Keeps(sizes, Sizes) && Keeps(origins, Origins) && Keeps(clips, Clips) && Keeps(attachments, Attachments) ? this :
        new(images ?? Images, repeats ?? Repeats, positionsX ?? PositionsX, positionsY ?? PositionsY, sizes ?? Sizes, origins ?? Origins, clips ?? Clips, attachments ?? Attachments);

    private static bool Keeps<T>(T[]? given, T[] kept) => given is null || ReferenceEquals(given, kept);

    /// <inheritdoc/>
    public bool Equals(BackgroundSpec? other) =>
        other is not null && (ReferenceEquals(this, other)
        || (Same(Images, other.Images) && Same(Repeats, other.Repeats) && Same(PositionsX, other.PositionsX) && Same(PositionsY, other.PositionsY) && Same(Sizes, other.Sizes)
            && Same(Origins, other.Origins) && Same(Clips, other.Clips) && Same(Attachments, other.Attachments)));

    /// <inheritdoc/>
    public override bool Equals(object? obj) => Equals(obj as BackgroundSpec);

    /// <inheritdoc/>
    public override int GetHashCode() => HashCode.Combine(Images.Length, Repeats.Length, PositionsX.Length, Sizes.Length, Images[0]);

    internal static bool Same<T>(T[] a, T[] b)
    {
        if (a.Length != b.Length)
        {
            return false;
        }

        for (int i = 0; i < a.Length; i++)
        {
            if (!EqualityComparer<T>.Default.Equals(a[i], b[i]))
            {
                return false;
            }
        }

        return true;
    }
}

/// <summary>The edge-repeat mode of <c>border-image-repeat</c> (Backgrounds 3 §6.5).</summary>
public enum BorderImageRepeatKind : byte
{
    /// <summary><c>stretch</c> (initial).</summary>
    Stretch,

    /// <summary><c>repeat</c>.</summary>
    Repeat,

    /// <summary><c>round</c>.</summary>
    Round,

    /// <summary><c>space</c>.</summary>
    Space,
}

/// <summary>One side of <c>border-image-width</c> or <c>-outset</c>, or of <c>-slice</c>: a number (multiplier or image pixels), a length or percentage, or auto.</summary>
public readonly record struct BorderImageValue(Length Value);

/// <summary>The border-image longhands, computed. Immutable.</summary>
public sealed class BorderImageSpec : IEquatable<BorderImageSpec>
{
    internal BorderImageSpec(ImageSpec source, Length[] slice, bool fill, Length[] width, Length[] outset, BorderImageRepeatKind repeatX, BorderImageRepeatKind repeatY)
    {
        Source = source;
        Slice = slice;
        Fill = fill;
        Width = width;
        Outset = outset;
        RepeatX = repeatX;
        RepeatY = repeatY;
    }

    /// <summary>The initial value: no source, slice 100%, width 1, outset 0, stretch.</summary>
    public static BorderImageSpec Default { get; } = new(
        ImageSpec.None,
        [Length.FromPercent(100), Length.FromPercent(100), Length.FromPercent(100), Length.FromPercent(100)],
        false,
        [new Length(LengthKind.Number, 1), new Length(LengthKind.Number, 1), new Length(LengthKind.Number, 1), new Length(LengthKind.Number, 1)],
        [new Length(LengthKind.Number, 0), new Length(LengthKind.Number, 0), new Length(LengthKind.Number, 0), new Length(LengthKind.Number, 0)],
        BorderImageRepeatKind.Stretch,
        BorderImageRepeatKind.Stretch);

    /// <summary><c>border-image-source</c>.</summary>
    public ImageSpec Source { get; }

    /// <summary><c>border-image-slice</c> top, right, bottom, left: <see cref="LengthKind.Number"/> (image pixels) or <see cref="LengthKind.Percent"/>.</summary>
    public Length[] Slice { get; }

    /// <summary>The <c>fill</c> keyword of <c>border-image-slice</c>.</summary>
    public bool Fill { get; }

    /// <summary><c>border-image-width</c> top, right, bottom, left: a number (times the border width), a length, a percentage or auto.</summary>
    public Length[] Width { get; }

    /// <summary><c>border-image-outset</c> top, right, bottom, left: a number (times the border width) or a length.</summary>
    public Length[] Outset { get; }

    /// <summary>Horizontal repeat mode.</summary>
    public BorderImageRepeatKind RepeatX { get; }

    /// <summary>Vertical repeat mode.</summary>
    public BorderImageRepeatKind RepeatY { get; }

    internal BorderImageSpec With(ImageSpec? source = null, Length[]? slice = null, bool? fill = null, Length[]? width = null, Length[]? outset = null, BorderImageRepeatKind? rx = null, BorderImageRepeatKind? ry = null) =>
        (source is null || ReferenceEquals(source, Source)) && (slice is null || ReferenceEquals(slice, Slice)) && (fill ?? Fill) == Fill
        && (width is null || ReferenceEquals(width, Width)) && (outset is null || ReferenceEquals(outset, Outset)) && (rx ?? RepeatX) == RepeatX
        && (ry ?? RepeatY) == RepeatY ? this :
        new(source ?? Source, slice ?? Slice, fill ?? Fill, width ?? Width, outset ?? Outset, rx ?? RepeatX, ry ?? RepeatY);

    /// <inheritdoc/>
    public bool Equals(BorderImageSpec? other) =>
        other is not null && Source.Equals(other.Source) && Fill == other.Fill && RepeatX == other.RepeatX && RepeatY == other.RepeatY
        && BackgroundSpec.Same(Slice, other.Slice) && BackgroundSpec.Same(Width, other.Width) && BackgroundSpec.Same(Outset, other.Outset);

    /// <inheritdoc/>
    public override bool Equals(object? obj) => Equals(obj as BorderImageSpec);

    /// <inheritdoc/>
    public override int GetHashCode() => HashCode.Combine(Source, Fill, RepeatX, RepeatY);
}

/// <summary>One <c>box-shadow</c> or <c>text-shadow</c> entry; lengths are px.</summary>
public readonly record struct ShadowSpec(ColorValue Color, double OffsetX, double OffsetY, double Blur, double Spread, bool Inset);

/// <summary>An immutable list of shadows, first on top.</summary>
public sealed class ShadowList : IEquatable<ShadowList>
{
    internal ShadowList(ShadowSpec[] items) => Items = items;

    /// <summary>The empty list (<c>none</c>).</summary>
    public static ShadowList None { get; } = new([]);

    /// <summary>The shadows, first on top.</summary>
    public ShadowSpec[] Items { get; }

    /// <summary>The list with every offset, blur and spread multiplied by <paramref name="factor"/> (an inherited text shadow under a different zoom).</summary>
    internal ShadowList Scaled(double factor)
    {
        if (Items.Length == 0)
        {
            return this;
        }

        var scaled = new ShadowSpec[Items.Length];
        for (int i = 0; i < scaled.Length; i++)
        {
            ShadowSpec s = Items[i];
            scaled[i] = s with { OffsetX = s.OffsetX * factor, OffsetY = s.OffsetY * factor, Blur = s.Blur * factor, Spread = s.Spread * factor };
        }

        return new ShadowList(scaled);
    }

    /// <summary>The number of shadows.</summary>
    public int Count => Items.Length;

    /// <inheritdoc/>
    public bool Equals(ShadowList? other) => other is not null && BackgroundSpec.Same(Items, other.Items);

    /// <inheritdoc/>
    public override bool Equals(object? obj) => Equals(obj as ShadowList);

    /// <inheritdoc/>
    public override int GetHashCode() => Items.Length;
}

/// <summary>The line types of <c>text-decoration-line</c>.</summary>
[Flags]
public enum TextDecorationLines : byte
{
    /// <summary><c>none</c>.</summary>
    None = 0,

    /// <summary><c>underline</c>.</summary>
    Underline = 1,

    /// <summary><c>overline</c>.</summary>
    Overline = 2,

    /// <summary><c>line-through</c>.</summary>
    LineThrough = 4,
}

/// <summary><c>text-decoration-style</c> (Text Decoration 4 §2.3).</summary>
public enum TextDecorationStyleKind : byte
{
    /// <summary><c>solid</c> (initial).</summary>
    Solid,

    /// <summary><c>double</c>.</summary>
    DoubleLine,

    /// <summary><c>dotted</c>.</summary>
    Dotted,

    /// <summary><c>dashed</c>.</summary>
    Dashed,

    /// <summary><c>wavy</c>.</summary>
    Wavy,
}

/// <summary><c>text-underline-position</c> keywords (Text Decoration 4 §3.2). The vertical part (<see cref="FromFont"/>, <see cref="Under"/>) and the side (<see cref="Left"/>, <see cref="Right"/>) combine.</summary>
[Flags]
public enum TextUnderlinePositionKind : byte
{
    /// <summary><c>auto</c> (initial).</summary>
    Auto = 0,

    /// <summary><c>from-font</c>.</summary>
    FromFont = 1,

    /// <summary><c>under</c>.</summary>
    Under = 2,

    /// <summary><c>left</c>: in vertical text the underline is on the left of the text.</summary>
    Left = 4,

    /// <summary><c>right</c>: in vertical text the underline is on the right of the text.</summary>
    Right = 8,
}

/// <summary><c>object-fit</c> (Images 3 §5.5).</summary>
public enum ObjectFitKind : byte
{
    /// <summary><c>fill</c> (initial).</summary>
    Fill,

    /// <summary><c>contain</c>.</summary>
    Contain,

    /// <summary><c>cover</c>.</summary>
    Cover,

    /// <summary><c>none</c>.</summary>
    None,

    /// <summary><c>scale-down</c>.</summary>
    ScaleDown,
}

/// <summary><c>image-rendering</c> (Images 3 §5.3).</summary>
public enum ImageRenderingKind : byte
{
    /// <summary><c>auto</c> (initial): smooth.</summary>
    Auto,

    /// <summary><c>smooth</c> / <c>high-quality</c>.</summary>
    Smooth,

    /// <summary><c>crisp-edges</c>.</summary>
    CrispEdges,

    /// <summary><c>pixelated</c>.</summary>
    Pixelated,
}

/// <summary>One candidate of an <c>image-set()</c>: the image, its resolution in image pixels per CSS px, and the <c>type()</c> text if one was written.</summary>
internal readonly record struct ImageSetItem(ImageSpec Image, double Resolution, string? Type);

/// <summary>One argument of a <c>cross-fade()</c>: an image or, when <see cref="Image"/> is null, a color, with its computed percentage (CSS Images 4 §2.6).</summary>
internal readonly record struct CrossFadeItem(ImageSpec? Image, ColorValue Color, double Percent);

internal enum ViewBoxKind : byte
{
    None,
    Inset,
    Rect,
    Xywh,
}

// `object-view-box` (CSS Images 4): a <basic-shape-rect> over the natural size. The four values are in the order the function takes them.
internal readonly record struct ViewBoxSpec(ViewBoxKind Kind, Length A, Length B, Length C, Length D)
{
    public ViewBoxSpec Scaled(double f) => Kind == ViewBoxKind.None ? this : new ViewBoxSpec(Kind, A.Scaled(f), B.Scaled(f), C.Scaled(f), D.Scaled(f));

    // The view box inside content of the given natural size. False when it is none or has no area, and the content is then shown whole.
    public bool TryResolve(double width, double height, out Rect box)
    {
        double x, y, w, h;
        switch (Kind)
        {
            case ViewBoxKind.Inset:
                x = D.Resolve(width);
                y = A.Resolve(height);
                w = width - x - B.Resolve(width);
                h = height - y - C.Resolve(height);
                break;
            case ViewBoxKind.Rect:
                // CSS Shapes 1: the edges are measured from the top and left; auto is that side's own edge.
                x = D.Kind == LengthKind.Auto ? 0 : D.Resolve(width);
                y = A.Kind == LengthKind.Auto ? 0 : A.Resolve(height);
                w = (B.Kind == LengthKind.Auto ? width : B.Resolve(width)) - x;
                h = (C.Kind == LengthKind.Auto ? height : C.Resolve(height)) - y;
                break;
            case ViewBoxKind.Xywh:
                x = A.Resolve(width);
                y = B.Resolve(height);
                w = C.Resolve(width);
                h = D.Resolve(height);
                break;
            default:
                box = default;
                return false;
        }

        box = new Rect(x, y, w, h);
        return w > 0 && h > 0 && double.IsFinite(x) && double.IsFinite(y) && double.IsFinite(w) && double.IsFinite(h);
    }

    public string ToCss() => Kind switch
    {
        ViewBoxKind.Inset => "inset(" + A.ToCss() + " " + B.ToCss() + " " + C.ToCss() + " " + D.ToCss() + ")",
        ViewBoxKind.Rect => "rect(" + A.ToCss() + " " + B.ToCss() + " " + C.ToCss() + " " + D.ToCss() + ")",
        ViewBoxKind.Xywh => "xywh(" + A.ToCss() + " " + B.ToCss() + " " + C.ToCss() + " " + D.ToCss() + ")",
        _ => "none",
    };
}
