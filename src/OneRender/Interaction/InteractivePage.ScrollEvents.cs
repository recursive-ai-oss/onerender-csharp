using RecursiveAI.OneHtml;

namespace OneRender.Interaction;

public sealed partial class InteractivePage
{
    private enum ScrollEventKind : byte
    {
        Scroll,
        ScrollEnd,
        SnapChanging,
        SnapChange,
    }

    private const int MaxPendingScrollEvents = 1024;

    private readonly List<PendingScrollEvent> _pendingScroll = new();
    private int _scrollBatch;

    private readonly struct PendingScrollEvent
    {
        public PendingScrollEvent(Node target, ScrollEventKind kind, int batch, bool anchored = false, double fromX = 0, double fromY = 0, Node block = default, Node inline = default)
        {
            Target = target;
            Kind = kind;
            Block = block;
            Inline = inline;
            Batch = batch;
            Anchored = anchored;
            FromX = fromX;
            FromY = fromY;
        }

        // Queued by scroll anchoring alone, from this position.
        public bool Anchored { get; }

        public double FromX { get; }

        public double FromY { get; }

        // How many drains had begun when the event was queued: a drain takes only what waited before it.
        public int Batch { get; }

        public Node Target { get; }

        public ScrollEventKind Kind { get; }

        // The snap targets of a snap event.
        public Node Block { get; }

        public Node Inline { get; }

        public bool End => Kind is ScrollEventKind.ScrollEnd or ScrollEventKind.SnapChange;
    }

    /// <summary>
    /// When true, <c>scroll</c> and <c>scrollend</c> are not dispatched inside the operation that moved the scroll position.
    /// They wait in a list, one entry per target and kind, until <see cref="DispatchPendingScrollEvents"/> runs them (CSSOM View
    /// "run the scroll steps" and "pending scroll event targets"). A script runtime sets this and drains the list as a task.
    /// Default false: events fire synchronously. Turning it off does not discard what is queued.
    /// </summary>
    public bool DeferScrollEvents { get; set; }

    /// <summary>How many scroll events are waiting. At most 1,024; an event beyond that is dispatched at once.</summary>
    public int PendingScrollEventCount => _pendingScroll.Count;

    /// <summary>Reads one waiting scroll event without dispatching it, so a runtime can see which scroll positions moved during an input call.</summary>
    /// <param name="index">0 to <see cref="PendingScrollEventCount"/> - 1, in queue order.</param>
    /// <param name="target">The document node for the viewport, or the scrolled element.</param>
    /// <param name="end">True for <c>scrollend</c>, false for <c>scroll</c>. A waiting <c>scrollsnapchange</c> reads as the former, <c>scrollsnapchanging</c> as the latter.</param>
    /// <returns>False when <paramref name="index"/> is out of range.</returns>
    public bool TryGetPendingScrollEvent(int index, out Node target, out bool end)
    {
        if ((uint)index >= (uint)_pendingScroll.Count)
        {
            target = default;
            end = false;
            return false;
        }

        target = _pendingScroll[index].Target;
        end = _pendingScroll[index].End;
        return true;
    }

    /// <summary>
    /// Dispatches the waiting <c>scroll</c>, <c>scrollend</c> and scroll snap events in the order they were queued, through the shared dispatcher.
    /// Events queued by listeners during the drain wait for the next call. Returns how many were dispatched. Allocates nothing once
    /// the list has reached its working size.
    /// </summary>
    public int DispatchPendingScrollEvents()
    {
        int n = _pendingScroll.Count;
        if (n == 0)
        {
            return 0;
        }

        // Deferral stays as it is: what a listener scrolls, also from a promise it resolves, is queued for the next call, so a
        // scrollend listener added right after that scroll still hears it.
        int batch = ++_scrollBatch;
        int dispatched = 0;
        while (_pendingScroll.Count > 0 && _pendingScroll[0].Batch < batch)
        {
            PendingScrollEvent p = _pendingScroll[0];
            _pendingScroll.RemoveAt(0);
            dispatched++;
            if (!ReferenceEquals(p.Target.Document, _bridge.Document))
            {
                // Never throw out of the rendering update: a target of an older numbering that no remap reached is dropped.
                continue;
            }

            switch (p.Kind)
            {
                case ScrollEventKind.Scroll:
                    DispatchScroll(p.Target);
                    break;
                case ScrollEventKind.ScrollEnd:
                    DispatchScrollEnd(p.Target);
                    break;
                default:
                    DispatchSnap(p.Target, p.Kind, p.Block, p.Inline);
                    break;
            }
        }

        return dispatched;
    }

