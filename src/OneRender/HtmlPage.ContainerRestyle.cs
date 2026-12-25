using System;
using System.Collections.Generic;
using System.Threading;
using OneRender.Style;
using OneRender.Tree;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Css;

namespace OneRender;

// New container sizes move styles only, so the page takes them in place where the boxes it has can be patched into what a build would make.
// What a restyle does not compute again is checked here first: generated text that depends on document order (counters, list numbers) and
// pseudo-element boxes a query can bring, change or take away.
public sealed partial class HtmlPage
{
    // The computed values list numbers and counters are made from (CSS Lists 3 sections 3 and 4).
    private static readonly string[] s_numbering =
    [
        "counter-reset", "counter-increment", "counter-set", "list-style-type", "list-style-position", "list-style-image", "content",
        "direction", "writing-mode", "contain", "content-visibility", "quotes",
    ];

    private static readonly string[] s_motion = ["animation-name"];

    // The changes a page of any size takes in place.
    private const int MaxInPlaceChanges = 64;

    private IReadOnlyList<StyleSheetInfo>? _containerRuleScan;
    private bool _containerRulesReachPseudos, _containerRulesReachGenerated, _sheetsCount;

    // Whether the first build may take the container sizes in place. A page not yet shown has no earlier style for a transition to start
    // from, so declared transitions do not matter; declared animations do, since what a query shows or hides starts and stops them.
    private bool CanSettleContainersInPlace(Animation.AnimationController? motion, StyledTree? previous) =>
        CanRestyleInPlace && (motion is null || (previous is null && motion.ElementCount == 0 && !AnyAnimationNamed(Styled)));

