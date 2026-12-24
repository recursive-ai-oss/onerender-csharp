using RecursiveAI.OneHtml;
using H = RecursiveAI.OneHtml.Events;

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

    /// <summary>
    /// The listener explicitly asks for <c>passive: false</c> (DOM Standard §2.7). Without it, <c>wheel</c>, <c>touchstart</c> and
    /// <c>touchmove</c> listeners on a window, document or body are passive, as in browsers. <see cref="Passive"/> wins when both are set. Default false.
    /// </summary>
    public bool NonPassive { get; init; }
}

/// <summary>
/// The listener registry and the dispatch entry of one document, as an adapter over OneHtml's event system (DOM Standard §2.9): capture
/// from the window down, the target, bubble back up, with <c>stopPropagation</c>, <c>stopImmediatePropagation</c>, <c>preventDefault</c>,
/// <c>once</c> and <c>passive</c> as DOM defines them, through shadow roots with retargeting. It has no events of its own; the interactive
/// page uses it for input and a host or a script runtime uses it for the rest, so there is one listener model: a listener added here is
/// a listener of the document's mutable twin, and one added there sees this page's events.
/// </summary>
/// <remarks>
/// Listeners added during a dispatch do not run in that dispatch's current target; listeners removed during it do not run if they have not yet
/// (DOM Standard §2.10 "inner invoke": the list is cloned, and removed listeners are skipped). Dispatch allocates nothing for an event
/// nobody listens to, and nothing per call for one that is listened to. An exception thrown by a listener does not stop the dispatch (DOM
/// Standard §2.10 "inner invoke": it is reported, then the next listener runs); see <see cref="ListenerExceptionHandler"/> and
/// <see cref="ListenerExceptionCount"/>. An <see cref="OperationCanceledException"/> thrown by a listener leaves the dispatch when it ends.
/// </remarks>
public sealed class EventDispatcher
{
    /// <summary>The longest event path the engine builds for its own enter and leave events, target and window included. 2,048.</summary>
    public const int MaxPathLength = 2048;

    private readonly EventBridge _bridge;
    private int _depth;

    /// <summary>How many dispatches are running now (0 outside any listener).</summary>
    internal int Depth => _depth;

    internal EventBridge Bridge => _bridge;

    /// <summary>Creates a dispatcher for one document.</summary>
    /// <param name="document">The document whose nodes are targets.</param>
    /// <exception cref="ArgumentNullException"><paramref name="document"/> is null.</exception>
    public EventDispatcher(Document document)
    {
        ArgumentNullException.ThrowIfNull(document);
        _bridge = new EventBridge(document);
    }

    internal EventDispatcher(EventBridge bridge) => _bridge = bridge;

    /// <summary>The document.</summary>
    public Document Document => _bridge.Document;

    /// <summary>
    /// Called with each exception a listener throws, as HTML's "report an exception" does for a script error: dispatch then goes on with
    /// the next listener, the rest of the path and the default action. Default null: the exception is only counted
    /// (<see cref="ListenerExceptionCount"/>, <see cref="LastListenerException"/>) and dropped. An exception the handler itself throws is
    /// dropped too. An <see cref="OperationCanceledException"/> is not reported: it propagates out of the dispatch, so a host's
    /// cancellation still stops the work.
    /// </summary>
    public ListenerExceptionHandler? ListenerExceptionHandler
    {
        get => _bridge.Handler;
        set => _bridge.Handler = value;
    }

    /// <summary>How many listener exceptions were reported (to the handler or, with none set, dropped) since this dispatcher was made.</summary>
    public int ListenerExceptionCount => _bridge.ExceptionCount;

    /// <summary>The latest exception a listener threw, or null.</summary>
    public Exception? LastListenerException => _bridge.LastException;

    /// <summary>Registers a listener. Adding the same type, callback and capture setting again does nothing (DOM Standard §2.7).</summary>
    /// <param name="target">The node or window to listen on.</param>
    /// <param name="type">The event type.</param>
    /// <param name="listener">The callback.</param>
    /// <param name="options">Capture, once, passive and non-passive; defaults are all false.</param>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    /// <exception cref="ArgumentException">The target is null or belongs to another document.</exception>
    public void AddEventListener(EventTarget target, string type, EventListener listener, EventListenerOptions options = default)
    {
        ArgumentNullException.ThrowIfNull(type);
        ArgumentNullException.ThrowIfNull(listener);
        H.EventTargetRef r = Resolve(target);
        EventBridge bridge = _bridge;
        var callback = new H.EventCallback(e => listener(bridge.FacadeOf(e)));
        var o = new H.ListenerOptions { Capture = options.Capture, Once = options.Once, Passive = options.Passive ? true : options.NonPassive ? false : null };
        if (r.IsNode)
        {
            Track(H.NodeEvents.AddEventListener(r.Node, type, callback, o, listener));
        }
        else
        {
            Track(r.Host!.AddEventListener(type, callback, o, listener));
        }
    }

