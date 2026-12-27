using OneRender.Layout;
using OneRender.Style;
using OneRender.Tree;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;

namespace OneRender.Interaction;

// CSS Scroll Snap 2 §5: scrollsnapchanging and scrollsnapchange, for the boxes a snap container is snapped to on its block and inline axes.
public sealed partial class InteractivePage
{
    // What a container was last said to be snapping to (changing) and snapped to (changed).
    private readonly record struct SnapTargets(MutableNode Scroller, MutableNode ChangingBlock, MutableNode ChangingInline, MutableNode ChangedBlock, MutableNode ChangedInline);

    // By the scroll container's node; the viewport's is under 0.
    private readonly Dictionary<ulong, SnapTargets> _snapTargets = [];
    private readonly List<ulong> _snapTargetKeys = [];
    private readonly HashSet<ulong> _snapTargetsSeen = [];

    // Set while a flush moves boxes: what the containers snap to is read once, when they have come to rest.
    private bool _holdSnapEvents;

    private bool SnapKeyOf(bool viewport, int fragment, out MutableNode scroller)
    {
        scroller = default;
        if (_mutable is null || _snap is null || !ReferenceEquals(_snap.Document, _page.Document))
        {
            return false;
        }

        if (viewport)
        {
            return true;
        }

        Node n = fragment < 0 ? default : NodeOfFragment(fragment);
        if (n.IsNull)
        {
            return false;
        }

        scroller = _snap.ToMutable(n);
        return true;
    }

    private bool Snaps(bool viewport, int fragment) =>
        ScrollBoxValues(viewport, fragment).ScrollSnapType != ScrollSnapAxis.None && (viewport || _hits.IsSnapContainer(fragment));

    // The boxes the container is snapped to at (x, y).
    private void SnapTargetsAt(bool viewport, int fragment, MutableNode scroller, double x, double y, out MutableNode block, out MutableNode inline)
    {
        block = inline = default;
        if (!Snaps(viewport, fragment))
        {
            return;
        }

        BoxScrollState(viewport, fragment, out _, out _, out ScrollRange range);
        SnappedAreas(viewport, fragment, scroller, in range, x, y, out MutableNode areaX, out MutableNode areaY);
        areaX = areaX.IsNull ? OwnerOfPseudo(_alignedX) : areaX;
        areaY = areaY.IsNull ? OwnerOfPseudo(_alignedY) : areaY;
        areaX = areaX.IsNull ? AreaNode(CoveringArea(viewport, fragment, in range, x, y, horizontal: true)) : areaX;
        areaY = areaY.IsNull ? AreaNode(CoveringArea(viewport, fragment, in range, x, y, horizontal: false)) : areaY;
        bool vertical = ScrollBoxValues(viewport, fragment).WritingMode != WritingModeKind.HorizontalTb;
        block = vertical ? areaX : areaY;
        inline = vertical ? areaY : areaX;
    }

    // A pseudo-element has no node of its own: the element it belongs to stands for it.
    private MutableNode OwnerOfPseudo(List<int> aligned)
    {
        if (aligned.Count == 0)
        {
            return default;
        }

        StyledNode n = _page.Fragments.Make(aligned[0]).Box.Node;
        for (int guard = 0; !n.IsNull && n.SourceIndex < 0 && guard < 4; guard++)
        {
            n = n.Parent;
        }

        return n.IsNull || n.SourceIndex < 0 ? default : _snap!.ToMutable(_page.Document.GetNode(n.SourceIndex));
    }

    // Before a container is first moved: what it rests on now is what later positions are compared with.
    private void SeedSnapTargets(bool viewport, int fragment)
    {
        if (_holdSnapEvents || !MayHaveSnapContainers || !SnapKeyOf(viewport, fragment, out MutableNode scroller)
            || _snapTargets.ContainsKey(scroller.IsNull ? 0 : scroller.Key) || !Snaps(viewport, fragment))
        {
            return;
        }

        BoxScrollState(viewport, fragment, out double x, out double y, out _);
        SnapTargetsAt(viewport, fragment, scroller, x, y, out MutableNode block, out MutableNode inline);
        KeepSnapTargets(new SnapTargets(scroller, block, inline, block, inline));
    }

    private void KeepSnapTargets(in SnapTargets t)
    {
        if (_snapTargets.Count >= MaxSnappedContainers)
        {
            _snapTargets.Clear();
        }

        _snapTargets[t.Scroller.IsNull ? 0 : t.Scroller.Key] = t;
    }

