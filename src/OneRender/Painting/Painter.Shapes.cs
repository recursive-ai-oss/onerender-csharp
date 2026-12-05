using System.Globalization;
using System.Text;
using OneRender.Layout;
using OneRender.Style;

namespace OneRender.Painting;

// Geometry of the basic shapes that need more than a rectangle or an ellipse: rounded polygons and shape().
public sealed partial class Painter
{
    // Masking 1 Appendix A: offsets from the top and left border edges; auto is the border-box edge.
    private RectF ClipPropertyRect(int f, ClipRectSpec c)
    {
        Rect bb = _tree.BorderBoxOf(f);
        double w = bb.Width, h = bb.Height;
        double t = c.Top.IsAuto ? 0 : c.Top.ResolveOr(0, 0), l = c.Left.IsAuto ? 0 : c.Left.ResolveOr(0, 0);
        double r = c.Right.IsAuto ? w : c.Right.ResolveOr(0, 0), b = c.Bottom.IsAuto ? h : c.Bottom.ResolveOr(0, 0);
        double x0 = Snap(_absX[f] + l), y0 = Snap(_absY[f] + t), x1 = Snap(_absX[f] + Math.Max(r, l)), y1 = Snap(_absY[f] + Math.Max(b, t));
        return new RectF(C(x0), C(y0), C(x1 - x0), C(y1 - y0));
    }

    // CSS Shapes 1 §3.1: the radial-size keywords. `axis` is 0 for the horizontal radius of an ellipse, 1 for the vertical, 2 for a circle.
    // dl..db are the distances from the center to the left, right, top and bottom edges of the reference box.
    private static double RadialKeyword(byte key, double dl, double dr, double dt, double db, int axis)
    {
        double l = Math.Abs(dl), r = Math.Abs(dr), t = Math.Abs(dt), b = Math.Abs(db);
        double nearX = Math.Min(l, r), farX = Math.Max(l, r), nearY = Math.Min(t, b), farY = Math.Max(t, b);
        switch (key)
        {
            case 1:
                return axis == 0 ? nearX : axis == 1 ? nearY : Math.Min(nearX, nearY);
            case 2:
                return axis == 0 ? farX : axis == 1 ? farY : Math.Max(farX, farY);
            case 3:
                return Math.Sqrt((nearX * nearX) + (nearY * nearY));
            default:
                return Math.Sqrt((farX * farX) + (farY * farY));
        }
    }

    // polygon(): straight edges, or with `round <length>` each vertex is replaced by a circular arc of that radius tangent to both edges,
    // limited so no edge gives up more than half its length (CSS Shapes 1 §3.1.2).
    private static void BuildPolygon(ClipPathSpec cp, RectF r, PathBuffer path)
    {
        double w = r.Width, h = r.Height;
        int n = cp.Points.Length / 2;
        var px = new double[n];
        var py = new double[n];
        for (int i = 0; i < n; i++)
        {
            px[i] = r.X + cp.Points[i * 2].ResolveOr(w, 0);
            py[i] = r.Y + cp.Points[(i * 2) + 1].ResolveOr(h, 0);
        }

        if (!(cp.PolygonRound > 0) || n < 3)
        {
            for (int i = 0; i < n; i++)
            {
                if (i == 0)
                {
                    path.MoveTo(C(px[i]), C(py[i]));
                }
                else
                {
                    path.LineTo(C(px[i]), C(py[i]));
                }
            }

            path.Close();
            return;
        }

        var ax = new double[n];
        var ay = new double[n];
        var bx = new double[n];
        var by = new double[n];
        var hx1 = new double[n];
        var hy1 = new double[n];
        var hx2 = new double[n];
        var hy2 = new double[n];
        for (int i = 0; i < n; i++)
        {
            int pi = (i + n - 1) % n, ni = (i + 1) % n;
            double ux = px[pi] - px[i], uy = py[pi] - py[i], vx = px[ni] - px[i], vy = py[ni] - py[i];
            double lu = Math.Sqrt((ux * ux) + (uy * uy)), lv = Math.Sqrt((vx * vx) + (vy * vy));
            ax[i] = bx[i] = px[i];
            ay[i] = by[i] = py[i];
            if (!(lu > 1e-9) || !(lv > 1e-9))
            {
                continue;
            }

            ux /= lu;
            uy /= lu;
            vx /= lv;
            vy /= lv;
            double cos = Math.Clamp((ux * vx) + (uy * vy), -1, 1);
            double theta = Math.Acos(cos); // the angle between the two edges at the vertex
            if (theta < 1e-6 || theta > Math.PI - 1e-6)
            {
                continue;
            }

            double tanHalf = Math.Tan(theta / 2);
            double t = Math.Min(cp.PolygonRound / tanHalf, Math.Min(lu, lv) / 2);
            double radius = t * tanHalf;
            double sweep = Math.PI - theta;
            double handle = 4.0 / 3.0 * Math.Tan(sweep / 4) * radius;
            ax[i] = px[i] + (ux * t);
            ay[i] = py[i] + (uy * t);
            bx[i] = px[i] + (vx * t);
            by[i] = py[i] + (vy * t);
            hx1[i] = ax[i] - (ux * handle);
            hy1[i] = ay[i] - (uy * handle);
            hx2[i] = bx[i] - (vx * handle);
            hy2[i] = by[i] - (vy * handle);
        }

        path.MoveTo(C(bx[0]), C(by[0]));
        for (int k = 1; k <= n; k++)
        {
            int i = k % n;
            path.LineTo(C(ax[i]), C(ay[i]));
            if (ax[i] != bx[i] || ay[i] != by[i])
            {
                path.CubicTo(C(hx1[i]), C(hy1[i]), C(hx2[i]), C(hy2[i]), C(bx[i]), C(by[i]));
            }
        }

        path.Close();
    }

