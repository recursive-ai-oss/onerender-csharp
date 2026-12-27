using System.Text;

namespace OneRender.Style;

/// <summary>Serialization of the basic shapes of <c>clip-path</c> in the shortest form (CSS Shapes 1 §3.1 and CSS Values 4 serialization of the box shorthand).</summary>
internal static class ShapeText
{
    /// <summary><c>inset(top right bottom left [round radii])</c>; the insets and the corner radii are written as the shortest equivalent lists.</summary>
    /// <param name="insets">Top, right, bottom, left.</param>
    /// <param name="radii">Eight lengths, the horizontal and vertical radius of each corner from the top left, or empty for square corners.</param>
    public static string Inset(Length[] insets, Length[] radii)
    {
        var sb = new StringBuilder("inset(");
        AppendSides(sb, insets[0], insets[1], insets[2], insets[3]);
        if (radii.Length == 8)
        {
            // CSS Backgrounds 3 §5.4: the radii serialize as the horizontal list, then "/" and the vertical list when the two differ.
            Length h0 = radii[0], h1 = radii[2], h2 = radii[4], h3 = radii[6];
            Length v0 = radii[1], v1 = radii[3], v2 = radii[5], v3 = radii[7];
            bool allZero = IsZero(h0) && IsZero(h1) && IsZero(h2) && IsZero(h3) && IsZero(v0) && IsZero(v1) && IsZero(v2) && IsZero(v3);
            if (!allZero)
            {
                sb.Append(" round ");
                AppendSides(sb, h0, h1, h2, h3);
                if (!(h0.Equals(v0) && h1.Equals(v1) && h2.Equals(v2) && h3.Equals(v3)))
                {
                    sb.Append(" / ");
                    AppendSides(sb, v0, v1, v2, v3);
                }
            }
        }

        return sb.Append(')').ToString();
    }

    /// <summary><c>circle()</c> or <c>ellipse()</c>; the position is written only when the author gave one.</summary>
    public static string Round(bool circle, string radii, PositionSpec center, bool centerGiven)
    {
        var sb = new StringBuilder(circle ? "circle(" : "ellipse(").Append(radii);
        if (centerGiven)
        {
            sb.Append(radii.Length > 0 ? " at " : "at ")
                .Append(Position(center));
        }

        return sb.Append(')').ToString();
    }

    /// <summary>The computed text of a position: an offset from the far edge is a subtraction from 100%, and a zero length is 0%.</summary>
    public static string Position(PositionSpec p) => Axis(p.X) + " " + Axis(p.Y);

    private static string Axis(PositionAxis a)
    {
        if (a.FromEnd)
        {
            return FromFarEdge(a.Offset);
        }

        Length l = a.Offset;
        if (l.Kind == LengthKind.Px && l.Value == 0)
        {
            return "0%";
        }

        return l.Kind == LengthKind.Calc && TryParts(l, out double pct, out double px) && px == 0 ? CssText.Number(pct) + "%" : l.ToCss();
    }

    /// <summary><c>100% - a - b</c>, written as a percentage when no length is left over and as a <c>calc()</c> otherwise.</summary>
    public static string FromFarEdge(Length a, Length? b = null)
    {
        double pb = 0, xb = 0;
        if (!TryParts(a, out double pa, out double xa) || (b is { } other && !TryParts(other, out pb, out xb)))
        {
            return "calc(100% - " + a.ToCss() + (b is { } more ? " - " + more.ToCss() : string.Empty) + ")";
        }

        double pct = 100 - pa - pb, px = -xa - xb;
        return px == 0 ? CssText.Number(pct) + "%" : "calc(" + CssText.Number(pct) + "% " + (px < 0 ? "- " + CssText.Px(-px) : "+ " + CssText.Px(px)) + ")";
    }

