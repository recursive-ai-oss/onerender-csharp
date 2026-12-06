using System.Globalization;
using System.Text;
using OneRender.Style;

namespace OneRender.Painting;

// A CSS basic shape as SVG path data, for a clip-path on an SVG element: the SVG renderer reads only url() clip paths, so the shape is
// resolved against the element's reference box and handed over as a <clipPath> of one path.
public sealed partial class Painter
{
    /// <summary>Writes the shape of <paramref name="cp"/> over <paramref name="r"/> as absolute SVG path data; false when it has no shape or none that parses.</summary>
    internal static bool TryShapePathData(ClipPathSpec cp, RectF r, StringBuilder sb)
    {
        if (cp.Kind == ClipPathKind.Box)
        {
            AppendRect(sb, r.X, r.Y, r.Width, r.Height);
            return true;
        }

        if (cp.Kind != ClipPathKind.Shape)
        {
            return false;
        }

        double w = r.Width, h = r.Height;
        var path = new PathBuffer();
        switch (cp.Shape)
        {
            case ShapeKind.Inset:
            case ShapeKind.Rect:
            case ShapeKind.Xywh:
                {
                    double bx, by, bw, bh;
                    if (cp.Shape == ShapeKind.Inset)
                    {
                        double t = cp.Lengths[0].ResolveOr(h, 0), rt = cp.Lengths[1].ResolveOr(w, 0), b = cp.Lengths[2].ResolveOr(h, 0), l = cp.Lengths[3].ResolveOr(w, 0);
                        if (l + rt > w && l + rt > 0)
                        {
                            double k = w / (l + rt);
                            l *= k;
                            rt *= k;
                        }

                        if (t + b > h && t + b > 0)
                        {
                            double k = h / (t + b);
                            t *= k;
                            b *= k;
                        }

                        bx = r.X + l;
                        by = r.Y + t;
                        bw = Math.Max(0, w - l - rt);
                        bh = Math.Max(0, h - t - b);
                    }
                    else if (cp.Shape == ShapeKind.Rect)
                    {
                        double t = cp.Lengths[0].IsAuto ? 0 : cp.Lengths[0].ResolveOr(h, 0), l = cp.Lengths[3].IsAuto ? 0 : cp.Lengths[3].ResolveOr(w, 0);
                        double rt = cp.Lengths[1].IsAuto ? w : cp.Lengths[1].ResolveOr(w, 0), b = cp.Lengths[2].IsAuto ? h : cp.Lengths[2].ResolveOr(h, 0);
                        rt = Math.Max(rt, l);
                        b = Math.Max(b, t);
                        bx = r.X + l;
                        by = r.Y + t;
                        bw = rt - l;
                        bh = b - t;
                    }
                    else
                    {
                        bx = r.X + cp.Lengths[0].ResolveOr(w, 0);
                        by = r.Y + cp.Lengths[1].ResolveOr(h, 0);
                        bw = Math.Max(0, cp.Lengths[2].ResolveOr(w, 0));
                        bh = Math.Max(0, cp.Lengths[3].ResolveOr(h, 0));
                    }

                    if (cp.Radii.Length == 8)
                    {
                        Length[] q = cp.Radii;
                        double[] rr = [q[0].ResolveOr(w, 0), q[1].ResolveOr(h, 0), q[2].ResolveOr(w, 0), q[3].ResolveOr(h, 0), q[4].ResolveOr(w, 0), q[5].ResolveOr(h, 0), q[6].ResolveOr(w, 0), q[7].ResolveOr(h, 0)];
                        AppendRoundedRect(path, bx, by, bw, bh, rr);
                    }
                    else
                    {
                        AppendRect(sb, bx, by, bw, bh);
                        return true;
                    }

                    break;
                }

            case ShapeKind.Circle:
            case ShapeKind.Ellipse:
                {
                    double cx = r.X + cp.Center.X.Resolve(w), cy = r.Y + cp.Center.Y.Resolve(h);
                    double dl = cx - r.X, dr = r.Right - cx, dt = cy - r.Y, db = r.Bottom - cy;
                    double rx, ry;
                    if (cp.Shape == ShapeKind.Circle)
                    {
                        rx = ry = cp.RadiusKeyX == 0 ? cp.Lengths[0].ResolveOr(Math.Sqrt((w * w) + (h * h)) / Math.Sqrt(2), 0) : RadialKeyword(cp.RadiusKeyX, dl, dr, dt, db, 2);
                    }
                    else
                    {
                        rx = cp.RadiusKeyX == 0 ? cp.Lengths[0].ResolveOr(w, 0) : RadialKeyword(cp.RadiusKeyX, dl, dr, dt, db, 0);
                        ry = cp.RadiusKeyY == 0 ? cp.Lengths[1].ResolveOr(h, 0) : RadialKeyword(cp.RadiusKeyY, dl, dr, dt, db, 1);
                    }

                    AddEllipse(path, cx, cy, Math.Max(0, rx), Math.Max(0, ry));
                    break;
                }

            case ShapeKind.Polygon:
                BuildPolygon(cp, r, path);
                break;

            default:
                {
                    if (cp.Shape == ShapeKind.ShapeFunction)
                    {
                        BuildShapeFunction(cp, r, new PathBuffer(), path);
                    }
                    else if (cp.UsedPathData is null || !PathDataParser.Parse(cp.UsedPathData, path, r.X, r.Y, out _))
                    {
                        return false;
                    }

                    break;
                }
        }

        if (path.VerbCount == 0)
        {
            return false;
        }

        AppendPathData(sb, path);
        return true;
    }

