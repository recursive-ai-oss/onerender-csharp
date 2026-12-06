using OneRender.Painting;
using OneRender.Style;

namespace OneRender.Layout;

/// <summary>
/// The float area a <c>shape-outside</c> leaves of a float's margin box (CSS Shapes 1 §1.3, §3, §5): for each thin horizontal row of the
/// margin box, the leftmost and rightmost x the shape (grown by <c>shape-margin</c>) reaches, in the margin box's own coordinates.
/// A line box that meets the float asks for the extent over its band and keeps clear of it on the float's side.
/// </summary>
/// <remarks>
/// Rows are a power-of-two fraction of a pixel, so band edges that sit on whole or half pixels fall exactly on row boundaries. A row
/// holds the extremes over its whole height, which errs outward by less than one row. Instances are pooled by the layout engine.
/// </remarks>
internal sealed class FloatShape
{
    internal double[] Min = new double[64];
    internal double[] Max = new double[64];
    internal int Rows;
    internal double RowHeight = 1;
    internal double Width;
    internal double Height;

    /// <summary>
    /// The extent of the float area over the band [<paramref name="y0"/>, <paramref name="y1"/>) in margin-box coordinates; a band of height 0
    /// is the single line at <paramref name="y0"/>. The extent is clipped to the margin box (§3: a shape only ever reduces the float area).
    /// </summary>
    /// <returns>False when the float area does not meet the band.</returns>
    public bool Extent(double y0, double y1, out double lo, out double hi)
    {
        lo = double.PositiveInfinity;
        hi = double.NegativeInfinity;
        if (Rows == 0)
        {
            return false;
        }

        int r0, r1;
        if (y1 > y0)
        {
            double ya = Math.Max(y0, 0), yb = Math.Min(y1, Height);
            if (!(yb > ya))
            {
                return false;
            }

            r0 = (int)Math.Floor(ya / RowHeight);
            r1 = (int)Math.Ceiling(yb / RowHeight) - 1;
        }
        else
        {
            if (!(y0 >= 0 && y0 < Height))
            {
                return false;
            }

            r0 = r1 = (int)Math.Floor(y0 / RowHeight);
        }

        if (r0 < 0)
        {
            r0 = 0;
        }

        if (r1 > Rows - 1)
        {
            r1 = Rows - 1;
        }

        for (int r = r0; r <= r1; r++)
        {
            if (Min[r] < lo)
            {
                lo = Min[r];
            }

            if (Max[r] > hi)
            {
                hi = Max[r];
            }
        }

        if (lo > hi)
        {
            return false;
        }

        lo = Math.Max(lo, 0);
        hi = Math.Min(hi, Width);
        return lo <= hi;
    }

    /// <summary>The first row boundary after <paramref name="y"/> (margin-box coordinates): where the extent may next change.</summary>
    public double NextBoundary(double y) => (Math.Floor(Math.Max(y, 0) / RowHeight) + 1) * RowHeight;

    internal void Size(int rows)
    {
        if (Min.Length < rows)
        {
            int n = Math.Max(rows, Min.Length * 2);
            Min = new double[n];
            Max = new double[n];
        }
    }
}

/// <summary>What the shape builder needs to know about a float, in the margin box's coordinates (its top-left corner is the origin).</summary>
internal struct ShapeFrame
{
    public double Mw, Mh;
    public double Bx, By, Bw, Bh;
    public double BorderTop, BorderRight, BorderBottom, BorderLeft;
    public double PadTop, PadRight, PadBottom, PadLeft;
    public double MarginTop, MarginRight, MarginBottom, MarginLeft;
    public Corners Radii;
}

/// <summary>Eight corner radii: the horizontal and vertical radius of each corner, clockwise from the top left.</summary>
internal struct Corners
{
    public double Tlx, Tly, Trx, Try, Brx, Bry, Blx, Bly;

    public readonly bool IsZero => Tlx <= 0 && Tly <= 0 && Trx <= 0 && Try <= 0 && Brx <= 0 && Bry <= 0 && Blx <= 0 && Bly <= 0;

    // Backgrounds 3 §5.5: radii that overlap are scaled down together until no side is over-subscribed.
    public void Fit(double w, double h)
    {
        double f = 1;
        f = Limit(f, w, Tlx + Trx);
        f = Limit(f, w, Blx + Brx);
        f = Limit(f, h, Tly + Bly);
        f = Limit(f, h, Try + Bry);
        if (f < 1)
        {
            Tlx *= f; Tly *= f; Trx *= f; Try *= f; Brx *= f; Bry *= f; Blx *= f; Bly *= f;
        }
    }

