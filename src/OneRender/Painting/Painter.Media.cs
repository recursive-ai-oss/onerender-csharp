using OneRender.Interaction;
using OneRender.Layout;
using OneRender.Style;
using OneRender.Tree;

namespace OneRender.Painting;

// The built-in controls of video and audio (HTML §4.8.9, §4.8.10, rendering §15.4.1): painted from the element's state, not built from
// boxes, so a time tick damages only the controls. The look is measured from Chrome (docs/media.md): a scrim under the bar, 20 px
// Material-shaped icons, 14 px time text, a 4 px timeline with a 12 px thumb, a pill for audio.
public sealed partial class Painter
{
    private const int MediaItemKind = 60;

    private Forms.FormState? _form;

    private static PathBuffer[]? s_mediaIcons;

    private static readonly FontFamilyList s_controlFamily = new(["sans-serif"], [true]);

    private const int IconPlay = 0, IconPause = 1, IconVolume = 2, IconMuted = 3, IconFullscreen = 4, IconMore = 5;

    // The icon outlines are path data from Google's Material Icons (https://github.com/google/material-design-icons, Apache-2.0); see
    // THIRD-PARTY-NOTICES.md.
    private static readonly string[] IconPaths =
    [
        "M8 5v14l11-7z",
        "M6 19h4V5H6v14zm8-14v14h4V5h-4z",
        "M3 9v6h4l5 5V4L7 9H3zm13.5 3c0-1.77-1.02-3.29-2.5-4.03v8.05c1.48-.73 2.5-2.25 2.5-4.02zM14 3.23v2.06c2.89.86 5 3.54 5 6.71s-2.11 5.85-5 6.71v2.06c4.01-.91 7-4.49 7-8.77s-2.99-7.86-7-8.77z",
        "M16.5 12c0-1.77-1.02-3.29-2.5-4.03v2.21l2.45 2.45c.03-.2.05-.41.05-.63zm2.5 0c0 .94-.2 1.82-.54 2.64l1.51 1.51C20.63 14.91 21 13.5 21 12c0-4.28-2.99-7.86-7-8.77v2.06c2.89.86 5 3.54 5 6.71zM4.27 3L3 4.27 7.73 9H3v6h4l5 5v-6.73l4.25 4.25c-.67.52-1.42.93-2.25 1.18v2.06c1.38-.31 2.63-.95 3.69-1.81L19.73 21 21 19.73l-9-9L4.27 3zM12 4L9.91 6.09 12 8.18V4z",
        "M7 14H5v5h5v-2H7v-3zm-2-4h2V7h3V5H5v5zm12 7h-3v2h5v-5h-2v3zM14 5v2h3v3h2V5h-5z",
        "M12 8c1.1 0 2-.9 2-2s-.9-2-2-2-2 .9-2 2 .9 2 2 2zm0 2c-1.1 0-2 .9-2 2s.9 2 2 2 2-.9 2-2-.9-2-2-2zm0 6c-1.1 0-2 .9-2 2s.9 2 2 2 2-.9 2-2-.9-2-2-2z",
        // The overflow menu's entries: playback speed, picture in picture, and the check mark of the chosen rate.
        "M13.05 9.79L10 7.5v9l3.05-2.29L16 12zM11 4.07V2.05c-2.01.2-3.84 1-5.32 2.21L11 4.07zM5.69 7.1L4.26 5.68C3.05 7.16 2.25 8.99 2.05 11h2.02c.18-1.46.76-2.79 1.62-3.9zM4.07 13H2.05c.2 2.01 1 3.84 2.21 5.32l1.43-1.43c-.86-1.1-1.44-2.43-1.62-3.89zm1.61 6.74C7.16 20.95 8.99 21.75 11 21.95v-2.02c-1.46-.18-2.79-.76-3.9-1.62l-1.42 1.43zM22 12c0 5.16-3.92 9.42-8.95 9.95v-2.02C16.97 19.4 20 16.05 20 12s-3.03-7.4-6.95-7.93V2.05C18.08 2.58 22 6.84 22 12z",
        "M19 11h-8v6h8v-6zm4 8V4.98C23 3.88 22.1 3 21 3H3c-1.1 0-2 .88-2 1.98V19c0 1.1.9 2 2 2h18c1.1 0 2-.9 2-2zm-2 .02H3V4.97h18v14.05z",
        "M9 16.17L4.83 12l-1.42 1.41L9 19 21 7l-1.41-1.41z",
    ];

