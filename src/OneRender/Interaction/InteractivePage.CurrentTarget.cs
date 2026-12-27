using OneRender.Layout;
using OneRender.Style;
using OneRender.Tree;
using RecursiveAI.OneHtml;

namespace OneRender.Interaction;

// Which scroll target of a marker group is the current one (CSS Overflow 5 section 3.1.8): the one a scroll with a target was sent to while the
// container stays there, else the one chosen from the scroll position and the positions that would bring each target into view.
public sealed partial class InteractivePage
{
    // The index in `targets` (in tree order) of the current target of the scroll container, or -1 when it has none or cannot be asked.
    private int CurrentTargetOf(Node scroller, List<Node> targets)
    {
        if (targets.Count == 0 || !ScrollTarget(scroller, out bool viewport, out int fragment))
        {
            return -1;
        }

        if (TryCurrentScrollTarget(scroller, viewport, fragment, out int made, out int column) && column < 0)
        {
            // The first target met walking back in tree order from the current scroll target, else the first one.
            int at = 0;
            for (int i = 0; i < targets.Count; i++)
            {
                at = targets[i].Index <= made && (targets[at].Index > made || targets[i].Index > targets[at].Index) ? i : at;
            }

            return at;
        }

        EventualScrollState(viewport, fragment, out double x, out double y, out ScrollRange r);
        Rect port = viewport ? _queries.ViewportRect() : _queries.ScrollportOf(fragment);
        ComputedValues box = ScrollBoxValues(viewport, fragment);
        bool vertical = box.WritingMode != WritingModeKind.HorizontalTb;
        StickyPositioning.ReversedAxes(in box, out bool backX, out bool backY);
        double padLeft = PaddingOf(box.ScrollPaddingLeft, port.Width), padRight = PaddingOf(box.ScrollPaddingRight, port.Width);
        double padTop = PaddingOf(box.ScrollPaddingTop, port.Height), padBottom = PaddingOf(box.ScrollPaddingBottom, port.Height);

        // The block axis chooses first; the inline axis chooses among the targets the block axis leaves equal.
        var left = new List<int>(targets.Count);
        for (int i = 0; i < targets.Count; i++)
        {
            left.Add(i);
        }

        for (int pass = 0; pass < 2 && left.Count > 1; pass++)
        {
            bool alongX = vertical == (pass == 0);
            double range = alongX ? r.MaxX - r.MinX : r.MaxY - r.MinY;
            if (!(range > 0))
            {
                continue;
            }

            bool back = alongX ? backX : backY;
            double offset = alongX ? x - r.MinX : y - r.MinY;
            double portStart = alongX ? port.X + padLeft : port.Y + padTop;
            double portEnd = alongX ? port.Right - padRight : port.Bottom - padBottom;
            // Where the scroll is now, without the smooth scroll still to go.
            BoxScrollState(viewport, fragment, out double nowX, out double nowY, out _);
            double now = alongX ? nowX - r.MinX : nowY - r.MinY;
            var positions = new double[left.Count];
            for (int i = 0; i < left.Count; i++)
            {
                Node target = targets[left[i]];
                Rect t = _queries.GetBoundingClientRect(target);
                StyledNode sn = _page.Styled.FindBySource(target.Index);
                ScrollSnapAlignKind align = ScrollSnapAlignKind.None;
                double marginStart = 0, marginEnd = 0;
                if (!sn.IsNull)
                {
                    ComputedValues v = sn.Values;
                    align = alongX == vertical ? v.ScrollSnapAlignBlock : v.ScrollSnapAlignInline;
                    marginStart = alongX ? v.ScrollMarginLeft : v.ScrollMarginTop;
                    marginEnd = alongX ? v.ScrollMarginRight : v.ScrollMarginBottom;
                }

                double start = (alongX ? t.X : t.Y) - marginStart, end = (alongX ? t.Right : t.Bottom) + marginEnd;
                // On a reversed axis the start edge is the far one.
                ScrollSnapAlignKind physical = !back ? align : align == ScrollSnapAlignKind.End ? ScrollSnapAlignKind.Start : align == ScrollSnapAlignKind.Center ? align : ScrollSnapAlignKind.End;
                double delta = physical == ScrollSnapAlignKind.End ? end - portEnd
                    : physical == ScrollSnapAlignKind.Center ? ((start + end) / 2) - ((portStart + portEnd) / 2)
                    : start - portStart;
                double position = now + delta;
                positions[i] = back ? range - position : position;
            }

            double chosen = ChoosePosition(positions, back ? range - offset : offset, alongX ? port.Width : port.Height, range);
            int kept = 0;
            for (int i = 0; i < left.Count; i++)
            {
                if (Math.Abs(positions[i] - chosen) <= ScrollEdgeTolerance)
                {
                    left[kept++] = left[i];
                }
            }

            left.RemoveRange(kept, left.Count - kept);
        }

        return left[0];
    }

    // Where a box is scrolled to once the smooth scroll moving it has arrived.
    private void EventualScrollState(bool viewport, int fragment, out double x, out double y, out ScrollRange r)
    {
        BoxScrollState(viewport, fragment, out x, out y, out r);
        if (_smoothCount == 0)
        {
            return;
        }

        Node node = viewport ? default : NodeOfFragment(fragment);
        for (int i = 0; i < _smoothCount; i++)
        {
            if (_smooth[i].Viewport == viewport && (viewport || _smooth[i].Target.Equals(node)))
            {
                (x, y) = (_smooth[i].ToX, _smooth[i].ToY);
            }
        }
    }

    // The position, among those that would bring each target into view, that a scroll offset stands for. Positions that cannot be reached (within
    // an eighth of the scrollport, at most half the range, of either end, or beyond it) are first spread over that margin in proportion. Then it is
    // the last position at or before the offset, unless the next one is both nearer and less than half a scrollport ahead (as the reference
    // browser chooses, which is what the specification's example does for targets far apart).
    private static double ChoosePosition(ReadOnlySpan<double> raw, double offset, double port, double range)
    {
        double d = Math.Min(port / 8, range / 2);
        double min = double.MaxValue, max = double.MinValue;
        foreach (double v in raw)
        {
            if (v < d)
            {
                min = Math.Min(min, v);
            }

            if (v > range - d)
            {
                max = Math.Max(max, v);
            }
        }

        double before = double.MinValue, after = double.MaxValue, beforeRaw = 0, afterRaw = 0;
        foreach (double v in raw)
        {
            double p = v < d && d - min > 0 ? (v - min) / (d - min) * d
                : v > range - d && max - (range - d) > 0 ? ((v - (range - d)) / (max - (range - d)) * d) + (range - d)
                : v;
            if (p <= offset + ScrollEdgeTolerance)
            {
                if (p > before)
                {
                    (before, beforeRaw) = (p, v);
                }
            }
            else if (p < after)
            {
                (after, afterRaw) = (p, v);
            }
        }

        if (before == double.MinValue)
        {
            return afterRaw;
        }

        return after != double.MaxValue && after - offset < Math.Min(port / 2, offset - before) - 0.01 ? afterRaw : beforeRaw;
    }
}
