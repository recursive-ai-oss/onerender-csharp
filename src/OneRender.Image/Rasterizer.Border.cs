using System.Numerics;
using OneRender.Painting;
using Brush = OneImage.Drawing.Brush;
using IntersectionRule = OneImage.Drawing.IntersectionRule;
using OBlend = OneImage.BlendMode;
using Path = OneImage.Drawing.Path;
using PathBoolean = OneImage.Drawing.PathBoolean;
using PathBuilder = OneImage.Drawing.PathBuilder;
using Pen = OneImage.Drawing.Pen;
using StrokeCap = OneImage.Drawing.StrokeCap;
using StrokeJoin = OneImage.Drawing.StrokeJoin;

namespace OneRender.Image;

internal sealed partial class Rasterizer
{
    // CSS Backgrounds 3 §4: a border is the ring between the outer (border) edge and the inner (padding) edge. Each side owns
    // the part of the ring on its side of the diagonals that join the outer corners to the inner corners (§5.3). Styles are
    // drawn per side into that part.
    private void DrawBorder(in DisplayItem it)
    {
        RectF rect = it.Rect;
        CornerRadii radii = it.Radii;
        BorderSide top = it.BorderTop, right = it.BorderRight, bottom = it.BorderBottom, left = it.BorderLeft;
        if (_clip.IsEmpty)
        {
            return;
        }

        float wT = top.Width, wR = right.Width, wB = bottom.Width, wL = left.Width;
        if (radii.IsZero)
        {
            rect = NearView(rect, MathF.Max(MathF.Max(wT, wR), MathF.Max(wB, wL)));
        }

        // Fast path: the sides that show are all solid and of one color: they are one ring, which also avoids the anti-aliased seams
        // along the diagonals between them (a side that shows nothing owns no part of the ring).
        bool uniform = true, any = false;
        PaintColor first = default;
        for (int side = 0; side < 4 && uniform; side++)
        {
            BorderSide s = side switch { 0 => top, 1 => right, 2 => bottom, _ => left };
            if (s.Width <= 0f || s.Style is BorderStyle.None or BorderStyle.Hidden)
            {
                continue;
            }

            if (s.Style != BorderStyle.Solid || (any && s.Color != first))
            {
                uniform = false;
                break;
            }

            first = s.Color;
            any = true;
        }

        if (uniform && any)
        {
            if (!first.IsTransparent)
            {
                float aT = top.Style is BorderStyle.None or BorderStyle.Hidden ? 0f : wT, aR = right.Style is BorderStyle.None or BorderStyle.Hidden ? 0f : wR;
                float aB = bottom.Style is BorderStyle.None or BorderStyle.Hidden ? 0f : wB, aL = left.Style is BorderStyle.None or BorderStyle.Hidden ? 0f : wL;
                // A side that shows nothing still has the outer and inner edges of the ring on top of each other. On a rounded box, or
                // under a rotation or skew (where the two edges no longer round alike), that leaves an anti-aliased hairline: only the
                // parts of the sides that show are drawn then.
                Path? shown = null;
                bool turned = _ctm.M12 != 0f || _ctm.M21 != 0f;
                if ((!radii.IsZero || turned) && !(aT > 0f && aR > 0f && aB > 0f && aL > 0f))
                {
                    for (int side = 0; side < 4; side++)
                    {
                        if ((side switch { 0 => aT, 1 => aR, 2 => aB, _ => aL }) > 0f)
                        {
                            Path part = Wedge(rect, radii, side, wT, wR, wB, wL);
                            shown = shown is null ? part : Path.Combine(shown, part);
                        }
                    }
                }

                if (radii.IsZero && shown is not null)
                {
                    // With square corners the sides' parts are the border, and their shared diagonals cancel within one fill.
                    DrawPath(Brush.Solid(ToRgba(first)), shown, IntersectionRule.NonZero);
                }
                else
                {
                    FillRing(Brush.Solid(ToRgba(first)), rect, radii, 0, 0, 0, 0, aT, aR, aB, aL, shown);
                }
            }

            return;
        }

        // Four identical dashed or dotted sides are one line round the box, drawn once: cutting it at the diagonals leaves seams.
        if (top == right && top == bottom && top == left && top.Style is BorderStyle.Dashed or BorderStyle.Dotted && wT > 0f)
        {
            if (!top.Color.IsTransparent)
            {
                PaintSide(rect, radii, 0, top, wT, wR, wB, wL, Path.Rectangle(rect.X, rect.Y, rect.Width, rect.Height));
            }

            return;
        }

        if (radii.IsZero && wL + wR <= rect.Width && wT + wB <= rect.Height)
        {
            // Two solid sides of one color meeting at a square corner are one shape: the corner square is filled whole so the
            // diagonal between their wedges leaves no anti-aliased seam.
            JoinCorner(top, left, rect.X, rect.Y, wL, wT);
            JoinCorner(top, right, rect.Right - wR, rect.Y, wR, wT);
            JoinCorner(bottom, right, rect.Right - wR, rect.Bottom - wB, wR, wB);
            JoinCorner(bottom, left, rect.X, rect.Bottom - wB, wL, wB);
        }

        // Where every side is an opaque solid line on a square box, the left and right sides are laid down as whole strips first and the top
        // and bottom wedges go over them: the anti-aliased diagonal at a corner then blends the two border colors with each other, as
        // Chrome's does, and not each with the page behind (which lets the page show through along the join).
        bool strips = radii.IsZero && SolidOpaque(top) && SolidOpaque(right) && SolidOpaque(bottom) && SolidOpaque(left);
        ReadOnlySpan<int> order = strips ? [3, 1, 0, 2] : [0, 1, 2, 3];
        foreach (int side in order)
        {
            BorderSide s = side switch { 0 => top, 1 => right, 2 => bottom, _ => left };
            if (s.Width <= 0f || s.Style is BorderStyle.None or BorderStyle.Hidden || s.Color.IsTransparent)
            {
                continue;
            }

            Path wedge = strips && side is 1 or 3
                ? Path.Rectangle(side == 3 ? rect.X : rect.Right - wR, rect.Y, side == 3 ? wL : wR, rect.Height)
                : Wedge(rect, radii, side, wT, wR, wB, wL);
            PaintSide(rect, radii, side, s, wT, wR, wB, wL, wedge);
        }
    }

