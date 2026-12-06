using OneRender.Style;

namespace OneRender.Animation;

internal sealed partial class AnimationController
{
    /// <summary>
    /// Web Animations 1 §6.4 (<c>commitStyles()</c>): the value of every property the animation drives, taken from the effect stack of the
    /// element with the animations of higher composite order left out, over the cascaded value. Nothing is written to the page and no event
    /// is queued; the sampling is a copy of what a tick does.
    /// </summary>
    /// <param name="core">The animation.</param>
    /// <param name="into">Receives the property names and their computed values, in track order.</param>
    internal void CommitValues(TimedAnimation core, List<KeyValuePair<string, string>> into)
    {
        if (_table is not { } table || !_effects.TryGetValue(core.Key, out ElementEffects? e) || !e.HasRow)
        {
            return;
        }

        ComputedValues row = e.Base;
        if (ReferenceBoxes is { } boxes && boxes.TryGetSize(e.NodeIndex, out double rw, out double rh))
        {
            e.ReferenceWidth = rw;
            e.ReferenceHeight = rh;
        }

        var ctx = new InterpolationContext(e.ReferenceWidth, e.ReferenceHeight, e.Base.Color);
        double now = Clock;
        var props = new List<PropertyId>(4);
        bool reached = false;

        // Transitions come first in composite order, then CSS animations, then script animations (§5.4.1).
        foreach (TransitionInstance t in e.Transitions)
        {
            if (!reached && t.CustomName is null)
            {
                ApplyTransition(table, t, now, ref row, in ctx);
            }

            if (ReferenceEquals(t, core))
            {
                reached = true;
                if (t.CustomName is not null)
                {
                    into.Add(new KeyValuePair<string, string>(t.CustomName, CustomValueAt(t, now)));
                }
                else
                {
                    props.Add(t.Property);
                }
            }
        }

        foreach (AnimationInstance a in e.Animations)
        {
            if (!reached)
            {
                ApplyAnimation(table, e, a, now, ref row, in ctx);
            }

            if (ReferenceEquals(a, core))
            {
                reached = true;
                foreach (PropertyTrack track in a.Tracks)
                {
                    if (!props.Contains(track.Property))
                    {
                        props.Add(track.Property);
                    }
                }
            }
        }

        foreach (PropertyId id in props)
        {
            if (ComputedValueText.Get(id, in row) is { } text)
            {
                into.Add(new KeyValuePair<string, string>(Properties.NameOf(id), text));
            }
        }
    }

    private static void ApplyTransition(StyleTable table, TransitionInstance t, double now, ref ComputedValues row, in InterpolationContext ctx)
    {
        EffectSample s = EffectTiming.Sample(t.LocalTime(now), t.Delay, t.Duration, 1, AnimationDirectionKind.Normal, AnimationFillKind.Both);
        if (s.Phase == EffectPhase.After)
        {
            return;
        }

        double eased = t.Easing.Evaluate(s.Phase == EffectPhase.Before ? 0 : s.Progress, s.BeforeFlag);
        PropertyAnimator.Interpolate(table, t.Property, in t.From, in t.To, eased, ref row, in ctx, new InterpolationScratch());
    }

    private static void ApplyAnimation(StyleTable table, ElementEffects e, AnimationInstance a, double now, ref ComputedValues row, in InterpolationContext ctx)
    {
        EffectSample s = EffectTiming.Sample(a.CurrentTimeAt(now), a.Delay, a.Duration, a.Iterations, a.Direction, a.Fill, a.EndDelay, a.IterationStart, a.Rate < 0);
        if (!s.InEffect)
        {
            return;
        }

        double progress = a.EffectEasing is { } easing ? easing.Evaluate(s.Progress, s.BeforeFlag) : s.Progress;
        var sample = new EffectSample(s.Phase, true, progress, s.Iteration, s.Reversed);
        foreach (PropertyTrack track in a.Tracks)
        {
            SampleTrack(table, e, a, track, in sample, ref row, in ctx);
        }
    }
}
