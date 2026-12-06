using System.Globalization;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;

namespace OneRender.Interaction;

/// <summary>A DOM boundary point of a mutable document: a node and an offset (UTF-16 units in character data, a child index otherwise).</summary>
internal readonly record struct DomPoint(MutableNode Node, int Offset);

/// <summary>
/// The DOM edits behind an editing host (HTML §6.8; Input Events Level 2 §5): inserting text, splitting a block, deleting a range with the
/// merge of the blocks it joins, and the caret steps that deleting and the arrow keys share. Everything is done on the mutable document, so
/// the page commits it like any script edit. The host decides what a block is and what holds its whitespace.
/// </summary>
internal sealed class HostDom
{
    private const int MaxSteps = 1_000_000;

    private readonly MutableDocument _doc;
    private readonly Func<MutableNode, bool> _isBlock;
    private readonly Func<MutableNode, bool> _preservesSpaces;

    public HostDom(MutableDocument doc, MutableNode host, bool plain, Func<MutableNode, bool> isBlock, Func<MutableNode, bool> preservesSpaces)
    {
        _doc = doc;
        Host = host;
        Plain = plain;
        _isBlock = isBlock;
        _preservesSpaces = preservesSpaces;
    }

    public MutableNode Host { get; }

    /// <summary><c>contenteditable="plaintext-only"</c>: text only, line breaks are characters.</summary>
    public bool Plain { get; }

    // ------------------------------------------------------------------ tree helpers

    public static int IndexOf(MutableNode n)
    {
        int i = 0;
        for (MutableNode s = n.PreviousSibling; !s.IsNull; s = s.PreviousSibling)
        {
            i++;
        }

        return i;
    }

    public static MutableNode ChildAt(MutableNode parent, int index)
    {
        MutableNode c = parent.FirstChild;
        while (index-- > 0 && !c.IsNull)
        {
            c = c.NextSibling;
        }

        return c;
    }

    public static int ChildCount(MutableNode parent)
    {
        int n = 0;
        for (MutableNode c = parent.FirstChild; !c.IsNull; c = c.NextSibling)
        {
            n++;
        }

        return n;
    }

    public static int Length(MutableNode n) => n.Kind == NodeKind.Text ? n.Data.Length : ChildCount(n);

    public static bool IsText(MutableNode n) => n.Kind == NodeKind.Text;

    private static bool IsElement(MutableNode n) => n.Kind == NodeKind.Element;

    private static bool IsBr(MutableNode n) => IsElement(n) && n.LocalName == "br";

