using OneRender.Forms;
using OneRender.Style;
using OneRender.Tree;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Css;
using RecursiveAI.OneHtml.Mutation;

namespace OneRender;

public sealed partial class HtmlPage
{
    // Set by the page's host while something follows text nodes themselves (design mode, a selected range): a replaced one is then removed and placed.
    internal bool KeepTextNodes { get; set; }

    // Why the last mutation was not applied in place (null when it was); read by tests and diagnostics.
    internal string? MutationFallbackReason { get; private set; }

    // Attributes the engine reads only through the cascade; any other attribute (value, src, colspan, type...) is read when boxes are made.
    private static bool AttributeIsStyleOnly(string name) =>
        name is "class" or "id" or "style" or "title" or "hidden" or "disabled" or "tabindex" or "inert" or "href" or "role" or "lang"
        || name.StartsWith("data-", StringComparison.Ordinal) || name.StartsWith("aria-", StringComparison.Ordinal);

    // A custom element's box is made from its style alone: only the global attributes the engine reads on every element matter to it.
    private static bool CustomElementAttribute(Node element, string name) =>
        element.Namespace == ElementNamespace.Html && element.LocalName.Contains('-', StringComparison.Ordinal)
        && name is not ("dir" or "popover" or "contenteditable" or "slot" or "draggable" or "is");

    // The attributes of HTML elements that something besides the cascade may read (boxes, images, controls, tables, lists, media, legacy
    // presentation). Any other name (ping, a framework's own jsaction) reaches the page only through rules and attr(), which the restyle follows.
    private static readonly System.Collections.Frozen.FrozenSet<string> s_readAttributes = System.Collections.Frozen.FrozenSet.ToFrozenSet(new[]
    {
        "abbr", "accept", "accesskey", "align", "alink", "allow", "allowfullscreen", "alt", "as", "autocapitalize", "autocomplete", "autocorrect",
        "autofocus", "autoplay", "background", "bgcolor", "border", "bordercolor", "capture", "cellpadding", "cellspacing", "char", "charoff",
        "charset", "checked", "class", "clear", "closedby", "color", "cols", "colspan", "command", "commandfor", "compact", "content",
        "contenteditable", "controls", "controlslist", "coords", "crossorigin", "data", "decoding", "default", "dir", "dirname", "disabled",
        "draggable", "enctype", "exportparts", "face", "fetchpriority", "for", "form", "formaction", "formenctype", "formmethod", "formnovalidate",
        "formtarget", "frame", "frameborder", "headers", "height", "hidden", "high", "href", "hreflang", "hspace", "http-equiv", "id", "inert",
        "inputmode", "is", "ismap", "kind", "label", "lang", "language", "leftmargin", "link", "list", "loading", "loop", "low", "marginheight",
        "marginwidth", "max", "maxlength", "media", "method", "min", "minlength", "multiple", "muted", "name", "nohref", "noshade", "novalidate",
        "nowrap", "open", "optimum", "overflow", "part", "pattern", "placeholder", "popover", "popovertarget",
        "popovertargetaction", "poster", "preload", "readonly", "referrerpolicy", "required", "reversed", "role", "rows", "rowspan",
        "rules", "sandbox", "scope", "scrolling", "selected", "shape", "shadowrootmode", "size", "sizes", "slot", "span", "spellcheck", "src",
        "srcdoc", "srclang", "srcset", "start", "step", "style", "summary", "tabindex", "target", "text", "title", "topmargin", "translate",
        "type", "usemap", "valign", "value", "vlink", "vspace", "webkitdirectory", "width", "wrap", "writingsuggestions",
    }, StringComparer.Ordinal);

    // False for an attribute that names a resource, or says how to load it, on an element that has no such resource (HTML §4.8).
    private static bool ReadsResource(string element, string name) => name switch
    {
        "src" => element is "img" or "input" or "iframe" or "embed" or "video" or "audio" or "source",
        "srcset" or "sizes" => element is "img" or "source",
        "loading" => element is "img",
        "srcdoc" => element is "iframe",
        "data" => element is "object",
        "poster" => element is "video",
        _ => true,
    };

    // A source of a picture says which image the img after it shows (HTML §4.8.1): those are the boxes it is read by. Null for any other element.
    private static Node PictureOfSource(Node element) =>
        element.Namespace == ElementNamespace.Html && element.LocalName == "source" && element.Parent is { IsElement: true, LocalName: "picture" } picture
            ? picture : default;

    // Attributes of an HTML element that change no box outside the cascade although they are not on the list of style-only names: a name
    // nothing reads, popover, the open state of a dialog (both reach boxes through the cascade), value for the elements that do not show it,
    // and the name of an input other than a radio button, which only form data reads.
    private static bool BoxesIgnore(Node element, string name) =>
        element.Namespace == ElementNamespace.Html
        && (name.Contains('-', StringComparison.Ordinal)
            || !s_readAttributes.Contains(name)
            || !ReadsResource(element.LocalName, name)
            || name == "popover"
            || (name == "open" && element.LocalName == "dialog")
            || (name == "value" && ValueIsNotShown(element))
            || (name == "name" && element.LocalName == "input" && HtmlFrontEnd.Classify(element) != ControlKind.Radio)
            // On these it only picks sheets, which is followed as a sheet change. A source element's picks a picture.
            || (name == "media" && element.LocalName is "link" or "style"));

    // The value of a box that is not an input, a bar or a list item is read by no box; a checkbox or radio button does not show its own.
    private static bool ValueIsNotShown(Node element) => element.LocalName switch
    {
        "li" or "progress" or "meter" => false,
        "input" => HtmlFrontEnd.Classify(element) is ControlKind.Checkbox or ControlKind.Radio,
        _ => true,
    };

    // Whether writing the attribute can change no box but through the cascade. The language picks hyphenation and fonts without it.
    internal static bool AttributeMovesNoBox(Node element, string name) =>
        element.Namespace == ElementNamespace.Html
            ? name != "lang" && (AttributeIsStyleOnly(name) || CustomElementAttribute(element, name) || BoxesIgnore(element, name))
            : name is "class" or "id" or "style" or "title" or "role" or "tabindex"
                || name.StartsWith("data-", StringComparison.Ordinal) || name.StartsWith("aria-", StringComparison.Ordinal);

    // The node and everything under it, walked with a list so that depth costs no stack.
    private static void AddWithDescendants(StyledTree st, int node, List<int> into)
    {
        int next = into.Count;
        into.Add(node);
        for (; next < into.Count; next++)
        {
            for (int c = st.FirstChildOf(into[next]); c >= 0; c = st.NextSiblingOf(c))
            {
                into.Add(c);
            }
        }
    }

    // A one-line text field shows its value in a text node of its own, which can be written again where it stands. With dir=auto the
    // value also decides the direction, so such a field is built again.
    private static bool FieldShowsValue(Node element, string name) =>
        name == "value" && element.Namespace == ElementNamespace.Html && element.LocalName == "input"
        && HtmlFrontEnd.Classify(element) is ControlKind.TextField or ControlKind.Password
        && !string.Equals(element.GetAttribute("dir"), "auto", StringComparison.OrdinalIgnoreCase);

    // What an img's box is made from, besides its style.
    private static bool ImageAttribute(Node element, string name) =>
        element.Namespace == ElementNamespace.Html && element.LocalName == "img" && name is "src" or "srcset" or "sizes" or "alt" or "width" or "height" or "loading" or "decoding" or "fetchpriority" or "crossorigin" or "referrerpolicy";

    // A canvas takes its size from its attributes (HTML section 4.12.5), a control or a bar shows its value, a media element has its
    // controls or not, and an element that shows a resource shows another: boxes of their own, built again alone.
    private static bool MadeAloneFor(Node element, string name) =>
        element.Namespace == ElementNamespace.Html
        && element.LocalName switch
        {
            "canvas" => name is "width" or "height",
            "input" => name is "value" or "src",
            "progress" or "meter" => name == "value",
            "video" => name is "controls" or "src" or "poster",
            "audio" => name is "controls" or "src",
            "iframe" => name is "src" or "srcdoc",
            "embed" => name == "src",
            "object" => name == "data",
            _ => false,
        };

    private bool _scannedGenerated;
    private bool _generatedPseudoRules;
    private System.Collections.Generic.IReadOnlyList<StyleSheetInfo>? _generatedScan;

    // Whether an author sheet has rules for ::before, ::after or ::marker: then whether those boxes exist depends on the cascade.
    private bool HasGeneratedPseudoRules(DocumentStyles styles)
    {
        if (!_scannedGenerated || !ReferenceEquals(_generatedScan, styles.Sheets))
        {
            _scannedGenerated = true;
            _generatedScan = styles.Sheets;
            _generatedPseudoRules = false;
            foreach (StyleSheetInfo info in styles.Sheets)
            {
                Stylesheet t = info.Sheet;
                if (info.Origin == StyleOrigin.Author && (t.Mentions("before") || t.Mentions("after")
                    || t.Mentions("marker") || t.Mentions("counter") || t.Mentions("-webkit-scrollbar")))
                {
                    _generatedPseudoRules = true;
                    break;
                }
            }
        }

        return _generatedPseudoRules;
    }

    /// <summary>
    /// Moves the page from one snapshot of a mutable document to the next without building it again: the styled tree follows the change
    /// set (removed nodes go, moved nodes move, inserted elements are built where they belong, text is replaced), the changed elements are
    /// restyled, and boxes and layout are patched. The page is always left on the new snapshot's node numbering.
    /// </summary>
    /// <returns>False when the change reaches something that is only built as a whole (a control's content, generated content that the change
    /// can create or drop, a display that came or went); the page is then stale and the caller builds a new one with <see cref="Rebuild"/>.</returns>
    internal MutationResult TryApplyMutation(DocumentChanges changes, WorkingSnapshot from, WorkingSnapshot to, ReadOnlySpan<int> oldToNew, DocumentStyles oldView, StyleSource styles,
        ReadOnlySpan<int> restyled, IReadOnlyList<int>? pseudoMayDiffer, double now, CancellationToken cancellationToken, bool fullRestyle = false, bool newRules = false, IReadOnlyList<int>? customOnly = null)
    {
        bool ok = ApplyMutation(changes, from, to, oldToNew, oldView, styles, restyled, pseudoMayDiffer, now, fullRestyle, newRules || fullRestyle, customOnly ?? [], cancellationToken);
        return new MutationResult(ok, ok ? null : MutationFallbackReason);
    }

    /// <summary>How many restyled elements the last mutation left as they were, their custom properties alone having changed.</summary>
    internal int LastKeptStyles { get; private set; }

