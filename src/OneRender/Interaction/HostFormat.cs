using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;

namespace OneRender.Interaction;

/// <summary>The character formats an editing host applies (Input Events Level 2 §5.1.2, <c>formatBold</c> and its siblings).</summary>
public enum TextFormat : byte
{
    /// <summary><c>formatBold</c>: <c>b</c>.</summary>
    Bold,

    /// <summary><c>formatItalic</c>: <c>i</c>.</summary>
    Italic,

    /// <summary><c>formatUnderline</c>: <c>u</c>.</summary>
    Underline,

    /// <summary><c>formatStrikeThrough</c>: <c>s</c>.</summary>
    StrikeThrough,

    /// <summary><c>formatSuperscript</c>: <c>sup</c>; removes <c>sub</c> from the same text.</summary>
    Superscript,

    /// <summary><c>formatSubscript</c>: <c>sub</c>; removes <c>sup</c> from the same text.</summary>
    Subscript,
}

/// <summary>
/// The markup of the format commands: wrapping the text of a range in <c>b</c>, <c>i</c>, <c>u</c>, <c>s</c>, <c>sup</c> or <c>sub</c>, or
/// taking it out again. Text is wrapped where it stands, inside the inline elements that hold it, so links and spans never split, and a
/// wrapper is merged into the plain element of the same name just before it. Unwrapping splits a matching element around each text node of
/// the range. Both are linear in the size of the range.
/// </summary>
internal static class HostFormat
{
    private const int MaxSteps = 1_000_000;

    public static string InputType(TextFormat f) => f switch
    {
        TextFormat.Bold => "formatBold",
        TextFormat.Italic => "formatItalic",
        TextFormat.Underline => "formatUnderline",
        TextFormat.StrikeThrough => "formatStrikeThrough",
        TextFormat.Superscript => "formatSuperscript",
        _ => "formatSubscript",
    };

    private static string Tag(TextFormat f) => f switch
    {
        TextFormat.Bold => "b",
        TextFormat.Italic => "i",
        TextFormat.Underline => "u",
        TextFormat.StrikeThrough => "s",
        TextFormat.Superscript => "sup",
        _ => "sub",
    };

    // The elements that already give the format: the legacy and the semantic spelling.
    private static bool Matches(TextFormat f, MutableNode e) =>
        e.Kind == NodeKind.Element && e.Namespace == ElementNamespace.Html && f switch
        {
            TextFormat.Bold => e.LocalName is "b" or "strong",
            TextFormat.Italic => e.LocalName is "i" or "em",
            TextFormat.Underline => e.LocalName == "u",
            TextFormat.StrikeThrough => e.LocalName is "s" or "strike" or "del",
            TextFormat.Superscript => e.LocalName == "sup",
            _ => e.LocalName == "sub",
        };

    private static bool IsText(MutableNode n) => n.Kind == NodeKind.Text;

    // The node after a point in tree order: the child it is before, or what follows the container's subtree.
    private static MutableNode NodeAfter(MutableNode container, int offset, MutableNode host)
    {
        MutableNode c = HostDom.ChildAt(container, offset);
        return c.IsNull ? NextAfterSubtree(container, host) : c;
    }

    private static MutableNode NextAfterSubtree(MutableNode n, MutableNode host)
    {
        for (int guard = 0; !n.IsNull && !n.Equals(host) && guard++ < MaxSteps; n = n.Parent)
        {
            if (!n.NextSibling.IsNull)
            {
                return n.NextSibling;
            }
        }

        return default;
    }

    private static MutableNode NextPreorder(MutableNode n, MutableNode host)
    {
        if (!n.FirstChild.IsNull)
        {
            return n.FirstChild;
        }

        return NextAfterSubtree(n, host);
    }

    // A point inside text becomes a point between nodes, splitting the text there.
    private static (MutableNode Container, int Offset) Normalize(MutableNode node, int offset)
    {
        if (!IsText(node))
        {
            return (node, offset);
        }

        MutableNode parent = node.Parent;
        int at = HostDom.IndexOf(node);
        if (offset <= 0)
        {
            return (parent, at);
        }

        if (offset >= node.Data.Length)
        {
            return (parent, at + 1);
        }

        node.SplitText(offset);
        return (parent, at + 1);
    }

    // Text with only structural space (indentation between blocks) takes no format.
    private static bool IsStructuralSpace(MutableNode t, Func<MutableNode, bool> isBlock)
    {
        string d = t.Data;
        for (int i = 0; i < d.Length; i++)
        {
            if (!char.IsWhiteSpace(d[i]))
            {
                return false;
            }
        }

        MutableNode p = t.PreviousSibling, n = t.NextSibling;
        return p.IsNull || n.IsNull || (p.Kind == NodeKind.Element && isBlock(p)) || (n.Kind == NodeKind.Element && isBlock(n));
    }

