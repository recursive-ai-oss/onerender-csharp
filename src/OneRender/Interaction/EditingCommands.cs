using System.Globalization;
using System.Text;
using RecursiveAI.OneHtml.Css;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;

namespace OneRender.Interaction;

/// <summary>The style a command asked for that the next typed text takes (execCommand draft, "state override" and "value override").</summary>
internal sealed class EditingOverrides
{
    public bool StyleWithCss { get; set; }

    public Dictionary<string, bool> States { get; } = new(StringComparer.Ordinal);

    public Dictionary<string, string> Values { get; } = new(StringComparer.Ordinal);

    /// <summary>The selection the overrides were made at; they lapse when it moves.</summary>
    public (MutableNode, int, MutableNode, int) At { get; set; }

    public bool Any => States.Count > 0 || Values.Count > 0;

    public void Clear()
    {
        States.Clear();
        Values.Clear();
    }
}

/// <summary>
/// The formatting and block commands of the execCommand draft (w3c.github.io/editing/docs/execCommand) over one editing host.
/// Method names follow the draft's algorithm names. The active range is a live range, so the DOM's own mutation rules keep it;
/// moves that must carry boundary points along use <see cref="MovePreserving"/>.
/// </summary>
internal sealed partial class EditingCommands
{
    // The algorithms below recurse on the tree and compare siblings, so a command does nothing in a host past these sizes.
    private const int MaxNodes = 10_000;
    private const int MaxDepth = 200;

    private readonly MutableDocument _doc;
    private readonly MutableNode _host;
    private readonly EditingOverrides _overrides;

    // The computed value of a node as the page last styled it, and the same for its parent then; null for a node made since.
    private readonly Func<MutableNode, string, (string? Own, string? Parent)?> _styled;
    private readonly CancellationToken _ct;
    private LiveRange _range = null!;

    public EditingCommands(MutableDocument doc, MutableNode host, EditingOverrides overrides, Func<MutableNode, string, (string? Own, string? Parent)?> styled, CancellationToken ct)
    {
        _doc = doc;
        _host = host;
        _overrides = overrides;
        _styled = styled;
        _ct = ct;
    }

    public string ParagraphTag { get; init; } = "div";

    /// <summary>Deletes a range as the delete command does and returns the caret.</summary>
    public Func<DomPoint, DomPoint, DomPoint>? DeleteSelection { get; init; }

    public DomPoint Start => new(_range.StartNode, _range.StartOffset);

    public DomPoint End => new(_range.EndNode, _range.EndOffset);

    private bool Collapsed => Same(Start, End);

    public bool WithinBounds()
    {
        int count = 0;
        var stack = new Stack<(MutableNode, int)>();
        stack.Push((_host, 0));
        while (stack.Count > 0)
        {
            (MutableNode n, int depth) = stack.Pop();
            for (MutableNode c = n.FirstChild; !c.IsNull; c = c.NextSibling)
            {
                if (++count > MaxNodes || depth >= MaxDepth)
                {
                    return false;
                }

                stack.Push((c, depth + 1));
            }
        }

        return true;
    }

    public void SetRange(DomPoint start, DomPoint end) =>
        _range = _doc.LiveRanges.Register(new BoundaryPoint(start.Node, start.Offset), new BoundaryPoint(end.Node, end.Offset));

    public void Release() => _range.Unregister();

    private void Select(DomPoint start, DomPoint end) =>
        _range.Set(new BoundaryPoint(start.Node, start.Offset), new BoundaryPoint(end.Node, end.Offset));

    private void Collapse(DomPoint p) => Select(p, p);

    // ------------------------------------------------------------------ the tree

    private static bool Same(DomPoint a, DomPoint b) => a.Node.Equals(b.Node) && a.Offset == b.Offset;

    private static bool IsElement(MutableNode n) => !n.IsNull && n.Kind == NodeKind.Element;

    private static bool IsText(MutableNode n) => !n.IsNull && n.Kind == NodeKind.Text;

    private static bool IsHtml(MutableNode n) => IsElement(n) && n.Namespace == ElementNamespace.Html;

