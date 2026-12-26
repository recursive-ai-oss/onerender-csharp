using OneRender.Style;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Css;

namespace OneRender.Tree;

public sealed partial class HtmlFrontEnd : INodeStyler
{
    private StyleSource _current;

    /// <summary>
    /// Makes the cascade that later restyles read: after <see cref="Build"/> it is the one the tree was built from, and a host that
    /// restyles in place (a state change) hands the new view here before marking nodes.
    /// </summary>
    internal StyleSource CurrentStyles
    {
        get => _current;
        set
        {
            _current = value;
            _columnStyles.Clear();
            _svgCopies.Clear();
        }
    }

    // Parts a control generates (a colour swatch, a date field's segments) have no element of their own to cascade from; their styles are
    // derived when the tree is built and kept as they are. A table reset since then (a new viewport, a new color scheme) leaves those ids
    // naming rows that no longer exist, so the page is built again instead of restyled in place.
    private int _resetsAtBuild;
    private bool _generatedStale;

    /// <summary>Whether a restyle met a generated part whose style the table no longer holds; the tree must be built again. Reading it clears it.</summary>
    internal bool TakeGeneratedStale()
    {
        bool stale = _generatedStale;
        _generatedStale = false;
        return stale;
    }

    // For an element whose restyle changed custom properties only (RestyleResult.CustomPropertiesOnly): what was made from its other
    // properties stands, and it only takes the new style object, which queries and later comparisons read. False where something besides
    // those properties is read from the element, which is then computed like any other.
    internal bool TryKeepStyle(StyledTree tree, int node, StyleSource styles, Animation.AnimationController? motion)
    {
        int source = tree.SourceIndexOf(node);
        if (source < 0 || Quirky || tree.ComputedSourceOf(node) is null
            || tree.TryGetUnvisitedStyle(node, out _) || HasTableHints(tree.TagNameOf(node)))
        {
            return false;
        }

        // A control's parts and placeholder read pseudo-element styles when the control is styled.
        if (tree.Styles[tree.StyleOf(node)].Control != Forms.ControlKind.None || motion?.MayReadCustom(tree, node) == true)
        {
            return false;
        }

        ComputedStyle cascaded = styles.GetStyle(styles.Document.GetNode(source));
        tree.SetComputedSource(node, cascaded);
        tree.SetCustom(node, cascaded);
        return true;
    }

