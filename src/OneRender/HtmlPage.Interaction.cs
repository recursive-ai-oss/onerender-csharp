using System.Threading;
using OneRender.Style;
using OneRender.Text;
using OneRender.Tree;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Css;

namespace OneRender;

public sealed partial class HtmlPage
{
    // A page for the same document under a new cascade (another hover, focus or active element), keeping the host's scroll positions.
    internal HtmlPage Rebuild(DocumentStyles styles, CancellationToken cancellationToken, double now = 0) =>
        Build(Document, styles, Options, Scroll, null, cancellationToken, _updater is not null, Motion, Styled, now, double.NaN, Form, TextOverrides, ContentOverrides);

    internal PipelineUpdater? Updater => _updater;

    /// <summary>Whether the last in-place restyle laid anything out (false: only values paint reads changed, so the fragments are as they were).</summary>
    internal bool LastRestyleRelaid => _updater is null || (_updater.LastWork & FlushWork.Relaid) != 0;

    /// <summary>Whether this page can take a restyle in place (it was made for an interactive page).</summary>
    internal bool CanRestyleInPlace => _updater is not null;

    /// <summary>
    /// Restyles the page for a new view of the cascade without building it again: the styled nodes of the elements whose style differs
    /// are recomputed (with inheritance carried down while values change), the boxes are patched and only the subtrees that changed are
    /// laid out. Equal to <see cref="Rebuild"/> in everything the page holds.
    /// </summary>
    /// <param name="styles">The new view.</param>
    /// <param name="all">True to check every element (the view is not derived from the one the page shows).</param>
    /// <param name="cancellationToken">Cancels the work.</param>
    /// <param name="now">The animation clock, in the host's ms, for transitions and animations the change starts.</param>
    /// <param name="edit">True when the cascade changed because an element's classes or text were edited, not because of an interaction state; pages with generated-content rules are then built again.</param>
    /// <param name="textElement">The node index of an element whose single text child takes <paramref name="text"/> in the same pass, or -1.</param>
    /// <param name="text">The new text for <paramref name="textElement"/>.</param>
    /// <returns>False when the change reaches which nodes and boxes exist (a <c>display: none</c> that came or went, generated content, list markers); the page is then stale and the caller builds a new one with <see cref="Rebuild"/>.</returns>
    internal bool TryRestyle(DocumentStyles styles, bool all, CancellationToken cancellationToken, double now = 0, bool edit = false, int textElement = -1, string? text = null)
    {
        int[] changed = all ? [] : [.. styles.ChangedElements];
        return TryRestyle(new StyleSource(styles), changed, all, cancellationToken, now, edit, textElement, text);
    }

