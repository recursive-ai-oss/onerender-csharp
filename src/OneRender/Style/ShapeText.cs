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
                .Append(center.X.FromEnd ? "end " : string.Empty).Append(PositionText(center.X.Offset)).Append(' ')
                .Append(center.Y.FromEnd ? "end " : string.Empty).Append(PositionText(center.Y.Offset));
        }

        return sb.Append(')').ToString();
    }

    // The position of a shape writes a zero length as 0%, as the value it is serialized from does.
    private static string PositionText(Length l) => l.Kind == LengthKind.Px && l.Value == 0 ? "0%" : l.ToCss();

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
}
