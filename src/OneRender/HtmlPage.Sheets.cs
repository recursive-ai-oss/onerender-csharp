using System.Linq;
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

    // The feature and palette value rules the last sheet change added, removed or edited, while no family they name is known to be in use.
    private List<string>? _changedFontRules;

    // The families whose faces the last sheet change replaced, with the catalog's version from before it.
    private (HashSet<string> Families, int VersionBefore)? _fontChange;

    // Set when the sheets turned counting on for a page that was built without it: every count is then worked out once.
    private bool _countAfterSheets;

    /// <summary>True when the last sheet change replaced faces or font values: font-relative lengths of any element may then differ.</summary>
    internal bool SheetsChangedFonts => _fontChange is not null || _changedFontRules is not null;

    /// <summary>Takes a new set of style sheets. Returns why the page has to be built again, or null when it can be restyled in place.</summary>
    internal string? TakeSheets(DocumentStyles before, DocumentStyles after, CancellationToken cancellationToken)
    {
        // What was read of the new sheets the last time is what the old ones hold now.
        SheetRules was = _lastSheetRules is { } last && ReferenceEquals(last.Sheets, before.Sheets) ? last.Rules : SheetRules.Read(before, cancellationToken);
        SheetRules now = SheetRules.Read(after, cancellationToken);
        _lastSheetRules = (after.Sheets, now);
        _changedKeyframes = SheetRules.ChangedNames(was.Keyframes, now.Keyframes);

        // CSS Fonts 4 section 4.1: a face that came or went changes how text is shaped although no computed style differs. Only text set in
        // its family shows it: that text is laid out again once the styles are computed. Feature and palette values are not followed to
        // their text: a page that may use a family they name is built again.
        _changedFontRules = null;
        _fontChange = null;
        if (!was.Fonts.SequenceEqual(now.Fonts, StringComparer.Ordinal))
        {
            int version = Options.Fonts.Catalog.Version;
            _fontChange = (ReplaceFontFaces(after, cancellationToken), version);
            Styled.Styles.ForgetComputed();
            var moved = new HashSet<string>(was.Fonts, StringComparer.Ordinal);
            moved.SymmetricExceptWith(now.Fonts);
            // Rules that only changed places may have changed which of two values wins.
            List<string> values = [.. (moved.Count == 0 ? now.Fonts : moved.AsEnumerable()).Where(IsFontValuesRule)];
            if (values.Count > 0)
            {
                // A name written with escapes cannot be looked for.
                if (moved.Count == 0 || values.Exists(rule => rule.Contains('\\', StringComparison.Ordinal)))
                {
                    return "font rules";
                }

                _changedFontRules = values;
            }
        }

        HashSet<string> counterStyles = SheetRules.ChangedNames(was.CounterStyles, now.CounterStyles);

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

        if (_front is null || !_front.TryTakeSheetUse(after, out bool countNow))
        {
            return "sheets count, quote or take strings differently";
        }

        _countAfterSheets |= countNow;
        if (counterStyles.Count > 0 && !_front.TryTakeCounterStyles(after, counterStyles))
        {
            return "counter style rules";
        }

        // What the old sheets said still counts: boxes and split text made under their rules are on the page now.
        bool withBoxes = _rulesBuiltWithBoxes, selectParts = _selectPartRules, lines = _lineRules, fileButton = _fileButtonRules;
        ReadPseudoRules(new StyleSource(after));
        _lineRules |= lines;
        _fileButtonRules |= fileButton;
        _selectPartRules |= selectParts;
        // The parts of a select are made again with it, by the full restyle that follows.
        return withBoxes || _rulesBuiltWithBoxes ? "pseudo-elements built with the boxes" : null;
    }

    /// <summary>
    /// Lays out again the text set in families whose files have arrived. Every style is computed again, since font-relative units (CSS Values 4
    /// section 6.1.1) and control sizes are read from the font, and only what differs is changed. False when the page has to be built again.
    /// </summary>
    internal bool TryFontsArrived(StyleSource styles, HashSet<string> families, int versionBefore, double now, CancellationToken cancellationToken)
    {
        StyledTree st = Styled;
        if (_updater is null || _front is null || st.HasSplitText || st.HasLineSplit || HasSvgText(st))
        {
            return false;
        }

        _front.CurrentStyles = styles;
        st.Styles.ForgetComputed();
        st.RestyleEvery();
        if (!st.PendingOverflowed)
        {
            _updater.Restyle();
        }

        SyncTopLayer(styles);
        if (_front.TakeGeneratedStale())
        {
            return false;
        }

        if (st.PendingOverflowed && Motion is { ElementCount: > 0 })
        {
            return false;
        }

        if (Motion?.RecalcPending(st, now, styles) == true)
        {
            _updater.InvalidateBoxes();
        }

        RemakeSvgs(noteChange: true);

        _updater.ChangeFonts(families, versionBefore);
        _updater.UpdateBoxesAndLayout(cancellationToken);
        return true;
    }

    private static bool IsFontValuesRule(string rule) =>
        rule.Contains("@font-feature-values", StringComparison.OrdinalIgnoreCase) || rule.Contains("@font-palette-values", StringComparison.OrdinalIgnoreCase);

    // An svg picture with text of its own is drawn with the page's fonts, and nothing else tells its drawing that they changed.
    private static bool HasSvgText(StyledTree st)
    {
        for (int i = 0; i < st.Capacity; i++)
        {
            if (!st.IsFreeSlot(i) && st.ReplacedOf(i) == ReplacedKind.Svg && st.ReplacedSourceOf(i)?.Contains("<text", StringComparison.Ordinal) != false)
            {
                return true;
            }
        }

        return false;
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
    // Whether text on the page may be set in a family that changed font value rules name.
    private static bool UsesChangedFont(StyledTree st, List<string> rules)
    {
        var seen = new HashSet<FontFamilyList>(ReferenceEqualityComparer.Instance);
        for (int i = 0; i < st.Capacity; i++)
        {
            if (st.IsFreeSlot(i))
            {
                continue;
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

        bool touched = named is not null && motion.Revisit(st, named, now);
        RemakeSvgs(noteChange: true);
        return touched;
    }

    private readonly record struct SheetRules(List<string> Fonts, Dictionary<string, string> CounterStyles, Dictionary<string, string> Keyframes)
    {
        private static readonly string[] s_words = ["@font-", "@counter-style", "keyframes"];

        public static SheetRules Read(DocumentStyles styles, CancellationToken cancellationToken)
        {
            var fonts = new List<string>();
            var counters = new Dictionary<string, string>(StringComparer.Ordinal);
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
                        string name = node.PreludeText.Trim().ToString();
                        counters[name] = string.Concat(counters.GetValueOrDefault(name), conditions, node.Raw);
                    }
                    else if (node.HasBlock && stack.Count < MaxSheetRuleDepth)
                    {
                        stack.Push((node.Rules.GetEnumerator(), conditions + node.Name + " " + node.PreludeText.ToString() + "\n"));
                    }
                }
            }

            return new SheetRules(fonts, counters, keyframes);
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
