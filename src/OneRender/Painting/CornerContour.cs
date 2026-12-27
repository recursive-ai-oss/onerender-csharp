namespace OneRender.Painting;

/// <summary>
/// The superellipse parameters of the four corners (CSS Borders 4 §3.7): 1 is <c>round</c>, 2 <c>squircle</c>, 0 <c>bevel</c>, -1 <c>scoop</c>,
/// positive infinity <c>square</c> and negative infinity <c>notch</c>.
/// </summary>
internal readonly record struct CornerKs(double TopLeft, double TopRight, double BottomRight, double BottomLeft)
{
    /// <summary>Every corner round, the initial value.</summary>
    public static CornerKs Round => new(1, 1, 1, 1);

    /// <summary>True when every corner is round, which the rounded-rectangle items draw exactly.</summary>
    public bool IsRound => TopLeft == 1 && TopRight == 1 && BottomRight == 1 && BottomLeft == 1;

    /// <summary>True when some corner is concave (negative parameter).</summary>
    public bool AnyConcave => TopLeft < 0 || TopRight < 0 || BottomRight < 0 || BottomLeft < 0;
}

/// <summary>
/// The contour of a box with shaped corners, built the way CSS Borders 4 §3.9.4.2 describes ("compute the border contour path"): the
/// target rectangle is the border box moved inward by the given insets, and each corner is replaced by its superellipse arc, offset
/// from the outer contour by the insets. A negative inset gives an outset contour (box-shadow spread, overflow-clip-margin, outline).
/// The arcs are flattened to short straight segments so every backend draws them identically.
/// </summary>
internal static class CornerContour
{
    // Segments per corner arc. A corner is a quarter turn, so 32 segments keep a 1000 px radius within a few thousandths of a pixel.
    private const int Segments = 32;

    // Working lists, reused so drawing a contour allocates nothing once they have grown.
    private sealed class Scratch
    {
        public readonly List<V> Corner = new(Segments + 8);
        public readonly List<V> Figure = new(4 * (Segments + 8));
        public readonly List<V> Loop = new(4 * (Segments + 8));
    }

    [ThreadStatic]
    private static Scratch? t_scratch;

    private static Scratch Work => t_scratch ??= new Scratch();

    private readonly record struct V(double X, double Y)
    {
        public static V operator +(V a, V b) => new(a.X + b.X, a.Y + b.Y);

        public static V operator -(V a, V b) => new(a.X - b.X, a.Y - b.Y);

        public static V operator *(V a, double k) => new(a.X * k, a.Y * k);

        public double Dot(V o) => (X * o.X) + (Y * o.Y);

        public V Normalized()
        {
            double l = Math.Sqrt((X * X) + (Y * Y));
            return l == 0 ? this : new V(X / l, Y / l);
        }

        // §3.9.4.1: the perpendicular of v is (-v[1], v[0]).
        public V Perp() => new(-Y, X);
    }

    /// <summary>
    /// §3.9.6 "normalized superellipse half corner": where the arc crosses the diagonal, as a fraction of the corner box; 0 for
    /// negative infinity and 1 for infinity.
    /// </summary>
    /// <param name="k">The superellipse parameter.</param>
    /// <returns>A number from 0 to 1.</returns>
    internal static double HalfCorner(double k)
    {
        if (double.IsNegativeInfinity(k))
        {
            return 0;
        }

        if (double.IsPositiveInfinity(k))
        {
            return 1;
        }

        double n = Math.Pow(2, Math.Abs(k));
        double convex = Math.Pow(0.5, 1 / n);
        return k < 0 ? 1 - convex : convex;
    }

    // Backgrounds 3 §3 "adjusted radius dimension": a small rounded corner with a big outset does not become disproportionately round.
    internal static double AdjustedDimension(double coverage, double radius, double outset)
    {
        if (radius > outset || coverage > 1 || !(outset > 0))
        {
            return radius + outset;
        }

        double ratio = radius / outset;
        double r1 = 1 - ratio;
        double c3 = coverage * coverage * coverage;
        return radius + (outset * (1 - (r1 * r1 * r1 * (1 - c3))));
    }

    // §3.9.4.2 "adjustedInset": how far the corner's arc moves along each axis when the edge moves by (insetX, insetY).
    private static void AdjustedInset(double rw, double rh, double insetX, double insetY, double w, double h, out double ax, out double ay)
    {
        double coverage = w > 0 && h > 0 ? 2 * Math.Min(rw / w, rh / h) : 0;
        ax = rw - AdjustedDimension(coverage, rw, -insetX);
        ay = rh - AdjustedDimension(coverage, rh, -insetY);
    }

