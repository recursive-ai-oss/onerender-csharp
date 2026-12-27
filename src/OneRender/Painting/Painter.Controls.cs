using OneRender.Forms;
using OneRender.Layout;
using OneRender.Style;
using OneRender.Tree;

namespace OneRender.Painting;

// Form controls drawn the way Chrome 156 draws them by default, under the light and the dark color scheme (FormPalette). Every number here
// was read off screenshots of Chrome for Testing with the probe pages in testdata/forms-probes and the gallery in testdata/forms;
// docs/forms.md lists them with the evidence.
// A text field, textarea, select or button keeps the native look only while its border and background are still the defaults the
// native look expects; once the author changes one the box is drawn from its CSS, as browsers do (CSS UI 4 §6.1, `appearance: auto`).
public sealed partial class Painter
{
    private const int ControlPart = 30;

    private enum NativeLook : byte
    {
        None,

        // The border and background are drawn by the native look, instead of from CSS.
        Replace,

        // The CSS background and border are drawn as usual and the native parts go on top.
        Overlay,

        // The CSS background and border are not drawn at all (their space stays); the native parts are. A range with its native look.
        Bare,
    }

    private static bool Near(ColorValue c, int r, int g, int b) =>
        Math.Abs((c.R * 255f) - r) < 1.5f && Math.Abs((c.G * 255f) - g) < 1.5f && Math.Abs((c.B * 255f) - b) < 1.5f;

    private static bool IsDefaultBorderColor(ColorValue c, bool dark) => c.IsButtonBorder || IsDefaultBorderShade(c, dark);

    private static bool IsDefaultBorderShade(ColorValue c, bool dark) =>
        dark
            ? c.A > 0.99f && (Near(c, 133, 133, 133) || Near(c, 107, 107, 107) || Near(c, 97, 97, 97) || Near(c, 98, 98, 98) || Near(c, 54, 54, 54) || Near(c, 74, 74, 74) || Near(c, 59, 59, 59))
            : (c.A > 0.99f && (Near(c, 118, 118, 118) || Near(c, 79, 79, 79) || Near(c, 70, 70, 70) || Near(c, 141, 141, 141) || Near(c, 226, 226, 226)))
              || (Math.Abs(c.A - 0.3f) < 0.02f && Near(c, 118, 118, 118));

    private static bool IsDefaultFill(ColorValue c, bool field, bool dark) =>
        dark
            ? c.A > 0.99f && (field ? Near(c, 59, 59, 59) || Near(c, 46, 46, 46) : Near(c, 107, 107, 107) || Near(c, 97, 97, 97) || Near(c, 54, 54, 54) || Near(c, 46, 46, 46))
            : field
                ? (c.A > 0.99f && Near(c, 255, 255, 255)) || (Math.Abs(c.A - 0.3f) < 0.02f && Near(c, 239, 239, 239))
                : (c.A > 0.99f && (Near(c, 239, 239, 239) || Near(c, 229, 229, 229) || Near(c, 245, 245, 245))) || (Math.Abs(c.A - 0.3f) < 0.02f && Near(c, 239, 239, 239));

    // Whether a control's own border and background are the ones its native look replaces.
    private NativeLook LookOf(in ComputedValues v, bool square)
    {
        // A builder control with no frame of its own gets the native one the user agent style sheet would give an HTML control.
        if (v.NativeFrame)
        {
            return NativeLook.Replace;
        }

        switch (v.Control)
        {
            case ControlKind.Range:
                // With appearance: none the input draws no native track; its thumb part still may (see PaintRange).
                return v.Appearance != AppearanceKind.None ? NativeLook.Bare : NativeLook.None;
            case ControlKind.RangeThumb:
            case ControlKind.Checkbox:
            case ControlKind.Radio:
            case ControlKind.Progress:
            case ControlKind.Meter:
                return NativeLook.Overlay;
            case ControlKind.DateIndicator:
            case ControlKind.ClockIndicator:
                return NativeLook.Overlay;
            case ControlKind.Temporal when _formTheme == FormTheme.Android:
                // A phone's date field has the 1 px frame of a drop-down, on the field face.
                return IsDefaultFrame(in v, square, 1, BorderStyleKind.Solid, field: true) ? NativeLook.Replace : NativeLook.None;
            case ControlKind.Temporal:
            case ControlKind.TextField:
            case ControlKind.Password:
                return IsDefaultFrame(in v, square, 2, BorderStyleKind.Inset, field: true) ? NativeLook.Replace : NativeLook.None;
            case ControlKind.TextArea:
            case ControlKind.SelectList:
                return IsDefaultFrame(in v, square, 1, BorderStyleKind.Solid, field: true) ? NativeLook.Replace : NativeLook.None;
            case ControlKind.SelectMenu:
                return IsDefaultFrame(in v, square, 1, BorderStyleKind.Solid, field: false) ? NativeLook.Replace : NativeLook.None;
            case ControlKind.Button:
            case ControlKind.ButtonInput:
                return IsDefaultFrame(in v, square, 2, BorderStyleKind.Outset, field: false) ? NativeLook.Replace : NativeLook.None;
            default:
                return NativeLook.None;
        }
    }

    private bool IsDefaultFrame(in ComputedValues v, bool square, double width, BorderStyleKind style, bool field)
    {
        // Under forced colors the fill and the lines are system colors of the host's palette, not the probe colors the checks below know, so the
        // widths and styles alone say whether the author left the frame to the user agent.
        bool forced = _boxes.Styled.Styles.ForcedColors;
        if (!square || v.Background.HasImages || (!forced && !IsDefaultFill(v.BackgroundColor, field, v.DarkScheme)))
        {
            return false;
        }

        // At a ratio that is not a whole number the used border is the default width rounded down to a device pixel
        // (2 px is 1.905 px at 2.625), and it is still the default frame.
        return IsDefaultWidth(v.BorderTopWidth, width) && IsDefaultWidth(v.BorderRightWidth, width)
            && IsDefaultWidth(v.BorderBottomWidth, width) && IsDefaultWidth(v.BorderLeftWidth, width)
            && v.BorderTopStyle == style && v.BorderRightStyle == style && v.BorderBottomStyle == style && v.BorderLeftStyle == style
            && (forced || (IsDefaultBorderColor(v.BorderTopColor, v.DarkScheme) && IsDefaultBorderColor(v.BorderRightColor, v.DarkScheme)
            && IsDefaultBorderColor(v.BorderBottomColor, v.DarkScheme) && IsDefaultBorderColor(v.BorderLeftColor, v.DarkScheme)));
    }

