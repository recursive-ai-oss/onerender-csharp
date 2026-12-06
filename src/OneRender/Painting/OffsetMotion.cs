using System.Numerics;
using OneRender.Style;

namespace OneRender.Painting;

/// <summary>
/// CSS Motion Path 1: the offset transform of an element with an <c>offset-path</c>. A translation that puts the element's anchor point
/// on the offset position (the point of the path <c>offset-distance</c> along it), then a rotation about that point (§2.7).
/// </summary>
internal static class OffsetMotion
{
    private const double K = 0.5522847498307936;

    /// <summary>
    /// Computes the offset transform in the coordinates of the element's containing space, relative to the transform origin
    /// (the caller wraps the whole stack in a translation to and from the origin, Transforms 2 §6).
    /// </summary>
    /// <param name="v">The element's computed values.</param>
    /// <param name="border">The element's border box in the containing space.</param>
    /// <param name="refBox">The element's transform reference box (<c>transform-box</c>), where percentages of the anchor resolve.</param>
    /// <param name="originX">The transform origin, x.</param>
    /// <param name="originY">The transform origin, y.</param>
    /// <param name="ctx">The containing block's boxes.</param>
    /// <param name="scratch">Reusable path storage; allocated for this call when null.</param>
    /// <param name="m">The matrix, row-vector layout.</param>
    /// <returns>False when the element has no offset transform.</returns>
    public static bool TryCompute(in ComputedValues v, in RectF border, in RectF refBox, double originX, double originY, in MotionContext ctx, MotionScratch? scratch, out Matrix4x4 m)
    {
        m = Matrix4x4.Identity;
        OffsetPathSpec spec = v.OffsetPath;
        if (spec.Kind == OffsetPathKind.None || !ctx.IsValid)
        {
            return false;
        }

        scratch ??= new MotionScratch();
        RectF box = ReferenceBox(spec.Box, in ctx);
        double ex = border.X, ey = border.Y;
        if (!Locate(in v, spec, in box, in ctx, ex, ey, border.Width, border.Height, scratch.Path, out double px, out double py, out double dir))
        {
            return false;
        }

        // §2.4: auto is the transform origin; a position resolves against the reference box.
        double ax, ay;
        if (v.OffsetAnchor.IsAuto)
        {
            ax = originX;
            ay = originY;
        }
        else
        {
            ax = refBox.X + v.OffsetAnchor.Position.X.Resolve(refBox.Width);
            ay = refBox.Y + v.OffsetAnchor.Position.Y.Resolve(refBox.Height);
        }

        // §2.5: auto turns the element to the direction of the path (0 is pointing right), plus the written angle.
        double rotation = v.OffsetRotate.Degrees + (v.OffsetRotate.Auto ? dir : 0);
        if (!double.IsFinite(px) || !double.IsFinite(py) || !double.IsFinite(ax) || !double.IsFinite(ay) || !double.IsFinite(rotation))
        {
            return false;
        }

        Matrix4x4 to = Matrix4x4.CreateTranslation((float)-(ax - originX), (float)-(ay - originY), 0);
        if (rotation != 0)
        {
            to *= Matrix4x4.CreateRotationZ((float)(Math.IEEERemainder(rotation, 360) * Math.PI / 180));
        }

        m = to * Matrix4x4.CreateTranslation((float)(px - originX), (float)(py - originY), 0);
        return true;
    }

    // Motion Path 1 §2.1: the reference box of the path. The SVG boxes act as the border box on a CSS box.
    private static RectF ReferenceBox(GeometryBox box, in MotionContext ctx) => box switch
    {
        GeometryBox.PaddingBox => ctx.Padding,
        GeometryBox.ContentBox => ctx.Content,
        _ => ctx.Border,
    };

