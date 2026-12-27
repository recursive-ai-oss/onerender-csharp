using System.Globalization;
using OneRender.Painting;
using RecursiveAI.OneHtml;

namespace OneRender.Interaction;

/// <summary>
/// How a host reports back for one open resource (see <see cref="MediaPlayerRequest.Sink"/>). Every method must be called on the page's
/// thread; a host that decodes elsewhere marshals to it first. Calls after the player was disposed are ignored.
/// </summary>
public sealed class MediaSink
{
    private readonly HtmlMediaElement _element;
    private readonly int _epoch;

    internal MediaSink(HtmlMediaElement element, int epoch)
    {
        _element = element;
        _epoch = epoch;
    }

    private bool Live => _element.IsCurrent(_epoch);

    /// <summary>The duration and the picture size are known: <c>durationchange</c> and <c>loadedmetadata</c> follow, and the element is laid out again when its size changed.</summary>
    /// <param name="durationSeconds">The duration in seconds; <see cref="double.PositiveInfinity"/> for a stream; NaN while unknown.</param>
    /// <param name="videoWidth">The width of the picture in pixels; 0 for audio.</param>
    /// <param name="videoHeight">The height of the picture in pixels; 0 for audio.</param>
    public void Metadata(double durationSeconds, int videoWidth, int videoHeight)
    {
        if (Live)
        {
            _element.OnMetadata(durationSeconds, Math.Max(0, videoWidth), Math.Max(0, videoHeight));
        }
    }

    /// <summary>How much of the resource the host can play now. The engine fires <c>loadeddata</c>, <c>canplay</c>, <c>canplaythrough</c>, <c>playing</c> and <c>waiting</c> for the steps it passes.</summary>
    /// <param name="state">The new ready state.</param>
    public void Ready(MediaReadyState state)
    {
        if (Live)
        {
            _element.OnReady(state);
        }
    }

    /// <summary>The playback position while the clock runs. The scrubber follows every call; <c>timeupdate</c> fires at most every 250 ms of media time.</summary>
    /// <param name="seconds">The position in seconds.</param>
    public void Time(double seconds)
    {
        if (Live)
        {
            _element.OnTime(seconds);
        }
    }

    /// <summary>The seek the engine asked for is done: <c>timeupdate</c> and <c>seeked</c> follow.</summary>
    public void Seeked()
    {
        if (Live)
        {
            _element.OnSeeked();
        }
    }

    /// <summary>The ranges the host has buffered, for <see cref="HtmlMediaElement.Buffered"/>.</summary>
    /// <param name="ranges">Sorted, disjoint ranges in seconds.</param>
    public void Buffered(ReadOnlySpan<MediaTimeRange> ranges)
    {
        if (Live)
        {
            _element.OnBuffered(ranges);
        }
    }

    /// <summary>
    /// The host is trying to fetch data and none is coming (HTML <c>stalled</c>): the element fires <c>stalled</c> and matches <c>:stalled</c> until the
    /// next <see cref="Buffered"/>, <see cref="Ready"/> that raises the ready state, or <see cref="Seeked"/>.
    /// </summary>
    public void Stalled()
    {
        if (Live)
        {
            _element.OnStalled();
        }
    }

    /// <summary>The current video frame. The same handle with new pixels is fine; only the video's box is damaged.</summary>
    /// <param name="frame">The image handle the page's image source understands.</param>
    public void Frame(ImageHandle frame)
    {
        if (Live)
        {
            _element.OnFrame(frame);
        }
    }

    /// <summary>Playback reached the end. The engine loops, or pauses and fires <c>pause</c> and <c>ended</c>.</summary>
    public void Ended()
    {
        if (Live)
        {
            _element.OnEnded();
        }
    }

    /// <summary>The resource failed. <see cref="MediaErrorCode.SrcNotSupported"/> while selecting makes the engine try the next candidate.</summary>
    /// <param name="code">The error.</param>
    /// <param name="message">A message for <see cref="HtmlMediaElement.ErrorMessage"/>.</param>
    public void Failed(MediaErrorCode code, string message = "")
    {
        if (Live)
        {
            _element.OnFailed(code, message ?? string.Empty);
        }
    }

