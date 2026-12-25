using OneRender.Tree;
using RecursiveAI.OneHtml.Css;

namespace OneRender.Interaction;

/// <summary>Receives a change of the host's media features, after the page follows the new ones.</summary>
/// <param name="page">The page.</param>
/// <param name="previous">The features before the change.</param>
/// <param name="current">The features now.</param>
public delegate void MediaChangedHandler(InteractivePage page, MediaFeatures previous, MediaFeatures current);

/// <summary>Receives a change in whether a <see cref="MediaQueryWatch"/> matches.</summary>
/// <param name="watch">The watch, whose <see cref="MediaQueryWatch.Matches"/> is the new answer.</param>
public delegate void MediaQueryChangedHandler(MediaQueryWatch watch);

/// <summary>
/// A media query list a page keeps up to date (CSSOM View §4.2, <c>matchMedia()</c>): <see cref="Matches"/> answers for the page's media features
/// and <see cref="Changed"/> is raised once each time that answer flips. A script runtime wraps it in its <c>MediaQueryList</c> and queues
/// the <c>change</c> event from the handler.
/// </summary>
public sealed class MediaQueryWatch
{
    private readonly MediaQueryList _list;
    private InteractivePage? _page;

    internal MediaQueryWatch(InteractivePage page, string media, MediaQueryList list, bool matches)
    {
        _page = page;
        Media = media;
        _list = list;
        Matches = matches;
    }

    /// <summary>The query text as given to <see cref="InteractivePage.MatchMedia"/> (CSSOM View: the serialized form; an unparseable query is <c>not all</c>).</summary>
    public string Media { get; }

    /// <summary>Whether the query matches the page's media features now.</summary>
    public bool Matches { get; internal set; }

    /// <summary>Raised when <see cref="Matches"/> flipped, after the page has restyled for the change that caused it.</summary>
    public event MediaQueryChangedHandler? Changed;

    /// <summary>Stops the page updating this watch and raising <see cref="Changed"/>. Safe to call again and from a handler.</summary>
    public void Close()
    {
        _page?.RemoveWatch(this);
        _page = null;
    }

    internal bool Evaluate(MediaFeatures features)
    {
        bool now = _list.Matches(features);
        if (now == Matches)
        {
            return false;
        }

        Matches = now;
        Changed?.Invoke(this);
        return true;
    }
}

public sealed partial class InteractivePage
{
    /// <summary>The most media query watches a page keeps; <see cref="MatchMedia"/> throws past it.</summary>
    public const int MaxMediaQueryWatches = 4096;

    private readonly List<MediaQueryWatch> _watches = [];
    private bool _mediaPending;
    private MediaFeatures? _mediaBefore;

    // The features the cascade was last brought up to date for, viewport included; null until the first change.
    private MediaFeatures? _hostMedia;

    private MediaFeatures CurrentMedia => _hostMedia ?? StyleContext.Media;

    /// <summary>The system colors the page was given (<see cref="HtmlPageOptions.SystemColors"/> or <see cref="SetMedia"/>); the engine's own when the host set none.</summary>
    public SystemColorPalette SystemColors => _options.SystemColors ?? SystemColorPalette.Default;

    /// <summary>
    /// Raised by <see cref="SetMedia"/> when the media features changed, after the page follows them and before the call returns. Not raised for a call that changes nothing,
    /// and not for a viewport change (see <see cref="ViewportChanged"/>).
    /// </summary>
    public event MediaChangedHandler? MediaChanged;

    /// <summary>
    /// Starts a media query list that the page keeps current (CSSOM View §4.2, <c>window.matchMedia()</c>).
    /// </summary>
    /// <param name="query">A media query list in CSS syntax. One that does not parse matches nothing, as <c>not all</c> does.</param>
    /// <returns>The watch; <see cref="MediaQueryWatch.Matches"/> is the answer now. Close it when done: the page keeps every open watch up to date.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="query"/> is null.</exception>
    /// <exception cref="InvalidOperationException">The page already keeps <see cref="MaxMediaQueryWatches"/> watches.</exception>
    public MediaQueryWatch MatchMedia(string query)
    {
        ArgumentNullException.ThrowIfNull(query);
        if (_watches.Count >= MaxMediaQueryWatches)
        {
            throw new InvalidOperationException("The page already keeps " + MaxMediaQueryWatches.ToString(System.Globalization.CultureInfo.InvariantCulture) + " media query watches.");
        }

        MediaQueryList list = MediaQueryList.Parse(query);
        var watch = new MediaQueryWatch(this, query, list, list.Matches(MediaEnvironment));
        _watches.Add(watch);
        return watch;
    }