    StyleId INodeStyler.ComputeElement(StyledTree tree, int node, StyleId parentStyle)
    {
        StyleSource styles = _current;
        Document? doc = tree.SourceDocument;
        int source = tree.SourceIndexOf(node);
        if (source < 0 && !styles.IsNull && _detailsWrap.TryGetValue(node, out int detailsIdx))
        {
            return DetailsContentStyle(parentStyle, detailsIdx);
        }

        if (source < 0 && !styles.IsNull && _backdropOwners.TryGetValue(node, out int top) && tree.SourceIndexOf(top) >= 0
            && BackdropStyle(styles, styles.Document.GetNode(tree.SourceIndexOf(top)), top) is { } behind)
        {
            tree.SetComputedSource(node, styles.GetPseudoStyle(styles.Document.GetNode(tree.SourceIndexOf(top)), PseudoElementKind.Backdrop));
            return behind;
        }

        if (styles.IsNull || doc is null || source < 0)
        {
            if (source < 0 && tree.Styles.Resets != _resetsAtBuild && !_wrapperOf.ContainsKey(node))
            {
                _generatedStale = true;
            }

            return _wrapperOf.TryGetValue(node, out int owner) ? FieldsetContentStyle(tree.StyleOf(owner), owner) : new StyleId(tree.StyleOf(node).Index);
        }

        // The cascade may belong to an edited snapshot of the document; node indices are the same in both.
        Node element = styles.Document.GetNode(source);
        int parent = tree.ParentOf(node);
        ComputedStyle cascaded = styles.GetStyle(element);
        tree.SetComputedSource(node, cascaded);
        tree.RestyleCustom(node, cascaded);
        StyleId resolved = WithScrollbar(WithOwnContainer(Resolve(cascaded, parentStyle, parent >= 0, parent < 0, previous: new StyleId(tree.StyleOf(node).Index)), source), source);
        resolved = HideNoscript(element, resolved);
        bool wasSplit = _fieldsetOrig.TryGetValue(node, out int splitFrom);
        resolved = AdjustControlStyle(element, SplitFieldset(element, node, resolved), parent < 0 ? default : tree.StyleOf(parent));
        NoteFieldsetSplit(tree, node, wasSplit, splitFrom);
        tree.SetUnvisitedStyle(node, _unvisitedStyle);
        if (tree.Styles[resolved].Control == Forms.ControlKind.Range)
        {
            // The cascade for the parts may have moved without the input's own style moving (a ::slider-thumb rule behind a class).
            MarkPartsDirty(node);
        }

        if (tree.ReplacedOf(node) == ReplacedKind.Svg && element.Namespace == ElementNamespace.Svg)
        {
            // The shapes inside are not styled nodes; the page's rules reach them through the markup the renderer reads, which is made again
            // when a rule, attribute or state that touches the svg or anything in it changed.
            string? markup = SvgSerializer.Serialize(element, _svgText, styles, tree.Styles[resolved].Color, tree.Styles[resolved].DarkScheme, lengths: SvgLengthsOf(tree, resolved), visitedStyle: VisitedSvgStyles(element, styles), styleOf: SvgStyleOf(resolved));
            markup = WithSvgReferences(element, node, markup, styles, tree.Styles[resolved].DarkScheme);
            if (!string.Equals(markup, tree.ReplacedSourceOf(node), StringComparison.Ordinal))
            {
                tree.SetReplacedSource(node, markup);
                if (tree.FirstChildOf(node) >= 0)
                {
                    SetForeignSegments(styles, element, node, resolved, CollectForeignObjects(styles, element), null);
                }

                tree.NoteReplaced(node);
            }
        }

        string tag = tree.TagNameOf(node);
        if (element.Namespace == ElementNamespace.Html && HasTableHints(tag))
        {
            // The presentational hints read the node's current style and may derive a new one; the tree keeps its old style until the caller compares.
            StyleId old = tree.StyleOf(node);
            tree.ReplaceStyle(node, resolved);
            ApplyTableHints(element, node, tag);
            resolved = tree.StyleOf(node);
            tree.ReplaceStyle(node, old);
        }
        else if (element.Namespace == ElementNamespace.Html && tag.Equals("iframe", StringComparison.Ordinal))
        {
            StyleId old = tree.StyleOf(node);
            tree.ReplaceStyle(node, resolved);
            ApplyFrameHints(element, node);
            resolved = tree.StyleOf(node);
            tree.ReplaceStyle(node, old);
        }
        else if (element.Namespace == ElementNamespace.Html && tag.Equals("hr", StringComparison.Ordinal))
        {
            StyleId old = tree.StyleOf(node);
            tree.ReplaceStyle(node, resolved);
            ApplyRuleHints(element, node);
            resolved = tree.StyleOf(node);
            tree.ReplaceStyle(node, old);
        }

        if (tree.ReplacedOf(node) == ReplacedKind.Svg && element.Namespace == ElementNamespace.Svg)
        {
            StyleId prior = tree.StyleOf(node);
            tree.ReplaceStyle(node, resolved);
            ApplySvgSizeHints(element, node);
            resolved = tree.StyleOf(node);
            tree.ReplaceStyle(node, prior);
            if (tree.FirstChildOf(node) >= 0)
            {
                resolved = ForeignHostStyle(resolved);
            }
        }

        if (element.Namespace == ElementNamespace.Html && (tag is "div" || (Quirky && HasDefaultMargins(tag))))
        {
            StyleId old = tree.StyleOf(node);
            tree.ReplaceStyle(node, resolved);
            ApplyElementHints(element, node, tag);
            resolved = tree.StyleOf(node);
            tree.ReplaceStyle(node, old);
        }

        if (parent >= 0 && IsForeignObject(element) && tree.ReplacedOf(parent) == ReplacedKind.Svg)
        {
            resolved = ForeignObjectStyle(element, cascaded, resolved, tree.StyleOf(parent));
        }

        if (element.Namespace == ElementNamespace.Html && tag.Equals("img", StringComparison.Ordinal))
        {
            StyleId old = tree.StyleOf(node);
            tree.ReplaceStyle(node, resolved);
            ApplyLegacyHints(element, node, tag);
            resolved = tree.StyleOf(node);
            tree.ReplaceStyle(node, old);
        }

        return resolved;
    }