    // The same for a style source that may be live; `changed` holds the element indices whose style object differs from what the page shows (ignored when `all`).
    internal bool TryRestyle(StyleSource styles, ReadOnlySpan<int> changed, bool all, CancellationToken cancellationToken, double now = 0, bool edit = false, int textElement = -1, string? text = null, bool checkAllDisplays = false, ReadOnlySpan<int> stateRoots = default, bool containerPass = false, bool unshown = false, bool viewportOnly = false)
    {
        if (all || edit)
        {
            // The sheets may differ from the ones the page was built with.
            ReadPseudoRules(styles);
        }

        bool comparePseudo = NeedsRebuildForPseudoRules(styles);
        // List numbers depend on an item's place in its list, which a restyle does not compute again: a page that shows them takes a change in place
        // only when no changed element takes another part in numbering (the container pass has checked that already).
        bool numbered = !containerPass && Styled.HasMarkerText;
        // viewportOnly is a resize under the same cascade: no rule starts or stops to apply, so nothing counts or is numbered another way.
        if (_updater is null || _front is null || Styled.HasSplitText || (numbered && !viewportOnly && (all || edit || NumberingChanged(Styled, styles, changed))) || comparePseudo && (all || edit || (!_pseudoComparable && UncomparedPseudoRulesApply(styles))))
        {
            return false;
        }

        // A first line or letter is kept in place only while nothing reaches it: only a state change names what it reaches.
        if (Styled.HasLineSplit && (all || edit || containerPass || unshown || styles.HasInteractivePseudoElementRules || AnyInsideLineOwner(styles.Document, changed)))
        {
            return false;
        }

        // Whether a ::before, ::after or ::marker box exists, and the text it shows, are fixed when the boxes are made; an edit can change them.
        if (edit && UsesGeneratedContentRules(styles.ToSnapshot()))
        {
            return false;
        }

        StyledTree st = Styled;
        _front.CurrentStyles = styles;
        if (styles.HasInteractivePseudoElementRules)
        {
            _front.MarkRangePartsDirty();
        }

        if (all)
        {
            for (int i = 0; i < st.Count; i++)
            {
                if (!st.IsFreeSlot(i))
                {
                    st.MarkStyleDirty(i);
                }
            }
        }
        else
        {
            foreach (int index in changed)
            {
                StyledNode n = st.FindBySource(index);
                if (!n.IsNull)
                {
                    st.MarkStyleDirty(n.Index);
                }
                else
                {
                    MarkSvgOwnerDirty(st, styles.Document.GetNode(index));
                }
            }
        }

        // An edit of an element's text: its one text child takes the new characters (the styles above already know the edited snapshot).
        if (textElement >= 0 && !ApplyElementText(st, textElement, text ?? string.Empty))
        {
            return false;
        }

        // A restyle of the whole tree records no old styles, so the display kinds are read before and after.
        byte[]? displays = checkAllDisplays ? DisplayKinds(st, ref _displayScratch) : null;
        List<int>? stale = null;
        if (comparePseudo)
        {
            ComparePseudoBoxesAfterStateChange(st, styles, stateRoots, ref stale);
        }
        else if (containerPass || numbered)
        {
            // A custom property or a list property that changed can reach a pseudo-element's content without any rule for it changing.
            foreach (int index in changed)
            {
                StyledNode n = st.FindBySource(index);
                if (!n.IsNull && ComparePseudoBoxes(st, styles, n.Index, false) == PseudoChange.Rebuild)
                {
                    (stale ??= []).Add(n.Index);
                }
            }
        }

        // State can decide what counts, and only the styles from before the restyle tell whether it did.
        bool counts = !all && !containerPass && _front.UsesCounters && CountsDifferently(st, styles, changed);
        if (counts && !_front.CanRecount)
        {
            return false;
        }

        _updater.Restyle();
        if (_front.TakeGeneratedStale() || LineStyleMoved(st) )
        {
            return false;
        }

        // Another cascade may count another way, and a restyle of everything does not tell where.
        _recount = counts || (all && !viewportOnly && !containerPass && _front.UsesCounters && _front.CanRecount);

        // A change set that outgrew its list says which nodes changed no more, so transitions and animations cannot start from it: a page
        // that has any is built again, which compares the old and new trees.
        if (checkAllDisplays && st.PendingOverflowed && Motion is { } running && (running.ElementCount > 0 || AnyMotionConfigured(st)))
        {
            return false;
        }

        // Transitions and animations see the restyled elements before boxes are touched. When any of them has effects, its style row now
        // differs in content from the recorded old style (rows are rewritten under their ids), so the boxes are generated again rather
        // than compared; the walk over the styles and the cascade are still skipped. This comes before anything below gives up on the page in place:
        // the full build that follows compares against this tree, whose styles are already the new ones, so a transition not started here is lost.
        if (!unshown && Motion is { } motion && motion.RecalcPending(st, now, styles))
        {
            _updater.InvalidateBoxes();
        }

        // A new viewport starts the style table again, so the ids of the styles from before name nothing. Under the same cascade no box of a
        // numbered page comes or goes (the display kinds are compared below), and the boxes are all made again from the styled tree.
        int changes = viewportOnly && st.PendingOverflowed && (numbered || _front.UsesCounters) ? 0 : st.PendingCount;
        for (int k = 0; k < changes; k++)
        {
            if ((st.PendingKinds(k) & NodeChanges.Style) == 0)
            {
                continue;
            }

            int node = st.PendingNode(k);
            DisplayType before = st.Styles[st.OldStyleOf(node)].Display, after = st.Styles[st.StyleOf(node)].Display;
            if (st.BrokenImageChanged(node) || before.IsListItem != after.IsListItem || before.IsContents != after.IsContents
                || (QuotesChanged(st, node) && !(_recount |= _front.CanRecount)) || (ScrollPartsMayChange(st, node) && HasScrollPartRules(styles.ToSnapshot())))
            {
                return false;
            }

            // A box that comes, goes or is made differently changes which nodes exist: the element alone is built again.
            // The text boxes of an element that goes or comes are built again with it.
            if (BoxesMadeAnew(st, node) && !(containerPass && st.KindOf(node) == (byte)StyledNodeKind.Text && DisplayCameOrWent(st, st.ParentOf(node))))
            {
                if (all || edit || st.KindOf(node) != (byte)StyledNodeKind.Element || (!unshown && Motion?.NeedsRebuildToToggle(st, node) == true))
                {
                    return false;
                }

                (stale ??= []).Add(RebuiltFor(st, node));
            }
        }

        if (displays is not null && DisplayKindsDiffer(st, displays))
        {
            return false;
        }

        // An element built again in a page that numbers things must not move any number after it.
        if (stale is not null && (st.HasMarkerText || (containerPass && _sheetsCount)))
        {
            foreach (int node in stale)
            {
                if (!CountsNothing(st, styles.ToSnapshot(), node))
                {
                    return false;
                }
            }
        }

        if ((stale is not null && !TryRebuildElements(st, styles.ToSnapshot(), stale, cancellationToken)) || (_recount && !Recount(styles.ToSnapshot(), cancellationToken)))
        {
            _front.CurrentStyles = styles;
            return false;
        }

        _front.CurrentStyles = styles;

        _updater.UpdateBoxesAndLayout(cancellationToken);
        return true;
    }

