using System.IO;
using System.Linq;
using OneRender.Image;
using OneRender.Interaction;
using OneRender.Painting;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace OneRender.Tests;

/// <summary>video and audio inside an interactive page: events in spec order, source selection, controls, frame damage.</summary>
public class MediaElementTests
{
    private sealed class Player(Host host, MediaPlayerRequest request) : IMediaPlayer
    {
        public MediaSink Sink => request.Sink;

        public string Url => request.Url;

        public bool Disposed;

        public void Play() => host.Log.Add("play");

        public void Pause() => host.Log.Add("pause");

        public void Seek(double seconds) => host.Log.Add("seek " + seconds);

        public void SetVolume(double volume) => host.Log.Add("volume " + volume);

        public void SetMuted(bool muted) => host.Log.Add("muted " + muted);

        public void SetPlaybackRate(double rate) => host.Log.Add("rate " + rate);

        public void Dispose()
        {
            Disposed = true;
            host.Log.Add("dispose");
        }
    }

    private sealed class Host : IMediaHost
    {
        public readonly List<Player> Players = [];

        public readonly List<string> Log = [];

        public MediaHostFeatures Features => MediaHostFeatures.PlaybackRate | MediaHostFeatures.PictureInPicture;

        public MediaCanPlay CanPlayType(string type) => type.Contains("webm", StringComparison.Ordinal) ? MediaCanPlay.Probably : MediaCanPlay.No;

        public IMediaPlayer? Open(MediaPlayerRequest request)
        {
            if (request.Url.EndsWith(".bad", StringComparison.Ordinal))
            {
                return null;
            }

            var p = new Player(this, request);
            Players.Add(p);
            return p;
        }
    }

