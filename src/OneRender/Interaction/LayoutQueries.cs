using OneRender.Layout;
using OneRender.Style;
using OneRender.Tree;
using RecursiveAI.OneHtml;

namespace OneRender.Interaction;

/// <summary>
/// The geometry queries of CSSOM View for the elements of a laid-out page, answered from the fragment tree. A query over a <see cref="LivePage"/> first
/// flushes the page's pending edits (a forced layout, as in a browser); an <see cref="HtmlPage"/> applies its changes as they happen. Lengths in CSS px; the integer members round the way the specification says
/// (CSSOM View §6: the value is rounded to the nearest integer, halves away from zero).
/// </summary>
/// <remarks>
/// Rectangles from <see cref="GetBoundingClientRect(Node)"/> and <see cref="GetClientRects(Node, Span{Rect})"/> are in viewport
/// coordinates: they follow scrolling and transforms. The <c>Offset*</c>, <c>Client*</c> and <c>Scroll*</c> sizes are layout values
/// that ignore transforms. A node that generated no box (for example <c>display: none</c>) answers zero, empty or null.
/// </remarks>
public sealed partial class LayoutQueries
{
    private readonly HtmlPage? _html;
    private readonly LivePage? _live;
    private readonly InteractivePage? _owner;
    private readonly StyledTree _styled;
    private readonly BoxTree _boxes;
    private readonly FragmentTree _fragments;
    private readonly ScrollState _scroll;
    private readonly HitTester _hits;

    /// <summary>Creates the queries for a page.</summary>
    /// <param name="page">The laid-out page.</param>
    /// <param name="hits">A hit tester for the page's fragment tree, used for the scroll and transform mapping.</param>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    /// <exception cref="ArgumentException">The hit tester is for another fragment tree.</exception>
    public LayoutQueries(HtmlPage page, HitTester hits) : this(page, hits, null)
    {
    }

    // `owner` is the interactive page that follows a mutable document: the MutableNode members commit its pending edits through it.
    internal LayoutQueries(HtmlPage page, HitTester hits, InteractivePage? owner)
    {
        _owner = owner;
        ArgumentNullException.ThrowIfNull(page);
        ArgumentNullException.ThrowIfNull(hits);
        if (!ReferenceEquals(page.Fragments, hits.Tree))
        {
            throw new ArgumentException("The hit tester is for another page.", nameof(hits));
        }

        _html = page;
        _styled = page.Styled;
        _boxes = page.Boxes;
        _fragments = page.Fragments;
        _scroll = page.Scroll;
        _hits = hits;
    }

    /// <summary>Creates the queries for a page built from a styled-node tree; every query first flushes the page's pending edits.</summary>
    /// <param name="page">The live page.</param>
    /// <param name="hits">A hit tester for the page's fragment tree, used for the scroll and transform mapping.</param>
    /// <remarks>Only the members that take a <see cref="StyledNode"/> answer for such a page; the <see cref="Node"/> members return their "no box" answers because there is no document.</remarks>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    /// <exception cref="ArgumentException">The hit tester is for another fragment tree.</exception>
    public LayoutQueries(LivePage page, HitTester hits)
    {
        ArgumentNullException.ThrowIfNull(page);
        ArgumentNullException.ThrowIfNull(hits);
        if (!ReferenceEquals(page.Fragments, hits.Tree))
        {
            throw new ArgumentException("The hit tester is for another page.", nameof(hits));
        }

        _live = page;
        _styled = page.Styled;
        _boxes = page.Boxes;
        _fragments = page.Fragments;
        _scroll = page.Scroll;
        _hits = hits;
    }

    // CSSOM View: a geometry query sees the effect of every edit made before it. The edits are applied here, and only what they
    // touched is laid out again.
    private void Sync()
    {
        if (_live is { NeedsFlush: true } live)
        {
            live.Flush();
        }

        _owner?.SyncAnchorScroll();
    }

    private double ViewportWidth => _html?.Options.ViewportWidth ?? _live!.ViewportWidth;

    private double ViewportHeight => _html?.Options.ViewportHeight ?? _live!.ViewportHeight;

    private StyledNode StyledOf(Node element)
    {
        Sync();
        return _html is null || element.IsNull || !ReferenceEquals(element.Document, _html.Document) ? default : _styled.FindBySource(element.Index);
    }

    private Box BoxOf(StyledNode s) => s.IsNull ? default : _boxes.PrincipalBox(s);

    private Fragment FirstFragment(StyledNode s) => _fragments.FragmentOf(BoxOf(s));

    private bool IsRoot(StyledNode s) => s.Equals(_styled.Root);

    // CSS Viewport 1 §4.1: apart from the rectangles, element geometry reads as unscaled lengths, the layout value divided by the element's
    // effective zoom. The viewport (the root element's client and scroll sizes) is in viewport units and is not divided.
    private static double Z(StyledNode s) => s.IsNull ? 1 : s.Values.Zoom;

    private static int Round(double v) => double.IsNaN(v) ? 0 : (int)Math.Clamp(Math.Round(v, MidpointRounding.AwayFromZero), int.MinValue, int.MaxValue);

