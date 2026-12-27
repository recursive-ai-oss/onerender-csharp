using OneRender.Style;
using OneRender.Tree;
using RecursiveAI.OneHtml.Css;

namespace OneRender.Animation;

internal sealed partial class AnimationController
{
    // ------------------------------------------------------------------------------------------------------------ sampling

    // The values may also be those of SVG properties, which no var() reads.
    private static bool HasCustomName(Dictionary<string, string> values)
    {
        foreach (KeyValuePair<string, string> kv in values)
        {
            if (kv.Key[0] == '-')
            {
                return true;
            }
        }

        return false;
    }

    private static MotionLevel LevelOf(PropertyId id)
    {
        switch (id)
        {
            case PropertyId.Transform:
            case PropertyId.Translate:
            case PropertyId.Rotate:
            case PropertyId.Scale:
            case PropertyId.Opacity:
            case PropertyId.TransformOrigin:
            case PropertyId.OffsetPath:
            case PropertyId.OffsetDistance:
            case PropertyId.OffsetPosition:
            case PropertyId.OffsetAnchor:
            case PropertyId.OffsetRotate:
                return MotionLevel.Compositor;
            case PropertyId.Color:
            case PropertyId.BackgroundColor:
            case PropertyId.BorderTopColor:
            case PropertyId.BorderRightColor:
            case PropertyId.BorderBottomColor:
            case PropertyId.BorderLeftColor:
            case PropertyId.OutlineColor:
            case PropertyId.OutlineWidth:
            case PropertyId.OutlineOffset:
            case PropertyId.TextDecorationColor:
            case PropertyId.ColumnRuleColor:
            case PropertyId.RowRuleColor:
            case PropertyId.BoxShadow:
            case PropertyId.TextShadow:
            case PropertyId.Filter:
            case PropertyId.BackdropFilter:
            case PropertyId.ClipPath:
            case PropertyId.Visibility:
            case PropertyId.BorderTopLeftRadius:
            case PropertyId.BorderTopRightRadius:
            case PropertyId.BorderBottomRightRadius:
            case PropertyId.BorderBottomLeftRadius:
            case PropertyId.ObjectPosition:
            case PropertyId.BackgroundImage:
            case PropertyId.BackgroundPositionX:
            case PropertyId.BackgroundPositionY:
            case PropertyId.BackgroundSize:
            case PropertyId.BackgroundRepeat:
            case PropertyId.MixBlendMode:
            case PropertyId.PointerEvents:
                return MotionLevel.Paint;
            default:
                return MotionLevel.Layout;
        }
    }

    private static bool IsTransformProperty(PropertyId id) => id is PropertyId.Transform or PropertyId.Translate or PropertyId.Rotate or PropertyId.Scale or PropertyId.TransformOrigin
        or PropertyId.OffsetPath or PropertyId.OffsetDistance or PropertyId.OffsetPosition or PropertyId.OffsetAnchor or PropertyId.OffsetRotate;

    private void RebuildTouched(ElementEffects e)
    {
        _propStampValue++;
        var list = new List<PropertyId>(8);
        void Add(PropertyId p)
        {
            if (_propStamp[(int)p] != _propStampValue)
            {
                _propStamp[(int)p] = _propStampValue;
                list.Add(p);
            }
        }

        foreach (TransitionInstance t in e.Transitions)
        {
            if (t.CustomName is null)
            {
                Add(t.Property);
            }
        }

        foreach (AnimationInstance a in e.Animations)
        {
            foreach (PropertyTrack track in a.Tracks)
            {
                Add(track.Property);
            }
        }

        e.Touched = list.ToArray();
    }

    private static (bool Transform, bool Opacity) FlagsOf(ElementEffects e)
    {
        bool tr = false, op = false;
        foreach (PropertyId p in e.Touched)
        {
            tr |= p is PropertyId.Transform or PropertyId.Translate or PropertyId.Rotate or PropertyId.Scale
                or PropertyId.OffsetPath or PropertyId.OffsetDistance or PropertyId.OffsetPosition or PropertyId.OffsetAnchor or PropertyId.OffsetRotate;
            op |= p == PropertyId.Opacity;
        }

        return (tr, op);
    }

