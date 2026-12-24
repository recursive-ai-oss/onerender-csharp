using System.Linq;
using System.Text;
using OneRender.Style;
using OneRender.Tree;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Css;

namespace OneRender;

/// <summary>
/// What a build reads from the style sheets themselves, rather than from computed styles. When the sheets of a page change, the page is
/// kept only if none of it changed: every computed style is then computed again, and only what differs is built and laid out again.
/// </summary>
public sealed partial class HtmlPage
{
    private const int MaxSheetRuleDepth = 32;

    // The names of the @keyframes rules the last sheet change added, removed or edited.
    private HashSet<string>? _changedKeyframes;

    private (IReadOnlyList<StyleSheetInfo> Sheets, SheetRules Rules)? _lastSheetRules;

    // The font rules the last sheet change added, removed or edited, while no family they name is known to be in use.
    private List<string>? _changedFontRules;

    /// <summary>Takes a new set of style sheets. Returns why the page has to be built again, or null when it can be restyled in place.</summary>
    internal string? TakeSheets(DocumentStyles before, DocumentStyles after, CancellationToken cancellationToken)
    {
        // What was read of the new sheets the last time is what the old ones hold now.
        SheetRules was = _lastSheetRules is { } last && ReferenceEquals(last.Sheets, before.Sheets) ? last.Rules : SheetRules.Read(before, cancellationToken);
        SheetRules now = SheetRules.Read(after, cancellationToken);
        _lastSheetRules = (after.Sheets, now);
        _changedKeyframes = SheetRules.ChangedNames(was.Keyframes, now.Keyframes);

        // CSS Fonts 4 section 4.1: a face that came or went changes how text is shaped although no computed style differs. Only text set in
        // its family shows it: that is asked once the styles are computed. A name written with escapes cannot be looked for.
        _changedFontRules = null;
        if (!was.Fonts.SequenceEqual(now.Fonts, StringComparer.Ordinal))
        {
            ReloadFontFaces(after, cancellationToken);
            var moved = new HashSet<string>(was.Fonts, StringComparer.Ordinal);
            moved.SymmetricExceptWith(now.Fonts);
            if (moved.Count == 0 || moved.Any(rule => rule.Contains('\\', StringComparison.Ordinal)))
            {
                return "font rules";
            }

            _changedFontRules = [.. moved];
        }

        if (!was.CounterStyles.Equals(now.CounterStyles, StringComparison.Ordinal))
        {
            return "counter style rules";
        }

        if (!was.Properties.Equals(now.Properties, StringComparison.Ordinal))
        {
            return "registered properties";
        }

        // Position options are read from the rules at layout time. A rule that changed under a box that names it leaves no trace in the
        // box's style, so only a build notices; other boxes take the new rules when they are next laid out.
        PositionTryRules? options = PositionTryRules.Scan(after, after.Context.Media, cancellationToken);
        if (PositionTryRules.ChangedNames(Styled.PositionTryRules, options) is { } edited)
        {
            if (NamesPositionOption(Styled, edited))
            {
                return "position-try rules";
            }

            Styled.PositionTryRules = options;
        }

        if (_front is null || _front.SheetUseChanged(after))
        {
            return "sheets count, quote or take strings differently";
        }

        // What the old sheets said still counts: boxes and split text made under their rules are on the page now.
        bool withBoxes = _rulesBuiltWithBoxes, selectParts = _selectPartRules, lines = _lineRules, fileButton = _fileButtonRules, backdrop = _backdropRules;
        ReadPseudoRules(new StyleSource(after));
        _lineRules |= lines;
        _fileButtonRules |= fileButton;
        _backdropRules |= backdrop;
        _selectPartRules |= selectParts;
        return withBoxes || _rulesBuiltWithBoxes || (_selectPartRules && HasSelect(after.Document)) ? "pseudo-elements built with the boxes" : null;
    }

    private static bool NamesPositionOption(StyledTree st, HashSet<string> names)
    {
        for (int i = 0; i < st.Capacity; i++)
        {
            if (st.IsFreeSlot(i))
            {
                continue;
            }

            ref readonly ComputedValues v = ref st.Styles[st.StyleOf(i)];
            if (v.Display.IsNone || v.AnchorData?.Fallbacks is not { } fallbacks)
            {
                continue;
            }

            foreach (TryOption option in fallbacks)
            {
                if (option.Name is not null && names.Contains(option.Name))
                {
                    return true;
                }
            }
        }

        return false;
    }

