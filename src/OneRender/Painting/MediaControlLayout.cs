using OneRender.Interaction;
using RecursiveAI.OneHtml;

namespace OneRender.Painting;

/// <summary>The parts of the built-in media controls, in the order the keyboard visits them.</summary>
internal enum MediaPart : sbyte
{
    None = -1,
    Play = 0,
    Volume = 1,
    Mute = 2,
    Fullscreen = 3,
    Overflow = 4,
    Timeline = 5,
}

internal readonly record struct MediaRect(double X, double Y, double W, double H)
{
    public double Right => X + W;

    public double Bottom => Y + H;

    public bool Contains(double x, double y) => x >= X && x < X + W && y >= Y && y < Y + H;
}

/// <summary>
/// Where the parts of the built-in controls of a <c>video</c> or <c>audio</c> sit in the element's content box (origin at its top left, CSS px).
/// The painter draws from it and the page hit-tests with it, so what a person sees is what a click lands on. Measured on Chrome's controls
/// (a 20 px icon in a 48 px button for video, 32 px for audio; parts drop out as the box narrows).
/// </summary>
internal struct MediaLayout
{
    public bool Audio;
    public double W, H;
    public bool HasPlay, HasMute, HasFullscreen, HasOverflow, HasTime, HasDuration, HasTimeline;

    // Button boxes (hit areas) and their icon centres.
    public MediaRect Play, Mute, Fullscreen, Overflow;
    public double PlayCx, MuteCx, FullscreenCx, OverflowCx, Cy;

    // The time text: left edge, baseline and whether it is the long "0:03 / 0:10" form; its estimated end.
    public double TimeX, TimeBaseline, TimeEnd;

    // The timeline: track ends (x), centre line (y), hit area.
    public double TrackX0, TrackX1, TrackCy;
    public MediaRect TimelineHit;

    // The volume slider that opens beside the mute button: the pill behind it, its track ends and hit area.
    public bool VolumeShown;
    public MediaRect VolumePill, VolumeHit;
    public double VolTrackX0, VolTrackX1;

    public const double IconSize = 20;
    public const double TrackHeight = 4;
    public const double ThumbSize = 12;
    public const double TimeFontSize = 14;
    public const double GradientHeight = 111;

    // Advance widths of Chrome's time text at 14 px (a tabular-digit sans): enough to place the timeline without shaping.
    public static double TextAdvance(string text)
    {
        double w = 0;
        foreach (char c in text)
        {
            w += c is >= '0' and <= '9' ? 7.78 : 3.89;
        }

        return w;
    }