    /// <summary>Writes the animated values at <paramref name="now"/> into the element's row and queues the events that passed.</summary>
    private MotionLevel SampleElement(ElementEffects e, double now, bool initial)
    {
        StyleTable table = _table!;
        ref ComputedValues row = ref table.MutableRow(e.Row);
        MotionLevel level = initial ? MotionLevel.Layout : MotionLevel.None;
        e.CustomNow?.Clear();

        // Start from the cascaded value of every property an effect drives, then lay the effects over it in composite order.
        PropertyId[] touched = e.Touched;
        for (int i = 0; i < touched.Length; i++)
        {
            table.CopyProperty(touched[i], ref row, in e.Base);
        }

        (bool tr, bool op) = FlagsOf(e);
        if (row.AnimatesTransform != tr || row.AnimatesOpacity != op)
        {
            row.AnimatesTransform = tr;
            row.AnimatesOpacity = op;
            if (!initial && level < MotionLevel.Paint)
            {
                level = MotionLevel.Paint;
            }
        }

        if (ReferenceBoxes is { } boxes && boxes.TryGetSize(e.NodeIndex, out double rw, out double rh))
        {
            e.ReferenceWidth = rw;
            e.ReferenceHeight = rh;
        }

        var ctx = new InterpolationContext(e.ReferenceWidth, e.ReferenceHeight, e.Base.Color);
        bool structural = false;
        for (int i = 0; i < e.Transitions.Count; i++)
        {
            TransitionInstance t = e.Transitions[i];
            MotionLevel l = SampleTransition(table, e, t, now, ref row, in ctx, out bool done);
            if (l > level)
            {
                level = l;
            }

            if (done)
            {
                e.Transitions.RemoveAt(i--);
                structural = true;
                if (t.Registered)
                {
                    Unregister(t);
                }
            }
        }

        for (int i = 0; i < e.Animations.Count; i++)
        {
            AnimationInstance a = e.Animations[i];
            MotionLevel l = SampleAnimation(table, e, a, now, ref row, in ctx);
            if (l > level)
            {
                level = l;
            }
        }

        HoldSlots(e, ref row, now);

        if (structural)
        {
            RebuildTouched(e);
            (bool tr2, bool op2) = FlagsOf(e);
            if (row.AnimatesTransform != tr2 || row.AnimatesOpacity != op2)
            {
                row.AnimatesTransform = tr2;
                row.AnimatesOpacity = op2;
                if (level < MotionLevel.Paint)
                {
                    level = MotionLevel.Paint;
                }
            }
        }

        MotionLevel custom = ApplyCustomDependents(table, e, ref row);
        if (custom > level)
        {
            level = custom;
        }

        table.ResolveAnimatedWidths(ref row);
        PropagateToFollowers(_tree!, table, e);
        return level;
    }

    // CSS Properties and Values API 1 §3.3 and CSS Variables 1 §3: a standard property whose value reads var(--x) follows the animated or
    // transitioning value of --x. OneHtml re-substitutes the element's declarations with the running values placed at the animation (or
    // transition) origin; every property the effects do not write themselves then takes the result. The descendants that inherit the animated
    // custom property (the element's followers, see BuildFollowers) are resolved the same way against their own declarations, so a var() read
    // far below the animated element follows (CSS Variables 1 section 3: the value substituted is the computed value the element inherits).
    // Only pages with custom motion pay for this, and they allocate (the overrides and a computed style per tick); other pages never reach it.
    // A tick whose animated values equal the last one's changes nothing and does no work.
    private MotionLevel ApplyCustomDependents(StyleTable table, ElementEffects e, ref ComputedValues row)
    {
        bool running = e.CustomNow is { Count: > 0 } && HasCustomName(e.CustomNow);
        if (!running && !e.CustomApplied)
        {
            return MotionLevel.None;
        }

        if (running && e.CustomApplied && SameCustomValues(e))
        {
            return MotionLevel.None;
        }

        RecursiveAI.OneHtml.Css.CustomPropertyOverrides? overrides = null;
        ComputedValues source = e.Base;
        if (running)
        {
            StyledTree? tree = _tree;
            int sourceIndex = tree is null ? -1 : tree.SourceIndexOf(e.NodeIndex);
            RecursiveAI.OneHtml.Node node = sourceIndex < 0 || _styles.IsNull ? default : _styles.Document.GetNode(sourceIndex);
            if (tree is null || node.IsNull || !node.IsElement)
            {
                return MotionLevel.None;
            }

            overrides = CustomOverridesOf(e, node);

            int parent = tree.ParentOf(e.NodeIndex);
            var declarations = new OneHtmlSource();
            declarations.Reset(_styles.GetStyle(node, overrides), inheritUndeclared: true); // inherits what its parent shows
            source = table.ComputeDetached(declarations, parent < 0 ? default : tree.StyleOf(parent), parent >= 0);
        }

        e.CustomApplied = running;
        RememberCustomValues(e, running);
        MotionLevel level = MotionLevel.None;
        ComputedValues was = row;
        for (int i = 0; i < Properties.Count; i++)
        {
            var id = (PropertyId)i;
            if (Array.IndexOf(e.Touched, id) >= 0 || PropertyAnimator.ValuesEqual(table, id, in row, in source))
            {
                continue;
            }

            table.CopyProperty(id, ref row, in source);
            MotionLevel l = LevelOf(id);
            if (l > level)
            {
                level = l;
            }
        }

        NoteStructure(in was, in row);
        MotionLevel below = ApplyCustomFollowers(table, e, overrides, running);
        return below > level ? below : level;
    }