    private static double Limit(double f, double side, double sum) => sum > side && sum > 0 ? Math.Min(f, Math.Max(0, side) / sum) : f;

    /// <summary>Takes the inset of each side off the radii that meet it (insetting a box shrinks its corner curves by the same amount).</summary>
    public void Shrink(double top, double right, double bottom, double left)
    {
        Tlx = Math.Max(0, Tlx - left); Tly = Math.Max(0, Tly - top);
        Trx = Math.Max(0, Trx - right); Try = Math.Max(0, Try - top);
        Brx = Math.Max(0, Brx - right); Bry = Math.Max(0, Bry - bottom);
        Blx = Math.Max(0, Blx - left); Bly = Math.Max(0, Bly - bottom);
    }
}

/// <summary>
/// Turns a <c>shape-outside</c> value into a <see cref="FloatShape"/>. Basic shapes become polygons that follow the curves closely, then
/// one pass over the polygon's edges gives each row its extremes; images give each row the extremes of the pixels above the threshold.
/// <c>shape-margin</c> grows every row's extent by the disc of that radius (§6.2) before the shape is clipped to the margin box.
/// </summary>
internal sealed class FloatShapeBuilder
{
    // Hostile input: a float whose shape would need more than this many edges, grid rows or row visits gets no shape (and a diagnostic).
    internal const int MaxEdges = 1 << 16;
    private const int MaxGridRows = 1 << 15;
    private const long MaxWork = 40_000_000;
    private const double MinRow = 0.25;

    private double[] _ex0 = new double[256], _ey0 = new double[256], _ex1 = new double[256], _ey1 = new double[256];
    private int _edges;
    private bool _over;
    private double[] _vx = new double[256], _vy = new double[256];
    private int _vn;
    private double[] _sMin = new double[256], _sMax = new double[256];
    private double[] _sq = new double[256];
    private readonly PathBuffer _path = new();
    private readonly PathBuffer _scratch = new();
    private int _gridRows, _gridTotal, _gridK0;
    private double _gridRow;

    // The frame the float is laid out in: its shape is written in physical terms (left, top), so edges are turned into the frame's axes (CSS Writing Modes 4 §7.1).
    private FlowFrame _frame;
    private double _pw, _ph;

    // ------------------------------------------------------------------ basic shapes and boxes

    /// <summary>
    /// Builds the shape of a basic shape or box value. <paramref name="f"/> is in physical terms (its width is the page's width); the rows
    /// come out in the axes of <paramref name="frame"/>. False when the shape needs more than the bounds allow.
    /// </summary>
    public bool Build(FloatShape dst, ClipPathSpec outline, in ShapeFrame f, double shapeMargin, FlowFrame frame)
    {
        _edges = 0;
        _over = false;
        _vn = 0;
        _frame = frame;
        _pw = f.Mw;
        _ph = f.Mh;
        ReferenceBox(outline.Box, in f, out double x, out double y, out double w, out double h, out Corners c);
        if (outline.Kind == ClipPathKind.Box)
        {
            AddRoundedRect(x, y, w, h, in c);
        }
        else
        {
            switch (outline.Shape)
            {
                case ShapeKind.Inset:
                case ShapeKind.Rect:
                case ShapeKind.Xywh:
                    AddInsetLike(outline, x, y, w, h);
                    break;
                case ShapeKind.Circle:
                case ShapeKind.Ellipse:
                    AddRadial(outline, x, y, w, h);
                    break;
                case ShapeKind.Polygon:
                    _path.Clear();
                    Painter.BuildPolygon(outline, new RectF((float)x, (float)y, (float)w, (float)h), _path);
                    FlattenPath();
                    break;
                default:
                    _path.Clear();
                    if (outline.Shape == ShapeKind.ShapeFunction)
                    {
                        Painter.BuildShapeFunction(outline, new RectF((float)x, (float)y, (float)w, (float)h), _scratch, _path);
                    }
                    else if (outline.UsedPathData is null || !PathDataParser.Parse(outline.UsedPathData, _path, (float)x, (float)y, out _))
                    {
                        _path.Clear();
                    }

                    FlattenPath();
                    break;
            }
        }

        if (_over)
        {
            return false;
        }

        return frame == FlowFrame.HorizontalTb ? RasterizeEdges(dst, f.Mw, f.Mh, shapeMargin) : RasterizeEdges(dst, f.Mh, f.Mw, shapeMargin);
    }

