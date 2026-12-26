using OneRender.Style;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Css;
using RecursiveAI.OneHtml.Mutation;

namespace OneRender.Interaction;

// Container queries answer from laid-out sizes (CSS Conditional 5 sections 5 and 6). The sizes of the last layout still hold after a change
// that moves no box, so the cascade made with them is the one a whole flush would make. This file says which changes those are. It does not
// try to work out which boxes a change that moves some could leave alone: a scroll bar coming or going, a float, or an ancestor sized by its
// content can carry a change far from where it was made, so everything not known to be harmless lays out.
public sealed partial class InteractivePage
{
    // Properties whose value moves no box and changes no box's size or scrollable overflow. Anything not named here is taken to matter.
    private static readonly HashSet<string> s_movesNoBox = new(StringComparer.Ordinal)
    {
        "color", "opacity", "z-index", "visibility", "cursor", "caret-color", "accent-color", "pointer-events", "user-select", "scrollbar-color",
        "background-attachment", "background-clip", "background-color", "background-image", "background-origin", "background-position",
        "background-position-x", "background-position-y", "background-repeat", "background-size",
        "border-top-color", "border-right-color", "border-bottom-color", "border-left-color",
        "border-block-start-color", "border-block-end-color", "border-inline-start-color", "border-inline-end-color",
        "border-top-left-radius", "border-top-right-radius", "border-bottom-right-radius", "border-bottom-left-radius",
        "border-start-start-radius", "border-start-end-radius", "border-end-start-radius", "border-end-end-radius",
        "outline-color", "outline-style", "outline-width", "outline-offset", "box-shadow", "text-shadow",
        "text-decoration-color", "text-decoration-line", "text-decoration-style", "text-decoration-thickness", "text-underline-offset",
        "text-underline-position", "fill", "stroke",
        "transition-behavior", "transition-delay", "transition-duration", "transition-property", "transition-timing-function",
    };

    // The insets, which move nothing on a box that is not positioned (CSS Position 3 section 3).
    private static readonly HashSet<string> s_insets = new(StringComparer.Ordinal)
    {
        "top", "right", "bottom", "left", "inset-block-start", "inset-block-end", "inset-inline-start", "inset-inline-end",
    };

    private static (string Name, int Id)[]? s_layoutProperties;

    private static readonly PseudoElementKind[] s_pseudoKinds = Enum.GetValues<PseudoElementKind>();

    private static (string Name, int Id)[] LayoutProperties()
    {
        if (s_layoutProperties is { } made)
        {
            return made;
        }

        var list = new List<(string, int)>();
        foreach (PropertyInfo info in PropertyTable.All)
        {
            if (!info.IsShorthand && !s_movesNoBox.Contains(info.Name) && PropertyTable.IdOf(info.Name) is var id and >= 0)
            {
                list.Add((info.Name, id));
            }
        }

        return s_layoutProperties = [.. list];
    }