    // The restyled elements that have to be computed again. The others differ in custom properties only and take their new style object
    // here; the pseudo-element boxes of all of them are compared as ever.
    private int[] NotKept(StyledTree st, DocumentChanges changes, WorkingSnapshot to, StyleSource styles, ReadOnlySpan<int> restyled, IReadOnlyList<int> customOnly)
    {
        var listed = new HashSet<int>(customOnly);
        foreach (AttributeChange a in changes.Attributes)
        {
            Node el = to.ToNode(a.Element);
            if (!el.IsNull)
            {
                listed.Remove(el.Index);
            }
        }

        foreach (MovedNode m in changes.Moved)
        {
            Node n = to.ToNode(m.Node);
            if (!n.IsNull)
            {
                listed.Remove(n.Index);
            }
        }

        var compute = new List<int>();
        foreach (int index in restyled)
        {
            if (listed.Contains(index))
            {
                // Without a styled node there is nothing to bring up to date: an element that is not rendered, or a shape of an inline
                // svg, whose markup is written from the standard properties.
                StyledNode sn = st.FindBySource(index);
                if (sn.IsNull || (st.KindOf(sn.Index) == (byte)StyledNodeKind.Element && _front!.TryKeepStyle(st, sn.Index, styles, Motion)))
                {
                    continue;
                }
            }

            compute.Add(index);
        }

        return [.. compute];
    }

    /// <summary>Whether a mutation was applied in place, and why not when it was not.</summary>
    internal readonly record struct MutationResult(bool Applied, string? Reason);

    /// <summary>Gives the page the new snapshot's node numbering without changing what it shows, before it is built again.</summary>
    internal void PrepareForRebuild(WorkingSnapshot to, ReadOnlySpan<int> oldToNew)
    {
        Styled.RemapSource(to.Document, oldToNew, to.Document.NodeCount);
        Motion?.RemapKeys(oldToNew, Document);
        Document = to.Document;
    }

    private const int MaxMadeAgainOfManyChanges = 256;