    private bool IsDefaultWidth(double actual, double width) => Math.Abs(actual - width) < 0.01 || Math.Abs(actual - SnapWidth(width)) < 0.01;

    private ItemId ControlId(int f, int index) => Id2(f, ControlPart, index);

    private static PaintColor Rgb(int r, int g, int b, float a = 1f) => new(r / 255f, g / 255f, b / 255f, a);

    // The color of the checked and filled parts: accent-color (CSS UI 4 §6.2), or the user agent's accent under the used scheme
    // (#0075ff light, #99c8ff dark); a disabled control ignores accent-color and is washed out (measured from Chrome).
    private static PaintColor AccentOf(in ComputedValues v, FormPalette pal)
    {
        if ((v.ControlState & ControlStates.Disabled) != 0)
        {
            return pal.DisabledAccent;
        }

        if (v.AccentColorAuto)
        {
            return pal.AutoAccent;
        }

        // CSS UI 4: accent-color takes currentcolor like any color, resolved against this element's own color.
        ColorValue a = v.AccentColor.Resolve(v.Color);
        if (a.A >= 1)
        {
            return new PaintColor(a.R, a.G, a.B, a.A);
        }

        // CSS UI 4 §6.2: a translucent accent color is composited over the canvas of the light scheme (white).
        return new PaintColor((a.R * a.A) + (1 - a.A), (a.G * a.A) + (1 - a.A), (a.B * a.A) + (1 - a.A), 1);
    }

    // ------------------------------------------------------------------ border and background replaced by the native look

    private void PaintNativeFrame(int f, in ComputedValues v, in BoxGeometry g)
    {
        RectF r = g.Border;
        if (r.IsEmpty)
        {
            return;
        }

        bool button = v.Control is ControlKind.Button or ControlKind.ButtonInput;
        float radius = button ? 3f : 2f;
        var radii = CornerRadii.Uniform(radius);
        PaintColor cur = new(v.Color.R, v.Color.G, v.Color.B, v.Color.A);
        PaintColor fill = ToColor(v.BackgroundColor, cur);
        PaintColor frameLine = ToColor(v.BorderTopColor, cur);
        // Under forced colors the computed colors (system colors of the host's palette) are what is drawn, not the probe colors of the default look.
        bool forced = _boxes.Styled.Styles.ForcedColors;
        if (v.BorderTopColor.IsButtonBorder && !forced)
        {
            // Chrome computes a button's border color as ButtonBorder but paints its native look with the probe colors (#767676, #6b6b6b dark).
            frameLine = v.DarkScheme ? Rgb(107, 107, 107) : Rgb(118, 118, 118);
        }

        if (v.NativeFrame && !forced)
        {
            NativeFrameColors(in v, out fill, out frameLine);
        }

        // Probe: an enabled drop-down's face is the field color (white, #3b3b3b dark) whatever its computed background (#efefef, #6b6b6b) says.
        if (v.Control == ControlKind.SelectMenu && !v.MenulistFace && v.BackgroundColor.A > 0.99f && (v.ControlState & ControlStates.Disabled) == 0)
        {
            fill = Pal(v.DarkScheme).Face;
        }

        if (!fill.IsTransparent)
        {
            _list.FillRoundedRect(ControlId(f, 0), r, radii, fill);
        }

        PaintColor line = frameLine;
        float w = SnapWidth(1);
        var side = new BorderSide(w, BorderStyle.Solid, line);
        _list.DrawBorder(ControlId(f, 1), r, radii, side, side, side, side);
        if (v.Control == ControlKind.SelectMenu || (v.Control == ControlKind.Temporal && _formTheme == FormTheme.Android))
        {
            PaintSelectArrow(f, in v, r, cur);
        }
        else if (v.Control == ControlKind.TextArea && !v.ResizeNone && v.OverflowX is OverflowKind.Visible or OverflowKind.Auto or OverflowKind.Scroll or OverflowKind.Clip)
        {
            bool rtl = v.Direction == DirectionKind.Rtl && v.WritingMode == WritingModeKind.HorizontalTb;
            PaintResizer(f, rtl ? r.X + 1 : r.X + r.Width - 1, r.Y + r.Height - 1, Pal(v.DarkScheme), v.DarkScheme, rtl);
        }
    }

    // The face and line of a builder control's native frame, read from Chrome 156: fields are white (a washed-out grey when disabled), buttons
    // #efefef (#f5f5f5 pressed, a translucent grey when disabled), a drop-down's disabled face is rgba(239,239,239,.3).
    private void NativeFrameColors(in ComputedValues v, out PaintColor fill, out PaintColor line)
    {
        FormPalette pal = Pal(v.DarkScheme);
        bool disabled = (v.ControlState & ControlStates.Disabled) != 0;
        bool dark = v.DarkScheme;
        switch (v.Control)
        {
            case ControlKind.Button:
            case ControlKind.ButtonInput:
                if (disabled)
                {
                    fill = dark ? Rgb(54, 54, 54) : Rgb(215, 215, 215, 0.43f);
                    line = dark ? Rgb(54, 54, 54) : Rgb(118, 118, 118, 0.3f);
                }
                else
                {
                    fill = (v.ControlState & ControlStates.Pressed) != 0 ? (dark ? Rgb(97, 97, 97) : Rgb(245, 245, 245)) : (dark ? Rgb(107, 107, 107) : Rgb(239, 239, 239));
                    line = dark ? Rgb(107, 107, 107) : Rgb(118, 118, 118);
                }

                break;
            case ControlKind.SelectMenu:
                fill = disabled ? (dark ? Rgb(46, 46, 46) : Rgb(239, 239, 239, 0.3f)) : pal.Face;
                line = disabled ? (dark ? Rgb(74, 74, 74) : Rgb(118, 118, 118, 0.3f)) : pal.Border;
                break;
            default:
                fill = disabled ? (dark ? pal.DisabledFace : Rgb(239, 239, 239, 0.4375f)) : pal.Face;
                line = disabled ? pal.DisabledBorder : pal.Border;
                break;
        }
    }

