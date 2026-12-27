using OneRender.Forms;
using OneRender.Layout;
using OneRender.Style;

namespace OneRender.Painting;

// The controls the way Safari on iOS draws them, read off the iOS simulator in the light and the dark scheme (FormTheme.Ios). The frames of
// text fields, pills and buttons come from the theme's style sheet (FormDefaults.IosCss); this file draws what CSS cannot: the up and down
// chevrons of a drop-down, the magnifier of a search field, check boxes, radio buttons, sliders, progress and meter bars.
public sealed partial class Painter
{
    private bool Ios => _formTheme == FormTheme.Ios;

    // The system blue and the track grey, light and dark.
    private static PaintColor IosBlue(bool dark) => dark ? Rgb(0, 145, 255) : Rgb(0, 136, 255);

    private static PaintColor IosTrack(bool dark) => dark ? Rgb(43, 43, 46) : Rgb(228, 228, 229);

    private static PaintColor IosRing(bool dark) => dark ? Rgb(141, 141, 147) : Rgb(138, 138, 142);

    private static PaintColor WithAlpha(PaintColor c, float a) => new(c.R, c.G, c.B, c.A * a);

    // The color of an iOS control's filled parts: accent-color when the author set one, else the system blue; a disabled control is half faded.
    private static PaintColor IosAccent(in ComputedValues v, bool disabled)
    {
        PaintColor c;
        if (v.AccentColorAuto)
        {
            c = IosBlue(v.DarkScheme);
        }
        else
        {
            ColorValue a = v.AccentColor.Resolve(v.Color);
            c = new PaintColor(a.R, a.G, a.B, a.A);
        }

        return disabled ? WithAlpha(c, 0.5f) : c;
    }

    // Two chevrons (three dots for a multiple drop-down), 6 px wide and 2.4 px high with a 3 px gap, 8 px in from the end (the end being the left edge of a right-to-left drop-down), at an
    // 11 px font; they grow with the font (Safari draws them 14 px wide at 24 px).
    private void PaintIosSelectArrow(int f, in ComputedValues v, in RectF r, PaintColor cur)
    {
        bool rtl = v.Direction == DirectionKind.Rtl && v.WritingMode == WritingModeKind.HorizontalTb;
        float k = Math.Max(0.5f, (float)v.FontSize / 11f);
        float cx = rtl ? r.X + (8f * k) : r.X + r.Width - (8f * k), cy = r.Y + (r.Height / 2);
        PaintColor c = ToColor(v.Color, cur);
        if (v.ControlFraction >= 1)
        {
            // A multiple drop-down ends in three dots, not chevrons.
            float dot = 1.3f * k, gap = 1.9f * k;
            for (int i = -1; i <= 1; i++)
            {
                _list.FillRoundedRect(ControlId(f, 2 + (i + 1)), new RectF(cx + (i * (dot + gap)) - (dot / 2), cy - (dot / 2), dot, dot), CornerRadii.Uniform(dot / 2), c);
            }

            return;
        }

        FillPolyline3(ControlId(f, 2), cx - (3f * k), cy - (1.5f * k), cx, cy - (3.9f * k), cx + (3f * k), cy - (1.5f * k), 1.4f * k, c);
        FillPolyline3(ControlId(f, 3), cx - (3f * k), cy + (1.5f * k), cx, cy + (3.9f * k), cx + (3f * k), cy + (1.5f * k), 1.4f * k, c);
    }

    // A ring with a short handle, 5.5 px in from the start of the field.
    private void PaintIosMagnifier(int f, in ComputedValues v, in RectF r)
    {
        bool rtl = v.Direction == DirectionKind.Rtl && v.WritingMode == WritingModeKind.HorizontalTb;
        float cy = r.Y + (r.Height / 2) - 0.7f;
        float cx = rtl ? r.X + r.Width - 9.6f : r.X + 9.6f, dir = rtl ? -1f : 1f;
        PaintColor c = v.DarkScheme ? Rgb(255, 255, 255) : Rgb(76, 76, 76);
        var ring = new RectF(cx - 4.9f, cy - 4.9f, 9.8f, 9.8f);
        var side = new BorderSide(1.5f, BorderStyle.Solid, c);
        _list.DrawBorder(ControlId(f, 4), ring, CornerRadii.Uniform(4.9f), side, side, side, side);
        FillPolyline3(ControlId(f, 5), cx + (dir * 3.9f), cy + 3.9f, cx + (dir * 5.3f), cy + 5.3f, cx + (dir * 6.7f), cy + 6.7f, 1.8f, c);
    }

