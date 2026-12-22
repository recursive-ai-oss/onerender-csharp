using OneRender.Layout;
using OneRender.Style;
using OneRender.Tree;

namespace OneRender.Interaction;

// Pressing and dragging classic scrollbars. A scrollbar is part of the scroll container (or of the viewport), so pointer events over it
// target the container as in a browser; this is the default action that follows a primary press.
public sealed partial class InteractivePage
{
    private enum BarPart : byte
    {
        None,
        ButtonStart,
        ButtonEnd,
        TrackBefore,
        TrackAfter,
        Thumb,
    }

    private struct BarDrag
    {
        public bool Active;
        public int Fragment; // the scroll container's fragment, or -1 for the viewport
        public bool Vertical;
        public double StartPointer;
        public double StartOffset;
        public double ScrollPerPixel;
    }

    private BarDrag _barDrag;

    // Finds the scrollbar part under a viewport point: the viewport's bars first (they are above everything), then those of the scroll
    // container the pointer is over.
    private bool FindScrollbar(double px, double py, int hitFragment, out int fragment, out ScrollbarAxis axis, out ScrollRange range, out BarPart part)
    {
        fragment = -1;
        axis = default;
        range = default;
        part = BarPart.None;
        BoxTree boxes = _page.Boxes;
        byte vpBars = boxes.ViewportBars;
        double vw = _options.ViewportWidth, vh = _options.ViewportHeight;
        if (vpBars != 0 && !boxes.Root.IsNull)
        {
            ref readonly ComputedValues rv = ref boxes.Root.Values;
            range = _hits.ViewportRange;
            PlaceViewportBars(in rv, vpBars, vw, vh, in range, out ScrollbarAxis vv, out ScrollbarAxis vh2);
            ViewportOffset(out double ox, out double oy);
            if ((vpBars & ScrollbarBits.Vertical) != 0 && PartAt(in vv, px, py, range.MinY, range.MaxY, oy, out part))
            {
                axis = vv;
                return true;
            }

            if ((vpBars & ScrollbarBits.Horizontal) != 0 && PartAt(in vh2, px, py, range.MinX, range.MaxX, ox, out part))
            {
                axis = vh2;
                return true;
            }
        }

        for (int f = hitFragment; f >= 0; f = _hits.ContainingOf(f))
        {
            if (!_hits.IsScrollContainer(f))
            {
                continue;
            }

            Box box = _page.Boxes.Make(_page.Fragments.Make(f).Box.Index);
            byte bars = boxes.BarsOf(box.Index);
            if (bars == 0 || !_hits.MapPoint(f, px, py, out double qx, out double qy))
            {
                continue;
            }

            range = _hits.RangeOf(f);
            PlaceBoxBars(f, box, bars, in range, out ScrollbarAxis av, out ScrollbarAxis ah);
            (double cx, double cy) = _page.Scroll.GetOffset(_page.Fragments, box);
            if ((bars & ScrollbarBits.Vertical) != 0 && PartAt(in av, qx, qy, range.MinY, range.MaxY, cy, out part))
            {
                axis = av;
                fragment = f;
                return true;
            }

            if ((bars & ScrollbarBits.Horizontal) != 0 && PartAt(in ah, qx, qy, range.MinX, range.MaxX, cx, out part))
            {
                axis = ah;
                fragment = f;
                return true;
            }

            // The point is over this container but not on its bars: the containers above it have no bars under it.
            break;
        }

        return false;
    }

    private void PlaceViewportBars(in ComputedValues rv, byte vpBars, double vw, double vh, in ScrollRange range, out ScrollbarAxis vertical, out ScrollbarAxis horizontal)
    {
        (double width, double height) = ScrollbarBits.ViewportSize(_page.Boxes);
        bool v = (vpBars & ScrollbarBits.Vertical) != 0, rtl = rv.Direction == DirectionKind.Rtl;
        ScrollbarGeometry.Place(vpBars, rtl, width, height, ScrollbarBits.ViewportCustom(_page.Boxes), 0, 0, vw, vh, v && rtl ? width : 0, v && !rtl ? width : 0,
            (vpBars & ScrollbarBits.Horizontal) != 0 ? height : 0, in range, out vertical, out horizontal);
    }