    private static bool Locate(in ComputedValues v, OffsetPathSpec spec, in RectF box, in MotionContext ctx, double ex, double ey, double ew, double eh, PathBuffer buf, out double px, out double py, out double dir)
    {
        px = py = dir = 0;
        double w = box.Width, h = box.Height;
        if (spec.Kind == OffsetPathKind.Ray)
        {
            return LocateRay(in v, spec, in box, ex, ey, ew, eh, out px, out py, out dir);
        }

        // Everything else is a path in coordinates relative to (originX, originY).
        double originX = box.X, originY = box.Y;
        buf.Clear();
        switch (spec.Kind)
        {
            case OffsetPathKind.Path:
                {
                    // path() is positioned by the element itself: its coordinates start at the element's own top-left corner.
                    PathBuffer? cached = spec.PathGeometry;
                    if (cached is null)
                    {
                        return false;
                    }

                    buf = cached;
                    originX = ex;
                    originY = ey;
                    break;
                }

            case OffsetPathKind.Url:
                // §2.1: a url() that does not name a shape behaves as path("m 0 0"). Referenced shapes are resolved by the painter into Clip data.
                // A shape that resolves is placed in the coord-box like the basic shapes; one that does not keeps the element's own origin.
                originX = ex;
                originY = ey;
                if (spec.UrlId is { } uid && ctx.Shapes is { } shapes && shapes.TryGetValue(uid, out string? data) && PathDataParser.Parse(data, buf, 0, 0, out _))
                {
                    originX = box.X;
                    originY = box.Y;
                }
                else
                {
                    buf.Clear();
                    buf.MoveTo(0, 0);
                }

                break;
            case OffsetPathKind.Box:
                {
                    CornerRadii r = ctx.Radii;
                    if (!ctx.Ks.IsRound && !r.IsZero)
                    {
                        // Motion Path 1 §2.1 with Borders 4 §3.9: a coord-box path follows the corner-shape contour (a bevel's chord, a notch's two legs).
                        CornerKs ks = ctx.Ks;
                        CornerContour.Append(buf, 0, 0, w, h, in r, in ks, 0, 0, 0, 0, 0, 0, true);
                    }
                    else
                    {
                        AddRoundRect(buf, 0, 0, w, h, in r);
                    }

                    break;
                }

            case OffsetPathKind.Inset:
                {
                    ClipPathSpec cp = spec.Clip!;
                    double t = cp.Lengths[0].ResolveOr(h, 0), rt = cp.Lengths[1].ResolveOr(w, 0), b = cp.Lengths[2].ResolveOr(h, 0), l = cp.Lengths[3].ResolveOr(w, 0);
                    AddRoundRect(buf, l, t, Math.Max(l, w - rt), Math.Max(t, h - b), RadiiOf(cp.Radii, w, h));
                    break;
                }

            case OffsetPathKind.Rect:
            case OffsetPathKind.Xywh:
                {
                    Length[] q = spec.Lengths;
                    double x0, y0, x1, y1;
                    if (spec.Kind == OffsetPathKind.Rect)
                    {
                        // CSS Shapes 1 §3.1: rect() edges are distances from the top and left of the reference box; auto is that edge itself.
                        y0 = q[0].IsAuto ? 0 : q[0].ResolveOr(h, 0);
                        x1 = q[1].IsAuto ? w : q[1].ResolveOr(w, 0);
                        y1 = q[2].IsAuto ? h : q[2].ResolveOr(h, 0);
                        x0 = q[3].IsAuto ? 0 : q[3].ResolveOr(w, 0);
                    }
                    else
                    {
                        x0 = q[0].ResolveOr(w, 0);
                        y0 = q[1].ResolveOr(h, 0);
                        x1 = x0 + Math.Max(0, q[2].ResolveOr(w, 0));
                        y1 = y0 + Math.Max(0, q[3].ResolveOr(h, 0));
                    }

                    AddRoundRect(buf, x0, y0, Math.Max(x0, x1), Math.Max(y0, y1), RadiiOf(spec.Radii, w, h));
                    break;
                }

            case OffsetPathKind.Circle:
            case OffsetPathKind.Ellipse:
                {
                    ClipPathSpec cp = spec.Clip!;
                    double cx, cy;
                    if (spec.At is { } at)
                    {
                        cx = at.X.Resolve(w);
                        cy = at.Y.Resolve(h);
                    }
                    else if (v.OffsetPosition.Kind == OffsetPositionKind.Position)
                    {
                        cx = v.OffsetPosition.Position.X.Resolve(w);
                        cy = v.OffsetPosition.Position.Y.Resolve(h);
                    }
                    else if (v.OffsetPosition.Kind == OffsetPositionKind.Auto)
                    {
                        cx = ex - box.X;
                        cy = ey - box.Y;
                    }
                    else
                    {
                        cx = w / 2;
                        cy = h / 2;
                    }

                    double dl = cx, dr = w - cx, dt = cy, db = h - cy;
                    double rx, ry;
                    if (spec.Kind == OffsetPathKind.Circle)
                    {
                        if (cp.RadiusKeyX == 0)
                        {
                            rx = cp.Lengths[0].ResolveOr(Math.Sqrt((w * w) + (h * h)) / Math.Sqrt(2), 0);
                        }
                        else
                        {
                            double near = Math.Min(Math.Min(Math.Abs(dl), Math.Abs(dr)), Math.Min(Math.Abs(dt), Math.Abs(db)));
                            double far = Math.Max(Math.Max(Math.Abs(dl), Math.Abs(dr)), Math.Max(Math.Abs(dt), Math.Abs(db)));
                            rx = cp.RadiusKeyX == 1 ? near : far;
                        }

                        ry = rx;
                    }
                    else
                    {
                        rx = cp.RadiusKeyX == 0 ? cp.Lengths[0].ResolveOr(w, 0) : cp.RadiusKeyX == 1 ? Math.Min(Math.Abs(dl), Math.Abs(dr)) : Math.Max(Math.Abs(dl), Math.Abs(dr));
                        ry = cp.RadiusKeyY == 0 ? cp.Lengths[1].ResolveOr(h, 0) : cp.RadiusKeyY == 1 ? Math.Min(Math.Abs(dt), Math.Abs(db)) : Math.Max(Math.Abs(dt), Math.Abs(db));
                    }

                    AddEllipse(buf, cx, cy, Math.Max(0, rx), Math.Max(0, ry));
                    break;
                }

            case OffsetPathKind.Polygon:
                {
                    ClipPathSpec cp = spec.Clip!;
                    int n = cp.Points.Length / 2;
                    for (int i = 0; i < n; i++)
                    {
                        float x = (float)cp.Points[i * 2].ResolveOr(w, 0), y = (float)cp.Points[(i * 2) + 1].ResolveOr(h, 0);
                        if (i == 0)
                        {
                            buf.MoveTo(x, y);
                        }
                        else
                        {
                            buf.LineTo(x, y);
                        }
                    }

                    buf.Close();
                    break;
                }

            case OffsetPathKind.Shape:
                BuildShape(spec, w, h, buf);
                break;
            default:
                return false;
        }

        double total = Measure(buf, out bool closed);
        double d = v.OffsetDistance.Resolve(total);
        if (!double.IsFinite(d))
        {
            return false;
        }

        // §2.2.1: a closed loop wraps around; any other path is an interval the distance is clamped to.
        if (total <= 0)
        {
            d = 0;
        }
        else if (closed)
        {
            d -= Math.Floor(d / total) * total;
        }
        else
        {
            d = Math.Clamp(d, 0, total);
        }

        Sample(buf, d, out double x2, out double y2, out double dx, out double dy);
        px = originX + x2;
        py = originY + y2;
        dir = Math.Atan2(dy, dx) * 180 / Math.PI;
        return true;
    }