    // ------------------------------------------------------------------ rectangles

    /// <summary><c>getClientRects()</c>: the border box of each fragment of the element in the viewport, in tree order; an inline box split across lines gives one per piece.</summary>
    /// <param name="element">The element.</param>
    /// <param name="rects">Receives the rectangles; extra ones are dropped.</param>
    /// <returns>The number written.</returns>
    public int GetClientRects(Node element, Span<Rect> rects) => GetClientRects(StyledOf(element), rects);

    /// <summary><see cref="GetClientRects(Node, Span{Rect})"/> for a styled node.</summary>
    /// <param name="element">The styled element.</param>
    /// <param name="rects">Receives the rectangles.</param>
    /// <returns>The number written.</returns>
    public int GetClientRects(StyledNode element, Span<Rect> rects)
    {
        Sync();
        int n = 0;
        FragmentTree tree = _fragments;
        Box principal = BoxOf(element);
        if (!principal.IsNull && principal.Kind == BoxKind.Inline)
        {
            if ((principal.Flags & BoxTraits.Wbr) != 0)
            {
                return 0; // a wbr has a box (getBoundingClientRect) but no client rects, as in Chrome
            }

            // An empty inline has no leaves, and still has the one rectangle of its own box, as wide as nothing (CSSOM View, getClientRects).
            if (TryLeafRects(principal, rects, out int leaves) && leaves > 0)
            {
                return leaves;
            }
        }

        for (Box box = BoxOf(element); !box.IsNull && n < rects.Length; box = box.NextPiece)
        {
            for (Fragment f = tree.FragmentOf(box); !f.IsNull && n < rects.Length; f = f.NextOfBox)
            {
                rects[n++] = _hits.ToViewport(f, _hits.AbsoluteBox(f.Index));
                if (f.NextOfBox.IsNull && !box.NextPiece.IsNull)
                {
                    // CSSOM View: the blocks that split an inline are rectangles of it too, as wide as the container (CSS2 §9.2.1.1).
                    for (int i = 0; n < rects.Length && tree.TryGetBlockContinuation(f, i, out Rect continuation); i++)
                    {
                        rects[n++] = _hits.ToViewport(f, continuation);
                    }
                }
            }
        }

        if (n == 0 && rects.Length > 0 && TryLinelessInline(principal, out Rect lineless))
        {
            rects[n++] = lineless;
        }

        return n;
    }

    // An inline box with no border, padding, margin, background, positioning or opacity makes no fragment of its own in Chrome, so its client
    // rects are those of what it holds: one per run of text (the hyphen a break adds is a run of its own), one for each forced break and wbr,
    // and one for each inline box that is drawn. An inline holding something atomic or a block keeps one rectangle per line piece.
    private bool TryLeafRects(Box principal, Span<Rect> rects, out int count)
    {
        count = 0;
        int n = 0;
        FragmentTree tree = _fragments;
        for (Box box = principal; !box.IsNull; box = box.NextPiece)
        {
            if (!box.NextPiece.IsNull && tree.TryGetBlockContinuation(tree.FragmentOf(box), 0, out _))
            {
                return false;
            }

            for (Fragment f = tree.FragmentOf(box); !f.IsNull; f = f.NextOfBox)
            {
                if (!IsCulledInline(f) || !LeafRects(f, rects, ref n))
                {
                    return false;
                }
            }
        }

        count = n;
        return true;
    }

    private bool LeafRects(Fragment f, Span<Rect> rects, ref int n)
    {
        // By the fragments' own links, not by recursion: culled inline boxes can nest as deep as the document.
        Fragment c = f.FirstChild;
        while (!c.IsNull)
        {
            if (c.Kind == FragmentKind.Text)
            {
                if (n < rects.Length)
                {
                    rects[n++] = _hits.ToViewport(c, _hits.AbsoluteBox(c.Index));
                }
            }
            else if (c.Kind != FragmentKind.Box)
            {
                return false;
            }
            else
            {
                BoxKind kind = c.Box.Kind;
                if (kind == BoxKind.Inline && (c.Box.Flags & BoxTraits.Wbr) == 0 && IsCulledInline(c))
                {
                    if (!c.FirstChild.IsNull)
                    {
                        c = c.FirstChild;
                        continue;
                    }
                }
                else if (kind is BoxKind.Inline or BoxKind.LineBreak)
                {
                    if (n < rects.Length)
                    {
                        rects[n++] = _hits.ToViewport(c, _hits.AbsoluteBox(c.Index));
                    }
                }
                else
                {
                    return false;
                }
            }

            while (c.NextSibling.IsNull)
            {
                c = c.Parent;
                if (c.Index == f.Index)
                {
                    return true;
                }
            }

            c = c.NextSibling;
        }

        return true;
    }

