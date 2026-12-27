using OneRender.Style;
using OneRender.Tree;

namespace OneRender.Layout;

internal sealed partial class Fragmenter
{
    // CSS Positioned Layout 3 §3.1 and Break 3 §5.3: a relative offset moves each fragment of a box after the box has been fragmented;
    // it never changes where the box breaks. Block layout bakes the offset into the border box, so the strip is put back to the
    // unshifted position before the columns are planned and every piece is moved again once the columns are applied.
    private struct RelRecord
    {
        public int Frag;
        public double Dx;
        public double Dy;
    }

    private const int MaxRelative = 1_000_000;
    private RelRecord[] _rel = new RelRecord[16];
    private int _relN;
    private int[] _relAt = [];

    private void ClearRelative()
    {
        if (_relN > 0)
        {
            for (int i = 0; i < _relN; i++)
            {
                if (_rel[i].Frag < _relAt.Length)
                {
                    _relAt[_rel[i].Frag] = 0;
                }
            }

            _relN = 0;
        }
    }

    private void DropRelativeFrom(int fragmentCount)
    {
        int w = 0;
        for (int i = 0; i < _relN; i++)
        {
            if (_rel[i].Frag >= fragmentCount)
            {
                if (_rel[i].Frag < _relAt.Length)
                {
                    _relAt[_rel[i].Frag] = 0;
                }

                continue;
            }

            if (w != i)
            {
                _rel[w] = _rel[i];
                _relAt[_rel[w].Frag] = w + 1;
            }

            w++;
        }

        _relN = w;
    }

    // Puts every relatively positioned box of the strip under root back where the flow placed it.
    private void UnshiftRelative(FragmentTree tree, int root, double colW)
    {
        _t = tree;
        UseBoxes(tree.Boxes);
        // Vertical writing modes cut the strip along the other axis, and inline-level boxes carry their offset in their line: both keep the baked offset.
        if (tree.BoxOf(root) < 0 || _boxes.Make(tree.BoxOf(root)).Values.WritingMode != WritingModeKind.HorizontalTb)
        {
            return;
        }

        int node = tree.FirstChildOf(root);
        int steps = 0;
        while (node >= 0)
        {
            if (++steps > 4_000_000)
            {
                return;
            }

            if ((FragmentKind)tree.KindOf(node) == FragmentKind.Box)
            {
                Box b = _boxes.Make(tree.BoxOf(node));
                if (!b.IsNull && (b.Values.Position == PositionKind.Relative || _boxes.SplitOriginOf(b.Index) >= 0) && b.Level == BoxLevel.Block && b.Values.WritingMode == WritingModeKind.HorizontalTb && b.Values.Floating == FloatKind.None && (b.Flags & BoxTraits.OutOfFlow) == 0
                    && (node >= _relAt.Length || _relAt[node] == 0) && _relN < MaxRelative)
                {
                    int parent = tree.ParentOf(node);
                    double w = colW;
                    bool rtl = false;
                    if (parent != root && parent >= 0 && (FragmentKind)tree.KindOf(parent) == FragmentKind.Box)
                    {
                        Rect pr = tree.BorderBoxOf(parent);
                        Insets pb = tree.BorderOf(parent), pp = tree.PaddingOf(parent);
                        w = Math.Max(0, pr.Width - pb.Left - pb.Right - pp.Left - pp.Right);
                        rtl = _boxes.Make(tree.BoxOf(parent)).Values.Direction == DirectionKind.Rtl;
                    }

                    Rect r = tree.BorderBoxOf(node);
                    BlockLayoutEngine.RelativeOffset(in b.Values, w, double.NaN, rtl, out double dx, out double dy, r.Width);
                    // CSS2 section 9.4.3: the offset of a relatively positioned inline box that a block split moves the block too.
                    for (int io = _boxes.SplitOriginOf(b.Index), up = 0; io >= 0 && up < 256 && _boxes.Make(io).Kind == BoxKind.Inline; io = _boxes.ParentOf(io), up++)
                    {
                        BlockLayoutEngine.RelativeOffset(in _boxes.Make(io).Values, w, double.NaN, rtl, out double idx, out double idy);
                        dx += idx;
                        dy += idy;
                    }

                    if (dx != 0 || dy != 0)
                    {
                        if (_relN == _rel.Length)
                        {
                            Array.Resize(ref _rel, _relN * 2);
                        }

                        if (_relAt.Length <= node)
                        {
                            Array.Resize(ref _relAt, Math.Max(node + 1, Math.Max(64, _relAt.Length * 2)));
                        }

                        _rel[_relN++] = new RelRecord { Frag = node, Dx = dx, Dy = dy };
                        _relAt[node] = _relN;
                        tree.SetBorderBox(new Fragment(tree, node), new Rect(r.X - dx, r.Y - dy, r.Width, r.Height));
                    }
                }
            }

            int child = tree.FirstChildOf(node);
            if (child >= 0)
            {
                node = child;
                continue;
            }

            while (node >= 0 && node != root && tree.NextSiblingOf(node) < 0)
            {
                node = tree.ParentOf(node);
            }

            if (node < 0 || node == root)
            {
                return;
            }

            node = tree.NextSiblingOf(node);
        }
    }

    /// <summary>Moves every piece of every relatively positioned box in the strips that were fragmented by the offset it was given.</summary>
    internal void ApplyRelative(FragmentTree tree)
    {
        _t = tree;
        for (int i = 0; i < _relN; i++)
        {
            RelRecord rec = _rel[i];
            int pieces = 0;
            for (Fragment f = new Fragment(tree, rec.Frag); !f.IsNull && pieces < MaxFragmentainers; f = f.NextOfBox, pieces++)
            {
                int piece = f.Index;
                Rect r = tree.BorderBoxOf(piece);
                Rect moved = new(r.X + rec.Dx, r.Y + rec.Dy, r.Width, r.Height);
                tree.SetBorderBox(new Fragment(tree, piece), moved);
                // The ancestors' scrollable overflow reaches the moved piece and what it holds.
                Rect ov = tree.OverflowOf(piece);
                double l = moved.X + ov.X, t = moved.Y + ov.Y, rr = moved.X + ov.Right, bb = moved.Y + ov.Bottom;
                int a = tree.ParentOf(piece);
                for (int guard = 0; a >= 0 && guard < 100_000; guard++)
                {
                    Rect ar = tree.BorderBoxOf(a);
                    bool clip = false;
                    if ((FragmentKind)tree.KindOf(a) == FragmentKind.Box)
                    {
                        Box ab = _boxes.Make(tree.BoxOf(a));
                        ref readonly ComputedValues v = ref ab.Values;
                        clip = ab.Index != _viewportSource && v.OverflowX != OverflowKind.Visible && v.OverflowY != OverflowKind.Visible;
                    }

                    if (clip)
                    {
                        break;
                    }

                    Rect ao = tree.OverflowOf(a);
                    double nl = Math.Min(ao.X, l), nt = Math.Min(ao.Y, t), nr = Math.Max(ao.Right, rr), nb = Math.Max(ao.Bottom, bb);
                    if (nl != ao.X || nt != ao.Y || nr != ao.Right || nb != ao.Bottom)
                    {
                        tree.SetOverflowRaw(a, new Rect(nl, nt, nr - nl, nb - nt));
                    }

                    l += ar.X;
                    t += ar.Y;
                    rr += ar.X;
                    bb += ar.Y;
                    a = tree.ParentOf(a);
                }
            }
        }

        ClearRelative();
    }
}
