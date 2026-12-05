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
            double t = ScrollbarBits.Thickness(in rv);
            range = _hits.ViewportRange;
            ScrollbarGeometry.Place(vpBars, rv.Direction == DirectionKind.Rtl, t, 0, 0, vw, vh, (vpBars & ScrollbarBits.Vertical) != 0 && rv.Direction == DirectionKind.Rtl ? t : 0, (vpBars & ScrollbarBits.Vertical) != 0 && rv.Direction != DirectionKind.Rtl ? t : 0, (vpBars & ScrollbarBits.Horizontal) != 0 ? t : 0, in range, out ScrollbarAxis vv, out ScrollbarAxis vh2);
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

            ref readonly ComputedValues v = ref box.Values;
            Rect abs = _hits.AbsoluteBox(f);
            Insets border = _page.Fragments.Make(f).Border;
            ScrollbarBits.Gutters(in v, bars, out double gl, out double gr, out double gb);
            range = _hits.RangeOf(f);
            ScrollbarGeometry.Place(bars, v.Direction == DirectionKind.Rtl, ScrollbarBits.Thickness(in v), abs.X + border.Left, abs.Y + border.Top, Math.Max(0, abs.Width - border.Horizontal), Math.Max(0, abs.Height - border.Vertical), gl, gr, gb, in range, out ScrollbarAxis av, out ScrollbarAxis ah);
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