    // Motion Path 1 §2.1.1.
    private static bool LocateRay(in ComputedValues v, OffsetPathSpec spec, in RectF box, double ex, double ey, double ew, double eh, out double px, out double py, out double dir)
    {
        double sx, sy;
        if (spec.At is { } at)
        {
            sx = box.X + at.X.Resolve(box.Width);
            sy = box.Y + at.Y.Resolve(box.Height);
        }
        else if (v.OffsetPosition.Kind == OffsetPositionKind.Position)
        {
            sx = box.X + v.OffsetPosition.Position.X.Resolve(box.Width);
            sy = box.Y + v.OffsetPosition.Position.Y.Resolve(box.Height);
        }
        else if (v.OffsetPosition.Kind == OffsetPositionKind.Auto)
        {
            sx = ex;
            sy = ey;
        }
        else
        {
            sx = box.X + (box.Width / 2);
            sy = box.Y + (box.Height / 2);
        }

        double bearing = spec.RayDegrees * Math.PI / 180;
        double ux = Math.Sin(bearing), uy = -Math.Cos(bearing);
        double dl = Math.Abs(sx - box.X), dr = Math.Abs(box.Right - sx), dt = Math.Abs(sy - box.Y), db = Math.Abs(box.Bottom - sy);
        double length;
        switch (spec.RaySize)
        {
            case RaySizeKind.ClosestSide:
                length = Math.Min(Math.Min(dl, dr), Math.Min(dt, db));
                break;
            case RaySizeKind.FarthestSide:
                length = Math.Max(Math.Max(dl, dr), Math.Max(dt, db));
                break;
            case RaySizeKind.ClosestCorner:
                length = Math.Sqrt((Math.Min(dl, dr) * Math.Min(dl, dr)) + (Math.Min(dt, db) * Math.Min(dt, db)));
                break;
            case RaySizeKind.FarthestCorner:
                length = Math.Sqrt((Math.Max(dl, dr) * Math.Max(dl, dr)) + (Math.Max(dt, db) * Math.Max(dt, db)));
                break;
            default:
                length = SidesLength(sx, sy, ux, uy, in box);
                break;
        }

        double d;
        if (spec.RayContain)
        {
            // The length is reduced by half the larger side of the element's border box, and not below zero; the distance stays inside it.
            length = Math.Max(0, length - (Math.Max(ew, eh) / 2));
            d = Math.Clamp(v.OffsetDistance.Resolve(length), 0, length);
        }
        else
        {
            // A ray without contain is unbounded: the distance is used as it is, percentages of the ray's length.
            d = v.OffsetDistance.Resolve(length);
        }

        px = sx + (d * ux);
        py = sy + (d * uy);
        dir = spec.RayDegrees - 90;
        return double.IsFinite(d);
    }

