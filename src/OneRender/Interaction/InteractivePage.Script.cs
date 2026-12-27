using OneRender.Style;
using OneRender.Tree;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Css;
using RecursiveAI.OneHtml.Mutation;

namespace OneRender.Interaction;

/// <summary>The generated box of an element that <c>getComputedStyle(element, pseudo)</c> asks about.</summary>
public enum PseudoElementTarget : byte
{
    /// <summary>The element itself.</summary>
    None,

    /// <summary><c>::before</c>.</summary>
    Before,

    /// <summary><c>::after</c>.</summary>
    After,

    /// <summary><c>::placeholder</c> of an <c>input</c> or <c>textarea</c>: the cascaded style of the placeholder text (CSS Pseudo-Elements 4 §3, HTML rendering §15.5.4).</summary>
    Placeholder,

    /// <summary><c>::selection</c>: the cascaded highlight style (CSS Pseudo-Elements 4 §3).</summary>
    Selection,

    /// <summary><c>::marker</c>: the cascaded style of the list marker.</summary>
    Marker,
}

/// <summary>The viewport a page is laid out in: what <c>innerWidth</c>, <c>innerHeight</c> and <c>devicePixelRatio</c> report.</summary>
public readonly struct ViewportInfo : IEquatable<ViewportInfo>
{
    /// <summary>Creates a viewport description.</summary>
    /// <param name="width">Width in CSS px.</param>
    /// <param name="height">Height in CSS px.</param>
    /// <param name="devicePixelRatio">Device pixels per CSS px.</param>
    public ViewportInfo(double width, double height, double devicePixelRatio)
    {
        Width = width;
        Height = height;
        DevicePixelRatio = devicePixelRatio;
    }

    /// <summary>The layout viewport width in CSS px.</summary>
    public double Width { get; }

    /// <summary>The layout viewport height in CSS px.</summary>
    public double Height { get; }

    /// <summary>Device pixels per CSS px.</summary>
    public double DevicePixelRatio { get; }

    /// <inheritdoc />
    public bool Equals(ViewportInfo other) => Width.Equals(other.Width) && Height.Equals(other.Height) && DevicePixelRatio.Equals(other.DevicePixelRatio);

    /// <inheritdoc />
    public override bool Equals(object? obj) => obj is ViewportInfo v && Equals(v);

    /// <inheritdoc />
    public override int GetHashCode() => HashCode.Combine(Width, Height, DevicePixelRatio);

    /// <summary>Equality.</summary>
    public static bool operator ==(ViewportInfo left, ViewportInfo right) => left.Equals(right);

    /// <summary>Inequality.</summary>
    public static bool operator !=(ViewportInfo left, ViewportInfo right) => !left.Equals(right);
}

/// <summary>Receives a change of the viewport size or the device pixel ratio, after the page has been laid out for the new one.</summary>
/// <param name="page">The page.</param>
/// <param name="previous">The viewport before the change.</param>
/// <param name="current">The viewport now.</param>
public delegate void ViewportChangedHandler(InteractivePage page, in ViewportInfo previous, in ViewportInfo current);

public sealed partial class InteractivePage
{
    private MediaFeatures? _mediaCache;
    private MediaFeatures? _mediaCacheBase;

    /// <summary>The viewport size and device pixel ratio the page is laid out for.</summary>
    public ViewportInfo Viewport => new(_options.ViewportWidth, _options.ViewportHeight, _options.DevicePixelRatio);

    /// <summary>
    /// Raised by <see cref="Resize"/>, <see cref="SetDevicePixelRatio"/> and <see cref="SetViewport"/> when the viewport size or the ratio actually changed,
    /// after styles and layout follow the new values and before the call returns. A script runtime re-evaluates its <c>matchMedia</c> lists
    /// against <see cref="MediaEnvironment"/> then and queues the <c>change</c> events. Not raised for a call that changes nothing.
    /// </summary>
    public event ViewportChangedHandler? ViewportChanged;

    /// <summary>
    /// The media features the page is evaluated against, with the current viewport size and ratio: pass it to OneHtml's
    /// <c>MediaQueryList.Matches</c> to answer <c>matchMedia()</c>. The same object is returned until the viewport or the style context changes.
    /// </summary>
    public MediaFeatures MediaEnvironment
    {
        get
        {
            MediaFeatures baseFeatures = CurrentMedia;
            MediaFeatures? cached = _mediaCache;
            if (cached is null || !ReferenceEquals(_mediaCacheBase, baseFeatures) || cached.Width != _options.ViewportWidth || cached.Height != _options.ViewportHeight || cached.DevicePixelRatio != _options.DevicePixelRatio)
            {
                cached = baseFeatures with { Width = _options.ViewportWidth, Height = _options.ViewportHeight, DevicePixelRatio = _options.DevicePixelRatio };
                _mediaCache = cached;
                _mediaCacheBase = baseFeatures;
            }

            return cached;
        }
    }

    private void RaiseViewportChanged(in ViewportInfo previous) => ViewportChanged?.Invoke(this, in previous, Viewport);

    // ------------------------------------------------------------------ resolved values