    /// <summary>Full screen was entered or left, after <see cref="IMediaHost.SetFullscreen"/> or on the host's own initiative.</summary>
    /// <param name="on">True when the element is full screen.</param>
    public void FullscreenChanged(bool on)
    {
        if (Live)
        {
            _element.OnFullscreen(on);
        }
    }
}

/// <summary>
/// A <c>video</c> or <c>audio</c> element of an <see cref="InteractivePage"/>, with the script-free API of HTMLMediaElement (HTML §4.8.11):
/// the engine keeps the state, fires the events in the order the specification gives and asks the host (<see cref="IMediaHost"/>) to play.
/// Get one with <see cref="InteractivePage.GetMedia(Node)"/>. All members run on the page's thread.
/// </summary>
public sealed class HtmlMediaElement
{
    private const double TimeUpdateInterval = 0.25;

    private readonly InteractivePage _page;
    private IMediaPlayer? _player;
    private int _epoch;
    private bool _paused = true;
    private bool _ended;
    private bool _seeking;
    private bool _stalled;
    private bool _volumeLocked;
    private double _duration = double.NaN;
    private double _position;
    private double _lastTimeUpdate = double.NaN;
    private double _defaultStart = double.NaN;
    private double _volume = 1;
    private bool _muted;
    private bool _mutedInit;
    private double _rate = 1;
    private bool? _loop, _autoplay, _controls;
    private MediaReadyState _ready;
    private MediaNetworkState _network;
    private MediaErrorCode _error;
    private string _errorMessage = string.Empty;
    private string _currentSrc = string.Empty;
    private string _signature = "\u0000";
    private bool _loadedData;
    private bool _fullscreen;
    private MediaTimeRange[] _buffered = [];
    private int _videoWidth, _videoHeight;
    private ImageHandle? _frame;
    private Node _candidateSource;
    private int _candidateIndex;
    private readonly List<(string Type, Node Target, bool Done)> _events = [];
    private bool _draining;

    internal HtmlMediaElement(InteractivePage page, int index, bool isVideo)
    {
        _page = page;
        Index = index;
        IsVideo = isVideo;
    }

    // The element's node number in the page's current snapshot; the page renumbers it when the document changes.
    internal int Index { get; set; }

    // What the engine paints from: shared with the painter through the page.
    internal bool PaintDirty { get; set; }

    internal bool FrameDirty { get; set; }

    internal int PartHover { get; set; } = -1;

    internal int PartPress { get; set; } = -1;

    internal int PartFocus { get; set; } = -1;

    internal bool PointerInside { get; set; }

    internal bool BarHidden { get; set; }

    // The overflow menu: which one shows, its entries, the row the pointer or the arrow keys are on (-1 none) and the speed list's scroll offset.
    internal MediaMenuKind Menu { get; set; }

    internal MediaMenuItem[] MenuItems { get; set; } = [];

    internal int MenuHover { get; set; } = -1;

    internal double MenuScroll { get; set; }

    internal double LastMoveTime { get; set; }

    internal bool ScrubbingDrag { get; set; }

    internal ImageHandle? FrameHandle => _frame;

    internal bool InitializedMuted => _mutedInit;

    internal bool? ControlsOverride => _controls;

    // The press that is running began on a control, so its click is not a click on the picture.
    internal bool PressWasPart { get; set; }

    // Keyboard focus is on the element itself (the bar stays up while it is).
    internal bool Focused { get; set; }

    /// <summary>The element in the page's current document, or the null node when it left the document.</summary>
    public Node Element => _page.MediaNode(this);

    /// <summary>True for <c>video</c>, false for <c>audio</c>.</summary>
    public bool IsVideo { get; }

    /// <summary>Whether playback is paused (HTML <c>paused</c>); true until <see cref="Play"/>.</summary>
    public bool Paused => _paused;

    /// <summary>Whether playback reached the end and does not loop (<c>ended</c>).</summary>
    public bool Ended => _ended;

    /// <summary>Whether the host reported that data is not forthcoming (<c>:stalled</c>); cleared when data arrives.</summary>
    public bool IsStalled => _stalled;

    /// <summary>
    /// Whether the user agent prevents the page from changing the volume (<c>:volume-locked</c>, Selectors 4), as on a device whose volume is
    /// fixed. The host sets it; the engine only reports it to style.
    /// </summary>
    public bool VolumeLocked
    {
        get => _volumeLocked;
        set
        {
            if (_volumeLocked != value)
            {
                _volumeLocked = value;
                Touch();
            }
        }
    }

