using OneRender.Painting;
using OneRender.Style;

namespace OneRender.Layout;

/// <summary>
/// The alpha channel of a gradient painted in a box, for <c>shape-outside: &lt;gradient&gt;</c> (CSS Shapes 1 §5). Only the opacity of the stops
/// matters, so this walks the same geometry the painter uses and interpolates alpha along the stops; transition hints are ignored.
/// </summary>
internal static class GradientAlpha
{
    private const int MaxSide = 2048;

    /// <summary>Samples the gradient at the centers of a grid of pixels laid over a <paramref name="w"/> × <paramref name="h"/> box.</summary>
    public static bool Sample(GradientSpec g, double w, double h, out byte[] alpha, out int aw, out int ah)
    {
        aw = (int)Math.Clamp(Math.Ceiling(w), 1, MaxSide);
        ah = (int)Math.Clamp(Math.Ceiling(h), 1, MaxSide);
        alpha = [];
        GradientStopSpec[] src = g.Stops;
        int m = 0;
        double[] pos = new double[src.Length];
        double[] a = new double[src.Length];
        double lineLen, ldx = 0, ldy = 0, cx = w / 2, cy = h / 2, rx = 1, ry = 1;
        switch (g.Kind)
        {
            case GradientKind.Linear:
                if (g.CornerKeyword)
                {
                    double vx = w * g.CornerX, vy = -h * g.CornerY;
                    double nx = vy, ny = -vx;
                    if ((nx * g.CornerX * w) + (ny * g.CornerY * h) < 0)
                    {
                        nx = -nx;
                        ny = -ny;
                    }

                    double len = Math.Sqrt((nx * nx) + (ny * ny));
                    ldx = len > 0 ? nx / len : 0;
                    ldy = len > 0 ? ny / len : 1;
                }
                else
                {
                    ldx = Math.Sin(g.Angle);
                    ldy = -Math.Cos(g.Angle);
                }

                lineLen = Math.Abs(w * ldx) + Math.Abs(h * ldy);
                break;
            case GradientKind.Radial:
                cx = g.CenterX.Resolve(w);
                cy = g.CenterY.Resolve(h);
                Painter.RadialRadii(g, cx, cy, w, h, out rx, out ry);
                lineLen = rx;
                break;
            default:
                cx = g.CenterX.Resolve(w);
                cy = g.CenterY.Resolve(h);
                lineLen = 1;
                break;
        }

        foreach (GradientStopSpec s in src)
        {
            if (s.IsHint)
            {
                continue;
            }

            Length l = s.Position;
            double p = double.NaN;
            switch (l.Kind)
            {
                case LengthKind.Px: p = lineLen > 0 ? l.Value / lineLen : 0; break;
                case LengthKind.Percent: p = l.Value / 100; break;
                case LengthKind.Number: p = l.Value / (2 * Math.PI); break;
                case LengthKind.Calc: p = lineLen > 0 ? l.Resolve(lineLen) / lineLen : 0; break;
            }

            pos[m] = p;
            a[m] = Math.Clamp(s.Color.A, 0, 1);
            m++;
        }

        if (m == 0)
        {
            return false;
        }

        // CSS Images 3 §3.4.3: the first and last stop default to the ends, positions never go backwards, and the rest are spread evenly.
        if (double.IsNaN(pos[0]))
        {
            pos[0] = 0;
        }

        if (double.IsNaN(pos[m - 1]))
        {
            pos[m - 1] = 1;
        }

        double run = pos[0];
        for (int i = 1; i < m; i++)
        {
            if (!double.IsNaN(pos[i]))
            {
                pos[i] = Math.Max(pos[i], run);
                run = pos[i];
            }
        }

        for (int i = 1; i < m - 1; i++)
        {
            if (!double.IsNaN(pos[i]))
            {
                continue;
            }

            int j = i;
            while (double.IsNaN(pos[j + 1]))
            {
                j++;
            }

            double p0 = pos[i - 1], p1 = pos[j + 1];
            int span = j - i + 2;
            for (int k = i; k <= j; k++)
            {
                pos[k] = p0 + ((p1 - p0) * (k - i + 1) / span);
            }

            i = j;
        }

        alpha = new byte[aw * ah];
        double sx = w / aw, sy = h / ah;
        for (int y = 0; y < ah; y++)
        {
            double py = (y + 0.5) * sy;
            for (int x = 0; x < aw; x++)
            {
                double px = (x + 0.5) * sx;
                double t;
                switch (g.Kind)
                {
                    case GradientKind.Linear:
                        t = lineLen > 0 ? ((((px - (w / 2)) * ldx) + ((py - (h / 2)) * ldy)) / lineLen) + 0.5 : 0;
                        break;
                    case GradientKind.Radial:
                    {
                        double ux = rx > 0 ? (px - cx) / rx : 0, uy = ry > 0 ? (py - cy) / ry : 0;
                        t = Math.Sqrt((ux * ux) + (uy * uy));
                        break;
                    }

                    default:
                    {
                        double ang = Math.Atan2(px - cx, -(py - cy)) - g.Angle;
                        t = ang / (2 * Math.PI);
                        t -= Math.Floor(t);
                        break;
                    }
                }

                if (g.Repeating && pos[m - 1] > pos[0])
                {
                    double period = pos[m - 1] - pos[0];
                    t = pos[0] + ((t - pos[0]) - (Math.Floor((t - pos[0]) / period) * period));
                }

                alpha[(y * aw) + x] = (byte)Math.Clamp(Math.Round(At(t, pos, a, m) * 255), 0, 255);
            }
        }

        return true;
    }

    private static double At(double t, double[] pos, double[] a, int m)
    {
        if (t < pos[0])
        {
            return a[0];
        }

        for (int i = m - 1; i >= 0; i--)
        {
            if (t >= pos[i])
            {
                if (i == m - 1)
                {
                    return a[i];
                }

                double span = pos[i + 1] - pos[i];
                return span > 0 ? a[i] + ((a[i + 1] - a[i]) * ((t - pos[i]) / span)) : a[i + 1];
            }
        }

        return a[0];
    }
}