    // Probe: the chevron is 8 px wide and 4.5 px tall with 2 px strokes, its tip 9 px in from the right edge.
    private void PaintSelectArrow(int f, in ComputedValues v, in RectF r, PaintColor cur)
    {
        if (Ios)
        {
            PaintIosSelectArrow(f, in v, r, cur);
            return;
        }

        // Probe: the chevron sits on a whole pixel row, the one at or above the box's middle (a 19 px box at y 20 and a 26 px box at y 20 give rows 26-32 and 30-36).
        float right = r.X + r.Width, cy = MathF.Floor(r.Y + (r.Height / 2));
        // Chrome for Android draws the strokes two device pixels thick at a ratio of 2.625 (the arms keep their length), not two CSS px.
        float stroke = _formTheme == FormTheme.Android && _dpr > 1 ? (float)(2 / _dpr) : 2f;
        PaintColor c = ToColor(v.Color, cur);
        if ((v.ControlState & ControlStates.Disabled) != 0)
        {
            // Probe (Chrome 156, 26 px tall drop-down): a disabled drop-down's chevron is its grey text colour (rgb 128 for a builder control, whose
            // own colour is the page's) at 70% opacity, so on the 250 face it reads 165 where it is fully covered.
            PaintColor gray = v.NativeFrame && !v.DarkScheme ? Rgb(128, 128, 128) : c;
            c = new PaintColor(gray.R, gray.G, gray.B, gray.A * 0.7f);
        }

        // Probe: the chevron's arms run at 45 degrees, 4 px across each, and its outer tip is 5.6 px below the top of the strokes.
        // In a right-to-left drop-down the arrow sits against the left edge, mirrored (Chrome's capture).
        if (v.Direction == DirectionKind.Rtl && v.WritingMode == WritingModeKind.HorizontalTb)
        {
            float left = r.X;
            FillPolyline3(ControlId(f, 2), left + 5f, cy - 2.4f, left + 9f, cy + 1.6f, left + 13f, cy - 2.4f, stroke, c);
            return;
        }

        FillPolyline3(ControlId(f, 2), right - 13f, cy - 2.4f, right - 9f, cy + 1.6f, right - 5f, cy - 2.4f, stroke, c);
    }

    // Probe (Chrome, light scheme, 1x, on white and on #eee): two diagonal strokes of whole pixels in the corner of the padding box, 7 and 3 pixels
    // long, the first pixel 3 px in from the right edge and 9 px up from the bottom, each followed by a lighter stroke one pixel to the right.
    // The dark stroke is black at 60% and the light one white at 60% (so #666 and white over white, and darker and lighter over a grey).
    // The dark scheme keeps the colors measured earlier (#171717, #b0b0b0).
    // In a right-to-left box the handle is the mirror image in the bottom left corner, one pixel lower (Chrome's capture): `right` then is the padding box's left edge.
    private void PaintResizer(int f, float right, float bottom, FormPalette pal, bool dark, bool rtl = false)
    {
        if (_noResizeHandle)
        {
            return;
        }

        PaintColor ink = dark ? pal.ResizerDark : new PaintColor(0f, 0f, 0f, 0.6f);
        PaintColor rim = dark ? pal.ResizerLight : new PaintColor(1f, 1f, 1f, 0.6f);
        if (_smallResizeHandle)
        {
            PaintSmallResizer(f, right, bottom, ink, rim, rtl);
            return;
        }

        Span<byte> vb = stackalloc byte[5 * 10];
        Span<float> cd = stackalloc float[8 * 10];
        for (int pass = 0; pass < 2; pass++)
        {
            int cells = 0;
            for (int k = 0; k < 10; k++)
            {
                // The long stroke is seven cells going down and left from (R-3, B-9); the short one three from (R-3, B-5).
                int step = k < 7 ? k : k - 7;
                float cx = rtl ? right + 1 + step - pass : right - 3 - step + pass;
                float cy = (k < 7 ? bottom - 9 + k : bottom - 5 + (k - 7)) + (rtl ? 1 : 0);
                int v0 = cells * 5, c0 = cells * 8;
                vb[v0] = (byte)PathVerb.Move;
                vb[v0 + 1] = vb[v0 + 2] = vb[v0 + 3] = (byte)PathVerb.Line;
                vb[v0 + 4] = (byte)PathVerb.Close;
                cd[c0] = cx;
                cd[c0 + 1] = cy;
                cd[c0 + 2] = cx + 1;
                cd[c0 + 3] = cy;
                cd[c0 + 4] = cx + 1;
                cd[c0 + 5] = cy + 1;
                cd[c0 + 6] = cx;
                cd[c0 + 7] = cy + 1;
                cells++;
            }

            _list.FillPath(ControlId(f, 2 + pass), vb, cd, pass == 0 ? ink : rim);
        }
    }

    // Offsets in device pixels from the padding box's bottom-right corner (x to the right, y down) of the cells of the handle Chrome for Android
    // draws on a touch-only host: a small cross-like mark of eight dark cells and two lighter ones, read off a device-pixel capture.
    private static readonly sbyte[] SmallHandleInk = [-5, -6, -6, -5, -5, -5, -4, -5, -6, -4, -5, -4, -3, -4, -5, -3];
    private static readonly sbyte[] SmallHandleRim = [-4, -4, -4, -3];

    // CSS UI 4 §5.1 leaves the glyph to the user agent. A host with no fine pointer gets the phone-sized mark, one device pixel per cell, so it is
    // as large on screen at any device pixel ratio.
    private void PaintSmallResizer(int f, float right, float bottom, PaintColor ink, PaintColor rim, bool rtl)
    {
        Span<byte> vb = stackalloc byte[5 * 8];
        Span<float> cd = stackalloc float[8 * 8];
        for (int pass = 0; pass < 2; pass++)
        {
            sbyte[] cells = pass == 0 ? SmallHandleInk : SmallHandleRim;
            int n = cells.Length / 2;
            double cell = 1 / _dpr;
            double ox = Math.Floor((right * _dpr) + 0.5) / _dpr, oy = Math.Floor((bottom * _dpr) + 0.5) / _dpr;
            for (int k = 0; k < n; k++)
            {
                int dx = cells[k * 2], dy = cells[(k * 2) + 1];
                // Mirrored in a right-to-left box, where the handle sits in the bottom-left corner.
                float cx = (float)(ox + ((rtl ? -dx - 1 : dx) * cell)), cy = (float)(oy + (dy * cell));
                float c1 = cx + (float)cell, c2 = cy + (float)cell;
                int v0 = k * 5, c0 = k * 8;
                vb[v0] = (byte)PathVerb.Move;
                vb[v0 + 1] = vb[v0 + 2] = vb[v0 + 3] = (byte)PathVerb.Line;
                vb[v0 + 4] = (byte)PathVerb.Close;
                cd[c0] = cx; cd[c0 + 1] = cy; cd[c0 + 2] = c1; cd[c0 + 3] = cy;
                cd[c0 + 4] = c1; cd[c0 + 5] = c2; cd[c0 + 6] = cx; cd[c0 + 7] = c2;
            }

            _list.FillPath(ControlId(f, 2 + pass), vb[..(n * 5)], cd[..(n * 8)], pass == 0 ? ink : rim);
        }
    }

