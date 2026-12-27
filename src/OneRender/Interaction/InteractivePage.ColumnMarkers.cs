using OneRender.Layout;
using RecursiveAI.OneHtml;

namespace OneRender.Interaction;

// CSS Multicol 2 and CSS Overflow 5 section 3.1: the markers of a multicol container's columns, and the current scroll target a marker takes
// when it is activated or focused.
public sealed partial class InteractivePage
{
    // The marker a scrolling operation with a target made current in each container, until the container is scrolled any other way (CSS Overflow 5
    // section 2.1, "current scroll target"): the container's source index to (the element the marker is for, or the container itself with a
    // column, the column or -1, and where the container was scrolled to).
    private readonly Dictionary<int, (int Target, int Column, double X, double Y)> _scrollTargets = [];

    // The containers, and the marked elements, are kept by their index in the document, which changes when its nodes are numbered anew.
    private void RemapScrollTargets(ReadOnlySpan<int> oldToNew)
    {
        if (_scrollTargets.Count == 0)
        {
            return;
        }

        var old = new List<KeyValuePair<int, (int Target, int Column, double X, double Y)>>(_scrollTargets);
        _scrollTargets.Clear();
        foreach ((int container, (int target, int column, double x, double y)) in old)
        {
            if (container < oldToNew.Length && oldToNew[container] >= 0 && target < oldToNew.Length)
            {
                _scrollTargets[oldToNew[container]] = (target < 0 ? target : oldToNew[target], column, x, y);
            }
        }
    }

    // Remembers that a marker made its target the container's current scroll target, with the container where it is now.
    private void SetCurrentScrollTarget(Node container, int target, int column)
    {
        if (!ScrollTarget(container, out bool viewport, out int fragment))
        {
            return;
        }

        EventualScrollState(viewport, fragment, out double x, out double y, out _);
        _scrollTargets[container.Index] = (target, column, x, y);
        _controlsVersion = -1;
    }

    // A scroll with a target makes it the current scroll target of the containers it moves (CSS Overflow 5 section 2.1). Kept only where markers
    // will ask for it.
    private void NoteScrollTarget(Node container, Node element)
    {
        if (!container.IsNull && (_page.Styled.ScrollParts.Count > 0 || TargetGroupAnchors().Length > 0))
        {
            SetCurrentScrollTarget(container, element.Index, -1);
        }
    }

    // The target a marker made current, while the container still stands where that left it; otherwise the memory is dropped.
    private bool TryCurrentScrollTarget(Node container, bool viewport, int fragment, out int target, out int column)
    {
        target = column = -1;
        if (_scrollTargets.Count == 0 || !_scrollTargets.TryGetValue(container.Index, out var t))
        {
            return false;
        }

        BoxScrollState(viewport, fragment, out double x, out double y, out _);
        EventualScrollState(viewport, fragment, out x, out y, out _);
        if (Math.Abs(x - t.X) > ScrollEdgeTolerance || Math.Abs(y - t.Y) > ScrollEdgeTolerance)
        {
            _scrollTargets.Remove(container.Index);
            return false;
        }

        target = t.Target;
        column = t.Column;
        return true;
    }

