using OneRender.Interaction;
using OneRender.Style;

namespace OneRender.Animation;

/// <summary>Turns the script API's keyframes and timing into what the controller samples (Web Animations 1 §6.5 and §6.6).</summary>
internal static class ScriptEffects
{
    /// <summary>Most keyframes one effect keeps.</summary>
    public const int MaxKeyframes = 1024;

    /// <summary>Most property values one keyframe keeps.</summary>
    public const int MaxValuesPerKeyframe = 256;

    /// <summary>
    /// The "processing a keyframes argument" steps for keyframes already in property/value form: offsets must lie in 0 to 1 and not
    /// decrease among those that are set; missing offsets are filled in evenly between their neighbours (the first one is 0 and the last 1
    /// when missing, a lone keyframe is at 1); easings must parse.
    /// </summary>
    /// <exception cref="ArgumentException">An offset is out of range or out of order, an easing does not parse, or a limit is exceeded.</exception>
    public static ScriptKeyframe[] Prepare(IReadOnlyList<AnimationKeyframe> input, out AnimationKeyframe[] clones)
    {
        if (input.Count > MaxKeyframes)
        {
            throw new ArgumentException("An effect takes at most " + MaxKeyframes + " keyframes.", nameof(input));
        }

        int n = input.Count;
        var offsets = new double[n];
        double lastSet = 0;
        for (int i = 0; i < n; i++)
        {
            AnimationKeyframe k = input[i] ?? throw new ArgumentException("A keyframe is null.", nameof(input));
            if (k.Values.Count > MaxValuesPerKeyframe)
            {
                throw new ArgumentException("A keyframe takes at most " + MaxValuesPerKeyframe + " values.", nameof(input));
            }

            if (k.Offset is { } o)
            {
                if (!(o >= 0 && o <= 1))
                {
                    throw new ArgumentException("Keyframe offsets must be between 0 and 1.", nameof(input));
                }

                if (o < lastSet)
                {
                    throw new ArgumentException("Keyframe offsets must not decrease.", nameof(input));
                }

                lastSet = o;
                offsets[i] = o;
            }
            else
            {
                offsets[i] = double.NaN;
            }
        }

        if (n > 0)
        {
            if (double.IsNaN(offsets[0]) && n > 1)
            {
                offsets[0] = 0;
            }

            if (double.IsNaN(offsets[n - 1]))
            {
                offsets[n - 1] = 1;
            }

            int i = 1;
            while (i < n)
            {
                if (!double.IsNaN(offsets[i]))
                {
                    i++;
                    continue;
                }

                int start = i - 1;
                int end = i;
                while (double.IsNaN(offsets[end]))
                {
                    end++;
                }

                for (int j = start + 1; j < end; j++)
                {
                    offsets[j] = offsets[start] + ((offsets[end] - offsets[start]) * (j - start) / (end - start));
                }

                i = end + 1;
            }
        }

        var frames = new ScriptKeyframe[n];
        clones = new AnimationKeyframe[n];
        for (int i = 0; i < n; i++)
        {
            AnimationKeyframe k = input[i];
            EasingFunction? easing = null;
            if (k.Easing is { } text)
            {
                easing = StyleComputer.ParseEasing(text) ?? throw new ArgumentException("The easing '" + text + "' does not parse.", nameof(input));
            }

            var f = new ScriptKeyframe { Offset = offsets[i], Easing = easing, Composite = k.Composite };
            foreach (KeyValuePair<string, string> v in k.Values)
            {
                // The properties only SVG elements have are kept as text, as custom properties are.
                if (v.Key.StartsWith("--", StringComparison.Ordinal) || (SvgValues.IsName(v.Key) && !Properties.TryGet(v.Key, out _)))
                {
                    if (v.Value.Length <= StyleComputer.MaxValueLength)
                    {
                        f.Custom.Add(v);
                    }
                }
                else if (LogicalProperties.IsLogical(v.Key))
                {
                    f.Written ??= NotCustom(k);
                    f.ContextBound |= AnimationController.DependsOnContext(v.Key, v.Value);
                }
                else
                {
                    f.ContextBound |= AnimationController.DependsOnContext(v.Key, v.Value);
                    f.Declaration.TrySet(v.Key, Declared(v.Key, v.Value));
                }
            }

            frames[i] = f;
            AnimationKeyframe c = k.Clone();
            c.ComputedOffset = offsets[i];
            clones[i] = c;
        }

        return frames;
    }

