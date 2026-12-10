using OneRender.Style;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Css;

namespace OneRender.Tree;

public sealed partial class HtmlFrontEnd
{
    // HTML Standard 4.16.3 and Selectors 4 section 8.3: a visited link paints only the color-type properties of its :visited rules, and a
    // descendant of one inherits them. The second cascade (DocumentStyles.GetVisitedStyle) is read for those properties alone, alpha stays the
    // unvisited style's, and the style every query and layout reads is the unvisited one, so nothing but the pixels shows the history.
    // CSS Color Adjust 1 section 3.1: under forced colors a link is LinkText (VisitedText when visited) whatever the author's color says.
    /// <summary>The host's visited-link function, from the style context the page was built under; null when no link is visited.</summary>
    internal Func<Node, bool>? VisitedLinks { get; init; }

    private StyleId _unvisitedStyle;

    private StyleId ApplyLinkColors(Node element, StyleId style, StyleId parentStyle)
    {
        _unvisitedStyle = default;
        if (_current.IsNull || element.Namespace != ElementNamespace.Html)
        {
            return style;
        }

        StyleTable table = _tree.Styles;
        Func<Node, bool>? visitedLinks = VisitedLinks;
        bool visited = visitedLinks is not null && InVisitedLink(element, visitedLinks);
        bool link = IsLinkElement(element);
        bool forced = table.ForcedColors && link;
        if (!visited && !forced)
        {
            return style;
        }

        ComputedValues v = table[style];
        bool dark = v.DarkScheme;
        SystemColorPalette? palette = table.SystemColors;
        bool auto = forced && (ForcedColorAdjustKind)v.Ext.ForcedColorAdjust == ForcedColorAdjustKind.Auto;
        if (auto)
        {
            ColorValue canvasText = SystemColors.CanvasText(dark, palette);
            ColorValue parentColor = parentStyle.IsNone ? canvasText : table[parentStyle].Color;
            // An author color the forced pass has already turned into the text color (a reset such as `color: inherit`) is the one to replace;
            // a system color the author chose on purpose stays.
            if (v.Color.Equals(canvasText) || v.Color.Equals(parentColor))
            {
                SystemColors.TryResolve("LinkText", dark, palette, out ColorValue c);
                v.Color = c;
            }
        }

        // What queries read: the unvisited style, forced colors included.
        style = table.Derive(style, in v);
        if (!visited)
        {
            return style;
        }

        _unvisitedStyle = style;
        StyleId vid = Resolve(_current.GetVisitedStyle(element), parentStyle, !parentStyle.IsNone, parentStyle.IsNone);
        ref readonly ComputedValues w = ref table[vid];
        v.Color = Unveil(v.Color, w.Color);
        v.BackgroundColor = Unveil(v.BackgroundColor, w.BackgroundColor);
        v.BorderTopColor = Unveil(v.BorderTopColor, w.BorderTopColor);
        v.BorderRightColor = Unveil(v.BorderRightColor, w.BorderRightColor);
        v.BorderBottomColor = Unveil(v.BorderBottomColor, w.BorderBottomColor);
        v.BorderLeftColor = Unveil(v.BorderLeftColor, w.BorderLeftColor);
        v.OutlineColor = Unveil(v.OutlineColor, w.OutlineColor);
        v.ColumnRuleColor = Unveil(v.ColumnRuleColor, w.ColumnRuleColor);
        v.TextDecorationColor = Unveil(v.TextDecorationColor, w.TextDecorationColor);
        v.CaretColor = Unveil(v.CaretColor, w.CaretColor);
        v.Ext.EmphasisColor = Unveil(v.Ext.EmphasisColor, w.Ext.EmphasisColor);
        if (auto && link)
        {
            SystemColors.TryResolve("VisitedText", dark, palette, out ColorValue c);
            v.Color = c;
        }

        return table.Derive(style, in v);
    }

    // The visited color with the unvisited alpha, so a :visited rule cannot tell the page which pixels are translucent (Selectors 4 section 8.3).
    private static ColorValue Unveil(ColorValue unvisited, ColorValue visited) =>
        visited.IsCurrentColor || unvisited.IsCurrentColor ? (visited.IsCurrentColor ? unvisited : visited) : new ColorValue(visited.R, visited.G, visited.B, unvisited.A);

    // The visited cascade for the shapes of an inline svg inside a visited link, for fill and stroke; null when no link around it is visited.
    private Func<Node, ComputedStyle?>? VisitedSvgStyles(Node svg, StyleSource styles) =>
        VisitedLinks is { } visited && !styles.IsNull && InVisitedLink(svg, visited) ? n => styles.GetVisitedStyle(n) : null;

    private static bool IsLinkElement(Node element) =>
        (element.LocalName.Equals("a", StringComparison.Ordinal) || element.LocalName.Equals("area", StringComparison.Ordinal)) && element.HasAttribute("href");

    private static bool InVisitedLink(Node element, Func<Node, bool> visitedLinks)
    {
        for (Node n = element; n.IsElement; n = n.Parent)
        {
            if (IsLinkElement(n) && visitedLinks(n))
            {
                return true;
            }
        }

        return false;
    }
}
