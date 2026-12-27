using System.Text;
using OneRender.Painting;
using OneRender.Style;

namespace OneRender.Animation;

// Interpolation of the CSS Motion Path 1 properties (each property's "Animation type: by computed value").
internal static partial class PropertyAnimator
{
    private static bool OffsetInterpolable(PropertyId id, in ComputedValues a, in ComputedValues b)
    {
        switch (id)
        {
            case PropertyId.OffsetRotate:
                // §2.5: the angles interpolate when both have auto or neither does.
                return a.OffsetRotate.Auto == b.OffsetRotate.Auto;
            case PropertyId.OffsetPosition:
                return a.OffsetPosition.Kind == OffsetPositionKind.Position && b.OffsetPosition.Kind == OffsetPositionKind.Position
                    && PositionsInterpolable(a.OffsetPosition.Position, b.OffsetPosition.Position);
            case PropertyId.OffsetAnchor:
                return !a.OffsetAnchor.IsAuto && !b.OffsetAnchor.IsAuto && PositionsInterpolable(a.OffsetAnchor.Position, b.OffsetAnchor.Position);
            default:
                return PathsInterpolable(a.OffsetPath, b.OffsetPath);
        }
    }

    private static bool PositionsInterpolable(PositionSpec pa, PositionSpec pb) =>
        pa.X.FromEnd == pb.X.FromEnd && pa.Y.FromEnd == pb.Y.FromEnd && LengthLike(pa.X.Offset, false) && LengthLike(pb.X.Offset, false)
        && LengthLike(pa.Y.Offset, false) && LengthLike(pb.Y.Offset, false);

    private static void InterpolateOffset(PropertyId id, in ComputedValues from, in ComputedValues to, double t, ref ComputedValues result)
    {
        switch (id)
        {
            case PropertyId.OffsetRotate:
                result.OffsetRotate = new OffsetRotateSpec(from.OffsetRotate.Auto, Lerp(from.OffsetRotate.Degrees, to.OffsetRotate.Degrees, t));
                break;
            case PropertyId.OffsetPosition:
                result.OffsetPosition = new OffsetPositionSpec(OffsetPositionKind.Position, LerpPosition(from.OffsetPosition.Position, to.OffsetPosition.Position, t));
                break;
            case PropertyId.OffsetAnchor:
                result.OffsetAnchor = new OffsetAnchorSpec(false, LerpPosition(from.OffsetAnchor.Position, to.OffsetAnchor.Position, t));
                break;
            default:
                result.OffsetPath = LerpPaths(from.OffsetPath, to.OffsetPath, t);
                break;
        }
    }

    private static PositionSpec LerpPosition(PositionSpec a, PositionSpec b, double t) => new(
        new PositionAxis(LerpLength(a.X.Offset, b.X.Offset, t, false), a.X.FromEnd),
        new PositionAxis(LerpLength(a.Y.Offset, b.Y.Offset, t, false), a.Y.FromEnd));

    // §2.1 and CSS Shapes 1 "Interpolation of basic shapes": the same function and coord-box with matching arguments.
    private static bool PathsInterpolable(OffsetPathSpec a, OffsetPathSpec b)
    {
        if (a.Kind != b.Kind || a.Box != b.Box)
        {
            return false;
        }

        switch (a.Kind)
        {
            case OffsetPathKind.Ray:
                return a.RaySize == b.RaySize && a.RayContain == b.RayContain && (a.At is null) == (b.At is null)
                    && (a.At is null || PositionsInterpolable(a.At.Value, b.At!.Value));
            case OffsetPathKind.Inset:
            case OffsetPathKind.Circle:
            case OffsetPathKind.Ellipse:
            case OffsetPathKind.Polygon:
                return a.Clip is not null && b.Clip is not null && (a.At is null) == (b.At is null) && ClipPathsInterpolable(a.Clip, b.Clip);
            case OffsetPathKind.Path:
                return a.Clip?.PathData is { } pathA && b.Clip?.PathData is { } pathB
                    ? PathsHaveSameStructure(pathA, pathB)
                    : SameStructure(a.PathGeometry, b.PathGeometry);
            case OffsetPathKind.Rect:
            case OffsetPathKind.Xywh:
                return a.Radii.Length == b.Radii.Length && AllLengthsNoAuto(a.Lengths) && AllLengthsNoAuto(b.Lengths) && AllLengths(a.Radii) && AllLengths(b.Radii);
            case OffsetPathKind.Shape:
                return ShapesInterpolable(a, b);
            default:
                return false;
        }
    }

    private static bool AllLengthsNoAuto(Length[] items)
    {
        foreach (Length l in items)
        {
            if (l.IsAuto)
            {
                return false;
            }
        }

        return AllLengths(items);
    }