    private static bool IsCulledInline(Fragment f)
    {
        ComputedValues v = f.Box.Values;
        return f.Border.Horizontal == 0 && f.Border.Vertical == 0 && f.Padding.Horizontal == 0 && f.Padding.Vertical == 0
            && v.MarginLeft.Value == 0 && v.MarginRight.Value == 0 && v.BackgroundColor.A == 0 && v.Position == PositionKind.Static && v.Opacity >= 1;
    }

    /// <summary>
    /// <c>getBoundingClientRect()</c>: the smallest rectangle in the viewport that contains the element's client rects, ignoring empty
    /// ones unless all are empty; all zero when the element has none.
    /// </summary>
    /// <param name="element">The element.</param>
    /// <returns>The rectangle.</returns>
    public Rect GetBoundingClientRect(Node element)
    {
        StyledNode s = StyledOf(element);
        return s.IsNull && TrySvgRect(element, out Rect svgRect) ? svgRect : GetBoundingClientRect(s);
    }

    // An element inside an inline svg has no box of its own: its rectangle is the bounding box of its shapes (SVG 2 §8.9, getBBox) carried
    // through the transforms down to the svg's content box, then into the viewport. A tspan is the box of the text it holds.
    private bool TrySvgRect(Node element, out Rect rect)
    {
        rect = default;
        if (element.IsNull || !element.IsElement || element.Namespace != ElementNamespace.Svg)
        {
            return false;
        }

        for (Node a = element.Parent; !a.IsNull; a = a.Parent)
        {
            if (!a.IsElement || a.Namespace != ElementNamespace.Svg || !a.LocalName.Equals("svg", StringComparison.Ordinal))
            {
                continue;
            }

            StyledNode svg = _styled.FindBySource(a.Index);
            if (svg.IsNull || svg.Replaced != ReplacedKind.Svg)
            {
                continue;
            }

            Fragment first = FirstFragment(svg);
            if (first.IsNull || _hits.SvgSceneOf(first.Index, svg, out double ox, out double oy) is not { } scene || !scene.TryBounds(element, out double x, out double y, out double w, out double h))
            {
                return false;
            }

            Rect box = _hits.AbsoluteBox(first.Index);
            rect = _hits.ToViewport(first, new Rect(box.X + ox + x, box.Y + oy + y, w, h));
            return true;
        }

        return false;
    }

    /// <summary><see cref="GetBoundingClientRect(Node)"/> for a styled node.</summary>
    /// <param name="element">The styled element.</param>
    /// <returns>The rectangle.</returns>
    public Rect GetBoundingClientRect(StyledNode element)
    {
        Sync();
        bool any = false, anyNonEmpty = false;
        Rect all = default, nonEmpty = default;
        FragmentTree tree = _fragments;
        for (Box box = BoxOf(element); !box.IsNull; box = box.NextPiece)
        {
            for (Fragment f = tree.FragmentOf(box); !f.IsNull; f = f.NextOfBox)
            {
                Add(_hits.ToViewport(f, _hits.AbsoluteBox(f.Index)));
                if (f.NextOfBox.IsNull && !box.NextPiece.IsNull)
                {
                    // The blocks that split an inline are rectangles of it too, as in getClientRects (CSS2 §9.2.1.1).
                    for (int i = 0; tree.TryGetBlockContinuation(f, i, out Rect continuation); i++)
                    {
                        Add(_hits.ToViewport(f, continuation));
                    }
                }
            }
        }

        if (!any)
        {
            return TryLinelessInline(BoxOf(element), out Rect empty) ? empty : default;
        }

        return anyNonEmpty ? nonEmpty : all;

        void Add(Rect r)
        {
            // CSSOM View getBoundingClientRect: rectangles of no size do not stretch the union, and when all are such, the first is the answer.
            // As browsers do it, a rectangle counts when it has a height: a block of no height inside an inline does not give the inline its width.
            all = any ? all : r;
            any = true;
            if (r.Height > 0)
            {
                nonEmpty = anyNonEmpty ? nonEmpty.Union(r) : r;
                anyNonEmpty = true;
            }
        }
    }

    // An inline box in content that made no line (only out-of-flow boxes beside it) has no fragment, yet it exists and has one rectangle of no
    // size at the start of its container's content box, like the boxes of a phantom line (CSS Inline 3 section 2.2).
    private bool TryLinelessInline(Box box, out Rect rect)
    {
        rect = default;
        if (box.IsNull || box.Kind != BoxKind.Inline)
        {
            return false;
        }

        Box container = box.Parent;
        while (!container.IsNull && container.Kind == BoxKind.Inline)
        {
            container = container.Parent;
        }

        FragmentTree tree = _fragments;
        Fragment f = container.IsNull ? default : tree.FragmentOf(container);
        if (f.IsNull)
        {
            return false;
        }

        for (Fragment c = f.FirstChild; !c.IsNull; c = c.NextSibling)
        {
            if (c.Kind == FragmentKind.Line)
            {
                return false;
            }
        }

        Insets border = tree.BorderOf(f.Index), padding = tree.PaddingOf(f.Index);
        Rect outer = _hits.AbsoluteBox(f.Index);
        rect = _hits.ToViewport(f, new Rect(outer.X + border.Left + padding.Left, outer.Y + border.Top + padding.Top, 0, 0));
        return true;
    }