    private static MutableNode MatchingAncestor(TextFormat f, MutableNode n, MutableNode host)
    {
        int guard = 0;
        for (MutableNode a = n.Parent; !a.IsNull && !a.Equals(host) && guard++ < MaxSteps; a = a.Parent)
        {
            if (Matches(f, a))
            {
                return a;
            }
        }

        return default;
    }

    /// <summary>
    /// Applies the format to the text between two points of the host: removes it when every text node of the range already has it, adds it
    /// otherwise. Returns the first and last text node of the range after the edit (the selection to restore), or false when the range holds no text.
    /// </summary>
    public static bool Apply(MutableDocument doc, MutableNode host, TextFormat format, DomPoint start, DomPoint end, Func<MutableNode, bool> isBlock,
        out MutableNode first, out MutableNode last)
    {
        first = last = default;
        // The end first, and the node that follows it is kept: splitting at the start then moves nothing the walk depends on.
        (MutableNode ec, int eo) = Normalize(end.Node, end.Offset);
        MutableNode stop = NodeAfter(ec, eo, host);
        (MutableNode sc, int so) = Normalize(start.Node, start.Offset);
        MutableNode cur = NodeAfter(sc, so, host);
        var leaves = new List<MutableNode>();
        for (int guard = 0; !cur.IsNull && !cur.Equals(stop) && guard++ < MaxSteps; cur = NextPreorder(cur, host))
        {
            if (IsText(cur) && cur.Data.Length > 0 && !IsStructuralSpace(cur, isBlock))
            {
                leaves.Add(cur);
            }
        }

        if (leaves.Count == 0)
        {
            return false;
        }

        first = leaves[0];
        last = leaves[^1];
        bool all = true;
        foreach (MutableNode l in leaves)
        {
            if (MatchingAncestor(format, l, host).IsNull)
            {
                all = false;
                break;
            }
        }

        if (all)
        {
            for (int i = leaves.Count - 1; i >= 0; i--)
            {
                Unwrap(format, leaves[i], host);
            }

            return true;
        }

        TextFormat? opposite = format == TextFormat.Superscript ? TextFormat.Subscript : format == TextFormat.Subscript ? TextFormat.Superscript : null;
        if (opposite is { } o)
        {
            for (int i = leaves.Count - 1; i >= 0; i--)
            {
                Unwrap(o, leaves[i], host);
            }
        }

        string tag = Tag(format);
        foreach (MutableNode l in leaves)
        {
            if (MatchingAncestor(format, l, host).IsNull)
            {
                Wrap(doc, l, tag, format);
            }
        }

        return true;
    }

    // Puts the text node inside a new element where it stands, or into the plain element of that name right before it. Either way the
    // plain element of the same name right after it joins it, so formatting a run next to formatted text leaves one element, as the
    // editing algorithms do ("wrap" then "canonicalize whitespace and merge adjacent formatting").
    private static void Wrap(MutableDocument doc, MutableNode text, string tag, TextFormat format)
    {
        MutableNode parent = text.Parent;
        MutableNode prev = text.PreviousSibling;
        MutableNode w;
        if (IsPlain(format, prev, tag))
        {
            w = prev;
            w.AppendChild(text);
        }
        else
        {
            w = doc.CreateElement(tag);
            parent.InsertBefore(w, text);
            w.AppendChild(text);
        }

        MutableNode next = w.NextSibling;
        if (IsPlain(format, next, tag))
        {
            while (!next.FirstChild.IsNull)
            {
                w.AppendChild(next.FirstChild);
            }

            parent.RemoveChild(next);
        }
    }

    private static bool IsPlain(TextFormat format, MutableNode e, string tag) =>
        !e.IsNull && Matches(format, e) && e.LocalName == tag && e.AttributeCount == 0;

    // Takes the node out of every matching element above it: each is split into what comes before the node and what follows it.
    private static void Unwrap(TextFormat format, MutableNode node, MutableNode host)
    {
        for (int guard = 0; guard++ < MaxSteps;)
        {
            MutableNode a = MatchingAncestor(format, node, host);
            if (a.IsNull)
            {
                return;
            }

            MutableNode top = node;
            while (!top.Parent.Equals(a))
            {
                top = top.Parent;
            }

            MutableNode after = top.NextSibling;
            MutableNode parent = a.Parent;
            if (!after.IsNull)
            {
                MutableNode tail = a.CloneNode(false);
                while (!after.IsNull)
                {
                    MutableNode next = after.NextSibling;
                    tail.AppendChild(after);
                    after = next;
                }

                parent.InsertBefore(tail, a.NextSibling);
            }

            parent.InsertBefore(top, a.NextSibling);
            if (a.FirstChild.IsNull)
            {
                parent.RemoveChild(a);
            }
        }
    }
}