    /// <summary>
    /// Whether the element is waiting for data it needs to keep playing (<c>:buffering</c>, Selectors 4): it has a resource, is not paused or
    /// ended and has no error, but has no data past the current frame.
    /// </summary>
    public bool IsBuffering => !_paused && !_ended && _error == MediaErrorCode.None && _player is not null && _ready <= MediaReadyState.CurrentData;

    /// <summary>Whether a seek is in progress (<c>seeking</c>).</summary>
    public bool Seeking => _seeking;

    /// <summary>True while the element plays: not paused, not ended, enough data and no error (the <c>:playing</c> state of Selectors 4).</summary>
    public bool IsPlaying => !_paused && !_ended && _ready >= MediaReadyState.FutureData && _error == MediaErrorCode.None;

    /// <summary>The duration in seconds; NaN until the metadata is known, infinity for a stream.</summary>
    public double Duration => _duration;

    /// <summary>The current playback position in seconds. Setting it seeks (HTML <c>currentTime</c>); before the metadata is known it sets the position playback starts at.</summary>
    public double CurrentTime
    {
        get => double.IsNaN(_defaultStart) ? _position : _defaultStart;
        set => Seek(value);
    }

    /// <summary>How much data the element has (<c>readyState</c>).</summary>
    public MediaReadyState ReadyState => _ready;

    /// <summary>What the element is doing with the resource (<c>networkState</c>).</summary>
    public MediaNetworkState NetworkState => _network;

    /// <summary>The code of the last error, or <see cref="MediaErrorCode.None"/>.</summary>
    public MediaErrorCode Error => _error;

    /// <summary>The message the host gave with the last error, or the empty string.</summary>
    public string ErrorMessage => _errorMessage;

    /// <summary>The address of the resource the element chose, or the empty string (<c>currentSrc</c>).</summary>
    public string CurrentSrc => _currentSrc;

    /// <summary>The volume, 0 to 1. Setting it fires <c>volumechange</c> when it changed.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is outside 0 to 1 or not a number (the DOM's IndexSizeError).</exception>
    public double Volume
    {
        get => _volume;
        set
        {
            if (!(value >= 0 && value <= 1))
            {
                throw new ArgumentOutOfRangeException(nameof(value), "The volume is 0 to 1.");
            }

            if (_volume != value)
            {
                _volume = value;
                _player?.SetVolume(value);
                Queue("volumechange");
                Touch();
                Drain();
            }
        }
    }

    /// <summary>Whether the audio is muted. Setting it fires <c>volumechange</c> when it changed.</summary>
    public bool Muted
    {
        get => _muted;
        set
        {
            if (_muted != value)
            {
                _muted = value;
                _player?.SetMuted(value);
                Queue("volumechange");
                Touch();
                Drain();
            }
        }
    }

    /// <summary>The playback rate; 1 is normal speed. Setting it fires <c>ratechange</c> when it changed.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is not a finite number above 0.</exception>
    public double PlaybackRate
    {
        get => _rate;
        set
        {
            if (!(value > 0 && double.IsFinite(value)))
            {
                throw new ArgumentOutOfRangeException(nameof(value), "The playback rate must be above 0.");
            }

            if (_rate != value)
            {
                _rate = value;
                _player?.SetPlaybackRate(value);
                Queue("ratechange");
                Drain();
            }
        }
    }

    /// <summary>Whether playback restarts at the end: the <c>loop</c> attribute until a value is set here.</summary>
    public bool Loop
    {
        get => _loop ?? _page.MediaAttribute(this, "loop");
        set => _loop = value;
    }

    /// <summary>Whether playback starts as soon as it can: the <c>autoplay</c> attribute until a value is set here.</summary>
    public bool Autoplay
    {
        get => _autoplay ?? _page.MediaAttribute(this, "autoplay");
        set => _autoplay = value;
    }

    /// <summary>Whether the element shows its built-in controls: the <c>controls</c> attribute until a value is set here. Setting it lays the page out again.</summary>
    public bool Controls
    {
        get => _controls ?? _page.MediaAttribute(this, "controls");
        set
        {
            if (Controls != value)
            {
                _controls = value;
                _page.MediaRelayout(this);
            }
        }
    }