    // CSSOM View "run the scroll steps": a pending target is the node itself, so after a commit renumbered the page it is the same node in the
    // new snapshot, or gone (the event is dropped, as for a node that left the document).
    private void RemapPendingScroll(Func<Node, Node> remap)
    {
        int kept = 0;
        for (int i = 0; i < _pendingScroll.Count; i++)
        {
            PendingScrollEvent p = _pendingScroll[i];
            Node now = remap(p.Target);
            if (now.IsNull)
            {
                continue;
            }

            bool duplicate = false;
            for (int j = 0; j < kept; j++)
            {
                if (_pendingScroll[j].Batch == p.Batch && _pendingScroll[j].Kind == p.Kind && _pendingScroll[j].Target.Equals(now))
                {
                    duplicate = true;
                    break;
                }
            }

            if (!duplicate)
            {
                _pendingScroll[kept++] = new PendingScrollEvent(now, p.Kind, p.Batch, p.Anchored, p.FromX, p.FromY,
                    p.Block.IsNull ? default : remap(p.Block), p.Inline.IsNull ? default : remap(p.Inline));
            }
        }

        _pendingScroll.RemoveRange(kept, _pendingScroll.Count - kept);
    }

    private bool _anchoring;
    private double _anchorFromX;
    private double _anchorFromY;

    // Scroll anchoring that moves a box and moves it back before its scroll event is dispatched has not scrolled it (CSS Scroll
    // Anchoring 1 section 2.2 adjusts once for all the changes of a frame), so the waiting event goes. Otherwise a scroll listener
    // that changes the page and changes it back would be called again every frame.
    private void DropUndoneAnchoring(Node target, double x, double y)
    {
        for (int i = _pendingScroll.Count - 1; i >= 0; i--)
        {
            PendingScrollEvent p = _pendingScroll[i];
            if (p.Anchored && p.Target.Equals(target) && p.FromX == x && p.FromY == y)
            {
                _pendingScroll.RemoveAt(i);
            }
        }
    }

    // One waiting snap event per target and type, with the latest targets, ahead of the scrollend of the same drain.
    private bool QueueSnapEvent(Node target, ScrollEventKind kind, Node block, Node inline)
    {
        int at = _pendingScroll.Count;
        for (int i = 0; i < _pendingScroll.Count; i++)
        {
            PendingScrollEvent p = _pendingScroll[i];
            if (p.Batch != _scrollBatch || !p.Target.Equals(target))
            {
                continue;
            }

            if (p.Kind == kind)
            {
                _pendingScroll[i] = new PendingScrollEvent(target, kind, p.Batch, block: block, inline: inline);
                return true;
            }

            if (p.Kind == ScrollEventKind.ScrollEnd)
            {
                at = i;
            }
        }

        if (_pendingScroll.Count >= MaxPendingScrollEvents)
        {
            return false;
        }

        _pendingScroll.Insert(at, new PendingScrollEvent(target, kind, _scrollBatch, block: block, inline: inline));
        return true;
    }

    private bool QueueScrollEvent(Node target, bool end)
    {
        ScrollEventKind kind = end ? ScrollEventKind.ScrollEnd : ScrollEventKind.Scroll;
        for (int i = 0; i < _pendingScroll.Count; i++)
        {
            PendingScrollEvent p = _pendingScroll[i];
            // Only with what waits for the same drain: one still to be dispatched by the running drain stands for the scroll before it.
            if (p.Batch == _scrollBatch && p.Kind == kind && p.Target.Equals(target))
            {
                if (p.Anchored && !_anchoring)
                {
                    _pendingScroll[i] = new PendingScrollEvent(target, kind, p.Batch);
                }

                return true;
            }
        }

        if (_pendingScroll.Count >= MaxPendingScrollEvents)
        {
            return false;
        }

        _pendingScroll.Add(new PendingScrollEvent(target, kind, _scrollBatch, _anchoring, _anchorFromX, _anchorFromY));
        return true;
    }
}
