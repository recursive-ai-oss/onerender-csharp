using System.IO;
using System.Linq;
using OneRender.Image;
using OneRender.Interaction;
using OneRender.Painting;
using RecursiveAI.OneHtml;
using Xunit;

namespace OneRender.Tests;

/// <summary>The overflow menu of the built-in media controls: what it offers, how it opens and closes, and what picking an entry does.</summary>
public class MediaMenuTests
{
    private sealed class Player(MediaPlayerRequest request, List<string> log) : IMediaPlayer
    {
        public MediaSink Sink => request.Sink;

        public void Play() => log.Add("play");

        public void Pause() => log.Add("pause");

        public void Seek(double seconds) { }

        public void SetVolume(double volume) { }

        public void SetMuted(bool muted) { }

        public void SetPlaybackRate(double rate) => log.Add("rate " + rate);

        public void Dispose() { }
    }

    private sealed class Host(MediaHostFeatures features) : IMediaHost
    {
        public readonly List<string> Log = [];

        public MediaSink? Sink;

        public MediaHostFeatures Features => features;

        public MediaCanPlay CanPlayType(string type) => MediaCanPlay.Probably;

        public IMediaPlayer? Open(MediaPlayerRequest request)
        {
            Sink = request.Sink;
            return new Player(request, Log);
        }

        public bool SetPictureInPicture(Node element, bool enter)
        {
            Log.Add("pip " + enter);
            return true;
        }
    }

