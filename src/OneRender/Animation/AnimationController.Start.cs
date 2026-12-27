using RecursiveAI.OneHtml;
using OneRender.Interaction;
using OneRender.Style;
using OneRender.Tree;
using RecursiveAI.OneHtml.Css;

namespace OneRender.Animation;

internal sealed partial class AnimationController
{
    // ------------------------------------------------------------------------------------------------------------ animations

    /// <summary>Matches <c>animation-name</c> and its companions against the running animations (CSS Animations 1 §3.2).</summary>
    private void UpdateAnimations(StyledTree tree, ElementEffects e, int node, in ComputedValues after, double now, bool keyframesMayDiffer = false)
    {
        foreach (AnimationInstance a in e.Animations)
        {
            a.Seen = false;
        }

        string?[] names = after.AnimationName;
        int count = Math.Min(names.Length, MaxAnimationsPerElement);
        for (int i = 0; i < count; i++)
        {
            string? name = names[i];
            if (name is null)
            {
                continue;
            }

            AnimationInstance? inst = null;
            foreach (AnimationInstance a in e.Animations)
            {
                if (!a.IsScript && !a.Seen && string.Equals(a.Name, name, StringComparison.Ordinal))
                {
                    inst = a;
                    break;
                }
            }

            double duration = Pick(after.AnimationDuration, i);
            double durationMs = double.IsNaN(duration) ? 0 : EffectTiming.ClampTime(duration * 1000);
            double delayMs = EffectTiming.ClampTime(Pick(after.AnimationDelay, i) * 1000);
            double iterations = Pick(after.AnimationIterationCount, i);
            iterations = double.IsPositiveInfinity(iterations) ? iterations : Math.Min(Math.Max(iterations, 0), EffectTiming.MaxIterations);
            AnimationDirectionKind direction = Pick(after.AnimationDirection, i);
            AnimationFillKind fill = Pick(after.AnimationFillMode, i);
            EasingFunction easing = Pick(after.AnimationTimingFunction, i);
            bool running = Pick(after.AnimationPlayState, i);

            if (inst is null)
            {
                if (_keyframeBlocks >= KeyframeBlockLimit)
                {
                    ReportKeyframeBlocks(tree);
                    continue;
                }

                ComputedStyle? cascade = e.Animations.Count >= MaxAnimationsPerElement ? null : CascadeStyleOf(tree, node);
                IReadOnlyList<ResolvedKeyframes?>? lists = cascade is null ? null : _styles.GetAnimationKeyframes(cascade);
                if (lists is null || i >= lists.Count || lists[i] is not { Keyframes.Count: > 0 } resolved)
                {
                    continue;
                }

                int blocks = Math.Min(resolved.Keyframes.Count, MaxKeyframes);
                if (blocks > KeyframeBlockLimit - _keyframeBlocks)
                {
                    ReportKeyframeBlocks(tree);
                    continue;
                }

                _keyframeBlocks += blocks;
                inst = new AnimationInstance { Name = name, StartTime = now, Order = _order++, Owner = this, Key = e.Key, CssKeyframes = resolved, KeyframeBlocks = blocks };
                inst.CountsTree = CountsTree(resolved);
                if (inst.CountsTree)
                {
                    _anyCounts = true;
                    Recount(tree, node, inst);
                }

                ResolveKeyframes(tree, e, node, inst, resolved, cascade!, in after, Cancellation);
                ResolveCustomKeyframes(tree, node, inst, resolved);
                ResolveSvgKeyframes(tree, e, inst, resolved);
                if (inst.Tracks.Length == 0 && !HasTimingEffect(inst))
                {
                    // A rule with no animatable declarations still runs (its events fire), just without values.
                }

                e.Animations.Add(inst);
            }
            else if (((inst.CountsTree && Recount(tree, node, inst)) || keyframesMayDiffer || inst.ContextBound || inst.ContainerW != after.ContainerW || inst.ContainerH != after.ContainerH)
                && inst.ScriptFrames.Length == 0 && CascadeStyleOf(tree, node) is { } current
                && _styles.GetAnimationKeyframes(current) is { } again && i < again.Count && again[i] is { Keyframes.Count: > 0 } substituted)
            {
                // The values the keyframes were computed from may have changed; times and play state are the animation's own and stay.
                // The same rule with other values: the count may differ only when the style now names another set of keyframes.
                int changed = Math.Min(substituted.Keyframes.Count, MaxKeyframes) - inst.KeyframeBlocks;
                _keyframeBlocks += changed;
                inst.KeyframeBlocks += changed;
                inst.CssKeyframes = substituted;
                ResolveKeyframes(tree, e, node, inst, substituted, current, in after, Cancellation);
                ResolveCustomKeyframes(tree, node, inst, substituted);
                ResolveSvgKeyframes(tree, e, inst, substituted);
            }

            inst.Seen = true;
            inst.ListIndex = i;
            if (!inst.TimingOverridden)
            {
                inst.Delay = delayMs;
                inst.Duration = durationMs;
                inst.Iterations = iterations;
                inst.Direction = direction;
                inst.Fill = fill;
                inst.Easing = easing;
            }

            if (inst.PlayStateOverridden)
            {
                // CSS Animations 2 §2: after a script play() or pause() the style no longer plays or pauses the animation.
                inst.CssRunning = running;
            }
            else if (running != inst.CssRunning)
            {
                // CSS Animations 2 §4.5: the procedures to play or pause run when the resolved value is newly running or paused.
                inst.CssRunning = running;
                if (!running)
                {
                    double current = inst.CurrentTimeAt(now);
                    if (!double.IsNaN(current))
                    {
                        inst.HoldTime = current;
                        inst.StartTime = double.NaN;
                    }
                }
                else if (!double.IsNaN(inst.HoldTime))
                {
                    inst.StartTime = inst.Rate == 0 ? now : now - (inst.HoldTime / inst.Rate);
                    inst.HoldTime = double.NaN;
                }
            }

            // A change of timing can bring a finished animation back to life (CSS Animations 1 §3 (a change of the animation properties)).
            inst.Finished = false;
            inst.EndSent = false;
            if (inst.Handle is not null)
            {
                inst.UpdateFinishedState(false, false);
            }
        }

        for (int i = e.Animations.Count - 1; i >= 0; i--)
        {
            AnimationInstance a = e.Animations[i];
            if (!a.Seen && !a.IsScript)
            {
                CancelAnimation(e, a, now);
                if (a.Handle is not null)
                {
                    // The animation object script holds goes idle (Web Animations 1 §4.4.14); the style sheet no longer owns it.
                    a.Cancel();
                }

                e.Animations.RemoveAt(i);
            }
        }

        // Composite order among animations is the order of animation-name (later wins), so keep them in list order.
        e.Animations.Sort(CompositeOrder);
    }