    // CSS Shapes 1 §5: each shape-box is the border box inset by a signed amount, and its curves follow the border radii adjusted by that inset.
    private static void ReferenceBox(GeometryBox box, in ShapeFrame f, out double x, out double y, out double w, out double h, out Corners c)
    {
        c = f.Radii;
        switch (box)
        {
            case GeometryBox.MarginBox:
                x = 0;
                y = 0;
                w = f.Mw;
                h = f.Mh;
                // Backgrounds 3 §5.2 (outer curvature): a rounded corner grows with the margin on its sides; a square one stays square.
                c.Tlx = Grow(c.Tlx, f.MarginLeft); c.Tly = Grow(c.Tly, f.MarginTop);
                c.Trx = Grow(c.Trx, f.MarginRight); c.Try = Grow(c.Try, f.MarginTop);
                c.Brx = Grow(c.Brx, f.MarginRight); c.Bry = Grow(c.Bry, f.MarginBottom);
                c.Blx = Grow(c.Blx, f.MarginLeft); c.Bly = Grow(c.Bly, f.MarginBottom);
                break;
            case GeometryBox.PaddingBox:
                x = f.Bx + f.BorderLeft;
                y = f.By + f.BorderTop;
                w = f.Bw - f.BorderLeft - f.BorderRight;
                h = f.Bh - f.BorderTop - f.BorderBottom;
                c.Shrink(f.BorderTop, f.BorderRight, f.BorderBottom, f.BorderLeft);
                break;
            case GeometryBox.ContentBox:
            case GeometryBox.FillBox:
                x = f.Bx + f.BorderLeft + f.PadLeft;
                y = f.By + f.BorderTop + f.PadTop;
                w = f.Bw - f.BorderLeft - f.BorderRight - f.PadLeft - f.PadRight;
                h = f.Bh - f.BorderTop - f.BorderBottom - f.PadTop - f.PadBottom;
                c.Shrink(f.BorderTop + f.PadTop, f.BorderRight + f.PadRight, f.BorderBottom + f.PadBottom, f.BorderLeft + f.PadLeft);
                break;
            case GeometryBox.HalfBorderBox:
                x = f.Bx + (f.BorderLeft / 2);
                y = f.By + (f.BorderTop / 2);
                w = f.Bw - ((f.BorderLeft + f.BorderRight) / 2);
                h = f.Bh - ((f.BorderTop + f.BorderBottom) / 2);
                c.Shrink(f.BorderTop / 2, f.BorderRight / 2, f.BorderBottom / 2, f.BorderLeft / 2);
                break;
            default:
                x = f.Bx;
                y = f.By;
                w = f.Bw;
                h = f.Bh;
                break;
        }

        w = Math.Max(0, w);
        h = Math.Max(0, h);
        c.Fit(w, h);
    }

    // The radius of a margin box corner: the border radius plus the margin, eased when the margin is the larger of the two so a small curve
    // does not turn into a large one at once (Backgrounds 3 §5.2: r + m·(1 + (r/m − 1)³) below a ratio of 1).
    private static double Grow(double r, double m)
    {
        if (!(r > 0))
        {
            return 0;
        }

        m = Math.Max(0, m);
        if (m <= 0)
        {
            return r;
        }

        double ratio = r / m;
        return ratio >= 1 ? r + m : r + (m * (1 + Math.Pow(ratio - 1, 3)));
    }

    private void AddInsetLike(ClipPathSpec cp, double x, double y, double w, double h)
    {
        double bx, by, bw, bh;
        if (cp.Shape == ShapeKind.Inset)
        {
            double t = cp.Lengths[0].ResolveOr(h, 0), r = cp.Lengths[1].ResolveOr(w, 0), b = cp.Lengths[2].ResolveOr(h, 0), l = cp.Lengths[3].ResolveOr(w, 0);
            // §3.1.1: insets that add up to more than the box are reduced in proportion (Backgrounds 3 §4.5).
            if (l + r > w && l + r > 0)
            {
                double k = w / (l + r);
                l *= k;
                r *= k;
            }

            if (t + b > h && t + b > 0)
            {
                double k = h / (t + b);
                t *= k;
                b *= k;
            }

            bx = x + l;
            by = y + t;
            bw = Math.Max(0, w - l - r);
            bh = Math.Max(0, h - t - b);
        }
        else if (cp.Shape == ShapeKind.Rect)
        {
            double t = cp.Lengths[0].IsAuto ? 0 : cp.Lengths[0].ResolveOr(h, 0), l = cp.Lengths[3].IsAuto ? 0 : cp.Lengths[3].ResolveOr(w, 0);
            double r = cp.Lengths[1].IsAuto ? w : cp.Lengths[1].ResolveOr(w, 0), b = cp.Lengths[2].IsAuto ? h : cp.Lengths[2].ResolveOr(h, 0);
            r = Math.Max(r, l);
            b = Math.Max(b, t);
            bx = x + l;
            by = y + t;
            bw = r - l;
            bh = b - t;
        }
        else
        {
            bx = x + cp.Lengths[0].ResolveOr(w, 0);
            by = y + cp.Lengths[1].ResolveOr(h, 0);
            bw = Math.Max(0, cp.Lengths[2].ResolveOr(w, 0));
            bh = Math.Max(0, cp.Lengths[3].ResolveOr(h, 0));
        }

        var c = new Corners();
        if (cp.Radii.Length == 8)
        {
            Length[] q = cp.Radii;
            c = new Corners
            {
                Tlx = q[0].ResolveOr(w, 0), Tly = q[1].ResolveOr(h, 0), Trx = q[2].ResolveOr(w, 0), Try = q[3].ResolveOr(h, 0),
                Brx = q[4].ResolveOr(w, 0), Bry = q[5].ResolveOr(h, 0), Blx = q[6].ResolveOr(w, 0), Bly = q[7].ResolveOr(h, 0),
            };
            c.Fit(bw, bh);
        }

        // A box with no area is still a line (§3.1.1, Example 3): its edges stay in the shape.
        AddRoundedRect(bx, by, bw, bh, in c);
    }

