using OneRender.Image;
using OneRender.Interaction;
using OneRender.Style;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Css;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// The state the page feeds style rules: media playback state (:playing, :paused, :seeking, :buffering, :stalled, :muted, :volume-locked), :open for
/// pickers and drop-downs, forced-color-adjust under forced colors, and app-region hit testing.
/// </summary>
public class HostStateTests
{
    private sealed class Player(MediaPlayerRequest request) : IMediaPlayer
    {
        public MediaSink Sink => request.Sink;

        public void Play() { }

        public void Pause() { }

        public void Seek(double seconds) { }

        public void SetVolume(double volume) { }

        public void SetMuted(bool muted) { }

        public void SetPlaybackRate(double rate) { }

        public void Dispose() { }
    }

    private sealed class Host : IMediaHost
    {
        public MediaSink? Sink;

        public MediaCanPlay CanPlayType(string type) => MediaCanPlay.Probably;

        public IMediaPlayer? Open(MediaPlayerRequest request)
        {
            Sink = request.Sink;
            return new Player(request);
        }
    }

    private const string MediaRules =
        "video{background-color:rgb(1,1,1)}" +
        "video:playing{background-color:rgb(10,0,0)}video:paused{background-color:rgb(0,10,0)}video:seeking{border-left:3px solid rgb(0,0,1)}" +
        "video:buffering{border-top:4px solid rgb(0,0,2)}video:stalled{border-right:5px solid rgb(0,0,3)}video:muted{border-bottom:6px solid rgb(0,0,4)}" +
        "video:volume-locked{outline:2px solid rgb(0,0,5)}";