    private void ReportKeyframeBlocks(StyledTree tree)
    {
        // Once for each tree: the elements past the limit are as many as the page likes.
        if (_keyframeBlocksReported != tree.Diagnostics)
        {
            _keyframeBlocksReported = tree.Diagnostics;
            tree.Diagnostics.Add(DiagnosticKind.LimitExceeded, "more than 200,000 keyframe blocks on animated elements; further animations do not run");
        }
    }

    /// <summary>The ListIndex of every script animation: after any CSS animation, which the list order of animation-name sorts below it.</summary>
    internal const int ScriptListIndex = 1 << 24;

    // Web Animations 1 §5.4.2: CSS animations sort by the order of animation-name, animations without a class after them, in the order created.
    internal static readonly Comparison<AnimationInstance> CompositeOrder = static (x, y) =>
    {
        int c = x.ListIndex.CompareTo(y.ListIndex);
        return c != 0 ? c : x.Order.CompareTo(y.Order);
    };

    // CSS Cascade 5 §7 (the CSS-wide keywords), CSS Fonts 4 §2 (bolder, lighter, larger, smaller and relative font sizes) and CSS Color 4
    // (currentcolor): the values whose computed form is taken from elsewhere. A match inside a longer word only computes the value again.
    internal static bool DependsOnContext(string property, string value) =>
        value.Contains("inherit", StringComparison.OrdinalIgnoreCase)
        || value.Contains("unset", StringComparison.OrdinalIgnoreCase)
        || value.Contains("revert", StringComparison.OrdinalIgnoreCase)
        || value.Contains("currentcolor", StringComparison.OrdinalIgnoreCase)
        || value.Contains("bolder", StringComparison.OrdinalIgnoreCase)
        || value.Contains("lighter", StringComparison.OrdinalIgnoreCase)
        || value.Contains("larger", StringComparison.OrdinalIgnoreCase)
        || value.Contains("smaller", StringComparison.OrdinalIgnoreCase)
        || (property is "font-size" or "fontSize" && (value.Contains('%') || value.Contains("em", StringComparison.OrdinalIgnoreCase)));