    /// <summary>The ranges the host reported as buffered.</summary>
    public IReadOnlyList<MediaTimeRange> Buffered => _buffered;

    /// <summary>The picture width in pixels once the metadata is known, else 0.</summary>
    public int VideoWidth => _videoWidth;

    /// <summary>The picture height in pixels once the metadata is known, else 0.</summary>
    public int VideoHeight => _videoHeight;

    /// <summary>Whether the element is full screen, as the host reported.</summary>
    public bool Fullscreen => _fullscreen;

    // ------------------------------------------------------------------ painting state

    internal bool HasFrame => _frame is not null;

    internal double Position => _position;

    internal bool ControlsEnabled => _ready >= MediaReadyState.Metadata && _error == MediaErrorCode.None;

    internal void Touch()
    {
        PaintDirty = true;
        _page.MediaPaintChanged();
        _page.MediaStateTouched(this);
    }

    // The states the page's style rules can ask for, as bits of FormStateKind.Playing..VolumeLocked (bit 0 is Playing).
    internal int HostStateBits() =>
        (IsPlaying ? 1 : 0) | (_paused ? 2 : 0) | (_seeking ? 4 : 0) | (IsBuffering ? 8 : 0) | (_stalled ? 16 : 0) | (_muted ? 32 : 0) | (_volumeLocked ? 64 : 0);

    // What the page last gave the style engine.
    internal int AppliedHostStates { get; set; }

    internal void OnStalled()
    {
        if (_stalled)
        {
            return;
        }

        _stalled = true;
        Queue("stalled");
        Touch();
        Drain();
    }

    // ------------------------------------------------------------------ the API

    /// <summary>Asks the host to start or continue playing (HTML <c>play()</c>): loads when nothing is loaded, fires <c>play</c>, then <c>playing</c> or <c>waiting</c>.</summary>
    public void Play()
    {
        if (_error == MediaErrorCode.SrcNotSupported && _network == MediaNetworkState.NoSource)
        {
            return;
        }

        if (_network == MediaNetworkState.Empty)
        {
            Load();
        }

        if (_paused)
        {
            _paused = false;
            if (_ended)
            {
                Seek(0);
            }

            Queue("play");
            Queue(_ready <= MediaReadyState.CurrentData ? "waiting" : "playing");
            Touch();
        }

        _player?.Play();
        Drain();
    }

    /// <summary>Pauses (HTML <c>pause()</c>): fires <c>timeupdate</c> and <c>pause</c> when it was playing.</summary>
    public void Pause()
    {
        if (!_paused)
        {
            _paused = true;
            _player?.Pause();
            Queue("timeupdate");
            Queue("pause");
            Touch();
        }

        Drain();
    }

    /// <summary>Starts the load algorithm again (HTML <c>load()</c>): drops the resource, fires <c>emptied</c> when there was one and selects a source anew.</summary>
    public void Load()
    {
        Abort(true);
        _signature = _page.MediaSignature(this);
        SelectResource();
        Drain();
    }

    /// <summary>Asks the host whether it can play a type (HTML <c>canPlayType()</c>).</summary>
    /// <param name="type">A MIME type, with an optional codecs parameter.</param>
    /// <returns>The host's answer; <see cref="MediaCanPlay.No"/> with no host.</returns>
    public MediaCanPlay CanPlayType(string type)
    {
        ArgumentNullException.ThrowIfNull(type);
        return _page.MediaHost?.CanPlayType(type) ?? MediaCanPlay.No;
    }

    /// <summary>Asks the host to enter or leave full screen. The element changes only when the host reports it with <see cref="MediaSink.FullscreenChanged"/>.</summary>
    /// <param name="on">True to enter, false to leave.</param>
    /// <returns>False when there is no host or it declined, or the element is not a <c>video</c>.</returns>
    public bool SetFullscreen(bool on)
    {
        Node el = Element;
        return IsVideo && !el.IsNull && _page.MediaHost is { } h && h.SetFullscreen(el, on);
    }

