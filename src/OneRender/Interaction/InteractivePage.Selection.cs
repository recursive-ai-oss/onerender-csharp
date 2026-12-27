using System.Text;
using OneRender.Tree;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;

namespace OneRender.Interaction;

/// <summary>What <c>selection.type</c> reports (Selection API §3): <c>None</c>, <c>Caret</c> for a collapsed selection, <c>Range</c> otherwise.</summary>
public enum SelectionType : byte
{
    /// <summary>There is no selection.</summary>
    None,

    /// <summary>The selection is collapsed: a caret position.</summary>
    Caret,

    /// <summary>The selection covers something.</summary>
    Range,
}

/// <summary>
/// The document's selection (Selection API): an anchor and a focus boundary point, each a node and an offset. For a text, comment or processing
/// instruction node the offset counts UTF-16 code units of its data; for any other node it counts child nodes. The handles belong to the page's
/// current snapshot: read them again after a flush that changed the document.
/// </summary>
public readonly struct PageSelection
{
    internal PageSelection(Node anchorNode, int anchorOffset, Node focusNode, int focusOffset, bool backward, bool controlRange = false)
    {
        _controlRange = controlRange;
        AnchorNode = anchorNode;
        AnchorOffset = anchorOffset;
        FocusNode = focusNode;
        FocusOffset = focusOffset;
        IsBackward = backward;
    }

    // A selection inside a text control is reported at the control's position in its parent, and is a range when text of the control is selected.
    private readonly bool _controlRange;

    /// <summary><c>anchorNode</c>: where the selection started; the null node when there is none.</summary>
    public Node AnchorNode { get; }

    /// <summary><c>anchorOffset</c>.</summary>
    public int AnchorOffset { get; }

    /// <summary><c>focusNode</c>: where the selection ends (the end that moves when it is extended).</summary>
    public Node FocusNode { get; }

    /// <summary><c>focusOffset</c>.</summary>
    public int FocusOffset { get; }

    /// <summary>
    /// True when the focus comes before the anchor in tree order (a backward selection). For the selection of a focused text control, whose
    /// anchor and focus are the same point of its parent, true when the selection inside the control is backward.
    /// </summary>
    public bool IsBackward { get; }

    /// <summary><c>rangeCount</c>: 0 or 1; the engine keeps one range, as browsers other than Firefox do.</summary>
    public int RangeCount => AnchorNode.IsNull ? 0 : 1;

    /// <summary><c>isCollapsed</c>: true with no selection, and when anchor and focus are the same point.</summary>
    public bool IsCollapsed => AnchorNode.IsNull || (AnchorNode.Equals(FocusNode) && AnchorOffset == FocusOffset);

    /// <summary><c>type</c>.</summary>
    public SelectionType Type => AnchorNode.IsNull ? SelectionType.None : (IsCollapsed && !_controlRange ? SelectionType.Caret : SelectionType.Range);
}

/// <summary>Receives a change of the document selection, after the change is made.</summary>
/// <param name="page">The page.</param>
public delegate void SelectionChangedHandler(InteractivePage page);

public sealed partial class InteractivePage
{
    private Node _selAnchor, _selFocus;
    private int _selAnchorOffset, _selFocusOffset;
    private bool _selectionChangePending;

    /// <summary>
    /// Raised each time the document selection changes (<c>selectionchange</c>). A <c>selectionchange</c> event is also dispatched at the document through
    /// <see cref="Events"/>. Both happen inside the call that changed the selection; a runtime that wants the event as a task queues it from this signal.
    /// </summary>
    public event SelectionChangedHandler? SelectionChanged;

    /// <summary>The document selection (Selection API): anchor, focus, <see cref="PageSelection.Type"/>. The page has none until a script sets one.</summary>
    public PageSelection DocumentSelection
    {
        get
        {
            FlushPending();
            return CurrentSelection();
        }
    }