    private static bool HasTimingEffect(AnimationInstance inst) => inst.Duration > 0 || inst.Delay != 0;

    private static T Pick<T>(T[] list, int index) => list[index % list.Length];

    // The element's source node and computed style in the cascade the page is styled from; the style is null without a cascade.
    private ComputedStyle? CascadeStyleOf(StyledTree tree, int node)
    {
        if (_styles.IsNull || tree.SourceDocument is null)
        {
            return null;
        }

        byte kind = tree.KindOf(node);
        if (kind is (byte)StyledNodeKind.Before or (byte)StyledNodeKind.After)
        {
            // A generated box takes the cascade of the pseudo-element of the element it belongs to.
            int owner = tree.ParentOf(node);
            int os = owner < 0 ? -1 : tree.SourceIndexOf(owner);
            RecursiveAI.OneHtml.Node on = os < 0 ? default : _styles.Document.GetNode(os);
            return on.IsNull ? null : _styles.GetPseudoStyle(on, kind == (byte)StyledNodeKind.After ? PseudoElementKind.After : PseudoElementKind.Before);
        }

        int source = tree.SourceIndexOf(node);
        RecursiveAI.OneHtml.Node n = source < 0 ? default : _styles.Document.GetNode(source);
        return n.IsNull ? null : _styles.GetStyle(n);
    }

    /// <summary>
    /// Turns the resolved keyframes of one animation into what sampling reads: each keyframe's declared values become typed values
    /// against the element's own font size and parent, then one track per property is assembled. A value that is the element's own value
    /// (the keyframes OneHtml adds at 0% and 100%, or an explicit value equal to it) stays "the underlying value" and is read from the
    /// element's base style at each tick (CSS Animations 1 §4.2).
    /// </summary>
    private static AnimationComposite ParseComposite(string? text) =>
        text is null ? AnimationComposite.Replace
        : text.Equals("add", StringComparison.OrdinalIgnoreCase) ? AnimationComposite.Add
        : text.Equals("accumulate", StringComparison.OrdinalIgnoreCase) ? AnimationComposite.Accumulate
        : AnimationComposite.Replace;

