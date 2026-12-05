using OneRender.Layout;
using OneRender.Style;
using OneRender.Tree;

namespace OneRender.Painting;

// Boxes whose edges are not plain (rounded) rectangles: corner-shape (CSS Borders 4 §3.7 to §3.9) and border-shape (§7). Both are drawn
// as paths so every backend, the PDF writer included, gets vector shapes: a fill, a clip, or the ring between two contours.
public sealed partial class Painter
{
    private const int PartShapeKnock = 52;
    private const int PartShapeBlur = 53;
    private const int PartShapeFill = 54;
    private const int PartShapeRing = 55;
    private const int PartShapeClip = 56;
    private const int PartShapeOutline = 57;

    // Which edge of the box a contour follows.
    private enum EdgeKind : byte
    {
        Border,
        Padding,
        Content,
    }

    // Border-shape strokes and offsets join at sharp corners with miters; Chrome 156 lets a polygon's tips run out to a limit far above SVG's 4
    // (the polygon reftests compare against a miter limit of 1000).
    private const double ShapeMiterLimit = 1000;

    private readonly PathBuffer _shA = new();
    private readonly PathBuffer _shB = new();
    private readonly PathBuffer _shC = new();
    private readonly PathBuffer _shD = new();

    private static EdgeKind EdgeOf(BackgroundBoxKind k) => k switch
    {
        BackgroundBoxKind.PaddingBox => EdgeKind.Padding,
        BackgroundBoxKind.ContentBox => EdgeKind.Content,
        _ => EdgeKind.Border,
    };

    private static RectF EdgeRect(in BoxGeometry g, EdgeKind k) => k switch
    {
        EdgeKind.Padding => g.Padding,
        EdgeKind.Content => g.Content,
        _ => g.Border,
    };

    // Sets g.Shape, g.Ks and the radii the shapes work from. Called by GeometryOf.
    private static void ApplyShape(in ComputedValues v, ref BoxGeometry g)
    {
        if (v.Ext.BorderShapeOuter is not null)
        {
            // §7.5.1: border-radius is ignored as if it were 0, and corner-shape with it.
            g.Shape = 2;
            g.BorderRadii = g.PaddingRadii = g.ContentRadii = CornerRadii.Zero;
            return;
        }

        if (!v.Ext.HasCornerShape || g.BorderRadii.IsZero)
        {
            return;
        }

        var ks = new CornerKs(v.Ext.CornerK(0), v.Ext.CornerK(1), v.Ext.CornerK(2), v.Ext.CornerK(3));
        if (ks.IsRound)
        {
            return;
        }

        // Backgrounds 3 §5.5 first, then §3.9.5: concave corners of opposite corners are reduced until their hulls do not meet.
        CornerRadii r = g.BorderRadii.Constrained(g.Border.Width, g.Border.Height);
        double s = CornerContour.OppositeScale(g.Border.Width, g.Border.Height, in r, in ks);
        if (s < 1)
        {
            float f = (float)s;
            r = new CornerRadii(r.TopLeftX * f, r.TopLeftY * f, r.TopRightX * f, r.TopRightY * f, r.BottomRightX * f, r.BottomRightY * f, r.BottomLeftX * f, r.BottomLeftY * f);
        }

        g.Shape = 1;
        g.Ks = ks;
        g.BorderRadii = r;
        g.PaddingRadii = Inner(r, g.Padding.X - g.Border.X, g.Border.Right - g.Padding.Right, g.Padding.Y - g.Border.Y, g.Border.Bottom - g.Padding.Bottom);
        g.ContentRadii = Inner(g.PaddingRadii, g.Content.X - g.Padding.X, g.Padding.Right - g.Content.Right, g.Content.Y - g.Padding.Y, g.Padding.Bottom - g.Content.Bottom);
    }

    // The contour of an edge of a shaped box, moved inward by `extra` (negative: outward) and by (dx, dy), appended to dst as closed figures.
    private bool EdgePath(int f, in BoxGeometry g, EdgeKind kind, double extra, double dx, double dy, PathBuffer dst)
    {
        if (g.Shape == 1)
        {
            RectF e = EdgeRect(in g, kind);
            RectF b = g.Border;
            CornerContour.Append(dst, b.X, b.Y, b.Width, b.Height, in g.BorderRadii, in g.Ks, e.Y - b.Y + extra, b.Right - e.Right + extra, b.Bottom - e.Bottom + extra, e.X - b.X + extra, dx, dy);
            return true;
        }

        return BorderShapeEdge(f, in g, kind, extra, dx, dy, dst);
    }

