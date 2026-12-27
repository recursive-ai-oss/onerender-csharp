namespace OneRender.Style;

/// <summary>
/// The flow frame a style's physical box properties are expressed in. Layout works in a frame where lines run left to right and blocks
/// stack top to bottom (CSS Writing Modes 4 §7.1), and a box in a vertical writing mode is laid out in such a frame and then turned
/// into its physical place; <see cref="HorizontalTb"/> is the physical page itself.
/// </summary>
internal enum FlowFrame : byte
{
    /// <summary>The physical frame (<c>horizontal-tb</c>).</summary>
    HorizontalTb,

    /// <summary><c>vertical-rl</c> and <c>sideways-rl</c>: inline axis runs down, blocks stack from the right.</summary>
    VerticalRl,

    /// <summary><c>vertical-lr</c>: inline axis runs down, blocks stack from the left.</summary>
    VerticalLr,

    /// <summary><c>sideways-lr</c>: inline axis runs up, blocks stack from the left.</summary>
    SidewaysLr,
}

public partial struct ComputedValues
{
    /// <summary>The frame a box with this <c>writing-mode</c> lays its content out in.</summary>
    internal static FlowFrame FrameOf(WritingModeKind mode) => mode switch
    {
        WritingModeKind.VerticalRl or WritingModeKind.SidewaysRl => FlowFrame.VerticalRl,
        WritingModeKind.VerticalLr => FlowFrame.VerticalLr,
        WritingModeKind.SidewaysLr => FlowFrame.SidewaysLr,
        _ => FlowFrame.HorizontalTb,
    };

    /// <summary>The frame this style's box lays its own content out in.</summary>
    internal readonly FlowFrame OwnFrame => FrameOf(WritingMode);

    /// <summary>True when the box's content flows along a different frame than the one these values are expressed in: an orthogonal or opposed flow root.</summary>
    internal readonly bool IsFlowRoot => Frame != OwnFrame;

    // CSS Sizing 4 §5.3: which dimension frame-sizing takes from the embedded document; logical ones follow the element's writing mode.
    internal readonly bool FrameSizingTakes(bool width)
    {
        int value = Ext.FrameSizing;
        if (value == 0)
        {
            return false;
        }

        bool horizontal = OwnFrame == FlowFrame.HorizontalTb;
        bool takesWidth = value == 1 || (value == 3 && !horizontal) || (value == 4 && horizontal);
        return takesWidth == width;
    }

    /// <summary>
    /// The same style with its physical sides and axes renamed for <paramref name="frame"/> (CSS Writing Modes 4 §7.3 and §7.4): the
    /// frame's top is the block-start side, its left the line-left side, its width the inline size. Only what layout reads is renamed;
    /// paint reads the unchanged row.
    /// </summary>
    internal static ComputedValues ToFrame(in ComputedValues v, FlowFrame frame)
    {
        ComputedValues r = v;
        r.Frame = frame;

        // CSS Writing Modes 3 §5.1: with text-orientation: upright in a vertical mode the used direction is always ltr.
        if (v.TextOrientation == TextOrientationKind.Upright && v.Direction == DirectionKind.Rtl && v.WritingMode is WritingModeKind.VerticalRl or WritingModeKind.VerticalLr)
        {
            r.Direction = DirectionKind.Ltr;
        }

        if (frame == FlowFrame.HorizontalTb)
        {
            return r;
        }

        // For each side of the frame (top, right, bottom, left) the physical side it stands for: 0 top, 1 right, 2 bottom, 3 left.
        int t, rt, b, l;
        switch (frame)
        {
            case FlowFrame.VerticalRl: t = 1; rt = 2; b = 3; l = 0; break;
            case FlowFrame.VerticalLr: t = 3; rt = 2; b = 1; l = 0; break;
            default: t = 3; rt = 0; b = 1; l = 2; break; // sideways-lr: line-left is the bottom
        }

        r.Top = Pick(in v, t, 0); r.Right = Pick(in v, rt, 0); r.Bottom = Pick(in v, b, 0); r.Left = Pick(in v, l, 0);
        r.MarginTop = Pick(in v, t, 1); r.MarginRight = Pick(in v, rt, 1); r.MarginBottom = Pick(in v, b, 1); r.MarginLeft = Pick(in v, l, 1);
        r.PaddingTop = Pick(in v, t, 2); r.PaddingRight = Pick(in v, rt, 2); r.PaddingBottom = Pick(in v, b, 2); r.PaddingLeft = Pick(in v, l, 2);
        r.BorderTopWidth = BorderWidth(in v, t); r.BorderRightWidth = BorderWidth(in v, rt); r.BorderBottomWidth = BorderWidth(in v, b); r.BorderLeftWidth = BorderWidth(in v, l);
        r.BorderTopStyle = BorderStyle(in v, t); r.BorderRightStyle = BorderStyle(in v, rt); r.BorderBottomStyle = BorderStyle(in v, b); r.BorderLeftStyle = BorderStyle(in v, l);
        r.BorderTopColor = BorderColor(in v, t); r.BorderRightColor = BorderColor(in v, rt); r.BorderBottomColor = BorderColor(in v, b); r.BorderLeftColor = BorderColor(in v, l);
        r.Width = v.Height; r.Height = v.Width;
        r.MinWidth = v.MinHeight; r.MinHeight = v.MinWidth;
        r.MaxWidth = v.MaxHeight; r.MaxHeight = v.MaxWidth;
        if (v.AspectRatioWidth > 0 && v.AspectRatioHeight > 0)
        {
            r.AspectRatioWidth = v.AspectRatioHeight;
            r.AspectRatioHeight = v.AspectRatioWidth;
        }

        r.ContainIntrinsicWidth = v.ContainIntrinsicHeight; r.ContainIntrinsicHeight = v.ContainIntrinsicWidth;
        r.ContainIntrinsicAuto = (byte)(((v.ContainIntrinsicAuto & 1) << 1) | (v.ContainIntrinsicAuto >> 1));
        r.OverflowX = v.OverflowY; r.OverflowY = v.OverflowX;
        return r;
    }

    private static Length Pick(in ComputedValues v, int side, int group) => group switch
    {
        0 => side switch { 0 => v.Top, 1 => v.Right, 2 => v.Bottom, _ => v.Left },
        1 => side switch { 0 => v.MarginTop, 1 => v.MarginRight, 2 => v.MarginBottom, _ => v.MarginLeft },
        _ => side switch { 0 => v.PaddingTop, 1 => v.PaddingRight, 2 => v.PaddingBottom, _ => v.PaddingLeft },
    };

    private static double BorderWidth(in ComputedValues v, int side) => side switch { 0 => v.BorderTopWidth, 1 => v.BorderRightWidth, 2 => v.BorderBottomWidth, _ => v.BorderLeftWidth };

    private static ColorValue BorderColor(in ComputedValues v, int side) => side switch { 0 => v.BorderTopColor, 1 => v.BorderRightColor, 2 => v.BorderBottomColor, _ => v.BorderLeftColor };

    private static BorderStyleKind BorderStyle(in ComputedValues v, int side) => side switch { 0 => v.BorderTopStyle, 1 => v.BorderRightStyle, 2 => v.BorderBottomStyle, _ => v.BorderLeftStyle };
}
