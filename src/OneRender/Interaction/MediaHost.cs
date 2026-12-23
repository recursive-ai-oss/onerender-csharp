using RecursiveAI.OneHtml;

namespace OneRender.Interaction;

/// <summary>How well the host expects to play a MIME type (HTML §4.8.11.7, <c>canPlayType</c>).</summary>
public enum MediaCanPlay : byte
{
    /// <summary>The type cannot be played (the empty string in script).</summary>
    No,

    /// <summary>The host cannot tell without trying (<c>"maybe"</c>).</summary>
    Maybe,

    /// <summary>The host is confident it can play the type, codecs included (<c>"probably"</c>).</summary>
    Probably,
}

/// <summary>The <c>networkState</c> of a media element (HTML §4.8.11.5); the numbers are the DOM's.</summary>
public enum MediaNetworkState : byte
{
    /// <summary>No source has been chosen yet.</summary>
    Empty = 0,

    /// <summary>A resource is chosen and the element is not fetching.</summary>
    Idle = 1,

    /// <summary>The host is loading data.</summary>
    Loading = 2,

    /// <summary>No usable resource was found.</summary>
    NoSource = 3,
}

/// <summary>The <c>readyState</c> of a media element (HTML §4.8.11.7); the numbers are the DOM's.</summary>
public enum MediaReadyState : byte
{
    /// <summary>Nothing is known about the resource.</summary>
    Nothing = 0,

    /// <summary>Duration and dimensions are known.</summary>
    Metadata = 1,

    /// <summary>The frame at the current position is available, the next one is not.</summary>
    CurrentData = 2,

    /// <summary>Enough data to play a little way.</summary>
    FutureData = 3,

    /// <summary>Enough data to play to the end without stalling.</summary>
    EnoughData = 4,
}

/// <summary>The <c>code</c> of a <c>MediaError</c> (HTML §4.8.11.9).</summary>
public enum MediaErrorCode : byte
{
    /// <summary>No error.</summary>
    None = 0,

    /// <summary>Fetching was aborted by the user.</summary>
    Aborted = 1,

    /// <summary>A network error stopped the fetch.</summary>
    Network = 2,

    /// <summary>The resource could not be decoded.</summary>
    Decode = 3,

    /// <summary>The resource is not supported, or no host plays it.</summary>
    SrcNotSupported = 4,
}

/// <summary>A span of the resource, in seconds, as a <c>TimeRanges</c> entry.</summary>
/// <param name="Start">Where the span starts.</param>
/// <param name="End">Where the span ends.</param>
public readonly record struct MediaTimeRange(double Start, double End);

/// <summary>What a host can do for the built-in controls beyond playing; the overflow menu only offers what the host says it can.</summary>
[Flags]
public enum MediaHostFeatures : byte
{
    /// <summary>Nothing beyond playing.</summary>
    None = 0,

    /// <summary>The player honours <see cref="IMediaPlayer.SetPlaybackRate"/>, so the menu offers playback speed.</summary>
    PlaybackRate = 1,

    /// <summary>The host can show a video in a floating window (<see cref="IMediaHost.SetPictureInPicture"/>), so the menu offers picture in picture.</summary>
    PictureInPicture = 2,

    /// <summary>
    /// The host can show the element full screen (<see cref="IMediaHost.SetFullscreen"/>), so the full-screen button is enabled. Read from
    /// <see cref="IMediaHost.FeaturesFor"/> only, whose default includes it.
    /// </summary>
    Fullscreen = 4,
}

/// <summary>
/// What a page asks of its host to play <c>video</c> and <c>audio</c>: say which types it can play and open a player for a chosen resource.
/// The engine owns the element (selection of the resource, events, controls, layout, painting); the host owns loading, decoding and the clock.
/// Set it on <see cref="InteractivePage.MediaHost"/>. All members run on the page's thread.
/// </summary>
public interface IMediaHost
{
    /// <summary>
    /// Whether the host can play <paramref name="type"/>, a MIME type with an optional <c>codecs</c> parameter (HTML §4.8.11.7). The engine uses it
    /// for <c>canPlayType</c> and to skip a <c>source</c> whose <c>type</c> is <see cref="MediaCanPlay.No"/>.
    /// </summary>
    /// <param name="type">The MIME type as written.</param>
    /// <returns>The host's answer; the default is <see cref="MediaCanPlay.No"/>.</returns>
    MediaCanPlay CanPlayType(string type) => MediaCanPlay.No;

    /// <summary>
    /// The engine chose a resource for an element. Return a player, or null to decline it: the engine then reports the failure the way HTML's
    /// resource selection does (an <c>error</c> event on the <c>source</c> element or on the media element, and the next candidate).
    /// </summary>
    /// <param name="request">What to open and where to report.</param>
    /// <returns>The player, owned by the engine until it calls <see cref="IDisposable.Dispose"/>; null to decline.</returns>
    IMediaPlayer? Open(MediaPlayerRequest request);

