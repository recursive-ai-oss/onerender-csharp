using OneRender.Painting;

namespace OneRender.Style;

/// <summary>What an <c>offset-path</c> is (CSS Motion Path 1 §2.1).</summary>
internal enum OffsetPathKind : byte
{
    /// <summary><c>none</c>: the element has no offset transform.</summary>
    None,

    /// <summary><c>ray()</c> (§2.1.1).</summary>
    Ray,

    /// <summary><c>inset()</c>.</summary>
    Inset,

    /// <summary><c>circle()</c>.</summary>
    Circle,

    /// <summary><c>ellipse()</c>.</summary>
    Ellipse,

    /// <summary><c>polygon()</c>.</summary>
    Polygon,

    /// <summary><c>path()</c>.</summary>
    Path,

    /// <summary><c>rect()</c>.</summary>
    Rect,

    /// <summary><c>xywh()</c>.</summary>
    Xywh,

    /// <summary><c>shape()</c>.</summary>
    Shape,

    /// <summary><c>url()</c> to an SVG shape.</summary>
    Url,

    /// <summary>A <c>&lt;coord-box&gt;</c> alone: the path is <c>inset(0 round X)</c> of the box (§2.1).</summary>
    Box,
}

/// <summary>The <c>&lt;ray-size&gt;</c> of <c>ray()</c> (§2.1.1).</summary>
internal enum RaySizeKind : byte
{
    /// <summary><c>closest-side</c>, the default.</summary>
    ClosestSide,

    /// <summary><c>closest-corner</c>.</summary>
    ClosestCorner,

    /// <summary><c>farthest-side</c>.</summary>
    FarthestSide,

    /// <summary><c>farthest-corner</c>.</summary>
    FarthestCorner,

    /// <summary><c>sides</c>: to where the ray leaves the box.</summary>
    Sides,
}

/// <summary>The three kinds of <c>offset-position</c> (§2.3).</summary>
internal enum OffsetPositionKind : byte
{
    /// <summary><c>normal</c>: the element has no offset starting position.</summary>
    Normal,

    /// <summary><c>auto</c>: the top-left corner of the element's own box.</summary>
    Auto,

    /// <summary>A <c>&lt;position&gt;</c> in the containing block.</summary>
    Position,
}

/// <summary>Computed <c>offset-position</c>.</summary>
internal readonly record struct OffsetPositionSpec(OffsetPositionKind Kind, PositionSpec Position)
{
    /// <summary><c>normal</c>, the initial value.</summary>
    public static OffsetPositionSpec Normal { get; } = new(OffsetPositionKind.Normal, PositionSpec.Center);
}

/// <summary>Computed <c>offset-anchor</c>: <c>auto</c> (the transform origin) or a position in the reference box.</summary>
internal readonly record struct OffsetAnchorSpec(bool IsAuto, PositionSpec Position)
{
    /// <summary><c>auto</c>, the initial value.</summary>
    public static OffsetAnchorSpec Auto { get; } = new(true, PositionSpec.Center);
}

/// <summary>
/// Computed <c>offset-rotate</c> (§2.5): an optional <c>auto</c> and an angle. <c>reverse</c> is <c>auto</c> plus 180 degrees, which is
/// also how the interpolation sees it.
/// </summary>
internal readonly record struct OffsetRotateSpec(bool Auto, double Degrees)
{
    /// <summary><c>auto</c>, the initial value.</summary>
    public static OffsetRotateSpec Initial { get; } = new(true, 0);
}

/// <summary>One command of a <c>shape()</c> (CSS Shapes 2 §3.2). Coordinates are kept as lengths: percentages resolve against the reference box.</summary>
internal sealed class ShapeCommand
{
    /// <summary>Move, line, hline, vline, curve, smooth, arc or close.</summary>
    public ShapeOp Op { get; init; }

    /// <summary>True for <c>by</c> (relative to the current point), false for <c>to</c>.</summary>
    public bool By { get; init; }

    /// <summary>End point x (or the only coordinate of <c>hline</c>).</summary>
    public Length X { get; init; }

    /// <summary>End point y (or the only coordinate of <c>vline</c>).</summary>
    public Length Y { get; init; }

    /// <summary>First control point; <c>curve</c> only.</summary>
    public Length C1X { get; init; }

    /// <summary>First control point y.</summary>
    public Length C1Y { get; init; }

    /// <summary>Second control point x; <c>curve</c> with two controls, and <c>smooth</c> with one.</summary>
    public Length C2X { get; init; }

    /// <summary>Second control point y.</summary>
    public Length C2Y { get; init; }

    /// <summary>True when the second control point is present.</summary>
    public bool HasC2 { get; init; }

    /// <summary>Arc radius x (a length, or a percentage of the reference box's diagonal measure).</summary>
    public Length RadiusX { get; init; }

    /// <summary>Arc radius y.</summary>
    public Length RadiusY { get; init; }