    // A square-cornered box that reaches very far past what is being drawn is cut just outside it: the pixels are the same (only the phase
    // of its dashes moves), and dashing and path booleans never see the far edges.
    private RectF NearView(in RectF rect, float width)
    {
        const float Far = 65536f;
        if (!Matrix3x2.Invert(_ctm, out Matrix3x2 inverse))
        {
            return rect;
        }

        RectF view = new RectF(0, 0, _width, _height).Transform(inverse);
        if (!(rect.X < view.X - Far || rect.Y < view.Y - Far || rect.Right > view.Right + Far || rect.Bottom > view.Bottom + Far))
        {
            return rect;
        }

        float margin = (2 * width) + 16;
        float x0 = MathF.Max(rect.X, view.X - margin), y0 = MathF.Max(rect.Y, view.Y - margin);
        float x1 = MathF.Min(rect.Right, view.Right + margin), y1 = MathF.Min(rect.Bottom, view.Bottom + margin);
        return x1 > x0 && y1 > y0 ? new RectF(x0, y0, x1 - x0, y1 - y0) : rect;
    }

    // A side that draws nothing counts as fine; one that draws must be opaque and one flat color or two flat shades of it (solid, inset, outset,
    // groove, ridge), so the strips and wedges below meet at a corner without the page showing through.
    private static bool SolidOpaque(in BorderSide s) =>
        s.Width <= 0f || s.Style is BorderStyle.None or BorderStyle.Hidden || (s.Style is BorderStyle.Solid or BorderStyle.Inset or BorderStyle.Outset or BorderStyle.Groove or BorderStyle.Ridge && s.Color.A >= 1f);

