using System.Linq;
using OneRender.Image;
using OneRender.Interaction;
using OneRender.Layout;
using OneRender.Painting;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace OneRender.Tests;

/// <summary>What a host and an accessibility client rely on in the media controls: menu rows, per-element features and event ownership.</summary>
public class MediaControlHostTests
{
    private sealed class Player : IMediaPlayer
    {
        public void Play() { }

        public void Pause() { }

        public void Seek(double seconds) { }

        public void SetVolume(double volume) { }

        public void SetMuted(bool muted) { }

        public void SetPlaybackRate(double rate) { }

        public void Dispose() { }
    }

    private class Host : IMediaHost
    {
        public MediaSink? Sink;

        public int FullscreenAsked;

        public IMediaPlayer? Open(MediaPlayerRequest request)
        {
            Sink = request.Sink;
            return new Player();
        }

        public bool SetFullscreen(Node element, bool enter)
        {
            FullscreenAsked++;
            return false;
        }
    }

    private sealed class PerElementHost : Host, IMediaHost
    {
        public MediaHostFeatures Can = MediaHostFeatures.PlaybackRate;

        public MediaHostFeatures FeaturesFor(Node element) => Can;
    }

    private sealed class OwningHost : Host, IMediaHost
    {
        public bool OwnsMediaElements => true;
    }

