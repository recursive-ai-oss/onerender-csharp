using OneRender.Layout;
using OneRender.Style;
using OneRender.Tree;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;

namespace OneRender.Interaction;

/// <summary>The options of <c>Element.checkVisibility()</c> (CSSOM View §6). Every flag is false by default, which asks only whether the element has a box and is not inside hidden content.</summary>
public struct CheckVisibilityOptions
{
    /// <summary><c>checkOpacity</c>: also report false when the element or an ancestor has <c>opacity: 0</c>.</summary>
    public bool CheckOpacity { get; set; }

    /// <summary><c>opacityProperty</c>: the alias of <see cref="CheckOpacity"/>; either one turns the check on.</summary>
    public bool OpacityProperty { get; set; }

    /// <summary><c>checkVisibilityCSS</c>: also report false when the element's <c>visibility</c> is not <c>visible</c>.</summary>
    public bool CheckVisibilityCss { get; set; }

    /// <summary><c>visibilityProperty</c>: the alias of <see cref="CheckVisibilityCss"/>.</summary>
    public bool VisibilityProperty { get; set; }

    /// <summary><c>contentVisibilityAuto</c>: also report false when an ancestor with <c>content-visibility: auto</c> is skipping its contents.</summary>
    public bool ContentVisibilityAuto { get; set; }
}

public sealed partial class LayoutQueries
{
    /// <summary>
    /// <c>Element.checkVisibility(options)</c> (CSSOM View §6, with Containment 2 §3 for <c>content-visibility</c>). False when the element has no box
    /// (<c>display: none</c> on it or an ancestor, <c>display: contents</c>, not attached, a node of another document) or when an ancestor has
    /// <c>content-visibility: hidden</c>; then, as the options ask, when it or an ancestor has <c>opacity: 0</c>, when its <c>visibility</c> is
    /// <c>hidden</c> or <c>collapse</c>, and when an ancestor with <c>content-visibility: auto</c> is skipping its contents. The engine lays
    /// out and paints <c>content-visibility</c> contents regardless; only this query reads the property. An <c>auto</c> ancestor counts as
    /// skipping when its border box does not touch the viewport (the specification leaves the margin and the other relevance reasons to the
    /// user agent; focus and selection inside are not considered). Allocates nothing.
    /// </summary>
    /// <param name="element">The element.</param>
    /// <param name="options">The options; default asks only for the box and hidden content.</param>
    /// <returns>True when the element passes every check that was asked for.</returns>
    public bool CheckVisibility(Node element, in CheckVisibilityOptions options) => CheckVisible(StyledOf(element), in options);

    /// <summary><see cref="CheckVisibility(Node, in CheckVisibilityOptions)"/> for a styled node.</summary>
    /// <param name="element">The styled node.</param>
    /// <param name="options">The options.</param>
    /// <returns>True when the element passes every check that was asked for.</returns>
    public bool CheckVisibility(StyledNode element, in CheckVisibilityOptions options)
    {
        Sync();
        return CheckVisible(element, in options);
    }

    /// <summary><see cref="CheckVisibility(Node, in CheckVisibilityOptions)"/> for a node of a mutable document, after committing its pending edits.</summary>
    /// <param name="element">The element.</param>
    /// <param name="options">The options.</param>
    /// <returns>True when the element passes every check that was asked for.</returns>
    public bool CheckVisibility(MutableNode element, in CheckVisibilityOptions options) =>
        Resolve(element, out LayoutQueries q, out Node n) && q.CheckVisible(q.StyledOf(n), in options);

    private bool CheckVisible(StyledNode element, in CheckVisibilityOptions options)
    {
        if (element.IsNull || FirstFragment(element).IsNull)
        {
            return false;
        }

        bool opacity = options.CheckOpacity || options.OpacityProperty;
        if ((options.CheckVisibilityCss || options.VisibilityProperty) && element.Values.Visibility != VisibilityKind.Visible)
        {
            return false;
        }

        if (opacity && element.Values.Opacity <= 0)
        {
            return false;
        }

        for (StyledNode a = element.Parent; !a.IsNull; a = a.Parent)
        {
            ref readonly ComputedValues v = ref a.Values;
            if (opacity && v.Opacity <= 0)
            {
                return false;
            }

            if (v.ContentVisibility == ContentVisibilityKind.Hidden)
            {
                return false;
            }

            if (options.ContentVisibilityAuto && v.ContentVisibility == ContentVisibilityKind.Auto && SkipsContents(a))
            {
                return false;
            }
        }

        return true;
    }

    // An auto element skips its contents while it is not relevant to the user; here, while it does not touch the viewport.
    private bool SkipsContents(StyledNode a)
    {
        Fragment f = FirstFragment(a);
        if (f.IsNull)
        {
            return false;
        }

        return !IntersectRects(GetBoundingClientRect(a), ViewportRect(), out _);
    }
}