    /// <summary>
    /// Appends the contour of the box at (<paramref name="x"/>, <paramref name="y"/>) of size <paramref name="w"/> × <paramref name="h"/>,
    /// moved inward by the four insets, as one closed figure running clockwise.
    /// </summary>
    /// <param name="dst">The path to append to.</param>
    /// <param name="x">Left edge of the border box.</param>
    /// <param name="y">Top edge of the border box.</param>
    /// <param name="w">Width of the border box.</param>
    /// <param name="h">Height of the border box.</param>
    /// <param name="radii">The used border radii of the border box (already constrained).</param>
    /// <param name="ks">The corner shapes.</param>
    /// <param name="top">Inset of the top edge, positive inward.</param>
    /// <param name="right">Inset of the right edge.</param>
    /// <param name="bottom">Inset of the bottom edge.</param>
    /// <param name="left">Inset of the left edge.</param>
    /// <param name="dx">Added to every x.</param>
    /// <param name="dy">Added to every y.</param>
    /// <param name="startAtTopEdge">Start the figure where the top edge begins (clockwise from there), as a motion path does.</param>
    public static void Append(PathBuffer dst, double x, double y, double w, double h, in CornerRadii radii, in CornerKs ks, double top, double right, double bottom, double left, double dx = 0, double dy = 0, bool startAtTopEdge = false)
    {
        int concave = (ks.TopLeft < 0 ? 1 : 0) + (ks.TopRight < 0 ? 1 : 0) + (ks.BottomRight < 0 ? 1 : 0) + (ks.BottomLeft < 0 ? 1 : 0);
        if ((top > 0 || right > 0 || bottom > 0 || left > 0) && concave >= 3 && !startAtTopEdge)
        {
            AppendResolved(dst, x, y, w, h, in radii, in ks, top, right, bottom, left, dx, dy);
            return;
        }

        Scratch work = Work;
        work.Figure.Clear();
        Span<int> unused = stackalloc int[8];
        Trace(work.Figure, x, y, w, h, in radii, in ks, top, right, bottom, left, unused);
        if ((top > 0 || right > 0 || bottom > 0 || left > 0) && (ks.TopLeft < 0 || ks.TopRight < 0 || ks.BottomRight < 0 || ks.BottomLeft < 0))
        {
            RemoveReversedLoops(work.Figure, work.Loop);
        }

        List<V> fig = work.Figure;
        if (startAtTopEdge && fig.Count > 1)
        {
            // A coord-box motion path starts where the top edge begins, which is the end of the top-left corner (the last point).
            V last = fig[fig.Count - 1];
            fig.RemoveAt(fig.Count - 1);
            fig.Insert(0, last);
        }

        for (int i = 0; i < fig.Count; i++)
        {
            float px = Clamp(fig[i].X + dx), py = Clamp(fig[i].Y + dy);
            if (i == 0)
            {
                dst.MoveTo(px, py);
            }
            else
            {
                dst.LineTo(px, py);
            }
        }

        dst.Close();
    }

    // The contour as the corners trace it, clockwise from the top right: each corner's arc (or the corner point itself) in turn. `ranges` receives
    // the first point and the end of each corner's points, in the order top-right, bottom-right, bottom-left, top-left (two numbers each).
    private static void Trace(List<V> figure, double x, double y, double w, double h, in CornerRadii radii, in CornerKs ks, double top, double right, double bottom, double left, Span<int> ranges)
    {
        double tx = x + left, ty = y + top, rx = x + w - right, by = y + h - bottom;
        var sink = new Sink(figure);
        var rect = new Bounds(tx, ty, Math.Max(tx, rx), Math.Max(ty, by));
        if (rx < tx)
        {
            rect = new Bounds((tx + rx) / 2, rect.Top, (tx + rx) / 2, rect.Bottom);
        }

        if (by < ty)
        {
            rect = new Bounds(rect.Left, (ty + by) / 2, rect.Right, (ty + by) / 2);
        }

        ranges[0] = figure.Count;
        AdjustedInset(radii.TopRightX, radii.TopRightY, right, top, w, h, out double triW, out double triH);
        Corner(ref sink, in rect, radii.TopRightY, radii.TopRightX, triH, triW, new V(rx, ty), new V(-1, 0), new V(0, 1), ks.TopRight);
        ranges[1] = figure.Count;
        ranges[2] = figure.Count;
        AdjustedInset(radii.BottomRightX, radii.BottomRightY, right, bottom, w, h, out double briW, out double briH);
        Corner(ref sink, in rect, radii.BottomRightX, radii.BottomRightY, briW, briH, new V(rx, by), new V(0, -1), new V(-1, 0), ks.BottomRight);
        ranges[3] = figure.Count;
        ranges[4] = figure.Count;
        AdjustedInset(radii.BottomLeftX, radii.BottomLeftY, left, bottom, w, h, out double bliW, out double bliH);
        Corner(ref sink, in rect, radii.BottomLeftY, radii.BottomLeftX, bliH, bliW, new V(tx, by), new V(1, 0), new V(0, -1), ks.BottomLeft);
        ranges[5] = figure.Count;
        ranges[6] = figure.Count;
        AdjustedInset(radii.TopLeftX, radii.TopLeftY, left, top, w, h, out double tliW, out double tliH);
        Corner(ref sink, in rect, radii.TopLeftX, radii.TopLeftY, tliW, tliH, new V(tx, ty), new V(0, 1), new V(1, 0), ks.TopLeft);
        ranges[7] = figure.Count;
    }

