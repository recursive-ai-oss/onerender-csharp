using System.Globalization;
using OneRender.Layout;

namespace OneRender.Interaction;

/// <summary>The box of an element that a resize observer watches (Resize Observer §2, <c>ResizeObserverBoxOptions</c>).</summary>
public enum ResizeObserverBox : byte
{
    /// <summary><c>content-box</c>: the content area, inside padding and scrollbars. The default of <c>observe()</c>.</summary>
    ContentBox,

    /// <summary><c>border-box</c>: the border area.</summary>
    BorderBox,

    /// <summary><c>device-pixel-content-box</c>: the content area in whole device pixels, each edge snapped to the pixel grid.</summary>
    DevicePixelContentBox,
}

/// <summary>A width and a height, as a resize observer reports a size and remembers the last one it reported.</summary>
public readonly struct ObservedSize : IEquatable<ObservedSize>
{
    /// <summary>Creates a size.</summary>
    /// <param name="width">Width: CSS px, or device pixels for <see cref="ResizeObserverBox.DevicePixelContentBox"/>.</param>
    /// <param name="height">Height, in the same unit.</param>
    public ObservedSize(double width, double height)
    {
        Width = width;
        Height = height;
    }

    /// <summary>The width (the inline size, as only horizontal writing is laid out).</summary>
    public double Width { get; }

    /// <summary>The height (the block size).</summary>
    public double Height { get; }

    /// <summary>
    /// The size a new observation starts with as its last reported size: (-1, -1), which no real size equals, so the first
    /// observation of any element, even one of size 0 by 0, is active (Resize Observer §3.1: <c>lastReportedSizes</c> starts at [(-1,-1)]).
    /// </summary>
    public static ObservedSize NeverReported => new(-1, -1);

    /// <inheritdoc />
    public bool Equals(ObservedSize other) => Width.Equals(other.Width) && Height.Equals(other.Height);

    /// <inheritdoc />
    public override bool Equals(object? obj) => obj is ObservedSize s && Equals(s);

    /// <inheritdoc />
    public override int GetHashCode() => HashCode.Combine(Width, Height);

    /// <summary>Equality.</summary>
    public static bool operator ==(ObservedSize left, ObservedSize right) => left.Equals(right);

    /// <summary>Inequality.</summary>
    public static bool operator !=(ObservedSize left, ObservedSize right) => !left.Equals(right);

    /// <inheritdoc />
    public override string ToString() => FormattableString.Invariant($"{Width:0.##} x {Height:0.##}");
}

/// <summary>
/// The sizes of one observed element after layout (Resize Observer §3.4.8, "calculate box size"). An element with no CSS layout box
/// (<c>display: none</c>, <c>display: contents</c>, not attached) and a non-replaced inline box have <see cref="HasBox"/> false and size 0 by 0.
/// </summary>
public readonly struct ResizeObservation
{
    internal ResizeObservation(ObservedSize content, ObservedSize border, ObservedSize devicePixelContent, double contentLeft, double contentTop)
    {
        HasBox = true;
        ContentBox = content;
        BorderBox = border;
        DevicePixelContentBox = devicePixelContent;
        ContentLeft = contentLeft;
        ContentTop = contentTop;
    }

    /// <summary>True when the element has a box that has a size.</summary>
    public bool HasBox { get; }

    /// <summary>The content box size in CSS px: the border box less border, padding and the room scrollbars take.</summary>
    public ObservedSize ContentBox { get; }

    /// <summary>The border box size in CSS px. Transforms do not change it.</summary>
    public ObservedSize BorderBox { get; }

    /// <summary>
    /// The content box in whole device pixels: the content box's left and right (top and bottom) edges, in the page's layout space,
    /// are each rounded to the pixel grid (halves away from zero) and the size is the distance between them.
    /// </summary>
    public ObservedSize DevicePixelContentBox { get; }

    /// <summary>The <c>x</c> of the DOM content rect (Resize Observer §3.3.1): the left padding, in CSS px.</summary>
    public double ContentLeft { get; }

    /// <summary>The <c>y</c> of the DOM content rect: the top padding, in CSS px.</summary>
    public double ContentTop { get; }

    /// <summary>The size of the chosen box.</summary>
    /// <param name="box">Which box.</param>
    public ObservedSize Of(ResizeObserverBox box) => box switch
    {
        ResizeObserverBox.BorderBox => BorderBox,
        ResizeObserverBox.DevicePixelContentBox => DevicePixelContentBox,
        _ => ContentBox,
    };

    /// <summary>
    /// <c>ResizeObservation.isActive()</c>: whether the size of the observed box differs from the last one reported.
    /// A caller that reports an observation stores <c>Of(box)</c> as the new last reported size.
    /// </summary>
    /// <param name="box">The observed box.</param>
    /// <param name="lastReported">The last size reported to the observer; <see cref="ObservedSize.NeverReported"/> at first.</param>
    public bool IsActive(ResizeObserverBox box, ObservedSize lastReported) => Of(box) != lastReported;
}

