using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Css;

namespace OneRender.Tree;

/// <summary>
/// Where the page reads computed styles from: an immutable <see cref="DocumentStyles"/> view, or a <see cref="LiveDocumentStyles"/> that
/// moves in place when the interaction or form state changes. Both answer the same questions, so the incremental restyle does not care
/// which one the host page holds.
/// </summary>
internal readonly struct StyleSource
{
    private readonly DocumentStyles? _snapshot;
    private readonly LiveDocumentStyles? _live;

    public StyleSource(DocumentStyles snapshot)
    {
        _snapshot = snapshot;
        _live = null;
    }

    public StyleSource(LiveDocumentStyles live)
    {
        _snapshot = null;
        _live = live;
    }

    public static implicit operator StyleSource(DocumentStyles snapshot) => new(snapshot);

    public bool IsNull => _snapshot is null && _live is null;

    public Document Document => _live is not null ? _live.Document : _snapshot!.Document;

    public bool HasInteractivePseudoElementRules => _live is not null ? _live.HasInteractivePseudoElementRules : _snapshot!.HasInteractivePseudoElementRules;

    /// <summary>The query container sizes the cascade was given.</summary>
    public ContainerSizes ContainerSizes => _live is not null ? _live.GetContext().ContainerSizes : _snapshot!.Context.ContainerSizes;

    public ComputedStyle GetStyle(Node element) => _live is not null ? _live.GetStyle(element) : _snapshot!.GetStyle(element);

    /// <summary>The style of an element when the caller supplies values for some custom properties (animation and transition origins).</summary>
    public ComputedStyle GetStyle(Node element, CustomPropertyOverrides overrides) =>
        _live is not null ? _live.GetStyle(element, overrides) : _snapshot!.GetStyle(element, overrides);

    public ComputedStyle? GetPseudoStyle(Node element, PseudoElementKind kind) =>
        _live is not null ? _live.GetPseudoStyle(element, kind) : _snapshot!.GetPseudoStyle(element, kind);

    /// <summary>Whether a ::before or ::after of the element declares content, without computing its style.</summary>
    public bool HasGeneratedContent(Node element, PseudoElementKind kind) =>
        _live is not null ? _live.HasGeneratedContent(element, kind) : _snapshot!.HasGeneratedContent(element, kind);

    /// <summary>The style of one box of an element's custom scrollbar, or null when no rule styles it.</summary>
    public ComputedStyle? GetPseudoStyle(Node element, PseudoElementKind kind, ScrollbarState state) =>
        _live is not null ? _live.GetPseudoStyle(element, kind, state) : _snapshot!.GetPseudoStyle(element, kind, state);

    /// <summary>
    /// The style of the container's <c>::column::scroll-marker</c> as a marker that is, or is not, the current one: the cascade has one style per
    /// container, so the variant the other state gives is read from the same cascade with the container added to or taken out of the set that
    /// matches <c>:target-current</c>.
    /// </summary>
    public ComputedStyle? GetColumnMarkerStyle(Node container, bool current)
    {
        StyleContext context = _live is not null ? _live.GetContext() : _snapshot!.Context;
        bool inSet = false;
        var others = new List<Node>();
        foreach (Node n in context.TargetCurrentSet)
        {
            if (n.Index == container.Index)
            {
                inSet = true;
            }
            else
            {
                others.Add(n);
            }
        }

        if (inSet == current)
        {
            return GetPseudoStyle(container, PseudoElementKind.ColumnScrollMarker);
        }

        if (current)
        {
            others.Add(container);
        }

        return ToSnapshot().WithContext(context.WithTargetCurrentSet(others)).GetPseudoStyle(container, PseudoElementKind.ColumnScrollMarker);
    }

    /// <summary>The keyframes of each animation in the style's <c>animation-name</c> list (see OneHtml's <c>GetAnimationKeyframes</c>).</summary>
    public IReadOnlyList<ResolvedKeyframes?> GetAnimationKeyframes(ComputedStyle style) =>
        _live is not null ? _live.GetAnimationKeyframes(style) : _snapshot!.GetAnimationKeyframes(style);

    /// <summary>The style the element paints its colors with where the host's visited links match <c>:visited</c>; read only the visited color properties from it.</summary>
    public ComputedStyle GetVisitedStyle(Node element) => ToSnapshot().GetVisitedStyle(element);

    /// <summary>Whether the host has said this scroll button is disabled (CSS Overflow 5 section 3.4).</summary>
    public bool IsScrollButtonDisabled(Node element, PseudoElementKind kind)
    {
        if (IsNull)
        {
            return false;
        }

        StyleContext context = _live is not null ? _live.GetContext() : _snapshot!.Context;
        foreach ((Node n, PseudoElementKind k) in context.DisabledScrollButtons)
        {
            if (k == kind && n.Index == element.Index)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>An immutable view of the current state; allocates when the source is live.</summary>
    public DocumentStyles ToSnapshot() => _live is not null ? _live.ToSnapshot() : _snapshot!;
}
