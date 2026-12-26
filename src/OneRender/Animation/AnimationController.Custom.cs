using OneRender.Style;
using OneRender.Tree;
using RecursiveAI.OneHtml.Css;

namespace OneRender.Animation;

// Transitions of custom properties (CSS Transitions 1 §2.1 and §3 with CSS Properties and Values API 1 §5): a registered property whose
// syntax allows it interpolates, any other changes discretely and only with transition-behavior: allow-discrete.
internal sealed partial class AnimationController
{
    private readonly record struct CustomRegistration(CustomSyntax? Syntax, bool Inherits);

    private Dictionary<string, CustomRegistration>? _customRegistry;
    private int _customRegistryStamp = -1;

    // The registrations of the page, read once per recalculation: @property rules (a later rule of a name wins), then registrations the host made.
    private Dictionary<string, CustomRegistration> Registry()
    {
        if (_customRegistry is not null && _customRegistryStamp == _stamp)
        {
            return _customRegistry;
        }

        _customRegistryStamp = _stamp;
        var map = new Dictionary<string, CustomRegistration>(StringComparer.Ordinal);
        _customRegistry = map;
        if (_styles.IsNull)
        {
            return map;
        }

        DocumentStyles snapshot = _styles.ToSnapshot();
        foreach (PropertyRegistrations.Registration r in PropertyRegistrations.Scan(snapshot, CancellationToken.None))
        {
            map[r.Name] = new CustomRegistration(CustomSyntax.Parse(Unquote(r.Syntax)), r.Inherits);
        }

        foreach (RegisteredProperty rp in snapshot.Context.RegisteredProperties)
        {
            map[rp.Name] = new CustomRegistration(CustomSyntax.Parse(rp.Syntax), rp.Inherits);
        }

        return map;
    }

    // The descriptor value of an @property rule is a string; the syntax inside it is what is parsed.
    private static string Unquote(string text) =>
        text.Length >= 2 && (text[0] == '"' || text[0] == '\'') && text[^1] == text[0] ? text.Substring(1, text.Length - 2) : text;

    // Whether the computed transition-property list names this custom property (explicitly, or through all for a registered one).
    private bool CustomTransitionListed(in ComputedValues v, string name)
    {
        foreach (TransitionTarget t in v.TransitionProperty)
        {
            if (t.Kind == TransitionTargetKind.All)
            {
                if (Registry().ContainsKey(name))
                {
                    return true;
                }
            }
            else if (t.Kind == TransitionTargetKind.Unknown && string.Equals(t.Name, name, StringComparison.Ordinal))
            {
                return true;
            }
        }

        // CSS Transitions 1 section 2.1: all takes in every property, those of SVG elements too.
        return SvgValues.IsName(name) && AllListed(v.TransitionProperty);
    }

    private static bool AllListed(TransitionTarget[] targets)
    {
        foreach (TransitionTarget t in targets)
        {
            if (t.Kind == TransitionTargetKind.All)
            {
                return true;
            }
        }

        return false;
    }

    private static string CustomText(TransitionInstance t, double eased)
    {
        if (t.CustomName![0] != '-')
        {
            return SvgValues.Interpolate(t.CustomName, t.CustomFrom, t.CustomTo, eased);
        }

        if (t.CustomInterpolable)
        {
            return CustomPropertyValues.Interpolate(t.CustomFromValue!, t.CustomToValue!, eased);
        }

        // CSS Transitions 2 §3: a discrete transition swaps at 50% (the end value from 0.5 on).
        return eased >= 0.5 ? t.CustomTo : t.CustomFrom;
    }

    /// <summary>The value a custom transition shows at host time <paramref name="now"/> (the start value while it waits, the end value after it).</summary>
    private static string CustomValueAt(TransitionInstance t, double now)
    {
        EffectSample s = EffectTiming.Sample(t.LocalTime(now), t.Delay, t.Duration, 1, AnimationDirectionKind.Normal, AnimationFillKind.Both);
        if (s.Phase == EffectPhase.After)
        {
            return t.CustomTo;
        }

        return CustomText(t, t.Easing.Evaluate(s.Phase == EffectPhase.Before ? 0 : s.Progress, s.BeforeFlag));
    }