    // The percentage and px parts of a length that is linear in its basis.
    internal static bool TryParts(Length l, out double pct, out double px)
    {
        pct = px = 0;
        switch (l.Kind)
        {
            case LengthKind.Px:
                px = l.Value;
                return true;
            case LengthKind.Percent:
                pct = l.Value;
                return true;
            case LengthKind.Calc:
                px = l.ResolveOr(0, double.NaN);
                pct = l.ResolveOr(100, double.NaN) - px;
                return double.IsFinite(px) && double.IsFinite(pct) && Math.Abs(l.ResolveOr(200, double.NaN) - px - (2 * pct)) < 1e-6;
            default:
                return false;
        }
    }

    private static bool IsZero(Length l) => (l.Kind is LengthKind.Px or LengthKind.Percent) && l.Value == 0;

    private static void AppendSides(StringBuilder sb, Length t, Length r, Length b, Length l)
    {
        sb.Append(t.ToCss());
        if (t.Equals(r) && t.Equals(b) && t.Equals(l))
        {
            return;
        }

        sb.Append(' ').Append(r.ToCss());
        if (t.Equals(b) && r.Equals(l))
        {
            return;
        }

        sb.Append(' ').Append(b.ToCss());
        if (r.Equals(l))
        {
            return;
        }

        sb.Append(' ').Append(l.ToCss());
    }

    /// <summary>The computed value of a <c>shape()</c> without its reference box, written as the parser writes a declared one.</summary>
    public static string Function(bool evenOdd, PositionSpec from, ShapeCommand[] commands)
    {
        var sb = new StringBuilder("shape(").Append(evenOdd ? "evenodd " : string.Empty).Append("from ").Append(Position(from));
        foreach (ShapeCommand c in commands)
        {
            sb.Append(", ").Append(StyleComputer.ShapeCommandName(c.Op));
            if (c.Op == ShapeOp.Close)
            {
                continue;
            }

            sb.Append(c.By ? " by " : " to ");
            if (c.Op is ShapeOp.HLine or ShapeOp.VLine)
            {
                sb.Append((c.Op == ShapeOp.HLine ? c.X : c.Y).ToCss());
                continue;
            }

            sb.Append(Position(Point(c.X, c.Y, c.Ends, ShapeEnds.X, ShapeEnds.Y)));
            if (c.Op == ShapeOp.Arc)
            {
                sb.Append(" of ").Append(c.RadiusX.ToCss());
                if (c.RadiusPair && !c.RadiusX.Equals(c.RadiusY))
                {
                    sb.Append(' ').Append(c.RadiusY.ToCss());
                }

                sb.Append(c.Clockwise ? " cw" : string.Empty).Append(c.Large ? " large" : string.Empty);
                if (c.RotateDegrees != 0)
                {
                    sb.Append(" rotate ").Append(CssText.Number(c.RotateDegrees)).Append("deg");
                }
            }
            else if (c.Op == ShapeOp.Curve)
            {
                sb.Append(" with");
                Control(sb, Point(c.C1X, c.C1Y, c.Ends, ShapeEnds.C1X, ShapeEnds.C1Y), c.C1From, c.By);
                if (c.HasC2)
                {
                    sb.Append(" /");
                    Control(sb, Point(c.C2X, c.C2Y, c.Ends, ShapeEnds.C2X, ShapeEnds.C2Y), c.C2From, c.By);
                }
            }
            else if (c.Op == ShapeOp.Smooth && c.HasC2)
            {
                sb.Append(" with");
                Control(sb, Point(c.C2X, c.C2Y, c.Ends, ShapeEnds.C2X, ShapeEnds.C2Y), c.C2From, c.By);
            }
        }

        return sb.Append(')').ToString();

        static PositionSpec Point(Length x, Length y, ShapeEnds ends, ShapeEnds endX, ShapeEnds endY) =>
            new(new PositionAxis(x, (ends & endX) != 0), new PositionAxis(y, (ends & endY) != 0));

        static void Control(StringBuilder sb, PositionSpec p, byte origin, bool by)
        {
            sb.Append(' ').Append(Position(p));
            if (origin != (by ? 1 : 0))
            {
                sb.Append(origin == 1 ? " from start" : origin == 2 ? " from end" : " from origin");
            }
        }
    }
}
