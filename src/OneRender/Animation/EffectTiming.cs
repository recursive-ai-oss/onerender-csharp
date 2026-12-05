using OneRender.Style;
namespace OneRender.Animation;

/// <summary>Where an animation effect is relative to its active interval (Web Animations 1 §4.5.1).</summary>
internal enum EffectPhase : byte
{
    /// <summary>The local time is before the active interval.</summary>
    Before,

    /// <summary>The local time is inside the active interval.</summary>
    Active,

    /// <summary>The local time is at or after the end of the active interval.</summary>
    After,

    /// <summary>No local time: the effect is not on a timeline (cancelled).</summary>
    Idle,
}

/// <summary>The result of sampling an effect at a local time.</summary>
internal readonly struct EffectSample
{
    public EffectSample(EffectPhase phase, bool inEffect, double progress, double iteration, bool reversed)
    {
        Phase = phase;
        InEffect = inEffect;
        Progress = progress;
        Iteration = iteration;
        Reversed = reversed;
    }

    /// <summary>The phase.</summary>
    public EffectPhase Phase { get; }

    /// <summary>True when the effect applies a value: active, or before/after with a fill (Web Animations 1 §4.5.?).</summary>
    public bool InEffect { get; }

    /// <summary>The directed progress within the iteration, 0 to 1 (before the easing of a transition; keyframe intervals ease on their own).</summary>
    public double Progress { get; }

    /// <summary>The current iteration index (0-based); infinity once an infinite animation is in the after phase, which cannot happen on a timeline.</summary>
    public double Iteration { get; }

    /// <summary>True when the iteration runs backwards (for the step-function before flag).</summary>
    public bool Reversed { get; }

    /// <summary>
    /// The before flag handed to step easing functions (Web Animations 1 §4.10.1): set in the before phase going forwards,
    /// and in the after phase going backwards. In the active phase it is never set.
    /// </summary>
    public bool BeforeFlag => (Phase == EffectPhase.Before && !Reversed) || (Phase == EffectPhase.After && Reversed);
}

/// <summary>
/// The timing model of Web Animations 1 §4 as CSS Animations 1 §3 and CSS Transitions 1 §3 use it. Times are in milliseconds.
/// Inputs are bounded (<see cref="MaxTime"/>, <see cref="MaxIterations"/>) so no arithmetic overflows to a non-finite number.
/// </summary>
internal static class EffectTiming
{
    /// <summary>Largest delay or duration used, in ms (about 31 years); larger values are clamped.</summary>
    public const double MaxTime = 1e12;

    /// <summary>Largest finite iteration count used; infinity stays infinity.</summary>
    public const double MaxIterations = 1e9;

    /// <summary>Clamps a time in ms into the supported range; NaN becomes 0.</summary>
    public static double ClampTime(double ms) => double.IsNaN(ms) ? 0 : Math.Clamp(ms, -MaxTime, MaxTime);

    /// <summary>The active duration: duration times iteration count, 0 when either is 0 (Web Animations 1 §4.8.2).</summary>
    public static double ActiveDuration(double duration, double iterations)
    {
        if (duration <= 0 || iterations <= 0)
        {
            return 0;
        }

        return double.IsPositiveInfinity(iterations) ? double.PositiveInfinity : duration * Math.Min(iterations, MaxIterations);
    }

    /// <summary>The end time of the effect: delay plus active duration plus end delay, not below 0 (Web Animations 1 §4.5.3).</summary>
    public static double EndTime(double delay, double duration, double iterations, double endDelay = 0) => Math.Max(delay + ActiveDuration(duration, iterations) + endDelay, 0);

    /// <summary>The sample of an effect with no local time: no phase applies and nothing is in effect.</summary>
    public static EffectSample IdleSample => new(EffectPhase.Idle, false, 0, 0, false);

