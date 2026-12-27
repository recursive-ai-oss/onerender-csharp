using OneRender.Forms;
using OneRender.Layout;
using OneRender.Style;
using OneRender.Tree;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Css;
using RecursiveAI.OneHtml.Mutation;
using RecursiveAI.OneHtml.Selectors;

namespace OneRender.Interaction;

// A page driven by a MutableDocument: the host edits the mutable document, and the page takes the net change set at its next flush.
public sealed partial class InteractivePage
{
    private MutableDocument? _mutable;
    private WorkingSnapshot? _snap;
    private WorkingSnapshot? _prevSnap;

    // The latest document version the page has looked at. It runs ahead of the shown snapshot when a commit changed nothing in net.
    private long _seenVersion;
    private readonly Dictionary<ulong, FormState.Parked> _parkedForm = [];

    /// <summary>
    /// Makes a laid-out interactive page that follows a mutable document. The host edits <paramref name="document"/> (insert, remove and move
    /// nodes, change attributes, classes, inline styles and text, set inner HTML); the page takes the net effect of those edits when it
    /// is next flushed: by <see cref="Flush"/>, by the next input or <see cref="Advance"/>, or by a layout query. Edits made since the
    /// document's last commit are committed by the page at that point.
    /// </summary>
    /// <remarks>
    /// <para>
    /// The page restyles the elements the change reaches, builds the styled nodes of inserted elements, removes those of removed ones, moves
    /// those of moved ones and patches boxes, layout and display list, keeping listeners, focus, hover, scroll positions, form state and
    /// running transitions and animations of the nodes that stay. The result equals a page created from the document as it is.
    /// </para>
    /// <para>
    /// A change is built again as a whole (<see cref="MutationRebuildCount"/> counts them, <see cref="LastMutationRebuildReason"/> says
    /// why) when it adds, removes or edits a style sheet, when the document's change journal does not reach back to the last flush, or
    /// when it reaches content that is built specially: the content of a form control, replaced element, <c>fieldset</c>, <c>details</c> or
    /// table part; generated content whose existence the change can alter; attributes that boxes read directly (<c>value</c>, <c>src</c>,
    /// <c>type</c>, <c>colspan</c> and so on); pages that use CSS counters; and a change of the root element. Listeners, focus, scroll
    /// positions and form state are kept then too.
    /// </para>
    /// <para>
    /// <see cref="Node"/> handles belong to one snapshot of the document: a page made this way renumbers its nodes at each flush, so
    /// read <see cref="NodeOf"/> again after a flush instead of keeping them. Hosts that keep <see cref="MutableNode"/> handles use the
    /// overloads and conversions that take them.
    /// </para>
    /// </remarks>
    /// <param name="document">The mutable document. It needs a document element.</param>
    /// <param name="options">Viewport, fonts and resource hooks.</param>
    /// <param name="interaction">Double-click timing, scroll step sizes and tab wrapping; null for the defaults.</param>
    /// <param name="cancellationToken">Cancels the work.</param>
    /// <returns>The interactive page.</returns>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    /// <exception cref="OperationCanceledException">Cancelled.</exception>
    public static InteractivePage Create(MutableDocument document, HtmlPageOptions options, InteractionOptions? interaction = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(document);
        ArgumentNullException.ThrowIfNull(options);
        interaction ??= new InteractionOptions();
        document.Commit();
        WorkingSnapshot snap = document.Snapshot(cancellationToken);
        HtmlPage page = HtmlPage.CreateWithStyles(snap.Document, options, out DocumentStyles styles, cancellationToken, incremental: true, animate: true, startTime: interaction.AnimationStartTime, styleSources: o => document.CreateStyleSourceOptions(snap, o), target: snap.ToNode(document.TargetElement));
        var created = new InteractivePage(page, styles, options, interaction, document, snap) { _mutable = document, _snap = snap, _seenVersion = snap.Version };
        created._motionNow = interaction.AnimationStartTime;
        // Joined from the start, so that an element removed before the first flush still leaves the top layer.
        _ = created.Feed;
        // The document's own edits fire events too (blur and focusout when the focused element is taken out of it), so the page's hooks are
        // in place from the start and not only once a host asks for the event document.
        document.EventHooks ??= created._bridge;
        created.ApplyInitialScrollTargets();
        created.SyncScrollControlsAtFlush(cancellationToken);
        return created;
    }

    /// <summary>The mutable document the page follows, or null for a page made from HTML or a parsed document that has not needed one. A page made from HTML starts to follow its event document's twin when an editing host first takes focus (see <see cref="DesignMode"/>), so <c>contenteditable</c> text can be edited.</summary>
    public MutableDocument? MutableDocument => _mutable;

    // A page made from parsed HTML edits a document no one else holds, so editing needs the mutable layer under it: the twin of the parsed
    // document that events already use. Version 0 of the twin is the parsed document itself (same nodes, same numbering), so nothing the
    // page, the host or the listeners hold is renumbered by the switch; the first edit's flush is an ordinary mutation flush from there.
    private void EnsureMutableLayer()
    {
        if (_mutable is not null || _disposed)
        {
            return;
        }

        _mutable = _bridge.Doc;
        _snap = _bridge.Snap;
        _seenVersion = _snap.Version;
        _ = Feed;
    }

    /// <summary>True when the mutable document has edits the page has not shown yet (always false for other pages).</summary>
    public bool HasPendingChanges => _mutable is not null && !_disposed && !_flushing && (_mutable.HasPendingChanges || _mutable.Version != _seenVersion);

    /// <summary>How many flushes built the page again as a whole instead of updating it in place; see <see cref="Create(MutableDocument, HtmlPageOptions, InteractionOptions?, CancellationToken)"/>.</summary>
    public int MutationRebuildCount { get; private set; }

    /// <summary>How many flushes took a change set.</summary>
    public int MutationFlushCount { get; private set; }

    /// <summary>Why the latest flush that built the page again did, or null when none did.</summary>
    public string? LastMutationRebuildReason { get; private set; }

    // What layout queries and input already showed since the last Flush, which Flush still reports.
    private InputOutcome _carriedOutcome;