    /// <summary>
    /// Tells the page that <see cref="IMediaHost.FeaturesFor"/> answers differently for this element now: an open overflow menu closes and the
    /// controls are painted again (<see cref="InteractivePage.MediaPaintNeeded"/>).
    /// </summary>
    public void FeaturesChanged()
    {
        Menu = MediaMenuKind.None;
        MenuHover = -1;
        Touch();
    }

    internal MediaOffer Offer()
    {
        Node el = Element;
        return MediaOffer.Of(_page.MediaHost, el, IsVideo, el.IsNull ? 0 : MediaOffer.ControlsList(el.GetAttribute("controlslist")));
    }

    // The full-screen button does nothing when the host or the element's controlslist rules full screen out; leaving it is always possible.
    internal bool FullscreenRefused => !_fullscreen && !Offer().Fullscreen;

    private bool HostOwnsElement => _page.MediaHost is { OwnsMediaElements: true };

    // ------------------------------------------------------------------ seeking

    private void Seek(double t)
    {
        if (double.IsNaN(t))
        {
            return;
        }

        if (_ready == MediaReadyState.Nothing)
        {
            _defaultStart = Math.Max(0, t);
            _position = _defaultStart;
            Touch();
            return;
        }

        double end = double.IsNaN(_duration) ? 0 : _duration;
        t = Math.Clamp(t, 0, end);
        _ended = false;
        _seeking = true;
        _position = t;
        Queue("seeking");
        _player?.Seek(t);
        Touch();
        Drain();
    }

    internal void SeekFromControls(double t) => Seek(t);

    // ------------------------------------------------------------------ resource selection (HTML §4.8.11.5)

    private void Abort(bool fireEvents)
    {
        bool had = _network != MediaNetworkState.Empty;
        _epoch++;
        if (_player is { } p)
        {
            _player = null;
            try
            {
                p.Dispose();
            }
            catch (Exception) when (!fireEvents)
            {
                // A player that fails to close must not stop the element being torn down.
            }
        }

        if (fireEvents && had)
        {
            if (_network is MediaNetworkState.Loading or MediaNetworkState.Idle && _ready == MediaReadyState.Nothing)
            {
                Queue("abort");
            }

            Queue("emptied");
        }

        _network = MediaNetworkState.Empty;
        _ready = MediaReadyState.Nothing;
        _loadedData = false;
        _duration = double.NaN;
        _position = 0;
        _defaultStart = double.NaN;
        _lastTimeUpdate = double.NaN;
        _seeking = false;
        _ended = false;
        _error = MediaErrorCode.None;
        _errorMessage = string.Empty;
        _currentSrc = string.Empty;
        _buffered = [];
        _frame = null;
        int w = _videoWidth, h = _videoHeight;
        _videoWidth = _videoHeight = 0;
        if (!_paused && fireEvents)
        {
            _paused = true;
        }

        if (w != 0 || h != 0)
        {
            _page.MediaRelayout(this);
        }

        Touch();
    }

    // Called by the page when the element appears, or when its src or its source children changed.
    internal void Sync(string signature)
    {
        if (string.Equals(signature, _signature, StringComparison.Ordinal))
        {
            return;
        }

        bool first = _signature == "\u0000";
        if (first)
        {
            _muted = _mutedInit = _page.MediaAttribute(this, "muted");
        }

        _signature = signature;
        Abort(!first);
        SelectResource();
        Drain();
    }

    private void SelectResource()
    {
        Node el = Element;
        if (el.IsNull || _page.MediaHost is null)
        {
            // With no host nothing can load; the element waits (setting a host loads it) and shows its poster and disabled controls.
            _network = MediaNetworkState.Empty;
            return;
        }

        string? src = el.GetAttribute("src");
        _candidateIndex = 0;
        if (src is null && !InteractivePage.MediaHasSourceChildren(el))
        {
            _network = MediaNetworkState.Empty;
            return;
        }

        Queue("loadstart");
        _network = MediaNetworkState.Loading;
        if (src is not null)
        {
            string url = src.Length == 0 ? string.Empty : _page.MediaResolve(src);
            if (url.Length == 0 || !TryOpen(url, string.Empty, default))
            {
                FailSource();
            }

            return;
        }

        TryNextSource();
    }

