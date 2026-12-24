using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Css;
using OneRender.Forms;
using OneRender.Style;

namespace OneRender.Tree;

// ::first-line (CSS2 section 5.12.1; CSS Pseudo-Elements 4 section 2.1). Which text ends up on the first line is only known at layout, so the
// front end works out what each part of a first line would look like and leaves the choice to line layout: for every block container whose
// first line is styled, the container and every inline-level node on its first-line path get a second style, the "first-line style". The
// first-line style of a node inherits from the first-line style of its parent, as if the line sat in an anonymous inline box with the
// ::first-line style (CSS2 section 5.12.1). Only the properties ::first-line allows are taken from the pseudo-element's own rules.
public sealed partial class HtmlFrontEnd
{
    // The DOM node of a styled node, or the null node for generated and anonymous ones that have no source.
    private Node NodeOfStyled(DocumentStyles styles, int idx)
    {
        int src = _tree.SourceIndexOf(idx);
        return src < 0 || src >= styles.Document.NodeCount ? default : styles.Document.GetNode(src);
    }

    private const int MaxFirstLineNodes = 8192; // per container; later inline boxes on the path keep their normal style

    private void ApplyFirstLines(DocumentStyles styles)
    {
        int count = _tree.Count;
        for (int i = 0; i < count; i++)
        {
            ApplyFirstLine(styles, i);
        }
    }

    // The same for one new subtree, outer elements before inner ones.
    private void ApplyFirstLinesUnder(DocumentStyles styles, int root)
    {
        for (int i = root; i >= 0;)
        {
            ApplyFirstLine(styles, i);
            int next = _tree.FirstChildOf(i);
            while (next < 0 && i != root)
            {
                next = _tree.NextSiblingOf(i);
                if (next < 0)
                {
                    i = _tree.ParentOf(i);
                }
            }

            i = next;
        }
    }

    private void ApplyFirstLine(DocumentStyles styles, int i)
    {
        if (_tree.IsFreeSlot(i) || (StyledNodeKind)_tree.KindOf(i) != StyledNodeKind.Element || _tree.HasFirstLine(i))
        {
            return;
        }

        Node node = NodeOfStyled(styles, i);
        ComputedStyle? line = node.IsNull || !node.IsElement ? null : styles.GetPseudoStyle(node, PseudoElementKind.FirstLine);
        if (line is null)
        {
            return;
        }

        _tree.AddLineOwner(i, styles.GetPseudoStyle(node, PseudoElementKind.FirstLetter), line);
        AssignFirstLine(styles, i, default);
    }

    // Walks down the chain of containers whose first line is the same line (a block whose first in-flow child is a block, and so on), giving
    // each the first-line style and its inline content the variants. The ::first-line rules of the outer block apply to the line wherever it
    // is, but the line's content inherits from the innermost block, not from the outer one (CSS Pseudo-Elements 4 section 2.1).
    private void AssignFirstLine(DocumentStyles styles, int container, StyleId unused)
    {
        ComputedStyle? pathRules = null;
        while (container >= 0)
        {
            Node node = NodeOfStyled(styles, container);
            ref readonly ComputedValues ov = ref _tree.Styles[_tree.StyleOf(container)];
            if (node.IsNull || !IsBlockContainer(in ov) || _tree.ReplacedOf(container) != ReplacedKind.None || Classify(node) != ControlKind.None)
            {
                return;
            }

            ComputedStyle? rules = styles.GetPseudoStyle(node, PseudoElementKind.FirstLine) ?? pathRules;
            if (rules is null)
            {
                return;
            }

            pathRules = rules;
            StyleId owner = _tree.StyleOf(container);
            StyleId resolved = Resolve(rules, owner, true, false);
            StyleId first = FirstLineOnly(owner, resolved, rules);
            _tree.SetFirstLine(container, first);
            ref readonly ComputedValues fv = ref _tree.Styles[first];
            if (fv.BackgroundColor.A > 0 || !fv.Background.Equals(ComputedValues.Initial.Background) || fv.Opacity < 1.0)
            {
                // The background of the line goes behind its content, on an anonymous inline box that carries nothing else of the container.
                StyleId anon = _tree.Styles.GetAnonymous(first, DisplayType.Inline);
                ComputedValues bg = _tree.Styles[anon];
                bg.BackgroundColor = fv.BackgroundColor;
                bg.Background = fv.Background;
                bg.Opacity = fv.Opacity;
                _tree.SetFirstLineBackground(container, _tree.Styles.Derive(anon, in bg));
            }

            container = AssignInlineVariants(styles, container, first);
        }
    }