    private bool ApplyMutation(DocumentChanges changes, WorkingSnapshot from, WorkingSnapshot to, ReadOnlySpan<int> oldToNew, DocumentStyles oldView, StyleSource styles,
        ReadOnlySpan<int> restyled, IReadOnlyList<int>? pseudoMayDiffer, double now, bool fullRestyle, bool newRules, IReadOnlyList<int> customOnly, CancellationToken cancellationToken)
    {
        StyledTree st = Styled;
        Document doc = to.Document;
        MutationFallbackReason = null;
        _recount = _countAfterSheets;
        _countAfterSheets = false;

        // A change can restyle more nodes than the list holds by default (a new sheet on a large page, a value inherited from the root),
        // and what follows has to see each display that changed: a list that is cut off cannot be followed.
        st.ListEveryChange();

        // A text node taken out with another put in its place keeps its styled node and box, and only its characters may differ.
        List<(int Styled, Node Old, MutableNode Now)>? replacedText = ReplacedText(changes, from, to);
        HashSet<MutableNode>? kept = null;
        foreach ((_, Node old, MutableNode put) in replacedText ?? [])
        {
            (kept ??= []).Add(from.ToMutable(old));
            kept.Add(put);
        }

        // The styled nodes of what leaves or moves are found by the old numbering, before it changes.
        var removedStyled = new List<int>(changes.Removed.Count);
        foreach (RemovedNode r in changes.Removed)
        {
            StyledNode sn = from.Contains(r.Node) && kept?.Contains(r.Node) != true ? st.FindBySource(from.ToNode(r.Node).Index) : default;
            if (!sn.IsNull)
            {
                removedStyled.Add(sn.Index);
            }
        }

        // A scroll button stands beside its element and a marker in another element's group, so neither leaves or moves with it.
        bool partOwnersMove = st.ScrollParts.Count > 0 && changes.Removed.Count + changes.Moved.Count > 0 && MovesScrollPartOwners(st, changes, from);

        int[] movedStyled = changes.Moved.Count == 0 ? [] : new int[changes.Moved.Count];
        for (int i = 0; i < movedStyled.Length; i++)
        {
            MutableNode m = changes.Moved[i].Node;
            Node old = from.ToNode(m);
            movedStyled[i] = old.IsNull ? -1 : st.FindBySource(old.Index).IsNull ? -1 : st.FindBySource(old.Index).Index;
            if (movedStyled[i] < 0 && old.Kind == NodeKind.Text)
            {
                movedStyled[i] = TextStyledOf(st, old.Index);
            }
        }

        // Text nodes that were changed are found by the old numbering too (text is not renumbered by a text change, but the nodes around moved).
        var textStyled = new List<(int Styled, MutableNode Node)>(changes.Text.Count);
        foreach (TextChange t in changes.Text)
        {
            Node old = from.ToNode(t.Node);
            textStyled.Add((old.IsNull ? -1 : TextStyledOf(st, old.Index), t.Node));
        }

        st.RemapSource(doc, oldToNew, doc.NodeCount);
        Motion?.RemapKeys(oldToNew, Document);
        Document = doc;
        if (partOwnersMove)
        {
            return Fail("scroll controls");
        }

        foreach ((int styled, _, MutableNode put) in replacedText ?? [])
        {
            st.RebindText(styled, to.ToNode(put).Index);
            textStyled.Add((styled, put));
        }

        if (_updater is null || _front is null)
        {
            return Fail("no incremental pipeline");
        }

        // Nodes are placed by their neighbours in the light tree. Where a host, a slot or a shadow tree is above a change the flat tree
        // differs from it, which the placement code below does not follow: those batches build the page again. A batch that only changes
        // which nodes a host or slot shows (attach, assign, fallback) is applied by building those elements again, below.
        // The lists also name ordinary parents of inserted nodes; only hosts and slots change what the flat tree holds.
        var again = new SortedSet<int>();
        foreach (MutableNode m in changes.FlatChildrenChanged)
        {
            AddFlatChange(again, to.ToNode(m));
        }

        foreach (MutableNode m in changes.SlotsChanged)
        {
            AddFlatChange(again, to.ToNode(m));
        }

        foreach (MutableNode m in changes.ShadowRootsAttached)
        {
            AddFlatChange(again, to.ToNode(m));
        }

        if (_front.HasShadowContent || again.Count > 0)
        {
            AddHostsAboveChanges(again, st, changes, from, to, oldToNew);
        }

        // The element with a first line or letter rule that a change reaches is built again further down; the rest of the page is patched.
        var lineRoots = new HashSet<int>();
        if ((_lineRules || st.HasLineSplit)
            && !LineRulesStayOutside(st, styles, changes, to, removedStyled, movedStyled, textStyled, fullRestyle ? default : restyled, pseudoMayDiffer, fullRestyle || (newRules && _lineRules),
                replacedText?.Count == changes.Inserted.Count && replacedText.Count == changes.Removed.Count && changes.Moved.Count == 0, lineRoots))
        {
            return Fail("first line or letter");
        }

        var roots = RebuildRoots(again, changes, to);
        TakeFlatRoots(st, doc, roots);
        bool flatChanged = roots.Count > 0;

        // Fieldsets whose children came or went are built again after the restyle; like the flat roots, what is inside them is not placed.
        HashSet<int>? fieldsets = null;
        foreach (MutableNode m in changes.ChildListChanged)
        {
            AddFieldset(to.ToNode(m));
        }

        // Text that gets or loses its characters, or stops or starts being white space, changes which box of the fieldset holds it.
        foreach ((int styled, MutableNode m) in textStyled)
        {
            Node n = to.ToNode(m);
            if (!n.IsNull && n.Kind == NodeKind.Text && (styled < 0 || n.Data.IsEmpty || n.Data.IsWhiteSpace() || st.TextOf(styled).IsWhiteSpace()))
            {
                AddFieldset(n.Parent);
            }
        }

        void AddFieldset(Node parent)
        {
            Node fieldset = FieldsetToBuildAgain(parent);
            if (!fieldset.IsNull && !st.FindBySource(fieldset.Index).IsNull)
            {
                (fieldsets ??= []).Add(fieldset.Index);
            }
        }

        HashSet<int> apart = fieldsets is null ? roots : [.. roots, .. fieldsets];

        StyledNode root = st.Root;
        if (root.IsNull || doc.DocumentElement.IsNull || st.SourceIndexOf(root.Index) != doc.DocumentElement.Index)
        {
            return Fail("root element");
        }

        // Attributes the boxes read when they are made, not only the cascade, build the page again; an img is a box of its own, built again alone.
        // An img whose address alone changes may keep its box (see TrySwapPicture).
        List<int>? images = null, pictures = null, repainted = null;
        List<(Node Element, int Styled)>? fields = null;
        foreach (AttributeChange a in changes.Attributes)
        {
            Node el = to.ToNode(a.Element);
            if (!el.IsNull)
            {
                // An inline svg is drawn from markup written from its attributes as they are, its own included, also where no style moves.
                StyledNode owner = st.FindBySource(el.Index);
                if (owner.IsNull)
                {
                    MarkSvgOwnerDirty(st, el);
                }
                else if (st.ReplacedOf(owner.Index) == ReplacedKind.Svg)
                {
                    st.MarkStyleDirty(owner.Index);
                }
            }

            // The options of a drop-down have no box: the select shows the chosen one's label and is as wide as the widest.
            if (!el.IsNull && st.FindBySource(el.Index).IsNull && SelectShowing(el, a) is { IsNull: false } select && st.FindBySource(select.Index) is { IsNull: false } shown)
            {
                st.MarkStyleDirty(shown.Index);
                (fields ??= []).Add((select, shown.Index));
            }

            if (!el.IsNull && PictureOfSource(el) is { IsNull: false } picture)
            {
                for (Node child = picture.FirstChild; !child.IsNull; child = child.NextSibling)
                {
                    if (child.IsElement && child.LocalName == "img" && st.FindBySource(child.Index) is { IsNull: false } img)
                    {
                        (images ??= []).Add(img.Index);
                    }
                }

                continue;
            }

            if (el.IsNull || st.FindBySource(el.Index).IsNull || (apart.Count > 0 && (apart.Contains(el.Index) || InsideInserted(el, apart))))
            {
                continue;
            }

            foreach (AttributeDelta d in a.Deltas)
            {
                // The open state of a details element reaches the cascade and the style of its content wrapper, which is marked below.
                bool detailsOpen = d.LocalName == "open" && el.IsElement && el.Namespace == ElementNamespace.Html && el.LocalName == "details";
                // Quotation marks left to the language (quotes: auto) change with it on boxes whose styles do not.
                if (d.LocalName == "lang" && (_front.UsesQuotes || _front.UsesCounters))
                {
                    _recount = true;
                }

                // Casing, hyphenation and font choice read the language kept with the styled node.
                if (d.LocalName == "lang")
                {
                    int node = st.FindBySource(el.Index).Index;
                    st.SetLanguage(node, el.GetAttribute("lang") ?? (st.ParentOf(node) < 0 ? el.Language : null));
                    AddWithDescendants(st, node, images ??= []);
                }

                // A style attribute that starts to count turns the counters on for the whole page, which only a build does.
                if (d.LocalName == "style" && !_front.UsesCounters && GeneratedContent.MarkupCounts(el))
                {
                    return Fail("counters");
                }

                if (FieldShowsValue(el, d.LocalName))
                {
                    (fields ??= []).Add((el, st.FindBySource(el.Index).Index));
                }
                else if (!detailsOpen && !AttributeIsStyleOnly(d.LocalName) && !CustomElementAttribute(el, d.LocalName) && !BoxesIgnore(el, d.LocalName))
                {
                    if (!ImageAttribute(el, d.LocalName) && !MadeAloneFor(el, d.LocalName))
                    {
                        return Fail("attribute " + d.LocalName);
                    }

                    int held = st.FindBySource(el.Index).Index;
                    if (el.LocalName == "img" && d.LocalName is "src" or "srcset" or "sizes")
                    {
                        (pictures ??= []).Add(held);
                    }
                    else
                    {
                        (images ??= []).Add(held);
                    }
                }
            }
        }

        // Counter values run through the whole document, so a page that uses them is built again when a change reaches what counts: a box
        // that counts goes or moves, or one counts differently. A counter no box shows (the items of lists without numbers) may change. Elements with display: none count nothing (CSS Lists 3 section 4.5), so
        // scripts, metadata and hidden content come and go in place.
        if (_front.UsesCounters && (_front.CountsInPlace ? RootsShowCounts(st, apart) || CountingChanged(st, styles, removedStyled, movedStyled, restyled, pseudoMayDiffer)
            : apart.Count > 0 || changes.Moved.Count > 0 || AnyBox(st, removedStyled, restyled)))
        {
            if (!_front.CountsInPlace)
            {
                return Fail("counters");
            }

            _recount = true;
        }

        // Asked last of the refusals made before anything moves: it may read the pseudo-element styles of every element.
        if (newRules && !CanTakeFullRestyle())
        {
            return Fail("full restyle");
        }

        _front.CurrentStyles = styles;
        // Before anything is built: an edit may add, remove or change something an svg takes from elsewhere in the document.
        _front.RefreshSvgCopies(styles);
        if (styles.HasInteractivePseudoElementRules)
        {
            _front.MarkRangePartsDirty();
        }

        foreach (int r in removedStyled)
        {
            if (SubtreeHasSideState(st, r, allowDetails: true))
            {
                return Fail("removed content with table or fieldset state");
            }

            if (st.ParentOf(r) >= 0)
            {
                _front.NoteSvgRemoval(st, r);
                RemoveStyled(st, r);
            }
        }

        // Inserted and moved nodes are placed from the end of the document backwards, so the node after each (its anchor) is already there.
        var insertedRoot = new HashSet<int>();
        foreach (InsertedNode ins in changes.Inserted)
        {
            Node n = to.ToNode(ins.Node);
            if (!n.IsNull && kept?.Contains(ins.Node) != true)
            {
                insertedRoot.Add(n.Index);
            }
        }

        var ops = new List<(int NewIndex, int Styled)>(insertedRoot.Count + changes.Moved.Count);
        foreach (int i in insertedRoot)
        {
            ops.Add((i, -1));
        }

        for (int i = 0; i < movedStyled.Length; i++)
        {
            Node n = to.ToNode(changes.Moved[i].Node);
            if (n.IsNull)
            {
                continue;
            }

            Node was = from.ToNode(changes.Moved[i].Node);
            bool leftShadow = !was.IsNull && !InLightTree(was.Parent);
            if (InsideInserted(n, insertedRoot) || InsideInserted(n, apart))
            {
                // Built again with the inserted subtree or the host it moved into.
                if (movedStyled[i] >= 0 && st.ParentOf(movedStyled[i]) >= 0 && !SubtreeHasSideState(st, movedStyled[i], allowDetails: true))
                {
                    RemoveStyled(st, movedStyled[i]);
                }
                else if (movedStyled[i] >= 0 && st.ParentOf(movedStyled[i]) >= 0)
                {
                    return Fail("moved content with table or fieldset state");
                }

                continue;
            }

            // What moved out of a shadow tree takes the light tree's styles: it is built again where it arrives.
            if (leftShadow && movedStyled[i] >= 0 && st.ParentOf(movedStyled[i]) >= 0)
            {
                if (SubtreeHasSideState(st, movedStyled[i]) || (_front.UsesCounters && _front.MoveShows(movedStyled[i])))
                {
                    return Fail("moved out of shadow content");
                }

                RemoveStyled(st, movedStyled[i]);
                movedStyled[i] = -1;
            }

            // Part of a first line or letter may stay behind or go along: what comes out of such an element is made again where it arrives.
            if (movedStyled[i] >= 0 && st.ParentOf(movedStyled[i]) >= 0 && st.OutermostLineOwner(st.ParentOf(movedStyled[i])) >= 0)
            {
                if (SubtreeHasSideState(st, movedStyled[i]) || (_front.UsesCounters && _front.MoveShows(movedStyled[i])))
                {
                    return Fail("moved out of a first line or letter");
                }

                RemoveStyled(st, movedStyled[i]);
                movedStyled[i] = -1;
            }

            // A row or cell that comes under a table with other attributes is made again where it arrives.
            if (movedStyled[i] >= 0 && st.ParentOf(movedStyled[i]) >= 0 && !n.Parent.IsNull && _front.TableHintsMove(movedStyled[i], st.FindBySource(n.Parent.Index) is { IsNull: false } to2 ? to2.Index : -1))
            {
                if (SubtreeHasSideState(st, movedStyled[i]) || (_front.UsesCounters && _front.MoveShows(movedStyled[i])))
                {
                    return Fail("moved between tables");
                }

                RemoveStyled(st, movedStyled[i]);
                movedStyled[i] = -1;
            }

            ops.Add((n.Index, movedStyled[i]));
        }

        // The nodes that keep their styled node where they arrive, by their source index.
        HashSet<int>? moved = null;
        foreach ((int newIndex, int existing) in ops)
        {
            if (existing >= 0)
            {
                (moved ??= []).Add(newIndex);
            }
        }

        ops.Sort(static (a, b) => b.NewIndex.CompareTo(a.NewIndex));
        DocumentStyles view = styles.ToSnapshot();
        foreach ((int newIndex, int existing) in ops)
        {
            cancellationToken.ThrowIfCancellationRequested();
            Node n = doc.GetNode(newIndex);
            if (InsideInserted(n, apart))
            {
                continue;
            }

            if (!PlaceNode(st, view, n, existing, cancellationToken))
            {
                return false;
            }
        }

        // Elements whose flat children changed are made again where they stand (CSS Scoping 2.2): a host that got a root, a slot that was
        // assigned other nodes or switched to its fallback. The new styled subtree is what a full build makes for the element.
        if (flatChanged)
        {
            foreach (int index in roots)
            {
                cancellationToken.ThrowIfCancellationRequested();
                Node el = doc.GetNode(index);
                StyledNode sn = el.IsNull ? default : st.FindBySource(index);
                if (!el.IsElement && !sn.IsNull)
                {
                    return Fail("flat change of a node that is not an element");
                }

                if (sn.IsNull || st.KindOf(sn.Index) != (byte)StyledNodeKind.Element)
                {
                    continue; // not rendered: inside display: none or content built specially
                }

                int parent = st.ParentOf(sn.Index);
                if (parent < 0)
                {
                    return Fail("flat change at the root");
                }

                int parentSource = st.SourceIndexOf(parent);
                if (parentSource < 0 || _front.ChildPlacement(parent, doc.GetNode(parentSource)) < 0)
                {
                    return Fail("flat change in special content");
                }

                ForgetDetails(st, sn.Index);
                int next = st.NextSiblingOf(sn.Index);
                Scroll.Park(st, sn.Index);
                st.Remove(sn);
                int made = _front.BuildSubtree(view, el, parent, cancellationToken);
                if (_front.UsesCounters && _front.CountedInSubtree)
                {
                    if (!_front.CountsInPlace)
                    {
                        return Fail("counters");
                    }

                    _recount = true;
                }

                PlaceRebuilt(st, made, parent, next);
            }
        }

        if (_front.NeedsCounters)
        {
            return Fail("counters");
        }

        // Changed characters.
        foreach ((int styled, MutableNode m) in textStyled)
        {
            Node n = to.ToNode(m);
            if (n.IsNull || n.Kind != NodeKind.Text || InsideInserted(n, apart))
            {
                continue;
            }

            ReadOnlySpan<char> data = n.Data;
            if (styled >= 0 && st.ParentOf(styled) >= 0)
            {
                if (data.IsEmpty)
                {
                    RemoveStyled(st, styled);
                }
                else
                {
                    st.SetText(st.Make(styled), data);
                }
            }
            else if (!data.IsEmpty && TextStyledOf(st, n.Index) < 0 && !insertedRoot.Contains(n.Index) && !InsideInserted(n, insertedRoot))
            {
                // Where the flat tree rearranges children, text that gets its first characters has no neighbours to be placed by.
                if (_front.HasShadowContent && RearrangesChildren(st, n.Parent))
                {
                    return Fail("text placed in shadow content");
                }

                if (!PlaceNode(st, view, n, -1, cancellationToken))
                {
                    return false;
                }
            }
        }

        foreach (AttributeChange a in changes.Attributes)
        {
            Node el = to.ToNode(a.Element);
            if (el.IsNull || !el.IsElement || el.LocalName != "details" || el.Namespace != ElementNamespace.Html)
            {
                continue;
            }

            StyledNode sn = st.FindBySource(el.Index);
            if (sn.IsNull)
            {
                continue;
            }

            for (int c = st.FirstChildOf(sn.Index); c >= 0; c = st.NextSiblingOf(c))
            {
                if (_front.IsDetailsContent(c))
                {
                    st.MarkStyleDirty(c);
                }
            }
        }

        // A button centres a line of text and element content differently, so its style follows its children.
        foreach (MutableNode m in changes.ChildListChanged)
        {
            Node el = to.ToNode(m);
            if (!el.IsNull && el.IsElement && el.LocalName == "button" && st.FindBySource(el.Index) is { IsNull: false } sn)
            {
                st.MarkStyleDirty(sn.Index);
            }
        }

        // Elements whose custom properties alone changed keep what was made from them. An element with a changed attribute is computed
        // again all the same, since boxes and hints are read from attributes too.
        ReadOnlySpan<int> compute = customOnly.Count == 0 || fullRestyle ? restyled : NotKept(st, changes, to, styles, restyled, customOnly);
        LastKeptStyles = fullRestyle ? 0 : restyled.Length - compute.Length;

        // With fullRestyle every computed style may differ, and every node is computed again below. So it is when more elements are named
        // than the change set can list: marked one by one they would overflow it and lay the whole page out, although an inherited
        // custom property names every element and moves hardly any.
        bool everyNode = fullRestyle || compute.Length > StyledTree.MaxPendingChanges;
        // Faces that came or went move what was measured from a font, which the cascade does not name (CSS Values 4 section 6.1.1).
        if (!everyNode && SheetsChangedFonts)
        {
            st.MarkFontDependent(Motion);
        }

        if (!everyNode)
        {
            foreach (int index in compute)
            {
                StyledNode sn = st.FindBySource(index);
                if (!sn.IsNull && st.KindOf(sn.Index) == (byte)StyledNodeKind.Element)
                {
                    st.MarkStyleDirty(sn.Index);
                }
                else if (sn.IsNull)
                {
                    MarkSvgOwnerDirty(st, doc.GetNode(index));
                }
            }
        }

        // Rules for the other pseudo-elements and the parts of controls name no element: their boxes are computed again.
        if (newRules && !everyNode)
        {
            MarkDerivedNodes(st);
        }

        // The boxes of ::before, ::after and ::marker of the elements whose cascade may have moved: restyled, or their element built again.
        List<int>? stalePseudo = null;
        if (HasGeneratedPseudoRules(oldView) || (newRules && HasGeneratedPseudoRules(view)))
        {
            HashSet<int>? edited = null;
            foreach (AttributeChange a in changes.Attributes)
            {
                Node el = to.ToNode(a.Element);
                if (!el.IsNull)
                {
                    (edited ??= []).Add(el.Index);
                }
            }

            // A scroll bar rule is not among those the cascade names elements for, so new rules are asked of every element.
            if (newRules)
            {
                for (int i = 0; i < st.Capacity; i++)
                {
                    if (!st.IsFreeSlot(i) && st.KindOf(i) == (byte)StyledNodeKind.Element && !IsDead(st, i) && _front.ScrollbarMoved(st, styles, i))
                    {
                        st.MarkStyleDirty(i);
                    }
                }
            }

            foreach (int index in pseudoMayDiffer ?? [.. restyled])
            {
                StyledNode sn = st.FindBySource(index);
                if (!newRules && !sn.IsNull && st.KindOf(sn.Index) == (byte)StyledNodeKind.Element && _front.ScrollbarMoved(st, styles, sn.Index))
                {
                    st.MarkStyleDirty(sn.Index);
                }

                if (!sn.IsNull && st.KindOf(sn.Index) == (byte)StyledNodeKind.Element && ComparePseudoBoxes(st, styles, sn.Index, edited?.Contains(index) == true) == PseudoChange.Rebuild)
                {
                    (stalePseudo ??= []).Add(sn.Index);
                }
            }
        }

        if (pseudoMayDiffer is { Count: > 0 } && !fullRestyle)
        {
            UpdateParts(st, styles, oldView, oldToNew, pseudoMayDiffer, ref stalePseudo);
        }

        foreach ((Node element, int styled) in fields ?? [])
        {
            // An element built again above already shows it, and its old slot is free.
            if (!st.IsFreeSlot(styled) && st.SourceIndexOf(styled) == element.Index)
            {
                _front.RefreshContent(element, styled);
            }
        }

        st.CustomOnlyIsQuiet = Motion is null || (Motion.ElementCount == 0 && !AnyMotionConfigured(st));
        st.CustomReaders = fullRestyle ? null : Motion;
        if (everyNode)
        {
            st.RestyleEvery();
        }

        // Where more changed than the list holds, every node has just been computed; the restyle would only compute them all again.
        if (!everyNode || !st.PendingOverflowed)
        {
            _updater.Restyle();
        }

        st.CustomOnlyIsQuiet = false;
        st.CustomReaders = null;
        // An inherited value can reach into such an element from an ancestor without the cascade naming anything inside.
        if (st.HasLineSplit)
        {
            if (st.PendingOverflowed)
            {
                return Fail("first line or letter");
            }

            for (int k = 0; k < st.PendingCount; k++)
            {
                if ((st.PendingKinds(k) & NodeChanges.Style) != 0)
                {
                    AddLineRoot(st, st.PendingNode(k), lineRoots);
                }
            }
        }

        if (_changedFontRules is { } fontRules)
        {
            _changedFontRules = null;
            if (UsesChangedFont(st, fontRules) || HasSvgText(st))
            {
                return Fail("font rules");
            }
        }

        if (_fontChange is { } fonts)
        {
            _fontChange = null;
            if (fonts.Families.Count > 0)
            {
                if (HasSvgText(st))
                {
                    return Fail("font rules");
                }

                // Split text is not patched: the blocks that have a first line or letter are made again.
                for (int i = 0; st.HasLineSplit && i < st.Capacity; i++)
                {
                    if (!st.IsFreeSlot(i) && Options.Fonts.Catalog.MayUse(st.Styles[st.StyleOf(i)].FontFamily, fonts.Families))
                    {
                        AddLineRoot(st, i, lineRoots);
                    }
                }
            }

            _updater.ChangeFonts(fonts.Families, fonts.VersionBefore);
        }

        if (_front.TakeGeneratedStale())
        {
            return Fail("generated content");
        }

        SyncTopLayer(styles);

        if (Motion is { } motion)
        {
            motion.KeyframesMayHaveChanged = newRules;
            if (motion.RecalcPending(st, now, styles))
            {
                _updater.InvalidateBoxes();
            }

            motion.KeyframesMayHaveChanged = false;
            RemakeSvgs(noteChange: true);
        }

        // Asked after the transitions started: the build that follows compares against this tree.
        // A list cut off at its limit may miss animated elements, which then show their cascaded values.
        if (st.PendingOverflowed && (fullRestyle || (st.PendingCount >= StyledTree.MaxPendingChanges && Motion is { ElementCount: > 0 })))
        {
            return Fail("too many changed styles");
        }

        if (newRules && Motion is { } animating && RevisitChangedKeyframes(st, animating, now))
        {
            _updater.InvalidateBoxes();
        }

        // Scroll buttons, marker groups and markers are boxes beside and above the element whose rule asks for them, so no one element can be
        // built again with its own (CSS Overflow 5 section 3): a change at or inside a scroller that has them, or that asks for them, builds the
        // page again.
        if ((HasScrollPartRules(oldView) || HasScrollPartRules(view)) && ReachesScrollParts(st, styles, changes, to, restyled))
        {
            return Fail("scroll controls");
        }

        // A display that came or went changes which nodes exist (a hidden element has no children in the tree, a list item has a marker, a
        // contents element no box): the element is built again where it stands, as a build of the whole page makes it.
        List<int>? again2 = stalePseudo;
        foreach (int node in pictures ?? [])
        {
            if (images?.Contains(node) == true || IsDead(st, node))
            {
                continue;
            }

            if (TrySwapPicture(st, view.Document.GetNode(st.SourceIndexOf(node)), node))
            {
                (repainted ??= []).Add(node);
            }
            else
            {
                (images ??= []).Add(node);
            }
        }

        if (images is not null)
        {
            (again2 ??= []).AddRange(images);
        }

        if (newRules)
        {
            AddBuiltOnFullRestyle(st, doc, ref again2);
        }

        // A details element whose content all left has no content wrapper in a page built anew.
        foreach (MutableNode m in changes.ChildListChanged)
        {
            if (to.ToNode(m) is { IsNull: false, IsElement: true, LocalName: "details" } details && st.FindBySource(details.Index) is { IsNull: false } owner
                && HasEmptyContentWrapper(st, owner.Index))
            {
                (again2 ??= []).Add(owner.Index);
            }
        }

        foreach (int index in fieldsets ?? [])
        {
            if (st.FindBySource(index) is { IsNull: false } held)
            {
                (again2 ??= []).Add(held.Index);
            }
        }

        for (int k = 0; k < st.PendingCount; k++)
        {
            NodeChanges kinds = st.PendingKinds(k);
            int node = st.PendingNode(k);
            // What was added has no earlier style to compare with; a node that moved is noted as added and has one, and may show or hide with it.
            if ((kinds & NodeChanges.Style) == 0
                || ((kinds & (NodeChanges.Added | NodeChanges.Removed)) != 0 && (IsDead(st, node) || moved?.Contains(st.SourceIndexOf(node)) != true)))
            {
                continue;
            }

            DisplayType before = st.Styles[st.OldStyleOf(node)].Display, after = st.Styles[st.StyleOf(node)].Display;
            // Which quotation mark a quote shows runs through the document, as counters do.
            if (QuotesChanged(st, node))
            {
                if (!_front.CountsInPlace)
                {
                    return Fail("counters");
                }

                _recount = true;
            }

            if (BoxesMadeAnew(st, node))
            {
                if (before.IsNone != after.IsNone && Motion?.NeedsRebuildToToggle(st, node) == true)
                {
                    return Fail("display changed under motion");
                }

                // The wrapper of a details element's content has no source node: the details element is built again.
                (again2 ??= []).Add(_front.IsDetailsContent(node) ? st.ParentOf(node) : RebuiltFor(st, node));
            }
            else if (PartsMadeAnew(st, node))
            {
                (again2 ??= []).Add(node);
            }
        }

        if (st.PendingOverflowed)
        {
            AddControlsWithNewParts(st, ref again2);
        }

        // Numbers and strings in list markers follow the item's place in its list: when items of a list came, went, moved or took another style, the
        // list is built again where it stands, which numbers its items from the start as a build of the page does.
        if (st.HasMarkerText)
        {
            var renumber = new List<int>();
            for (int k = 0; k < st.PendingCount; k++)
            {
                NodeChanges kinds = st.PendingKinds(k);
                int node = st.PendingNode(k);
                if (IsDead(st, node))
                {
                    continue;
                }

                int listParent = -1;
                if ((kinds & NodeChanges.Children) != 0 && ChildrenHoldListItem(st, node))
                {
                    listParent = node;
                }
                else if ((kinds & (NodeChanges.Style | NodeChanges.Added)) != 0 && st.KindOf(node) == (byte)StyledNodeKind.Element
                    && (st.Styles[st.StyleOf(node)].Display.IsListItem || ((kinds & NodeChanges.Style) != 0 && st.Styles[st.OldStyleOf(node)].Display.IsListItem)))
                {
                    listParent = st.ParentOf(node);
                }

                if (listParent > 0 && _front.IsDetailsContent(listParent))
                {
                    listParent = st.ParentOf(listParent); // the wrapper of a details element's content has no source: the details element is built again
                }

                if (listParent > 0)
                {
                    // A list that only gained, lost or moved items is renumbered where it stands; an item that took another style builds the list again.
                    if ((kinds & NodeChanges.Style) == 0 && !renumber.Contains(listParent))
                    {
                        renumber.Add(listParent);
                    }
                    else if ((kinds & NodeChanges.Style) != 0)
                    {
                        (again2 ??= []).Add(listParent);
                    }
                }
            }

            if (renumber.Count > 0 && _front.CountersOn && _front.CountsInPlace)
            {
                _recount = true;
                renumber.Clear();
            }

            foreach (int list in renumber)
            {
                if (IsDead(st, list) || !_front.TryRenumberList(list))
                {
                    (again2 ??= []).Add(list);
                }
            }
        }

        foreach (int owner in lineRoots)
        {
            if (!IsDead(st, owner))
            {
                (again2 ??= []).Add(owner);
            }
        }

        // Past the usual length of the list, elements made again one by one, and lists and first lines followed one by one, can cost more
        // than a build.
        if (st.PendingCount > StyledTree.MaxPendingChanges && (st.HasMarkerText || st.HasLineSplit || again2?.Count > MaxMadeAgainOfManyChanges))
        {
            return Fail("too many changed styles");
        }

        if (again2 is not null && !TryRebuildElements(st, view, again2, now, cancellationToken, everySplitAgain: newRules))
        {
            return false;
        }

        if (again2 is not null)
        {
            Motion?.RefollowRebuilt(st);
            RemakeSvgs(noteChange: true);
        }

        if (!Recount(view, cancellationToken))
        {
            return false;
        }

        // Boxes split from one text, and first-line twins, are not patched: they are generated again, from the styles already computed.
        if (lineRoots.Count > 0)
        {
            _updater.InvalidateBoxes();
        }

        _updater.UpdateBoxesAndLayout(cancellationToken);
        if (repainted is not null)
        {
            _updater.Repaint(repainted);
        }

        return true;
    }