    private void PlaceBoxBars(int f, Box box, byte bars, in ScrollRange range, out ScrollbarAxis vertical, out ScrollbarAxis horizontal)
    {
        ref readonly ComputedValues v = ref box.Values;
        Rect abs = _hits.AbsoluteBox(f);
        Insets border = _page.Fragments.Make(f).Border;
        ScrollbarBits.Gutters(in v, bars, out double gl, out double gr, out double gb);
        ScrollbarGeometry.Place(bars, v.Direction == DirectionKind.Rtl, ScrollbarBits.Width(in v), ScrollbarBits.Height(in v), v.CustomScrollbar, abs.X + border.Left, abs.Y + border.Top, Math.Max(0, abs.Width - border.Horizontal), Math.Max(0, abs.Height - border.Vertical), gl, gr, gb, in range, out vertical, out horizontal);
    }

    // The square where two bars meet. A press there reaches no bar, but it is not content either.
    private static bool InCorner(byte bars, in ScrollbarAxis vertical, in ScrollbarAxis horizontal, double x, double y) =>
        (bars & 3) == 3
        && x >= vertical.X && x < vertical.X + vertical.Thickness
        && y >= horizontal.Y && y < horizontal.Y + horizontal.Thickness;

    /// <summary>
    /// Tells whether a point is on a classic scrollbar part (thumb, track, arrow button or corner) of the viewport or of the scroll
    /// container under it, at the current scroll offsets and transforms. A host asks before it starts a text selection or another
    /// drag on a primary press, because a press on a scrollbar scrolls and the page's content does not take it. It is the same lookup a
    /// primary press runs, so it is false for overlay and hidden scrollbars (<c>scrollbar-width: none</c>) and outside any.
    /// </summary>
    /// <param name="x">The horizontal position in viewport CSS px, as pointer input is given.</param>
    /// <param name="y">The vertical position in viewport CSS px.</param>
    /// <returns><see langword="true"/> when the point is on a scrollbar.</returns>
    /// <remarks>Call it on the thread that drives the page. It changes no scroll offset and fires no event.</remarks>
    public bool HitsScrollbar(double x, double y)
    {
        FlushPending();
        BoxTree boxes = _page.Boxes;
        byte vpBars = boxes.ViewportBars;
        if (vpBars != 0 && !boxes.Root.IsNull)
        {
            if (FindScrollbar(x, y, -1, out _, out _, out _, out _))
            {
                return true;
            }

            ref readonly ComputedValues rv = ref boxes.Root.Values;
            ScrollRange vr = _hits.ViewportRange;
            PlaceViewportBars(in rv, vpBars, _options.ViewportWidth, _options.ViewportHeight, in vr, out ScrollbarAxis vv, out ScrollbarAxis vh);
            if (InCorner(vpBars, in vv, in vh, x, y))
            {
                return true;
            }
        }

        if (!_hits.HitTest(x, y, out HitResult hit) || hit.Fragment.IsNull)
        {
            return false;
        }

        if (FindScrollbar(x, y, hit.Fragment.Index, out _, out _, out _, out _))
        {
            return true;
        }

        // The corner of the nearest scroll container the point is over, found the way FindScrollbar walks.
        for (int f = hit.Fragment.Index; f >= 0; f = _hits.ContainingOf(f))
        {
            if (!_hits.IsScrollContainer(f))
            {
                continue;
            }

            Box box = boxes.Make(_page.Fragments.Make(f).Box.Index);
            byte bars = boxes.BarsOf(box.Index);
            if (bars == 0 || !_hits.MapPoint(f, x, y, out double qx, out double qy))
            {
                continue;
            }

            ScrollRange range = _hits.RangeOf(f);
            PlaceBoxBars(f, box, bars, in range, out ScrollbarAxis av, out ScrollbarAxis ah);
            return InCorner(bars, in av, in ah, qx, qy);
        }

        return false;
    }