    // CSS UI 4 §5.1: a scroll container with `resize` draws the handle in the corner of its padding box, above its content and bars. A textarea's
    // handle belongs to its native frame and is drawn with its border.
    private bool IsElementBox(int box)
    {
        StyledNode node = _boxes.Make(box).Node;
        return !node.IsNull && node.Kind == StyledNodeKind.Element;
    }

    private void PaintBoxResizer(int f, in ComputedValues v)
    {
        // CSS UI 4 §5.1: resize applies to elements, not to generated content.
        if (v.Ext.Resize == 0 || v.Control == ControlKind.TextArea || v.Visibility != VisibilityKind.Visible || !IsElementBox(_tree.BoxOf(f))
            || v.OverflowX is not (OverflowKind.Hidden or OverflowKind.Scroll or OverflowKind.Auto)
            || v.OverflowY is not (OverflowKind.Hidden or OverflowKind.Scroll or OverflowKind.Auto))
        {
            return;
        }

        Rect bb = _tree.BorderBoxOf(f);
        Insets border = _tree.BorderOf(f);
        bool rtl = v.Direction == DirectionKind.Rtl && v.WritingMode == WritingModeKind.HorizontalTb;
        double right = Snap(rtl ? _absX[f] + border.Left : _absX[f] + bb.Width - border.Right), bottom = Snap(_absY[f] + bb.Height - border.Bottom);
        PaintResizer(f, C(right), C(bottom), Pal(v.DarkScheme), v.DarkScheme, rtl);
    }

    // ------------------------------------------------------------------ native parts over the CSS box

    private void PaintNativeParts(int f, in ComputedValues v, in BoxGeometry g)
    {
        RectF r = g.Border;
        if (r.IsEmpty)
        {
            return;
        }

        bool disabled = (v.ControlState & ControlStates.Disabled) != 0;
        switch (v.Control)
        {
            case ControlKind.Checkbox:
                PaintCheckbox(f, in v, r, disabled);
                break;
            case ControlKind.Radio:
                PaintRadio(f, in v, r, disabled);
                break;
            case ControlKind.DateIndicator:
                PaintCalendarIcon(f, in v, r, disabled);
                break;
            case ControlKind.ClockIndicator:
                PaintClockIcon(f, in v, r, disabled);
                break;
            case ControlKind.Range:
                if (v.WritingMode != WritingModeKind.HorizontalTb)
                {
                    // A vertical slider is drawn as a horizontal one in a frame laid along the page (see PushBarAxis).
                    RectF rr = r;
                    bool startBottom = (v.WritingMode == WritingModeKind.SidewaysLr) != (v.Direction == DirectionKind.Rtl);
                    RectF cr = g.Content;
                    float along = startBottom ? (r.Y + r.Height) - (cr.Y + cr.Height) : cr.Y - r.Y;
                    bool turned = PushBarAxis(f, in v, ref rr);
                    PaintRange(f, in v, rr, new RectF(along, cr.X - r.X, cr.Height, cr.Width), disabled, false);
                    PopBarAxis(turned);
                }
                else
                {
                    PaintRange(f, in v, r, g.Content, disabled, v.Direction == DirectionKind.Rtl);
                }

                break;
            case ControlKind.RangeThumb:
                // The thumb is drawn where layout put it, not snapped to device pixels (measured from Chrome's rendering).
                Rect tb = _tree.BorderBoxOf(f);
                if (Ios)
                {
                    PaintIosThumb(f, new RectF(C(_absX[f]), C(_absY[f]), C(tb.Width), C(tb.Height)), v.DarkScheme, disabled);
                    break;
                }

                PaintRangeThumb(f, new RectF(C(_absX[f]), C(_absY[f]), C(tb.Width), C(tb.Height)), disabled ? Pal(v.DarkScheme).DisabledRangeAccent : AccentOf(in v, Pal(v.DarkScheme)));
                break;
            case ControlKind.Progress:
                {
                    RectF pr = r;
                    bool turned = PushBarAxis(f, in v, ref pr);
                    PaintProgress(f, in v, pr);

                    PopBarAxis(turned);
                }

                break;
            case ControlKind.Meter:
                {
                    RectF mr = r;
                    bool turned = PushBarAxis(f, in v, ref mr);
                    PaintMeter(f, in v, mr);

                    PopBarAxis(turned);
                }

                break;
        }
    }

    // A bar control is drawn along its inline axis, starting at the inline-start side (HTML rendering, progress and meter; Writing Modes 4
    // §5.1). It is painted as a horizontal bar in a local frame that a transform lays along the page: the bar's long side runs down the page in
    // vertical modes, and a bar whose inline-start side is on the right or at the bottom is mirrored.
    private bool PushBarAxis(int f, in ComputedValues v, ref RectF r)
    {
        bool rtl = v.Direction == DirectionKind.Rtl;
        bool vertical = v.WritingMode != WritingModeKind.HorizontalTb;
        if (!vertical && !rtl)
        {
            return false;
        }

        System.Numerics.Matrix3x2 m;
        if (!vertical)
        {
            m = new System.Numerics.Matrix3x2(-1, 0, 0, 1, r.X + r.Width, r.Y);
        }
        else
        {
            // Inline-start is the top, except in sideways-lr (lines run up) and with the opposite direction.
            bool startBottom = (v.WritingMode == WritingModeKind.SidewaysLr) != rtl;
            m = new System.Numerics.Matrix3x2(0, startBottom ? -1 : 1, 1, 0, r.X, r.Y + (startBottom ? r.Height : 0));
            r = new RectF(0, 0, r.Height, r.Width);
            _list.PushTransform(Id2(f, 41, 0), m);
            _scopes++;
            return true;
        }

        r = new RectF(0, 0, r.Width, r.Height);
        _list.PushTransform(Id2(f, 41, 0), m);
        _scopes++;
        return true;
    }