    // CSS Borders 4 section 3.9.4: with three or more concave corners the cut-outs of the inset contour overlap in ways a single traced figure
    // cannot describe, loops of either winding appearing inside the cut-outs. The region is what lies inside the contour of every corner taken
    // alone (that corner shaped, the others square) and the contour of the convex corners together; its boundary is the part of the traced
    // figure that lies inside all of those, cut where the figure crosses itself. Allocates; only boxes with three or more scoops or notches and a
    // border or padding reach it.
    private static void AppendResolved(PathBuffer dst, double x, double y, double w, double h, in CornerRadii radii, in CornerKs ks, double top, double right, double bottom, double left, double dx, double dy)
    {
        double[] k = [ks.TopLeft, ks.TopRight, ks.BottomRight, ks.BottomLeft];
        double inf = double.PositiveInfinity;
        // Region polygons: 0 the convex corners alone, then each concave corner alone.
        var regions = new List<List<V>>();
        var owners = new List<int>(); // which corner (0 top-left, 1 top-right, 2 bottom-right, 3 bottom-left) each region belongs to; -1 for the convex ones
        Span<int> scratchRanges = stackalloc int[8];
        var convexKs = new CornerKs(k[0] < 0 ? inf : k[0], k[1] < 0 ? inf : k[1], k[2] < 0 ? inf : k[2], k[3] < 0 ? inf : k[3]);
        var first = new List<V>();
        Trace(first, x, y, w, h, in radii, in convexKs, top, right, bottom, left, scratchRanges);
        regions.Add(first);
        owners.Add(-1);
        for (int c = 0; c < 4; c++)
        {
            if (!(k[c] < 0))
            {
                continue;
            }

            var only = new CornerKs(c == 0 ? k[0] : inf, c == 1 ? k[1] : inf, c == 2 ? k[2] : inf, c == 3 ? k[3] : inf);
            var poly = new List<V>();
            Trace(poly, x, y, w, h, in radii, in only, top, right, bottom, left, scratchRanges);
            regions.Add(poly);
            owners.Add(c);
        }

        var figure = new List<V>();
        int[] ranges = new int[8];
        Trace(figure, x, y, w, h, in radii, in ks, top, right, bottom, left, ranges);
        int n = figure.Count;
        if (n < 3 || n > 2048)
        {
            // Too large to resolve (not reachable with the arc segment count above): fall back to the plain figure.
            EmitFigure(dst, figure, dx, dy);
            return;
        }

        // Which corner a segment (i to i + 1) belongs to: -1 for a straight edge between corners. Ranges are in trace order TR, BR, BL, TL.
        int[] cornerOfTrace = [1, 2, 3, 0];
        int OwnerOfSegment(int i)
        {
            int j = (i + 1) % n;
            for (int c = 0; c < 4; c++)
            {
                int lo = ranges[c * 2], hi = ranges[(c * 2) + 1];
                if (i >= lo && j >= lo && i < hi && j < hi && j == i + 1)
                {
                    return cornerOfTrace[c];
                }
            }

            return -1;
        }

        // Split every segment at the points where it crosses another, with one shared point per crossing.
        var pts = new List<V>(figure);
        var cuts = new List<(double T, int Id)>[n];
        for (int i = 0; i < n; i++)
        {
            cuts[i] = [];
        }

        for (int i = 0; i < n; i++)
        {
            V a = figure[i], b = figure[(i + 1) % n];
            for (int j = i + 2; j < n; j++)
            {
                if (i == 0 && j == n - 1)
                {
                    continue;
                }

                V c = figure[j], d = figure[(j + 1) % n];
                if (!SegmentsCrossAt(a, b, c, d, out double t, out double u))
                {
                    continue;
                }

                int id = pts.Count;
                pts.Add(new V(a.X + ((b.X - a.X) * t), a.Y + ((b.Y - a.Y) * t)));
                cuts[i].Add((t, id));
                cuts[j].Add((u, id));
            }
        }

        if (pts.Count == n)
        {
            // The figure does not cross itself: it is already the boundary.
            EmitFigure(dst, figure, dx, dy);
            return;
        }

        var kept = new List<(int From, int To)>();
        for (int i = 0; i < n; i++)
        {
            cuts[i].Sort(static (p, q) => p.T.CompareTo(q.T));
            int owner = OwnerOfSegment(i);
            int prev = i;
            for (int m = 0; m <= cuts[i].Count; m++)
            {
                int next = m < cuts[i].Count ? cuts[i][m].Id : (i + 1) % n;
                V p0 = pts[prev], p1 = pts[next];
                {
                    var mid = new V((p0.X + p1.X) / 2, (p0.Y + p1.Y) / 2);
                    bool inside = true;
                    for (int r = 0; r < regions.Count && inside; r++)
                    {
                        // A segment of a corner's own arc lies on that corner's region by construction.
                        if (owners[r] == owner && owner >= 0)
                        {
                            continue;
                        }

                        inside = InsideOrOn(regions[r], mid);
                    }

                    if (inside)
                    {
                        kept.Add((prev, next));
                    }
                }

                prev = next;
            }
        }

        var byStart = new Dictionary<int, int>();
        for (int e = 0; e < kept.Count; e++)
        {
            byStart.TryAdd(kept[e].From, e);
        }

        var used = new bool[kept.Count];
        for (int e = 0; e < kept.Count; e++)
        {
            if (used[e])
            {
                continue;
            }

            int startId = kept[e].From;
            bool opened = false;
            int cur = e;
            for (int guard = 0; guard <= kept.Count && cur >= 0 && !used[cur]; guard++)
            {
                used[cur] = true;
                V s0 = pts[kept[cur].From];
                if (!opened)
                {
                    dst.MoveTo(Clamp(s0.X + dx), Clamp(s0.Y + dy));
                    opened = true;
                }

                V s1 = pts[kept[cur].To];
                dst.LineTo(Clamp(s1.X + dx), Clamp(s1.Y + dy));
                if (kept[cur].To == startId)
                {
                    break;
                }

                cur = byStart.TryGetValue(kept[cur].To, out int nx) ? nx : -1;
            }

            if (opened)
            {
                dst.Close();
            }
        }
    }

