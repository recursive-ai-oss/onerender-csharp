using OneRender.Painting;
using System.Numerics;
using System.Text;

namespace OneRender.Style;

// Serialization of the transform properties, as getComputedStyle gives them.
internal static partial class ComputedValueText
{
    // Transforms 1 §15 (serializing a <transform-list>): the resolved value is the matrix the list makes, as matrix() when it is a 2D
    // transform and matrix3d() otherwise; percentages resolve against the reference box (width and height of the border box).
    internal static string TransformText(TransformSpec spec, double refWidth, double refHeight)
    {
        if (spec.IsNone)
        {
            return "none";
        }

        Matrix4x4 m = spec.ToMatrix(refWidth, refHeight);
        bool flat = m.M13 == 0 && m.M14 == 0 && m.M23 == 0 && m.M24 == 0 && m.M31 == 0 && m.M32 == 0 && m.M34 == 0 && m.M43 == 0 && m.M33 == 1 && m.M44 == 1;
        var sb = new StringBuilder(flat ? "matrix(" : "matrix3d(");
        if (flat)
        {
            AppendNumbers(sb, [m.M11, m.M12, m.M21, m.M22, m.M41, m.M42]);
        }
        else
        {
            AppendNumbers(sb, [m.M11, m.M12, m.M13, m.M14, m.M21, m.M22, m.M23, m.M24, m.M31, m.M32, m.M33, m.M34, m.M41, m.M42, m.M43, m.M44]);
        }

        return sb.Append(')').ToString();
    }

    private static void AppendNumbers(StringBuilder sb, ReadOnlySpan<float> values)
    {
        for (int i = 0; i < values.Length; i++)
        {
            if (i > 0)
            {
                sb.Append(", ");
            }

            // Rounding noise of a trigonometric function (cos 90 degrees) is not a value anyone wrote.
            double x = Math.Abs(values[i]) < 1e-6 ? 0 : values[i];
            sb.Append(ComputedStyleSerializer.Num(x));
        }
    }

    // Transforms 2 §3: the individual properties keep the written lengths; y and z are left out while they are zero.
    private static string TranslateText(TransformSpec spec)
    {
        if (spec.IsNone)
        {
            return "none";
        }

        TransformFunction f = spec.Functions[0];
        string text = f.X.ToCss();
        if (f.Z != 0)
        {
            return text + " " + f.Y.ToCss() + " " + CssText.Px(f.Z);
        }

        return f.Y is { Kind: LengthKind.Px, Value: 0 } ? text : text + " " + f.Y.ToCss();
    }

    private static string RotateText(TransformSpec spec)
    {
        if (spec.IsNone)
        {
            return "none";
        }

        TransformFunction f = spec.Functions[0];
        double degrees = f.Angle * 180 / Math.PI;
        string angle = ComputedStyleSerializer.Num(degrees) + "deg";

        // CSS Transforms 2 section 5: an axis along x, y or z is written as its letter (z not at all), a negative one turning the angle round.
        if (f.B == 0 && f.C == 0 && f.A != 0)
        {
            return "x " + (f.A < 0 ? ComputedStyleSerializer.Num(-degrees) + "deg" : angle);
        }

        if (f.A == 0 && f.C == 0 && f.B != 0)
        {
            return "y " + (f.B < 0 ? ComputedStyleSerializer.Num(-degrees) + "deg" : angle);
        }

        if (f.A == 0 && f.B == 0 && f.C != 0)
        {
            return f.C < 0 ? ComputedStyleSerializer.Num(-degrees) + "deg" : angle;
        }

        return ComputedStyleSerializer.Num(f.A) + " " + ComputedStyleSerializer.Num(f.B) + " " + ComputedStyleSerializer.Num(f.C) + " " + angle;
    }