    private bool CountsDifferently(StyledTree st, StyleSource styles, ReadOnlySpan<int> changed)
    {
        foreach (int source in changed)
        {
            StyledNode n = st.FindBySource(source);
            if (!n.IsNull && !_front!.CountsAsBefore(n.Index, styles))
            {
                return true;
            }
        }

        return false;
    }

    private static bool DisplayCameOrWent(StyledTree st, int node) =>
        node >= 0 && st.Styles[st.OldStyleOf(node)].Display.IsNone != st.Styles[st.StyleOf(node)].Display.IsNone;

    /// <summary>
    /// Restyles only the given scroll parts (buttons, groups, markers) in place after their state (<c>:disabled</c>, <c>:target-current</c>) changed:
    /// their styles are computed again, the boxes patched and the affected subtrees laid out. The cascade already knows the new state.
    /// </summary>
    /// <param name="styles">The new view.</param>
    /// <param name="parts">Styled node indices of the parts whose state changed.</param>
    /// <param name="now">The animation clock in ms.</param>
    /// <param name="cancellationToken">Cancels the work.</param>
    /// <returns>False when the change reaches which boxes exist (a part that came or went, a display change) or the page has other split text; the caller builds the page again.</returns>
    internal bool TryRestyleScrollParts(StyleSource styles, ReadOnlySpan<int> parts, double now, CancellationToken cancellationToken)
    {
        StyledTree st = Styled;
        if (_updater is null || _front is null || st.HasMarkerText || st.HasLineSplit || (st.HasSplitText && !st.SplitByScrollPartsOnly))
        {
            return false;
        }

        _front.CurrentStyles = styles;
        foreach (int part in parts)
        {
            st.MarkStyleDirty(part);
        }

        _updater.Restyle();
        if (_front.TakeGeneratedStale())
        {
            return false;
        }

        if (Motion is { } motion && motion.RecalcPending(st, now, styles))
        {
            _updater.InvalidateBoxes();
        }

        for (int k = 0; k < st.PendingCount; k++)
        {
            if ((st.PendingKinds(k) & NodeChanges.Style) == 0)
            {
                continue;
            }

            int node = st.PendingNode(k);
            DisplayType before = st.Styles[st.OldStyleOf(node)].Display, after = st.Styles[st.StyleOf(node)].Display;
            if (st.BrokenImageChanged(node) || before.IsNone != after.IsNone || before.IsListItem != after.IsListItem || before.IsContents != after.IsContents || SkipsContents(st, st.OldStyleOf(node)) != SkipsContents(st, st.StyleOf(node)))
            {
                return false;
            }
        }

        // The parts are patched from their new styles; generating their boxes again keeps what the painter caches per box (opacity layers) current.
        _updater.InvalidateBoxes();
        _updater.UpdateBoxesAndLayout(cancellationToken);
        return true;
    }