    private static void ResolveKeyframes(StyledTree tree, ElementEffects e, int node, AnimationInstance inst, ResolvedKeyframes resolved, ComputedStyle cascade, in ComputedValues after, CancellationToken cancellationToken)
    {
        StyleTable table = tree.Styles;
        inst.ContainerW = after.ContainerW;
        inst.ContainerH = after.ContainerH;
        int parentNode = tree.ParentOf(node);
        StyleId parent = parentNode >= 0 ? tree.StyleOf(parentNode) : default;
        bool hasParent = parentNode >= 0;
        // CSS Viewport 1 section 4: the keyframe values are written in the element's own units and scaled by its zoom, as its own style is, so
        // the keyframes are computed under the same zoom and the font and line height they resolve against are the unzoomed ones.
        double zoom = after.Zoom;
        string ownZoom = CssText.Number(after.Ext.OwnZoom > 0 ? after.Ext.OwnZoom : 1);
        ComponentValueList fontSize = CssTree.ParseComponentValueList(CssText.Px(after.FontSize / zoom), cancellationToken: cancellationToken).Values;
        ComponentValueList lineHeight = CssTree.ParseComponentValueList(after.LineHeight.Scaled(1 / zoom).ToCss(), cancellationToken: cancellationToken).Values;
        var source = new KeyframeSource();
        inst.ContextBound = false;
        IReadOnlyList<ResolvedKeyframe> frames = resolved.Keyframes;
        int count = Math.Min(frames.Count, MaxKeyframes);
        var values = new ComputedValues[count];
        var declared = new bool[count * Properties.Count];
        var explicitValue = new bool[count * Properties.Count];
        var easings = new EasingFunction?[count];
        var frameComposite = new AnimationComposite[count];
        for (int b = 0; b < count; b++)
        {
            if ((b & 63) == 63)
            {
                cancellationToken.ThrowIfCancellationRequested();
            }

            ResolvedKeyframe frame = frames[b];
            // CSS Animations 2 section 3.5: a keyframe's own animation-composition wins, else the animation's item of the list applies.
            frameComposite[b] = ParseComposite(frame.Composition ?? resolved.Composition);
            var decl = new StyleDeclaration();
            bool hasVerticalAlign = false;
            foreach (KeyframeValue v in frame.Values)
            {
                hasVerticalAlign |= string.Equals(v.Property, "vertical-align", StringComparison.Ordinal);
            }

            foreach (KeyframeValue v in frame.Values)
            {
                if (hasVerticalAlign && v.Property is "baseline-shift" or "alignment-baseline" or "baseline-source")
                {
                    // CSS Inline 3 §4: vertical-align is the shorthand of these longhands, and the cascade lists them beside it; the shorthand's
                    // own entry already carries the value, and a longhand track would overwrite it.
                    continue;
                }

                // CSS Fonts 4: font-stretch is the legacy name of font-width, and the cascade may hand the keyframe over under either.
                string name = string.Equals(v.Property, "font-width", StringComparison.Ordinal) ? "font-stretch" : v.Property;
                if (!Properties.TryGet(name, out PropertyId pid))
                {
                    if (!frame.IsImplicit && !v.InvalidAtComputedValueTime && ShorthandFallbacks.IsHandled(name))
                    {
                        // CSS Animations 1 §4.2: a shorthand in a keyframe stands for its longhands (border-radius, flex, mask, ...).
                        decl.TrySet(name, v.Value);
                    }

                    continue;
                }

                string text = Counted(v.Value, inst);
                inst.ContextBound |= !frame.IsImplicit && DependsOnContext(name, v.Value);
                // An added or accumulated value equal to the element's own still changes what it is combined with.
                if (frame.IsImplicit || (frameComposite[b] == AnimationComposite.Replace && !v.InvalidAtComputedValueTime && text.Equals(cascade.GetComputedValue(name), StringComparison.Ordinal)))
                {
                    // The element's own value: read from the base style when sampled.
                    if (PropertyAnimator.IsAnimatable(pid))
                    {
                        declared[(b * Properties.Count) + (int)pid] = true;
                    }

                    continue;
                }

                // The declaration store treats unset as "not declared", but in a keyframe it is a value: inherit or initial by property (CSS Animations 1 §4.2).
                if (v.InvalidAtComputedValueTime || text.Trim().Equals("unset", StringComparison.OrdinalIgnoreCase))
                {
                    text = Properties.IsInherited(pid) ? "inherit" : "initial";
                }

                decl.TrySet(name, text);
            }

            if (zoom != 1)
            {
                decl.TrySet("zoom", ownZoom);
            }

            source.Reset(decl, fontSize, lineHeight);
            values[b] = table.ComputeDetached(source, parent, hasParent);
            easings[b] = frame.TimingFunction.Equals(resolved.TimingFunction, StringComparison.Ordinal) ? null : StyleComputer.ParseEasing(frame.TimingFunction);
            for (int i = 0; i < Properties.Count; i++)
            {
                if (decl.Get((PropertyId)i, out _) != ValueOrigin.Unset && PropertyAnimator.IsAnimatable((PropertyId)i))
                {
                    declared[(b * Properties.Count) + i] = true;
                    explicitValue[(b * Properties.Count) + i] = true;
                }
            }
        }

        inst.KeyframeValues = values;

        // Properties in property order, so the result does not depend on hash or declaration order.
        var tracks = new List<PropertyTrack>();
        var offsets = new List<double>(count + 2);
        var idx = new List<int>(count + 2);
        var eas = new List<EasingFunction?>(count + 2);
        var comps = new List<AnimationComposite>(count + 2);
        MotionLevel level = MotionLevel.Compositor;
        for (int p = 0; p < Properties.Count; p++)
        {
            var id = (PropertyId)p;
            if (!PropertyAnimator.IsAnimatable(id) || IsImportantWinner(cascade, id))
            {
                continue;
            }

            offsets.Clear();
            idx.Clear();
            eas.Clear();
            comps.Clear();
            for (int b = 0; b < count; b++)
            {
                if (!declared[(b * Properties.Count) + p])
                {
                    continue;
                }

                offsets.Add(frames[b].Offset);
                idx.Add(explicitValue[(b * Properties.Count) + p] ? b : -1);
                eas.Add(easings[b]);
                comps.Add(frameComposite[b]);
            }

            if (offsets.Count == 0)
            {
                continue;
            }

            if (offsets[0] != 0)
            {
                offsets.Insert(0, 0);
                idx.Insert(0, -1);
                eas.Insert(0, null);
                comps.Insert(0, AnimationComposite.Replace);
            }

            if (offsets[^1] != 1)
            {
                offsets.Add(1);
                idx.Add(-1);
                eas.Add(null);
                comps.Add(AnimationComposite.Replace);
            }

            bool anyComposite = false;
            foreach (AnimationComposite c in comps)
            {
                anyComposite |= c != AnimationComposite.Replace;
            }

            tracks.Add(new PropertyTrack { Property = id, Offsets = offsets.ToArray(), Values = idx.ToArray(), Easings = eas.ToArray(), Composites = anyComposite ? comps.ToArray() : null });
            MotionLevel l = LevelOf(id);
            if (l > level)
            {
                level = l;
            }
        }

        inst.Tracks = tracks.ToArray();
        inst.Level = level;
        inst.Compositor = level == MotionLevel.Compositor;
    }

