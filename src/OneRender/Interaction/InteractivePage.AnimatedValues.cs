using OneRender.Animation;
using OneRender.Style;
using OneRender.Tree;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;

namespace OneRender.Interaction;

public sealed partial class InteractivePage
{
    /// <summary>
    /// The resolved value of a property that a running, paused or filling animation or transition currently drives on the element (CSS
    /// Animations 1 §3, Web Animations 1 §5.4: animated values sit in the cascade's animation origin and <c>getComputedStyle()</c> shows
    /// them), or null when no effect writes the property, so the caller's own cascade value stands. For an inherited property the
    /// descendants of an animated element follow it and also return a value. The value is the one <see cref="GetResolvedValue(Node, string, PseudoElementTarget)"/>
    /// gives, at the page's current <see cref="AnimationTime"/>; a script's <c>currentTime</c> change, pause or cancel is reflected at once.
    /// </summary>
    /// <remarks>A runtime asks this first for each property it reads and uses its own cascade for the rest. The check allocates nothing; the value text is the result.</remarks>
    /// <param name="element">An element of the page.</param>
    /// <param name="property">A longhand property name, ASCII case-insensitive. A shorthand is never driven by an effect and gives null. A custom property is driven by a running transition (CSS Properties and Values API 1 §5), and a registered inheriting one is seen by the descendants too.</param>
    /// <param name="pseudo">The generated box to ask about; default the element itself.</param>
    /// <returns>The value, or null when no animation or transition drives the property of this element or the engine does not compute it.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="property"/> is null.</exception>
    public string? GetAnimatedValue(Node element, string property, PseudoElementTarget pseudo = PseudoElementTarget.None)
    {
        ArgumentNullException.ThrowIfNull(property);
        if (_page.Motion is not { } motion || element.IsNull || !ReferenceEquals(element.Document, _page.Document) || element.Kind != NodeKind.Element)
        {
            return null;
        }

        FlushPending();
        StyledNode s = _page.Styled.FindBySource(element.Index);
        // An element inside an inline svg has a node only when it can move; its SVG properties are the drawing's.
        if (pseudo == PseudoElementTarget.None && (s.IsNull ? _page.Styled.SvgMotionNodeOf(element.Index) : s.Index) is var moving and >= 0 && _page.Styled.SvgStateOf(moving) is { } drawn)
        {
            if (SvgValues.IsName(property) && motion.DrivesSvg(_page.Styled, moving, property))
            {
                return drawn.Animated?.GetValueOrDefault(property) is { } value ? SvgValues.Resolved(property, value) : null;
            }

            s = _page.Styled.Make(moving);
        }

        if (!s.IsNull && pseudo != PseudoElementTarget.None)
        {
            StyledNodeKind want = pseudo == PseudoElementTarget.Before ? StyledNodeKind.Before : StyledNodeKind.After;
            StyledNode c = s.FirstChild;
            while (!c.IsNull && c.Kind != want)
            {
                c = c.NextSibling;
            }

            s = c;
        }

        if (!s.IsNull && pseudo is PseudoElementTarget.None or PseudoElementTarget.Before or PseudoElementTarget.After && property.StartsWith("--", StringComparison.Ordinal))
        {
            return motion.TryGetCustomValue(_page.Styled, s.Index, property, out string custom) ? custom : null;
        }

        if (s.IsNull || !Properties.TryGet(property.ToLowerInvariant(), out PropertyId id))
        {
            return null;
        }

        if (!motion.AffectsProperty(_page.Styled, s.Index, id))
        {
            return null;
        }

        return _queries.GetResolvedValue(s, Properties.NameOf(id));
    }

    /// <summary><see cref="GetAnimatedValue(Node, string, PseudoElementTarget)"/> for a node of the mutable document.</summary>
    /// <param name="element">An element of the document.</param>
    /// <param name="property">A longhand property name.</param>
    /// <param name="pseudo">The generated box to ask about.</param>
    /// <returns>The value, or null when no effect drives the property.</returns>
    /// <exception cref="InvalidOperationException">The page follows no mutable document.</exception>
    public string? GetAnimatedValue(MutableNode element, string property, PseudoElementTarget pseudo = PseudoElementTarget.None) =>
        GetAnimatedValue(NodeOf(element), property, pseudo);
}