    // The shapes of an inline svg are not styled nodes: a change to one of them (or to a rule that reaches it) restyles the svg element, which
    // writes its markup again.
    private void MarkSvgOwnerDirty(StyledTree st, Node element)
    {
        if (!element.IsElement || element.Namespace != ElementNamespace.Svg)
        {
            return;
        }

        // The element, or one it is in, may be drawn by other svgs than its own.
        if (_front is { } front && front.IsCopiedIntoSvg(element))
        {
            front.MarkSvgBorrowers();
        }

        for (Node a = element.Parent; !a.IsNull; a = a.Parent)
        {
            StyledNode s = st.FindBySource(a.Index);
            if (!s.IsNull)
            {
                if (st.ReplacedOf(s.Index) == ReplacedKind.Svg)
                {
                    st.MarkStyleDirty(s.Index);
                }

                return;
            }
        }
    }

    private byte[] _displayScratch = [];

    private static bool AnyMotionConfigured(StyledTree st)
    {
        for (int i = 0; i < st.Capacity; i++)
        {
            if (st.IsFreeSlot(i) || st.KindOf(i) != (byte)StyledNodeKind.Element)
            {
                continue;
            }

            ref readonly ComputedValues v = ref st.Styles[st.StyleOf(i)];
            if (v.HasAnimations || Animation.AnimationController.HasTransitionsConfigured(in v))
            {
                return true;
            }
        }

        return false;
    }

    // Per styled node: whether it is display:none, a list item, display:contents or content-visibility:hidden (what decides which boxes exist); 0xFF for a free slot.
    private static byte[] DisplayKinds(StyledTree st, ref byte[] buffer)
    {
        if (buffer.Length < st.Capacity)
        {
            buffer = new byte[Math.Max(st.Capacity, buffer.Length * 2)];
        }

        for (int i = 0; i < st.Capacity; i++)
        {
            buffer[i] = st.IsFreeSlot(i) ? (byte)0xFF : KindOf(st, i);
        }

        return buffer;
    }

    private static bool SkipsContents(StyledTree st, StyleId style) => st.Styles[style].SkipsContents;

    private static byte KindOf(StyledTree st, int node)
    {
        ref readonly ComputedValues v = ref st.Styles[st.StyleOf(node)];
        DisplayType d = v.Display;
        return (byte)((d.IsNone ? 1 : 0) | (d.IsListItem ? 2 : 0) | (d.IsContents ? 4 : 0) | (v.SkipsContents ? 8 : 0));
    }

