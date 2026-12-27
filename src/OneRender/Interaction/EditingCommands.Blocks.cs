using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;

namespace OneRender.Interaction;

// Execcommand draft, "Block formatting commands".
internal sealed partial class EditingCommands
{
    // The draft's formattable block names, with the sectioning elements the run/formatblock tests and browsers also format.
    private const string FormatNames = "address article aside blockquote dd div dt footer h1 h2 h3 h4 h5 h6 header hgroup nav p pre section";
    private const string SingleLine = "address div h1 h2 h3 h4 h5 h6 listing p pre xmp li dt dd";
    private const string NonListSingleLine = "address div h1 h2 h3 h4 h5 h6 listing p pre xmp";

    private bool IsBlockStartPoint(MutableNode node, int offset)
    {
        if (node.Equals(_host) && offset == 0)
        {
            return true;
        }

        MutableNode child = Child(node, offset - 1);
        return !child.IsNull && IsVisible(child) && (IsBlock(child) || Is(child, "br"));
    }

    private bool IsBlockEndPoint(MutableNode node, int offset)
    {
        if (node.Equals(_host) && offset == Length(node))
        {
            return true;
        }

        MutableNode child = Child(node, offset);
        return !child.IsNull && IsVisible(child) && IsBlock(child);
    }

    private bool IsBlockBoundary(MutableNode node, int offset) => IsBlockStartPoint(node, offset) || IsBlockEndPoint(node, offset);

    // The outermost list item around a node, within the host.
    private MutableNode OutermostItem(MutableNode node)
    {
        MutableNode item = default;
        for (; !node.IsNull && !node.Equals(_host); node = node.Parent)
        {
            if (Is(node, "li"))
            {
                item = node;
            }
        }

        return item;
    }

    // Draft, "block-extend a range". The host itself bounds the walk, since nothing outside it is edited.
    private (DomPoint Start, DomPoint End) BlockExtend()
    {
        MutableNode sn = Start.Node, en = End.Node;
        int so = Start.Offset, eo = End.Offset;
        if (OutermostItem(sn) is { IsNull: false } first)
        {
            so = IndexOf(first);
            sn = first.Parent;
        }

        if (!IsBlockStartPoint(sn, so))
        {
            while (true)
            {
                _ct.ThrowIfCancellationRequested();
                if (so == 0)
                {
                    if (sn.Equals(_host))
                    {
                        break;
                    }

                    so = IndexOf(sn);
                    sn = sn.Parent;
                }
                else
                {
                    so--;
                }

                if (IsBlockBoundary(sn, so))
                {
                    break;
                }
            }
        }

        while (so == 0 && !sn.Equals(_host))
        {
            so = IndexOf(sn);
            sn = sn.Parent;
        }

        if (OutermostItem(en) is { IsNull: false } last)
        {
            eo = IndexOf(last) + 1;
            en = last.Parent;
        }

        if (!IsBlockEndPoint(en, eo))
        {
            while (true)
            {
                _ct.ThrowIfCancellationRequested();
                if (eo == Length(en))
                {
                    if (en.Equals(_host))
                    {
                        break;
                    }

                    eo = IndexOf(en) + 1;
                    en = en.Parent;
                }
                else
                {
                    eo++;
                }

                if (IsBlockBoundary(en, eo))
                {
                    break;
                }
            }
        }

        while (eo == Length(en) && !en.Equals(_host))
        {
            eo = IndexOf(en) + 1;
            en = en.Parent;
        }

        return (new DomPoint(sn, so), new DomPoint(en, eo));
    }

    // The nodes contained in the block-extended range.
    private List<MutableNode> InBlockRange(Func<MutableNode, bool> where)
    {
        (DomPoint start, DomPoint end) = BlockExtend();
        return Nodes(n => Compare(new DomPoint(n, 0), start) > 0 && Compare(new DomPoint(n, Length(n)), end) < 0 && where(n));
    }

    // Keeps a node only when no node already taken holds it.
    private static List<MutableNode> Outermost(List<MutableNode> nodes, Func<MutableNode, bool> where)
    {
        var list = new List<MutableNode>();
        foreach (MutableNode n in nodes)
        {
            if ((list.Count == 0 || !IsDescendant(n, list[^1])) && where(n))
            {
                list.Add(n);
            }
        }

        return list;
    }

