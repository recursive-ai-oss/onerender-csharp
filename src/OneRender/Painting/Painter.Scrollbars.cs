using System.Numerics;
using OneRender.Layout;
using OneRender.Style;

namespace OneRender.Painting;

// Classic scrollbars (CSS Scrollbars 1 and the platform look): a track with a button at each end and a rounded thumb. Layout decided which
// boxes have bars and gave them room (Layout/Scrollbars.cs); here they are drawn inside the box's clip, over its content. The thumb sits in a
// translation that the scroll patch moves, so scrolling needs neither layout nor a repaint.
public sealed partial class Painter
{
    private byte _paintedViewportBars;

    // Where the viewport's bars sit in the list (they are painted last) and which patch entries they added, so a document that changed its extent can paint them again in place.
    private int _vbStart = -1, _vbCount, _vbEntry, _vbEntries;

    // The scroll range the bars were drawn for: their thumbs are sized by it, with or without a scroll state to move them.
    private ScrollRange _vbRange;

    private bool RewriteViewportBars(DamageRegion damage)
    {
        if (_vbStart < 0 || _vbCount <= 0 || _vbEntry + _vbEntries > _patchCount)
        {
            return false;
        }

        int entries = _patchCount;
        _patchCount = _vbEntry;
        _list.BeginRewrite(_vbStart, _vbCount, damage);
        PaintViewportScrollbars();
        bool ok = _list.EndRewrite();
        if (!ok || _patchCount != _vbEntry + _vbEntries)
        {
            _patchCount = entries;
            return false;
        }

        _patchCount = entries;
        return true;
    }

    private const int PartScrollbar = 33;
    private const int PartViewportScrollbar = 34;

    // Index of an item within a bar's ids: the bar's axis picks a block of 16.
    private const int BarTrack = 0;
    private const int BarButtonStart = 1;
    private const int BarButtonEnd = 2;
    private const int BarThumbMove = 3;
    private const int BarThumb = 4;
    private const int BarCorner = 5;
    private const int BarCustomTrack = 6;
    private const int BarThumbBorder = 7;

    // The look of Chrome's classic scrollbars, measured from its output: light and dark schemes.
    private static readonly PaintColor LightTrack = PaintColor.FromBytes(252, 252, 252);
    private static readonly PaintColor LightThumb = PaintColor.FromBytes(139, 139, 139);
    private static readonly PaintColor DarkTrack = PaintColor.FromBytes(44, 44, 44);
    private static readonly PaintColor DarkThumb = PaintColor.FromBytes(159, 159, 159);

    private static void BarColors(in ComputedValues v, out PaintColor track, out PaintColor thumb)
    {
        if (v.ScrollbarColorAuto)
        {
            track = v.DarkScheme ? DarkTrack : LightTrack;
            thumb = v.DarkScheme ? DarkThumb : LightThumb;
            return;
        }

        PaintColor current = ToColor(v.Color, PaintColor.Black);
        track = ToColor(v.ScrollbarTrackColor, current);
        thumb = ToColor(v.ScrollbarThumbColor, current);
    }