    // The nodes whose style comes from a rule for something other than an element of the document: pseudo-element boxes, the parts and
    // wrappers the engine adds, and controls, whose placeholders, buttons and swatches are styled along with them.
    private static void MarkDerivedNodes(StyledTree st)
    {
        for (int i = 1; i < st.Capacity; i++)
        {
            if (st.IsFreeSlot(i) || st.ParentOf(i) < 0)
            {
                continue;
            }

            var kind = (StyledNodeKind)st.KindOf(i);
            // Text takes its parent's style and is computed again when that changes. Only a placeholder, the second text of its control, has
            // a rule of its own. (A text node has no source index here, like the parts the engine adds.)
            if (kind == StyledNodeKind.Text
                ? st.IsPlaceholderNode(st.ParentOf(i), i, st.StyleOf(st.ParentOf(i)))
                : st.SourceIndexOf(i) < 0 || kind != StyledNodeKind.Element || st.Styles[st.StyleOf(i)].Control != ControlKind.None)
            {
                st.MarkStyleDirty(i);
            }
        }
    }

    // Whether a restyled element's boxes are no longer the ones its new style makes: its display came, went or changes what it holds, or a
    // property read when the boxes are made moved.
    private static bool BoxesMadeAnew(StyledTree st, int node)
    {
        StyleId was = st.OldStyleOf(node), now = st.StyleOf(node);
        ref readonly ComputedValues a = ref st.Styles[was];
        ref readonly ComputedValues b = ref st.Styles[now];
        DisplayType before = a.Display, after = b.Display;
        if (st.BrokenImageChanged(node) || before.IsNone != after.IsNone || before.IsListItem != after.IsListItem || before.IsContents != after.IsContents
            || SkipsContents(st, was) != SkipsContents(st, now))
        {
            return true;
        }

        if (st.KindOf(node) != (byte)StyledNodeKind.Element)
        {
            return false;
        }

        // The marker of a list item is made from list-style-type, and content can replace an element by an image.
        if (after.IsListItem && (a.ListStyleTypeIsString != b.ListStyleTypeIsString || !string.Equals(a.ListStyleType, b.ListStyleType, StringComparison.Ordinal)))
        {
            return true;
        }

        // Under image-orientation: none a picture has its stored size (CSS Images 3 section 5.2), which the box takes when it is made.
        if (a.ImageOrientationNone != b.ImageOrientationNone && (st.ReplacedOf(node) == ReplacedKind.Image || b.ContentImage.Kind != ImageSourceKind.None))
        {
            return true;
        }

        return a.Content != b.Content || !a.ContentImage.Equals(b.ContentImage);
    }