    private bool FollowsLineBreak(MutableNode node)
    {
        int offset = 0;
        while (!IsBlockBoundary(node, offset))
        {
            MutableNode child = Child(node, offset - 1);
            if (!child.IsNull && IsVisible(child))
            {
                return false;
            }

            if (offset == 0 || Length(node) == 0 || IsText(node))
            {
                offset = IndexOf(node);
                node = node.Parent;
            }
            else
            {
                node = Child(node, offset - 1);
                offset = Length(node);
            }
        }

        return true;
    }

    private bool PrecedesLineBreak(MutableNode node)
    {
        int offset = Length(node);
        while (!IsBlockBoundary(node, offset))
        {
            MutableNode child = Child(node, offset);
            if (!child.IsNull && IsVisible(child))
            {
                return false;
            }

            if (offset == Length(node) || IsText(node))
            {
                offset = IndexOf(node) + 1;
                node = node.Parent;
            }
            else
            {
                node = Child(node, offset);
                offset = 0;
            }
        }

        return true;
    }

    // Draft, "split the parent".
    private void SplitParent(List<MutableNode> list)
    {
        MutableNode original = list[0].Parent;
        if (original.IsNull || !IsEditable(original) || original.Parent.IsNull)
        {
            return;
        }

        bool hasFirst = list.Contains(original.FirstChild), hasLast = list.Contains(original.LastChild);
        if (hasFirst)
        {
            RemoveExtraneousBreakBefore(original);
        }

        bool follows = hasFirst && FollowsLineBreak(original);
        bool precedes = hasLast && PrecedesLineBreak(original);
        if (!hasFirst && hasLast)
        {
            for (int i = list.Count - 1; i >= 0; i--)
            {
                MovePreserving(list[i], original.Parent, original.NextSibling);
            }

            if (precedes && !PrecedesLineBreak(list[^1]))
            {
                InsertAfter(Create("br"), list[^1]);
            }

            RemoveExtraneousBreakAtEnd(original);
            return;
        }

        if (!hasFirst)
        {
            MutableNode clone = _doc.CreateElement(original.LocalName, original.Namespace);
            CopyAttributes(original, clone);
            original.RemoveAttribute("id");
            InsertBefore(clone, original);
            while (!list[0].PreviousSibling.IsNull)
            {
                MovePreserving(original.FirstChild, clone, default);
            }
        }

        foreach (MutableNode n in list)
        {
            MovePreserving(n, original.Parent, original);
        }

        if (follows && !FollowsLineBreak(list[0]))
        {
            InsertBefore(Create("br"), list[0]);
        }

        if (IsInline(list[^1]) && !Is(list[^1], "br") && Is(original.FirstChild, "br") && IsBlock(original))
        {
            Remove(original.FirstChild);
        }

        if (original.FirstChild.IsNull)
        {
            Remove(original);
            if (precedes && !PrecedesLineBreak(list[^1]))
            {
                InsertAfter(Create("br"), list[^1]);
            }
        }
        else
        {
            RemoveExtraneousBreakBefore(original);
        }

        if (!list[^1].Parent.IsNull && list[^1].NextSibling.IsNull)
        {
            RemoveExtraneousBreakAtEnd(list[^1].Parent);
        }
    }

    private void RemoveKeepingChildren(MutableNode node)
    {
        if (node.FirstChild.IsNull)
        {
            Remove(node);
        }
        else
        {
            SplitParent(Children(node));
        }
    }

    private bool AllowedInAncestors(MutableNode node)
    {
        for (MutableNode a = node.Parent; !a.IsNull; a = a.Parent)
        {
            if (Allowed(node, a))
            {
                return true;
            }

            if (a.Equals(_host))
            {
                break;
            }
        }

        return false;
    }