    private static void EmitFigure(PathBuffer dst, List<V> fig, double dx, double dy)
    {
        for (int i = 0; i < fig.Count; i++)
        {
            float px = Clamp(fig[i].X + dx), py = Clamp(fig[i].Y + dy);
            if (i == 0)
            {
                dst.MoveTo(px, py);
            }
            else
            {
                dst.LineTo(px, py);
            }
        }

        dst.Close();
    }

    // Proper crossing of segment ab with segment cd, with the parameter along each.
    private static bool SegmentsCrossAt(V a, V b, V c, V d, out double t, out double u)
    {
        t = u = 0;
        double d1x = b.X - a.X, d1y = b.Y - a.Y, d2x = d.X - c.X, d2y = d.Y - c.Y;
        double den = (d1x * d2y) - (d1y * d2x);
        if (Math.Abs(den) < 1e-12)
        {
            return false;
        }

        t = (((c.X - a.X) * d2y) - ((c.Y - a.Y) * d2x)) / den;
        u = (((c.X - a.X) * d1y) - ((c.Y - a.Y) * d1x)) / den;
        return !(t <= 1e-9 || t >= 1 - 1e-9 || u <= 1e-9 || u >= 1 - 1e-9);
    }

    // The point is inside the polygon or within a hair of its boundary (the traced figure runs along the edges of the regions it is tested against).
    private static bool InsideOrOn(List<V> poly, V p)
    {
        int n = poly.Count;
        bool inside = false;
        for (int i = 0, j = n - 1; i < n; j = i++)
        {
            V a = poly[i], b = poly[j];
            double ex = b.X - a.X, ey = b.Y - a.Y;
            double len2 = (ex * ex) + (ey * ey);
            double t = len2 > 0 ? Math.Clamp((((p.X - a.X) * ex) + ((p.Y - a.Y) * ey)) / len2, 0, 1) : 0;
            double qx = a.X + (t * ex) - p.X, qy = a.Y + (t * ey) - p.Y;
            if ((qx * qx) + (qy * qy) < 1e-8)
            {
                return true;
            }

            if ((a.Y > p.Y) != (b.Y > p.Y) && p.X < (((b.X - a.X) * (p.Y - a.Y)) / (b.Y - a.Y)) + a.X)
            {
                inside = !inside;
            }
        }

        return inside;
    }

