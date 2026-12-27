using OneRender.Style;
using OneRender.Tree;
using RecursiveAI.OneHtml;

namespace OneRender.Interaction;

/// <summary>Reads of element attributes and the HTML rules for which elements can take focus (HTML Standard §6.6).</summary>
internal static class FocusRules
{
    public static bool HasAttribute(Node n, string name)
    {
        foreach (Attr a in DocumentSnapshots.Current(n).Attributes)
        {
            if (a.LocalName.Equals(name, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    public static bool TryGetAttribute(Node n, string name, out ReadOnlySpan<char> value)
    {
        foreach (Attr a in DocumentSnapshots.Current(n).Attributes)
        {
            if (a.LocalName.Equals(name, StringComparison.Ordinal))
            {
                value = a.Value;
                return true;
            }
        }

        value = default;
        return false;
    }

    public static bool IsHtml(Node n, string localName) =>
        n.IsElement && n.Namespace == ElementNamespace.Html && n.LocalName.Equals(localName, StringComparison.Ordinal);

    // HTML §2.3.4.1 "rules for parsing integers", enough for tabindex: optional whitespace, optional sign, digits; trailing text ignored.
    public static bool TryParseInteger(ReadOnlySpan<char> s, out int value)
    {
        value = 0;
        int i = 0;
        while (i < s.Length && s[i] is ' ' or '\t' or '\n' or '\f' or '\r')
        {
            i++;
        }

        bool negative = false;
        if (i < s.Length && s[i] is '-' or '+')
        {
            negative = s[i] == '-';
            i++;
        }

        if (i >= s.Length || s[i] < '0' || s[i] > '9')
        {
            return false;
        }

        long v = 0;
        while (i < s.Length && s[i] >= '0' && s[i] <= '9')
        {
            v = (v * 10) + (s[i] - '0');
            if (v > int.MaxValue)
            {
                v = int.MaxValue;
            }

            i++;
        }

        value = (int)(negative ? -v : v);
        return true;
    }

    /// <summary>The parsed <c>tabindex</c> of an element, when it has a valid one.</summary>
    public static bool TryGetTabIndex(Node n, out int value)
    {
        value = 0;
        return TryGetAttribute(n, "tabindex", out ReadOnlySpan<char> raw) && TryParseInteger(raw, out value);
    }

    // SVG 2 section 16.2: an a element with href, or the older xlink:href, is a link. A script that builds the page can name the attribute
    // with its prefix and no namespace, so both spellings are asked for.
    public static bool IsSvgLink(Node n) =>
        n.IsElement && n.Namespace == ElementNamespace.Svg && n.LocalName.Equals("a", StringComparison.Ordinal)
        && (HasAttribute(n, "href") || HasAttribute(n, "xlink:href"));

    /// <summary>True for elements that take focus by default, without a <c>tabindex</c> (HTML §6.6.3).</summary>
    public static bool IsDefaultFocusable(Node n)
    {
        if (!n.IsElement || n.Namespace != ElementNamespace.Html)
        {
            return IsSvgLink(n);
        }

        string name = n.LocalName;
        switch (name)
        {
            case "a":
            case "area":
                return HasAttribute(n, "href");
            case "button":
            case "select":
            case "textarea":
                return !IsDisabled(n);
            case "input":
                if (TryGetAttribute(n, "type", out ReadOnlySpan<char> type) && type.Equals("hidden", StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }

                return !IsDisabled(n);
            case "summary":
                return IsFirstSummaryOfDetails(n);
            case "iframe":
                return true;
            case "video":
            case "audio":
                // HTML §4.8.11.14: media elements with controls are focusable; the controls are reached with the keyboard from there.
                return HasAttribute(n, "controls");
        }

        return IsEditingHost(n);
    }

    public static bool IsEditingHost(Node n)
    {
        if (!TryGetAttribute(n, "contenteditable", out ReadOnlySpan<char> v))
        {
            return false;
        }

        return v.IsEmpty || v.Equals("true", StringComparison.OrdinalIgnoreCase) || v.Equals("plaintext-only", StringComparison.OrdinalIgnoreCase);
    }

    // HTML §4.10.18.5: a form control is disabled by its own attribute or by a disabled fieldset ancestor, except in its first legend.
    public static bool IsDisabled(Node n)
    {
        if (HasAttribute(n, "disabled"))
        {
            return true;
        }

        Node child = n;
        for (Node p = n.Parent; !p.IsNull; child = p, p = p.Parent)
        {
            if (!IsHtml(p, "fieldset") || !HasAttribute(p, "disabled"))
            {
                continue;
            }

            Node firstLegend = default;
            for (Node c = p.FirstChild; !c.IsNull; c = c.NextSibling)
            {
                if (IsHtml(c, "legend"))
                {
                    firstLegend = c;
                    break;
                }
            }

            if (firstLegend.IsNull || !firstLegend.Equals(child))
            {
                return true;
            }
        }

        return false;
    }

    private static bool IsFirstSummaryOfDetails(Node n)
    {
        Node p = n.Parent;
        if (!IsHtml(p, "details"))
        {
            return false;
        }

        for (Node c = p.FirstChild; !c.IsNull; c = c.NextSibling)
        {
            if (IsHtml(c, "summary"))
            {
                return c.Equals(n);
            }
        }

        return false;
    }

    /// <summary>True for controls where arrow keys, space and Home/End edit or move a caret instead of scrolling.</summary>
    public static bool IsTextEntry(Node n)
    {
        if (IsHtml(n, "textarea") || IsHtml(n, "select"))
        {
            return true;
        }

        if (IsHtml(n, "input"))
        {
            if (!TryGetAttribute(n, "type", out ReadOnlySpan<char> t))
            {
                return true;
            }

            foreach (string nonText in NonTextInputTypes)
            {
                if (t.Equals(nonText, StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }
            }

            return true;
        }

        return IsEditingHost(n);
    }

    private static readonly string[] NonTextInputTypes = ["button", "submit", "reset", "checkbox", "radio", "image", "hidden", "file", "color", "range"];

    /// <summary>
    /// Whether the element can take part in focus: it is not <c>display: none</c> and is visible. A <c>display: contents</c> element has no box
    /// of its own and is still focusable (CSS Display 3 section 2.5: box generation does not change the element's semantics).
    /// </summary>
    public static bool IsRendered(Node n, StyledTree styled, Func<Node, bool, bool>? fallbackHidden = null)
    {
        StyledNode s = styled.FindBySource(n.Index);
        if (s.IsNull)
        {
            return (n.Namespace == ElementNamespace.Svg ? InInlineSvg(n, styled, fallbackHidden) : null) ?? InCanvasFallback(n, styled, fallbackHidden);
        }

        return IsShown(s);
    }

    private static bool IsShown(StyledNode s)
    {
        ref readonly ComputedValues v = ref s.Values;
        if (v.Display.IsNone || v.Visibility != VisibilityKind.Visible)
        {
            return false;
        }

        // CSS Containment 2 section 3.2: what sits inside an element with content-visibility: hidden is not rendered.
        for (StyledNode a = s.Parent; !a.IsNull; a = a.Parent)
        {
            if (a.Values.SkipsContents)
            {
                return false;
            }
        }

        return true;
    }

    // SVG 2 section 5: the elements of an inline svg are drawn by it and have no box of their own. One is rendered when the svg is, no element
    // from it up to the svg is display: none or a definition that is only drawn by reference, and it is visible itself (visibility inherits, so
    // a child can show in a hidden svg). Null when no svg holds the element.
    private static bool? InInlineSvg(Node n, StyledTree styled, Func<Node, bool, bool>? hidden)
    {
        for (Node a = n; a.IsElement && a.Namespace == ElementNamespace.Svg; a = a.Parent)
        {
            if (a.LocalName is "defs" or "symbol" or "clipPath" or "mask" or "marker" or "pattern" || hidden?.Invoke(a, a.Index == n.Index) == true)
            {
                return false;
            }

            Node p = a.Parent;
            StyledNode svg = p.IsElement ? styled.FindBySource(p.Index) : default;
            if (svg.IsNull || svg.Replaced != ReplacedKind.Svg)
            {
                continue;
            }

            for (StyledNode s = svg; !s.IsNull; s = s.Parent)
            {
                if (s.Values.SkipsContents || s.Values.Display.IsNone)
                {
                    return false;
                }
            }

            // Inertness is inherited from the page around the svg.
            return !svg.Values.Inert;
        }

        return null;
    }

    // HTML §4.12.5: the content of a canvas is its fallback; it is not rendered (the canvas is a replaced box with no children in the styled
    // tree), but what in it can take focus still does, so a script that draws the focus ring can follow it and the keyboard reaches it. Only
    // the canvas being rendered and no hidden attribute on the way are known here: the descendants have no computed style of their own.
    private static bool InCanvasFallback(Node n, StyledTree styled, Func<Node, bool, bool>? hidden)
    {
        for (Node a = n; a.IsElement; a = a.Parent)
        {
            if (HasAttribute(a, "hidden") || hidden?.Invoke(a, a.Index == n.Index) == true)
            {
                return false;
            }

            Node p = a.Parent;
            if (p.IsElement && IsHtml(p, "canvas"))
            {
                StyledNode canvas = styled.FindBySource(p.Index);
                if (!canvas.IsNull)
                {
                    return canvas.Replaced == ReplacedKind.Canvas && IsShown(canvas);
                }

                // A canvas in another's fallback has no box of its own: go on up to the one that has, in this loop, as deep as they nest.
                hidden = null;
            }
        }

        return false;
    }

    /// <summary>The element can be focused by a script or a click: HTML §6.6.3's focusable areas that are rendered and not inert.</summary>
    public static bool IsFocusable(Node n, StyledTree styled, Func<Node, bool, bool>? fallbackHidden = null)
    {
        // Most elements of an svg are shapes that can't take focus: they are turned away before anything asks whether they are rendered.
        if (!n.IsElement || (n.Namespace == ElementNamespace.Svg && !HasAttribute(n, "tabindex") && !IsSvgLink(n) && styled.FindBySource(n.Index).IsNull)
            || !IsRendered(n, styled, fallbackHidden))
        {
            return false;
        }

        // HTML §6.6.2: a shadow host whose root delegates focus is not a focusable area itself; its focus delegate is.
        if (n.IsShadowHost && n.ShadowRoot.DelegatesFocus)
        {
            return false;
        }

        for (Node a = n; a.IsElement; a = a.Parent)
        {
            if (HasAttribute(a, "inert"))
            {
                return false;
            }
        }

        // Blocked by a modal dialog (HTML §6.6.3): the page behind it takes no focus.
        StyledNode inertNode = styled.FindBySource(n.Index);
        if (!inertNode.IsNull && inertNode.Values.Inert)
        {
            return false;
        }

        // An open dialog takes focus from a script or a press, as in the reference browser; without a tabindex it is no tab stop.
        if (IsHtml(n, "dialog") && HasAttribute(n, "open"))
        {
            return true;
        }

        if (TryGetTabIndex(n, out _))
        {
            return !((IsHtml(n, "button") || IsHtml(n, "input") || IsHtml(n, "select") || IsHtml(n, "textarea")) && IsDisabled(n));
        }

        // CSS Overflow 5 section 3.2: a scroll container with a scroll marker group is itself a keyboard focusable area, so its markers can be used.
        StyledNode sn = styled.FindBySource(n.Index);
        if (!sn.IsNull && sn.Values.IsScrollContainer && (sn.Values.Ext.ScrollMarkerGroup != 0 || styled.HasScrollPartHost(n.Index)))
        {
            return true;
        }

        return IsDefaultFocusable(n);
    }
}