    private const int IconSpeed = 6, IconPip = 7, IconCheck = 8;

    // The scrim's opacity every 4 px up from the bottom of a video, measured from Chrome (an eased ramp, 111 px tall).
    private static readonly float[] ScrimAlpha =
    [
        1f, .992f, .984f, .969f, .953f, .93f, .898f, .859f, .82f, .773f, .727f, .672f, .609f, .555f, .492f, .43f, .375f, .312f, .258f, .211f, .164f, .125f, .094f, .062f, .039f, .023f, .016f, .008f, 0f,
    ];

    private static PathBuffer[] MediaIcons()
    {
        if (s_mediaIcons is { } have)
        {
            return have;
        }

        var made = new PathBuffer[IconPaths.Length];
        for (int i = 0; i < made.Length; i++)
        {
            made[i] = new PathBuffer();
            _ = PathDataParser.Parse(IconPaths[i], made[i], 0, 0, out _);
        }

        s_mediaIcons = made;
        return made;
    }

    private Interaction.HtmlMediaElement? MediaOf(Box box) =>
        _form is not null && _form.TryGetMedia(box.Node.SourceIndex, out Interaction.HtmlMediaElement m) ? m : null;

    private bool _audioRing;

    private bool HasMediaPoster(string? src) => !string.IsNullOrEmpty(src) && _images is not null && _images.TryGetImage(src, false, out _);

    // A video or an audio element: the content (poster or current frame), then the controls over it.
    private void PaintMediaBox(int f, Box box, in ComputedValues v, in BoxGeometry g)
    {
        StyledNode n = box.Node;
        bool audio = n.TagName.Equals("audio", StringComparison.Ordinal);
        bool controls = n.Tree is { } t && (t.MediaFlagsOf(n.Index) & 1) != 0;
        Interaction.HtmlMediaElement? m = MediaOf(box);
        RectF cr = g.Content;
        if (audio)
        {
            SyncTags(f, true);
            if (!cr.IsEmpty && controls)
            {
                if (v.HasOutline && v.OutlineAuto)
                {
                    // Chrome paints the focus ring of an audio element under its pill, so the pill's rounded ends cover the ring's inner row at the top and bottom.
                    _audioRing = true;
                    PaintOutline(f);
                    _audioRing = false;
                }

                PaintMediaControls(f, in v, cr, true, m, n.Tree?.MediaFlagsOf(n.Index) ?? 0);
            }

            return;
        }

        if (controls && !cr.IsEmpty && (m is null || !m.HasFrame) && n.Tree?.TryGetCanvasHandle(n.Index, out _) != true && !HasMediaPoster(n.ReplacedSource))
        {
            // Chrome shows an empty video with controls on a dark ground (nothing is letterboxed or transparent there).
            _list.FillRect(Id2(f, MediaItemKind, 0), cr, Rgb(51, 51, 51));
        }

        ImageHandle? frame = m?.FrameHandle;
        int fw = m?.VideoWidth ?? 0, fh = m?.VideoHeight ?? 0;
        PaintReplacedCore(f, box, in v, in g, frame, fw, fh);
        if (controls && !cr.IsEmpty)
        {
            PaintMediaControls(f, in v, cr, false, m, n.Tree?.MediaFlagsOf(n.Index) ?? 0);
        }
    }