    private static bool DisplayKindsDiffer(StyledTree st, byte[] before)
    {
        for (int i = 0; i < st.Capacity; i++)
        {
            if (!st.IsFreeSlot(i) && before[i] != KindOf(st, i))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Takes a new viewport size and device pixel ratio without building the page again: the styles are computed again for the media
    /// features in <paramref name="styles"/>, the boxes follow and everything is laid out for the new initial containing block.
    /// </summary>
    /// <returns>False when the change reaches which nodes and boxes exist (a media query that shows or hides an element); the caller builds a new page with <see cref="Rebuild"/>, which reads <see cref="Options"/>.</returns>
    internal bool TryResize(HtmlPageOptions options, StyleSource styles, bool sameCascade, double now, CancellationToken cancellationToken)
    {
        Options = options;
        if (_updater is null || _front is null)
        {
            return false;
        }

        _updater.ChangeViewport(options.ViewportWidth, options.ViewportHeight, options.DevicePixelRatio);
        return TryRestyle(styles, [], true, cancellationToken, now, checkAllDisplays: true, viewportOnly: sameCascade);
    }

    /// <summary>
    /// Takes a new media environment (color scheme, forced colors, system colors) and restyles the whole tree in place, as <see cref="TryResize"/> does for a viewport:
    /// the style table drops its cached styles when one of them changed, every node is restyled and the boxes are patched.
    /// </summary>
    /// <returns>False when the change reaches which nodes and boxes exist; the caller builds a new page with <see cref="Rebuild"/>, which reads <see cref="Options"/>.</returns>
    internal bool TryChangeEnvironment(HtmlPageOptions options, StyleSource styles, double now, CancellationToken cancellationToken)
    {
        Options = options;
        if (_updater is null || _front is null)
        {
            return false;
        }

        StyleTable table = Styled.Styles;
        table.PrefersDarkScheme = options.DarkScheme;
        table.SystemColors = options.EffectiveSystemColors;
        table.ForcedColors = options.ForcedColors;
        _updater.InvalidateBoxes();
        return TryRestyle(styles, [], true, cancellationToken, now, checkAllDisplays: true);
    }

    private const int MaxMediaRuleDepth = 32;

    /// <summary>
    /// Whether the cascade built for media features <paramref name="a"/> can differ from the one for <paramref name="b"/>: false only when every
    /// media condition that gates a rule or a sheet (<c>@media</c> rules, <c>media</c> attributes of <c>style</c> and <c>link</c> elements)
    /// evaluates the same for both. Anything it cannot read with certainty (imports with conditions, nested conditional rules) counts as
    /// a difference.
    /// </summary>
    internal static bool MediaOutcomesMayDiffer(DocumentStyles styles, MediaFeatures a, MediaFeatures b)
    {
        var stack = new Stack<IEnumerator<CssNode>>();
        foreach (StyleSheetInfo info in styles.Sheets)
        {
            if (info.IsImport)
            {
                return true;
            }

            if (!info.Owner.IsNull && info.Owner.GetAttribute("media") is { Length: > 0 } attr
                && MediaQueryList.Parse(attr).Matches(a) != MediaQueryList.Parse(attr).Matches(b))
            {
                return true;
            }

            string text = info.Sheet.Text;
            if (text.Contains("@import", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            int mentions = CountOrdinalIgnoreCase(text, "@media");
            if (mentions == 0)
            {
                continue;
            }

            int seen = 0;
            stack.Push(((IEnumerable<CssNode>)info.Sheet.Rules).GetEnumerator());
            while (stack.Count > 0)
            {
                IEnumerator<CssNode> rules = stack.Peek();
                if (!rules.MoveNext())
                {
                    rules.Dispose();
                    stack.Pop();
                    continue;
                }

                CssNode node = rules.Current;
                if (node.Kind != CssNodeKind.AtRule || !node.HasBlock)
                {
                    continue;
                }

                switch (node.AtRuleKind)
                {
                    case AtRuleKind.Media:
                        seen++;
                        var query = node.Prelude.Trimmed();
                        if (MediaQueryList.Parse(query).Matches(a) != MediaQueryList.Parse(query).Matches(b))
                        {
                            return true;
                        }

                        goto case AtRuleKind.Layer;
                    case AtRuleKind.Layer:
                    case AtRuleKind.Supports:
                        if (stack.Count >= MaxMediaRuleDepth)
                        {
                            return true;
                        }

                        stack.Push(node.Rules.GetEnumerator());
                        break;
                }
            }

            if (seen != mentions)
            {
                // An @media the walk did not reach (inside a style rule, or in a rule kind it does not enter).
                return true;
            }
        }

        return false;
    }

    private static int CountOrdinalIgnoreCase(string text, string what)
    {
        int n = 0;
        for (int i = text.IndexOf(what, StringComparison.OrdinalIgnoreCase); i >= 0; i = text.IndexOf(what, i + what.Length, StringComparison.OrdinalIgnoreCase))
        {
            n++;
        }

        return n;
    }

    /// <summary>Takes a new device pixel ratio when no style or layout can depend on it: only painting snaps to device pixels.</summary>

    // @font-face rules inside @media (or in sheets that come and go with a media condition) can differ when the media features do. The
    // catalog is only touched when a sheet has both a font face and a condition, so a resize of an ordinary page never reloads a font.
    internal void RefreshFontFaces(DocumentStyles before, DocumentStyles after, CancellationToken cancellationToken)
    {
        bool faces = false, conditional = before.Sheets.Count != after.Sheets.Count;
        ScanSheets(before, ref faces, ref conditional);
        ScanSheets(after, ref faces, ref conditional);
        if (faces && conditional)
        {
            ReloadFontFaces(after, cancellationToken);
        }
    }

    // Reads the rules again, keeping the faces of those that did not change, and returns the families whose faces did.
    private HashSet<string> ReplaceFontFaces(DocumentStyles after, CancellationToken cancellationToken)
    {
        FontCatalog catalog = Options.Fonts.Catalog;
        IFontResourceResolver? saved = catalog.Resolver;
        if (Options.StylesheetBytes is { } bytes)
        {
            catalog.Resolver = new PageFontResolver(bytes, Options.BaseUrl, Options.FontPending);
        }

        try
        {
            return catalog.ReplaceFontFaces(c => AddFontFaces(after, c, after.Context.Media, cancellationToken));
        }
        finally
        {
            catalog.Resolver = saved;
        }
    }

    private void ReloadFontFaces(DocumentStyles after, CancellationToken cancellationToken)
    {
        Func<string, byte[]?>? bytes = Options.StylesheetBytes;
        FontCatalog catalog = Options.Fonts.Catalog;
        IFontResourceResolver? saved = catalog.Resolver;
        catalog.ClearFontFaces();
        if (bytes is not null)
        {
            catalog.Resolver = new PageFontResolver(bytes, Options.BaseUrl, Options.FontPending);
        }

        try
        {
            AddFontFaces(after, catalog, after.Context.Media, cancellationToken);
        }
        finally
        {
            catalog.Resolver = saved;
        }
    }

    private static void ScanSheets(DocumentStyles styles, ref bool faces, ref bool conditional)
    {
        foreach (StyleSheetInfo info in styles.Sheets)
        {
            Stylesheet t = info.Sheet;
            faces |= t.Mentions("@font-face");
            conditional |= info.IsImport || t.Mentions("@media");
        }
    }

    /// <summary>
    /// Brings the page up to date after the form state of some controls changed (a checkbox toggled, a range moved, an option selected):
    /// their styles are recomputed, the text they show is refreshed, and only what changed is laid out and painted again.
    /// </summary>
    /// <returns>False when the page cannot take the change in place and must be built again with <see cref="Rebuild"/>.</returns>
    internal bool TryApplyFormChange(ReadOnlySpan<Node> controls, StyleSource styles, ReadOnlySpan<int> changed, CancellationToken cancellationToken)
    {
        bool comparePseudo = NeedsRebuildForPseudoRules(styles);
        if (_updater is null || _front is null || Styled.HasSplitText || Styled.HasLineSplit || (comparePseudo && !_pseudoComparable && UncomparedPseudoRulesApply(styles)))
        {
            return false;
        }

        StyledTree st = Styled;
        _front.CurrentStyles = styles;
        if (styles.HasInteractivePseudoElementRules)
        {
            _front.MarkRangePartsDirty();
        }

        foreach (int index in changed)
        {
            // Controls whose `:checked`, `:disabled` or `:indeterminate` style changed, and what depends on them.
            StyledNode n = st.FindBySource(index);
            if (!n.IsNull)
            {
                st.MarkStyleDirty(n.Index);
            }
        }

        foreach (Node control in controls)
        {
            StyledNode n = st.FindBySource(control.Index);
            if (n.IsNull)
            {
                continue;
            }

            st.MarkStyleDirty(n.Index);
            _front.RefreshContent(control, n.Index);
        }

        MarkTopLayerDirty();
        List<int>? stale = null;
        if (comparePseudo)
        {
            ComparePseudoBoxesAfterStateChange(st, styles, default, ref stale);
        }

        // State can decide what counts (a checked box that resets a counter): the numbers are then given again.
        _recount = _front.UsesCounters && CountsDifferently(st, styles, changed);
        if (_recount && !_front.CanRecount)
        {
            return false;
        }

        _updater.Restyle();
        SyncTopLayer(styles);
        for (int k = 0; k < st.PendingCount; k++)
        {
            if ((st.PendingKinds(k) & NodeChanges.Style) == 0)
            {
                continue;
            }

            int node = st.PendingNode(k);
            DisplayType before = st.Styles[st.OldStyleOf(node)].Display, after = st.Styles[st.StyleOf(node)].Display;
            if (st.BrokenImageChanged(node) || before.IsNone != after.IsNone || before.IsListItem != after.IsListItem || before.IsContents != after.IsContents || SkipsContents(st, st.OldStyleOf(node)) != SkipsContents(st, st.StyleOf(node)))
            {
                return false;
            }
        }

        if ((stale is not null && !TryRebuildElements(st, styles.ToSnapshot(), stale, cancellationToken)) || (_recount && !Recount(styles.ToSnapshot(), cancellationToken)))
        {
            return false;
        }

        _updater.UpdateBoxesAndLayout(cancellationToken);
        SettleTopLayer(styles);
        return true;
    }

    /// <summary>
    /// Puts the text of an edited control on screen: its text nodes are updated and only what the new text changes is laid out again.
    /// </summary>
    /// <returns>False when the page cannot take the change in place.</returns>
    internal bool ApplyTextEdit(Node control, Forms.TextEditSession session, CancellationToken cancellationToken)
    {
        if (_updater is null || _front is null)
        {
            return false;
        }

        StyledNode n = Styled.FindBySource(control.Index);
        if (n.IsNull)
        {
            return false;
        }

        Forms.TextControls.Sync(Styled, n, session.Display, session.Placeholder);
        _updater.Restyle();
        _updater.UpdateBoxesAndLayout(cancellationToken);
        return true;
    }

    /// <summary>
    /// Puts new text into an element whose styled children are one text node and lays out only what that changes. The cascade does not
    /// depend on the text, so nothing is restyled.
    /// </summary>
    /// <returns>False when the element is not of that shape (the caller builds the page again, which reads the text from the overrides).</returns>
    internal bool TryApplyText(int sourceIndex, string text, CancellationToken cancellationToken)
    {
        if (_updater is null || _front is null || Styled.HasSplitText
            || (Styled.FindBySource(sourceIndex) is { IsNull: false } target && Styled.OutermostLineOwner(target.Index) >= 0)
            || !ApplyElementText(Styled, sourceIndex, text))
        {
            return false;
        }

        _updater.Restyle();
        _updater.UpdateBoxesAndLayout(cancellationToken);
        return true;
    }

    // The element's styled children are exactly one text node: the common label. Anything else (generated content, controls, wrappers,
    // elements that were not rendered) is left to a rebuild from the edited snapshot, which reads the text from it.
    private static bool ApplyElementText(StyledTree st, int sourceIndex, string text)
    {
        StyledNode element = st.FindBySource(sourceIndex);
        if (element.IsNull || element.Kind != StyledNodeKind.Element || element.Replaced != ReplacedKind.None)
        {
            return false;
        }

        StyledNode child = element.FirstChild;
        if (child.IsNull || child.Kind != StyledNodeKind.Text || !child.NextSibling.IsNull)
        {
            return false;
        }

        st.SetText(child, text);
        return true;
    }

    // Rules that combine a changing state with a pseudo-element (`input:hover::before`) can add or remove boxes, so a page that has any is
    // built again on every state change. Rules whose only pseudo-elements are the parts of a range (`input:hover::slider-thumb`) change no
    // box that exists: the parts are always there and only their styles move, so those pages restyle in place.
    private bool _sliderOnlyDynamic;

    internal bool NeedsRebuildForPseudoRules(StyleSource styles) => styles.HasInteractivePseudoElementRules && !_sliderOnlyDynamic;

    private static readonly string[] SliderPartNames = ["slider-thumb", "slider-track", "slider-fill", "slider-runnable-track", "range-thumb", "range-track", "range-progress"];

    private static readonly string[] OtherPseudoElementNames = ["before", "after", "marker", "placeholder", "selection", "first-line", "first-letter", "backdrop", "file-selector", "-webkit-scrollbar"];

    // True when the author sheets mention range parts and no other pseudo-element. A text scan: a false "no" only costs the in-place path.
    internal static bool DynamicPseudoRulesAreSliderOnly(StyleSource styles)
    {
        if (!styles.HasInteractivePseudoElementRules)
        {
            return false;
        }

        bool slider = false;
        foreach (StyleSheetInfo info in styles.ToSnapshot().Sheets)
        {
            if (info.Origin != StyleOrigin.Author)
            {
                continue;
            }

            Stylesheet t = info.Sheet;
            foreach (string name in OtherPseudoElementNames)
            {
                if (t.Mentions(name))
                {
                    return false;
                }
            }

            foreach (string name in SliderPartNames)
            {
                if (t.Mentions(name))
                {
                    slider = true;
                }
            }
        }

        return slider;
    }

    private System.Collections.Generic.IReadOnlyList<StyleSheetInfo>? _scannedSheets;
    private bool _generatedRules;

    // Whether an author sheet has rules for generated-content pseudo-elements (scanned once per set of sheets).
    private bool UsesGeneratedContentRules(DocumentStyles styles)
    {
        if (!ReferenceEquals(_scannedSheets, styles.Sheets))
        {
            _scannedSheets = styles.Sheets;
            _generatedRules = false;
            foreach (StyleSheetInfo info in styles.Sheets)
            {
                if (info.Origin != StyleOrigin.Author)
                {
                    continue;
                }

                Stylesheet t = info.Sheet;
                if (t.Mentions("before") || t.Mentions("after") || t.Mentions("marker") || t.Mentions("first-l")
                    || t.Mentions("counter") || t.Mentions("content"))
                {
                    _generatedRules = true;
                    break;
                }
            }
        }

        return _generatedRules;
    }
}
