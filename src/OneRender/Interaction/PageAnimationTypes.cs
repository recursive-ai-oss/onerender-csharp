namespace OneRender.Interaction;

/// <summary>The play state of an animation (Web Animations 1 §4.4.17).</summary>
public enum AnimationPlayState : byte
{
    /// <summary>No current time, no start time and no pending task: the animation has no effect.</summary>
    Idle,

    /// <summary>The current time follows the timeline.</summary>
    Running,

    /// <summary>The current time is held.</summary>
    Paused,

    /// <summary>The current time reached the end (or, with a negative playback rate, the start) of the effect.</summary>
    Finished,
}

/// <summary>The replace state of an animation (Web Animations 1 §5.5.1).</summary>
public enum AnimationReplaceState : byte
{
    /// <summary>The animation takes part in the effect stacks of its properties.</summary>
    Active,

    /// <summary>A later animation replaced it; its effect no longer applies and it is out of <c>GetAnimations</c>.</summary>
    Removed,

    /// <summary><see cref="PageAnimation.Persist"/> was called: the animation stays whatever replaces it.</summary>
    Persisted,
}

/// <summary>What made an animation: the script API, a CSS animation or a CSS transition. It decides the composite order (Web Animations 1 §5.4.1).</summary>
public enum AnimationOrigin : byte
{
    /// <summary>Made by <see cref="InteractivePage.Animate(RecursiveAI.OneHtml.Node, System.Collections.Generic.IReadOnlyList{AnimationKeyframe}, AnimationTiming?, AnimationComposite, PageTimeline?, bool)"/>.</summary>
    Script,

    /// <summary>Started by <c>animation-name</c>.</summary>
    CssAnimation,

    /// <summary>Started by a style change of a property listed in <c>transition-property</c>.</summary>
    CssTransition,
}

/// <summary>The fill mode of an animation effect (Web Animations 1 §4.6).</summary>
public enum AnimationFill : byte
{
    /// <summary><c>auto</c>: behaves as <see cref="None"/>.</summary>
    Auto,

    /// <summary>The effect applies only while active.</summary>
    None,

    /// <summary>The effect holds its last value after the active interval.</summary>
    Forwards,

    /// <summary>The effect applies its first value during the delay.</summary>
    Backwards,

    /// <summary>Both <see cref="Forwards"/> and <see cref="Backwards"/>.</summary>
    Both,
}

/// <summary>The playback direction of the iterations of an effect (Web Animations 1 §4.9).</summary>
public enum AnimationPlaybackDirection : byte
{
    /// <summary>Every iteration runs forwards.</summary>
    Normal,

    /// <summary>Every iteration runs backwards.</summary>
    Reverse,

    /// <summary>Even iterations run forwards, odd ones backwards.</summary>
    Alternate,

    /// <summary>Even iterations run backwards, odd ones forwards.</summary>
    AlternateReverse,
}

/// <summary>How an effect value combines with the value underneath it (Web Animations 1 §5.4.4).</summary>
public enum AnimationComposite : byte
{
    /// <summary>The effect value replaces the underlying value.</summary>
    Replace,

    /// <summary>The effect value is added to the underlying value.</summary>
    Add,

    /// <summary>The effect value is accumulated onto the underlying value (the same as add for the types the engine adds).</summary>
    Accumulate,
}

/// <summary>The phase of an animation effect (Web Animations 1 §4.5.1).</summary>
public enum AnimationPhase : byte
{
    /// <summary>The effect has no local time (the animation is idle).</summary>
    Idle,

    /// <summary>Before the active interval.</summary>
    Before,

    /// <summary>Inside the active interval.</summary>
    Active,

    /// <summary>After the active interval.</summary>
    After,
}

/// <summary>What an <see cref="AnimationPlaybackEvent"/> tells the script runtime to do.</summary>
public enum AnimationPlaybackEventKind : byte
{
    /// <summary>The animation's current ready promise resolves (a pending play or pause task completed).</summary>
    Ready,

    /// <summary>The animation's current ready promise is rejected with an <c>AbortError</c> (the pending task was reset).</summary>
    ReadyRejected,

    /// <summary>The animation finished: resolve its finished promise and dispatch a <c>finish</c> event.</summary>
    Finish,

    /// <summary>The animation was cancelled: reject its finished promise with an <c>AbortError</c> and dispatch a <c>cancel</c> event.</summary>
    Cancel,

