using OneRender.Animation;
using OneRender.Style;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;

namespace OneRender.Interaction;

/// <summary>
/// One animation of a page, as the Web Animations <c>Animation</c> interface sees it: made by <see cref="InteractivePage.Animate(Node, IReadOnlyList{AnimationKeyframe}, AnimationTiming?, AnimationComposite, PageTimeline?, bool)"/>,
/// or a CSS animation or transition the engine runs, handed out by <see cref="InteractivePage.GetAnimations()"/>. Every operation follows
/// the procedures of Web Animations 1 §4.4 and applies to the page at once: the animated style, layout and display list are brought up to
/// date as <see cref="InteractivePage.Advance"/> would (the next call to it or to <see cref="InteractivePage.Repaint"/> shows the result).
/// </summary>
/// <remarks>
/// <para>Times are milliseconds on the page's animation clock (see <see cref="InteractivePage.AnimationTime"/>). An unresolved time, which
/// script sees as <c>null</c>, is <see cref="double.NaN"/>.</para>
/// <para>Play and pause do not take effect at the call: as in the specification they wait for the next frame, so <see cref="Pending"/> is
/// true until the next <see cref="InteractivePage.Advance"/>. The script runtime resolves <c>ready</c> and <c>finished</c> promises from the
/// queue of <see cref="InteractivePage.TryDequeueAnimationEvent"/>.</para>
/// <para>CSS animations and transitions follow CSS Animations 2 and CSS Transitions 2: script may pause, play, seek, change the rate of and
/// cancel them; a cancelled CSS animation stays idle until its <c>animation-name</c> changes; <c>animation-play-state</c> acts when its
/// computed value changes. </para>
/// </remarks>
public sealed class PageAnimation
{
    private readonly InteractivePage _page;
    private readonly TimedAnimation _core;

    internal PageAnimation(InteractivePage page, TimedAnimation core)
    {
        _page = page;
        _core = core;
    }

    internal TimedAnimation Core => _core;

    private AnimationInstance? Instance => _core as AnimationInstance;

    /// <summary>A string script uses to identify the animation; empty by default.</summary>
    public string Id { get; set; } = string.Empty;

    /// <summary>Whether the animation was made by script, by <c>animation-name</c> or by a style change that started a transition.</summary>
    public AnimationOrigin Origin => _core is TransitionInstance ? AnimationOrigin.CssTransition : Instance is { IsScript: false } ? AnimationOrigin.CssAnimation : AnimationOrigin.Script;

    /// <summary>For a CSS animation, its <c>animation-name</c>; otherwise null.</summary>
    public string? AnimationName => Instance is { IsScript: false } a ? a.Name : null;

    /// <summary>For a CSS transition, the longhand property it runs on (<c>opacity</c>, <c>background-color</c>); otherwise null.</summary>
    public string? TransitionProperty => _core is TransitionInstance t ? t.Name : null;

    /// <summary>
    /// The element the animation's effect targets; the null node when it is not in the page. Setting it is <c>effect.target = element</c>
    /// (Web Animations 1 §6.1.3): the animation stops applying to the old element and applies to the new one from the current time, at
    /// once. The null node leaves the animation without a target. Script animations only.
    /// </summary>
    /// <exception cref="ArgumentException">The animation is a CSS animation or transition, or the node is not an element of this page.</exception>
    public Node Target
    {
        get => _page.TargetOfAnimation(_core);
        set => _page.SetAnimationTarget(_core, value, PseudoElementTarget.None);
    }

    /// <summary>The generated box of <see cref="Target"/> the effect targets: <c>::before</c> or <c>::after</c>, or <see cref="PseudoElementTarget.None"/> for the element itself.</summary>
    public PseudoElementTarget PseudoElement => InteractivePage.PseudoOf(_core);