    // The distance along the ray to where it leaves the box. A start outside the box gives zero; a start on an edge measures to where the ray
    // leaves, so it is zero only when the ray points out (Motion Path 1 §2.1.1 "sides").
    private static double SidesLength(double sx, double sy, double ux, double uy, in RectF box)
    {
        if (sx < box.X || sx > box.Right || sy < box.Y || sy > box.Bottom)
        {
            return 0;
        }

        double t = double.PositiveInfinity;
        if (ux > 1e-12)
        {
            t = Math.Min(t, (box.Right - sx) / ux);
        }
        else if (ux < -1e-12)
        {
            t = Math.Min(t, (box.X - sx) / ux);
        }

        if (uy > 1e-12)
        {
            t = Math.Min(t, (box.Bottom - sy) / uy);
        }
        else if (uy < -1e-12)
        {
            t = Math.Min(t, (box.Y - sy) / uy);
        }

        return double.IsFinite(t) ? t : 0;
    }

    // ------------------------------------------------------------------ shapes as paths (Motion Path 1 §3)

    private static CornerRadii RadiiOf(Length[] q, double w, double h) =>
        q.Length == 8
            ? new CornerRadii(
                (float)q[0].ResolveOr(w, 0), (float)q[1].ResolveOr(h, 0), (float)q[2].ResolveOr(w, 0), (float)q[3].ResolveOr(h, 0),
                (float)q[4].ResolveOr(w, 0), (float)q[5].ResolveOr(h, 0), (float)q[6].ResolveOr(w, 0), (float)q[7].ResolveOr(h, 0))
            : default;

    // The outline of a rectangle as a path, for shapes that are not motion paths (border-shape).
    internal static void AppendRoundRect(PathBuffer p, double x0, double y0, double x1, double y1, in CornerRadii radii) => AddRoundRect(p, x0, y0, x1, y1, in radii);

    // The outline of a rectangle: from the left end of the top straight edge, clockwise, ending with a close (Motion Path 1 §3).
    internal static void AddRoundRect(PathBuffer p, double x0, double y0, double x1, double y1, in CornerRadii radii)
    {
        CornerRadii r = radii.Constrained((float)(x1 - x0), (float)(y1 - y0));
        p.MoveTo((float)(x0 + r.TopLeftX), (float)y0);
        p.LineTo((float)(x1 - r.TopRightX), (float)y0);
        Corner(p, x1 - r.TopRightX, y0 + r.TopRightY, r.TopRightX, r.TopRightY, -90);
        p.LineTo((float)x1, (float)(y1 - r.BottomRightY));
        Corner(p, x1 - r.BottomRightX, y1 - r.BottomRightY, r.BottomRightX, r.BottomRightY, 0);
        p.LineTo((float)(x0 + r.BottomLeftX), (float)y1);
        Corner(p, x0 + r.BottomLeftX, y1 - r.BottomLeftY, r.BottomLeftX, r.BottomLeftY, 90);
        p.LineTo((float)x0, (float)(y0 + r.TopLeftY));
        Corner(p, x0 + r.TopLeftX, y0 + r.TopLeftY, r.TopLeftX, r.TopLeftY, 180);
        p.Close();
    }

