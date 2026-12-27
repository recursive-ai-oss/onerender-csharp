using System.Numerics;
using OneRender.Interaction;
using OneRender.Painting;
using OneRender.Style;
using OneRender.Tree;

namespace OneRender.Layout;

// CSS Anchor Positioning 1 for absolutely positioned boxes: finding the anchor, resolving anchor() and anchor-size(), the position-area
// grid, area-specific alignment, position-try fallbacks and position-visibility.
public sealed partial class BlockLayoutEngine
{
    private const int MaxTryOptions = 32;

    private sealed class AnchorEvalEnv(BlockLayoutEngine owner) : AnchorEnv
    {
        public override double Anchor(AnchorExpr e, AnchorSlot slot) => owner.EvalAnchor(e, slot);

        public override double AnchorSize(AnchorExpr e, AnchorSlot slot) => owner.EvalAnchorSize(e, slot);
    }

    private AnchorEvalEnv? _anEnv;

    /// <summary>The page's scroll positions, which anchored boxes are placed by; null when the page keeps none.</summary>
    internal ScrollState? AnchorScrollState { get; set; }

    // Boxes that declare anchor names, in tree order; rebuilt once per layout pass, on first use.
    private int[] _anNamed = new int[16];
    private int _anNamedCount;
    private bool _anIndexBuilt;

    // Per box: the pass in which its absolutely positioned box was resolved (an anchor that is itself positioned counts only once placed).
    private int[] _anDone = new int[64];
    private int[] _anCbBox = new int[64]; // for a box placed in this pass: the box generating its containing block, -1 for the initial one
    private int _anGen = 1;

    // The box being resolved and what its anchor expressions are measured against.
    private int _anQuery = -1;
    private bool _anIsFixed;
    private int _anCbFrag = -2; // the fragment of the containing block of the box being resolved (-1 initial containing block, -2 none)
    private AnchorStyle? _anStyle;
    private double _anCbX, _anCbY, _anCbW, _anCbH;
    private bool _anCbRtl;
    private bool _anSelfRtl;
    private FlowFrame _anSelfFrame;
    private FlowFrame _anFrame; // the frame the containing block's content is laid out in, and the one fragment coordinates are in
    private int _anDefault = -2; // -2 not looked up yet, -1 none
    private double _anDefL, _anDefT, _anDefR, _anDefB;
    private bool _anDefaultMissing;
    private double _anScrollX, _anScrollY; // the default anchor's scroll and sticky displacement that its rectangle includes
    private bool _anScrolls; // whether anything that scrolls or sticks lies between the default anchor and the box
    private double _anShiftX, _anShiftY; // the default anchor's scrolling since the offset it was measured with was remembered
    private RememberedScroll.Entry? _anRemembered; // the remembered scroll offsets of the box being resolved
    private int _anOption = -1; // the position option the box is being laid out with
    private int _anAnchoredEdges; // edges of the inset-modified containing block the anchor gave (bits: top, right, bottom, left)
    private bool _anRecalculate; // whether that layout is an anchor recalculation point (CSS Anchor Positioning 1 §3.3)
    private int _anRefAxes; // page axes an anchor() on the default anchor was evaluated in (bit 0 horizontal, bit 1 vertical)

    // What the resolution of one box leaves for the fallback loop and for position-visibility.
    private double _anFitL, _anFitT, _anFitR, _anFitB; // margin box, document space
    private double _anImL, _anImT, _anImR, _anImB; // inset-modified containing block, document space
    private bool _anImNegative;

    private int[] _anRank = []; // each box's place in tree order

    private bool ComesAfter(int a, int b) => _anRank[a] > _anRank[b];

    private void BeginAnchors(int boxCount)
    {
        if (_anDone.Length < boxCount)
        {
            _anDone = new int[Math.Max(boxCount, _anDone.Length * 2)];
            _anCbBox = new int[_anDone.Length];
        }

        _anIndexBuilt = false;
        _anNamedCount = 0;
        _anGen++;
        if (_anGen == int.MaxValue)
        {
            Array.Clear(_anDone);
            _anGen = 1;
        }
    }

    private void EnsureAnchorIndex()
    {
        if (_anIndexBuilt)
        {
            return;
        }

        _anIndexBuilt = true;
        _anNamedCount = 0;
        if (_anDone.Length < _boxes.Count)
        {
            _anDone = new int[Math.Max(_boxes.Count, _anDone.Length * 2)];
            _anCbBox = new int[_anDone.Length];
        }

        int n = _boxes.Count;
        if (_anRank.Length < n)
        {
            _anRank = new int[Math.Max(n, _anRank.Length * 2)];
        }

        // Tree order, walked: boxes added by an edit take numbers at the end wherever they stand.
        int rank = 0;
        for (int i = n > 0 ? 0 : -1; i >= 0;)
        {
            _anRank[i] = rank++;
            // anchor-name applies to elements that generate a principal box (Anchor Positioning 1 §2.1), which a ::marker does not.
            if (_boxes.Make(i).Values.AnchorData?.Names is not null && (_boxes.Make(i).Flags & BoxTraits.Continuation) == 0 && _boxes.Make(i).Kind != BoxKind.Marker)
            {
                if (_anNamedCount == _anNamed.Length)
                {
                    Array.Resize(ref _anNamed, _anNamed.Length * 2);
                }

                _anNamed[_anNamedCount++] = i;
            }

            int next = _boxes.FirstChildOf(i);
            for (int up = i; next < 0 && up > 0; up = _boxes.ParentOf(up))
            {
                next = _boxes.NextSiblingOf(up);
            }

            i = next;
        }
    }

    // anchor-scope limits the names of its own tree only (CSS Anchor Positioning 1 section 2.2). An unknown tree matches any.
    private static bool SameTree(int a, int b) => a == 0 || b == 0 || a == b;