    private static (InteractivePage P, Host H, HtmlMediaElement M) MakeMedia()
    {
        var host = new Host();
        string html = "<!DOCTYPE html><html><head><style>html,body{margin:0}" + MediaRules + "</style></head><body><video id=v src=a.mp4 width=200 height=100></video></body></html>";
        InteractivePage p = InteractivePage.Create(html, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 300, Images = new ImageStore(_ => null), Scrollbars = OneRender.Layout.ScrollbarMode.Hidden });
        p.MediaHost = host;
        return (p, host, p.GetMedia(Ix.Id(p, "v"))!);
    }

    private static string Prop(InteractivePage p, string id, string prop) => p.GetResolvedValue(Ix.Id(p, id), prop)!;

    [Fact]
    public void MediaStateStylesThePlayingPausedAndMutedElement()
    {
        (InteractivePage p, Host host, HtmlMediaElement m) = MakeMedia();
        Assert.Equal("rgb(0, 10, 0)", Prop(p, "v", "background-color")); // paused until play()
        MediaSink sink = host.Sink!;
        sink.Metadata(10, 320, 180);
        sink.Ready(MediaReadyState.EnoughData);
        m.Play();
        Assert.Equal("rgb(10, 0, 0)", Prop(p, "v", "background-color"));

        Assert.Equal("0px", Prop(p, "v", "border-bottom-width"));
        m.Muted = true;
        Assert.Equal("6px", Prop(p, "v", "border-bottom-width"));
        m.Muted = false;
        Assert.Equal("0px", Prop(p, "v", "border-bottom-width"));

        m.CurrentTime = 3;
        Assert.Equal("3px", Prop(p, "v", "border-left-width"));
        sink.Seeked();
        Assert.Equal("0px", Prop(p, "v", "border-left-width"));

        m.Pause();
        Assert.Equal("rgb(0, 10, 0)", Prop(p, "v", "background-color"));
    }

    [Fact]
    public void BufferingStalledAndVolumeLockedFollowTheHost()
    {
        (InteractivePage p, Host host, HtmlMediaElement m) = MakeMedia();
        MediaSink sink = host.Sink!;
        sink.Metadata(10, 320, 180);
        sink.Ready(MediaReadyState.EnoughData);
        m.Play();
        Assert.Equal("0px", Prop(p, "v", "border-top-width"));
        sink.Ready(MediaReadyState.CurrentData); // the data ran out while playing
        Assert.Equal("4px", Prop(p, "v", "border-top-width"));
        sink.Stalled();
        Assert.Equal("5px", Prop(p, "v", "border-right-width"));
        sink.Ready(MediaReadyState.EnoughData);
        Assert.Equal("0px", Prop(p, "v", "border-right-width"));
        Assert.Equal("0px", Prop(p, "v", "border-top-width"));

        Assert.Equal("none", Prop(p, "v", "outline-style"));
        m.VolumeLocked = true;
        Assert.Equal("solid", Prop(p, "v", "outline-style"));
    }

    [Fact]
    public void AMediaStateThatNoRuleReadsDoesNotRelayOutThePage()
    {
        var host = new Host();
        InteractivePage p = InteractivePage.Create("<!DOCTYPE html><html><body><video id=v src=a.mp4 width=200 height=100></video></body></html>",
            new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 300, Images = new ImageStore(_ => null) });
        p.MediaHost = host;
        HtmlMediaElement m = p.GetMedia(Ix.Id(p, "v"))!;
        p.Flush();
        host.Sink!.Metadata(10, 320, 180);
        host.Sink.Ready(MediaReadyState.EnoughData);
        p.Flush();
        m.Play();
        Assert.Equal(InputOutcome.None, p.Flush() & InputOutcome.Relaid);
    }

    [Fact]
    public void OpenMatchesASelectWhileItsDropDownShowsAndAPickerInputWhileItsPickerDoes()
    {
        const string html = "<!DOCTYPE html><html><head><style>html,body{margin:0}select,input{display:block;margin:0;width:150px;height:30px;box-sizing:border-box}" +
            "select:open,input:open{border-left:7px solid rgb(0,0,9)}</style></head><body><select id=s><option>a<option>b</select><input id=d type=date value=2026-06-15></body></html>";
        InteractivePage p = InteractivePage.Create(html, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 300, Scrollbars = OneRender.Layout.ScrollbarMode.Hidden });
        string before = Prop(p, "s", "border-left-width");
        Assert.NotEqual("7px", before);

        Layout.Rect r = p.Layout.GetBoundingClientRect(Ix.Id(p, "s"));
        p.HandlePointer(Ix.Move(r.X + 10, r.Y + 10, 1));
        p.HandlePointer(Ix.Down(r.X + 10, r.Y + 10, 2));
        p.HandlePointer(Ix.Up(r.X + 10, r.Y + 10, 3));
        Assert.Equal("7px", Prop(p, "s", "border-left-width"));
        p.HandleKey(Ix.Key("Escape", true));
        p.HandleKey(Ix.Key("Escape", false));
        Assert.Equal(before, Prop(p, "s", "border-left-width"));

        p.OpenPicker(Ix.Id(p, "d"));
        Assert.Equal("7px", Prop(p, "d", "border-left-width"));
        Assert.Equal(before, Prop(p, "s", "border-left-width"));
        p.ClosePicker();
        Assert.NotEqual("7px", Prop(p, "d", "border-left-width"));
    }

    private static InteractivePage Forced(string body, SystemColorPalette? palette = null) =>
        InteractivePage.Create("<!DOCTYPE html><html><body style='margin:0'>" + body + "</body></html>",
            new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 300, Scrollbars = OneRender.Layout.ScrollbarMode.Hidden, Media = new MediaFeatures { ForcedColors = true }, SystemColors = palette ?? SystemColorPalette.ForcedDark });

    [Fact]
    public void ForcedColorAdjustNoneKeepsTheAuthorColorsOfTheElementAndItsDescendants()
    {
        InteractivePage p = Forced(
            "<div id=a style='color:#f00;background:#0f0;border:2px solid #00f'>a</div>" +
            "<div id=n style='forced-color-adjust:none'><p id=k style='color:#f00;background:#0f0;border:2px solid #00f;box-shadow:0 0 3px #000'>k</p></div>");
        Assert.Equal("rgb(255, 255, 255)", Prop(p, "a", "color"));
        Assert.Equal("rgb(0, 0, 0)", Prop(p, "a", "background-color"));
        Assert.Equal("none", Prop(p, "n", "forced-color-adjust"));
        Assert.Equal("rgb(255, 0, 0)", Prop(p, "k", "color")); // inherited: the descendant is left alone too
        Assert.Equal("rgb(0, 255, 0)", Prop(p, "k", "background-color"));
        Assert.Equal("rgb(0, 0, 255)", Prop(p, "k", "border-top-color"));
        Assert.NotEqual("none", Prop(p, "k", "box-shadow"));
    }

    [Fact]
    public void ForcedColorAdjustPreserveParentColorKeepsTheParentsForcedTextColor()
    {
        InteractivePage p = Forced("<div id=a><span id=b style='forced-color-adjust:preserve-parent-color;color:#f00;background:#0f0'>b</span></div>");
        Assert.Equal("rgb(255, 255, 255)", Prop(p, "b", "color")); // the parent's forced color, not the author's red
        Assert.Equal("rgb(0, 255, 0)", Prop(p, "b", "background-color")); // everything else is as none
    }

    [Fact]
    public void ForcedColorAdjustDoesNothingOutsideForcedColors()
    {
        InteractivePage p = InteractivePage.Create("<!DOCTYPE html><html><body><p id=p style='forced-color-adjust:none;color:#f00'>x</p></body></html>",
            new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 300 });
        Assert.Equal("rgb(255, 0, 0)", Prop(p, "p", "color"));
        Assert.Equal("none", Prop(p, "p", "forced-color-adjust"));
    }

    [Fact]
    public void AppRegionAnswersDragNoDragAndNoneAtAPoint()
    {
        InteractivePage p = InteractivePage.Create(
            "<!DOCTYPE html><html><body style='margin:0'><div id=bar style='app-region:drag;height:40px;position:relative'>" +
            "<button id=b style='app-region:no-drag;position:absolute;left:100px;top:5px;width:60px;height:30px'>x</button></div><div style='height:100px'>body</div></body></html>",
            new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 300, Scrollbars = OneRender.Layout.ScrollbarMode.Hidden });
        Assert.Equal(AppRegionKind.Drag, p.Layout.GetAppRegion(10, 10));
        Assert.Equal(AppRegionKind.NoDrag, p.Layout.GetAppRegion(120, 20));
        Assert.Equal(AppRegionKind.Drag, p.Layout.GetAppRegion(200, 20));
        Assert.Equal(AppRegionKind.None, p.Layout.GetAppRegion(10, 80));
        Assert.Equal("drag", Prop(p, "bar", "app-region"));
    }
}
