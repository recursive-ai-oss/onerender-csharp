using System.Collections.Generic;
using System.Linq;
using System.Threading;
using OneRender.Layout;
using OneRender.Style;
using OneRender.Tree;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Css;

namespace OneRender;

// CSS Conditional 5 section 5 and CSS Containment 3: the cascade has no layout, so the page measures its query containers (the content box of
// each element whose container-type is size or inline-size) and hands the sizes back to the cascade, which restyles what the queries reach.
public sealed partial class HtmlPage
{
    // The containers as last measured, in styled-node order: the node, and its content box in px.
    private int[] _cqNode = [];
    private double[] _cqW = [];
    private double[] _cqH = [];
    private int _cqCount;

    // The source-node indices of the containers whose size differed in the last measurement.
    private readonly List<int> _cqChanged = [];

    /// <summary>The document nodes of the containers the last <see cref="MeasureContainers"/> found changed (new or resized).</summary>
    internal List<int> ChangedContainers => _cqChanged;

    /// <summary>The times the page may always be laid out again because a container query answered differently after a size it measured.</summary>
    internal const int MaxContainerPasses = 4;

    /// <summary>The most times it is laid out again while each pass settles the containers of one more level of nesting.</summary>
    internal const int MaxNestedContainerPasses = 64;

    /// <summary>The pass from which the layouts of a settle loop keep the automatic scrollbars they have shown (<see cref="Tree.BoxTree.HoldScrollbars"/>).</summary>
    internal const int ScrollbarHoldPass = 2;

    /// <summary>
    /// Whether pass <paramref name="pass"/> (from 0) may give the cascade the measured sizes. Sizes settle from the outermost container inwards,
    /// so containers nested deeper than <see cref="MaxContainerPasses"/> need a pass a level; beyond that number a pass is allowed only when the
    /// shallowest container still to settle is deeper than at the pass before, which ends a query that answers back and forth.
    /// </summary>
    /// <param name="pass">The pass about to run.</param>
    /// <param name="given">The sizes the cascade has.</param>
    /// <param name="depth">The depth found at the pass before; -1 at the start.</param>
    internal bool MaySettleContainers(int pass, ContainerSizes given, ref int depth)
    {
        if (pass < MaxContainerPasses - 1)
        {
            return true;
        }

        int before = depth;
        depth = ShallowestUnsettled(given);
        return pass < MaxContainerPasses || (pass < MaxNestedContainerPasses && depth > before);
    }

    // The element depth of the outermost container whose size the cascade does not have as measured, or has although it is no longer measured.
    private int ShallowestUnsettled(ContainerSizes given)
    {
        Document? doc = Styled.SourceDocument;
        int least = int.MaxValue;
        var measured = new HashSet<int>(_cqCount);
        for (int k = 0; doc is not null && k < _cqCount; k++)
        {
            int source = Styled.SourceIndexOf(_cqNode[k]);
            measured.Add(source);
            if (!HasSize(given, doc, k))
            {
                least = Math.Min(least, DepthOf(doc.GetNode(source)));
            }
        }

        foreach ((Node node, ContainerSize _) in given.Entries)
        {
            if (!measured.Contains(node.Index))
            {
                least = Math.Min(least, DepthOf(node));
            }
        }

        return least;

        static int DepthOf(Node n)
        {
            int depth = 0;
            for (Node p = n.FlatParent; p.IsElement; p = p.FlatParent)
            {
                depth++;
            }

            return depth;
        }
    }

    /// <summary>True when the page has style rows with a <c>container-type</c>, so measuring is worth doing.</summary>
    internal bool MayHaveContainers => Styled.Styles.HasContainers;