    // The file selector button, the colour swatch and the date segments of an input are made from its style when it is built and have no
    // element to compute a new style from: the input is built again when its style moves.
    private static bool PartsMadeAnew(StyledTree st, int node)
    {
        if (st.KindOf(node) != (byte)StyledNodeKind.Element || st.SourceIndexOf(node) < 0 || st.OldStyleOf(node) == st.StyleOf(node)
            || !st.TagNameOf(node).Equals("input", StringComparison.Ordinal))
        {
            return false;
        }

        // What the parts take from the input is what a box inside it inherits, and its appearance. A focus ring or a border of the input's
        // own leaves them as they are, and keeps the state of an open picker.
        StyleId was = st.OldStyleOf(node), now = st.StyleOf(node);
        if (st.Styles.GetAnonymous(was, DisplayType.Block) == st.Styles.GetAnonymous(now, DisplayType.Block) && st.Styles[was].Appearance == st.Styles[now].Appearance)
        {
            return false;
        }

        for (int c = st.FirstChildOf(node); c >= 0; c = st.NextSiblingOf(c))
        {
            if (st.KindOf(c) == (byte)StyledNodeKind.Element && st.SourceIndexOf(c) < 0)
            {
                return true;
            }
        }

        return false;
    }

    // Where more changed than the change list holds, every node is asked.
    private static void AddControlsWithNewParts(StyledTree st, ref List<int>? into)
    {
        for (int i = 1; i < st.Capacity; i++)
        {
            if (!st.IsFreeSlot(i) && st.ParentOf(i) >= 0 && PartsMadeAnew(st, i))
            {
                (into ??= []).Add(i);
            }
        }
    }

    // The element to build again for a node whose boxes are made anew. A marker that shows a number takes it from the item's place, so a
    // list whose items start to be numbered is built again whole; later changes renumber it (see HasMarkerText).
    private static int RebuiltFor(StyledTree st, int node)
    {
        ref readonly ComputedValues now = ref st.Styles[st.StyleOf(node)];
        int parent = st.ParentOf(node);
        return !st.HasMarkerText && parent > 0 && now.Display.IsListItem && !now.ListStyleTypeIsString && now.ListStyleType is not ("disc" or "circle" or "square" or "none")
            ? parent : node;
    }

    private static bool QuotesChanged(StyledTree st, int node) =>
        !string.Equals(st.Styles[st.OldStyleOf(node)].Quotes, st.Styles[st.StyleOf(node)].Quotes, StringComparison.Ordinal);

    private bool _scannedScrollParts, _scrollPartRules;
    private System.Collections.Generic.IReadOnlyList<StyleSheetInfo>? _scrollPartScan;

    // Whether an author sheet has rules for scroll buttons or scroll markers.
    private bool HasScrollPartRules(DocumentStyles styles)
    {
        if (!_scannedScrollParts || !ReferenceEquals(_scrollPartScan, styles.Sheets))
        {
            _scannedScrollParts = true;
            _scrollPartScan = styles.Sheets;
            _scrollPartRules = false;
            foreach (StyleSheetInfo info in styles.Sheets)
            {
                if (info.Origin == StyleOrigin.Author && (info.Sheet.Mentions("::scroll-") || info.Sheet.Mentions("::column")))
                {
                    _scrollPartRules = true;
                    break;
                }
            }
        }

        return _scrollPartRules;
    }

    // Whether an element that has scroll parts, or one around it, is removed or moved. The parts and the changes are in the old numbering.
    private static bool MovesScrollPartOwners(StyledTree st, DocumentChanges changes, WorkingSnapshot from)
    {
        var gone = new HashSet<MutableNode>();
        foreach (RemovedNode r in changes.Removed)
        {
            gone.Add(r.Node);
        }

        foreach (var m in changes.Moved)
        {
            gone.Add(m.Node);
        }

        foreach (int owner in st.ScrollParts.Values)
        {
            for (Node at = from.Document.GetNode(owner); !at.IsNull && at.IsElement; at = at.FlatParent)
            {
                if (gone.Contains(from.ToMutable(at)))
                {
                    return true;
                }
            }
        }

        return false;
    }

    // Whether a restyled element's scroll parts may come or go: it starts or stops being a scroll container with a marker group, or its own
    // box is made again while it has parts beside it.
    private static bool ScrollPartsMayChange(StyledTree st, int node)
    {
        ref readonly ComputedValues a = ref st.Styles[st.OldStyleOf(node)];
        ref readonly ComputedValues b = ref st.Styles[st.StyleOf(node)];
        return a.Ext.ScrollMarkerGroup != b.Ext.ScrollMarkerGroup
            || (b.Ext.ScrollMarkerGroup != 0 && a.IsScrollContainer != b.IsScrollContainer)
            || (st.ScrollParts.Count > 0 && st.SourceIndexOf(node) >= 0 && st.HasScrollPartHost(st.SourceIndexOf(node)) && BoxesMadeAnew(st, node));
    }

    // Whether a change is at or inside a scroller that has parts (markers are made from the elements inside it), or one of the changed
    // elements asks for a scroll button or a marker group.
    private static bool ReachesScrollParts(StyledTree st, StyleSource styles, DocumentChanges changes, WorkingSnapshot to, ReadOnlySpan<int> restyled)
    {
        foreach (int index in restyled)
        {
            if (ReachesScrollParts(st, styles, styles.Document.GetNode(index)))
            {
                return true;
            }
        }

        foreach (AttributeChange a in changes.Attributes)
        {
            if (ReachesScrollParts(st, styles, to.ToNode(a.Element)))
            {
                return true;
            }
        }

        foreach (MutableNode m in changes.ChildListChanged)
        {
            if (ReachesScrollParts(st, styles, to.ToNode(m)))
            {
                return true;
            }
        }

        return false;
    }