    internal Rect ViewportRectOf(Node element) => GetBoundingClientRect(StyledOf(element));

    // ------------------------------------------------------------------ offset*

    // The border boxes of all fragments of the principal box, in layout space, ignoring transforms and scrolling.
    private bool LayoutBox(StyledNode s, out Rect union)
    {
        union = default;
        bool any = false, anyNonEmpty = false;
        Rect nonEmpty = default;
        FragmentTree tree = _fragments;
        Box principal = BoxOf(s);
        for (Box box = principal; !box.IsNull; box = box.NextPiece)
        {
            for (Fragment f = tree.FragmentOf(box); !f.IsNull; f = f.NextOfBox)
            {
                Add(_hits.AbsoluteBox(f.Index), ref union, ref nonEmpty);
                if (f.NextOfBox.IsNull && !box.NextPiece.IsNull)
                {
                    for (int i = 0; tree.TryGetBlockContinuation(f, i, out Rect continuation); i++)
                    {
                        Add(continuation, ref union, ref nonEmpty);
                    }
                }
            }
        }

        // Every line piece counts, and an empty one does not stretch the box, as in getBoundingClientRect.
        if (anyNonEmpty)
        {
            union = nonEmpty;
        }

        return any;

        void Add(Rect r, ref Rect all, ref Rect filled)
        {
            // CSSOM View getBoundingClientRect: rectangles of no size do not stretch the union, and when all are such, the first is the answer.
            // As browsers do it, a rectangle counts when it has a height: a block of no height inside an inline does not give the inline its width.
            all = any ? all : r;
            any = true;
            if (r.Height > 0)
            {
                filled = anyNonEmpty ? filled.Union(r) : r;
                anyNonEmpty = true;
            }
        }
    }

    /// <summary>
    /// <c>Element.currentCSSZoom</c> (CSSOM View section 7.1): the element's effective zoom (CSS Viewport 1 section 4), the product of its own
    /// <c>zoom</c> and its ancestors'; 1 when it generates no box.
    /// </summary>
    /// <param name="element">The element.</param>
    public double CurrentCssZoom(Node element) => CurrentCssZoom(StyledOf(element), sync: false);

    /// <summary><see cref="CurrentCssZoom(Node)"/> for a styled node.</summary>
    /// <param name="element">The styled element.</param>
    public double CurrentCssZoom(StyledNode element) => CurrentCssZoom(element, sync: true);

    private double CurrentCssZoom(StyledNode element, bool sync)
    {
        if (sync)
        {
            Sync();
        }

        return LayoutBox(element, out _) ? Z(element) : 1;
    }

    /// <summary><c>offsetWidth</c>: the width of the border box in px, rounded; 0 without a box.</summary>
    /// <param name="element">The element.</param>
    public int OffsetWidth(Node element) => OffsetWidth(StyledOf(element), sync: false);

    /// <summary><see cref="OffsetWidth(Node)"/> for a styled node.</summary>
    /// <param name="element">The styled element.</param>
    public int OffsetWidth(StyledNode element) => OffsetWidth(element, sync: true);

    private int OffsetWidth(StyledNode element, bool sync)
    {
        if (sync)
        {
            Sync();
        }

        return LayoutBox(element, out Rect r) ? Round(r.Width / Z(element)) : 0;
    }

    /// <summary><see cref="OffsetHeight(Node)"/> for a styled node.</summary>
    /// <param name="element">The styled element.</param>
    public int OffsetHeight(StyledNode element)
    {
        Sync();
        return LayoutBox(element, out Rect r) ? Round(r.Height / Z(element)) : 0;
    }

    /// <summary><see cref="ClientWidth(Node)"/> for a styled node (the viewport width less a classic scrollbar for the root).</summary>
    /// <param name="element">The styled element.</param>
    public int ClientWidth(StyledNode element)
    {
        Sync();
        if (!element.IsNull && IsRoot(element))
        {
            return Round(ViewportRect().Width);
        }

        return HasClientBox(element, out Fragment f) ? Round(ClientExtent(f, horizontal: true) / Z(element)) : 0;
    }

    /// <summary><see cref="ClientHeight(Node)"/> for a styled node (the viewport height for the root).</summary>
    /// <param name="element">The styled element.</param>
    public int ClientHeight(StyledNode element)
    {
        Sync();
        if (!element.IsNull && IsRoot(element))
        {
            return Round(ViewportRect().Height);
        }

        return HasClientBox(element, out Fragment f) ? Round(ClientExtent(f, horizontal: false) / Z(element)) : 0;
    }

    /// <summary><c>offsetHeight</c>: the height of the border box in px, rounded; 0 without a box.</summary>
    /// <param name="element">The element.</param>
    public int OffsetHeight(Node element) => LayoutBox(StyledOf(element), out Rect r) ? Round(r.Height / Z(StyledOf(element))) : 0;

