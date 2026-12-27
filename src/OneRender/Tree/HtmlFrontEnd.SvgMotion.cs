using System.Globalization;
using System.Numerics;
using System.Text;
using OneRender.Painting;
using OneRender.Style;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Css;

namespace OneRender.Tree;

public sealed partial class HtmlFrontEnd
{
    private readonly StringBuilder _motionText = new();
    private readonly PathBuffer _motionPath = new();

    // The computed values of an element of an inline svg, as the index of its style: what a transform about its bounds is worked out from.
    private Func<Node, ComputedStyle, int> SvgStyleOf(StyleId rootStyle) =>
        (_, cs) => Resolve(cs, rootStyle, !rootStyle.IsNone, false).Index;

    // Motion Path 1 §2.7 on an svg element: the offset transform about the element's transform origin, as an SVG matrix() in user units.
    // The containing block of an svg element is the svg viewport; a path() starts at the user-space origin (the element has no
    // CSS border box of its own). Only the offset is written; a CSS transform on the element is not combined with it.
    private string? OffsetTransformOf(Node element, ComputedStyle cs, StyleId rootStyle, double vw, double vh)
    {
        StyleId sid = Resolve(cs, rootStyle, true, false);
        ComputedValues v = _tree.Styles[sid];
        if (!v.HasOffsetPath)
        {
            return null;
        }

        // transform-box: fill-box and stroke-box use the shape's bounds; the others (and a shape with no bounds) the svg viewport.
        var view = new RectF(0, 0, (float)vw, (float)vh);
        RectF box = view;
        if (v.TransformBox is TransformBoxKind.FillBox or TransformBoxKind.StrokeBox
            && SvgOffsetShapes.TryFillBox(element, _motionText, _motionPath, out double bx, out double by, out double bw, out double bh))
        {
            box = new RectF((float)bx, (float)by, (float)bw, (float)bh);
        }

        // SVG elements have no CSS box, so without a written transform-origin it is the user-space origin (Transforms 1 §6).
        // The matrix returned here is about that origin already (the renderer reads transform-box relative to the nearest viewBox only).
        bool written = cs.IsDeclared("transform-origin");
        double ox = written ? box.X + v.TransformOrigin.X.Resolve(box.Width) : 0;
        double oy = written ? box.Y + v.TransformOrigin.Y.Resolve(box.Height) : 0;
        var ctx = new MotionContext(in view, in view, in view, default) { Shapes = _tree.OffsetShapes.Count > 0 ? _tree.OffsetShapes : null };
        var origin = new RectF(0, 0, box.Width, box.Height);
        if (!OffsetMotion.TryCompute(in v, in origin, in box, ox, oy, in ctx, null, out Matrix4x4 offset))
        {
            return null;
        }

        Matrix4x4 m = Matrix4x4.CreateTranslation((float)-ox, (float)-oy, 0) * offset * Matrix4x4.CreateTranslation((float)ox, (float)oy, 0);
        static string F(float f) => Math.Round(f, 5).ToString("0.#####", CultureInfo.InvariantCulture); // plain digits: the SVG reader does not take an exponent
        return "matrix(" + F(m.M11) + " " + F(m.M12) + " " + F(m.M21) + " " + F(m.M22) + " " + F(m.M41) + " " + F(m.M42) + ")";
    }
}
