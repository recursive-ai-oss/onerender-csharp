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
        FlowFrame turn = v.Frame;
        ShapeFrame phys = Physical(in frame, turn);
        phys.Radii = new Corners
        {
            Tlx = Radius(v.BorderTopLeftRadius.Horizontal, phys.Bw),
            Tly = Radius(v.BorderTopLeftRadius.Vertical, phys.Bh),
            Trx = Radius(v.BorderTopRightRadius.Horizontal, phys.Bw),
            Try = Radius(v.BorderTopRightRadius.Vertical, phys.Bh),
            Brx = Radius(v.BorderBottomRightRadius.Horizontal, phys.Bw),
            Bry = Radius(v.BorderBottomRightRadius.Vertical, phys.Bh),
            Blx = Radius(v.BorderBottomLeftRadius.Horizontal, phys.Bw),
            Bly = Radius(v.BorderBottomLeftRadius.Vertical, phys.Bh),
        };
        phys.Radii.Fit(phys.Bw, phys.Bh);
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
            ok = _shapeBuilder.Build(shape, outline, in phys, margin, turn);
        }
        else
        {
            // CSS Shapes 1 §6.1: an image the host cannot supply acts as if none had been given.
            if (!TryBuildImageShape(shape, image!, in v, in frame, margin, turn, out ok))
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

    // The same float in the page's own axes: the sides of the margin, border and padding that the frame calls top, right, bottom and left are
    // the physical sides listed in ToFrame, and the box turns on its side.
    private static ShapeFrame Physical(in ShapeFrame f, FlowFrame turn)
    {
        if (turn == FlowFrame.HorizontalTb)
        {
            return f;
        }

        var p = new ShapeFrame { Mw = f.Mh, Mh = f.Mw, Bw = f.Bh, Bh = f.Bw };
        // (top, right, bottom, left) of the frame's sides, in the page's order.
        static void Sides(FlowFrame t, double ft, double fr, double fb, double fl, out double pt, out double pr, out double pb, out double pl)
        {
            switch (t)
            {
                case FlowFrame.VerticalRl: pt = fl; pr = ft; pb = fr; pl = fb; break;
                case FlowFrame.VerticalLr: pt = fl; pr = fb; pb = fr; pl = ft; break;
                default: pt = fr; pr = fb; pb = fl; pl = ft; break;
            }
        }

        Sides(turn, f.MarginTop, f.MarginRight, f.MarginBottom, f.MarginLeft, out p.MarginTop, out p.MarginRight, out p.MarginBottom, out p.MarginLeft);
        Sides(turn, f.BorderTop, f.BorderRight, f.BorderBottom, f.BorderLeft, out p.BorderTop, out p.BorderRight, out p.BorderBottom, out p.BorderLeft);
        Sides(turn, f.PadTop, f.PadRight, f.PadBottom, f.PadLeft, out p.PadTop, out p.PadRight, out p.PadBottom, out p.PadLeft);
        p.Bx = p.MarginLeft;
        p.By = p.MarginTop;
        return p;
    }

    // Turns an alpha grid from the page's axes into the frame's (the mapping of FloatShapeBuilder's edges, pixel by pixel).
    private static byte[] Turned(ReadOnlySpan<byte> src, int aw, int ah, FlowFrame turn, out int dw, out int dh)
    {
        dw = ah;
        dh = aw;
        var dst = new byte[aw * ah];
        for (int iy = 0; iy < ah; iy++)
        {
            for (int ix = 0; ix < aw; ix++)
            {
                int fx, fy;
                switch (turn)
                {
                    case FlowFrame.VerticalRl: fx = iy; fy = aw - 1 - ix; break;
                    case FlowFrame.VerticalLr: fx = iy; fy = ix; break;
                    default: fx = ah - 1 - iy; fy = ix; break;
                }

                dst[(fy * dw) + fx] = src[(iy * aw) + ix];
            }
        }

        return dst;
    }

    private bool TryBuildImageShape(FloatShape shape, ImageSpec image, in ComputedValues v, in ShapeFrame f, double margin, FlowFrame turn, out bool ok)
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

            if (turn == FlowFrame.HorizontalTb)
            {
                ok = _shapeBuilder!.BuildImage(shape, alpha.Span, aw, ah, v.Ext.ShapeImageThreshold, cx, cy, cw, ch, f.Mw, f.Mh, margin);
            }
            else
            {
                byte[] turned = Turned(alpha.Span, aw, ah, turn, out int tw, out int th);
                ok = _shapeBuilder!.BuildImage(shape, turned, tw, th, v.Ext.ShapeImageThreshold, cx, cy, cw, ch, f.Mw, f.Mh, margin);
            }

            return true;
        }

        if (image.Kind == ImageSourceKind.Gradient && image.Gradient is { } gradient)
        {
            // A gradient has no pixels to ask the host for: its opacity is sampled over the content box.
            // The gradient is drawn in the page's axes, so it is sampled over the physical content box and then turned.
            bool sideways = turn != FlowFrame.HorizontalTb;
            if (!(cw > 0) || !(ch > 0) || !GradientAlpha.Sample(gradient, sideways ? ch : cw, sideways ? cw : ch, out byte[] plane, out int gw, out int gh))
            {
                ok = true;
                shape.Rows = 0;
                return true;
            }

            if (sideways)
            {
                plane = Turned(plane, gw, gh, turn, out int tw, out int th);
                gw = tw;
                gh = th;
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
