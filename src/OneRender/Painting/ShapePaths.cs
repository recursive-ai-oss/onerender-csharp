namespace OneRender.Painting;

/// <summary>
/// Path helpers for border-shape and shaped boxes: flattening curves to polylines and offsetting closed polylines (the dilation that gives
/// a stroke's edges, a spread, or an outline distance). Offsets join corners with miters up to a limit and bevel beyond it.
/// </summary>
internal static class ShapePaths
{
    private const int MaxSegmentsPerCurve = 96;

    // Working arrays, kept per thread so offsetting a shape allocates nothing once they have grown.
    [ThreadStatic]
    private static double[]? t_xs;
    [ThreadStatic]
    private static double[]? t_ys;
    [ThreadStatic]
    private static int[]? t_fig;
    [ThreadStatic]
    private static float[]? t_ex0, t_ey0, t_ex1, t_ey1;

    /// <summary>Appends <paramref name="src"/> to <paramref name="dst"/> with every curve replaced by short lines and every figure closed.</summary>
    public static void Flatten(PathBuffer src, PathBuffer dst)
    {
        ReadOnlySpan<byte> verbs = src.Verbs;
        ReadOnlySpan<float> co = src.Coords;
        int c = 0;
        float cx = 0, cy = 0, sx = 0, sy = 0;
        bool open = false;
        for (int i = 0; i < verbs.Length; i++)
        {
            switch ((PathVerb)verbs[i])
            {
                case PathVerb.Move:
                    if (open)
                    {
                        dst.Close();
                    }

                    cx = sx = co[c];
                    cy = sy = co[c + 1];
                    c += 2;
                    dst.MoveTo(cx, cy);
                    open = true;
                    break;
                case PathVerb.Line:
                    cx = co[c];
                    cy = co[c + 1];
                    c += 2;
                    dst.LineTo(cx, cy);
                    break;
                case PathVerb.Quad:
                    {
                        float x1 = co[c], y1 = co[c + 1], x2 = co[c + 2], y2 = co[c + 3];
                        c += 4;
                        int n = Segments(Dist(cx, cy, x1, y1) + Dist(x1, y1, x2, y2));
                        for (int k = 1; k <= n; k++)
                        {
                            double t = (double)k / n, u = 1 - t;
                            dst.LineTo((float)((u * u * cx) + (2 * u * t * x1) + (t * t * x2)), (float)((u * u * cy) + (2 * u * t * y1) + (t * t * y2)));
                        }

                        cx = x2;
                        cy = y2;
                        break;
                    }

                case PathVerb.Cubic:
                    {
                        float x1 = co[c], y1 = co[c + 1], x2 = co[c + 2], y2 = co[c + 3], x3 = co[c + 4], y3 = co[c + 5];
                        c += 6;
                        int n = Segments(Dist(cx, cy, x1, y1) + Dist(x1, y1, x2, y2) + Dist(x2, y2, x3, y3));
                        for (int k = 1; k <= n; k++)
                        {
                            double t = (double)k / n, u = 1 - t;
                            double b0 = u * u * u, b1 = 3 * u * u * t, b2 = 3 * u * t * t, b3 = t * t * t;
                            dst.LineTo((float)((b0 * cx) + (b1 * x1) + (b2 * x2) + (b3 * x3)), (float)((b0 * cy) + (b1 * y1) + (b2 * y2) + (b3 * y3)));
                        }

                        cx = x3;
                        cy = y3;
                        break;
                    }

                default:
                    if (open)
                    {
                        dst.Close();
                        open = false;
                    }

                    cx = sx;
                    cy = sy;
                    break;
            }
        }

        if (open)
        {
            dst.Close();
        }
    }

    private static double Dist(float x0, float y0, float x1, float y1) => Math.Sqrt(((double)(x1 - x0) * (x1 - x0)) + ((double)(y1 - y0) * (y1 - y0)));

    private static int Segments(double controlLength) => Math.Clamp((int)Math.Ceiling(controlLength / 1.5), 6, MaxSegmentsPerCurve);