    // The contour of an arbitrary rectangle of the box (an overflow clip edge, say), as the inset of the border contour that puts it there.
    private bool RectPath(int f, in BoxGeometry g, EdgeKind hint, in RectF edge, PathBuffer dst)
    {
        if (g.Shape == 1)
        {
            RectF b = g.Border;
            CornerContour.Append(dst, b.X, b.Y, b.Width, b.Height, in g.BorderRadii, in g.Ks, edge.Y - b.Y, b.Right - edge.Right, b.Bottom - edge.Bottom, edge.X - b.X);
            return true;
        }

        RectF h = EdgeRect(in g, hint);
        double extra = (edge.X - h.X + (h.Right - edge.Right) + (edge.Y - h.Y) + (h.Bottom - edge.Bottom)) / 4;
        return BorderShapeEdge(f, in g, hint, extra, 0, 0, dst);
    }

    private static void AddBigRect(PathBuffer p, in RectF around, double margin)
    {
        float x0 = C(around.X - margin), y0 = C(around.Y - margin), x1 = C(around.Right + margin), y1 = C(around.Bottom + margin);
        p.MoveTo(x0, y0);
        p.LineTo(x1, y0);
        p.LineTo(x1, y1);
        p.LineTo(x0, y1);
        p.Close();
    }

    // ------------------------------------------------------------------ border-shape geometry

    // §7.6: the first side, in the order block-start, inline-start, block-end, inline-end, whose border style is not none (block-start when
    // all are); its width and color are those of the single-shape stroke and of the fill between two shapes.
    private static void RelevantSide(in ComputedValues v, out double width, out ColorValue color)
    {
        bool vertical = v.WritingMode != WritingModeKind.HorizontalTb;
        bool blockStartRight = v.WritingMode is WritingModeKind.VerticalRl or WritingModeKind.SidewaysRl;
        bool rtl = v.Direction == DirectionKind.Rtl;
        // Physical sides as 0 top, 1 right, 2 bottom, 3 left.
        int blockStart, blockEnd, inlineStart, inlineEnd;
        if (!vertical)
        {
            blockStart = 0;
            blockEnd = 2;
            inlineStart = rtl ? 1 : 3;
            inlineEnd = rtl ? 3 : 1;
        }
        else
        {
            blockStart = blockStartRight ? 1 : 3;
            blockEnd = blockStartRight ? 3 : 1;
            bool upward = v.WritingMode == WritingModeKind.SidewaysLr;
            bool startAtTop = upward == rtl;
            inlineStart = startAtTop ? 0 : 2;
            inlineEnd = startAtTop ? 2 : 0;
        }

        Span<int> order = [blockStart, inlineStart, blockEnd, inlineEnd];
        int side = blockStart;
        foreach (int s in order)
        {
            if (StyleOf(in v, s) is not (BorderStyleKind.None or BorderStyleKind.Hidden))
            {
                side = s;
                break;
            }
        }

        width = side switch { 0 => v.BorderTopWidth, 1 => v.BorderRightWidth, 2 => v.BorderBottomWidth, _ => v.BorderLeftWidth };
        if (StyleOf(in v, side) is BorderStyleKind.None or BorderStyleKind.Hidden)
        {
            width = 0;
        }

        color = side switch { 0 => v.BorderTopColor, 1 => v.BorderRightColor, 2 => v.BorderBottomColor, _ => v.BorderLeftColor };

        static BorderStyleKind StyleOf(in ComputedValues v, int s) => s switch { 0 => v.BorderTopStyle, 1 => v.BorderRightStyle, 2 => v.BorderBottomStyle, _ => v.BorderLeftStyle };
    }

    // The reference box a border-shape shape is drawn in (§7.3): half-border-box lies halfway between the border and padding edges.
    private RectF ShapeReference(int f, in ComputedValues v, in BoxGeometry g, GeometryBox box)
    {
        switch (box)
        {
            case GeometryBox.PaddingBox:
                return g.Padding;
            case GeometryBox.ContentBox:
                return g.Content;
            case GeometryBox.MarginBox:
                return ReferenceBox(GeometryBox.MarginBox, f, in v, in g, out _);
            case GeometryBox.HalfBorderBox:
                {
                    RectF b = g.Border, p = g.Padding;
                    float l = (p.X - b.X) / 2, t = (p.Y - b.Y) / 2, r = (b.Right - p.Right) / 2, bt = (b.Bottom - p.Bottom) / 2;
                    return new RectF(b.X + l, b.Y + t, Math.Max(0, b.Width - l - r), Math.Max(0, b.Height - t - bt));
                }

            default:
                return g.Border;
        }
    }

