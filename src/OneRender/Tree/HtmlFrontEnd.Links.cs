using System.Runtime.CompilerServices;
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

        return LinkStyle(element, style, parentStyle, visited, link);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private StyleId LinkStyle(Node element, StyleId style, StyleId parentStyle, bool visited, bool link)
    {
        StyleTable table = _tree.Styles;
        bool forced = table.ForcedColors && link;
        ComputedValues v = table[style];
        bool dark = v.DarkScheme;
        SystemColorPalette? palette = table.SystemColors;
        bool auto = forced && (ForcedColorAdjustKind)v.Ext.ForcedColorAdjust == ForcedColorAdjustKind.Auto;
        // A system color the author wrote for the link's own color stays (CSS Color Adjust 1 section 3.1); everything else, a reset such as
        // `color: inherit` included, is the link color. The cascade says which it was, so no color is guessed from its value.
        bool own = auto && AuthorSystemColor(element);
        auto &= !own;
        if (auto)
        {
            SystemColors.TryResolve("LinkText", dark, palette, out ColorValue c);
            v.Color = c;
        }

        // What queries read: the unvisited style, forced colors included.
        style = table.Derive(style, in v);
        if (!visited)
        {
            return style;
        }

        _unvisitedStyle = style;
        // The visited style is read from an immutable view; one serves every link from here on.
        _current = _current.ToSnapshot();
        StyleId vid = Resolve(_current.GetVisitedStyle(element), parentStyle, !parentStyle.IsNone, parentStyle.IsNone);
        ref readonly ComputedValues w = ref table[vid];
        v.Color = Unveil(v.Color, w.Color);
        v.BackgroundColor = Unveil(v.BackgroundColor, w.BackgroundColor);
        v.BorderTopColor = Unveil(v.BorderTopColor, w.BorderTopColor);
        v.BorderRightColor = Unveil(v.BorderRightColor, w.BorderRightColor);
        v.BorderBottomColor = Unveil(v.BorderBottomColor, w.BorderBottomColor);
        v.BorderLeftColor = Unveil(v.BorderLeftColor, w.BorderLeftColor);
        v.OutlineColor = Unveil(v.OutlineColor, w.OutlineColor);
        v.ColumnRules = v.ColumnRules.WithColors(Unveil(v.ColumnRules.Colors, w.ColumnRules.Colors));
        v.RowRules = v.RowRules.WithColors(Unveil(v.RowRules.Colors, w.RowRules.Colors));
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
        visited.IsCurrentColor || unvisited.IsCurrentColor || visited.IsFunctionOfCurrentColor || unvisited.IsFunctionOfCurrentColor
            ? (visited.IsCurrentColor ? unvisited : visited) : new ColorValue(visited.R, visited.G, visited.B, unvisited.A);

    private static RuleList<ColorValue> Unveil(RuleList<ColorValue> unvisited, RuleList<ColorValue> visited)
    {
        ColorValue Pair(ColorValue[] mine, int i, ColorValue theirs) => mine.Length == 0 ? theirs : Unveil(mine[i % mine.Length], theirs);
        ColorValue[] Each(ColorValue[] mine, ColorValue[] theirs)
        {
            var result = new ColorValue[theirs.Length];
            for (int i = 0; i < result.Length; i++)
            {
                result[i] = Pair(mine, i, theirs[i]);
            }

            return result;
        }

        return new(Each(unvisited.Lead, visited.Lead), Each(unvisited.Auto, visited.Auto), Each(unvisited.Trail, visited.Trail), visited.Runs);
    }

    // The visited cascade for the shapes of an inline svg inside a visited link, for fill and stroke; null when no link around it is visited.
    private Func<Node, ComputedStyle?>? VisitedSvgStyles(Node svg, StyleSource styles) =>
        VisitedLinks is { } visited && !styles.IsNull && InVisitedLink(svg, visited) ? n => styles.GetVisitedStyle(n) : null;

    private bool AuthorSystemColor(Node element)
    {
        SpecifiedValue color = _current.GetStyle(element).GetSpecified("color");
        return color.Kind == SpecifiedKind.SystemColor && color.Origin != StyleOrigin.UserAgent;
    }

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