    // appearance: none on a meter or progress leaves the user agent's own bar (probed on Chrome 156): a progress bar is a gray track
    // (#808080) filling the content box with a green (#008000) part for the value; a meter is a bar half as high as the content box,
    // centered, with a vertical gradient (#ddd, #eee 20%, #ccc 45%, #ccc 55%, #ddd) and its value part in the green, yellow or red gradient of
    // the optimum, suboptimum and even-less-good regions. Both run along the inline axis.
    private void PaintFallbackBar(int f, in ComputedValues v, in RectF content)
    {
        RectF r = content;
        bool turned = PushBarAxis(f, in v, ref r);
        float t = (float)Math.Clamp(v.ControlFraction, 0, 1);
        if (v.Control == ControlKind.Progress)
        {
            _list.FillRect(ControlId(f, 10), r, Rgb(128, 128, 128));
            if (t > 0)
            {
                _list.FillRect(ControlId(f, 11), new RectF(r.X, r.Y, r.Width * t, r.Height), Rgb(0, 128, 0));
            }
        }
        else
        {
            // Half the content box high and centered, its edges on whole pixels as the native bar's are (Chrome: 7 px in a 14 px box).
            float barTop = MathF.Round(r.Y + (r.Height / 4), MidpointRounding.AwayFromZero), barBottom = MathF.Round(r.Y + (r.Height * 0.75f), MidpointRounding.AwayFromZero);
            var bar = new RectF(r.X, barTop, r.Width, Math.Max(0, barBottom - barTop));
            _list.FillRect(ControlId(f, 10), bar, BarGradient(bar, Rgb(0xdd, 0xdd, 0xdd), Rgb(0xee, 0xee, 0xee), Rgb(0xcc, 0xcc, 0xcc)));
            if (t > 0)
            {
                bool bad = (v.ControlState & ControlStates.MeterBad) != 0, sub = (v.ControlState & ControlStates.MeterSuboptimum) != 0;
                OneRender.Painting.Paint value = bad ? BarGradient(bar, Rgb(0xff, 0x77, 0x77), Rgb(0xff, 0xcc, 0xcc), Rgb(0xdd, 0x44, 0x44))
                    : sub ? BarGradient(bar, Rgb(0xff, 0xee, 0x77), Rgb(0xff, 0xff, 0xcc), Rgb(0xdd, 0xbb, 0x33))
                    : BarGradient(bar, Rgb(0xaa, 0xdd, 0x77), Rgb(0xcc, 0xee, 0xaa), Rgb(0x77, 0xaa, 0x33));
                _list.FillRect(ControlId(f, 11), new RectF(bar.X, bar.Y, bar.Width * t, bar.Height), value);
            }
        }

        PopBarAxis(turned);
    }

    private OneRender.Painting.Paint BarGradient(in RectF bar, PaintColor edge, PaintColor light, PaintColor dark) =>
        _list.LinearGradient(0, bar.Y, 0, bar.Bottom, [new GradientStop(0, edge), new GradientStop(0.2f, light), new GradientStop(0.45f, dark), new GradientStop(0.55f, dark), new GradientStop(1, edge)]);

    private void PopBarAxis(bool turned)
    {
        if (turned)
        {
            _list.PopTransform();
            _scopes--;
        }
    }

    // Probe: 13x13, 2 px corner radius; unchecked is the field color inside a 1 px border, checked is filled with the accent color with a mark
    // that is white or dark by the accent's contrast (an indeterminate box has a bar instead).
    private void PaintCheckbox(int f, in ComputedValues v, in RectF outer, bool disabled)
    {
        if (Ios)
        {
            PaintIosCheckbox(f, in v, outer, disabled);
            return;
        }

        FormPalette pal = Pal(v.DarkScheme);
        // Probe: a checkbox stretched by a grid or flex container still draws 13 px square, centered in its box.
        float side13 = Math.Min(outer.Width, outer.Height);
        var r = new RectF(outer.X + ((outer.Width - side13) / 2), outer.Y + ((outer.Height - side13) / 2), side13, side13);
        bool on = (v.ControlState & (ControlStates.Checked | ControlStates.Indeterminate)) != 0;
        var radii = CornerRadii.Uniform(2f);
        if ((v.ControlState & ControlStates.Indeterminate) != 0 && (v.ControlState & ControlStates.Checked) == 0 && _formTheme == FormTheme.Android)
        {
            // Chrome for Android draws a mixed box as an unchecked one with a grey bar, not as a filled one.
            PaintColor ink = disabled ? pal.DisabledBorder : pal.Border;
            _list.FillRoundedRect(ControlId(f, 0), r, radii, disabled ? pal.DisabledFace : pal.Face);
            var edge = new BorderSide(SnapWidth(1), BorderStyle.Solid, ink);
            _list.DrawBorder(ControlId(f, 1), r, radii, edge, edge, edge, edge);
            _list.FillRoundedRect(ControlId(f, 2), new RectF(r.X + (r.Width * 0.2f), r.Y + (r.Height / 2) - 1f, r.Width * 0.6f, 2f), CornerRadii.Uniform(1f), ink);
            return;
        }

        if (on)
        {
            PaintColor accent = AccentOf(in v, pal);
            _list.FillRoundedRect(ControlId(f, 0), r, radii, accent);
            PaintColor mark = disabled ? pal.DisabledMark : pal.MarkOn(accent);
            if ((v.ControlState & ControlStates.Indeterminate) != 0)
            {
                _list.FillRect(ControlId(f, 1), new RectF(r.X + 3f, r.Y + (r.Height / 2) - 1f, r.Width - 6f, 2f), mark);
            }
            else
            {
                float sx = r.Width / 13f, sy = r.Height / 13f;
                FillPolyline3(ControlId(f, 1), r.X + (3.2f * sx), r.Y + (6.4f * sy), r.X + (5.5f * sx), r.Y + (8.7f * sy), r.X + (9.7f * sx), r.Y + (2.8f * sy), 1.9f, mark);
            }

            return;
        }

        _list.FillRoundedRect(ControlId(f, 0), r, radii, disabled ? pal.DisabledFace : pal.Face);
        var side = new BorderSide(SnapWidth(1), BorderStyle.Solid, disabled ? pal.DisabledBorder : pal.Border);
        _list.DrawBorder(ControlId(f, 1), r, radii, side, side, side, side);
    }

