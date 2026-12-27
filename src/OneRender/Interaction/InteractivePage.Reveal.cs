using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;

namespace OneRender.Interaction;

// The "ancestor revealing" step of hidden=until-found (HTML rendering §15.3.3, called by find-in-page matches and fragment navigation):
// the `beforematch` event, then the attribute goes, so the content shows.
public sealed partial class InteractivePage
{
    /// <summary>
    /// Reveals what hides an element that a find-in-page match or a URL fragment points at (HTML "ancestor revealing algorithm"), from the
    /// target outward: a <c>hidden="until-found"</c> ancestor (the element included) gets a <c>beforematch</c> event (it bubbles, cannot be
    /// canceled) and loses its <c>hidden</c> attribute; a closed <c>details</c> ancestor, unless the element is in its <c>summary</c>, gets the
    /// <c>open</c> attribute. It stops at an ancestor that a listener has meanwhile taken out of the document, or that is no longer
    /// hidden until found (or has been opened). Listeners may change the document. A host calls this before it scrolls to a match; navigating
    /// to a fragment inside a nested frame does it itself.
    /// </summary>
    /// <param name="element">The element the match or fragment names, or a node inside it.</param>
    /// <param name="cancellationToken">Cancels the restyle and relayout.</param>
    /// <returns>True when something was revealed.</returns>
    /// <exception cref="ArgumentException">The element belongs to another document.</exception>
    /// <exception cref="OperationCanceledException">Cancelled.</exception>
    public bool RevealHiddenUntilFound(Node element, CancellationToken cancellationToken = default) => Reveal(element, cancellationToken, out _);

    // fired says that an event was dispatched or an attribute changed, so that nodes taken before the call may be of an older document.
    private bool Reveal(Node element, CancellationToken cancellationToken, out bool fired)
    {
        fired = false;
        if (element.IsNull)
        {
            return false;
        }

        CheckOwnElement(element.IsElement ? element : element.Parent);

        // A listener's changes, and our own, replace the document the nodes belong to; what is to be revealed is followed through the
        // mutable document, which keeps its nodes.
        var ancestors = new List<(Node Node, MutableNode Key, bool Details)>();
        void Add(Node node, bool details) =>
            ancestors.Add((node, _mutable is not null && ReferenceEquals(node.Document, _snap!.Document) ? _snap.ToMutable(node) : default, details));

        Node child = element;
        for (Node a = element; !a.IsNull && a.IsElement || a.Equals(element); child = a, a = a.Parent)
        {
            if (a.IsElement && string.Equals(a.GetAttribute("hidden"), "until-found", StringComparison.OrdinalIgnoreCase))
            {
                Add(a, details: false);
            }

            if (!a.Equals(element) && FocusRules.IsHtml(a, "details") && !FocusRules.HasAttribute(a, "open") && !IsSummaryOf(child, a))
            {
                Add(a, details: true);
            }
        }

        bool any = false;
        foreach ((Node node, MutableNode key, bool details) in ancestors)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Node now = Connected(node, key);
            if (now.IsNull)
            {
                break;
            }

            if (details)
            {
                if (GetAttributeNow(now, "open") is not null)
                {
                    break;
                }

                SetAttribute(now, "open", string.Empty, cancellationToken);
                any = fired = true;

                // HTML "toggle": details fires toggle (not bubbling) when its open attribute changes; here it is fired at once.
                Node opened = Connected(node, key);
                if (!opened.IsNull)
                {
                    _events.Dispatch(new ToggleEvent("toggle", "closed", "open"), TargetOf(opened));
                }

                continue;
            }

            if (!IsUntilFound(now))
            {
                break;
            }

            fired = true;
            _events.Dispatch(new DomEvent("beforematch", bubbles: true), TargetOf(now));
            now = Connected(node, key);
            if (now.IsNull || !IsUntilFound(now))
            {
                break;
            }

            RemoveAttribute(now, "hidden", cancellationToken);
            any = true;
        }

        return any;
    }

    private bool IsUntilFound(Node element) => string.Equals(GetAttributeNow(element, "hidden"), "until-found", StringComparison.OrdinalIgnoreCase);

    // The node as the page now has it, after showing any edits still pending; the null node when it has left the document.
    private Node Connected(Node node, MutableNode key)
    {
        FlushPending();
        if (!key.IsNull)
        {
            return SnapNode(key);
        }

        return ReferenceEquals(node.Document, _page.Document) ? node : default;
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