    private void JoinCorner(in BorderSide a, in BorderSide b, float x, float y, float w, float h)
    {
        if (a.Style != BorderStyle.Solid || b.Style != BorderStyle.Solid || a.Width <= 0f || b.Width <= 0f || a.Color != b.Color || a.Color.IsTransparent)
        {
            return;
        }

        DrawPath(Brush.Solid(ToRgba(a.Color)), Path.Rectangle(x, y, w, h), IntersectionRule.NonZero);
    }

    private void PaintSide(in RectF rect, in CornerRadii radii, int side, in BorderSide s, float wT, float wR, float wB, float wL, Path wedge)
    {
        float w = s.Width;
        BorderStyle style = s.Style;
        if (style == BorderStyle.DoubleLine && w * _dpr < 2.999f)
        {
            // Too thin to show a gap (CSS Backgrounds 3 §4.2 asks for thirds; below 3 device pixels they cannot be told apart).
            style = BorderStyle.Solid;
        }

        switch (style)
        {
            case BorderStyle.Solid:
                {
                    Brush brush = Brush.Solid(ToRgba(s.Color));
                    FillRing(brush, rect, radii, 0, 0, 0, 0, wT, wR, wB, wL, wedge);
                    break;
                }

            case BorderStyle.DoubleLine:
                {
                    Brush brush = Brush.Solid(ToRgba(s.Color));
                    // The two lines are whole device pixels (a third of the width, rounded as Chrome does: 3 device pixels draw 1+1+1, 4 draw 1+2+1),
                    // so neither is blurred across pixels at a fractional ratio.
                    float oT = Stripe(wT), oR = Stripe(wR), oB = Stripe(wB), oL = Stripe(wL);
                    FillRing(brush, rect, radii, 0, 0, 0, 0, oT, oR, oB, oL, wedge);
                    FillRing(brush, rect, radii, wT - oT, wR - oR, wB - oB, wL - oL, wT, wR, wB, wL, wedge);
                    break;
                }

            case BorderStyle.Groove:
            case BorderStyle.Ridge:
                {
                    // Two half-width rings, one dark and one light; which is outer depends on the side and on groove/ridge.
                    bool topLeft = side is 0 or 3;
                    bool outerDark = (style == BorderStyle.Groove) == topLeft;
                    BorderShades.Of(s.Color, out PaintColor light, out PaintColor dark);
                    Brush outer = Brush.Solid(ToRgba(outerDark ? dark : light));
                    Brush inner = Brush.Solid(ToRgba(outerDark ? light : dark));
                    FillRing(outer, rect, radii, 0, 0, 0, 0, wT / 2, wR / 2, wB / 2, wL / 2, wedge);
                    FillRing(inner, rect, radii, wT / 2, wR / 2, wB / 2, wL / 2, wT, wR, wB, wL, wedge);
                    break;
                }

            case BorderStyle.Inset:
            case BorderStyle.Outset:
                {
                    bool topLeft = side is 0 or 3;
                    bool isDark = (style == BorderStyle.Inset) == topLeft;
                    BorderShades.Of(s.Color, out PaintColor light, out PaintColor dark);
                    Brush brush = Brush.Solid(ToRgba(isDark ? dark : light));
                    FillRing(brush, rect, radii, 0, 0, 0, 0, wT, wR, wB, wL, wedge);
                    break;
                }

            case BorderStyle.Dashed:
            case BorderStyle.Dotted:
                StrokeSide(rect, radii, s, side, wT, wR, wB, wL, wedge);
                break;
            default:
                break;
        }
    }

    // The outer line of a double border of width w (CSS px): a third of its device pixels, at least one, in whole device pixels.
    private float Stripe(float w)
    {
        if (!(w > 0f))
        {
            return 0f;
        }

        float device = w * _dpr;
        return Math.Max(1f, MathF.Floor(((device + 0.001f) + 1f) / 3f)) / _dpr;
    }

    // The most dashes or dots along the outline of one box.
    private const int MaxDashes = 100_000;

