using OneRender.Forms;
using OneRender.Style;
using OneRender.Tree;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;

namespace OneRender.Interaction;

// The used value of user-select (CSS UI 4 section 6.1). A host that implements text selection reads it to decide where a selection may start,
// where it must stop and what is left out of it; the engine's own caret, selection and hit testing do not consult it.
public sealed partial class LayoutQueries
{
    /// <summary>
    /// The used value of <c>user-select</c> (CSS UI 4 §6.1) of an element, or of a text node through its parent element. It is the computed value
    /// except for <c>auto</c>, which resolves as the specification says: <c>none</c> on a <c>::before</c> or <c>::after</c>; <c>contain</c> on an editable
    /// element (an editing host, that is an element with <c>contenteditable</c> that is not inside another editable element or the document element
    /// in design mode, or a text field or <c>textarea</c> that is neither disabled nor read-only); otherwise <c>all</c> or <c>none</c> when the parent's used
    /// value is that, and <c>text</c> in every other case. A <c>contain</c> that was written on a non-editable element stays <c>contain</c>.
    /// The first-letter part of a block takes its parent's value, since the property does not apply to it.
    /// </summary>
    /// <param name="element">An element or text node of the page's document.</param>
    /// <returns>
    /// <see cref="UserSelectKind.Text"/>, <see cref="UserSelectKind.None"/>, <see cref="UserSelectKind.Contain"/> or <see cref="UserSelectKind.All"/>, never
    /// <see cref="UserSelectKind.Auto"/>. <see cref="UserSelectKind.None"/> for a node that no page shows (the null node, another document's node, or a page
    /// that follows no document). Walks the ancestors, so it costs time proportional to the depth, and allocates nothing.
    /// </returns>
    public UserSelectKind GetUsedUserSelect(Node element)
    {
        Node e = element;
        while (!e.IsNull && !e.IsElement)
        {
            // A text node has the style of its parent element, and the same used value.
            e = e.Parent;
        }

        return UsedUserSelect(StyledOf(e));
    }

    /// <summary><see cref="GetUsedUserSelect(Node)"/> for a styled node (an element, generated content, or text, which reads its parent).</summary>
    /// <param name="node">The styled node.</param>
    /// <returns>The used value; <see cref="UserSelectKind.None"/> for the null or a stale node. A tree that has no document (a builder tree) has no editing hosts; its text controls count as editable.</returns>
    public UserSelectKind GetUsedUserSelect(StyledNode node)
    {
        Sync();
        return UsedUserSelect(node);
    }

    /// <summary><see cref="GetUsedUserSelect(Node)"/> for a node of a mutable document, after committing its pending edits.</summary>
    /// <param name="element">The element or text node.</param>
    /// <returns>The used value; <see cref="UserSelectKind.None"/> when no page shows the node.</returns>
    public UserSelectKind GetUsedUserSelect(MutableNode element) =>
        Resolve(element, out LayoutQueries q, out Node n) ? q.GetUsedUserSelect(n) : UserSelectKind.None;

    private UserSelectKind UsedUserSelect(StyledNode node)
    {
        if (node.IsNull || !node.IsValid)
        {
            return UserSelectKind.None;
        }

        // The property does not apply to text or to ::first-letter and ::first-line (CSS UI 4 §6.1): they read their parent element.
        StyledNode start = node;
        while (!start.IsNull && start.Kind is StyledNodeKind.Text or StyledNodeKind.FirstLetter)
        {
            start = start.Parent;
        }

        // HTML §6.6.3: the text of an inert element, or of a page behind a modal dialog, cannot be selected.
        if (!start.IsNull && start.Values.Inert)
        {
            return UserSelectKind.None;
        }

        // An auto element takes its parent's used value only when that is all or none, so the walk goes up to the nearest ancestor whose own
        // used value is not a plain pass-through; the elements in between all end in the same value. Iterative: a hostile tree is deep.
        bool self = true;
        for (StyledNode e = start; !e.IsNull && e.IsValid; e = e.Parent, self = false)
        {
            UserSelectKind own = e.Values.UserSelect;
            if (own == UserSelectKind.Auto)
            {
                if (e.Kind is StyledNodeKind.Before or StyledNodeKind.After)
                {
                    own = UserSelectKind.None;
                }
                else if (IsEditableElement(e))
                {
                    own = UserSelectKind.Contain;
                }
                else
                {
                    continue;
                }
            }

            return self || own is UserSelectKind.None or UserSelectKind.All ? own : UserSelectKind.Text;
        }

        return UserSelectKind.Text;
    }

    // CSS UI 4 §6.1: an editable element is an editing host or a mutable form control with textual content.
    private bool IsEditableElement(StyledNode e)
    {
        ref readonly ComputedValues v = ref e.Values;
        if (v.Control is ControlKind.TextField or ControlKind.Password or ControlKind.TextArea)
        {
            return (v.ControlState & (ControlStates.Disabled | ControlStates.ReadOnly)) == 0;
        }

        if (_html is null || e.Kind != StyledNodeKind.Element || e.SourceIndex < 0)
        {
            return false;
        }

        Node n = _html.Document.GetNode(e.SourceIndex);
        return IsEditable(n) && !IsEditable(n.Parent);
    }

    // HTML §6.8: an element is editable when its contenteditable state is true or plaintext-only, or it has no decisive state and its parent is
    // editable; in design mode the document element is editable too. An absent or invalid value leaves the state to the parent.
    private bool IsEditable(Node n)
    {
        for (Node x = n; !x.IsNull && x.IsElement; x = x.Parent)
        {
            string? v = x.GetAttribute("contenteditable");
            if (v is null)
            {
                continue;
            }

            if (v.Length == 0 || v.Equals("true", StringComparison.OrdinalIgnoreCase) || v.Equals("plaintext-only", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            if (v.Equals("false", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        return !n.IsNull && n.IsElement && _owner is { DesignMode: true };
    }
}