    // The cascade hands an element the value its parent had in the normal flow, so a property the element does not declare would keep that
    // value instead of the first-line one: the inherited properties a first line changes are taken from the parent's first-line style.
    // True when the element does not set the property itself, or sets it to inherit: the line is an inline box around its content, so
    // `inherit` on an inline element of the line reaches the line's style (CSS2 section 5.12.1).
    private static bool Takes(ComputedStyle cs, string property)
    {
        if (!cs.IsDeclared(property))
        {
            return true;
        }

        return cs.IsExplicitInherit(property);
    }

    private StyleId InheritUndeclared(ComputedStyle cs, StyleId resolved, StyleId parent, StyleId normalParent)
    {
        StyleTable table = _tree.Styles;
        ComputedValues v = table[resolved];
        ref readonly ComputedValues p = ref table[parent];
        if (Takes(cs, "color")) { v.Color = p.Color; }
        if (Takes(cs, "font-family")) { v.FontFamily = p.FontFamily; }
        if (Takes(cs, "font-size")) { v.FontSize = p.FontSize; }
        if (Takes(cs, "font-weight")) { v.FontWeight = p.FontWeight; }
        if (Takes(cs, "font-style")) { v.FontStyle = p.FontStyle; }
        if (Takes(cs, "font-stretch")) { v.FontStretch = p.FontStretch; }
        if (Takes(cs, "line-height")) { v.LineHeight = p.LineHeight; }
        if (Takes(cs, "letter-spacing")) { v.LetterSpacing = p.LetterSpacing; }
        if (Takes(cs, "word-spacing")) { v.WordSpacing = p.WordSpacing; }
        if (Takes(cs, "text-transform")) { v.TextTransform = p.TextTransform; }
        if (Takes(cs, "text-shadow")) { v.TextShadow = p.TextShadow; }

        // The properties below do not inherit, so an explicit inherit takes the parent element's own computed value, not the first-line
        // style that the line's background and opacity live in (CSS Cascade 4 section 7.2).
        ref readonly ComputedValues n = ref table[normalParent];
        if (cs.IsExplicitInherit("background-color")) { v.BackgroundColor = n.BackgroundColor; }
        if (cs.IsExplicitInherit("background-image") || cs.IsExplicitInherit("background-repeat") || cs.IsExplicitInherit("background-position-x")
            || cs.IsExplicitInherit("background-size") || cs.IsExplicitInherit("background-origin") || cs.IsExplicitInherit("background-clip") || cs.IsExplicitInherit("background-attachment"))
        {
            v.Background = n.Background;
        }

        if (cs.IsExplicitInherit("opacity")) { v.Opacity = n.Opacity; }
        return table.Derive(resolved, in v);
    }

    // CSS Pseudo-Elements 4 section 2.1: font properties, color, opacity, background, word and letter spacing, text decoration and shadow,
    // text-transform, line-height and vertical-align apply to ::first-line; everything else stays the element's own.
    private StyleId FirstLineOnly(StyleId owner, StyleId resolved, ComputedStyle rules)
    {
        StyleTable table = _tree.Styles;
        ComputedValues v = table[owner];
        ref readonly ComputedValues r = ref table[resolved];
        bool font = rules.IsDeclared("font");
        if (font || rules.IsDeclared("font-family")) { v.FontFamily = r.FontFamily; }
        if (font || rules.IsDeclared("font-size")) { v.FontSize = r.FontSize; }
        if (font || rules.IsDeclared("font-weight")) { v.FontWeight = r.FontWeight; }
        if (font || rules.IsDeclared("font-style")) { v.FontStyle = r.FontStyle; }
        if (font || rules.IsDeclared("font-stretch")) { v.FontStretch = r.FontStretch; }
        if (font || rules.IsDeclared("line-height")) { v.LineHeight = r.LineHeight; }
        if (rules.IsDeclared("font-variation-settings")) { v.FontVariationSettings = r.FontVariationSettings; }
        if (rules.IsDeclared("font-optical-sizing")) { v.FontOpticalSizingNone = r.FontOpticalSizingNone; }
        if (rules.IsDeclared("font-kerning")) { v.FontKerningNone = r.FontKerningNone; }
        if (rules.IsDeclared("font-synthesis-weight") || rules.IsDeclared("font-synthesis-style")) { v.FontSynthesisOff = r.FontSynthesisOff; }
        // The first-line style stands for an anonymous inline box, so only a vertical-align given to ::first-line itself applies to it, not
        // the container's own.
        if (rules.IsDeclared("vertical-align")) { v.VerticalAlign = r.VerticalAlign; v.VerticalAlignOffset = r.VerticalAlignOffset; }
        else { v.VerticalAlign = VerticalAlignKind.Baseline; v.VerticalAlignOffset = default; }
        if (rules.IsDeclared("letter-spacing")) { v.LetterSpacing = r.LetterSpacing; }
        if (rules.IsDeclared("word-spacing")) { v.WordSpacing = r.WordSpacing; }
        if (rules.IsDeclared("color")) { v.Color = r.Color; }
        if (rules.IsDeclared("opacity")) { v.Opacity = r.Opacity; }
        if (rules.IsDeclared("background") || rules.IsDeclared("background-color")) { v.BackgroundColor = r.BackgroundColor; }
        if (rules.IsDeclared("background") || rules.IsDeclared("background-image") || rules.IsDeclared("background-repeat") || rules.IsDeclared("background-position-x")
            || rules.IsDeclared("background-size") || rules.IsDeclared("background-origin") || rules.IsDeclared("background-clip") || rules.IsDeclared("background-attachment"))
        {
            v.Background = r.Background;
        }

        if (rules.IsDeclared("text-transform")) { v.TextTransform = r.TextTransform; }
        if (rules.IsDeclared("text-shadow")) { v.TextShadow = r.TextShadow; }
        if (rules.IsDeclared("text-decoration") || rules.IsDeclared("text-decoration-line"))
        {
            v.TextDecorationLine = r.TextDecorationLine;
            v.TextDecorationStyle = r.TextDecorationStyle;
            v.TextDecorationColor = r.TextDecorationColor;
            v.TextDecorationThickness = r.TextDecorationThickness;
        }

        if (rules.IsDeclared("text-underline-offset")) { v.TextUnderlineOffset = r.TextUnderlineOffset; }
        if (rules.IsDeclared("text-underline-position")) { v.TextUnderlinePosition = r.TextUnderlinePosition; }
        return table.Derive(owner, in v);
    }