    /// <summary>
    /// Appends every closed polyline of <paramref name="src"/> moved outward by <paramref name="distance"/> (inward when negative) and by
    /// (<paramref name="dx"/>, <paramref name="dy"/>). A corner whose miter would be longer than <paramref name="miterLimit"/> times the
    /// distance is cut off flat instead.
    /// </summary>
    /// <param name="src">Flattened figures, as <see cref="Flatten"/> makes them.</param>
    /// <param name="distance">How far every edge moves along its outward normal; zero copies the figures.</param>
    /// <param name="miterLimit">The longest miter, as a multiple of the distance.</param>
    /// <param name="dst">Receives the moved figures.</param>
    /// <param name="dx">Added to every x.</param>
    /// <param name="dy">Added to every y.</param>
    public static void Offset(PathBuffer src, double distance, double miterLimit, PathBuffer dst, double dx, double dy)
    {
        ReadOnlySpan<byte> verbs = src.Verbs;
        ReadOnlySpan<float> co = src.Coords;
        double[] xs = t_xs ??= new double[256], ys = t_ys ??= new double[256];
        int n = 0, c = 0;
        for (int i = 0; i <= verbs.Length; i++)
        {
            PathVerb v = i < verbs.Length ? (PathVerb)verbs[i] : PathVerb.Move;
            if (v == PathVerb.Move || v == PathVerb.Close)
            {
                if (n > 0)
                {
                    EmitFigure(xs, ys, n, distance, miterLimit, dst, dx, dy);
                    n = 0;
                }

                if (v == PathVerb.Move && i < verbs.Length)
                {
                    Push(ref xs, ref ys, ref n, co[c], co[c + 1]);
                    c += 2;
                }

                continue;
            }

            if (v == PathVerb.Line)
            {
                Push(ref xs, ref ys, ref n, co[c], co[c + 1]);
                c += 2;
            }
            else if (v == PathVerb.Quad)
            {
                c += 4;
            }
            else
            {
                c += 6;
            }
        }
    }

    /// <summary>
    /// True when some corner of a figure of <paramref name="flat"/> turns by more than <paramref name="degrees"/>. Offsetting both edges of a stroke
    /// breaks down at such corners (the inner edge loops), so those strokes are built from pieces instead.
    /// </summary>
    public static bool HasSharpCorner(PathBuffer flat, double degrees)
    {
        ReadOnlySpan<byte> verbs = flat.Verbs;
        ReadOnlySpan<float> co = flat.Coords;
        double limit = Math.Cos(degrees * Math.PI / 180);
        int c = 0, start = 0, count = 0;
        for (int i = 0; i <= verbs.Length; i++)
        {
            PathVerb v = i < verbs.Length ? (PathVerb)verbs[i] : PathVerb.Move;
            if (v == PathVerb.Move || v == PathVerb.Close)
            {
                if (count >= 3 && FigureSharp(co, start, count, limit))
                {
                    return true;
                }

                count = 0;
                if (v == PathVerb.Move && i < verbs.Length)
                {
                    start = c / 2;
                    c += 2;
                    count = 1;
                }

                continue;
            }

            if (v == PathVerb.Line)
            {
                c += 2;
                count++;
            }
            else
            {
                return false;
            }
        }

        return false;
    }