    private static bool Is(MutableNode n, string name) => IsHtml(n) && n.LocalName == name;

    private static bool IsAny(MutableNode n, string names) => IsHtml(n) && In(n.LocalName, names);

    // Whether name is one of the space-separated names.
    private static bool In(string name, string names)
    {
        foreach (Range r in names.AsSpan().Split(' '))
        {
            if (names.AsSpan(r).SequenceEqual(name))
            {
                return true;
            }
        }

        return false;
    }

    private static int IndexOf(MutableNode n) => HostDom.IndexOf(n);

    private static int ChildCount(MutableNode n) => HostDom.ChildCount(n);

    private static int Length(MutableNode n) => n.Kind == NodeKind.Text ? n.Data.Length : ChildCount(n);

    private static MutableNode Child(MutableNode n, int index)
    {
        MutableNode c = n.Kind == NodeKind.Text ? default : n.FirstChild;
        while (index > 0 && !c.IsNull)
        {
            c = c.NextSibling;
            index--;
        }

        return index < 0 ? default : c;
    }

    private static List<MutableNode> Children(MutableNode n)
    {
        var list = new List<MutableNode>();
        for (MutableNode c = n.FirstChild; !c.IsNull; c = c.NextSibling)
        {
            list.Add(c);
        }

        return list;
    }

    private static bool IsInclusiveAncestor(MutableNode ancestor, MutableNode n) => HostDom.IsInclusiveAncestor(ancestor, n);

    private static bool IsDescendant(MutableNode n, MutableNode ancestor) => !n.Equals(ancestor) && IsInclusiveAncestor(ancestor, n);

    private static MutableNode NextAfter(MutableNode n)
    {
        for (; !n.IsNull; n = n.Parent)
        {
            if (!n.NextSibling.IsNull)
            {
                return n.NextSibling;
            }
        }

        return default;
    }

    private static MutableNode Next(MutableNode n) => !IsText(n) && !n.FirstChild.IsNull ? n.FirstChild : NextAfter(n);

    private static MutableNode Previous(MutableNode n)
    {
        MutableNode p = n.PreviousSibling;
        if (p.IsNull)
        {
            return n.Parent;
        }

        while (!IsText(p) && !p.LastChild.IsNull)
        {
            p = p.LastChild;
        }

        return p;
    }

    private static List<MutableNode> Path(MutableNode n)
    {
        var path = new List<MutableNode>();
        for (; !n.IsNull; n = n.Parent)
        {
            path.Add(n);
        }

        path.Reverse();
        return path;
    }

    // DOM §5.2: the position of one boundary point relative to another.
    private static int Compare(DomPoint a, DomPoint b)
    {
        if (a.Node.Equals(b.Node))
        {
            return a.Offset.CompareTo(b.Offset);
        }

        List<MutableNode> pa = Path(a.Node), pb = Path(b.Node);
        int i = 0;
        while (i < pa.Count && i < pb.Count && pa[i].Equals(pb[i]))
        {
            i++;
        }

        if (i == pa.Count)
        {
            return IndexOf(pb[i]) < a.Offset ? 1 : -1;
        }

        if (i == pb.Count)
        {
            return IndexOf(pa[i]) < b.Offset ? -1 : 1;
        }

        return IndexOf(pa[i]).CompareTo(IndexOf(pb[i]));
    }

    private bool Contained(MutableNode n) =>
        !n.Parent.IsNull && Compare(new DomPoint(n, 0), Start) > 0 && Compare(new DomPoint(n, Length(n)), End) < 0;

    private bool EffectivelyContained(MutableNode n)
    {
        if (Collapsed)
        {
            return false;
        }

        if (Contained(n))
        {
            return true;
        }

        if (IsText(n))
        {
            return (n.Equals(Start.Node) && n.Data.Length != Start.Offset) || (n.Equals(End.Node) && End.Offset != 0);
        }

        if (n.FirstChild.IsNull)
        {
            return false;
        }

        for (MutableNode c = n.FirstChild; !c.IsNull; c = c.NextSibling)
        {
            if (!EffectivelyContained(c))
            {
                return false;
            }
        }

        return (!IsDescendant(Start.Node, n) || !IsText(Start.Node) || Start.Offset == 0)
            && (!IsDescendant(End.Node, n) || !IsText(End.Node) || End.Offset == End.Node.Data.Length);
    }