    // A button or group beside its container, or a marker in a group: none is inside its element. The element was recorded when the box was made,
    // and the style inherits from it.
    private StyleId ScrollPartStyle(StyledTree tree, int node, StyleSource styles)
    {
        int ownerSource = tree.PartOwnerOf(node);
        StyledNode originating = ownerSource < 0 ? default : tree.FindBySource(ownerSource);
        if (originating.IsNull)
        {
            return tree.StyleOf(node);
        }

        Node cn = styles.Document.GetNode(ownerSource);
        StyleId inheritFrom = tree.StyleOf(originating.Index);
        var partKind = (StyledNodeKind)tree.KindOf(node);
        int column = tree.ColumnIndexOf(node);
        ComputedStyle? ps = column >= 0 && Columns is not null
            ? ColumnMarkerStyle(styles, cn, column == Columns.CurrentOf(ownerSource))
            : styles.GetPseudoStyle(cn, partKind == StyledNodeKind.ScrollMarkerGroup ? PseudoElementKind.ScrollMarkerGroup : tree.PseudoOf(node));
        if (ps is not null && partKind != StyledNodeKind.ScrollMarkerGroup)
        {
            tree.RestyleCustom(node, ps);
        }

        if (ps is null)
        {
            return tree.StyleOf(node);
        }

        // The painter and the queries read the cascaded style the part was made from, so it follows the state.
        tree.SetComputedSource(node, ps);
        StyleId resolved = Resolve(ps, inheritFrom, true, false);
        return partKind == StyledNodeKind.ScrollButtonSibling ? ScrollButtonLook(resolved, ps, cn, tree.PseudoOf(node), styles) : resolved;
    }

    StyleId INodeStyler.ComputeOther(StyledTree tree, int node, StyleId parentStyle)
    {
        var partKind = (StyledNodeKind)tree.KindOf(node);
        if (partKind is StyledNodeKind.SliderContainer or StyledNodeKind.SliderTrack or StyledNodeKind.SliderThumb)
        {
            return SliderPartStyle(node, parentStyle);
        }

        StyleSource styles = _current;
        Document? doc = tree.SourceDocument;
        if (partKind is StyledNodeKind.ScrollButtonSibling or StyledNodeKind.ScrollMarkerGroup or StyledNodeKind.ScrollMarker)
        {
            return styles.IsNull || doc is null ? tree.StyleOf(node) : ScrollPartStyle(tree, node, styles);
        }

        int owner = tree.ParentOf(node);
        if (styles.IsNull || doc is null || owner < 0 || tree.SourceIndexOf(owner) < 0)
        {
            return tree.StyleOf(node);
        }

        Node element = styles.Document.GetNode(tree.SourceIndexOf(owner));
        switch ((StyledNodeKind)tree.KindOf(node))
        {
            case StyledNodeKind.Marker:
            {
                ComputedStyle? marker = styles.GetPseudoStyle(element, PseudoElementKind.Marker);
                tree.SetComputedSource(node, marker);
                StyleId ms = marker is null ? tree.Styles.GetAnonymous(parentStyle, DisplayType.Inline) : Resolve(marker, parentStyle, true, false);
                if (tree.TextOf(node).IsEmpty)
                {
                    return ms;
                }

                ComputedValues mv = tree.Styles[ms];
                ApplyMarkerTextDefaults(ref mv, marker);
                return tree.Styles.Derive(ms, in mv);
            }

            case StyledNodeKind.Before:
            case StyledNodeKind.After:
            {
                var kind = (StyledNodeKind)tree.KindOf(node) == StyledNodeKind.Before ? PseudoElementKind.Before : PseudoElementKind.After;
                ComputedStyle? ps = styles.GetPseudoStyle(element, kind);
                tree.SetComputedSource(node, ps);
                if (ps is not null)
                {
                    tree.RestyleCustom(node, ps);
                }

                return ps is null ? tree.StyleOf(node) : Resolve(ps, parentStyle, true, false);
            }

            case StyledNodeKind.ScrollButton:
            {
                // The button keeps the pseudo-element it was made for, so a restyle reads the same rule a rebuild would.
                ComputedStyle? ps = styles.GetPseudoStyle(element, tree.PseudoOf(node));
                if (ps is not null)
                {
                    tree.RestyleCustom(node, ps);
                }

                return ps is null ? tree.StyleOf(node) : ScrollButtonLook(Resolve(ps, parentStyle, true, false), ps, element, tree.PseudoOf(node), styles);
            }

            case StyledNodeKind.Text:
            {
                // The placeholder of a text control: the control's style with the placeholder colour.
                StyleTable table = tree.Styles;
                StyleId ts = table.GetAnonymous(parentStyle, DisplayType.Inline);
                if (IsHtmlTag(element, "details") || IsHtmlTag(element, "img"))
                {
                    return ts; // the user agent summary text of a details element without a summary
                }

                ComputedValues tv = table[ts];
                tv.Color = PlaceholderColor(element, parentStyle);
                return table.Derive(ts, in tv);
            }

            default:
                return tree.StyleOf(node);
        }
    }
}