    internal void RemoveWatch(MediaQueryWatch watch) => _watches.Remove(watch);

    // Each open watch whose answer flipped raises its event once, in the order the watches were made.
    private void EvaluateWatches()
    {
        if (_watches.Count == 0)
        {
            return;
        }

        MediaFeatures features = MediaEnvironment;
        for (int i = 0; i < _watches.Count; i++)
        {
            MediaQueryWatch w = _watches[i];
            w.Evaluate(features);
            if (i < _watches.Count && !ReferenceEquals(_watches[i], w))
            {
                i--;
            }
        }
    }

    /// <summary>
    /// Gives the page a new media environment, in place: the object, its listeners, focus, hover and active state, form state (values, checkedness, selection,
    /// caret and any IME composition), scroll positions, node identity and running animations carry over, as with <see cref="SetViewport"/>.
    /// </summary>
    /// <remarks>
    /// <list type="bullet">
    /// <item><description>The user-preference and interaction features (Media Queries 5: <c>prefers-color-scheme</c>, <c>prefers-reduced-motion</c>, <c>prefers-reduced-transparency</c>,
    /// <c>prefers-reduced-data</c>, <c>prefers-contrast</c>, <c>forced-colors</c>, <c>hover</c>, <c>any-hover</c>, <c>pointer</c>, <c>any-pointer</c>, <c>color</c>) are evaluated again,
    /// so rules that switch on or off restyle their elements, a <c>color-scheme</c> that lists both schemes follows <see cref="MediaFeatures.ColorScheme"/>, and native controls
    /// and system colors take the new scheme. The size, ratio and media type in <paramref name="media"/> are ignored; <see cref="SetViewport"/> owns them.</description></item>
    /// <item><description><see cref="MediaFeatures.ForcedColors"/> true switches forced colors mode on (CSS Color Adjust 1 §3): colors that are not system colors compute to system colors, shadows and gradients
    /// compute to none, and <c>color-scheme</c> to <c>light dark</c>. Pass the palette the host enforces in <paramref name="systemColors"/>, for instance <see cref="SystemColorPalette.ForcedLight"/>.</description></item>
    /// <item><description>Every open <see cref="MediaQueryWatch"/> is evaluated and raises <see cref="MediaQueryWatch.Changed"/> once if its answer flipped; then <see cref="MediaChanged"/> is raised.
    /// A call that changes no feature and no color returns at once, restyles nothing and raises nothing. A change no style sheet condition, scheme or color depends on
    /// (say <c>prefers-reduced-data</c> when no rule asks) updates the answers and the events but restyles nothing.</description></item>
    /// <item><description>Transitions start for style changes the new environment causes, like any other style change.</description></item>
    /// </list>
    /// </remarks>
    /// <param name="media">The host's features. A new object may be passed for every call; equal features are a no-op.</param>
    /// <param name="systemColors">The host's system colors; null for the engine's own.</param>
    /// <param name="cancellationToken">Cancels the restyle and relayout.</param>
    /// <returns><see cref="InputOutcome.None"/> for a no-op or a change that needed no restyle; otherwise <see cref="InputOutcome.Relaid"/> (paint again).</returns>
    /// <exception cref="ArgumentNullException"><paramref name="media"/> is null.</exception>
    /// <exception cref="OperationCanceledException">Cancelled while restyling; calling again with the same arguments finishes the work.</exception>
    public InputOutcome SetMedia(MediaFeatures media, SystemColorPalette? systemColors = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(media);
        FlushPending();
        MediaFeatures current = CurrentMedia;
        MediaFeatures next = media with { Type = current.Type, Width = current.Width, Height = current.Height, DevicePixelRatio = current.DevicePixelRatio, Scripting = HtmlPage.Scripting(_options.HostRunsScripts) };
        SystemColorPalette? colors = systemColors is { IsDefault: true } ? null : systemColors;
        SystemColorPalette? currentColors = _options.SystemColors is { IsDefault: true } ? null : _options.SystemColors;
        if (!_mediaPending && next == current && Equals(colors, currentColors))
        {
            return InputOutcome.None;
        }

        InputOutcome outcome = FlushStates(cancellationToken);
        _mediaBefore ??= current;
        _mediaPending = true;
        _motionNow = Math.Max(_motionNow, _lastTime);

        // Whether the page's own colors move: the scheme, forced colors and the palette are read by the style table, not by the cascade.
        HtmlPageOptions options = _options.WithViewport(_options.ViewportWidth, _options.ViewportHeight, _options.DevicePixelRatio, next, colors, replaceEnvironment: true);
        bool environmentChanged = options.HasFinePointer != _options.HasFinePointer || options.DarkScheme != _options.DarkScheme || options.ForcedColors != _options.ForcedColors || !Equals(colors, currentColors);
        DocumentStyles before = CurrentView();
        StyleContext context = before.Context;
        bool sameCascade = !HtmlPage.MediaOutcomesMayDiffer(before, current, next);
        _options = options;
        _page.Options = options;
        _hostMedia = next;
        if (!(sameCascade && !environmentChanged))
        {
            StyleSource source;
            if (sameCascade)
            {
                source = _live is not null ? new StyleSource(_live) : new StyleSource(before);
            }
            else
            {
                DocumentStyles styles = before.WithContext(context with { Media = next }, cancellationToken);
                _view = styles;
                _live = null;
                _viewStale = false;
                _page.RefreshFontFaces(before, styles, cancellationToken);
                source = new StyleSource(styles);
            }

            if (!DisableInPlaceRestyle && _page.TryChangeEnvironment(options, source, _motionNow, cancellationToken))
            {
                _hits.Invalidate();
            }
            else
            {
                // A media query can change which elements are rendered, so styled node numbers can move; scroll positions follow their elements.
                HtmlPage old = _page;
                _page = Rebuilt(old, source.ToSnapshot(), "environment", cancellationToken);
                _page.Scroll.Remap(old.Styled, _page.Styled);
                _hits = NewHitTester(_page);
                _queries = new LayoutQueries(_page, _hits, this);
            }

            SettleContainers(cancellationToken);
            _generation++;
            outcome |= InputOutcome.Relaid;
            if (_page.Motion is { } motion)
            {
                DispatchMotionEvents(motion);
            }

            ResnapAll(0);
            outcome |= ClampScrollPositions();
            RefreshHover();
            if (!_focused.IsNull && !IsFocusableNode(_focused))
            {
                outcome |= SetFocus(default, FocusReason.Script, false);
            }

            NoteFontFaces();
        }

        _mediaPending = false;
        MediaFeatures previous = _mediaBefore!;
        _mediaBefore = null;
        EvaluateWatches();
        MediaChanged?.Invoke(this, previous, next);
        return outcome | FlushStates(cancellationToken);
    }

    /// <summary>
    /// Gives the page the host's pointing devices as a set, which answers <c>any-pointer</c> and <c>any-hover</c> (Media Queries 4 §5.3 and §5.4) over the single values
    /// of the rest of the environment, which stays as it is: a host with a mouse and a touchscreen passes <see cref="InputDevices.MouseAndTouch"/>. Otherwise as
    /// <see cref="SetMedia(MediaFeatures, SystemColorPalette?, CancellationToken)"/>, including the events and the no-op for an unchanged set.
    /// </summary>
    /// <param name="devices">The pointing devices.</param>
    /// <param name="cancellationToken">Cancels the restyle and relayout.</param>
    /// <returns>As <see cref="SetMedia(MediaFeatures, SystemColorPalette?, CancellationToken)"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="devices"/> is null.</exception>
    /// <exception cref="OperationCanceledException">Cancelled while restyling; calling again with the same arguments finishes the work.</exception>
    public InputOutcome SetInputDevices(InputDevices devices, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(devices);
        return SetMedia(devices.ApplyTo(CurrentMedia), _options.SystemColors, cancellationToken);
    }
}
