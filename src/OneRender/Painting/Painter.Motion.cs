using OneRender.Layout;
using OneRender.Style;
using OneRender.Tree;

namespace OneRender.Painting;

// The containing block's boxes for an element with an offset path (CSS Motion Path 1 §2.1).
public sealed partial class Painter
{
    private readonly MotionScratch _motionScratch = new();

    private Dictionary<string, string>? ShapesOf(int f) =>
        _boxes.Make(_tree.BoxOf(f)).Node.Tree is { OffsetShapes.Count: > 0 } t ? t.OffsetShapes : null;

    // The element that establishes the containing block of f, skipping anonymous boxes (they only wrap content of the real block).
    // The initial containing block is the viewport: its box is the same for every coord-box.
    private MotionContext MotionContextOf(int f, in ComputedValues v)
    {
        int cb = ContainingBlockOf(f);
        while (cb >= 0 && _boxes.Make(_tree.BoxOf(cb)).IsAnonymous)
        {
            cb = _tree.ParentOf(cb);
        }

        bool icb = cb < 0 || (cb == 0 && v.Position is PositionKind.Absolute or PositionKind.Fixed && _boxes.Make(_tree.BoxOf(0)).Values.Position == PositionKind.Static
            && !_boxes.Make(_tree.BoxOf(0)).Values.CreatesTransformContext);
        if (icb)
        {
            var vp = new RectF(0, 0, C(_vw), C(_vh));
            return new MotionContext(in vp, in vp, in vp, default) { Shapes = ShapesOf(f) };
        }

        ref readonly ComputedValues cv = ref _boxes.Make(_tree.BoxOf(cb)).Values;
        Rect bb = _tree.BorderBoxOf(cb);
        Insets bd = _tree.BorderOf(cb);
        Insets pd = _tree.PaddingOf(cb);
        double ax = _absX[cb], ay = _absY[cb];
        var border = new RectF(C(ax), C(ay), C(bb.Width), C(bb.Height));
        var padding = new RectF(C(ax + bd.Left), C(ay + bd.Top), C(Math.Max(0, bb.Width - bd.Horizontal)), C(Math.Max(0, bb.Height - bd.Vertical)));
        var content = new RectF(
            C(ax + bd.Left + pd.Left),
            C(ay + bd.Top + pd.Top),
            C(Math.Max(0, bb.Width - bd.Horizontal - pd.Horizontal)),
            C(Math.Max(0, bb.Height - bd.Vertical - pd.Vertical)));
        CornerRadii radii = ResolveRadii(in cv, bb.Width, bb.Height, 0);
        if (ShapedCornerRadii(in cv, radii, bb.Width, bb.Height, out CornerRadii shaped, out CornerKs ks))
        {
            return new MotionContext(in border, in padding, in content, in shaped) { Shapes = ShapesOf(f), Ks = ks };
        }

        return new MotionContext(in border, in padding, in content, in radii) { Shapes = ShapesOf(f) };
    }

    // The border radii of a box with percentages resolved against its border box, for the default path inset(0 round X).
    internal static CornerRadii ResolveBorderRadii(in ComputedValues v, double width, double height) => ResolveRadii(in v, width, height, 0);
}