    // Whether laying the document out again after the step's changes would give every box the place and size it has now.
    private bool MovesNoBox(StyleStep step)
    {
        WorkingSnapshot from = step.PageSnapshot, to = step.To;
        DocumentChanges changes = step.Changes;
        if (changes.IsApproximate || changes.ShadowRootsAttached.Count > 0 || changes.SlotsChanged.Count > 0 || changes.AdoptedStyleSheetsChanged.Count > 0)
        {
            return false;
        }

        // The sizes the cascade has must be the ones on the page: an animation can have moved a container since they were measured.
        _page.MeasureContainers();
        if (!_page.ContainersMatch(step.PageView.Context.ContainerSizes) || SheetsReachLayout(step.PageView, step.Styles))
        {
            return false;
        }

        foreach (InsertedNode c in changes.Inserted)
        {
            if (!to.Contains(c.Node))
            {
                continue;
            }

            Node node = to.ToNode(c.Node);
            if (node.Kind != NodeKind.Comment && (ChoosesAResource(node) || !Unrendered(step.Styles, node)))
            {
                return false;
            }
        }

        foreach (RemovedNode c in changes.Removed)
        {
            if (!from.Contains(c.Node))
            {
                continue;
            }

            Node node = from.ToNode(c.Node);
            if (node.Kind != NodeKind.Comment && (ChoosesAResource(node) || !Unrendered(step.PageView, node)))
            {
                return false;
            }
        }

        foreach (MovedNode c in changes.Moved)
        {
            if (!from.Contains(c.Node) || !to.Contains(c.Node))
            {
                return false;
            }

            Node was = from.ToNode(c.Node), now = to.ToNode(c.Node);
            if (ChoosesAResource(was) || ChoosesAResource(now) || !Unrendered(step.PageView, was) || !Unrendered(step.Styles, now))
            {
                return false;
            }
        }

        foreach (TextChange c in changes.Text)
        {
            if (!from.Contains(c.Node) || !to.Contains(c.Node))
            {
                continue;
            }

            Node was = from.ToNode(c.Node), now = to.ToNode(c.Node);
            if (now.Kind != NodeKind.Comment && (ChoosesAResource(now) || !Unrendered(step.PageView, was) || !Unrendered(step.Styles, now)))
            {
                return false;
            }
        }

        foreach (AttributeChange c in changes.Attributes)
        {
            if (!from.Contains(c.Element) || !to.Contains(c.Element))
            {
                continue;
            }

            Node was = from.ToNode(c.Element), now = to.ToNode(c.Element);
            if (ChoosesAResource(now))
            {
                return false;
            }

            if (Unrendered(step.PageView, was) && Unrendered(step.Styles, now))
            {
                continue;
            }

            // Generated text can quote an attribute (CSS Values 5 section 7, attr()) with no change to any style.
            if (QuotesAttributes(step.PageView, was) || QuotesAttributes(step.Styles, now))
            {
                return false;
            }

            foreach (var delta in c.Deltas)
            {
                if (!HtmlPage.AttributeMovesNoBox(now, delta.LocalName))
                {
                    return false;
                }
            }
        }

        // Running effects read transition declarations and custom properties again at the next flush.
        bool moving = _page.Motion is { HasLiveEffects: true } or { HasPendingWork: true };
        Document doc = to.Document;
        if (step.Full)
        {
            for (int i = 0; i < doc.NodeCount; i++)
            {
                Node n = doc.GetNode(i);
                if (n.IsElement && !KeepsItsPlace(step, n, moving))
                {
                    return false;
                }
            }

            return true;
        }

        foreach (int i in step.Restyled)
        {
            if (!KeepsItsPlace(step, doc.GetNode(i), moving))
            {
                return false;
            }
        }

        if (step.PseudoMayDiffer is { } others)
        {
            foreach (int i in others)
            {
                if (!KeepsItsPlace(step, doc.GetNode(i), moving))
                {
                    return false;
                }
            }
        }

        return true;
    }

    // Whether the styles of the element and its pseudo-elements leave every box where it is.
    private static bool KeepsItsPlace(StyleStep step, Node now, bool moving)
    {
        MutableNode m = step.To.ToMutable(now);
        // A new element is answered for with the insertion that brought it.
        if (!step.PageSnapshot.Contains(m))
        {
            return true;
        }

        Node was = step.PageSnapshot.ToNode(m);
        ComputedStyle? a = step.PageView.GetStyle(was), b = step.Styles.GetStyle(now);
        if (Unrendered(step.PageView, was) && Unrendered(step.Styles, now))
        {
            return true;
        }

        if (a is null || b is null || !SamePlace(a, b, moving))
        {
            return false;
        }

        foreach (PseudoElementKind kind in s_pseudoKinds)
        {
            ComputedStyle? p = step.PageView.GetPseudoStyle(was, kind), q = step.Styles.GetPseudoStyle(now, kind);
            if (p is null ? q is not null : q is null || !SamePlace(p, q, moving))
            {
                return false;
            }
        }

        return true;
    }