    private void TryNextSource()
    {
        Node el = Element;
        while (_page.MediaNextSource(el, ref _candidateIndex, out Node source, out string url, out string type, out string media))
        {
            if (type.Length > 0 && (_page.MediaHost?.CanPlayType(type) ?? MediaCanPlay.No) == MediaCanPlay.No)
            {
                continue;
            }

            if (media.Length > 0 && !_page.MediaQueryMatches(media))
            {
                continue;
            }

            if (TryOpen(url, type, source))
            {
                return;
            }

            Queue("error", source);
        }

        _network = MediaNetworkState.NoSource;
        Touch();
    }

    private bool TryOpen(string url, string type, Node source)
    {
        if (_page.MediaHost is not { } host)
        {
            return false;
        }

        Node el = Element;
        // The resource selection algorithm sets currentSrc to the resolved address before it fetches, so it names the candidate
        // that was tried also when the host cannot open it or the fetch fails.
        _currentSrc = url;
        var request = new MediaPlayerRequest(el, IsVideo, url, type, !string.Equals(el.GetAttribute("preload"), "none", StringComparison.OrdinalIgnoreCase), new MediaSink(this, _epoch));
        IMediaPlayer? player;
        try
        {
            player = host.Open(request);
        }
        catch (Exception) when (InteractivePage.MediaHostFault())
        {
            player = null;
        }

        if (player is null)
        {
            return false;
        }

        _candidateSource = source;
        _player = player;
        player.SetVolume(_volume);
        player.SetMuted(_muted);
        if (_rate != 1)
        {
            player.SetPlaybackRate(_rate);
        }

        if (!_paused)
        {
            player.Play();
        }

        return true;
    }

    private void FailSource()
    {
        _error = MediaErrorCode.SrcNotSupported;
        _errorMessage = "The resource is not supported.";
        _network = MediaNetworkState.NoSource;
        Queue("error");
        Touch();
    }

    // ------------------------------------------------------------------ what the host reports

    internal bool IsCurrent(int epoch) => epoch == _epoch && _player is not null;

    internal void OnMetadata(double duration, int w, int h)
    {
        bool first = _ready == MediaReadyState.Nothing;
        bool durationChanged = !(_duration == duration || (double.IsNaN(_duration) && double.IsNaN(duration)));
        _duration = duration;
        bool sizeChanged = w != _videoWidth || h != _videoHeight;
        _videoWidth = w;
        _videoHeight = h;
        if (first)
        {
            _ready = MediaReadyState.Metadata;
            _network = MediaNetworkState.Idle;
        }

        if (durationChanged || first)
        {
            Queue("durationchange");
        }

        if (first)
        {
            Queue("loadedmetadata");
            if (!double.IsNaN(_defaultStart))
            {
                double start = _defaultStart;
                _defaultStart = double.NaN;
                Seek(start);
            }
        }

        if (sizeChanged)
        {
            _page.MediaRelayout(this);
        }

        Touch();
        Drain();
    }

    internal void OnReady(MediaReadyState state)
    {
        if (state == _ready)
        {
            return;
        }

        MediaReadyState old = _ready;
        if (state > old)
        {
            _stalled = false;
            for (MediaReadyState s = old + 1; s <= state; s++)
            {
                StepUp(s);
            }
        }
        else
        {
            _ready = state;
            if (old >= MediaReadyState.FutureData && state <= MediaReadyState.CurrentData && !_paused && !_ended && _error == MediaErrorCode.None)
            {
                Queue("timeupdate");
                Queue("waiting");
            }
        }

        Touch();
        Drain();
    }

    private void StepUp(MediaReadyState s)
    {
        MediaReadyState before = _ready;
        _ready = s;
        switch (s)
        {
            case MediaReadyState.Metadata:
                _network = MediaNetworkState.Idle;
                Queue("loadedmetadata");
                break;
            case MediaReadyState.CurrentData:
                if (!_loadedData)
                {
                    _loadedData = true;
                    Queue("loadeddata");
                }

                break;
            case MediaReadyState.FutureData:
                if (!_loadedData)
                {
                    _loadedData = true;
                    Queue("loadeddata");
                }

                if (before < MediaReadyState.FutureData)
                {
                    Queue("canplay");
                    if (!_paused)
                    {
                        Queue("playing");
                    }
                    else if (Autoplay && !_ended && !HostOwnsElement)
                    {
                        _paused = false;
                        Queue("play");
                        Queue("playing");
                        _player?.Play();
                    }
                }

                break;
            case MediaReadyState.EnoughData:
                if (before < MediaReadyState.FutureData)
                {
                    StepUp(MediaReadyState.FutureData);
                    _ready = s;
                }

                Queue("canplaythrough");
                break;
        }
    }

