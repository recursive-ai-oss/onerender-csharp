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
        string angle = ComputedStyleSerializer.Num(f.Angle * 180 / Math.PI) + "deg";
        return f.A == 0 && f.B == 0 && f.C == 1 ? angle : ComputedStyleSerializer.Num(f.A) + " " + ComputedStyleSerializer.Num(f.B) + " " + ComputedStyleSerializer.Num(f.C) + " " + angle;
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
        spec.Text.Contains("currentcolor", StringComparison.Ordinal) ? spec.Text.Replace("currentcolor", v.Color.ToCss(), StringComparison.Ordinal) : spec.Text;

    // CSS Shapes 1 §3 (serializing basic shapes): default parts are left out, rect() and xywh() become inset(), a path()'s data is
    // written with a space after each command and between numbers.
    private static string ClipPathText(ClipPathSpec spec)
    {
        if (spec.Kind != ClipPathKind.Shape)
        {
            return spec.Text;
        }

        string box = spec.Box == GeometryBox.BorderBox ? string.Empty : string.Concat(" ", spec.Text.AsSpan(spec.Text.LastIndexOf(' ') + 1));
        switch (spec.Shape)
        {
            case ShapeKind.Inset:
                return "inset(" + Sides(spec.Lengths) + RoundText(spec.Radii) + ")" + box;
            case ShapeKind.Rect when spec.Lengths.Length == 4:
            {
                Length t = spec.Lengths[0], r = spec.Lengths[1], b = spec.Lengths[2], l = spec.Lengths[3];
                string[] sides =
                [
                    t.IsAuto ? "0px" : t.ToCss(),
                    r.IsAuto ? "0px" : FromFarEdge(r),
                    b.IsAuto ? "0px" : FromFarEdge(b),
                    l.IsAuto ? "0px" : l.ToCss(),
                ];
                return "inset(" + SidesText(sides) + RoundText(spec.Radii) + ")" + box;
            }

            case ShapeKind.Xywh when spec.Lengths.Length == 4:
            {
                Length x = spec.Lengths[0], y = spec.Lengths[1], w = spec.Lengths[2], h = spec.Lengths[3];
                string[] sides = [y.ToCss(), FromFarEdge(x, w), FromFarEdge(y, h), x.ToCss()];
                return "inset(" + SidesText(sides) + RoundText(spec.Radii) + ")" + box;
            }

            case ShapeKind.Circle:
            case ShapeKind.Ellipse:
            {
                bool circle = spec.Shape == ShapeKind.Circle;
                string radius = RadiusText(spec, 0) + (circle ? string.Empty : " " + RadiusText(spec, 1));
                if (!circle && spec.RadiusKeyX == 1 && spec.RadiusKeyY == 1)
                {
                    radius = string.Empty;
                }
                else if (circle && spec.RadiusKeyX == 1)
                {
                    radius = string.Empty;
                }

                // A position that was written stays, even when it is the default centre (Chrome writes `at 50% 50%`).
                bool centered = spec.Center.Equals(PositionSpec.Center) && !spec.Text.Contains(" at ", StringComparison.Ordinal);
                string at = centered ? string.Empty : (radius.Length > 0 ? " " : string.Empty) + "at " + PositionText(spec.Center);
                return (circle ? "circle(" : "ellipse(") + radius + at + ")" + box;
            }

            case ShapeKind.Path when spec.PathData is not null && !spec.EvenOdd:
                return "path(\"" + SpacedPath(spec.PathData) + "\")" + box;
            default:
                return spec.Text;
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

    // "calc(100% - x)" of a length that is a px value, a percentage, or none of those (kept as written).
    private static string FromFarEdge(Length a, Length? b = null)
    {
        if (!TryParts(a, out double pa, out double xa) || (b is { } bb ? !TryParts(bb, out _, out _) : false))
        {
            return "calc(100% - " + a.ToCss() + ")";
        }

        double pct = 100 - pa, px = -xa;
        if (b is { } other)
        {
            TryParts(other, out double pb, out double xb);
            pct -= pb;
            px -= xb;
        }

        return pct == 0 && px == 0 ? "0px" : px == 0 ? CssText.Number(pct) + "%" : pct == 0 ? CssText.Px(px) : "calc(" + CssText.Number(pct) + "% " + (px < 0 ? "- " + CssText.Px(-px) : "+ " + CssText.Px(px)) + ")";
    }

    private static bool TryParts(Length l, out double pct, out double px)
    {
        pct = px = 0;
        if (l.Kind == LengthKind.Px)
        {
            px = l.Value;
            return true;
        }

        if (l.Kind == LengthKind.Percent)
        {
            pct = l.Value;
            return true;
        }

        return false;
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

    private static string SpacedPath(string data)
    {
        var sb = new StringBuilder(data.Length + 16);
        int i = 0;
        while (i < data.Length)
        {
            char c = data[i];
            if (char.IsAsciiLetter(c) && c is not ('e' or 'E'))
            {
                sb.Append(sb.Length > 0 ? " " : string.Empty).Append(c);
                i++;
            }
            else if (char.IsAsciiDigit(c) || c is '-' or '+' or '.')
            {
                int start = i;
                i++;
                while (i < data.Length && (char.IsAsciiDigit(data[i]) || data[i] == '.' || (data[i] is 'e' or 'E' && i + 1 < data.Length && (char.IsAsciiDigit(data[i + 1]) || data[i + 1] is '-' or '+')) || (data[i] is '-' or '+' && data[i - 1] is 'e' or 'E')))
                {
                    i++;
                }

                sb.Append(' ').Append(data, start, i - start);
            }
            else
            {
                i++;
            }
        }

        return sb.ToString();
    }
}