    /// <summary>
    /// The value of custom property <paramref name="name"/> on a node while a transition drives it. An inheriting registered property is
    /// also seen by descendants that inherit it from the animated element.
    /// </summary>
    /// <param name="tree">The tree the node belongs to.</param>
    /// <param name="node">The node.</param>
    /// <param name="name">The custom property name, with its leading dashes.</param>
    /// <param name="value">The transitioning value.</param>
    /// <returns>True when a running transition supplies the value.</returns>
    internal bool TryGetCustomValue(StyledTree tree, int node, string name, out string value)
    {
        value = string.Empty;
        if (_effects.Count == 0)
        {
            return false;
        }

        bool inherits = false;
        bool inheritsKnown = false;
        for (int n = node; n >= 0;)
        {
            if (_effects.TryGetValue(KeyOf(tree, n), out ElementEffects? e) && e.CustomNow is { } now && now.TryGetValue(name, out string? v))
            {
                value = v;
                return true;
            }

            if (!inheritsKnown)
            {
                inheritsKnown = true;
                inherits = !Registry().TryGetValue(name, out CustomRegistration reg) || reg.Inherits; // an unregistered one inherits
            }

            int parent = tree.ParentOf(n);
            if (!inherits || parent < 0)
            {
                return false;
            }

            // The node got the value from its parent only when it declares none of its own.
            IReadOnlyDictionary<string, string>? own = tree.CustomOf(n), up = tree.CustomOf(parent);
            string? a = null, b = null;
            bool hasA = own is not null && own.TryGetValue(name, out a);
            bool hasB = up is not null && up.TryGetValue(name, out b);
            if (hasA != hasB || !string.Equals(a, b, StringComparison.Ordinal))
            {
                return false;
            }

            n = parent;
        }

        return false;
    }

    /// <summary>Starts, reverses and cancels the transitions of custom properties of one element at a style change.</summary>
    private void UpdateCustomTransitions(StyledTree tree, ElementEffects e, int node, IReadOnlyDictionary<string, string>? beforeCustom, in ComputedValues after, double now)
    {
        IReadOnlyDictionary<string, string>? afterCustom = tree.CustomOf(node);
        TransitionTarget[] targets = after.TransitionProperty;
        bool drawing = e.Svg;
        bool any = false;
        foreach (TransitionTarget t in targets)
        {
            if (t.Kind == TransitionTargetKind.All || (t.Kind == TransitionTargetKind.Unknown && (t.Name.StartsWith("--", StringComparison.Ordinal) || (drawing && SvgValues.IsName(t.Name)))))
            {
                any = true;
                break;
            }
        }

        // Elements that share their custom properties before and after have none that changed.
        if (!any || ReferenceEquals(beforeCustom, afterCustom))
        {
            return;
        }

        // Candidate names in a defined order: the entries of both dictionaries that differ, sorted ordinally.
        var names = new List<string>();
        void Collect(IReadOnlyDictionary<string, string>? from, IReadOnlyDictionary<string, string>? other)
        {
            if (from is null)
            {
                return;
            }

            foreach (KeyValuePair<string, string> kv in from)
            {
                if (names.Contains(kv.Key))
                {
                    continue;
                }

                string? o = null;
                if (other is null || !other.TryGetValue(kv.Key, out o) || !string.Equals(o, kv.Value, StringComparison.Ordinal))
                {
                    names.Add(kv.Key);
                }
            }
        }

        Collect(beforeCustom, afterCustom);
        Collect(afterCustom, beforeCustom);
        // A running custom transition whose target did not change this time still needs a look when its property is no longer in the list; that is CancelTransitionsNotIn.
        names.Sort(StringComparer.Ordinal);
        foreach (string name in names)
        {
            // The last entry that names the property decides its timing; all matches a registered property.
            int ti = -1;
            for (int k = targets.Length - 1; k >= 0 && ti < 0; k--)
            {
                TransitionTarget t = targets[k];
                if ((t.Kind == TransitionTargetKind.Unknown && string.Equals(t.Name, name, StringComparison.Ordinal)) || (t.Kind == TransitionTargetKind.All && (Registry().ContainsKey(name) || (drawing && SvgValues.IsName(name)))))
                {
                    ti = k;
                }
            }

            if (ti < 0)
            {
                continue;
            }

            string beforeText = ValueOf(beforeCustom, name);
            TransitionInstance? running = null;
            int runningIndex = -1;
            for (int r = 0; r < e.Transitions.Count; r++)
            {
                if (string.Equals(e.Transitions[r].CustomName, name, StringComparison.Ordinal))
                {
                    running = e.Transitions[r];
                    runningIndex = r;
                    break;
                }
            }

            if (running is not null)
            {
                // The before-change style shows the running transition at its current value.
                beforeText = CustomValueAt(running, now);
            }

            string afterText = ValueOf(afterCustom, name);
            bool allowDiscrete = Pick(after.TransitionBehavior, ti);
            double durationMs = EffectTiming.ClampTime(Pick(after.TransitionDuration, ti) * 1000);
            double delayMs = EffectTiming.ClampTime(Pick(after.TransitionDelay, ti) * 1000);
            EasingFunction easing = Pick(after.TransitionTimingFunction, ti);
            ConsiderCustom(e, name, beforeText, afterText, durationMs, delayMs, easing, allowDiscrete, running, runningIndex, now);
        }
    }