    private static float Clamp(double v) => double.IsNaN(v) ? 0f : (float)Math.Clamp(v, -5e8, 5e8);

    // Where the cut-outs of two concave corners overlap, the inset contour runs on past the point where they meet and back, which draws a
    // loop wound the opposite way to the contour. Such a loop lies in the cut-out; it is removed so the contour is the boundary of what
    // remains. Bounded: a corner shape has four corners, so a handful of passes suffices.
    private static void RemoveReversedLoops(List<V> pts, List<V> scratch)
    {
        for (int pass = 0; pass < 8; pass++)
        {
            int n = pts.Count;
            if (n < 4 || n > 4096)
            {
                return;
            }

            double total = Area(pts, 0, n);
            bool cut = false;
            for (int i = 0; i < n && !cut; i++)
            {
                V a = pts[i], b = pts[(i + 1) % n];
                for (int j = i + 2; j < n; j++)
                {
                    if (i == 0 && j == n - 1)
                    {
                        continue;
                    }

                    V c = pts[j], d = pts[(j + 1) % n];
                    if (!SegmentsCross(a, b, c, d, out V x))
                    {
                        continue;
                    }

                    // The loop is x, pts[i+1 .. j], back to x.
                    scratch.Clear();
                    scratch.Add(x);
                    for (int m = i + 1; m <= j; m++)
                    {
                        scratch.Add(pts[m]);
                    }

                    double loop = Area(scratch, 0, scratch.Count);
                    if (loop * total >= 0)
                    {
                        continue;
                    }

                    scratch.Clear();
                    for (int m = 0; m <= i; m++)
                    {
                        scratch.Add(pts[m]);
                    }

                    scratch.Add(x);
                    for (int m = j + 1; m < n; m++)
                    {
                        scratch.Add(pts[m]);
                    }

                    pts.Clear();
                    pts.AddRange(scratch);
                    cut = true;
                    break;
                }
            }

            if (!cut)
            {
                return;
            }
        }
    }

    private static double Area(List<V> p, int start, int count)
    {
        double a = 0;
        for (int i = 0; i < count; i++)
        {
            V u = p[start + i], v = p[start + ((i + 1) % count)];
            a += (u.X * v.Y) - (v.X * u.Y);
        }

        return a / 2;
    }

    // Proper crossing of segment ab with segment cd (shared end points and touching do not count).
    private static bool SegmentsCross(V a, V b, V c, V d, out V x)
    {
        x = default;
        double d1x = b.X - a.X, d1y = b.Y - a.Y, d2x = d.X - c.X, d2y = d.Y - c.Y;
        double den = (d1x * d2y) - (d1y * d2x);
        if (Math.Abs(den) < 1e-12)
        {
            return false;
        }

        double t = (((c.X - a.X) * d2y) - ((c.Y - a.Y) * d2x)) / den;
        double u = (((c.X - a.X) * d1y) - ((c.Y - a.Y) * d1x)) / den;
        if (t <= 1e-9 || t >= 1 - 1e-9 || u <= 1e-9 || u >= 1 - 1e-9)
        {
            return false;
        }

        x = new V(a.X + (t * d1x), a.Y + (t * d1y));
        return true;
    }

    private readonly struct Sink
    {
        private readonly List<V> _points;

        public Sink(List<V> points) => _points = points;

        public void Point(V p) => _points.Add(p);
    }

    private readonly record struct Bounds(double Left, double Top, double Right, double Bottom)
    {
        public V Clamp(V p) => new(Math.Clamp(p.X, Left, Right), Math.Clamp(p.Y, Top, Bottom));
    }

    // The corner is cut out of the target rectangle, so what remains of the arc is the part inside it: the polyline is clipped to the
    // rectangle, and where it wanders outside (a scoop's arc starts beyond an inset edge, a notch's far side lies outside) it follows the
    // rectangle's boundary instead. Each outside vertex is moved to the nearest boundary point, which keeps the path continuous.
    private static void EmitClipped(ref Sink sink, List<V> pts, in Bounds r)
    {
        sink.Point(r.Clamp(pts[0]));
        for (int i = 1; i < pts.Count; i++)
        {
            V a = pts[i - 1], b = pts[i];
            V d = b - a;
            double t0 = 0, t1 = 1;
            bool hit = Clip(-d.X, a.X - r.Left, ref t0, ref t1) && Clip(d.X, r.Right - a.X, ref t0, ref t1)
                && Clip(-d.Y, a.Y - r.Top, ref t0, ref t1) && Clip(d.Y, r.Bottom - a.Y, ref t0, ref t1);
            if (!hit)
            {
                sink.Point(r.Clamp(b));
                continue;
            }

            if (t0 > 1e-9)
            {
                sink.Point(r.Clamp(a + (d * t0)));
            }

            if (t1 < 1 - 1e-9)
            {
                sink.Point(r.Clamp(a + (d * t1)));
                sink.Point(r.Clamp(b));
            }
            else
            {
                sink.Point(r.Clamp(b));
            }
        }
    }