    private static string ScaleText(TransformSpec spec)
    {
        if (spec.IsNone)
        {
            return "none";
        }

        TransformFunction f = spec.Functions[0];
        string x = ComputedStyleSerializer.Num(f.A), y = ComputedStyleSerializer.Num(f.B);
        if (f.C != 1)
        {
            return x + " " + y + " " + ComputedStyleSerializer.Num(f.C);
        }

        return f.A == f.B ? x : x + " " + y;
    }

    // Filter Effects 1 §5 / CSS Color 4 §4.5: a drop-shadow() without a color uses currentcolor, which resolves to the element's color.
    private static string FilterText(FilterSpec spec, in ComputedValues v) =>
        CssText.UnscaleText(spec.Text.Contains("currentcolor", StringComparison.Ordinal) ? spec.Text.Replace("currentcolor", v.Color.ToCss(), StringComparison.Ordinal) : spec.Text);

    // CSS Shapes 1 §3 (serializing basic shapes): default parts are left out, rect() and xywh() become inset(), a path()'s data is
    // written with absolute commands and a space after each command and between numbers.
    private static string ClipPathText(ClipPathSpec spec)
    {
        if (spec.Kind != ClipPathKind.Shape)
        {
            return spec.Text;
        }

        return ShapeFunctionText(spec) + BoxSuffix(spec.Box, GeometryBox.BorderBox);
    }

    // The same for shape-outside, whose reference box is the margin box when none is written (CSS Shapes 1 §6.1).
    internal static string ShapeOutsideText(ClipPathSpec spec) =>
        spec.Kind != ClipPathKind.Shape ? spec.Text : ShapeFunctionText(spec) + BoxSuffix(spec.Box, GeometryBox.MarginBox);

    private static string OffsetPathText(OffsetPathSpec spec)
    {
        string box = BoxSuffix(spec.Box, GeometryBox.BorderBox);
        switch (spec.Kind)
        {
            case OffsetPathKind.Ray:
            {
                var sb = new StringBuilder("ray(").Append(CssText.Number(spec.RayDegrees)).Append("deg");
                if (spec.RaySize != RaySizeKind.ClosestSide)
                {
                    sb.Append(' ').Append(StyleComputer.RaySizeWord(spec.RaySize));
                }

                sb.Append(spec.RayContain ? " contain" : string.Empty);
                if (spec.At is { } at)
                {
                    sb.Append(" at ").Append(ShapeText.Position(at));
                }

                return sb.Append(')').Append(box).ToString();
            }

            case OffsetPathKind.Rect or OffsetPathKind.Xywh when spec.Lengths is { Length: 4 }:
                return RectText(spec.Kind == OffsetPathKind.Xywh, spec.Lengths, spec.Radii) + box;
            default:
                return spec.Clip is { } clip ? ShapeFunctionText(clip) + box : spec.Text;
        }
    }

    private static string BoxSuffix(GeometryBox box, GeometryBox initial) => box == initial ? string.Empty : box switch
    {
        GeometryBox.BorderBox => " border-box",
        GeometryBox.PaddingBox => " padding-box",
        GeometryBox.ContentBox => " content-box",
        GeometryBox.MarginBox => " margin-box",
        GeometryBox.FillBox => " fill-box",
        GeometryBox.StrokeBox => " stroke-box",
        GeometryBox.ViewBox => " view-box",
        _ => " half-border-box",
    };

    // rect() and xywh() compute to inset() (CSS Shapes 1 §3.1); auto is the edge of the reference box.
    private static string RectText(bool xywh, Length[] n, Length[] radii)
    {
        string[] sides = xywh
            ? [n[1].ToCss(), ShapeText.FromFarEdge(n[0], n[2]), ShapeText.FromFarEdge(n[1], n[3]), n[0].ToCss()]
            : [n[0].IsAuto ? "0%" : n[0].ToCss(), n[1].IsAuto ? "0%" : ShapeText.FromFarEdge(n[1]), n[2].IsAuto ? "0%" : ShapeText.FromFarEdge(n[2]), n[3].IsAuto ? "0%" : n[3].ToCss()];
        return "inset(" + SidesText(sides) + RoundText(radii) + ")";
    }