    /// <summary>
    /// Shows the mutable document's edits: commits the pending ones, takes the changes since the last flush as one change set and brings
    /// styles, boxes, layout and the hit tester up to date. Does nothing, allocates nothing and returns <see cref="InputOutcome.None"/> when
    /// nothing is pending, and for pages that follow no mutable document. Edits that a layout query or an input call showed first since the last
    /// flush are reported by this call too, so a host that repaints when the result is not None does not miss them.
    /// </summary>
    /// <param name="cancellationToken">Cancels the work; the next call does it again.</param>
    /// <returns><see cref="InputOutcome.Relaid"/> when the page changed, with the focus and hover outcomes of what the change removed.</returns>
    /// <exception cref="OperationCanceledException">Cancelled.</exception>
    public InputOutcome Flush(CancellationToken cancellationToken = default)
    {
        InputOutcome outcome = _carriedOutcome;
        _carriedOutcome = InputOutcome.None;
        outcome |= HasPendingChanges ? FlushMutation(cancellationToken) : InputOutcome.None;
        outcome |= SyncTargetElement(cancellationToken);
        outcome |= DrainDomFormState(cancellationToken);
        RunAutofocus();
        StartWaitingAnimations();
        outcome |= SyncAnchorScroll(cancellationToken);
        outcome |= SyncScrollControlsAtFlush(cancellationToken);
        return outcome;
    }

    // Called at the start of everything that reads or changes the page.
    private void FlushPending(bool autofocus = true)
    {
        if (!_mediaSynced && !_disposed)
        {
            EnsureMediaSynced();
        }

        if (_mediaRelayout)
        {
            FlushMediaRelayout();
        }

        ApplyHostStates();

        // What a query shows first is still news to the host: the next Flush reports it, so a host that repaints on a non-None result sees it.
        if (_mutable is not null && HasPendingChanges)
        {
            _carriedOutcome |= FlushMutation(default);
        }

        _carriedOutcome |= SyncTargetElement(default);

        _carriedOutcome |= DrainDomFormState(default);
        ShowMovedStates(default);
        if (autofocus)
        {
            RunAutofocus();
        }

        StartWaitingAnimations();
        _carriedOutcome |= SyncAnchorScroll();
    }

    // Hover, press and focus move before their events run (UI Events 5.2, HTML focus update steps), and the cascade follows when the input
    // is done. A listener that reads the page in between is answered with the new states, as in a browser.
    private void ShowMovedStates(CancellationToken ct)
    {
        if (_statesDirty && !_flushing && !_disposed)
        {
            // Both the input being handled and the next Flush report it.
            _carriedStates = FlushStates(ct);
            _carriedOutcome |= _carriedStates;
        }
    }

    /// <summary>
    /// The page's node for a mutable node, valid until the next flush. Pending edits are shown first, as a layout query would. The null node
    /// for a node that is not attached to the document.
    /// </summary>
    /// <param name="node">A node of the mutable document the page follows.</param>
    /// <returns>The node in the page's current snapshot.</returns>
    /// <exception cref="InvalidOperationException">The page follows no mutable document.</exception>
    /// <exception cref="ArgumentException">The node belongs to another document.</exception>
    public Node NodeOf(MutableNode node)
    {
        CheckMutableNode(node);
        FlushPending();
        return _snap!.ToNode(node);
    }

    /// <summary>
    /// <see cref="SetNavigationStart(Node)"/> for a node of the mutable document the page follows. Pending edits are shown first.
    /// </summary>
    /// <param name="node">A node of the mutable document, or the null node to clear the starting point. A node that is not attached clears it.</param>
    /// <exception cref="InvalidOperationException">The page follows no mutable document.</exception>
    /// <exception cref="ArgumentException">The node belongs to another document.</exception>
    public void SetNavigationStart(MutableNode node)
    {
        CheckMutableNode(node);
        FlushPending();
        _navigationStart = node.IsNull ? default : _snap!.ToNode(node);
    }

    /// <summary>The mutable node a page node stands for, for a node of the current snapshot or of the one before the latest flush.</summary>
    /// <param name="node">A node of this page.</param>
    /// <returns>The mutable node; the null node for the null node.</returns>
    /// <exception cref="InvalidOperationException">The page follows no mutable document.</exception>
    /// <exception cref="ArgumentException">The node is from neither snapshot.</exception>
    public MutableNode MutableNodeOf(Node node)
    {
        if (_mutable is null)
        {
            throw new InvalidOperationException("The page follows no mutable document.");
        }

        if (node.IsNull)
        {
            return default;
        }

        if (ReferenceEquals(node.Document, _snap!.Document))
        {
            return _snap.ToMutable(node);
        }

        if (_prevSnap is not null && ReferenceEquals(node.Document, _prevSnap.Document))
        {
            return _prevSnap.ToMutable(node);
        }

        throw new ArgumentException("The node is from a snapshot older than the last flush.", nameof(node));
    }

    /// <summary>Forgets what the page keeps for a node that was removed from the document and will not be inserted again: its form state. Listeners belong to the mutable node and go with it.</summary>
    /// <param name="node">A node of the mutable document.</param>
    public void ReleaseState(MutableNode node)
    {
        if (node.IsNull)
        {
            return;
        }

        _parkedForm.Remove(node.Key);
    }

    /// <summary>The border box of an element in viewport coordinates (<c>getBoundingClientRect</c>), after showing the document's pending edits.</summary>
    /// <param name="element">An element of the mutable document the page follows.</param>
    /// <returns>The box; empty for an element that is not rendered or not attached.</returns>
    /// <exception cref="InvalidOperationException">The page follows no mutable document.</exception>
    public Rect GetBoundingClientRect(MutableNode element) {
        // NodeOf may rebuild the page and replace the query object, so the node is taken first.
        Node node = NodeOf(element);
        return _queries.GetBoundingClientRect(node);
    }

    /// <summary><c>offsetWidth</c> of an element after showing the document's pending edits.</summary>
    /// <param name="element">An element of the mutable document the page follows.</param>
    /// <returns>The layout width rounded to whole pixels; 0 when not rendered.</returns>
    public int OffsetWidth(MutableNode element) {
        // NodeOf may rebuild the page and replace the query object, so the node is taken first.
        Node node = NodeOf(element);
        return _queries.OffsetWidth(node);
    }