    // One Liang-Barsky edge test: the part of the segment with p * t <= q.
    private static bool Clip(double p, double q, ref double t0, ref double t1)
    {
        if (p == 0)
        {
            return q >= -1e-9;
        }

        double t = q / p;
        if (p < 0)
        {
            if (t > t1)
            {
                return false;
            }

            t0 = Math.Max(t0, t);
        }
        else
        {
            if (t < t0)
            {
                return false;
            }

            t1 = Math.Min(t1, t);
        }

        return true;
    }

    // Intersection of the lines (a, a + da) and (b, b + db); false when they are parallel.
    private static bool Intersect(V a, V da, V b, V db, out V p)
    {
        double cross = (da.X * db.Y) - (da.Y * db.X);
        if (Math.Abs(cross) < 1e-12)
        {
            p = a;
            return false;
        }

        double t = (((b.X - a.X) * db.Y) - ((b.Y - a.Y) * db.X)) / cross;
        p = new V(a.X + (da.X * t), a.Y + (da.Y * t));
        return true;
    }

    // Where the segment (s0, s1) meets the line (l0, l1), when it does.
    private static bool SegmentMeetsLine(V s0, V s1, V l0, V l1, out V p)
    {
        V ds = s1 - s0, dl = l1 - l0;
        double cross = (ds.X * dl.Y) - (ds.Y * dl.X);
        p = s0;
        if (Math.Abs(cross) < 1e-12)
        {
            return false;
        }

        double t = (((l0.X - s0.X) * dl.Y) - ((l0.Y - s0.Y) * dl.X)) / cross;
        if (t < 0 || t > 1)
        {
            return false;
        }

        p = new V(s0.X + (ds.X * t), s0.Y + (ds.Y * t));
        return true;
    }