    // A quarter ellipse about (cx, cy) clockwise from angle `from` (degrees, 0 is the right-hand point, y down), as two cubic pieces of
    // 45 degrees: each is within 5e-6 of the radius, so lengths and positions on it stay exact to far less than a device pixel.
    private static void Corner(PathBuffer p, double cx, double cy, double rx, double ry, double from)
    {
        if (rx > 0 && ry > 0)
        {
            ArcPiece(p, cx, cy, rx, ry, from, from + 45);
            ArcPiece(p, cx, cy, rx, ry, from + 45, from + 90);
        }
    }

    private static void ArcPiece(PathBuffer p, double cx, double cy, double rx, double ry, double fromDeg, double toDeg)
    {
        double a0 = fromDeg * Math.PI / 180, a1 = toDeg * Math.PI / 180;
        double k = 4.0 / 3.0 * Math.Tan((a1 - a0) / 4);
        double c0 = Math.Cos(a0), s0 = Math.Sin(a0), c1 = Math.Cos(a1), s1 = Math.Sin(a1);
        p.CubicTo(
            (float)(cx + (rx * (c0 - (k * s0)))), (float)(cy + (ry * (s0 + (k * c0)))),
            (float)(cx + (rx * (c1 + (k * s1)))), (float)(cy + (ry * (s1 - (k * c1)))),
            (float)(cx + (rx * c1)), (float)(cy + (ry * s1)));
    }

    // Motion Path 1 §3: the outline of a circle or ellipse starts at its rightmost point and runs clockwise.
    private static void AddEllipse(PathBuffer p, double cx, double cy, double rx, double ry)
    {
        p.MoveTo((float)(cx + rx), (float)cy);
        for (int i = 0; i < 8; i++)
        {
            ArcPiece(p, cx, cy, rx, ry, i * 45, (i + 1) * 45);
        }

        p.Close();
    }

    private static void BuildShape(OffsetPathSpec spec, double w, double h, PathBuffer p) =>
        BuildShape(spec.StartX, spec.StartY, spec.StartEnds, spec.Commands, w, h, p);

    // The offset along one axis of a reference box of `free` px: from the far edge when `fromEnd`.
    private static double Along(Length l, bool fromEnd, double free)
    {
        double o = l.ResolveOr(free, 0);
        return fromEnd ? free - o : o;
    }

    // Where the offsets of a control point start (ShapeCommand.C1From): the reference origin, the segment's start or its end.
    private static void ControlPoint(Length lx, Length ly, bool endX, bool endY, byte from, double cx, double cy, double ex, double ey, double w, double h, out double x, out double y)
    {
        if (from == 0)
        {
            x = Along(lx, endX, w);
            y = Along(ly, endY, h);
            return;
        }

        x = (from == 1 ? cx : ex) + lx.ResolveOr(w, 0);
        y = (from == 1 ? cy : ey) + ly.ResolveOr(h, 0);
    }