    /// <summary>The animation was replaced and removed: dispatch a <c>remove</c> event.</summary>
    Remove,
}

/// <summary>Thrown by the animation operations that Web Animations 1 says throw an <c>InvalidStateError</c>.</summary>
public sealed class AnimationStateException : InvalidOperationException
{
    /// <summary>Creates the exception.</summary>
    /// <param name="message">What was refused.</param>
    public AnimationStateException(string message)
        : base(message)
    {
    }
}

/// <summary>
/// A document timeline (Web Animations 1 §6.3): its time is the page's animation clock, which the host drives with
/// <see cref="InteractivePage.Advance"/>, minus an origin.
/// </summary>
public sealed class PageTimeline
{
    private readonly InteractivePage _page;

    internal PageTimeline(InteractivePage page, double originTime)
    {
        _page = page;
        OriginTime = originTime;
    }

    internal InteractivePage Page => _page;

    /// <summary>The origin of the timeline in the page's clock, in ms. The default document timeline has 0.</summary>
    public double OriginTime { get; }

    /// <summary>The current time of the timeline: <see cref="InteractivePage.AnimationTime"/> minus <see cref="OriginTime"/>, in ms.</summary>
    public double CurrentTime => _page.AnimationTime - OriginTime;
}

/// <summary>
/// One keyframe of a keyframe effect in the property/value form of Web Animations 1 §6.5: an optional offset, an easing, a composite
/// operation and the property values. Property names are CSS names (<c>background-color</c>, not <c>backgroundColor</c>); values are CSS
/// text. Shorthands are expanded. A property or value the engine cannot parse is ignored, as the specification says.
/// </summary>
public sealed class AnimationKeyframe
{
    private readonly List<KeyValuePair<string, string>> _values = [];

    /// <summary>The offset in 0 to 1, or null to have it computed from the neighbours. Offsets that are set must not decrease along the list.</summary>
    public double? Offset { get; set; }

    /// <summary>The offset after the missing ones were filled in (Web Animations 1 §6.5.? "compute missing keyframe offsets"); NaN before the keyframe was used by an effect.</summary>
    public double ComputedOffset { get; internal set; } = double.NaN;

    /// <summary>The easing from this keyframe to the next, as CSS text (<c>ease-in</c>, <c>cubic-bezier(...)</c>, <c>steps(...)</c>, <c>linear(...)</c>); null uses <c>linear</c>.</summary>
    public string? Easing { get; set; }

    /// <summary>The composite operation of this keyframe, or null (<c>auto</c>) for the effect's.</summary>
    public AnimationComposite? Composite { get; set; }

    /// <summary>The property values in the order they were set.</summary>
    public IReadOnlyList<KeyValuePair<string, string>> Values => _values;

    /// <summary>Adds a property value.</summary>
    /// <param name="property">A CSS property name, for example <c>opacity</c>.</param>
    /// <param name="value">The value as CSS text.</param>
    /// <returns>This keyframe.</returns>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    public AnimationKeyframe Set(string property, string value)
    {
        ArgumentNullException.ThrowIfNull(property);
        ArgumentNullException.ThrowIfNull(value);
        _values.Add(new KeyValuePair<string, string>(property, value));
        return this;
    }

    internal AnimationKeyframe Clone()
    {
        var k = new AnimationKeyframe { Offset = Offset, ComputedOffset = ComputedOffset, Easing = Easing, Composite = Composite };
        k._values.AddRange(_values);
        return k;
    }
}

/// <summary>
/// The timing of a keyframe effect (Web Animations 1 §6.6 <c>EffectTiming</c>). Times are milliseconds. The defaults are those of the
/// specification: no delays, fill auto, iteration start 0, one iteration, duration auto (0), direction normal, easing linear.
/// </summary>
public sealed class AnimationTiming
{
    /// <summary>The time before the effect starts, in ms. May be negative.</summary>
    public double Delay { get; set; }

    /// <summary>The time after the active interval that the effect still takes, in ms. May be negative.</summary>
    public double EndDelay { get; set; }

    /// <summary>The fill mode. Default <see cref="AnimationFill.Auto"/>.</summary>
    public AnimationFill Fill { get; set; } = AnimationFill.Auto;

    /// <summary>The iteration the effect starts at, at least 0.</summary>
    public double IterationStart { get; set; }

    /// <summary>The number of iterations, at least 0; <see cref="double.PositiveInfinity"/> repeats forever. Default 1.</summary>
    public double Iterations { get; set; } = 1;

