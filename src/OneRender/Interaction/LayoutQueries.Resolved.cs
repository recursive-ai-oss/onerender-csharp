using System.Numerics;
using OneRender.Layout;
using OneRender.Style;
using OneRender.Tree;

namespace OneRender.Interaction;

// The resolved values of CSSOM §9 (what getComputedStyle returns) for the properties whose value depends on layout.
public sealed partial class LayoutQueries
{
    /// <summary>
    /// The resolved value of a longhand property of a styled element or generated-content node, as <c>getComputedStyle()</c> serializes it
    /// (CSSOM §9): for a node with a box the used value of <c>width</c>, <c>height</c>, the margins and paddings, the inset properties of a positioned box
    /// (<c>top</c>, <c>right</c>, <c>bottom</c>, <c>left</c>), <c>line-height</c> and colors, the matrix of <c>transform</c>; for anything else the computed value.
    /// The logical names (<c>inline-size</c>, <c>margin-block-start</c>, <c>inset-inline-end</c> and the like) map to the physical property of
    /// horizontal writing. Numbers have at most six significant digits.
    /// </summary>
    /// <param name="node">The styled node; for <c>::before</c> and <c>::after</c> the generated-content child of the element.</param>
    /// <param name="property">A longhand property name, ASCII case-insensitive.</param>
    /// <returns>The value as text, or null when the engine does not compute the property (the caller then asks the cascade), or the node is not valid.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="property"/> is null.</exception>
    public string? GetResolvedValue(StyledNode node, string property)
    {
        ArgumentNullException.ThrowIfNull(property);
        Sync();
        if (!node.IsValid)
        {
            return null;
        }

        string name = property.StartsWith("--", StringComparison.Ordinal) ? property : property.ToLowerInvariant();
        name = Physical(name, node.Values.Direction == DirectionKind.Rtl);
        Fragment f = FirstFragment(node);
        switch (name)
        {
            case "top":
            case "right":
            case "bottom":
            case "left":
                if (UsedInset(node, name, f) is { } inset)
                {
                    return inset;
                }

                break;
            case "transform":
                if (!f.IsNull && f.Kind == FragmentKind.Box)
                {
                    return ResolvedTransform(node, f);
                }

                break;
        }

        return ComputedStyleSerializer.Get(node, name, f);
    }

    // CSS Logical Properties 1: the physical property a logical one stands for in horizontal-tb writing.
    private static string Physical(string name, bool rtl) => name switch
    {
        "block-size" => "height",
        "inline-size" => "width",
        "min-block-size" => "min-height",
        "min-inline-size" => "min-width",
        "max-block-size" => "max-height",
        "max-inline-size" => "max-width",
        "margin-block-start" => "margin-top",
        "margin-block-end" => "margin-bottom",
        "margin-inline-start" => rtl ? "margin-right" : "margin-left",
        "margin-inline-end" => rtl ? "margin-left" : "margin-right",
        "padding-block-start" => "padding-top",
        "padding-block-end" => "padding-bottom",
        "padding-inline-start" => rtl ? "padding-right" : "padding-left",
        "padding-inline-end" => rtl ? "padding-left" : "padding-right",
        "inset-block-start" => "top",
        "inset-block-end" => "bottom",
        "inset-inline-start" => rtl ? "right" : "left",
        "inset-inline-end" => rtl ? "left" : "right",
        _ => name,
    };

