using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;

namespace OneRender.Interaction;

// The "ancestor revealing" step of hidden=until-found (HTML rendering §15.3.3, called by find-in-page matches and fragment navigation):
// the `beforematch` event, then the attribute goes, so the content shows.
public sealed partial class InteractivePage
{
    /// <summary>
    /// Reveals what hides an element that a find-in-page match or a URL fragment points at (HTML "ancestor revealing algorithm"), from the
    /// outermost ancestor in: a <c>hidden="until-found"</c> ancestor gets a <c>beforematch</c> event (it bubbles, cannot be canceled) and
    /// loses its <c>hidden</c> attribute; a closed <c>details</c> ancestor, unless the element is in its <c>summary</c>, gets the
    /// <c>open</c> attribute. A host calls this before it scrolls to a match; navigating to a fragment inside a nested frame does it itself.
    /// </summary>
    /// <param name="element">The element the match or fragment names, or a node inside it.</param>
    /// <param name="cancellationToken">Cancels the restyle and relayout.</param>
    /// <returns>True when something was revealed.</returns>
    /// <exception cref="ArgumentException">The element belongs to another document.</exception>
    /// <exception cref="OperationCanceledException">Cancelled.</exception>
    public bool RevealHiddenUntilFound(Node element, CancellationToken cancellationToken = default)
    {
        if (element.IsNull)
        {
            return false;
        }

        CheckOwnElement(element.IsElement ? element : element.Parent);
        var ancestors = new List<Node>();
        Node child = element;
        for (Node a = element.IsElement ? element : element.Parent; !a.IsNull && a.IsElement; child = a, a = a.Parent)
        {
            bool untilFound = string.Equals(a.GetAttribute("hidden"), "until-found", StringComparison.OrdinalIgnoreCase);
            if (untilFound || (FocusRules.IsHtml(a, "details") && !FocusRules.HasAttribute(a, "open") && !IsSummaryOf(child, a)))
            {
                ancestors.Add(a);
            }
        }

        bool any = false;
        for (int i = ancestors.Count - 1; i >= 0; i--)
        {
            Node now = Renode(ancestors[i]);
            if (now.IsNull)
            {
                continue;
            }

            if (string.Equals(GetAttributeNow(now, "hidden"), "until-found", StringComparison.OrdinalIgnoreCase))
            {
                _events.Dispatch(new DomEvent("beforematch", bubbles: true), TargetOf(now));
                now = Renode(now);
                if (!now.IsNull)
                {
                    RemoveAttribute(now, "hidden", cancellationToken);
                    any = true;
                }
            }

            now = Renode(ancestors[i]);
            if (!now.IsNull && FocusRules.IsHtml(now, "details") && GetAttributeNow(now, "open") is null)
            {
                SetAttribute(now, "open", string.Empty, cancellationToken);
                any = true;

                // HTML "toggle": details fires toggle (not bubbling) when its open attribute changes; here it is fired at once.
                Node opened = Renode(ancestors[i]);
                if (!opened.IsNull)
                {
                    _events.Dispatch(new ToggleEvent("toggle", "closed", "open"), TargetOf(opened));
                }
            }
        }

        return any;
    }

    // Whether the child is the summary a details element shows in its closed state (its first summary child).
    private static bool IsSummaryOf(Node child, Node details)
    {
        for (Node c = details.FirstChild; !c.IsNull; c = c.NextSibling)
        {
            if (c.IsElement && FocusRules.IsHtml(c, "summary"))
            {
                return c.Equals(child);
            }
        }

        return false;
    }

    private string? GetAttributeNow(Node element, string name)
    {
        if (_mutable is not null)
        {
            MutableNode m = _snap!.ToMutable(element);
            return m.HasAttribute(name) ? m.GetAttribute(name) : null;
        }

        Node live = Snapshot.GetNode(element.Index);
        return live.HasAttribute(name) ? live.GetAttribute(name) : null;
    }
}