    // Gives the inline-level nodes on the container's first-line path their first-line styles. Returns the styled index of the block child
    // that holds the first line instead (an in-flow block before any inline content), or -1.
    private int AssignInlineVariants(DocumentStyles styles, int container, StyleId containerFirstLine)
    {
        int budget = MaxFirstLineNodes;
        int n = _tree.FirstChildOf(container);
        int depth = 0;
        bool sawInline = false;
        while (n >= 0)
        {
            bool descend = false;
            var kind = (StyledNodeKind)_tree.KindOf(n);
            switch (kind)
            {
                case StyledNodeKind.Text:
                    sawInline |= !_tree.TextOf(n).IsWhiteSpace();
                    break;
                case StyledNodeKind.Before:
                case StyledNodeKind.After:
                case StyledNodeKind.Element:
                {
                    ref readonly ComputedValues v = ref _tree.Styles[_tree.StyleOf(n)];
                    if (v.Display.IsNone || v.IsOutOfFlow)
                    {
                        break;
                    }

                    if (v.Display.IsBlockLevel)
                    {
                        if (depth == 0 && !sawInline && kind == StyledNodeKind.Element)
                        {
                            return n; // the first line is this block's
                        }

                        return -1;
                    }

                    sawInline = true;
                    if (!v.Display.IsContents && (_tree.ReplacedOf(n) != ReplacedKind.None || !IsFlowChild(in v)))
                    {
                        break; // atomic inline: its inside is not part of the line's style
                    }

                    if (--budget < 0)
                    {
                        return -1;
                    }

                    StyleId parent = _tree.ParentOf(n) == container ? containerFirstLine : _tree.FirstLineOf(_tree.ParentOf(n));
                    if (parent.IsNone)
                    {
                        break;
                    }

                    ComputedStyle? cs = kind == StyledNodeKind.Element
                        ? styles.GetStyle(NodeOfStyled(styles, n))
                        : styles.GetPseudoStyle(styles.Document.GetNode(_tree.SourceIndexOf(_tree.ParentOf(n))), kind == StyledNodeKind.Before ? PseudoElementKind.Before : PseudoElementKind.After);
                    if (cs is null)
                    {
                        break;
                    }

                    _tree.SetFirstLine(n, InheritUndeclared(cs, Resolve(cs, parent, true, false), parent, _tree.ParentOf(n) == container ? _tree.StyleOf(container) : _tree.StyleOf(_tree.ParentOf(n))));
                    descend = kind == StyledNodeKind.Element && _tree.FirstChildOf(n) >= 0;
                    break;
                }
            }

            if (descend)
            {
                n = _tree.FirstChildOf(n);
                depth++;
                continue;
            }

            while (n >= 0 && _tree.NextSiblingOf(n) < 0 && depth > 0)
            {
                n = _tree.ParentOf(n);
                depth--;
            }

            n = n >= 0 ? _tree.NextSiblingOf(n) : -1;
        }

        return -1;
    }
}