    private void AddRadial(ClipPathSpec cp, double x, double y, double w, double h)
    {
        double cx = x + cp.Center.X.Resolve(w), cy = y + cp.Center.Y.Resolve(h);
        double dl = cx - x, dr = x + w - cx, dt = cy - y, db = y + h - cy;
        double rx, ry;
        if (cp.Shape == ShapeKind.Circle)
        {
            rx = ry = cp.RadiusKeyX == 0
                ? cp.Lengths[0].ResolveOr(Math.Sqrt((w * w) + (h * h)) / Math.Sqrt(2), 0)
                : Painter.RadialKeyword(cp.RadiusKeyX, dl, dr, dt, db, 2);
        }
        else
        {
            rx = cp.RadiusKeyX == 0 ? cp.Lengths[0].ResolveOr(w, 0) : Painter.RadialKeyword(cp.RadiusKeyX, dl, dr, dt, db, 0);
            ry = cp.RadiusKeyY == 0 ? cp.Lengths[1].ResolveOr(h, 0) : Painter.RadialKeyword(cp.RadiusKeyY, dl, dr, dt, db, 1);
        }

        if (!(rx > 0) || !(ry > 0) || !double.IsFinite(rx) || !double.IsFinite(ry) || !double.IsFinite(cx) || !double.IsFinite(cy))
        {
            return;
        }

        // The number of vertices keeps the chord's distance from the arc under about 0.02 px, in multiples of four so the four extreme points are vertices.
        int n = (int)Math.Min(2048, Math.Ceiling(Math.Sqrt(Math.Max(rx, ry)) * 12 / 4) * 4);
        n = Math.Max(32, n);
        for (int i = 0; i < n; i++)
        {
            double a = 2 * Math.PI * i / n;
            double ca = Math.Cos(a), sa = Math.Sin(a);
            if (i % (n / 4) == 0)
            {
                // Exact extremes: the cosine of a quarter turn is not exactly zero.
                int q = i / (n / 4);
                ca = q == 0 ? 1 : q == 2 ? -1 : 0;
                sa = q == 1 ? 1 : q == 3 ? -1 : 0;
            }

            Vertex(cx + (rx * ca), cy + (ry * sa));
        }

        EndSubpath();
    }

    private void AddRoundedRect(double x, double y, double w, double h, in Corners c)
    {
        if (c.IsZero)
        {
            Vertex(x, y);
            Vertex(x + w, y);
            Vertex(x + w, y + h);
            Vertex(x, y + h);
            EndSubpath();
            return;
        }

        Arc(x + w - c.Trx, y + c.Try, c.Trx, c.Try, -Math.PI / 2, 0, x + w, y);
        Arc(x + w - c.Brx, y + h - c.Bry, c.Brx, c.Bry, 0, Math.PI / 2, x + w, y + h);
        Arc(x + c.Blx, y + h - c.Bly, c.Blx, c.Bly, Math.PI / 2, Math.PI, x, y + h);
        Arc(x + c.Tlx, y + c.Tly, c.Tlx, c.Tly, Math.PI, 3 * Math.PI / 2, x, y);
        EndSubpath();
    }