    private void PaintMediaControls(int f, in ComputedValues v, RectF cr, bool audio, Interaction.HtmlMediaElement? m, int flags)
    {
        MediaOffer offer = m?.Offer() ?? MediaOffer.Of(null, default, !audio, flags & MediaOffer.ListMask);
        bool noFullscreen = !offer.Fullscreen && m is not { Fullscreen: true };
        double w = cr.Width, h = cr.Height;
        bool enabled = m is not null && m.ControlsEnabled;
        double duration = m?.Duration ?? double.NaN;
        bool known = double.IsFinite(duration) && duration >= 0;
        double position = m?.CurrentTime ?? 0;
        bool paused = m is null || m.Paused || m.Ended;
        bool muted = m is not null && (m.Muted || m.Volume == 0);
        double volume = m is null ? 1 : m.Muted ? 0 : m.Volume;
        int hover = m?.PartHover ?? -1, press = m?.PartPress ?? -1, focus = m?.PartFocus ?? -1;
        bool volumeShown = (hover is (int)MediaPart.Mute or (int)MediaPart.Volume || focus is (int)MediaPart.Mute or (int)MediaPart.Volume || press == (int)MediaPart.Volume);
        // An audio element with no resource has no duration, and Chrome 156 still labels it "0:00 / 0:00" where the box is wide enough to show a
        // duration for sure (a box under about 215 px shows or hides it from one load to the next, so it stays hidden there); a video shows none.
        bool noSource = m is null || string.IsNullOrEmpty(m.CurrentSrc) || m.NetworkState == Interaction.MediaNetworkState.NoSource;
        bool labelKnown = known || (audio && noSource && w >= 215);
        string cur = Interaction.HtmlMediaElement.FormatTime(position), dur = known ? Interaction.HtmlMediaElement.FormatTime(duration) : labelKnown ? "0:00" : string.Empty;
        MediaLayout l = MediaLayout.Compute(audio, w, h, labelKnown, cur, dur, volumeShown, offer.OverflowButton);
        // The audio pill is light with dark ink, or dark with light ink under a dark scheme; a video's bar is always dark under white ink.
        bool dark = v.DarkScheme;
        bool inkDark = audio && !dark;
        if (!audio)
        {
            bool visible = m is null || paused || m.PointerInside && !m.BarHidden || m.Focused || focus >= 0 || press >= 0 || m.ScrubbingDrag || m.Menu != MediaMenuKind.None;
            if (!visible)
            {
                return;
            }
        }

        float ox = cr.X, oy = cr.Y;
        int clipScopes = 0;
        if (_scopes < MaxScopes)
        {
            _list.PushClipRect(Id2(f, MediaItemKind, 1), cr);
            _scopes++;
            clipScopes = 1;
        }

        int id = 2;
        if (audio)
        {
            _list.FillRoundedRect(Id2(f, MediaItemKind, id++), cr, CornerRadii.Uniform((float)Math.Min(27, Math.Min(w, h) / 2)), dark ? Rgb(56, 56, 56) : Rgb(241, 243, 244));
        }
        else
        {
            double gh = Math.Min(MediaLayout.GradientHeight, h);
            var stops = new GradientStop[ScrimAlpha.Length];
            for (int i = 0; i < stops.Length; i++)
            {
                // Offset runs from the top of the scrim (alpha 0) to the bottom (alpha 1).
                int k = ScrimAlpha.Length - 1 - i;
                stops[i] = new GradientStop((float)(1.0 - Math.Min(k * 4.0, MediaLayout.GradientHeight) / MediaLayout.GradientHeight), new PaintColor(0, 0, 0, ScrimAlpha[k]));
            }

            stops[0] = new GradientStop(0f, new PaintColor(0, 0, 0, 0));
            float gy = (float)(oy + h - gh);
            // A box shorter than the scrim shows only the bottom of it, with the ramp unchanged (the top of a 80 px video is already dimmed in
            // Chrome 156); the gradient line keeps the full height and the fill is cut to the box.
            var scrim = _list.LinearGradient(ox, (float)(oy + h - MediaLayout.GradientHeight), ox, (float)(oy + h), stops);
            _list.FillRect(Id2(f, MediaItemKind, id++), new RectF(ox, gy, (float)w, (float)gh), scrim);
        }

        PaintColor ink = inkDark ? Rgb(0, 0, 0) : Rgb(255, 255, 255);
        float inkAlpha = enabled ? 1f : .3f;
        PaintColor icon = new(ink.R, ink.G, ink.B, inkAlpha);
        double circle = audio ? 32 : 36;

        void Button(MediaRect box, double cx, int which, int part)
        {
            bool on = hover == part && enabledOrAlways(part) || press == part || focus == part;
            if (audio && part == (int)MediaPart.Mute && l.VolumeShown && press != part && focus != part)
            {
                on = false;
            }

            if (on)
            {
                // The pill of the volume slider and the circle behind a hovered or focused button of a video's bar are the same translucent dark (fitted to
                // Chrome's pixels over the bar's gradient: (32, 32, 36) at .7), which is lighter than the bar at its darkest and darker where it is bright.
                // The mute button on the open pill adds hardly anything to it.
                PaintColor shade = audio ? new PaintColor(0, 0, 0, .054f)
                    : part == (int)MediaPart.Mute && l.VolumeShown ? new PaintColor(40 / 255f, 40 / 255f, 45 / 255f, .12f)
                    : new PaintColor(32 / 255f, 32 / 255f, 36 / 255f, .7f);
                _list.FillRoundedRect(Id2(f, MediaItemKind, id++), new RectF((float)(ox + cx - circle / 2), (float)(oy + l.Cy - circle / 2), (float)circle, (float)circle), CornerRadii.Uniform((float)(circle / 2)), shade);
            }

            // An audio element's overflow button is never dimmed, whatever its state (Chrome 156 draws it at full strength with no resource); a video's is.
            FillMediaIcon(f, ref id, which, ox + cx, oy + l.Cy, audio && part == (int)MediaPart.Overflow ? new PaintColor(ink.R, ink.G, ink.B, 1f) : noFullscreen && part == (int)MediaPart.Fullscreen ? new PaintColor(ink.R, ink.G, ink.B, .3f) : icon);
            if (focus == part)
            {
                // Chrome's audio controls ring a 28 by 30 box around a button that is not the play button (captures of each part).
                RectF ring = audio && part != (int)MediaPart.Play
                    ? new RectF((float)(ox + cx - 14), (float)(oy + l.Cy - 15), 28, 30)
                    : new RectF((float)(ox + box.X), (float)(oy + box.Y), (float)box.W, (float)box.H);
                if (audio)
                {
                    MediaFocusRing(f, ref id, ring, false);
                }
                else
                {
                    // Chrome 156: a video's ring surrounds the button inset by a pixel (46 by 46 of the 48 by 48 cell), and the row of buttons clips it,
                    // so only the sides show square and the top and bottom of the ring are cut off.
                    var band = new RectF((float)(ox + box.X - 8), (float)(oy + l.Cy - 24), (float)box.W + 16, 48);
                    _list.PushClipRect(Id2(f, MediaItemKind, id++), band);
                    MediaFocusRing(f, ref id, new RectF(ring.X + 1, ring.Y + 1, ring.Width - 2, ring.Height - 2), true);
                    _list.PopClip();
                }
            }
        }

        bool enabledOrAlways(int part) => enabled && !(noFullscreen && part is (int)MediaPart.Fullscreen) || part is (int)MediaPart.Overflow;

        if (l.HasPlay)
        {
            Button(l.Play, l.PlayCx, paused ? IconPlay : IconPause, (int)MediaPart.Play);
        }

        if (l.HasTime && _fonts is not null)
        {
            string text = l.HasDuration ? cur + (volumeShown && !audio ? " " : " / ") + dur : cur;
            PaintColor tc = inkDark ? new PaintColor(0, 0, 0, .87f) : new PaintColor(1, 1, 1, 1);
            // Chrome 156 lays a faint white glow under the light pill's time label (about 3 px wide, +1 to +2 levels over the pill's grey,
            // fitted to its pixels), which is why the pill's exact-grey pixel count falls short of a plain label's.
            PaintMediaText(f, in v, text, ox + (float)l.TimeX, oy + (float)l.TimeBaseline, tc, MediaLayout.TimeFontSize, inkDark ? new PaintColor(1, 1, 1, .4f) : default, 8f);
        }

        if (l.HasMute)
        {
            if (l.VolumeShown)
            {
                PaintColor pillShade = inkDark ? new PaintColor(0, 0, 0, .054f) : audio ? new PaintColor(0, 0, 0, .036f) : new PaintColor(32 / 255f, 32 / 255f, 36 / 255f, .7f);
                _list.FillRoundedRect(Id2(f, MediaItemKind, id++), new RectF((float)(ox + l.VolumePill.X), (float)(oy + l.VolumePill.Y), (float)l.VolumePill.W, (float)l.VolumePill.H), CornerRadii.Uniform((float)(l.VolumePill.H / 2)), pillShade);
                double len = l.VolTrackX1 - l.VolTrackX0;
                float ty = (float)(oy + l.Cy - MediaLayout.TrackHeight / 2);
                float tx = (float)(ox + l.VolTrackX0);
                PaintColor rest = inkDark ? new PaintColor(0, 0, 0, .655f * inkAlpha) : new PaintColor(1, 1, 1, (audio ? .628f : .69f) * inkAlpha);
                _list.FillRoundedRect(Id2(f, MediaItemKind, id++), new RectF(tx, ty, (float)len, 4), CornerRadii.Uniform(2), rest);
                if (hover == (int)MediaPart.Volume || press == (int)MediaPart.Volume || focus == (int)MediaPart.Volume)
                {
                    float cx = (float)(tx + 6 + (volume * (len - 12)));
                    _list.FillRoundedRect(Id2(f, MediaItemKind, id++), new RectF(cx - 6, (float)(oy + l.Cy - 6), 12, 12), CornerRadii.Uniform(6), inkDark ? new PaintColor(0, 0, 0, inkAlpha) : new PaintColor(1, 1, 1, inkAlpha));
                }

                if (focus == (int)MediaPart.Volume)
                {
                    MediaFocusRing(f, ref id, audio
                        ? new RectF((float)(ox + l.VolTrackX0 + 1), (float)(oy + l.Cy - 15), (float)(l.VolTrackX1 - l.VolTrackX0 - 2), 30)
                        : new RectF((float)(ox + l.VolumeHit.X), (float)(oy + l.VolumeHit.Y), (float)l.VolumeHit.W, (float)l.VolumeHit.H), !audio);
                }
            }

            Button(l.Mute, l.MuteCx, muted ? IconMuted : IconVolume, (int)MediaPart.Mute);
        }

        if (l.HasFullscreen)
        {
            Button(l.Fullscreen, l.FullscreenCx, IconFullscreen, (int)MediaPart.Fullscreen);
        }

        if (l.HasOverflow)
        {
            Button(l.Overflow, l.OverflowCx, IconMore, (int)MediaPart.Overflow);
        }

        if (l.HasTimeline)
        {
            double len = l.TrackX1 - l.TrackX0;
            if (len > 0)
            {
                double frac = known && duration > 0 ? Math.Clamp(position / duration, 0, 1) : 0;
                double inset = audio ? 0 : MediaLayout.ThumbSize / 2;
                double thumbX = l.TrackX0 + inset + (frac * (len - (2 * inset)));
                float ty = (float)(oy + l.TrackCy - MediaLayout.TrackHeight / 2);
                float tx = (float)(ox + l.TrackX0);
                PaintColor rest = inkDark ? new PaintColor(0, 0, 0, .635f) : new PaintColor(1, 1, 1, (audio ? .628f : .69f) * inkAlpha);
                PaintColor played = inkDark ? new PaintColor(0, 0, 0, .95f) : new PaintColor(1, 1, 1, (audio ? .95f : 1f) * inkAlpha);
                if (audio && !enabled)
                {
                    rest = inkDark ? new PaintColor(0, 0, 0, .2f) : new PaintColor(1, 1, 1, .25f);
                }

                _list.FillRoundedRect(Id2(f, MediaItemKind, id++), new RectF(tx, ty, (float)len, 4), CornerRadii.Uniform(2), rest);
                float fx = (float)(ox + thumbX - (audio ? 0 : 0.9));
                if (enabled && frac > 0 && fx > tx)
                {
                    _list.FillRoundedRect(Id2(f, MediaItemKind, id++), new RectF(tx, ty, Math.Min(fx - tx, (float)len), 4), CornerRadii.Uniform(2), played);
                }

                bool thumb = enabled && (hover == (int)MediaPart.Timeline || press == (int)MediaPart.Timeline || focus == (int)MediaPart.Timeline || (m?.ScrubbingDrag ?? false));
                if (thumb)
                {
                    PaintColor tcol = inkDark ? new PaintColor(0, 0, 0, 1) : new PaintColor(1, 1, 1, 1);
                    _list.FillRoundedRect(Id2(f, MediaItemKind, id++), new RectF((float)(ox + thumbX - 6), (float)(oy + l.TrackCy - 6), 12, 12), CornerRadii.Uniform(6), tcol);
                }

                if (focus == (int)MediaPart.Timeline)
                {
                    MediaFocusRing(f, ref id, audio ? new RectF((float)(ox + l.TrackX0 - 15), (float)(oy + l.TrackCy - 15), (float)(len + 30), 30) : new RectF(ox, (float)(oy + h - 30), (float)w, 14), !audio);
                }
            }
        }

        if (clipScopes != 0)
        {
            _list.PopClip();
            _scopes--;
        }

        if (m is { Menu: not MediaMenuKind.None })
        {
            PaintMediaMenu(f, in v, cr, audio, m, dark);
        }
    }