    // The bars of a scroll container, in its clip and above its content.
    private void PaintBoxScrollbars(int f, in ComputedValues v)
    {
        int box = _tree.BoxOf(f);
        byte bars = ScrollbarBits.Physical(_boxes.BarsOf(box), in v);
        // CSS2 §11.2: a box that is not visible draws none of its own parts, its scrollbars included.
        if (bars == 0 || v.Visibility != VisibilityKind.Visible)
        {
            return;
        }

        Rect bb = _tree.BorderBoxOf(f);
        Insets border = _tree.BorderOf(f);
        double x = Snap(_absX[f] + border.Left), y = Snap(_absY[f] + border.Top);
        double w = Math.Max(0, bb.Width - border.Horizontal), h = Math.Max(0, bb.Height - border.Vertical);
        ScrollbarBits.Gutters(in v, bars, out double gl, out double gr, out double gb);
        ScrollRange range = ScrollRange.Of(_tree, f, in v);
        ScrollbarGeometry.Place(bars, v.Direction == DirectionKind.Rtl, ScrollbarBits.Width(in v), ScrollbarBits.Height(in v), v.CustomScrollbar, x, y, w, h, gl, gr, gb, in range, out ScrollbarAxis vertical, out ScrollbarAxis horizontal);
        BarColors(in v, out PaintColor track, out PaintColor thumb);
        if ((bars & ScrollbarBits.Vertical) != 0)
        {
            PaintBar(f, PartScrollbar, 0, in vertical, in range, box, false, track, thumb);
        }

        if ((bars & ScrollbarBits.Horizontal) != 0)
        {
            PaintBar(f, PartScrollbar, 1, in horizontal, in range, box, false, track, thumb);
        }

        if ((bars & (ScrollbarBits.Vertical | ScrollbarBits.Horizontal)) == (ScrollbarBits.Vertical | ScrollbarBits.Horizontal))
        {
            double t = vertical.Thickness;
            double cx = v.Direction == DirectionKind.Rtl ? horizontal.X - t : horizontal.X + horizontal.Length;
            PaintColor corner = v.CustomScrollbar is { } custom ? ToColor(custom.Corner, PaintColor.Black) : track;
            _list.FillRect(Id2(f, PartScrollbar, BarCorner), new RectF(C(cx), C(horizontal.Y), C(t), C(horizontal.Thickness)), corner);
        }
    }

    // The viewport's bars, in viewport space above everything the document painted.
    private void PaintViewportScrollbars()
    {
        byte bars = _boxes.ViewportBars;
        _paintedViewportBars = bars;
        if (bars == 0 || !(_vw > 0) || !(_vh > 0) || _tree.Count == 0)
        {
            return;
        }

        ref readonly ComputedValues v = ref _boxes.Root.Values;
        ScrollRange range = ScrollState.GetViewportRange(_tree, _vw, _vh);
        _vbRange = range;
        (double t, double th) = ScrollbarBits.ViewportSize(_boxes);
        CustomScrollbar? custom = ScrollbarBits.ViewportCustom(_boxes);
        bool rtl = v.Direction == DirectionKind.Rtl;
        ScrollbarGeometry.Place(bars, rtl, t, th, custom, 0, 0, _vw, _vh, (bars & ScrollbarBits.Vertical) != 0 && rtl ? t : 0, (bars & ScrollbarBits.Vertical) != 0 && !rtl ? t : 0, (bars & ScrollbarBits.Horizontal) != 0 ? th : 0, in range, out ScrollbarAxis vertical, out ScrollbarAxis horizontal);
        BarColors(in v, out PaintColor track, out PaintColor thumb);
        if ((bars & ScrollbarBits.Vertical) != 0)
        {
            PaintBar(0, PartViewportScrollbar, 0, in vertical, in range, -1, true, track, thumb);
        }

        if ((bars & ScrollbarBits.Horizontal) != 0)
        {
            PaintBar(0, PartViewportScrollbar, 1, in horizontal, in range, -1, true, track, thumb);
        }

        if ((bars & (ScrollbarBits.Vertical | ScrollbarBits.Horizontal)) == (ScrollbarBits.Vertical | ScrollbarBits.Horizontal))
        {
            double cx = rtl ? horizontal.X - t : horizontal.X + horizontal.Length;
            _list.FillRect(Id2(0, PartViewportScrollbar, BarCorner), new RectF(C(cx), C(horizontal.Y), C(t), C(th)), custom is null ? track : ToColor(custom.Corner, PaintColor.Black));
        }
    }