    /// <summary>Arc sweep: true for <c>cw</c>.</summary>
    public bool Clockwise { get; init; }

    /// <summary>Arc size: true for <c>large</c>.</summary>
    public bool Large { get; init; }

    /// <summary>Arc rotation in degrees.</summary>
    public double RotateDegrees { get; init; }

    /// <summary>Which of the end point and control points are measured from the far edge of the reference box (<c>to right 5px</c>).</summary>
    public ShapeEnds Ends { get; init; }

    /// <summary>Where the offsets of the first control point start: 0 the reference box origin, 1 the start of the segment, 2 its end.</summary>
    public byte C1From { get; init; }

    /// <summary>Where the offsets of the second control point start; see <see cref="C1From"/>.</summary>
    public byte C2From { get; init; }

    /// <summary>True when the arc gave two radii (horizontal against the width, vertical against the height); one radius is a circle measured against the diagonal.</summary>
    public bool RadiusPair { get; init; }

    /// <summary>The command with every length multiplied by <paramref name="f"/> (CSS Viewport 1 section 4).</summary>
    internal ShapeCommand Scaled(double f) => new()
    {
        Op = Op,
        By = By,
        X = X.Scaled(f),
        Y = Y.Scaled(f),
        C1X = C1X.Scaled(f),
        C1Y = C1Y.Scaled(f),
        C2X = C2X.Scaled(f),
        C2Y = C2Y.Scaled(f),
        HasC2 = HasC2,
        RadiusX = RadiusX.Scaled(f),
        RadiusY = RadiusY.Scaled(f),
        Clockwise = Clockwise,
        Large = Large,
        RotateDegrees = RotateDegrees,
        Ends = Ends,
        C1From = C1From,
        C2From = C2From,
        RadiusPair = RadiusPair,
    };

    internal static ShapeCommand[] ScaleAll(ShapeCommand[] a, double f)
    {
        if (a.Length == 0)
        {
            return a;
        }

        var r = new ShapeCommand[a.Length];
        for (int i = 0; i < r.Length; i++)
        {
            r[i] = a[i].Scaled(f);
        }

        return r;
    }
}

/// <summary>The axes of a <see cref="ShapeCommand"/> that count from the far edge of the reference box.</summary>
[Flags]
internal enum ShapeEnds : byte
{
    /// <summary>None: every offset counts from the near edge.</summary>
    None = 0,

    /// <summary>The end point's x.</summary>
    X = 1,

    /// <summary>The end point's y.</summary>
    Y = 2,

    /// <summary>The first control point's x.</summary>
    C1X = 4,

    /// <summary>The first control point's y.</summary>
    C1Y = 8,

    /// <summary>The second control point's x.</summary>
    C2X = 16,

    /// <summary>The second control point's y.</summary>
    C2Y = 32,
}

/// <summary>The command letters of a <c>shape()</c>.</summary>
internal enum ShapeOp : byte
{
    /// <summary><c>move</c>.</summary>
    Move,

    /// <summary><c>line</c>.</summary>
    Line,

    /// <summary><c>hline</c>.</summary>
    HLine,

    /// <summary><c>vline</c>.</summary>
    VLine,

    /// <summary><c>curve</c>.</summary>
    Curve,

    /// <summary><c>smooth</c>.</summary>
    Smooth,

    /// <summary><c>arc</c>.</summary>
    Arc,

    /// <summary><c>close</c>.</summary>
    Close,
}

/// <summary>A computed <c>offset-path</c>. Immutable, so elements and frames share one instance.</summary>
internal sealed class OffsetPathSpec : IEquatable<OffsetPathSpec>
{
    /// <summary>The most commands a <c>shape()</c> may hold.</summary>
    public const int MaxShapeCommands = 4096;

    /// <summary><c>none</c>.</summary>
    public static readonly OffsetPathSpec None = new(OffsetPathKind.None, "none");

    private PathBuffer? _cached;

    /// <summary>Creates a spec.</summary>
    /// <param name="kind">What the path is.</param>
    /// <param name="text">The computed value as CSS text; two specs with the same text are the same value.</param>
    public OffsetPathSpec(OffsetPathKind kind, string text)
    {
        Kind = kind;
        Text = text;
    }

    /// <summary>What the path is.</summary>
    public OffsetPathKind Kind { get; }

    /// <summary>The computed value as CSS text.</summary>
    public string Text { get; }

    /// <summary>The coord-box (border-box when none was written).</summary>
    public GeometryBox Box { get; init; } = GeometryBox.BorderBox;

    /// <summary>The ray angle in degrees (bearing: 0 is up, clockwise).</summary>
    public double RayDegrees { get; init; }

    /// <summary>The <c>&lt;ray-size&gt;</c>.</summary>
    public RaySizeKind RaySize { get; init; }

    /// <summary>True for <c>contain</c>.</summary>
    public bool RayContain { get; init; }