    // The picker indicator of a date input: a 13 px calendar page, a heavier header band and two binding rings (measured from Chrome's rendering).
    private static PaintColor IconColor(in ComputedValues v, bool disabled) =>
        v.DarkScheme ? (disabled ? Rgb(110, 110, 110) : Rgb(200, 200, 200)) : (disabled ? Rgb(170, 170, 170) : Rgb(0, 0, 0));

    // Chrome 156 draws the calendar from the font size as a 12.5 x 13.7 px page at 16 px (read from its capture at 12 to 48 px): a 1.25 px outline
    // whose top 3 px are a solid header, and two binding tabs standing 1.2 px above it, centred in the indicator. The sizes scale with the font.
    private void PaintCalendarIcon(int f, in ComputedValues v, in RectF box, bool disabled)
    {
        PaintColor c = IconColor(in v, disabled);
        float u = (float)(v.FontSize / 16.0);
        float w = 12.5f * u, h = 13.7f * u;
        float x = box.X + ((box.Width - w) / 2);
        float y = box.Y + (box.Height / 2) - (0.95f * u) - (h / 2);
        // The outline is filled rather than bordered: a border width is floored to whole device pixels, and this one scales with the font.
        float top = y + (1.2f * u), stroke = 1.25f * u;
        _list.FillRect(ControlId(f, 0), new RectF(x, top, stroke, 12.5f * u), c);
        _list.FillRect(ControlId(f, 4), new RectF(x + w - stroke, top, stroke, 12.5f * u), c);
        _list.FillRect(ControlId(f, 5), new RectF(x, top + (12.5f * u) - stroke, w, stroke), c);
        _list.FillRect(ControlId(f, 1), new RectF(x, top, w, 3f * u), c);
        _list.FillRect(ControlId(f, 2), new RectF(x + (1.87f * u), y, 1.38f * u, 2.4f * u), c);
        _list.FillRect(ControlId(f, 3), new RectF(x + w - (1.87f * u) - (1.38f * u), y, 1.38f * u, 2.4f * u), c);
    }

    // An arrow of the picker's header: 14 px wide and 16 px tall, centred in its cell. Measured on Chrome's date picker.
    // The month arrows of the date picker have no text: they are drawn (Chrome's are thin and wide, a 2 px grey stem under a darker open head).
    private void PaintPickerArrow(int f, in ComputedValues v, in RectF box, bool up, bool disabled)
    {
        float cx = box.X + (box.Width / 2), cy = box.Y + (box.Height / 2);
        PaintColor stem = v.DarkScheme ? Rgb(190, 190, 190) : Rgb(136, 136, 136);
        PaintColor head = v.DarkScheme ? Rgb(235, 235, 235) : Rgb(52, 52, 52);
        if (disabled)
        {
            stem = head = v.DarkScheme ? Rgb(95, 95, 95) : Rgb(198, 198, 198);
        }

        float tip = up ? cy - 8 : cy + 8, dir = up ? 1 : -1;
        _list.FillRect(ControlId(f, 0), new RectF(cx - 1, up ? tip : cy - 8, 2, 16), stem);
        // Each arm of the head is a 1.4 px stroke at 45 degrees, 7 px long.
        for (int side = 0; side < 2; side++)
        {
            float sx = side == 0 ? -1 : 1;
            float x1 = cx, y1 = tip, x2 = cx + (sx * 7), y2 = tip + (dir * 7);
            float nx = 0.7f * sx * 0.7071f, ny = 0.7f * dir * 0.7071f;
            string d = string.Create(System.Globalization.CultureInfo.InvariantCulture, $"M{x1 - nx:0.##} {y1 + ny:0.##}L{x1 + nx:0.##} {y1 - ny:0.##}L{x2 + nx:0.##} {y2 - ny:0.##}L{x2 - nx:0.##} {y2 + ny:0.##}Z");
            var path = new PathBuffer();
            _ = PathDataParser.Parse(d, path, 0, 0, out _);
            _list.FillPath(ControlId(f, 1 + side), path.Verbs, path.Coords, head, FillRule.NonZero);
        }
    }

    // The picker indicator of a time input: a clock face 0.89 em across with a 1.4 px ring, an hour hand and a minute hand that bends away from
    // it toward the lower right, as one stroke (read from Chrome 156's capture at 12 to 48 px).
    private void PaintClockIcon(int f, in ComputedValues v, in RectF box, bool disabled)
    {
        PaintColor c = IconColor(in v, disabled);
        float u = (float)(v.FontSize / 16.0);
        float d = Math.Max(8f, 14.2f * u);
        float x = box.X + ((box.Width - d) / 2), y = box.Y + ((box.Height - d) / 2);
        var face = new RectF(x, y, d, d);
        var side = new BorderSide(Math.Max(1.2f, 1.4f * u), BorderStyle.Solid, c);
        _list.DrawBorder(ControlId(f, 0), face, CornerRadii.Uniform(d / 2), side, side, side, side);
        float cx = x + (d / 2) - (0.25f * u), cy = y + (d / 2);
        FillPolyline3(ControlId(f, 1), cx, cy - (3.5f * u), cx, cy + (0.6f * u), cx + (3.3f * u), cy + (2.5f * u), 1.06f * u, c);
    }