    // shape(): the commands become SVG path data in px relative to the reference box's top-left corner (CSS Shapes 1 §3.1.1.1).
    private static string? ShapePathData(ClipPathSpec cp, RectF r)
    {
        double w = r.Width, h = r.Height;
        var sb = new StringBuilder();
        double cx = cp.From.X.Resolve(w), cy = cp.From.Y.Resolve(h);
        double sx = cx, sy = cy;
        double lcx = 0, lcy = 0;
        int last = 0; // 0 nothing to reflect, 1 a cubic's second control point, 2 a quadratic's control point
        sb.Append('M').Append(F(cx)).Append(' ').Append(F(cy));
        double diag = Math.Sqrt((w * w) + (h * h)) / Math.Sqrt(2);
        foreach (ShapeCommand c in cp.Commands)
        {
            double ex = cx, ey = cy;
            if (c.Kind is 0 or 1 or 4 or 5 or 6)
            {
                ex = c.By ? cx + c.To.X.Offset.ResolveOr(w, 0) : c.To.X.Resolve(w);
                ey = c.By ? cy + c.To.Y.Offset.ResolveOr(h, 0) : c.To.Y.Resolve(h);
            }
            else if (c.Kind == 2)
            {
                ex = c.By ? cx + c.To.X.Offset.ResolveOr(w, 0) : c.To.X.Resolve(w);
            }
            else if (c.Kind == 3)
            {
                ey = c.By ? cy + c.To.Y.Offset.ResolveOr(h, 0) : c.To.Y.Resolve(h);
            }

            switch (c.Kind)
            {
                case 0:
                    sb.Append('M').Append(F(ex)).Append(' ').Append(F(ey));
                    sx = ex;
                    sy = ey;
                    last = 0;
                    break;
                case 1:
                case 2:
                case 3:
                    sb.Append('L').Append(F(ex)).Append(' ').Append(F(ey));
                    last = 0;
                    break;
                case 4:
                    {
                        Control(c.C1, c.C1From, cx, cy, ex, ey, w, h, out double x1, out double y1);
                        if (c.ControlCount == 2)
                        {
                            Control(c.C2, c.C2From, cx, cy, ex, ey, w, h, out double x2, out double y2);
                            sb.Append('C').Append(F(x1)).Append(' ').Append(F(y1)).Append(' ').Append(F(x2)).Append(' ').Append(F(y2)).Append(' ').Append(F(ex)).Append(' ').Append(F(ey));
                            lcx = x2;
                            lcy = y2;
                            last = 1;
                        }
                        else
                        {
                            sb.Append('Q').Append(F(x1)).Append(' ').Append(F(y1)).Append(' ').Append(F(ex)).Append(' ').Append(F(ey));
                            lcx = x1;
                            lcy = y1;
                            last = 2;
                        }

                        break;
                    }

                case 5:
                    {
                        if (c.ControlCount == 1)
                        {
                            double x1 = last == 1 ? (2 * cx) - lcx : cx, y1 = last == 1 ? (2 * cy) - lcy : cy;
                            Control(c.C1, c.C1From, cx, cy, ex, ey, w, h, out double x2, out double y2);
                            sb.Append('C').Append(F(x1)).Append(' ').Append(F(y1)).Append(' ').Append(F(x2)).Append(' ').Append(F(y2)).Append(' ').Append(F(ex)).Append(' ').Append(F(ey));
                            lcx = x2;
                            lcy = y2;
                            last = 1;
                        }
                        else
                        {
                            double x1 = last == 2 ? (2 * cx) - lcx : cx, y1 = last == 2 ? (2 * cy) - lcy : cy;
                            sb.Append('Q').Append(F(x1)).Append(' ').Append(F(y1)).Append(' ').Append(F(ex)).Append(' ').Append(F(ey));
                            lcx = x1;
                            lcy = y1;
                            last = 2;
                        }

                        break;
                    }

                case 6:
                    {
                        double rx = c.RadiusPair ? c.Rx.ResolveOr(w, 0) : c.Rx.ResolveOr(diag, 0);
                        double ry = c.RadiusPair ? c.Ry.ResolveOr(h, 0) : rx;
                        sb.Append('A').Append(F(rx)).Append(' ').Append(F(ry)).Append(' ').Append(F(c.Rotate)).Append(' ').Append(c.Large ? '1' : '0').Append(' ').Append(c.Cw ? '1' : '0').Append(' ').Append(F(ex)).Append(' ').Append(F(ey));
                        last = 0;
                        break;
                    }

                default:
                    sb.Append('Z');
                    ex = sx;
                    ey = sy;
                    last = 0;
                    break;
            }

            cx = ex;
            cy = ey;
        }

        return sb.ToString();
    }

    private static void Control(PositionSpec p, byte from, double cx, double cy, double ex, double ey, double w, double h, out double x, out double y)
    {
        if (from == 0)
        {
            x = p.X.Resolve(w);
            y = p.Y.Resolve(h);
            return;
        }

        double bx = from == 1 ? cx : ex, by = from == 1 ? cy : ey;
        x = bx + p.X.Offset.ResolveOr(w, 0);
        y = by + p.Y.Offset.ResolveOr(h, 0);
    }

    private static string F(double d) => d.ToString("R", CultureInfo.InvariantCulture);
}