    /// <summary><c>offsetHeight</c> of an element after showing the document's pending edits.</summary>
    /// <param name="element">An element of the mutable document the page follows.</param>
    /// <returns>The layout height rounded to whole pixels; 0 when not rendered.</returns>
    public int OffsetHeight(MutableNode element) {
        // NodeOf may rebuild the page and replace the query object, so the node is taken first.
        Node node = NodeOf(element);
        return _queries.OffsetHeight(node);
    }

    /// <summary>The topmost element at a viewport point as a mutable node (<c>document.elementFromPoint</c>), after showing pending edits.</summary>
    /// <param name="x">Viewport x in CSS px.</param>
    /// <param name="y">Viewport y in CSS px.</param>
    /// <returns>The element, or the null node when the point is outside the viewport.</returns>
    public MutableNode MutableElementFromPoint(double x, double y)
    {
        Node n = ElementFromPoint(x, y);
        return n.IsNull || _mutable is null ? default : _snap!.ToMutable(n);
    }

    /// <summary>The topmost element at a viewport point as a mutable node, retargeted against the shadow root the query is made on (<c>shadowRoot.elementFromPoint</c>); see <see cref="ElementFromPoint(double, double, Node)"/>.</summary>
    /// <param name="x">Viewport x in CSS px.</param>
    /// <param name="y">Viewport y in CSS px.</param>
    /// <param name="root">The shadow root (a mutable node) the query is made on; the null node means the document.</param>
    /// <returns>The element, or the null node when the point is outside the viewport.</returns>
    public MutableNode MutableElementFromPoint(double x, double y, MutableNode root)
    {
        Node n = ElementFromPoint(x, y, root.IsNull ? default : NodeOf(root));
        return n.IsNull || _mutable is null ? default : _snap!.ToMutable(n);
    }

    /// <summary>The elements at a viewport point as mutable nodes, topmost first (<c>document.elementsFromPoint</c>), after showing pending edits; see <see cref="ElementsFromPoint"/>.</summary>
    /// <param name="x">Viewport x in CSS px.</param>
    /// <param name="y">Viewport y in CSS px.</param>
    /// <param name="results">Receives the elements.</param>
    /// <returns>How many were written; 0 for a page that follows no mutable document.</returns>
    public int MutableElementsFromPoint(double x, double y, Span<MutableNode> results)
    {
        FlushPending();
        if (_mutable is null)
        {
            return 0;
        }

        HitResult[] buffer = _hitBuffer;
        int n = _hits.HitTestAll(x, y, buffer.AsSpan(0, Math.Min(buffer.Length, results.Length)));
        for (int i = 0; i < n; i++)
        {
            Node node = buffer[i].Node;
            results[i] = node.IsNull ? default : _snap!.ToMutable(node);
            buffer[i] = default;
        }

        return n;
    }

    /// <summary>The text position under a viewport point as a mutable node and offset; see <see cref="CaretPositionFromPoint"/>.</summary>
    /// <param name="x">Viewport x in CSS px.</param>
    /// <param name="y">Viewport y in CSS px.</param>
    /// <param name="node">The text node, or the null node.</param>
    /// <param name="offset">The offset into its data.</param>
    /// <returns>True when the point is on text.</returns>
    public bool MutableCaretPositionFromPoint(double x, double y, out MutableNode node, out int offset)
    {
        node = default;
        if (!CaretPositionFromPoint(x, y, out Node n, out offset) || _mutable is null)
        {
            offset = 0;
            return false;
        }

        node = _snap!.ToMutable(n);
        return !node.IsNull;
    }

    /// <summary>The focused element as a mutable node, or the null node when nothing is focused or the page follows no mutable document.</summary>
    public MutableNode FocusedMutableNode => _mutable is null || _focused.IsNull ? default : _snap!.ToMutable(_focused);

    /// <summary>
    /// Gives focus to an element of the mutable document, with the semantics of <see cref="Focus(Node, FocusReason, bool, CancellationToken)"/>:
    /// the HTML focusing steps and focusable check, <c>:focus-visible</c> by <paramref name="reason"/>, and <c>blur</c>, <c>focusout</c>,
    /// <c>focus</c>, <c>focusin</c> in that order with <c>relatedTarget</c> (UI Events §3.3.2). Pending edits are shown first, so an element
    /// inserted in the same transaction can be focused.
    /// </summary>
    /// <param name="element">A focusable element, or the null node to clear focus.</param>
    /// <param name="reason">How focus was requested. Default <see cref="FocusReason.Script"/>.</param>
    /// <param name="scrollIntoView">Whether to scroll the element into view (nearest) when it is not fully visible. Default true.</param>
    /// <param name="cancellationToken">Cancels a restyle that follows.</param>
    /// <returns>What happened; <see cref="InputOutcome.None"/> when the element is not focusable, not attached, belongs to another document, or is already focused.</returns>
    /// <exception cref="InvalidOperationException">The page follows no mutable document.</exception>
    /// <exception cref="OperationCanceledException">Cancelled while restyling.</exception>
    public InputOutcome Focus(MutableNode element, FocusReason reason = FocusReason.Script, bool scrollIntoView = true, CancellationToken cancellationToken = default)
    {
        if (_mutable is null)
        {
            throw new InvalidOperationException("The page follows no mutable document.");
        }

        // Like the Node overload, an element of another document is not focusable here: no exception.
        if (!element.IsNull && !ReferenceEquals(element.Document, _mutable))
        {
            return InputOutcome.None;
        }

        FlushPending();
        return Focus(element.IsNull ? default : _snap!.ToNode(element), reason, scrollIntoView, cancellationToken);
    }

    // The page's node for a mutable node after showing pending edits, without throwing: false for the null node, a node of another document
    // and a page that follows no mutable document. The node is the null node when it is not attached.
    internal bool TryNodeOf(MutableNode node, out Node result)
    {
        result = default;
        if (_mutable is null || node.IsNull || !ReferenceEquals(node.Document, _mutable))
        {
            return false;
        }

        FlushPending();
        result = _snap!.ToNode(node);
        return true;
    }