    private PageSelection CurrentSelection()
    {
        // As Chrome reports it, the selection of a focused text control is the point of the control in its parent (a range when some of the text is
        // selected); its text is what GetDocumentSelectionText returns.
        if (Active() is { } session && !_editElement.Parent.IsNull)
        {
            Node parent = _editElement.Parent;
            int index = 0;
            for (Node c = parent.FirstChild; !c.IsNull && !c.Equals(_editElement); c = c.NextSibling)
            {
                index++;
            }

            return new PageSelection(parent, index, parent, index, session.Editor.Focus < session.Editor.Anchor, controlRange: !session.Editor.IsCollapsed);
        }

        return _selAnchor.IsNull ? default : new PageSelection(_selAnchor, _selAnchorOffset, _selFocus, _selFocusOffset, ComparePoints(_selFocus, _selFocusOffset, _selAnchor, _selAnchorOffset) < 0);
    }

    /// <summary><c>selection.collapse(node, offset)</c>: puts the caret at a point. A null node removes the selection (<c>collapse(null)</c>).</summary>
    /// <param name="node">A node of the page's document or of a shadow tree in it, not a DOCTYPE.</param>
    /// <param name="offset">UTF-16 offset into character data, or a child index, no larger than the node's length.</param>
    /// <returns>False, changing nothing, for a node of another tree or an offset beyond the node's length (the DOM <c>IndexSizeError</c>).</returns>
    public bool CollapseSelection(Node node, int offset)
    {
        FlushPending();
        if (node.IsNull)
        {
            return RemoveSelection();
        }

        return IsValidPoint(node, offset) && SetSelectionPoints(node, offset, node, offset);
    }

    /// <summary><c>selection.setBaseAndExtent(anchorNode, anchorOffset, focusNode, focusOffset)</c>.</summary>
    /// <param name="anchorNode">The node the selection starts in.</param>
    /// <param name="anchorOffset">The offset in it.</param>
    /// <param name="focusNode">The node it ends in.</param>
    /// <param name="focusOffset">The offset in it.</param>
    /// <returns>False, changing nothing, when either point is invalid or the two are in different trees.</returns>
    public bool SetBaseAndExtent(Node anchorNode, int anchorOffset, Node focusNode, int focusOffset)
    {
        FlushPending();
        return IsValidPoint(anchorNode, anchorOffset) && IsValidPoint(focusNode, focusOffset) && SetSelectionPoints(anchorNode, anchorOffset, focusNode, focusOffset);
    }

    /// <summary>
    /// <c>selection.extend(node, offset)</c>: moves the focus, keeping the anchor. A node of another tree (the document's or a shadow tree) than the
    /// anchor's puts the caret at the point.
    /// </summary>
    /// <param name="node">The new focus node.</param>
    /// <param name="offset">The offset in it.</param>
    /// <returns>False when there is no selection (<c>InvalidStateError</c>), or the point is invalid.</returns>
    public bool ExtendSelection(Node node, int offset)
    {
        FlushPending();
        if (_selAnchor.IsNull || !IsValidPoint(node, offset))
        {
            return false;
        }

        // Selection API, extend(): when the new focus is in another tree than the range, both ends of the range go to it.
        return SameTree(_selAnchor, node) ? SetSelectionPoints(_selAnchor, _selAnchorOffset, node, offset) : SetSelectionPoints(node, offset, node, offset);
    }

    /// <summary><c>selection.selectAllChildren(node)</c>: selects the node's contents.</summary>
    /// <param name="node">The node.</param>
    /// <returns>False for an invalid node.</returns>
    public bool SelectAllChildren(Node node)
    {
        FlushPending();
        return !node.IsNull && IsValidPoint(node, 0) && SetSelectionPoints(node, 0, node, PointLength(node));
    }

    /// <summary><c>selection.collapseToStart()</c>.</summary>
    /// <returns>False when there is no selection.</returns>
    public bool CollapseSelectionToStart()
    {
        FlushPending();
        if (_selAnchor.IsNull)
        {
            return false;
        }

        bool backward = ComparePoints(_selFocus, _selFocusOffset, _selAnchor, _selAnchorOffset) < 0;
        return backward ? SetSelectionPoints(_selFocus, _selFocusOffset, _selFocus, _selFocusOffset) : SetSelectionPoints(_selAnchor, _selAnchorOffset, _selAnchor, _selAnchorOffset);
    }