    private void PaintBar(int owner, int part, int axisIndex, in ScrollbarAxis a, in ScrollRange range, int box, bool viewport, PaintColor track, PaintColor thumb)
    {
        int idBase = axisIndex * 16;
        double t = a.Thickness;
        double bw = a.Vertical ? t : a.Length, bh = a.Vertical ? a.Length : t;
        if (a.Look is { } look)
        {
            PaintCustomBar(owner, part, axisIndex, in a, in range, box, viewport, look, new RectF(C(a.X), C(a.Y), C(bw), C(bh)));
            return;
        }

        _list.FillRect(Id2(owner, part, idBase + BarTrack), new RectF(C(a.X), C(a.Y), C(bw), C(bh)), track);
        bool thin = t < 15;
        if (a.HasButtons)
        {
            // Arrows are drawn in whole pixels, offset within their button the way the platform places them.
            if (a.Vertical)
            {
                FillArrow(Id2(owner, part, idBase + BarButtonStart), 0, a.X + (thin ? 2 : 3), a.Y + (thin ? 4 : 6), thin, thumb);
                FillArrow(Id2(owner, part, idBase + BarButtonEnd), 1, a.X + (thin ? 2 : 3), a.Y + a.Length - t + 3, thin, thumb);
            }
            else
            {
                FillArrow(Id2(owner, part, idBase + BarButtonStart), 2, a.X + (thin ? 4 : 5), a.Y + (thin ? 2 : 3), thin, thumb);
                FillArrow(Id2(owner, part, idBase + BarButtonEnd), 3, a.X + a.Length - t + (thin ? 3 : 4), a.Y + (thin ? 2 : 3), thin, thumb);
            }
        }

        double min = a.Vertical ? range.MinY : range.MinX, max = a.Vertical ? range.MaxY : range.MaxX;
        if (!(max > min) || !(a.TrackLength > 0))
        {
            return;
        }

        double thumbW = thin ? 6 : 8;
        double cross = (t - thumbW) / 2;
        double along = a.ThumbStart(0);
        var thumbRect = a.Vertical
            ? new RectF(C(a.X + cross), C(a.Y + along), C(thumbW), C(a.ThumbLength))
            : new RectF(C(a.X + along), C(a.Y + cross), C(a.ThumbLength), C(thumbW));
        var radii = CornerRadii.Uniform(C(thumbW / 2));
        bool moves = PushThumbMove(owner, part, axisIndex, in a, in range, box, viewport);
        _list.FillRoundedRect(Id2(owner, part, idBase + BarThumb), thumbRect, radii, thumb);
        PopThumbMove(moves);
    }

    // A bar styled by ::-webkit-scrollbar: its background, the track's over it, and a thumb across the whole bar.
    private void PaintCustomBar(int owner, int part, int axisIndex, in ScrollbarAxis a, in ScrollRange range, int box, bool viewport, ScrollbarLook look, in RectF bar)
    {
        int idBase = axisIndex * 16;
        if (look.Background.A > 0)
        {
            _list.FillRect(Id2(owner, part, idBase + BarTrack), bar, ToColor(look.Background, PaintColor.Black));
        }

        if (look.Track.A > 0)
        {
            _list.FillRect(Id2(owner, part, idBase + BarCustomTrack), bar, ToColor(look.Track, PaintColor.Black));
        }

        double min = a.Vertical ? range.MinY : range.MinX, max = a.Vertical ? range.MaxY : range.MaxX;
        bool fill = look.Thumb.A > 0, edge = look.ThumbBorder.A > 0 && look.ThumbBorderWidth > 0;
        if (!(max > min) || !(a.ThumbLength > 0) || !(fill || edge))
        {
            return;
        }

        double along = a.ThumbStart(0);
        double x = a.Vertical ? a.X : a.X + along, y = a.Vertical ? a.Y + along : a.Y;
        double w = a.Vertical ? a.Thickness : a.ThumbLength, h = a.Vertical ? a.ThumbLength : a.Thickness;
        double inset = look.ThumbFillInset;
        bool moves = PushThumbMove(owner, part, axisIndex, in a, in range, box, viewport);
        if (fill && w > 2 * inset && h > 2 * inset)
        {
            _list.FillRoundedRect(Id2(owner, part, idBase + BarThumb), new RectF(C(x + inset), C(y + inset), C(w - (2 * inset)), C(h - (2 * inset))),
                CornerRadii.Uniform(C(Math.Max(0, look.ThumbRadius - inset))), ToColor(look.Thumb, PaintColor.Black));
        }

        if (edge)
        {
            var side = new BorderSide(C(look.ThumbBorderWidth), BorderStyle.Solid, ToColor(look.ThumbBorder, PaintColor.Black));
            _list.DrawBorder(Id2(owner, part, idBase + BarThumbBorder), new RectF(C(x), C(y), C(w), C(h)), CornerRadii.Uniform(C(look.ThumbRadius)), side, side, side, side);
        }

        PopThumbMove(moves);
    }

