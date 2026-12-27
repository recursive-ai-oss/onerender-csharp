using System.Globalization;
using System.Text;
using OneRender.Layout;
using OneRender.Style;
using OneRender.Tree;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;

namespace OneRender.Interaction;

/// <summary>Whether <see cref="InteractivePage.ModifySelection"/> moves the caret or extends the selection.</summary>
public enum SelectionAlteration : byte
{
    /// <summary>The selection collapses to the new position.</summary>
    Move,

    /// <summary>The anchor stays and the focus moves.</summary>
    Extend,
}

/// <summary>The way <see cref="InteractivePage.ModifySelection"/> goes.</summary>
public enum SelectionModifyDirection : byte
{
    /// <summary>Towards the end of the content.</summary>
    Forward,

    /// <summary>Towards the start of the content.</summary>
    Backward,

    /// <summary>Visually left: backward in left-to-right text, forward in right-to-left text.</summary>
    Left,

    /// <summary>Visually right.</summary>
    Right,
}

/// <summary>The unit <see cref="InteractivePage.ModifySelection"/> moves by.</summary>
public enum SelectionGranularity : byte
{
    /// <summary>One grapheme cluster, line break or atomic element.</summary>
    Character,

    /// <summary>To the end of the next word, or the start of the previous one.</summary>
    Word,

    /// <summary>The line below or above, keeping the column.</summary>
    Line,

    /// <summary>The end or start of the line.</summary>
    LineBoundary,

    /// <summary>The next or previous paragraph, keeping the offset into it.</summary>
    Paragraph,

    /// <summary>The end or start of the paragraph.</summary>
    ParagraphBoundary,

    /// <summary>The end or start of the content.</summary>
    DocumentBoundary,
}

// selection.modify(): caret movement over the content as it reads. The scope (the editing host holding the focus, else the document) is
// flattened to the characters a caret can stand between, each with its DOM position, and the movement is a step in that text. Lines are
// told apart by where the caret would be drawn.
public sealed partial class InteractivePage
{
    private const int MaxLineSearch = 4096;

    // One caret unit: a character of a text node, an atomic element (positions in its parent), or a line or block break (no node of its own).
    private readonly record struct CaretUnit(MutableNode Node, int Start, int End, bool Break);

    private sealed class CaretText
    {
        public StringBuilder Text { get; } = new();

        public List<CaretUnit> Units { get; } = [];

        public void Add(char c, MutableNode node, int start, int end, bool isBreak = false)
        {
            Text.Append(c);
            Units.Add(new CaretUnit(node, start, end, isBreak));
        }

        // The DOM position of the boundary before unit i: the end of the character before it where there is one.
        public DomPoint PointAt(int i)
        {
            if (i > 0 && !Units[i - 1].Break)
            {
                return new DomPoint(Units[i - 1].Node, Units[i - 1].End);
            }

            while (i < Units.Count && Units[i].Break && Units[i].Node.IsNull)
            {
                i++;
            }

            return i < Units.Count ? new DomPoint(Units[i].Node, Units[i].Start)
                : Units.Count > 0 ? new DomPoint(Units[^1].Node, Units[^1].End) : default;
        }
    }