    /// <summary>
    /// The element of the mutable document the effect targets, also while it is not in the document and <see cref="Target"/> is therefore the
    /// null node. The null node for an effect without a target, for an element that was released, and for pages of no mutable document.
    /// Reading it does not bring the page up to date for an animation made since the last update or one whose element is not in the document.
    /// </summary>
    public MutableNode TargetElement => _page.TargetElementOf(_core);

    /// <summary><see cref="SetTarget"/> for an element of the mutable document, which need not be in the document: the animation applies once it is.</summary>
    /// <param name="target">An element of the page's mutable document, or the null node for no target.</param>
    /// <param name="pseudo">Which of its boxes.</param>
    /// <exception cref="ArgumentException">The node is not an element of the page's mutable document, or this is a CSS animation or transition.</exception>
    /// <exception cref="InvalidOperationException">The page follows no mutable document.</exception>
    public void SetTargetElement(MutableNode target, PseudoElementTarget pseudo = PseudoElementTarget.None) => _page.SetAnimationTargetElement(_core, target, pseudo);

    /// <summary>Sets the element and generated box the effect targets, as <c>effect.target</c> and <c>effect.pseudoElement</c> do together (Web Animations 1 section 6.1.3). Script animations only.</summary>
    /// <param name="target">The element; the null node leaves the animation without a target.</param>
    /// <param name="pseudo">The generated box of the element, or <see cref="PseudoElementTarget.None"/>.</param>
    /// <exception cref="ArgumentException">The animation is a CSS animation or transition, or the node is not an element of this page.</exception>
    public void SetTarget(Node target, PseudoElementTarget pseudo) => _page.SetAnimationTarget(_core, target, pseudo);

    /// <summary>
    /// The timeline of the animation: the page's default document timeline unless one was passed to <c>Animate</c>. Setting it follows
    /// Web Animations 1 §4.4.3: a resolved start time is kept and now counts on the new timeline, so the current time can jump; the hold time
    /// of a paused animation stays. Script animations only.
    /// </summary>
    /// <exception cref="ArgumentNullException">Set to null; the page has no inactive timeline.</exception>
    /// <exception cref="ArgumentException">The animation is a CSS animation or transition, or the timeline belongs to another page.</exception>
    public PageTimeline Timeline
    {
        get => _page.TimelineOf(_core);
        set => _page.SetAnimationTimeline(_core, value);
    }

    /// <summary>
    /// The current time in ms, NaN when unresolved. Setting it seeks the animation (§4.4.4); NaN is accepted only when the current time
    /// is already unresolved.
    /// </summary>
    /// <exception cref="ArgumentException">Set to NaN while the current time is resolved.</exception>
    public double CurrentTime
    {
        get
        {
            _page.PrepareTimingRead(_core);
            return _core.CurrentTime;
        }

        set
        {
            _page.PrepareAnimationOperation(_core);
            _core.SetCurrentTime(value);
            _page.AnimationChanged(_core);
        }
    }

    /// <summary>The start time in ms on the timeline, NaN when unresolved. Setting it follows §4.4.5.</summary>
    public double StartTime
    {
        get => _core.StartTime;
        set
        {
            _page.PrepareAnimationOperation(_core);
            bool paused = _core.PlayState == PlayStateKind.Paused;
            _core.SetStartTime(value);
            if (paused != (_core.PlayState == PlayStateKind.Paused))
            {
                OverridePlayState();
            }

            _page.AnimationChanged(_core);
        }
    }

    /// <summary>The playback rate; 1 by default, negative plays backwards, 0 holds the current time. Setting it keeps the current time (§4.4.15.1).</summary>
    /// <exception cref="ArgumentException">Set to a number that is not finite.</exception>
    public double PlaybackRate
    {
        get => _core.Rate;
        set
        {
            if (!double.IsFinite(value))
            {
                throw new ArgumentException("The playback rate must be a finite number.", nameof(value));
            }

            _page.PrepareAnimationOperation(_core);
            _core.SetPlaybackRate(value);
            _page.AnimationChanged(_core);
        }
    }

