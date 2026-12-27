using RecursiveAI.OneHtml.Css;

namespace OneRender.Interaction;

public sealed partial class InteractivePage
{
    /// <summary>
    /// The values the host gives <c>env()</c> now (<see cref="HtmlPageOptions.Environment"/> until <see cref="SetEnvironment"/> changes them).
    /// </summary>
    public EnvironmentValues Environment => StyleContext.Environment;

    /// <summary>
    /// Gives <c>env()</c> new values (CSS Environment Variables 1): the safe-area insets of a notch or rounded corners, the inset of an on-screen keyboard, the title bar
    /// area of a window whose controls overlay the page. Only the elements whose style read an <c>env()</c>, and what inherits from them, are restyled; layout, hit testing,
    /// painting and the accessibility facts follow, in place, with focus, hover, form state, scroll positions and node identity carried over. Frames of the page get the same values.
    /// </summary>
    /// <remarks>
    /// A call that changes no value, or a page that wrote no <c>env()</c>, does no relayout and returns <see cref="InputOutcome.None"/>; the values are still kept, so
    /// elements added later read them. Media queries and container queries do not read these values, as in browsers. Call on the thread that owns the page.
    /// </remarks>
    /// <param name="environment">The values; build them from <see cref="EnvironmentValues.Default"/> with <see cref="EnvironmentValues.With(string, string)"/>.</param>
    /// <param name="cancellationToken">Checked before any change is made; a change that has begun is finished.</param>
    /// <returns><see cref="InputOutcome.Relaid"/> when something on the page may look different (paint again); otherwise <see cref="InputOutcome.None"/>.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="environment"/> is null.</exception>
    /// <exception cref="OperationCanceledException">Cancelled before the change began; nothing changed.</exception>
    public InputOutcome SetEnvironment(EnvironmentValues environment, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(environment);
        cancellationToken.ThrowIfCancellationRequested();
        FlushPending();
        if (environment.Equals(StyleContext.Environment))
        {
            return InputOutcome.None;
        }

        InputOutcome outcome = FlushStates(default);
        _options = _options.WithEnvironmentValues(environment);
        _page.Options = _options;
        LiveDocumentStyles live = EnsureLive();
        live.ApplyEnvironment(environment);
        _viewStale = true;
        if (!live.ChangedElementIndices.IsEmpty)
        {
            outcome |= ApplyFormChangeStyled(0, default);
            SettleContainers(default);
            outcome |= ClampScrollPositions();
            RefreshHover();
            NoteFontFaces();
        }

        if (_page.Styled.Frames is { } frames && frames.ApplyEnvironment(environment, default))
        {
            _generation++;
            outcome |= InputOutcome.Relaid;
        }

        return outcome | FlushStates(default);
    }
}
