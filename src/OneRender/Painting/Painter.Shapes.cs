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
        ref readonly ComputedValues v = ref _boxes.Make(_tree.BoxOf(f)).Values;
        RectF whole = WholeBoxOf(f, in v, BackgroundBoxKind.BorderBox, new RectF(C(_absX[f]), C(_absY[f]), C(bb.Width), C(bb.Height)));
        double w = whole.Width, h = whole.Height;
        double t = c.Top.IsAuto ? 0 : c.Top.ResolveOr(0, 0), l = c.Left.IsAuto ? 0 : c.Left.ResolveOr(0, 0);
        double r = c.Right.IsAuto ? w : c.Right.ResolveOr(0, 0), b = c.Bottom.IsAuto ? h : c.Bottom.ResolveOr(0, 0);
        double x0 = Snap(whole.X + l), y0 = Snap(whole.Y + t), x1 = Snap(whole.X + Math.Max(r, l)), y1 = Snap(whole.Y + Math.Max(b, t));
        return new RectF(C(x0), C(y0), C(x1 - x0), C(y1 - y0));
    }

    // CSS Shapes 1 §3.1: the radial-size keywords. `axis` is 0 for the horizontal radius of an ellipse, 1 for the vertical, 2 for a circle.
    // dl..db are the distances from the center to the left, right, top and bottom edges of the reference box.
    internal static double RadialKeyword(byte key, double dl, double dr, double dt, double db, int axis)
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
    internal static void BuildPolygon(ClipPathSpec cp, RectF r, PathBuffer path)
    {
        double w = r.Width, h = r.Height;
        int n = cp.Points.Length / 2;
        if (!(cp.PolygonRound > 0) || n < 3)
        {
            // Straight corners need no working arrays, so a repaint of a polygon allocates nothing.
            for (int i = 0; i < n; i++)
            {
                float x = C(r.X + cp.Points[i * 2].ResolveOr(w, 0)), y = C(r.Y + cp.Points[(i * 2) + 1].ResolveOr(h, 0));
                if (i == 0)
                {
                    path.MoveTo(x, y);
                }
                else
                {
                    path.LineTo(x, y);
                }
            }

            path.Close();
            return;
        }

        var px = new double[n];
        var py = new double[n];
        for (int i = 0; i < n; i++)
        {
            px[i] = r.X + cp.Points[i * 2].ResolveOr(w, 0);
            py[i] = r.Y + cp.Points[(i * 2) + 1].ResolveOr(h, 0);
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

    // shape(): drawn by the geometry offset-path uses, in the reference box's space, then moved to the box (CSS Shapes 2 §3.2).
    internal static void BuildShapeFunction(ClipPathSpec cp, RectF r, PathBuffer scratch, PathBuffer dst)
    {
        scratch.Clear();
        ShapeEnds startEnds = (cp.From.X.FromEnd ? ShapeEnds.X : ShapeEnds.None) | (cp.From.Y.FromEnd ? ShapeEnds.Y : ShapeEnds.None);
        OffsetMotion.BuildShape(cp.From.X.Offset, cp.From.Y.Offset, startEnds, cp.Commands, r.Width, r.Height, scratch);
        ReadOnlySpan<byte> verbs = scratch.Verbs;
        ReadOnlySpan<float> co = scratch.Coords;
        float ox = r.X, oy = r.Y;
        int c = 0;
        for (int i = 0; i < verbs.Length; i++)
        {
            switch ((PathVerb)verbs[i])
            {
                case PathVerb.Move: dst.MoveTo(co[c] + ox, co[c + 1] + oy); c += 2; break;
                case PathVerb.Line: dst.LineTo(co[c] + ox, co[c + 1] + oy); c += 2; break;
                case PathVerb.Quad: dst.QuadTo(co[c] + ox, co[c + 1] + oy, co[c + 2] + ox, co[c + 3] + oy); c += 4; break;
                case PathVerb.Cubic: dst.CubicTo(co[c] + ox, co[c + 1] + oy, co[c + 2] + ox, co[c + 3] + oy, co[c + 4] + ox, co[c + 5] + oy); c += 6; break;
                default: dst.Close(); break;
            }
        }
    }

    private static string F(double d) => d.ToString("R", CultureInfo.InvariantCulture);
}