    /// <summary><c>selection.collapseToEnd()</c>.</summary>
    /// <returns>False when there is no selection.</returns>
    public bool CollapseSelectionToEnd()
    {
        FlushPending();
        if (_selAnchor.IsNull)
        {
            return false;
        }

        bool backward = ComparePoints(_selFocus, _selFocusOffset, _selAnchor, _selAnchorOffset) < 0;
        return backward ? SetSelectionPoints(_selAnchor, _selAnchorOffset, _selAnchor, _selAnchorOffset) : SetSelectionPoints(_selFocus, _selFocusOffset, _selFocus, _selFocusOffset);
    }

    /// <summary><c>selection.removeAllRanges()</c> / <c>empty()</c>.</summary>
    /// <returns>True when there was a selection.</returns>
    public bool RemoveSelection()
    {
        FlushPending();
        if (_selAnchor.IsNull)
        {
            return false;
        }

        _selAnchor = _selFocus = default;
        _selAnchorOffset = _selFocusOffset = 0;
        NotifySelectionChanged();
        return true;
    }

    /// <summary>The range of the selection in tree order, <c>getRangeAt(0)</c>.</summary>
    /// <param name="startNode">Receives the start node.</param>
    /// <param name="startOffset">Receives the start offset.</param>
    /// <param name="endNode">Receives the end node.</param>
    /// <param name="endOffset">Receives the end offset.</param>
    /// <returns>False when there is no selection.</returns>
    public bool TryGetSelectionRange(out Node startNode, out int startOffset, out Node endNode, out int endOffset)
    {
        PageSelection s = DocumentSelection;
        startNode = endNode = default;
        startOffset = endOffset = 0;
        if (s.RangeCount == 0)
        {
            return false;
        }

        if (s.IsBackward)
        {
            startNode = s.FocusNode;
            startOffset = s.FocusOffset;
            endNode = s.AnchorNode;
            endOffset = s.AnchorOffset;
        }
        else
        {
            startNode = s.AnchorNode;
            startOffset = s.AnchorOffset;
            endNode = s.FocusNode;
            endOffset = s.FocusOffset;
        }

        return true;
    }

    /// <summary>
    /// <c>selection.containsNode(node, allowPartialContainment)</c>: whether the node lies in the selection, entirely or, with
    /// <paramref name="allowPartial"/>, in part.
    /// </summary>
    /// <param name="node">The node.</param>
    /// <param name="allowPartial">True to count a node that only overlaps the range.</param>
    /// <returns>True when contained.</returns>
    public bool SelectionContainsNode(Node node, bool allowPartial)
    {
        if (node.IsNull || !TryGetSelectionRange(out Node sn, out int so, out Node en, out int eo) || !IsInDocument(node) || !SameTree(node, sn))
        {
            return false;
        }

        int len = PointLength(node);
        bool startsBeforeEnd = ComparePoints(node, 0, en, eo) <= 0;
        bool endsAfterStart = ComparePoints(node, len, sn, so) >= 0;
        if (allowPartial)
        {
            return startsBeforeEnd && endsAfterStart;
        }

        return ComparePoints(node, 0, sn, so) >= 0 && ComparePoints(node, len, en, eo) <= 0;
    }