    private static bool SamePlace(ComputedStyle a, ComputedStyle b, bool moving)
    {
        if (ReferenceEquals(a, b) || a.ValueEquals(b))
        {
            return true;
        }

        bool positioned = a.GetPropertyValue("position") != "static" || b.GetPropertyValue("position") != "static";
        foreach ((string name, int id) in LayoutProperties())
        {
            if (!ReferenceEquals(a.GetValue(id), b.GetValue(id)) && (positioned || !s_insets.Contains(name))
                && !string.Equals(a.GetPropertyValue(name), b.GetPropertyValue(name), StringComparison.Ordinal))
            {
                return false;
            }
        }

        // A collapsed table row or column takes no room (CSS 2 section 17.5.5).
        string v = a.GetPropertyValue("visibility"), w = b.GetPropertyValue("visibility");
        if (v != w && (v == "collapse" || w == "collapse"))
        {
            return false;
        }

        return !moving || (a.GetPropertyValue("transition-property") == b.GetPropertyValue("transition-property")
            && a.GetPropertyValue("transition-duration") == b.GetPropertyValue("transition-duration")
            && a.GetPropertyValue("transition-delay") == b.GetPropertyValue("transition-delay")
            && SameCustomProperties(a, b));
    }

    private static bool SameCustomProperties(ComputedStyle a, ComputedStyle b)
    {
        var p = a.CustomProperties;
        var q = b.CustomProperties;
        if (ReferenceEquals(p, q))
        {
            return true;
        }

        if (p.Count != q.Count)
        {
            return false;
        }

        foreach ((string name, string value) in p)
        {
            if (!q.TryGetValue(name, out string? other) || other != value)
            {
                return false;
            }
        }

        return true;
    }

    // Whether the node takes no box: it or an element around it is display: none. A node the flat tree does not hold counts as rendered.
    private static bool Unrendered(DocumentStyles styles, Node node)
    {
        for (Node n = node; !n.IsNull; n = n.FlatParent)
        {
            if (n.IsElement && styles.GetStyle(n)?.GetPropertyValue("display") == "none")
            {
                return true;
            }
        }

        return false;
    }

    // Elements that change what something else shows although they take no box themselves: the sources of pictures and media, the choices of
    // a select, the summary a details would otherwise make up, the document's base address.
    private static bool ChoosesAResource(Node node)
    {
        for (Node n = node; !n.IsNull; n = n.Parent)
        {
            if (n.IsElement && n.LocalName is "summary" or "source" or "picture" or "video" or "audio" or "object" or "select" or "optgroup" or "option" or "base")
            {
                return true;
            }
        }

        return false;
    }

    private static bool QuotesAttributes(DocumentStyles styles, Node element)
    {
        static bool Quotes(ComputedStyle? s) => s is not null && s.GetPropertyValue("content").Contains("attr(", StringComparison.OrdinalIgnoreCase);

        return Quotes(styles.GetStyle(element)) || Quotes(styles.GetPseudoStyle(element, PseudoElementKind.Before))
            || Quotes(styles.GetPseudoStyle(element, PseudoElementKind.After)) || Quotes(styles.GetPseudoStyle(element, PseudoElementKind.Marker));
    }

    // Whether a sheet that came or went holds a rule that reaches layout without showing in any element's style.
    private static bool SheetsReachLayout(DocumentStyles before, DocumentStyles after)
    {
        if (ReferenceEquals(before.Sheets, after.Sheets))
        {
            return false;
        }

        return Holds(before, after) || Holds(after, before);

        static bool Holds(DocumentStyles of, DocumentStyles other)
        {
            var kept = new HashSet<Stylesheet>(ReferenceEqualityComparer.Instance);
            foreach (StyleSheetInfo info in other.Sheets)
            {
                kept.Add(info.Sheet);
            }

            foreach (StyleSheetInfo info in of.Sheets)
            {
                Stylesheet s = info.Sheet;
                if (!kept.Contains(s) && (info.IsImport || s.Mentions("@import") || s.Mentions("@font-face") || s.Mentions("@font-feature-values")
                    || s.Mentions("@counter-style") || s.Mentions("@keyframes") || s.Mentions("@position-try") || s.Mentions("@page")
                    || s.Mentions("-webkit-scrollbar")))
                {
                    return true;
                }
            }

            return false;
        }
    }
}