    // The scroll positions of a container's columns along its scrolling axis, in the order of the columns: where it would be scrolled to put each
    // column at the start of the scrollport.
    private bool ColumnPositions(Node scroller, out List<double> positions, out bool horizontal, out double port, out double range, out double offset)
    {
        positions = [];
        horizontal = true;
        port = range = offset = 0;
        if (!ScrollTarget(scroller, out bool viewport, out int fragment))
        {
            return false;
        }

        List<Fragment> columns = _page.ColumnFragmentsOf(scroller.Index);
        if (columns.Count == 0)
        {
            return false;
        }

        BoxScrollState(viewport, fragment, out double x, out double y, out ScrollRange r);
        // The columns run along the axis they are spread on (a wrapped row of columns spreads down, an ordinary multicol across).
        Rect first = columns[0].BorderBox, last = columns[^1].BorderBox;
        horizontal = Math.Abs(last.X - first.X) >= Math.Abs(last.Y - first.Y);
        Rect view = viewport ? _queries.ViewportRect() : _queries.ScrollportOf(fragment);
        Fragment host = columns[0].Parent;
        double origin = horizontal ? host.Border.Left : host.Border.Top;
        foreach (Fragment c in columns)
        {
            Rect b = c.BorderBox;
            positions.Add((horizontal ? b.X : b.Y) - origin);
        }

        port = horizontal ? view.Width : view.Height;
        range = horizontal ? r.MaxX - r.MinX : r.MaxY - r.MinY;
        offset = horizontal ? x - r.MinX : y - r.MinY;
        return true;
    }

    // The container's current column: chosen from the column positions as a target is (CSS Overflow 5 section 3.1.8).
    private int CurrentColumn(Node scroller)
    {
        if (!ScrollTarget(scroller, out bool viewport, out int fragment))
        {
            return -1;
        }

        if (TryCurrentScrollTarget(scroller, viewport, fragment, out int target, out int column) && target == scroller.Index && column >= 0)
        {
            return column;
        }

        if (!ColumnPositions(scroller, out List<double> raw, out _, out double port, out double range, out double offset))
        {
            return -1;
        }

        double[] positions = [.. raw];
        double chosen = range > 0 ? ChoosePosition(positions, offset, port, range) : positions[0];
        return Array.IndexOf(positions, chosen);
    }

    // The current column of every container with column markers, as sorted (container, column) pairs.
    private (int Owner, int Column)[] CurrentColumns()
    {
        StyledTreeColumns(out Dictionary<int, int> hosts);
        if (hosts.Count == 0)
        {
            return [];
        }

        var list = new List<(int, int)>();
        foreach ((int owner, int made) in hosts)
        {
            if (made > 0 && CurrentColumn(_page.Document.GetNode(owner)) is var c and >= 0)
            {
                list.Add((owner, c));
            }
        }

        list.Sort();
        return [.. list];
    }

    // The current column each container's markers are drawn for now: the column the page was built or last restyled with (the first until told).
    private (int Owner, int Column)[] ColumnsAsBuilt()
    {
        StyledTreeColumns(out Dictionary<int, int> hosts);
        if (hosts.Count == 0)
        {
            return [];
        }

        var list = new List<(int, int)>();
        foreach ((int owner, int made) in hosts)
        {
            if (made > 0)
            {
                list.Add((owner, _page.Scroll.Columns.CurrentOf(owner)));
            }
        }

        list.Sort();
        return [.. list];
    }

    private void StyledTreeColumns(out Dictionary<int, int> hosts) => hosts = _page.Styled.ColumnMarkerHosts;

    // A click or Enter on a column marker: the container scrolls to put the column at the start of its scrollport, and the column becomes the
    // current one while the container stays there.
    private bool ActivateColumnMarker(Node container, int column)
    {
        if (!ColumnPositions(container, out List<double> positions, out bool horizontal, out _, out _, out _) || column < 0 || column >= positions.Count)
        {
            return false;
        }

        ScrollTarget(container, out bool viewport, out _);
        ScrollToOptions o = horizontal ? new ScrollToOptions { Left = positions[column] } : new ScrollToOptions { Top = positions[column] };
        bool moved = viewport ? ScrollViewportToCore(horizontal ? positions[column] : ViewportX(), horizontal ? ViewportY() : positions[column]) : ScrollTo(container, in o);
        SetCurrentScrollTarget(container, container.Index, column);
        return moved;
    }

    private double ViewportX()
    {
        ViewportOffset(out double x, out _);
        return x;
    }

    private double ViewportY()
    {
        ViewportOffset(out _, out double y);
        return y;
    }
}
