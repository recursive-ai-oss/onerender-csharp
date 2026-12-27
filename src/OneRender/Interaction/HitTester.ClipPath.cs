using System.Text;
using OneRender.Layout;
using OneRender.Painting;
using OneRender.Style;
using OneRender.Tree;

namespace OneRender.Interaction;

// Hit testing against the clip paths that are not a rectangle, circle, ellipse or polygon: path(), shape(), rounded inset() and url()
// references to a <clipPath> (CSS Masking 1 §3, "Clipping does affect hit testing"). Both are built once and kept.
public sealed partial class HitTester
{
    private const int MaxClipShapes = 64;
    private const int CurveSteps = 24;
    private Dictionary<ClipPathSpec, (double W, double H, PathBuffer? Path)>? _clipShapes;
    private Dictionary<SvgDef, SvgHitScene>? _clipScenes;

    // The point is measured from the reference box's corner.
    private bool InsideShapePath(ClipPathSpec cp, double x, double y, double w, double h)
    {
        _clipShapes ??= [];
        if (!_clipShapes.TryGetValue(cp, out var kept) || kept.W != w || kept.H != h)
        {
            var data = new StringBuilder();
            var path = new PathBuffer();
            if (!Painter.TryShapePathData(cp, new RectF(0, 0, (float)w, (float)h), data) || !PathDataParser.Parse(data.ToString(), path, 0, 0, out _))
            {
                path = null;
            }

            if (_clipShapes.Count >= MaxClipShapes)
            {
                _clipShapes.Clear();
            }

            _clipShapes[cp] = kept = (w, h, path);
        }

        // A shape that cannot be built clips nothing.
        return kept.Path is null || PathContains(kept.Path, x, y, cp.EvenOdd);
    }

    // url(#id) to a <clipPath> of an inline svg of this document. True when it names none, which the painter ignores too.
    private bool InsideClipReference(int a, ClipPathSpec cp, double x, double y, double w, double h)
    {
        ref readonly ComputedValues v = ref _boxes.Make(_tree.BoxOf(a)).Values;
        StyledTree? styled = _boxes.Make(_tree.BoxOf(a)).Node.Tree;
        if (styled is null || cp.Url is not ['#', .. var id])
        {
            return true;
        }

        SvgDef? target = null;
        foreach (SvgDef def in styled.SvgDefs)
        {
            if (def.Kind == 1 && def.Id == id)
            {
                target = def;
                break;
            }
        }

        if (target is null)
        {
            return true;
        }

        _clipScenes ??= [];
        if (!_clipScenes.TryGetValue(target, out SvgHitScene? scene))
        {
            // Every clip path of the document, so one that another names is there.
            var markup = new StringBuilder("<svg xmlns=\"http://www.w3.org/2000/svg\">");
            foreach (SvgDef def in styled.SvgDefs)
            {
                if (def.Kind == 1)
                {
                    markup.Append(def.Markup);
                }
            }

            if (_clipScenes.Count >= MaxClipShapes)
            {
                _clipScenes.Clear();
            }

            _clipScenes[target] = scene = SvgHitScene.ForClips(markup.Append("</svg>").ToString());
        }

        // The clip path's user units are CSS pixels, which the page's zoom scales.
        double z = v.Zoom > 0 ? v.Zoom : 1;
        return scene.ClipContains(id, x / z, y / z, w / z, h / z);
    }

    private static bool PathContains(PathBuffer path, double x, double y, bool evenOdd)
    {
        ReadOnlySpan<byte> verbs = path.Verbs;
        ReadOnlySpan<float> co = path.Coords;
        int winding = 0, at = 0;
        double px = 0, py = 0, sx = 0, sy = 0;
        foreach (byte verb in verbs)
        {
            switch ((PathVerb)verb)
            {
                case PathVerb.Move:
                    winding += Crossing(px, py, sx, sy, x, y);
                    px = sx = co[at];
                    py = sy = co[at + 1];
                    at += 2;
                    break;
                case PathVerb.Line:
                    winding += Crossing(px, py, co[at], co[at + 1], x, y);
                    px = co[at];
                    py = co[at + 1];
                    at += 2;
                    break;
                case PathVerb.Quad:
                case PathVerb.Cubic:
                {
                    bool cubic = (PathVerb)verb == PathVerb.Cubic;
                    double x0 = px, y0 = py;
                    double ex = co[at + (cubic ? 4 : 2)], ey = co[at + (cubic ? 5 : 3)];
                    for (int i = 1; i <= CurveSteps; i++)
                    {
                        double t = i / (double)CurveSteps, s = 1 - t;
                        double nx = cubic ? (s * s * s * x0) + (3 * s * s * t * co[at]) + (3 * s * t * t * co[at + 2]) + (t * t * t * ex) : (s * s * x0) + (2 * s * t * co[at]) + (t * t * ex);
                        double ny = cubic ? (s * s * s * y0) + (3 * s * s * t * co[at + 1]) + (3 * s * t * t * co[at + 3]) + (t * t * t * ey) : (s * s * y0) + (2 * s * t * co[at + 1]) + (t * t * ey);
                        winding += Crossing(px, py, nx, ny, x, y);
                        px = nx;
                        py = ny;
                    }

                    at += cubic ? 6 : 4;
                    break;
                }

                default:
                    winding += Crossing(px, py, sx, sy, x, y);
                    px = sx;
                    py = sy;
                    break;
            }
        }

        // A fill closes every figure left open. Every crossing changes the winding number by one, so its parity is the even-odd count.
        winding += Crossing(px, py, sx, sy, x, y);
        return evenOdd ? (winding & 1) != 0 : winding != 0;

        // Winding contribution of the edge (x0,y0)-(x1,y1) for a ray from (x,y) towards +x.
        static int Crossing(double x0, double y0, double x1, double y1, double x, double y)
        {
            if (y0 <= y)
            {
                if (y1 > y && ((x1 - x0) * (y - y0)) - ((x - x0) * (y1 - y0)) > 0)
                {
                    return 1;
                }
            }
            else if (y1 <= y && ((x1 - x0) * (y - y0)) - ((x - x0) * (y1 - y0)) < 0)
            {
                return -1;
            }

            return 0;
        }
    }
}