    private static bool SameStructure(PathBuffer? a, PathBuffer? b)
    {
        if (a is null || b is null || a.VerbCount != b.VerbCount || a.CoordCount != b.CoordCount)
        {
            return false;
        }

        return a.Verbs.SequenceEqual(b.Verbs);
    }

    private static bool ShapesInterpolable(OffsetPathSpec a, OffsetPathSpec b)
    {
        if (a.Commands.Length != b.Commands.Length || a.EvenOdd != b.EvenOdd || a.StartEnds != b.StartEnds)
        {
            return false;
        }

        for (int i = 0; i < a.Commands.Length; i++)
        {
            ShapeCommand x = a.Commands[i], y = b.Commands[i];
            if (x.Op != y.Op || x.By != y.By || x.HasC2 != y.HasC2 || x.Clockwise != y.Clockwise || x.Large != y.Large || x.Ends != y.Ends || x.C1From != y.C1From || x.C2From != y.C2From || x.RadiusPair != y.RadiusPair)
            {
                return false;
            }
        }

        return true;
    }

    // The path whose every coordinate is the mix of the two paths' (which have the same verbs), as geometry and as path data.
    private static void MixPaths(PathBuffer pa, PathBuffer pb, double t, PathBuffer geometry, StringBuilder data)
    {
        ReadOnlySpan<byte> verbs = pa.Verbs;
        ReadOnlySpan<float> ca = pa.Coords, cb = pb.Coords;
        int c = 0;
        foreach (byte vb in verbs)
        {
            switch ((PathVerb)vb)
            {
                case PathVerb.Move:
                    {
                        float x = Mix(ca[c], cb[c], t), y = Mix(ca[c + 1], cb[c + 1], t);
                        geometry.MoveTo(x, y);
                        data.Append('M').Append(CssText.Number(x)).Append(' ').Append(CssText.Number(y));
                        c += 2;
                        break;
                    }

                case PathVerb.Line:
                    {
                        float x = Mix(ca[c], cb[c], t), y = Mix(ca[c + 1], cb[c + 1], t);
                        geometry.LineTo(x, y);
                        data.Append('L').Append(CssText.Number(x)).Append(' ').Append(CssText.Number(y));
                        c += 2;
                        break;
                    }

                case PathVerb.Quad:
                    {
                        float x1 = Mix(ca[c], cb[c], t), y1 = Mix(ca[c + 1], cb[c + 1], t), x = Mix(ca[c + 2], cb[c + 2], t), y = Mix(ca[c + 3], cb[c + 3], t);
                        geometry.QuadTo(x1, y1, x, y);
                        data.Append('Q').Append(CssText.Number(x1)).Append(' ').Append(CssText.Number(y1)).Append(' ').Append(CssText.Number(x)).Append(' ').Append(CssText.Number(y));
                        c += 4;
                        break;
                    }

                case PathVerb.Cubic:
                    {
                        float x1 = Mix(ca[c], cb[c], t), y1 = Mix(ca[c + 1], cb[c + 1], t), x2 = Mix(ca[c + 2], cb[c + 2], t), y2 = Mix(ca[c + 3], cb[c + 3], t);
                        float x = Mix(ca[c + 4], cb[c + 4], t), y = Mix(ca[c + 5], cb[c + 5], t);
                        geometry.CubicTo(x1, y1, x2, y2, x, y);
                        data.Append('C').Append(CssText.Number(x1)).Append(' ').Append(CssText.Number(y1)).Append(' ').Append(CssText.Number(x2)).Append(' ')
                            .Append(CssText.Number(y2)).Append(' ').Append(CssText.Number(x)).Append(' ').Append(CssText.Number(y));
                        c += 6;
                        break;
                    }

                default:
                    geometry.Close();
                    data.Append('Z');
                    break;
            }
        }

    }