    // 16 px, a 1.5 px ring when off, the accent when on with a white tick, or a white bar when mixed.
    private void PaintIosCheckbox(int f, in ComputedValues v, in RectF outer, bool disabled)
    {
        float side16 = Math.Min(outer.Width, outer.Height);
        var r = new RectF(outer.X + ((outer.Width - side16) / 2), outer.Y + ((outer.Height - side16) / 2), side16, side16);
        float k = side16 / 16f;
        var radii = CornerRadii.Uniform(5f * k);
        if ((v.ControlState & (ControlStates.Checked | ControlStates.Indeterminate)) == 0)
        {
            PaintIosRing(f, r, radii, v.DarkScheme, disabled);
            return;
        }

        _list.FillRoundedRect(ControlId(f, 0), r, radii, IosAccent(in v, disabled));
        PaintColor mark = disabled ? Rgb(255, 255, 255, 0.7f) : Rgb(255, 255, 255);
        if ((v.ControlState & ControlStates.Indeterminate) != 0)
        {
            _list.FillRoundedRect(ControlId(f, 1), new RectF(r.X + (4.5f * k), r.Y + ((16f - 2.4f) / 2 * k), 7f * k, 2.4f * k), CornerRadii.Uniform(1.2f * k), mark);
            return;
        }

        FillPolyline3(ControlId(f, 1), r.X + (3.7f * k), r.Y + (8.2f * k), r.X + (6.6f * k), r.Y + (11.1f * k), r.X + (12.3f * k), r.Y + (4.9f * k), 1.8f * k, mark);
    }

    private void PaintIosRing(int f, in RectF r, CornerRadii radii, bool dark, bool disabled)
    {
        PaintColor ring = IosRing(dark);
        var side = new BorderSide(1.5f, BorderStyle.Solid, disabled ? WithAlpha(ring, 0.5f) : ring);
        _list.DrawBorder(ControlId(f, 1), r, radii, side, side, side, side);
    }

    private void PaintIosRadio(int f, in ComputedValues v, in RectF r, bool disabled)
    {
        float d = Math.Min(r.Width, r.Height);
        var box = new RectF(r.X + ((r.Width - d) / 2), r.Y + ((r.Height - d) / 2), d, d);
        var radii = CornerRadii.Uniform(d / 2);
        if ((v.ControlState & ControlStates.Checked) == 0)
        {
            PaintIosRing(f, box, radii, v.DarkScheme, disabled);
            return;
        }

        _list.FillRoundedRect(ControlId(f, 0), box, radii, IosAccent(in v, disabled));
        float dot = d * 5f / 16f;
        _list.FillRoundedRect(ControlId(f, 1), new RectF(box.X + ((d - dot) / 2), box.Y + ((d - dot) / 2), dot, dot), CornerRadii.Uniform(dot / 2), disabled ? Rgb(255, 255, 255, 0.7f) : Rgb(255, 255, 255));
    }

    // A 4 px track from 1 px in at each end, the accent up to the thumb's center; the thumb is a 24 px wide pill painted by PaintIosThumb.
    private void PaintIosRange(int f, in ComputedValues v, in RectF r, in RectF content, bool disabled, bool rtl)
    {
        float cy = r.Y + (r.Height / 2);
        float travel = Math.Max(0, content.Width - 24f);
        float t = (float)Math.Clamp(v.ControlFraction, 0, 1);
        float cx = content.X + 12f + (travel * (rtl ? 1f - t : t));
        var track = new RectF(r.X + 1f, cy - 2f, Math.Max(0, r.Width - 2f), 4f);
        // A disabled slider is a faint wash of the accent over a faint track.
        PaintColor accent = disabled ? WithAlpha(IosAccent(in v, false), 0.18f) : IosAccent(in v, false);
        var radii = CornerRadii.Uniform(2f);
        _list.FillRoundedRect(ControlId(f, 0), track, radii, disabled ? WithAlpha(IosTrack(v.DarkScheme), 0.5f) : IosTrack(v.DarkScheme));
        float fill = rtl ? track.X + track.Width - cx : cx - track.X;
        if (fill > 0)
        {
            // The end under the thumb is round as well, as Safari draws it.
            _list.FillRoundedRect(ControlId(f, 3), new RectF(rtl ? cx : track.X, track.Y, Math.Min(fill, track.Width), 4f), radii, accent);
        }

        if (!HasThumbPart(f))
        {
            PaintIosThumb(f, new RectF(cx - 12f, cy - 8f, 24f, 16f), v.DarkScheme, disabled);
        }
    }

