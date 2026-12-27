using OneRender.Style;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Css;

namespace OneRender.Tree;

public sealed partial class HtmlFrontEnd
{
    // The ::-webkit-scrollbar rules are read for scroll containers, and for the root and body, which style the viewport's bars.
    private StyleId WithScrollbar(StyleId sid, int sourceIndex)
    {
        if (sourceIndex < 0 || _current.IsNull)
        {
            return sid;
        }

        Node element = _current.Document.GetNode(sourceIndex);
        CustomScrollbar? custom = ScrollbarOf(_current, element, sid);
        StyleTable table = _tree.Styles;
        if (!Equals(table[sid].CustomScrollbar, custom))
        {
            ComputedValues v = table[sid];
            v.CustomScrollbar = custom;
            sid = table.Derive(sid, in v);
        }

        if (element.Index == _current.Document.DocumentElement.Index)
        {
            table.SetRootGutters(sid);
        }

        return sid;
    }

    /// <summary>Whether the scrollbar rules now give an element's styled node other scrollbars than it holds.</summary>
    internal bool ScrollbarMoved(StyledTree tree, StyleSource styles, int node)
    {
        int source = tree.SourceIndexOf(node);
        if (source < 0)
        {
            return false;
        }

        StyleId sid = tree.StyleOf(node);
        CustomScrollbar? now = ScrollbarOf(styles, styles.Document.GetNode(source), sid);
        return !Equals(tree.Styles[sid].CustomScrollbar, now);
    }

    private CustomScrollbar? ScrollbarOf(StyleSource styles, Node element, StyleId sid)
    {
        ref readonly ComputedValues v = ref _tree.Styles[sid];
        bool viewport = element.LocalName == "body" || element.Index == styles.Document.DocumentElement.Index;
        if (!(v.IsScrollContainer || viewport) || v.Display.IsNone || v.ScrollbarWidth != ScrollbarWidthKind.Auto || !v.ScrollbarColorAuto
            || styles.GetPseudoStyle(element, PseudoElementKind.WebkitScrollbar) is null)
        {
            return null;
        }

        (double width, ScrollbarLook vertical) = ScrollbarAxisOf(styles, element, sid, ScrollbarState.Vertical);
        (double height, ScrollbarLook horizontal) = ScrollbarAxisOf(styles, element, sid, ScrollbarState.Horizontal);
        ColorValue corner = new(1, 1, 1, 1);
        if (styles.GetPseudoStyle(element, PseudoElementKind.WebkitScrollbarCorner) is { } rules)
        {
            ComputedValues c = _tree.Styles[Resolve(rules, sid, true, false)];
            corner = c.BackgroundColor.Resolve(c.Color);
        }

        return new CustomScrollbar(width, height, vertical, horizontal, corner);
    }

    private (double Size, ScrollbarLook Look) ScrollbarAxisOf(StyleSource styles, Node element, StyleId sid, ScrollbarState state)
    {
        bool vertical = state == ScrollbarState.Vertical;
        StyleTable table = _tree.Styles;
        double size = 15;
        ColorValue background = ColorValue.Transparent, track = ColorValue.Transparent, thumb = ColorValue.Transparent, border = ColorValue.Transparent;
        double borderWidth = 0, inset = 0, radius = 0, length = double.NaN, minLength = 17;
        if (styles.GetPseudoStyle(element, PseudoElementKind.WebkitScrollbar, state) is { } bar)
        {
            ComputedValues b = table[Resolve(bar, sid, true, false)];
            background = b.BackgroundColor.Resolve(b.Color);
            // Probes (Chrome): percentages give no bar, fractions of a pixel are dropped, and min and max sizes apply.
            size = b.Display.IsNone ? 0 : ScrollbarSize(vertical ? b.Width : b.Height, vertical ? b.MinWidth : b.MinHeight, vertical ? b.MaxWidth : b.MaxHeight, 15);
        }

        if (styles.GetPseudoStyle(element, PseudoElementKind.WebkitScrollbarTrack, state) is { } trackRules)
        {
            ComputedValues t = table[Resolve(trackRules, sid, true, false)];
            track = t.BackgroundColor.Resolve(t.Color);
        }

        if (styles.GetPseudoStyle(element, PseudoElementKind.WebkitScrollbarThumb, state) is { } thumbRules)
        {
            ComputedValues t = table[Resolve(thumbRules, sid, true, false)];
            if (!t.Display.IsNone)
            {
                thumb = t.BackgroundColor.Resolve(t.Color);
                borderWidth = t.BorderTopWidth;
                border = t.BorderTopColor.Resolve(t.Color);
                inset = borderWidth > 0 && t.Background.Clips[^1] != BackgroundBoxKind.BorderBox ? borderWidth : 0;
                Length r = t.BorderTopLeftRadius.Horizontal;
                radius = r.IsPx ? r.Value : r.IsPercentage ? r.Resolve(size) : 0;
                Length set = vertical ? t.Height : t.Width, min = vertical ? t.MinHeight : t.MinWidth;
                length = set.IsPx ? set.Value : double.NaN;
                minLength = min.IsPx ? min.Value : minLength;
            }
        }

        return (size, new ScrollbarLook(background, track, thumb, border, borderWidth, inset, radius, length, minLength));
    }

    private static double ScrollbarSize(Length size, Length min, Length max, double auto)
    {
        double px = size.IsAuto ? auto : size.IsPx ? size.Value : 0;
        if (max.IsPx)
        {
            px = Math.Min(px, max.Value);
        }

        if (min.IsPx)
        {
            px = Math.Max(px, min.Value);
        }

        return Math.Floor(Math.Clamp(px, 0, 1000));
    }
}