    /// <summary>The <c>at</c> position of a ray, circle or ellipse when one was written.</summary>
    public PositionSpec? At { get; init; }

    /// <summary>The shape parsed by the shared basic-shape parser (inset, circle, ellipse, polygon, path).</summary>
    public ClipPathSpec? Clip { get; init; }

    /// <summary><c>rect()</c>: top, right, bottom, left (each possibly <c>auto</c>); <c>xywh()</c>: x, y, width, height.</summary>
    public Length[] Lengths { get; init; } = [];

    /// <summary>The corner radii of <c>rect()</c> and <c>xywh()</c> after <c>round</c> (eight values), or empty.</summary>
    public Length[] Radii { get; init; } = [];

    /// <summary>The start point of a <c>shape()</c>.</summary>
    public Length StartX { get; init; }

    /// <summary>The start point y of a <c>shape()</c>.</summary>
    public Length StartY { get; init; }

    /// <summary>The commands of a <c>shape()</c>.</summary>
    public ShapeCommand[] Commands { get; init; } = [];

    /// <summary>Whether the <c>from</c> point counts from the far edge on x (<see cref="ShapeEnds.X"/>) or y (<see cref="ShapeEnds.Y"/>).</summary>
    public ShapeEnds StartEnds { get; init; }

    /// <summary>True when a <c>shape()</c> or <c>path()</c> names the even-odd fill rule.</summary>
    public bool EvenOdd { get; init; }

    /// <summary>The target of a <c>url()</c>.</summary>
    public string? Url
    {
        get => _url;
        init
        {
            _url = value;
            int hash = value is null ? -1 : value.LastIndexOf('#');
            UrlId = hash >= 0 && hash + 1 < value!.Length ? value.Substring(hash + 1) : null;
        }
    }

    /// <summary>The fragment of the <c>url()</c> (the id of the SVG shape it names), or null when it has none.</summary>
    public string? UrlId { get; private set; }

    private readonly string? _url;

    /// <summary>True for the shapes whose coordinates are in the reference box (every basic shape except <c>path()</c>).</summary>
    public bool UsesReferenceBox => Kind is OffsetPathKind.Inset or OffsetPathKind.Circle or OffsetPathKind.Ellipse or OffsetPathKind.Polygon
        or OffsetPathKind.Rect or OffsetPathKind.Xywh or OffsetPathKind.Shape or OffsetPathKind.Box;

    /// <summary>The geometry of a <c>path()</c> that was computed (an interpolation result); parsed from the data otherwise.</summary>
    internal PathBuffer? Geometry { get; init; }

    /// <summary>The path with every length multiplied by <paramref name="f"/> (CSS Viewport 1 section 4: a value inherited under another zoom).</summary>
    internal OffsetPathSpec Scaled(double f)
    {
        if (f == 1 || Kind == OffsetPathKind.None)
        {
            return this;
        }

        return new OffsetPathSpec(Kind, CssText.ScaleText(Text, f))
        {
            Box = Box,
            RayDegrees = RayDegrees,
            RaySize = RaySize,
            RayContain = RayContain,
            At = At?.Scaled(f),
            Clip = Clip?.Scaled(f),
            Lengths = ClipPathSpec.ScaleAll(Lengths, f),
            Radii = ClipPathSpec.ScaleAll(Radii, f),
            StartX = StartX.Scaled(f),
            StartY = StartY.Scaled(f),
            Commands = ShapeCommand.ScaleAll(Commands, f),
            StartEnds = StartEnds,
            EvenOdd = EvenOdd,
            Url = Url,
        };
    }

    /// <summary>The name of a coord-box as written.</summary>
    internal static string CoordBoxName(GeometryBox box) => box switch
    {
        GeometryBox.PaddingBox => "padding-box",
        GeometryBox.ContentBox => "content-box",
        GeometryBox.MarginBox => "margin-box",
        GeometryBox.FillBox => "fill-box",
        GeometryBox.StrokeBox => "stroke-box",
        GeometryBox.ViewBox => "view-box",
        _ => "border-box",
    };

    /// <summary>The parsed geometry of a <c>path()</c>, built once.</summary>
    internal PathBuffer? PathGeometry
    {
        get
        {
            if (Geometry is not null)
            {
                return Geometry;
            }

            if (_cached is null && Kind == OffsetPathKind.Path && Clip?.UsedPathData is { } data)
            {
                var b = new PathBuffer();
                PathDataParser.Parse(data, b, 0, 0, out _);
                _cached = b;
            }

            return _cached;
        }
    }

    /// <inheritdoc/>
    public bool Equals(OffsetPathSpec? other) => other is not null && string.Equals(Text, other.Text, StringComparison.Ordinal);

    /// <inheritdoc/>
    public override bool Equals(object? obj) => Equals(obj as OffsetPathSpec);

    /// <inheritdoc/>
    public override int GetHashCode() => Text.GetHashCode(StringComparison.Ordinal);
}
