namespace OneRender.Animation;

/// <summary>Tells whether what an element's effects do can show at all.</summary>
internal interface IEffectSight
{
    /// <summary>True when no value the effects can give the element changes the picture. False when in doubt.</summary>
    bool CannotShow(ElementEffects e);
}

// When the next frame is needed. An effect asks for every frame while its values change over time and can show; otherwise only the times at
// which something happens count: a delay, an iteration or an effect ends (Web Animations 1 §4.8.3), which changes what is shown or sends an
// event (CSS Animations 1 §4.2, CSS Transitions 1 §6). A state the last tick did not see yet asks for a frame at once.
internal sealed partial class AnimationController
{
    // Added to a boundary so that a tick at the time given is past it whatever the rounding of the subtraction gives.
    private const double PastBoundary = 0.001;

    /// <summary>
    /// Moves on whenever an element's effects, their keyframes or their base values may have changed: what was answered about them before
    /// may no longer hold.
    /// </summary>
    internal long EffectsRevision { get; private set; }

    private void EffectsMayChange() => EffectsRevision++;

    // How many notifications had been queued when the last frame ended: one queued since then waits for a frame to be delivered in.
    private int _notesAtFrame;

    /// <summary>
    /// The host time of the next tick that is needed: <paramref name="now"/> or earlier for every frame, a later time when nothing shows or
    /// happens before it, infinity when nothing will without another change.
    /// </summary>
    internal double NextFrameTime(IEffectSight sight, double now)
    {
        if (HasPendingWork || _opsLevel != MotionLevel.None || _eventCount > 0 || _noteSequence != _notesAtFrame)
        {
            return now;
        }

        double next = double.PositiveInfinity;
        for (int i = 0; i < _active.Count && next > now; i++)
        {
            ElementEffects e = _active[i];
            bool moving = false;
            foreach (TransitionInstance t in e.Transitions)
            {
                next = Math.Min(next, NextOf(t, now, ref moving));
            }

            foreach (AnimationInstance a in e.Animations)
            {
                next = Math.Min(next, NextOf(a, now, ref moving));
            }

            if (moving && next > now && !sight.CannotShow(e))
            {
                return now;
            }
        }

        // Script animations keep their finish time without an element to show them on.
        for (int i = 0; i < _registry.Count && next > now; i++)
        {
            if (_registry[i] is AnimationInstance { IsScript: true } a)
            {
                bool moving = false;
                next = Math.Min(next, NextOf(a, now, ref moving));
            }
        }

        return next;
    }

    // Whether the animation's time follows the host's clock, and its current time if so.
    private static bool Runs(TimedAnimation a, out double local)
    {
        local = a.CurrentTime;
        return double.IsNaN(a.HoldTime) && !double.IsNaN(a.StartTime) && a.Rate != 0 && !double.IsNaN(local);
    }

    private double NextOf(TransitionInstance t, double now, ref bool moving)
    {
        if (!t.RunSent)
        {
            return now;
        }

        if (!Runs(t, out double local))
        {
            return double.PositiveInfinity;
        }

        double end = t.Delay + t.Duration;
        EffectPhase phase = EffectTiming.Sample(local, t.Delay, t.Duration, 1, Style.AnimationDirectionKind.Normal, Style.AnimationFillKind.Both).Phase;
        if (phase != t.LastPhase || phase == EffectPhase.After)
        {
            return now;
        }

        moving |= phase == EffectPhase.Active;
        double boundary = double.PositiveInfinity, rate = t.Rate;
        Boundary(t.Delay, local, rate, ref boundary);
        Boundary(end, local, rate, ref boundary);
        return TimeOf(boundary, local, rate);
    }

    private double NextOf(AnimationInstance a, double now, ref bool moving)
    {
        if (!Runs(a, out double local))
        {
            return double.PositiveInfinity;
        }

        double rate = a.Rate;
        double active = EffectTiming.ActiveDuration(a.Duration, a.Iterations);
        double end = a.EffectEnd;
        if (rate > 0 ? local >= end : local <= 0)
        {
            // Past its end and not yet told so: the finished state (and a fill, a removal, an event) waits for a tick.
            return a.IsScript || !a.Finished || !a.EndSent ? now : double.PositiveInfinity;
        }

        EffectSample s = EffectTiming.Sample(local, a.Delay, a.Duration, a.Iterations, a.Direction, a.Fill, a.EndDelay, a.IterationStart, rate < 0);
        if (a.Attached || !a.IsScript)
        {
            if (s.Phase != a.LastPhase
                || (!a.IsScript && s.Phase == EffectPhase.Active && !double.IsNaN(a.LastIteration) && s.Iteration != a.LastIteration))
            {
                return now;
            }

            moving |= s.Phase == EffectPhase.Active;
        }

        double boundary = double.PositiveInfinity;
        Boundary(a.Delay, local, rate, ref boundary);
        Boundary(a.Delay + active, local, rate, ref boundary);
        Boundary(end, local, rate, ref boundary);
        Boundary(0, local, rate, ref boundary);
        if (!a.IsScript && s.Phase == EffectPhase.Active && a.Duration > 0 && a.Iterations > 1)
        {
            double at = ((local - a.Delay) / a.Duration) + a.IterationStart;
            double k = rate > 0 ? Math.Floor(at) + 1 : Math.Ceiling(at) - 1;
            double repeat = a.Delay + ((k - a.IterationStart) * a.Duration);
            if (repeat > a.Delay && repeat < a.Delay + active)
            {
                Boundary(repeat, local, rate, ref boundary);
            }
        }

        return TimeOf(boundary, local, rate);
    }

    // Keeps the boundary that the current time reaches first, going in the direction of the rate.
    private static void Boundary(double at, double local, double rate, ref double first)
    {
        if (double.IsFinite(at) && (rate > 0 ? at > local : at < local) && (double.IsPositiveInfinity(first) || (rate > 0 ? at < first : at > first)))
        {
            first = at;
        }
    }

    private double TimeOf(double boundary, double local, double rate) =>
        double.IsPositiveInfinity(boundary) ? boundary : Clock + ((boundary - local) / rate) + PastBoundary;
}