    // The overflow menu over the controls (not clipped to the element: the audio menu rises above its pill). Colors and sizes as measured on Chrome.
    private void PaintMediaMenu(int f, in ComputedValues v, RectF cr, bool audio, Interaction.HtmlMediaElement m, bool dark)
    {
        bool speed = m.Menu == MediaMenuKind.Speed;
        int rows = speed ? MediaMenuLayout.Rates.Length : m.MenuItems.Length;
        double rowH = speed ? MediaMenuLayout.SpeedRow : MediaMenuLayout.MainRow;
        MediaRect pr = MediaMenuLayout.Panel(audio, cr.Width, cr.Height, rows, rowH, cr.Y);
        var panel = new RectF((float)(cr.X + pr.X), (float)(cr.Y + pr.Y), (float)pr.W, (float)pr.H);
        PaintColor bg = dark ? Rgb(59, 59, 59) : Rgb(255, 255, 255);
        PaintColor hoverBg = dark ? Rgb(84, 84, 84) : Rgb(224, 224, 224);
        PaintColor ink = dark ? Rgb(232, 234, 237) : Rgb(32, 33, 36);
        PaintColor iconInk = dark ? Rgb(255, 255, 255) : Rgb(0, 0, 0);
        var radii = CornerRadii.Uniform(4);
        int id = 100;
        _list.DrawBoxShadow(Id2(f, MediaItemKind, id++), panel, radii, new PaintColor(0, 0, 0, .3f), 0, 2, 8, 0, false);
        _list.FillRoundedRect(Id2(f, MediaItemKind, id++), panel, radii, bg);
        _list.PushClipRoundedRect(Id2(f, MediaItemKind, id++), panel, radii);
        for (int i = 0; i < rows; i++)
        {
            float top = (float)(panel.Y + (i * rowH) - (speed ? m.MenuScroll : 0));
            if (top + rowH <= panel.Y || top >= panel.Y + panel.Height)
            {
                continue;
            }

            if (i == m.MenuHover)
            {
                _list.FillRect(Id2(f, MediaItemKind, id++), new RectF(panel.X, top, panel.Width, (float)rowH), hoverBg);
            }

            float cy = top + ((float)rowH / 2);
            if (speed)
            {
                double rate = MediaMenuLayout.Rates[i];
                PaintMediaText(f, in v, MediaMenuLayout.RateLabel(rate), panel.X + 58, cy + 3.6f, ink, 12);
                if (rate == m.PlaybackRate)
                {
                    FillMediaIconAt(f, ref id, IconCheck, panel.X + 151, cy - 9, 18, new PaintColor(66 / 255f, 133 / 255f, 244 / 255f, 1));
                }
            }
            else
            {
                bool isSpeed = m.MenuItems[i] == MediaMenuItem.PlaybackSpeed;
                // The audio menu is set tighter than the video's: a 20 px icon 12 px in, the text at 44.
                float isz = audio ? 20 : 24;
                FillMediaIconAt(f, ref id, isSpeed ? IconSpeed : IconPip, panel.X + (audio ? 12 : 16), cy - (isz / 2), isz, iconInk);
                PaintMediaText(f, in v, isSpeed ? "Playback speed" : "Picture in picture", panel.X + (audio ? 44 : 56), cy + 3.6f, ink, 12);
            }
        }

        _list.PopClip();
    }

