using System.Runtime.CompilerServices;
using OneRender.Forms;
using OneRender.Style;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Css;

namespace OneRender.Tree;

/// <summary>
/// Fills a <see cref="StyledTree"/> from a OneHtml document and its cascade (<see cref="DocumentStyles"/>): one styled
/// node per element and non-empty text node, plus <c>::before</c>, <c>::after</c> and <c>::marker</c> nodes where the
/// pseudo-element styles ask for them. Subtrees of <c>display: none</c> elements and of replaced elements are left out.
/// </summary>
/// <remarks>The front end keeps its work stack between builds, so repeated builds allocate nothing once warm. Not thread-safe.</remarks>
public sealed partial class HtmlFrontEnd
{
    private readonly StyledTree _tree;
    private readonly OneHtmlSource _source = new();
    private Frame[] _stack = new Frame[64];
    private readonly System.Text.StringBuilder _svgText = new();
    private readonly ReferenceTable _ownRefs = new();
    private GeneratedContent? _gc;
    private bool _gcConfigured;
    private bool _running;
    private StyleSource _styles;

    /// <summary>
    /// The table that carries targets (the counters in scope at elements with an id, and their pages) between builds of one document, or
    /// null for a standalone build. Set by the paged-media driver; its presence switches generated content on.
    /// </summary>
    internal ReferenceTable? References { get; set; }

    /// <summary>How unstyled form controls look (<see cref="HtmlPageOptions.FormTheme"/>).</summary>
    internal Forms.FormTheme FormTheme { get; set; }

    /// <summary>The host's images, to tell a marker image that loads (drawn as an image) from one that does not (the list style type shows instead).</summary>
    internal Painting.IImageSource? Images { get; set; }

    /// <summary>Whether generated content of the last build read page numbers (<c>counter(page)</c>, <c>target-counter(..., page)</c>).</summary>
    internal bool UsedPageReferences => _gc?.UsesPageReferences ?? false;

    /// <summary>Whether the last build found leaders in generated content.</summary>
    internal bool UsedLeaders => _gc?.UsesLeaders ?? false;

    private GeneratedContent Generated()
    {
        _gc ??= new GeneratedContent();
        if (!_gcConfigured)
        {
            _gc.Configure(_styles.ToSnapshot(), References ?? _ownRefs, _use);
            _gcConfigured = true;
        }

        return _gc;
    }

    /// <summary>False renders a <c>canvas</c> as an unknown inline element showing its fallback content (HTML §15.4.2). Default true.</summary>
    public bool ScriptingEnabled { get; init; } = true;

    /// <summary>True makes <c>noscript</c> <c>display: none !important</c>, for a host that runs scripts (HTML §15.3.1). Default false.</summary>
    public bool HostRunsScripts { get; init; }

    /// <summary>Creates a front end that writes into <paramref name="tree"/>.</summary>
    /// <param name="tree">The tree to fill; <see cref="Build"/> clears it first.</param>
    public HtmlFrontEnd(StyledTree tree)
    {
        ArgumentNullException.ThrowIfNull(tree);
        _tree = tree;
    }

    /// <summary>Clears the tree and builds it from <paramref name="styles"/>.</summary>
    /// <param name="styles">The cascade of a parsed document. Its <c>StyleContext</c> (media, hover and focus state) is whatever the caller made it.</param>
    /// <param name="cancellationToken">Checked every few hundred nodes.</param>
    /// <exception cref="OperationCanceledException">Cancelled; the tree is partly built.</exception>
    public void Build(DocumentStyles styles, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(styles);
        BuildFor(styles, styles.Document, cancellationToken);
    }

    // Builds from the cascade's document while the tree's source document, the one hosts hold node handles from, is `identity`. They differ
    // after an interactive page edited text or classes: the cascade then belongs to the edited snapshot, which has the same tree shape
    // (same node indices) as the document the page was made from.
    internal void BuildFor(DocumentStyles styles, Document identity, CancellationToken cancellationToken)
    {
        _forceCounting = false;
        BuildOnce(styles, identity, cancellationToken);
        if (NeedsCounters)
        {
            // Only met while building: a list item that plain numbering cannot number. Build again with the counters on.
            _forceCounting = true;
            BuildOnce(styles, identity, cancellationToken);
        }
    }

    private void BuildOnce(DocumentStyles styles, Document identity, CancellationToken cancellationToken)
    {
        Document doc = styles.Document;
        _tree.Styles.QuirkyLengths = doc.Mode == QuirksMode.Quirks;
        _inSubtree = false;
        _counted.Clear();
        _tree.Clear();
        _resetsAtBuild = _tree.Styles.Resets;
        _generatedStale = false;
        _cellPadding.Clear();
        _fieldsetOrig.Clear();
        _wrapperOf.Clear();
        _detailsWrap.Clear();
        _backdrops.Clear();
        _backdropOwners.Clear();
        _ranges.Clear();
        _tableBorder.Clear();
        _svgOutsideIds.Clear();
        _svgBorrowers.Clear();
        _svgCopiedChars = 0;
        _svgCopies.Clear();
        _spriteFiles.Clear();
        _spriteMissing.Clear();
        _spriteWaiters.Clear();
        _referenceFiles.Clear();
        _spriteChars = 0;
        _tree.ReferencedSvg = _referencedSvg ??= ReferencedSvg;
        _styles = styles;
        _gcConfigured = false;
        _listCounts.Clear();
        HasShadowContent = false;
        _running = GeneratedContent.MentionsRunning(styles);
        References?.Running.Clear();
        // A paged build (References) is never updated in place; it goes by the sheet text, which covers the page margin boxes.
        _use = GeneratedContent.UseOf(styles, textOnly: References is not null);
        bool markup = _forceCounting || GeneratedContent.MentionsInMarkup(doc);
        _counting = markup || (_use & (SheetUse.Counters | SheetUse.Targets)) != 0;
        NeedsCounters = false;
        bool strings = (_use & SheetUse.Strings) != 0;
        _numbers = References is not null || _counting || strings || (_use & SheetUse.Quotes) != 0;
        if (References is not null || _counting || strings || (_use & SheetUse.CounterStyle) != 0)
        {
            _gc ??= new GeneratedContent();
            _gc.ForceCounters = markup;
            Generated();
        }
        else if (_gc is not null)
        {
            _gc.ForceCounters = false;
        }

        _tree.AuthorCounterStyles = _gcConfigured ? _gc!.User : null;
        _tree.SetDocument(identity, doc.NodeCount);
        _current = styles;
        _columnStyles.Clear();
        _tree.Styler = this;
        Node rootElement = doc.DocumentElement;
        if (rootElement.IsNull)
        {
            return;
        }

        int rootIdx = AddElement(styles, rootElement, -1, 0);
        if (rootIdx < 0 || !ShouldDescend(rootIdx))
        {
            return;
        }

        _stack[0] = NewFrame(rootElement, rootIdx);
        if (_fieldsetOrig.ContainsKey(rootIdx))
        {
            _stack[0].Fieldset = rootIdx;
        }

        if (_eff.Length < _stack.Length)
        {
            _eff = new int[_stack.Length];
        }

        _eff[0] = 0;
        RunFrames(styles, 0, cancellationToken);
        ApplyFirstLines(styles);
    }