    /// <summary>
    /// The resolved value of a property of an element or its <c>::before</c> or <c>::after</c> (CSSOM §9, what <c>getComputedStyle().getPropertyValue()</c> returns):
    /// the used value from layout for the properties that have one (see <see cref="LayoutQueries.GetResolvedValue(StyledNode, string)"/>), otherwise the
    /// computed value from OneHtml's cascade, including custom properties, properties the engine does not compute and elements with
    /// <c>display: none</c>, which have no box.
    /// </summary>
    /// <param name="element">An element of the page.</param>
    /// <param name="property">A property name, ASCII case-insensitive (custom properties are case-sensitive).</param>
    /// <param name="pseudo">The generated box or highlight to ask about; default the element itself. Placeholder, selection and marker answer with the cascaded computed value.</param>
    /// <returns>The value; the empty string for an unknown property (as CSSOM does), and null for a node that is not an element of this page.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="property"/> is null.</exception>
    public string? GetResolvedValue(Node element, string property, PseudoElementTarget pseudo = PseudoElementTarget.None)
    {
        ArgumentNullException.ThrowIfNull(property);
        FlushPending();
        if (element.IsNull || !ReferenceEquals(element.Document, _page.Document) || element.Kind != NodeKind.Element)
        {
            return null;
        }

        StyledNode s = _page.Styled.FindBySource(element.Index);
        if (!s.IsNull && pseudo is PseudoElementTarget.Before or PseudoElementTarget.After)
        {
            StyledNodeKind want = pseudo == PseudoElementTarget.Before ? StyledNodeKind.Before : StyledNodeKind.After;
            StyledNode c = s.FirstChild;
            while (!c.IsNull && c.Kind != want)
            {
                c = c.NextSibling;
            }

            s = c;
        }

        if (!s.IsNull && pseudo is PseudoElementTarget.None or PseudoElementTarget.Before or PseudoElementTarget.After && property.StartsWith("--", StringComparison.Ordinal)
            && _page.Motion is { } motion && motion.TryGetCustomValue(_page.Styled, s.Index, property, out string animated))
        {
            // CSS Transitions 1 §3: a running transition of a custom property shows its current value.
            return animated;
        }

        if (!s.IsNull && pseudo is PseudoElementTarget.None or PseudoElementTarget.Before or PseudoElementTarget.After && _queries.GetResolvedValue(s, property) is { } used)
        {
            return used;
        }

        // HTML section 15.3.1: the engine's own rule, which the cascade does not hold, also for a noscript that has no styled node.
        if (HostRunsScripts && pseudo == PseudoElementTarget.None && element.Namespace == ElementNamespace.Html && element.LocalName == "noscript"
            && property.Equals("display", StringComparison.OrdinalIgnoreCase))
        {
            return "none";
        }

        // No styled node (display: none, or a pseudo-element that generates nothing), or a property the engine does not compute.
        StyleSource styles = _live is not null ? new StyleSource(_live) : new StyleSource(_view);
        ComputedStyle? computed = pseudo == PseudoElementTarget.None
            ? styles.GetStyle(element)
            : styles.GetPseudoStyle(element, pseudo switch
            {
                PseudoElementTarget.Before => PseudoElementKind.Before,
                PseudoElementTarget.After => PseudoElementKind.After,
                PseudoElementTarget.Placeholder => PseudoElementKind.Placeholder,
                PseudoElementTarget.Selection => PseudoElementKind.Selection,
                _ => PseudoElementKind.Marker,
            });
        if (computed is null && pseudo is PseudoElementTarget.Placeholder or PseudoElementTarget.Selection)
        {
            return UnstyledPseudoValue(styles.GetStyle(element), property);
        }

        return computed?.GetComputedValue(property) ?? string.Empty;
    }

    // CSS Pseudo 4 §3 (highlight inheritance) and §4.2 (::placeholder): a highlight or placeholder that no rule styles still has a computed
    // style. An inherited property takes the originating element's value; any other takes its initial value, which for a colour that is
    // `transparent` reads as rgba(0, 0, 0, 0) (CSSOM §6.7.2).
    private static string UnstyledPseudoValue(ComputedStyle? owner, string property)
    {
        if (owner is null)
        {
            return string.Empty;
        }

        if (property.StartsWith("--", StringComparison.Ordinal) || !PropertyTable.TryGet(property, out PropertyInfo? info) || info.Inherited == PropertyInheritance.Yes)
        {
            return owner.GetComputedValue(property);
        }

        return info.InitialText switch
        {
            "transparent" => "rgba(0, 0, 0, 0)",
            "currentcolor" or "currentColor" => owner.GetComputedValue("color"),
            null => string.Empty,
            _ => info.InitialKind == PropertyInitialKind.Value ? info.InitialText : owner.GetComputedValue(property),
        };
    }

    /// <summary><see cref="GetResolvedValue(Node, string, PseudoElementTarget)"/> for a node of the mutable document; pending edits are shown first.</summary>
    /// <param name="element">An element of the document.</param>
    /// <param name="property">A property name.</param>
    /// <param name="pseudo">The generated box to ask about.</param>
    /// <returns>The value; null for a node that is not an attached element.</returns>
    /// <exception cref="InvalidOperationException">The page follows no mutable document.</exception>
    public string? GetResolvedValue(MutableNode element, string property, PseudoElementTarget pseudo = PseudoElementTarget.None) =>
        GetResolvedValue(NodeOf(element), property, pseudo);
}