    public static MediaLayout Compute(bool audio, double w, double h, bool durationKnown, string current, string duration, bool volumeShown, bool overflow)
    {
        var l = new MediaLayout { Audio = audio, W = w, H = h };
        if (audio)
        {
            l.Cy = h / 2;
            l.HasOverflow = overflow && w >= 160;
            l.HasPlay = w >= 50;
            l.HasTimeline = w >= 100;
            l.HasMute = w >= 130;
            l.HasTime = w >= 150;
            l.HasDuration = w >= 180 && durationKnown;
            double b = 32;
            l.PlayCx = 26;
            l.MuteCx = w - (overflow ? 58 : 26);
            l.OverflowCx = w - 26;
            l.Play = new MediaRect(l.PlayCx - b / 2, l.Cy - b / 2, b, b);
            l.Mute = new MediaRect(l.MuteCx - b / 2, l.Cy - b / 2, b, b);
            l.Overflow = new MediaRect(l.OverflowCx - b / 2, l.Cy - b / 2, b, b);
            l.TimeX = 47;
            l.TimeBaseline = l.Cy + 5.25;
            l.TimeEnd = l.TimeX + TextAdvance(l.HasDuration ? current + " / " + duration : current);
            l.TrackX0 = l.HasTime ? l.TimeEnd + 16 : 50;
            double rightGroup = l.HasMute ? l.Mute.X : l.HasOverflow ? l.Overflow.X : w - 16;
            l.TrackX1 = Math.Max(l.TrackX0, rightGroup - 16);
            l.TrackCy = l.Cy;
            l.VolumeShown = volumeShown && l.HasMute;
            if (l.VolumeShown)
            {
                // The open slider takes the room: the timeline stops 16 px before it.
                l.TrackX1 = Math.Max(l.TrackX0, l.MuteCx - 84 - 16);
                l.VolumePill = new MediaRect(l.MuteCx - 84, l.Cy - 16, 100, 32);
                l.VolTrackX0 = l.MuteCx - 67;
                l.VolTrackX1 = l.MuteCx - 17;
                l.VolumeHit = new MediaRect(l.MuteCx - 84, l.Cy - 16, 68, 32);
            }

            l.TimelineHit = new MediaRect(l.TrackX0 - 6, l.Cy - 12, l.TrackX1 - l.TrackX0 + 12, 24);

            return l;
        }

        l.Cy = h - 48;
        l.HasPlay = w >= 130;
        l.HasMute = w >= 170;
        l.HasFullscreen = w >= 200;
        l.HasTime = w >= 240;
        l.HasDuration = w >= 290 && durationKnown;
        l.HasOverflow = overflow;
        l.HasTimeline = true;
        l.VolumeShown = volumeShown && l.HasMute;
        // Chrome's flex row pushes the buttons right while the volume slider is open; the slider and the buttons overflow the box then.
        double shift = l.VolumeShown ? 19 : 0;
        const double bw = 48;
        l.PlayCx = 24;
        double gone = overflow ? 0 : bw;
        l.MuteCx = w - 120 + gone + shift;
        l.FullscreenCx = w - 72 + gone + shift;
        l.OverflowCx = w - 24 + shift;
        l.Play = new MediaRect(0, l.Cy - bw / 2, bw, bw);
        l.Mute = new MediaRect(l.MuteCx - bw / 2, l.Cy - bw / 2, bw, bw);
        l.Fullscreen = new MediaRect(l.FullscreenCx - bw / 2, l.Cy - bw / 2, bw, bw);
        l.Overflow = new MediaRect(l.OverflowCx - bw / 2, l.Cy - bw / 2, bw, bw);
        l.TimeX = 48;
        l.TimeBaseline = h - 43;
        l.TimeEnd = l.TimeX + TextAdvance(l.HasDuration ? current + " / " + duration : current);
        l.TrackX0 = 16;
        l.TrackX1 = w - 16;
        l.TrackCy = h - 22;
        l.TimelineHit = new MediaRect(0, h - 24, w, 24);
        if (l.VolumeShown)
        {
            l.VolumePill = new MediaRect(l.MuteCx - 91, l.Cy - 18, 111, 36);
            l.VolTrackX0 = l.MuteCx - 76;
            l.VolTrackX1 = l.MuteCx - 24;
            l.VolumeHit = new MediaRect(l.MuteCx - 91, l.Cy - 18, 67, 36);
        }

        return l;
    }

    /// <summary>Whether the controls take a press at a point in the content box: anywhere on audio, on a video from the button row down.</summary>
    public readonly bool Covers(double x, double y) => x >= 0 && x < W && y < H && y >= (Audio ? 0 : Play.Y);

    /// <summary>The part under a point in the content box, or <see cref="MediaPart.None"/>.</summary>
    public readonly MediaPart HitTest(double x, double y)
    {
        if (HasPlay && Play.Contains(x, y))
        {
            return MediaPart.Play;
        }

        if (HasMute && Mute.Contains(x, y))
        {
            return MediaPart.Mute;
        }

        if (VolumeShown && VolumePill.Contains(x, y))
        {
            return MediaPart.Volume;
        }

        if (HasFullscreen && Fullscreen.Contains(x, y))
        {
            return MediaPart.Fullscreen;
        }

        if (HasOverflow && Overflow.Contains(x, y))
        {
            return MediaPart.Overflow;
        }

        if (HasTimeline && TimelineHit.Contains(x, y))
        {
            return MediaPart.Timeline;
        }

        return MediaPart.None;
    }