    // A quarter of a corner: from angle a0 to a1 on the ellipse centered at (cx, cy); a square corner is the one point (px, py).
    private void Arc(double cx, double cy, double rx, double ry, double a0, double a1, double px, double py)
    {
        if (!(rx > 0) || !(ry > 0))
        {
            Vertex(px, py);
            return;
        }

        int n = (int)Math.Clamp(Math.Ceiling(Math.Max(rx, ry) / 2.5), 3, 256);
        for (int i = 0; i <= n; i++)
        {
            double a = a0 + ((a1 - a0) * i / n);
            double ca = i == 0 ? Math.Cos(a0) : i == n ? Math.Cos(a1) : Math.Cos(a);
            double sa = i == 0 ? Math.Sin(a0) : i == n ? Math.Sin(a1) : Math.Sin(a);
            Vertex(cx + (rx * Round(ca)), cy + (ry * Round(sa)));
        }
    }

    private static double Round(double v) => Math.Abs(v) < 1e-12 ? 0 : v;

    // ------------------------------------------------------------------ polylines and edges

    private void Vertex(double x, double y)
    {
        if (_vn == _vx.Length)
        {
            if (_vn >= MaxEdges)
            {
                _over = true;
                return;
            }

            Array.Resize(ref _vx, _vn * 2);
            Array.Resize(ref _vy, _vn * 2);
        }

        _vx[_vn] = x;
        _vy[_vn] = y;
        _vn++;
    }

    // Closes the figure being collected (a figure of one point has no edges) and turns its sides into edges.
    private void EndSubpath()
    {
        int n = _vn;
        _vn = 0;
        if (n < 2 || _over)
        {
            return;
        }

        for (int i = 0; i < n; i++)
        {
            int j = i + 1 == n ? 0 : i + 1;
            AddEdge(_vx[i], _vy[i], _vx[j], _vy[j]);
        }
    }

    private void AddEdge(double x0, double y0, double x1, double y1)
    {
        if (!double.IsFinite(x0) || !double.IsFinite(y0) || !double.IsFinite(x1) || !double.IsFinite(y1))
        {
            return;
        }

        switch (_frame)
        {
            case FlowFrame.VerticalRl:
                (x0, y0) = (y0, _pw - x0);
                (x1, y1) = (y1, _pw - x1);
                break;
            case FlowFrame.VerticalLr:
                (x0, y0) = (y0, x0);
                (x1, y1) = (y1, x1);
                break;
            case FlowFrame.SidewaysLr:
                (x0, y0) = (_ph - y0, x0);
                (x1, y1) = (_ph - y1, x1);
                break;
        }

        if (_edges == _ex0.Length)
        {
            if (_edges >= MaxEdges)
            {
                _over = true;
                return;
            }

            int n = _edges * 2;
            Array.Resize(ref _ex0, n);
            Array.Resize(ref _ey0, n);
            Array.Resize(ref _ex1, n);
            Array.Resize(ref _ey1, n);
        }

        _ex0[_edges] = x0;
        _ey0[_edges] = y0;
        _ex1[_edges] = x1;
        _ey1[_edges] = y1;
        _edges++;
    }

    // A path's curves become short chords: about one every four pixels of control polygon, between 4 and 64 pieces.
    private void FlattenPath()
    {
        ReadOnlySpan<byte> verbs = _path.Verbs;
        ReadOnlySpan<float> co = _path.Coords;
        int c = 0;
        double cx = 0, cy = 0;
        _vn = 0;
        for (int i = 0; i < verbs.Length && !_over; i++)
        {
            switch ((PathVerb)verbs[i])
            {
                case PathVerb.Move:
                    EndSubpath();
                    cx = co[c]; cy = co[c + 1]; c += 2;
                    Vertex(cx, cy);
                    break;
                case PathVerb.Line:
                    cx = co[c]; cy = co[c + 1]; c += 2;
                    Vertex(cx, cy);
                    break;
                case PathVerb.Quad:
                {
                    double x1 = co[c], y1 = co[c + 1], x2 = co[c + 2], y2 = co[c + 3];
                    c += 4;
                    int n = Pieces(Dist(cx, cy, x1, y1) + Dist(x1, y1, x2, y2));
                    for (int k = 1; k <= n; k++)
                    {
                        double t = (double)k / n, u = 1 - t;
                        Vertex((u * u * cx) + (2 * u * t * x1) + (t * t * x2), (u * u * cy) + (2 * u * t * y1) + (t * t * y2));
                    }

                    cx = x2; cy = y2;
                    break;
                }

                case PathVerb.Cubic:
                {
                    double x1 = co[c], y1 = co[c + 1], x2 = co[c + 2], y2 = co[c + 3], x3 = co[c + 4], y3 = co[c + 5];
                    c += 6;
                    int n = Pieces(Dist(cx, cy, x1, y1) + Dist(x1, y1, x2, y2) + Dist(x2, y2, x3, y3));
                    for (int k = 1; k <= n; k++)
                    {
                        double t = (double)k / n, u = 1 - t;
                        double a = u * u * u, b = 3 * u * u * t, d = 3 * u * t * t, e = t * t * t;
                        Vertex((a * cx) + (b * x1) + (d * x2) + (e * x3), (a * cy) + (b * y1) + (d * y2) + (e * y3));
                    }

                    cx = x3; cy = y3;
                    break;
                }

                default:
                    // A figure stays one figure until the next move; closing it only adds the edge back to its start.
                    EndSubpath();
                    break;
            }
        }

        EndSubpath();
    }