    private static RecursiveAI.OneHtml.Css.CustomPropertyOverrides CustomOverridesOf(ElementEffects e, RecursiveAI.OneHtml.Node node)
    {
        var overrides = new RecursiveAI.OneHtml.Css.CustomPropertyOverrides();
        foreach (KeyValuePair<string, string> kv in e.CustomNow!)
        {
            bool transition = false;
            for (int i = 0; i < e.Transitions.Count && !transition; i++)
            {
                transition = string.Equals(e.Transitions[i].CustomName, kv.Key, StringComparison.Ordinal);
            }

            overrides.Set(node, kv.Key, kv.Value, transition ? RecursiveAI.OneHtml.Css.CustomPropertyOverrideOrigin.Transition : RecursiveAI.OneHtml.Css.CustomPropertyOverrideOrigin.Animation);
        }

        return overrides;
    }

    // Followers made again between two samples start from their cascaded styles, and a sample that finds the same values does nothing, so
    // they take the running values of the last sample here.
    private void ResolveCustomFollowers(StyledTree tree, ElementEffects e)
    {
        if (!e.CustomApplied || e.CustomNow is not { Count: > 0 })
        {
            return;
        }

        int sourceIndex = tree.SourceIndexOf(e.NodeIndex);
        RecursiveAI.OneHtml.Node node = sourceIndex < 0 || _styles.IsNull ? default : _styles.Document.GetNode(sourceIndex);
        if (!node.IsNull && node.IsElement)
        {
            ApplyCustomFollowers(tree.Styles, e, CustomOverridesOf(e, node), true);
        }
    }

    private static bool SameCustomValues(ElementEffects e)
    {
        Dictionary<string, string>? now = e.CustomNow, last = e.CustomLast;
        if (now is null || last is null || now.Count != last.Count)
        {
            return false;
        }

        foreach (KeyValuePair<string, string> kv in now)
        {
            if (!last.TryGetValue(kv.Key, out string? v) || !string.Equals(v, kv.Value, StringComparison.Ordinal))
            {
                return false;
            }
        }

        return true;
    }

    private static void RememberCustomValues(ElementEffects e, bool running)
    {
        if (!running)
        {
            e.CustomLast?.Clear();
            return;
        }

        Dictionary<string, string> last = e.CustomLast ??= new Dictionary<string, string>(StringComparer.Ordinal);
        last.Clear();
        foreach (KeyValuePair<string, string> kv in e.CustomNow!)
        {
            last[kv.Key] = kv.Value;
        }
    }