    /// <summary>
    /// CSS Shapes 2 §3.2: draws a <c>shape()</c> into <paramref name="p"/>, in the reference box's own space (its top-left corner is the
    /// origin) for a box of <paramref name="w"/> by <paramref name="h"/>. Coordinates count from the box; <c>by</c> is relative to the
    /// current point. The one geometry of the function, for <c>clip-path</c> and <c>offset-path</c>.
    /// </summary>
    internal static void BuildShape(Length startX, Length startY, ShapeEnds startEnds, ShapeCommand[] commands, double w, double h, PathBuffer p)
    {
        double cx = Along(startX, (startEnds & ShapeEnds.X) != 0, w), cy = Along(startY, (startEnds & ShapeEnds.Y) != 0, h);
        double sx = cx, sy = cy;
        double lcx = cx, lcy = cy; // the last control point, for smooth
        bool lastCurve = false;
        bool open = true;
        p.MoveTo((float)cx, (float)cy);
        double diag = Math.Sqrt((w * w) + (h * h)) / Math.Sqrt(2);
        foreach (ShapeCommand c in commands)
        {
            double x = Along(c.X, (c.Ends & ShapeEnds.X) != 0 && !c.By, w), y = Along(c.Y, (c.Ends & ShapeEnds.Y) != 0 && !c.By, h);
            bool curve = false;
            switch (c.Op)
            {
                case ShapeOp.Close:
                    p.Close();
                    cx = sx;
                    cy = sy;
                    open = false;
                    break;
                case ShapeOp.Move:
                    ResolveTo(c, ref x, ref y, cx, cy);
                    p.MoveTo((float)x, (float)y);
                    cx = sx = x;
                    cy = sy = y;
                    open = true;
                    break;
                case ShapeOp.Line:
                case ShapeOp.HLine:
                case ShapeOp.VLine:
                    {
                        if (c.Op == ShapeOp.HLine)
                        {
                            y = c.By ? 0 : cy;
                        }
                        else if (c.Op == ShapeOp.VLine)
                        {
                            x = c.By ? 0 : cx;
                        }

                        ResolveTo(c, ref x, ref y, cx, cy);
                        Reopen(p, ref open, cx, cy);
                        p.LineTo((float)x, (float)y);
                        cx = x;
                        cy = y;
                        break;
                    }

                case ShapeOp.Curve:
                    {
                        ResolveTo(c, ref x, ref y, cx, cy);
                        ControlPoint(c.C1X, c.C1Y, (c.Ends & ShapeEnds.C1X) != 0, (c.Ends & ShapeEnds.C1Y) != 0, c.C1From, cx, cy, x, y, w, h, out double c1x, out double c1y);
                        Reopen(p, ref open, cx, cy);
                        if (c.HasC2)
                        {
                            ControlPoint(c.C2X, c.C2Y, (c.Ends & ShapeEnds.C2X) != 0, (c.Ends & ShapeEnds.C2Y) != 0, c.C2From, cx, cy, x, y, w, h, out double c2x, out double c2y);
                            p.CubicTo((float)c1x, (float)c1y, (float)c2x, (float)c2y, (float)x, (float)y);
                            lcx = c2x;
                            lcy = c2y;
                        }
                        else
                        {
                            p.QuadTo((float)c1x, (float)c1y, (float)x, (float)y);
                            lcx = c1x;
                            lcy = c1y;
                        }

                        cx = x;
                        cy = y;
                        curve = true;
                        break;
                    }

                case ShapeOp.Smooth:
                    {
                        double rx = lastCurve ? (2 * cx) - lcx : cx, ry = lastCurve ? (2 * cy) - lcy : cy;
                        ResolveTo(c, ref x, ref y, cx, cy);
                        Reopen(p, ref open, cx, cy);
                        if (c.HasC2)
                        {
                            ControlPoint(c.C2X, c.C2Y, (c.Ends & ShapeEnds.C2X) != 0, (c.Ends & ShapeEnds.C2Y) != 0, c.C2From, cx, cy, x, y, w, h, out double c2x, out double c2y);
                            p.CubicTo((float)rx, (float)ry, (float)c2x, (float)c2y, (float)x, (float)y);
                            lcx = c2x;
                            lcy = c2y;
                        }
                        else
                        {
                            p.QuadTo((float)rx, (float)ry, (float)x, (float)y);
                            lcx = rx;
                            lcy = ry;
                        }

                        cx = x;
                        cy = y;
                        curve = true;
                        break;
                    }

                default:
                    {
                        ResolveTo(c, ref x, ref y, cx, cy);
                        Reopen(p, ref open, cx, cy);
                        double arx = c.RadiusPair ? c.RadiusX.ResolveOr(w, 0) : c.RadiusX.ResolveOr(diag, 0);
                        double ary = c.RadiusPair ? c.RadiusY.ResolveOr(h, 0) : arx;
                        PathDataParser.Arc(p, cx, cy, arx, ary, c.RotateDegrees, c.Large, c.Clockwise, x, y, 0, 0);
                        cx = x;
                        cy = y;
                        break;
                    }
            }

            lastCurve = curve;
        }
    }

    private static void ResolveTo(ShapeCommand c, ref double x, ref double y, double cx, double cy)
    {
        if (c.By)
        {
            x += cx;
            y += cy;
        }
    }

