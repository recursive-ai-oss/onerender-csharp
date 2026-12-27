using OneRender.Style;
using OneRender.Tree;

namespace OneRender.Layout;

/// <summary>
/// The last remembered size of each element with <c>contain-intrinsic-size: auto</c> (CSS Sizing 4 §5.2.1): the content box it had
/// at the last frame in which it did not skip its contents. A page keeps this from layout to layout.
/// </summary>
internal sealed class RememberedSizes
{
    private const int MaxEntries = 4096;

    internal struct Entry
    {
        /// <summary>NaN for an axis that did not have <c>auto</c> when recorded.</summary>
        public double Width, Height;

        /// <summary>Whether the box lay outside the viewport then, which is when content-visibility: auto skips it.</summary>
        public bool OffScreen;
    }

    // Kept by the element's node in the document, which stays the same when the styled tree is built again.
    private Dictionary<int, Entry> _sizes = new();

    public int Count => _sizes.Count;

    public bool TryGet(int node, out Entry entry) => _sizes.TryGetValue(node, out entry);

    public void Set(int node, Entry entry)
    {
        if (_sizes.Count < MaxEntries || _sizes.ContainsKey(node))
        {
            _sizes[node] = entry;
        }
    }

    public void Forget(int node) => _sizes.Remove(node);

    // The document's nodes were numbered anew; an element that left the document forgets.
    public void Renumber(ReadOnlySpan<int> oldToNew, HashSet<int>? left)
    {
        if (_sizes.Count == 0)
        {
            return;
        }

        var moved = new Dictionary<int, Entry>(_sizes.Count);
        foreach (KeyValuePair<int, Entry> pair in _sizes)
        {
            int node = pair.Key;
            if (node < oldToNew.Length && oldToNew[node] >= 0 && left?.Contains(node) != true)
            {
                moved[oldToNew[node]] = pair.Value;
            }
        }

        _sizes = moved;
    }

    // Whether the box skips its contents: always under content-visibility: hidden, and off screen under auto.
    public static bool Skips(in ComputedValues v, in Entry entry) =>
        v.ContentVisibility == ContentVisibilityKind.Hidden || (v.ContentVisibility == ContentVisibilityKind.Auto && entry.OffScreen);

    /// <summary>The <c>contain-intrinsic-width</c> or <c>height</c> a contained box is sized with, NaN for none.</summary>
    public double Of(Box box, in ComputedValues v, bool width)
    {
        double length = width ? v.ContainIntrinsicWidth : v.ContainIntrinsicHeight;
        if (_sizes.Count == 0 || (v.RemembersSize & (width ? 1 : 2)) == 0 || box.Node.IsNull || box.IsAnonymous
            || !TryGet(box.Node.Tree!.SourceIndexOf(box.Node.Index), out Entry e) || !Skips(in v, in e))
        {
            return length;
        }

        // The sizes are kept as they lie on the page; a box in a turned frame reads them the other way round.
        double kept = width == (v.Frame == FlowFrame.HorizontalTb) ? e.Width : e.Height;
        return double.IsNaN(kept) ? length : kept;
    }
}
