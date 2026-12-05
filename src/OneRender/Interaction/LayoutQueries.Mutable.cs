using OneRender.Layout;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;

namespace OneRender.Interaction;

// The queries for script, which holds MutableNode handles: each one first commits the document's pending edits and brings the page up to
// date (CSSOM View §6: a layout query sees every edit made before it), then answers from the page's current layout.
public sealed partial class LayoutQueries
{
    // The queries and the node to ask them about, after the flush. False when no page shows the node: these queries belong to a page that
    // follows no mutable document, the node belongs to another document, or it is the null node. Every member then gives its no-box answer.
    // The page may have been rebuilt by the flush, so the answer comes from the page's current queries, not from this object.
    private bool Resolve(MutableNode element, out LayoutQueries queries, out Node node)
    {
        queries = this;
        node = default;
        if (_owner is null || !_owner.TryNodeOf(element, out node) || node.IsNull)
        {
            return false;
        }

        queries = _owner.CurrentQueries;
        return true;
    }

    /// <summary><c>getClientRects()</c> for a node of a mutable document, after committing its pending edits.</summary>
    /// <param name="element">The element.</param>
    /// <param name="rects">Receives the rectangles in the viewport; extra ones are dropped.</param>
    /// <returns>The number written; 0 when no page shows the element or it has no box.</returns>
    public int GetClientRects(MutableNode element, Span<Rect> rects) => Resolve(element, out LayoutQueries q, out Node n) ? q.GetClientRects(n, rects) : 0;

    /// <summary><c>getBoundingClientRect()</c> for a node of a mutable document, after committing its pending edits.</summary>
    /// <param name="element">The element.</param>
    /// <returns>The rectangle in viewport coordinates, in fractional px; all zero when no page shows the element or it has no box.</returns>
    public Rect GetBoundingClientRect(MutableNode element) => Resolve(element, out LayoutQueries q, out Node n) ? q.GetBoundingClientRect(n) : default;

    /// <summary><c>offsetWidth</c> for a node of a mutable document, after committing its pending edits; 0 without a box.</summary>
    /// <param name="element">The element.</param>
    public int OffsetWidth(MutableNode element) => Resolve(element, out LayoutQueries q, out Node n) ? q.OffsetWidth(n) : 0;

    /// <summary><c>offsetHeight</c> for a node of a mutable document; see <see cref="OffsetWidth(MutableNode)"/>.</summary>
    /// <param name="element">The element.</param>
    public int OffsetHeight(MutableNode element) => Resolve(element, out LayoutQueries q, out Node n) ? q.OffsetHeight(n) : 0;

    /// <summary><c>offsetLeft</c> for a node of a mutable document; see <see cref="OffsetWidth(MutableNode)"/>.</summary>
    /// <param name="element">The element.</param>
    public int OffsetLeft(MutableNode element) => Resolve(element, out LayoutQueries q, out Node n) ? q.OffsetLeft(n) : 0;

    /// <summary><c>offsetTop</c> for a node of a mutable document; see <see cref="OffsetWidth(MutableNode)"/>.</summary>
    /// <param name="element">The element.</param>
    public int OffsetTop(MutableNode element) => Resolve(element, out LayoutQueries q, out Node n) ? q.OffsetTop(n) : 0;

    /// <summary><c>offsetParent</c> for a node of a mutable document; see <see cref="OffsetParent(Node)"/>.</summary>
    /// <param name="element">The element.</param>
    /// <returns>The ancestor, or the null node when there is none or no box.</returns>
    public MutableNode OffsetParent(MutableNode element)
    {
        if (!Resolve(element, out LayoutQueries q, out Node n))
        {
            return default;
        }

        Node parent = q.OffsetParent(n);
        return parent.IsNull ? default : _owner!.MutableNodeOf(parent);
    }

    /// <summary><c>clientTop</c> for a node of a mutable document; see <see cref="ClientTop(Node)"/>.</summary>
    /// <param name="element">The element.</param>
    public int ClientTop(MutableNode element) => Resolve(element, out LayoutQueries q, out Node n) ? q.ClientTop(n) : 0;

    /// <summary><c>clientLeft</c> for a node of a mutable document; see <see cref="ClientLeft(Node)"/>.</summary>
    /// <param name="element">The element.</param>
    public int ClientLeft(MutableNode element) => Resolve(element, out LayoutQueries q, out Node n) ? q.ClientLeft(n) : 0;

    /// <summary><c>clientWidth</c> for a node of a mutable document; see <see cref="ClientWidth(Node)"/>.</summary>
    /// <param name="element">The element.</param>
    public int ClientWidth(MutableNode element) => Resolve(element, out LayoutQueries q, out Node n) ? q.ClientWidth(n) : 0;

    /// <summary><c>clientHeight</c> for a node of a mutable document; see <see cref="ClientHeight(Node)"/>.</summary>
    /// <param name="element">The element.</param>
    public int ClientHeight(MutableNode element) => Resolve(element, out LayoutQueries q, out Node n) ? q.ClientHeight(n) : 0;

    /// <summary><c>scrollWidth</c> for a node of a mutable document; see <see cref="ScrollWidth(Node)"/>.</summary>
    /// <param name="element">The element.</param>
    public int ScrollWidth(MutableNode element) => Resolve(element, out LayoutQueries q, out Node n) ? q.ScrollWidth(n) : 0;

    /// <summary><c>scrollHeight</c> for a node of a mutable document; see <see cref="ScrollWidth(Node)"/>.</summary>
    /// <param name="element">The element.</param>
    public int ScrollHeight(MutableNode element) => Resolve(element, out LayoutQueries q, out Node n) ? q.ScrollHeight(n) : 0;

    /// <summary><c>scrollLeft</c> for a node of a mutable document, in fractional px; see <see cref="ScrollLeft(Node)"/>.</summary>
    /// <param name="element">The element.</param>
    public double ScrollLeft(MutableNode element) => Resolve(element, out LayoutQueries q, out Node n) ? q.ScrollLeft(n) : 0;

    /// <summary><c>scrollTop</c> for a node of a mutable document, in fractional px; see <see cref="ScrollLeft(Node)"/>.</summary>
    /// <param name="element">The element.</param>
    public double ScrollTop(MutableNode element) => Resolve(element, out LayoutQueries q, out Node n) ? q.ScrollTop(n) : 0;
}