    /// <summary>
    /// Enters or leaves full screen for an element (the controls' full-screen button, or <see cref="HtmlMediaElement.Fullscreen"/>).
    /// </summary>
    /// <param name="element">The <c>video</c> element.</param>
    /// <param name="enter">True to enter, false to leave.</param>
    /// <returns>True when the host takes the request and will report the outcome with <see cref="MediaSink.FullscreenChanged"/>; false to decline.</returns>
    bool SetFullscreen(Node element, bool enter) => false;

    /// <summary>What the host can do for the overflow menu. The default is playback speed only; a host that cannot change the rate returns <see cref="MediaHostFeatures.None"/>.</summary>
    MediaHostFeatures Features => MediaHostFeatures.PlaybackRate;

    /// <summary>
    /// Shows a video in a floating window or brings it back (the overflow menu's picture-in-picture entry). Only asked when <see cref="Features"/>
    /// includes <see cref="MediaHostFeatures.PictureInPicture"/>.
    /// </summary>
    /// <param name="element">The <c>video</c> element.</param>
    /// <param name="enter">True to float it, false to bring it back.</param>
    /// <returns>True when the host takes the request; false when it cannot now (the entry then does nothing).</returns>
    bool SetPictureInPicture(Node element, bool enter) => false;

    /// <summary>
    /// What the host can do for one element. The default is <see cref="Features"/> plus <see cref="MediaHostFeatures.Fullscreen"/>; a host that
    /// cannot show an element full screen leaves the flag out, and the button is drawn disabled and does nothing. An answer that takes away the
    /// last entry of the overflow menu takes the overflow button away too. The element's <c>controlslist</c> attribute narrows the answer further.
    /// Asked whenever the element is painted or its controls are used, so keep it cheap; call <see cref="HtmlMediaElement.FeaturesChanged"/> when
    /// the answer for an element changes.
    /// </summary>
    /// <param name="element">The <c>video</c> or <c>audio</c> element.</param>
    /// <returns>The features for that element.</returns>
    MediaHostFeatures FeaturesFor(Node element) => Features | MediaHostFeatures.Fullscreen;

    /// <summary>
    /// True when the host has its own media element behind the player and reports the media events itself. The page then fires none of them
    /// (<c>play</c>, <c>pause</c>, <c>timeupdate</c>, <c>volumechange</c>, <c>error</c>, <c>fullscreenchange</c> and the rest) and neither starts
    /// (<c>autoplay</c>) nor restarts (<c>loop</c>) playback on its own. It still keeps the state for the controls, layout and style, which the
    /// host brings up to date with the <see cref="MediaSink"/> and the members of <see cref="HtmlMediaElement"/>; those call the player back, so
    /// <see cref="IMediaPlayer"/> must accept being told what it already does. The default is false.
    /// </summary>
    bool OwnsMediaElements => false;
}

/// <summary>What the engine hands the host to open one resource.</summary>
public sealed class MediaPlayerRequest
{
    internal MediaPlayerRequest(Node element, bool isVideo, string url, string type, bool preload, MediaSink sink)
    {
        Element = element;
        IsVideo = isVideo;
        Url = url;
        Type = type;
        Preload = preload;
        Sink = sink;
    }

    /// <summary>The <c>video</c> or <c>audio</c> element.</summary>
    public Node Element { get; }

    /// <summary>True for <c>video</c>, false for <c>audio</c>.</summary>
    public bool IsVideo { get; }

    /// <summary>The address, resolved against the document's base address (<c>data:</c>, <c>file:</c>, <c>http(s):</c> or an application resource).</summary>
    public string Url { get; }

    /// <summary>The <c>type</c> of the <c>source</c> element that named the resource, or the empty string (the host sniffs the content).</summary>
    public string Type { get; }

    /// <summary>False for <c>preload="none"</c>: the host should read nothing beyond what <see cref="IMediaPlayer.Play"/> or a seek asks for until then.</summary>
    public bool Preload { get; }

    /// <summary>How the host reports back; stops being honoured once the player is disposed.</summary>
    public MediaSink Sink { get; }
}

/// <summary>What the engine asks of one open resource. Disposing it means the element dropped the resource.</summary>
public interface IMediaPlayer : IDisposable
{
    /// <summary>Starts or continues the clock; the host reports the position with <see cref="MediaSink.Time"/> as it advances.</summary>
    void Play();

    /// <summary>Stops the clock.</summary>
    void Pause();

    /// <summary>Moves to a position, already clamped to the duration; the host answers with <see cref="MediaSink.Seeked"/>.</summary>
    /// <param name="seconds">The new position.</param>
    void Seek(double seconds);

    /// <summary>Sets the volume, 0 to 1. Mute is separate.</summary>
    /// <param name="volume">The volume.</param>
    void SetVolume(double volume);

    /// <summary>Mutes or unmutes without changing the volume.</summary>
    /// <param name="muted">True to mute.</param>
    void SetMuted(bool muted);

    /// <summary>Sets the playback rate; 1 is normal speed.</summary>
    /// <param name="rate">The rate, above 0.</param>
    void SetPlaybackRate(double rate);
}