    // §3.9.4.2 "border-aligned corner clip-out path". v3 runs from the corner along the edge the path leaves; v2 along the edge it arrives at.
    // The corner cut away is replaced by the arc, so the contour passes from miterStart along the arc to miterEnd; a corner with nothing to
    // cut contributes the target corner itself.
    private static void Corner(ref Sink sink, in Bounds rect, double startRadius, double endRadius, double startInset, double endInset, V target, V v3, V v2, double k)
    {
        if (!(startRadius > 0) || !(endRadius > 0) || double.IsPositiveInfinity(k))
        {
            sink.Point(target);
            return;
        }

        V nv3 = v3.Normalized(), nv2 = v2.Normalized();
        V originalOuter = target + (nv3 * -endInset) + (nv2 * -startInset);
        V originalStart = originalOuter + (nv3 * endRadius);
        V originalEnd = originalOuter + (nv2 * startRadius);
        double half = HalfCorner(k);
        double controlX = Math.Clamp((1 / (Math.Sqrt(2) - 1) * half) - (1 / Math.Sqrt(2)), 0, 1);
        double insetDiff = Math.Clamp(endInset - startInset, -startRadius, endRadius);
        if (k <= 0 && (insetDiff == -startRadius || insetDiff == endRadius))
        {
            sink.Point(target);
            return;
        }

        double startControlX = controlX, endControlX = controlX;
        if (insetDiff != 0)
        {
            double root = Math.Sqrt(Math.Max(0, (startRadius * startRadius) + (endRadius * endRadius) - (insetDiff * insetDiff)));
            double bevelNx = (endRadius * insetDiff) + (startRadius * root);
            double bevelNy = (-startRadius * insetDiff) + (endRadius * root);
            double denom = (startRadius * bevelNy) + (endRadius * bevelNx);
            double bevelControlX = denom == 0 ? 0.5 : startRadius * bevelNy / denom;
            startControlX = k < 0 ? bevelControlX * (2 * controlX) : 1 - ((1 - bevelControlX) * (2 * (1 - controlX)));
            endControlX = (2 * controlX) - startControlX;
        }

        V unmappedStartNormal = new V((1 - startControlX) * startRadius, startControlX * endRadius).Normalized();
        V unmappedEndNormal = new V(endControlX * startRadius, (1 - endControlX) * endRadius).Normalized();
        V startNormal = (nv3 * unmappedStartNormal.X) + (nv2 * unmappedStartNormal.Y);
        V endNormal = (nv3 * unmappedEndNormal.X) + (nv2 * unmappedEndNormal.Y);
        V adjustedStart = originalStart + (startNormal * startInset);
        V adjustedEnd = originalEnd + (endNormal * endInset);
        V startTangent = startNormal.Perp() * -1;
        V endTangent = endNormal.Perp();
        V miterStart = adjustedStart, miterEnd = adjustedEnd;
        // The spec mitres only a negative inset (an outset edge). A positive inset moves the arc's end along its normal, which for a slanted
        // normal (a bevel's chord) or an edge-aligned one (a notch) leaves it off the target rectangle's edge. The corner is cut out of the
        // rectangle, so the contour meets the edge where the arc's tangent does: the same mitre.
        if (startInset != 0)
        {
            V clipStart = target + nv3;
            if (Intersect(adjustedStart, startTangent, clipStart, target - clipStart, out V m))
            {
                miterStart = m;
            }

            if (k >= 0)
            {
                adjustedStart = miterStart;
            }
        }

        if (endInset != 0)
        {
            V clipEnd = target + nv2;
            if (Intersect(adjustedEnd, endTangent, clipEnd, target - clipEnd, out V m))
            {
                miterEnd = m;
            }

            if (k >= 0)
            {
                adjustedEnd = miterEnd;
            }
        }

        V diagonal = adjustedEnd - adjustedStart;
        double cornerHeight = diagonal.Dot(nv2);
        V adjustedOuter = adjustedEnd + (nv2 * -cornerHeight);
        V adjustedCenter = adjustedStart + (nv2 * cornerHeight);

        bool haveSelf = false;
        V self = default;
        if (k < 0 && startInset < 0 && endInset < 0)
        {
            if (-endInset >= startRadius)
            {
                haveSelf = SegmentMeetsLine(miterStart, adjustedStart, miterEnd, adjustedEnd, out self);
            }

            if (!haveSelf && -startInset >= endRadius)
            {
                haveSelf = SegmentMeetsLine(miterEnd, adjustedEnd, miterStart, adjustedStart, out self);
            }
        }

        List<V> pts = Work.Corner;
        pts.Clear();
        pts.Add(miterStart);
        if (haveSelf)
        {
            pts.Add(self);
        }
        else if (double.IsNegativeInfinity(k))
        {
            pts.Add(adjustedCenter);
        }
        else if (k > 0 || k <= -1)
        {
            // The curve is the superellipse |x|^n + |y|^n = 1 with n = 2|K|, mapped onto the corner. It is sampled by angle so the points
            // stay evenly spread for large n, where a straight parameter would crowd them at the ends.
            double inv = 1 / Math.Pow(2, Math.Abs(k)) * 2; // 2 / n
            V center = k < 0 ? adjustedOuter : adjustedCenter;
            V toEnd = adjustedEnd - center, toStart = adjustedStart - center;
            for (int i = 0; i <= Segments; i++)
            {
                double phi = Math.PI / 2 * i / Segments;
                double px = Math.Pow(Math.Sin(phi), inv); // x = T^(1/n) with T = sin^2
                double py = Math.Pow(Math.Cos(phi), inv);
                pts.Add(center + (toEnd * px) + (toStart * py));
            }
        }
        else if (k < 0)
        {
            // -1 < K < 0: a curve between the arc's tangent lines.
            V tangentIntersection = adjustedStart;
            Intersect(adjustedStart, startTangent, adjustedEnd, endTangent, out tangentIntersection);
            V toEnd = adjustedEnd - tangentIntersection, toStart = adjustedStart - tangentIntersection;
            for (int i = 0; i <= Segments; i++)
            {
                double phi = Math.PI / 2 * i / Segments;
                double px = 1 - Math.Cos(phi);
                double py = 1 - Math.Sin(phi);
                pts.Add(tangentIntersection + (toEnd * px) + (toStart * py));
            }
        }

        pts.Add(miterEnd);
        EmitClipped(ref sink, pts, in rect);
    }