    private static bool PartAt(in ScrollbarAxis a, double x, double y, double min, double max, double offset, out BarPart part)
    {
        part = BarPart.None;
        double across = a.Vertical ? x - a.X : y - a.Y;
        double along = a.Vertical ? y - a.Y : x - a.X;
        if (across < 0 || across >= a.Thickness || along < 0 || along >= a.Length)
        {
            return false;
        }

        if (a.HasButtons && along < a.Thickness)
        {
            part = BarPart.ButtonStart;
        }
        else if (a.HasButtons && along >= a.Length - a.Thickness)
        {
            part = BarPart.ButtonEnd;
        }
        else
        {
            if (!(max > min))
            {
                // A bar with nothing to scroll still takes the press.
                return true;
            }

            double start = a.ThumbStart((offset - min) / (max - min));
            part = along < start ? BarPart.TrackBefore : (along >= start + a.ThumbLength ? BarPart.TrackAfter : BarPart.Thumb);
        }

        return true;
    }

    // The default action of a primary press on a scrollbar: a button scrolls a line, the track a page towards the pointer, the thumb starts a drag.
    private InputOutcome ScrollbarPress(in PointerInput p, int hitFragment, out bool found)
    {
        found = FindScrollbar(p.X, p.Y, hitFragment, out int fragment, out ScrollbarAxis axis, out ScrollRange range, out BarPart part);
        if (!found || part == BarPart.None)
        {
            return InputOutcome.None;
        }

        double ox, oy;
        if (fragment < 0)
        {
            ViewportOffset(out ox, out oy);
        }
        else
        {
            Box box = _page.Boxes.Make(_page.Fragments.Make(fragment).Box.Index);
            (ox, oy) = _page.Scroll.GetOffset(_page.Fragments, box);
        }

        double current = axis.Vertical ? oy : ox;
        double line = _io.LineScrollPixels;
        double page = Math.Max(1, axis.Client * _io.PageScrollFraction);
        double target = current;
        switch (part)
        {
            case BarPart.ButtonStart: target = current - line; break;
            case BarPart.ButtonEnd: target = current + line; break;
            case BarPart.TrackBefore: target = current - page; break;
            case BarPart.TrackAfter: target = current + page; break;
            case BarPart.Thumb:
                _barDrag = new BarDrag
                {
                    Active = true,
                    Fragment = fragment,
                    Vertical = axis.Vertical,
                    StartPointer = axis.Vertical ? p.Y : p.X,
                    StartOffset = current,
                    ScrollPerPixel = axis.ScrollPerThumbPixel(axis.Vertical ? range.MaxY - range.MinY : range.MaxX - range.MinX),
                };
                return InputOutcome.None;
        }

        return ScrollBarTo(fragment, axis.Vertical, target, ox, oy);
    }

    private InputOutcome ScrollBarTo(int fragment, bool vertical, double offset, double ox, double oy)
    {
        double nx = vertical ? ox : offset, ny = vertical ? offset : oy;
        bool moved = fragment < 0 ? ScrollViewportRaw(nx, ny) : SetContainerScroll(fragment, nx, ny);
        return moved ? InputOutcome.Scrolled : InputOutcome.None;
    }

    // While the thumb is held, the scroll position follows the pointer in proportion to the thumb's travel.
    private InputOutcome ContinueBarDrag(in PointerInput p)
    {
        if (p.Action is PointerAction.Up or PointerAction.Cancel)
        {
            _barDrag = default;
            return InputOutcome.None;
        }

        if ((p.Buttons & MouseButtons.Primary) == 0)
        {
            // The release happened where no input reached us.
            _barDrag = default;
            return InputOutcome.None;
        }

        double pos = _barDrag.Vertical ? p.Y : p.X;
        double target = _barDrag.StartOffset + ((pos - _barDrag.StartPointer) * _barDrag.ScrollPerPixel);
        double ox, oy;
        if (_barDrag.Fragment < 0)
        {
            ViewportOffset(out ox, out oy);
        }
        else
        {
            Box box = _page.Boxes.Make(_page.Fragments.Make(_barDrag.Fragment).Box.Index);
            (ox, oy) = _page.Scroll.GetOffset(_page.Fragments, box);
        }

        return ScrollBarTo(_barDrag.Fragment, _barDrag.Vertical, target, ox, oy);
    }
}