    private static bool HasName(AnchorStyle? a, string name)
    {
        if (a?.Names is null)
        {
            return false;
        }

        foreach (string s in a.Names)
        {
            if (string.Equals(s, name, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private bool IsAbsolutelyPositioned(int box) => _boxes.Make(box).Values.Position is PositionKind.Absolute or PositionKind.Fixed;

    // Like IsDescendantOrSelf on the element tree rather than the box tree: a block inside an inline box is placed beside that inline's box
    // by the block-in-inline split, but its element is still inside the inline's element.
    private bool IsStyledDescendantOrSelf(int box, int ancestor)
    {
        StyledNode target = _boxes.NodeOf(ancestor);
        if (target.IsNull)
        {
            return false;
        }

        for (StyledNode n = _boxes.NodeOf(box); !n.IsNull; n = n.Parent)
        {
            if (n == target)
            {
                return true;
            }
        }

        return false;
    }

    private bool IsDescendantOrSelf(int box, int ancestor)
    {
        for (int b = box; b >= 0; b = _boxes.ParentOf(b))
        {
            if (b == ancestor)
            {
                return true;
            }
        }

        return false;
    }

    // The nearest ancestor-or-self whose anchor-scope covers the name, or -1.
    // The nearest element whose anchor-scope covers the name. Walked over elements, not boxes: a display: contents element scopes too.
    private StyledNode NearestScope(int box, string name, bool includeSelf, int tree)
    {
        StyledNode n = _boxes.NodeOf(box);
        if (!n.IsNull && !includeSelf)
        {
            n = n.Parent;
        }

        for (; !n.IsNull; n = n.Parent)
        {
            AnchorStyle? a = n.Values.AnchorData;
            if (a is not null && a.ScopeKind != 0 && SameTree(DeclaredTree(a.ScopeTree, n), tree) && (a.ScopeKind == 1 || HasScopeName(a, name)))
            {
                return n;
            }
        }

        return default;
    }

    private bool IsInside(int box, StyledNode ancestor)
    {
        for (StyledNode n = _boxes.NodeOf(box); !n.IsNull; n = n.Parent)
        {
            if (n == ancestor)
            {
                return true;
            }
        }

        return false;
    }

    private static bool HasScopeName(AnchorStyle a, string name)
    {
        if (a.ScopeNames is null)
        {
            return false;
        }

        foreach (string s in a.ScopeNames)
        {
            if (string.Equals(s, name, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Anchor Positioning 1 §2.3: whether <paramref name="anchor"/> is an acceptable anchor element for the positioned box <paramref name="query"/>.</summary>
    // CSS Anchor Positioning 1 §2.1 (anchor names are tree-scoped names, CSS Scoping 1 §3.1): a reference sees the names declared in its own
    // tree and in the trees that contain it (a shadow tree sees its host's tree and above), never those of a tree below it. The tree of a
    // name and of a reference is that of the declaration; where that is unknown, that of the element.
    private bool NameVisibleFrom(int anchor, int query, int reference)
    {
        if (_boxes.Styled.SourceDocument is not { } doc)
        {
            return true;
        }

        int named = NameTreeOf(anchor);
        reference = DeclaredTree(reference, _boxes.NodeOf(query));
        int ta = named == 0 ? TreeOfBox(doc, anchor) : RootOfTree(doc, named), tq = reference == 0 ? TreeOfBox(doc, query) : RootOfTree(doc, reference);
        for (int guard = 0; ta != tq && guard < 256; guard++)
        {
            if (tq < 0)
            {
                return false;
            }

            tq = TreeOf(doc, doc.GetNode(tq).Host.Index);
        }

        return ta == tq;
    }

    private int NameTreeOf(int anchor) => DeclaredTree(_boxes.Make(anchor).Values.AnchorData?.NameTree ?? 0, _boxes.NodeOf(anchor));

    // Elements with equal styles may share one computed style, which then names the sheet of only one of their trees. A tree that cannot
    // style the element (not one containing it, its own shadow tree or its slot's) is another tree with the same rule: the element's own.
    private int DeclaredTree(int tree, StyledNode node)
    {
        while (!node.IsNull && node.SourceIndex < 0)
        {
            node = node.Parent;
        }

        if (tree < 2 || node.IsNull || _boxes.Styled.SourceDocument is not { } doc)
        {
            return tree;
        }

        int root = RootOfTree(doc, tree);
        RecursiveAI.OneHtml.Node element = doc.GetNode(node.SourceIndex);
        if (element.IsShadowHost && element.ShadowRoot.Index == root)
        {
            return tree;
        }

        if (element.AssignedSlot is { IsNull: false } slot && TreeOf(doc, slot.Index) == root)
        {
            return tree;
        }

        int own = TreeOf(doc, node.SourceIndex);
        for (int t = own, guard = 0; t >= 0 && guard < 256; t = TreeOf(doc, doc.GetNode(t).Host.Index), guard++)
        {
            if (t == root)
            {
                return tree;
            }
        }

        return own >= 0 ? doc.GetNode(own).Host.Index + 2 : element.IsShadowHost ? node.SourceIndex + 2 : tree;
    }

    // DeclarationSource.TreeOf's number as the source index of the shadow root, or -1 for the document tree.
    private static int RootOfTree(RecursiveAI.OneHtml.Document doc, int tree) =>
        tree >= 2 && doc.GetNode(tree - 2) is { IsShadowHost: true } host ? host.ShadowRoot.Index : -1;

    // The source index of the shadow root a box's element is in, or -1 for the document tree.
    private int TreeOfBox(RecursiveAI.OneHtml.Document doc, int box)
    {
        StyledNode n = _boxes.NodeOf(box);
        while (!n.IsNull && n.SourceIndex < 0)
        {
            n = n.Parent;
        }

        return n.IsNull ? -1 : TreeOf(doc, n.SourceIndex);
    }

    private static int TreeOf(RecursiveAI.OneHtml.Document doc, int sourceIndex)
    {
        RecursiveAI.OneHtml.Node root = doc.GetNode(sourceIndex).ContainingShadowRoot;
        return root.IsNull ? -1 : root.Index;
    }

    private bool AcceptableAnchor(int anchor, int query, string? name, int tree = 0)
    {
        if (anchor == query || _out.FirstFragmentOfBox(anchor) < 0)
        {
            return false;
        }

        if (name is not null && !NameVisibleFrom(anchor, query, tree))
        {
            return false;
        }

        // Laid out strictly before: an anchor that is positioned (or sits in a positioned box) counts only once that box is placed, and
        // never when it is the box itself or sits inside it.
        for (int x = anchor; x >= 0; x = _boxes.ParentOf(x))
        {
            if (x == query)
            {
                return false;
            }

            if (IsAbsolutelyPositioned(x) && _anDone[x] != _anGen)
            {
                return false;
            }
        }

        // The containing blocks must agree: the anchor's is the positioned box's, or is itself an acceptable anchor (and so on up).
        if (!SharesContainingBlockChain(anchor, query))
        {
            return false;
        }

        if (name is not null)
        {
            // anchor-scope: a name an element scopes is visible only inside its subtree, and an element that scopes it sees only anchors inside.
            StyledNode sa = NearestScope(anchor, name, includeSelf: true, NameTreeOf(anchor));
            if (!sa.IsNull && (sa == _boxes.NodeOf(query) || !IsInside(query, sa)))
            {
                return false;
            }

            StyledNode sq = NearestScope(query, name, includeSelf: false, NameTreeOf(anchor));
            if (!sq.IsNull && !IsInside(anchor, sq))
            {
                return false;
            }
        }

        return true;
    }

    // The box that generates the containing block a box was laid out in: the abs containing block of a positioned box, else the nearest
    // block container above it. -1 for the initial containing block, which no element generates.
    private int OriginalCbOf(int box)
    {
        if (IsAbsolutelyPositioned(box))
        {
            if ((uint)box < (uint)_anDone.Length && _anDone[box] == _anGen)
            {
                return _anCbBox[box];
            }

            for (int e = 0; e < _absCount; e++)
            {
                if (_abs[e].Box == box)
                {
                    return _abs[e].Cb >= 0 ? _out.BoxOf(_abs[e].Cb) : -1;
                }
            }

            return -1;
        }

        int p = _boxes.ParentOf(box);
        while (p >= 0 && _boxes.Make(p).Kind != BoxKind.Container)
        {
            p = _boxes.ParentOf(p);
        }

        return p;
    }

    // §2.3 "laid out strictly before", second half: same original containing block, or the element generating the anchor's containing block
    // is itself acceptable for the positioned box. An anchor outside the positioned box's containing block therefore never qualifies
    // unless the two blocks chain up to a shared one.
    private bool SharesContainingBlockChain(int anchor, int query)
    {
        int qcb = OriginalCbOf(query);
        int a = anchor;
        for (int steps = 0; steps <= _boxes.Count; steps++)
        {
            int acb = OriginalCbOf(a);
            if (acb == qcb)
            {
                // Tree order counts where the two meet: a box positioned in a block inside the query's own may come after it.
                return !(IsAbsolutelyPositioned(a) && ComesAfter(a, query));
            }

            // An inline box is the containing block of the positioned box, but the blocks inside it that a block-in-inline split gave their own
            // block container still belong to that inline: what is laid out in it before the positioned box counts as in the same block.
            if (qcb >= 0 && _boxes.Make(qcb).Kind == BoxKind.Inline && IsStyledDescendantOrSelf(a, qcb))
            {
                return true;
            }

            if (acb < 0)
            {
                return false;
            }

            a = acb;
        }

        return false;
    }

    /// <summary>Anchor Positioning 1 §2.3: the nearest ancestor with the name, else the last such element in tree order; -1 for none.</summary>
    private int FindAnchor(string name, int query, int tree)
    {
        EnsureAnchorIndex();
        for (int b = _boxes.ParentOf(query); b >= 0; b = _boxes.ParentOf(b))
        {
            if (HasName(_boxes.Make(b).Values.AnchorData, name) && AcceptableAnchor(b, query, name, tree))
            {
                return b;
            }
        }

        for (int k = _anNamedCount - 1; k >= 0; k--)
        {
            int b = _anNamed[k];
            if (HasName(_boxes.Make(b).Values.AnchorData, name) && AcceptableAnchor(b, query, name, tree))
            {
                return b;
            }
        }

        return -1;
    }

    // The implicit anchor element (§2.4.1): the originating element of a pseudo-element.
    private int ImplicitAnchorOf(int query)
    {
        StyledNode node = _boxes.NodeOf(query);
        if (node.IsNull)
        {
            return -1;
        }

        StyledNodeKind kind = node.Kind;
        if (kind is StyledNodeKind.Before or StyledNodeKind.After or StyledNodeKind.Marker or StyledNodeKind.FirstLetter)
        {
            Box origin = _boxes.PrincipalBox(node.Parent);
            if (!origin.IsNull && AcceptableAnchor(origin.Index, query, null))
            {
                return origin.Index;
            }
        }

        if (kind == StyledNodeKind.Element && _boxes.Styled.SourceDocument is { } doc)
        {
            return PopoverInvokerOf(doc, node, query);
        }

        return -1;
    }

    // Anchor Positioning 1 §2.4.1: a popover's invoker (the element whose popovertarget names it) is its implicit anchor. The invoker is the
    // first such element in tree order, which is the one a click on it would use.
    private int PopoverInvokerOf(RecursiveAI.OneHtml.Document doc, StyledNode node, int query)
    {
        RecursiveAI.OneHtml.Node el = doc.GetNode(node.SourceIndex);
        if (el.IsNull || !el.IsElement || !FocusRules.TryGetAttribute(el, "popover", out _) || !FocusRules.TryGetAttribute(el, "id", out ReadOnlySpan<char> id) || id.IsEmpty)
        {
            return -1;
        }

        for (RecursiveAI.OneHtml.Node n = doc.Root.NextInDocumentOrder(default); !n.IsNull; n = n.NextInDocumentOrder(default))
        {
            if (n.IsElement && FocusRules.TryGetAttribute(n, "popovertarget", out ReadOnlySpan<char> target) && target.Equals(id, StringComparison.Ordinal))
            {
                StyledNode sn = _boxes.Styled.FindBySource(n.Index);
                if (sn.IsNull)
                {
                    return -1;
                }

                Box b = _boxes.PrincipalBox(sn);
                return !b.IsNull && AcceptableAnchor(b.Index, query, null) ? b.Index : -1;
            }
        }

        return -1;
    }

    // Anchor Positioning 1 §2.4.2, match-parent: the same default anchor element as the parent (the originating element of a pseudo-element),
    // when the parent is one `position-anchor` applies to (an absolutely positioned box) and the element is acceptable for this box too.
    private int MatchParentAnchor(int query)
    {
        int up = _boxes.ParentOf(query);
        int element = up >= 0 ? DefaultAnchorElementOf(up, 0) : -1;
        return element >= 0 && AcceptableAnchor(element, query, null) ? element : -1;
    }

    private int DefaultAnchorElementOf(int box, int hops)
    {
        if (hops > 64 || !IsAbsolutelyPositioned(box))
        {
            return -1; // position-anchor applies only to absolutely positioned boxes
        }

        AnchorStyle? an = _boxes.Make(box).Values.AnchorData;
        int kind = an?.AnchorKind ?? 0;
        if (kind == 0)
        {
            kind = an is not null && an.Area.IsSet ? 2 : 1;
        }

        switch (kind)
        {
            case 2: return ImplicitAnchorOf(box);
            case 3: return FindAnchor(an!.AnchorName!, box, an.AnchorTree);
            case 4:
            {
                int up = _boxes.ParentOf(box);
                int element = up >= 0 ? DefaultAnchorElementOf(up, hops + 1) : -1;
                return element >= 0 && AcceptableAnchor(element, box, null) ? element : -1;
            }

            default: return -1;
        }
    }

    private int ResolveDefaultAnchor()
    {
        if (_anDefault != -2)
        {
            return _anDefault;
        }

        AnchorStyle a = _anStyle!;
        int kind = a.AnchorKind;
        if (kind == 0)
        {
            kind = a.Area.IsSet ? 2 : 1;
        }

        int found = kind switch
        {
            2 => ImplicitAnchorOf(_anQuery),
            3 => FindAnchor(a.AnchorName!, _anQuery, a.AnchorTree),
            4 => MatchParentAnchor(_anQuery),
            _ => -1,
        };
        _anDefault = found;
        if (found >= 0 && RectOfBox(found, out double l, out double t, out double r, out double b))
        {
            _anDefL = l;
            _anDefT = t;
            _anDefR = r;
            _anDefB = b;
            ApplyAnchorScroll(found);
        }
        else
        {
            _anDefault = -1;
        }

        return _anDefault;
    }

    // Anchor Positioning 1 §3.5: the default anchor is measured where scrolling and sticky positioning show it, so the position area, the
    // fallback choice and position-visibility all answer to the current scroll. Later scrolling only translates the box until the next flush.
    private void ApplyAnchorScroll(int found)
    {
        int f = AnchorScrollState is null ? -1 : _out.FirstFragmentOfBox(found);
        if (f < 0)
        {
            return;
        }

        _anScrolls = ScrollOffsetOfAnchor(found, f, out _anScrollX, out _anScrollY, out _anShiftX, out _anShiftY);
        ShiftByPageDistance(_anScrollX, _anScrollY, ref _anDefL, ref _anDefT, ref _anDefR, ref _anDefB);
    }

    // Anchor Positioning 1 §3.3: an anchor is measured with its scroll containers at their initial positions plus its remembered scroll
    // offset. The shift is how far scrolling has carried it since. Returns whether anything that scrolls or sticks lies between the two.
    private bool ScrollOffsetOfAnchor(int anchor, int fragment, out double x, out double y, out double shiftX, out double shiftY)
    {
        bool depends = AnchorScroll.Of(_out, AnchorScrollState!, fragment, _anCbFrag, _anIsFixed && _anCbFrag < 0, _vpSource, _icbW, _icbH, out x, out y, layingOut: true, turned: _anFrame != FlowFrame.HorizontalTb);
        shiftX = x;
        shiftY = y;
        int node = _boxes.NodeIndexOf(anchor);

        // A position area's lines at the default anchor follow it as it scrolls, so that the box is sized to the room there is now.
        if (node >= 0 && !(anchor == _anDefault && _anStyle!.Area.IsSet))
        {
            _anRemembered?.Use(node, _boxes.Styled.GenerationOf(node), ref x, ref y);
        }

        shiftX -= x;
        shiftY -= y;
        return depends;
    }

    // Moves a rectangle in the containing block's frame by a distance along the page's axes.
    private void ShiftByPageDistance(double dx, double dy, ref double l, ref double t, ref double r, ref double b)
    {
        for (int pageAxis = 0; pageAxis < 2; pageAxis++)
        {
            double d = pageAxis == 0 ? dx : dy;
            PageAxisInFrame(_anFrame, pageAxis, out int frameAxis, out bool pageMinIsFrameMin);
            d = pageMinIsFrameMin ? d : -d;
            if (frameAxis == 0)
            {
                l += d;
                r += d;
            }
            else
            {
                t += d;
                b += d;
            }
        }
    }

    // The nearest scroll container around a fragment's box, as its fragment; -1 when that is the viewport.
    private int ScrollerAround(int f)
    {
        for (int p = _out.ParentOf(f), n = 0; p >= 0 && n < 4096; p = _out.ParentOf(p), n++)
        {
            int box = _out.BoxOf(p);
            if ((FragmentKind)_out.KindOf(p) == FragmentKind.Box && box >= 0 && box != _vpSource && _boxes.Make(box).Values.IsScrollContainer)
            {
                return p;
            }
        }

        return -1;
    }

    // Anchor Positioning 1 §3.3: a box compensates for the default anchor's scrolling also when what an inset refers to scrolls with that
    // anchor.
    private bool ScrollsWithDefaultAnchor(int target)
    {
        int def = ResolveDefaultAnchor();
        if (def < 0 || AnchorScrollState is null)
        {
            return false;
        }

        int a = _out.FirstFragmentOfBox(target), b = _out.FirstFragmentOfBox(def);
        return a >= 0 && b >= 0 && ScrollerAround(a) == ScrollerAround(b);
    }

    // Anchor Positioning 1 §2 (fragmented anchors): a box outside the fragmentation context that holds the anchor measures the bounding
    // rectangle of the anchor's box fragments, while a box inside it sees the anchor unfragmented. The columns are only cut once the whole
    // layout is done, so the first pass lists the anchors that outside boxes refer to, and a second pass measures them in the cut tree.
    private int[] _anWant = new int[8];
    private int[] _anFrWant = new int[32];
    private int[] _anFrFrag = new int[32];
    private double[] _anFrR = new double[128];
    private int _anFrN;
    private int _anChainBox = -1;
    private Matrix4x4 _anChainM;
    private bool _anChainHas;
    private Matrix4x4[] _anFrM = new Matrix4x4[32];
    private bool[] _anFrHas = new bool[32];
    private int _anWantN;
    private bool _anFinalPass;

    private int MulticolOfBox(int box)
    {
        for (int x = _boxes.ParentOf(box), n = 0; x >= 0 && n < 100_000; x = _boxes.ParentOf(x), n++)
        {
            if (_boxes.Make(x).Values.IsMulticol)
            {
                return x;
            }
        }

        return -1;
    }

    /// <summary>The border box of an anchor in document space: the bounding rectangle of its fragments (§2).</summary>
    private bool RectOfBox(int box, out double l, out double t, out double r, out double b)
    {
        _boxes.NoteAnchor(box);
        if (_anQuery >= 0 && _anCbFrag != -2)
        {
            int m = MulticolOfBox(box);
            if (m >= 0)
            {
                int cbBox = _anCbFrag >= 0 ? _out.BoxOf(_anCbFrag) : -1;
                if (cbBox == m || !IsDescendantOrSelf(cbBox, m))
                {
                    int w = -1;
                    for (int i = 0; i < _anWantN; i++)
                    {
                        if (_anWant[i] == box)
                        {
                            w = i;
                            break;
                        }
                    }

                    if (_anFinalPass && w >= 0)
                    {
                        // A transformed anchor is transformed fragment by fragment, each about its own box (Transforms 1 §2).
                        l = t = double.PositiveInfinity;
                        r = b = double.NegativeInfinity;
                        for (int j = 0; j < _anFrN; j++)
                        {
                            if (_anFrWant[j] != w)
                            {
                                continue;
                            }

                            double fl = _anFrR[j * 4], ft = _anFrR[(j * 4) + 1], fr = _anFrR[(j * 4) + 2], fb = _anFrR[(j * 4) + 3];
                            _anChainBox = box;
                            _anChainM = _anFrM[j];
                            _anChainHas = _anFrHas[j];
                            TransformToContainingBlock(box, ref fl, ref ft, ref fr, ref fb);
                            _anChainBox = -1;
                            l = Math.Min(l, fl);
                            t = Math.Min(t, ft);
                            r = Math.Max(r, fr);
                            b = Math.Max(b, fb);
                        }

                        return _anFrN > 0 && l <= r;
                    }

                    if (!_anFinalPass && w < 0 && _anWantN < 4096)
                    {
                        if (_anWantN == _anWant.Length)
                        {
                            Array.Resize(ref _anWant, _anWantN * 2);
                        }

                        _anWant[_anWantN++] = box;
                    }
                }
            }
        }

        return RectOfBoxRaw(box, out l, out t, out r, out b);
    }

    // After a pass: the document-space rectangle of each fragment of each wanted anchor in the cut tree.
    private void MeasureWantedAnchors()
    {
        int n = _out.Count;
        EnsureOrigins(n);
        FillOrigins(0, n);
        _anFrN = 0;
        for (int i = 0; i < _anWantN; i++)
        {
            for (int piece = _anWant[i], guard = 0; piece >= 0 && guard < 1024; piece = _boxes.NextPieceOf(piece), guard++)
            {
                for (int f = _out.FirstFragmentOfBox(piece); f >= 0; f = _out.NextOfBoxOf(f))
                {
                    if (_anFrN == _anFrWant.Length)
                    {
                        Array.Resize(ref _anFrWant, _anFrN * 2);
                        Array.Resize(ref _anFrFrag, _anFrN * 2);
                        Array.Resize(ref _anFrM, _anFrN * 2);
                        Array.Resize(ref _anFrHas, _anFrN * 2);
                        Array.Resize(ref _anFrR, _anFrN * 8);
                    }

                    Rect bb = _out.BorderBoxOf(f);
                    _anFrWant[_anFrN] = i;
                    _anFrFrag[_anFrN] = f;
                    _anFrR[_anFrN * 4] = _ox[f];
                    _anFrR[(_anFrN * 4) + 1] = _oy[f];
                    _anFrR[(_anFrN * 4) + 2] = _ox[f] + bb.Width;
                    _anFrR[(_anFrN * 4) + 3] = _oy[f] + bb.Height;
                    var own = new RectF((float)_ox[f], (float)_oy[f], (float)bb.Width, (float)bb.Height);
                    Matrix4x4 om = Matrix4x4.Identity;
                    _anFrHas[_anFrN] = _boxes.Make(piece).Values.HasTransform && TransformGeometry.Compute(in _boxes.Make(piece).Values, in own, in own, out om);
                    _anFrM[_anFrN] = om;
                    _anFrN++;
                }
            }
        }
    }

    // The same without the fragmentation rule.
    private bool RectOfBoxRaw(int box, out double l, out double t, out double r, out double b)
    {
        l = t = double.PositiveInfinity;
        r = b = double.NegativeInfinity;
        bool any = false;
        // An inline box that blocks inside it split into pieces is one anchor: its rectangle covers every piece and, for the blocks between
        // two pieces, the full width of the container, as the anonymous block that holds each of them does.
        for (int piece = box, guard = 0; piece >= 0 && guard < 1024; piece = _boxes.NextPieceOf(piece), guard++)
        {
            for (int f = _out.FirstFragmentOfBox(piece); f >= 0; f = _out.NextOfBoxOf(f))
            {
                Rect bb = _out.BorderBoxOf(f);
                double x = _ox[f], y = _oy[f];
                l = Math.Min(l, x);
                t = Math.Min(t, y);
                r = Math.Max(r, x + bb.Width);
                b = Math.Max(b, y + bb.Height);
                any = true;
            }

            int nextPiece = _boxes.NextPieceOf(piece);
            if (nextPiece >= 0 && any)
            {
                UnionSplitBlocks(piece, nextPiece, ref l, ref t, ref r, ref b);
            }
        }

        if (any && _anCbFrag != -2)
        {
            TransformToContainingBlock(box, ref l, ref t, ref r, ref b);
        }

        return any;
    }

    // The blocks laid out between two pieces of a split inline box sit beside the pieces' outermost ancestors under one block container.
    private void UnionSplitBlocks(int first, int second, ref double l, ref double t, ref double r, ref double b)
    {
        int ta = first, tb = second;
        while (_boxes.ParentOf(ta) >= 0 && _boxes.Make(_boxes.ParentOf(ta)).Kind == BoxKind.Inline)
        {
            ta = _boxes.ParentOf(ta);
        }

        while (_boxes.ParentOf(tb) >= 0 && _boxes.Make(_boxes.ParentOf(tb)).Kind == BoxKind.Inline)
        {
            tb = _boxes.ParentOf(tb);
        }

        // The pieces share a block container, or sit in two anonymous blocks of one; the blocks between them are the siblings in between.
        int sa = ta, sb = tb;
        if (_boxes.ParentOf(sa) != _boxes.ParentOf(sb))
        {
            sa = _boxes.ParentOf(ta);
            sb = _boxes.ParentOf(tb);
        }

        int container = _boxes.ParentOf(sa);
        int cf = container >= 0 ? _out.FirstFragmentOfBox(container) : -1;
        if (cf < 0 || container != _boxes.ParentOf(sb))
        {
            return;
        }

        Rect cbb = _out.BorderBoxOf(cf);
        Insets cbd = _out.BorderOf(cf);
        ref readonly ComputedValues cv = ref _boxes.Make(container).Values;
        double left = _ox[cf] + cbd.Left + Pad(cv.PaddingLeft, cbb.Width), right = _ox[cf] + cbb.Width - cbd.Right - Pad(cv.PaddingRight, cbb.Width);
        for (int s = _boxes.NextSiblingOf(sa), n = 0; s >= 0 && s != sb && n < 4096; s = _boxes.NextSiblingOf(s), n++)
        {
            if (_boxes.Make(s).Level != BoxLevel.Block || IsAbsolutelyPositioned(s))
            {
                continue;
            }

            for (int f = _out.FirstFragmentOfBox(s); f >= 0; f = _out.NextOfBoxOf(f))
            {
                Rect bb = _out.BorderBoxOf(f);
                l = Math.Min(l, Math.Min(left, _ox[f]));
                t = Math.Min(t, _oy[f]);
                r = Math.Max(r, Math.Max(right, _ox[f] + bb.Width));
                b = Math.Max(b, _oy[f] + bb.Height);
            }
        }
    }

    // Anchor Positioning 1 §2.2 / Transforms 1: an anchor's position is where its transformed border box lies, as the axis-aligned bounding
    // rectangle, measured in the positioned box's containing block. Transforms shared by both boxes cancel, so only the anchor's chain up to the
    // lowest common ancestor is applied, followed by the inverse of the containing block's own chain up to it.
    private void TransformToContainingBlock(int anchor, ref double l, ref double t, ref double r, ref double b)
    {
        int cbBox = _anCbFrag >= 0 ? _out.BoxOf(_anCbFrag) : -1;
        int stop = -1;
        if (cbBox >= 0)
        {
            stop = cbBox;
            if (!IsDescendantOrSelf(anchor, cbBox))
            {
                stop = -1;
                for (int x = _boxes.ParentOf(cbBox); x >= 0; x = _boxes.ParentOf(x))
                {
                    if (IsDescendantOrSelf(anchor, x))
                    {
                        stop = x;
                        break;
                    }
                }
            }
        }

        bool anyA = ChainMatrix(anchor, stop, out Matrix4x4 ma);
        Matrix4x4 mc = Matrix4x4.Identity;
        bool anyC = cbBox >= 0 && cbBox != stop && ChainMatrix(cbBox, stop, out mc);
        if (!anyA && !anyC)
        {
            return;
        }

        Matrix4x4 total = ma;
        if (anyC)
        {
            if (!Matrix4x4.Invert(mc, out Matrix4x4 inv))
            {
                return;
            }

            total = ma * inv;
        }

        double minX = double.PositiveInfinity, minY = double.PositiveInfinity, maxX = double.NegativeInfinity, maxY = double.NegativeInfinity;
        for (int i = 0; i < 4; i++)
        {
            float cx = (float)((i & 1) == 0 ? l : r), cy = (float)((i & 2) == 0 ? t : b);
            if (!TransformGeometry.MapPoint(in total, cx, cy, out float ox, out float oy))
            {
                return;
            }

            minX = Math.Min(minX, ox);
            minY = Math.Min(minY, oy);
            maxX = Math.Max(maxX, ox);
            maxY = Math.Max(maxY, oy);
        }

        l = minX;
        t = minY;
        r = maxX;
        b = maxY;
    }

    // The product of the transforms of a box and its ancestors up to (not including) stop, innermost first; false when none applies.
    private bool ChainMatrix(int from, int stop, out Matrix4x4 m)
    {
        m = Matrix4x4.Identity;
        bool any = false;
        for (int x = from; x >= 0 && x != stop; x = _boxes.ParentOf(x))
        {
            Box bx = _boxes.Make(x);
            if (!bx.Values.HasTransform || bx.Kind == BoxKind.Inline)
            {
                continue;
            }

            if (x == _anChainBox)
            {
                // The anchor's own fragment, measured in the cut tree (the tree being laid out has not been cut yet).
                if (_anChainHas)
                {
                    m *= _anChainM;
                    any = true;
                }

                continue;
            }

            int f = _out.FirstFragmentOfBox(x);
            if (f < 0)
            {
                continue;
            }

            Rect bb = _out.BorderBoxOf(f);
            var rect = new RectF((float)_ox[f], (float)_oy[f], (float)bb.Width, (float)bb.Height);
            if (TransformGeometry.Compute(in bx.Values, in rect, in rect, out Matrix4x4 tm))
            {
                m *= tm;
                any = true;
            }
        }

        return any;
    }

    private bool AnchorRectFor(string? name, int tree, out double l, out double t, out double r, out double b)
    {
        l = t = r = b = 0;
        int target;
        if (name is null)
        {
            target = ResolveDefaultAnchor();
            if (target < 0)
            {
                _anDefaultMissing = true;
                return false;
            }

            l = _anDefL;
            t = _anDefT;
            r = _anDefR;
            b = _anDefB;
            return true;
        }

        target = FindAnchor(name, _anQuery, tree);
        if (target >= 0 && target == ResolveDefaultAnchor())
        {
            l = _anDefL;
            t = _anDefT;
            r = _anDefR;
            b = _anDefB;
            return true;
        }

        if (target < 0 || !RectOfBox(target, out l, out t, out r, out b))
        {
            return false;
        }

        int fragment = AnchorScrollState is null ? -1 : _out.FirstFragmentOfBox(target);
        if (fragment >= 0)
        {
            ScrollOffsetOfAnchor(target, fragment, out double dx, out double dy, out _, out _);
            ShiftByPageDistance(dx, dy, ref l, ref t, ref r, ref b);
        }

        return true;
    }

    // Whether the start edge of an axis is its lesser coordinate, for a writing mode (Writing Modes 4 §3.3).
    private static bool StartIsMin(bool xAxis, FlowFrame frame, bool rtl)
    {
        if (xAxis)
        {
            return frame switch
            {
                FlowFrame.HorizontalTb => !rtl,
                FlowFrame.VerticalRl => false,
                _ => true,
            };
        }

        return frame switch
        {
            FlowFrame.HorizontalTb => true,
            FlowFrame.SidewaysLr => rtl,
            _ => !rtl,
        };
    }

    // Where a page axis lies in a flow frame (Writing Modes 4 §3.2, the table in docs/vertical-writing-modes.md): the frame axis (0 = x,
    // 1 = y) the page's horizontal (0) or vertical (1) axis becomes, and whether the page's lesser coordinate (left, top) is the frame's.
    private static void PageAxisInFrame(FlowFrame frame, int pageAxis, out int frameAxis, out bool pageMinIsFrameMin)
    {
        if (pageAxis == 0)
        {
            frameAxis = frame == FlowFrame.HorizontalTb ? 0 : 1;
            pageMinIsFrameMin = frame != FlowFrame.VerticalRl;
        }
        else
        {
            frameAxis = frame == FlowFrame.HorizontalTb ? 1 : 0;
            pageMinIsFrameMin = frame != FlowFrame.SidewaysLr;
        }
    }

    // The page axis (0 horizontal, 1 vertical) a frame axis (0 x, 1 y) is.
    private static int PageAxisOfFrameAxis(FlowFrame frame, int frameAxis) => (frameAxis == 0) == (frame == FlowFrame.HorizontalTb) ? 0 : 1;

    // Whether the logical start of an axis is the lesser coordinate of the frame axis the fragments are in. The start is taken in the writing
    // mode and direction of the element it belongs to (the containing block, or the box itself for the self- keywords).
    private bool LogicalStartIsFrameMin(int frameAxis, FlowFrame owner, bool rtl)
    {
        int pageAxis = PageAxisOfFrameAxis(_anFrame, frameAxis);
        bool pageMin = StartIsMin(pageAxis == 0, owner, rtl);
        PageAxisInFrame(_anFrame, pageAxis, out _, out bool minIsMin);
        return pageMin == minIsMin;
    }

    // Whether a physical start (left, top) is the lesser coordinate of the frame axis.
    private bool PhysicalStartIsFrameMin(int pageAxis)
    {
        PageAxisInFrame(_anFrame, pageAxis, out _, out bool minIsMin);
        return minIsMin;
    }

    // The side or size of the frame that a property written in the page's terms stands for, and the other way round (the mapping is its own
    // inverse): a vertical frame turns the page's left into its top or bottom, and its width into its height.
    private static AnchorSlot MapSlot(FlowFrame frame, AnchorSlot slot)
    {
        if (frame == FlowFrame.HorizontalTb)
        {
            return slot;
        }

        switch (slot)
        {
            case AnchorSlot.Width: return AnchorSlot.Height;
            case AnchorSlot.Height: return AnchorSlot.Width;
            case AnchorSlot.MinWidth: return AnchorSlot.MinHeight;
            case AnchorSlot.MinHeight: return AnchorSlot.MinWidth;
            case AnchorSlot.MaxWidth: return AnchorSlot.MaxHeight;
            case AnchorSlot.MaxHeight: return AnchorSlot.MaxWidth;
        }

        int baseIndex = slot >= AnchorSlot.MarginTop ? (int)AnchorSlot.MarginTop : (int)AnchorSlot.Top;
        int side = (int)slot - baseIndex; // 0 top, 1 right, 2 bottom, 3 left
        int pageAxis = (side & 1) == 1 ? 0 : 1;
        bool lesser = side is 0 or 3;
        PageAxisInFrame(frame, pageAxis, out int frameAxis, out bool minIsMin);
        bool frameMin = lesser == minIsMin;
        int mapped = frameAxis == 0 ? (frameMin ? 3 : 1) : (frameMin ? 0 : 2);
        return (AnchorSlot)(baseIndex + mapped);
    }

    private static bool IsHorizontalSlot(AnchorSlot s) => s is AnchorSlot.Left or AnchorSlot.Right or AnchorSlot.Width or AnchorSlot.MinWidth or AnchorSlot.MaxWidth
        or AnchorSlot.MarginLeft or AnchorSlot.MarginRight;

    private double EvalAnchor(AnchorExpr e, AnchorSlot slot)
    {
        if (!AnchorRectFor(e.Name, e.Tree, out double l, out double t, out double r, out double b))
        {
            return double.NaN;
        }

        // The slot is the property as written (physical, page-named); the fragments and the containing block are in the frame, where that
        // property's side may be the other axis, or its far end.
        bool horizontalSlot = slot is AnchorSlot.Left or AnchorSlot.Right;
        if (!horizontalSlot && slot is not (AnchorSlot.Top or AnchorSlot.Bottom))
        {
            return double.NaN; // anchor() is for the inset properties only
        }

        if (e.Name is null || FindAnchor(e.Name, _anQuery, e.Tree) is int named && (named == ResolveDefaultAnchor() || (named >= 0 && ScrollsWithDefaultAnchor(named))))
        {
            _anRefAxes |= horizontalSlot ? 1 : 2;
        }

        PageAxisInFrame(_anFrame, horizontalSlot ? 0 : 1, out int axisIndex, out bool minIsMin);
        bool xAxis = axisIndex == 0;
        bool slotIsLesserPageSide = slot is AnchorSlot.Left or AnchorSlot.Top;
        bool slotMin = slotIsLesserPageSide == minIsMin; // the property's side is the lesser coordinate of the frame axis
        double min = xAxis ? l : t, max = xAxis ? r : b;
        double edge;
        switch (e.Side)
        {
            case AnchorSideKind.Left:
            case AnchorSideKind.Right:
            case AnchorSideKind.Top:
            case AnchorSideKind.Bottom:
            {
                // A physical side is usable only on the inset of its own axis.
                bool horizontalSide = e.Side is AnchorSideKind.Left or AnchorSideKind.Right;
                if (horizontalSide != horizontalSlot)
                {
                    return double.NaN;
                }

                bool lesserSide = e.Side is AnchorSideKind.Left or AnchorSideKind.Top;
                edge = lesserSide == minIsMin ? min : max;
                break;
            }

            case AnchorSideKind.Inside:
                edge = slotMin ? min : max;
                break;
            case AnchorSideKind.Outside:
                edge = slotMin ? max : min;
                break;
            case AnchorSideKind.Start:
            case AnchorSideKind.End:
            {
                bool startMin = LogicalStartIsFrameMin(axisIndex, _anFrame, _anCbRtl);
                edge = (e.Side == AnchorSideKind.Start) == startMin ? min : max;
                break;
            }

            case AnchorSideKind.SelfStart:
            case AnchorSideKind.SelfEnd:
            {
                bool startMin = LogicalStartIsFrameMin(axisIndex, _anSelfFrame, _anSelfRtl);
                edge = (e.Side == AnchorSideKind.SelfStart) == startMin ? min : max;
                break;
            }

            default:
            {
                // Anchor Positioning 1 §3.2: a percentage runs from the start side (0%) to the end side (100%), whichever inset it is in.
                double w = max - min;
                edge = LogicalStartIsFrameMin(axisIndex, _anFrame, _anCbRtl) ? min + (w * e.Value / 100) : max - (w * e.Value / 100);
                break;
            }
        }

        double cbMin = xAxis ? _anCbX : _anCbY, cbSize = xAxis ? _anCbW : _anCbH;
        return slotMin ? edge - cbMin : cbMin + cbSize - edge;
    }

    private double EvalAnchorSize(AnchorExpr e, AnchorSlot slot)
    {
        if (!AnchorRectFor(e.Name, e.Tree, out double l, out double t, out double r, out double b))
        {
            return double.NaN;
        }

        double w = r - l, h = b - t; // along the frame's x and y
        bool vertical = _anFrame != FlowFrame.HorizontalTb;
        double pageW = vertical ? h : w, pageH = vertical ? w : h;
        switch (e.Size)
        {
            case AnchorSizeKind.Width: return pageW;
            case AnchorSizeKind.Height: return pageH;
            case AnchorSizeKind.Block: return h; // the frame is the containing block's: its block axis is y
            case AnchorSizeKind.Inline: return w;
            case AnchorSizeKind.SelfBlock: return _anSelfFrame == FlowFrame.HorizontalTb ? pageH : pageW;
            case AnchorSizeKind.SelfInline: return _anSelfFrame == FlowFrame.HorizontalTb ? pageW : pageH;
            default: return IsHorizontalSlot(slot) ? pageW : pageH;
        }
    }

    // ---- position-area ----

    private static void TrackRange(in AreaKeyword k, bool startMin, out int t0, out int t1)
    {
        switch (k.Pos)
        {
            case AreaKeyword.Start: t0 = t1 = startMin ? 0 : 2; break;
            case AreaKeyword.End: t0 = t1 = startMin ? 2 : 0; break;
            case AreaKeyword.Center: t0 = t1 = 1; break;
            case AreaKeyword.SpanAll: t0 = 0; t1 = 2; break;
            case AreaKeyword.SpanStart: if (startMin) { t0 = 0; t1 = 1; } else { t0 = 1; t1 = 2; } break;
            default: if (startMin) { t0 = 1; t1 = 2; } else { t0 = 0; t1 = 1; } break;
        }
    }

    // The frame axis (0 x, 1 y) a keyword names, or -1 when it is ambiguous.
    private int AreaAxisOf(AreaKeyword k)
    {
        switch (k.Axis)
        {
            case AreaKeyword.AxisX:
                PageAxisInFrame(_anFrame, 0, out int ax, out _);
                return ax;
            case AreaKeyword.AxisY:
                PageAxisInFrame(_anFrame, 1, out int ay, out _);
                return ay;
            case AreaKeyword.AxisBlock:
            case AreaKeyword.AxisInline:
            {
                FlowFrame f = k.Self ? _anSelfFrame : _anFrame;
                int blockPage = f == FlowFrame.HorizontalTb ? 1 : 0;
                PageAxisInFrame(_anFrame, k.Axis == AreaKeyword.AxisBlock ? blockPage : 1 - blockPage, out int a, out _);
                return a;
            }

            default: return -1;
        }
    }

    /// <summary>
    /// Anchor Positioning 1 §3.1: the tracks (0 to 2, in each physical axis) a position-area value selects. <paramref name="tactics"/> are the
    /// try tactics of the option in force, applied to the selection in order.
    /// </summary>
    private void AreaTracks(in PositionAreaSpec area, byte[] tactics, out int x0, out int x1, out int y0, out int y1)
    {
        int a1 = AreaAxisOf(area.First), a2 = AreaAxisOf(area.Second);
        if (a1 < 0 && a2 < 0)
        {
            // The first ambiguous keyword is the containing block's block axis.
            FlowFrame f1 = area.First.Self ? _anSelfFrame : _anFrame;
            PageAxisInFrame(_anFrame, f1 == FlowFrame.HorizontalTb ? 1 : 0, out a1, out _);
            a2 = 1 - a1;
        }
        else if (a1 < 0)
        {
            a1 = 1 - a2;
        }
        else if (a2 < 0)
        {
            a2 = 1 - a1;
        }

        x0 = y0 = 0;
        x1 = y1 = 2;
        for (int i = 0; i < 2; i++)
        {
            AreaKeyword k = i == 0 ? area.First : area.Second;
            int axis = i == 0 ? a1 : a2;
            bool xAxis = axis == 0;
            bool startMin = k.Physical
                ? PhysicalStartIsFrameMin(PageAxisOfFrameAxis(_anFrame, axis))
                : LogicalStartIsFrameMin(axis, k.Self ? _anSelfFrame : _anFrame, k.Self ? _anSelfRtl : _anCbRtl);
            TrackRange(in k, startMin, out int t0, out int t1);
            if (xAxis)
            {
                x0 = t0;
                x1 = t1;
            }
            else
            {
                y0 = t0;
                y1 = t1;
            }
        }

        foreach (byte t in tactics)
        {
            int ox0 = x0, ox1 = x1, oy0 = y0, oy1 = y1;
            // flip-x and flip-y name page axes, which a vertical frame turns around.
            PageAxisInFrame(_anFrame, 0, out int pageXAxis, out _);
            byte tt = t == TryOption.FlipX ? (pageXAxis == 0 ? TryOption.FlipInline : TryOption.FlipBlock)
                : t == TryOption.FlipY ? (pageXAxis == 0 ? TryOption.FlipBlock : TryOption.FlipInline) : t;
            switch (tt)
            {
                case TryOption.FlipBlock:
                    y0 = 2 - oy1;
                    y1 = 2 - oy0;
                    break;
                case TryOption.FlipInline:
                    x0 = 2 - ox1;
                    x1 = 2 - ox0;
                    break;
                default:
                    // flip-start: block-start and inline-start trade places, so the selection is mirrored along the diagonal.
                    if (_anCbRtl)
                    {
                        x0 = 2 - oy1;
                        x1 = 2 - oy0;
                        y0 = 2 - ox1;
                        y1 = 2 - ox0;
                    }
                    else
                    {
                        x0 = oy0;
                        x1 = oy1;
                        y0 = ox0;
                        y1 = ox1;
                    }

                    break;
            }
        }
    }

    // The area's alignment in one axis when `normal` self-alignment stands (§4.1): a fraction of the free space measured from the lesser edge, or
    // NaN for anchor-center.
    private static double AreaDefaultFraction(int t0, int t1)
    {
        if (t0 == 1 && t1 == 1)
        {
            return 0.5;
        }

        if (t0 == 0 && t1 == 2)
        {
            return double.NaN;
        }

        return t1 < 2 ? 1 : 0;
    }
}