    // The followers of an element whose custom properties are driven: elements are resolved under the same overrides as the element itself, from
    // their own declarations and the style of their (already updated) parent, and text and markers take the inherited values of their parent.
    // Without running values the followers go back to the styles they had.
    private MotionLevel ApplyCustomFollowers(StyleTable table, ElementEffects e, RecursiveAI.OneHtml.Css.CustomPropertyOverrides? overrides, bool running)
    {
        int[] nodes = e.FollowerNodes;
        StyledTree? tree = _tree;
        if (!e.CustomDriven || nodes.Length == 0 || tree is null || (running && overrides is null))
        {
            return MotionLevel.None;
        }

        MotionLevel level = MotionLevel.None;
        var declarations = new OneHtmlSource();
        for (int f = 0; f < nodes.Length; f++)
        {
            int d = nodes[f];
            // An element with effects of its own has no row here.
            if (d >= tree.Count || !e.FollowerResolved[f])
            {
                continue;
            }

            ComputedValues source;
            if (!running)
            {
                source = table[e.FollowerOriginals[f]];
            }
            else if (tree.KindOf(d) == (byte)StyledNodeKind.Element)
            {
                int sourceIndex = tree.SourceIndexOf(d);
                RecursiveAI.OneHtml.Node node = sourceIndex < 0 || _styles.IsNull ? default : _styles.Document.GetNode(sourceIndex);
                if (node.IsNull || !node.IsElement)
                {
                    continue;
                }

                declarations.Reset(_styles.GetStyle(node, overrides!), inheritUndeclared: true);
                source = table.ComputeDetached(declarations, tree.StyleOf(tree.ParentOf(d)), true);
            }
            else
            {
                source = table[e.FollowerOriginals[f]];
                ref readonly ComputedValues up = ref table[tree.StyleOf(tree.ParentOf(d))];
                for (int i = 0; i < Properties.Count; i++)
                {
                    if (Properties.IsInherited((PropertyId)i))
                    {
                        table.CopyProperty((PropertyId)i, ref source, in up);
                    }
                }
            }

            // The style just computed still holds its border and outline widths as declared: a none style makes them 0.
            table.ResolveAnimatedWidths(ref source);
            ref ComputedValues target = ref table.MutableRow(e.FollowerRows[f]);
            ComputedValues was = target;
            for (int i = 0; i < Properties.Count; i++)
            {
                var id = (PropertyId)i;
                if (PropertyAnimator.ValuesEqual(table, id, in target, in source))
                {
                    continue;
                }

                table.CopyProperty(id, ref target, in source);
                MotionLevel l = LevelOf(id);
                if (l > level)
                {
                    level = l;
                }
            }

            NoteStructure(in was, in target);
        }

        return level;
    }

    // Set when a sample wrote, into a row the boxes were generated from, a value that asks for other boxes (a custom property behind display,
    // position or float). During a recalculation rows are fresh and the tree records the change, so the boxes are compared there.
    private bool _structureStale;

    private void NoteStructure(in ComputedValues was, in ComputedValues now) => _structureStale |= !_preserveRows && !BoxTree.SameStructure(in was, in now);

    /// <summary>True, once, when samples since the last call changed which boxes the rows ask for.</summary>
    internal bool TakeStructureStale()
    {
        bool stale = _structureStale;
        _structureStale = false;
        return stale;
    }

    private MotionLevel SampleTransition(StyleTable table, ElementEffects e, TransitionInstance t, double now, ref ComputedValues row, in InterpolationContext ctx, out bool done)
    {
        done = false;
        double local = t.LocalTime(now);
        EffectSample s = EffectTiming.Sample(local, t.Delay, t.Duration, 1, AnimationDirectionKind.Normal, AnimationFillKind.Both);
        double activeMs = t.Duration;
        if (!t.RunSent)
        {
            t.RunSent = true;
            Emit(MotionEventKind.TransitionRun, e.Key, t.Name, Math.Max(Math.Min(-t.Delay, activeMs), 0), t.StartTime, t.Order);
        }

        if (s.Phase != EffectPhase.Before && !t.StartSent)
        {
            t.StartSent = true;
            Emit(MotionEventKind.TransitionStart, e.Key, t.Name, Math.Max(Math.Min(-t.Delay, activeMs), 0), t.StartTime + Math.Max(t.Delay, 0), t.Order);
        }

        double eased;
        if (s.Phase == EffectPhase.After)
        {
            eased = 1;
            if (!t.EndSent)
            {
                t.EndSent = true;
                Emit(MotionEventKind.TransitionEnd, e.Key, t.Name, activeMs, t.StartTime + t.Delay + activeMs, t.Order);
            }

            done = true;
        }
        else
        {
            eased = t.Easing.Evaluate(s.Phase == EffectPhase.Before ? 0 : s.Progress, s.BeforeFlag);
        }

        MotionLevel level = MotionLevel.None;
        bool progressChanged = !t.LastProgress.Equals(eased) || t.LastPhase != s.Phase;
        t.LastProgress = eased;
        t.LastPhase = s.Phase;
        if (progressChanged)
        {
            level = t.CustomName is null ? LevelOf(t.Property) : MotionLevel.None;
        }

        if (t.CustomName is not null)
        {
            // CSS Properties and Values API 1 §5: the animated value of a custom property is text the style reads; nothing is drawn from it directly.
            if (done)
            {
                e.CustomNow?.Remove(t.CustomName);
            }
            else
            {
                (e.CustomNow ??= new Dictionary<string, string>(StringComparer.Ordinal))[t.CustomName] = CustomText(t, eased);
            }

            return level;
        }

        if (done)
        {
            // The end value is the cascaded value, which the reset already wrote; nothing to interpolate.
            return level == MotionLevel.None ? MotionLevel.None : level;
        }

        PropertyAnimator.Interpolate(table, t.Property, in t.From, in t.To, eased, ref row, in ctx, t.Scratch);
        return level;
    }