    /// <summary>
    /// <c>selection.modify(alter, direction, granularity)</c>: moves or extends the document selection from its focus by the unit given, over
    /// the content as it reads (collapsed white space and undisplayed content are passed over). The movement stays inside the editing host
    /// that holds the focus. Visual directions follow the direction of the focus element; bidirectional runs are not reordered.
    /// </summary>
    /// <param name="alter">Move the caret, or extend the selection.</param>
    /// <param name="direction">The way to go.</param>
    /// <param name="granularity">The unit.</param>
    /// <param name="cancellationToken">Cancels the walk and the relayout.</param>
    /// <returns>False without a selection, or when the selection cannot move.</returns>
    /// <exception cref="ArgumentOutOfRangeException">An argument is not a value of its enumeration.</exception>
    public bool ModifySelection(SelectionAlteration alter, SelectionModifyDirection direction, SelectionGranularity granularity,
        CancellationToken cancellationToken = default)
    {
        if (!Enum.IsDefined(alter))
        {
            throw new ArgumentOutOfRangeException(nameof(alter));
        }

        if (!Enum.IsDefined(direction))
        {
            throw new ArgumentOutOfRangeException(nameof(direction));
        }

        if (!Enum.IsDefined(granularity))
        {
            throw new ArgumentOutOfRangeException(nameof(granularity));
        }

        FlushPending();
        if (_selAnchor.IsNull)
        {
            return false;
        }

        EnsureMutableLayer();
        FlushPending();
        if (_snap is null || !_snap.Contains(_snap.ToMutable(_selFocus)))
        {
            return false;
        }

        Node element = _selFocus;
        while (!element.IsNull && !element.IsElement)
        {
            element = element.Parent;
        }

        bool forward = direction is SelectionModifyDirection.Forward or SelectionModifyDirection.Right;
        if (direction is SelectionModifyDirection.Left or SelectionModifyDirection.Right && !element.IsNull
            && _page.Styled.FindBySource(element.Index) is { IsNull: false } style && style.Values.Direction == DirectionKind.Rtl)
        {
            forward = !forward;
        }

        Node host = HostOf(_selFocus);
        // With the keyboard in an editing host, a selection that is elsewhere stays where it is, as browsers leave it.
        if (host.IsNull && !_focused.IsNull && !HostOf(_focused).IsNull)
        {
            return false;
        }

        Node scope = host.IsNull ? _page.Document.DocumentElement : host;

        var focus = new DomPoint(_snap.ToMutable(_selFocus), _selFocusOffset);
        CaretText text = ReadCaretText(_snap.ToMutable(scope), focus, out int at, cancellationToken);
        if (at < 0 || text.Units.Count == 0)
        {
            return false;
        }

        bool collapsed = _selAnchor.Equals(_selFocus) && _selAnchorOffset == _selFocusOffset;
        DomPoint target;
        if (alter == SelectionAlteration.Move && !collapsed && granularity == SelectionGranularity.Character)
        {
            // Moving by a character from a range goes to its edge.
            var anchor = new DomPoint(_snap.ToMutable(_selAnchor), _selAnchorOffset);
            bool backwards = ComparePoints(_selFocus, _selFocusOffset, _selAnchor, _selAnchorOffset) < 0;
            target = forward != backwards ? focus : anchor;
        }
        else
        {
            int to = Destination(text, at, forward, granularity, focus, cancellationToken);
            if (to == at)
            {
                return false;
            }

            target = text.PointAt(to);
        }

        if (target.Node.IsNull)
        {
            return false;
        }

        Node node = NodeOf(target.Node);
        return alter == SelectionAlteration.Move ? CollapseSelection(node, target.Offset) : ExtendSelection(node, target.Offset);
    }

    private int Destination(CaretText text, int at, bool forward, SelectionGranularity granularity, DomPoint focus, CancellationToken ct)
    {
        string s = text.Text.ToString();
        int n = s.Length;
        switch (granularity)
        {
            case SelectionGranularity.Character:
                if (forward)
                {
                    return at >= n ? at : at + StringInfo.GetNextTextElementLength(s, at);
                }

                if (at <= 0)
                {
                    return at;
                }

                int previous = 0;
                for (int i = 0; i < at; i += StringInfo.GetNextTextElementLength(s, i))
                {
                    previous = i;
                }

                return previous;
            case SelectionGranularity.Word:
                return forward ? (at >= n ? at : Forms.WordStops.Next(s, at)) : (at <= 0 ? at : Forms.WordStops.Previous(s, at));
            case SelectionGranularity.ParagraphBoundary:
                return ParagraphEdge(s, at, forward);
            case SelectionGranularity.Paragraph:
            {
                int start = ParagraphEdge(s, at, false), end = ParagraphEdge(s, at, true);
                if (forward ? end >= n : start <= 0)
                {
                    return forward ? end : start;
                }

                int other = forward ? end + 1 : ParagraphEdge(s, start - 1, false);
                return Math.Min(other + (at - start), ParagraphEdge(s, other, true));
            }

            case SelectionGranularity.DocumentBoundary:
                return forward ? n : 0;
            default:
                return LineDestination(text, at, forward, granularity == SelectionGranularity.Line, focus, ct);
        }
    }

    private static int ParagraphEdge(string s, int at, bool forward)
    {
        if (forward)
        {
            int next = s.IndexOf('\n', at);
            return next < 0 ? s.Length : next;
        }

        return at <= 0 ? 0 : s.LastIndexOf('\n', at - 1) + 1;
    }

    // The end of the line the caret is on, or the position of the next line nearest to its column.
    private int LineDestination(CaretText text, int at, bool forward, bool nextLine, DomPoint focus, CancellationToken ct)
    {
        if (!TryCaretViewportRect(HostDom.Canonical(focus), out Rect caret) && !TryCaretViewportRect(text.PointAt(at), out caret))
        {
            return forward ? text.Units.Count : 0;
        }

        int step = forward ? 1 : -1, edge = at, best = -1;
        Rect line = default;
        double distance = double.MaxValue;
        for (int i = at + step, seen = 0; i >= 0 && i <= text.Units.Count && seen < MaxLineSearch; i += step, seen++)
        {
            ct.ThrowIfCancellationRequested();
            if (!TryCaretViewportRect(text.PointAt(i), out Rect r))
            {
                continue;
            }

            double middle = r.Y + (r.Height / 2);
            bool sameLine = best < 0 && middle > caret.Y && middle < caret.Bottom;
            if (sameLine)
            {
                edge = i;
                continue;
            }

            if (!nextLine)
            {
                return edge;
            }

            if (best >= 0 && !(middle > line.Y && middle < line.Bottom))
            {
                break;
            }

            double d = Math.Abs(r.X - caret.X);
            if (best < 0)
            {
                line = r;
            }

            if (best < 0 || d < distance)
            {
                (best, distance) = (i, d);
            }
        }

        return !nextLine ? edge : best >= 0 ? best : forward ? text.Units.Count : 0;
    }

