using System;
using System.Collections.Generic;
using OneRender.Forms;
using OneRender.Style;
using OneRender.Tree;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Css;

namespace OneRender;

public sealed partial class HtmlPage
{
    // Pseudo-elements whose boxes or styles the comparison below does not follow. A page with a rule reading a state and naming one of them is
    // built again when states change.
    private static readonly string[] UncomparedPseudoNames = [":first-line", ":first-letter", "::scroll-", "::column", "::file-selector", "::-webkit-file-upload", "::backdrop", "::picker", "::checkmark"];

    private bool _pseudoComparable;
    private bool _sheetsUseHas;

    private void ReadPseudoRules(StyleSource styles)
    {
        _sliderOnlyDynamic = DynamicPseudoRulesAreSliderOnly(styles);
        _pseudoComparable = false;
        _sheetsUseHas = false;
        if (!styles.HasInteractivePseudoElementRules)
        {
            return;
        }

        _pseudoComparable = true;
        foreach (StyleSheetInfo info in styles.ToSnapshot().Sheets)
        {
            if (info.Origin != StyleOrigin.Author)
            {
                continue;
            }

            string text = info.Sheet.Text;
            _sheetsUseHas |= text.Contains(":has(", StringComparison.OrdinalIgnoreCase);
            foreach (string name in UncomparedPseudoNames)
            {
                if (text.Contains(name, StringComparison.OrdinalIgnoreCase))
                {
                    _pseudoComparable = false;
                }
            }
        }
    }