    private static bool AnyAnimationNamed(StyledTree st)
    {
        for (int i = 0; i < st.Capacity; i++)
        {
            if (!st.IsFreeSlot(i) && st.Styles[st.StyleOf(i)].HasAnimations)
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Shows <paramref name="styles"/>, which differ from the ones on the page by their container sizes only. False when the page has to be
    /// built again; it may then be partly restyled and must not be shown.
    /// </summary>
    /// <param name="styles">The cascade under the new sizes, made from the one the page shows.</param>
    /// <param name="firstLoad">The page was never shown: no transition starts from the styles it has, and an animation a query names builds it again.</param>
    /// <param name="now">The animation clock in ms.</param>
    /// <param name="cancellationToken">Cancels the work.</param>
    internal bool TryRestyleForContainers(DocumentStyles styles, bool firstLoad, double now, CancellationToken cancellationToken)
    {
        ReadContainerRules(styles);
        if (_containerRulesReachPseudos)
        {
            return false;
        }

        // The elements the new cascade changed, plus the containers that were resized: a container's own style is the cascade's, but what
        // its descendants read from it (the size cq units resolve against) is not.
        int[] changed = [.. styles.ChangedElements, .. ChangedContainers];
        StyledTree st = Styled;

        // Where much of the page changes, patching its boxes and laying them out again costs more than building them: in place pays for the
        // later passes, which move little. A page whose sizes could be taken in place before keeps doing so whatever their number.
        if ((firstLoad || st.HasMarkerText) && changed.Length > Math.Max(MaxInPlaceChanges, st.Count / 32))
        {
            return false;
        }

        bool numbered = st.HasMarkerText || _sheetsCount;
        if (numbered || firstLoad)
        {
            foreach (int source in styles.ChangedElements)
            {
                StyledNode n = st.FindBySource(source);
                if (n.IsNull || st.ComputedSourceOf(n.Index) is not { } then)
                {
                    continue;
                }

                ComputedStyle next = styles.GetStyle(styles.Document.GetNode(source));
                if ((numbered && Differ(then, next, s_numbering)) || (firstLoad && Differ(then, next, s_motion)))
                {
                    return false;
                }
            }
        }

        if (!TryRestyle(new StyleSource(styles), changed, false, cancellationToken, now, containerPass: true, unshown: firstLoad))
        {
            return false;
        }

        ContainerPassesInPlace++;
        return true;
    }

    /// <summary>How many times new container sizes were taken without building the page again.</summary>
    internal int ContainerPassesInPlace { get; private set; }

    // Whether an element among those changed takes another part in list numbering or counters than the page shows.
    private static bool NumberingChanged(StyledTree st, StyleSource styles, ReadOnlySpan<int> changed)
    {
        foreach (int source in changed)
        {
            StyledNode n = st.FindBySource(source);
            if (!n.IsNull && st.ComputedSourceOf(n.Index) is { } then && Differ(then, styles.GetStyle(styles.Document.GetNode(source)), s_numbering))
            {
                return true;
            }
        }

        return false;
    }

    private static bool Differ(ComputedStyle then, ComputedStyle next, string[] names)
    {
        if (ReferenceEquals(then, next))
        {
            return false;
        }

        foreach (string name in names)
        {
            if (!string.Equals(then.GetPropertyValue(name), next.GetPropertyValue(name), StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    // Whether an element built again (it came, went or holds other boxes) takes no part in any numbering outside it: it is no list item
    // that comes or goes, every list item inside it belongs to a list that is inside it too, and no element or ::before and ::after in it
    // has a counter or a quotation mark of its own.
    private static bool CountsNothing(StyledTree st, StyleSource styles, int node)
    {
        int source = st.SourceIndexOf(node);
        if (source < 0 || st.Styles[st.StyleOf(node)].Display.IsListItem != st.Styles[st.OldStyleOf(node)].Display.IsListItem)
        {
            return false;
        }

        // A list item built by itself does not know its place in its list, so it may only show a marker that says nothing about it.
        ref readonly ComputedValues own = ref st.Styles[st.StyleOf(node)];
        if (own.Display.IsListItem && (own.ListStyleTypeIsString || own.ListStyleType is not ("disc" or "circle" or "square" or "none")))
        {
            return false;
        }

        var stack = new Stack<(Node Element, bool InList)>();
        stack.Push((styles.Document.GetNode(source), false));
        while (stack.Count > 0)
        {
            (Node element, bool inList) = stack.Pop();
            ComputedStyle style = styles.GetStyle(element);
            bool isList = element.Namespace == ElementNamespace.Html && element.LocalName is "ul" or "ol" or "menu";
            if (element.IsShadowHost || Counts(style, isList) || Counts(styles.GetPseudoStyle(element, PseudoElementKind.Before), false)
                || Counts(styles.GetPseudoStyle(element, PseudoElementKind.After), false)
                // The element asked about keeps its own place in the list around it.
                || (!inList && element.Index != source && style.GetPropertyValue("display").Contains("list-item", StringComparison.Ordinal)))
            {
                return false;
            }

            for (Node c = element.FirstChild; !c.IsNull; c = c.NextSibling)
            {
                if (c.IsElement)
                {
                    stack.Push((c, inList || isList));
                }
            }
        }

        return true;

        // HTML's own sheet starts the item count at each list (rendering section, lists).
        static bool Counts(ComputedStyle? s, bool isList) => s is not null
            && ((s.GetPropertyValue("counter-reset") is var reset && reset is not ("none" or "") && !(isList && reset.StartsWith("list-item", StringComparison.Ordinal) && !reset.Contains(',', StringComparison.Ordinal) && reset.Split(' ').Length <= 2))
                || s.GetPropertyValue("counter-increment") is not ("none" or "")
                || s.GetPropertyValue("counter-set") is not ("none" or "") || s.GetPropertyValue("content").Contains("quote", StringComparison.Ordinal)
                || s.GetPropertyValue("content").Contains("counter", StringComparison.Ordinal));
    }

    // Whether a rule under @container selects a pseudo-element, and whether the sheets count at all. Read once per set of sheets.
    private void ReadContainerRules(DocumentStyles styles)
    {
        if (ReferenceEquals(_containerRuleScan, styles.Sheets))
        {
            return;
        }

        _containerRuleScan = styles.Sheets;
        _containerRulesReachPseudos = _containerRulesReachGenerated = _sheetsCount = false;
        var stack = new Stack<(CssNode Rule, bool Queried, bool Generated, bool Other)>();
        foreach (StyleSheetInfo info in styles.Sheets)
        {
            if (info.Origin == StyleOrigin.UserAgent)
            {
                continue;
            }

            _sheetsCount |= info.Sheet.Mentions("counter");
            if (!info.Sheet.Mentions("@container"))
            {
                continue;
            }

            foreach (CssNode rule in info.Sheet.Rules)
            {
                stack.Push((rule, false, false, false));
            }

            while (stack.Count > 0)
            {
                (CssNode rule, bool queried, bool generated, bool other) = stack.Pop();
                if (rule.Kind == CssNodeKind.AtRule)
                {
                    queried |= rule.AtRuleKind == AtRuleKind.Container;
                }
                else
                {
                    ReadOnlySpan<char> selector = rule.PreludeText;
                    generated |= selector.Contains("::", StringComparison.Ordinal) || selector.Contains(":before", StringComparison.OrdinalIgnoreCase)
                        || selector.Contains(":after", StringComparison.OrdinalIgnoreCase);
                    other |= NamesAnotherPseudoElement(selector);
                }

                _containerRulesReachGenerated |= queried && generated;
                if (queried && other)
                {
                    _containerRulesReachPseudos = true;
                    return;
                }

                if (rule.HasBlock)
                {
                    foreach (CssNode child in rule.Rules)
                    {
                        stack.Push((child, queried, generated, other));
                    }
                }
            }
        }
    }

    // Whether a selector names a pseudo-element other than ::before, ::after and ::marker, whose boxes are the ones a restyle can compare.
    private static bool NamesAnotherPseudoElement(ReadOnlySpan<char> selector)
    {
        if (selector.Contains(":first-l", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        for (int at = selector.IndexOf("::", StringComparison.Ordinal); at >= 0; at = selector.IndexOf("::", StringComparison.Ordinal))
        {
            selector = selector[(at + 2)..];
            int end = 0;
            while (end < selector.Length && (char.IsAsciiLetterOrDigit(selector[end]) || selector[end] == '-'))
            {
                end++;
            }

            ReadOnlySpan<char> name = selector[..end];
            if (!name.Equals("before", StringComparison.OrdinalIgnoreCase) && !name.Equals("after", StringComparison.OrdinalIgnoreCase)
                && !name.Equals("marker", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }
}