    /// <summary>The pending playback rate if <see cref="UpdatePlaybackRate"/> set one that is not applied yet, else the playback rate.</summary>
    public double EffectivePlaybackRate => _core.EffectiveRate;

    /// <summary>The play state (§4.4.17).</summary>
    public AnimationPlayState PlayState
    {
        get
        {
            _page.PrepareTimingRead(_core);
            return (AnimationPlayState)(byte)_core.PlayState;
        }
    }

    /// <summary>True while a play or pause task waits for the next frame.</summary>
    public bool Pending => _core.Pending != PendingKind.None;

    /// <summary>The replace state (§5.5.1).</summary>
    public AnimationReplaceState ReplaceState => (AnimationReplaceState)(byte)_core.Replace;

    /// <summary>Changes whenever a new <c>ready</c> promise replaces the current one; the runtime keeps one promise per generation.</summary>
    public int ReadyGeneration => _core.ReadyGeneration;

    /// <summary>Changes whenever a new <c>finished</c> promise replaces the current one.</summary>
    public int FinishedGeneration => _core.FinishedGeneration;

    /// <summary>True once the current <c>finished</c> promise resolved (a <c>finish</c> notification was queued).</summary>
    public bool FinishedPromiseResolved => _core.FinishNotified;

    /// <summary>Plays the animation, rewinding it first when it ran to its end (§4.4.8, <c>play()</c>).</summary>
    /// <exception cref="AnimationStateException">The rate is negative and the effect's end infinite.</exception>
    public void Play()
    {
        _page.PrepareAnimationOperation(_core);
        _core.Play(true);
        OverridePlayState();
        _page.AnimationChanged(_core);
    }

    /// <summary>Pauses the animation at its current time once the next frame arrives (§4.4.9).</summary>
    /// <exception cref="AnimationStateException">The current time is unresolved, the rate negative and the effect's end infinite.</exception>
    public void Pause()
    {
        _page.PrepareAnimationOperation(_core);
        _core.Pause();
        OverridePlayState();
        _page.AnimationChanged(_core);
    }

    /// <summary>Plays the animation backwards from where it is (§4.4.16).</summary>
    /// <exception cref="AnimationStateException">The effect's end is infinite and the animation would have to start from it.</exception>
    public void Reverse()
    {
        _page.PrepareAnimationOperation(_core);
        bool paused = _core.PlayState == PlayStateKind.Paused;
        _core.Reverse();
        if (paused != (_core.PlayState == PlayStateKind.Paused))
        {
            OverridePlayState();
        }

        _page.AnimationChanged(_core);
    }

    /// <summary>
    /// Jumps to the end of the playback range (the start with a negative rate) and queues the <c>finish</c> notification at once (§4.4.13).
    /// </summary>
    /// <exception cref="AnimationStateException">The rate is 0, or positive and the effect's end infinite (for example infinite iterations).</exception>
    public void Finish()
    {
        _page.PrepareAnimationOperation(_core);
        _core.Finish();
        _page.AnimationChanged(_core);
    }

    /// <summary>Cancels the animation: its current time becomes unresolved, its effect stops applying and a <c>cancel</c> notification is queued (§4.4.14).</summary>
    public void Cancel()
    {
        _page.PrepareAnimationOperation(_core);
        _page.CancelAnimation(_core);
    }

    /// <summary>Changes the playback rate without a jump once the next frame arrives (§4.4.15.2).</summary>
    /// <param name="rate">The new rate.</param>
    /// <exception cref="ArgumentException"><paramref name="rate"/> is not finite.</exception>
    public void UpdatePlaybackRate(double rate)
    {
        if (!double.IsFinite(rate))
        {
            throw new ArgumentException("The playback rate must be a finite number.", nameof(rate));
        }

        _page.PrepareAnimationOperation(_core);
        _core.UpdatePlaybackRate(rate);
        _page.AnimationChanged(_core);
    }

