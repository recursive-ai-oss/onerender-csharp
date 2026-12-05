using OneRender.Style;
using OneRender.Tree;

namespace OneRender.Layout;

internal sealed partial class Fragmenter
{
    // The strip offset where the last absolutely positioned box that the fragmentainers cut ends (see SplitsHere), or -infinity.
    // Such a box can reach past the in-flow content; the fragmentainers it reaches are then added, empty of in-flow content
    // (CSS Break 3 §5.1, Multicol 1 §7.1: overflow columns).
    private double _oofEnd = double.NegativeInfinity;
    private int _oofRoot;

    // Whether the container being fragmented has a definite block size (see PlanRecord.DefiniteH); an auto-height multicol container grows to hold what overflows its blocks.
    private bool _heightDefinite = true;
    private int[] _oofNode = new int[32];
    private double[] _oofTop = new double[32];
    private bool[] _oofCb = new bool[32];
    private bool[] _oofClip = new bool[32];

    // Whether the bottom of an in-flow box (strip offset bottom) lies below the border box of its parent, whose top is parentTop: a
    // fixed-height parent does not contain it, and the part below continues in the fragmentainers that follow (CSS Break 3 section 5.1).
    private bool OverflowsParent(int node, double parentTop, double bottom)
    {
        int parent = _t.ParentOf(node);
        if (parent < 0 || parent == _oofRoot || (FragmentKind)_t.KindOf(parent) != FragmentKind.Box)
        {
            return false;
        }

        return bottom > parentTop + _t.BorderBoxOf(parent).Height + Eps;
    }

    // Walks every fragment once, in tree order with an explicit stack, tracking whether a positioned (or transformed) box is open.
    private void ComputeOofExtent(int root, double rootTop)
    {
        _oofEnd = double.NegativeInfinity;
        _oofRoot = root;
        int sp = 0;
        int node = _t.FirstChildOf(root);
        double top = rootTop;
        bool cb = _kind == FragmentationKind.Page, clip = false;
        int steps = 0;
        while (true)
        {
            if (node < 0)
            {
                if (sp == 0)
                {
                    return;
                }

                sp--;
                node = _t.NextSiblingOf(_oofNode[sp]);
                top = _oofTop[sp];
                cb = _oofCb[sp];
                clip = _oofClip[sp];
                continue;
            }

            if (++steps > 4_000_000)
            {
                return;
            }

            Rect r = _t.BorderBoxOf(node);
            double nodeTop = top + r.Y;
            bool childCb = cb, childClip = clip;
            if ((FragmentKind)_t.KindOf(node) == FragmentKind.Box)
            {
                Box b = _boxes.Make(_t.BoxOf(node));
                ref readonly ComputedValues v = ref b.Values;
                bool abs = IsAbsolute(b);
                if (!clip && v.Position != PositionKind.Relative && v.Position != PositionKind.Sticky && ((!abs && b.Level == BoxLevel.Block && (_kind == FragmentationKind.Page || (_heightDefinite && OverflowsParent(node, top, nodeTop + r.Height) && !IsMono(node, b)))) || (abs && cb && v.Position != PositionKind.Fixed && !IsMono(node, b) && !ParentIsFlexOrGrid(node))))
                {
                    // In-flow boxes that overflow a fixed-height parent are printed on the pages after it, like abspos boxes (Break 3 §5.1).
                    double h = r.Height;
                    if (abs && v.OverflowY == OverflowKind.Visible)
                    {
                        h = Math.Max(h, _t.OverflowOf(node).Bottom);
                    }

                    _oofEnd = Math.Max(_oofEnd, nodeTop + h);
                }

                if (v.OverflowY != OverflowKind.Visible || (_kind == FragmentationKind.Column && IsMono(node, b)))
                {
                    // What a monolithic box holds is part of it: it never makes fragmentainers of its own.
                    childClip = true;
                }

                if (v.Position != PositionKind.Static || v.WillChangePosition || v.CreatesTransformContext)
                {
                    childCb = true;
                }
            }

            int child = _t.FirstChildOf(node);
            if (child >= 0)
            {
                if (sp == _oofNode.Length)
                {
                    Array.Resize(ref _oofNode, sp * 2);
                    Array.Resize(ref _oofTop, sp * 2);
                    Array.Resize(ref _oofCb, sp * 2);
                    Array.Resize(ref _oofClip, sp * 2);
                }

                _oofNode[sp] = node;
                _oofTop[sp] = top;
                _oofCb[sp] = cb;
                _oofClip[sp] = clip;
                sp++;
                top = nodeTop;
                cb = childCb;
                clip = childClip;
                node = child;
            }
            else
            {
                node = _t.NextSiblingOf(node);
            }
        }
    }
}