    private static (InteractivePage P, Host H, HtmlMediaElement M) Make(MediaHostFeatures features, string tag = "video", string size = "width=300 height=168")
    {
        var host = new Host(features);
        string html = "<!DOCTYPE html><html><body style='margin:0'><" + tag + " id=v src=a.mp4 controls " + size + "></" + tag + "></body></html>";
        InteractivePage p = InteractivePage.Create(html, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 300, Images = new ImageStore(_ => null), Scrollbars = OneRender.Layout.ScrollbarMode.Hidden });
        p.MediaHost = host;
        HtmlMediaElement m = p.GetMedia(Ix.Id(p, "v"))!;
        host.Sink!.Metadata(10, 320, 180);
        host.Sink.Ready(MediaReadyState.EnoughData);
        return (p, host, m);
    }

    private static void Click(InteractivePage p, double x, double y)
    {
        p.HandlePointer(Ix.Move(x, y, 1));
        p.HandlePointer(Ix.Down(x, y, 2));
        p.HandlePointer(Ix.Up(x, y, 3));
    }

    private static (double X, double Y) MoreButton(InteractivePage p)
    {
        Layout.Rect r = p.GetMediaControls(Ix.Id(p, "v")).Single(c => c.Kind == MediaControlKind.MoreOptions).Bounds;
        return (r.X + (r.Width / 2), r.Y + (r.Height / 2));
    }

    // The centre of a row of the main menu of the 300 by 168 video at the page origin.
    private static (double X, double Y) MainRow(int row) =>
        (MediaMenuLayout.Panel(false, 300, 168, 2, MediaMenuLayout.MainRow).X + 50, MediaMenuLayout.Panel(false, 300, 168, 2, MediaMenuLayout.MainRow).Y + ((row + 0.5) * MediaMenuLayout.MainRow));

    [Fact]
    public void TheOverflowButtonOpensAMenuOfWhatTheHostCanDo()
    {
        (InteractivePage p, _, HtmlMediaElement m) = Make(MediaHostFeatures.PlaybackRate | MediaHostFeatures.PictureInPicture);
        (double x, double y) = MoreButton(p);
        Click(p, x, y);
        Assert.Equal(MediaMenuKind.Main, m.Menu);
        Assert.Equal([MediaMenuItem.PlaybackSpeed, MediaMenuItem.PictureInPicture], m.MenuItems);
        Click(p, x, y); // the button again closes it
        Assert.Equal(MediaMenuKind.None, m.Menu);
    }

    [Fact]
    public void ARowTheHostCannotServeIsNotOfferedAndWithoutAnyTheButtonDoesNothing()
    {
        (InteractivePage p, _, HtmlMediaElement m) = Make(MediaHostFeatures.PlaybackRate);
        (double x, double y) = MoreButton(p);
        Click(p, x, y);
        Assert.Equal([MediaMenuItem.PlaybackSpeed], m.MenuItems);

        (InteractivePage p2, _, HtmlMediaElement m2) = Make(MediaHostFeatures.None);
        (double x2, double y2) = MoreButton(p2);
        Click(p2, x2, y2);
        Assert.Equal(MediaMenuKind.None, m2.Menu);

        // Picture in picture is for video: an audio element with a capable host still has only the speed.
        (InteractivePage p3, _, HtmlMediaElement m3) = Make(MediaHostFeatures.PlaybackRate | MediaHostFeatures.PictureInPicture, "audio", "");
        (double x3, double y3) = MoreButton(p3);
        Click(p3, x3, y3);
        Assert.Equal([MediaMenuItem.PlaybackSpeed], m3.MenuItems);
    }

    [Fact]
    public void PickingPlaybackSpeedThenARateSetsTheRateAndClosesTheMenu()
    {
        (InteractivePage p, Host host, HtmlMediaElement m) = Make(MediaHostFeatures.PlaybackRate | MediaHostFeatures.PictureInPicture);
        (double x, double y) = MoreButton(p);
        Click(p, x, y);
        (double rx, double ry) = MainRow(0);
        Click(p, rx, ry);
        Assert.Equal(MediaMenuKind.Speed, m.Menu);
        // The list opens with the current rate (Normal) as its first visible row, as Chrome's does; the row at this height is the one after it.
        Click(p, rx, 60);
        Assert.Equal(1.25, m.PlaybackRate);
        Assert.Contains("rate 1.25", host.Log);
        Assert.Equal(MediaMenuKind.None, m.Menu);
        Assert.True(m.Paused); // a click on a menu row is not a click on the picture
    }

    [Fact]
    public void TheSpeedListOfAVideoRisesAboveTheElementAndItsRowsTakeThePointer()
    {
        var host = new Host(MediaHostFeatures.PlaybackRate);
        const string html = "<!DOCTYPE html><html><body style='margin:0'><div style='height:420px'></div><video id=v src=a.mp4 controls width=300 height=168></video></body></html>";
        InteractivePage p = InteractivePage.Create(html, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 700, Images = new ImageStore(_ => null), Scrollbars = OneRender.Layout.ScrollbarMode.Hidden });
        p.MediaHost = host;
        HtmlMediaElement m = p.GetMedia(Ix.Id(p, "v"))!;
        host.Sink!.Metadata(10, 320, 180);
        host.Sink.Ready(MediaReadyState.EnoughData);
        (double x, double y) = MoreButton(p);
        Click(p, x, y);
        double top = 420;
        MediaRect row = MediaMenuLayout.Panel(false, 300, 168, 1, MediaMenuLayout.MainRow);
        Click(p, row.X + 50, top + row.Y + 20);
        Assert.Equal(MediaMenuKind.Speed, m.Menu);

        // Eight rows of 48 px end 28 px above the bottom of the video, so the list starts 244 px above its top: over the spacer, outside the element.
        MediaRect list = MediaMenuLayout.Panel(false, 300, 168, MediaMenuLayout.Rates.Length, MediaMenuLayout.SpeedRow);
        Assert.True(list.Y < -200);
        Click(p, list.X + 50, top + list.Y + 24);
        Assert.Equal(0.25, m.PlaybackRate);
        Assert.Equal(MediaMenuKind.None, m.Menu);
        Assert.True(m.Paused);
    }

    // Chrome 156, a video 10 px from the top of the page: the list is cut by the page and opens with the current rate ("Normal", the fourth row)
    // as its first visible row, not merely in view at the bottom.
    [Fact]
    public void ASpeedListCutByThePageTopOpensWithTheCurrentRateAtItsTop()
    {
        var host = new Host(MediaHostFeatures.PlaybackRate);
        const string html = "<!DOCTYPE html><html><body style='margin:0'><video id=v src=a.mp4 controls width=300 height=168 style='position:absolute;left:10px;top:10px'></video></body></html>";
        InteractivePage p = InteractivePage.Create(html, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 330, ViewportHeight = 270, Images = new ImageStore(_ => null), Scrollbars = OneRender.Layout.ScrollbarMode.Hidden });
        p.MediaHost = host;
        HtmlMediaElement m = p.GetMedia(Ix.Id(p, "v"))!;
        host.Sink!.Metadata(10, 320, 180);
        host.Sink.Ready(MediaReadyState.EnoughData);
        (double x, double y) = MoreButton(p);
        Click(p, x, y);
        MediaRect row = MediaMenuLayout.Panel(false, 300, 168, 1, MediaMenuLayout.MainRow);
        Click(p, 10 + row.X + 50, 10 + row.Y + 20);
        Assert.Equal(MediaMenuKind.Speed, m.Menu);
        Assert.Equal(3 * MediaMenuLayout.SpeedRow, m.MenuScroll);
    }

    [Fact]
    public void PictureInPictureAsksTheHost()
    {
        (InteractivePage p, Host host, HtmlMediaElement m) = Make(MediaHostFeatures.PlaybackRate | MediaHostFeatures.PictureInPicture);
        (double x, double y) = MoreButton(p);
        Click(p, x, y);
        (double rx, double ry) = MainRow(1);
        Click(p, rx, ry);
        Assert.Contains("pip True", host.Log);
        Assert.Equal(MediaMenuKind.None, m.Menu);
    }

    [Fact]
    public void APressOnThePictureClosesTheMenuAndIsStillAClick()
    {
        (InteractivePage p, _, HtmlMediaElement m) = Make(MediaHostFeatures.PlaybackRate);
        (double x, double y) = MoreButton(p);
        Click(p, x, y);
        Assert.Equal(MediaMenuKind.Main, m.Menu);
        var clicks = 0;
        p.Events.AddEventListener(EventTarget.Of(Ix.Id(p, "v")), "click", _ => clicks++);
        Click(p, 20, 20);
        Assert.Equal(MediaMenuKind.None, m.Menu);
        Assert.Equal(1, clicks);
        Assert.False(m.Paused);
    }

    [Theory]
    [InlineData("a")]
    [InlineData("o")]
    public void APressBesideAnOpenMenuReachesTheLinkAroundTheVideoOrTheButtonElsewhere(string id)
    {
        var host = new Host(MediaHostFeatures.PlaybackRate);
        InteractivePage p = InteractivePage.Create(
            "<!DOCTYPE html><body style=margin:0><a id=a href=#x><video id=v src=a.mp4 controls width=300 height=168></video></a><button id=o style=position:absolute;left:320px;top:0;width:60px;height:40px>o</button>",
            new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 300, Images = new ImageStore(_ => null), Scrollbars = OneRender.Layout.ScrollbarMode.Hidden });
        p.MediaHost = host;
        HtmlMediaElement m = p.GetMedia(Ix.Id(p, "v"))!;
        host.Sink!.Metadata(10, 320, 180);
        host.Sink.Ready(MediaReadyState.EnoughData);
        var clicks = 0;
        p.Events.AddEventListener(EventTarget.Of(Ix.Id(p, id)), "click", e => { clicks++; e.PreventDefault(); });
        (double x, double y) = MoreButton(p);
        Click(p, x, y);
        Assert.Equal(MediaMenuKind.Main, m.Menu);
        Assert.Equal(0, clicks);
        Click(p, id == "a" ? 20 : 350, 20);
        Assert.Equal(MediaMenuKind.None, m.Menu);
        Assert.Equal(1, clicks);
    }

    [Fact]
    public void TheKeyboardOpensWalksPicksAndEscapeCloses()
    {
        (InteractivePage p, Host host, HtmlMediaElement m) = Make(MediaHostFeatures.PlaybackRate);
        p.Focus(Ix.Id(p, "v"));
        void Key(string k)
        {
            p.HandleKey(Ix.Key(k, true));
            p.HandleKey(Ix.Key(k, false));
        }

        // Tab to the overflow button: play, volume (mute), full screen, overflow.
        int guard = 0;
        while (p.GetMediaControls(Ix.Id(p, "v")).Single(c => c.Kind == MediaControlKind.MoreOptions).Focused is false && guard++ < 8)
        {
            Key("Tab");
        }

        Key("Enter");
        Assert.Equal(MediaMenuKind.Main, m.Menu);
        Key("Escape");
        Assert.Equal(MediaMenuKind.None, m.Menu);

        Key("Enter");
        Key("Enter"); // the first row: playback speed
        Assert.Equal(MediaMenuKind.Speed, m.Menu);
        Key("ArrowUp");
        Key("Enter"); // Normal is the current rate; one up is 0.75
        Assert.Equal(0.75, m.PlaybackRate);
        Assert.Contains("rate 0.75", host.Log);
    }

    // Chrome 156, an audio element 300 by 54: the menu panel ends 15 px above the pill's bottom edge, the main menu is its rows (46 px each), and the
    // speed list is 250 px tall however much room there is above (it rises past the top of a page, which only cuts it) and scrolls inside.
    [Fact]
    public void AnAudioPanelEndsAboveItsPillAndTheSpeedListIs250TallWhereverItSits()
    {
        MediaRect main = MediaMenuLayout.Panel(true, 300, 54, 2, MediaMenuLayout.MainRow);
        Assert.Equal((86d, -53d, 200d, 92d), (main.X, main.Y, main.W, main.H));
        MediaRect list = MediaMenuLayout.Panel(true, 300, 54, MediaMenuLayout.Rates.Length, MediaMenuLayout.SpeedRow, 0);
        Assert.Equal((86d, -211d, 200d, 250d), (list.X, list.Y, list.W, list.H));
        // Normal, the fourth row, opens centred: Chrome's list is scrolled 91 px with its 48 px header above the rates, so 43 px without it.
        Assert.Equal(43, MediaMenuLayout.OpeningScroll(list, 8, 48, 3, centred: true));
        Assert.Equal(0, MediaMenuLayout.OpeningScroll(list, 8, 48, 0, centred: true));
        Assert.Equal(134, MediaMenuLayout.OpeningScroll(list, 8, 48, 7, centred: true));
    }

    private static (InteractivePage P, Host H, HtmlMediaElement M, double Top) MakeAudio()
    {
        var host = new Host(MediaHostFeatures.PlaybackRate);
        const string html = "<!DOCTYPE html><html><body style='margin:0'><div style='height:400px'></div><audio id=v src=a.mp3 controls></audio></body></html>";
        InteractivePage p = InteractivePage.Create(html, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 500, Images = new ImageStore(_ => null), Scrollbars = OneRender.Layout.ScrollbarMode.Hidden });
        p.MediaHost = host;
        HtmlMediaElement m = p.GetMedia(Ix.Id(p, "v"))!;
        host.Sink!.Metadata(10, 0, 0);
        host.Sink.Ready(MediaReadyState.EnoughData);
        return (p, host, m, 400);
    }

    private static void OpenAudioSpeedList(InteractivePage p, HtmlMediaElement m, double top)
    {
        (double x, double y) = MoreButton(p);
        Click(p, x, y);
        MediaRect main = MediaMenuLayout.Panel(true, 300, 54, 1, MediaMenuLayout.MainRow);
        Click(p, main.X + 50, top + main.Y + 20);
        Assert.Equal(MediaMenuKind.Speed, m.Menu);
    }

    [Fact]
    public void EveryRateOfAnAudioSpeedListCanBeChosenByPointer()
    {
        for (int i = 0; i < MediaMenuLayout.Rates.Length; i++)
        {
            (InteractivePage p, _, HtmlMediaElement m, double top) = MakeAudio();
            OpenAudioSpeedList(p, m, top);
            MediaRect panel = MediaMenuLayout.Panel(true, 300, 54, MediaMenuLayout.Rates.Length, MediaMenuLayout.SpeedRow);
            Assert.Equal(250, panel.H);
            // Wheel the list until the row is wholly inside the panel, as a person would, then click its middle.
            for (int turns = 0; turns < 20; turns++)
            {
                double rowTop = (i * MediaMenuLayout.SpeedRow) - m.MenuScroll;
                if (rowTop >= 0 && rowTop + MediaMenuLayout.SpeedRow <= panel.H)
                {
                    break;
                }

                double dir = rowTop < 0 ? -1 : 1;
                p.HandleWheel(new WheelInput { X = panel.X + 50, Y = top + panel.Y + 100, DeltaY = dir * 48 });
            }

            double cy = top + panel.Y + (i * MediaMenuLayout.SpeedRow) - m.MenuScroll + (MediaMenuLayout.SpeedRow / 2);
            Click(p, panel.X + 50, cy);
            Assert.Equal(MediaMenuLayout.Rates[i], m.PlaybackRate);
            Assert.Equal(MediaMenuKind.None, m.Menu);
        }
    }

    [Fact]
    public void EveryRateOfAnAudioSpeedListCanBeChosenByKeyboard()
    {
        for (int i = 0; i < MediaMenuLayout.Rates.Length; i++)
        {
            (InteractivePage p, _, HtmlMediaElement m, double top) = MakeAudio();
            OpenAudioSpeedList(p, m, top);
            Assert.Equal(3, m.MenuHover); // opens on Normal
            string key = i < 3 ? "ArrowUp" : "ArrowDown";
            for (int n = Math.Abs(i - 3); n > 0; n--)
            {
                p.HandleKey(Ix.Key(key));
            }

            MediaRect panel = MediaMenuLayout.Panel(true, 300, 54, MediaMenuLayout.Rates.Length, MediaMenuLayout.SpeedRow);
            double rowTop = (i * MediaMenuLayout.SpeedRow) - m.MenuScroll;
            Assert.True(rowTop >= 0 && rowTop + MediaMenuLayout.SpeedRow <= panel.H, "the focused row stays in view");
            p.HandleKey(Ix.Key("Enter"));
            Assert.Equal(MediaMenuLayout.Rates[i], m.PlaybackRate);
        }
    }

    // The open speed list of an audio element against Chrome 156's capture (a 600 by 700 page, the element 20 px in and 400 px down): the panel's
    // place and size, the rows scrolled so Normal sits in the middle, its tick, and the cut at the panel's edges.
    [Fact]
    public void TheOpenAudioSpeedListMatchesChromes()
    {
        var host = new Host(MediaHostFeatures.PlaybackRate);
        const string html = "<!DOCTYPE html><html><body style='margin:0;height:1200px;background:#fff'><audio id=v src=a.mp3 controls style='position:absolute;left:20px;top:400px;width:300px'></audio></body></html>";
        var store = new ImageStore(_ => null);
        InteractivePage p = InteractivePage.Create(html, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 600, ViewportHeight = 700, Images = store, Scrollbars = OneRender.Layout.ScrollbarMode.Hidden });
        p.MediaHost = host;
        HtmlMediaElement m = p.GetMedia(Ix.Id(p, "v"))!;
        host.Sink!.Metadata(1, 0, 0);
        host.Sink.Ready(MediaReadyState.EnoughData);
        (double x, double y) = MoreButton(p);
        Click(p, x, y);
        MediaRect main = MediaMenuLayout.Panel(true, 300, 54, 1, MediaMenuLayout.MainRow);
        Click(p, 20 + main.X + 50, 400 + main.Y + 20);
        Assert.Equal(MediaMenuKind.Speed, m.Menu);
        p.HandlePointer(Ix.Move(500, 100, 9));

        var painter = new Painter();
        var list = new RetainedDisplayList();
        p.Repaint(painter, list, new PaintOptions(600, 700) { Images = store, Fonts = FontProviders.CreateDefault() });
        RgbaImage ours = DisplayListRasterizer.Render(list.Current, 600, 700, new RasterOptions { Images = store });
        if (Environment.GetEnvironmentVariable("ONERENDER_DUMP") is { Length: > 0 } dump)
        {
            File.WriteAllBytes(Path.Combine(dump, "ours-audio-speed-list.png"), ours.ToPng());
        }

        OneImage.Image chrome = OneImage.Image.Load(Path.Combine(AppContext.BaseDirectory, "testdata", "media", "chrome-audio-speed-list.png"));
        OneImage.Rgba32[] px = chrome.ToArray<OneImage.Rgba32>();
        double sum = 0;
        for (int i = 0; i < px.Length; i++)
        {
            sum += Math.Abs(px[i].R - ours.Pixels[i * 4]) + Math.Abs(px[i].G - ours.Pixels[(i * 4) + 1]) + Math.Abs(px[i].B - ours.Pixels[(i * 4) + 2]);
        }

        Assert.True(sum / (px.Length * 3) < 1, "mean difference " + (sum / (px.Length * 3)));
    }
}
