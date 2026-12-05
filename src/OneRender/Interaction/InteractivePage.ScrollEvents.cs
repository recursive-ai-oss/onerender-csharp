using RecursiveAI.OneHtml;

namespace OneRender.Interaction;

public sealed partial class InteractivePage
{
    private const int MaxPendingScrollEvents = 1024;

    private readonly List<PendingScrollEvent> _pendingScroll = new();

    private readonly struct PendingScrollEvent
    {
        public PendingScrollEvent(Node target, bool end)
        {
            Target = target;
            End = end;
        }

        public Node Target { get; }

        public bool End { get; }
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

    /// <summary>
    /// Dispatches the waiting <c>scroll</c> and <c>scrollend</c> events in the order they were queued, through the shared dispatcher.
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

        bool saved = DeferScrollEvents;
        DeferScrollEvents = false;
        try
        {
            // Events queued while dispatching would land after index n; none are, because deferral is off during the drain.
            for (int i = 0; i < n; i++)
            {
                PendingScrollEvent p = _pendingScroll[i];
                if (p.End)
                {
                    FireScrollEnd(p.Target);
                }
                else
                {
                    FireScroll(p.Target);
                }
            }
        }
        finally
        {
            _pendingScroll.RemoveRange(0, n);
            DeferScrollEvents = saved;
        }

        return n;
    }

    private bool QueueScrollEvent(Node target, bool end)
    {
        for (int i = 0; i < _pendingScroll.Count; i++)
        {
            PendingScrollEvent p = _pendingScroll[i];
            if (p.End == end && p.Target.Equals(target))
            {
                return true;
            }
        }

        if (_pendingScroll.Count >= MaxPendingScrollEvents)
        {
            return false;
        }

        _pendingScroll.Add(new PendingScrollEvent(target, end));
        return true;
    }
}