    // An element that names a keyframes rule which came, went or changed is looked at again although its style is the same: it may start
    // an animation now (CSS Animations 1 section 3). Running ones keep their keyframes, as they do when the page is built again.
    // Whether text on the page may be set in a family that changed font rules name; an svg picture takes its fonts from its own markup.
    private static bool UsesChangedFont(StyledTree st, List<string> rules)
    {
        var seen = new HashSet<FontFamilyList>(ReferenceEqualityComparer.Instance);
        for (int i = 0; i < st.Capacity; i++)
        {
            if (st.IsFreeSlot(i))
            {
                continue;
            }

            if (st.ReplacedOf(i) == ReplacedKind.Svg)
            {
                return true;
            }

            FontFamilyList families = st.Styles[st.StyleOf(i)].FontFamily;
            if (!seen.Add(families))
            {
                continue;
            }

            for (int k = 0; k < families.Count; k++)
            {
                if (!families.IsGeneric(k) && rules.Exists(rule => rule.Contains(families[k], StringComparison.OrdinalIgnoreCase)))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private bool RevisitChangedKeyframes(StyledTree st, Animation.AnimationController motion, double now)
    {
        if (_changedKeyframes is not { Count: > 0 } changed)
        {
            return false;
        }

        List<int>? named = null;
        for (int i = 0; i < st.Capacity; i++)
        {
            if (st.IsFreeSlot(i) || !st.Styles[st.StyleOf(i)].HasAnimations)
            {
                continue;
            }

            foreach (string? name in st.Styles[st.StyleOf(i)].AnimationName)
            {
                if (name is not null && changed.Contains(name))
                {
                    (named ??= []).Add(i);
                    break;
                }
            }
        }

        return named is not null && motion.Revisit(st, named, now);
    }

    private readonly record struct SheetRules(List<string> Fonts, string CounterStyles, string Properties, Dictionary<string, string> Keyframes)
    {
        private static readonly string[] s_words = ["@font-", "@counter-style", "@property", "keyframes"];

        public static SheetRules Read(DocumentStyles styles, CancellationToken cancellationToken)
        {
            var fonts = new List<string>();
            var counters = new StringBuilder();
            var properties = new StringBuilder();
            var keyframes = new Dictionary<string, string>(StringComparer.Ordinal);
            var stack = new Stack<(IEnumerator<CssNode> Rules, string Conditions)>();
            foreach (StyleSheetInfo info in styles.Sheets)
            {
                bool relevant = false;
                foreach (string word in s_words)
                {
                    relevant |= info.Sheet.Mentions(word);
                }

                if (!relevant)
                {
                    continue;
                }

                string media = info.Owner.IsNull ? string.Empty : info.Owner.GetAttribute("media") ?? string.Empty;
                stack.Push((((IEnumerable<CssNode>)info.Sheet.Rules).GetEnumerator(), info.Url + "\n" + media + "\n"));
                while (stack.Count > 0)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    (IEnumerator<CssNode> rules, string conditions) = stack.Peek();
                    if (!rules.MoveNext())
                    {
                        rules.Dispose();
                        stack.Pop();
                        continue;
                    }

                    CssNode node = rules.Current;
                    if (node.Kind != CssNodeKind.AtRule)
                    {
                        continue;
                    }

                    AtRuleKind kind = node.AtRuleKind;
                    if (kind == AtRuleKind.Keyframes)
                    {
                        string name = node.PreludeText.Trim().ToString().Trim('"', '\'');
                        keyframes[name] = keyframes.GetValueOrDefault(name) + conditions + node.ToString();
                    }
                    else if (node.NameEqualsIgnoreCase("font-face") || node.NameEqualsIgnoreCase("font-feature-values") || node.NameEqualsIgnoreCase("font-palette-values"))
                    {
                        fonts.Add(string.Concat(conditions, node.Raw));
                    }
                    else if (node.NameEqualsIgnoreCase("counter-style"))
                    {
                        counters.Append(conditions).Append(node.Raw);
                    }
                    else if (node.NameEqualsIgnoreCase("property"))
                    {
                        properties.Append(node.Raw);
                    }
                    else if (node.HasBlock && stack.Count < MaxSheetRuleDepth)
                    {
                        stack.Push((node.Rules.GetEnumerator(), conditions + node.Name + " " + node.PreludeText.ToString() + "\n"));
                    }
                }
            }

            return new SheetRules(fonts, counters.ToString(), properties.ToString(), keyframes);
        }

        public static HashSet<string> ChangedNames(Dictionary<string, string> was, Dictionary<string, string> now)
        {
            var changed = new HashSet<string>(StringComparer.Ordinal);
            foreach ((string name, string text) in was)
            {
                if (!now.TryGetValue(name, out string? other) || !other.Equals(text, StringComparison.Ordinal))
                {
                    changed.Add(name);
                }
            }

            foreach (string name in now.Keys)
            {
                if (!was.ContainsKey(name))
                {
                    changed.Add(name);
                }
            }

            return changed;
        }
    }
}