    // The nodes of the host in tree order, taken before anything moves.
    private List<MutableNode> Nodes(Func<MutableNode, bool> where)
    {
        var list = new List<MutableNode>();
        for (MutableNode n = _host.FirstChild; !n.IsNull; n = Next(n))
        {
            _ct.ThrowIfCancellationRequested();
            if (where(n))
            {
                list.Add(n);
            }

            if (!IsInclusiveAncestor(_host, n))
            {
                break;
            }
        }

        return list;
    }

    private static bool SaysNotEditable(MutableNode n) =>
        IsElement(n) && string.Equals(n.GetAttribute("contenteditable"), "false", StringComparison.OrdinalIgnoreCase);

    private static bool SaysEditable(MutableNode n) =>
        IsElement(n) && n.GetAttribute("contenteditable") is { } v && !v.Equals("false", StringComparison.OrdinalIgnoreCase);

    private bool IsEditable(MutableNode n)
    {
        if (n.IsNull || n.Equals(_host) || SaysEditable(n))
        {
            return false;
        }

        for (MutableNode x = n; !x.IsNull; x = x.Parent)
        {
            if (x.Equals(_host))
            {
                return true;
            }

            if (SaysNotEditable(x))
            {
                return false;
            }
        }

        return false;
    }

    private bool IsEditableOrHost(MutableNode n) => n.Equals(_host) || IsEditable(n);

    private MutableNode Create(string name) => _doc.CreateElement(name);

    // Tidying a line can remove a break another step still holds, so these do nothing for a node already taken out.
    private static void Remove(MutableNode n)
    {
        if (!n.Parent.IsNull)
        {
            n.Parent.RemoveChild(n);
        }
    }

    private static void InsertBefore(MutableNode n, MutableNode reference)
    {
        if (!reference.Parent.IsNull)
        {
            reference.Parent.InsertBefore(n, reference);
        }
    }

    private static void InsertAfter(MutableNode n, MutableNode reference)
    {
        if (!reference.Parent.IsNull)
        {
            Insert(reference.Parent, n, reference.NextSibling);
        }
    }

    private static void Insert(MutableNode parent, MutableNode n, MutableNode before)
    {
        if (before.IsNull)
        {
            parent.AppendChild(n);
        }
        else
        {
            parent.InsertBefore(n, before);
        }
    }

    // Moves a node so that the boundary points in and beside it go along (draft, "move preserving ranges").
    private void MovePreserving(MutableNode node, MutableNode parent, MutableNode before)
    {
        DomPoint start = Start, end = End;
        MutableNode oldParent = node.Parent;
        int oldIndex = oldParent.IsNull ? -1 : IndexOf(node);
        if (before.Equals(node) || parent.IsNull || IsInclusiveAncestor(node, parent))
        {
            return;
        }

        if (!oldParent.IsNull)
        {
            Remove(node);
        }

        Insert(parent, node, before);
        int index = IndexOf(node);
        Select(Carry(start), Carry(end));

        DomPoint Carry(DomPoint p)
        {
            if (IsInclusiveAncestor(node, p.Node))
            {
                return p;
            }

            if (p.Node.Equals(parent) && p.Offset > index)
            {
                p = new DomPoint(parent, p.Offset + 1);
            }

            if (p.Node.Equals(oldParent) && (p.Offset == oldIndex || p.Offset == oldIndex + 1))
            {
                return new DomPoint(parent, p.Offset + index - oldIndex);
            }

            if (p.Node.Equals(oldParent) && p.Offset > oldIndex + 1)
            {
                return new DomPoint(oldParent, p.Offset - 1);
            }

            return p;
        }
    }

    private MutableNode SetTagName(MutableNode element, string name)
    {
        if (Is(element, name) || element.Parent.IsNull)
        {
            return element;
        }

        MutableNode replacement = Create(name);
        InsertBefore(replacement, element);
        CopyAttributes(element, replacement);
        while (!element.FirstChild.IsNull)
        {
            MovePreserving(element.FirstChild, replacement, default);
        }

        Remove(element);
        return replacement;
    }