    // The shape function without its reference box.
    private static string ShapeFunctionText(ClipPathSpec spec)
    {
        switch (spec.Shape)
        {
            case ShapeKind.Inset:
                return "inset(" + Sides(spec.Lengths) + RoundText(spec.Radii) + ")";
            case ShapeKind.Rect or ShapeKind.Xywh when spec.Lengths.Length == 4:
                return RectText(spec.Shape == ShapeKind.Xywh, spec.Lengths, spec.Radii);
            case ShapeKind.Circle:
            case ShapeKind.Ellipse:
            {
                bool circle = spec.Shape == ShapeKind.Circle;
                string radius = circle
                    ? spec.RadiusKeyX == 1 ? string.Empty : RadiusText(spec, 0)
                    : spec.RadiusKeyX == 1 && spec.RadiusKeyY == 1 ? string.Empty : RadiusText(spec, 0) + " " + RadiusText(spec, 1);

                // A position that was written stays, even when it is the default centre (Chrome writes `at 50% 50%`).
                return ShapeText.Round(circle, radius, spec.Center, spec.CenterGiven);
            }

            case ShapeKind.Polygon:
            {
                var sb = new StringBuilder("polygon(").Append(spec.EvenOdd ? "evenodd" : string.Empty);
                if (spec.PolygonRound > 0)
                {
                    sb.Append(spec.EvenOdd ? " round " : "round ").Append(CssText.Px(spec.PolygonRound));
                }

                sb.Append(spec.EvenOdd || spec.PolygonRound > 0 ? ", " : string.Empty);
                for (int i = 0; i + 1 < spec.Points.Length; i += 2)
                {
                    sb.Append(i > 0 ? ", " : string.Empty).Append(spec.Points[i].ToCss()).Append(' ').Append(spec.Points[i + 1].ToCss());
                }

                return sb.Append(')').ToString();
            }

            case ShapeKind.Path when spec.PathData is not null:
                return "path(" + (spec.EvenOdd ? "evenodd, \"" : "\"") + PathDataParser.Absolute(spec.PathData) + "\")";
            default:
                // shape() is written by its parser, box included.
                string text = CssText.UnscaleText(spec.Text);
                int end = text.LastIndexOf(')');
                return end < 0 ? text : text[..(end + 1)];
        }
    }

    private static string RadiusText(ClipPathSpec spec, int axis)
    {
        byte key = axis == 0 ? spec.RadiusKeyX : spec.RadiusKeyY;
        return key switch
        {
            1 => "closest-side",
            2 => "farthest-side",
            3 => "closest-corner",
            4 => "farthest-corner",
            _ => spec.Lengths[axis].ToCss(),
        };
    }

    private static string SidesText(string[] four)
    {
        string t = four[0], r = four[1], b = four[2], l = four[3];
        if (l != r)
        {
            return t + " " + r + " " + b + " " + l;
        }

        if (b != t)
        {
            return t + " " + r + " " + b;
        }

        return r != t ? t + " " + r : t;
    }

    // Eight lengths, horizontal then vertical radius of each corner: "round h-list [/ v-list]".
    private static string RoundText(Length[] radii)
    {
        if (radii.Length != 8)
        {
            return string.Empty;
        }

        string[] h = [radii[0].ToCss(), radii[2].ToCss(), radii[4].ToCss(), radii[6].ToCss()];
        string[] vv = [radii[1].ToCss(), radii[3].ToCss(), radii[5].ToCss(), radii[7].ToCss()];
        string hs = SidesText(h), vs = SidesText(vv);
        return hs == "0px" && vs == "0px" ? string.Empty : " round " + hs + (hs == vs ? string.Empty : " / " + vs);
    }
}