    // §5.1: scrollsnapchanging as soon as the position a scroll is going to snaps elsewhere, scrollsnapchange once the container is there.
    private void UpdateSnapTargets(bool viewport, int fragment, double x, double y, bool arrived)
    {
        if (!SnapKeyOf(viewport, fragment, out MutableNode scroller))
        {
            return;
        }

        bool known = _snapTargets.TryGetValue(scroller.IsNull ? 0 : scroller.Key, out SnapTargets t);
        if (!known && !Snaps(viewport, fragment))
        {
            return;
        }

        SnapTargetsAt(viewport, fragment, scroller, x, y, out MutableNode block, out MutableNode inline);
        if (!known)
        {
            KeepSnapTargets(new SnapTargets(scroller, block, inline, block, inline));
            return;
        }

        bool changing = block != t.ChangingBlock || inline != t.ChangingInline;
        bool changed = arrived && (block != t.ChangedBlock || inline != t.ChangedInline);
        KeepSnapTargets(new SnapTargets(scroller, block, inline, arrived ? block : t.ChangedBlock, arrived ? inline : t.ChangedInline));
        if (!changing && !changed)
        {
            return;
        }

        Node target = viewport ? _page.Document.Root : NodeOfFragment(fragment);
        Node blockNode = SnapTargetNode(block, target), inlineNode = SnapTargetNode(inline, target);
        if (changing)
        {
            FireSnap(target, false, blockNode, inlineNode);
        }

        if (changed)
        {
            FireSnap(target, true, blockNode, inlineNode);
        }
    }

    private Node SnapTargetNode(MutableNode area, Node scroller)
    {
        Node n = area.IsNull ? default : _snap!.ToNode(area);
        return n.IsNull ? default : Retarget(n, scroller);
    }

    // The containers after a layout (§5.1.4): those that snap, and those that were snapping and no longer do.
    private void UpdateAllSnapTargets()
    {
        if (_mutable is null || (!MayHaveSnapContainers && _snapTargets.Count == 0))
        {
            return;
        }

        _snapTargetsSeen.Clear();
        FragmentTree tree = _page.Fragments;
        if (tree.Count == 0)
        {
            return;
        }

        ViewportOffset(out double vx, out double vy);
        if (Snaps(true, -1) && !IsScrollingSmoothly(true, default))
        {
            _snapTargetsSeen.Add(0);
            UpdateSnapTargets(true, -1, vx, vy, arrived: true);
        }

        for (int f = 0, n = MayHaveSnapContainers ? tree.Count : 0; f < n; f++)
        {
            Fragment candidate = tree.Make(f);
            if (!tree.IsDead(f) && !candidate.Box.IsNull && candidate.Box.Values.ScrollSnapType != ScrollSnapAxis.None && _hits.IsSnapContainer(f))
            {
                UpdateTrackedSnapContainer(f);
            }
        }

        // What is tracked and no longer snaps is compared too, and what left the page is forgotten.
        _snapTargetKeys.Clear();
        foreach (ulong key in _snapTargets.Keys)
        {
            if (!_snapTargetsSeen.Contains(key))
            {
                _snapTargetKeys.Add(key);
            }
        }

        foreach (ulong key in _snapTargetKeys)
        {
            if (!_snapTargets.TryGetValue(key, out SnapTargets t))
            {
                continue;
            }

            if (key == 0)
            {
                if (!IsScrollingSmoothly(true, default))
                {
                    UpdateSnapTargets(true, -1, vx, vy, arrived: true);
                }

                continue;
            }

            int f = AreaFragment(t.Scroller);
            if (f < 0 || !_hits.IsScrollContainer(f))
            {
                _snapTargets.Remove(key);
                continue;
            }

            UpdateTrackedSnapContainer(f);
        }
    }

    private void UpdateTrackedSnapContainer(int f)
    {
        Node n = NodeOfFragment(f);
        if (n.IsNull)
        {
            return;
        }

        _snapTargetsSeen.Add(_snap!.ToMutable(n).Key);
        if (IsScrollingSmoothly(false, n))
        {
            return;
        }

        BoxScrollState(false, f, out double x, out double y, out _);
        UpdateSnapTargets(false, f, x, y, arrived: true);
    }

    // A scroll came to its end at the target.
    private void SnapScrollEnded(Node target)
    {
        if (_holdSnapEvents || (!MayHaveSnapContainers && _snapTargets.Count == 0))
        {
            return;
        }

        bool viewport = target.Kind == NodeKind.Document;
        int f = viewport ? -1 : FragmentIndexOf(target);
        if (!viewport && (f < 0 || !_hits.IsScrollContainer(f)))
        {
            return;
        }

        BoxScrollState(viewport, f, out double x, out double y, out _);
        UpdateSnapTargets(viewport, f, x, y, arrived: true);
    }

    private void FireSnap(Node target, bool changed, Node block, Node inline)
    {
        var kind = changed ? ScrollEventKind.SnapChange : ScrollEventKind.SnapChanging;
        if (DeferScrollEvents && QueueSnapEvent(target, kind, block, inline))
        {
            return;
        }

        DispatchSnap(target, kind, block, inline);
    }

    private void DispatchSnap(Node target, ScrollEventKind kind, Node block, Node inline)
    {
        // Not reused: a snap change is rare, and a host may keep what it made of the event.
        var e = new SnapEvent();
        e.Reset(kind == ScrollEventKind.SnapChange ? "scrollsnapchange" : "scrollsnapchanging", target.Kind == NodeKind.Document, false, _lastTime);
        e.SnapTargetBlock = block;
        e.SnapTargetInline = inline;
        _events.Dispatch(e, TargetOf(target));
    }
}