    /// <summary>The media time a pointer at <paramref name="x"/> on the timeline stands for.</summary>
    public readonly double TimelineValue(double x, double duration)
    {
        double lo = TrackX0 + (Audio ? 0 : ThumbSize / 2), hi = TrackX1 - (Audio ? 0 : ThumbSize / 2);
        double f = hi > lo ? Math.Clamp((x - lo) / (hi - lo), 0, 1) : 0;
        return double.IsFinite(duration) ? f * duration : 0;
    }

    /// <summary>The volume a pointer at <paramref name="x"/> on the volume slider stands for.</summary>
    public readonly double VolumeValue(double x) => VolTrackX1 > VolTrackX0 ? Math.Clamp((x - VolTrackX0) / (VolTrackX1 - VolTrackX0), 0, 1) : 0;

    /// <summary>The visible parts in keyboard order, so Tab can step through them.</summary>
    public readonly int PartCount => (HasPlay ? 1 : 0) + (HasMute ? 2 : 0) + (HasFullscreen ? 1 : 0) + (HasOverflow ? 1 : 0) + (HasTimeline ? 1 : 0);

    public readonly bool Has(MediaPart p) => p switch
    {
        MediaPart.Play => HasPlay,
        MediaPart.Volume => HasMute,
        MediaPart.Mute => HasMute,
        MediaPart.Fullscreen => HasFullscreen,
        MediaPart.Overflow => HasOverflow,
        MediaPart.Timeline => HasTimeline,
        _ => false,
    };
}

/// <summary>
/// What one element's controls offer: what the host can do (<see cref="IMediaHost.FeaturesFor"/>) less what the <c>controlslist</c> attribute
/// rules out (<c>nodownload</c>, <c>nofullscreen</c>, <c>noplaybackrate</c>; the attribute as browsers that support it read it).
/// </summary>
/// <param name="Menu">The features the overflow menu offers.</param>
/// <param name="OverflowButton">Whether the overflow button shows.</param>
/// <param name="Fullscreen">Whether the full-screen button is enabled.</param>
internal readonly record struct MediaOffer(MediaHostFeatures Menu, bool OverflowButton, bool Fullscreen)
{
    // Bits of the styled tree's media flags, above the two for controls and audio.
    public const int NoFullscreen = 4, NoPlaybackRate = 8, NoDownload = 16, ListMask = NoFullscreen | NoPlaybackRate | NoDownload;

    public static int ControlsList(string? value)
    {
        int list = 0;
        ReadOnlySpan<char> rest = value;
        while (!rest.IsEmpty)
        {
            int end = rest.IndexOfAny(" \t\n\f\r");
            ReadOnlySpan<char> token = end < 0 ? rest : rest[..end];
            rest = end < 0 ? default : rest[(end + 1)..];
            list |= token is "nofullscreen" ? NoFullscreen : token is "noplaybackrate" ? NoPlaybackRate : token is "nodownload" ? NoDownload : 0;
        }

        return list;
    }

    public static MediaOffer Of(IMediaHost? host, Node element, bool video, int list)
    {
        // With no host the controls are drawn as for the default one; its menu has nothing to act on.
        MediaHostFeatures can = host is null || element.IsNull ? MediaHostFeatures.PlaybackRate | MediaHostFeatures.Fullscreen : host.FeaturesFor(element);
        bool narrowed = host is not null && !element.IsNull && (can & ~MediaHostFeatures.Fullscreen) != (host.Features & ~MediaHostFeatures.Fullscreen);
        MediaHostFeatures menu = can & (video ? MediaHostFeatures.PlaybackRate | MediaHostFeatures.PictureInPicture : MediaHostFeatures.PlaybackRate);
        if ((list & NoPlaybackRate) != 0)
        {
            menu &= ~MediaHostFeatures.PlaybackRate;
        }

        // A button whose menu the element's own attribute or the host's answer for it emptied goes; a host that offers nothing anywhere keeps it.
        bool button = menu != MediaHostFeatures.None || !(narrowed || (list & (NoPlaybackRate | NoDownload)) != 0);
        return new MediaOffer(host is null ? MediaHostFeatures.None : menu, button, (list & NoFullscreen) == 0 && (can & MediaHostFeatures.Fullscreen) != 0);
    }
}