    // An icon of the 24 by 24 set drawn with its box at (x, y) and the given size.
    private void FillMediaIconAt(int f, ref int id, int which, float x, float y, float size, PaintColor color)
    {
        PathBuffer src = MediaIcons()[which];
        ReadOnlySpan<float> c = src.Coords;
        float s = size / 24f;
        var scaled = new float[c.Length];
        for (int i = 0; i + 1 < c.Length; i += 2)
        {
            scaled[i] = x + (c[i] * s);
            scaled[i + 1] = y + (c[i + 1] * s);
        }

        _list.FillPath(Id2(f, MediaItemKind, id++), src.Verbs, scaled, color, FillRule.NonZero);
    }

    // A 24 by 24 icon scaled to Chrome's 20 px, centred on (cx, cy).
    private void FillMediaIcon(int f, ref int id, int which, double cx, double cy, PaintColor color)
    {
        PathBuffer src = MediaIcons()[which];
        ReadOnlySpan<float> c = src.Coords;
        float s = (float)(MediaLayout.IconSize / 24.0);
        float x0 = (float)cx - 10f, y0 = (float)cy - 10f;
        var scaled = new float[c.Length];
        for (int i = 0; i + 1 < c.Length; i += 2)
        {
            scaled[i] = x0 + (c[i] * s);
            scaled[i + 1] = y0 + (c[i + 1] * s);
        }

        _list.FillPath(Id2(f, MediaItemKind, id++), src.Verbs, scaled, color, FillRule.NonZero);
    }