    private static void CopyAttributes(MutableNode from, MutableNode to)
    {
        for (int i = 0; i < from.AttributeCount; i++)
        {
            MutableAttrNode a = from.AttributeNodeAt(i);
            to.SetAttribute(a.Name, a.Value);
        }
    }

    // ------------------------------------------------------------------ what is seen

    private const string BlockTags = "address article aside blockquote body caption center dd details dialog dir div dl dt fieldset figcaption figure footer form h1 h2 h3 h4 h5 h6 header hgroup hr html li listing main menu nav ol p plaintext pre section summary table tbody td tfoot th thead tr ul xmp";

    private string Display(MutableNode element)
    {
        if (_styled(element, "display") is { Own: { } display })
        {
            return display;
        }

        return IsAny(element, BlockTags) ? "block" : "inline";
    }

    private bool IsBlock(MutableNode n) =>
        IsElement(n) && (n.Equals(_host) || Display(n) is not ("inline" or "inline-block" or "inline-table" or "none"));

    private bool IsInline(MutableNode n) => !n.IsNull && !IsBlock(n);

    private bool Undisplayed(MutableNode n)
    {
        for (; !n.IsNull && !n.Equals(_host); n = n.Parent)
        {
            if (IsElement(n) && Display(n) == "none")
            {
                return true;
            }
        }

        return false;
    }

    private bool KeepsSpaces(MutableNode element, bool breaksToo)
    {
        string value = Effective("white-space", element) ?? "normal";
        return value is "pre" or "pre-wrap" or "break-spaces" || (breaksToo && value == "pre-line") || value.Contains("preserve", StringComparison.Ordinal);
    }

    private bool IsWhitespaceNode(MutableNode n) =>
        IsText(n) && (n.Data.Length == 0 || (!n.Data.AsSpan().ContainsAnyExcept(" \t\r\n") && IsElement(n.Parent) && !KeepsSpaces(n.Parent, n.Data.Contains('\n', StringComparison.Ordinal))));

    private bool IsCollapsedWhitespace(MutableNode node)
    {
        if (!IsWhitespaceNode(node))
        {
            return false;
        }

        if (node.Data.Length == 0 || node.Parent.IsNull || Undisplayed(node.Parent))
        {
            return true;
        }

        MutableNode ancestor = node.Parent;
        while (!IsBlock(ancestor) && !ancestor.Parent.IsNull)
        {
            ancestor = ancestor.Parent;
        }

        foreach (bool forward in (ReadOnlySpan<bool>)[false, true])
        {
            MutableNode r = node;
            while (IsDescendant(r, ancestor))
            {
                _ct.ThrowIfCancellationRequested();
                r = forward ? Next(r) : Previous(r);
                if (r.IsNull || IsBlock(r) || Is(r, "br"))
                {
                    return true;
                }

                if ((IsText(r) && !IsWhitespaceNode(r)) || Is(r, "img"))
                {
                    break;
                }
            }
        }

        return false;
    }

    private static bool IsReplaced(MutableNode n) => IsAny(n, "img input video audio canvas iframe textarea select button object embed svg");

    private bool IsContent(MutableNode n) => (IsText(n) && !IsCollapsedWhitespace(n) && !Undisplayed(n.Parent)) || IsReplaced(n);

    // A break that could be removed without the layout changing: nothing follows it on its line, and it is not what gives the line height.
    private bool IsExtraneousBreak(MutableNode br)
    {
        if (!Is(br, "br") || br.Parent.IsNull || (Is(br.Parent, "li") && br.Parent.FirstChild.Equals(br) && br.NextSibling.IsNull))
        {
            return false;
        }

        MutableNode block = br.Parent;
        while (!IsBlock(block) && !block.Parent.IsNull)
        {
            block = block.Parent;
        }

        for (MutableNode r = NextAfter(br); !r.IsNull && IsDescendant(r, block) && !IsBlock(r); r = Next(r))
        {
            if (IsContent(r) || Is(r, "br"))
            {
                return false;
            }
        }

        for (MutableNode r = Previous(br); !r.IsNull && !r.Equals(block) && !IsBlock(r) && !Is(r, "br"); r = Previous(r))
        {
            if (IsContent(r))
            {
                return true;
            }
        }

        return false;
    }