    // After a close, drawing continues from the start of the figure it closed: a new figure begins there.
    private static void Reopen(PathBuffer p, ref bool open, double cx, double cy)
    {
        if (!open)
        {
            p.MoveTo((float)cx, (float)cy);
            open = true;
        }
    }

    // ------------------------------------------------------------------ measuring a path

    private ref struct Walker
    {
        public double Target;
        public bool Sampling;
        public bool Found;
        public double Acc;
        public double X, Y, Dx, Dy;
        public double LastX, LastY, LastDx, LastDy;
        public bool HaveLast;

        // The curve the pieces being fed belong to: 0 for a line, 2 for a quadratic, 3 for a cubic, with its control points.
        public int Curve;
        public double Ax, Ay, Bx, By, Cx, Cy, Ex, Ey;

        // One straight piece of the flattened path, from parameter t0 to t1 of the current curve; true once the target lies on it.
        // The point and the direction of the curve are then taken at the parameter, not from the chord.
        public bool Piece(double x0, double y0, double x1, double y1, double t0, double t1)
        {
            double dx = x1 - x0, dy = y1 - y0;
            double len = Math.Sqrt((dx * dx) + (dy * dy));
            if (!(len > 0))
            {
                return false;
            }

            if (Sampling && Acc + len > Target)
            {
                double f = (Target - Acc) / len;
                X = x0 + (dx * f);
                Y = y0 + (dy * f);
                Dx = dx;
                Dy = dy;
                if (Curve != 0)
                {
                    Eval(t0 + ((t1 - t0) * f), out double px, out double py, out double tx, out double ty);
                    if (tx != 0 || ty != 0)
                    {
                        X = px;
                        Y = py;
                        Dx = tx;
                        Dy = ty;
                    }
                }

                Found = true;
                return true;
            }

            Acc += len;
            if (Sampling)
            {
                LastX = x1;
                LastY = y1;
                LastDx = dx;
                LastDy = dy;
                if (Curve != 0)
                {
                    Eval(t1, out _, out _, out double tx, out double ty);
                    if (tx != 0 || ty != 0)
                    {
                        LastDx = tx;
                        LastDy = ty;
                    }
                }

                HaveLast = true;
            }

            return false;
        }

        private readonly void Eval(double t, out double px, out double py, out double tx, out double ty)
        {
            double u = 1 - t;
            if (Curve == 2)
            {
                px = (u * u * Ax) + (2 * u * t * Bx) + (t * t * Cx);
                py = (u * u * Ay) + (2 * u * t * By) + (t * t * Cy);
                tx = 2 * ((u * (Bx - Ax)) + (t * (Cx - Bx)));
                ty = 2 * ((u * (By - Ay)) + (t * (Cy - By)));
            }
            else
            {
                px = (u * u * u * Ax) + (3 * u * u * t * Bx) + (3 * u * t * t * Cx) + (t * t * t * Ex);
                py = (u * u * u * Ay) + (3 * u * u * t * By) + (3 * u * t * t * Cy) + (t * t * t * Ey);
                tx = 3 * ((u * u * (Bx - Ax)) + (2 * u * t * (Cx - Bx)) + (t * t * (Ex - Cx)));
                ty = 3 * ((u * u * (By - Ay)) + (2 * u * t * (Cy - By)) + (t * t * (Ey - Cy)));
            }
        }
    }

    /// <summary>The total length of the path with all its subpaths, and whether it ends with a close (Motion Path 1 §2.2.1).</summary>
    internal static double Measure(PathBuffer p, out bool closed)
    {
        var w = new Walker();
        Run(p, ref w);
        ReadOnlySpan<byte> verbs = p.Verbs;
        closed = verbs.Length > 0 && (PathVerb)verbs[^1] == PathVerb.Close;
        return w.Acc;
    }

    // The point and direction at a distance along the path; the end of the path when the distance is past it.
    private static void Sample(PathBuffer p, double distance, out double x, out double y, out double dx, out double dy)
    {
        var w = new Walker { Sampling = true, Target = distance };
        Run(p, ref w);
        if (w.Found)
        {
            x = w.X;
            y = w.Y;
            dx = w.Dx;
            dy = w.Dy;
            return;
        }

        if (w.HaveLast)
        {
            x = w.LastX;
            y = w.LastY;
            dx = w.LastDx;
            dy = w.LastDy;
            return;
        }

        // A path with no length: its first point, pointing right.
        ReadOnlySpan<float> co = p.Coords;
        x = co.Length >= 2 ? co[0] : 0;
        y = co.Length >= 2 ? co[1] : 0;
        dx = 1;
        dy = 0;
    }