    // The text of a subtree as a caret sees it, and where the point falls in it.
    private CaretText ReadCaretText(MutableNode root, DomPoint point, out int at, CancellationToken ct)
    {
        var text = new CaretText();
        at = -1;
        bool space = false;
        CaretUnit pendingSpace = default;
        var stack = new Stack<(MutableNode Node, bool Leave)>();
        for (MutableNode c = root.LastChild; !c.IsNull; c = c.PreviousSibling)
        {
            stack.Push((c, false));
        }

        void EndLine()
        {
            space = false;
            if (text.Units.Count > 0 && text.Text[^1] != '\n')
            {
                text.Add('\n', default, 0, 0, isBreak: true);
            }
        }

        void Flush()
        {
            if (space)
            {
                text.Add(' ', pendingSpace.Node, pendingSpace.Start, pendingSpace.End);
                space = false;
            }
        }

        while (stack.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            (MutableNode node, bool leave) = stack.Pop();
            bool element = node.Kind == NodeKind.Element;
            if (leave)
            {
                if (at < 0 && point.Node.Equals(node))
                {
                    at = text.Units.Count;
                }

                if (element && IsBlockMutable(node))
                {
                    EndLine();
                }

                continue;
            }

            // A point between children is where the child after it begins.
            if (at < 0 && point.Node.Equals(node.Parent) && HostDom.IndexOf(node) == point.Offset)
            {
                at = text.Units.Count;
            }

            if (node.Kind == NodeKind.Text)
            {
                StyledNode style = StyledOfMutable(node.Parent);
                WhiteSpaceCollapseKind collapse = style.IsNull ? WhiteSpaceCollapseKind.Collapse : style.Values.WhiteSpaceCollapse;
                string data = node.Data;
                for (int i = 0; i < data.Length; i++)
                {
                    if (at < 0 && point.Node.Equals(node) && point.Offset == i)
                    {
                        at = text.Units.Count + (space ? 1 : 0);
                    }

                    char c = data[i];
                    bool feed = c == '\n' && collapse != WhiteSpaceCollapseKind.Collapse;
                    if (!feed && c is ' ' or '\t' or '\n' or '\r' or '\f' && collapse is WhiteSpaceCollapseKind.Collapse or WhiteSpaceCollapseKind.PreserveBreaks)
                    {
                        // A run of collapsible white space is one space, and none at the start of a line.
                        if (!space && text.Units.Count > 0 && text.Text[^1] is not (' ' or '\n'))
                        {
                            space = true;
                            pendingSpace = new CaretUnit(node, i, i + 1, false);
                        }

                        continue;
                    }

                    if (feed)
                    {
                        space = false;
                        text.Add('\n', node, i, i + 1);
                        continue;
                    }

                    Flush();
                    text.Add(c, node, i, i + 1);
                }

                if (at < 0 && point.Node.Equals(node))
                {
                    at = text.Units.Count + (space ? 1 : 0);
                }

                continue;
            }

            if (!element || node.LocalName is "script" or "style" or "template")
            {
                continue;
            }

            Node snap = SnapNode(node);
            if (!snap.IsNull && _page.Styled.FindBySource(snap.Index) is { IsNull: false } s && s.Values.Display.IsNone)
            {
                continue;
            }

            if (node.LocalName == "br")
            {
                space = false;
                text.Add('\n', node.Parent, HostDom.IndexOf(node), HostDom.IndexOf(node) + 1, isBreak: true);
                continue;
            }

            if (node.LocalName is "img" or "input" or "textarea" or "select" or "video" or "canvas" or "svg" or "iframe" or "object" or "embed"
                || string.Equals(node.GetAttribute("contenteditable"), "false", StringComparison.OrdinalIgnoreCase))
            {
                Flush();
                int index = HostDom.IndexOf(node);
                text.Add('\uFFFC', node.Parent, index, index + 1);
                continue;
            }

            if (IsBlockMutable(node))
            {
                EndLine();
            }

            stack.Push((node, true));
            for (MutableNode c = node.LastChild; !c.IsNull; c = c.PreviousSibling)
            {
                stack.Push((c, false));
            }
        }

        // A break at the very end stands for no further line.
        while (text.Units.Count > 0 && text.Text[^1] == '\n' && text.Units[^1].Break)
        {
            text.Units.RemoveAt(text.Units.Count - 1);
            text.Text.Length--;
        }

        if (at < 0 && point.Node.Equals(root))
        {
            at = point.Offset == 0 ? 0 : text.Units.Count;
        }

        at = Math.Min(at, text.Units.Count);
        return text;
    }
}