    // Probe: a 13 px circle; unchecked is the field color with a 1 px ring, checked is a 1 px accent ring, 2 px of the field color, then an accent
    // dot 7 px across.
    private void PaintRadio(int f, in ComputedValues v, in RectF r, bool disabled)
    {
        if (Ios)
        {
            PaintIosRadio(f, in v, r, disabled);
            return;
        }

        FormPalette pal = Pal(v.DarkScheme);
        float d = Math.Min(r.Width, r.Height);
        var box = new RectF(r.X + ((r.Width - d) / 2), r.Y + ((r.Height - d) / 2), d, d);
        var radii = CornerRadii.Uniform(d / 2);
        bool on = (v.ControlState & ControlStates.Checked) != 0;
        PaintColor ring = on ? AccentOf(in v, pal) : disabled ? pal.DisabledBorder : pal.Border;
        _list.FillRoundedRect(ControlId(f, 0), box, radii, disabled ? pal.DisabledFace : pal.Face);
        var side = new BorderSide(SnapWidth(1), BorderStyle.Solid, ring);
        _list.DrawBorder(ControlId(f, 1), box, radii, side, side, side, side);
        if (on)
        {
            float dot = d * 7f / 13f;
            var dr = new RectF(box.X + ((d - dot) / 2), box.Y + ((d - dot) / 2), dot, dot);
            _list.FillRoundedRect(ControlId(f, 2), dr, CornerRadii.Uniform(dot / 2), ring);
        }
    }

    // Probe: the track is 8 px tall, centered, inset 1 px at each end, a pill with a 1 px border; the part up to the thumb is the accent color;
    // the thumb is a 16 px accent circle that travels between 8 px in from each end. The input draws the native track and the filled part;
    // the thumb is a box of its own inside the range (its fragment is placed by layout, see BlockLayoutEngine.RelativeOffset) and draws
    // itself through PaintRangeThumb, so an author-styled track or thumb replaces either one independently.
    private void PaintRange(int f, in ComputedValues v, in RectF r, in RectF content, bool disabled, bool rtl)
    {
        if (Ios)
        {
            PaintIosRange(f, in v, r, content, disabled, rtl);
            return;
        }

        FormPalette pal = Pal(v.DarkScheme);
        float cy = r.Y + (r.Height / 2);
        PaintColor accent = disabled ? pal.DisabledRangeAccent : AccentOf(in v, pal);
        float travel = Math.Max(0, content.Width - 16f);
        float t = (float)Math.Clamp(v.ControlFraction, 0, 1);
        // The thumb is a box in the content box, so the filled part ends at its center.
        float cx = content.X + 8f + (travel * (rtl ? 1f - t : t));
        PaintRangeTrack(f, in v, new RectF(r.X + 1f, cy - 4f, Math.Max(0, r.Width - 2f), 8f), accent, cx, disabled, pal, rtl);
        if (!HasThumbPart(f))
        {
            // A range built without a thumb part still shows the native thumb, a 16 px circle centered on the value.
            PaintRangeThumb(f, new RectF(cx - 8f, cy - 8f, 16f, 16f), accent);
        }
    }

    // The thumb is a part box inside the range (a container and a track hold it); HTML ranges always have one, a built range may not.
    private bool HasThumbPart(int range)
    {
        for (int c = _tree.FirstChildOf(range); c >= 0; c = _tree.NextSiblingOf(c))
        {
            int bx = _tree.BoxOf(c);
            if (bx >= 0 && _boxes.Make(bx).Values.Control == ControlKind.RangeThumb)
            {
                return true;
            }

            for (int d = _tree.FirstChildOf(c); d >= 0; d = _tree.NextSiblingOf(d))
            {
                int bd = _tree.BoxOf(d);
                if (bd >= 0 && _boxes.Make(bd).Values.Control == ControlKind.RangeThumb)
                {
                    return true;
                }

                for (int e = _tree.FirstChildOf(d); e >= 0; e = _tree.NextSiblingOf(e))
                {
                    int be = _tree.BoxOf(e);
                    if (be >= 0 && _boxes.Make(be).Values.Control == ControlKind.RangeThumb)
                    {
                        return true;
                    }
                }
            }
        }

        return false;
    }

    private void PaintRangeTrack(int f, in ComputedValues v, in RectF track, PaintColor accent, float thumbCenterX, bool disabled, FormPalette pal, bool rtl)
    {
        PaintTrack(f, track, disabled ? pal.DisabledTrackFill : pal.TrackFillFor(accent), disabled ? pal.DisabledTrackBorder : pal.TrackBorderFor(accent), 0);
        // The filled part runs from the start edge to the thumb's center: the left edge, or the right edge of a right-to-left range.
        PaintColor ring = disabled ? PaintColor.Transparent : pal.FilledRing(accent);
        if (rtl)
        {
            PaintFilledRange(f, track, accent, thumbCenterX - track.X, track.Width, 2, ring);
        }
        else
        {
            PaintFilledPart(f, track, accent, thumbCenterX - track.X, 2, ring);
        }
    }

    private void PaintRangeThumb(int f, in RectF thumb, PaintColor accent) =>
        _list.FillRoundedRect(ControlId(f, 6), thumb, CornerRadii.Uniform(thumb.Height / 2), accent);

    // Probe: like the range track; the filled part reaches the border (the accent over the track, with the border's ring over it), with a square end.
    private void PaintProgress(int f, in ComputedValues v, in RectF r)
    {
        if (Ios)
        {
            PaintIosProgress(f, in v, r);
            return;
        }

        FormPalette pal = Pal(v.DarkScheme);
        float cy = r.Y + (r.Height / 2);
        var track = new RectF(r.X, cy - 4f, r.Width, 8f);
        PaintColor accent = AccentOf(in v, pal);
        PaintTrack(f, track, pal.TrackFillFor(accent), pal.ForcedProgressLine ?? pal.TrackBorderFor(accent), 0);
        PaintColor ring = pal.ForcedProgressLine ?? pal.FilledRing(accent);
        if ((v.ControlState & ControlStates.Indeterminate) != 0)
        {
            // Probe: an indeterminate bar shows a chunk a fifth of the track wide, starting a quarter of the way along.
            PaintFilledRange(f, track, accent, track.Width * 0.24f, track.Width * 0.44f, 2, ring);
            return;
        }

        PaintFilledPart(f, track, accent, track.Width * (float)Math.Clamp(v.ControlFraction, 0, 1), 2, ring);
    }