    private static bool IsAtomic(MutableNode n)
    {
        if (!IsElement(n))
        {
            return false;
        }

        switch (n.LocalName)
        {
            case "img":
            case "input":
            case "textarea":
            case "select":
            case "button":
            case "hr":
            case "svg":
            case "canvas":
            case "video":
            case "audio":
            case "iframe":
            case "object":
            case "embed":
                return true;
        }

        return string.Equals(n.GetAttribute("contenteditable"), "false", StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsInclusiveAncestor(MutableNode ancestor, MutableNode node)
    {
        for (MutableNode n = node; !n.IsNull; n = n.Parent)
        {
            if (n.Equals(ancestor))
            {
                return true;
            }
        }

        return false;
    }

    // The nearest inclusive ancestor that is a block, or the host.
    public MutableNode BlockOf(MutableNode n)
    {
        for (MutableNode e = n; !e.IsNull && !e.Equals(Host); e = e.Parent)
        {
            if (IsElement(e) && _isBlock(e))
            {
                return e;
            }
        }

        return Host;
    }

    private bool IsBlock(MutableNode n) => IsElement(n) && (n.Equals(Host) || _isBlock(n));

    // A br that ends its block adds no line of its own (CSS 2 §9.4.2: a trailing line break leaves no empty line).
    private bool IsTrailingBr(MutableNode br)
    {
        MutableNode n = br;
        while (n.NextSibling.IsNull)
        {
            MutableNode p = n.Parent;
            if (p.IsNull || p.Equals(Host) || IsBlock(p))
            {
                return true;
            }

            n = p;
        }

        // Only empty text follows.
        for (MutableNode s = n.NextSibling; !s.IsNull; s = s.NextSibling)
        {
            if (!(IsText(s) && s.Data.Length == 0))
            {
                return false;
            }
        }

        return true;
    }

    private static MutableNode CommonAncestor(MutableNode a, MutableNode b)
    {
        for (MutableNode x = a; !x.IsNull; x = x.Parent)
        {
            if (IsInclusiveAncestor(x, b))
            {
                return x;
            }
        }

        return default;
    }

    // The child of `ancestor` that holds `n`, or the null node when n is the ancestor.
    private static MutableNode TopChild(MutableNode ancestor, MutableNode n)
    {
        MutableNode c = n;
        if (c.Equals(ancestor))
        {
            return default;
        }

        while (!c.Parent.Equals(ancestor))
        {
            c = c.Parent;
        }

        return c;
    }

    // ------------------------------------------------------------------ positions

    /// <summary>Moves an element position next to the text it sits beside, so a caret there is drawn on that text.</summary>
    public static DomPoint Canonical(DomPoint p)
    {
        if (IsText(p.Node))
        {
            return p;
        }

        MutableNode next = ChildAt(p.Node, p.Offset);
        if (FirstTextLeaf(next, forward: true) is { IsNull: false } t)
        {
            return new DomPoint(t, 0);
        }

        MutableNode prev = p.Offset > 0 ? ChildAt(p.Node, p.Offset - 1) : default;
        if (FirstTextLeaf(prev, forward: false) is { IsNull: false } u)
        {
            return new DomPoint(u, u.Data.Length);
        }

        return p;
    }

    // The first (or last) text in the subtree of `n` when it is the first thing there; the null node when something else comes first.
    private static MutableNode FirstTextLeaf(MutableNode n, bool forward)
    {
        for (int guard = 0; !n.IsNull && guard < MaxSteps; guard++)
        {
            if (IsText(n))
            {
                return n.Data.Length > 0 ? n : default;
            }

            if (!IsElement(n) || IsAtomic(n) || IsBr(n))
            {
                return default;
            }

            n = forward ? n.FirstChild : n.LastChild;
        }

        return default;
    }

    /// <summary>The start of the host's content.</summary>
    public DomPoint Start() => Canonical(new DomPoint(Host, 0));

    /// <summary>The end of the host's content.</summary>
    public DomPoint End()
    {
        // The last thing that is not a trailing line break or empty text.
        MutableNode n = Host;
        while (true)
        {
            MutableNode last = n.LastChild;
            while (!last.IsNull && ((IsText(last) && last.Data.Length == 0) || (IsBr(last) && IsTrailingBr(last))))
            {
                last = last.PreviousSibling;
            }

            if (last.IsNull)
            {
                return new DomPoint(n, ChildCount(n));
            }

            if (IsText(last))
            {
                return new DomPoint(last, last.Data.Length);
            }

            if (!IsElement(last) || IsAtomic(last) || IsBr(last))
            {
                return new DomPoint(n, IndexOf(last) + 1);
            }

            n = last;
        }
    }

    // ------------------------------------------------------------------ steps

    /// <summary>
    /// One caret step, forward or backward: one grapheme cluster inside text, over a line break or an atomic element, or into the neighbouring
    /// block. Returns the point unchanged at the edge of the host.
    /// </summary>
    public DomPoint Step(DomPoint p, bool forward)
    {
        MutableNode cur, container;
        if (IsText(p.Node))
        {
            string d = p.Node.Data;
            if (forward && p.Offset < d.Length)
            {
                return new DomPoint(p.Node, p.Offset + GraphemeLength(d, p.Offset));
            }

            if (!forward && p.Offset > 0)
            {
                return new DomPoint(p.Node, PreviousBoundary(d, p.Offset));
            }

            container = p.Node.Parent;
            cur = forward ? p.Node.NextSibling : p.Node.PreviousSibling;
        }
        else
        {
            container = p.Node;
            cur = forward ? ChildAt(p.Node, p.Offset) : (p.Offset > 0 ? ChildAt(p.Node, p.Offset - 1) : default);
        }

        bool crossed = false;
        for (int guard = 0; guard < MaxSteps; guard++)
        {
            if (cur.IsNull)
            {
                if (container.IsNull || container.Equals(Host))
                {
                    return p;
                }

                crossed |= IsBlock(container);
                cur = forward ? container.NextSibling : container.PreviousSibling;
                container = container.Parent;
                continue;
            }

            if (IsText(cur))
            {
                string d = cur.Data;
                if (d.Length == 0)
                {
                    cur = forward ? cur.NextSibling : cur.PreviousSibling;
                    continue;
                }

                if (forward)
                {
                    return new DomPoint(cur, crossed ? 0 : GraphemeLength(d, 0));
                }

                return new DomPoint(cur, crossed ? d.Length : PreviousBoundary(d, d.Length));
            }

            if (!IsElement(cur))
            {
                cur = forward ? cur.NextSibling : cur.PreviousSibling;
                continue;
            }

            if (IsBr(cur))
            {
                if (IsTrailingBr(cur))
                {
                    if (crossed)
                    {
                        // An empty line: its only content is the break that holds it open.
                        return new DomPoint(container, 0);
                    }

                    cur = forward ? cur.NextSibling : cur.PreviousSibling;
                    continue;
                }

                int bi = IndexOf(cur);
                return new DomPoint(container, forward ? (crossed ? bi : bi + 1) : bi);
            }

            if (IsAtomic(cur))
            {
                int ai = IndexOf(cur);
                return new DomPoint(container, forward ? (crossed ? ai : ai + 1) : (crossed ? ai + 1 : ai));
            }

            MutableNode child = forward ? cur.FirstChild : cur.LastChild;
            if (child.IsNull)
            {
                if (IsBlock(cur))
                {
                    return new DomPoint(cur, 0);
                }

                cur = forward ? cur.NextSibling : cur.PreviousSibling;
                continue;
            }

            crossed |= IsBlock(cur);
            container = cur;
            cur = child;
        }

        return p;
    }

    /// <summary>A word step (Ctrl+arrow): whitespace, then a run of letters and digits or of other characters, inside one text node; at a node's edge a plain step.</summary>
    public DomPoint StepWord(DomPoint p, bool forward)
    {
        if (!IsText(p.Node))
        {
            return Step(p, forward);
        }

        string d = p.Node.Data;
        int i = p.Offset;
        if (forward)
        {
            if (i >= d.Length)
            {
                return Step(p, true);
            }

            while (i < d.Length && char.IsWhiteSpace(d[i]))
            {
                i++;
            }

            if (i < d.Length)
            {
                bool word = IsWordChar(d[i]);
                while (i < d.Length && !char.IsWhiteSpace(d[i]) && IsWordChar(d[i]) == word)
                {
                    i++;
                }
            }

            return new DomPoint(p.Node, i);
        }

        if (i <= 0)
        {
            return Step(p, false);
        }

        while (i > 0 && char.IsWhiteSpace(d[i - 1]))
        {
            i--;
        }

        if (i > 0)
        {
            bool word = IsWordChar(d[i - 1]);
            while (i > 0 && !char.IsWhiteSpace(d[i - 1]) && IsWordChar(d[i - 1]) == word)
            {
                i--;
            }
        }

        return new DomPoint(p.Node, i);
    }

    private static bool IsWordChar(char c) => char.IsLetterOrDigit(c) || c == '_';

    /// <summary>The start and end of the word (or of the run of spaces or symbols) around an offset in a text node.</summary>
    public static void WordAt(string d, int offset, out int start, out int end)
    {
        offset = Math.Clamp(offset, 0, d.Length);
        if (d.Length == 0)
        {
            start = end = 0;
            return;
        }

        int at = offset < d.Length ? offset : offset - 1;
        char c = d[at];
        int kind = char.IsWhiteSpace(c) ? 0 : IsWordChar(c) ? 1 : 2;
        static int Kind(char x) => char.IsWhiteSpace(x) ? 0 : IsWordChar(x) ? 1 : 2;
        start = at;
        while (start > 0 && Kind(d[start - 1]) == kind)
        {
            start--;
        }

        end = at + 1;
        while (end < d.Length && Kind(d[end]) == kind)
        {
            end++;
        }
    }

    private static int GraphemeLength(string s, int at) => Math.Max(1, StringInfo.GetNextTextElementLength(s.AsSpan(at)));

    private static int PreviousBoundary(string s, int offset)
    {
        int i = 0, last = 0;
        while (i < offset)
        {
            last = i;
            i += GraphemeLength(s, i);
        }

        return i == offset ? last : Math.Max(0, i - GraphemeLength(s, last));
    }

    // ------------------------------------------------------------------ inserting

    /// <summary>
    /// Inserts text at a point (replacing nothing) and returns the point after it. Where HTML would collapse a typed space (after another space,
    /// at the start or at the end of a block) a no-break space goes in, and a no-break space left before a letter becomes a plain one again.
    /// </summary>
    public DomPoint InsertText(DomPoint p, string text, bool raw = false)
    {
        if (text.Length == 0)
        {
            return p;
        }

        MutableNode node = p.Node;
        int offset = p.Offset;
        if (!IsText(node))
        {
            MutableNode prev = offset > 0 ? ChildAt(node, offset - 1) : default;
            MutableNode next = ChildAt(node, offset);
            if (!prev.IsNull && IsText(prev))
            {
                node = prev;
                offset = prev.Data.Length;
            }
            else if (!next.IsNull && IsText(next))
            {
                node = next;
                offset = 0;
            }
            else
            {
                // A line that holds only its placeholder break gives the break up to the text.
                if (ChildCount(node) == 1 && IsBr(node.FirstChild) && offset <= 1)
                {
                    node.RemoveChild(node.FirstChild);
                    next = default;
                }

                MutableNode made = _doc.CreateTextNode(string.Empty);
                node.InsertBefore(made, next);
                node = made;
                offset = 0;
            }
        }

        if (!raw)
        {
            text = Spaced(node, offset, text);
        }

        node.InsertData(offset, text);
        int end = offset + text.Length;
        if (!raw && !text.AsSpan().ContainsAny(' ', '\u00A0') && offset > 0 && !_preservesSpaces(node.Parent.IsNull ? node : node.Parent))
        {
            Rebalance(node, offset - 1);
        }

        return new DomPoint(node, end);
    }

    private string Spaced(MutableNode node, int offset, string text)
    {
        if (_preservesSpaces(node.Parent.IsNull ? node : node.Parent) || text.IndexOf(' ') < 0)
        {
            return text;
        }

        string d = node.Data;
        char[] chars = text.ToCharArray();
        for (int i = 0; i < chars.Length; i++)
        {
            if (chars[i] != ' ')
            {
                continue;
            }

            char before = i > 0 ? chars[i - 1] : (offset > 0 ? d[offset - 1] : '\n');
            bool atEnd = i == chars.Length - 1 && offset >= d.Length;
            if (before is ' ' or '\n' || atEnd)
            {
                chars[i] = '\u00A0';
            }
        }

        return new string(chars);
    }

    // A no-break space between two non-space characters reads the same as a plain space and is what pasting or exporting wants.
    private static void Rebalance(MutableNode node, int index)
    {
        string d = node.Data;
        if (index < 0 || index >= d.Length - 1 || d[index] != '\u00A0')
        {
            return;
        }

        if ((index == 0 || d[index - 1] is not (' ' or '\u00A0')) && d[index + 1] is not (' ' or '\u00A0') && index > 0)
        {
            node.ReplaceData(index, 1, " ");
        }
    }

    /// <summary>Inserts a line break element (or, in plain text, a line feed) and returns the point after it.</summary>
    public DomPoint InsertLineBreak(DomPoint p)
    {
        if (Plain)
        {
            return InsertText(p, "\n");
        }

        DomPoint at = SplitText(p);
        MutableNode br = _doc.CreateElement("br");
        MutableNode parent = at.Node;
        parent.InsertBefore(br, ChildAt(parent, at.Offset));
        if (IsTrailingBr(br))
        {
            // The last break of a block shows no new line, so a second one holds the line the caret moves to.
            parent.InsertBefore(_doc.CreateElement("br"), br.NextSibling);
        }

        return new DomPoint(parent, IndexOf(br) + 1);
    }

    // Splits the text node at a point so that the point is between children.
    private static DomPoint SplitText(DomPoint p)
    {
        if (!IsText(p.Node))
        {
            return p;
        }

        MutableNode t = p.Node;
        int len = t.Data.Length;
        MutableNode parent = t.Parent;
        if (p.Offset <= 0)
        {
            return new DomPoint(parent, IndexOf(t));
        }

        if (p.Offset >= len)
        {
            return new DomPoint(parent, IndexOf(t) + 1);
        }

        MutableNode tail = t.SplitText(p.Offset);
        return new DomPoint(parent, IndexOf(tail));
    }

    /// <summary>
    /// Splits the block at a point in two (Enter): the content after the point moves to a new block after the first. Content directly in the host
    /// moves to a new <c>div</c>. Returns the start of the new block.
    /// </summary>
    public DomPoint InsertParagraph(DomPoint p)
    {
        if (Plain)
        {
            return InsertLineBreak(p);
        }

        MutableNode block = BlockOf(p.Node);
        DomPoint pos = SplitText(p);
        // Split the inline elements between the point and the block.
        int guard = 0;
        while (!pos.Node.Equals(block) && guard++ < MaxSteps)
        {
            MutableNode el = pos.Node;
            MutableNode parent = el.Parent;
            if (parent.IsNull)
            {
                return p;
            }

            int count = ChildCount(el);
            if (pos.Offset <= 0)
            {
                pos = new DomPoint(parent, IndexOf(el));
            }
            else if (pos.Offset >= count)
            {
                pos = new DomPoint(parent, IndexOf(el) + 1);
            }
            else
            {
                MutableNode clone = el.CloneNode(false);
                MutableNode move = ChildAt(el, pos.Offset);
                while (!move.IsNull)
                {
                    MutableNode next = move.NextSibling;
                    clone.AppendChild(move);
                    move = next;
                }

                parent.InsertBefore(clone, el.NextSibling);
                pos = new DomPoint(parent, IndexOf(clone));
            }
        }

        MutableNode made;
        if (block.Equals(Host))
        {
            made = _doc.CreateElement("div");
        }
        else
        {
            made = block.CloneNode(false);
            made.RemoveAttribute("id");
        }

        MutableNode m = ChildAt(block, pos.Offset);
        while (!m.IsNull)
        {
            MutableNode next = m.NextSibling;
            made.AppendChild(m);
            m = next;
        }

        if (block.Equals(Host))
        {
            block.AppendChild(made);
        }
        else
        {
            block.Parent.InsertBefore(made, block.NextSibling);
            EnsurePlaceholder(block);
        }

        EnsurePlaceholder(made);
        return Canonical(new DomPoint(made, 0));
    }

    // A block with nothing in it shows no line; a break keeps one open.
    private void EnsurePlaceholder(MutableNode block)
    {
        if (block.IsNull || !IsElement(block) || HasContent(block))
        {
            return;
        }

        block.AppendChild(_doc.CreateElement("br"));
    }

    private static bool HasContent(MutableNode n)
    {
        for (MutableNode c = n.FirstChild; !c.IsNull; c = c.NextSibling)
        {
            if (IsText(c))
            {
                if (c.Data.Length > 0)
                {
                    return true;
                }
            }
            else if (IsElement(c) && (IsBr(c) || IsAtomic(c) || HasContent(c)))
            {
                return true;
            }
        }

        return false;
    }

    // ------------------------------------------------------------------ deleting

    /// <summary>
    /// Deletes the range from <paramref name="a"/> to <paramref name="b"/> (document order). When it joins two blocks, the rest of the second
    /// moves into the first. Returns the point where the caret goes.
    /// </summary>
    public DomPoint DeleteRange(DomPoint a, DomPoint b)
    {
        if (a.Node.Equals(b.Node))
        {
            if (IsText(a.Node))
            {
                if (b.Offset > a.Offset)
                {
                    a.Node.DeleteData(a.Offset, b.Offset - a.Offset);
                }
            }
            else
            {
                MutableNode c = ChildAt(a.Node, a.Offset);
                for (int i = a.Offset; i < b.Offset && !c.IsNull; i++)
                {
                    MutableNode next = c.NextSibling;
                    a.Node.RemoveChild(c);
                    c = next;
                }
            }

            return Settle(a, default);
        }

        MutableNode common = CommonAncestor(a.Node, b.Node);
        if (common.IsNull)
        {
            return a;
        }

        MutableNode blockA = BlockOf(a.Node), blockB = BlockOf(b.Node);
        MutableNode ta = TopChild(common, a.Node), tb = TopChild(common, b.Node);
        MutableNode first = !ta.IsNull ? ta.NextSibling : ChildAt(common, a.Offset);
        MutableNode stop = !tb.IsNull ? tb : ChildAt(common, b.Offset);

        if (!ta.IsNull)
        {
            TrimAfter(a);
            for (MutableNode x = a.Node; !x.Equals(ta); x = x.Parent)
            {
                RemoveSiblings(x, following: true);
            }
        }

        if (!tb.IsNull)
        {
            TrimBefore(b);
            for (MutableNode x = b.Node; !x.Equals(tb); x = x.Parent)
            {
                RemoveSiblings(x, following: false);
            }
        }

        for (MutableNode n = first; !n.IsNull && !n.Equals(stop);)
        {
            MutableNode next = n.NextSibling;
            common.RemoveChild(n);
            n = next;
        }

        bool merge = !blockA.Equals(blockB) && !blockB.Equals(Host) && !IsInclusiveAncestor(blockB, blockA)
            && IsInclusiveAncestor(Host, blockB) && !blockB.Parent.IsNull;
        if (merge)
        {
            MutableNode move = blockB.FirstChild;
            while (!move.IsNull)
            {
                MutableNode next = move.NextSibling;
                blockA.AppendChild(move);
                move = next;
            }

            MutableNode up = blockB;
            while (!up.IsNull && !up.Equals(Host) && !up.Equals(blockA) && !HasContentOrChildren(up) && !up.Parent.IsNull)
            {
                MutableNode parent = up.Parent;
                parent.RemoveChild(up);
                up = parent;
            }
        }

        // An empty text node left where the range ended goes away.
        if (IsText(b.Node) && b.Node.Data.Length == 0 && !b.Node.Parent.IsNull && !b.Node.Equals(a.Node))
        {
            b.Node.Parent.RemoveChild(b.Node);
        }

        if (!blockA.IsNull)
        {
            EnsurePlaceholder(blockA);
        }

        return Settle(a, blockA);
    }

    private static bool HasContentOrChildren(MutableNode n) => !n.FirstChild.IsNull;

    private static void TrimAfter(DomPoint a)
    {
        if (IsText(a.Node))
        {
            int len = a.Node.Data.Length;
            if (a.Offset < len)
            {
                a.Node.DeleteData(a.Offset, len - a.Offset);
            }

            return;
        }

        MutableNode c = ChildAt(a.Node, a.Offset);
        while (!c.IsNull)
        {
            MutableNode next = c.NextSibling;
            a.Node.RemoveChild(c);
            c = next;
        }
    }

    private static void TrimBefore(DomPoint b)
    {
        if (IsText(b.Node))
        {
            if (b.Offset > 0)
            {
                b.Node.DeleteData(0, b.Offset);
            }

            return;
        }

        MutableNode c = b.Node.FirstChild;
        for (int i = 0; i < b.Offset && !c.IsNull; i++)
        {
            MutableNode next = c.NextSibling;
            b.Node.RemoveChild(c);
            c = next;
        }
    }

    private static void RemoveSiblings(MutableNode n, bool following)
    {
        MutableNode parent = n.Parent;
        MutableNode s = following ? n.NextSibling : n.PreviousSibling;
        while (!s.IsNull)
        {
            MutableNode next = following ? s.NextSibling : s.PreviousSibling;
            parent.RemoveChild(s);
            s = next;
        }
    }

    // After a deletion: an emptied text node is dropped and the caret sits beside the text next to it.
    private DomPoint Settle(DomPoint a, MutableNode block)
    {
        DomPoint p = a;
        if (IsText(p.Node) && p.Node.Data.Length == 0 && !p.Node.Parent.IsNull)
        {
            MutableNode parent = p.Node.Parent;
            int idx = IndexOf(p.Node);
            parent.RemoveChild(p.Node);
            p = new DomPoint(parent, idx);
            EnsurePlaceholder(BlockOf(parent));
        }

        EnsurePlaceholder(BlockOf(p.Node));
        return Canonical(p);
    }
}