    /// <summary>
    /// Whether a view in which any style may differ can be shown by computing every styled node again. Rules for pseudo-elements that
    /// this does not follow keep a page from it only when the page has something they could apply to.
    /// </summary>
    internal bool CanTakeFullRestyle(DocumentStyles view)
    {
        if (Styled.HasSplitText || Form.TopLayerCount > 0)
        {
            return false;
        }

        bool lines = false, files = false;
        foreach (StyleSheetInfo info in view.Sheets)
        {
            if (info.Origin != StyleOrigin.Author)
            {
                continue;
            }

            string text = info.Sheet.Text;
            foreach (string name in s_builtWithBoxes)
            {
                if (text.Contains(name, StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }
            }

            lines |= text.Contains(":first-line", StringComparison.OrdinalIgnoreCase) || text.Contains(":first-letter", StringComparison.OrdinalIgnoreCase);
            files |= text.Contains("::file-selector", StringComparison.OrdinalIgnoreCase) || text.Contains("::-webkit-file-upload", StringComparison.OrdinalIgnoreCase);
        }

        if (!lines && !files)
        {
            return true;
        }

        Document document = view.Document;
        for (int i = 0; i < document.NodeCount; i++)
        {
            Node node = document.GetNode(i);
            if (!node.IsElement)
            {
                continue;
            }

            if (files && node.LocalName == "input" && string.Equals(node.GetAttribute("type"), "file", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            if (lines && (view.GetPseudoStyle(node, PseudoElementKind.FirstLine) is not null || view.GetPseudoStyle(node, PseudoElementKind.FirstLetter) is not null))
            {
                return false;
            }
        }

        return true;
    }

    private static readonly string[] s_builtWithBoxes = ["::scroll-", "::column", "::picker", "::checkmark"];

    private enum PseudoChange
    {
        None,
        Rebuild,
    }

    // Whether the ::before, ::after and ::marker boxes of an element are still the ones its cascade asks for. A box whose style alone moved is
    // marked for restyle; Rebuild says a box comes, goes or shows other content, so the element is built again.
    private static PseudoChange ComparePseudoBoxes(StyledTree st, StyleSource styles, int node, bool attributesChanged)
    {
        if (st.ReplacedOf(node) != ReplacedKind.None)
        {
            return PseudoChange.None;
        }

        int before = -1, after = -1, marker = -1;
        for (int c = st.FirstChildOf(node); c >= 0; c = st.NextSiblingOf(c))
        {
            switch ((StyledNodeKind)st.KindOf(c))
            {
                case StyledNodeKind.Before:
                    before = c;
                    break;
                case StyledNodeKind.After:
                    after = c;
                    break;
                case StyledNodeKind.Marker:
                    marker = c;
                    break;
            }
        }

        Node element = styles.Document.GetNode(st.SourceIndexOf(node));
        ref readonly ComputedValues own = ref st.Styles[st.StyleOf(node)];
        if (own.Display.IsNone || own.Control is not (ControlKind.None or ControlKind.Button))
        {
            return PseudoChange.None; // no boxes of its own to generate into
        }

        if (Compare(st, styles, element, PseudoElementKind.Before, before, attributesChanged) == PseudoChange.Rebuild
            || Compare(st, styles, element, PseudoElementKind.After, after, attributesChanged) == PseudoChange.Rebuild)
        {
            return PseudoChange.Rebuild;
        }

        return own.Display.IsListItem ? Compare(st, styles, element, PseudoElementKind.Marker, marker, attributesChanged) : PseudoChange.None;
    }

    private static PseudoChange Compare(StyledTree st, StyleSource styles, Node element, PseudoElementKind kind, int box, bool attributesChanged)
    {
        ComputedStyle? now = styles.GetPseudoStyle(element, kind);
        if (box < 0)
        {
            return now is null || now.Display.Kind == DisplayKind.None || now.GetPropertyValue("content") is "none" or "normal" ? PseudoChange.None : PseudoChange.Rebuild;
        }

        ComputedStyle? then = st.ComputedSourceOf(box);
        if (ReferenceEquals(then, now))
        {
            return PseudoChange.None;
        }

        if (then is null || now is null)
        {
            return PseudoChange.Rebuild;
        }

        string content = now.GetPropertyValue("content");
        if (attributesChanged && content.Contains("attr(", StringComparison.OrdinalIgnoreCase))
        {
            return PseudoChange.Rebuild;
        }

        if (then.ValueEquals(now))
        {
            return PseudoChange.None;
        }

        if (!string.Equals(then.GetPropertyValue("content"), content, StringComparison.Ordinal) || !then.Display.Equals(now.Display))
        {
            return PseudoChange.Rebuild;
        }

        st.MarkStyleDirty(box);
        return PseudoChange.None;
    }

    // The elements whose pseudo-element boxes a state change can move: those whose state changed, what is inside them and what follows them
    // (descendant and sibling combinators). With :has() in a sheet, or with no such list, every element.
    private void ComparePseudoBoxesAfterStateChange(StyledTree st, StyleSource styles, ReadOnlySpan<int> stateRoots, ref List<int>? stale)
    {
        var stack = new Stack<int>();
        if (stateRoots.IsEmpty || _sheetsUseHas)
        {
            stack.Push(0);
        }
        else
        {
            foreach (int source in stateRoots)
            {
                StyledNode root = st.FindBySource(source);
                for (int n = root.IsNull ? -1 : root.Index; n >= 0; n = st.NextSiblingOf(n))
                {
                    stack.Push(n);
                }
            }
        }

        var seen = new HashSet<int>();
        while (stack.Count > 0)
        {
            int node = stack.Pop();
            if (!seen.Add(node))
            {
                continue;
            }

            for (int c = st.FirstChildOf(node); c >= 0; c = st.NextSiblingOf(c))
            {
                if (st.KindOf(c) == (byte)StyledNodeKind.Element)
                {
                    stack.Push(c);
                }
                else if (st.KindOf(c) == (byte)StyledNodeKind.Text && st.SourceIndexOf(c) < 0 && st.Styles[st.StyleOf(node)].Control != ControlKind.None)
                {
                    st.MarkStyleDirty(c); // a placeholder takes its colour from the control's ::placeholder rules
                }
            }

            if (st.KindOf(node) == (byte)StyledNodeKind.Element && st.SourceIndexOf(node) >= 0 && ComparePseudoBoxes(st, styles, node, false) == PseudoChange.Rebuild)
            {
                (stale ??= []).Add(node);
            }
        }
    }
}
