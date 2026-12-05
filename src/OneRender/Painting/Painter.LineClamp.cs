using OneRender.Layout;
using OneRender.Style;
using OneRender.Tree;

namespace OneRender.Painting;

// CSS Overflow 4 section 5.3.1: floats that are not visually suppressed are visually clipped to the unshaped block-end content edge of
// their line-clamp container. Layout gives them no say in the container's height or scrollable overflow; the clip is made here.
public sealed partial class Painter
{
    // The block-end content edge (root space) of the line-clamp container whose block formatting context holds the float at f.
    private bool ClampContainerBottom(int f, out double bottom)
    {
        bottom = 0;
        int p = _tree.ParentOf(f);
        for (int steps = 0; p >= 0 && steps < 4096; steps++, p = _tree.ParentOf(p))
        {
            if ((FragmentKind)_tree.KindOf(p) != FragmentKind.Box)
            {
                return false;
            }

            Box b = _boxes.Make(_tree.BoxOf(p));
            if (b.Kind != BoxKind.Container)
            {
                return false;
            }

            ref readonly ComputedValues v = ref b.Values;
            if (BlockLayoutEngine.IsLineClamp(b, in v))
            {
                Rect bb = _tree.BorderBoxOf(p);
                bottom = _absY[p] + bb.Height - _tree.BorderOf(p).Bottom - _tree.PaddingOf(p).Bottom;
                return true;
            }

            // An ancestor that starts its own formatting context owns the float; the clamp container is not its block.
            if (v.Floating != FloatKind.None || v.Position is PositionKind.Absolute or PositionKind.Fixed || v.IsScrollContainer
                || v.Display.IsInlineLevel || b.Context != FormattingContext.Block || v.IsMulticol)
            {
                return false;
            }
        }

        return false;
    }
}