    // CSS Cascade 4 §6.4.1: important declarations of the author, user and user-agent origins beat animations, so an animation does
    // not drive a property whose winning declaration is !important.
    private static bool IsImportantWinner(ComputedStyle cascade, PropertyId id) =>
        cascade.GetSource(Properties.NameOf(id)) is { IsImportant: true };

    /// <summary>Declarations of one keyframe as the computer's input; font-size is the element's, so <c>em</c> in a keyframe means the element's em.</summary>
    private sealed class KeyframeSource : OneRender.Style.DeclarationSource
    {
        private StyleDeclaration? _declaration;
        private ComponentValueList _fontSize;
        private ComponentValueList _lineHeight;

        public void Reset(StyleDeclaration declaration, ComponentValueList fontSize, ComponentValueList lineHeight)
        {
            _declaration = declaration;
            _fontSize = fontSize;
            _lineHeight = lineHeight;
        }

        public override ValueOrigin Get(PropertyId id, out ComponentValueList value)
        {
            ValueOrigin origin = _declaration is null ? ValueOrigin.Unset : _declaration.Get(id, out value);
            if (_declaration is not null && origin != ValueOrigin.Unset)
            {
                _declaration.Get(id, out value);
                return origin;
            }

            if (id == PropertyId.FontSize)
            {
                value = _fontSize;
                return ValueOrigin.Specified;
            }

            if (id == PropertyId.LineHeight && !_lineHeight.IsEmpty)
            {
                // CSS Values 4 §6.1.1: lh is the element's own line-height, which a keyframe computed apart from the element must still see.
                value = _lineHeight;
                return ValueOrigin.Specified;
            }

            value = default;
            return ValueOrigin.Unset;
        }
    }

    // ------------------------------------------------------------------------------------------------------------ transitions

    private void CancelTransitionsNotIn(ElementEffects e, in ComputedValues after, double now)
    {
        for (int i = e.Transitions.Count - 1; i >= 0; i--)
        {
            TransitionInstance t = e.Transitions[i];
            if (t.CustomName is not null ? !CustomTransitionListed(in after, t.CustomName) : !TransitionListed(in after, t.Property))
            {
                CancelTransition(e, t, now);
                e.Transitions.RemoveAt(i);
            }
        }
    }

    // Whether property id appears in the computed transition-property list (CSS Transitions 1 §2.1).
    private static bool TransitionListed(in ComputedValues v, PropertyId id)
    {
        foreach (TransitionTarget t in v.TransitionProperty)
        {
            switch (t.Kind)
            {
                case TransitionTargetKind.All:
                    return PropertyAnimator.IsAnimatable(id);
                case TransitionTargetKind.Property when t.Property == id:
                    return true;
                case TransitionTargetKind.Shorthand when TransitionShorthands.TryExpand(t.Name, in v, out PropertyId[] longs) && Array.IndexOf(longs, id) >= 0:
                    return true;
            }
        }

        return false;
    }