    /// <summary>Keeps the animation although later animations replace it (§5.5, <c>persist()</c>); an animation that was removed applies again.</summary>
    public void Persist()
    {
        _page.PrepareAnimationOperation(_core);
        _core.Replace = ReplaceStateKind.Persisted;
        _core.ReplaceScanned = true;
        _page.AnimationChanged(_core);
    }

    // CSS Animations 2 §2: the style no longer plays or pauses a CSS animation the script played or paused.
    private void OverridePlayState()
    {
        if (Instance is { IsScript: false } a)
        {
            a.PlayStateOverridden = true;
        }
    }

    /// <summary>The composite operation of the effect (§5.4.4). Setting it applies to script animations.</summary>
    public AnimationComposite Composite
    {
        get => Instance?.Composite ?? AnimationComposite.Replace;
        set
        {
            if (Instance is { IsScript: true } a && a.Composite != value)
            {
                _page.PrepareAnimationOperation(_core);
                a.Composite = value;
                _page.RebuildScriptEffect(a);
            }
        }
    }

    /// <summary>
    /// What <c>commitStyles()</c> would write into the target's inline style (Web Animations 1 §6.4): each property the animation drives with
    /// its computed value from the effect stack at the page's current time, counting this animation and the ones below it in composite
    /// order, over the cascaded value. The page is not changed; the caller writes the declarations. Empty for an animation without a target
    /// that is in the page.
    /// </summary>
    /// <returns>A new list of property names and values, in the order the effect lists its properties.</returns>
    /// <exception cref="AnimationStateException">The target is not being rendered (<c>display: none</c> or not in the page), where <c>commitStyles()</c> throws <c>InvalidStateError</c>.</exception>
    public IReadOnlyList<KeyValuePair<string, string>> ComputeCommitStyles() => _page.CommitStylesOf(_core);

    /// <summary>The effect's timing as it was set (<c>getTiming()</c>): the CSS values for a CSS animation or transition.</summary>
    public AnimationTiming GetTiming() => InteractivePage.TimingOf(_core);

    /// <summary>Changes the effect's timing (<c>updateTiming()</c>); every field of <paramref name="timing"/> is applied.</summary>
    /// <param name="timing">The new timing.</param>
    /// <exception cref="ArgumentNullException"><paramref name="timing"/> is null.</exception>
    /// <exception cref="ArgumentException">A value is out of range (iterations, iteration start or duration below 0 or NaN, an easing that does not parse).</exception>
    public void SetTiming(AnimationTiming timing)
    {
        ArgumentNullException.ThrowIfNull(timing);
        _page.PrepareAnimationOperation(_core);
        _page.SetAnimationTiming(_core, timing);
    }

    /// <summary>The timing with defaults resolved and the effect's current progress (<c>getComputedTiming()</c>).</summary>
    public ComputedAnimationTiming GetComputedTiming()
    {
        _page.PrepareTimingRead(_core);
        return InteractivePage.ComputedTimingOf(_core);
    }

    /// <summary>The effect's keyframes with their computed offsets (<c>getKeyframes()</c>); for a CSS transition the two keyframes it runs between.</summary>
    public IReadOnlyList<AnimationKeyframe> GetKeyframes() => InteractivePage.KeyframesOf(_core);

    /// <summary>Replaces the effect's keyframes (<c>setKeyframes()</c>); script animations only.</summary>
    /// <param name="keyframes">The new keyframes.</param>
    /// <exception cref="ArgumentException">Offsets or easings are invalid, or this is a CSS animation or transition.</exception>
    public void SetKeyframes(IReadOnlyList<AnimationKeyframe> keyframes)
    {
        ArgumentNullException.ThrowIfNull(keyframes);
        if (Instance is not { IsScript: true } a)
        {
            throw new ArgumentException("The keyframes of a CSS animation or transition belong to the style sheet.", nameof(keyframes));
        }

        _page.PrepareAnimationOperation(_core);
        _page.SetScriptKeyframes(a, keyframes);
    }
}