    // The queries of the current page; `_queries` is replaced when a flush builds the page again.
    internal LayoutQueries CurrentQueries => _queries;

    /// <summary><c>element.focus(options)</c> for a node of the mutable document; see <see cref="Focus(Node, bool, bool?, CancellationToken)"/>. Pending edits are shown first.</summary>
    /// <param name="element">A focusable element, or the null node to clear focus.</param>
    /// <param name="preventScroll">True to leave the scroll positions alone.</param>
    /// <param name="focusVisible">Forces <c>:focus-visible</c> on or off; null uses the HTML heuristics.</param>
    /// <param name="cancellationToken">Cancels a restyle that follows.</param>
    /// <returns>What happened; <see cref="InputOutcome.None"/> when not focusable, not attached, of another document, or already focused.</returns>
    /// <exception cref="InvalidOperationException">The page follows no mutable document.</exception>
    public InputOutcome Focus(MutableNode element, bool preventScroll, bool? focusVisible, CancellationToken cancellationToken = default)
    {
        _focusVisibleOverride = focusVisible;
        try
        {
            return Focus(element, FocusReason.Script, !preventScroll, cancellationToken);
        }
        finally
        {
            _focusVisibleOverride = null;
        }
    }

    private void CheckMutableNode(MutableNode node)
    {
        if (_mutable is null)
        {
            throw new InvalidOperationException("The page follows no mutable document.");
        }

        if (!node.IsNull && !ReferenceEquals(node.Document, _mutable))
        {
            throw new ArgumentException("The node belongs to another document.", nameof(node));
        }
    }

    // ------------------------------------------------------------------ the flush

    private bool _flushing;

    // Snapshots the page replaced while an event was being dispatched. A listener that commits renumbers the page's nodes, but the code
    // that dispatched the event (its default action, the rest of a click) still holds nodes of the numbering it started with;
    // Renode finds them again by identity. Emptied by the first flush that happens outside any dispatch.
    private readonly List<WorkingSnapshot> _replacedInDispatch = [];

    // Above zero while a pointer input is handled: the press's own default actions flush at dispatch depth 0 and still hold nodes of the
    // numbering they started with, so the snapshots those flushes replace are kept until the input is done.
    private int _holdReplaced;

    // The node in the page's current snapshot for a node of an older one; the null node when it has left the document.
    private Node Renode(Node node)
    {
        if (node.IsNull || _mutable is null || ReferenceEquals(node.Document, _snap!.Document))
        {
            return node;
        }

        foreach (WorkingSnapshot old in _replacedInDispatch)
        {
            if (ReferenceEquals(old.Document, node.Document))
            {
                MutableNode m = old.ToMutable(node);
                return _snap.Contains(m) ? _snap.ToNode(m) : default;
            }
        }

        return node;
    }

    // An event target for a node that may come from a snapshot a listener's flush has replaced since the node was taken (a change after an
    // input, a second event on the same control).
    private EventTarget TargetOf(Node node)
    {
        // A node a listener removed has no place in the new snapshot: the event still goes to it, as it did before the flush.
        Node now = Renode(node);
        return EventTarget.Of(now.IsNull ? node : now);
    }

    // The mutable node of a node of a snapshot a flush replaced during a dispatch (see Renode), for the event bridge.
    internal bool TryMutableOfOlder(Node node, out MutableNode result)
    {
        result = default;
        if (_mutable is null || node.IsNull)
        {
            return false;
        }

        if (_prevSnap is not null && ReferenceEquals(node.Document, _prevSnap.Document))
        {
            result = _prevSnap.ToMutable(node);
            return true;
        }

        foreach (WorkingSnapshot old in _replacedInDispatch)
        {
            if (ReferenceEquals(old.Document, node.Document))
            {
                result = old.ToMutable(node);
                return true;
            }
        }

        foreach (WorkingSnapshot old in _eventSnapshots)
        {
            if (ReferenceEquals(old.Document, node.Document))
            {
                result = old.ToMutable(node);
                return true;
            }
        }

        return false;
    }

    private readonly List<WorkingSnapshot> _eventSnapshots = [];

    private InputOutcome FlushMutation(CancellationToken ct)
    {
        // A listener that runs during the flush (blur at a removed element) and asks for layout sees the page as it was until the flush ends.
        if (_flushing)
        {
            return InputOutcome.None;
        }

        _flushing = true;
        OneRender.Text.IFontResourceResolver? savedResolver = EnterFontScope();
        InputOutcome result;
        try
        {
            result = FlushMutationCore(ct);
        }
        finally
        {
            _flushing = false;
            ExitFontScope(savedResolver);
            NoteFontFaces();
        }

        SettleDetachedHover();
        return result;
    }

    // FlatChildrenChanged is a superset: it also names the plain parents of inserted and removed nodes. A batch whose only entries are such
    // nodes (an insert and its removal) changes nothing the page shows. Hosts and slots do change what the flat tree holds, so they count.
    private static bool OnlyOrdinaryFlatChildren(DocumentChanges c, WorkingSnapshot to)
    {
        if (c.IsApproximate || c.FlatChildrenChanged.Count == 0 || c.Inserted.Count + c.Removed.Count + c.Moved.Count + c.Attributes.Count + c.Classes.Count
            + c.InlineStyles.Count + c.Text.Count + c.ChildListChanged.Count + c.SlotsChanged.Count + c.ShadowRootsAttached.Count
            + c.AdoptedStyleSheetsChanged.Count + c.CustomElementsChanged.Count > 0)
        {
            return false;
        }

        foreach (MutableNode m in c.FlatChildrenChanged)
        {
            Node n = to.ToNode(m);
            if (n.IsNull || n.IsShadowHost || n.IsSlot || n.IsShadowRoot)
            {
                return false;
            }
        }

        return true;
    }

    private int[]? _identityMap;

