using RecursiveAI.OneHtml;

namespace OneRender.Interaction;

/// <summary>A listener callback. A script runtime wraps its functions in this delegate; C# code passes lambdas.</summary>
/// <param name="e">The event. For events the engine creates it is only valid during the call.</param>
public delegate void EventListener(DomEvent e);

/// <summary>Receives an exception a listener threw (HTML Standard "report an exception").</summary>
/// <param name="exception">What the listener threw.</param>
/// <param name="e">The event being dispatched; only valid during the call.</param>
/// <param name="currentTarget">The target whose listener threw.</param>
public delegate void ListenerExceptionHandler(Exception exception, DomEvent e, EventTarget currentTarget);

/// <summary>Options of <see cref="EventDispatcher.AddEventListener"/> (DOM Standard §2.7, <c>AddEventListenerOptions</c>).</summary>
public readonly record struct EventListenerOptions
{
    /// <summary>Listen in the capturing phase rather than the bubbling phase. Default false.</summary>
    public bool Capture { get; init; }

    /// <summary>Remove the listener after its first call. Default false.</summary>
    public bool Once { get; init; }

    /// <summary>The listener promises not to call <see cref="DomEvent.PreventDefault"/>; the call is ignored. Default false.</summary>
    public bool Passive { get; init; }
}

/// <summary>
/// The listener registry and the dispatch algorithm of DOM Standard §2.9 for one document: capture from the window down, the
/// target, bubble back up, with <c>stopPropagation</c>, <c>stopImmediatePropagation</c>, <c>preventDefault</c>, <c>once</c> and
/// <c>passive</c> as DOM defines them. It has no events of its own; the interactive page uses it for input and a host or a
/// script runtime uses it for the rest, so there is one listener model.
/// </summary>
/// <remarks>
/// Listeners added during a dispatch do not run in that dispatch's current target; listeners removed during it do not run if they have not yet
/// (DOM Standard §2.10 "inner invoke": the list is cloned, and removed listeners are skipped). The path is capped at
/// <see cref="MaxPathLength"/> targets: for a deeper element only the nearest ancestors below the cap are on the path, followed by the
/// document and the window, so a hostile tree cannot make one event expensive. Dispatch allocates nothing once the path buffer is sized.
/// An exception thrown by a listener does not stop the dispatch (DOM Standard §2.10 "inner invoke": it is reported, then the next
/// listener runs); see <see cref="ListenerExceptionHandler"/> and <see cref="ListenerExceptionCount"/>.
/// </remarks>
public sealed class EventDispatcher
{
    /// <summary>The longest event path, target and window included. 2,048.</summary>
    public const int MaxPathLength = 2048;

    private struct Entry
    {
        public string Type;
        public EventListener Callback;
        public bool Capture;
        public bool Once;
        public bool Passive;
        public bool Removed;
    }

    private sealed class Listeners
    {
        public Entry[] Items = new Entry[4];
        public int Count;
        public int Running;
        public bool Dirty;
    }

    private Document _document;
    private Listeners?[] _byNode = new Listeners?[16];
    private Listeners? _window;
    // One path buffer per nesting level: a listener may dispatch another event (a focus change, a layout flush that fires hover events),
    // and that dispatch must not overwrite the path of the event still running.
    private EventTarget[][] _paths = new EventTarget[4][];
    private int[] _pathCounts = new int[4];
    private DomEvent?[] _running = new DomEvent?[4];
    private int _depth;

    /// <summary>How many dispatches are running now (0 outside any listener).</summary>
    internal int Depth => _depth;

    /// <summary>Creates a dispatcher for one document.</summary>
    /// <param name="document">The document whose nodes are targets.</param>
    /// <exception cref="ArgumentNullException"><paramref name="document"/> is null.</exception>
    public EventDispatcher(Document document)
    {
        ArgumentNullException.ThrowIfNull(document);
        _document = document;
    }

    /// <summary>The document.</summary>
    public Document Document => _document;

    /// <summary>
    /// Called with each exception a listener throws, as HTML's "report an exception" does for a script error: dispatch then goes on with
    /// the next listener, the rest of the path and the default action. Default null: the exception is only counted
    /// (<see cref="ListenerExceptionCount"/>, <see cref="LastListenerException"/>) and dropped. An exception the handler itself throws is
    /// dropped too. An <see cref="OperationCanceledException"/> is not reported: it propagates out of the dispatch, so a host's
    /// cancellation still stops the work.
    /// </summary>
    public ListenerExceptionHandler? ListenerExceptionHandler { get; set; }