/// <summary>A length of an <see cref="IntersectionMargin"/> side: pixels, or a percentage of the width (left and right) or height (top and bottom) of the rectangle it grows.</summary>
public readonly struct MarginLength : IEquatable<MarginLength>
{
    /// <summary>Creates a margin length.</summary>
    /// <param name="value">Pixels, or the percentage as written (10 for <c>10%</c>).</param>
    /// <param name="isPercent">True for a percentage.</param>
    public MarginLength(double value, bool isPercent)
    {
        Value = value;
        IsPercent = isPercent;
    }

    /// <summary>Pixels, or the percentage as written.</summary>
    public double Value { get; }

    /// <summary>True when <see cref="Value"/> is a percentage.</summary>
    public bool IsPercent { get; }

    internal double Resolve(double basis) => IsPercent ? basis * Value / 100 : Value;

    /// <inheritdoc />
    public bool Equals(MarginLength other) => Value.Equals(other.Value) && IsPercent == other.IsPercent;

    /// <inheritdoc />
    public override bool Equals(object? obj) => obj is MarginLength m && Equals(m);

    /// <inheritdoc />
    public override int GetHashCode() => HashCode.Combine(Value, IsPercent);

    /// <summary>Equality.</summary>
    public static bool operator ==(MarginLength left, MarginLength right) => left.Equals(right);

    /// <summary>Inequality.</summary>
    public static bool operator !=(MarginLength left, MarginLength right) => !left.Equals(right);
}

/// <summary>
/// A <c>rootMargin</c> or <c>scrollMargin</c> (Intersection Observer §2.2): offsets that grow a rectangle, positive values outward. A
/// default value is "0px" on every side.
/// </summary>
public readonly struct IntersectionMargin : IEquatable<IntersectionMargin>
{
    /// <summary>Creates a margin from four pixel offsets.</summary>
    /// <param name="top">Top offset in px.</param>
    /// <param name="right">Right offset in px.</param>
    /// <param name="bottom">Bottom offset in px.</param>
    /// <param name="left">Left offset in px.</param>
    public IntersectionMargin(double top, double right, double bottom, double left)
        : this(new MarginLength(top, false), new MarginLength(right, false), new MarginLength(bottom, false), new MarginLength(left, false))
    {
    }

    /// <summary>Creates a margin from four lengths.</summary>
    /// <param name="top">Top offset.</param>
    /// <param name="right">Right offset.</param>
    /// <param name="bottom">Bottom offset.</param>
    /// <param name="left">Left offset.</param>
    public IntersectionMargin(MarginLength top, MarginLength right, MarginLength bottom, MarginLength left)
    {
        Top = top;
        Right = right;
        Bottom = bottom;
        Left = left;
    }

    /// <summary>The top offset.</summary>
    public MarginLength Top { get; }

    /// <summary>The right offset.</summary>
    public MarginLength Right { get; }

    /// <summary>The bottom offset.</summary>
    public MarginLength Bottom { get; }

    /// <summary>The left offset.</summary>
    public MarginLength Left { get; }

    /// <summary>
    /// Parses the text of a <c>rootMargin</c> option (Intersection Observer §2.2, "parse a margin"): one to four values, each a number of
    /// <c>px</c>, a percentage or a bare <c>0</c>, separated by white space, expanded like <c>margin</c> (one value: all sides; two: top and
    /// bottom, then left and right; three: top, left and right, bottom).
    /// </summary>
    /// <param name="text">The text; empty means "0px".</param>
    /// <param name="margin">Receives the margin.</param>
    /// <returns>False for any other syntax, which the specification makes a <c>SyntaxError</c>.</returns>
    public static bool TryParse(ReadOnlySpan<char> text, out IntersectionMargin margin)
    {
        margin = default;
        Span<MarginLength> v = stackalloc MarginLength[4];
        int n = 0;
        text = text.Trim();
        while (!text.IsEmpty)
        {
            if (n == 4)
            {
                return false;
            }

            int end = 0;
            while (end < text.Length && !char.IsWhiteSpace(text[end]))
            {
                end++;
            }

            if (!TryLength(text[..end], out v[n++]))
            {
                return false;
            }

            text = text[end..].TrimStart();
        }

        switch (n)
        {
            case 0:
                return true;
            case 1:
                margin = new IntersectionMargin(v[0], v[0], v[0], v[0]);
                return true;
            case 2:
                margin = new IntersectionMargin(v[0], v[1], v[0], v[1]);
                return true;
            case 3:
                margin = new IntersectionMargin(v[0], v[1], v[2], v[1]);
                return true;
            default:
                margin = new IntersectionMargin(v[0], v[1], v[2], v[3]);
                return true;
        }
    }

    private static bool TryLength(ReadOnlySpan<char> token, out MarginLength length)
    {
        length = default;
        bool percent = false;
        if (token.EndsWith("px", StringComparison.OrdinalIgnoreCase))
        {
            token = token[..^2];
        }
        else if (token.EndsWith("%", StringComparison.Ordinal))
        {
            token = token[..^1];
            percent = true;
        }
        else if (!token.SequenceEqual("0"))
        {
            return false;
        }

        if (token.IsEmpty || !double.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out double value) || !double.IsFinite(value))
        {
            return false;
        }

        length = new MarginLength(value, percent);
        return true;
    }

    // The rectangle grown by the margin. Chrome matching (docs/script-runtime.md): top and bottom percentages are of the height of the
    // rectangle before it grew, left and right ones of its width (Intersection Observer §2.2 says the width for every side), and each side's
    // resolved offset is truncated to a whole pixel toward zero, lengths in px included.
    internal Rect Expand(Rect r)
    {
        double w = r.Width, h = r.Height;
        double t = Math.Truncate(Top.Resolve(h)), rt = Math.Truncate(Right.Resolve(w)), b = Math.Truncate(Bottom.Resolve(h)), l = Math.Truncate(Left.Resolve(w));
        return new Rect(r.X - l, r.Y - t, Math.Max(0, r.Width + l + rt), Math.Max(0, r.Height + t + b));
    }

    /// <inheritdoc />
    public bool Equals(IntersectionMargin other) => Top.Equals(other.Top) && Right.Equals(other.Right) && Bottom.Equals(other.Bottom) && Left.Equals(other.Left);

    /// <inheritdoc />
    public override bool Equals(object? obj) => obj is IntersectionMargin m && Equals(m);

    /// <inheritdoc />
    public override int GetHashCode() => HashCode.Combine(Top, Right, Bottom, Left);

    /// <summary>Equality.</summary>
    public static bool operator ==(IntersectionMargin left, IntersectionMargin right) => left.Equals(right);

    /// <summary>Inequality.</summary>
    public static bool operator !=(IntersectionMargin left, IntersectionMargin right) => !left.Equals(right);
}