    // A commit that only changed text, attributes or classes: no node came, left or moved, so every index is as it was. Not so after the
    // parsed document, version 0: the parser numbers nodes as it creates them, which is not tree order where it moves content before a table
    // (HTML, foster parenting) or reparents it (adoption agency), and the first snapshot made after it numbers them in tree order.
    private static bool KeepsEveryNodeIndex(DocumentChanges c, WorkingSnapshot from, WorkingSnapshot to) =>
        from.Version != 0 && !c.IsApproximate && c.Inserted.Count == 0 && c.Removed.Count == 0 && c.Moved.Count == 0 && c.ChildListChanged.Count == 0
        && c.FlatChildrenChanged.Count == 0 && c.SlotsChanged.Count == 0 && c.ShadowRootsAttached.Count == 0
        && from.Document.NodeCount == to.Document.NodeCount;

    private int[] IdentityMap(int count)
    {
        int[]? m = _identityMap;
        if (m is null || m.Length != count)
        {
            m = new int[count];
            for (int i = 0; i < m.Length; i++)
            {
                m[i] = i;
            }

            _identityMap = m;
        }

        return m;
    }

    private InputOutcome FlushMutationCore(CancellationToken ct)
    {
        MutableDocument md = _mutable!;
        InputOutcome outcome = InputOutcome.None;
        WorkingSnapshot to;
        StyleStep? step;
        ForgetRemovedFromTopLayer();
        while (true)
        {
            md.Commit();
            to = md.Snapshot(ct);
            if (to.Version == _seenVersion)
            {
                return outcome;
            }

            // A style-only flush since the last one has run the cascade for its version already. A transition or animation that starts from
            // those styles needs that version shown first.
            StyleStep? prior = PendingStep();
            step = prior;
            if (prior is not null && prior.To.Version != to.Version)
            {
                DocumentChanges since = md.ChangesSince(_snap!);
                step = since.IsApproximate ? null : NextStep(prior, to, since, ct);
                if (step is not null && StartsMotion(prior, step))
                {
                    outcome |= ShowStep(prior, ct);
                    continue;
                }
            }

            break;
        }

        WorkingSnapshot from = _snap!;
        DocumentChanges changes = step?.Changes ?? md.ChangesSince(from);
        // HTML focus fixup: the document drops focus when the focused element is removed from it, also by a move that removes and inserts;
        // a state-preserving move keeps it. While blur and focusout run the document designates no element (HTML, focus update steps), so a
        // flush from their listeners says nothing about the element that is about to take focus.
        if (!_focusPending && !_focused.IsNull && RecursiveAI.OneHtml.Events.Focus.FocusedElement(md).IsNull)
        {
            outcome |= SetFocus(default, FocusReason.Script, false);
        }

        if (changes.IsEmpty || OnlyOrdinaryFlatChildren(changes, to))
        {
            _seenVersion = to.Version;
            _styleStep = null;
            // An element taken out and put back where it was is the same document, but its scrolling starts again.
            HashSet<int>? gone = TakeRemovedElements(_snap!);
            bool reload = gone is not null && _page.Styled.Frames?.Forget(gone) == true;
            if (reload)
            {
                ReleaseGoneFrames();
                _repaintList = null;
            }

            if (_page.Scroll.Forget(_page.Styled, gone) | reload)
            {
                _controlsVersion = -1;
                _generation++;
                outcome |= InputOutcome.Scrolled;
            }

            // Edits that cancelled out (an insert and its removal): the page shows the same document, so nothing is restyled or laid out.
            return outcome;
        }
        MutationFlushCount++;
        outcome |= FlushStates(ct);

        // Interaction that names a node that leaves is settled while the page still has the old numbering, so the events go to nodes
        // that are still in the page's document: focus fixup (HTML), and hover and press fall back to the nearest node that stays.
        outcome |= SettleLeavingStates(from, to, ct);
        outcome |= FlushStates(ct);

        // A state that changed just now is in the page's styles and not in the step's.
        _styleStep = step;
        step = PendingStep() ?? NextStep(null, to, changes, ct);
        _styleStep = null;
        outcome |= ApplyStep(step, ct);
        ReleaseGoneFrames();
        return outcome;
    }

    // How many restyled elements the last mutation flush did not compute again, their custom properties alone having changed.
    internal int LastKeptStyles => _page.LastKeptStyles;