    private static double Dist(double x0, double y0, double x1, double y1) => Math.Sqrt(((x1 - x0) * (x1 - x0)) + ((y1 - y0) * (y1 - y0)));

    private static int Pieces(double length) => (int)Math.Clamp(Math.Ceiling(length / 4), 4, 64);

    // ------------------------------------------------------------------ rows

    // Chooses the row height: as fine as the bounds allow, never below a quarter pixel. `work` estimates the visits of the later passes.
    private bool PrepareGrid(double mh, double margin, long edgeSpan, bool capsules = false)
    {
        double rh = MinRow;
        while (true)
        {
            int rows = (int)Math.Min(int.MaxValue / 4, Math.Ceiling(mh / rh));
            // With capsules every edge visits the rows its grown outline reaches; without them the grid also holds margin rows on both sides.
            long k0 = margin > 0 && !capsules ? (long)Math.Ceiling(margin / rh) : 0;
            long total = rows + (2 * k0);
            long cost = capsules
                ? rows + (long)((edgeSpan + (2 * margin * _edges)) / rh) + (2 * _edges)
                : total + (rows * ((2 * k0) + 3)) + (edgeSpan == 0 ? 0 : (long)(edgeSpan / rh) + (2 * _edges));
            if (total <= MaxGridRows && cost <= MaxWork)
            {
                _gridRows = rows;
                _gridTotal = (int)total;
                _gridK0 = (int)k0;
                _gridRow = rh;
                return true;
            }

            rh *= 2;
            if (rh > 1 << 20)
            {
                return false;
            }
        }
    }

    private bool RasterizeEdges(FloatShape dst, double mw, double mh, double margin)
    {
        dst.Rows = 0;
        dst.Width = mw;
        dst.Height = mh;
        if (!(mh > 0) || !(mw > 0) || _edges == 0)
        {
            return true;
        }

        if (!double.IsFinite(margin) || margin < 0)
        {
            margin = 0;
        }

        double span = 0;
        for (int e = 0; e < _edges; e++)
        {
            span += Math.Abs(_ey1[e] - _ey0[e]);
            if (span > 1e12)
            {
                return false;
            }
        }

        if (!PrepareGrid(mh, margin, (long)Math.Min(span, 1e12), margin > 0))
        {
            return false;
        }

        if (margin > 0)
        {
            Grow(dst, margin);
            return true;
        }

        int total = _gridTotal, k0 = _gridK0;
        double rh = _gridRow, top = -k0 * rh;
        EnsureSource(total);
        for (int i = 0; i < total; i++)
        {
            _sMin[i] = double.PositiveInfinity;
            _sMax[i] = double.NegativeInfinity;
        }

        for (int e = 0; e < _edges; e++)
        {
            double x0 = _ex0[e], y0 = _ey0[e], x1 = _ex1[e], y1 = _ey1[e];
            if (y0 > y1)
            {
                (x0, x1) = (x1, x0);
                (y0, y1) = (y1, y0);
            }

            if (y1 == y0)
            {
                // A horizontal edge bounds no rows by itself: a shape that is only a horizontal line has no area, so it changes no line (§3, Example 3)
                // until shape-margin grows it into one.
                if (margin > 0)
                {
                    int j = (int)Math.Floor((y0 - top) / rh);
                    if (j >= 0 && j < total)
                    {
                        Touch(j, Math.Min(x0, x1), Math.Max(x0, x1));
                    }
                }

                continue;
            }

            if (y1 <= top || y0 >= top + (total * rh))
            {
                continue;
            }

            double slope = (x1 - x0) / (y1 - y0);
            int j0 = Math.Max(0, (int)Math.Floor((y0 - top) / rh));
            int j1 = Math.Min(total - 1, Math.Max(j0, (int)Math.Ceiling((y1 - top) / rh) - 1));
            for (int j = j0; j <= j1; j++)
            {
                double ya = Math.Max(y0, top + (j * rh)), yb = Math.Min(y1, top + ((j + 1) * rh));
                double xa = x0 + ((ya - y0) * slope), xb = x0 + ((yb - y0) * slope);
                Touch(j, Math.Min(xa, xb), Math.Max(xa, xb));
            }
        }

        Finish(dst, margin);
        return true;
    }