    /// <summary>
    /// <c>offsetParent</c>: the nearest ancestor that is positioned, is the <c>body</c>, or (for a statically positioned element) is a
    /// <c>td</c>, <c>th</c> or <c>table</c>; null for the root element, the body, fixed positioned elements and elements without a box.
    /// </summary>
    /// <param name="element">The element.</param>
    /// <returns>The ancestor, or the null node.</returns>
    public Node OffsetParent(Node element)
    {
        StyledNode s = StyledOf(element);
        if (s.IsNull || FirstFragment(s).IsNull || IsRoot(s) || FocusRules.IsHtml(element, "body"))
        {
            return default;
        }

        bool isStatic = s.Values.Position == PositionKind.Static;
        bool isFixed = s.Values.Position == PositionKind.Fixed;
        // CSSOM View §7.1 offsetParent: a fixed element with no ancestor that is a containing block for fixed descendants has none.
        if (isFixed && FixedContainingBlockAbove(element).IsNull)
        {
            return default;
        }

        // The ancestors are found through the flat tree, so a box inside a shadow root sees its host and slots. An ancestor that is not a
        // shadow-including ancestor of the element (the shadow tree an assigned element is slotted into) is hidden from it: it is never the
        // answer, and does not make the element sit in a fixed containing block. The shadow-including ancestors lie on the flat chain in their
        // own order (the host of a slotted node is above its slot), so `seen`, the next of them, is followed up along with the walk.
        bool inFixedCb = false;
        Node seen = ShadowIncludingParentElement(element);
        for (Node a = element.FlatParent; isFixed && a.IsElement; a = a.FlatParent)
        {
            if (!a.Equals(seen))
            {
                continue;
            }

            seen = ShadowIncludingParentElement(a);
            StyledNode sa = StyledOf(a);
            if (!sa.IsNull && !IsRoot(sa) && (sa.Values.CreatesTransformContext || sa.Values.CreatesFilterContainingBlock))
            {
                inFixedCb = true;
                break;
            }
        }

        seen = ShadowIncludingParentElement(element);
        // The containing block for fixed boxes last found above a hidden fixed ancestor: it is above the ones further up too, until the walk
        // passes it, so they need no walk of their own.
        Node found = default;
        for (Node a = element.FlatParent; a.IsElement; a = a.FlatParent)
        {
            if (a.Equals(found))
            {
                found = default;
            }

            StyledNode sa = StyledOf(a);
            if (!a.Equals(seen))
            {
                if (!sa.IsNull && sa.Values.Position == PositionKind.Fixed && found.IsNull)
                {
                    found = FixedContainingBlockAbove(a);
                    if (found.IsNull)
                    {
                        return default;
                    }
                }

                continue;
            }

            seen = ShadowIncludingParentElement(a);
            bool root = !sa.IsNull && IsRoot(sa);
            if (inFixedCb)
            {
                if (!sa.IsNull && !root && (sa.Values.CreatesTransformContext || sa.Values.CreatesFilterContainingBlock))
                {
                    return a;
                }
            }
            else if ((!sa.IsNull && !root && (sa.Values.Position != PositionKind.Static || sa.Values.CreatesTransformContext || sa.Values.CreatesFilterContainingBlock))
                || FocusRules.IsHtml(a, "body")
                || (isStatic && (FocusRules.IsHtml(a, "td") || FocusRules.IsHtml(a, "th") || FocusRules.IsHtml(a, "table"))))
            {
                return a;
            }
        }

        return default;
    }

    // The nearest ancestor of the node in the flat tree that is a containing block for fixed-positioned descendants (a transform, perspective
    // or filter; the root element is excepted), or the null node.
    private Node FixedContainingBlockAbove(Node n)
    {
        for (Node a = n.FlatParent; a.IsElement; a = a.FlatParent)
        {
            StyledNode sa = StyledOf(a);
            if (!sa.IsNull && !IsRoot(sa) && (sa.Values.CreatesTransformContext || sa.Values.CreatesFilterContainingBlock))
            {
                return a;
            }
        }

        return default;
    }

    // DOM §4.8 shadow-including ancestors: the node's parents, with a shadow root's parent being its host. The nearest of them that is an
    // element, or the null node.
    private static Node ShadowIncludingParentElement(Node node)
    {
        Node p = node.Parent;
        while (!p.IsNull && !p.IsElement)
        {
            p = p.Parent.IsNull && p.IsShadowRoot ? p.Host : p.Parent;
        }

        return p;
    }

    /// <summary><c>offsetLeft</c>: the distance from the padding edge of <see cref="OffsetParent(Node)"/> (or from the page origin when it is null) to the left border edge of the element's first box, rounded; 0 for the body and elements without a box.</summary>
    /// <param name="element">The element.</param>
    public int OffsetLeft(Node element) => Offset(element, vertical: false);

    /// <summary><c>offsetTop</c>: like <see cref="OffsetLeft(Node)"/> for the top edge.</summary>
    /// <param name="element">The element.</param>
    public int OffsetTop(Node element) => Offset(element, vertical: true);