    // Draft, "fix disallowed ancestors".
    private void FixDisallowedAncestors(MutableNode node)
    {
        _ct.ThrowIfCancellationRequested();
        if (node.IsNull || !IsEditable(node))
        {
            return;
        }

        if (!AllowedInAncestors(node))
        {
            if (IsAny(node, "dd dt"))
            {
                Wrap([node], s => Is(s, "dl") && s.AttributeCount == 0, () => Create("dl"));
                return;
            }

            if (!Allowed("p", _host) || !IsAny(node, ProhibitedInParagraph))
            {
                return;
            }

            node = SetTagName(node, ParagraphTag);
            FixDisallowedAncestors(node);
            foreach (MutableNode child in Children(node))
            {
                if (IsAny(child, ProhibitedInParagraph))
                {
                    List<(MutableNode, string, string?)> inner = RecordValues([child]);
                    SplitParent([child]);
                    RestoreValues(inner);
                }
            }

            return;
        }

        List<(MutableNode, string, string?)> values = RecordValues([node]);
        while (!node.Parent.IsNull && !Allowed(node, node.Parent))
        {
            MutableNode parent = node.Parent;
            SplitParent([node]);
            if (node.Parent.Equals(parent))
            {
                break;
            }
        }

        RestoreValues(values);
    }

    private void NormalizeSublists(MutableNode item)
    {
        if (!Is(item, "li") || !IsEditable(item) || !IsEditableOrHost(item.Parent))
        {
            return;
        }

        MutableNode newItem = default;
        while (Children(item).Exists(c => IsAny(c, "ol ul")))
        {
            MutableNode child = item.LastChild;
            if (IsAny(child, "ol ul") || (newItem.IsNull && IsText(child) && !child.Data.AsSpan().ContainsAnyExcept(' ')))
            {
                newItem = default;
                MovePreserving(child, item.Parent, item.NextSibling);
            }
            else
            {
                if (newItem.IsNull)
                {
                    newItem = Create("li");
                    InsertAfter(newItem, item);
                }

                MovePreserving(child, newItem, newItem.FirstChild);
            }
        }
    }

    private void NormalizeSelectedItems()
    {
        var items = new List<MutableNode>();
        foreach (MutableNode end in (ReadOnlySpan<MutableNode>)[Start.Node, End.Node])
        {
            for (MutableNode a = end; !a.IsNull && !a.Equals(_host); a = a.Parent)
            {
                if (Is(a, "li") && !items.Contains(a))
                {
                    items.Add(a);
                }
            }
        }

        foreach (MutableNode item in items)
        {
            NormalizeSublists(item);
        }
    }

    // ------------------------------------------------------------------ justify

    private string AlignmentOf(MutableNode node)
    {
        while (!node.IsNull && (!IsElement(node) || Display(node) is "inline" or "none"))
        {
            node = node.Parent;
        }

        for (; IsElement(node); node = node.Parent)
        {
            // The align attribute aligns the content of these elements only (HTML rendering, "align descendants").
            string? own = Declared(node, "text-align") ?? (IsAny(node, "caption col colgroup div h1 h2 h3 h4 h5 h6 p tbody td tfoot th thead tr") ? node.GetAttribute("align")?.ToLowerInvariant() : null) ?? (Is(node, "center") ? "center" : null);
            if (own is null && _styled(node, "text-align") is { } styled && styled.Own != styled.Parent)
            {
                own = styled.Own;
            }

            if (own is null or "inherit")
            {
                continue;
            }

            bool rtl = _styled(node, "direction")?.Own == "rtl";
            return own switch
            {
                "start" => rtl ? "right" : "left",
                "end" => rtl ? "left" : "right",
                "center" or "-webkit-center" => "center",
                "justify" or "right" => own,
                _ => "left",
            };
        }

        return "left";
    }