    internal void OnTime(double seconds)
    {
        if (_seeking || !double.IsFinite(seconds))
        {
            return;
        }

        double end = double.IsNaN(_duration) ? seconds : _duration;
        _position = Math.Clamp(seconds, 0, end);
        if (double.IsNaN(_lastTimeUpdate) || Math.Abs(_position - _lastTimeUpdate) >= TimeUpdateInterval)
        {
            _lastTimeUpdate = _position;
            Queue("timeupdate");
        }

        Touch();
        Drain();
    }

    internal void OnSeeked()
    {
        if (!_seeking)
        {
            return;
        }

        _seeking = false;
        _stalled = false;
        _lastTimeUpdate = _position;
        Queue("timeupdate");
        Queue("seeked");
        Touch();
        Drain();
    }

    internal void OnBuffered(ReadOnlySpan<MediaTimeRange> ranges)
    {
        _stalled = false;
        _buffered = ranges.ToArray();
        Touch();
        Queue("progress");
        Drain();
    }

    internal void OnFrame(ImageHandle frame)
    {
        _frame = frame;
        FrameDirty = true;
        Touch();
    }

    internal void OnEnded()
    {
        if (Loop && !double.IsNaN(_duration) && !HostOwnsElement)
        {
            _position = 0;
            _seeking = true;
            Queue("seeking");
            _player?.Seek(0);
            _player?.Play();
            Touch();
            Drain();
            return;
        }

        _position = double.IsNaN(_duration) ? _position : _duration;
        _ended = true;
        _lastTimeUpdate = _position;
        Queue("timeupdate");
        if (!_paused)
        {
            _paused = true;
            Queue("pause");
        }

        Queue("ended");
        Touch();
        Drain();
    }

    internal void OnFailed(MediaErrorCode code, string message)
    {
        if (code == MediaErrorCode.None)
        {
            return;
        }

        if (code == MediaErrorCode.SrcNotSupported && _ready == MediaReadyState.Nothing)
        {
            // HTML §4.8.11.5: a candidate the host cannot play is skipped; the element fails only when none is left.
            Node failed = _candidateSource;
            _epoch++;
            IMediaPlayer? p = _player;
            _player = null;
            p?.Dispose();
            if (!failed.IsNull)
            {
                Queue("error", failed);
                TryNextSource();
            }
            else
            {
                FailSource();
            }

            Drain();
            return;
        }

        _error = code;
        _errorMessage = message;
        _network = _ready == MediaReadyState.Nothing ? MediaNetworkState.Empty : MediaNetworkState.Idle;
        Queue("error");
        Touch();
        Drain();
    }

    internal void OnFullscreen(bool on)
    {
        if (_fullscreen != on)
        {
            _fullscreen = on;
            Queue("fullscreenchange");
            Touch();
            Drain();
        }
    }

    // ------------------------------------------------------------------ events, in the order they were queued

    private void Queue(string type, Node target = default) => _events.Add((type, target, false));

    private void Drain()
    {
        if (_draining)
        {
            return;
        }

        _draining = true;
        try
        {
            for (int i = 0; i < _events.Count; i++)
            {
                (string type, Node target, _) = _events[i];
                _page.MediaFire(this, type, target);
            }
        }
        finally
        {
            _events.Clear();
            _draining = false;
        }
    }

    internal void Dispose()
    {
        Abort(false);
        _events.Clear();
    }

    internal static string FormatTime(double seconds)
    {
        if (!double.IsFinite(seconds) || seconds < 0)
        {
            seconds = 0;
        }

        long total = (long)Math.Floor(seconds);
        long h = total / 3600, m = total / 60 % 60, s = total % 60;
        return h > 0
            ? string.Create(CultureInfo.InvariantCulture, $"{h}:{m:00}:{s:00}")
            : string.Create(CultureInfo.InvariantCulture, $"{m}:{s:00}");
    }
}