    private static string ValueOf(IReadOnlyDictionary<string, string>? values, string name) =>
        values is not null && values.TryGetValue(name, out string? v) ? v : string.Empty;

    private void ConsiderCustom(ElementEffects e, string name, string before, string after, double durationMs, double delayMs, EasingFunction easing, bool allowDiscrete,
        TransitionInstance? running, int runningIndex, double now)
    {
        if (running is not null && string.Equals(running.CustomTo, after, StringComparison.Ordinal))
        {
            // CSS Transitions 1 §3.2: its end value is already the after-change value.
            return;
        }

        double combined = Math.Max(durationMs, 0) + delayMs;
        Registry().TryGetValue(name, out CustomRegistration reg);
        CustomValue? from = reg.Syntax is null ? null : CustomPropertyValues.Parse(reg.Syntax, before);
        CustomValue? to = reg.Syntax is null ? null : CustomPropertyValues.Parse(reg.Syntax, after);
        bool interpolable = name[0] != '-' ? SvgValues.CanInterpolate(name, before, after) : CustomPropertyValues.CanInterpolate(from, to);
        if (string.Equals(before, after, StringComparison.Ordinal) || combined <= 0 || !(interpolable || allowDiscrete))
        {
            if (running is not null)
            {
                CancelTransition(e, running, now);
                e.Transitions.RemoveAt(runningIndex);
                e.CustomNow?.Remove(name);
            }

            return;
        }

        double factor = 1;
        double newDelay = delayMs, newDuration = durationMs;
        string reverseStart = before;
        if (running is not null)
        {
            if (string.Equals(running.CustomReverseStart, after, StringComparison.Ordinal))
            {
                // CSS Transitions 1 §3.3: reversing part-way covers only the distance already travelled.
                double oldProgress = running.Easing.Evaluate(Math.Clamp(EffectTiming.Sample(running.LocalTime(now), running.Delay, running.Duration, 1, AnimationDirectionKind.Normal, AnimationFillKind.Both).Progress, 0, 1));
                factor = Math.Clamp(Math.Abs((oldProgress * running.ReversingShorteningFactor) + (1 - running.ReversingShorteningFactor)), 0, 1);
                newDelay = delayMs >= 0 ? delayMs : factor * delayMs;
                newDuration = factor * durationMs;
                reverseStart = running.CustomTo;
            }

            CancelTransition(e, running, now);
            e.Transitions.RemoveAt(runningIndex);
        }

        if (e.Transitions.Count >= MaxTransitionsPerElement)
        {
            return;
        }

        e.Transitions.Add(new TransitionInstance
        {
            CustomName = name,
            CustomSyntax = reg.Syntax,
            CustomFrom = before,
            CustomTo = after,
            CustomReverseStart = reverseStart,
            CustomFromValue = from,
            CustomToValue = to,
            CustomInterpolable = interpolable,
            ReversingShorteningFactor = factor,
            StartTime = now,
            Owner = this,
            Key = e.Key,
            Duration = Math.Max(newDuration, 0),
            Delay = newDelay,
            Easing = easing,
            AllowDiscrete = allowDiscrete,
            Interpolable = interpolable,
            Order = _order++,
        });
    }
}

// CSS animations of custom properties (CSS Animations 1 §3 with CSS Properties and Values API 1 §5.2).
internal sealed partial class AnimationController
{
    // Finding a rule walks every rule of every sheet, and many elements start the same animation: what was read of a name is kept while
    // the cascade has the same sheets.
    private IReadOnlyList<StyleSheetInfo>? _customKeyframeSheets;
    private Dictionary<string, List<KeyframeCustomProperties.Block>>? _customKeyframeBlocks;

    /// <summary>How many times the sheets were searched for an animation's custom properties.</summary>
    internal int KeyframeSearches { get; private set; }