    private static bool AlignsTo(MutableNode div, string alignment)
    {
        if (!Is(div, "div") || div.AttributeCount is 0 or > 2 || !OnlyAttributes(div, "align style"))
        {
            return false;
        }

        if (div.GetAttribute("align") is { } align && !align.Equals(alignment, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (div.GetAttribute("style") is null)
        {
            return true;
        }

        List<(string Name, string Value)> d = Declarations(div);
        return d.Count == 1 && d[0].Name == "text-align" && d[0].Value == alignment;
    }

    private void Justify(string alignment)
    {
        foreach (MutableNode element in InBlockRange(n => IsElement(n) && IsEditable(n) && (n.GetAttribute("align") is not null || Declared(n, "text-align") is not null || Is(n, "center"))))
        {
            element.RemoveAttribute("align");
            Unset(element, "text-align");
            if (IsAny(element, "div span center") && element.AttributeCount == 0)
            {
                RemoveKeepingChildren(element);
            }
            else if (Is(element, "center"))
            {
                SetTagName(element, "div");
            }
        }

        List<MutableNode> list = Outermost(InBlockRange(static _ => true), n => IsEditable(n) && Allowed(n, Create("div")) && AlignmentOf(n) != alignment);
        for (int i = 0; i < list.Count;)
        {
            var sublist = new List<MutableNode> { list[i++] };
            while (i < list.Count && list[i].Equals(sublist[^1].NextSibling))
            {
                sublist.Add(list[i++]);
            }

            Wrap(sublist, s => AlignsTo(s, alignment), () =>
            {
                MutableNode div = Create("div");
                SetProperty(div, "text-align", alignment);
                return div;
            });
        }
    }

    // ------------------------------------------------------------------ indent and outdent

    private static bool IsIndentation(MutableNode n) =>
        Is(n, "blockquote") || (Is(n, "div") && Declarations(n).Exists(d => d.Name.StartsWith("margin", StringComparison.Ordinal)));

    private static bool IsSimpleIndentation(MutableNode n) =>
        IsIndentation(n) && OnlyAttributes(n, "style dir")
        && Declarations(n).TrueForAll(d => d.Name.StartsWith("margin", StringComparison.Ordinal) || d.Name.StartsWith("border", StringComparison.Ordinal) || d.Name.StartsWith("padding", StringComparison.Ordinal));

    private void Indent(List<MutableNode> list)
    {
        if (list.Count == 0)
        {
            return;
        }

        MutableNode first = list[0];
        if (IsAny(first.Parent, "ol ul"))
        {
            string tag = first.Parent.LocalName;
            Wrap(list, s => Is(s, tag), () => Create(tag));
            return;
        }

        // The draft makes a blockquote whatever the styling flag says.
        MutableNode parent = Wrap(list, IsSimpleIndentation, () => Create("blockquote")) ?? default;
        FixDisallowedAncestors(parent);
    }

    private void Outdent(MutableNode node)
    {
        _ct.ThrowIfCancellationRequested();
        if (node.IsNull || node.Parent.IsNull || !IsEditable(node))
        {
            return;
        }

        if (IsSimpleIndentation(node))
        {
            RemoveKeepingChildren(node);
            return;
        }

        if (IsIndentation(node))
        {
            node.RemoveAttribute("dir");
            Unset(node, "margin", "padding", "border");
            SetTagName(node, "div");
            return;
        }

        var ancestors = new List<MutableNode>();
        MutableNode current = node.Parent;
        while (IsEditable(current) && !IsSimpleIndentation(current) && !IsAny(current, "ol ul"))
        {
            ancestors.Add(current);
            current = current.Parent;
        }

        if (!IsEditable(current) || !IsSimpleIndentation(current))
        {
            current = node.Parent;
            ancestors.Clear();
            while (IsEditable(current) && !IsIndentation(current) && !IsAny(current, "ol ul"))
            {
                ancestors.Add(current);
                current = current.Parent;
            }
        }

        if (IsAny(node, "ol ul") && !(IsEditable(current) && IsIndentation(current)))
        {
            node.RemoveAttribute("reversed");
            node.RemoveAttribute("start");
            node.RemoveAttribute("type");
            List<MutableNode> children = Children(node);
            if (node.AttributeCount > 0 && !IsAny(node.Parent, "ol ul"))
            {
                SetTagName(node, "div");
            }
            else
            {
                List<(MutableNode, string, string?)> values = RecordValues(children);
                RemoveKeepingChildren(node);
                RestoreValues(values);
            }

            foreach (MutableNode child in children)
            {
                FixDisallowedAncestors(child);
            }

            return;
        }

        if (!IsEditable(current) || !IsIndentation(current))
        {
            return;
        }

        ancestors.Add(current);
        MutableNode original = current;
        while (ancestors.Count > 0)
        {
            current = ancestors[^1];
            ancestors.RemoveAt(ancestors.Count - 1);
            MutableNode target = ancestors.Count > 0 ? ancestors[^1] : node;
            if (IsInline(target) && !Is(target, "br") && Is(target.NextSibling, "br"))
            {
                Remove(target.NextSibling);
            }

            var preceding = new List<MutableNode>();
            for (MutableNode s = target.PreviousSibling; !s.IsNull; s = s.PreviousSibling)
            {
                preceding.Insert(0, s);
            }

            var following = new List<MutableNode>();
            for (MutableNode s = target.NextSibling; !s.IsNull; s = s.NextSibling)
            {
                following.Add(s);
            }

            Indent(preceding);
            Indent(following);
        }

        Outdent(original);
    }

    private void IndentAction()
    {
        NormalizeSelectedItems();
        List<MutableNode> list = Outermost(InBlockRange(static _ => true), n => IsEditable(n) && (Allowed(n, Create("div")) || Allowed(n, Create("ol"))));
        if (list.Find(IsVisible) is { IsNull: false } first && Is(first, "li") && IsAny(first.Parent, "ol ul"))
        {
            MutableNode sibling = first.PreviousSibling;
            while (!sibling.IsNull && IsInvisible(sibling))
            {
                sibling = sibling.PreviousSibling;
            }

            if (Is(sibling, "li"))
            {
                NormalizeSublists(sibling);
            }
        }

        for (int i = 0; i < list.Count;)
        {
            var sublist = new List<MutableNode> { list[i++] };
            while (i < list.Count && list[i].Equals(sublist[^1].NextSibling))
            {
                sublist.Add(list[i++]);
            }

            Indent(sublist);
        }
    }

    private bool HasEditableDescendants(MutableNode n) => !IsText(n) && Children(n).Exists(IsEditable);

    private void OutdentAction()
    {
        NormalizeSelectedItems();
        List<MutableNode> list = Outermost(InBlockRange(static _ => true),
            n => IsEditable(n) && (!HasEditableDescendants(n) || IsAny(n, "ol ul") || (Is(n, "li") && IsAny(n.Parent, "ol ul"))));
        for (int i = 0; i < list.Count;)
        {
            while (i < list.Count && (IsAny(list[i], "ol ul") || !IsAny(list[i].Parent, "ol ul")))
            {
                Outdent(list[i++]);
            }

            if (i >= list.Count)
            {
                break;
            }

            var sublist = new List<MutableNode> { list[i++] };
            while (i < list.Count && list[i].Equals(sublist[^1].NextSibling) && !IsAny(list[i], "ol ul"))
            {
                sublist.Add(list[i++]);
            }

            SplitList(sublist);
        }
    }

    // Takes a run of nodes out of their parent, keeping their styles and leaving them somewhere they are allowed.
    private void SplitList(List<MutableNode> sublist)
    {
        List<(MutableNode, string, string?)> values = RecordValues(sublist);
        SplitParent(sublist);
        foreach (MutableNode n in sublist)
        {
            FixDisallowedAncestors(n);
        }

        RestoreValues(values);
    }

    // ------------------------------------------------------------------ lists

    private bool IsListCandidate(MutableNode n) =>
        IsEditable(n) && !IsIndentation(n) && (IsAny(n, "ol ul") || IsAny(n.Parent, "ol ul") || Allowed(n, Create("li")));

    // Draft, "the selection's list state".
    private string ListState()
    {
        List<MutableNode> list = Outermost(InBlockRange(static _ => true), IsListCandidate);
        if (list.Count == 0)
        {
            return "none";
        }

        bool Under(MutableNode n, string tag) => Is(n, tag) || Is(n.Parent, tag) || (Is(n.Parent, "li") && Is(n.Parent.Parent, tag));

        bool Holds(MutableNode n, string tag) => Under(n, tag) || Children(n).Exists(c => Is(c, tag) || (!IsText(c) && c.QuerySelector(tag) is { IsNull: false }));

        foreach (string tag in (ReadOnlySpan<string>)["ol", "ul"])
        {
            string other = tag == "ol" ? "ul" : "ol";
            if (list.TrueForAll(n => Under(n, tag) && !Holds(n, other)))
            {
                return tag;
            }
        }

        bool ol = list.Exists(n => Holds(n, "ol")), ul = list.Exists(n => Holds(n, "ul"));
        return ol && ul ? "mixed" : ol ? "mixed ol" : ul ? "mixed ul" : "none";
    }

    private void ToggleLists(string tag)
    {
        bool disable = ListState() == tag;
        string other = tag == "ol" ? "ul" : "ol";
        NormalizeSelectedItems();
        if (!disable)
        {
            foreach (MutableNode l in InBlockRange(n => IsEditable(n) && Is(n, other)))
            {
                if (l.Parent.IsNull)
                {
                    continue;
                }

                if ((Is(l.PreviousSibling, tag) && IsEditable(l.PreviousSibling)) || (Is(l.NextSibling, tag) && IsEditable(l.NextSibling)))
                {
                    List<MutableNode> children = Children(l);
                    if (children.Count == 0)
                    {
                        continue;
                    }

                    List<(MutableNode, string, string?)> values = RecordValues(children);
                    SplitParent(children);
                    Wrap(children, s => Is(s, tag));
                    RestoreValues(values);
                }
                else
                {
                    SetTagName(l, tag);
                }
            }
        }

        List<MutableNode> list = Outermost(InBlockRange(static _ => true), IsListCandidate);
        if (!disable)
        {
            list.RemoveAll(n => IsAny(n, "ol ul") && !IsAny(n.Parent, "ol ul"));
        }

        int i = 0;
        if (disable)
        {
            while (i < list.Count)
            {
                var sublist = new List<MutableNode> { list[i++] };
                if (Is(sublist[0], tag))
                {
                    Outdent(sublist[0]);
                    continue;
                }

                while (i < list.Count && list[i].Equals(sublist[^1].NextSibling) && !Is(list[i], tag))
                {
                    sublist.Add(list[i++]);
                }

                SplitList(sublist);
            }

            return;
        }

        while (i < list.Count)
        {
            _ct.ThrowIfCancellationRequested();
            var sublist = new List<MutableNode>();
            while (i < list.Count && (sublist.Count == 0 || list[i].Equals(sublist[^1].NextSibling)))
            {
                if (IsAny(list[i], "p div"))
                {
                    sublist.Add(SetTagName(list[i++], "li"));
                }
                else if (IsAny(list[i], "li ol ul"))
                {
                    sublist.Add(list[i++]);
                }
                else
                {
                    var run = new List<MutableNode> { list[i++] };
                    while (i < list.Count && list[i].Equals(run[^1].NextSibling) && IsInline(list[i]) && IsInline(run[^1]) && !Is(run[^1], "br"))
                    {
                        run.Add(list[i++]);
                    }

                    if (Wrap(run, create: () => Create("li")) is { } wrapped)
                    {
                        sublist.Add(wrapped);
                    }
                }
            }

            if (sublist.Count == 0 || Is(sublist[0].Parent, tag) || sublist.TrueForAll(n => IsAny(n, "ol ul")))
            {
                continue;
            }

            if (Is(sublist[0].Parent, other))
            {
                List<(MutableNode, string, string?)> values = RecordValues(sublist);
                SplitParent(sublist);
                Wrap(sublist, s => Is(s, tag), () => Create(tag));
                RestoreValues(values);
                continue;
            }

            MutableNode made = Wrap(sublist, s => Is(s, tag), () =>
            {
                MutableNode parent = sublist[0].Parent;
                if (!(IsEditable(parent) && IsSimpleIndentation(parent) && IsEditable(parent.PreviousSibling) && Is(parent.PreviousSibling, tag)))
                {
                    return Create(tag);
                }

                MutableNode previous = parent.PreviousSibling;
                NormalizeSublists(previous.LastChild);
                if (!(IsEditable(previous.LastChild) && Is(previous.LastChild, tag)))
                {
                    previous.AppendChild(Create(tag));
                }

                return previous.LastChild;
            }) ?? default;
            FixDisallowedAncestors(made);
        }
    }

    // ------------------------------------------------------------------ formatBlock and the rule

    private static bool HoldsProhibited(MutableNode n)
    {
        for (MutableNode c = IsText(n) ? default : n.FirstChild; !c.IsNull; c = c.NextSibling)
        {
            if (IsAny(c, ProhibitedInParagraph) || HoldsProhibited(c))
            {
                return true;
            }
        }

        return false;
    }

    private bool FormatBlock(string value)
    {
        if (value.StartsWith('<') && value.EndsWith('>') && value.Length > 1)
        {
            value = value[1..^1];
        }

        value = value.ToLowerInvariant();
        if (!In(value, FormatNames))
        {
            return false;
        }

        List<MutableNode> list = Outermost(InBlockRange(static _ => true),
            n => IsEditable(n) && (IsAny(n, NonListSingleLine) || Allowed(n, Create("p")) || IsAny(n, "dd dt")) && !HoldsProhibited(n));
        List<(MutableNode, string, string?)> values = RecordValues(list);
        foreach (MutableNode node in list)
        {
            while (!node.Parent.IsNull && FormattedAncestor(node))
            {
                MutableNode parent = node.Parent;
                SplitParent([node]);
                if (node.Parent.Equals(parent))
                {
                    break;
                }
            }
        }

        RestoreValues(values);
        for (int i = 0; i < list.Count;)
        {
            if (list[i].Parent.IsNull)
            {
                i++;
                continue;
            }

            var sublist = new List<MutableNode>();
            if (IsAny(list[i], SingleLine))
            {
                sublist = Children(list[i]);
                List<(MutableNode, string, string?)> inner = RecordValues(sublist);
                RemoveKeepingChildren(list[i++]);
                RestoreValues(inner);
            }
            else
            {
                sublist.Add(list[i++]);
                while (i < list.Count && list[i].Equals(sublist[^1].NextSibling) && !IsAny(list[i], SingleLine) && !Is(sublist[^1], "br"))
                {
                    sublist.Add(list[i++]);
                }
            }

            MutableNode made = Wrap(sublist, s => value is not ("div" or "p") && Is(s, value) && s.AttributeCount == 0, () => Create(value)) ?? default;
            FixDisallowedAncestors(made);
        }

        return true;

        bool FormattedAncestor(MutableNode node)
        {
            for (MutableNode a = node.Parent; IsEditable(a); a = a.Parent)
            {
                if (IsAny(a, FormatNames) && !HoldsProhibited(a))
                {
                    return true;
                }
            }

            return false;
        }
    }

    // The block a leaf of the selection is formatted as, or the empty string.
    private string FormatOf(MutableNode node)
    {
        while (IsEditable(node.Parent) && !IsAny(node, FormatNames))
        {
            node = node.Parent;
        }

        return IsEditable(node) && IsAny(node, FormatNames) && !HoldsProhibited(node) ? node.LocalName : string.Empty;
    }

    private List<MutableNode> Leaves() => InBlockRange(n => IsEditable(n) && (IsText(n) || n.FirstChild.IsNull) && IsVisible(n));

    private bool InsertHorizontalRule()
    {
        DomPoint start = Start, end = End;
        MutableNode sn = start.Node, en = end.Node;
        int so = start.Offset, eo = end.Offset;
        while (so == 0 && !sn.Equals(_host))
        {
            so = IndexOf(sn);
            sn = sn.Parent;
        }

        while (eo == Length(en) && !en.Equals(_host))
        {
            eo = IndexOf(en) + 1;
            en = en.Parent;
        }

        Select(new DomPoint(sn, so), new DomPoint(en, eo));
        if (!Collapsed && DeleteSelection is not null)
        {
            Collapse(DeleteSelection(Start, End));
        }

        DomPoint p = Start;
        if (!IsEditableOrHost(p.Node))
        {
            return true;
        }

        if (IsText(p.Node) && (p.Offset == 0 || p.Offset == p.Node.Data.Length))
        {
            p = new DomPoint(p.Node.Parent, IndexOf(p.Node) + (p.Offset == 0 ? 0 : 1));
        }

        MutableNode hr = Create("hr");
        if (IsText(p.Node))
        {
            MutableNode rest = p.Node.SplitText(p.Offset);
            InsertBefore(hr, rest);
        }
        else
        {
            Insert(p.Node, hr, Child(p.Node, p.Offset));
        }

        FixDisallowedAncestors(hr);
        if (!hr.Parent.IsNull)
        {
            Collapse(new DomPoint(hr.Parent, IndexOf(hr) + 1));
        }

        return true;
    }

    // ------------------------------------------------------------------ the commands

    public static bool IsInlineCommand(string command) =>
        command is "bold" or "italic" or "underline" or "strikethrough" or "subscript" or "superscript" or "forecolor" or "backcolor" or "hilitecolor"
            or "fontname" or "fontsize" or "createlink" or "unlink" or "removeformat";

    public static bool IsBlockCommand(string command) =>
        command is "justifyleft" or "justifyright" or "justifycenter" or "justifyfull" or "indent" or "outdent" or "insertorderedlist"
            or "insertunorderedlist" or "formatblock" or "inserthorizontalrule";

    /// <summary>Takes the action of a command named in lower case; false when its argument is refused.</summary>
    public bool Run(string command, string value)
    {
        if (IsInlineCommand(command))
        {
            return InlineAction(command, value);
        }

        switch (command)
        {
            case "justifyleft" or "justifyright" or "justifycenter":
                Justify(command["justify".Length..]);
                return true;
            case "justifyfull":
                Justify("justify");
                return true;
            case "indent":
                IndentAction();
                return true;
            case "outdent":
                OutdentAction();
                return true;
            case "insertorderedlist":
                ToggleLists("ol");
                return true;
            case "insertunorderedlist":
                ToggleLists("ul");
                return true;
            case "formatblock":
                return FormatBlock(value);
            case "inserthorizontalrule":
                return InsertHorizontalRule();
            default:
                return false;
        }
    }

    public bool QueryState(string command)
    {
        switch (command)
        {
            case "insertorderedlist" or "insertunorderedlist":
                string tag = command == "insertorderedlist" ? "ol" : "ul";
                return ListState() == tag;
            case "justifyleft" or "justifyright" or "justifycenter" or "justifyfull":
                string alignment = command == "justifyfull" ? "justify" : command["justify".Length..];
                List<MutableNode> leaves = Leaves();
                return leaves.Count > 0 && leaves.TrueForAll(n => AlignmentOf(n) == alignment);
            default:
                return State(command);
        }
    }

    public string QueryValue(string command)
    {
        if (_overrides.Values.TryGetValue(command, out string? value))
        {
            return command == "fontsize" && Array.IndexOf(SizeKeywords, value) is int i and >= 0 ? LegacySize(10 + i switch { 0 => 0, 1 => 3, 2 => 6, 3 => 8, 4 => 14, 5 => 22, _ => 38 }) : value;
        }

        switch (command)
        {
            case "fontname" or "fontsize" or "forecolor" or "backcolor" or "hilitecolor":
                return InlineValue(command);
            case "justifyleft" or "justifyright" or "justifycenter" or "justifyfull":
                List<MutableNode> leaves = Leaves();
                return leaves.Count > 0 ? AlignmentOf(leaves[0]) : "left";
            case "formatblock":
                List<MutableNode> first = Leaves();
                return first.Count > 0 ? FormatOf(first[0]) : string.Empty;
            default:
                return string.Empty;
        }
    }

    public bool QueryIndeterminate(string command)
    {
        switch (command)
        {
            case "insertorderedlist" or "insertunorderedlist":
                string state = ListState();
                return state == "mixed" || state == (command == "insertorderedlist" ? "mixed ol" : "mixed ul");
            case "justifyleft" or "justifyright" or "justifycenter" or "justifyfull":
                List<MutableNode> leaves = Leaves();
                return leaves.Count > 0 && !leaves.TrueForAll(n => AlignmentOf(n) == AlignmentOf(leaves[0]));
            case "formatblock":
                List<MutableNode> nodes = Leaves();
                return nodes.Count > 0 && !nodes.TrueForAll(n => FormatOf(n) == FormatOf(nodes[0]));
            default:
                return Indeterminate(command);
        }
    }

    // ------------------------------------------------------------------ typing with overrides

    /// <summary>Gives text just typed, held by the range, the styles the overrides ask for (draft, "insertText").</summary>
    public void ApplyOverrides()
    {
        // Each action below clears nothing, but moving the range would: take them first.
        List<KeyValuePair<string, bool>> states = [.. _overrides.States];
        List<KeyValuePair<string, string>> values = [.. _overrides.Values];
        _overrides.Clear();
        foreach ((string command, bool state) in states)
        {
            if (State(command) != state)
            {
                InlineAction(command, string.Empty);
            }
        }

        foreach ((string command, string value) in values)
        {
            if (command != "backcolor")
            {
                SetSelectionValue(command, value);
            }
        }
    }
}