/// <summary>Which menu of the overflow button is showing.</summary>
internal enum MediaMenuKind : byte
{
    None,
    Main,
    Speed,
}

/// <summary>An entry of the overflow menu.</summary>
internal enum MediaMenuItem : byte
{
    PlaybackSpeed,
    PictureInPicture,
}

/// <summary>
/// Where the overflow menu of a <c>video</c> or <c>audio</c> sits in the element's content box (origin at its top left, CSS px), measured on
/// Chrome's: a 200 px panel above the bar, 4 px in from the right edge of a video and 14 px for audio, rows of 46 px (48 px in the speed list).
/// </summary>
internal static class MediaMenuLayout
{
    public const double Width = 200;
    public const double MainRow = 46;
    public const double SpeedRow = 48;

    /// <summary>The tallest an audio element's menu panel gets; Chrome's playback speed list is 250 px with its eight rates scrolling inside.</summary>
    public const double AudioMaxHeight = 250;

    /// <summary>The playback rates of the speed list, top to bottom.</summary>
    public static readonly double[] Rates = [0.25, 0.5, 0.75, 1, 1.25, 1.5, 1.75, 2];

    public static string RateLabel(double rate) => rate == 1 ? "Normal" : rate.ToString("0.##", System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>
    /// The panel for <paramref name="rows"/> rows. A video's list rises above the element as far as it needs (Chrome draws it over the page, not
    /// inside the video) but never past the top of the page, where it is cut and scrolls. An audio panel ends 15 px above the bottom of its pill and
    /// is at most <see cref="AudioMaxHeight"/> tall, whatever the room above (measured on Chrome's, which lets it rise past the page top); a longer list scrolls.
    /// </summary>
    public static MediaRect Panel(bool audio, double w, double h, int rows, double rowHeight, double spaceAbove = double.PositiveInfinity)
    {
        double right = audio ? w - 14 : w - 4;
        double bottom = audio ? h - 15 : h - 28;
        double top = audio ? bottom - Math.Min(rows * rowHeight, AudioMaxHeight) : Math.Max(-Math.Max(0, spaceAbove), bottom - (rows * rowHeight));
        return new MediaRect(right - Width, top, Width, bottom - top);
    }

    /// <summary>
    /// The scroll offset a list opens with, as near as the list allows (measured on Chrome's speed lists): a video's has the chosen row at the top of the
    /// panel, an audio element's has it centred.
    /// </summary>
    public static double OpeningScroll(MediaRect panel, int rows, double rowHeight, int row, bool centred = false) =>
        Math.Clamp((row * rowHeight) - (centred ? (panel.H - rowHeight) / 2 : 0), 0, Math.Max(0, (rows * rowHeight) - panel.H));

    /// <summary>The scroll offset that keeps row <paramref name="row"/> in view, given the current one.</summary>
    public static double ScrollTo(MediaRect panel, int rows, double rowHeight, int row, double current)
    {
        double max = Math.Max(0, (rows * rowHeight) - panel.H);
        double top = row * rowHeight, bottom = top + rowHeight;
        if (top < current)
        {
            current = top;
        }
        else if (bottom > current + panel.H)
        {
            current = bottom - panel.H;
        }

        return Math.Clamp(current, 0, max);
    }
}