    private bool IsVisible(MutableNode n)
    {
        if (n.IsNull || n.Kind == NodeKind.Comment || Undisplayed(n))
        {
            return false;
        }

        if (IsBlock(n) || IsReplaced(n) || (IsText(n) && !IsCollapsedWhitespace(n)) || (Is(n, "br") && !IsExtraneousBreak(n)))
        {
            return true;
        }

        for (MutableNode c = IsText(n) ? default : n.FirstChild; !c.IsNull; c = c.NextSibling)
        {
            if (IsVisible(c))
            {
                return true;
            }
        }

        return false;
    }

    private bool IsInvisible(MutableNode n) => !IsVisible(n);

    private bool IsFormattable(MutableNode n) => (IsText(n) || Is(n, "img") || Is(n, "br")) && IsEditable(n) && IsVisible(n);

    private List<MutableNode> Formattable() => Nodes(n => EffectivelyContained(n) && IsFormattable(n));

    private void RemoveExtraneousBreakBefore(MutableNode node)
    {
        MutableNode r = node.PreviousSibling;
        if (r.IsNull)
        {
            return;
        }

        while (!IsText(r) && !r.LastChild.IsNull)
        {
            r = r.LastChild;
        }

        while (!r.IsNull && !r.Equals(node.Parent) && !IsExtraneousBreak(r) && IsInvisible(r))
        {
            r = Previous(r);
        }

        if (!r.IsNull && IsEditable(r) && IsExtraneousBreak(r))
        {
            Remove(r);
        }
    }

    private void RemoveExtraneousBreakAtEnd(MutableNode node)
    {
        MutableNode r = node;
        while (!IsText(r) && !r.LastChild.IsNull)
        {
            r = r.LastChild;
        }

        while (!r.IsNull && !r.Equals(node) && !IsExtraneousBreak(r) && IsInvisible(r))
        {
            r = Previous(r);
        }

        if (!r.IsNull && IsEditable(r) && IsExtraneousBreak(r))
        {
            while (IsEditable(r.Parent) && IsInvisible(r.Parent))
            {
                r = r.Parent;
            }

            Remove(r);
        }
    }

    private void RemoveExtraneousBreaks(MutableNode node)
    {
        RemoveExtraneousBreakBefore(node);
        RemoveExtraneousBreakAtEnd(node);
    }

    // ------------------------------------------------------------------ wrapping