    private static void Run(PathBuffer p, ref Walker w)
    {
        ReadOnlySpan<byte> verbs = p.Verbs;
        ReadOnlySpan<float> co = p.Coords;
        double cx = 0, cy = 0, sx = 0, sy = 0;
        int c = 0;
        for (int i = 0; i < verbs.Length; i++)
        {
            switch ((PathVerb)verbs[i])
            {
                case PathVerb.Move:
                    cx = sx = co[c];
                    cy = sy = co[c + 1];
                    c += 2;
                    break;
                case PathVerb.Line:
                    w.Curve = 0;
                    if (w.Piece(cx, cy, co[c], co[c + 1], 0, 1))
                    {
                        return;
                    }

                    cx = co[c];
                    cy = co[c + 1];
                    c += 2;
                    break;
                case PathVerb.Quad:
                    {
                        double x1 = co[c], y1 = co[c + 1], x2 = co[c + 2], y2 = co[c + 3];
                        int n = Steps(cx, cy, x1, y1, x2, y2, x2, y2);
                        w.Curve = 2;
                        w.Ax = cx;
                        w.Ay = cy;
                        w.Bx = x1;
                        w.By = y1;
                        w.Cx = x2;
                        w.Cy = y2;
                        double px = cx, py = cy;
                        for (int s = 1; s <= n; s++)
                        {
                            double t = (double)s / n, u = 1 - t;
                            double qx = (u * u * cx) + (2 * u * t * x1) + (t * t * x2), qy = (u * u * cy) + (2 * u * t * y1) + (t * t * y2);
                            if (w.Piece(px, py, qx, qy, (double)(s - 1) / n, t))
                            {
                                return;
                            }

                            px = qx;
                            py = qy;
                        }

                        cx = x2;
                        cy = y2;
                        c += 4;
                        break;
                    }

                case PathVerb.Cubic:
                    {
                        double x1 = co[c], y1 = co[c + 1], x2 = co[c + 2], y2 = co[c + 3], x3 = co[c + 4], y3 = co[c + 5];
                        int n = Steps(cx, cy, x1, y1, x2, y2, x3, y3);
                        w.Curve = 3;
                        w.Ax = cx;
                        w.Ay = cy;
                        w.Bx = x1;
                        w.By = y1;
                        w.Cx = x2;
                        w.Cy = y2;
                        w.Ex = x3;
                        w.Ey = y3;
                        double px = cx, py = cy;
                        for (int s = 1; s <= n; s++)
                        {
                            double t = (double)s / n, u = 1 - t;
                            double a = u * u * u, b = 3 * u * u * t, d = 3 * u * t * t, e = t * t * t;
                            double qx = (a * cx) + (b * x1) + (d * x2) + (e * x3), qy = (a * cy) + (b * y1) + (d * y2) + (e * y3);
                            if (w.Piece(px, py, qx, qy, (double)(s - 1) / n, t))
                            {
                                return;
                            }

                            px = qx;
                            py = qy;
                        }

                        cx = x3;
                        cy = y3;
                        c += 6;
                        break;
                    }

                default:
                    w.Curve = 0;
                    if (w.Piece(cx, cy, sx, sy, 0, 1))
                    {
                        return;
                    }

                    cx = sx;
                    cy = sy;
                    break;
            }
        }
    }

    // How many straight pieces approximate a curve: about one per two pixels of control polygon, within bounds.
    private static int Steps(double x0, double y0, double x1, double y1, double x2, double y2, double x3, double y3)
    {
        double poly = Math.Sqrt(((x1 - x0) * (x1 - x0)) + ((y1 - y0) * (y1 - y0))) + Math.Sqrt(((x2 - x1) * (x2 - x1)) + ((y2 - y1) * (y2 - y1)))
            + Math.Sqrt(((x3 - x2) * (x3 - x2)) + ((y3 - y2) * (y3 - y2)));
        return (int)Math.Clamp(Math.Ceiling(poly / 2), 16, 128);
    }
}