    // Puts the thumb under a translation the painter can patch when the box is scrolled; false when there is nothing to scroll with.
    private bool PushThumbMove(int owner, int part, int axisIndex, in ScrollbarAxis a, in ScrollRange range, int box, bool viewport)
    {
        if (_scroll is null || _scopes >= MaxScopes)
        {
            return false;
        }

        ItemId tid = Id2(owner, part, (axisIndex * 16) + BarThumbMove);
        int k = AddEntry(PatchThumbKind, box, tid.Value);
        ref PatchEntry e = ref _patch[k];
        e.Range = range;
        e.Axis = (byte)axisIndex;
        e.OnViewport = viewport;
        e.TrackLength = a.TrackLength;
        e.ThumbLength = a.ThumbLength;
        ComputeEntry(k, out float tx, out float ty);
        e.LastX = tx;
        e.LastY = ty;
        _list.PushTransform(tid, Matrix3x2.CreateTranslation(tx, ty));
        _scopes++;
        return true;
    }

    private void PopThumbMove(bool pushed)
    {
        if (pushed)
        {
            _list.PopTransform();
            _scopes--;
        }
    }

    // A triangle of stepped rows, one pixel more on each side per row, drawn as one path so its edges stay on pixel boundaries.
    // direction: 0 points up, 1 down, 2 left, 3 right. (x, y) is the top-left corner of the arrow's box.
    private void FillArrow(ItemId id, int direction, double x, double y, bool thin, PaintColor color)
    {
        int n = thin ? 3 : 5;
        int tip = thin ? 2 : 1;
        Span<float> pts = stackalloc float[8 * 5];
        int c = 0;
        // Points of an arrow pointing up, as (across, along) offsets.
        pts[c++] = n - 1; pts[c++] = 0;
        pts[c++] = n - 1 + tip; pts[c++] = 0;
        for (int r = 0; r < n - 1; r++)
        {
            pts[c++] = n - 1 + tip + r; pts[c++] = r + 1;
            pts[c++] = n - 1 + tip + r + 1; pts[c++] = r + 1;
        }

        pts[c++] = n - 1 + tip + n - 1; pts[c++] = n;
        pts[c++] = 0; pts[c++] = n;
        for (int r = n - 1; r >= 1; r--)
        {
            pts[c++] = n - 1 - r; pts[c++] = r;
            pts[c++] = n - 1 - (r - 1); pts[c++] = r;
        }

        int count = c / 2;
        Span<byte> verbs = stackalloc byte[(8 * 5 / 2) + 1];
        verbs[0] = (byte)PathVerb.Move;
        for (int i = 1; i < count; i++)
        {
            verbs[i] = (byte)PathVerb.Line;
        }

        verbs[count] = (byte)PathVerb.Close;
        Span<float> coords = stackalloc float[8 * 5];
        for (int i = 0; i < count; i++)
        {
            float u = pts[2 * i], v = pts[(2 * i) + 1];
            float px, py;
            switch (direction)
            {
                case 0: px = (float)x + u; py = (float)y + v; break;
                case 1: px = (float)x + u; py = (float)y + n - v; break;
                case 2: px = (float)x + v; py = (float)y + u; break;
                default: px = (float)x + n - v; py = (float)y + u; break;
            }

            coords[2 * i] = px;
            coords[(2 * i) + 1] = py;
        }

        _list.FillPath(id, verbs[..(count + 1)], coords[..c], color);
    }
}