    /// <summary>Starts, reverses and cancels transitions for one element at a style change (CSS Transitions 1 §3.2 and §3.3).</summary>
    private void UpdateTransitions(StyledTree tree, ElementEffects e, int node, IReadOnlyDictionary<string, string>? beforeCustom, in ComputedValues before, bool hasBefore, in ComputedValues after, bool configured, double now)
    {
        CancelTransitionsNotIn(e, in after, now);
        // With nothing but zero durations there is nothing to start, but a running transition whose end value is no longer the property's
        // value is still cancelled (CSS Transitions 1 section 3).
        if ((!configured && e.Transitions.Count == 0) || !hasBefore || before.Display.IsNone)
        {
            // CSS Transitions 1 §3: an element that was display: none at the previous style change event has no before-change style
            // (it had no boxes), so nothing transitions when it appears.
            return;
        }

        if (!_onlyDisplay && !_onlySlots)
        {
            UpdateCustomTransitions(tree, e, node, beforeCustom, in after, now);
        }

        // Transitions start from the before-change style: what the page last showed, with running transitions and animations at their
        // current values (the caller passes the node's style before the change).
        StyleTable table = tree.Styles;
        TransitionTarget[] targets = after.TransitionProperty;

        // The last entry that names a property decides its timing (CSS Transitions 1 §2.1), so walk the list backwards and let the first
        // writer win. Properties are visited in property order afterwards so the start order does not depend on the list.
        _propStampValue++;
        int[] entryOf = _entryScratch ??= new int[Properties.Count];
        for (int ti = targets.Length - 1; ti >= 0; ti--)
        {
            TransitionTarget t = targets[ti];
            switch (t.Kind)
            {
                case TransitionTargetKind.All:
                    for (int p = 0; p < Properties.Count; p++)
                    {
                        Mark(p, ti, entryOf);
                    }

                    break;
                case TransitionTargetKind.Property:
                    Mark((int)t.Property, ti, entryOf);
                    break;
                case TransitionTargetKind.Shorthand:
                    if (TransitionShorthands.TryExpand(t.Name, in after, out PropertyId[] longs))
                    {
                        foreach (PropertyId l in longs)
                        {
                            Mark((int)l, ti, entryOf);
                        }
                    }

                    break;
            }
        }

        // Mostly nothing differs but what a running transition shows: then only those properties have anything to decide, and the others are
        // not compared one by one.
        bool onlyRunning = DiffersOnlyInTransitions(table, e, in before, in after);
        if (onlyRunning && e.Transitions.Count == 0)
        {
            return;
        }

        // CSS Transitions 2 section 4: the transitions one style change starts are ordered by property name, and so are their events.
        foreach (int p in ByName)
        {
            if (_propStamp[p] != _propStampValue)
            {
                continue;
            }

            var id = (PropertyId)p;
            if ((_onlyDisplay && id != PropertyId.Display) || (onlyRunning && !IsTransitioning(e, id)))
            {
                continue;
            }

            if ((_skipSlots || _onlySlots) && AnchorStyle.SlotOf(id) is null == _onlySlots)
            {
                continue;
            }

            int ti = entryOf[p];
            bool allowDiscrete = Pick(after.TransitionBehavior, ti);
            if (!PropertyAnimator.IsAnimatable(id) || (!PropertyAnimator.IsInterpolable(id) && !allowDiscrete))
            {
                continue;
            }

            double durationMs = EffectTiming.ClampTime(Pick(after.TransitionDuration, ti) * 1000);
            double delayMs = EffectTiming.ClampTime(Pick(after.TransitionDelay, ti) * 1000);
            EasingFunction easing = Pick(after.TransitionTimingFunction, ti);
            if (AnimationHolds(e, id, now))
            {
                // CSS Transitions 1 §3: the before-change and after-change styles both include the animations, so an animation that
                // sets the property gives the two the same value and no transition starts; one already running is cancelled.
                for (int r = 0; r < e.Transitions.Count; r++)
                {
                    if (e.Transitions[r].CustomName is null && e.Transitions[r].Property == id)
                    {
                        CancelTransition(e, e.Transitions[r], now);
                        e.Transitions.RemoveAt(r);
                        break;
                    }
                }

                continue;
            }

            if (id is PropertyId.BorderTopWidth or PropertyId.BorderRightWidth or PropertyId.BorderBottomWidth or PropertyId.BorderLeftWidth)
            {
                // CSS Backgrounds and Borders 4 §4: the style does not change the computed width, only the used one, so the transition
                // runs between the specified widths (a running one carries on from the value it shows).
                ComputedValues b2 = before, a2 = after;
                bool runs = false;
                for (int r = 0; r < e.Transitions.Count; r++)
                {
                    runs |= e.Transitions[r].CustomName is null && e.Transitions[r].Property == id;
                }

                if (!runs)
                {
                    SpecifiedWidth(ref b2, id);
                }

                SpecifiedWidth(ref a2, id);
                ConsiderTransition(table, e, id, in b2, in a2, durationMs, delayMs, easing, allowDiscrete, now);
                continue;
            }

            ConsiderTransition(table, e, id, in before, in after, durationMs, delayMs, easing, allowDiscrete, now);
        }
    }