    // shape-margin on an outline (§6.2): each edge grows into a capsule, the set of points within the margin of it, and every row takes the
    // extremes of the capsules that reach it. Touching a row without entering it is not reaching it, so a margin grown to tangency changes nothing.
    private void Grow(FloatShape dst, double margin)
    {
        int rows = _gridRows;
        double rh = _gridRow;
        dst.Rows = rows;
        dst.RowHeight = rh;
        dst.Size(rows);
        for (int j = 0; j < rows; j++)
        {
            dst.Min[j] = double.PositiveInfinity;
            dst.Max[j] = double.NegativeInfinity;
        }

        double mh = rows * rh;
        for (int e = 0; e < _edges; e++)
        {
            double x0 = _ex0[e], y0 = _ey0[e], x1 = _ex1[e], y1 = _ey1[e];
            double lo = Math.Min(y0, y1) - margin, hi = Math.Max(y0, y1) + margin;
            if (hi <= 0 || lo >= mh)
            {
                continue;
            }

            int j0 = Math.Max(0, (int)Math.Floor(lo / rh)), j1 = Math.Min(rows - 1, (int)Math.Ceiling(hi / rh) - 1);
            for (int j = j0; j <= j1; j++)
            {
                double ya = j * rh, yb = ya + rh;
                double right = CapsuleMax(x0, y0, x1, y1, margin, ya, yb);
                if (right > dst.Max[j])
                {
                    dst.Max[j] = right;
                }

                double left = -CapsuleMax(-x0, y0, -x1, y1, margin, ya, yb);
                if (left < dst.Min[j])
                {
                    dst.Min[j] = left;
                }
            }
        }
    }

    // The greatest x of the points within `m` of the segment that lie in the strip ya < y < yb (negative infinity when none do). Along the
    // segment the reach x + sqrt(m² − d²), d being the vertical distance from the strip, is concave, so its maximum is at an end of the
    // segment, where the segment enters or leaves the strip, or where its slope cancels the disc's.
    private static double CapsuleMax(double x0, double y0, double x1, double y1, double m, double ya, double yb)
    {
        double best = double.NegativeInfinity;
        double dys = y1 - y0, dxs = x1 - x0;
        Span<double> ts = stackalloc double[6];
        int n = 0;
        ts[n++] = 0;
        ts[n++] = 1;
        if (dys != 0)
        {
            double ta = (ya - y0) / dys, tb = (yb - y0) / dys;
            if (ta > 0 && ta < 1)
            {
                ts[n++] = ta;
            }

            if (tb > 0 && tb < 1)
            {
                ts[n++] = tb;
            }

            // Above the strip the distance is ya − y; below it, y − yb. In each the best point sits where the disc's edge is as steep as the segment.
            double c1 = dxs / -dys;
            if (c1 > 0)
            {
                double t = (ya - (m * c1 / Math.Sqrt(1 + (c1 * c1))) - y0) / dys;
                if (t > 0 && t < 1)
                {
                    ts[n++] = t;
                }
            }

            double c2 = dxs / dys;
            if (c2 > 0)
            {
                double t = (yb + (m * c2 / Math.Sqrt(1 + (c2 * c2))) - y0) / dys;
                if (t > 0 && t < 1)
                {
                    ts[n++] = t;
                }
            }
        }

        for (int i = 0; i < n; i++)
        {
            double y = y0 + (ts[i] * dys);
            double d = y < ya ? ya - y : y > yb ? y - yb : 0;
            if (d < m)
            {
                double v = x0 + (ts[i] * dxs) + Math.Sqrt((m * m) - (d * d));
                if (v > best)
                {
                    best = v;
                }
            }
        }

        return best;
    }

    private void EnsureSource(int total)
    {
        if (_sMin.Length < total)
        {
            int n = Math.Max(total, _sMin.Length * 2);
            _sMin = new double[n];
            _sMax = new double[n];
        }
    }

    private void Touch(int j, double lo, double hi)
    {
        if (lo < _sMin[j])
        {
            _sMin[j] = lo;
        }

        if (hi > _sMax[j])
        {
            _sMax[j] = hi;
        }
    }

