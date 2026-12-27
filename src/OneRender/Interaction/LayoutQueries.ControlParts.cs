using OneRender.Forms;
using OneRender.Layout;
using OneRender.Style;
using OneRender.Tree;
using RecursiveAI.OneHtml;

namespace OneRender.Interaction;

public sealed partial class LayoutQueries
{
    /// <summary>
    /// The box of a part of a native control that has no node of its own (see <see cref="ControlPart"/>), in viewport coordinates like
    /// <see cref="GetBoundingClientRect(Node)"/>. A native meter's bar is 8 px across, centered in the content box, and its value fills the bar
    /// less a 1 px inset on each side (6 px across); with <c>appearance: none</c> the bar is half the content box across, centered, and the value
    /// fills it without an inset. Both run along the inline axis, from the inline-start side.
    /// </summary>
    /// <param name="element">The <c>meter</c> element, or the date, time, color or file input the part belongs to.</param>
    /// <param name="part">The part.</param>
    /// <param name="rect">Receives the box (a value part is zero wide for a value at the minimum).</param>
    /// <returns>False when the element is not a laid-out native <c>meter</c>, or the part does not exist for its appearance (the base appearance
    /// builds its parts as nodes).</returns>
    public bool TryGetControlPartRect(Node element, ControlPart part, out Rect rect)
    {
        rect = default;
        StyledNode s = StyledOf(element);
        if (s.IsNull || BoxOf(s).IsNull)
        {
            return false;
        }

        if (part >= ControlPart.PickerIndicator)
        {
            return TryGetInputPartRect(element, s, part, out rect);
        }

        ref readonly ComputedValues v = ref s.Values;
        if (v.Control != ControlKind.Meter || v.Appearance == AppearanceKind.Base)
        {
            return false;
        }

        Rect border = GetBoundingClientRect(s);
        double left = v.BorderLeftWidth + v.PaddingLeft.Resolve(border.Width);
        double right = v.BorderRightWidth + v.PaddingRight.Resolve(border.Width);
        double top = v.BorderTopWidth + v.PaddingTop.Resolve(border.Width);
        double bottom = v.BorderBottomWidth + v.PaddingBottom.Resolve(border.Width);
        double cx = border.X + left, cy = border.Y + top;
        double cw = Math.Max(0, border.Width - left - right), ch = Math.Max(0, border.Height - top - bottom);

        bool vertical = v.WritingMode != WritingModeKind.HorizontalTb;
        bool rtl = v.Direction == DirectionKind.Rtl;
        double inline = vertical ? ch : cw, cross = vertical ? cw : ch;

        // Local frame: x along the inline axis from its start, y across.
        double bx, by, bw, bh;
        if (v.NativeWidget)
        {
            bx = 0;
            bw = inline;
            bh = 8;
            by = (cross - bh) / 2;
        }
        else
        {
            bx = 0;
            bw = inline;
            bh = cross / 2;
            by = cross / 4;
        }

        double lx = bx, ly = by, lw = bw, lh = bh;
        if (part == ControlPart.MeterValue)
        {
            double inset = v.NativeWidget ? 1 : 0;
            double fraction = double.IsNaN(v.ControlFraction) ? 0 : Math.Clamp(v.ControlFraction, 0, 1);
            lx = bx + inset;
            ly = by + inset;
            lh = Math.Max(0, bh - (2 * inset));
            lw = Math.Max(0, bw - (2 * inset)) * fraction;
        }

        if (!vertical)
        {
            rect = new Rect(rtl ? cx + inline - lx - lw : cx + lx, cy + ly, lw, lh);
        }
        else
        {
            // Inline-start is the top, except in sideways-lr (lines run up) and with the opposite direction.
            bool startBottom = (v.WritingMode == WritingModeKind.SidewaysLr) != rtl;
            rect = new Rect(cx + ly, startBottom ? cy + inline - lx - lw : cy + lx, lh, lw);
        }

        return true;
    }
}