    private int Offset(Node element, bool vertical)
    {
        StyledNode s = StyledOf(element);
        Fragment f = FirstFragment(s);
        if (f.IsNull || FocusRules.IsHtml(element, "body"))
        {
            return 0;
        }

        Rect r = _hits.AbsoluteBox(f.Index);
        _hits.StickyShiftOf(f.Index, out double sdx, out double sdy);
        double v = (vertical ? r.Y + sdy : r.X + sdx);
        Node parent = OffsetParent(element);
        // CSSOM View offsetLeft: a null or body offsetParent leaves the value relative to the initial containing block origin.
        if (!parent.IsNull && !FocusRules.IsHtml(parent, "body"))
        {
            Fragment pf = FirstFragment(StyledOf(parent));
            if (!pf.IsNull)
            {
                Rect pr = _hits.AbsoluteBox(pf.Index);
                _hits.StickyShiftOf(pf.Index, out double pdx, out double pdy);
                v -= vertical ? pr.Y + pdy + pf.Border.Top : pr.X + pdx + pf.Border.Left;
            }
        }

        return Round(v / Z(s));
    }

    // ------------------------------------------------------------------ client*

    private bool HasClientBox(StyledNode s, out Fragment f)
    {
        f = FirstFragment(s);
        if (f.IsNull)
        {
            return false;
        }

        // CSSOM View: no CSS layout box, or an inline box that is not replaced, gives zero.
        Box box = f.Box;
        return !(box.Kind == BoxKind.Inline);
    }

    // CSSOM View §6: clientWidth and clientHeight are the padding box less the scroll bars, which a classic bar takes from the padding box
    // (CSS Overflow 3 §3), so a box that has bars, or keeps a gutter for them with `scrollbar-gutter`, reports what is left.
    private double ClientExtent(Fragment f, bool horizontal)
    {
        if (f.Box.Context == FormattingContext.Table)
        {
            // CSS Tables 3 §2: the table wrapper box, which is the element's principal box for CSSOM View, has no border or padding of its own
            // (those belong to the table grid box inside it), so its padding box is its border box.
            return horizontal ? f.BorderBox.Width : f.BorderBox.Height;
        }

        double extent = horizontal ? f.BorderBox.Width - f.Border.Horizontal : f.BorderBox.Height - f.Border.Vertical;
        extent -= ClipInset(f, !horizontal, trailing: false) + ClipInset(f, !horizontal, trailing: true);
        Box box = f.Box;
        if (ScrollbarBits.Applies(in box.Values))
        {
            ScrollbarBits.PhysicalGuttersOf(_boxes, box.Index, in box.Values, out double left, out double right, out double bottom);
            extent -= horizontal ? left + right : bottom;
        }

        return Math.Max(0, extent);
    }

    // CSSOM View §6 (client*): a single-line text field clips its text at the content box in the inline axis, so the inline padding is
    // outside what client* reports: it moves clientLeft/clientTop in and narrows clientWidth/clientHeight. The block axis keeps the padding box.
    private static double ClipInset(Fragment f, bool vertical, bool trailing)
    {
        Box box = f.Box;
        if (box.Values.Control is not (Forms.ControlKind.TextField or Forms.ControlKind.Password))
        {
            return 0;
        }

        bool verticalMode = box.Values.WritingMode is not WritingModeKind.HorizontalTb;
        if (verticalMode != vertical)
        {
            return 0;
        }

        Insets p = f.Padding;
        return vertical ? (trailing ? p.Bottom : p.Top) : (trailing ? p.Right : p.Left);
    }

    /// <summary><c>clientTop</c>: the top border width, rounded; 0 for inline boxes and elements without a box.</summary>
    /// <param name="element">The element.</param>
    public int ClientTop(Node element) => HasClientBox(StyledOf(element), out Fragment f) && f.Box.Context != FormattingContext.Table ? Round((f.Border.Top + ClipInset(f, vertical: true, trailing: false)) / Z(StyledOf(element))) : 0;

    /// <summary><c>clientLeft</c>: the left border width, rounded.</summary>
    /// <param name="element">The element.</param>
    public int ClientLeft(Node element) => HasClientBox(StyledOf(element), out Fragment f) && f.Box.Context != FormattingContext.Table ? Round((f.Border.Left + ClipInset(f, vertical: false, trailing: false)) / Z(StyledOf(element))) : 0;

    /// <summary>
    /// <c>clientWidth</c>: the width of the padding box (no scroll bars are drawn), rounded; the viewport width for the root element
    /// and, in quirks mode, for the body; 0 for inline boxes and elements without a box.
    /// </summary>
    /// <param name="element">The element.</param>
    public int ClientWidth(Node element)
    {
        StyledNode s = StyledOf(element);
        if (IsViewportElement(element, s))
        {
            return Round(ViewportRect().Width);
        }

        return HasClientBox(s, out Fragment f) ? Round(ClientExtent(f, horizontal: true) / Z(s)) : 0;
    }