    private static (InteractivePage P, HtmlMediaElement M, Node N) Make(Host host, string attributes = "", string tag = "video")
    {
        string size = tag == "video" ? "width=300 height=168" : string.Empty;
        string html = "<!DOCTYPE html><html><body style='margin:0'><" + tag + " id=v src=a.mp4 controls " + size + " " + attributes + "></" + tag + "></body></html>";
        InteractivePage p = InteractivePage.Create(html, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 300, Images = new ImageStore(_ => null), Scrollbars = OneRender.Layout.ScrollbarMode.Hidden });
        p.MediaHost = host;
        Node n = Ix.Id(p, "v");
        HtmlMediaElement m = p.GetMedia(n)!;
        host.Sink!.Metadata(52, 320, 180);
        host.Sink.Ready(MediaReadyState.EnoughData);
        return (p, m, n);
    }

    private static MediaControlInfo[] Of(InteractivePage p, Node n, MediaControlKind kind) => [.. p.GetMediaControls(n).Where(c => c.Kind == kind)];

    private static void Click(InteractivePage p, Rect r)
    {
        double x = r.X + (r.Width / 2), y = r.Y + (r.Height / 2);
        p.HandlePointer(Ix.Move(x, y, 1));
        p.HandlePointer(Ix.Down(x, y, 2));
        p.HandlePointer(Ix.Up(x, y, 3));
    }

    private static PaintOptions Painting() => new(400, 300) { Fonts = FontProviders.CreateDefault() };

    private static byte[] Pixels(DisplayList list) => DisplayListRasterizer.Render(list, 400, 300, new RasterOptions()).Pixels.ToArray();

    [Fact]
    public void OpenMenuRowsAreListedAndPerformed()
    {
        var (p, m, n) = Make(new Host());
        Assert.Empty(Of(p, n, MediaControlKind.PlaybackSpeed));
        Assert.True(p.PerformMediaControl(n, MediaControlKind.MoreOptions));
        MediaControlInfo speed = Assert.Single(Of(p, n, MediaControlKind.PlaybackSpeed));
        Assert.Equal(("menuitem", "Playback speed"), (speed.Role, speed.Name));
        Click(p, speed.Bounds);
        MediaControlInfo[] rates = Of(p, n, MediaControlKind.PlaybackRate);
        Assert.Equal(8, rates.Length);
        Assert.Equal("Normal", Assert.Single(rates, r => r.Checked).Name);
        Assert.True(p.PerformMediaControl(n, MediaControlKind.PlaybackRate, 1.5));
        Assert.Equal(1.5, m.PlaybackRate);
        Assert.Empty(Of(p, n, MediaControlKind.PlaybackRate));
        Assert.False(p.PerformMediaControl(n, MediaControlKind.PlaybackRate, 3));
        Assert.True(p.PerformMediaControl(n, MediaControlKind.PlaybackSpeed));
        Assert.Equal(1.5, Assert.Single(Of(p, n, MediaControlKind.PlaybackRate), r => r.Checked).Value);
        Assert.False(p.PerformMediaControl(n, MediaControlKind.PictureInPicture));
    }

    [Fact]
    public void HtmlPagePaintDrawsThePlayersState()
    {
        var host = new Host();
        var (p, m, n) = Make(host);
        var before = new DisplayList();
        p.Page.Paint(before);
        m.Play();
        host.Sink!.Time(25);
        var direct = new DisplayList();
        p.Page.Paint(direct);
        var repainted = new RetainedDisplayList();
        p.Repaint(new Painter(), repainted, Painting());
        Assert.False(Pixels(before).AsSpan().SequenceEqual(Pixels(direct)));
        Assert.True(Pixels(direct).AsSpan().SequenceEqual(Pixels(repainted.Current)));
    }

    [Fact]
    public void ControlsListNarrowsOneElement()
    {
        var (p, _, n) = Make(new Host(), "controlslist='nodownload noplaybackrate nofullscreen'", "audio");
        Assert.Empty(Of(p, n, MediaControlKind.MoreOptions));
        Assert.False(p.PerformMediaControl(n, MediaControlKind.MoreOptions));
        Assert.False(p.PerformMediaControl(n, MediaControlKind.PlaybackRate, 2));

        var host = new Host();
        var (video, m, v) = Make(host, "controlslist='noplaybackrate nofullscreen'");
        MediaControlInfo full = Assert.Single(Of(video, v, MediaControlKind.Fullscreen));
        Assert.True(full.Disabled);
        Click(video, full.Bounds);
        Assert.False(video.PerformMediaControl(v, MediaControlKind.Fullscreen));
        Assert.Equal(0, host.FullscreenAsked);
        Assert.True(m.Paused);
    }

    [Fact]
    public void ControlsListChangeRepaintsAsAFreshPaintDoes()
    {
        MutableDocument md = MutableDocument.Parse("<body style='margin:0'><video id=v src=a.mp4 controls width=300 height=168></video></body>");
        InteractivePage p = InteractivePage.Create(md, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 300, Scrollbars = OneRender.Layout.ScrollbarMode.Hidden });
        var host = new Host();
        p.MediaHost = host;
        _ = p.GetMedia(Ix.Id(p, "v"))!;
        host.Sink!.Metadata(52, 320, 180);
        host.Sink.Ready(MediaReadyState.EnoughData);
        var painter = new Painter();
        var list = new RetainedDisplayList();
        p.Repaint(painter, list, Painting());
        byte[] before = Pixels(list.Current);

        md.GetElementById("v")!.SetAttribute("controlslist", "nofullscreen");
        p.Flush();
        p.Repaint(painter, list, Painting());
        Assert.True(Assert.Single(Of(p, Ix.Id(p, "v"), MediaControlKind.Fullscreen)).Disabled);
        Assert.False(before.AsSpan().SequenceEqual(Pixels(list.Current)));
        var fresh = new DisplayList();
        p.Page.Paint(fresh);
        Assert.True(Pixels(fresh).AsSpan().SequenceEqual(Pixels(list.Current)));
    }

    [Fact]
    public void HostWithoutFullScreenDisablesTheButton()
    {
        var host = new PerElementHost();
        var (p, m, n) = Make(host);
        Assert.True(Assert.Single(Of(p, n, MediaControlKind.Fullscreen)).Disabled);
        var disabled = new DisplayList();
        p.Page.Paint(disabled);
        host.Can |= MediaHostFeatures.Fullscreen;
        m.FeaturesChanged();
        Assert.True(p.NeedsMediaPaint);
        Assert.False(Assert.Single(Of(p, n, MediaControlKind.Fullscreen)).Disabled);
        var enabled = new DisplayList();
        p.Page.Paint(enabled);
        Assert.False(Pixels(disabled).AsSpan().SequenceEqual(Pixels(enabled)));

        host.Can = MediaHostFeatures.None;
        m.FeaturesChanged();
        Assert.Empty(Of(p, n, MediaControlKind.MoreOptions));
    }

    [Fact]
    public void OwningHostGetsNoEventsFromThePage()
    {
        foreach (Host host in new[] { new Host(), new OwningHost() })
        {
            var (p, m, n) = Make(host, "autoplay loop");
            int events = 0;
            foreach (string type in new[] { "play", "pause", "timeupdate", "volumechange", "ratechange", "ended" })
            {
                p.Events.AddEventListener(n, type, _ => events++);
            }

            bool owns = host is OwningHost;
            Assert.Equal(owns, m.Paused);
            m.Play();
            host.Sink!.Time(5);
            m.Muted = true;
            m.PlaybackRate = 2;
            m.Pause();
            Assert.Equal(owns, events == 0);
            m.Play();
            host.Sink.Ended();
            Assert.Equal(owns, m.Ended);
        }
    }
}