    // Runs the work stack from frame `top` until it is empty: every child of the frames on it becomes a styled node.
    private void RunFrames(StyleSource styles, int top, CancellationToken cancellationToken)
    {
        int counter = 0;
        while (top >= 0)
        {
            if ((++counter & 255) == 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            ref Frame f = ref _stack[top];
            if (f.Replacement is { } replacement)
            {
                // The element's children were replaced (DOM textContent setter): one text node, or none for the empty string.
                f.Replacement = null;
                if (replacement.Length > 0)
                {
                    int target = f.StyledParent;
                    if (f.Fieldset >= 0 && !replacement.AsSpan().IsWhiteSpace())
                    {
                        target = EnsureFieldsetContent(ref f);
                    }

                    _tree.AppendText(target, replacement);
                }

                continue;
            }

            if (f.Foreign is { } foreign)
            {
                if (f.ForeignNext >= foreign.Count)
                {
                    top--;
                    continue;
                }

                Node fo = foreign[f.ForeignNext++];
                int svgIdx = f.StyledParent;
                int foDepth = ChildDepth(top, svgIdx);
                int fi = AddElement(styles, fo, svgIdx, foDepth);
                if (fi >= 0 && ShouldDescend(fi))
                {
                    if (top + 1 == _stack.Length)
                    {
                        Array.Resize(ref _stack, _stack.Length * 2);
                    }

                    if (_eff.Length < _stack.Length)
                    {
                        Array.Resize(ref _eff, _stack.Length);
                    }

                    _stack[++top] = NewFrame(fo, fi);
                    _eff[top] = foDepth;
                }

                continue;
            }

            Node child = f.Cursor;
            if (child.IsNull && f.Details >= 0 && !f.PastSummary)
            {
                // No summary, or it is done: the rest of the children are the details content.
                f.PastSummary = true;
                f.Cursor = f.Owner.FlatFirstChild;
                continue;
            }

            if (child.IsNull)
            {
                // Children done: ::after comes last (CSS Pseudo-Elements 4 §4).
                AddPseudo(styles, f.Owner, f.StyledParent, PseudoElementKind.After, ChildDepth(top, f.StyledParent));
                AddScrollParts(styles, f.Owner, f.StyledParent, ChildDepth(top, f.StyledParent));
                AddFirstLetter(styles, f.Owner, f.StyledParent);
                _gc?.Exit(_eff[top]);
                top--;
                continue;
            }

            int parentIdx = f.StyledParent;
            bool inDetailsContent = false;
            if (f.Details >= 0)
            {
                if (!f.PastSummary)
                {
                    // The summary slot: the first summary alone, then the content slot starts from the first child.
                    f.PastSummary = true;
                    f.Cursor = f.Owner.FlatFirstChild;
                }
                else
                {
                    f.Cursor = child.FlatNextSibling;
                    if (child.Equals(f.Summary))
                    {
                        continue;
                    }

                    inDetailsContent = true;
                }
            }
            else
            {
                f.Cursor = child.FlatNextSibling;
            }

            switch (child.Kind)
            {
                case NodeKind.Text:
                    ReadOnlySpan<char> data = TextOverrides is not null && TextOverrides.TryGetValue(child.Index, out string? replaced) ? replaced : child.Data;
                    // HTML rendering section on the select element: a select renders its option and optgroup children only; loose text in it is not shown.
                    if (!data.IsEmpty && !IsHtmlTag(f.Owner, "select"))
                    {
                        if (inDetailsContent)
                        {
                            parentIdx = EnsureDetailsContent(ref f);
                        }

                        if (f.Fieldset >= 0 && !data.IsWhiteSpace())
                        {
                            parentIdx = EnsureFieldsetContent(ref f);
                        }

                        _tree.AppendText(parentIdx, data, child.Index);
                    }

                    break;
                case NodeKind.Element:
                {
                    if (inDetailsContent)
                    {
                        parentIdx = EnsureDetailsContent(ref f);
                    }

                    int childDepth = ChildDepth(top, parentIdx);
                    if (f.Fieldset >= 0 && !IsFlowLegend(styles, child))
                    {
                        parentIdx = EnsureFieldsetContent(ref f);
                    }

                    int idx = AddElement(styles, child, parentIdx, childDepth);
                    if (idx >= 0 && ShouldDescend(idx))
                    {
                        if (top + 1 == _stack.Length)
                        {
                            Array.Resize(ref _stack, _stack.Length * 2);
                        }

                        if (_eff.Length < _stack.Length)
                        {
                            Array.Resize(ref _eff, _stack.Length);
                        }

                        _stack[++top] = NewFrame(child, idx);
                        if (_fieldsetOrig.ContainsKey(idx))
                        {
                            _stack[top].Fieldset = idx;
                        }
                        _eff[top] = childDepth;
                    }
                    else if (idx >= 0 && _pendingForeign is { } foreignList)
                    {
                        // An inline svg: only its foreignObject elements have boxes of their own.
                        _pendingForeign = null;
                        if (top + 1 == _stack.Length)
                        {
                            Array.Resize(ref _stack, _stack.Length * 2);
                        }

                        if (_eff.Length < _stack.Length)
                        {
                            Array.Resize(ref _eff, _stack.Length);
                        }

                        _stack[++top] = new Frame(default, idx, child) { Foreign = foreignList };
                        _eff[top] = childDepth;
                    }
                    else if (idx >= 0 && _popupParent >= 0)
                    {
                        // An open drop-down: its options go into the popup box.
                        if (top + 1 == _stack.Length)
                        {
                            Array.Resize(ref _stack, _stack.Length * 2);
                        }

                        _stack[++top] = new Frame(child.FlatFirstChild, _popupParent, child);
                    }

                    _popupParent = -1;

                    break;
                }
            }
        }
    }

    /// <summary>
    /// Builds the styled nodes of one document element and its descendants as the last children of an existing styled node, the way
    /// <see cref="Build"/> would have made them: used when an element is inserted into a page that is kept. Returns the element's styled
    /// index, or -1 when it made no node (a limit was hit).
    /// </summary>
    internal int BuildSubtree(StyleSource styles, Node element, int parentIdx, CancellationToken cancellationToken)
    {
        _styles = styles;
        _current = styles;
        _gc?.UseStyles(styles.ToSnapshot());
        _columnStyles.Clear();
        _svgCopies.Clear();
        // Item numbers count from the start of the list being built; a node slot a list used before must not carry its count over.
        _listCounts.Clear();
        _inSubtree = true;
        int uses = CounterUses;
        ulong outer = BeginCounting();
        int depth = _tree.DepthOf(parentIdx) + (_tree.Styles[_tree.StyleOf(parentIdx)].Display.IsContents ? 0 : 1);
        int idx = AddElement(styles, element, parentIdx, depth);
        if (idx >= 0 && ShouldDescend(idx))
        {
            if (_eff.Length < _stack.Length)
            {
                _eff = new int[_stack.Length];
            }

            _stack[0] = NewFrame(element, idx);
            if (_fieldsetOrig.ContainsKey(idx))
            {
                _stack[0].Fieldset = idx;
            }

            _eff[0] = depth;
            RunFrames(styles, 0, cancellationToken);
        }
        else if (idx >= 0 && _pendingForeign is { } foreignList)
        {
            if (_eff.Length < _stack.Length)
            {
                _eff = new int[_stack.Length];
            }

            _stack[0] = new Frame(default, idx, element) { Foreign = foreignList };
            _eff[0] = depth;
            RunFrames(styles, 0, cancellationToken);
        }

        if (idx >= 0)
        {
            ApplyFirstLinesUnder(styles, idx);
        }

        _pendingForeign = null;
        _popupParent = -1;
        ulong touched = _gc?.EndCounting(outer) ?? 0;
        CountedInSubtree = CounterUses != uses && (touched & (ShownNames | GeneratedContent.ReadsFlag)) != 0;
        return idx;
    }

    /// <summary>
    /// Whether a child can be added to the styled node made from <paramref name="element"/> without building the page again: 1 yes, 0 the
    /// children are not part of the tree (the element is <c>display: none</c>), -1 the element's content is built specially (a control, replaced
    /// content, a fieldset, a table part) so the page must be built again. A <c>button</c> takes its children like any element.
    /// </summary>
    internal int ChildPlacement(int styledIdx, Node element, bool splitAllowed = false)
    {
        ControlKind control = element.Namespace == ElementNamespace.Html ? Classify(element) : ControlKind.None;
        if ((_tree.HasSplitText && !splitAllowed && !CascadedDisplayIsNone(styledIdx)) || element.Namespace != ElementNamespace.Html || (control != ControlKind.None && !HoldsOrdinaryContent(element, control)) || _tree.ReplacedOf(styledIdx) != ReplacedKind.None || _fieldsetOrig.ContainsKey(styledIdx))
        {
            return -1;
        }

        if (CascadedDisplayIsNone(styledIdx))
        {
            return 0;
        }

        // Tables, row groups, rows and column groups take children like any other parent: the boxes of the whole table are generated again from the styled
        // nodes (anonymous rows and cells included, CSS 2 section 17.2.1), and what the table's attributes give its cells (cellpadding, border) is read from
        // the nearest table when a cell is made, so a row made later gets it too.
        return element.LocalName is "fieldset" or "legend" or "details" ? -1 : 1;
    }

    // Which descendants a build makes follows the cascaded display: an animation or transition writes its own into the row after the build.
    internal bool CascadedDisplayIsNone(int styledIdx) =>
        _tree.CustomMotion is { } motion && motion.TryGetCascaded(_tree, styledIdx, out ComputedValues cascaded)
            ? cascaded.Display.IsNone
            : _tree.Styles[_tree.StyleOf(styledIdx)].Display.IsNone;

    // A button's children are laid out as any element's are (HTML rendering section 15.5.2); one inside a select is part of the control.
    internal static bool HoldsOrdinaryContent(Node element, ControlKind control) =>
        control == ControlKind.Button && !(element.Parent is { IsNull: false, IsElement: true } parent && parent.LocalName == "select");

    /// <summary>True when generated-content counters are in use, so a subtree cannot be built apart from the rest.</summary>
    internal bool UsesCounters => _numbers;

    /// <summary>
    /// Set when something was built that a page without counters cannot number; a page being updated in place must then be built again,
    /// as a full build turns the counters on for it.
    /// </summary>
    internal bool NeedsCounters { get; private set; }

    private SheetUse _use;
    private bool _counting;
    private bool _forceCounting;
    private bool _inSubtree;

    // Set when something numbers or names through the whole document: counters, string-set, targets or quotes.
    private bool _numbers;

    /// <summary>
    /// True when an img element's box has to be made again for what the host now answers. A new address whose picture has the size of the
    /// old one is taken into the box as it stands, and only painting changes.
    /// </summary>
    internal bool ImageChanged(Node element, int idx, IResourceResolver resolver)
    {
        if (ShowsNothing(element))
        {
            return _tree.Styles[_tree.StyleOf(idx)].BrokenImage != 4; // still nothing, unless the box showed an image before
        }

        ReadOnlySpan<char> src = ImageSourceOf(element, ReplacedKind.Image);
        bool found = resolver.TryGetNaturalSize(ReplacedKind.Image, src, out double width, out double height);
        if (_tree.ReplacedOf(idx) != ReplacedKind.Image)
        {
            return found; // the box holding the alt text of a missing image
        }

        bool broken = _tree.Styles[_tree.StyleOf(idx)].BrokenImage != 0;
        if (!found)
        {
            if (_tree.Styles[_tree.StyleOf(idx)].BrokenImage is 1 or 2)
            {
                // Still missing, perhaps under another address now: the box paints whatever its address gives, so it must name the new one.
                _tree.SetReplacedSource(idx, src);
                return false;
            }

            // An image that was not yet asked for and now names a file that is missing gets the box of a broken one.
            return broken ? NamesAnImage(element) : _tree.NaturalWidthOf(idx) > 0 || _tree.NaturalHeightOf(idx) > 0;
        }

        double ratio = resolver.TryGetNaturalRatio(ReplacedKind.Image, src, out double r) && r > 0 && double.IsFinite(r) ? r : 0;
        if (broken || !_tree.NaturalWidthOf(idx).Equals(width) || !_tree.NaturalHeightOf(idx).Equals(height) || !_tree.NaturalRatioOf(idx).Equals(ratio))
        {
            return true;
        }

        if (src.SequenceEqual(_tree.ReplacedSourceOf(idx)))
        {
            return false;
        }

        // Another picture of the same size: the box stands and only what is painted changes. With image-orientation: none the size comes
        // from the stored pixels, which may differ although the upright sizes agree.
        if (_tree.Styles[_tree.StyleOf(idx)].ImageOrientationNone)
        {
            return true;
        }

        _tree.SetReplacedSource(idx, src);
        return false;
    }

    /// <summary>True when the host's chosen source of an img element is not the one its box was made with.</summary>
    internal bool ImageChoiceMoved(Node element, int idx, IResourceResolver resolver)
    {
        if (Images is null || ShowsNothing(element) || !Images.TryGetElementSource(element, out string chosen))
        {
            return false;
        }

        // A box holding the alt text of a missing image records no source: only a choice that can be shown changes it.
        return _tree.ReplacedOf(idx) == ReplacedKind.Image
            ? !chosen.AsSpan().SequenceEqual(_tree.ReplacedSourceOf(idx))
            : resolver.TryGetNaturalSize(ReplacedKind.Image, chosen, out _, out _);
    }

    /// <summary>Asks the host again for the bitmap of a canvas; only what is painted changes. True when it is another one.</summary>
    internal bool RefreshCanvas(Node element, int idx) =>
        TakeHandle(idx, Images is not null && Images.TryGetCanvas(element, out Painting.ImageInfo canvas) ? canvas.Handle : null);

    private bool TakeHandle(int idx, Painting.ImageHandle? now)
    {
        bool had = _tree.TryGetCanvasHandle(idx, out Painting.ImageHandle was);
        _tree.SetCanvasHandle(idx, now);
        return had != now.HasValue || (had && !was.Equals(now!.Value));
    }

    /// <summary>True when the front end keeps side state for the styled node (table hints, slider parts), which a removed node must not leave behind.</summary>
    internal bool HasSideState(int styledIdx, bool allowDetails = false) =>
        !allowDetails && (_detailsWrap.ContainsKey(styledIdx) || _ranges.Contains(styledIdx));

    // Counter scopes ignore elements that generate no box of their own: the children of a display: contents element count as its siblings
    // (CSS Lists 3 section 4.4.2).
    private int[] _eff = new int[64];

    private int ChildDepth(int top, int styledParent) =>
        _eff[top] + (_tree.Styles[_tree.StyleOf(styledParent)].Display.IsContents ? 0 : 1);

    // The environment lengths inside an svg are resolved in: the page's viewport and root font, and the svg's own font, all unzoomed because the
    // svg is scaled by its zoom as a whole (CSS Viewport 1 section 4).
    internal static SvgLengthEnv SvgLengthsOf(StyledTree tree, StyleId style)
    {
        ref readonly ComputedValues v = ref tree.Styles[style];
        double z = v.Zoom, fs = v.FontSize / z;
        Length lh = v.LineHeight;
        double line = lh.Kind switch
        {
            LengthKind.Px => lh.Value / z,
            LengthKind.Number => lh.Value * fs,
            LengthKind.Percent => lh.Value / 100 * fs,
            _ => 1.2 * fs,
        };
        // The environment of the root font knows no viewport, which viewport units need.
        ComputeEnvironment env = tree.Styles.RootEnvironment with { ViewportWidth = tree.Styles.ViewportWidth, ViewportHeight = tree.Styles.ViewportHeight };
        return new SvgLengthEnv(env, fs, line, z);
    }

    // Inline svg is replaced content: the subtree is serialized for the SVG renderer, and its size comes from width, height and viewBox.
    // HTML section 15.3.1: where scripts run, noscript is display: none !important. Without them its content is the page's fallback.
    private StyleId HideNoscript(Node element, StyleId style)
    {
        if (!HostRunsScripts || element.Namespace != ElementNamespace.Html || !element.LocalName.Equals("noscript", StringComparison.Ordinal) || _tree.Styles[style].Display.IsNone)
        {
            return style;
        }

        return DisplayNoneStyle(style);
    }

    // The adjustments that every element passes through copy a style in methods of their own: a method clears its large value locals on
    // entry, and most elements are left as they are.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private StyleId DisplayNoneStyle(StyleId style)
    {
        ComputedValues v = _tree.Styles[style];
        v.Display = DisplayType.None;
        return _tree.Styles.Derive(style, in v);
    }

    private void AddSvg(StyleSource styles, Node element, int idx)
    {
        SvgSerializer.ReadSize(element, out double w, out double h, out double ratio);
        ApplySvgSizeHints(element, idx);
        Func<Node, ComputedStyle, string?>? motion = null;
        if (!styles.IsNull)
        {
            double vw = double.IsNaN(w) ? 300 : w, vh = double.IsNaN(h) ? 150 : h;
            motion = (node, cs) => OffsetTransformOf(node, cs, _tree.StyleOf(idx), vw, vh);
        }

        string? markup = SvgMarkup(_tree, idx, element, styles, _tree.StyleOf(idx), motion, sync: true);
        if (markup is null)
        {
            _tree.Diagnostics.Add(DiagnosticKind.LimitExceeded, "inline svg: more than " + SvgSerializer.MaxNodes + " nodes or " + SvgSerializer.MaxChars + " characters; it is not drawn");
        }

        _tree.SetReplacedSource(idx, markup);
        SvgClipDefs.Collect(element, _tree.ClipPaths, _svgText, _tree.SvgDefs, styles, _tree.Styles[_tree.StyleOf(idx)].Color, _tree.Styles[_tree.StyleOf(idx)].DarkScheme);
        SvgFilterDefs.Collect(element, _tree.FilterDefs, _svgText, styles, _tree.Styles[_tree.StyleOf(idx)].Color, _tree.Styles[_tree.StyleOf(idx)].DarkScheme);
        SvgOffsetShapes.Collect(element, _tree.OffsetShapes, _svgText);
        _tree.SetNatural(idx, w, h);
        _tree.SetNaturalRatio(idx, ratio);
        _pendingForeign = markup is null || _tree.Styles[_tree.StyleOf(idx)].Display.IsNone ? null : CollectForeignObjects(styles, element);
        if (_pendingForeign is not null)
        {
            _tree.ReplaceStyle(idx, ForeignHostStyle(_tree.StyleOf(idx)));
            SetForeignSegments(styles, element, idx, _tree.StyleOf(idx), _pendingForeign, motion);
        }
    }

    // SVG 2 §8.2: the width and height attributes of the outermost svg are presentational hints, so they set the CSS size wherever the
    // author declares none, also when the other side is styled (the box then does not follow the viewBox's ratio from that side).
    private void ApplySvgSizeHints(Node element, int idx)
    {
        ComputedValues v = _tree.Styles[_tree.StyleOf(idx)];
        bool changed = false;
        foreach (Attr a in element.Attributes)
        {
            bool isW = a.LocalName.Equals("width", StringComparison.Ordinal);
            if ((!isW && !a.LocalName.Equals("height", StringComparison.Ordinal)) || (isW ? v.Width : v.Height).Kind != LengthKind.Auto
                || _tree.ComputedSourceOf(idx)?.GetSource(a.LocalName) is { Origin: RecursiveAI.OneHtml.Css.StyleOrigin.Author or RecursiveAI.OneHtml.Css.StyleOrigin.User }
                || !TryParseSvgSize(a.Value, v.FontSize, v.Zoom, out Length l))
            {
                continue;
            }

            if (isW)
            {
                v.Width = l;
            }
            else
            {
                v.Height = l;
            }

            changed = true;
        }

        if (changed)
        {
            _tree.ReplaceStyle(idx, _tree.Styles.Derive(_tree.StyleOf(idx), in v));
        }
    }

    // A number is px; em and rem are resolved here, since the attribute never passes through the cascade. Lengths are multiplied by the
    // element's zoom as the cascade's are (CSS Viewport 1, the zoom property); a font size has it already.
    private bool TryParseSvgSize(ReadOnlySpan<char> text, double fontSize, double zoom, out Length size)
    {
        text = text.Trim();
        LengthKind kind = LengthKind.Px;
        double scale = zoom;
        if (text.EndsWith("%", StringComparison.Ordinal))
        {
            kind = LengthKind.Percent;
            scale = 1;
            text = text[..^1];
        }
        else if (text.EndsWith("px", StringComparison.OrdinalIgnoreCase))
        {
            text = text[..^2];
        }
        else if (text.EndsWith("rem", StringComparison.OrdinalIgnoreCase))
        {
            // The root em is the root's own font size, zoomed by this element's zoom instead of the root's.
            ComputedValues root = _tree.Styles[_tree.StyleOf(0)];
            scale = root.FontSize / root.Zoom * zoom;
            text = text[..^3];
        }
        else if (text.EndsWith("em", StringComparison.OrdinalIgnoreCase))
        {
            scale = fontSize;
            text = text[..^2];
        }

        bool ok = double.TryParse(text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double n)
            && double.IsFinite(n) && n >= 0;
        size = ok ? new Length(kind, n * scale) : default;
        return ok;
    }

    private bool ShouldDescend(int idx) =>
        _tree.ReplacedOf(idx) == ReplacedKind.None && !_tree.Styles[_tree.StyleOf(idx)].Display.IsNone && !_noDescend;

    private int AddElement(StyleSource styles, Node element, int parentIdx, int depth)
    {
        ComputedStyle cs = styles.GetStyle(element);
        int idx = Create(StyledNodeKind.Element, cs, parentIdx, element.Index);
        if (idx < 0)
        {
            return -1;
        }

        _tree.SetCustom(idx, cs);
        string tag = element.LocalName;
        ReplacedKind replaced = element.Namespace switch
        {
            ElementNamespace.Html => StyledTree.ReplacedKindOf(tag),
            ElementNamespace.Svg => tag.Equals("svg", StringComparison.Ordinal) ? ReplacedKind.Svg : ReplacedKind.None,
            _ => ReplacedKind.None,
        };
        if (IsImageInput(element))
        {
            replaced = ReplacedKind.Image;
        }

        _tree.SetElementInfo(idx, tag, replaced);
        if (_inSubtree && !_counting && GeneratedContent.MarkupCounts(element))
        {
            NeedsCounters = true;
        }

        if (element.GetAttribute("lang") is { } lang)
        {
            _tree.SetLanguage(idx, lang);
        }
        else if (parentIdx < 0 && element.Language is { Length: > 0 } documentLanguage)
        {
            _tree.SetLanguage(idx, documentLanguage);
        }

        ControlKind control = ClassifyHere(element);
        _noDescend = control is ControlKind.SelectMenu or ControlKind.Progress or ControlKind.Meter or ControlKind.TextArea;
        int styleParent = parentIdx;
        // A legend inside display: contents elements takes its fieldset's padding as its gap: the nearest styled ancestor that is not one of them.
        while (styleParent >= 0 && _tree.Styles[_tree.StyleOf(styleParent)].Display.IsContents && _tree.ParentOf(styleParent) >= 0 && IsHtmlTag(element, "legend"))
        {
            styleParent = _tree.ParentOf(styleParent);
        }

        _tree.ReplaceStyle(idx, AdjustControlStyle(element, SplitFieldset(element, idx, _tree.StyleOf(idx)), styleParent < 0 ? default : _tree.StyleOf(styleParent)));
        _tree.SetUnvisitedStyle(idx, _unvisitedStyle);
        if (parentIdx >= 0 && element.Namespace == ElementNamespace.Svg && _tree.ReplacedOf(parentIdx) == ReplacedKind.Svg && IsForeignObject(element))
        {
            _tree.ReplaceStyle(idx, ForeignObjectStyle(element, cs, _tree.StyleOf(idx), _tree.StyleOf(parentIdx)));
            _tree.MarkForeign(idx);
        }

        if (_running && element.Namespace == ElementNamespace.Html && GeneratedContent.RunningName(cs) is { } runningName)
        {
            // GCPM 3 section 3.1: a running element is taken out of the flow; page-margin boxes show it through element().
            StyleTable runningTable = _tree.Styles;
            ComputedValues rv = runningTable[_tree.StyleOf(idx)];
            rv.Display = DisplayType.None;
            _tree.ReplaceStyle(idx, runningTable.Derive(_tree.StyleOf(idx), in rv));
            References?.Running.Add(new RunningEvent(element, runningName));
        }

        if (_gcConfigured && !_tree.Styles[_tree.StyleOf(idx)].Display.IsNone)
        {
            int uses = CounterUses;
            ulong outer = BeginCounting();
            _gc!.Enter(cs, element, depth, false);
            NoteCounted(idx, uses, outer);
        }

        if (element.Namespace == ElementNamespace.Html && tag.Length is 2 or 3 or 5 or 8 && IsSpanTag(tag))
        {
            ApplySpanAttributes(element, idx, tag);
        }

        if (element.Namespace == ElementNamespace.Html && HasTableHints(tag))
        {
            ApplyTableHints(element, idx, tag);
        }
        else if (element.Namespace == ElementNamespace.Html && tag.Equals("iframe", StringComparison.Ordinal))
        {
            ApplyFrameHints(element, idx);
        }        else if (element.Namespace == ElementNamespace.Html && tag.Equals("hr", StringComparison.Ordinal))
        {
            ApplyRuleHints(element, idx);
        }
        if (element.Namespace == ElementNamespace.Html && tag.Length is 3 or 4 or 8 && (tag.Equals("body", StringComparison.Ordinal) || tag.Equals("img", StringComparison.Ordinal) || tag.Equals("col", StringComparison.Ordinal) || tag.Equals("colgroup", StringComparison.Ordinal)))
        {
            ApplyLegacyHints(element, idx, tag);
        }

        // CSS Generated Content 3 section 2: an element whose content is an image is replaced by it, as if it were an img.
        ImageSpec contentImage = _tree.Styles[_tree.StyleOf(idx)].ContentImage;
        if (contentImage.Kind == ImageSourceKind.Url)
        {
            NoteStyleImage(contentImage.Url!);
        }

        if (contentImage.Kind != ImageSourceKind.None && element.Namespace == ElementNamespace.Html && control == ControlKind.None && replaced is (ReplacedKind.None or ReplacedKind.Image or ReplacedKind.Video or ReplacedKind.Canvas)
            && !_tree.Styles[_tree.StyleOf(idx)].Display.IsNone && !_tree.Styles[_tree.StyleOf(idx)].Display.IsContents)
        {
            replaced = ReplacedKind.Image;
            _tree.SetElementInfo(idx, tag, replaced);
        }
        else
        {
            contentImage = ImageSpec.None;
        }

        if (element.Namespace == ElementNamespace.Html && tag.Equals("audio", StringComparison.Ordinal) && MediaHasControls(element)
            && !_tree.Styles[_tree.StyleOf(idx)].Display.IsNone)
        {
            // HTML §15.4.? (audio): with controls the element is a 300 by 54 box (Chrome's control strip); without them it is not rendered.
            replaced = ReplacedKind.Video;
            _tree.SetElementInfo(idx, tag, replaced);
        }

        _tree.ReplaceStyle(idx, HideNoscript(element, _tree.StyleOf(idx)));
        ApplyElementHints(element, idx, tag);

        if (replaced == ReplacedKind.Canvas && !ScriptingEnabled)
        {
            // HTML §15.4.2: where scripting is disabled a canvas is an unknown inline element and its fallback content shows.
            replaced = ReplacedKind.None;
            _tree.SetElementInfo(idx, tag, replaced);
        }

        bool refused = replaced == ReplacedKind.Embedded && contentImage.Kind == ImageSourceKind.None && IsRefused(element, tag);
        if (replaced == ReplacedKind.Embedded && tag.Equals("object", StringComparison.Ordinal) && element.Namespace == ElementNamespace.Html
            && (refused || element.GetAttribute("data") is not { Length: > 0 }) && (HasFallbackContent(element) || HasScrollButtonRule(styles, element)))
        {
            // HTML Standard section 4.8.7: an object with no resource, or one the host refuses, shows its fallback content, as an element of its own. With no fallback
            // content at all there is nothing to show instead, and the object stays an empty replaced box of the default 300x150 size.
            replaced = ReplacedKind.None;
            _tree.SetElementInfo(idx, tag, replaced);
            if (!HasFallbackContent(element) && _tree.Styles[_tree.StyleOf(idx)].Display is { Outside: OuterDisplay.Inline, Inside: InnerDisplay.Flow })
            {
                // Only scroll buttons live in it: the box stays an atomic inline whose width and height apply, as the replaced box it would be.
                ComputedValues av = _tree.Styles[_tree.StyleOf(idx)];
                av.Display = new DisplayType(OuterDisplay.Inline, InnerDisplay.FlowRoot);
                _tree.ReplaceStyle(idx, _tree.Styles.Derive(_tree.StyleOf(idx), in av));
            }

            if (_tree.Styles[_tree.StyleOf(idx)].Display.IsContents)
            {
                // CSS Display 3 section 2.5 (unbox-html): an object with display: contents computes to none, as every element of its kind does.
                ComputedValues ov = _tree.Styles[_tree.StyleOf(idx)];
                ov.Display = DisplayType.None;
                _tree.ReplaceStyle(idx, _tree.Styles.Derive(_tree.StyleOf(idx), in ov));
            }
        }

        if (replaced == ReplacedKind.Image && contentImage.Kind == ImageSourceKind.None && _tree.Styles[_tree.StyleOf(idx)].BrokenImage is 3 or 5)
        {
            // The broken image is a box holding its alt text, or nothing (see AdjustBrokenImage), not replaced content.
            _tree.Diagnostics.Add(DiagnosticKind.MissingResource, "an image was not supplied by the host");
            replaced = ReplacedKind.None;
            _tree.SetElementInfo(idx, tag, replaced);
            string alt = IsImageInput(element) ? ImageButtonLabel(element).ToString() : element.GetAttribute("alt") ?? string.Empty;
            int at = alt.Length == 0 ? -1 : _tree.NewNode(StyledNodeKind.Text, idx, _tree.Styles.GetAnonymous(_tree.StyleOf(idx), DisplayType.Inline), -1);
            if (at >= 0)
            {
                _tree.SetText(at, alt);
            }
        }

        if (replaced == ReplacedKind.Image && contentImage.Kind == ImageSourceKind.None && _tree.Styles[_tree.StyleOf(idx)].BrokenImage is 1 or 2)
        {
            _tree.Diagnostics.Add(DiagnosticKind.MissingResource, "an image was not supplied by the host");
        }

        if (replaced != ReplacedKind.None)
        {
            // CSS Position 4 §3: a replaced element in the top layer (a full screen video, a modal image) has a ::backdrop like any other.
            if (!_tree.Styles[_tree.StyleOf(idx)].Display.IsNone)
            {
                AddBackdrop(styles, element, idx, parentIdx);
            }

            if (_tree.Styles[_tree.StyleOf(idx)].Display.IsListItem)
            {
                _ = NextListOrdinal(element, parentIdx); // a replaced list item has no marker but still counts (CSS Lists 3 section 4.4.1)
            }

            if (replaced == ReplacedKind.Svg)
            {
                AddSvg(styles, element, idx);
                return idx;
            }

            ReadOnlySpan<char> src = contentImage.Kind != ImageSourceKind.None ? (contentImage.Kind == ImageSourceKind.Url ? contentImage.Url.AsSpan() : default)
                : refused ? default : ImageSourceOf(element, replaced);
            // The address of a frame the host runs stays on the node, for a document the frame host leaves to the engine, but no lookup is made.
            bool hostsDocument = _tree.HostRunsFrames && contentImage.Kind == ImageSourceKind.None && tag.Equals("iframe", StringComparison.Ordinal);
            _tree.SetDefaultNaturalSize(idx, replaced, src, askHost: !refused && !hostsDocument);
            if (replaced == ReplacedKind.Image && _tree.Styles[_tree.StyleOf(idx)].BrokenImage == 2)
            {
                // HTML rendering §15.4.1: a broken image with no alt attribute is as large as its icon.
                _tree.SetNatural(idx, 16, 16);
            }
            else if (replaced == ReplacedKind.Image && _tree.Styles[_tree.StyleOf(idx)].BrokenImage == 4)
            {
                _tree.SetNatural(idx, 0, 0);
            }

            UseStoredOrientationSize(idx, replaced, src);
            _tree.SetReplacedSource(idx, src);
            ApplySizeAttributes(element, idx, replaced);
            if (replaced == ReplacedKind.Canvas)
            {
                // HTML §4.12.5: with scripting the host's bitmap is the canvas's content (see IImageSource.TryGetCanvas).
                _tree.SetCanvasHandle(idx, Images is not null && Images.TryGetCanvas(element, out Painting.ImageInfo canvas) ? canvas.Handle : null);
            }

            if (tag.Equals("audio", StringComparison.Ordinal))
            {
                _tree.SetNaturalWithoutRatio(idx, 300, 54);
            }

            if (replaced == ReplacedKind.Video && element.Namespace == ElementNamespace.Html)
            {
                ApplyMediaState(element, idx, tag);
            }

            return idx;
        }

        StyleTable table = _tree.Styles;
        if (table[_tree.StyleOf(idx)].Display.IsNone)
        {
            _noDescend = false;
            return idx;
        }

        AddBackdrop(styles, element, idx, parentIdx);

        if (control == ControlKind.None && IsFileInput(element))
        {
            AddFileInputParts(element, idx);
        }

        if (control == ControlKind.None && IsColorInput(element))
        {
            AddColorInputParts(element, idx);
        }

        if (control != ControlKind.None)
        {
            AddControlContent(element, idx, control);
            if (control == ControlKind.SelectMenu && Form is not null && Form.IsOpen(element))
            {
                AddSelectPopup(element, idx);
            }
        }

        if (Form is { Picker: { } openPicker } && openPicker.Index == element.Index)
        {
            AddPickerPopup(element, idx, openPicker);
        }

        if (table[_tree.StyleOf(idx)].Display.IsListItem)
        {
            int uses = CounterUses;
            ulong outer = BeginCounting();
            _listOrdinal = NextListOrdinal(element, parentIdx);
            if (!_counting && (_use & SheetUse.ListItemText) != 0 && ShowsNumber(in table[_tree.StyleOf(idx)]) && !IsInList(element, parentIdx))
            {
                NeedsCounters = true;
            }
            ComputedStyle? marker = styles.GetPseudoStyle(element, PseudoElementKind.Marker);
            if (marker is null)
            {
                if (!TryCreateRichMarker(null, idx, element, depth + 1))
                {
                    _tree.AddMarker(idx, default);
                }
            }
            else if (!TryCreateRichMarker(marker, idx, element, depth + 1))
            {
                CreatePseudoNode(StyledNodeKind.Marker, marker, idx, element, depth + 1);
            }

            NoteCounted(idx, uses, outer);
        }

        if (element.Namespace == ElementNamespace.Html && tag.Equals("details", StringComparison.Ordinal))
        {
            AddDefaultSummary(element, idx);
        }

        AddPseudo(styles, element, idx, PseudoElementKind.Before, depth + 1);
        return idx;
    }

    // Whether an element has an element child or text other than whitespace.
    private static bool HasFallbackContent(Node element)
    {
        for (Node c = element.FirstChild; !c.IsNull; c = c.NextSibling)
        {
            if (c.IsElement)
            {
                return true;
            }

            if (c.Kind == NodeKind.Text && !string.IsNullOrWhiteSpace(c.TextContent))
            {
                return true;
            }
        }

        return false;
    }

    // The top layer elements the tree was built with and the ::backdrop box of each (-1 for none), both ways round.
    private readonly Dictionary<int, int> _backdrops = [];
    private readonly Dictionary<int, int> _backdropOwners = [];

    // CSS Position 4 (top layer): the ::backdrop of an element in the top layer is a fixed box over the viewport, painted just below the element
    // and above everything under it. It is a sibling after the element, so it never takes part in the element's own overflow, clip or scroll.
    private void AddBackdrop(StyleSource styles, Node element, int idx, int parentIdx)
    {
        if (_tree.Styles[_tree.StyleOf(idx)].TopLayerOrder <= 0 || parentIdx < 0)
        {
            return;
        }

        int box = BackdropStyle(styles, element, idx) is { } style ? _tree.NewNode(StyledNodeKind.Element, parentIdx, style, -1) : -1;
        _backdrops[idx] = box;
        if (box >= 0)
        {
            _backdropOwners[box] = idx;
            _tree.SetComputedSource(box, styles.GetPseudoStyle(element, PseudoElementKind.Backdrop)); // what it declares itself
        }
    }

    // Null when the element has no ::backdrop box. The pseudo-element inherits from its originating element (CSS Position 4).
    private StyleId? BackdropStyle(StyleSource styles, Node element, int idx)
    {
        if (styles.GetPseudoStyle(element, PseudoElementKind.Backdrop) is not { } backdrop)
        {
            return null;
        }

        int rank = _tree.Styles[_tree.StyleOf(idx)].TopLayerOrder;
        StyleId sid = Resolve(backdrop, _tree.StyleOf(idx), true, false);
        ComputedValues v = _tree.Styles[sid];
        if (v.Display.IsNone)
        {
            return null;
        }

        v.Display = new DisplayType(OuterDisplay.Block, InnerDisplay.Flow);
        v.Position = PositionKind.Fixed;
        v.Left = v.Top = v.Right = v.Bottom = Length.FromPx(0);
        v.Width = v.Height = Length.Auto;
        v.MarginTop = v.MarginRight = v.MarginBottom = v.MarginLeft = Length.FromPx(0);
        v.TopLayerOrder = rank - 1;
        return _tree.Styles.Derive(sid, in v);
    }

    // HTML Standard §15.5.4: a details element without a summary child shows a user agent summary whose text is "Details".
    private void AddDefaultSummary(Node element, int idx)
    {
        for (Node c = element.FirstChild; !c.IsNull; c = c.NextSibling)
        {
            if (c.Namespace == ElementNamespace.Html && c.LocalName.Equals("summary", StringComparison.Ordinal))
            {
                return;
            }
        }

        StyleTable table = _tree.Styles;
        if (table[_tree.StyleOf(idx)].Display.IsNone)
        {
            return;
        }

        int t = _tree.NewNode(StyledNodeKind.Text, idx, table.GetAnonymous(_tree.StyleOf(idx), DisplayType.Inline), -1);
        if (t >= 0)
        {
            _tree.SetText(t, "Details");
        }
    }

    // The ordinal of a list item among its parent's items: the start attribute of an ol gives the first, an li's value attribute sets its own
    // and the ones after it (HTML Standard rendering section 15.3.8).
    private readonly Dictionary<int, int> _listCounts = [];
    private int _listOrdinal;

    private int NextListOrdinal(Node element, int parentIdx)
    {
        Node parent = parentIdx >= 0 ? element.Parent : default;
        bool reversed = !parent.IsNull && parent.LocalName == "ol" && parent.HasAttribute("reversed");
        int step = reversed ? -1 : 1;
        if (!_listCounts.TryGetValue(parentIdx, out int count))
        {
            count = 0;
            if (!parent.IsNull && parent.LocalName == "ol")
            {
                if (int.TryParse(parent.GetAttribute("start")?.Trim(), System.Globalization.NumberStyles.AllowLeadingSign, System.Globalization.CultureInfo.InvariantCulture, out int start))
                {
                    count = Math.Clamp(start, -1_000_000, 1_000_000) - step;
                }
                else if (reversed)
                {
                    // HTML Standard section 4.4.5: a reversed list starts at the number of its list items, or, when an item sets its
                    // value (CSS Lists 3 section 4.4.2), at the number that makes that item come out as set.
                    int items = 0, first = int.MinValue;
                    for (Node c = parent.FirstChild; !c.IsNull && items < 1_000_000; c = c.NextSibling)
                    {
                        if (c.IsElement && c.LocalName == "li")
                        {
                            if (first == int.MinValue && int.TryParse(c.GetAttribute("value")?.Trim(), System.Globalization.NumberStyles.AllowLeadingSign, System.Globalization.CultureInfo.InvariantCulture, out int v))
                            {
                                first = Math.Clamp(v, -1_000_000, 1_000_000) + items;
                            }

                            items++;
                        }
                    }

                    count = (first == int.MinValue ? items : first) + 1;
                }
            }
        }

        if (element.LocalName == "li" && int.TryParse(element.GetAttribute("value")?.Trim(), System.Globalization.NumberStyles.AllowLeadingSign, System.Globalization.CultureInfo.InvariantCulture, out int value))
        {
            count = Math.Clamp(value, -1_000_000, 1_000_000) - step;
        }

        count += step;
        _listCounts[parentIdx] = count;
        return count;
    }

    /// <summary>
    /// Gives the list items of a list the numbers a build of the page would, by changing the text of their markers where it differs, so that a
    /// list that gained, lost or moved an item is not built again.
    /// </summary>
    /// <returns>False when the list holds something this does not follow (content on a marker, a marker that is not text, items outside the list's own children); the caller builds the list again.</returns>
    internal bool TryRenumberList(int listIdx)
    {
        Document? doc = _tree.SourceDocument;
        int listSource = _tree.SourceIndexOf(listIdx);
        if (doc is null || listSource < 0 || (_gcConfigured && _gc!.CountersOn))
        {
            return false;
        }

        Node listEl = doc.GetNode(listSource);
        if (!listEl.IsElement || listEl.Namespace != ElementNamespace.Html || listEl.LocalName is not ("ol" or "ul" or "menu"))
        {
            return false; // other containers of list items (details and its summary, a custom list) are built again
        }

        _listCounts.Remove(listIdx);
        var sb = new System.Text.StringBuilder(16);
        for (int c = _tree.FirstChildOf(listIdx); c >= 0; c = _tree.NextSiblingOf(c))
        {
            if (_tree.KindOf(c) != (byte)StyledNodeKind.Element || !_tree.Styles[_tree.StyleOf(c)].Display.IsListItem)
            {
                continue;
            }

            int source = _tree.SourceIndexOf(c);
            if (source < 0)
            {
                return false;
            }

            Node el = doc.GetNode(source);
            if (el.IsNull || el.Parent.IsNull || el.Parent.Index != listSource)
            {
                return false;
            }

            int ordinal = NextListOrdinal(el, listIdx);
            ref readonly ComputedValues li = ref _tree.Styles[_tree.StyleOf(c)];
            string type = li.ListStyleType;
            if (!ShowsNumber(in li))
            {
                continue; // the marker does not show the item's number
            }

            int m = _tree.FirstChildOf(c);
            if (m < 0 || _tree.KindOf(m) != (byte)StyledNodeKind.Marker || _tree.Styles[_tree.StyleOf(m)].Content != ContentKind.Normal)
            {
                return false;
            }

            CounterStyles.UserSet? user = _gcConfigured ? _gc!.User : null;
            int mode = (li.Direction == DirectionKind.Rtl ? 1 : 0) | (li.WritingMode != WritingModeKind.HorizontalTb ? 2 : 0) | (li.WritingMode == WritingModeKind.VerticalRl ? 4 : 0);
            if (user is not null)
            {
                user.Mode = mode;
            }

            sb.Clear();
            sb.Append(CounterStyles.Prefix(type.ToLowerInvariant(), user)).Append(OrdinalText(ordinal, type.ToLowerInvariant(), mode)).Append(CounterStyles.Suffix(type.ToLowerInvariant(), user));
            if (!_tree.TextOf(m).SequenceEqual(sb.ToString()))
            {
                _tree.SetMarkerText(_tree.Make(m), sb.ToString());
            }
        }

        return true;
    }

    // Whether the marker text of a list item depends on its number.
    private bool ShowsNumber(in ComputedValues li)
    {
        string type = li.ListStyleType;
        return !(li.ListStyleTypeIsString || li.ListStyleImage.Kind != ImageSourceKind.None || type.Equals("none", StringComparison.OrdinalIgnoreCase) || type.Equals("disc", StringComparison.OrdinalIgnoreCase)
            || type.Equals("circle", StringComparison.OrdinalIgnoreCase) || type.Equals("square", StringComparison.OrdinalIgnoreCase) || IsDisclosureShape(type));
    }

    // A child of an ol, ul or menu that makes a box: there plain numbering and the list-item counter agree.
    private bool IsInList(Node element, int parentIdx)
    {
        Node parent = element.Parent;
        return parentIdx >= 0 && !parent.IsNull && parent.Namespace == ElementNamespace.Html && parent.LocalName is "ol" or "ul" or "menu"
            && _tree.SourceIndexOf(parentIdx) == parent.Index && !_tree.Styles[_tree.StyleOf(parentIdx)].Display.IsContents;
    }

    private string OrdinalText(int ordinal, string type, int mode)
    {
        var sb = new System.Text.StringBuilder(16);
        CounterStyles.UserSet? user = _gcConfigured ? _gc!.User : null;
        if (user is null && mode != 0 && type.StartsWith("disclosure-", StringComparison.OrdinalIgnoreCase))
        {
            // The disclosure styles point by direction and writing mode (CSS Counter Styles 3 section 7.3) even when the document defines no style of its own.
            user = new CounterStyles.UserSet { Mode = mode };
        }

        CounterStyles.Append(sb, ordinal, type, user);
        return sb.ToString();
    }

    // Properties of ::marker that need the marker to be a box of text laid out with the rest of the line (CSS Pseudo-Elements 4 section 4.1
    // and CSS Lists 3 section 3.1), not the drawn symbol or counter text of the plain marker.
    private static readonly string[] RichMarkerProperties =
    [
        "content", "letter-spacing", "word-spacing", "text-transform", "text-shadow", "text-decoration", "text-decoration-line", "text-emphasis",
        "text-emphasis-style", "white-space", "white-space-collapse", "text-wrap-mode", "hyphens", "line-break", "word-break", "overflow-wrap", "word-wrap",
        "unicode-bidi", "direction", "display", "text-combine-upright", "font-variant-numeric", "font-variant", "line-height", "padding", "margin",
        "border", "background", "background-color", "width", "height", "text-align", "text-decoration-skip-ink", "opacity", "tab-size", "text-indent",
    ];

    // What makes a marker with one of the three drawn symbols a box of text: the properties that act on a box or its content. Text-shaping
    // properties (spacing, bidi, tab size, line height) leave the symbol a shape.
    private static readonly string[] SymbolMarkerProperties =
    [
        "content", "padding", "margin", "border", "background", "background-color", "width", "height", "opacity", "text-shadow", "text-decoration",
        "text-decoration-line", "text-emphasis", "text-emphasis-style", "display",
    ];

    // The disclosure styles are drawn as triangles, like the three symbols, unless the document defines a style of that name.
    private bool IsDisclosureShape(string type) =>
        CounterStyles.IsDisclosure(type) && !(_gcConfigured && _gc!.User is { } user && user.Map.ContainsKey(type));

    // What the user agent gives a marker that shows text; a restyle applies it again.
    private static void ApplyMarkerTextDefaults(ref ComputedValues mv, ComputedStyle? marker)
    {
        // The marker box is laid out in the item's first line: inline by default, and an author display other than none makes it an atomic
        // inline of that kind (block becomes inline-block, grid inline-grid, CSS Lists 3 section 3.1).
        if (marker is null || !marker.IsDeclared("display") || mv.Display.IsNone || mv.Display.IsContents)
        {
            mv.Display = DisplayType.Inline;
        }

        // UA style of ::marker: spaces are kept, and the text does not change case unless the author says so.
        mv.WhiteSpaceCollapse = marker is not null && (marker.IsDeclared("white-space") || marker.IsDeclared("white-space-collapse")) ? mv.WhiteSpaceCollapse : WhiteSpaceCollapseKind.Preserve;
        if (marker is null || (!marker.IsDeclared("white-space") && !marker.IsDeclared("text-wrap-mode")))
        {
            mv.TextWrapMode = TextWrapModeKind.Wrap;
        }

        if (marker is null || !marker.IsDeclared("unicode-bidi"))
        {
            mv.UnicodeBidi = UnicodeBidiKind.Isolate; // the UA style of ::marker (CSS Lists 3 section 3.1): the marker's text does not mix into the item's bidi run
        }

        if (marker is null || !marker.IsDeclared("text-transform"))
        {
            mv.TextTransform = TextTransformKind.None; // the UA style of ::marker (CSS Pseudo 4 section 4.1) does not take the item's case change
        }

        if (marker is null || !marker.IsDeclared("font-variant-numeric"))
        {
            // The UA style of ::marker (CSS Lists 3 section 3.1.1): numbers have one width, so markers line up.
            mv.Ext.Features = (mv.Ext.Features ?? FontFeatureSet.Empty).With(FontFeatureSet.Numeric, "tabular-nums");
        }
    }

    // What a list item's marker is: a symbol, number or image drawn by the box tree, no box at all, an image box, or a box with text.
    private enum MarkerKind : byte { Plain, None, Image, Text }

    private bool TryCreateRichMarker(ComputedStyle? marker, int listItemIdx, Node element, int depth)
    {
        switch (MarkerContent(marker, listItemIdx, element, depth, out StyleId sid, out ComputedValues mv, out string text))
        {
            case MarkerKind.Plain:
                return false;
            case MarkerKind.None:
                return true;
            case MarkerKind.Image:
                int mi = _tree.NewNode(StyledNodeKind.Marker, listItemIdx, _tree.Styles.Derive(sid, in mv), -1);
                if (mi >= 0)
                {
                    AddContentImage(mi, mv.ContentImage);
                    _tree.HasSplitText = true;
                }

                return true;
        }

        ApplyMarkerTextDefaults(ref mv, marker);

        StyleId finalStyle = _tree.Styles.Derive(sid, in mv);
        int idx = _tree.NewNode(StyledNodeKind.Marker, listItemIdx, finalStyle, -1);
        if (idx >= 0)
        {
            _tree.SetText(idx, text);
            _tree.SetComputedSource(idx, marker); // what a later comparison of ::marker styles starts from
            _tree.HasMarkerText = true; // numbers and strings depend on the item's place in its list, which the in-place paths do not track
        }

        return true;
    }

    // The marker's kind and text, after the counter changes its ::marker style makes.
    private MarkerKind MarkerContent(ComputedStyle? marker, int listItemIdx, Node element, int depth, out StyleId sid, out ComputedValues mv, out string text)
    {
        sid = default;
        mv = default;
        text = string.Empty;
        bool rich = false;
        // Symbol markers are painted independently of the bidi properties (CSS Lists 3 section 3.1.1 wording tested by list-marker-symbol-bidi).
        string t0 = _tree.Styles[_tree.StyleOf(listItemIdx)].ListStyleType;
        bool isSymbol = !_tree.Styles[_tree.StyleOf(listItemIdx)].ListStyleTypeIsString && (t0.Equals("disc", StringComparison.OrdinalIgnoreCase) || t0.Equals("circle", StringComparison.OrdinalIgnoreCase) || t0.Equals("square", StringComparison.OrdinalIgnoreCase)
            || IsDisclosureShape(t0));
        foreach (string name in RichMarkerProperties)
        {
            if (isSymbol && Array.IndexOf(SymbolMarkerProperties, name) < 0)
            {
                continue;
            }

            // A display of inline is what a marker has anyway (CSS Lists 3 section 3.1), and leaves a symbol a shape.
            if (marker is not null && marker.IsDeclared(name) && !(isSymbol && name == "display" && marker.GetComputedValue(name) == "inline"))
            {
                rich = true;
                break;
            }
        }

        StyleTable table = _tree.Styles;
        ref readonly ComputedValues li = ref table[_tree.StyleOf(listItemIdx)];
        // A string or a counting style is text laid out with the line, so the properties the marker inherits from its item (spacing, shadow, case,
        // break rules) and its line-height apply (CSS Lists 3 section 3.1). The three symbols stay shapes drawn from the font size, like browsers.
        string type0 = li.ListStyleType;
        bool symbol = !li.ListStyleTypeIsString && (type0.Equals("disc", StringComparison.OrdinalIgnoreCase) || type0.Equals("circle", StringComparison.OrdinalIgnoreCase) ||
                                                    type0.Equals("square", StringComparison.OrdinalIgnoreCase) || type0.Equals("none", StringComparison.OrdinalIgnoreCase) || IsDisclosureShape(type0));
        rich |= !symbol;
        if (li.ListStyleImage.Kind == ImageSourceKind.Url)
        {
            NoteStyleImage(li.ListStyleImage.Url!);
        }

        bool imageUsable = li.ListStyleImage.Kind == ImageSourceKind.Url && Images is not null && Images.TryGetImage(li.ListStyleImage.Url!, out _);
        // content on ::marker replaces whatever list-style-image would draw (CSS Lists 3 section 3.1).
        bool contentGiven = marker is not null && marker.IsDeclared("content");
        if (!rich || (!contentGiven && (imageUsable || li.ListStyleImage.Kind is ImageSourceKind.Gradient or ImageSourceKind.Filter)))
        {
            return MarkerKind.Plain; // the plain marker draws a symbol, a number or an image
        }

        sid = marker is null ? table.GetAnonymous(_tree.StyleOf(listItemIdx), DisplayType.Inline) : Resolve(marker, _tree.StyleOf(listItemIdx), true, false);
        mv = table[sid];
        if (mv.Content == ContentKind.None)
        {
            return MarkerKind.None; // content: none: the list item has no marker
        }

        if (mv.Display.IsNone)
        {
            return MarkerKind.None;
        }

        if (_gcConfigured && marker is not null)
        {
            _gc!.Enter(marker, element, depth, true);
        }

        if (mv.Content == ContentKind.Other && mv.ContentImage.Kind != ImageSourceKind.None)
        {
            // content: <image> on ::marker: the marker is a box holding the image.
            mv.Display = marker is not null && marker.IsDeclared("display") && !mv.Display.IsNone && !mv.Display.IsContents ? mv.Display : DisplayType.Inline;
            return MarkerKind.Image;
        }

        if (mv.Content == ContentKind.Text)
        {
            text = mv.ContentText;
        }
        else if (mv.Content == ContentKind.Other)
        {
            text = Generated().Evaluate(mv.ContentText, element, false, mv.Quotes);
        }
        else if (li.ListStyleTypeIsString)
        {
            text = li.ListStyleType;
        }
        else
        {
            string type = li.ListStyleType;
            if (type.Equals("none", StringComparison.OrdinalIgnoreCase))
            {
                return MarkerKind.None;
            }

            if (_gcConfigured && _gc!.User is { } modes)
            {
                modes.Mode = (li.Direction == DirectionKind.Rtl ? 1 : 0) | (li.WritingMode != WritingModeKind.HorizontalTb ? 2 : 0) | (li.WritingMode == WritingModeKind.VerticalRl ? 4 : 0);
            }

            // With counters tracked, the list-item counter gives the number (it carries counter-* properties, value and reversed lists).
            bool counted = _gcConfigured && _gc!.CountersOn;
            // The marker of a symbolic style is the symbol and a space; of a counting style, the number and its suffix (Counter Styles 3).
            text = type.ToLowerInvariant() switch
            {
                "disc" => "• ",
                "circle" => "◦ ",
                "square" => "▪ ",
                _ => CounterStyles.Prefix(type, _gcConfigured ? _gc!.User : null) + (counted ? Generated().Evaluate("counter(list-item, " + type + ")", element, false, "auto") : OrdinalText(_listOrdinal, type, (li.Direction == DirectionKind.Rtl ? 1 : 0) | (li.WritingMode != WritingModeKind.HorizontalTb ? 2 : 0) | (li.WritingMode == WritingModeKind.VerticalRl ? 4 : 0))) + CounterStyles.Suffix(type, _gcConfigured ? _gc!.User : null),
            };
        }

        return text.Length == 0 ? MarkerKind.None : MarkerKind.Text;
    }

    private void AddPseudo(StyleSource styles, Node owner, int ownerIdx, PseudoElementKind kind, int depth)
    {
        // Without a declared content there is no box (CSS Content 3 section 2), and a utility framework declares custom properties on
        // every ::before and ::after: asking first spares computing a style that is only thrown away.
        ComputedStyle? ps = styles.HasGeneratedContent(owner, kind) ? styles.GetPseudoStyle(owner, kind) : null;
        if (ps is not null)
        {
            CreatePseudoNode(kind == PseudoElementKind.Before ? StyledNodeKind.Before : StyledNodeKind.After, ps, ownerIdx, owner, depth, styles, kind);
        }
    }

    // Returns whether a box was made (a pseudo-element whose content is none makes none). styleParentIdx is the node the style inherits from, the
    // originating element when the box is added somewhere other than inside it; -1 means ownerIdx.
    // beforeIdx, when not -1, is the child of ownerIdx the box goes in front of; _madePseudo is the new node's index after a true return.
    private int _madePseudo = -1;

    private bool CreatePseudoNode(StyledNodeKind kind, ComputedStyle cs, int ownerIdx, Node owner, int depth, StyleSource styles = default, PseudoElementKind pseudo = PseudoElementKind.Before, int styleParentIdx = -1, int beforeIdx = -1)
    {
        _madePseudo = -1;
        StyleId sid = Resolve(cs, _tree.StyleOf(styleParentIdx >= 0 ? styleParentIdx : ownerIdx), true, false);
        if (kind is StyledNodeKind.ScrollButton or StyledNodeKind.ScrollButtonSibling && !styles.IsNull)
        {
            sid = ScrollButtonLook(sid, cs, owner, pseudo, styles);
        }
        else if (kind == StyledNodeKind.ScrollMarkerGroup)
        {
            sid = ContainScrollMarkerGroup(sid);
        }

        ref readonly ComputedValues v = ref _tree.Styles[sid];
        if (kind != StyledNodeKind.Marker && (v.Display.IsNone || (kind != StyledNodeKind.ScrollMarkerGroup && v.Content is ContentKind.Normal or ContentKind.None)))
        {
            return false; // CSS Generated Content 3 §2: no content, no box.
        }

        int idx = beforeIdx >= 0 ? _tree.NewNodeBefore(kind, ownerIdx, sid, beforeIdx) : _tree.NewNode(kind, ownerIdx, sid, -1);
        if (idx >= 0)
        {
            _tree.SetComputedSource(idx, cs);
            _tree.SetPseudo(idx, pseudo);
            _madePseudo = idx;
        }

        if (idx >= 0 && kind != StyledNodeKind.Marker)
        {
            _tree.SetCustom(idx, cs);
            // CSS Generated Content 3 §2: counters change before the box's own content reads them.
            int uses = CounterUses;
            ulong outer = BeginCounting();
            if (_gcConfigured)
            {
                _gc!.Enter(cs, owner, depth, true);
            }

            int textTarget = idx;
            if (v.Display.IsListItem && !_counting && (_use & SheetUse.ListItemText) != 0)
            {
                NeedsCounters = true; // a generated list item gets its marker from the counters
            }

            if (v.Display.IsListItem && _gcConfigured && _gc!.CountersOn)
            {
                // CSS Lists 3 section 3: a pseudo-element with display: list-item is a list item, so it has a marker of its own, first in its box;
                // its text then comes after the marker, as a child of its own.
                // ::before::marker and ::after::marker style it (CSS Pseudo 4 section 4.1: the marker of a pseudo-element that is a list item).
                ComputedStyle? mk = styles.IsNull ? null : styles.GetPseudoStyle(owner, pseudo == PseudoElementKind.Before ? PseudoElementKind.BeforeMarker : PseudoElementKind.AfterMarker);
                if (!TryCreateRichMarker(mk, idx, owner, depth + 1))
                {
                    if (mk is null)
                    {
                        _tree.AddMarker(idx, default);
                    }
                    else
                    {
                        CreatePseudoNode(StyledNodeKind.Marker, mk, idx, owner, depth + 1);
                    }
                }

                if (v.Content is ContentKind.Text or ContentKind.Other && v.ContentImage.Kind == ImageSourceKind.None)
                {
                    textTarget = _tree.NewNode(StyledNodeKind.Text, idx, _tree.Styles.GetAnonymous(sid, DisplayType.Inline), -1);
                }
            }

            if (textTarget < 0)
            {
                // out of nodes: nothing more to add
            }
            else if (v.Content == ContentKind.Text)
            {
                _tree.SetText(textTarget, v.ContentText);
            }
            else if (v.Content == ContentKind.Other && v.ContentImage.Kind != ImageSourceKind.None)
            {
                AddContentImage(idx, v.ContentImage);
            }
            else if (v.Content == ContentKind.Other)
            {
                string generated = Generated().Evaluate(v.ContentText, owner, false, v.Quotes, keepImages: true);
                if (generated.Contains(StyleComputer.ImageStart, StringComparison.Ordinal))
                {
                    AddContentParts(idx, generated);
                }
                else
                {
                    _tree.SetText(textTarget, generated);
                }
            }

            NoteCounted(idx, uses, outer);
            if (_gcConfigured)
            {
                _gc!.Exit(depth); // a counter the pseudo-element made on top of its owner's lives only for the pseudo-element
            }
        }

        _madePseudo = idx;
        return idx >= 0;
    }

    // CSS Generated Content 3 section 2: a content list with images is a run of text pieces and anonymous replaced boxes in the pseudo-element,
    // in the order written. The style computer marks each image as the start mark, its address, the end mark.
    private void AddContentParts(int boxIdx, string generated)
    {
        _tree.HasSplitText = true;
        int pos = 0;
        while (pos < generated.Length)
        {
            int open = generated.IndexOf(StyleComputer.ImageStart, pos);
            if (open < 0)
            {
                _tree.AppendText(boxIdx, generated.AsSpan(pos), -1);
                break;
            }

            if (open > pos)
            {
                _tree.AppendText(boxIdx, generated.AsSpan(pos, open - pos), -1);
            }

            int close = generated.IndexOf(StyleComputer.ImageEnd, open + 1);
            if (close < 0)
            {
                break;
            }

            AddContentImage(boxIdx, ImageSpec.FromUrl(generated.Substring(open + 1, close - open - 1)));
            pos = close + 1;
        }
    }

    // CSS Generated Content 3 section 2: the image of a pseudo-element's content is an anonymous inline replaced box inside it. An image with no
    // size of its own (a gradient) takes the size of the pseudo-element's content box (CSS Images 3 section 5.3, default object size).
    // CSS Images 3 section 5.2: under image-orientation: none the image is drawn as stored, so its natural size is the stored one too.
    private void UseStoredOrientationSize(int idx, ReplacedKind kind, ReadOnlySpan<char> src)
    {
        if (kind == ReplacedKind.Image && !src.IsEmpty && Images is not null && _tree.Styles[_tree.StyleOf(idx)].ImageOrientationNone
            && Images.TryGetImage(src.ToString(), true, out Painting.ImageInfo info) && info.Width > 0 && info.Height > 0)
        {
            _tree.SetNatural(idx, info.Width, info.Height);
        }
    }

    private void AddContentImage(int boxIdx, ImageSpec image)
    {
        if (image.Kind == ImageSourceKind.Url)
        {
            NoteStyleImage(image.Url!);
        }

        // A url the host cannot size is a missing image: it generates nothing (CSS Generated Content 3 section 2, CSS Images 3 section 4).
        if (image.Kind == ImageSourceKind.Url && _tree.Resolver is not null && !_tree.Resolver.TryGetNaturalSize(ReplacedKind.Image, image.Url.AsSpan(), out _, out _))
        {
            return;
        }

        StyleTable table = _tree.Styles;
        StyleId anon = table.GetAnonymous(_tree.StyleOf(boxIdx), DisplayType.Inline);
        ComputedValues cv = table[anon];
        cv.ContentImage = image;
        double fadeWidth = 0, fadeHeight = 0;
        // CSS Images 4 section 2.6.1: a cross-fade of images that have sizes has a size of its own (their weighted average).
        bool fadeSize = image.Kind == ImageSourceKind.CrossFade && Painting.Painter.CrossFadeNaturalSize(image, Images, cv.ImageOrientationNone, out fadeWidth, out fadeHeight);
        if (image.Kind != ImageSourceKind.Url && !fadeSize)
        {
            cv.Width = new Length(LengthKind.Percent, 100);
            cv.Height = new Length(LengthKind.Percent, 100);
        }

        int child = _tree.NewNode(StyledNodeKind.Element, boxIdx, table.Derive(anon, in cv), -1);
        if (child < 0)
        {
            return;
        }

        _tree.SetElementInfo(child, "img", ReplacedKind.Image);
        ReadOnlySpan<char> src = image.Kind == ImageSourceKind.Url ? image.Url.AsSpan() : default;
        _ = _tree.SetDefaultNaturalSize(child, ReplacedKind.Image, src);
        UseStoredOrientationSize(child, ReplacedKind.Image, src);
        if (fadeSize)
        {
            _tree.SetNatural(child, fadeWidth, fadeHeight);
        }

        // CSS Images 4 section 2.4: an image-set() candidate's resolution divides the natural size.
        if (image.Resolution != 1)
        {
            _tree.DivideNatural(child, image.Resolution);
        }

        _tree.SetReplacedSource(child, src);
    }

    private int Create(StyledNodeKind kind, ComputedStyle cs, int parentIdx, int sourceIndex)
    {
        StyleId parentStyle = parentIdx < 0 ? default : _tree.StyleOf(parentIdx);
        StyleId sid = Resolve(cs, parentStyle, parentIdx >= 0, parentIdx < 0);
        if (kind == StyledNodeKind.Element)
        {
            sid = WithScrollbar(WithOwnContainer(sid, sourceIndex), sourceIndex);
        }

        int idx = _tree.NewNode(kind, parentIdx, sid, sourceIndex);
        if (idx >= 0)
        {
            _counted.Remove(idx);
            _tree.SetComputedSource(idx, cs);
        }

        if (idx >= 0 && parentIdx < 0)
        {
            _tree.Styles.NoteRoot(sid);
        }

        return idx;
    }

    private StyleId Resolve(ComputedStyle cs, StyleId parentStyle, bool hasParent, bool isRoot, bool inheritUndeclared = false, StyleId previous = default)
    {
        StyleTable table = _tree.Styles;
        if (!inheritUndeclared && table.TryGetCached(cs, 0, parentStyle, out StyleId sid))
        {
            return sid;
        }

        _source.Reset(cs, inheritUndeclared);
        return table.Compute(cs, 0, _source, parentStyle, hasParent, isRoot, previous: previous);
    }

    // Whether the host forbids what an iframe, object or embed element names (AllowsEmbeddedResource). Nothing is looked up for a refused
    // address. An image source that is also the resolver is asked once.
    private bool IsRefused(Node element, string tag)
    {
        IResourceResolver? resolver = _tree.Resolver;
        if ((Images is null && resolver is null) || element.Namespace != ElementNamespace.Html
            || element.GetAttribute(tag.Equals("object", StringComparison.Ordinal) ? "data" : "src") is not { Length: > 0 } address)
        {
            return false;
        }

        return (Images is not null && !Images.AllowsEmbeddedResource(element, address))
            || (resolver is not null && !ReferenceEquals(resolver, Images) && !resolver.AllowsEmbeddedResource(element, address));
    }

    private static ReadOnlySpan<char> SourceAttribute(Node element, ReplacedKind kind)
    {
        string name = kind == ReplacedKind.Video ? "poster" : kind == ReplacedKind.Embedded && element.LocalName == "object" ? "data" : "src";
        foreach (Attr a in element.Attributes)
        {
            if (a.LocalName.Equals(name, StringComparison.Ordinal))
            {
                return a.Value;
            }
        }

        return default;
    }

    private static bool HasTableHints(string tag) => tag is "table" or "tbody" or "thead" or "tfoot" or "tr" or "td" or "th" or "col" or "colgroup";

    // HTML Standard §15.3.8 (tables): the width, height, cellspacing and cellpadding attributes act as presentational hints, below any author
    // rule. The cascade here does not carry hints, so a hint applies where the computed value is still the user agent's default.
    private void ApplyTableHints(Node element, int idx, string tag)
    {
        bool isTable = tag.Equals("table", StringComparison.Ordinal);
        ref readonly ComputedValues v0 = ref _tree.Styles[_tree.StyleOf(idx)];
        ComputedValues v = v0;
        bool changed = false;
        if (isTable)
        {
            // The slot may have held another table before.
            _cellPadding.Remove(idx);
            _tableBorder.Remove(idx);
        }

        foreach (Attr a in element.Attributes)
        {
            ReadOnlySpan<char> name = a.LocalName;
            if (name.Equals("width", StringComparison.Ordinal) && v.Width.Kind == LengthKind.Auto && TryParseHintDimension(a.Value, out Length w))
            {
                v.Width = w;
                changed = true;
            }
            else if (name.Equals("height", StringComparison.Ordinal) && v.Height.Kind == LengthKind.Auto && TryParseHintDimension(a.Value, out Length h))
            {
                v.Height = h;
                changed = true;
            }
            else if (isTable && name.Equals("cellspacing", StringComparison.Ordinal) && v.BorderSpacingH == 2 && v.BorderSpacingV == 2 && TryParseHintDimension(a.Value, out Length s) && s.Kind == LengthKind.Px)
            {
                v.BorderSpacingH = v.BorderSpacingV = s.Value;
                changed = true;
            }
            else if (isTable && name.Equals("border", StringComparison.Ordinal))
            {
                ApplyBorderHint(a.Value, idx, ref v, ref changed);
            }
            else if (name.Equals("align", StringComparison.Ordinal) && (isTable || !AuthorAlignsText(idx)))
            {
                ApplyAlignHint(a.Value, isTable, ref v, ref changed);
            }
            else if (isTable && name.Equals("cellpadding", StringComparison.Ordinal) && TryParseHintDimension(a.Value, out Length cp) && cp.Kind == LengthKind.Px)
            {
                _cellPadding[idx] = cp.Value;
            }
        }

        // Browsers start a table over with the initial alignment where it would inherit one that places blocks: the table's box is
        // placed by it, the text in its cells is not (docs/layout-conventions.md, alignment that places blocks).
        if (isTable && v.TextAlignBlocks && _tree.ParentOf(idx) is int up and >= 0 && _tree.Styles[_tree.StyleOf(up)] is var above
            && above.TextAlignBlocks && above.TextAlign == v.TextAlign)
        {
            v.TextAlign = TextAlignKind.Start;
            v.TextAlignBlocks = false;
            changed = true;
        }

        if (!isTable && tag.Length == 2 && tag[1] != 'r' && NearestTable(idx) is int owner and >= 0 && _tableBorder.TryGetValue(owner, out int tb) && tb == 0)
        {
            // The user agent sheet gives cells an inset border "only if the table's border is not equivalent to zero". Sides the author
            // styled keep their own border.
            if (v.BorderTopStyle == BorderStyleKind.Inset)
            {
                v.BorderTopStyle = BorderStyleKind.None;
                v.BorderTopWidth = 0;
                changed = true;
            }

            if (v.BorderRightStyle == BorderStyleKind.Inset)
            {
                v.BorderRightStyle = BorderStyleKind.None;
                v.BorderRightWidth = 0;
                changed = true;
            }

            if (v.BorderBottomStyle == BorderStyleKind.Inset)
            {
                v.BorderBottomStyle = BorderStyleKind.None;
                v.BorderBottomWidth = 0;
                changed = true;
            }

            if (v.BorderLeftStyle == BorderStyleKind.Inset)
            {
                v.BorderLeftStyle = BorderStyleKind.None;
                v.BorderLeftWidth = 0;
                changed = true;
            }
        }

        // cellpadding pads each side of a cell the author left alone: one side styled by the author keeps only that side.
        if (tag is "td" or "th" && TablePaddingHint(idx) is var pad and >= 0)
        {
            Length hint = new(LengthKind.Px, pad);
            if (TakesCellPadding(idx, "padding-top", v.PaddingTop))
            {
                v.PaddingTop = hint;
                changed = true;
            }

            if (TakesCellPadding(idx, "padding-right", v.PaddingRight))
            {
                v.PaddingRight = hint;
                changed = true;
            }

            if (TakesCellPadding(idx, "padding-bottom", v.PaddingBottom))
            {
                v.PaddingBottom = hint;
                changed = true;
            }

            if (TakesCellPadding(idx, "padding-left", v.PaddingLeft))
            {
                v.PaddingLeft = hint;
                changed = true;
            }
        }

        if (changed)
        {
            _tree.ReplaceStyle(idx, _tree.Styles.Derive(_tree.StyleOf(idx), in v));
        }
    }

    // HTML Standard §15.3.3 (hr): width, align and size are presentational hints. A hint applies where the computed value is still the user
    // agent's default (an author rule wins). Chrome gives a sized rule a border box of exactly `size` px, so the content height is size - 2.
    private void ApplyRuleHints(Node element, int idx)
    {
        ComputedValues v = _tree.Styles[_tree.StyleOf(idx)];
        bool changed = false;
        foreach (Attr a in element.Attributes)
        {
            ReadOnlySpan<char> name = a.LocalName;
            if (name.Equals("width", StringComparison.Ordinal) && v.Width.Kind == LengthKind.Auto && TryParseHintDimension(a.Value, out Length w))
            {
                v.Width = w;
                changed = true;
            }
            else if (name.Equals("size", StringComparison.Ordinal) && v.Height.Kind == LengthKind.Auto && TryParseHintDimension(a.Value, out Length sz) && sz.Kind == LengthKind.Px && sz.Value > 1)
            {
                v.Height = new Length(LengthKind.Px, sz.Value - 2);
                changed = true;
            }
            else if (name.Equals("align", StringComparison.Ordinal) && v.MarginLeft.Kind == LengthKind.Auto && v.MarginRight.Kind == LengthKind.Auto)
            {
                ReadOnlySpan<char> value = a.Value.Trim();
                if (value.Equals("left", StringComparison.OrdinalIgnoreCase))
                {
                    v.MarginLeft = Length.Zero;
                    changed = true;
                }
                else if (value.Equals("right", StringComparison.OrdinalIgnoreCase))
                {
                    v.MarginRight = Length.Zero;
                    changed = true;
                }
            }
        }

        if (changed)
        {
            _tree.ReplaceStyle(idx, _tree.Styles.Derive(_tree.StyleOf(idx), in v));
        }
    }

    // HTML Standard §15.4.1 (Embedded content): an iframe whose frameborder attribute is 0 has no border; the user agent sheet's inset border
    // stays for any other value. An author rule that set its own border is left alone.
    private void ApplyFrameHints(Node element, int idx)
    {
        if (element.GetAttribute("frameborder")?.Trim() is not ("0" or "no" or "NO" or "No"))
        {
            return;
        }

        ComputedValues v = _tree.Styles[_tree.StyleOf(idx)];
        if (v.BorderTopStyle != BorderStyleKind.Inset || v.BorderRightStyle != BorderStyleKind.Inset || v.BorderBottomStyle != BorderStyleKind.Inset || v.BorderLeftStyle != BorderStyleKind.Inset)
        {
            return;
        }

        v.BorderTopStyle = v.BorderRightStyle = v.BorderBottomStyle = v.BorderLeftStyle = BorderStyleKind.None;
        v.BorderTopWidth = v.BorderRightWidth = v.BorderBottomWidth = v.BorderLeftWidth = 0;
        _tree.ReplaceStyle(idx, _tree.Styles.Derive(_tree.StyleOf(idx), in v));
    }

    // HTML Standard §15.3.3 (body margins), §15.3.8 (col width) and §15.4.3 (img align, hspace, vspace, border): presentational hints that
    // apply where the computed value is still the user agent's default.
    private void ApplyLegacyHints(Node element, int idx, string tag)
    {
        ComputedValues v = _tree.Styles[_tree.StyleOf(idx)];
        bool changed = false;
        bool body = tag.Length == 4 && tag[0] == 'b';
        bool img = tag.Equals("img", StringComparison.Ordinal);
        string? marginWidth = null, leftMargin = null, marginHeight = null, topMargin = null;
        foreach (Attr a in element.Attributes)
        {
            ReadOnlySpan<char> name = a.LocalName;
            if (body)
            {
                if (name.Equals("marginwidth", StringComparison.Ordinal))
                {
                    marginWidth = a.Value.ToString();
                }
                else if (name.Equals("leftmargin", StringComparison.Ordinal))
                {
                    leftMargin = a.Value.ToString();
                }
                else if (name.Equals("marginheight", StringComparison.Ordinal))
                {
                    marginHeight = a.Value.ToString();
                }
                else if (name.Equals("topmargin", StringComparison.Ordinal))
                {
                    topMargin = a.Value.ToString();
                }
            }
            else if (img)
            {
                ApplyImageHint(name, a.Value, ref v, ref changed);
            }
            else if (name.Equals("width", StringComparison.Ordinal) && v.Width.Kind == LengthKind.Auto && TryParseHintDimension(a.Value, out Length w))
            {
                v.Width = w;
                changed = true;
            }
        }

        if (body)
        {
            // The first attribute that exists decides; a value that does not parse leaves the 8px default.
            if ((marginWidth ?? leftMargin) is { } mw && v.MarginLeft.Kind == LengthKind.Px && v.MarginLeft.Value == 8 && v.MarginRight.Kind == LengthKind.Px && v.MarginRight.Value == 8)
            {
                if (TryParseHintDimension(mw, out Length l) && l.Kind == LengthKind.Px)
                {
                    v.MarginLeft = v.MarginRight = l;
                    changed = true;
                }
            }

            if ((marginHeight ?? topMargin) is { } mh && v.MarginTop.Kind == LengthKind.Px && v.MarginTop.Value == 8 && v.MarginBottom.Kind == LengthKind.Px && v.MarginBottom.Value == 8)
            {
                if (TryParseHintDimension(mh, out Length t) && t.Kind == LengthKind.Px)
                {
                    v.MarginTop = v.MarginBottom = t;
                    changed = true;
                }
            }
        }

        if (changed)
        {
            _tree.ReplaceStyle(idx, _tree.Styles.Derive(_tree.StyleOf(idx), in v));
        }
    }

    private static void ApplyImageHint(ReadOnlySpan<char> name, ReadOnlySpan<char> value, ref ComputedValues v, ref bool changed)
    {
        // The user agent sheet gives an image with align=left a 3 px right margin and one with align=right a 3 px left margin; the hint has
        // higher precedence than the sheet, so hspace replaces those too.
        if (name.Equals("hspace", StringComparison.Ordinal) && TryParseHintDimension(value, out Length h) && h.Kind == LengthKind.Px
            && v.MarginLeft.Kind == LengthKind.Px && (v.MarginLeft.Value == 0 || (v.MarginLeft.Value == 3 && v.Floating == FloatKind.Right))
            && v.MarginRight.Kind == LengthKind.Px && (v.MarginRight.Value == 0 || (v.MarginRight.Value == 3 && v.Floating == FloatKind.Left)))
        {
            v.MarginLeft = v.MarginRight = h;
            changed = true;
        }
        else if (name.Equals("vspace", StringComparison.Ordinal) && TryParseHintDimension(value, out Length vs) && vs.Kind == LengthKind.Px
            && v.MarginTop.Kind == LengthKind.Px && v.MarginTop.Value == 0 && v.MarginBottom.Kind == LengthKind.Px && v.MarginBottom.Value == 0)
        {
            v.MarginTop = v.MarginBottom = vs;
            changed = true;
        }
        else if (name.Equals("border", StringComparison.Ordinal) && TryParseHintDimension(value, out Length b) && b.Kind == LengthKind.Px && b.Value > 0
            && v.BorderTopStyle == BorderStyleKind.None && v.BorderRightStyle == BorderStyleKind.None && v.BorderBottomStyle == BorderStyleKind.None && v.BorderLeftStyle == BorderStyleKind.None)
        {
            v.BorderTopStyle = v.BorderRightStyle = v.BorderBottomStyle = v.BorderLeftStyle = BorderStyleKind.Solid;
            v.BorderTopWidth = v.BorderRightWidth = v.BorderBottomWidth = v.BorderLeftWidth = Math.Floor(b.Value);
            changed = true;
        }
        else if (name.Equals("align", StringComparison.Ordinal))
        {
            value = value.Trim();
            if (value.Equals("left", StringComparison.OrdinalIgnoreCase) && v.Floating == FloatKind.None)
            {
                v.Floating = FloatKind.Left;
                changed = true;
            }
            else if (value.Equals("right", StringComparison.OrdinalIgnoreCase) && v.Floating == FloatKind.None)
            {
                v.Floating = FloatKind.Right;
                changed = true;
            }
            else if (value.Equals("bottom", StringComparison.OrdinalIgnoreCase) && v.VerticalAlign == VerticalAlignKind.Bottom)
            {
                // HTML §15.4.3 maps align=bottom to the baseline (the image rests on it); the user agent sheet's vertical-align: bottom for it
                // would put the image on the line's bottom, and browsers keep the baseline.
                v.VerticalAlign = VerticalAlignKind.Baseline;
                changed = true;
            }
            else if (v.VerticalAlign == VerticalAlignKind.Baseline && !v.VerticalAlignBaselineMiddle)
            {
                if (value.Equals("top", StringComparison.OrdinalIgnoreCase))
                {
                    v.VerticalAlign = VerticalAlignKind.Top;
                }
                else if (value.Equals("texttop", StringComparison.OrdinalIgnoreCase))
                {
                    v.VerticalAlign = VerticalAlignKind.TextTop;
                }
                else if (value.Equals("absmiddle", StringComparison.OrdinalIgnoreCase) || value.Equals("abscenter", StringComparison.OrdinalIgnoreCase))
                {
                    v.VerticalAlign = VerticalAlignKind.Middle;
                }
                else if (value.Equals("middle", StringComparison.OrdinalIgnoreCase) || value.Equals("center", StringComparison.OrdinalIgnoreCase))
                {
                    // The vertical middle of the element sits on the parent's baseline (HTML §15.4.3).
                    v.VerticalAlignBaselineMiddle = true;
                }
                else
                {
                    return;
                }

                changed = true;
            }
        }
    }

    // HTML Standard §15.3.8: a table's border attribute is its border width in pixels; zero turns the user agent's outset border off, and
    // a value that does not parse counts as one.
    private void ApplyBorderHint(ReadOnlySpan<char> value, int idx, ref ComputedValues v, ref bool changed)
    {
        ReadOnlySpan<char> t = value.Trim();
        int n = 1;
        if (!t.IsEmpty && t.Length <= 6 && int.TryParse(t, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out int parsed))
        {
            n = parsed;
        }

        _tableBorder[idx] = n;
        if (v.BorderTopStyle != BorderStyleKind.Outset)
        {
            return;
        }

        if (n == 0)
        {
            v.BorderTopStyle = v.BorderRightStyle = v.BorderBottomStyle = v.BorderLeftStyle = BorderStyleKind.None;
            v.BorderTopWidth = v.BorderRightWidth = v.BorderBottomWidth = v.BorderLeftWidth = 0;
        }
        else
        {
            v.BorderTopWidth = v.BorderRightWidth = v.BorderBottomWidth = v.BorderLeftWidth = n;
        }

        changed = true;
    }

    private int NearestTable(int idx)
    {
        for (int p = _tree.ParentOf(idx); p >= 0; p = _tree.ParentOf(p))
        {
            if (_tree.KindOf(p) == (byte)StyledNodeKind.Element && _tree.TagNameOf(p).Equals("table", StringComparison.Ordinal))
            {
                return p;
            }
        }

        return -1;
    }

    // HTML Standard §15.3.8: align on a table floats it left or right or centers it with auto margins; on a row or cell it aligns the
    // content, block children included.
    private static void ApplyAlignHint(ReadOnlySpan<char> value, bool isTable, ref ComputedValues v, ref bool changed)
    {
        if (AlignKeyword(value) is not { } kind)
        {
            return;
        }

        if (!isTable)
        {
            v.TextAlign = kind;
            v.TextAlignBlocks = true;
        }
        else if (kind == TextAlignKind.Center)
        {
            v.MarginLeft = v.MarginRight = Length.Auto;
        }
        else
        {
            v.Floating = kind == TextAlignKind.Left ? FloatKind.Left : FloatKind.Right;
        }

        changed = true;
    }

    // A presentation hint loses to any author declaration.
    private bool AuthorAlignsText(int idx) => _tree.ComputedSourceOf(idx)?.GetSource("text-align") is { Origin: RecursiveAI.OneHtml.Css.StyleOrigin.Author };

    private static TextAlignKind? AlignKeyword(ReadOnlySpan<char> value) =>
        value.Equals("center", StringComparison.OrdinalIgnoreCase) || value.Equals("middle", StringComparison.OrdinalIgnoreCase) ? TextAlignKind.Center
        : value.Equals("left", StringComparison.OrdinalIgnoreCase) ? TextAlignKind.Left
        : value.Equals("right", StringComparison.OrdinalIgnoreCase) ? TextAlignKind.Right
        : null;

    // What the engine adds to the cascade for an element by its name, when the tree is built and on every restyle.
    private void ApplyElementHints(Node element, int idx, string tag)
    {
        if (element.Namespace != ElementNamespace.Html)
        {
            return;
        }

        ApplyQuirkyMargins(element, idx, tag);

        // align on a div places its block children too. The cascade's hint for it only carries the plain keyword, above any user sheet,
        // so it is completed here; descendants inherit from this style.
        if (tag.Equals("div", StringComparison.Ordinal) && element.GetAttribute("align") is { } divAlign)
        {
            ApplyDivAlignHint(divAlign.AsSpan().Trim(), idx);
        }
    }

    private void ApplyDivAlignHint(ReadOnlySpan<char> value, int idx)
    {
        // An author rule that chose another alignment wins over the attribute.
        ComputedValues v = _tree.Styles[_tree.StyleOf(idx)];
        if (AlignKeyword(value) is { } kind && v.TextAlign == kind && !v.TextAlignBlocks)
        {
            v.TextAlignBlocks = true;
            _tree.ReplaceStyle(idx, _tree.Styles.Derive(_tree.StyleOf(idx), in v));
        }
    }

    // A side takes cellpadding unless the author or the user declared it. Without a cascade to ask, the user agent's 1px stands for that.
    private bool TakesCellPadding(int idx, string property, Length side) => _tree.ComputedSourceOf(idx) is { } source
        ? source.GetSource(property) is not { Origin: RecursiveAI.OneHtml.Css.StyleOrigin.Author or RecursiveAI.OneHtml.Css.StyleOrigin.User }
        : side.Kind == LengthKind.Px && side.Value == 1;

    // The cellpadding of the nearest table ancestor, or -1.
    private double TablePaddingHint(int idx)
    {
        for (int p = _tree.ParentOf(idx); p >= 0; p = _tree.ParentOf(p))
        {
            if (_tree.KindOf(p) == (byte)StyledNodeKind.Element && _tree.TagNameOf(p).Equals("table", StringComparison.Ordinal))
            {
                return _cellPadding.TryGetValue(p, out double pad) ? pad : -1;
            }
        }

        return -1;
    }

    private static bool TryParseHintDimension(ReadOnlySpan<char> text, out Length value)
    {
        value = default;
        text = text.Trim();
        bool percent = !text.IsEmpty && text[^1] == '%';
        if (percent)
        {
            text = text[..^1];
        }

        if (text.IsEmpty || text.Length > 9 || !double.TryParse(text, System.Globalization.NumberStyles.AllowDecimalPoint, System.Globalization.CultureInfo.InvariantCulture, out double n) || n < 0)
        {
            return false;
        }

        value = new Length(percent ? LengthKind.Percent : LengthKind.Px, n);
        return true;
    }

    /// <summary>
    /// True when a row group, row or cell that moves from its styled parent to <paramref name="newParent"/> comes under a table whose attributes give
    /// cells something else: its styles carry the old table's padding and borders, so it has to be made again.
    /// </summary>
    internal bool TableHintsMove(int styledIdx, int newParent)
    {
        if ((_cellPadding.Count == 0 && _tableBorder.Count == 0) || _tree.KindOf(styledIdx) != (byte)StyledNodeKind.Element
            || _tree.TagNameOf(styledIdx) is not ("tbody" or "thead" or "tfoot" or "tr" or "td" or "th"))
        {
            return false;
        }

        int from = NearestTable(styledIdx);
        int to = newParent >= 0 && _tree.KindOf(newParent) == (byte)StyledNodeKind.Element && _tree.TagNameOf(newParent) == "table" ? newParent
            : newParent >= 0 ? NearestTable(newParent) : -1;
        return from != to && (PaddingOf(from) != PaddingOf(to) || BorderOf(from) != BorderOf(to));

        double PaddingOf(int table) => table >= 0 && _cellPadding.TryGetValue(table, out double p) ? p : -1;
        int BorderOf(int table) => table >= 0 && _tableBorder.TryGetValue(table, out int b) ? b : -1;
    }

    private readonly Dictionary<int, double> _cellPadding = [];
    private readonly Dictionary<int, int> _tableBorder = [];

    private static bool IsSpanTag(string tag) =>
        tag.Equals("td", StringComparison.Ordinal) || tag.Equals("th", StringComparison.Ordinal)
        || tag.Equals("col", StringComparison.Ordinal) || tag.Equals("colgroup", StringComparison.Ordinal);

    // HTML Standard §4.9.11 (processing model of tables): colspan and rowspan are non-negative integers; colspan is clamped to 1..1000,
    // rowspan to 0..65534. A column's or column group's span attribute follows the same rules as colspan.
    private void ApplySpanAttributes(Node element, int idx, string tag)
    {
        bool cell = tag.Length == 2 && tag[0] == 't';
        int cols = 1, rows = 1;
        foreach (Attr a in element.Attributes)
        {
            ReadOnlySpan<char> name = a.LocalName;
            if (cell && name.Equals("colspan", StringComparison.Ordinal))
            {
                cols = ParseNonNegative(a.Value, 1);
            }
            else if (cell && name.Equals("rowspan", StringComparison.Ordinal))
            {
                rows = ParseNonNegative(a.Value, 1);
            }
            else if (!cell && name.Equals("span", StringComparison.Ordinal))
            {
                cols = ParseNonNegative(a.Value, 1);
            }
        }

        _tree.SetSpans(idx, cols == 0 ? 1 : cols, rows);
    }

    // HTML Standard §2.3.4.1 rules for parsing non-negative integers, saturating at a large value.
    private static int ParseNonNegative(ReadOnlySpan<char> text, int fallback)
    {
        int i = 0;
        while (i < text.Length && text[i] is ' ' or '\t' or '\n' or '\f' or '\r')
        {
            i++;
        }

        if (i < text.Length && text[i] == '+')
        {
            i++;
        }

        if (i >= text.Length || !char.IsAsciiDigit(text[i]))
        {
            return fallback;
        }

        long v = 0;
        for (; i < text.Length && char.IsAsciiDigit(text[i]); i++)
        {
            v = Math.Min(1_000_000, (v * 10) + (text[i] - '0'));
        }

        return (int)v;
    }

    // HTML Standard §4.12.5: a canvas's width and height attributes are parsed with the rules for non-negative integers (§2.3.4.1);
    // a missing or invalid one gives the default, 300 by 150.
    private void ApplySizeAttributes(Node element, int idx, ReplacedKind kind)
    {
        if (kind != ReplacedKind.Canvas)
        {
            return;
        }

        int w = 300, h = 150;
        foreach (Attr a in element.Attributes)
        {
            if (a.LocalName.Equals("width", StringComparison.Ordinal))
            {
                w = ParseNonNegative(a.Value, 300);
            }
            else if (a.LocalName.Equals("height", StringComparison.Ordinal))
            {
                h = ParseNonNegative(a.Value, 150);
            }
        }

        _tree.SetNatural(idx, w, h);
    }

    // HTML §4.8.9, §4.8.10: whether the element shows its controls: the attribute, unless script (HtmlMediaElement.Controls) set the property.
    private bool MediaHasControls(Node element) =>
        Form is not null && Form.TryGetMedia(element, out Interaction.HtmlMediaElement m) && m.ControlsOverride is { } over ? over : element.GetAttribute("controls") is not null;

    // A video is as large as its picture once the host reported it (HTML §4.8.9, §15.4.2); the controls are painted from the element's state.
    private void ApplyMediaState(Node element, int idx, string tag)
    {
        byte flags = (byte)((MediaHasControls(element) ? 1 : 0) | (tag.Equals("audio", StringComparison.Ordinal) ? 2 : 0) | Painting.MediaOffer.ControlsList(element.GetAttribute("controlslist")));
        _tree.SetMediaFlags(idx, flags);
        if (tag.Equals("audio", StringComparison.Ordinal))
        {
            return;
        }

        bool hasFrame = TryVideoFrame(element, out Painting.ImageInfo frame);
        _tree.SetCanvasHandle(idx, hasFrame ? frame.Handle : null);
        if (TryVideoSize(element, hasFrame, in frame, out double width, out double height))
        {
            _tree.SetNatural(idx, width, height);
            _tree.SetNaturalRatio(idx, width / height);
        }
        else if (Images is not null && element.GetAttribute("poster") is { Length: > 0 } poster
            && Images.TryGetImage(poster, false, out Painting.ImageInfo info) && info.Width > 0 && info.Height > 0)
        {
            // HTML §15.4.2: until a frame is known, the video is as large as its poster.
            _tree.SetNatural(idx, info.Width, info.Height);
            _tree.SetNaturalRatio(idx, (double)info.Width / info.Height);
        }
    }

    // The frame the image source holds for a video element, asked for like a canvas's bitmap; here the reported size is the natural size.
    private bool TryVideoFrame(Node element, out Painting.ImageInfo frame)
    {
        frame = default;
        return Images is not null && Images.TryGetCanvas(element, out frame) && frame.Width > 0 && frame.Height > 0;
    }

    // The size of the video's picture: the frame of its media player, else the image source's frame, else the size the player's metadata gave.
    private bool TryVideoSize(Node element, bool hasFrame, in Painting.ImageInfo frame, out double width, out double height)
    {
        Interaction.HtmlMediaElement? m = Form is not null && Form.TryGetMedia(element, out Interaction.HtmlMediaElement found) ? found : null;
        bool player = m is { VideoWidth: > 0, VideoHeight: > 0 };
        if (hasFrame && !(player && m!.HasFrame))
        {
            (width, height) = (frame.Width, frame.Height);
            return true;
        }

        (width, height) = player ? (m!.VideoWidth, m.VideoHeight) : (0, 0);
        return player;
    }


    private static bool TryParseDimension(ReadOnlySpan<char> text, out double value)
    {
        value = 0;
        text = text.Trim();
        if (text.IsEmpty || text.Length > 9)
        {
            return false;
        }

        foreach (char c in text)
        {
            if (!char.IsAsciiDigit(c))
            {
                return false;
            }

            value = (value * 10) + (c - '0');
        }

        return true;
    }

    // HTML §4.8.4.3: the host may have chosen the image an img shows (srcset, sizes, picture); otherwise the src attribute.
    private ReadOnlySpan<char> ImageSourceOf(Node element, ReplacedKind kind)
    {
        if (kind == ReplacedKind.Image && Images is not null && element.LocalName.Equals("img", StringComparison.Ordinal) && Images.TryGetElementSource(element, out string chosen))
        {
            return chosen;
        }

        return SourceAttribute(element, kind);
    }

    // HTML §15.5.5: a details element has an internal shadow tree with a slot for its first summary and a slot for everything else, which
    // is the ::details-content pseudo-element. The second slot is a block box; it skips its contents (content-visibility: hidden) while the
    // details is closed, and the author's ::details-content rules can restyle it, including those two properties. What it holds inherits
    // from it, not from the details.
    private readonly Dictionary<int, int> _detailsWrap = [];

    // What the build keeps beside a node that leaves the tree: a later node may take its slot.
    internal void ForgetDetailsContent(int styledIdx)
    {
        _detailsWrap.Remove(styledIdx);
        _fieldsetOrig.Remove(styledIdx);
        _wrapperOf.Remove(styledIdx);
        _ranges.Remove(styledIdx);
    }

    /// <summary>True when the styled node is the wrapper that holds a details element's content.</summary>
    internal bool IsDetailsContent(int styledIdx) => _detailsWrap.TryGetValue(styledIdx, out int owner) && _tree.ParentOf(styledIdx) == owner;

    private StyleId DetailsContentStyle(StyleId parentStyle, int detailsIdx)
    {
        StyleTable table = _tree.Styles;
        StyleSource styles = _current;
        int source = _tree.SourceIndexOf(detailsIdx);
        Node details = default;
        ComputedStyle? ps = null;
        if (!styles.IsNull && source >= 0)
        {
            details = styles.Document.GetNode(source);
            if (details.IsElement)
            {
                ps = styles.GetPseudoStyle(details, PseudoElementKind.DetailsContent);
            }
        }

        StyleId sid = ps is null ? table.GetAnonymous(parentStyle, DisplayType.Block) : Resolve(ps, parentStyle, true, false);
        ComputedValues v = table[sid];
        if (ps is null || !ps.IsDeclared("display"))
        {
            // Without author styling of the pseudo-element, a details element that generates no box of its own passes that on to the wrapper,
            // so the wrapper adds no line break there (Display 3 §2.5: display: contents).
            bool open = !details.IsNull && details.HasAttribute("open");
            // Multicol 1 §6.1: a spanner spans only from the multicol container's own block formatting context, so the wrapper of an open
            // multicol details must not form a box of its own.
            v.Display = ps is null && table[parentStyle].Display.Outside == OuterDisplay.Contents ? table[parentStyle].Display
                : open && table[parentStyle].IsMulticol ? new DisplayType(OuterDisplay.Contents, InnerDisplay.Flow) : DisplayType.Block;
        }

        if (ps is null || !ps.IsDeclared("content-visibility"))
        {
            bool closed = details.IsNull || !details.HasAttribute("open");
            v.ContentVisibility = closed ? ContentVisibilityKind.Hidden : ContentVisibilityKind.Visible;
            v.DetailsClosed = closed;
        }

        return table.Derive(sid, in v);
    }

    private int EnsureDetailsContent(ref Frame f)
    {
        if (f.Wrap < 0)
        {
            StyleId s = DetailsContentStyle(_tree.StyleOf(f.Details), f.Details);
            f.Wrap = _tree.NewNode(StyledNodeKind.Element, f.Details, s, -1);
            if (f.Wrap >= 0)
            {
                _detailsWrap[f.Wrap] = f.Details;
            }
        }

        return f.Wrap >= 0 ? f.Wrap : f.Details;
    }

    private Frame NewFrame(Node element, int styledIndex)
    {
        if (ContentOverrides is not null && ContentOverrides.TryGetValue(element.Index, out string? text))
        {
            return new Frame(default, styledIndex, element) { Replacement = text };
        }

        if (!HasShadowContent && (element.IsShadowHost || element.IsSlot))
        {
            HasShadowContent = true;
        }

        var frame = new Frame(element.FlatFirstChild, styledIndex, element);
        if (IsHtmlTag(element, "details") && !element.IsShadowHost)
        {
            frame.Details = styledIndex;
            for (Node c = element.FlatFirstChild; !c.IsNull; c = c.FlatNextSibling)
            {
                if (c.IsElement && IsHtmlTag(c, "summary"))
                {
                    frame.Summary = c;
                    break;
                }
            }

            frame.Cursor = frame.Summary;
        }

        return frame;
    }

    /// <summary>
    /// True when the last build met a shadow host or a slot, so the tree follows the flat tree (CSS Scoping §2.2): the children of a host
    /// are its shadow root's children, and a slot's are the nodes assigned to it. Edits are applied in place only to light trees; a page with
    /// shadow content is built again, until slot-assignment changes are consumed incrementally.
    /// </summary>
    internal bool HasShadowContent { get; private set; }

    private struct Frame(Node cursor, int styledParent, Node owner)
    {
        public Node Cursor = cursor;
        public int StyledParent = styledParent;
        public Node Owner = owner;

        // A fieldset whose display is grid or flex: its rendered legend stays a child of the fieldset and every other child goes into the
        // anonymous content box (HTML §15.3.13), made when the first of them arrives.
        public int Fieldset = -1;
        public int Wrap = -1;

        // A details element: its first summary stays a child of the details, and every other child goes into the box of its
        // ::details-content pseudo-element (HTML §15.5.5), made when the first of them arrives. The summary is taken first wherever it sits.
        public int Details = -1;
        public Node Summary;
        public bool PastSummary;

        // The text that stands in for the element's children, when they were replaced; null when the document's children are used.
        public string? Replacement;

        // An inline svg's foreignObject elements, built in place of the svg's children (see HtmlFrontEnd.Foreign.cs), and how many are done.
        public List<Node>? Foreign;
        public int ForeignNext;
    }
}