    // Brings the page from the version it shows to the one the step's cascade is of.
    private InputOutcome ApplyStep(StyleStep step, CancellationToken ct)
    {
        MutableDocument md = _mutable!;
        WorkingSnapshot from = _snap!;
        WorkingSnapshot to = step.To;
        DocumentChanges changes = step.Changes;
        InputOutcome outcome = InputOutcome.None;
        bool missedMedia = _mediaBehind;
        _mediaBehind = true;
        CaptureAnchors();
        DocumentStyles oldView = CurrentView();
        // A commit of value edits (text, attributes, classes) keeps every node's index: the map is one array shared by such commits, and
        // nothing that follows walks the document to renumber it.
        bool identity = KeepsEveryNodeIndex(changes, from, to);
        int[] oldToNew;
        if (identity)
        {
            oldToNew = IdentityMap(from.Document.NodeCount);
        }
        else
        {
            oldToNew = new int[from.Document.NodeCount];
            from.MapTo(to, oldToNew);
        }

        // From here the page and its state are numbered by the new snapshot.
        if (_events.Depth == 0 && _holdReplaced == 0)
        {
            _replacedInDispatch.Clear();
        }
        else
        {
            _replacedInDispatch.Add(from);
        }

        _prevSnap = from;
        _snap = to;
        _bridge.Follow(to);
        _seenVersion = to.Version;
        RemapState(from, to, oldToNew, changes);

        // The restyle's styles hold the interaction state and the form overrides of the nodes that stayed, and are read as they are. Live styles
        // cost a pass over every element to make and lose the pseudo-element answers found so far, so they are made when a state next changes,
        // and here only when the page keeps form state the styles lack (a removed node that came back).
        DocumentStyles view = step.Styles;
        LiveDocumentStyles? live = null;
        if (_page.Form.HasStyleState)
        {
            FormStateChange[] kept = FormStyleChanges(to.Document);
            if (!Holds(view.Context.FormState, kept))
            {
                live = LiveDocumentStyles.Create(view);
                live.ApplyFormState(kept);
            }
        }

        _view = view;
        _live = live;
        _viewStale = live is not null;
        _snapshot = null;

        StyleSource source = live is null ? new(view) : new(live);
        bool sheets = (changes.Impact & StyleImpact.StyleSheets) != 0;
        _motionNow = Math.Max(_motionNow, _lastTime);
        string? reason = null;
        if (changes.IsApproximate)
        {
            reason = "change journal";
        }
        else if (DisableInPlaceRestyle || !_page.CanRestyleInPlace)
        {
            reason = "no incremental pipeline";
        }

        // Also asked when the page is built again anyway: it loads the fonts the new sheets name.
        if (sheets)
        {
            string? fromSheets = _page.TakeSheets(oldView, view, ct);
            reason ??= fromSheets;
        }

        // The cascade names the elements whose style or ::before, ::after or ::marker may differ, also when sheets changed; what the page reads
        // from the sheets itself is brought up to date beside them (see HtmlPage.ApplyMutation). After a full recompute it names none: every one
        // of them may have changed.
        bool newRules = sheets && !SheetsOnlyInNewShadowTrees(changes, to);
        bool everyStyle = step.Full;
        IReadOnlyList<int> restyled = everyStyle ? Elements(to.Document) : step.Restyled;

        bool applied = false;
        int laidOut = _page.Fragments.Version;
        var touched = _page.Boxes.ChangeStamp;
        if (reason is null)
        {
            _page.KeepTextNodes = _designMode || (!_selAnchor.IsNull && (!_selAnchor.Equals(_selFocus) || _selAnchorOffset != _selFocusOffset));
            HtmlPage.MutationResult r = _page.TryApplyMutation(changes, from, to, oldToNew, oldView, source, restyled as int[] ?? [.. restyled], everyStyle ? null : step.PseudoMayDiffer, _motionNow, ct, everyStyle, newRules, everyStyle ? null : step.CustomOnly);
            applied = r.Applied;
            reason = r.Reason;
        }
        else
        {
            _page.PrepareForRebuild(to, oldToNew);
        }

        // A state-preserving move keeps an element in the top layer, and what its old and new places block changes: the top layer is
        // shown again after this flush. A page built again below shows it already.
        _topLayerLeft = applied && (_topLayerLeft || (_page.Form.TopLayerCount > 0 && changes.Moved.Count > 0));

        // New rules can restyle what only painting reads (::selection, spelling marks), which no box that was touched shows.
        _imagePaint |= newRules;
        if (applied)
        {
            if (!everyStyle && !newRules && _page.Fragments.Version == laidOut)
            {
                // Nothing was laid out, so the index still holds unless a restyle moved a box in the stacking order or gave it a scope.
                if (_page.Boxes.ChangeStamp != touched || _page.Boxes.TouchedExotic)
                {
                    _hits.StylesMoved();
                }
            }
            else if (!everyStyle && !newRules && (changes.Impact == StyleImpact.Text || _page.Fragments.ShiftVersion == _page.Fragments.Version
                || _page.Fragments.SpliceVersion == _page.Fragments.Version))
            {
                // Typed text, or a box that changed size and kept its place in the flow: a layout of one box alone (and the siblings it moved) leaves the
                // index of everything else as it was.
                _hits.RebuildAfterSplice();
                if (_page.Boxes.ChangeStamp != touched || _page.Boxes.TouchedExotic)
                {
                    // A restyle may have reached a box outside what was laid out.
                    _hits.StylesMoved();
                }
            }
            else
            {
                _hits.Invalidate();
            }

            LastMutationRebuildReason = null;
        }
        else
        {
            reason ??= "not applied in place";
            MutationRebuildCount++;
            LastMutationRebuildReason = reason;
            HtmlPage old = _page;
            _page = Rebuilt(old, source.ToSnapshot(), reason, ct);
            _hits = NewHitTester(_page);
            _queries = new LayoutQueries(_page, _hits, this);
        }

        // The new snapshot may have other scroll parts while every scroll position stayed: their states are worked out again.
        _controlsVersion = -1;
        SettleContainers(ct);
        _generation++;
        outcome |= InputOutcome.Relaid;

        // Events for elements this flush removed wait for a frame: the numbering that still names them is kept until then.
        if (_page.Motion?.HasEventsFor(from.Document) == true)
        {
            _eventSnapshots.Add(from);
        }
        _holdSnapEvents = true;
        try
        {
            ApplyAnchors();
            ApplyInitialScrollTargets();
            outcome |= ClampScrollPositions();
        }
        finally
        {
            _holdSnapEvents = false;
        }

        UpdateAllSnapTargets();
        SettleDetachedHover();
        outcome |= RefreshHover();
        if (!_focused.IsNull && !IsFocusableNode(_focused))
        {
            outcome |= SetFocus(default, FocusReason.Script, false);
        }

        FlushSelectionSignal();
        RefreshHostViewAfterFlush();
        // A flush that did not get this far (cancelled, or a listener threw) leaves arrivals that no later change list names.
        if (changes.IsApproximate || missedMedia)
        {
            SyncMedia();
        }
        else if (changes.Inserted.Count + changes.Attributes.Count + changes.ChildListChanged.Count > 0)
        {
            SyncMedia(changes, to);
        }

        _mediaBehind = false;

        outcome |= SettleFullscreen();
        outcome |= ResetChangedSelects(changes, ct);
        return outcome | FlushStates(ct);
    }