    private static void AppendRect(StringBuilder sb, double x, double y, double w, double h)
    {
        sb.Append('M').Append(Num(x)).Append(' ').Append(Num(y)).Append('h').Append(Num(w)).Append('v').Append(Num(h)).Append('h').Append(Num(-w)).Append('z');
    }

    // Backgrounds 3 §5.5: corner radii that do not fit are scaled down together; q is h/v of top-left, top-right, bottom-right, bottom-left.
    private static void AppendRoundedRect(PathBuffer p, double x, double y, double w, double h, double[] q)
    {
        double f = 1;
        if (q[0] + q[2] > 0) f = Math.Min(f, w / (q[0] + q[2]));
        if (q[4] + q[6] > 0) f = Math.Min(f, w / (q[4] + q[6]));
        if (q[3] + q[5] > 0) f = Math.Min(f, h / (q[3] + q[5]));
        if (q[1] + q[7] > 0) f = Math.Min(f, h / (q[1] + q[7]));
        for (int i = 0; i < 8; i++)
        {
            q[i] = Math.Max(0, q[i]) * f;
        }

        const double K = 0.5522847498307936;
        double tlx = q[0], tly = q[1], trx = q[2], try_ = q[3], brx = q[4], bry = q[5], blx = q[6], bly = q[7];
        p.MoveTo(C(x + tlx), C(y));
        p.LineTo(C(x + w - trx), C(y));
        p.CubicTo(C(x + w - trx + (trx * K)), C(y), C(x + w), C(y + try_ - (try_ * K)), C(x + w), C(y + try_));
        p.LineTo(C(x + w), C(y + h - bry));
        p.CubicTo(C(x + w), C(y + h - bry + (bry * K)), C(x + w - brx + (brx * K)), C(y + h), C(x + w - brx), C(y + h));
        p.LineTo(C(x + blx), C(y + h));
        p.CubicTo(C(x + blx - (blx * K)), C(y + h), C(x), C(y + h - bly + (bly * K)), C(x), C(y + h - bly));
        p.LineTo(C(x), C(y + tly));
        p.CubicTo(C(x), C(y + tly - (tly * K)), C(x + tlx - (tlx * K)), C(y), C(x + tlx), C(y));
        p.Close();
    }

    private static void AppendPathData(StringBuilder sb, PathBuffer path)
    {
        ReadOnlySpan<byte> verbs = path.Verbs;
        ReadOnlySpan<float> co = path.Coords;
        int c = 0;
        for (int i = 0; i < verbs.Length; i++)
        {
            switch ((PathVerb)verbs[i])
            {
                case PathVerb.Move: sb.Append('M').Append(Num(co[c])).Append(' ').Append(Num(co[c + 1])); c += 2; break;
                case PathVerb.Line: sb.Append('L').Append(Num(co[c])).Append(' ').Append(Num(co[c + 1])); c += 2; break;
                case PathVerb.Quad:
                    sb.Append('Q').Append(Num(co[c])).Append(' ').Append(Num(co[c + 1])).Append(' ').Append(Num(co[c + 2])).Append(' ').Append(Num(co[c + 3]));
                    c += 4;
                    break;
                case PathVerb.Cubic:
                    sb.Append('C').Append(Num(co[c])).Append(' ').Append(Num(co[c + 1])).Append(' ').Append(Num(co[c + 2])).Append(' ').Append(Num(co[c + 3]))
                        .Append(' ').Append(Num(co[c + 4])).Append(' ').Append(Num(co[c + 5]));
                    c += 6;
                    break;
                default: sb.Append('Z'); break;
            }
        }
    }

    private static string Num(double v) => v.ToString("R", CultureInfo.InvariantCulture);
}
