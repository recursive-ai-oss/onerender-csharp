using System.Runtime.ExceptionServices;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;
using H = RecursiveAI.OneHtml.Events;

namespace OneRender.Interaction;

/// <summary>
/// Connects a page's snapshot nodes to the mutable nodes OneHtml's dispatcher works on, and carries the host side of dispatch: where
/// listener exceptions go and what the page does for activation that reaches outside the document. A page that follows a mutable document
/// uses that document; any other page wraps its parsed document in one the first time an event needs it (a listener is added, or a
/// click needs its activation behaviour), so pages nobody listens to pay nothing.
/// </summary>
internal sealed class EventBridge : H.EventHostHooks
{
    private sealed class WindowTarget : H.HostEventTarget
    {
        public override bool IsGlobalObject => true;
    }

    private MutableDocument? _doc;
    private WorkingSnapshot? _snap;
    private readonly Document? _source;
    private H.HostEventTarget? _window;
    private ExceptionDispatchInfo? _pendingCancel;

    internal EventBridge(MutableDocument document, WorkingSnapshot snapshot)
    {
        _doc = document;
        _snap = snapshot;
        _ = Window;
    }

    internal EventBridge(Document source) => _source = source;

    /// <summary>The page, for the hooks that act on its state; null for a dispatcher made from a bare document.</summary>
    internal InteractivePage? Page { get; set; }

    /// <summary>True once the mutable document exists.</summary>
    internal bool IsLive => _doc is not null;

    /// <summary>The mutable document events are dispatched in.</summary>
    internal MutableDocument Doc
    {
        get
        {
            if (_doc is null)
            {
                // A parsed document: version 0 of its mutable twin is the document itself, so node indices stay the same.
                _doc = MutableDocument.Create(_source!);
                _snap = _doc.Snapshot();
                _ = Window;
            }

            return _doc;
        }
    }

    /// <summary>The snapshot whose nodes the page shows now.</summary>
    internal WorkingSnapshot Snap
    {
        get
        {
            _ = Doc;
            return _snap!;
        }
        set => _snap = value;
    }

    /// <summary>The document of <see cref="Snap"/>, or the source document while nothing was wrapped yet.</summary>
    internal Document Document => _snap?.Document ?? _source!;

    /// <summary>Makes <see cref="Snap"/> the snapshot of a flushed mutable page.</summary>
    internal void Follow(WorkingSnapshot snapshot) => _snap = snapshot;

    internal H.HostEventTarget Window
    {
        get
        {
            // The window above the document node (DOM §2.9 get the parent of a document); a host that made its own keeps it.
            if (_window is null || !ReferenceEquals(_doc?.EventWindow, _window))
            {
                MutableDocument d = Doc;
                _window = d.EventWindow;
                if (_window is null)
                {
                    _window = new WindowTarget();
                    d.EventWindow = _window;
                }
            }

            return _window;
        }
    }

    // ------------------------------------------------------------------ nodes and targets

    internal MutableNode ToMutable(Node node)
    {
        if (node.IsNull)
        {
            return default;
        }

        WorkingSnapshot s = Snap;
        if (ReferenceEquals(node.Document, s.Document))
        {
            return s.ToMutable(node);
        }

        // A listener that committed renumbered the page; the code that dispatched the event still holds nodes of the earlier numbering.
        if (Page is { } p && p.TryMutableOfOlder(node, out MutableNode older))
        {
            return older;
        }

        throw new ArgumentException("The target belongs to another document.", nameof(node));
    }

    internal Node ToNode(MutableNode node) => node.IsNull || node.IsStale ? default : Snap.ToNode(node);

    // True for a node of the page's current numbering or of one a flush replaced during a dispatch.
    internal bool Knows(Node node) => ReferenceEquals(node.Document, Document) || (Page is { } p && p.TryMutableOfOlder(node, out _));

    internal H.EventTargetRef ToRef(EventTarget target)
    {
        if (target.IsNull)
        {
            return default;
        }

        return target.IsWindow ? new H.EventTargetRef(Window) : new H.EventTargetRef(ToMutable(target.Node));
    }

    internal EventTarget ToTarget(H.EventTargetRef r)
    {
        if (r.IsNull)
        {
            return default;
        }

        if (r.IsNode)
        {
            return r.Node.IsStale ? default : EventTarget.Of(ToNode(r.Node));
        }

        return ReferenceEquals(r.Host, _window) ? EventTarget.Window : default;
    }

    // ------------------------------------------------------------------ listener errors

    internal ListenerExceptionHandler? Handler { get; set; }

    internal int ExceptionCount { get; private set; }

    internal Exception? LastException { get; private set; }

    internal DomEvent FacadeOf(H.DomEvent e)
    {
        if (e.HostData is DomEvent f)
        {
            f.Ctx = this;
            return f;
        }

        DomEvent made = DomEvent.Wrap(e, this);
        e.HostData = made;
        return made;
    }

    public override void ReportException(Exception exception, H.DomEvent e, H.EventTargetRef currentTarget)
    {
        if (exception is OperationCanceledException)
        {
            // A host's cancellation still stops the work: the dispatch finishes, then the exception leaves the public method.
            _pendingCancel ??= ExceptionDispatchInfo.Capture(exception);
            return;
        }

        ExceptionCount++;
        LastException = exception;
        if (Handler is not { } handler)
        {
            return;
        }

        try
        {
            handler(exception, FacadeOf(e), ToTarget(currentTarget));
        }
        catch (Exception inner) when (inner is not OperationCanceledException)
        {
            LastException = inner;
        }
    }

    internal void ThrowPendingCancel()
    {
        if (_pendingCancel is { } p)
        {
            _pendingCancel = null;
            p.Throw();
        }
    }

    // ------------------------------------------------------------------ host callbacks of activation and focus

    public override void SubmitForm(MutableNode form, MutableNode submitter)
    {
        // Nothing is navigated or sent: the page has no network. The submit event was the observable part.
        Page?.SubmitRequestedFromDom();
        Page?.SubmitEntries(form, submitter);
    }

    public override bool BeforeSubmit(MutableNode form, MutableNode submitter) => Page?.ValidateBeforeSubmit(form, submitter) ?? true;

    public override void FocusLabeledControl(MutableNode label, MutableNode control) => Page?.FocusLabeledControl(label, control);

    public override void ResetForm(MutableNode form) => Page?.ResetFormFromDom(form);

    public override void FocusChanged(MutableNode oldFocus, MutableNode newFocus)
    {
        if (Page is { } p)
        {
            p._focusLeaving = newFocus.IsNull && !oldFocus.IsNull;
            p._focusPending &= newFocus.IsNull;
        }
    }

    public override bool IsFocusable(MutableNode element) => Page is { } p ? p.IsFocusableForDom(element) : H.Focus.IsFocusableByMarkup(element);
}