    private static (InteractivePage Page, Host Host, ImageStore Store) Make(string body, int w = 400, int h = 300)
    {
        var store = new ImageStore(_ => null);
        var host = new Host();
        string html = "<!DOCTYPE html><html><head><style>html,body{margin:0}</style></head><body>" + body + "</body></html>";
        InteractivePage p = InteractivePage.Create(html, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = w, ViewportHeight = h, Images = store, Scrollbars = OneRender.Layout.ScrollbarMode.Hidden });
        p.MediaHost = host;
        return (p, host, store);
    }

    private static readonly string[] AllEvents =
    [
        "loadstart", "durationchange", "loadedmetadata", "loadeddata", "canplay", "canplaythrough", "play", "playing", "pause", "timeupdate",
        "seeking", "seeked", "volumechange", "ratechange", "ended", "error", "emptied", "waiting",
    ];

    private static List<string> Record(InteractivePage p, Node n)
    {
        var log = new List<string>();
        foreach (string t in AllEvents)
        {
            p.Events.AddEventListener(n, t, e => log.Add(e.Type));
        }

        return log;
    }

    [Fact]
    public void LoadingPlayingSeekingAndEndingFireEventsInSpecOrder()
    {
        (InteractivePage p, Host host, _) = Make("<video id=v src=a.webm width=200 height=100></video>");
        Node v = Ix.Id(p, "v");
        HtmlMediaElement m = p.GetMedia(v)!;
        Assert.Single(host.Players);
        var log = Record(p, v);
        MediaSink sink = host.Players[0].Sink;

        sink.Metadata(10, 320, 180);
        sink.Ready(MediaReadyState.EnoughData);
        Assert.Equal(["durationchange", "loadedmetadata", "loadeddata", "canplay", "canplaythrough"], log);
        Assert.Equal(10, m.Duration);
        Assert.Equal(MediaReadyState.EnoughData, m.ReadyState);

        log.Clear();
        m.Play();
        Assert.Equal(["play", "playing"], log);
        Assert.False(m.Paused);

        log.Clear();
        m.CurrentTime = 4;
        Assert.Equal(["seeking"], log);
        sink.Seeked();
        // HTML §4.8.11.9 step 14-15: timeupdate, then seeked.
        Assert.Equal(["seeking", "timeupdate", "seeked"], log);

        log.Clear();
        m.Volume = 0.5;
        m.Muted = true;
        m.PlaybackRate = 2;
        Assert.Equal(["volumechange", "volumechange", "ratechange"], log);

        log.Clear();
        sink.Ended();
        Assert.Contains("pause", log);
        Assert.Equal("ended", log[^1]);
        Assert.True(m.Ended);
        Assert.Contains("play", host.Log);
        Assert.Contains("volume 0.5", host.Log);
        Assert.Contains("muted True", host.Log);
        Assert.Contains("rate 2", host.Log);
    }

    [Fact]
    public void SourceSelectionUsesCanPlayTypeAndSkipsDeclinedOnes()
    {
        (InteractivePage p, Host host, _) = Make("<video id=v width=200 height=100><source src=a.mp4 type='video/mp4'><source src=b.bad type='video/webm'><source src=c.webm type='video/webm'></video>");
        Assert.Single(host.Players);
        Assert.EndsWith("c.webm", host.Players[0].Url, StringComparison.Ordinal);
        Assert.EndsWith("c.webm", p.GetMedia(Ix.Id(p, "v"))!.CurrentSrc, StringComparison.Ordinal);
    }

    [Fact]
    public void NoPlayableSourceFiresErrorOnTheSourceAndSetsNoSource()
    {
        (InteractivePage p, _, _) = Make("<video id=v width=200 height=100 src=x.bad></video>");
        HtmlMediaElement m = p.GetMedia(Ix.Id(p, "v"))!;
        Assert.Equal(MediaNetworkState.NoSource, m.NetworkState);
        Assert.Equal(MediaErrorCode.SrcNotSupported, m.Error);
    }

    [Fact]
    public void WithoutAHostElementsStayEmptyAndControlsAreDisabled()
    {
        var store = new ImageStore(_ => null);
        InteractivePage p = InteractivePage.Create("<!DOCTYPE html><body style='margin:0'><video id=v src=a.webm controls width=300 height=150></video><audio id=a controls></audio>", new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 300, Images = store });
        HtmlMediaElement m = p.GetMedia(Ix.Id(p, "v"))!;
        Assert.Equal(MediaNetworkState.Empty, m.NetworkState);
        Assert.All(p.GetMediaControls(Ix.Id(p, "v")).Where(c => c.Kind != MediaControlKind.MoreOptions), c => Assert.True(c.Disabled));
        m.Play();
        var painter = new Painter();
        var list = new RetainedDisplayList();
        p.Repaint(painter, list, new PaintOptions(400, 300) { Images = store, Fonts = FontProviders.CreateDefault() });
    }

    [Fact]
    public void ControlsHaveRolesNamesAndAnswerTheKeyboard()
    {
        (InteractivePage p, Host host, _) = Make("<video id=v src=a.webm controls width=300 height=168></video>");
        Node v = Ix.Id(p, "v");
        MediaSink sink = host.Players[0].Sink;
        sink.Metadata(10, 320, 180);
        sink.Ready(MediaReadyState.EnoughData);
        var controls = p.GetMediaControls(v);
        Assert.Contains(controls, c => c.Kind == MediaControlKind.PlayPause && c.Role == "button" && c.Name == "play");
        Assert.Contains(controls, c => c.Kind == MediaControlKind.Timeline && c.Role == "slider" && c.Maximum == 10);

        // Tab order: the element, then play (HTML-AAM buttons are focusable).
        p.HandleKey(Ix.Key("Tab"));
        p.HandleKey(Ix.Key("Tab"));
        Assert.Contains(p.GetMediaControls(v), c => c.Kind == MediaControlKind.PlayPause && c.Focused);
        p.HandleKey(Ix.Key(" "));
        Assert.False(p.GetMedia(v)!.Paused);
        Assert.Contains(p.GetMediaControls(v), c => c.Kind == MediaControlKind.PlayPause && c.Name == "pause");

        Assert.True(p.PerformMediaControl(v, MediaControlKind.Timeline, 5));
        Assert.Equal(5, p.GetMedia(v)!.CurrentTime);
    }

    [Fact]
    public void ClickOnThePlayButtonTogglesPlayback()
    {
        (InteractivePage p, Host host, _) = Make("<video id=v src=a.webm controls width=300 height=168></video>");
        Node v = Ix.Id(p, "v");
        MediaSink sink = host.Players[0].Sink;
        sink.Metadata(10, 320, 180);
        sink.Ready(MediaReadyState.EnoughData);
        p.HandlePointer(Ix.Move(24, 168 - 48));
        p.HandlePointer(Ix.Down(24, 168 - 48));
        p.HandlePointer(Ix.Up(24, 168 - 48));
        Assert.False(p.GetMedia(v)!.Paused);
    }

    [Fact]
    public void AFrameFromTheHostDamagesOnlyTheVideoBox()
    {
        (InteractivePage p, Host host, ImageStore store) = Make("<p style='margin:0;height:40px'>text above</p><video id=v src=a.webm width=200 height=100 style='display:block;margin-left:50px'></video><p style='margin:0'>text below</p>");
        MediaSink sink = host.Players[0].Sink;
        sink.Metadata(10, 200, 100);
        sink.Ready(MediaReadyState.EnoughData);
        store.Add("frame", new RgbaImage(200, 100, new byte[200 * 100 * 4]));
        _ = store.TryGetImage("frame", out ImageInfo info);
        sink.Frame(info.Handle);
        var painter = new Painter();
        var list = new RetainedDisplayList();
        var options = new PaintOptions(400, 300) { Images = store, Fonts = FontProviders.CreateDefault() };
        p.Repaint(painter, list, options);
        list.ClearDamage();

        var px = new byte[200 * 100 * 4];
        Array.Fill(px, (byte)200);
        store.Add("frame", new RgbaImage(200, 100, px));
        _ = store.TryGetImage("frame", out info);
        sink.Frame(info.Handle);
        Assert.True(p.NeedsMediaPaint);
        p.Repaint(painter, list, options);
        Assert.False(list.Damage.IsEmpty);
        RectF b = list.Damage.Bounds;
        Assert.True(b.X >= 49 && b.Right <= 251 && b.Y >= 39 && b.Bottom <= 141, "damage was " + b);
    }

    [Fact]
    public void AnInsertedVideoLoadsAndRemovingItDisposesItsPlayer()
    {
        MutableDocument md = MutableDocument.Parse("<body style='margin:0'><div id=d></div></body>");
        var store = new ImageStore(_ => null);
        InteractivePage p = InteractivePage.Create(md, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 300, ViewportHeight = 200, Images = store });
        var host = new Host();
        p.MediaHost = host;
        MutableNode d = md.Root.FirstChild;
        while (!d.IsNull && d.GetAttribute("id") != "d")
        {
            d = d.FirstChild.IsNull ? d.NextSibling : d.FirstChild;
        }

        MutableNode v = md.CreateElement("video");
        v.SetAttribute("src", "a.webm");
        v.SetAttribute("width", "100");
        v.SetAttribute("height", "50");
        _ = d.AppendChild(v);
        _ = p.Flush();
        Assert.Single(host.Players);
        Assert.False(host.Players[0].Disposed);
        v.Remove();
        _ = p.Flush();
        Assert.True(host.Players[0].Disposed);
    }

    [Fact]
    public void VideosArrivingDeepInAnInsertedSubtreeOrAShadowTreeAreFollowed()
    {
        MutableDocument md = MutableDocument.Parse("<body style='margin:0'><div id=d></div></body>");
        InteractivePage p = InteractivePage.Create(md, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 300, ViewportHeight = 200, Images = new ImageStore(_ => null) });
        var host = new Host();
        p.MediaHost = host;
        MutableNode d = md.Root.QuerySelector("#d")!;

        // Deep in what arrives, in a shadow tree that arrives with its host, and in a template, which is inert.
        d.SetInnerHtml("<section><div><video src=a.webm></video></div><p></p></section><template><video src=t.webm></video></template>");
        MutableNode shadowHost = md.CreateElement("div");
        shadowHost.AttachShadow(new ShadowRootInit(ShadowRootMode.Open)).SetInnerHtml("<span><audio src=b.webm></audio></span>");
        _ = d.AppendChild(shadowHost);
        _ = p.Flush();
        Assert.Equal(["a.webm", "b.webm"], host.Players.Select(x => x.Url.Split('/')[^1]).Order());

        // Into a shadow tree that was there before, and then a new address on one that is followed.
        MutableNode video = md.CreateElement("video");
        video.SetAttribute("src", "c.webm");
        _ = shadowHost.ShadowRoot.AppendChild(video);
        _ = p.Flush();
        Assert.Equal(3, host.Players.Count);
        video.SetAttribute("src", "e.webm");
        _ = p.Flush();
        Assert.Equal(4, host.Players.Count);

        // Moving keeps the player; taking the host out ends those inside it.
        _ = md.Root.QuerySelector("body")!.AppendChild(video);
        _ = p.Flush();
        Assert.Equal(4, host.Players.Count);
        Assert.False(host.Players[^1].Disposed);
        shadowHost.Remove();
        _ = p.Flush();
        Assert.True(host.Players.Single(x => x.Url.EndsWith("b.webm", StringComparison.Ordinal)).Disposed);
    }

    [Theory]
    [InlineData("shadow attached to an element already there")]
    [InlineData("template content")]
    [InlineData("detached tree")]
    [InlineData("detached host with a shadow tree made earlier")]
    [InlineData("detached video")]
    public void AVideoThatComesIntoTheDocumentFromElsewhereIsFollowed(string from)
    {
        MutableDocument md = MutableDocument.Parse("<body style='margin:0'><div id=d></div><template id=t><p><video src=a.webm></video></p></template></body>");
        InteractivePage p = InteractivePage.Create(md, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 300, ViewportHeight = 200, Images = new ImageStore(_ => null) });
        var host = new Host();
        p.MediaHost = host;
        MutableNode d = md.Root.QuerySelector("#d")!;
        MutableNode kept = md.CreateElement("div");
        if (from == "detached tree")
        {
            kept.SetInnerHtml("<p><video src=a.webm></video></p>");
        }
        else if (from == "detached host with a shadow tree made earlier")
        {
            kept.AttachShadow(new ShadowRootInit(ShadowRootMode.Open)).SetInnerHtml("<video src=a.webm></video>");
        }
        else if (from == "detached video")
        {
            kept = md.CreateElement("video");
            kept.SetAttribute("src", "a.webm");
        }

        // A flush between making the nodes and putting them in: nothing of them is new to the document then but their place.
        d.SetAttribute("class", "x");
        _ = p.Flush();
        Assert.Empty(host.Players);
        switch (from)
        {
            case "shadow attached to an element already there":
                d.AttachShadow(new ShadowRootInit(ShadowRootMode.Open)).SetInnerHtml("<p><video src=a.webm></video></p>");
                break;
            case "template content":
                _ = d.AppendChild(md.Root.QuerySelector("#t")!.TemplateContent.FirstChild);
                break;
            case "detached tree":
                _ = d.AppendChild(kept.FirstChild);
                break;
            default:
                _ = d.AppendChild(kept);
                break;
        }

        _ = p.Flush();
        Assert.Single(host.Players);
    }

    // Nested documents in a live page built from a MutableDocument, the way an app host builds it.
    [Theory]
    [InlineData("<iframe id=f srcdoc=\"&lt;body style='margin:0;background:#f00'&gt;x\" width=100 height=60 style='border:0'></iframe>")]
    [InlineData("<iframe id=f src=\"data:text/html,%3Cbody%20style%3D%22margin:0;background:%23f00%22%3Ex\" width=100 height=60 style='border:0'></iframe>")]
    [InlineData("<object id=f data=\"data:text/html,%3Cbody%20style%3D%22margin:0;background:%23f00%22%3Ex\" type=text/html width=100 height=60></object>")]
    [InlineData("<embed id=f src=\"data:text/html,%3Cbody%20style%3D%22margin:0;background:%23f00%22%3Ex\" type=text/html width=100 height=60>")]
    public void NestedDocumentsShowInALivePage(string markup)
    {
        MutableDocument md = MutableDocument.Parse("<body style='margin:0;background:#fff'>" + markup + "</body>");
        var store = new ImageStore(_ => null);
        InteractivePage p = InteractivePage.Create(md, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 200, ViewportHeight = 100, Images = store });
        var painter = new Painter();
        var list = new RetainedDisplayList();
        p.Repaint(painter, list, new PaintOptions(200, 100) { Images = store, Fonts = FontProviders.CreateDefault() });
        RgbaImage img = DisplayListRasterizer.Render(list.Current, 200, 100, new RasterOptions { Images = store });
        int i = ((30 * 200) + 50) * 4;
        Assert.Equal((255, 0, 0), (img.Pixels[i], img.Pixels[i + 1], img.Pixels[i + 2]));
    }

    // The controls against Chrome's own rendering of the same page (testdata/media): mean absolute difference per channel, over the whole capture.
    [Theory]
    [InlineData("chrome-idle.png", 320, 265)]
    [InlineData("chrome-menu-video.png", 320, 265, true)]
    [InlineData("chrome-video-volume.png", 190, 130)]
    [InlineData("chrome-audio-volume.png", 252, 227)]
    // Only the volume pill and the hovered mute button of the video, where a wrong pill color shows (the whole capture hides it): 2 levels at most.
    [InlineData("chrome-video-volume.png", 190, 130, false, 120, 112, 100, 36, 2.0)]
    // Five Tabs reach the full screen button: the ring is square at the sides and cut by the row of buttons, as Chrome draws it.
    [InlineData("chrome-video-tab-fullscreen.png", 320, 265, false, 200, 100, 75, 60, 2.0, 5)]
    public void ControlsLookLikeChromes(string reference, double x, double y, bool overflowMenu = false, int cx = 0, int cy = 0, int cw = 330, int ch = 270, double limit = 3, int tabs = 0)
    {
        (InteractivePage p, Host host, ImageStore store) = Make(
            "<style>body{font:14px sans-serif;background:#fff}</style><video id=v style='position:absolute;left:10px;top:10px' width=300 height=168 controls src=gray.webm></video><audio id=a style='position:absolute;left:10px;top:200px' controls src=tone.wav></audio>", 330, 270);
        var gray = new byte[320 * 180 * 4];
        for (int i = 0; i < gray.Length; i += 4)
        {
            gray[i] = gray[i + 1] = gray[i + 2] = 128;
            gray[i + 3] = 255;
        }

        store.Add("frame", new RgbaImage(320, 180, gray));
        _ = store.TryGetImage("frame", out ImageInfo info);
        foreach (string id in new[] { "v", "a" })
        {
            Player pl = host.Players[id == "v" ? 0 : 1];
            pl.Sink.Metadata(10, id == "v" ? 320 : 0, id == "v" ? 180 : 0);
            pl.Sink.Ready(MediaReadyState.EnoughData);
            if (id == "v")
            {
                pl.Sink.Frame(info.Handle);
            }

            p.GetMedia(Ix.Id(p, id))!.CurrentTime = 3;
            pl.Sink.Seeked();
        }

        if (overflowMenu)
        {
            // Open the overflow menu with a click on its button, then move the pointer away.
            p.HandlePointer(Ix.Move(286, 130, 1));
            p.HandlePointer(Ix.Down(286, 130, 2));
            p.HandlePointer(Ix.Up(286, 130, 3));
        }

        p.HandlePointer(Ix.Move(x, y));
        for (int k = 0; k < tabs; k++)
        {
            p.HandleKey(Ix.Key("Tab", true));
            p.HandleKey(Ix.Key("Tab", false));
        }

        var painter = new Painter();
        var list = new RetainedDisplayList();
        p.Repaint(painter, list, new PaintOptions(330, 270) { Images = store, Fonts = FontProviders.CreateDefault() });
        RgbaImage ours = DisplayListRasterizer.Render(list.Current, 330, 270, new RasterOptions { Images = store });
        if (Environment.GetEnvironmentVariable("ONERENDER_DUMP") is { Length: > 0 } dump)
        {
            File.WriteAllBytes(Path.Combine(dump, "ours-" + reference), ours.ToPng());
        }

        OneImage.Image chrome = OneImage.Image.Load(Path.Combine(AppContext.BaseDirectory, "testdata", "media", reference));
        Assert.Equal(330, chrome.Width);
        OneImage.Rgba32[] px = chrome.ToArray<OneImage.Rgba32>();
        double sum = 0;
        for (int yy = cy; yy < cy + ch; yy++)
        {
            for (int xx = cx; xx < cx + cw; xx++)
            {
                int i = (yy * 330) + xx;
                sum += Math.Abs(px[i].R - ours.Pixels[i * 4]) + Math.Abs(px[i].G - ours.Pixels[(i * 4) + 1]) + Math.Abs(px[i].B - ours.Pixels[(i * 4) + 2]);
            }
        }

        double mean = sum / (cw * ch * 3);
        Assert.True(mean < limit, reference + " mean difference " + mean);
    }

    // Chrome 156 tabs through a video's controls left to right and ends on the timeline, the row below them; audio keeps the timeline second.
    [Fact]
    public void ATabWalksAVideosControlsInChromesOrderWithTheTimelineLast()
    {
        (InteractivePage p, Host host, ImageStore _) = Make("<video id=v controls src=gray.webm width=300 height=168></video><audio id=a controls src=tone.wav></audio>", 400, 300);
        host.Players[0].Sink.Metadata(10, 320, 180);
        host.Players[0].Sink.Ready(MediaReadyState.EnoughData);
        p.Focus(Ix.Id(p, "v"));
        var seen = new List<MediaControlKind>();
        for (int i = 0; i < 6; i++)
        {
            p.HandleKey(Ix.Key("Tab", true));
            p.HandleKey(Ix.Key("Tab", false));
            seen.AddRange(p.GetMediaControls(Ix.Id(p, "v")).Where(c => c.Focused).Select(c => c.Kind));
        }

        Assert.Equal(MediaControlKind.Timeline, seen[^1]);
        Assert.Equal(MediaControlKind.PlayPause, seen[0]);
        Assert.True(seen.IndexOf(MediaControlKind.MoreOptions) < seen.IndexOf(MediaControlKind.Timeline), string.Join(",", seen));
    }

    // Keyboard focus on each part of an audio element's controls and the pointer over the mute button, against Chrome's captures of the same page (testdata/media):
    // the ring's shape and the pill that opens with the volume slider. Mean absolute difference per channel over the 430 by 80 capture.
    [Theory]
    [InlineData(1, "chrome-audio-tab1.png", 0, 0)]
    [InlineData(2, "chrome-audio-tab2.png", 0, 0)]
    [InlineData(3, "chrome-audio-tab3.png", 0, 0)]
    [InlineData(4, "chrome-audio-tab4.png", 0, 0)]
    [InlineData(5, "chrome-audio-tab5.png", 0, 0)]
    [InlineData(6, "chrome-audio-tab6.png", 0, 0)]
    [InlineData(0, "chrome-audio-hover345.png", 345, 35)]
    [InlineData(0, "chrome-audio-hover360.png", 360, 35)]
    public void AudioPartsShowFocusAndHoverLikeChromes(int tabs, string reference, double hoverX, double hoverY)
    {
        (InteractivePage p, Host host, ImageStore store) = Make(
            "<style>body{margin:0;background:#fff}audio{position:absolute;left:10px;top:10px;width:400px}</style><audio id=a controls src=tone.wav></audio>", 430, 80);
        Layout.Rect ar = p.Layout.GetBoundingClientRect(Ix.Id(p, "a"));
        Assert.True(ar.Height == 54, "audio box " + ar.X + "," + ar.Y + " " + ar.Width + "x" + ar.Height);
        Player pl = host.Players[0];
        pl.Sink.Metadata(3, 0, 0);
        pl.Sink.Ready(MediaReadyState.EnoughData);
        for (int k = 0; k < tabs; k++)
        {
            p.HandleKey(Ix.Key("Tab", true));
            p.HandleKey(Ix.Key("Tab", false));
        }

        if (hoverX > 0)
        {
            p.HandlePointer(Ix.Move(hoverX, hoverY, 1));
            p.HandlePointer(Ix.Move(hoverX + 1, hoverY, 2));
        }

        var painter = new Painter();
        var list = new RetainedDisplayList();
        p.Repaint(painter, list, new PaintOptions(430, 80) { Images = store, Fonts = FontProviders.CreateDefault() });
        RgbaImage ours = DisplayListRasterizer.Render(list.Current, 430, 80, new RasterOptions { Images = store });
        if (Environment.GetEnvironmentVariable("ONERENDER_DUMP") is { Length: > 0 } dump)
        {
            File.WriteAllBytes(Path.Combine(dump, "ours-" + reference), ours.ToPng());
        }

        OneImage.Image chrome = OneImage.Image.Load(Path.Combine(AppContext.BaseDirectory, "testdata", "media", reference));
        OneImage.Rgba32[] px = chrome.ToArray<OneImage.Rgba32>();
        double sum = 0;
        for (int i = 0; i < px.Length; i++)
        {
            sum += Math.Abs(px[i].R - ours.Pixels[i * 4]) + Math.Abs(px[i].G - ours.Pixels[(i * 4) + 1]) + Math.Abs(px[i].B - ours.Pixels[(i * 4) + 2]);
        }

        double mean = sum / (px.Length * 3);
        Assert.True(mean < 3, reference + " mean difference " + mean);
    }

    // A size or a controls change builds the media element again alone; the page equals one built again as a whole.
    [Fact]
    public void SizeAndControlsChangesBuildTheElementAloneAndEqualAWholeBuild()
    {
        const string Body = "<p>above <span>text</span></p><video id=v src=a.webm></video><p>between</p><audio id=a src=b.webm controls></audio>"
            + "<div style=\"height:40px;overflow:auto\"><video id=w src=c.webm style=\"width:50%\"></video></div><video id=hid src=d.webm style=display:none></video><p>below</p>";
        (InteractivePage p, Host host, _) = Make(Body);
        (InteractivePage q, Host other, _) = Make(Body);
        q.DisableInPlaceRestyle = true;
        var random = new Random(3);
        string[] ids = ["v", "a", "w", "hid"];
        p.Advance(1);
        q.Advance(1);
        for (int step = 0; step < 40; step++)
        {
            string id = ids[random.Next(ids.Length)];
            int what = random.Next(3), width = 100 + 20 * random.Next(8);
            foreach ((InteractivePage page, Host h) in new[] { (p, host), (q, other) })
            {
                HtmlMediaElement m = page.GetMedia(Ix.Id(page, id))!;
                if (what == 0)
                {
                    m.Controls = !m.Controls;
                }
                else if (what == 1)
                {
                    h.Players.LastOrDefault(x => x.Url.EndsWith(m.CurrentSrc, StringComparison.Ordinal) && !x.Disposed)?.Sink.Metadata(10, width, width / 2);
                }
                else
                {
                    m.Load();
                }

                page.Advance(step + 2);
            }

            Assert.Equal(q.Page.Styled.Dump() + q.Page.Boxes.Dump() + q.Page.Fragments.Dump(), p.Page.Styled.Dump() + p.Page.Boxes.Dump() + p.Page.Fragments.Dump());
            var a = new DisplayList();
            var b = new DisplayList();
            p.Page.Paint(a);
            q.Page.Paint(b);
            Assert.Equal(b.Count, a.Count);
            for (int k = 0; k < a.Count; k++)
            {
                Assert.Equal((b[k].Kind, b[k].ContentHash, b[k].ContextHash, b[k].RootBounds), (a[k].Kind, a[k].ContentHash, a[k].ContextHash, a[k].RootBounds));
            }
        }

        Assert.True(p.PageRebuildCount == 0, p.LastPageRebuildReason);
        Assert.True(q.PageRebuildCount > 0);
    }
}