/// <summary>
/// One target's intersection with a root (Intersection Observer §3.2.10, the values of an <c>IntersectionObserverEntry</c>). All rectangles are
/// in viewport coordinates, in CSS px.
/// </summary>
public readonly struct IntersectionResult
{
    internal IntersectionResult(Rect targetRect, Rect rootBounds, Rect intersectionRect, bool isIntersecting, double ratio)
    {
        TargetRect = targetRect;
        RootBounds = rootBounds;
        IntersectionRect = intersectionRect;
        IsIntersecting = isIntersecting;
        IntersectionRatio = ratio;
    }

    /// <summary><c>boundingClientRect</c>: the target's bounding box; all zero for a target with no box.</summary>
    public Rect TargetRect { get; }

    /// <summary><c>rootBounds</c>: the root intersection rectangle with the root margin applied.</summary>
    public Rect RootBounds { get; }

    /// <summary>
    /// <c>intersectionRect</c>: the target's box clipped by every scroll container and clip between it and the root, then by the root
    /// intersection rectangle; all zero when nothing is left. May have zero area when the target only touches the root.
    /// </summary>
    public Rect IntersectionRect { get; }

    /// <summary>
    /// <c>isIntersecting</c>: true when something of the target, possibly an edge or a point, is left after the clips and the root. A
    /// target with no box, one clipped away by an ancestor, or one that is not a descendant of the root in the containing block chain, is false.
    /// </summary>
    public bool IsIntersecting { get; }

    /// <summary><c>intersectionRatio</c>: intersection area over target area, 0 to 1; for a target of no area, 1 when intersecting and 0 otherwise.</summary>
    public double IntersectionRatio { get; }

    /// <summary>
    /// The index into <paramref name="thresholds"/> that the entry's <c>thresholdIndex</c> takes (Intersection Observer §3.2.10): the first
    /// threshold greater than the ratio, or the length when the ratio reaches the last. An observer queues an entry when this index or
    /// <see cref="IsIntersecting"/> differs from the one it remembers.
    /// </summary>
    /// <param name="thresholds">The observer's sorted thresholds.</param>
    public int ThresholdIndex(ReadOnlySpan<double> thresholds)
    {
        int i = 0;
        while (i < thresholds.Length && thresholds[i] <= IntersectionRatio)
        {
            i++;
        }

        return i;
    }
}
