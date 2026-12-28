using OneRender.Animation;
using OneRender.Style;
using OneRender.Tree;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Css;
using RecursiveAI.OneHtml.Mutation;

namespace OneRender.Interaction;

public sealed partial class InteractivePage
{
    /// <summary>
    /// The resolved value of a property that a running, paused or filling animation or transition currently drives on the element (CSS
    /// Animations 1 §3, Web Animations 1 §5.4: animated values sit in the cascade's animation origin and <c>getComputedStyle()</c> shows
    /// them), or null when no effect writes the property, so the caller's own cascade value stands. For an inherited property the
    /// descendants of an animated element follow it and also return a value, the elements inside an inline <c>svg</c> included, with their <c>fill</c>, <c>stroke</c>, <c>stop-color</c>, <c>flood-color</c> and <c>lighting-color</c> where those are <c>currentcolor</c>. The value is the one <see cref="GetResolvedValue(Node, string, PseudoElementTarget)"/>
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

        if (pseudo == PseudoElementTarget.None && DrawingPaintValue(motion, element, property) is { } painted)
        {
            return painted;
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
            // An SVG property of an element outside a drawing.
            return !s.IsNull && pseudo == PseudoElementTarget.None && SvgValues.IsName(property) && motion.TryGetCustomValue(_page.Styled, s.Index, property, out string svg)
                ? SvgValues.Resolved(property, svg)
                : null;
        }

        if (!motion.AffectsProperty(_page.Styled, s.Index, id))
        {
            return null;
        }

        string? text = _queries.GetResolvedValue(s, Properties.NameOf(id));
        return text is not null && id is PropertyId.BackgroundSize or PropertyId.BackgroundPositionX or PropertyId.BackgroundPositionY
            ? RepeatToLayers(text, Math.Max(1, s.Values.Background.Images.Length))
            : text;
    }

    // CSS Backgrounds 3 section 2.1: a background list is repeated or cut to the number of background images. The computed values of a
    // style read that way, so a value an animation makes does too.
    private static string RepeatToLayers(string list, int layers)
    {
        var items = new List<string>();
        int depth = 0, start = 0;
        for (int i = 0; i < list.Length; i++)
        {
            char c = list[i];
            depth += c == '(' ? 1 : c == ')' ? -1 : 0;
            if (c == ',' && depth == 0)
            {
                items.Add(list.Substring(start, i - start).Trim());
                start = i + 1;
            }
        }

        items.Add(list.Substring(start).Trim());
        if (items.Count == layers)
        {
            return list;
        }

        var repeated = new System.Text.StringBuilder();
        for (int i = 0; i < layers; i++)
        {
            repeated.Append(i > 0 ? ", " : string.Empty).Append(items[i % items.Count]);
        }

        return repeated.ToString();
    }

    // The elements of an inline svg have no styled node that follows an animated `color` above the drawing, so theirs is answered from
    // the drawing's: the colour itself, and the paints that say currentColor (CSS Color 4 section 4.4), which resolve against it.
    private string? DrawingPaintValue(AnimationController motion, Node element, string property)
    {
        if (element.Namespace != ElementNamespace.Svg)
        {
            return null;
        }

        string name = property.ToLowerInvariant();
        bool inherited = name is "color" or "fill" or "stroke";
        if (!inherited && name is not ("stop-color" or "flood-color" or "lighting-color"))
        {
            return null;
        }

        Node root = element;
        while (root.Parent is { IsNull: false, Kind: NodeKind.Element, Namespace: ElementNamespace.Svg } above)
        {
            root = above;
        }

        StyledNode drawing = _page.Styled.FindBySource(root.Index);
        if (drawing.IsNull || !motion.AffectsProperty(_page.Styled, drawing.Index, PropertyId.Color) || (name != "color" && !PaintsCurrentColor(element, root, name, inherited)))
        {
            return null;
        }

        // An element between that sets its own colour, by the cascade or by the presentation attribute, keeps it.
        for (Node n = element; ; n = n.Parent)
        {
            ComputedStyle cascaded = CascadeOf(n);
            bool declared = cascaded.IsDeclared("color");
            string? own = declared ? cascaded.GetValue("color")?.Text : n.GetAttribute("color");
            if (n.Index == root.Index)
            {
                // What the cascade declares here is what the drawing's node has, animated or not; the attribute alone is not in it.
                return !declared && own is not null ? null : _queries.GetResolvedValue(drawing, "color");
            }

            if (own is not null && !IsInheritedColor(own))
            {
                return null;
            }
        }
    }

    private ComputedStyle CascadeOf(Node n) => _live is not null ? _live.GetStyle(InSnapshot(n)) : _view.GetStyle(InSnapshot(n));

    private bool PaintsCurrentColor(Node element, Node root, string name, bool inherited)
    {
        for (Node n = element; ; n = n.Parent)
        {
            ComputedStyle cascaded = CascadeOf(n);
            string? text = cascaded.IsDeclared(name) ? cascaded.GetValue(name)?.Text : n.GetAttribute(name);
            if (text is null && n.Index == root.Index)
            {
                text = cascaded.GetValue(name)?.Text; // what the HTML ancestors pass down
            }

            text = text?.Trim();
            if (text is not null && !text.Equals("inherit", StringComparison.OrdinalIgnoreCase))
            {
                return text.Equals("currentcolor", StringComparison.OrdinalIgnoreCase);
            }

            if (n.Index == root.Index || (text is null && !inherited))
            {
                return false;
            }
        }
    }

    private static bool IsInheritedColor(string text) =>
        text.Trim().Equals("inherit", StringComparison.OrdinalIgnoreCase) || text.Trim().Equals("currentcolor", StringComparison.OrdinalIgnoreCase);

    /// <summary><see cref="GetAnimatedValue(Node, string, PseudoElementTarget)"/> for a node of the mutable document.</summary>
    /// <param name="element">An element of the document.</param>
    /// <param name="property">A longhand property name.</param>
    /// <param name="pseudo">The generated box to ask about.</param>
    /// <returns>The value, or null when no effect drives the property.</returns>
    /// <exception cref="InvalidOperationException">The page follows no mutable document.</exception>
    public string? GetAnimatedValue(MutableNode element, string property, PseudoElementTarget pseudo = PseudoElementTarget.None) =>
        GetAnimatedValue(NodeOf(element), property, pseudo);
}