    /// <summary>
    /// Measures every query container against the laid-out page and remembers the sizes. Returns true when they differ from the ones the
    /// previous call remembered (a container appeared, vanished or changed size). Allocates only when the number of containers grows.
    /// </summary>
    internal bool MeasureContainers()
    {
        StyledTree st = Styled;
        if (!st.Styles.HasContainers)
        {
            bool had = _cqCount != 0;
            _cqCount = 0;
            return had;
        }

        _cqChanged.Clear();
        bool changed = false;
        int n = 0;
        for (int i = 0; i < st.Count; i++)
        {
            if (st.IsFreeSlot(i) || (StyledNodeKind)st.KindOf(i) != StyledNodeKind.Element || st.SourceIndexOf(i) < 0)
            {
                continue;
            }

            ref readonly ComputedValues v = ref st.Styles[st.StyleOf(i)];
            // An SVG foreignObject is not a size query container (CSS Conditional 5, size containers).
            if (!v.IsSizeQueryContainer || st.Make(i).TagName.Equals("foreignObject", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            Box box = Boxes.PrincipalBox(st.Make(i));
            Fragment f = box.IsNull ? default : Fragments.FragmentOf(box);
            if (f.IsNull)
            {
                continue;
            }

            Rect bb = f.BorderBox;
            double w = bb.Width - f.Border.Horizontal - f.Padding.Horizontal;
            double h = bb.Height - f.Border.Vertical - f.Padding.Vertical;
            if (ScrollbarBits.Applies(in box.Values))
            {
                // CSS Conditional 5, size containment: a scrollbar that only appears because of what the container holds does not shrink
                // what queries and container units see, or the two could chase each other; scrollbars that are always there do.
                byte bars = (byte)((box.Values.OverflowY == Style.OverflowKind.Scroll ? ScrollbarBits.Vertical : 0)
                    | (box.Values.OverflowX == Style.OverflowKind.Scroll ? ScrollbarBits.Horizontal : 0));
                ScrollbarBits.Gutters(in box.Values, bars, out double left, out double right, out double bottom);
                w -= left + right;
                h -= bottom;
            }

            // CSS Viewport 1 §4: container queries and container units are in CSS px, not multiplied by the container's effective zoom.
            double zoom = v.Zoom;
            w = Math.Max(0, w) / zoom;
            h = Math.Max(0, h) / zoom;

            // CSS Conditional 5 section 5: an inline-size container answers no query about its block size and no unit resolves against it, so
            // a change of that size alone (its contents wrapping anew) is no reason to style anything again.
            if (v.Ext.ContainerType != 2)
            {
                if (v.WritingMode == Style.WritingModeKind.HorizontalTb)
                {
                    h = 0;
                }
                else
                {
                    w = 0;
                }
            }
            if (n == _cqNode.Length)
            {
                int size = Math.Max(8, n * 2);
                Array.Resize(ref _cqNode, size);
                Array.Resize(ref _cqW, size);
                Array.Resize(ref _cqH, size);
            }

            if (n >= _cqCount || _cqNode[n] != i || _cqW[n] != w || _cqH[n] != h)
            {
                changed = true;
                _cqChanged.Add(st.SourceIndexOf(i));
            }

            _cqNode[n] = i;
            _cqW[n] = w;
            _cqH[n] = h;
            n++;
        }

        changed |= n != _cqCount;
        _cqCount = n;
        return changed;
    }

    /// <summary>True when <paramref name="sizes"/> holds exactly the remembered containers at their remembered sizes. Allocates nothing.</summary>
    internal bool ContainersMatch(ContainerSizes sizes)
    {
        if (sizes.Count != _cqCount)
        {
            return false;
        }

        Document? doc = Styled.SourceDocument;
        for (int k = 0; doc is not null && k < _cqCount; k++)
        {
            if (!HasSize(sizes, doc, k))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Adds to <see cref="ChangedContainers"/> the containers <paramref name="sizes"/> has no or another size for although they measured as
    /// before (an element that took another's place in the styled tree at the same size), and the elements it has a size for that are no
    /// containers any more: what resolved a unit against one of those has to resolve it again.
    /// </summary>
    internal void AddUnmatchedContainers(ContainerSizes sizes)
    {
        Document? doc = Styled.SourceDocument;
        if (doc is null)
        {
            return;
        }

        var measured = new HashSet<int>(_cqCount);
        for (int k = 0; k < _cqCount; k++)
        {
            int source = Styled.SourceIndexOf(_cqNode[k]);
            measured.Add(source);
            if (!HasSize(sizes, doc, k) && !_cqChanged.Contains(source))
            {
                _cqChanged.Add(source);
            }
        }

        foreach ((Node node, ContainerSize _) in sizes.Entries)
        {
            if (!measured.Contains(node.Index) && !Styled.FindBySource(node.Index).IsNull)
            {
                _cqChanged.Add(node.Index);
            }
        }
    }

    private bool HasSize(ContainerSizes sizes, Document doc, int k) =>
        sizes.TryGetSize(doc.GetNode(Styled.SourceIndexOf(_cqNode[k])), out ContainerSize size) && size.Width == _cqW[k] && size.Height == _cqH[k];

    /// <summary>The remembered container sizes as the table the cascade takes.</summary>
    internal ContainerSizes RememberedContainerSizes()
    {
        Document? doc = Styled.SourceDocument;
        if (doc is null || _cqCount == 0)
        {
            return ContainerSizes.Empty;
        }

        var list = new List<KeyValuePair<Node, ContainerSize>>(_cqCount);
        for (int k = 0; k < _cqCount; k++)
        {
            list.Add(new KeyValuePair<Node, ContainerSize>(doc.GetNode(Styled.SourceIndexOf(_cqNode[k])), new ContainerSize(_cqW[k], _cqH[k])));
        }

        return ContainerSizes.Create(list);
    }

    /// <summary>The most times the page is built again because a multicol container had a different number of columns than the markers made for it.</summary>
    internal const int MaxColumnMarkerPasses = 3;

    /// <summary>True when some container has column scroll markers, so counting its columns is worth doing.</summary>
    internal bool HasColumnMarkerHosts => Styled.ColumnMarkerHosts.Count > 0;

    /// <summary>
    /// Counts the columns of each multicol container that has column scroll markers and remembers the counts. Returns true when a count differs
    /// from the number of markers the page was built with, so the page has to be built again.
    /// </summary>
    internal bool SyncColumnMarkers()
    {
        StyledTree st = Styled;
        if (st.ColumnMarkerHosts.Count == 0 || Scroll.Columns is not { } state)
        {
            return false;
        }

        bool stale = false;
        foreach ((int source, int made) in st.ColumnMarkerHosts.ToList())
        {
            int columns = ColumnFragmentsOf(source).Count;
            state.Counts[source] = columns;
            stale |= columns != made;
        }

        return stale;
    }

    /// <summary>The column fragments of the multicol container made for the document node, in order; empty when it has none.</summary>
    internal List<Fragment> ColumnFragmentsOf(int source)
    {
        var list = new List<Fragment>();
        StyledNode sn = Styled.FindBySource(source);
        if (sn.IsNull)
        {
            return list;
        }

        Box box = Boxes.PrincipalBox(sn);
        Fragment f = box.IsNull ? default : Fragments.FragmentOf(box);
        if (f.IsNull)
        {
            return list;
        }

        for (Fragment c = f.FirstChild; !c.IsNull; c = c.NextSibling)
        {
            if (c.Kind == FragmentKind.Column)
            {
                list.Add(c);
            }
        }

        return list;
    }
}