    private static readonly int[] ByName = PropertiesByName();

    private static int[] PropertiesByName()
    {
        int[] order = new int[Properties.Count];
        for (int i = 0; i < order.Length; i++)
        {
            order[i] = i;
        }

        Array.Sort(order, static (x, y) => string.CompareOrdinal(Properties.NameOf((PropertyId)x), Properties.NameOf((PropertyId)y)));
        return order;
    }

    private static bool DiffersOnlyInTransitions(StyleTable table, ElementEffects e, in ComputedValues before, in ComputedValues after)
    {
        if (e.Transitions.Count == 0)
        {
            return ComputedValues.ValueEquals(in before, in after);
        }

        ComputedValues rest = before;
        foreach (TransitionInstance t in e.Transitions)
        {
            if (t.CustomName is null)
            {
                table.CopyProperty(t.Property, ref rest, in after);
            }
        }

        return ComputedValues.ValueEquals(in rest, in after);
    }

    private static bool IsTransitioning(ElementEffects e, PropertyId id)
    {
        foreach (TransitionInstance t in e.Transitions)
        {
            if (t.CustomName is null && t.Property == id)
            {
                return true;
            }
        }

        return false;
    }

    private static void SpecifiedWidth(ref ComputedValues v, PropertyId id)
    {
        switch (id)
        {
            case PropertyId.BorderTopWidth: v.BorderTopWidth = v.SpecifiedBorderTopWidth; break;
            case PropertyId.BorderRightWidth: v.BorderRightWidth = v.SpecifiedBorderRightWidth; break;
            case PropertyId.BorderBottomWidth: v.BorderBottomWidth = v.SpecifiedBorderBottomWidth; break;
            default: v.BorderLeftWidth = v.SpecifiedBorderLeftWidth; break;
        }
    }

    /// <summary>True when a CSS animation on the element sets <paramref name="id"/> at <paramref name="now"/> (active, or filling).</summary>
    private static bool AnimationHolds(ElementEffects e, PropertyId id, double now)
    {
        for (int i = 0; i < e.Animations.Count; i++)
        {
            AnimationInstance a = e.Animations[i];
            if (a.IsScript)
            {
                continue;
            }

            bool tracked = false;
            for (int k = 0; k < a.Tracks.Length; k++)
            {
                if (a.Tracks[k].Property == id)
                {
                    tracked = true;
                    break;
                }
            }

            if (tracked && EffectTiming.Sample(a.CurrentTimeAt(now), a.Delay, a.Duration, a.Iterations, a.Direction, a.Fill, a.EndDelay, a.IterationStart, a.Rate < 0).InEffect)
            {
                return true;
            }
        }

        return false;
    }

    private int[]? _entryScratch;

    private void Mark(int p, int entry, int[] entryOf)
    {
        // Walking backwards: the first mark (the last entry in the list) stays.
        if (_propStamp[p] != _propStampValue)
        {
            _propStamp[p] = _propStampValue;
            entryOf[p] = entry;
        }
    }