    private static bool ReachesScrollParts(StyledTree st, StyleSource styles, Node element)
    {
        if (element.IsNull || !element.IsElement)
        {
            return false;
        }

        if (st.ScrollParts.Count > 0)
        {
            for (Node at = element; !at.IsNull && at.IsElement; at = at.FlatParent)
            {
                if (st.HasScrollPartHost(at.Index))
                {
                    return true;
                }
            }
        }

        StyledNode sn = st.FindBySource(element.Index);
        if (!sn.IsNull && st.Styles[st.StyleOf(sn.Index)].Ext.ScrollMarkerGroup != 0)
        {
            return true;
        }

        for (PseudoElementKind kind = PseudoElementKind.ScrollButtonUp; kind <= PseudoElementKind.ScrollButtonNext; kind++)
        {
            if (styles.GetPseudoStyle(element, kind) is { } button && button.GetPropertyValue("content") is not ("none" or "normal"))
            {
                return true;
            }
        }

        // The group property may be coming with this change, before the styled node has it.
        return styles.GetStyle(element).GetPropertyValue("scroll-marker-group") is { Length: > 0 } group && group != "none";
    }

    // A change reached something that counts: boxes may show other numbers than before.
    private bool _recount;

    // Gives the boxes that show counters or quotes their text again, after a change that reached what counts. False when the page has to be
    // built again instead.
    private bool Recount(DocumentStyles view, CancellationToken cancellationToken)
    {
        if (!_recount)
        {
            return true;
        }

        _recount = false;
        return _front!.TryRecount(view, cancellationToken) || Fail("counters");
    }

    // A video or audio element whose size or controls changed is built again where it stands: nothing outside its box is made from them. The
    // ones that are not shown have nothing to build. False when the page has to be built again.
    internal bool TryRebuildMedia(StyleSource styles, List<int> sources, CancellationToken cancellationToken)
    {
        if (_updater is null || _front is null || Styled.HasSplitText || Styled.HasLineSplit)
        {
            return false;
        }

        StyledTree st = Styled;
        var nodes = new List<int>(sources.Count);
        foreach (int source in sources)
        {
            if (st.FindBySource(source) is { IsNull: false } shown)
            {
                nodes.Add(shown.Index);
            }
        }

        if (nodes.Count == 0)
        {
            return true;
        }

        _front.CurrentStyles = styles;
        _recount = false;
        if (!TryRebuildElements(st, styles, nodes, Motion?.Clock ?? 0, cancellationToken) || (_recount && !Recount(styles.ToSnapshot(), cancellationToken)))
        {
            return false;
        }

        _front.CurrentStyles = styles;
        _updater.UpdateBoxesAndLayout(cancellationToken);
        SettleTopLayer(styles);
        return true;
    }

    // Builds elements again where they stand, as a build of the whole page makes them. False when the page has to be built again instead.
    // Content split into pictures and text is followed only when every element that holds some is among them.
    private bool TryRebuildElements(StyledTree st, StyleSource view, List<int> nodes, double now, CancellationToken cancellationToken, bool everySplitAgain = false)
    {
        if (_front!.UsesCounters && !_front.CountsInPlace)
        {
            return Fail("counters");
        }

        Document doc = view.Document;
        // A node with no source of its own (the wrapper of a details element's content, its generated summary text) is built again with its owner.
        for (int k = 0; k < nodes.Count; k++)
        {
            int n0 = nodes[k];
            while (n0 > 0 && st.SourceIndexOf(n0) < 0 && st.ParentOf(n0) > 0)
            {
                n0 = st.ParentOf(n0);
            }

            nodes[k] = n0;
        }

        var set = new HashSet<int>(nodes);
        // Only the outermost: what an element's rebuild makes again is built under the new style, and its old nodes are gone when later ones are met.
        var outer = new List<int>(nodes.Count);
        var taken = new HashSet<int>();
        foreach (int node in nodes)
        {
            bool covered = IsDead(st, node);
            for (int a = node; a > 0 && !covered; a = st.ParentOf(a))
            {
                // Also what left the tree inside a removed ancestor: that ancestor's element has its new boxes already.
                int up = st.ParentOf(a);
                covered = up < 0 || set.Contains(up);
            }

            if (!covered && taken.Add(node))
            {
                outer.Add(node);
            }
        }

        foreach (int node in outer)
        {
            cancellationToken.ThrowIfCancellationRequested();
            int parent = st.ParentOf(node), source = st.SourceIndexOf(node);
            if (parent < 0 || source < 0 || st.KindOf(node) != (byte)StyledNodeKind.Element)
            {
                return Fail($"display changed of a node with no source (parent {parent}, source {source}, kind {st.KindOf(node)})");
            }

            if (SubtreeHasSideState(st, node, allowDetails: true))
            {
                return Fail("display changed under side state");
            }

            Node el = doc.GetNode(source);
            int parentSource = st.SourceIndexOf(parent);
            if (!el.IsElement || parentSource < 0 || _front.ChildPlacement(parent, doc.GetNode(parentSource), everySplitAgain) < 0)
            {
                return Fail("display changed in special content");
            }

            if (_front.UsesCounters && _front.RemovalShows(node))
            {
                _recount = true;
            }

            if (st.Styles[st.StyleOf(node)].Display.IsNone && Motion?.HidingOnlyCancels(st, node) != false)
            {
                Motion?.CancelUnder(st, node, now);
            }
            else if (Motion?.MovesUnder(st, node) == true)
            {
                return Fail("animated element built again");
            }

            Scroll.Park(st, node);
            ForgetDetails(st, node);
            int next = st.NextSiblingOf(node);
            st.Remove(st.Make(node));
            int made = _front.BuildSubtree(view, el, parent, cancellationToken);
            if (_front.UsesCounters && _front.CountedInSubtree)
            {
                _recount = true;
            }

            PlaceRebuilt(st, made, parent, next);
            if (made >= 0)
            {
                Motion?.RecalcRebuilt(st, made);
                RemakeSvgs(noteChange: true);
            }
        }

        Scroll.Unpark(st);
        return !_front.NeedsCounters || Fail("counters");
    }

    private bool HasEmptyContentWrapper(StyledTree st, int details)
    {
        for (int c = st.FirstChildOf(details); c >= 0; c = st.NextSiblingOf(c))
        {
            if (_front!.IsDetailsContent(c))
            {
                return st.FirstChildOf(c) < 0;
            }
        }

        return false;
    }

    // Puts an element that was built again (at the end of its parent) back in its place, its ::backdrop box after it.
    private void PlaceRebuilt(StyledTree st, int made, int parent, int next)
    {
        if (made < 0 || next < 0)
        {
            return;
        }

        int behind = _front!.BackdropOf(made);
        st.Move(st.Make(made), st.Make(parent), st.Make(next));
        if (behind >= 0)
        {
            st.Move(st.Make(behind), st.Make(parent), st.Make(next));
        }
    }

    private static bool IsDead(StyledTree st, int node) => node != 0 && (st.IsFreeSlot(node) || st.ParentOf(node) < 0);

    private static bool ChildrenHoldListItem(StyledTree st, int parent)
    {
        for (int c = st.FirstChildOf(parent); c >= 0; c = st.NextSiblingOf(c))
        {
            if (st.KindOf(c) == (byte)StyledNodeKind.Element && st.Styles[st.StyleOf(c)].Display.IsListItem)
            {
                return true;
            }
        }

        return false;
    }

    private static void AddFlatChange(SortedSet<int> set, Node node)
    {
        if (!node.IsNull && (node.IsShadowHost || node.IsSlot || node.IsShadowRoot))
        {
            set.Add(node.IsShadowRoot ? node.Host.Index : node.Index);
        }
    }

    // A first line or letter is split off its text when the boxes are made, which nothing here undoes: the element that has the rule is
    // built again when a change reaches into it (CSS Pseudo-Elements 4 section 2). The changes elsewhere leave it as it is. False when
    // the page has to be built again: an element outside those built here starts to ask for such a rule, or what changed is not placed by
    // walking up the tree.
    private bool LineRulesStayOutside(StyledTree st, StyleSource styles, DocumentChanges changes, WorkingSnapshot to, List<int> removedStyled, int[] movedStyled,
        List<(int Styled, MutableNode Node)> textStyled, ReadOnlySpan<int> restyled, IReadOnlyList<int>? pseudoMayDiffer, bool everyStyle, bool onlyText, HashSet<int> roots)
    {
        if (st.HasLineSplit)
        {
            if (_front!.HasShadowContent)
            {
                return false;
            }

            // Which letters go together depends on the language (Dutch "ij").
            foreach (AttributeChange a in changes.Attributes)
            {
                foreach (AttributeDelta d in a.Deltas)
                {
                    if (d.LocalName == "lang")
                    {
                        return false;
                    }
                }
            }

            foreach (int r in removedStyled)
            {
                AddLineRoot(st, st.ParentOf(r), roots);
            }

            foreach (int m in movedStyled)
            {
                AddLineRoot(st, m < 0 ? -1 : st.ParentOf(m), roots);
            }

            foreach (MutableNode m in changes.ChildListChanged)
            {
                AddLineRoot(st, NearestStyled(st, to.ToNode(m)), roots);
            }

            foreach ((int styled, MutableNode m) in textStyled)
            {
                AddLineRoot(st, styled >= 0 ? st.ParentOf(styled) : -1, roots);
                Node n = to.ToNode(m);
                AddLineRoot(st, n.IsNull ? -1 : NearestStyled(st, n.Parent), roots);
            }
        }

        var inserted = new HashSet<int>();
        foreach (InsertedNode i in changes.Inserted)
        {
            Node n = to.ToNode(i.Node);
            if (!n.IsNull)
            {
                inserted.Add(n.Index);
            }
        }

        foreach (int m in movedStyled)
        {
            if (m >= 0 && st.OutermostLineOwner(st.ParentOf(m)) >= 0 && st.SourceIndexOf(m) is var source and >= 0)
            {
                inserted.Add(source);
            }
        }

        // A rule that reads the shape of the tree (:first-child, :empty) starts or stops to match without the cascade naming the element,
        // so what each element with such a rule said is asked again, and after a change to the tree every other element is asked too.
        foreach ((int owner, (ComputedStyle? letter, ComputedStyle? line)) in st.LineOwners)
        {
            int source = st.IsFreeSlot(owner) ? -1 : st.SourceIndexOf(owner);
            if (source >= 0 && styles.Document.GetNode(source) is { IsElement: true } element
                && (!SameRule(letter, styles.GetPseudoStyle(element, PseudoElementKind.FirstLetter)) || !SameRule(line, styles.GetPseudoStyle(element, PseudoElementKind.FirstLine))))
            {
                AddLineRoot(st, owner, roots);
            }
        }

        // Text put in the place of text leaves the shape of the tree as it was.
        if (everyStyle || (st.HasLineSplit && changes.ChildListChanged.Count > 0 && !onlyText))
        {
            for (int i = 0; i < styles.Document.NodeCount; i++)
            {
                if (AsksAnew(st, styles, styles.Document.GetNode(i), inserted, roots))
                {
                    return false;
                }
            }
        }

        int also = pseudoMayDiffer?.Count ?? 0;
        for (int i = 0; i < restyled.Length + also; i++)
        {
            Node node = styles.Document.GetNode(i < restyled.Length ? restyled[i] : pseudoMayDiffer![i - restyled.Length]);
            if (!node.IsElement)
            {
                continue;
            }

            if (st.HasLineSplit)
            {
                int nearest = NearestStyled(st, node);
                if (nearest >= 0 && st.OutermostLineOwner(nearest) >= 0)
                {
                    AddLineRoot(st, nearest, roots);
                    continue;
                }
            }

            if (AsksAnew(st, styles, node, inserted, roots))
            {
                return false;
            }
        }

        return true;
    }