    private MutableNode? Wrap(List<MutableNode> list, Func<MutableNode, bool>? sibling = null, Func<MutableNode>? create = null)
    {
        if (list.Count == 0 || list.TrueForAll(n => IsInvisible(n) && !Is(n, "br")) || list[0].Parent.IsNull)
        {
            return null;
        }

        if (IsInline(list[^1]) && !Is(list[^1], "br") && Is(list[^1].NextSibling, "br"))
        {
            list.Add(list[^1].NextSibling);
        }

        while (!list[0].PreviousSibling.IsNull && IsInvisible(list[0].PreviousSibling))
        {
            list.Insert(0, list[0].PreviousSibling);
        }

        while (!list[^1].NextSibling.IsNull && IsInvisible(list[^1].NextSibling))
        {
            list.Add(list[^1].NextSibling);
        }

        MutableNode before = list[0].PreviousSibling, after = list[^1].NextSibling;
        MutableNode parent = !before.IsNull && IsEditable(before) && sibling is not null && sibling(before) ? before
            : !after.IsNull && IsEditable(after) && sibling is not null && sibling(after) ? after
            : create?.Invoke() ?? default;
        if (parent.IsNull)
        {
            return null;
        }

        if (parent.Parent.IsNull)
        {
            InsertBefore(parent, list[0]);
            // A boundary point just before the wrapped nodes goes inside the wrapper with them.
            DomPoint start = Start, end = End;
            MutableNode container = parent.Parent;
            int index = IndexOf(parent);
            Select(Past(start), Past(end));

            DomPoint Past(DomPoint p) => p.Node.Equals(container) && p.Offset == index ? new DomPoint(container, index + 1) : p;
        }

        MutableNode original = list[0].Parent;
        if (Compare(new DomPoint(parent, 0), new DomPoint(list[0], 0)) < 0 && !IsDescendant(parent, list[0]))
        {
            MutableNode last = LastVisibleChild(parent);
            if (IsBlock(parent) && IsInline(last) && IsInline(list.Find(IsVisible)) && !Is(parent.LastChild, "br"))
            {
                parent.AppendChild(Create("br"));
            }

            foreach (MutableNode n in list)
            {
                MovePreserving(n, parent, default);
            }
        }
        else
        {
            MutableNode first = FirstVisibleChild(parent);
            if (IsBlock(parent) && IsInline(first) && IsInline(list.FindLast(IsVisible)) && !Is(list[^1], "br"))
            {
                Insert(parent, Create("br"), parent.FirstChild);
            }

            for (int i = list.Count - 1; i >= 0; i--)
            {
                MovePreserving(list[i], parent, parent.FirstChild);
            }
        }

        if (IsEditable(original) && original.FirstChild.IsNull)
        {
            Remove(original);
        }

        MutableNode next = parent.NextSibling;
        if (!next.IsNull && IsEditable(next) && sibling is not null && sibling(next))
        {
            if (IsBlock(parent) && IsInline(parent.LastChild) && IsInline(next.FirstChild) && !Is(parent.LastChild, "br"))
            {
                parent.AppendChild(Create("br"));
            }

            while (!next.FirstChild.IsNull)
            {
                MovePreserving(next.FirstChild, parent, default);
            }

            Remove(next);
        }

        RemoveExtraneousBreaks(parent);
        return parent;
    }

    private MutableNode FirstVisibleChild(MutableNode n)
    {
        for (MutableNode c = n.FirstChild; !c.IsNull; c = c.NextSibling)
        {
            if (IsVisible(c))
            {
                return c;
            }
        }

        return default;
    }

    private MutableNode LastVisibleChild(MutableNode n)
    {
        for (MutableNode c = n.LastChild; !c.IsNull; c = c.PreviousSibling)
        {
            if (IsVisible(c))
            {
                return c;
            }
        }

        return default;
    }

    private const string InlineContents = "a abbr b bdi bdo cite code dfn em h1 h2 h3 h4 h5 h6 i kbd mark p pre q rp rt ruby s samp small span strong sub sup u var acronym listing strike xmp big blink font marquee nobr tt";
    private const string ProhibitedInParagraph = "address article aside blockquote caption center col colgroup dd details dir div dl dt fieldset figcaption figure footer form h1 h2 h3 h4 h5 h6 header hgroup hr li listing menu nav ol p plaintext pre section summary table tbody td tfoot th thead tr ul xmp";
    private const string Headings = "h1 h2 h3 h4 h5 h6";

    // Draft, "allowed child". The child is a node, or the name of an element yet to be made.
    private static bool Allowed(MutableNode child, MutableNode parent) =>
        IsHtml(child) ? Allowed(child.LocalName, parent)
        : !(IsText(child) && IsAny(parent, "colgroup table tbody tfoot thead tr") && child.Data.AsSpan().ContainsAnyExcept(' '))
            && !IsAny(parent, "script style plaintext xmp") || IsText(child);

    private static bool Allowed(string child, MutableNode parent)
    {
        if (IsAny(parent, "script style plaintext xmp"))
        {
            return false;
        }

        bool prohibited = In(child, ProhibitedInParagraph), heading = In(child, Headings);
        for (MutableNode a = parent; IsElement(a); a = a.Parent)
        {
            if ((child == "a" && Is(a, "a")) || (prohibited && IsAny(a, InlineContents)) || (heading && IsAny(a, Headings)))
            {
                return false;
            }
        }

        return !IsHtml(parent) || Allowed(child, parent.LocalName);
    }