    private static bool FigureSharp(ReadOnlySpan<float> co, int start, int count, double limit)
    {
        for (int i = 0; i < count; i++)
        {
            int p = start + ((i + count - 1) % count), q = start + ((i + 1) % count), m = start + i;
            double ax = co[(m * 2)] - co[p * 2], ay = co[(m * 2) + 1] - co[(p * 2) + 1];
            double bx = co[q * 2] - co[m * 2], by = co[(q * 2) + 1] - co[(m * 2) + 1];
            double la = Math.Sqrt((ax * ax) + (ay * ay)), lb = Math.Sqrt((bx * bx) + (by * by));
            if (la < 1e-9 || lb < 1e-9)
            {
                continue;
            }

            if (((ax * bx) + (ay * by)) / (la * lb) < limit)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>The most points a shape may have for <see cref="SelfIntersects"/> to examine it; larger shapes are taken as simple.</summary>
    public const int MaxIntersectionPoints = 2048;

    /// <summary>True when two edges of one figure of <paramref name="flat"/> properly cross, or two figures cross each other.</summary>
    public static bool SelfIntersects(PathBuffer flat)
    {
        ReadOnlySpan<float> co = flat.Coords;
        ReadOnlySpan<byte> verbs = flat.Verbs;
        int pts = co.Length / 2;
        if (pts < 4 || pts > MaxIntersectionPoints)
        {
            return false;
        }

        // Edge list: index of the figure and the two end points (closing edges included).
        int[] fig = t_fig ??= new int[MaxIntersectionPoints];
        float[] ex0 = t_ex0 ??= new float[MaxIntersectionPoints], ey0 = t_ey0 ??= new float[MaxIntersectionPoints], ex1 = t_ex1 ??= new float[MaxIntersectionPoints], ey1 = t_ey1 ??= new float[MaxIntersectionPoints];
        int m = 0, c = 0, figure = 0, start = -1;
        float px = 0, py = 0, sx = 0, sy = 0;
        for (int i = 0; i < verbs.Length; i++)
        {
            PathVerb v = (PathVerb)verbs[i];
            if (v == PathVerb.Move)
            {
                if (start >= 0 && (px != sx || py != sy) && m < pts)
                {
                    Edge(px, py, sx, sy);
                }

                if (start >= 0)
                {
                    figure++;
                }

                sx = px = co[c];
                sy = py = co[c + 1];
                c += 2;
                start = 0;
            }
            else if (v == PathVerb.Line)
            {
                float x = co[c], y = co[c + 1];
                c += 2;
                if (m < pts)
                {
                    Edge(px, py, x, y);
                }

                px = x;
                py = y;
            }
            else if (v == PathVerb.Close)
            {
                if ((px != sx || py != sy) && m < pts)
                {
                    Edge(px, py, sx, sy);
                }

                px = sx;
                py = sy;
            }
            else
            {
                return false;
            }
        }

        if (start >= 0 && (px != sx || py != sy) && m < pts)
        {
            Edge(px, py, sx, sy);
        }

        for (int a = 0; a < m; a++)
        {
            for (int b = a + 2; b < m; b++)
            {
                if (fig[a] == fig[b] && a == 0 && b == m - 1)
                {
                    continue;
                }

                if (Cross(ex0[a], ey0[a], ex1[a], ey1[a], ex0[b], ey0[b], ex1[b], ey1[b]))
                {
                    return true;
                }
            }
        }

        return false;

        void Edge(float x0, float y0, float x1, float y1)
        {
            fig[m] = figure;
            ex0[m] = x0;
            ey0[m] = y0;
            ex1[m] = x1;
            ey1[m] = y1;
            m++;
        }

        static bool Cross(float ax, float ay, float bx, float by, float cx, float cy, float dx, float dy)
        {
            double d1 = Orient(cx, cy, dx, dy, ax, ay), d2 = Orient(cx, cy, dx, dy, bx, by);
            double d3 = Orient(ax, ay, bx, by, cx, cy), d4 = Orient(ax, ay, bx, by, dx, dy);
            return ((d1 > 0 && d2 < 0) || (d1 < 0 && d2 > 0)) && ((d3 > 0 && d4 < 0) || (d3 < 0 && d4 > 0));
        }

        static double Orient(double x0, double y0, double x1, double y1, double x, double y) => ((x1 - x0) * (y - y0)) - ((y1 - y0) * (x - x0));
    }

    /// <summary>
    /// Appends the outline of stroking every closed polyline of <paramref name="src"/> with a line <paramref name="width"/> wide: one quadrilateral per
    /// segment and a miter (or bevel past <paramref name="miterLimit"/>) wedge at each vertex, all wound the same way so a non-zero fill is their union
    /// (SVG 2 §13.3: a self-crossing path strokes as one shape, which the offset of its two edges does not give).
    /// </summary>
    public static void Stroke(PathBuffer src, double width, double miterLimit, PathBuffer dst)
    {
        ReadOnlySpan<byte> verbs = src.Verbs;
        ReadOnlySpan<float> co = src.Coords;
        double[] xs = t_xs ??= new double[256], ys = t_ys ??= new double[256];
        int n = 0, c = 0;
        for (int i = 0; i <= verbs.Length; i++)
        {
            PathVerb v = i < verbs.Length ? (PathVerb)verbs[i] : PathVerb.Move;
            if (v == PathVerb.Move || v == PathVerb.Close)
            {
                if (n > 0)
                {
                    StrokeFigure(xs, ys, n, width / 2, miterLimit, dst);
                    n = 0;
                }

                if (v == PathVerb.Move && i < verbs.Length)
                {
                    Push(ref xs, ref ys, ref n, co[c], co[c + 1]);
                    c += 2;
                }

                continue;
            }

            if (v == PathVerb.Line)
            {
                Push(ref xs, ref ys, ref n, co[c], co[c + 1]);
                c += 2;
            }
            else if (v == PathVerb.Quad)
            {
                c += 4;
            }
            else
            {
                c += 6;
            }
        }
    }

    private static void StrokeFigure(double[] xs, double[] ys, int count, double h, double miterLimit, PathBuffer dst)
    {
        int n = 0;
        for (int i = 0; i < count; i++)
        {
            if (n > 0 && xs[i] == xs[n - 1] && ys[i] == ys[n - 1])
            {
                continue;
            }

            xs[n] = xs[i];
            ys[n] = ys[i];
            n++;
        }

        while (n > 1 && xs[n - 1] == xs[0] && ys[n - 1] == ys[0])
        {
            n--;
        }

        if (n < 2 || !(h > 0))
        {
            return;
        }

        double limit2 = miterLimit * miterLimit;
        for (int i = 0; i < n; i++)
        {
            int q = (i + 1) % n, p = (i + n - 1) % n;
            if (n == 2 && i == 1)
            {
                break;
            }

            // The segment i to q.
            Normal(xs[i], ys[i], xs[q], ys[q], 1, out double nx, out double ny);
            Quad(dst, xs[i] + (nx * h), ys[i] + (ny * h), xs[q] + (nx * h), ys[q] + (ny * h), xs[q] - (nx * h), ys[q] - (ny * h), xs[i] - (nx * h), ys[i] - (ny * h));
            if (n == 2)
            {
                break;
            }

            // The join at vertex i between the segment p to i and the segment i to q, on the outside of the turn.
            Normal(xs[p], ys[p], xs[i], ys[i], 1, out double mx, out double my);
            double cross = (mx * ny) - (my * nx);
            if (Math.Abs(cross) < 1e-12 && (mx * nx) + (my * ny) > 0)
            {
                continue;
            }

            double side = cross > 0 ? 1 : -1;
            double ax = xs[i] + (mx * h * side), ay = ys[i] + (my * h * side);
            double bx = xs[i] + (nx * h * side), by = ys[i] + (ny * h * side);
            double k = 1 + ((mx * nx) + (my * ny));
            if (k < 1e-9 || 2 / k > limit2)
            {
                Tri(dst, xs[i], ys[i], ax, ay, bx, by);
            }
            else
            {
                double s = h * side / k;
                Quad(dst, xs[i], ys[i], ax, ay, xs[i] + ((mx + nx) * s), ys[i] + ((my + ny) * s), bx, by);
            }
        }
    }

    private static void Tri(PathBuffer dst, double x0, double y0, double x1, double y1, double x2, double y2) => Quad(dst, x0, y0, x1, y1, x2, y2, x2, y2);

    // A polygon wound positively whichever way its corners were given.
    private static void Quad(PathBuffer dst, double x0, double y0, double x1, double y1, double x2, double y2, double x3, double y3)
    {
        double area = ((x0 * y1) - (x1 * y0)) + ((x1 * y2) - (x2 * y1)) + ((x2 * y3) - (x3 * y2)) + ((x3 * y0) - (x0 * y3));
        if (area >= 0)
        {
            Put(dst, true, x0, y0);
            Put(dst, false, x1, y1);
            Put(dst, false, x2, y2);
            Put(dst, false, x3, y3);
        }
        else
        {
            Put(dst, true, x3, y3);
            Put(dst, false, x2, y2);
            Put(dst, false, x1, y1);
            Put(dst, false, x0, y0);
        }

        dst.Close();
    }

    private static void Push(ref double[] xs, ref double[] ys, ref int n, double x, double y)
    {
        if (n == xs.Length)
        {
            Array.Resize(ref xs, n * 2);
            Array.Resize(ref ys, n * 2);
            t_xs = xs;
            t_ys = ys;
        }

        xs[n] = x;
        ys[n] = y;
        n++;
    }

    private static void EmitFigure(double[] xs, double[] ys, int count, double d, double miterLimit, PathBuffer dst, double dx, double dy)
    {
        // Drop repeated points: they have no direction.
        int n = 0;
        for (int i = 0; i < count; i++)
        {
            if (n > 0 && xs[i] == xs[n - 1] && ys[i] == ys[n - 1])
            {
                continue;
            }

            xs[n] = xs[i];
            ys[n] = ys[i];
            n++;
        }

        while (n > 1 && xs[n - 1] == xs[0] && ys[n - 1] == ys[0])
        {
            n--;
        }

        if (n < 3 || d == 0)
        {
            for (int i = 0; i < n; i++)
            {
                Put(dst, i == 0, xs[i] + dx, ys[i] + dy);
            }

            if (n > 0)
            {
                dst.Close();
            }

            return;
        }

        double area = 0;
        for (int i = 0; i < n; i++)
        {
            int j = (i + 1) % n;
            area += (xs[i] * ys[j]) - (xs[j] * ys[i]);
        }

        double sign = area >= 0 ? 1 : -1;
        double limit2 = miterLimit * miterLimit;
        bool first = true;
        for (int i = 0; i < n; i++)
        {
            int p = (i + n - 1) % n, q = (i + 1) % n;
            Normal(xs[p], ys[p], xs[i], ys[i], sign, out double n0x, out double n0y);
            Normal(xs[i], ys[i], xs[q], ys[q], sign, out double n1x, out double n1y);
            double dot = (n0x * n1x) + (n0y * n1y);
            double k = 1 + dot;
            if (k < 1e-9 || 2 / k > limit2)
            {
                Put(dst, first, xs[i] + (n0x * d) + dx, ys[i] + (n0y * d) + dy);
                first = false;
                Put(dst, false, xs[i] + (n1x * d) + dx, ys[i] + (n1y * d) + dy);
            }
            else
            {
                double s = d / k;
                Put(dst, first, xs[i] + ((n0x + n1x) * s) + dx, ys[i] + ((n0y + n1y) * s) + dy);
                first = false;
            }
        }

        dst.Close();
    }

    private static void Normal(double x0, double y0, double x1, double y1, double sign, out double nx, out double ny)
    {
        double ex = x1 - x0, ey = y1 - y0;
        double l = Math.Sqrt((ex * ex) + (ey * ey));
        if (l == 0)
        {
            nx = ny = 0;
            return;
        }

        nx = sign * ey / l;
        ny = -sign * ex / l;
    }

    private static void Put(PathBuffer p, bool move, double x, double y)
    {
        float fx = double.IsNaN(x) ? 0f : (float)Math.Clamp(x, -5e8, 5e8), fy = double.IsNaN(y) ? 0f : (float)Math.Clamp(y, -5e8, 5e8);
        if (move)
        {
            p.MoveTo(fx, fy);
        }
        else
        {
            p.LineTo(fx, fy);
        }
    }
}
