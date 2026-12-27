using OneRender.Layout;
using OneRender.Style;
using OneRender.Tree;

namespace OneRender.Interaction;

// app-region (the non-standard property shells use to mark the parts of a frameless window that move it). A host with its own window frame
// asks, at a pointer press, whether the point drags the window.
public sealed partial class LayoutQueries
{
    /// <summary>
    /// What <c>app-region</c> says at a point of the viewport. The border box of every element with <c>app-region: drag</c> is a drag region and
    /// the border box of every <c>app-region: no-drag</c> element is cut out of it; where boxes overlap, the element later in document order wins.
    /// Elements that generate no box (<c>display: none</c>) take no part. Clipping by an ancestor's overflow is not applied, as in the shells that
    /// invented the property.
    /// </summary>
    /// <param name="x">The x position in CSS pixels from the viewport's left edge.</param>
    /// <param name="y">The y position in CSS pixels from the viewport's top edge.</param>
    /// <returns><see cref="AppRegionKind.Drag"/> where the window should move, <see cref="AppRegionKind.NoDrag"/> inside a cut-out, otherwise <see cref="AppRegionKind.None"/>.</returns>
    /// <remarks>Walks the styled tree once, so it costs time proportional to the number of elements, and allocates nothing. Layout is brought up to date first.</remarks>
    public AppRegionKind GetAppRegion(double x, double y)
    {
        Sync();
        AppRegionKind result = AppRegionKind.None;
        StyledNode root = _styled.Root;
        if (root.IsNull)
        {
            return result;
        }

        // Document order without recursion: a hostile tree is deep.
        StyledNode n = root;
        while (!n.IsNull)
        {
            if (n.Kind == StyledNodeKind.Element && n.Values.AppRegion != AppRegionKind.None)
            {
                Rect r = GetBoundingClientRect(n);
                if (r.Width > 0 && r.Height > 0 && x >= r.X && x < r.X + r.Width && y >= r.Y && y < r.Y + r.Height)
                {
                    result = n.Values.AppRegion;
                }
            }

            StyledNode next = n.FirstChild;
            while (next.IsNull && !n.IsNull)
            {
                next = n.NextSibling;
                if (next.IsNull)
                {
                    n = n.Parent;
                }
            }

            n = next;
        }

        return result;
    }
}
