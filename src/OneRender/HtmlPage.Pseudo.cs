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
    private bool _pseudoComparable;
    private bool _sheetsReachBack;

    // Rules the comparison below does not follow: those naming pseudo-elements built with their boxes, and those that matter only when the
    // page has something for them to apply to (a first line or letter, a file control).
    private static readonly string[] s_builtWithBoxes = ["::scroll-", "::column"];
    private bool _rulesBuiltWithBoxes, _selectPartRules, _lineRules, _fileButtonRules;

    private void ReadPseudoRules(StyleSource styles)
    {
        _sliderOnlyDynamic = DynamicPseudoRulesAreSliderOnly(styles);
        _sheetsReachBack = false;
        _rulesBuiltWithBoxes = _selectPartRules = _lineRules = _fileButtonRules = false;
        foreach (StyleSheetInfo info in styles.ToSnapshot().Sheets)
        {
            if (info.Origin != StyleOrigin.Author)
            {
                continue;
            }

            Stylesheet sheet = info.Sheet;
            _sheetsReachBack |= (sheet.Mentions(":has(") || sheet.Mentions(":nth-")) && ReachesBack(sheet);
            foreach (string name in s_builtWithBoxes)
            {
                _rulesBuiltWithBoxes |= sheet.Mentions(name);
            }

            _selectPartRules |= sheet.Mentions("::picker") || sheet.Mentions("::checkmark");

            _lineRules |= sheet.Mentions(":first-line") || sheet.Mentions(":first-letter");
            _fileButtonRules |= sheet.Mentions("::file-selector") || sheet.Mentions("::-webkit-file-upload");
        }

        _pseudoComparable = styles.HasInteractivePseudoElementRules && !_rulesBuiltWithBoxes && !_selectPartRules && !_lineRules && !_fileButtonRules;
    }

    // A parsed sheet does not change, and the rules are read at every edit: each sheet is walked once.
    private Dictionary<Stylesheet, bool>? _reachBack;

    private bool ReachesBack(Stylesheet sheet)
    {
        _reachBack ??= [];
        if (!_reachBack.TryGetValue(sheet, out bool reaches))
        {
            if (_reachBack.Count >= 256)
            {
                _reachBack.Clear();
            }

            _reachBack[sheet] = reaches = PseudoRulesReachBack(sheet);
        }

        return reaches;
    }

    // Whether a rule for a pseudo-element selects through :has() or :nth-child(… of …), in its own selector or in one around it: then a state
    // change can give or take a ::before, ::after or ::marker anywhere. Such selectors on elements alone reach no further than the cascade says:
    // it names the elements whose styles they moved.
    private static bool PseudoRulesReachBack(Stylesheet sheet)
    {
        var stack = new Stack<(CssNode Node, bool Reaches, bool Pseudo)>();
        foreach (CssNode rule in sheet.Rules)
        {
            stack.Push((rule, false, false));
        }

        while (stack.Count > 0)
        {
            (CssNode node, bool reaches, bool pseudo) = stack.Pop();
            ReadOnlySpan<char> prelude = node.PreludeText;
            int nth = prelude.IndexOf(":nth-", StringComparison.OrdinalIgnoreCase);
            reaches |= prelude.Contains(":has(", StringComparison.OrdinalIgnoreCase) || (nth >= 0 && prelude[nth..].Contains("of", StringComparison.OrdinalIgnoreCase));
            // Selectors 4 section 3.6: ::before and the others that CSS 2 had may be written with one colon.
            pseudo |= prelude.Contains("::", StringComparison.Ordinal) || prelude.Contains(":before", StringComparison.OrdinalIgnoreCase)
                || prelude.Contains(":after", StringComparison.OrdinalIgnoreCase) || prelude.Contains(":first-l", StringComparison.OrdinalIgnoreCase);
            if (reaches && pseudo)
            {
                return true;
            }

            if (node.HasBlock)
            {
                foreach (CssNode inner in node.Rules)
                {
                    stack.Push((inner, reaches, pseudo));
                }
            }
        }

        return false;
    }

    // The picker and the check mark are parts of a select (CSS Forms 1): without one their rules make no box.
    private static bool HasSelect(Document document)
    {
        for (int i = 0; i < document.NodeCount; i++)
        {
            Node node = document.GetNode(i);
            if (node.IsElement && node.LocalName == "select")
            {
                return true;
            }
        }

        return false;
    }

    // Whether a pseudo-element rule the comparison does not follow has something on this page to apply to under these styles. When none
    // does, the page can be kept although its sheets name one.
    private bool UncomparedPseudoRulesApply(StyleSource styles)
    {
        bool lineRules = _lineRules;
        if (_rulesBuiltWithBoxes || (_selectPartRules && HasSelect(styles.Document)) || (lineRules && (Styled.HasSplitText || Styled.HasLineSplit)))
        {
            return true;
        }

        if (!lineRules && !_fileButtonRules)
        {
            return false;
        }

        Document document = styles.Document;
        for (int i = 0; i < document.NodeCount; i++)
        {
            Node node = document.GetNode(i);
            if (!node.IsElement)
            {
                continue;
            }

            if (_fileButtonRules && node.LocalName == "input" && string.Equals(node.GetAttribute("type"), "file", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            if (lineRules && (styles.GetPseudoStyle(node, PseudoElementKind.FirstLine) is not null || styles.GetPseudoStyle(node, PseudoElementKind.FirstLetter) is not null))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Whether a view in which any style may differ can be shown by computing every styled node again. First lines and letters are
    /// followed by the mutation that asks; what no restyle follows is built again with <see cref="AddBuiltOnFullRestyle"/>. Scroll
    /// buttons, markers and columns are boxes beside their element, which only a build of the page makes.
    /// </summary>
    internal bool CanTakeFullRestyle() => !_rulesBuiltWithBoxes && Styled.ScrollParts.Count == 0;

    // The elements a restyle of everything has to build again: those whose generated content or marker is split into pictures and
    // text, and the controls whose parts have rules of their own.
    private void AddBuiltOnFullRestyle(StyledTree st, Document document, ref List<int>? into)
    {
        bool split = st.HasSplitText;
        if (!split && !_fileButtonRules && !_selectPartRules)
        {
            return;
        }

        for (int i = 1; i < st.Capacity; i++)
        {
            if (st.IsFreeSlot(i) || st.ParentOf(i) < 0)
            {
                continue;
            }

            var kind = (StyledNodeKind)st.KindOf(i);
            if (split && kind is StyledNodeKind.Before or StyledNodeKind.After or StyledNodeKind.Marker && HoldsPicture(st, i))
            {
                (into ??= []).Add(st.ParentOf(i));
            }
            else if (kind == StyledNodeKind.Element && st.SourceIndexOf(i) >= 0)
            {
                Node node = document.GetNode(st.SourceIndexOf(i));
                if ((_selectPartRules && node.LocalName == "select")
                    || (_fileButtonRules && node.LocalName == "input" && string.Equals(node.GetAttribute("type"), "file", StringComparison.OrdinalIgnoreCase)))
                {
                    (into ??= []).Add(i);
                }
            }
        }
    }

    private static bool HoldsPicture(StyledTree st, int node)
    {
        if (st.ReplacedOf(node) != ReplacedKind.None)
        {
            return true;
        }

        for (int c = st.FirstChildOf(node); c >= 0; c = st.NextSiblingOf(c))
        {
            if (st.ReplacedOf(c) != ReplacedKind.None)
            {
                return true;
            }
        }

        return false;
    }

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
        if (own.Display.IsNone)
        {
            return PseudoChange.None; // no boxes of its own to generate into
        }

        if (Compare(st, styles, element, PseudoElementKind.Before, before, attributesChanged) == PseudoChange.Rebuild
            || Compare(st, styles, element, PseudoElementKind.After, after, attributesChanged) == PseudoChange.Rebuild)
        {
            return PseudoChange.Rebuild;
        }

        bool listStyled = own.ListStyleTypeIsString || own.ListStyleType != "none" || !own.ListStyleImage.Equals(ImageSpec.None);
        return own.Display.IsListItem ? Compare(st, styles, element, PseudoElementKind.Marker, marker, attributesChanged, listStyled) : PseudoChange.None;
    }

    private static PseudoChange Compare(StyledTree st, StyleSource styles, Node element, PseudoElementKind kind, int box, bool attributesChanged, bool listStyled = false)
    {
        // As the build does: without declared content there is no ::before or ::after box, and asking first computes nothing.
        if (box < 0 && kind is PseudoElementKind.Before or PseudoElementKind.After && !styles.HasGeneratedContent(element, kind))
        {
            return PseudoChange.None;
        }

        ComputedStyle? now = styles.GetPseudoStyle(element, kind);
        if (box < 0)
        {
            // A list item's marker has a box although its content is normal, unless list-style makes none.
            if (now is null || now.Display.Kind == DisplayKind.None)
            {
                return PseudoChange.None;
            }

            string declared = now.GetPropertyValue("content");
            return declared == "none" || (!listStyled && declared == "normal") ? PseudoChange.None : PseudoChange.Rebuild;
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

        // Values first: an element asked again mostly has the ones it had, and reading content writes it out as text. Equal values can
        // still show other text where content reads an attribute that changed.
        bool same = then.ValueEquals(now);
        if (same && !attributesChanged)
        {
            return PseudoChange.None;
        }

        string content = now.GetPropertyValue("content");
        if (attributesChanged && content.Contains("attr(", StringComparison.OrdinalIgnoreCase))
        {
            return PseudoChange.Rebuild;
        }

        if (same)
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
    // (descendant and sibling combinators), and those whose own styles changed, wherever they are. With a pseudo-element rule that selects
    // through :has(), or with no list of states, every element.
    private void ComparePseudoBoxesAfterStateChange(StyledTree st, StyleSource styles, ReadOnlySpan<int> stateRoots, ReadOnlySpan<int> changed, ref List<int>? stale)
    {
        var stack = new Stack<int>();
        var queued = new HashSet<int>();
        if (stateRoots.IsEmpty || _sheetsReachBack)
        {
            stack.Push(0);
        }
        else
        {
            foreach (int source in stateRoots)
            {
                StyledNode root = st.FindBySource(source);
                // A sibling already queued has had those after it queued too.
                for (int n = root.IsNull ? -1 : root.Index; n >= 0 && queued.Add(n); n = st.NextSiblingOf(n))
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
            }

            ComparePseudoBoxesAt(st, styles, node, ref stale);
        }

        // An element reached through :has() is in none of those places; what is inside it and changed with it is listed itself.
        if (!stateRoots.IsEmpty && !_sheetsReachBack)
        {
            foreach (int source in changed)
            {
                StyledNode n = st.FindBySource(source);
                if (!n.IsNull && !seen.Contains(n.Index))
                {
                    ComparePseudoBoxesAt(st, styles, n.Index, ref stale);
                }
            }
        }
    }

    private void ComparePseudoBoxesAt(StyledTree st, StyleSource styles, int node, ref List<int>? stale)
    {
        for (int c = st.FirstChildOf(node); c >= 0; c = st.NextSiblingOf(c))
        {
            if (st.KindOf(c) == (byte)StyledNodeKind.Text && st.SourceIndexOf(c) < 0 && st.Styles[st.StyleOf(node)].Control != ControlKind.None)
            {
                st.MarkStyleDirty(c); // a placeholder takes its colour from the control's ::placeholder rules
            }
        }

        if (st.KindOf(node) == (byte)StyledNodeKind.Element && _front is not null && _front.ScrollbarMoved(st, styles, node))
        {
            st.MarkStyleDirty(node);
        }

        if (st.KindOf(node) == (byte)StyledNodeKind.Element && st.SourceIndexOf(node) >= 0 && ComparePseudoBoxes(st, styles, node, false) == PseudoChange.Rebuild)
        {
            (stale ??= []).Add(node);
        }
    }
}