    private static int MapNode(StyledTree tree, StyledTree previous, int node)
    {
        int source = tree.SourceIndexOf(node);
        if (source >= 0)
        {
            StyledNode n = previous.FindBySource(source);
            return n.IsNull ? previous.SvgMotionNodeOf(source) : n.Index;
        }

        return node < previous.Count && previous.KindOf(node) == tree.KindOf(node) && string.Equals(previous.TagNameOf(node), tree.TagNameOf(node), StringComparison.Ordinal) ? node : -1;
    }

    private void ConsiderTransition(StyleTable table, ElementEffects e, PropertyId id, in ComputedValues before, in ComputedValues after, double durationMs, double delayMs,
        EasingFunction easing, bool allowDiscrete, double now)
    {
        TransitionInstance? running = null;
        int runningIndex = -1;
        for (int i = 0; i < e.Transitions.Count; i++)
        {
            if (e.Transitions[i].CustomName is null && e.Transitions[i].Property == id)
            {
                running = e.Transitions[i];
                runningIndex = i;
                break;
            }
        }

        bool same = PropertyAnimator.ValuesEqual(table, id, in before, in after);
        double combined = Math.Max(durationMs, 0) + delayMs;
        if (running is null)
        {
            if (same || combined <= 0 || !Transitionable(id, in before, in after, allowDiscrete))
            {
                return;
            }

            StartTransition(e, id, in before, in after, durationMs, delayMs, easing, allowDiscrete, now, 1, in before);
            return;
        }

        // A transition is already running on this property.
        if (PropertyAnimator.ValuesEqual(table, id, in running.To, in after))
        {
            // CSS Transitions 1 §3.2: its end value is already the after-change value; leave it alone.
            return;
        }

        if (PropertyAnimator.ValuesEqual(table, id, in before, in after) || combined <= 0 || !Transitionable(id, in before, in after, allowDiscrete))
        {
            // The current value already equals the new value, or the pair cannot transition: cancel and show the new value.
            CancelTransition(e, running, now);
            e.Transitions.RemoveAt(runningIndex);
            return;
        }

        if (PropertyAnimator.ValuesEqual(table, id, in running.ReversingAdjustedStart, in after))
        {
            // Reversing a transition part-way (CSS Transitions 1 §3.3): the new one covers only the distance already travelled.
            double oldProgress = running.Easing.Evaluate(Math.Clamp(EffectTiming.Sample(running.LocalTime(now), running.Delay, running.Duration, 1, AnimationDirectionKind.Normal, AnimationFillKind.Both).Progress, 0, 1));
            double factor = Math.Abs((oldProgress * running.ReversingShorteningFactor) + (1 - running.ReversingShorteningFactor));
            factor = Math.Clamp(factor, 0, 1);
            double newDelay = delayMs >= 0 ? delayMs : factor * delayMs;
            double newDuration = factor * durationMs;
            ComputedValues adjusted = running.To;
            CancelTransition(e, running, now);
            e.Transitions.RemoveAt(runningIndex);
            StartTransition(e, id, in before, in after, newDuration, newDelay, easing, allowDiscrete, now, factor, in adjusted);
            return;
        }

        CancelTransition(e, running, now);
        e.Transitions.RemoveAt(runningIndex);
        StartTransition(e, id, in before, in after, durationMs, delayMs, easing, allowDiscrete, now, 1, in before);
    }

    private static bool Transitionable(PropertyId id, in ComputedValues from, in ComputedValues to, bool allowDiscrete) =>
        PropertyAnimator.IsInterpolable(id) && PropertyAnimator.CanInterpolate(id, in from, in to) ? true : allowDiscrete;

    private void StartTransition(ElementEffects e, PropertyId id, in ComputedValues from, in ComputedValues to, double durationMs, double delayMs, EasingFunction easing,
        bool allowDiscrete, double now, double shorteningFactor, in ComputedValues reversingAdjustedStart)
    {
        if (e.Transitions.Count >= MaxTransitionsPerElement)
        {
            return;
        }

        var t = new TransitionInstance
        {
            Property = id,
            From = from,
            To = to,
            ReversingAdjustedStart = reversingAdjustedStart,
            ReversingShorteningFactor = shorteningFactor,
            StartTime = now,
            Owner = this,
            Key = e.Key,
            Duration = Math.Max(durationMs, 0),
            Delay = delayMs,
            Easing = easing,
            AllowDiscrete = allowDiscrete,
            Order = _order++,
        };
        e.Transitions.Add(t);
    }
}