    private void StrokeSide(in RectF rect, in CornerRadii radii, in BorderSide s, int side, float wT, float wR, float wB, float wL, Path wedge)
    {
        // Dashes follow the middle line of the ring and are cut to this side's part of it. Dashed: dash 2w, gap w. Dotted:
        // round dots of diameter w with a gap of w. Patterns start at the top-left corner and are not fitted to the sides.
        float w = s.Width;
        if (2.0 * ((double)rect.Width + rect.Height) > MaxDashes * (s.Style == BorderStyle.Dashed ? 3.0 : 2.0) * w)
        {
            _diagnostics?.Add(DiagnosticKind.LimitExceeded, "a border has too many dashes or dots to draw and is drawn solid");
            FillRing(Brush.Solid(ToRgba(s.Color)), rect, radii, 0, 0, 0, 0, wT, wR, wB, wL, wedge);
            return;
        }

        Path mid;
        if (radii == default && (wT > 0f ? 1 : 0) + (wR > 0f ? 1 : 0) + (wB > 0f ? 1 : 0) + (wL > 0f ? 1 : 0) == 1)
        {
            // A lone straight side is a line of its own, drawn from its start (top to bottom, left to right), so the same decoration
            // looks the same whichever side of a box carries it (gap decorations are such lines).
            PathBuilder lb = new();
            switch (side)
            {
                case 0:
                    lb.MoveTo(rect.X, rect.Y + (wT / 2));
                    lb.LineTo(rect.Right, rect.Y + (wT / 2));
                    break;
                case 1:
                    lb.MoveTo(rect.Right - (wR / 2), rect.Y);
                    lb.LineTo(rect.Right - (wR / 2), rect.Bottom);
                    break;
                case 2:
                    lb.MoveTo(rect.X, rect.Bottom - (wB / 2));
                    lb.LineTo(rect.Right, rect.Bottom - (wB / 2));
                    break;
                default:
                    lb.MoveTo(rect.X + (wL / 2), rect.Y);
                    lb.LineTo(rect.X + (wL / 2), rect.Bottom);
                    break;
            }

            mid = lb.Build();
        }
        else
        {
            mid = Shapes.Inset(rect, radii, wT / 2, wR / 2, wB / 2, wL / 2, out bool empty);
            if (empty)
            {
                return;
            }
        }

        Path ring = RingPath(rect, radii, 0, 0, 0, 0, wT, wR, wB, wL, out IntersectionRule ringRule);
        Path part = PathBoolean.Intersect(ring.Transform(_ctm), wedge.Transform(_ctm), ringRule, IntersectionRule.NonZero);
        Path clip = _clip.Path is null ? part : PathBoolean.Intersect(_clip.Path, part);
        if (clip.IsEmpty)
        {
            return;
        }

        Pen pen = s.Style == BorderStyle.Dashed
            ? new Pen(Brush.Solid(ToRgba(s.Color)), w, StrokeJoin.Miter, StrokeCap.Butt, 4f, new[] { 2f * w, w })
            : new Pen(Brush.Solid(ToRgba(s.Color)), w, StrokeJoin.Round, StrokeCap.Round, 4f, new[] { 0.01f, (2f * w) - 0.01f });
        _target.Draw(pen, mid, true, 1f, OBlend.Normal, OneImage.AlphaComposition.SrcOver, false, _ctm, clip, IntersectionRule.NonZero);
    }

    // The ring between the rounded rectangle inset by (a*) and the one inset by (b*). Returns the path and the rule to fill it with.
    private static Path RingPath(in RectF rect, in CornerRadii radii, float aT, float aR, float aB, float aL, float bT, float bR, float bB, float bL, out IntersectionRule rule)
    {
        Path outer = Shapes.Inset(rect, radii, aT, aR, aB, aL, out bool outerEmpty);
        Path inner = Shapes.Inset(rect, radii, bT, bR, bB, bL, out bool innerEmpty);
        rule = IntersectionRule.NonZero;
        if (outerEmpty)
        {
            return Path.Empty;
        }

        if (innerEmpty)
        {
            return outer;
        }

        rule = IntersectionRule.EvenOdd;
        return Path.Combine(outer, inner);
    }