    // White with a faint shadow; a disabled thumb is half faded (grey in the dark scheme).
    private void PaintIosThumb(int f, in RectF thumb, bool dark, bool disabled)
    {
        var radii = CornerRadii.Uniform(thumb.Height / 2);
        _list.FillRoundedRect(ControlId(f, 5), new RectF(thumb.X - 0.5f, thumb.Y, thumb.Width + 1f, thumb.Height + 1f), CornerRadii.Uniform((thumb.Height + 1f) / 2), Rgb(0, 0, 0, dark ? 0.35f : 0.12f));
        _list.FillRoundedRect(ControlId(f, 6), thumb, radii, disabled ? (dark ? Rgb(102, 102, 102) : Rgb(250, 250, 250)) : Rgb(255, 255, 255));
    }

    // An 8 px bar centered in the control, 1 px in at each end, the accent pill up to the value.
    private void PaintIosProgress(int f, in ComputedValues v, in RectF r)
    {
        float cy = r.Y + (r.Height / 2);
        var track = new RectF(r.X + 1f, cy - 4f, Math.Max(0, r.Width - 2f), 8f);
        if (track.IsEmpty)
        {
            return;
        }

        PaintColor accent = IosAccent(in v, false);
        _list.FillRoundedRect(ControlId(f, 0), track, CornerRadii.Uniform(4f), IosTrack(v.DarkScheme));
        if ((v.ControlState & ControlStates.Indeterminate) != 0)
        {
            _list.FillRoundedRect(ControlId(f, 2), new RectF(track.X + (track.Width * 0.25f), track.Y, track.Width * 0.25f, track.Height), CornerRadii.Uniform(4f), accent);
            return;
        }

        float w = track.Width * (float)Math.Clamp(v.ControlFraction, 0, 1);
        if (w > 0)
        {
            _list.FillRoundedRect(ControlId(f, 2), new RectF(track.X, track.Y, Math.Max(w, track.Height), track.Height), CornerRadii.Uniform(4f), accent);
        }
    }

    // A 14 px bar, 1 px in, green in the optimum region, yellow in the suboptimum one and red in the worst.
    private void PaintIosMeter(int f, in ComputedValues v, in RectF r)
    {
        bool dark = v.DarkScheme;
        float cy = r.Y + (r.Height / 2), h = Math.Min(14f, r.Height);
        var track = new RectF(r.X + 1f, cy - (h / 2), Math.Max(0, r.Width - 2f), h);
        if (track.IsEmpty)
        {
            return;
        }

        PaintColor c = (v.ControlState & ControlStates.MeterBad) != 0 ? (dark ? Rgb(255, 66, 69) : Rgb(255, 56, 60))
            : (v.ControlState & ControlStates.MeterSuboptimum) != 0 ? (dark ? Rgb(255, 214, 10) : Rgb(255, 204, 0))
            : (dark ? Rgb(48, 209, 88) : Rgb(52, 199, 89));
        _list.FillRoundedRect(ControlId(f, 0), track, CornerRadii.Uniform(h / 2), IosTrack(dark));
        float w = track.Width * (float)Math.Clamp(v.ControlFraction, 0, 1);
        if (w > 0)
        {
            _list.FillRoundedRect(ControlId(f, 2), new RectF(track.X, track.Y, Math.Max(w, h), h), CornerRadii.Uniform(h / 2), c);
        }
    }
}