    // The registrations this dispatcher made on the document, so that a page that goes away takes its listeners with it. Spent entries are
    // dropped whenever the list doubles, so adding and removing listeners all day keeps it small.
    private readonly List<H.ListenerToken> _tokens = [];
    private int _pruneAt = 16;

    private void Track(H.ListenerToken token)
    {
        if (!token.IsValid)
        {
            return;
        }

        if (_tokens.Count >= _pruneAt)
        {
            _tokens.RemoveAll(static t => !t.IsActive);
            _pruneAt = Math.Max(16, _tokens.Count * 2);
        }

        _tokens.Add(token);
    }

    // Removes every listener this dispatcher added that is still registered.
    internal void RemoveAllListeners()
    {
        foreach (H.ListenerToken t in _tokens)
        {
            t.Remove();
        }

        _tokens.Clear();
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
        if (!_bridge.IsLive)
        {
            Validate(target);
            return false;
        }

        H.EventTargetRef r = Resolve(target);
        return r.IsNode ? H.NodeEvents.RemoveEventListener(r.Node, type, listener, capture) : r.Host!.RemoveEventListener(type, listener, capture);
    }

    /// <summary>True when any listener of <paramref name="type"/> is registered on <paramref name="target"/>.</summary>
    /// <param name="target">The node or window.</param>
    /// <param name="type">The event type.</param>
    public bool HasListeners(EventTarget target, string type)
    {
        if (!_bridge.IsLive)
        {
            return false;
        }

        H.EventTargetRef r = Resolve(target);
        return r.IsNode ? H.NodeEvents.HasEventListeners(r.Node, type) : r.Host!.HasListeners(type);
    }

    /// <summary>True when a listener that is not passive is registered for the event's type on the path a dispatch at the target would take.</summary>
    /// <param name="e">The event whose type and composed flag decide the path; it is not dispatched.</param>
    /// <param name="target">Where the event would be dispatched.</param>
    /// <returns>False when nothing can be listening yet.</returns>
    internal bool HasNonPassiveListeners(DomEvent e, EventTarget target)
    {
        if (!_bridge.IsLive || e.IsDispatching)
        {
            return false;
        }

        e.Ctx = _bridge;
        return H.EventDispatcher.HasNonPassiveListeners(Resolve(target), e.Inner);
    }

    /// <summary>
    /// Dispatches an event at a target (DOM Standard §2.9) and runs the listeners on the path, then the default activation of a click.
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

        if (target.IsNull)
        {
            throw new ArgumentException("The target is the null target.", nameof(target));
        }

        // Nothing can be listening before the mutable twin exists, and only a click has behaviour of its own: skip the whole path.
        bool isClick = string.Equals(e.Type, "click", StringComparison.Ordinal);
        if (!_bridge.IsLive && !isClick)
        {
            Validate(target);
            return true;
        }

        H.EventTargetRef r = Resolve(target);
        if (!isClick && !H.EventDispatcher.HasListeners(r, e.Type))
        {
            return true;
        }

        e.Ctx = _bridge;
        e.Prepare();
        _depth++;
        try
        {
            bool ok;
            try
            {
                ok = H.EventDispatcher.Dispatch(r, e.Inner, _bridge);
            }
            catch (ArgumentException x) when (isClick && !e.IsDispatching && x.Message.Contains("null node", StringComparison.Ordinal))
            {
                // A label whose `for` names no element has no labeled control (HTML 4.10.4), so activating it does nothing. That
                // includes a label a listener has just removed from the document. The parser library throws there instead; its
                // listeners have all run by then, and only the empty activation is left.
                ok = !e.DefaultPrevented;
            }

            _bridge.ThrowPendingCancel();
            return ok;
        }
        finally
        {
            _depth--;
        }
    }

    private void Validate(EventTarget target)
    {
        if (target.IsNull)
        {
            throw new ArgumentException("The target is the null target.", nameof(target));
        }

        if (!target.IsWindow && !ReferenceEquals(target.Node.Document, _bridge.Document) && !_bridge.Knows(target.Node))
        {
            throw new ArgumentException("The target belongs to another document.", nameof(target));
        }
    }

    private H.EventTargetRef Resolve(EventTarget target)
    {
        Validate(target);
        return _bridge.ToRef(target);
    }
}