    private MotionLevel SampleAnimation(StyleTable table, ElementEffects e, AnimationInstance a, double now, ref ComputedValues row, in InterpolationContext ctx)
    {
        double local = a.CurrentTimeAt(now);
        EffectSample s = EffectTiming.Sample(local, a.Delay, a.Duration, a.Iterations, a.Direction, a.Fill, a.EndDelay, a.IterationStart, a.Rate < 0);
        if (!a.IsScript)
        {
            EmitCssAnimationEvents(e, a, in s);
        }

        double progress = s.Progress;
        if (s.InEffect && a.EffectEasing is { } effectEasing)
        {
            // Web Animations 1 §4.10.1: the effect's timing function turns the directed progress into the transformed progress.
            progress = effectEasing.Evaluate(progress, s.BeforeFlag);
        }

        MotionLevel level = MotionLevel.None;
        bool inEffect = s.InEffect;
        bool changed = !a.LastProgress.Equals(inEffect ? progress : double.NaN) || a.LastPhase != s.Phase;
        a.LastProgress = inEffect ? progress : double.NaN;
        a.LastPhase = s.Phase;
        if (!inEffect)
        {
            // Leaving the effect (an animation without fill that ended or was cancelled) takes its values off the element.
            bool was = a.WasInEffect;
            a.WasInEffect = false;
            return was ? a.Level : MotionLevel.None;
        }

        if (changed || !a.WasInEffect)
        {
            level = a.Level;
        }

        a.WasInEffect = true;
        var sample = new EffectSample(s.Phase, true, progress, s.Iteration, s.Reversed);
        for (int i = 0; i < a.Tracks.Length; i++)
        {
            SampleTrack(table, e, a, a.Tracks[i], in sample, ref row, in ctx);
        }

        for (int i = 0; i < a.CustomTracks.Length; i++)
        {
            SampleCustomTrack(e, a, a.CustomTracks[i], in sample);
        }

        return level;
    }

    private void EmitCssAnimationEvents(ElementEffects e, AnimationInstance a, in EffectSample s)
    {
        double active = EffectTiming.ActiveDuration(a.Duration, a.Iterations);
        if (!double.IsNaN(a.StartTime))
        {
            a.LastStart = a.StartTime;
        }

        double startAt = a.LastStart + a.Delay;
        if (s.Phase != EffectPhase.Before && s.Phase != EffectPhase.Idle && !a.StartSent)
        {
            a.StartSent = true;
            Emit(MotionEventKind.AnimationStart, e.Key, a.Name, Math.Max(Math.Min(-a.Delay, active), 0), startAt, a.Order);
            a.LastIteration = s.Phase == EffectPhase.Active ? s.Iteration : double.NaN;
        }
        else if (s.Phase == EffectPhase.Active && a.StartSent && !double.IsNaN(a.LastIteration) && s.Iteration != a.LastIteration)
        {
            // CSS Animations 1 §4.2: animationiteration when the current iteration changes while active; elapsed time is the iteration boundary.
            Emit(MotionEventKind.AnimationIteration, e.Key, a.Name, s.Iteration * a.Duration, startAt + (s.Iteration * a.Duration), a.Order);
            a.LastIteration = s.Iteration;
        }
        else if (s.Phase == EffectPhase.Active && double.IsNaN(a.LastIteration))
        {
            a.LastIteration = s.Iteration;
        }

        if (s.Phase == EffectPhase.After && !a.EndSent)
        {
            a.EndSent = true;
            Emit(MotionEventKind.AnimationEnd, e.Key, a.Name, active, startAt + active, a.Order);
        }

        a.Finished = s.Phase is EffectPhase.After or EffectPhase.Idle;
    }