    private static bool SameRule(ComputedStyle? before, ComputedStyle? now) => before is null ? now is null : now is not null && before.ValueEquals(now);

    // Whether an element that stays in place asks for a rule it had none of and that nothing built again here would serve. An element that
    // is built by this change finds its own rules; one that is not rendered has nothing to split yet.
    private static bool AsksAnew(StyledTree st, StyleSource styles, Node node, HashSet<int> inserted, HashSet<int> roots)
    {
        if (!node.IsElement)
        {
            return false;
        }

        StyledNode sn = st.FindBySource(node.Index);
        if (sn.IsNull || st.LineOwners.ContainsKey(sn.Index)
            || (styles.GetPseudoStyle(node, PseudoElementKind.FirstLine) is null && styles.GetPseudoStyle(node, PseudoElementKind.FirstLetter) is null)
            || InsideInserted(node, inserted) || styles.GetStyle(node).Display.Kind == DisplayKind.None)
        {
            return false;
        }

        int owner = st.OutermostLineOwner(sn.Index);
        return owner < 0 || !roots.Contains(owner);
    }

    // The styled node of the node or of the closest ancestor that has one, or -1.
    private static int NearestStyled(StyledTree st, Node node)
    {
        for (Node a = node; !a.IsNull; a = a.Parent)
        {
            StyledNode sn = st.FindBySource(a.Index);
            if (!sn.IsNull)
            {
                return sn.Index;
            }
        }

        return -1;
    }

    private static void AddLineRoot(StyledTree st, int changed, HashSet<int> roots)
    {
        int owner = changed < 0 ? -1 : st.OutermostLineOwner(changed);
        if (owner >= 0)
        {
            roots.Add(owner);
        }
    }

    private bool AnyInsideLineOwner(Document document, ReadOnlySpan<int> changed)
    {
        foreach (int index in changed)
        {
            int nearest = NearestStyled(Styled, document.GetNode(index));
            if (nearest >= 0 && Styled.OutermostLineOwner(nearest) >= 0)
            {
                return true;
            }
        }

        return false;
    }

    private bool AnyInsideLineOwner(ReadOnlySpan<Node> nodes)
    {
        foreach (Node node in nodes)
        {
            int nearest = NearestStyled(Styled, node);
            if (nearest >= 0 && Styled.OutermostLineOwner(nearest) >= 0)
            {
                return true;
            }
        }

        return false;
    }

    // Whether a style moved inside an element with a first line or letter: an inherited value can reach there from an ancestor without
    // the cascade naming anything inside.
    private static bool LineStyleMoved(StyledTree st)
    {
        if (!st.HasLineSplit)
        {
            return false;
        }

        if (st.PendingOverflowed)
        {
            return true;
        }

        for (int k = 0; k < st.PendingCount; k++)
        {
            if ((st.PendingKinds(k) & NodeChanges.Style) != 0 && st.OutermostLineOwner(st.PendingNode(k)) >= 0)
            {
                return true;
            }
        }

        return false;
    }

    // A node's parent, taking a shadow root's host as the parent of the root.
    private static Node ParentOrHost(Node node) => node.IsShadowRoot ? node.Host : node.Parent;

    // Whether no host, slot or shadow tree is at or above a node: its place among its light tree neighbours is its place in the flat tree.
    private static bool InLightTree(Node node)
    {
        for (Node a = node; !a.IsNull; a = a.Parent)
        {
            if (a.IsShadowRoot || a.IsShadowHost || a.IsSlot)
            {
                return false;
            }
        }

        return true;
    }

    // The closest host or slot at or above a node: what the flat tree shows differently there is inside the subtree of that host, or of the
    // host of that slot (see RebuildRoots).
    private static Node ClosestHost(Node node)
    {
        for (Node a = node; !a.IsNull; a = ParentOrHost(a))
        {
            if (a.IsElement && (a.IsShadowHost || a.IsSlot))
            {
                return a;
            }
        }

        return default;
    }

    // The host of the shadow tree a slot is in: which of its light children each of its slots shows is decided for all of them together
    // (CSS Scoping 2.2), so they are built again together. Any other node is its own.
    private static Node OwnerOfSlot(Node node)
    {
        if (node.IsSlot)
        {
            for (Node a = node.Parent; !a.IsNull; a = a.Parent)
            {
                if (a.IsShadowRoot)
                {
                    return a.Host;
                }
            }
        }

        return node;
    }

    // Whether the flat tree shows the children of a node otherwise than the document has them (CSS Scoping 2.2): a host, a slot, a shadow root, or
    // content that no flat tree places (a child of a host that no slot takes). Every other element in a shadow tree has its own children, in order.
    private static bool RearrangesChildren(StyledTree st, Node parent) =>
        parent.IsShadowRoot || parent.IsShadowHost || parent.IsSlot || (st.FindBySource(parent.Index).IsNull && !InLightTree(parent));

    // Where a node came, went or moved somewhere the flat tree differs from the light tree (CSS Scoping 2.2), the host above is built again.
    private static void AddHostsAboveChanges(SortedSet<int> set, StyledTree st, DocumentChanges changes, WorkingSnapshot from, WorkingSnapshot to, ReadOnlySpan<int> oldToNew)
    {
        static void AddNew(SortedSet<int> set, StyledTree st, Node parent)
        {
            if (!parent.IsNull && RearrangesChildren(st, parent) && ClosestHost(parent) is { IsNull: false } host)
            {
                set.Add(host.Index);
            }
        }

        // A place in the old tree: the host above it, or what became of one of that host's ancestors.
        static void AddOld(SortedSet<int> set, StyledTree st, Node parent, WorkingSnapshot to, ReadOnlySpan<int> oldToNew)
        {
            if (parent.IsNull || InLightTree(parent))
            {
                return;
            }

            for (Node a = parent; !a.IsNull; a = ParentOrHost(a))
            {
                if (oldToNew[a.Index] >= 0)
                {
                    AddNew(set, st, to.Document.GetNode(oldToNew[a.Index]));
                    return;
                }
            }
        }

        foreach (InsertedNode n in changes.Inserted)
        {
            Node now = to.ToNode(n.Node);
            if (!now.IsNull)
            {
                AddNew(set, st, now.Parent);
            }
        }

        foreach (RemovedNode n in changes.Removed)
        {
            if (from.Contains(n.Node))
            {
                AddOld(set, st, from.ToNode(n.Node).Parent, to, oldToNew);
            }
        }

        foreach (MovedNode n in changes.Moved)
        {
            Node was = from.ToNode(n.Node), now = to.ToNode(n.Node);
            if (!was.IsNull)
            {
                AddOld(set, st, was.Parent, to, oldToNew);
            }

            if (!now.IsNull)
            {
                AddNew(set, st, now.Parent);
            }
        }
    }

    // The elements to build again: each the host of the shadow tree that changed or whose slots show other nodes, and none that is itself
    // inserted and so built anyway.
    private static HashSet<int> RebuildRoots(SortedSet<int> flatChanged, DocumentChanges changes, WorkingSnapshot to)
    {
        var roots = new HashSet<int>();
        if (flatChanged.Count == 0)
        {
            return roots;
        }

        var inserted = new HashSet<int>();
        foreach (InsertedNode n in changes.Inserted)
        {
            Node now = to.ToNode(n.Node);
            if (!now.IsNull)
            {
                inserted.Add(now.Index);
            }
        }

        foreach (int index in flatChanged)
        {
            // What changed inside a node that is new (a component that brings its shadow tree) is built with it.
            Node node = to.Document.GetNode(index);
            if (inserted.Contains(index) || InsideInserted(node, inserted))
            {
                continue;
            }

            node = OwnerOfSlot(node);
            if (!inserted.Contains(node.Index) && !InsideInserted(node, inserted))
            {
                roots.Add(node.Index);
            }
        }

        return roots;
    }

    // An element is built again in its place only where its parent takes children one by one: not beside the content wrapper of a details
    // element, say. There an ancestor is built instead. What is built with another one of them is then dropped from the set.
    private void TakeFlatRoots(StyledTree st, Document doc, HashSet<int> roots)
    {
        if (roots.Count == 0)
        {
            return;
        }

        foreach (int index in new List<int>(roots))
        {
            StyledNode sn = st.FindBySource(index);
            if (sn.IsNull)
            {
                continue;
            }

            int node = sn.Index;
            for (int parent = st.ParentOf(node); parent >= 0; parent = st.ParentOf(node))
            {
                int source = st.SourceIndexOf(parent);
                if (source >= 0 && _front!.ChildPlacement(parent, doc.GetNode(source)) >= 0)
                {
                    break;
                }

                node = parent;
            }

            // The root element has no parent to be built in: left as it was, so that the page is built again.
            if (node != sn.Index && st.ParentOf(node) >= 0 && st.SourceIndexOf(node) is var above and >= 0)
            {
                roots.Remove(index);
                roots.Add(above);
            }
        }

        if (roots.Count > 1)
        {
            var all = new HashSet<int>(roots);
            roots.RemoveWhere(index => InsideInserted(doc.GetNode(index), all));
        }
    }

    // Whether taking the boxes of an element about to be built again would change a count that is shown.
    private bool RootsShowCounts(StyledTree st, HashSet<int> roots)
    {
        foreach (int index in roots)
        {
            StyledNode n = st.FindBySource(index);
            if (!n.IsNull && _front!.RemovalShows(n.Index))
            {
                return true;
            }
        }

        return false;
    }

