using RecursiveAI.OneHtml;

namespace OneRender.Interaction;

// The "ancestor revealing" step of hidden=until-found (HTML rendering §15.3.3, called by find-in-page matches and fragment navigation):
// the `beforematch` event, then the attribute goes, so the content shows.
public sealed partial class InteractivePage
{
    /// <summary>
    /// Reveals what <c>hidden="until-found"</c> hides around an element that a find-in-page match or a URL fragment points at: for each such
    /// ancestor, nearest first, a <c>beforematch</c> event (it bubbles, cannot be canceled) is fired at it and its <c>hidden</c> attribute is
    /// removed. A host calls this before it scrolls to a match; navigating to a fragment inside a nested frame does it itself.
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
        var hidden = new List<Node>();
        for (Node a = element; !a.IsNull && a.IsElement; a = a.Parent)
        {
            if (string.Equals(a.GetAttribute("hidden"), "until-found", StringComparison.OrdinalIgnoreCase))
            {
                hidden.Add(a);
            }
        }

        bool any = false;
        foreach (Node h in hidden)
        {
            Node now = Renode(h);
            if (now.IsNull || !string.Equals(GetAttributeNow(now, "hidden"), "until-found", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            _events.Dispatch(new DomEvent("beforematch", bubbles: true), EventTarget.Of(now));
            Node after = Renode(now);
            if (!after.IsNull)
            {
                RemoveAttribute(after, "hidden", cancellationToken);
                any = true;
            }
        }

        return any;
    }

    private string? GetAttributeNow(Node element, string name) =>
        _mutable is not null ? _snap!.ToMutable(element).GetAttribute(name) : Snapshot.GetNode(element.Index).GetAttribute(name);
}