    /// <summary>
    /// CSS Borders 4 §3.9.5: concave corners of diagonally opposite corners may overlap; the factor by which all radii shrink so their
    /// hulls do not intersect (1 when nothing overlaps).
    /// </summary>
    /// <param name="w">Border box width.</param>
    /// <param name="h">Border box height.</param>
    /// <param name="radii">The radii after the ordinary overlap constraint.</param>
    /// <param name="ks">The corner shapes.</param>
    /// <returns>A factor in (0, 1].</returns>
    internal static double OppositeScale(double w, double h, in CornerRadii radii, in CornerKs ks)
    {
        if (!ks.AnyConcave)
        {
            return 1;
        }

        Span<V> tl = stackalloc V[5], br = stackalloc V[5], tr = stackalloc V[5], bl = stackalloc V[5];
        int ntl = Hull(tl, ks.TopLeft, new V(0, radii.TopLeftY), new V(radii.TopLeftX, 0), new V(radii.TopLeftX, radii.TopLeftY));
        int nbr = Hull(br, ks.BottomRight, new V(w, h - radii.BottomRightY), new V(w - radii.BottomRightX, h), new V(w - radii.BottomRightX, h - radii.BottomRightY));
        int ntr = Hull(tr, ks.TopRight, new V(w - radii.TopRightX, 0), new V(w, radii.TopRightY), new V(w - radii.TopRightX, radii.TopRightY));
        int nbl = Hull(bl, ks.BottomLeft, new V(radii.BottomLeftX, h), new V(0, h - radii.BottomLeftY), new V(radii.BottomLeftX, h - radii.BottomLeftY));
        // A square corner is a single point. Two of them on a diagonal cannot meet, and the separating-axis test has no axis to try.
        bool tlSquare = radii.TopLeftX == 0 || radii.TopLeftY == 0, brSquare = radii.BottomRightX == 0 || radii.BottomRightY == 0;
        bool trSquare = radii.TopRightX == 0 || radii.TopRightY == 0, blSquare = radii.BottomLeftX == 0 || radii.BottomLeftY == 0;
        double a = tlSquare && brSquare ? 1 : MaxScale(tl[..ntl], br[..nbr]);
        double b = trSquare && blSquare ? 1 : MaxScale(tr[..ntr], bl[..nbl]);
        return Math.Min(1, Math.Min(a, b));
    }

    // "mapPolygonToCorner" of the normalized inner corner hull; the first point of the result is the hull's origin for scaling.
    private static int Hull(Span<V> dst, double k, V start, V end, V center)
    {
        V toEnd = end - center, toStart = start - center;
        V Map(double x, double y) => center + (toEnd * x) + (toStart * y);
        if (k >= 0)
        {
            dst[0] = Map(1, 1);
            dst[1] = Map(1, 0);
            dst[2] = Map(0, 1);
            return 3;
        }

        double hc = HalfCorner(k);
        // The tangent line at the half-corner point, perpendicular to the diagonal: x + y = 2 * hc.
        dst[0] = Map(1, 1);
        dst[1] = Map(1, 0);
        dst[2] = Map(2 * hc, 0);
        dst[3] = Map(0, 2 * hc);
        dst[4] = Map(0, 1);
        return 5;
    }

    // The largest s in [0, 1] for which the two convex polygons, each scaled by s about its first point, do not overlap.
    private static double MaxScale(Span<V> a, Span<V> b)
    {
        Span<V> sa = stackalloc V[5], sb = stackalloc V[5];
        if (!Overlap(Scaled(a, 1, sa), Scaled(b, 1, sb)))
        {
            return 1;
        }

        double lo = 0, hi = 1;
        for (int i = 0; i < 40; i++)
        {
            double mid = (lo + hi) / 2;
            if (Overlap(Scaled(a, mid, sa), Scaled(b, mid, sb)))
            {
                hi = mid;
            }
            else
            {
                lo = mid;
            }
        }

        return lo;
    }

    private static Span<V> Scaled(Span<V> p, double s, Span<V> dst)
    {
        V o = p[0];
        for (int i = 0; i < p.Length; i++)
        {
            dst[i] = o + ((p[i] - o) * s);
        }

        return dst[..p.Length];
    }

    // Separating-axis test for two convex polygons; touching counts as not overlapping.
    private static bool Overlap(Span<V> a, Span<V> b)
    {
        return !Separated(a, b) && !Separated(b, a);

        static bool Separated(Span<V> p, Span<V> q)
        {
            for (int i = 0; i < p.Length; i++)
            {
                V e = p[(i + 1) % p.Length] - p[i];
                V n = new(e.Y, -e.X);
                if (n.Dot(n) < 1e-18)
                {
                    continue;
                }

                double pmin = double.MaxValue, pmax = double.MinValue, qmin = double.MaxValue, qmax = double.MinValue;
                foreach (V v in p)
                {
                    double d = n.Dot(v);
                    pmin = Math.Min(pmin, d);
                    pmax = Math.Max(pmax, d);
                }

                foreach (V v in q)
                {
                    double d = n.Dot(v);
                    qmin = Math.Min(qmin, d);
                    qmax = Math.Max(qmax, d);
                }

                double eps = 1e-9 * Math.Sqrt(n.Dot(n));
                if (pmax <= qmin + eps || qmax <= pmin + eps)
                {
                    return true;
                }
            }

            return false;
        }
    }
}