    /// <summary>How many listener exceptions were reported (to the handler or, with none set, dropped) since this dispatcher was made.</summary>
    public int ListenerExceptionCount { get; private set; }

    /// <summary>The latest exception a listener threw, or null.</summary>
    public Exception? LastListenerException { get; private set; }

    /// <summary>Registers a listener. Adding the same type, callback and capture setting again does nothing (DOM Standard §2.7).</summary>
    /// <param name="target">The node or window to listen on.</param>
    /// <param name="type">The event type.</param>
    /// <param name="listener">The callback.</param>
    /// <param name="options">Capture, once and passive; defaults are all false.</param>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    /// <exception cref="ArgumentException">The target is null or belongs to another document.</exception>
    public void AddEventListener(EventTarget target, string type, EventListener listener, EventListenerOptions options = default)
    {
        ArgumentNullException.ThrowIfNull(type);
        ArgumentNullException.ThrowIfNull(listener);
        Listeners list = GetOrCreate(target);
        for (int i = 0; i < list.Count; i++)
        {
            ref Entry e = ref list.Items[i];
            if (!e.Removed && e.Capture == options.Capture && string.Equals(e.Type, type, StringComparison.Ordinal) && e.Callback.Equals(listener))
            {
                return;
            }
        }

        if (list.Running == 0 && list.Dirty)
        {
            Compact(list);
        }

        if (list.Count == list.Items.Length)
        {
            Array.Resize(ref list.Items, list.Items.Length * 2);
        }

        list.Items[list.Count++] = new Entry { Type = type, Callback = listener, Capture = options.Capture, Once = options.Once, Passive = options.Passive };
    }

    /// <summary>Removes a listener added with the same type, callback and capture setting.</summary>
    /// <param name="target">The node or window.</param>
    /// <param name="type">The event type.</param>
    /// <param name="listener">The callback.</param>
    /// <param name="capture">The capture setting it was added with.</param>
    /// <returns>True when a listener was removed.</returns>
    public bool RemoveEventListener(EventTarget target, string type, EventListener listener, bool capture = false)
    {
        ArgumentNullException.ThrowIfNull(type);
        ArgumentNullException.ThrowIfNull(listener);
        Listeners? list = Find(target);
        if (list is null)
        {
            return false;
        }

        for (int i = 0; i < list.Count; i++)
        {
            ref Entry e = ref list.Items[i];
            if (!e.Removed && e.Capture == capture && string.Equals(e.Type, type, StringComparison.Ordinal) && e.Callback.Equals(listener))
            {
                RemoveAt(list, i);
                return true;
            }
        }

        return false;
    }