    /// <summary>Samples an effect (Web Animations 1 §4.5.4 to §4.9.1).</summary>
    /// <param name="localTime">The time since the animation started, in ms (may be negative before a start); NaN is unresolved and gives <see cref="EffectPhase.Idle"/>.</param>
    /// <param name="delay">The delay in ms.</param>
    /// <param name="duration">The iteration duration in ms, at least 0.</param>
    /// <param name="iterations">The iteration count, at least 0, infinity allowed.</param>
    /// <param name="direction">The playback direction of each iteration.</param>
    /// <param name="fill">The fill mode.</param>
    /// <param name="endDelay">The end delay in ms; may be negative.</param>
    /// <param name="iterationStart">The iteration the effect starts at, at least 0.</param>
    /// <param name="backwards">True when the owning animation's playback rate is below 0 (the phase boundaries then belong to the earlier phase).</param>
    public static EffectSample Sample(double localTime, double delay, double duration, double iterations, AnimationDirectionKind direction, AnimationFillKind fill,
        double endDelay = 0, double iterationStart = 0, bool backwards = false)
    {
        if (double.IsNaN(localTime))
        {
            return IdleSample;
        }

        double active = ActiveDuration(duration, iterations);
        double end = Math.Max(delay + active + endDelay, 0);
        double beforeBoundary = Math.Max(Math.Min(delay, end), 0);
        double afterBoundary = Math.Max(Math.Min(delay + active, end), 0);

        EffectPhase phase;
        if (localTime < beforeBoundary || (backwards && localTime == beforeBoundary))
        {
            phase = EffectPhase.Before;
        }
        else if (localTime > afterBoundary || (!backwards && localTime == afterBoundary))
        {
            phase = EffectPhase.After;
        }
        else
        {
            phase = EffectPhase.Active;
        }

        // Active time (Web Animations 1 §4.8.3.1): unresolved outside the interval without a matching fill.
        double activeTime;
        switch (phase)
        {
            case EffectPhase.Before:
                if (fill is AnimationFillKind.Backwards or AnimationFillKind.Both)
                {
                    activeTime = Math.Max(localTime - delay, 0);
                    break;
                }

                return new EffectSample(phase, false, 0, 0, false);
            case EffectPhase.Active:
                activeTime = localTime - delay;
                break;
            default:
                if (fill is AnimationFillKind.Forwards or AnimationFillKind.Both)
                {
                    activeTime = Math.Max(Math.Min(localTime - delay, active), 0);
                    break;
                }

                return new EffectSample(phase, false, 0, 0, false);
        }

        // Overall progress (§4.8.3.2).
        double overall;
        if (duration <= 0)
        {
            overall = phase == EffectPhase.Before ? 0 : iterations;
        }
        else
        {
            overall = activeTime / duration;
        }

        overall += iterationStart;

        // Simple iteration progress (§4.8.3.3).
        double simple = double.IsInfinity(overall) ? iterationStart % 1.0 : overall - Math.Floor(overall);
        if (simple == 0 && phase != EffectPhase.Before && activeTime == active && iterations != 0)
        {
            simple = 1;
        }

        // Current iteration (§4.8.4).
        double iteration;
        if (phase == EffectPhase.After && double.IsPositiveInfinity(iterations))
        {
            iteration = double.PositiveInfinity;
        }
        else if (simple == 1)
        {
            iteration = Math.Floor(overall) - 1;
        }
        else
        {
            iteration = Math.Floor(overall);
        }

        if (iteration < 0 || double.IsNaN(iteration))
        {
            iteration = 0;
        }

        // Directed progress (§4.9.1): an infinite current iteration runs forwards.
        bool reverseIteration;
        bool infinite = double.IsInfinity(iteration);
        bool odd = !infinite && (iteration % 2) == 1;
        switch (direction)
        {
            case AnimationDirectionKind.Reverse: reverseIteration = true; break;
            case AnimationDirectionKind.Alternate: reverseIteration = odd; break;
            case AnimationDirectionKind.AlternateReverse: reverseIteration = !infinite && !odd; break;
            default: reverseIteration = false; break;
        }

        double directed = reverseIteration ? 1 - simple : simple;
        return new EffectSample(phase, true, directed, iteration, reverseIteration);
    }
}