    // A basic shape as a path in `r` (CSS Shapes 1 §3.1); false when its data could not be read.
    private bool AppendBasicShape(ClipPathSpec cp, RectF r, PathBuffer dst)
    {
        double w = r.Width, h = r.Height;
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

                    CornerRadii cr = default;
                    if (cp.Radii.Length == 8)
                    {
                        Length[] q = cp.Radii;
                        cr = new CornerRadii(
                            C(q[0].ResolveOr(w, 0)), C(q[1].ResolveOr(h, 0)), C(q[2].ResolveOr(w, 0)), C(q[3].ResolveOr(h, 0)),
                            C(q[4].ResolveOr(w, 0)), C(q[5].ResolveOr(h, 0)), C(q[6].ResolveOr(w, 0)), C(q[7].ResolveOr(h, 0)));
                    }

                    OffsetMotion.AppendRoundRect(dst, bx, by, bx + bw, by + bh, in cr);
                    return true;
                }

            case ShapeKind.Circle:
            case ShapeKind.Ellipse:
                {
                    double cx = r.X + cp.Center.X.Resolve(w), cy = r.Y + cp.Center.Y.Resolve(h);
                    double dl = cx - r.X, dr = r.Right - cx, dt = cy - r.Y, db = r.Bottom - cy;
                    double rx, ry;
                    if (cp.Shape == ShapeKind.Circle)
                    {
                        rx = ry = cp.RadiusKeyX == 0
                            ? cp.Lengths[0].ResolveOr(Math.Sqrt((w * w) + (h * h)) / Math.Sqrt(2), 0)
                            : RadialKeyword(cp.RadiusKeyX, dl, dr, dt, db, 2);
                    }
                    else
                    {
                        rx = cp.RadiusKeyX == 0 ? cp.Lengths[0].ResolveOr(w, 0) : RadialKeyword(cp.RadiusKeyX, dl, dr, dt, db, 0);
                        ry = cp.RadiusKeyY == 0 ? cp.Lengths[1].ResolveOr(h, 0) : RadialKeyword(cp.RadiusKeyY, dl, dr, dt, db, 1);
                    }

                    AddEllipse(dst, cx, cy, Math.Max(0, rx), Math.Max(0, ry));
                    return true;
                }