    /// <summary>True when any listener of <paramref name="type"/> is registered on <paramref name="target"/>.</summary>
    /// <param name="target">The node or window.</param>
    /// <param name="type">The event type.</param>
    public bool HasListeners(EventTarget target, string type)
    {
        Listeners? list = Find(target);
        if (list is null)
        {
            return false;
        }

        for (int i = 0; i < list.Count; i++)
        {
            if (!list.Items[i].Removed && string.Equals(list.Items[i].Type, type, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Dispatches an event at a target (DOM Standard §2.9) and runs the listeners on the path.
    /// </summary>
    /// <param name="e">The event. Its flags are cleared first, as dispatching an event twice is allowed once the first dispatch ended.</param>
    /// <param name="target">The node or window to dispatch at.</param>
    /// <returns>False when the event is cancelable and a listener canceled it, true otherwise.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="e"/> is null.</exception>
    /// <exception cref="ArgumentException">The target is null or belongs to another document.</exception>
    /// <exception cref="InvalidOperationException">The event is already being dispatched.</exception>
    public bool Dispatch(DomEvent e, EventTarget target)
    {
        ArgumentNullException.ThrowIfNull(e);
        if (e.IsDispatching)
        {
            throw new InvalidOperationException("The event is already being dispatched.");
        }

        CheckTarget(target);
        e.ClearFlagsAfterDispatch();
        e.Target = target;
        int level = _depth;
        if (level == _paths.Length)
        {
            Array.Resize(ref _paths, level * 2);
            Array.Resize(ref _pathCounts, level * 2);
            Array.Resize(ref _running, level * 2);
        }

        int count = BuildPath(target, e.Type, level);
        EventTarget[] path = _paths[level]!;
        e.SetPath(path, count);
        _pathCounts[level] = count;
        _running[level] = e;
        e.IsDispatching = true;
        _depth++;
        try
        {
            // DOM §2.9 step 5.9: capturing pass from the outermost target down; the target itself runs its capture listeners with
            // eventPhase AT_TARGET.
            for (int i = count - 1; i >= 0 && !e.StopPropagationFlag; i--)
            {
                e.Phase = i == 0 ? EventPhase.AtTarget : EventPhase.Capturing;
                Invoke(path[i], e, capturing: true);
            }

            // Step 5.10: bubbling pass, from the target outward; a non-bubbling event runs only at the target.
            for (int i = 0; i < count && !e.StopPropagationFlag; i++)
            {
                if (i == 0)
                {
                    e.Phase = EventPhase.AtTarget;
                }
                else if (!e.Bubbles)
                {
                    break;
                }
                else
                {
                    e.Phase = EventPhase.Bubbling;
                }

                Invoke(path[i], e, capturing: false);
            }
        }
        finally
        {
            _depth--;
            _running[level] = null;
            e.IsDispatching = false;
            e.Phase = EventPhase.None;
            e.CurrentTarget = default;
            e.ClearPath();
            e.ClearFlagsAfterDispatch();
        }

        return !e.DefaultPrevented;
    }

    // DOM §2.10 "inner invoke": the listeners that exist now are visited; removed ones are skipped, added ones lie beyond the snapshot.
    private void Invoke(EventTarget target, DomEvent e, bool capturing)
    {
        if (target.IsNull)
        {
            return;
        }

        Listeners? list = Find(target);
        if (list is null || list.Count == 0)
        {
            return;
        }

        e.CurrentTarget = target;
        int snapshot = list.Count;
        list.Running++;
        try
        {
            for (int i = 0; i < snapshot; i++)
            {
                ref Entry entry = ref list.Items[i];
                if (entry.Removed || entry.Capture != capturing || !string.Equals(entry.Type, e.Type, StringComparison.Ordinal))
                {
                    continue;
                }

                EventListener callback = entry.Callback;
                if (entry.Once)
                {
                    RemoveAt(list, i);
                }

                e.Passive = entry.Passive;
                try
                {
                    callback(e);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    // DOM §2.10 inner invoke step: report the exception and go on with the next listener.
                    ReportListenerException(ex, e, target);
                }
                finally
                {
                    e.Passive = false;
                }

                if (e.StopImmediateFlag)
                {
                    break;
                }
            }
        }
        finally
        {
            list.Running--;
            if (list.Running == 0 && list.Dirty)
            {
                Compact(list);
            }
        }
    }

    private void ReportListenerException(Exception ex, DomEvent e, EventTarget target)
    {
        ListenerExceptionCount++;
        LastListenerException = ex;
        if (ListenerExceptionHandler is not { } handler)
        {
            return;
        }

        // The listener's flags stay as the listener left them; a handler that throws must not stop the dispatch either.
        try
        {
            handler(ex, e, target);
        }
        catch (Exception inner) when (inner is not OperationCanceledException)
        {
            LastListenerException = inner;
        }
    }

    // Walks parents without recursion. Past the cap the middle of the chain is dropped so the document and window stay on the path.
    private int BuildPath(EventTarget target, string type, int level)
    {
        int n = 0;
        _paths[level] ??= new EventTarget[32];
        Add(ref n, target, level);
        if (target.IsWindow)
        {
            return n;
        }

        bool reachedDocument = target.Node.Kind == NodeKind.Document;
        if (!reachedDocument)
        {
            for (Node p = target.Node.Parent; !p.IsNull; p = p.Parent)
            {
                if (p.Kind == NodeKind.Document)
                {
                    Add(ref n, EventTarget.Of(p), level);
                    reachedDocument = true;
                    break;
                }

                if (n < MaxPathLength - 2)
                {
                    Add(ref n, EventTarget.Of(p), level);
                }
            }
        }

        // DOM §2.9 get the parent of a Document: the window, except for load events.
        if (reachedDocument && !string.Equals(type, "load", StringComparison.Ordinal))
        {
            Add(ref n, EventTarget.Window, level);
        }

        return n;
    }

    private void Add(ref int n, EventTarget t, int level)
    {
        EventTarget[] buffer = _paths[level]!;
        if (n == buffer.Length)
        {
            Array.Resize(ref buffer, Math.Min(MaxPathLength, buffer.Length * 2));
            _paths[level] = buffer;
        }

        buffer[n++] = t;
    }

    private void CheckTarget(EventTarget target)
    {
        if (target.IsNull)
        {
            throw new ArgumentException("The target is the null target.", nameof(target));
        }

        if (!target.IsWindow && !ReferenceEquals(target.Node.Document, _document))
        {
            throw new ArgumentException("The target belongs to another document.", nameof(target));
        }
    }

    private Listeners GetOrCreate(EventTarget target)
    {
        CheckTarget(target);
        if (target.IsWindow)
        {
            return _window ??= new Listeners();
        }

        int index = target.Node.Index;
        if (index >= _byNode.Length)
        {
            Array.Resize(ref _byNode, Math.Max(index + 1, _byNode.Length * 2));
        }

        return _byNode[index] ??= new Listeners();
    }

    private Listeners? Find(EventTarget target)
    {
        if (target.IsWindow)
        {
            return _window;
        }

        int index = target.Node.Index;
        return (uint)index < (uint)_byNode.Length ? _byNode[index] : null;
    }

    private static void RemoveAt(Listeners list, int i)
    {
        list.Items[i].Removed = true;
        list.Dirty = true;
        if (list.Running == 0)
        {
            Compact(list);
        }
    }

    private static void Compact(Listeners list)
    {
        int w = 0;
        for (int r = 0; r < list.Count; r++)
        {
            if (!list.Items[r].Removed)
            {
                list.Items[w++] = list.Items[r];
            }
        }

        Array.Clear(list.Items, w, list.Count - w);
        list.Count = w;
        list.Dirty = false;
    }
    // ------------------------------------------------------------------ a mutable document's snapshots renumber the nodes

    /// <summary>
    /// Moves to the next snapshot of a mutable document: each node's listeners follow it to its new index, those of nodes that are not in the
    /// new document are parked under the node's identity, and an event being dispatched keeps its path (nodes that left are skipped).
    /// </summary>
    internal void Rebind(Document document, ReadOnlySpan<int> oldToNew, Func<int, ulong> keyOfOld, Dictionary<ulong, object> parked)
    {
        Listeners?[] old = _byNode;
        _byNode = new Listeners?[Math.Max(16, document.NodeCount)];
        for (int i = 0; i < old.Length; i++)
        {
            if (old[i] is not { } l)
            {
                continue;
            }

            int n = i < oldToNew.Length ? oldToNew[i] : -1;
            if (n >= 0)
            {
                _byNode[n] = l;
            }
            else if (l.Count > 0)
            {
                parked[keyOfOld(i)] = l;
            }
        }

        // Events being dispatched keep their paths, targets and current targets as identities of the new numbering; a node that left the
        // document is skipped by Invoke.
        for (int level = 0; level < _depth; level++)
        {
            EventTarget[] path = _paths[level]!;
            for (int i = 0; i < _pathCounts[level]; i++)
            {
                path[i] = Retarget(path[i], document, oldToNew);
            }

            if (_running[level] is { } running)
            {
                running.Target = Retarget(running.Target, document, oldToNew);
                running.CurrentTarget = Retarget(running.CurrentTarget, document, oldToNew);
            }
        }

        _document = document;
    }

    private static EventTarget Retarget(EventTarget t, Document document, ReadOnlySpan<int> oldToNew)
    {
        if (t.IsWindow || t.IsNull)
        {
            return t;
        }

        int idx = t.Node.Index;
        int n = idx < oldToNew.Length ? oldToNew[idx] : -1;
        return n >= 0 ? EventTarget.Of(document.GetNode(n)) : EventTarget.Of(default);
    }

    /// <summary>Gives a node that was inserted again the listeners it had when it left.</summary>
    internal void Restore(int index, object listeners)
    {
        if (index >= _byNode.Length)
        {
            Array.Resize(ref _byNode, Math.Max(index + 1, _byNode.Length * 2));
        }

        _byNode[index] ??= (Listeners)listeners;
    }
}