    // Copies the source rows that cover the margin box to `dst`, growing every row by the shape margin on the way: a row reaches as far as
    // the nearest rows' extremes plus the width of the disc at their distance (§6.2).
    private void Finish(FloatShape dst, double margin)
    {
        int rows = _gridRows, k0 = _gridK0;
        double rh = _gridRow;
        dst.Rows = rows;
        dst.RowHeight = rh;
        dst.Size(rows);
        if (!(margin > 0))
        {
            for (int j = 0; j < rows; j++)
            {
                dst.Min[j] = _sMin[j + k0];
                dst.Max[j] = _sMax[j + k0];
            }

            return;
        }

        int reach = (int)Math.Ceiling(margin / rh) + 1;
        if (_sq.Length < reach + 1)
        {
            _sq = new double[reach + 1];
        }

        for (int g = 0; g <= reach; g++)
        {
            double d = g * rh;
            _sq[g] = d < margin ? Math.Sqrt((margin * margin) - (d * d)) : double.NaN;
        }

        for (int j = 0; j < rows; j++)
        {
            double lo = double.PositiveInfinity, hi = double.NegativeInfinity;
            int center = j + k0;
            int from = Math.Max(0, center - reach), to = Math.Min(_gridTotal - 1, center + reach);
            for (int i = from; i <= to; i++)
            {
                double mx = _sMax[i];
                if (mx == double.NegativeInfinity)
                {
                    continue;
                }

                int delta = i - center;
                int gap = Math.Max(0, Math.Abs(delta) - 1);
                double s = _sq[gap];
                if (double.IsNaN(s))
                {
                    continue;
                }

                if (mx + s > hi)
                {
                    hi = mx + s;
                }

                if (_sMin[i] - s < lo)
                {
                    lo = _sMin[i] - s;
                }
            }

            dst.Min[j] = lo;
            dst.Max[j] = hi;
        }
    }

    // ------------------------------------------------------------------ images

    /// <summary>
    /// Builds the shape of an image's alpha channel: the pixels above <paramref name="threshold"/>, with the image sized to the content box
    /// like a replaced element's (§5, "Shapes from Image"). <paramref name="alpha"/> holds <paramref name="aw"/> × <paramref name="ah"/> alpha bytes.
    /// </summary>
    public bool BuildImage(FloatShape dst, ReadOnlySpan<byte> alpha, int aw, int ah, double threshold, double cx, double cy, double cw, double ch, double mw, double mh, double margin)
    {
        dst.Rows = 0;
        dst.Width = mw;
        dst.Height = mh;
        if (aw <= 0 || ah <= 0 || alpha.Length < (long)aw * ah || !(cw > 0) || !(ch > 0) || !(mh > 0) || !(mw > 0))
        {
            return true;
        }

        if (!double.IsFinite(margin) || margin < 0)
        {
            margin = 0;
        }

        if (!PrepareGrid(mh, margin, 0))
        {
            return false;
        }

        int total = _gridTotal, k0 = _gridK0;
        double rh = _gridRow, top = -k0 * rh;
        EnsureSource(total);
        for (int i = 0; i < total; i++)
        {
            _sMin[i] = double.PositiveInfinity;
            _sMax[i] = double.NegativeInfinity;
        }

        // "Greater than the threshold": a threshold of 1 selects nothing, and 0 selects every pixel with any opacity.
        int limit = (int)Math.Floor(Math.Clamp(threshold, 0, 1) * 255 + 1e-9);
        double sx = cw / aw, sy = ch / ah;
        for (int iy = 0; iy < ah; iy++)
        {
            ReadOnlySpan<byte> row = alpha.Slice(iy * aw, aw);
            int first = -1, last = -1;
            for (int ix = 0; ix < aw; ix++)
            {
                if (row[ix] > limit)
                {
                    first = ix;
                    break;
                }
            }

            if (first < 0)
            {
                continue;
            }

            for (int ix = aw - 1; ix >= first; ix--)
            {
                if (row[ix] > limit)
                {
                    last = ix;
                    break;
                }
            }

            double lo = cx + (first * sx), hi = cx + ((last + 1) * sx);
            double ya = cy + (iy * sy), yb = cy + ((iy + 1) * sy);
            if (yb <= top || ya >= top + (total * rh))
            {
                continue;
            }

            int j0 = Math.Max(0, (int)Math.Floor((ya - top) / rh));
            int j1 = Math.Min(total - 1, Math.Max(j0, (int)Math.Ceiling((yb - top) / rh) - 1));
            for (int j = j0; j <= j1; j++)
            {
                Touch(j, lo, hi);
            }
        }

        Finish(dst, margin);
        return true;
    }
}