    // Probe: the track has a 1 px border and the value is a pill inside the border: green in the optimum region, yellow in the suboptimum one,
    // red in the even-less-good one (#107c10, #ffb900, #d83b01 light; #74b374, #f2c812, #e98f6d dark).
    private void PaintMeter(int f, in ComputedValues v, in RectF r)
    {
        if (Ios)
        {
            PaintIosMeter(f, in v, r);
            return;
        }

        FormPalette pal = Pal(v.DarkScheme);

        // The bar is half as high as the control and centered, its edges on whole pixels (probed on Chrome 156: 7 px in a 14 px control, 10 in
        // 20, 15 in 30, 5 in 9, 12 in 24).
        float cy = r.Y + (r.Height / 2), half = r.Height / 4;
        float top = MathF.Round(cy - half, MidpointRounding.AwayFromZero), bottom = MathF.Round(cy + half, MidpointRounding.AwayFromZero);
        var track = new RectF(r.X, top, r.Width, Math.Max(0, bottom - top));
        PaintTrack(f, track, pal.MeterFill, pal.MeterBorder, 0);
        PaintColor c = (v.ControlState & ControlStates.MeterBad) != 0 ? pal.MeterBad : (v.ControlState & ControlStates.MeterSuboptimum) != 0 ? pal.MeterSuboptimum : pal.MeterOptimum;
        var inner = new RectF(track.X + 1f, track.Y + 1f, Math.Max(0, track.Width - 2f), Math.Max(0, track.Height - 2f));
        PaintFilledPart(f, inner, c, inner.Width * (float)Math.Clamp(v.ControlFraction, 0, 1), 2, PaintColor.Transparent);
    }

    private void PaintTrack(int f, in RectF track, PaintColor fill, PaintColor border, int index)
    {
        if (track.IsEmpty)
        {
            return;
        }

        var radii = CornerRadii.Uniform(track.Height / 2);
        _list.FillRoundedRect(ControlId(f, index), track, radii, fill);
        var side = new BorderSide(1f, BorderStyle.Solid, border);
        _list.DrawBorder(ControlId(f, index + 1), track, radii, side, side, side, side);
    }

    // The pill of `track` clipped to its first `width` px, with `ring` (when not transparent) as the track's 1 px border over it.
    private void PaintFilledPart(int f, in RectF track, PaintColor color, float width, int index, PaintColor ring) => PaintFilledRange(f, track, color, 0, width, index, ring);

    private void PaintFilledRange(int f, in RectF track, PaintColor color, float from, float to, int index, PaintColor ring)
    {
        float w = Math.Min(to, track.Width) - from;
        if (!(w > 0) || track.IsEmpty)
        {
            return;
        }

        var radii = CornerRadii.Uniform(track.Height / 2);
        _list.PushClipRect(ControlId(f, index), new RectF(track.X + from, track.Y, w, track.Height));
        _list.FillRoundedRect(ControlId(f, index + 1), track, radii, color);
        if (!ring.IsTransparent)
        {
            var side = new BorderSide(1f, BorderStyle.Solid, ring);
            _list.DrawBorder(ControlId(f, 8), track, radii, side, side, side, side);
        }

        _list.PopClip();
    }

    // ------------------------------------------------------------------ small shapes

    // A line of the given width as a filled quad.
    private void FillLine(ItemId id, float x0, float y0, float x1, float y1, float width, PaintColor color)
    {
        float dx = x1 - x0, dy = y1 - y0;
        float len = MathF.Sqrt((dx * dx) + (dy * dy));
        if (!(len > 0))
        {
            return;
        }

        float nx = -dy / len * (width / 2), ny = dx / len * (width / 2);
        ReadOnlySpan<byte> verbs = [(byte)PathVerb.Move, (byte)PathVerb.Line, (byte)PathVerb.Line, (byte)PathVerb.Line, (byte)PathVerb.Close];
        ReadOnlySpan<float> coords = [x0 + nx, y0 + ny, x1 + nx, y1 + ny, x1 - nx, y1 - ny, x0 - nx, y0 - ny];
        _list.FillPath(id, verbs, coords, color);
    }

    // Two segments p0-p1-p2 of the given width, joined with a miter, as one filled polygon.
    private void FillPolyline3(ItemId id, float x0, float y0, float x1, float y1, float x2, float y2, float width, PaintColor color)
    {
        float h = width / 2;
        Normal(x0, y0, x1, y1, out float ax, out float ay);
        Normal(x1, y1, x2, y2, out float bx, out float by);
        float k = 1f + ((ax * bx) + (ay * by));
        if (!(k > 0.05f))
        {
            return;
        }

        float mx = (ax + bx) / k * h, my = (ay + by) / k * h;
        ReadOnlySpan<byte> verbs = [(byte)PathVerb.Move, (byte)PathVerb.Line, (byte)PathVerb.Line, (byte)PathVerb.Line, (byte)PathVerb.Line, (byte)PathVerb.Line, (byte)PathVerb.Close];
        ReadOnlySpan<float> coords =
        [
            x0 + (ax * h), y0 + (ay * h),
            x1 + mx, y1 + my,
            x2 + (bx * h), y2 + (by * h),
            x2 - (bx * h), y2 - (by * h),
            x1 - mx, y1 - my,
            x0 - (ax * h), y0 - (ay * h),
        ];
        _list.FillPath(id, verbs, coords, color);
    }

    private static void Normal(float x0, float y0, float x1, float y1, out float nx, out float ny)
    {
        float dx = x1 - x0, dy = y1 - y0;
        float len = MathF.Sqrt((dx * dx) + (dy * dy));
        if (!(len > 0))
        {
            nx = 0;
            ny = 0;
            return;
        }

        nx = -dy / len;
        ny = dx / len;
    }
}

// ---------------------------------------------------------------------- fieldset

public sealed partial class Painter
{
    // HTML §15.3.13 (fieldset and legend): the fieldset's top border is drawn through the middle of the rendered legend, and the part of it
    // behind the legend is left out. Probe: Chrome 156 draws a 2 px groove top border at legend top + (legend height - 2) / 2, with the gap
    // exactly as wide as the legend's border box.
    private bool FindLegend(int fieldset, out Rect legend)
    {
        for (int c = _tree.FirstChildOf(fieldset); c >= 0; c = _tree.NextSiblingOf(c))
        {
            // Fragments of fragmentation (columns, pages) carry no box.
            int bx = _tree.BoxOf(c);
            if (bx >= 0 && _boxes.Make(bx).Values.Control == ControlKind.Legend)
            {
                Rect bb = _tree.BorderBoxOf(c);
                legend = new Rect(_absX[c], _absY[c], bb.Width, bb.Height);
                return true;
            }
        }

        legend = default;
        return false;
    }
}