    private static OffsetPathSpec LerpPaths(OffsetPathSpec a, OffsetPathSpec b, double t)
    {
        string boxText = a.Box == GeometryBox.BorderBox ? string.Empty : " " + OffsetPathSpec.CoordBoxName(a.Box);
        switch (a.Kind)
        {
            case OffsetPathKind.Ray:
                {
                    double deg = Lerp(a.RayDegrees, b.RayDegrees, t);
                    PositionSpec? at = a.At is { } pa ? LerpPosition(pa, b.At!.Value, t) : null;
                    var sb = new StringBuilder("ray(").Append(CssText.Number(deg)).Append("deg").Append(a.RaySize switch
                    {
                        RaySizeKind.ClosestSide => string.Empty, // the default size is left out
                        RaySizeKind.ClosestCorner => " closest-corner",
                        RaySizeKind.FarthestSide => " farthest-side",
                        RaySizeKind.FarthestCorner => " farthest-corner",
                        _ => " sides",
                    });
                    if (a.RayContain)
                    {
                        sb.Append(" contain");
                    }

                    if (at is { } p)
                    {
                        sb.Append(" at ").Append(StyleComputer.OffsetPositionText(p));
                    }

                    sb.Append(')').Append(boxText);
                    return new OffsetPathSpec(OffsetPathKind.Ray, sb.ToString()) { Box = a.Box, RayDegrees = deg, RaySize = a.RaySize, RayContain = a.RayContain, At = at };
                }

            case OffsetPathKind.Inset:
            case OffsetPathKind.Circle:
            case OffsetPathKind.Ellipse:
            case OffsetPathKind.Polygon:
                {
                    ClipPathSpec clip = LerpClipPaths(a.Clip!, b.Clip!, t);
                    PositionSpec? at = a.At is not null ? clip.Center : null;
                    return new OffsetPathSpec(a.Kind, clip.Text + boxText) { Box = a.Box, Clip = clip, At = at };
                }

            case OffsetPathKind.Path:
                {
                    var geometry = new PathBuffer();
                    string d;
                    if (a.Clip?.PathData is { } from && b.Clip?.PathData is { } to)
                    {
                        d = PathInterpolation.Mix(from, to, t);
                        PathDataParser.Parse(d, geometry, 0, 0, out _);
                    }
                    else
                    {
                        var data = new StringBuilder();
                        MixPaths(a.PathGeometry!, b.PathGeometry!, t, geometry, data);
                        d = data.ToString();
                    }

                    var clip = new ClipPathSpec(ClipPathKind.Shape, "path(\"" + d + "\")") { Shape = ShapeKind.Path, PathData = d };
                    return new OffsetPathSpec(OffsetPathKind.Path, "path(\"" + d + "\")" + boxText) { Box = a.Box, Clip = clip, Geometry = geometry };
                }

            case OffsetPathKind.Rect:
            case OffsetPathKind.Xywh:
                {
                    Length[] l = LerpAll(a.Lengths, b.Lengths, t, false);
                    Length[] r = LerpAll(a.Radii, b.Radii, t, true);
                    var sb = new StringBuilder(a.Kind == OffsetPathKind.Rect ? "rect(" : "xywh(");
                    for (int i = 0; i < 4; i++)
                    {
                        sb.Append(i > 0 ? " " : string.Empty).Append(l[i].ToCss());
                    }

                    foreach (Length rl in r)
                    {
                        sb.Append(' ').Append(rl.ToCss());
                    }

                    sb.Append(')').Append(boxText);
                    return new OffsetPathSpec(a.Kind, sb.ToString()) { Box = a.Box, Lengths = l, Radii = r };
                }

            default:
                {
                    var cmds = new ShapeCommand[a.Commands.Length];
                    Length sx = LerpLength(a.StartX, b.StartX, t, false), sy = LerpLength(a.StartY, b.StartY, t, false);
                    var sb = new StringBuilder("shape(").Append(a.EvenOdd ? "evenodd " : string.Empty).Append("from ").Append(sx.ToCss()).Append(' ').Append(sy.ToCss());
                    for (int i = 0; i < cmds.Length; i++)
                    {
                        ShapeCommand x = a.Commands[i], y = b.Commands[i];
                        cmds[i] = new ShapeCommand
                        {
                            Op = x.Op,
                            By = x.By,
                            HasC2 = x.HasC2,
                            Clockwise = x.Clockwise,
                            Large = x.Large,
                            X = LerpLength(x.X, y.X, t, false),
                            Y = LerpLength(x.Y, y.Y, t, false),
                            C1X = LerpLength(x.C1X, y.C1X, t, false),
                            C1Y = LerpLength(x.C1Y, y.C1Y, t, false),
                            C2X = LerpLength(x.C2X, y.C2X, t, false),
                            C2Y = LerpLength(x.C2Y, y.C2Y, t, false),
                            RadiusX = LerpLength(x.RadiusX, y.RadiusX, t, true),
                            RadiusY = LerpLength(x.RadiusY, y.RadiusY, t, true),
                            RotateDegrees = Lerp(x.RotateDegrees, y.RotateDegrees, t),
                            Ends = x.Ends,
                            C1From = x.C1From,
                            C2From = x.C2From,
                            RadiusPair = x.RadiusPair,
                        };
                        sb.Append(", ").Append(cmds[i].Op.ToString().ToLowerInvariant()).Append(cmds[i].By ? " by " : " to ").Append(cmds[i].X.ToCss()).Append(' ').Append(cmds[i].Y.ToCss());
                    }

                    sb.Append(')').Append(boxText);
                    return new OffsetPathSpec(OffsetPathKind.Shape, sb.ToString()) { Box = a.Box, StartX = sx, StartY = sy, StartEnds = a.StartEnds, Commands = cmds, EvenOdd = a.EvenOdd };
                }
        }
    }

    private static float Mix(float a, float b, double t) => (float)(a + ((b - a) * t));
}