    // CSSOM §9: a positioned element's inset resolves to the used value. A relative or sticky box uses its offset (CSS Position 3 §3.4: the opposite
    // inset negated when this one is auto, 0 when both are; the start side wins when both are given). An absolutely positioned box uses the
    // distance from its containing block's padding edge to its margin edge, which also resolves auto insets to where the box ended up.
    private string? UsedInset(StyledNode node, string name, Fragment f)
    {
        ref readonly ComputedValues v = ref node.Values;
        if (f.IsNull || f.Kind != FragmentKind.Box || v.Position == PositionKind.Static || v.Display.IsNone)
        {
            return null;
        }

        int c = _hits.ContainingOf(f.Index);
        Fragment cb = c >= 0 ? _fragments.Make(c) : default;
        double cbW, cbH, padX, padY;
        if (cb.IsNull)
        {
            cbW = ViewportWidth;
            cbH = ViewportHeight;
            padX = padY = 0;
        }
        else
        {
            Rect cabs = _hits.AbsoluteBox(c);
            Insets cbd = cb.Border;
            padX = cabs.X + cbd.Left;
            padY = cabs.Y + cbd.Top;
            cbW = Math.Max(0, cabs.Width - cbd.Horizontal);
            cbH = Math.Max(0, cabs.Height - cbd.Vertical);
        }

        bool rtl = v.Direction == DirectionKind.Rtl;
        if (v.Position is PositionKind.Relative or PositionKind.Sticky)
        {
            // Percentages of a relative offset are of the containing block's content box.
            Insets pad = cb.IsNull ? default : cb.Padding;
            double bw = Math.Max(0, cbW - pad.Horizontal), bh = Math.Max(0, cbH - pad.Vertical);
            return name switch
            {
                "top" => ComputedStyleSerializer.Px(RelativeOffset(v.Top, v.Bottom, bh)),
                "bottom" => ComputedStyleSerializer.Px(-RelativeOffset(v.Top, v.Bottom, bh)),
                "left" => ComputedStyleSerializer.Px(RelativeHorizontal(v.Left, v.Right, bw, rtl, leftSide: true)),
                _ => ComputedStyleSerializer.Px(RelativeHorizontal(v.Left, v.Right, bw, rtl, leftSide: false)),
            };
        }

        Rect abs = _hits.AbsoluteBox(f.Index);
        double mTop = v.MarginTop.ResolveOr(cbW, 0), mRight = v.MarginRight.ResolveOr(cbW, 0), mBottom = v.MarginBottom.ResolveOr(cbW, 0), mLeft = v.MarginLeft.ResolveOr(cbW, 0);
        return name switch
        {
            "top" => ComputedStyleSerializer.Px(abs.Y - mTop - padY),
            "left" => ComputedStyleSerializer.Px(abs.X - mLeft - padX),
            "bottom" => ComputedStyleSerializer.Px(padY + cbH - (abs.Bottom + mBottom)),
            _ => ComputedStyleSerializer.Px(padX + cbW - (abs.Right + mRight)),
        };
    }

    private static double RelativeOffset(Length start, Length end, double basis) =>
        !start.IsAuto ? start.ResolveOr(basis, 0) : (!end.IsAuto ? -end.ResolveOr(basis, 0) : 0);

    private static double RelativeHorizontal(Length left, Length right, double basis, bool rtl, bool leftSide)
    {
        // CSS Position 3 §3.4: when both are given, the inline-start side wins (left for ltr, right for rtl) and the other is its negation.
        double start;
        if (!left.IsAuto && !right.IsAuto)
        {
            start = rtl ? -right.ResolveOr(basis, 0) : left.ResolveOr(basis, 0);
        }
        else
        {
            start = !left.IsAuto ? left.ResolveOr(basis, 0) : (!right.IsAuto ? -right.ResolveOr(basis, 0) : 0);
        }

        return leftSide ? start : -start;
    }

    // CSS Transforms 1 §... resolved value of transform: none, or the matrix() / matrix3d() of the transform list with the reference box of the element.
    private static string ResolvedTransform(StyledNode node, Fragment f)
    {
        ref readonly ComputedValues v = ref node.Values;
        if (v.Transform.IsNone)
        {
            return "none";
        }

        Rect bb = f.BorderBox;
        Insets bd = f.Border, pd = f.Padding;
        double w = v.TransformBox == TransformBoxKind.ContentBox ? Math.Max(0, bb.Width - bd.Horizontal - pd.Horizontal) : bb.Width;
        double h = v.TransformBox == TransformBoxKind.ContentBox ? Math.Max(0, bb.Height - bd.Vertical - pd.Vertical) : bb.Height;
        Matrix4x4 m = v.Transform.ToMatrix(w, h);
        bool flat = m.M13 == 0 && m.M14 == 0 && m.M23 == 0 && m.M24 == 0 && m.M31 == 0 && m.M32 == 0 && m.M34 == 0 && m.M43 == 0 && m.M33 == 1 && m.M44 == 1;
        if (flat)
        {
            return "matrix(" + string.Join(", ", ComputedStyleSerializer.Num(m.M11), ComputedStyleSerializer.Num(m.M12), ComputedStyleSerializer.Num(m.M21), ComputedStyleSerializer.Num(m.M22), ComputedStyleSerializer.Num(m.M41), ComputedStyleSerializer.Num(m.M42)) + ")";
        }

        return "matrix3d(" + string.Join(", ",
            ComputedStyleSerializer.Num(m.M11), ComputedStyleSerializer.Num(m.M12), ComputedStyleSerializer.Num(m.M13), ComputedStyleSerializer.Num(m.M14),
            ComputedStyleSerializer.Num(m.M21), ComputedStyleSerializer.Num(m.M22), ComputedStyleSerializer.Num(m.M23), ComputedStyleSerializer.Num(m.M24),
            ComputedStyleSerializer.Num(m.M31), ComputedStyleSerializer.Num(m.M32), ComputedStyleSerializer.Num(m.M33), ComputedStyleSerializer.Num(m.M34),
            ComputedStyleSerializer.Num(m.M41), ComputedStyleSerializer.Num(m.M42), ComputedStyleSerializer.Num(m.M43), ComputedStyleSerializer.Num(m.M44)) + ")";
    }
}