    // Chrome's `outline: auto` ring around a part: 2 px dark just outside the box, then 1 px white outside that (the same on the dark bar and the pill).
    private void MediaFocusRing(int f, ref int id, RectF box, bool dark)
    {
        // `dark` is a video's bar, whose ring has square corners; the audio pill's is rounded.
        PaintColor inner = Rgb(16, 16, 16);
        PaintColor outer = Rgb(255, 255, 255);
        float r = dark ? -2 : 4;
        var ring = new RectF(box.X - 2, box.Y - 2, box.Width + 4, box.Height + 4);
        var side = new BorderSide(2, BorderStyle.Solid, inner);
        _list.DrawBorder(Id2(f, MediaItemKind, id++), ring, CornerRadii.Uniform(Math.Max(0, r + 2)), side, side, side, side);
        var rim = new RectF(ring.X - 1, ring.Y - 1, ring.Width + 2, ring.Height + 2);
        var oside = new BorderSide(1, BorderStyle.Solid, outer);
        _list.DrawBorder(Id2(f, MediaItemKind, id++), rim, CornerRadii.Uniform(Math.Max(0, r + 3)), oside, oside, oside, oside);
    }

    private void PaintMediaText(int f, in ComputedValues host, string text, float x, float baseline, PaintColor color, double size = MediaLayout.TimeFontSize, PaintColor shadow = default, float shadowBlur = 0f)
    {
        ComputedValues t = host;
        // Chrome sets the controls in the system's sans face whatever the page's font is.
        t.FontFamily = s_controlFamily;
        t.FontSize = size;
        t.FontWeight = 400;
        t.FontStyle = FontStyleKind.Normal;
        t.LetterSpacing = Length.FromPx(0);
        t.WordSpacing = Length.FromPx(0);
        t.ListStylePosition = ListStylePositionKind.Inside;
        if (shadow.A > 0f)
        {
            DrawMarkerText(f, in t, string.Empty, new RectF(x, baseline - (float)size, 400, (float)size), baseline, shadow, text, shadowBlur);
        }

        DrawMarkerText(f, in t, string.Empty, new RectF(x, baseline - (float)size, 400, (float)size), baseline, color, text);
    }
}