    /// <summary><c>clientHeight</c>: see <see cref="ClientWidth(Node)"/>.</summary>
    /// <param name="element">The element.</param>
    public int ClientHeight(Node element)
    {
        StyledNode s = StyledOf(element);
        if (IsViewportElement(element, s))
        {
            return Round(ViewportRect().Height);
        }

        return HasClientBox(s, out Fragment f) ? Round(ClientExtent(f, horizontal: false) / Z(s)) : 0;
    }

    private bool IsViewportElement(Node element, StyledNode s) =>
        !s.IsNull && (IsRoot(s) || (_html is not null && _html.Document.Mode == QuirksMode.Quirks && FocusRules.IsHtml(element, "body")));

    // ------------------------------------------------------------------ scroll*

    /// <summary>
    /// <c>scrollWidth</c>: the width of the scrollable overflow area measured from the padding edge, at least <see cref="ClientWidth(Node)"/>, rounded.
    /// For the root element it is at least the viewport width.
    /// </summary>
    /// <param name="element">The element.</param>
    public int ScrollWidth(Node element)
    {
        StyledNode s = StyledOf(element);
        Fragment f = FirstFragment(s);
        // CSSOM View: an inline box has no scrolling area, whatever it holds.
        if (f.IsNull || f.Box.Kind == BoxKind.Inline)
        {
            return 0;
        }

        int client = ClientWidth(element);
        if (!IsRoot(s) && s.Values.SkipsContents)
        {
            // CSS Containment 2 §4: there is nothing in the box to scroll to, though its contents are laid out so that they can be measured.
            return client;
        }

        if (IsRoot(s))
        {
            ScrollRange vr = _hits.ViewportRange;
            if (vr.MinX < 0)
            {
                // The page starts at the right edge: the area runs from the viewport's right edge to the furthest reachable point on the left.
                return Math.Max(client, Round(client - vr.MinX));
            }

            return Math.Max(client, Round(_fragments.OverflowOf(0).Right + _fragments.BorderBoxOf(0).X));
        }

        if (_hits.IsScrollContainer(f.Index))
        {
            ScrollRange.Origin(in f.Box.Values, f.Box.Context == FormattingContext.Flex, out bool startsRight, out _);
            if (startsRight && f.Box.Values.WritingMode == WritingModeKind.HorizontalTb)
            {
                // CSSOM View §6: the scroll origin is the right edge, so what lies past it cannot be reached and only the overflow toward the
                // left makes the area wider (CSS Overflow 3 §2.2).
                return Math.Max(client, Round(client - ScrollRange.Of(_fragments, f.Index, in f.Box.Values).MinX / Z(s)));
            }
        }

        // The overflow rect always includes the border box; only content past it extends the padding-edge-based scroll area.
        // A scroll container's overflow area starts from its padding box and never counts its own border (CSS Overflow 3 §2.2), so it is read
        // as it stands; for other boxes the stored area includes the border box, and only what lies past it counts.
        double reach = f.ScrollableOverflow.Right;
        if (!_hits.IsScrollContainer(f.Index) && !IsViewportElement(element, s) && TryReachWithoutEscaping(f, horizontal: true, out double contained))
        {
            reach = contained;
        }
        else if (!_hits.IsScrollContainer(f.Index) && reach <= f.BorderBox.Width)
        {
            reach = ChildReach(f, 0, 0, horizontal: true, 0);
        }

        double leftGutter = 0;
        if (_hits.IsScrollContainer(f.Index) && ScrollbarBits.Applies(in s.Values))
        {
            Box sb = f.Box;
            ScrollbarBits.PhysicalGuttersOf(_boxes, sb.Index, in sb.Values, out leftGutter, out _, out _);
        }

        double zoom = Z(s);
        int width = Math.Max(client, Round((reach - f.Border.Left - leftGutter) / zoom));
        if (s.Values.Direction == DirectionKind.Rtl && !_hits.IsScrollContainer(f.Index) && f.ScrollableOverflow.X < f.Border.Left)
        {
            // CSS Overflow 3 §2.2 and CSSOM View: in a right-to-left scroll container the overflow reaches the start (left) edge, and the
            // scrollable area extends that far (the negative scroll offsets).
            width += Round((f.Border.Left - f.ScrollableOverflow.X) / zoom);
        }

        return width;
    }

    /// <summary><c>scrollHeight</c>: see <see cref="ScrollWidth(Node)"/>.</summary>
    /// <param name="element">The element.</param>
    public int ScrollHeight(Node element)
    {
        StyledNode s = StyledOf(element);
        Fragment f = FirstFragment(s);
        if (f.IsNull || f.Box.Kind == BoxKind.Inline)
        {
            return 0;
        }

        int client = ClientHeight(element);
        if (!IsRoot(s) && s.Values.SkipsContents)
        {
            return client;
        }

        if (IsRoot(s))
        {
            return Math.Max(client, Round(_fragments.OverflowOf(0).Bottom + _fragments.BorderBoxOf(0).Y));
        }

        if (_hits.IsScrollContainer(f.Index))
        {
            ScrollRange.Origin(in f.Box.Values, f.Box.Context == FormattingContext.Flex, out _, out bool startsBottom);
            if (startsBottom)
            {
                return Math.Max(client, Round(client - ScrollRange.Of(_fragments, f.Index, in f.Box.Values).MinY / Z(s)));
            }
        }

        double reach = f.ScrollableOverflow.Bottom;
        if (!_hits.IsScrollContainer(f.Index) && !IsViewportElement(element, s) && TryReachWithoutEscaping(f, horizontal: false, out double contained))
        {
            reach = contained;
        }
        else if (!_hits.IsScrollContainer(f.Index) && reach <= f.BorderBox.Height)
        {
            reach = ChildReach(f, 0, 0, horizontal: false, 0);
        }

        double zoom = Z(s);
        int height = Math.Max(client, Round((reach - f.Border.Top) / zoom));
        return height;
    }