    private static bool InSelect(Node n)
    {
        for (Node a = n.Parent; !a.IsNull; a = a.Parent)
        {
            if (a.IsElement && FocusRules.IsHtml(a, "select"))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// The text of the selection (<c>selection.toString()</c>): the data of the selected text nodes, cut at the range's ends, in tree order, with a
    /// line feed where a <c>br</c> or the end of a block lies between two pieces and two where the block is a paragraph (<c>p</c>), as browsers
    /// copy it. A <c>select</c>'s options are left out. It does not apply CSS white-space collapsing.
    /// </summary>
    /// <returns>The text; empty for no selection or a collapsed one.</returns>
    public string GetDocumentSelectionText()
    {
        if (Active() is not null)
        {
            return GetSelectedText();
        }

        if (!TryGetSelectionRange(out Node sn, out int so, out Node en, out int eo) || (sn.Equals(en) && so == eo))
        {
            return string.Empty;
        }

        var sb = new StringBuilder();
        Node prev = default;
        // Walk the range's tree (the document's or a shadow tree) in order from its start; a text node contributes the part of its data inside the range.
        for (Node n = sn; !n.IsNull; n = NextInTree(n))
        {
            if (n.IsElement && n.LocalName == "br" && sb.Length > 0 && ComparePoints(n, 0, sn, so) >= 0 && ComparePoints(n, 0, en, eo) < 0)
            {
                sb.Append('\n');
                continue;
            }

            // The options of a select are shown by the control, not as text of the page: a selection across it leaves them out, as
            // browsers' selection.toString() does.
            if (n.Kind != NodeKind.Text || InSelect(n))
            {
                continue;
            }

            int from = 0, to = n.Data.Length;
            if (ComparePoints(n, to, sn, so) <= 0)
            {
                continue;
            }

            if (ComparePoints(n, 0, en, eo) >= 0)
            {
                break;
            }

            if (n.Equals(sn))
            {
                from = so;
            }

            if (n.Equals(en))
            {
                to = eo;
            }

            if (to > from)
            {
                if (!prev.IsNull)
                {
                    int want = BlockBreaks(prev, n), have = 0;
                    while (have < sb.Length && sb[sb.Length - 1 - have] == '\n')
                    {
                        have++;
                    }

                    sb.Append('\n', Math.Max(0, want - have));
                }

                sb.Append(n.Data.Slice(from, to - from));
                prev = n;
            }
        }

        return sb.ToString();
    }

    // The line feeds between two pieces of text in different blocks: one for the end of a block, two when a paragraph (p) ends or starts.
    private int BlockBreaks(Node a, Node b)
    {
        int need = 0;
        var chain = new HashSet<int>();
        for (Node e = a.Parent; !e.IsNull; e = e.Parent)
        {
            chain.Add(e.Index);
        }

        for (Node e = b.Parent; !e.IsNull && !chain.Contains(e.Index); e = e.Parent)
        {
            need = Math.Max(need, BreakOf(e));
        }

        for (Node e = a.Parent; !e.IsNull; e = e.Parent)
        {
            bool shared = false;
            for (Node f = b.Parent; !f.IsNull; f = f.Parent)
            {
                if (f.Equals(e))
                {
                    shared = true;
                    break;
                }
            }

            if (shared)
            {
                break;
            }

            need = Math.Max(need, BreakOf(e));
        }

        return need;
    }

    private int BreakOf(Node e)
    {
        if (!e.IsElement)
        {
            return 0;
        }

        StyledNode s = _page.Styled.FindBySource(e.Index);
        bool block = !s.IsNull ? !s.Values.Display.IsInlineLevel && !s.Values.Display.IsNone && !s.Values.Display.IsContents : IsBlockTag(e.LocalName);
        return !block ? 0 : e.LocalName == "p" ? 2 : 1;
    }

    /// <summary><see cref="DocumentSelection"/> as nodes of the mutable document; false when there is no selection or the page follows no mutable document.</summary>
    /// <param name="anchorNode">Receives the anchor node.</param>
    /// <param name="anchorOffset">Receives the anchor offset.</param>
    /// <param name="focusNode">Receives the focus node.</param>
    /// <param name="focusOffset">Receives the focus offset.</param>
    /// <returns>True when a selection exists.</returns>
    public bool TryGetMutableSelection(out MutableNode anchorNode, out int anchorOffset, out MutableNode focusNode, out int focusOffset)
    {
        PageSelection s = DocumentSelection;
        anchorNode = focusNode = default;
        anchorOffset = focusOffset = 0;
        if (s.RangeCount == 0 || _mutable is null)
        {
            return false;
        }

        anchorNode = _snap!.ToMutable(s.AnchorNode);
        anchorOffset = s.AnchorOffset;
        focusNode = _snap.ToMutable(s.FocusNode);
        focusOffset = s.FocusOffset;
        return true;
    }

    /// <summary><see cref="SetBaseAndExtent(Node, int, Node, int)"/> for nodes of the mutable document; pending edits are shown first.</summary>
    /// <param name="anchorNode">The node the selection starts in.</param>
    /// <param name="anchorOffset">The offset in it.</param>
    /// <param name="focusNode">The node it ends in.</param>
    /// <param name="focusOffset">The offset in it.</param>
    /// <returns>False, changing nothing, for an invalid or detached point.</returns>
    /// <exception cref="InvalidOperationException">The page follows no mutable document.</exception>
    public bool SetBaseAndExtent(MutableNode anchorNode, int anchorOffset, MutableNode focusNode, int focusOffset) =>
        SetBaseAndExtent(NodeOf(anchorNode), anchorOffset, NodeOf(focusNode), focusOffset);

    /// <summary><see cref="CollapseSelection(Node, int)"/> for a node of the mutable document.</summary>
    /// <param name="node">The node, or the null node to remove the selection.</param>
    /// <param name="offset">The offset in it.</param>
    /// <returns>False, changing nothing, for an invalid or detached point.</returns>
    /// <exception cref="InvalidOperationException">The page follows no mutable document.</exception>
    public bool CollapseSelection(MutableNode node, int offset) => CollapseSelection(NodeOf(node), offset);

    /// <summary><see cref="ExtendSelection(Node, int)"/> for a node of the mutable document.</summary>
    /// <param name="node">The new focus node.</param>
    /// <param name="offset">The offset in it.</param>
    /// <returns>False when there is no selection or the point is invalid.</returns>
    /// <exception cref="InvalidOperationException">The page follows no mutable document.</exception>
    public bool ExtendSelection(MutableNode node, int offset) => ExtendSelection(NodeOf(node), offset);

    /// <summary><see cref="SelectAllChildren(Node)"/> for a node of the mutable document.</summary>
    /// <param name="node">The node.</param>
    /// <returns>False for an invalid node.</returns>
    /// <exception cref="InvalidOperationException">The page follows no mutable document.</exception>
    public bool SelectAllChildren(MutableNode node) => SelectAllChildren(NodeOf(node));

    // ------------------------------------------------------------------ internals

    private bool SetSelectionPoints(Node anchor, int anchorOffset, Node focus, int focusOffset)
    {
        // Selection API: both ends belong to one tree.
        if (!SameTree(anchor, focus))
        {
            return false;
        }

        if (_selAnchor.Equals(anchor) && _selFocus.Equals(focus) && _selAnchorOffset == anchorOffset && _selFocusOffset == focusOffset)
        {
            return true;
        }

        _selAnchor = anchor;
        _selFocus = focus;
        _selAnchorOffset = anchorOffset;
        _selFocusOffset = focusOffset;
        _selectionSinceFocus = true;
        NotifySelectionChanged();
        return true;
    }

    // Selection API: the event is a task queued on the user interaction source, and changes made before it runs share one event. It runs with
    // the other queued events (DispatchQueuedEvents, which Advance calls).
    private bool _selectionEventQueued;

    private void NotifySelectionChanged()
    {
        _selectionEventQueued = true;
        SelectionChanged?.Invoke(this);
        RefreshHostView(_lastTime, restart: true);
    }

    private bool IsInDocument(Node node)
    {
        if (node.IsNull || !ReferenceEquals(node.Document, _page.Document))
        {
            return false;
        }

        // DOM "connected": the shadow-including root is the document, so a shadow tree counts through its host.
        Node top = node;
        while (true)
        {
            while (!top.Parent.IsNull)
            {
                top = top.Parent;
            }

            if (!top.IsShadowRoot)
            {
                return top.Kind == NodeKind.Document;
            }

            top = top.Host;
        }
    }

    // A tree of the document: the document itself, or the one both nodes share (a shadow tree is its own).
    private static bool SameTree(Node a, Node b)
    {
        Node ra = a, rb = b;
        while (!ra.Parent.IsNull)
        {
            ra = ra.Parent;
        }

        while (!rb.Parent.IsNull)
        {
            rb = rb.Parent;
        }

        return ra.Equals(rb);
    }

    private bool IsValidPoint(Node node, int offset) =>
        IsInDocument(node) && node.Kind != NodeKind.DocumentType && offset >= 0 && offset <= PointLength(node);

    // DOM "length" of a node: the data length of character data, the child count of the rest.
    private static int PointLength(Node node)
    {
        if (node.Kind is NodeKind.Text or NodeKind.Comment or NodeKind.ProcessingInstruction)
        {
            return node.Data.Length;
        }

        int n = 0;
        for (Node c = node.FirstChild; !c.IsNull; c = c.NextSibling)
        {
            n++;
        }

        return n;
    }

    private static Node NextInTree(Node n)
    {
        if (!n.FirstChild.IsNull)
        {
            return n.FirstChild;
        }

        for (Node c = n; !c.IsNull; c = c.Parent)
        {
            if (!c.NextSibling.IsNull)
            {
                return c.NextSibling;
            }
        }

        return default;
    }

    private static int IndexOf(Node child)
    {
        int i = 0;
        for (Node s = child.PreviousSibling; !s.IsNull; s = s.PreviousSibling)
        {
            i++;
        }

        return i;
    }

    // DOM §5.5 "position of a boundary point relative to another": negative when (a, ao) is before (b, bo), 0 when equal, positive when after.
    private static int ComparePoints(Node a, int ao, Node b, int bo)
    {
        if (a.Equals(b))
        {
            return ao.CompareTo(bo);
        }

        // b inside a: compare the child of a that holds b with a's offset.
        for (Node c = b; !c.Parent.IsNull; c = c.Parent)
        {
            if (c.Parent.Equals(a))
            {
                return IndexOf(c) < ao ? 1 : -1;
            }
        }

        // a inside b.
        for (Node c = a; !c.Parent.IsNull; c = c.Parent)
        {
            if (c.Parent.Equals(b))
            {
                return IndexOf(c) < bo ? -1 : 1;
            }
        }

        // Unrelated: the order of the ancestors that are siblings under the nearest common ancestor.
        int da = TreeDepth(a), db = TreeDepth(b);
        Node x = a, y = b;
        while (da > db)
        {
            x = x.Parent;
            da--;
        }

        while (db > da)
        {
            y = y.Parent;
            db--;
        }

        while (!x.Parent.Equals(y.Parent))
        {
            x = x.Parent;
            y = y.Parent;
        }

        if (x.Equals(y))
        {
            return 0;
        }

        return IndexOf(x) < IndexOf(y) ? -1 : 1;
    }

    private static int TreeDepth(Node n)
    {
        int d = 0;
        for (Node c = n.Parent; !c.IsNull; c = c.Parent)
        {
            d++;
        }

        return d;
    }

    // After a flush renumbered the page's nodes (or removed some): follow the boundary points, drop a selection whose node is gone, and keep offsets
    // inside the node's length. DOM would also move offsets for child-list edits; that needs OneHtml's live ranges, which a later release has.
    private void RemapSelection(Func<Node, Node> remap)
    {
        if (_selAnchor.IsNull)
        {
            return;
        }

        Node a = remap(_selAnchor), f = remap(_selFocus);
        if (a.IsNull || f.IsNull)
        {
            _selAnchor = _selFocus = default;
            _selAnchorOffset = _selFocusOffset = 0;
            _selectionChangePending = true;
            return;
        }

        int ao = Math.Min(_selAnchorOffset, PointLength(a)), fo = Math.Min(_selFocusOffset, PointLength(f));
        if (ao != _selAnchorOffset || fo != _selFocusOffset)
        {
            _selectionChangePending = true;
        }

        _selAnchor = a;
        _selFocus = f;
        _selAnchorOffset = ao;
        _selFocusOffset = fo;
    }

    private void FlushSelectionSignal()
    {
        if (_selectionChangePending)
        {
            _selectionChangePending = false;
            NotifySelectionChanged();
        }
    }
}