    /// <summary>
    /// A keyframe that names a property sets it, <c>unset</c> too (Web Animations 1 section 5.3.3): spelled as what it stands for, so that
    /// it is not taken for a property the keyframe leaves out.
    /// </summary>
    public static string Declared(string property, string value) =>
        value.AsSpan().Trim().Equals("unset", StringComparison.OrdinalIgnoreCase) && Properties.TryGet(property, out PropertyId id)
            ? Properties.IsInherited(id) ? "inherit" : "initial"
            : value;

    private static List<KeyValuePair<string, string>> NotCustom(AnimationKeyframe k)
    {
        var values = new List<KeyValuePair<string, string>>();
        foreach (KeyValuePair<string, string> v in k.Values)
        {
            if (!v.Key.StartsWith("--", StringComparison.Ordinal))
            {
                values.Add(v);
            }
        }

        return values;
    }

    /// <summary>Validates <paramref name="timing"/> and writes it into the effect, clamping times to the engine's range.</summary>
    /// <exception cref="ArgumentException">A value is out of range.</exception>
    public static void ApplyTiming(AnimationInstance a, AnimationTiming timing)
    {
        if (double.IsNaN(timing.Iterations) || timing.Iterations < 0)
        {
            throw new ArgumentException("Iterations must be 0 or more.", nameof(timing));
        }

        if (double.IsNaN(timing.IterationStart) || timing.IterationStart < 0 || double.IsInfinity(timing.IterationStart))
        {
            throw new ArgumentException("Iteration start must be a finite number, 0 or more.", nameof(timing));
        }

        if (!double.IsNaN(timing.Duration) && timing.Duration < 0)
        {
            throw new ArgumentException("Duration must be 0 or more, or NaN for auto.", nameof(timing));
        }

        if (!double.IsFinite(timing.Delay) || !double.IsFinite(timing.EndDelay))
        {
            throw new ArgumentException("Delays must be finite numbers.", nameof(timing));
        }

        string easingText = timing.Easing ?? throw new ArgumentException("The easing is null.", nameof(timing));
        EasingFunction easing = StyleComputer.ParseEasing(easingText) ?? throw new ArgumentException("The easing '" + easingText + "' does not parse.", nameof(timing));
        a.Delay = EffectTiming.ClampTime(timing.Delay);
        a.EndDelay = EffectTiming.ClampTime(timing.EndDelay);
        a.IterationStart = Math.Min(timing.IterationStart, EffectTiming.MaxIterations);
        a.Iterations = double.IsPositiveInfinity(timing.Iterations) ? timing.Iterations : Math.Min(timing.Iterations, EffectTiming.MaxIterations);
        a.DurationAuto = double.IsNaN(timing.Duration);
        a.Duration = a.DurationAuto ? 0 : EffectTiming.ClampTime(timing.Duration);
        a.FillAuto = timing.Fill == AnimationFill.Auto;
        a.Fill = timing.Fill switch
        {
            AnimationFill.Forwards => AnimationFillKind.Forwards,
            AnimationFill.Backwards => AnimationFillKind.Backwards,
            AnimationFill.Both => AnimationFillKind.Both,
            _ => AnimationFillKind.None,
        };
        a.Direction = (AnimationDirectionKind)(byte)timing.Direction;
        a.EffectEasing = ReferenceEquals(easing, EasingFunction.Linear) || easing.Text == "linear" ? null : easing;
        a.EffectEasingText = easing.Text;
    }
}