    // The far edge, in the box's own border-box space, of the border boxes of its box children (through line boxes). The stored overflow area
    // of a box that is not a scroll container starts from its border box, so a child that a negative margin pulls into the border would
    // otherwise vanish into it; CSS Overflow 3 §2.2 measures the area from the padding box.
    private static double ChildReach(Fragment f, double ox, double oy, bool horizontal, int depth)
    {
        double reach = 0;
        int seen = 0;
        for (Fragment c = f.FirstChild; !c.IsNull && seen++ < 100_000; c = c.NextSibling)
        {
            Rect r = c.BorderBox;
            if (c.Kind == FragmentKind.Line && depth < 2)
            {
                reach = Math.Max(reach, ChildReach(c, ox + r.X, oy + r.Y, horizontal, depth + 1));
            }
            else if (c.Kind == FragmentKind.Box)
            {
                reach = Math.Max(reach, horizontal ? ox + r.Right : oy + r.Bottom);
            }
        }

        return reach;
    }

    // CSS Overflow 3 §2.2: the scrollable overflow of a box holds the boxes it is in the containing block chain of. The stored area also
    // takes in the absolutely positioned descendants that are placed against a box further out, so where there are such boxes the reach is
    // measured without them. False when there are none.
    private static bool TryReachWithoutEscaping(Fragment f, bool horizontal, out double reach)
    {
        bool escaped = false;
        int seen = 0;
        reach = ContainedReach(f, f.Box, 0, 0, horizontal, 0, ref seen, ref escaped);
        return escaped;
    }

    private static double ContainedReach(Fragment f, Box element, double ox, double oy, bool horizontal, int depth, ref int seen, ref bool escaped)
    {
        double reach = 0;
        for (Fragment c = f.FirstChild; !c.IsNull && seen++ < 100_000; c = c.NextSibling)
        {
            bool box = c.Kind == FragmentKind.Box;
            if (!box && c.Kind != FragmentKind.Line)
            {
                continue;
            }

            if (box && c.Box.IsPositionedOutside(element))
            {
                escaped = true;
                continue;
            }

            Rect r = c.BorderBox;
            if (box)
            {
                reach = Math.Max(reach, horizontal ? ox + r.Right : oy + r.Bottom);
                if ((horizontal ? c.Box.Values.OverflowX : c.Box.Values.OverflowY) != OverflowKind.Visible)
                {
                    continue;
                }
            }

            bool inner = false;
            double within = depth < 64 ? ContainedReach(c, element, ox + r.X, oy + r.Y, horizontal, depth + 1, ref seen, ref inner) : 0;
            escaped |= inner;
            Rect own = c.ScrollableOverflow;
            reach = Math.Max(reach, inner ? within : horizontal ? ox + r.X + own.Right : oy + r.Y + own.Bottom);
        }

        return reach;
    }

    /// <summary><c>scrollLeft</c>: the horizontal scroll offset of a scroll container, or of the viewport for the root element; 0 otherwise.</summary>
    /// <param name="element">The element.</param>
    public double ScrollLeft(Node element) => ScrollOffset(element).X;

    /// <summary><c>scrollTop</c>: the vertical scroll offset; see <see cref="ScrollLeft(Node)"/>.</summary>
    /// <param name="element">The element.</param>
    public double ScrollTop(Node element) => ScrollOffset(element).Y;

    private (double X, double Y) ScrollOffset(Node element)
    {
        StyledNode s = StyledOf(element);
        if (s.IsNull)
        {
            return default;
        }

        if (IsRoot(s))
        {
            ScrollRange r = _hits.ViewportRange;
            return (r.ClampX(_scroll.ViewportX), r.ClampY(_scroll.ViewportY));
        }

        if (_owner is not null && !element.IsNull)
        {
            // A single-line field being edited scrolls its text inside itself (HTML §15.5.1); that offset is its scrollLeft.
            double editing = _owner.EditScrollLeft(element);
            if (editing >= 0)
            {
                return (editing / Z(s), 0);
            }
        }

        Box box = BoxOf(s);
        Fragment f = FirstFragment(s);
        if (f.IsNull)
        {
            return default;
        }

        if (!_hits.IsScrollContainer(f.Index))
        {
            return default;
        }

        (double x, double y) = _scroll.GetOffset(_fragments, box);
        double z = Z(s);
        return (x / z, y / z);
    }
}