    /// <summary>The duration of one iteration in ms, at least 0; NaN is <c>auto</c> (0, as there are no scroll timelines). Default NaN.</summary>
    public double Duration { get; set; } = double.NaN;

    /// <summary>The playback direction of the iterations.</summary>
    public AnimationPlaybackDirection Direction { get; set; }

    /// <summary>The easing of the whole iteration, as CSS text. Default <c>linear</c>.</summary>
    public string Easing { get; set; } = "linear";

    internal AnimationTiming Clone() => (AnimationTiming)MemberwiseClone();
}

/// <summary>The timing of an effect with every default resolved, and where the effect is now (Web Animations 1 §6.6 <c>ComputedEffectTiming</c>).</summary>
public readonly struct ComputedAnimationTiming
{
    internal ComputedAnimationTiming(double delay, double endDelay, AnimationFill fill, double iterationStart, double iterations, double duration,
        AnimationPlaybackDirection direction, string easing, double endTime, double activeDuration, double localTime, double progress, double currentIteration, AnimationPhase phase)
    {
        Delay = delay;
        EndDelay = endDelay;
        Fill = fill;
        IterationStart = iterationStart;
        Iterations = iterations;
        Duration = duration;
        Direction = direction;
        Easing = easing;
        EndTime = endTime;
        ActiveDuration = activeDuration;
        LocalTime = localTime;
        Progress = progress;
        CurrentIteration = currentIteration;
        Phase = phase;
    }

    /// <summary>The delay in ms.</summary>
    public double Delay { get; }

    /// <summary>The end delay in ms.</summary>
    public double EndDelay { get; }

    /// <summary>The fill mode, with <see cref="AnimationFill.Auto"/> resolved to <see cref="AnimationFill.None"/>.</summary>
    public AnimationFill Fill { get; }

    /// <summary>The iteration start.</summary>
    public double IterationStart { get; }

    /// <summary>The iteration count.</summary>
    public double Iterations { get; }

    /// <summary>The iteration duration in ms (<c>auto</c> resolved to 0).</summary>
    public double Duration { get; }

    /// <summary>The direction.</summary>
    public AnimationPlaybackDirection Direction { get; }

    /// <summary>The easing as CSS text.</summary>
    public string Easing { get; }

    /// <summary>The end time: the delay plus the active duration plus the end delay, not below 0.</summary>
    public double EndTime { get; }

    /// <summary>The active duration: the duration times the iteration count.</summary>
    public double ActiveDuration { get; }

    /// <summary>The local time of the effect (the animation's current time), NaN when the animation is idle.</summary>
    public double LocalTime { get; }

    /// <summary>The iteration progress (the transformed progress), NaN when the effect is not in effect.</summary>
    public double Progress { get; }

    /// <summary>The current iteration, NaN when the effect is not in effect.</summary>
    public double CurrentIteration { get; }

    /// <summary>The phase.</summary>
    public AnimationPhase Phase { get; }
}

/// <summary>
/// A playback notification the page queues for the script runtime: the data of a Web Animations <c>AnimationPlaybackEvent</c>
/// (<c>finish</c>, <c>cancel</c>, <c>remove</c>), or the settling of the animation's ready promise. Take them with
/// <see cref="InteractivePage.TryDequeueAnimationEvent"/>.
/// </summary>
public readonly struct AnimationPlaybackEvent
{
    internal AnimationPlaybackEvent(AnimationPlaybackEventKind kind, PageAnimation animation, double currentTime, double timelineTime, double scheduledTime)
    {
        Kind = kind;
        Animation = animation;
        CurrentTime = currentTime;
        TimelineTime = timelineTime;
        ScheduledTime = scheduledTime;
    }

    /// <summary>What happened.</summary>
    public AnimationPlaybackEventKind Kind { get; }

    /// <summary>The animation the event is for; dispatch the DOM event at it.</summary>
    public PageAnimation Animation { get; }

    /// <summary>The <c>currentTime</c> of the event in ms; NaN (null) for <c>cancel</c> and for the promise notifications.</summary>
    public double CurrentTime { get; }

    /// <summary>The <c>timelineTime</c> of the event in ms: the timeline's time when the event was created.</summary>
    public double TimelineTime { get; }

    /// <summary>The time the event was ideally due, in the page's clock (ms); events come out of the queue in this order.</summary>
    public double ScheduledTime { get; }
}