    private void FillRing(Brush brush, in RectF rect, in CornerRadii radii, float aT, float aR, float aB, float aL, float bT, float bR, float bB, float bL, Path? wedge = null)
    {
        Path ring = RingPath(rect, radii, aT, aR, aB, aL, bT, bR, bB, bL, out IntersectionRule rule);
        if (ring.IsEmpty)
        {
            return;
        }

        if (wedge is null)
        {
            DrawPath(brush, ring, rule);
            return;
        }

        Path clip = wedge.Transform(_ctm);
        if (_clip.Path is not null)
        {
            clip = PathBoolean.Intersect(_clip.Path, clip);
        }

        if (clip.IsEmpty)
        {
            return;
        }

        _target.Fill(brush, ring, true, rule, 1f, OBlend.Normal, OneImage.AlphaComposition.SrcOver, false, _ctm, clip, IntersectionRule.NonZero);
    }

    // How far along the diagonal from an outer corner to the inner one a side's part reaches, in units of that step: past the inner
    // corner when the corner is rounded, or the curve, which runs inside it, would belong to no side and not be drawn.
    private static float Reach(float rx, float ry, float wx, float wy)
    {
        float k = Math.Min(wx > 0f ? rx / wx : float.PositiveInfinity, wy > 0f ? ry / wy : float.PositiveInfinity);
        return float.IsFinite(k) && k > 1f ? k : 1f;
    }

    // The quadrilateral from an outer corner pair to the matching inner corner pair (CSS Backgrounds 3 §5.3), the diagonals carried on
    // across a corner's curve. Where the widths of opposite sides exceed the box, the inner corners are squeezed together in proportion
    // to the widths.
    private static Path Wedge(in RectF r, in CornerRadii radii, int side, float wT, float wR, float wB, float wL)
    {
        float x0 = r.X, y0 = r.Y, x1 = r.Right, y1 = r.Bottom;
        float kTl = Reach(radii.TopLeftX, radii.TopLeftY, wL, wT), kTr = Reach(radii.TopRightX, radii.TopRightY, wR, wT);
        float kBr = Reach(radii.BottomRightX, radii.BottomRightY, wR, wB), kBl = Reach(radii.BottomLeftX, radii.BottomLeftY, wL, wB);
        Vector2 tl = new(x0 + (kTl * wL), y0 + (kTl * wT)), tr = new(x1 - (kTr * wR), y0 + (kTr * wT));
        Vector2 br = new(x1 - (kBr * wR), y1 - (kBr * wB)), bl = new(x0 + (kBl * wL), y1 - (kBl * wB));
        if (x0 + wL > x1 - wR)
        {
            float f = (wL + wR) > 0f ? wL / (wL + wR) : 0.5f;
            tl.X = tr.X = br.X = bl.X = x0 + (r.Width * f);
        }

        if (y0 + wT > y1 - wB)
        {
            float f = (wT + wB) > 0f ? wT / (wT + wB) : 0.5f;
            tl.Y = tr.Y = br.Y = bl.Y = y0 + (r.Height * f);
        }

        Vector2[] p = new Vector2[4];
        switch (side)
        {
            case 0:
                p[0] = new Vector2(x0, y0);
                p[1] = new Vector2(x1, y0);
                p[2] = tr;
                p[3] = tl;
                break;
            case 1:
                p[0] = new Vector2(x1, y0);
                p[1] = new Vector2(x1, y1);
                p[2] = br;
                p[3] = tr;
                break;
            case 2:
                p[0] = new Vector2(x1, y1);
                p[1] = new Vector2(x0, y1);
                p[2] = bl;
                p[3] = br;
                break;
            default:
                p[0] = new Vector2(x0, y1);
                p[1] = new Vector2(x0, y0);
                p[2] = tl;
                p[3] = bl;
                break;
        }

        return Path.Polygon(p);
    }
}