            case ShapeKind.Polygon:
                BuildPolygon(cp, r, dst);
                return true;
            case ShapeKind.ShapeFunction:
                BuildShapeFunction(cp, r, _scratchPath, dst);
                return dst.VerbCount > 0;
            default:
                return cp.PathData is not null && PathDataParser.Parse(cp.PathData, dst, r.X, r.Y, out _) && dst.VerbCount > 0;
        }
    }

    // The shape flattened to closed polylines (a figure is closed whether or not the data says so, as for a fill).
    private bool FlatShape(int f, in ComputedValues v, in BoxGeometry g, ClipPathSpec spec, PathBuffer flat)
    {
        _shA.Clear();
        RectF r = ShapeReference(f, in v, in g, spec.Box);
        if (!AppendBasicShape(spec, r, _shA))
        {
            Diagnostics.Add(DiagnosticKind.InvalidValue, "border-shape: the shape could not be read");
            return false;
        }

        ShapePaths.Flatten(_shA, flat);
        return flat.VerbCount > 0;
    }

    private bool BorderShapeEdge(int f, in BoxGeometry g, EdgeKind kind, double extra, double dx, double dy, PathBuffer dst)
    {
        Box box = _boxes.Make(_tree.BoxOf(f));
        ref readonly ComputedValues v = ref box.Values;
        ClipPathSpec? outer = v.Ext.BorderShapeOuter;
        if (outer is null)
        {
            return false;
        }

        ClipPathSpec? inner = v.Ext.BorderShapeInner;
        Insets pad = _tree.PaddingOf(f);
        double padAvg = (pad.Left + pad.Right + pad.Top + pad.Bottom) / 4;
        _shB.Clear();
        double distance;
        if (inner is null)
        {
            // A single shape is stroked along its path, the stroke as wide as the relevant border side (§7.2).
            if (!FlatShape(f, in v, in g, outer, _shB))
            {
                return false;
            }

            RelevantSide(in v, out double w, out _);
            distance = kind switch { EdgeKind.Border => w / 2, EdgeKind.Padding => -w / 2, _ => (-w / 2) - padAvg };
        }
        else
        {
            if (!FlatShape(f, in v, in g, kind == EdgeKind.Border ? outer : inner, _shB))
            {
                return false;
            }

            distance = kind == EdgeKind.Content ? -padAvg : 0;
        }

        ShapePaths.Offset(_shB, distance - extra, ShapeMiterLimit, dst, dx, dy);
        return true;
    }

    // ------------------------------------------------------------------ painting helpers

    private void PushContentClip(int f, in BoxGeometry g, in RectF cr, ItemId id)
    {
        if (g.Shape != 0)
        {
            PushShapeClip(f, in g, EdgeKind.Content, id);
        }
        else if (g.ContentRadii.IsZero)
        {
            _list.PushClipRect(id, cr);
        }
        else
        {
            _list.PushClipRoundedRect(id, cr, g.ContentRadii);
        }
    }

    private void PushShapeClip(int f, in BoxGeometry g, EdgeKind kind, ItemId id)
    {
        _shC.Clear();
        EdgePath(f, in g, kind, 0, 0, 0, _shC);
        _list.PushClipPath(id, _shC);
    }

    // The area between two contours of the box, in one color.
    private void FillShapeRing(int f, in BoxGeometry g, ItemId id, double outerExtra, double innerExtra, PaintColor color, EdgeKind outerKind = EdgeKind.Border, EdgeKind innerKind = EdgeKind.Border)
    {
        _shC.Clear();
        EdgePath(f, in g, outerKind, outerExtra, 0, 0, _shC);
        EdgePath(f, in g, innerKind, innerExtra, 0, 0, _shC);
        _list.FillPath(id, _shC, color, FillRule.EvenOdd);
    }

    // §3.9.4 and §7: the border of a shaped box. Corner shapes draw each side's color in its own wedge of the ring; a border shape draws
    // the ring in the relevant side's color. Styles other than solid are drawn solid.
    private bool PaintShapedBorder(int f, in ComputedValues v, in BoxGeometry g, double top, double right, double bottom, double left, PaintColor cur)
    {
        if (g.Shape == 2)
        {
            RelevantSide(in v, out double rw, out ColorValue rc);
            PaintColor color = ToColor(rc, cur);
            if (color.IsTransparent)
            {
                return true;
            }

            if (v.Ext.BorderShapeInner is null && !(rw > 0))
            {
                return true;
            }

            FillShapeRing(f, in g, Id2(f, PartShapeRing, 0), 0, 0, color, EdgeKind.Border, EdgeKind.Padding);
            return true;
        }

        PaintColor ct = ToColor(v.BorderTopColor, cur), cr = ToColor(v.BorderRightColor, cur), cb = ToColor(v.BorderBottomColor, cur), cl = ToColor(v.BorderLeftColor, cur);
        bool vt = top > 0 && !ct.IsTransparent, vr = right > 0 && !cr.IsTransparent, vb = bottom > 0 && !cb.IsTransparent, vl = left > 0 && !cl.IsTransparent;
        if (!(vt || vr || vb || vl))
        {
            return true;
        }

        if (v.BorderTopStyle is BorderStyleKind.Dotted or BorderStyleKind.Dashed or BorderStyleKind.DoubleLine or BorderStyleKind.Groove or BorderStyleKind.Ridge)
        {
            Diagnostics.Add(DiagnosticKind.Unsupported, "corner-shape: border styles other than solid are drawn solid");
        }

        bool same = (!vt || ct == (vr ? cr : vb ? cb : vl ? cl : ct)) && (!vr || cr == (vt ? ct : vb ? cb : vl ? cl : cr)) && (!vb || cb == (vt ? ct : vr ? cr : vl ? cl : cb)) && (!vl || cl == (vt ? ct : vr ? cr : vb ? cb : cl));
        bool all = (vt || top <= 0) && (vr || right <= 0) && (vb || bottom <= 0) && (vl || left <= 0);
        if (same && all)
        {
            PaintColor c = vt ? ct : vr ? cr : vb ? cb : cl;
            FillShapeRing(f, in g, Id2(f, PartShapeRing, 0), 0, 0, c, EdgeKind.Border, EdgeKind.Padding);
            return true;
        }

        // Each side owns the wedge between the diagonals of the border-to-padding corners.
        RectF b = g.Border, p = g.Padding;
        for (int side = 0; side < 4; side++)
        {
            bool vis = side == 0 ? vt : side == 1 ? vr : side == 2 ? vb : vl;
            if (!vis || _scopes + 2 >= MaxScopes)
            {
                continue;
            }

            _shD.Clear();
            switch (side)
            {
                case 0: Quad(_shD, b.X, b.Y, b.Right, b.Y, p.Right, p.Y, p.X, p.Y); break;
                case 1: Quad(_shD, b.Right, b.Y, b.Right, b.Bottom, p.Right, p.Bottom, p.Right, p.Y); break;
                case 2: Quad(_shD, b.Right, b.Bottom, b.X, b.Bottom, p.X, p.Bottom, p.Right, p.Bottom); break;
                default: Quad(_shD, b.X, b.Bottom, b.X, b.Y, p.X, p.Y, p.X, p.Bottom); break;
            }

            _list.PushClipPath(Id2(f, PartShapeClip, 8 + side), _shD);
            _scopes++;
            FillShapeRing(f, in g, Id2(f, PartShapeRing, 1 + side), 0, 0, side == 0 ? ct : side == 1 ? cr : side == 2 ? cb : cl, EdgeKind.Border, EdgeKind.Padding);
            _list.PopClip();
            _scopes--;
        }

        return true;

        static void Quad(PathBuffer q, float x0, float y0, float x1, float y1, float x2, float y2, float x3, float y3)
        {
            q.MoveTo(x0, y0);
            q.LineTo(x1, y1);
            q.LineTo(x2, y2);
            q.LineTo(x3, y3);
            q.Close();
        }
    }

    // CSS Backgrounds 3 §7.1 on the shaped contour: an outer shadow is the border contour grown by the spread and moved by the offset, blurred,
    // with the box's own contour cut out; an inset shadow is everything outside the padding contour shrunk by the spread, moved by the offset,
    // blurred and cut to the padding contour. Border shapes cast the same way from their outer and inner shapes (§7.5.2).
    private void PaintShapedShadow(int f, in BoxGeometry g, ShadowSpec s, PaintColor color, int index)
    {
        double blur = Math.Max(0, s.Blur);
        double sigma = blur / 2;
        if (_scopes + 3 >= MaxScopes)
        {
            return;
        }

        RectF reach = g.Border;
        double margin = Math.Abs(s.OffsetX) + Math.Abs(s.OffsetY) + Math.Abs(s.Spread) + (3 * sigma) + 64;
        int pushed = 0;
        if (!s.Inset)
        {
            _shA.Clear();
            AddBigRect(_shA, in reach, margin);
            EdgePath(f, in g, EdgeKind.Border, 0, 0, 0, _shA);
            _list.PushClipPath(Id2(f, PartShapeKnock, index), _shA, FillRule.EvenOdd);
            pushed++;
        }
        else
        {
            _shA.Clear();
            EdgePath(f, in g, EdgeKind.Padding, 0, 0, 0, _shA);
            _list.PushClipPath(Id2(f, PartShapeKnock, 0x100 | index), _shA);
            pushed++;
        }

        _scopes += pushed;
        bool filtered = sigma > 0;
        if (filtered)
        {
            Span<FilterOp> ops = [new FilterOp(FilterOpKind.Blur, (float)sigma)];
            _list.PushFilter(Id2(f, PartShapeBlur, index), ops);
            _scopes++;
        }

        _shB.Clear();
        if (!s.Inset)
        {
            EdgePath(f, in g, EdgeKind.Border, -s.Spread, s.OffsetX, s.OffsetY, _shB);
            _list.FillPath(Id2(f, PartShapeFill, index), _shB, color);
        }
        else
        {
            AddBigRect(_shB, in reach, margin);
            EdgePath(f, in g, EdgeKind.Padding, s.Spread, s.OffsetX, s.OffsetY, _shB);
            _list.FillPath(Id2(f, PartShapeFill, 0x100 | index), _shB, color, FillRule.EvenOdd);
        }

        if (filtered)
        {
            _list.PopFilter();
            _scopes--;
        }

        _list.PopClip();
        _scopes -= pushed;
    }

    // The outline ring of a shaped box: from `outer - width` to `outer` outside the border edge.
    private void PaintShapedRing(int f, in BoxGeometry g, int index, double outer, double width, PaintColor color)
    {
        if (color.IsTransparent || !(width > 0))
        {
            return;
        }

        FillShapeRing(f, in g, Id2(f, PartShapeOutline, index), -outer, -(outer - width), color);
    }
}
