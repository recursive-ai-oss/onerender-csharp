using OneRender.Style;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Css;

namespace OneRender.Tree;

// SVG 2 §13.5 (foreignObject): the HTML inside an inline svg's foreignObject is laid out, painted and hit-tested like any other content of
// the page. The svg itself stays one replaced box drawn by the SVG renderer; each foreignObject becomes an absolutely positioned child of
// that box, and layout places it from the svg's viewBox and the transforms above it once the svg's size is known (BlockLayoutEngine.Foreign.cs).
public sealed partial class HtmlFrontEnd
{
    // The most foreignObject elements one svg gives boxes to; the rest are not rendered.
    private const int MaxForeignObjects = 512;

    // The foreignObject elements AddSvg found for the svg it just made, waiting for the caller to give them a frame.
    private List<Node>? _pendingForeign;

    private static bool IsForeignObject(Node n) =>
        n.Kind == NodeKind.Element && n.Namespace == ElementNamespace.Svg && n.LocalName.Equals("foreignObject", StringComparison.Ordinal);

    // The rendered foreignObject elements of an svg in document order. Elements that are only definitions (defs, symbol, clipPath, mask, pattern,
    // marker) or that have display: none are skipped, and the walk does not enter an HTML subtree: an svg inside a foreignObject makes its own.
    private static List<Node>? CollectForeignObjects(StyleSource styles, Node svg)
    {
        List<Node>? found = null;
        Node n = svg.FirstChild;
        int guard = 0;
        while (!n.IsNull && guard++ < SvgSerializer.MaxNodes)
        {
            bool descend = false;
            if (n.Kind == NodeKind.Element && n.Namespace == ElementNamespace.Svg && !IsSvgDefinition(n.LocalName) && !IsHiddenSvgElement(styles, n))
            {
                if (IsForeignObject(n))
                {
                    if ((found ??= []).Count < MaxForeignObjects)
                    {
                        found.Add(n);
                    }
                }
                else
                {
                    descend = !n.FirstChild.IsNull;
                }
            }

            if (descend)
            {
                n = n.FirstChild;
                continue;
            }

            while (!n.IsNull)
            {
                Node next = n.NextSibling;
                if (!next.IsNull)
                {
                    n = next;
                    break;
                }

                n = n.Parent;
                if (n.Index == svg.Index)
                {
                    n = default;
                }
            }
        }

        return found;
    }

    // The drawing in document order: an svg that holds foreignObject elements is drawn in pieces cut after the root child that holds each object, so an
    // object covers what came before it and is covered by what comes after (SVG 2 §13.5). Definitions go in every piece. Within a group the shapes
    // are drawn together with the group, so an object nested in one sits above the group's other shapes.
    private void SetForeignSegments(StyleSource styles, Node svg, int idx, StyleId style, List<Node>? foreign, Func<Node, ComputedStyle, string?>? motion)
    {
        if (foreign is null || foreign.Count == 0)
        {
            _tree.SetPaintSource(idx, null);
            return;
        }

        var order = new Dictionary<int, int>();
        int count = 0;
        for (Node c = svg.FirstChild; !c.IsNull; c = c.NextSibling)
        {
            if (c.Kind == NodeKind.Element)
            {
                order[c.Index] = count++;
            }
        }

        var tops = new int[foreign.Count];
        for (int i = 0; i < tops.Length; i++)
        {
            Node a = foreign[i];
            while (!a.Parent.IsNull && a.Parent.Index != svg.Index)
            {
                a = a.Parent;
            }

            tops[i] = order.TryGetValue(a.Index, out int o) ? o : count;
        }

        ComputedValues sv = _tree.Styles[style];
        SvgLengthEnv lengths = SvgLengthsOf(_tree, style);
        string? Piece(int after, int upTo) => WithSvgReferences(svg, idx, SvgSerializer.Serialize(svg, _svgText, styles, sv.Color, sv.DarkScheme, motion, lengths: lengths, visitedStyle: VisitedSvgStyles(svg, styles), cssMask: SvgCssMaskOf(styles, style),
            rootChildFilter: n => IsSvgDefinition(n.LocalName) || (order.TryGetValue(n.Index, out int k) && k > after && k <= upTo)), styles, sv.DarkScheme);
        _tree.SetPaintSource(idx, Piece(-1, tops[0]));
        for (int i = 0; i < tops.Length; i++)
        {
            int upTo = i + 1 < tops.Length ? tops[i + 1] : int.MaxValue;
            _tree.SetForeignTail(foreign[i].Index, upTo > tops[i] ? Piece(tops[i], upTo) : null);
        }
    }

    private static bool IsSvgDefinition(string name) =>
        name is "defs" or "symbol" or "clipPath" or "mask" or "pattern" or "marker" or "filter" or "title" or "desc" or "metadata" or "style" or "script" or "linearGradient" or "radialGradient";

    private static bool IsHiddenSvgElement(StyleSource styles, Node n)
    {
        if (styles.IsNull)
        {
            return false;
        }

        ComputedStyle cs = styles.GetStyle(n);
        return cs.IsDeclared("display") && cs.GetValue("display") is { IsInitial: false } v && v.Text.Trim().Equals("none", StringComparison.OrdinalIgnoreCase);
    }