    // A component brings its style sheet with it: a sheet in the shadow tree of a host that is itself new reaches only that host and what it holds
    // (CSS Scoping 2.1), all of which is styled as it is inserted. The elements that were there keep their rules, and the cascade has named those
    // whose styles moved. False whenever an edit could have changed any other sheet.
    private static bool SheetsOnlyInNewShadowTrees(DocumentChanges changes, WorkingSnapshot to)
    {
        if (changes.IsApproximate || changes.ShadowRootsAttached.Count == 0 || changes.AdoptedStyleSheetsChanged.Count > 0 || changes.Removed.Count > 0 || changes.Moved.Count > 0)
        {
            return false;
        }

        foreach (AttributeChange a in changes.Attributes)
        {
            if (IsSheetElement(to.ToNode(a.Element)))
            {
                return false;
            }
        }

        foreach (MutableNode m in changes.ChildListChanged)
        {
            if (IsSheetElement(to.ToNode(m)))
            {
                return false;
            }
        }

        foreach (TextChange t in changes.Text)
        {
            Node n = to.ToNode(t.Node);
            if (!n.IsNull && IsSheetElement(n.Parent))
            {
                return false;
            }
        }

        var inserted = new HashSet<int>();
        foreach (InsertedNode i in changes.Inserted)
        {
            Node n = to.ToNode(i.Node);
            if (!n.IsNull && !n.IsShadowRoot)
            {
                inserted.Add(n.Index);
            }
        }

        // Every root that was attached belongs to a host that is new.
        foreach (MutableNode m in changes.ShadowRootsAttached)
        {
            Node root = to.ToNode(m);
            bool fresh = false;
            for (Node a = root.IsNull ? default : root.IsShadowRoot ? root.Host : root; !a.IsNull && !fresh; a = a.IsShadowRoot ? a.Host : a.Parent)
            {
                fresh = inserted.Contains(a.Index);
            }

            if (!fresh)
            {
                return false;
            }
        }

        // No sheet arrived in a tree that was there before: not among the new nodes of the light tree, and not as a new node of an older shadow tree.
        var walk = new Stack<Node>();
        foreach (int index in inserted)
        {
            Node top = to.Document.GetNode(index);
            walk.Push(top);
            while (walk.TryPop(out Node n))
            {
                if (IsSheetElement(n) && !InNewShadowTree(n, inserted))
                {
                    return false;
                }

                for (Node c = n.FirstChild; !c.IsNull; c = c.NextSibling)
                {
                    walk.Push(c);
                }
            }
        }

        return true;

        static bool InNewShadowTree(Node n, HashSet<int> inserted)
        {
            for (Node a = n; !a.IsNull; a = a.Parent)
            {
                if (a.IsShadowRoot)
                {
                    for (Node h = a.Host; !h.IsNull; h = h.IsShadowRoot ? h.Host : h.Parent)
                    {
                        if (inserted.Contains(h.Index))
                        {
                            return true;
                        }
                    }

                    return false;
                }
            }

            return false;
        }
    }

    private static bool IsSheetElement(Node n) =>
        !n.IsNull && n.Kind == NodeKind.DocumentType || !n.IsNull && n.IsElement && n.LocalName is "style" or "link" or "base";

    private static int[] Elements(Document document)
    {
        var list = new List<int>(document.NodeCount / 2);
        for (int i = 0; i < document.NodeCount; i++)
        {
            if (document.GetNode(i).IsElement)
            {
                list.Add(i);
            }
        }

        return [.. list];
    }

    private FormStateChange[] FormStyleChanges(Document doc)
    {
        var list = new List<FormStateChange>();
        _page.Form.CollectStyleState(list, i => doc.GetNode(i));
        return [.. list];
    }

    // True when applying the changes would change nothing. A kind this does not read counts as a change.
    private static bool Holds(FormStateOverrides state, ReadOnlySpan<FormStateChange> changes)
    {
        foreach (FormStateChange c in changes)
        {
            bool held = c.Kind switch
            {
                FormStateKind.Checked => state.GetChecked(c.Element) == c.Value,
                FormStateKind.Indeterminate => state.GetIndeterminate(c.Element) == c.Value,
                FormStateKind.Value => string.Equals(state.GetValue(c.Element), c.Text, StringComparison.Ordinal),
                _ => false,
            };
            if (!held)
            {
                return false;
            }
        }

        return true;
    }

    // Hover, press and focus on a node that is not in the new snapshot.
    private InputOutcome SettleLeavingStates(WorkingSnapshot from, WorkingSnapshot to, CancellationToken ct)
    {
        InputOutcome outcome = InputOutcome.None;
        bool Gone(Node n) => !n.IsNull && !to.Contains(from.ToMutable(n));
        Node Survivor(Node n)
        {
            // The flat tree (a shadow root is not an element the style state can name; its host stands in for it).
            for (Node a = n; !a.IsNull; a = a.FlatParent)
            {
                if (a.IsElement && to.Contains(from.ToMutable(a)))
                {
                    return a;
                }
            }

            return default;
        }

        if (Gone(_focused))
        {
            // HTML focus fixup: the element no longer renders, so the document has no focused element; blur and focusout fire at it.
            outcome |= SetFocus(default, FocusReason.Script, false);
        }

        if (Gone(_hovered))
        {
            // RemapState and SettleDetachedHover finish the job: the pointer stands over the survivor until the boundary events are sent.
            _hovered = Survivor(_hovered);
            _hoverDetached = !_hovered.IsNull;
            MarkDirty();
        }

        if (Gone(_active))
        {
            _active = Survivor(_active);
            MarkDirty();
        }

        for (int i = 0; i < _downTarget.Length; i++)
        {
            if (Gone(_downTarget[i]))
            {
                _downTarget[i] = default;
            }
        }

        if (Gone(_lastDownNode))
        {
            _lastDownNode = default;
        }

        if (Gone(_dragRange))
        {
            _dragRange = default;
        }

        if (Gone(_navigationStart))
        {
            _navigationStart = default;
        }

        int open = _page.Form.OpenIndex;
        if (open >= 0 && Gone(from.Document.GetNode(open)))
        {
            _page.Form.SetOpen(from.Document.GetNode(open), false);
        }

        return outcome;
    }

    private readonly List<MutableNode> _removed = [];

    // The elements of `snapshot` that have been removed since the last call, also those put back elsewhere or where they were: they start
    // their scrolling again at 0, as in browsers. A state-preserving move removes nothing.
    private HashSet<int>? TakeRemovedElements(WorkingSnapshot snapshot)
    {
        _removed.Clear();
        _feed?.TakeRemoved(_removed);
        HashSet<int>? found = null;
        foreach (MutableNode m in _removed)
        {
            if (snapshot.Contains(m))
            {
                (found ??= []).Add(snapshot.ToNode(m).Index);
            }
        }

        return found;
    }

