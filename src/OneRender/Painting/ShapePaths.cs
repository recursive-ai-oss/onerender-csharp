namespace OneRender.Painting;

/// <summary>
/// Path helpers for border-shape and shaped boxes: flattening curves to polylines and offsetting closed polylines (the dilation that gives
/// a stroke's edges, a spread, or an outline distance). Offsets join corners with miters up to a limit and bevel beyond it.
/// </summary>
internal static class ShapePaths
{
    private const int MaxSegmentsPerCurve = 96;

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
        double[] xs = new double[16], ys = new double[16];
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

    private static void Push(ref double[] xs, ref double[] ys, ref int n, double x, double y)
    {
        if (n == xs.Length)
        {
            Array.Resize(ref xs, n * 2);
            Array.Resize(ref ys, n * 2);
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