    // The svg that holds foreignObject boxes is the containing block of absolutely positioned boxes, so the boxes are clipped by it and
    // scroll with it (SVG 2 §13.5 gives the foreignObject the svg viewport as its reference).
    private StyleId ForeignHostStyle(StyleId id)
    {
        ComputedValues v = _tree.Styles[id];
        if (v.Position != PositionKind.Static)
        {
            return id;
        }

        v.Position = PositionKind.Relative;
        return _tree.Styles.Derive(id, in v);
    }

    // SVG 2 §6.4: these attributes of a foreignObject are presentation attributes of CSS properties, which an SVG element's own box has no other
    // way to receive (the shapes of an svg read them from the markup). They stand below any rule or style attribute.
    private static readonly (string Attribute, PropertyId[] Properties)[] ForeignHints =
    [
        ("clip-path", [PropertyId.ClipPath]), ("mask", [PropertyId.MaskImage]), ("filter", [PropertyId.Filter]), ("opacity", [PropertyId.Opacity]),
        ("overflow", [PropertyId.OverflowX, PropertyId.OverflowY]), ("visibility", [PropertyId.Visibility]), ("display", [PropertyId.Display]),
        ("mix-blend-mode", [PropertyId.MixBlendMode]),
    ];

    // SVG 2 §6.4 and Masking 1 §5.1: a basic shape written in an attribute takes bare numbers as user units, which CSS would reject. They become
    // pixels (a user unit is one, and zoom scales both alike); a url() is left as it is.
    internal static string UnitlessAsPixels(string text)
    {
        var sb = new System.Text.StringBuilder(text.Length + 8);
        int i = 0;
        while (i < text.Length)
        {
            char c = text[i];
            if ((c == 'u' || c == 'U') && i + 3 < text.Length && text.AsSpan(i, 4).Equals("url(", StringComparison.OrdinalIgnoreCase))
            {
                int end = text.IndexOf(')', i);
                end = end < 0 ? text.Length - 1 : end;
                sb.Append(text, i, end - i + 1);
                i = end + 1;
                continue;
            }

            bool start = i == 0 || text[i - 1] is ' ' or '(' or ',' or '\t' or '\n';
            if (start && (char.IsAsciiDigit(c) || (c is '-' or '+' or '.' && i + 1 < text.Length && (char.IsAsciiDigit(text[i + 1]) || text[i + 1] == '.'))))
            {
                int j = i + 1;
                while (j < text.Length && (char.IsAsciiDigit(text[j]) || text[j] == '.'))
                {
                    j++;
                }

                sb.Append(text, i, j - i);
                bool bare = j == text.Length || text[j] is ' ' or ')' or ',' or '\t' or '\n' or '/';
                if (bare && !(j - i == 1 && c == '0'))
                {
                    sb.Append("px");
                }

                i = j;
                continue;
            }

            sb.Append(c);
            i++;
        }

        return sb.ToString();
    }

    // The foreignObject's style again with its presentation attributes in the cascade; the given one when it has none.
    private StyleId WithForeignHints(Node element, ComputedStyle cs, StyleId id, StyleId parentStyle)
    {
        bool any = false;
        foreach ((string attribute, _) in ForeignHints)
        {
            if (element.HasAttribute(attribute))
            {
                any = true;
                break;
            }
        }

        if (!any)
        {
            return id;
        }

        _source.Reset(cs);
        foreach ((string attribute, PropertyId[] properties) in ForeignHints)
        {
            if (element.GetAttribute(attribute) is { Length: > 0 } text)
            {
                if (attribute == "clip-path")
                {
                    text = UnitlessAsPixels(text);
                }

                foreach (PropertyId property in properties)
                {
                    _source.AddHint(property, text);
                }
            }
        }

        // A second version of the style under the same key: the plain one stays for anything that asks for the element's cascade alone.
        return _tree.Styles.Compute(cs, 1, _source, parentStyle, true, false);
    }

    // The style a foreignObject box starts from; layout settles its position and size once the svg's viewport is known. SVG 2 §13.5: the
    // object's content is a block formatting context root; the UA sheet's overflow clips it to its viewport unless the author says otherwise.
    private StyleId ForeignObjectStyle(Node element, ComputedStyle cs, StyleId id, StyleId parentStyle)
    {
        id = WithForeignHints(element, cs, id, parentStyle);
        ComputedValues v = _tree.Styles[id];
        if (v.Display.IsNone)
        {
            return id;
        }

        v.Display = DisplayType.Block;
        v.Position = PositionKind.Absolute;
        v.Left = Length.Zero;
        v.Top = Length.Zero;
        v.Right = Length.Auto;
        v.Bottom = Length.Auto;
        v.MarginLeft = v.MarginTop = v.MarginRight = v.MarginBottom = Length.Zero;
        v.Floating = FloatKind.None;
        if (!element.HasAttribute("overflow") && !AppearanceDisabling.IsAuthorDeclared(cs, "overflow-x") && !AppearanceDisabling.IsAuthorDeclared(cs, "overflow-y"))
        {
            v.OverflowX = v.OverflowY = OverflowKind.Hidden;
        }

        return _tree.Styles.Derive(id, in v);
    }
}