    private static void SampleTrack(StyleTable table, ElementEffects e, AnimationInstance a, PropertyTrack track, in EffectSample s, ref ComputedValues row, in InterpolationContext ctx)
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
        EasingFunction easing = track.Easings[i] ?? a.Easing;
        double eased = easing.Evaluate(local, s.BeforeFlag);
        int fi = track.Values[i], ti = track.Values[i + 1];
        ref readonly ComputedValues from = ref (fi < 0 ? ref e.Base : ref a.KeyframeValues[fi]);
        ref readonly ComputedValues to = ref (ti < 0 ? ref e.Base : ref a.KeyframeValues[ti]);
        if (track.Composites is { } composites && (composites[i] != Interaction.AnimationComposite.Replace || composites[i + 1] != Interaction.AnimationComposite.Replace))
        {
            // Web Animations 1 §5.4.4: each keyframe value is combined with the value underneath (the row as the earlier effects left it)
            // before the two are interpolated; the replace operation leaves the keyframe's own value.
            ComputedValues f = row, t = row;
            if (fi >= 0)
            {
                PropertyAnimator.Combine(table, track.Property, in row, in from, composites[i], ref f);
            }

            if (ti >= 0)
            {
                PropertyAnimator.Combine(table, track.Property, in row, in to, composites[i + 1], ref t);
            }

            if (!PropertyAnimator.GridTracksAllCombine(track.Property, in f, in t))
            {
                ComputedValues chosen = eased < 0.5 ? f : t;
                table.CopyProperty(track.Property, ref row, in chosen);
                return;
            }

            PropertyAnimator.Interpolate(table, track.Property, in f, in t, eased, ref row, in ctx, a.Scratch);
            return;
        }

        PropertyAnimator.Interpolate(table, track.Property, in from, in to, eased, ref row, in ctx, a.Scratch);
    }

    private static string PropertyIdName(PropertyId id) => Properties.NameOf(id);

    // ------------------------------------------------------------------------------------------------------------ cancel

    // Script animations are not the style sheet's to cancel: when the element is gone they only lose their place in its effect list and
    // attach again if the element comes back (Web Animations 1 §5.5: an animation lives as long as script holds it or it is relevant).
    private void CancelAll(ElementEffects e, double now)
    {
        foreach (TransitionInstance t in e.Transitions)
        {
            CancelTransition(e, t, now);
        }

        e.Transitions.Clear();
        foreach (AnimationInstance a in e.Animations)
        {
            if (a.IsScript)
            {
                a.Attached = false;
            }
            else
            {
                CancelAnimation(e, a, now);
            }
        }

        e.Animations.Clear();
        e.Touched = [];
    }

    private bool _onlyDisplay;

    private void CancelAllExceptDisplayTransition(ElementEffects e, double now)
    {
        for (int i = e.Transitions.Count - 1; i >= 0; i--)
        {
            TransitionInstance t = e.Transitions[i];
            if (t.CustomName is not null || t.Property != PropertyId.Display)
            {
                CancelTransition(e, t, now);
                e.Transitions.RemoveAt(i);
            }
        }

        for (int i = e.Animations.Count - 1; i >= 0; i--)
        {
            if (!e.Animations[i].IsScript)
            {
                CancelAnimation(e, e.Animations[i], now);
                e.Animations.RemoveAt(i);
            }
        }

        e.Touched = [];
    }

    private void CancelTransition(ElementEffects e, TransitionInstance t, double now)
    {
        if (t.RunSent && !t.EndSent)
        {
            double local = t.LocalTime(now);
            Emit(MotionEventKind.TransitionCancel, e.Key, t.Name, Math.Max(Math.Min(local - t.Delay, t.Duration), 0), now, t.Order);
        }

        if (t.Handle is not null && t.PlayState != PlayStateKind.Idle)
        {
            t.Cancel();
        }

        Unregister(t);
    }

    private void CancelAnimation(ElementEffects e, AnimationInstance a, double now)
    {
        _keyframeBlocks -= a.KeyframeBlocks;
        a.KeyframeBlocks = 0;
        if (a.LastPhase != EffectPhase.Idle && !a.EndSent)
        {
            double local = a.CurrentTimeAt(now);
            double active = EffectTiming.ActiveDuration(a.Duration, a.Iterations);
            Emit(MotionEventKind.AnimationCancel, e.Key, a.Name, Math.Max(Math.Min((double.IsNaN(local) ? 0 : local) - a.Delay, active), 0), now, a.Order);
        }

        if (a.Handle is not null && !a.IsScript)
        {
            if (a.PlayState != PlayStateKind.Idle)
            {
                a.Cancel();
            }

            Unregister(a);
        }
    }
}