    private static bool Allowed(string child, string parent)
    {
        switch (parent)
        {
            case "colgroup":
                return child == "col";
            case "table":
                return In(child, "caption col colgroup tbody td tfoot th thead tr");
            case "tbody" or "tfoot" or "thead":
                return In(child, "td th tr");
            case "tr":
                return In(child, "td th");
            case "dl":
                return In(child, "dt dd");
            case "dir" or "ol" or "ul":
                return In(child, "dir li ol ul");
            case "hgroup":
                return In(child, Headings);
        }

        if (In(child, "body caption col colgroup frame frameset head html tbody td tfoot th thead tr dd dt li"))
        {
            return false;
        }

        return !((parent == "a" && child == "a") || (In(parent, Headings) && In(child, Headings)) || (parent == "nobr" && child == "nobr")
            || (In(parent, InlineContents) && In(child, ProhibitedInParagraph))
            || (parent is "td" or "th" && In(child, "caption col colgroup tbody td tfoot th thead tr")));
    }

    // ------------------------------------------------------------------ style attributes

    private static List<(string Name, string Value)> Declarations(MutableNode element)
    {
        var list = new List<(string, string)>();
        if (!IsElement(element) || element.GetAttribute("style") is not { } style)
        {
            return list;
        }

        int depth = 0, at = 0;
        char quote = '\0';
        for (int i = 0; i <= style.Length; i++)
        {
            char c = i < style.Length ? style[i] : ';';
            if (quote != '\0')
            {
                quote = c == quote || i == style.Length ? '\0' : quote;
                if (i < style.Length)
                {
                    continue;
                }
            }

            if (c is '"' or '\'')
            {
                quote = c;
            }
            else if (c == '(')
            {
                depth++;
            }
            else if (c == ')')
            {
                depth--;
            }
            else if (c == ';' && (depth <= 0 || i == style.Length))
            {
                int colon = style.IndexOf(':', at, i - at);
                if (colon > at)
                {
                    list.Add((style[at..colon].Trim().ToLowerInvariant(), style[(colon + 1)..i].Trim()));
                }

                at = i + 1;
            }
        }

        return list;
    }

    private static string? Declared(MutableNode element, string property)
    {
        List<(string Name, string Value)> list = Declarations(element);
        for (int i = list.Count - 1; i >= 0; i--)
        {
            if (list[i].Name == property)
            {
                return list[i].Value;
            }

            if (property == "text-decoration" && list[i].Name == "text-decoration-line")
            {
                return list[i].Value;
            }

            if (property == "background-color" && list[i].Name == "background")
            {
                return list[i].Value;
            }
        }

        return null;
    }

    private static void WriteStyle(MutableNode element, List<(string Name, string Value)> list)
    {
        if (list.Count == 0)
        {
            element.RemoveAttribute("style");
            return;
        }

        var s = new StringBuilder();
        foreach ((string name, string value) in list)
        {
            s.Append(s.Length == 0 ? string.Empty : " ").Append(name).Append(": ").Append(value).Append(';');
        }

        element.SetAttribute("style", s.ToString());
    }

    private static void SetProperty(MutableNode element, string property, string value)
    {
        List<(string Name, string Value)> list = Declarations(element);
        list.RemoveAll(d => d.Name == property);
        list.Add((property, value));
        WriteStyle(element, list);
    }

    // Removes a property, with its longhands when it is a shorthand.
    private static void Unset(MutableNode element, params ReadOnlySpan<string> properties)
    {
        List<(string Name, string Value)> list = Declarations(element);
        int before = list.Count;
        foreach (string property in properties)
        {
            list.RemoveAll(d => d.Name == property || (property is "margin" or "padding" or "border" or "text-decoration" && d.Name.StartsWith(property + "-", StringComparison.Ordinal)));
        }

        if (list.Count != before)
        {
            WriteStyle(element, list);
        }
    }

    private static bool OnlyAttributes(MutableNode element, string names)
    {
        for (int i = 0; i < element.AttributeCount; i++)
        {
            if (!In(element.AttributeNodeAt(i).Name, names))
            {
                return false;
            }
        }

        return true;
    }
}
