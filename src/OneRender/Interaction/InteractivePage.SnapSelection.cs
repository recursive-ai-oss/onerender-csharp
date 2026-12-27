using OneRender.Layout;
using OneRender.Tree;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;

namespace OneRender.Interaction;

// CSS Scroll Snap 1 §6.2.1: which of several areas aligned at one scroll position a container is snapped to. The choice is kept while
// only layout changes, so areas that come into line with the chosen one afterwards do not take its place.
public sealed partial class InteractivePage
{
    private const int MaxSnappedContainers = 256;

    // Snapped holds every area that was aligned when the choice was made.
    private readonly record struct SnapChoice(MutableNode X, MutableNode Y, double OffsetX, double OffsetY, MutableNode[] Snapped);

    // By the scroll container's node; the viewport's is under 0. An entry goes when something other than a re-snap moves its container.
    private readonly Dictionary<ulong, SnapChoice> _snapChoices = [];
    private readonly List<int> _alignedX = [];
    private readonly List<int> _alignedY = [];
    private readonly HashSet<int> _alignedNodes = [];

    private void ForgetSnapChoice(StyledNode scroller)
    {
        if (_snapChoices.Count > 0 && _mutable is not null && !scroller.IsNull && scroller.SourceIndex >= 0 && ReferenceEquals(_snap!.Document, _page.Document))
        {
            _snapChoices.Remove(_snap.ToMutable(_page.Document.GetNode(scroller.SourceIndex)).Key);
        }
    }

    private void RememberSnapChoice(bool viewport, MutableNode scroller, MutableNode x, MutableNode y, double offsetX, double offsetY, MutableNode[] snapped)
    {
        if (_snapChoices.Count >= MaxSnappedContainers)
        {
            _snapChoices.Clear();
        }

        _snapChoices[viewport ? 0 : scroller.Key] = new SnapChoice(x, y, offsetX, offsetY, snapped);
    }

    // The areas the container rests on at (x, y): the ones already chosen there, or else chosen now.
    private void SnappedAreas(bool viewport, int fragment, MutableNode scroller, in ScrollRange range, double x, double y, out MutableNode areaX, out MutableNode areaY)
    {
        FindSnappedAreas(viewport, fragment, in range, x, y);
        bool kept = _snapChoices.TryGetValue(viewport ? 0 : scroller.Key, out SnapChoice before)
            && Math.Abs(before.OffsetX - x) < 0.5 && Math.Abs(before.OffsetY - y) < 0.5;
        MutableNode[] snapped;
        if (kept)
        {
            // What only layout brought into line afterwards was not snapped to, so focus on it does not count.
            snapped = before.Snapped;
            Narrow(_alignedX, snapped);
            Narrow(_alignedY, snapped);
        }
        else
        {
            snapped = new MutableNode[_alignedX.Count + _alignedY.Count];
            for (int i = 0; i < snapped.Length; i++)
            {
                snapped[i] = AreaNode(i < _alignedX.Count ? _alignedX[i] : _alignedY[i - _alignedX.Count]);
            }
        }

        areaX = kept && StillChosen(_alignedX, before.X) ? before.X : default;
        areaY = kept && StillChosen(_alignedY, before.Y) ? before.Y : default;
        bool chooseX = areaX.IsNull, chooseY = areaY.IsNull;
        if (chooseX)
        {
            Prefer(_alignedX);
        }

        if (chooseY)
        {
            Prefer(_alignedY);
        }

        // An area aligned on both axes is chosen over one aligned on either alone.
        if (chooseX && chooseY)
        {
            _alignedNodes.Clear();
            foreach (int f in _alignedX)
            {
                _alignedNodes.Add(f);
            }

            if (_alignedY.Exists(_alignedNodes.Contains))
            {
                _alignedY.RemoveAll(f => !_alignedNodes.Contains(f));
                _alignedX.Clear();
                _alignedX.AddRange(_alignedY);
            }
        }

        if (chooseX)
        {
            areaX = AreaNode(FirstInTreeOrder(viewport, fragment, _alignedX));
        }

        if (chooseY)
        {
            areaY = AreaNode(FirstInTreeOrder(viewport, fragment, _alignedY));
        }

        RememberSnapChoice(viewport, scroller, areaX, areaY, x, y, snapped);
    }

    private void Narrow(List<int> aligned, MutableNode[] snapped)
    {
        if (aligned.Exists(f => Array.IndexOf(snapped, AreaNode(f)) >= 0))
        {
            aligned.RemoveAll(f => Array.IndexOf(snapped, AreaNode(f)) < 0);
        }
    }

    // The box chosen before stays, unless focus has since come to another of those snapped to.
    private bool StillChosen(List<int> aligned, MutableNode node)
    {
        int f = AreaFragment(node);
        return f >= 0 && aligned.Contains(f) && (IsFocusedArea(f) || !aligned.Exists(IsFocusedArea));
    }

    // Focused boxes, or else targeted ones, narrow the choice; then a box gives way to one inside it.
    private void Prefer(List<int> aligned)
    {
        if (aligned.Count < 2)
        {
            return;
        }

        if (aligned.Exists(IsFocusedArea))
        {
            aligned.RemoveAll(f => !IsFocusedArea(f));
        }
        else if (aligned.Exists(IsTargetArea))
        {
            aligned.RemoveAll(f => !IsTargetArea(f));
        }

        _alignedNodes.Clear();
        foreach (int f in aligned)
        {
            for (Node n = NodeOfFragment(f).FlatParent; !n.IsNull && _alignedNodes.Add(n.Index); n = n.FlatParent)
            {
            }
        }

        aligned.RemoveAll(f => _alignedNodes.Contains(NodeOfFragment(f).Index));
    }

    // True when the fragment's element is the URL's target or contains it.
    private bool IsTargetArea(int fragment)
    {
        Node target = _live is null ? _view.Context.Target : _live.Target;
        if (fragment < 0 || target.IsNull)
        {
            return false;
        }

        int area = NodeOfFragment(fragment).Index;
        for (Node n = InSnapshot(target); !n.IsNull; n = n.FlatParent)
        {
            if (n.Index == area)
            {
                return true;
            }
        }

        return false;
    }

    // Fragments of positioned boxes sit under their containing blocks, so the order is read from the flat (styled) tree.
    private int FirstInTreeOrder(bool viewport, int fragment, List<int> aligned)
    {
        if (aligned.Count < 2)
        {
            return aligned.Count == 0 ? -1 : aligned[0];
        }

        _alignedNodes.Clear();
        foreach (int f in aligned)
        {
            _alignedNodes.Add(_page.Fragments.Make(f).Box.Node.Index);
        }

        StyledNode root = viewport ? _page.Boxes.Root.Node : _page.Fragments.Make(fragment).Box.Node;
        for (StyledNode n = root; !n.IsNull;)
        {
            if (_alignedNodes.Contains(n.Index))
            {
                return aligned.Find(f => _page.Fragments.Make(f).Box.Node.Index == n.Index);
            }

            StyledNode next = n.FirstChild;
            while (next.IsNull && !n.IsNull && n.Index != root.Index)
            {
                next = n.NextSibling;
                n = n.Parent;
            }

            n = next;
        }

        return aligned[0];
    }
}