    // Whether a removed or moved node holds a box that counts, or a restyled one would count differently.
    private bool CountingChanged(StyledTree st, StyleSource styles, List<int> removed, ReadOnlySpan<int> moved, ReadOnlySpan<int> restyled, IReadOnlyList<int>? pseudoMayDiffer)
    {
        foreach (int r in removed)
        {
            if (_front!.RemovalShows(r))
            {
                return true;
            }
        }

        foreach (int m in moved)
        {
            if (m >= 0 && _front!.MoveShows(m))
            {
                return true;
            }
        }

        foreach (int index in restyled)
        {
            StyledNode n = st.FindBySource(index);
            if (!n.IsNull && !_front!.CountsAsBefore(n.Index, styles))
            {
                return true;
            }
        }

        for (int i = 0; i < (pseudoMayDiffer?.Count ?? 0); i++)
        {
            StyledNode n = st.FindBySource(pseudoMayDiffer![i]);
            if (!n.IsNull && !_front!.CountsAsBefore(n.Index, styles))
            {
                return true;
            }
        }

        return false;
    }

    // For pages whose strings or target references read the text of the document: whether a box was removed or restyled at all.
    private static bool AnyBox(StyledTree st, List<int> removed, ReadOnlySpan<int> restyled)
    {
        foreach (int r in removed)
        {
            if (st.KindOf(r) == (byte)StyledNodeKind.Element && !st.Styles[st.StyleOf(r)].Display.IsNone)
            {
                return true;
            }
        }

        foreach (int index in restyled)
        {
            if (!st.FindBySource(index).IsNull)
            {
                return true;
            }
        }

        return false;
    }

    private bool Fail(string reason)
    {
        MutationFallbackReason = reason;
        return false;
    }

    // The text nodes of a change that stand where a removed text node stood: same parent, same neighbours, and characters on both sides. None where
    // something follows the node itself (an editing host, a selection) or where the text is split into more than its own box (a first line or letter).
    private List<(int Styled, Node Old, MutableNode Now)>? ReplacedText(DocumentChanges changes, WorkingSnapshot from, WorkingSnapshot to)
    {
        StyledTree st = Styled;
        if (changes.Removed.Count == 0 || changes.Inserted.Count == 0 || KeepTextNodes || _updater is null || _front is null)
        {
            return null;
        }

        Dictionary<(MutableNode Parent, MutableNode? Previous, MutableNode? Next), Node>? gone = null;
        foreach (RemovedNode r in changes.Removed)
        {
            Node old = from.Contains(r.Node) ? from.ToNode(r.Node) : default;
            if (!old.IsNull && old.Kind == NodeKind.Text && !old.Parent.IsNull && !old.Data.IsEmpty)
            {
                (gone ??= [])[Place(from, old)] = old;
            }
        }

        if (gone is null)
        {
            return null;
        }

        List<(int, Node, MutableNode)>? found = null;
        foreach (InsertedNode i in changes.Inserted)
        {
            Node n = to.ToNode(i.Node);
            if (n.IsNull || n.Kind != NodeKind.Text || n.Parent.IsNull || n.Data.IsEmpty || !gone.Remove(Place(to, n), out Node old) || RearrangesChildren(st, n.Parent) || InEditingHost(n.Parent))
            {
                continue;
            }

            int styled = TextStyledOf(st, old.Index);
            // CSS Pseudo-Elements 4 sections 2.1 and 2.2: a first line or letter is taken from what a block container holds, so only text under an element
            // with such a style can be part of one, and is split apart from its node.
            if (styled >= 0 && st.ParentOf(styled) >= 0 && st.SourceIndexOf(st.ParentOf(styled)) == old.Parent.Index && st.OutermostLineOwner(st.ParentOf(styled)) < 0)
            {
                (found ??= []).Add((styled, old, i.Node));
            }
        }

        return found;

        static (MutableNode, MutableNode?, MutableNode?) Place(WorkingSnapshot snapshot, Node n) =>
            (snapshot.ToMutable(n.Parent), n.PreviousSibling.IsNull ? null : snapshot.ToMutable(n.PreviousSibling), n.NextSibling.IsNull ? null : snapshot.ToMutable(n.NextSibling));

        static bool InEditingHost(Node element)
        {
            for (Node a = element; !a.IsNull; a = a.Parent)
            {
                if (a.IsElement && Interaction.FocusRules.IsEditingHost(a))
                {
                    return true;
                }
            }

            return false;
        }
    }

    private static int TextStyledOf(StyledTree st, int sourceIndex)
    {
        StyledNode n = st.FindBySource(sourceIndex);
        return !n.IsNull && st.KindOf(n.Index) == (byte)StyledNodeKind.Text ? n.Index : -1;
    }

    private static bool InsideInserted(Node node, HashSet<int> insertedRoots)
    {
        if (insertedRoots.Count == 0)
        {
            return false;
        }

        for (Node a = ParentOrHost(node); !a.IsNull; a = ParentOrHost(a))
        {
            if (insertedRoots.Contains(a.Index))
            {
                return true;
            }
        }

        return false;
    }

    // A details wrapper that leaves the tree is forgotten by the front end, so its slot can be reused by another node.
    private void RemoveStyled(StyledTree st, int node)
    {
        ForgetDetails(st, node);
        Scroll.Park(st, node);
        st.Remove(st.Make(node));
    }

    // The fieldset to build again for a change among the children of an element: a fieldset and its legend arrange their children as a
    // whole (HTML rendering, the fieldset and legend elements), so one is not added or removed alone. The outermost, or none.
    private static Node SelectShowing(Node element, AttributeChange change)
    {
        if (element.Namespace != ElementNamespace.Html || element.LocalName is not ("option" or "optgroup"))
        {
            return default;
        }

        bool shown = false;
        foreach (AttributeDelta d in change.Deltas)
        {
            shown |= d.LocalName is "label" or "selected";
        }

        Node select = shown ? element.Parent : default;
        if (!select.IsNull && select.IsElement && select.LocalName == "optgroup")
        {
            select = select.Parent;
        }

        return !select.IsNull && select.IsElement && select.Namespace == ElementNamespace.Html && select.LocalName == "select" ? select : default;
    }

    private static Node FieldsetToBuildAgain(Node parent)
    {
        if (parent.IsNull || !parent.IsElement || parent.Namespace != ElementNamespace.Html || parent.LocalName is not ("fieldset" or "legend"))
        {
            return default;
        }

        Node found = default;
        for (Node a = parent; !a.IsNull && a.IsElement; a = a.Parent)
        {
            if (a.LocalName == "fieldset" && a.Namespace == ElementNamespace.Html)
            {
                found = a;
            }
        }

        return found;
    }

    private void ForgetDetails(StyledTree st, int root)
    {
        var stack = new Stack<int>();
        stack.Push(root);
        while (stack.Count > 0)
        {
            int n = stack.Pop();
            _front!.ForgetDetailsContent(n);
            for (int c = st.FirstChildOf(n); c >= 0; c = st.NextSiblingOf(c))
            {
                stack.Push(c);
            }

            // After the children were listed: the box is a sibling, so it is not one of them.
            _front.DropBackdrop(n);
        }
    }

    private bool SubtreeHasSideState(StyledTree st, int root, bool allowDetails = false)
    {
        var stack = new Stack<int>();
        stack.Push(root);
        while (stack.Count > 0)
        {
            int n = stack.Pop();
            if (_front!.HasSideState(n, allowDetails))
            {
                return true;
            }

            for (int c = st.FirstChildOf(n); c >= 0; c = st.NextSiblingOf(c))
            {
                stack.Push(c);
            }
        }

        return false;
    }

    // Puts the styled node of a document node where the document has it: builds an element or text that is new (existing < 0), or moves
    // the one it had. Returns false when the page has to be built again.
    private bool PlaceNode(StyledTree st, DocumentStyles view, Node node, int existing, CancellationToken ct)
    {
        if (node.Kind != NodeKind.Element && node.Kind != NodeKind.Text)
        {
            return true;
        }

        Node parent = node.Parent;
        StyledNode parentStyled = parent.IsNull ? default : st.FindBySource(parent.Index);
        if (parentStyled.IsNull || st.KindOf(parentStyled.Index) != (byte)StyledNodeKind.Element)
        {
            // The parent has no styled node: it is inside content that is not shown (display: none) or built specially (a control's content).
            for (Node a = parent; !a.IsNull; a = a.Parent)
            {
                StyledNode s = st.FindBySource(a.Index);
                if (!s.IsNull)
                {
                    if (_front!.ChildPlacement(s.Index, a) != 0 && a.IsElement && !_front.CascadedDisplayIsNone(s.Index))
                    {
                        return Fail("content of " + a.LocalName);
                    }

                    break;
                }
            }

            if (existing >= 0 && st.ParentOf(existing) >= 0)
            {
                RemoveStyled(st, existing);
            }

            return true;
        }

        int placement = _front!.ChildPlacement(parentStyled.Index, parent);
        if (placement < 0)
        {
            return Fail("content of " + parent.LocalName);
        }

        if (placement == 0)
        {
            if (existing >= 0 && st.ParentOf(existing) >= 0)
            {
                RemoveStyled(st, existing);
            }

            return true;
        }

        int before = -1;
        for (Node s = node.NextSibling; !s.IsNull && before < 0; s = s.NextSibling)
        {
            StyledNode sn = st.FindBySource(s.Index);
            if (!sn.IsNull && st.ParentOf(sn.Index) == parentStyled.Index)
            {
                before = sn.Index;
            }
        }

        if (before < 0)
        {
            int last = st.LastChildOf(parentStyled.Index);
            if (last >= 0 && st.KindOf(last) == (byte)StyledNodeKind.After)
            {
                before = last;
            }
        }

        int idx = existing;
        if (idx < 0 || st.ParentOf(idx) < 0 && idx != 0)
        {
            idx = -1;
        }

        if (idx >= 0)
        {
            // One batch can turn a node and its ancestor around; until the other has moved, the new parent is still inside this one.
            for (int up = parentStyled.Index; up >= 0; up = st.ParentOf(up))
            {
                if (up == idx)
                {
                    return Fail("moved above an ancestor");
                }
            }

            st.Move(st.Make(idx), parentStyled, st.Make(before));
            return true;
        }

        if (node.Kind == NodeKind.Text)
        {
            ReadOnlySpan<char> data = node.Data;
            if (data.IsEmpty)
            {
                return true;
            }

            idx = st.AppendText(parentStyled.Index, data, node.Index);
        }
        else
        {
            if (_front.UsesCounters && !_front.CountsInPlace && view.GetStyle(node).Display.Kind != DisplayKind.None)
            {
                return Fail("counters");
            }

            idx = _front.BuildSubtree(view, node, parentStyled.Index, ct);
            if (_front.NeedsCounters || (_front.UsesCounters && _front.CountedInSubtree && !_front.CountsInPlace))
            {
                return Fail("counters");
            }

            _recount |= _front.UsesCounters && _front.CountedInSubtree;
        }

        if (idx >= 0 && before >= 0)
        {
            st.Move(st.Make(idx), parentStyled, st.Make(before));
        }

        return true;
    }
}