    private List<KeyframeCustomProperties.Block> KeyframeBlocks(DocumentStyles styles, string name)
    {
        _customKeyframeBlocks ??= new Dictionary<string, List<KeyframeCustomProperties.Block>>(StringComparer.Ordinal);
        if (!ReferenceEquals(_customKeyframeSheets, styles.Sheets))
        {
            _customKeyframeSheets = styles.Sheets;
            _customKeyframeBlocks.Clear();
        }

        if (!_customKeyframeBlocks.TryGetValue(name, out List<KeyframeCustomProperties.Block>? blocks))
        {
            KeyframeSearches++;
            _customKeyframeBlocks[name] = blocks = KeyframeCustomProperties.Find(styles, name);
        }

        return blocks;
    }

    private void ResolveCustomKeyframes(AnimationInstance inst, ResolvedKeyframes resolved)
    {
        if (_styles.IsNull)
        {
            return;
        }

        List<KeyframeCustomProperties.Block> blocks = KeyframeBlocks(_styles.ToSnapshot(), inst.Name);
        if (blocks.Count == 0)
        {
            return;
        }

        var names = new List<string>();
        foreach (KeyframeCustomProperties.Block block in blocks)
        {
            foreach (KeyValuePair<string, string> kv in block.Values)
            {
                if (!names.Contains(kv.Key))
                {
                    names.Add(kv.Key);
                }
            }
        }

        names.Sort(StringComparer.Ordinal);
        var tracks = new CustomTrack[names.Count];
        var offsets = new List<double>();
        var values = new List<string?>();
        var easings = new List<EasingFunction?>();
        for (int n = 0; n < names.Count; n++)
        {
            offsets.Clear();
            values.Clear();
            easings.Clear();
            foreach (KeyframeCustomProperties.Block block in blocks)
            {
                string? text = null;
                foreach (KeyValuePair<string, string> kv in block.Values)
                {
                    if (string.Equals(kv.Key, names[n], StringComparison.Ordinal))
                    {
                        text = kv.Value;
                    }
                }

                if (text is null)
                {
                    continue;
                }

                offsets.Add(block.Offset);
                values.Add(text);
                easings.Add(block.Timing is null ? null : StyleComputer.ParseEasing(block.Timing));
            }

            if (offsets[0] != 0)
            {
                offsets.Insert(0, 0);
                values.Insert(0, null);
                easings.Insert(0, null);
            }

            if (offsets[^1] != 1)
            {
                offsets.Add(1);
                values.Add(null);
                easings.Add(null);
            }

            Registry().TryGetValue(names[n], out CustomRegistration reg);
            tracks[n] = new CustomTrack { Name = names[n], Offsets = offsets.ToArray(), Values = values.ToArray(), Easings = easings.ToArray(), Syntax = reg.Syntax };
        }

        inst.CustomTracks = tracks;
    }

    private void SampleCustomTrack(ElementEffects e, AnimationInstance a, CustomTrack track, in EffectSample s)
    {
        double[] offsets = track.Offsets;
        int last = offsets.Length - 1;
        double p = s.Progress;
        int i = 0;
        while (i < last - 1 && offsets[i + 1] <= p)
        {
            i++;
        }

        double o0 = offsets[i], o1 = offsets[i + 1];
        double local = o1 > o0 ? (p - o0) / (o1 - o0) : 1;
        double eased = (track.Easings[i] ?? a.Easing).Evaluate(local, s.BeforeFlag);
        string own = _tree is { } tree && e.NodeIndex >= 0 ? ValueOf(tree.CustomOf(e.NodeIndex), track.Name) : string.Empty;
        string from = track.Values[i] ?? own, to = track.Values[i + 1] ?? own;
        string result;
        CustomValue? fv = track.Syntax is null ? null : CustomPropertyValues.Parse(track.Syntax, from);
        CustomValue? tv = track.Syntax is null ? null : CustomPropertyValues.Parse(track.Syntax, to);
        if (track.Name[0] != '-')
        {
            result = SvgValues.Interpolate(track.Name, from, to, eased);
        }
        else if (CustomPropertyValues.CanInterpolate(fv, tv))
        {
            result = CustomPropertyValues.Interpolate(fv!, tv!, eased);
        }
        else
        {
            // Not interpolable: the values swap at 50% (CSS Values 4 §4.4 discrete animation type).
            result = eased < 0.5 ? from : to;
        }

        (e.CustomNow ??= new Dictionary<string, string>(StringComparer.Ordinal))[track.Name] = result;
    }
}
