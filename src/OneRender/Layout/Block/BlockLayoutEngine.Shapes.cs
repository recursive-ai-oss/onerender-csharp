using OneRender.Painting;
using OneRender.Style;
using OneRender.Tree;

namespace OneRender.Layout;

public sealed partial class BlockLayoutEngine
{
    private bool _shapeLimitReported;

    // The float area of a float with a shape-outside (CSS Shapes 1 §3, §5, §6), in the coordinates of its margin box; -1 when the float area is the margin box.
    private int MakeShape(in ComputedValues v, int frag, double bw, double bh, double mt, double mr, double mb, double ml, double ownerWidth)
    {
        ClipPathSpec? outline = v.Ext.ShapeOutline;
        ImageSpec? image = v.Ext.ShapeImage;
        if (outline is null && image is null)
        {
            return -1;
        }

        double w = Math.Max(0, ml + bw + mr), h = Math.Max(0, mt + bh + mb);
        if (!(w > 0) || !(h > 0))
        {
            return -1;
        }

        if (_shapeRows > MaxShapeRows)
        {
            if (!_shapeLimitReported)
            {
                _shapeLimitReported = true;
                _boxes.Styled.Diagnostics.Add(DiagnosticKind.LimitExceeded, "shape-outside: the floats of this layout have shapes with more than " + MaxShapeRows.ToString(System.Globalization.CultureInfo.InvariantCulture) + " rows in total; later floats wrap by their margin boxes");
            }

            return -1;
        }

        var fr = new Fragment(_out, frag);
        Insets bo = fr.Border, pa = fr.Padding;
        var frame = new ShapeFrame
        {
            Mw = w,
            Mh = h,
            Bx = ml,
            By = mt,
            Bw = bw,
            Bh = bh,
            BorderTop = bo.Top,
            BorderRight = bo.Right,
            BorderBottom = bo.Bottom,
            BorderLeft = bo.Left,
            PadTop = pa.Top,
            PadRight = pa.Right,
            PadBottom = pa.Bottom,
            PadLeft = pa.Left,
            MarginTop = mt,
            MarginRight = mr,
            MarginBottom = mb,
            MarginLeft = ml,
        };
        frame.Radii = new Corners
        {
            Tlx = Radius(v.BorderTopLeftRadius.Horizontal, bw),
            Tly = Radius(v.BorderTopLeftRadius.Vertical, bh),
            Trx = Radius(v.BorderTopRightRadius.Horizontal, bw),
            Try = Radius(v.BorderTopRightRadius.Vertical, bh),
            Brx = Radius(v.BorderBottomRightRadius.Horizontal, bw),
            Bry = Radius(v.BorderBottomRightRadius.Vertical, bh),
            Blx = Radius(v.BorderBottomLeftRadius.Horizontal, bw),
            Bly = Radius(v.BorderBottomLeftRadius.Vertical, bh),
        };
        frame.Radii.Fit(bw, bh);
        double margin = v.Ext.ShapeMargin.ResolveOr(ownerWidth, 0);
        if (!(margin > 0) || !double.IsFinite(margin))
        {
            margin = 0;
        }

        _shapeBuilder ??= new FloatShapeBuilder();
        if (_shapeCount == _shapes.Length)
        {
            Array.Resize(ref _shapes, _shapes.Length * 2);
        }

        FloatShape shape = _shapes[_shapeCount] ??= new FloatShape();
        bool ok;
        if (outline is not null)
        {
            ok = _shapeBuilder.Build(shape, outline, in frame, margin);
        }
        else
        {
            // CSS Shapes 1 §6.1: an image the host cannot supply acts as if none had been given.
            if (!TryBuildImageShape(shape, image!, in v, in frame, margin, out ok))
            {
                return -1;
            }
        }

        if (!ok)
        {
            _boxes.Styled.Diagnostics.Add(DiagnosticKind.LimitExceeded, "shape-outside: the shape needs more edges or rows than the limits allow; the float wraps by its margin box");
            return -1;
        }

        _shapeRows += shape.Rows;
        return _shapeCount++;
    }

    private bool TryBuildImageShape(FloatShape shape, ImageSpec image, in ComputedValues v, in ShapeFrame f, double margin, out bool ok)
    {
        ok = true;
        // §5: the image is sized and placed as a replaced element with the float's content box as its box.
        double cx = f.Bx + f.BorderLeft + f.PadLeft, cy = f.By + f.BorderTop + f.PadTop;
        double cw = f.Bw - f.BorderLeft - f.BorderRight - f.PadLeft - f.PadRight, ch = f.Bh - f.BorderTop - f.BorderBottom - f.PadTop - f.PadBottom;
        if (image.Kind == ImageSourceKind.Url && image.Url is { Length: > 0 } url)
        {
            IResourceResolver? resolver = _boxes.Styled.Resolver;
            if (resolver is null || !resolver.TryGetImageAlpha(url, out int aw, out int ah, out ReadOnlyMemory<byte> alpha))
            {
                return false;
            }

            ok = _shapeBuilder!.BuildImage(shape, alpha.Span, aw, ah, v.Ext.ShapeImageThreshold, cx, cy, cw, ch, f.Mw, f.Mh, margin);
            return true;
        }

        if (image.Kind == ImageSourceKind.Gradient && image.Gradient is { } gradient)
        {
            // A gradient has no pixels to ask the host for: its opacity is sampled over the content box.
            if (!(cw > 0) || !(ch > 0) || !GradientAlpha.Sample(gradient, cw, ch, out byte[] plane, out int gw, out int gh))
            {
                ok = true;
                shape.Rows = 0;
                return true;
            }

            ok = _shapeBuilder!.BuildImage(shape, plane, gw, gh, v.Ext.ShapeImageThreshold, cx, cy, cw, ch, f.Mw, f.Mh, margin);
            return true;
        }

        return false;
    }

    private static double Radius(Length l, double basis)
    {
        double r = l.Kind is LengthKind.Px or LengthKind.Percent or LengthKind.Calc ? l.Resolve(basis) : 0;
        return r > 0 && r < 1e8 ? r : 0;
    }
}