    // Everything the page keys by a node's index or holds a node handle for moves to the new snapshot's numbering; state of nodes that left is
    // parked under their identity and comes back when the same node is inserted again.
    private void RemapState(WorkingSnapshot from, WorkingSnapshot to, int[] oldToNew, DocumentChanges changes)
    {
        Document doc = to.Document;
        Func<int, ulong> keyOf = i => from.ToMutable(from.Document.GetNode(i)).Key;
        _page.Form.Remap(oldToNew, keyOf, _parkedForm);
        // Before the styled tree takes the new numbering.
        HashSet<int>? left = TakeRemovedElements(from);
        _page.Scroll.Forget(_page.Styled, left);
        _page.Scroll.Renumber(oldToNew, left);
        _page.Scroll.Remembered.Renumber(oldToNew, left);
        _page.Styled.Frames?.Renumber(oldToNew, left);
        RemapScrollTargets(oldToNew);
        RemapScrollControls(oldToNew);
        Node Re(Node n) => n.IsNull ? default : n.Index < oldToNew.Length && oldToNew[n.Index] >= 0 ? doc.GetNode(oldToNew[n.Index]) : default;
        // Pointer Events 3 §4.2.2 / UI Events: when the element the pointer was last over leaves the document or is moved, the pointer is over the
        // nearest ancestor that stayed; its own ancestors keep the "entered" state they had, so the next boundary run sends no second enter to them.
        if (!_hovered.IsNull)
        {
            Node survivor = default;
            bool detached = false;
            for (Node cur = from.Document.GetNode(_hovered.Index); !cur.IsNull; cur = cur.FlatParent)
            {
                bool gone = cur.Index >= oldToNew.Length || oldToNew[cur.Index] < 0;
                if (gone || WasMoved(cur, from, changes))
                {
                    detached = true;
                    continue;
                }

                if (cur.IsElement)
                {
                    survivor = doc.GetNode(oldToNew[cur.Index]);
                    break;
                }
            }

            _hovered = survivor;
            _hoverDetached |= detached && !survivor.IsNull;
        }

        _active = Re(_active);
        _focused = Re(_focused);
        _appliedHover = Re(_appliedHover);
        _appliedActive = Re(_appliedActive);
        _appliedFocus = Re(_appliedFocus);
        _editElement = Re(_editElement);
        SpellRemapControls(Re);
        _navigationStart = Re(_navigationStart);
        _lastDownNode = Re(_lastDownNode);
        _dragRange = Re(_dragRange);
        RemapPointers(Re);
        RemapPendingScroll(Re);
        _deferredChange = Re(_deferredChange);
        _deferredSelect = Re(_deferredSelect);
        for (int i = 0; i < _downTarget.Length; i++)
        {
            _downTarget[i] = Re(_downTarget[i]);
        }

        if (!_selAnchor.IsNull)
        {
            RemapSelection(Re);
        }

        for (int i = _smoothCount - 1; i >= 0; i--)
        {
            if (_smooth[i].Viewport)
            {
                continue;
            }

            Node moved = Re(_smooth[i].Target);
            if (moved.IsNull)
            {
                RemoveSmooth(i);
            }
            else
            {
                _smooth[i].Target = moved;
            }
        }

        Array.Clear(_order, 0, _order.Length);
        _orderCount = 0;
        _openApplied = _openApplied >= 0 && _openApplied < oldToNew.Length ? oldToNew[_openApplied] : -1;
        _listAnchor = _listAnchor >= 0 && _listAnchor < oldToNew.Length ? oldToNew[_listAnchor] : -1;
        _listAnchorSelect = _listAnchorSelect >= 0 && _listAnchorSelect < oldToNew.Length ? oldToNew[_listAnchorSelect] : -1;
        _listFocus = _listFocus >= 0 && _listFocus < oldToNew.Length ? oldToNew[_listFocus] : -1;
        if (_mark.Length < doc.NodeCount)
        {
            _mark = new int[Math.Max(doc.NodeCount, _mark.Length * 2)];
        }

        if (_parkedForm.Count > 0)
        {
            foreach (InsertedNode ins in changes.Inserted)
            {
                Node root = to.ToNode(ins.Node);
                if (root.IsNull)
                {
                    continue;
                }

                RestoreParked(to, root);
                foreach (Node d in root.Descendants)
                {
                    RestoreParked(to, d);
                }
            }
        }
    }

    // True when the node is one of the batch's moved nodes (removed from where it was and inserted elsewhere, or at the same place again).
    private static bool WasMoved(Node oldNode, WorkingSnapshot from, DocumentChanges changes)
    {
        if (changes.Moved.Count == 0)
        {
            return false;
        }

        ulong key = from.ToMutable(oldNode).Key;
        foreach (MovedNode m in changes.Moved)
        {
            if (m.Node.Key == key)
            {
                return true;
            }
        }

        return false;
    }

    // After a flush that took the pointer's last-over element out of the document (or moved it): the element under the pointer now gets the
    // boundary events, as the browser's update after layout sends them. If it is the ancestor the pointer was retargeted to, that is a lone
    // over event (the ancestors are already entered); if it is something else, the run goes on from the ancestor without an out event for the
    // element that is gone.
    private void SettleDetachedHover()
    {
        if (!_hoverDetached)
        {
            return;
        }

        _hoverDetached = false;
        if (!_havePointer || _hovered.IsNull)
        {
            return;
        }

        Node target = _hits.HitTest(_lastX, _lastY, out HitResult hit) ? hit.Node : default;
        var p = new PointerInput { Action = PointerAction.Move, X = _lastX, Y = _lastY, Buttons = _lastButtons, Modifiers = _lastModifiers, Time = _lastTime };
        if (target.IsNull || target.Equals(_hovered))
        {
            Node over = _hovered;
            FireBoundary(false, "over", true, true, over, in p, default);
            over = Renode(over);
            if (!over.IsNull)
            {
                FireBoundary(true, "over", true, true, over, in p, default);
            }

            return;
        }

        SetHovered(target, in p, HoverEvents.Both, suppressOut: true);
    }

    private void RestoreParked(WorkingSnapshot to, Node n)
    {
        ulong key = to.ToMutable(n).Key;
        if (_parkedForm.Remove(key, out FormState.Parked? form))
        {
            _page.Form.Restore(n.Index, form);
        }
    }
}
