using OneRender.Animation;
using OneRender.Style;
using OneRender.Tree;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Css;
using RecursiveAI.OneHtml.Mutation;

namespace OneRender.Interaction;

public sealed partial class InteractivePage
{
    private PageTimeline? _documentTimeline;
    private List<PageTimeline>? _timelines;
    private InputOutcome _carryOutcome;
    private bool _carryPatch;

    // Script animations made since the last update, which have not been given to their elements yet.
    private readonly List<AnimationInstance> _waiting = [];

    // Set while a script animation may be for an element that is not in the document; they are looked for again after it changed.
    private bool _anyUnplaced;
    private long _placedVersion;
    private readonly List<AnimationInstance> _unplaced = [];

    /// <summary>
    /// The default document timeline (Web Animations 1 §6.3): its current time is <see cref="AnimationTime"/>, the clock the host drives
    /// with <see cref="Advance"/>.
    /// </summary>
    public PageTimeline DocumentTimeline => _documentTimeline ??= new PageTimeline(this, 0);

    /// <summary>Makes a document timeline that starts at <paramref name="originTime"/> of the page's clock (<c>new DocumentTimeline({originTime})</c>).</summary>
    /// <param name="originTime">The origin in ms; a time that is not finite counts as 0.</param>
    /// <returns>The timeline.</returns>
    public PageTimeline CreateTimeline(double originTime)
    {
        double origin = double.IsFinite(originTime) ? EffectTiming.ClampTime(originTime) : 0;
        if (origin == 0)
        {
            return DocumentTimeline;
        }

        _timelines ??= [];
        foreach (PageTimeline t in _timelines)
        {
            if (t.OriginTime == origin)
            {
                return t;
            }
        }

        var made = new PageTimeline(this, origin);
        _timelines.Add(made);
        return made;
    }

    /// <summary>
    /// Makes an animation of <paramref name="target"/> (<c>element.animate()</c>, Web Animations 1 §6.7) and plays it. Play starts at the
    /// next frame (<see cref="PageAnimation.Pending"/> is true until then), and the effect already applies at time 0.
    /// </summary>
    /// <remarks>
    /// The call does no styling or layout. The animation reaches its element at the next update: <c>Flush</c>, <see cref="Advance"/>, or
    /// anything that reads the page. An element without a box then shows no effect until it has one.
    /// </remarks>
    /// <param name="target">An element of the page.</param>
    /// <param name="keyframes">The keyframes in property/value form; may be empty. Values come out of the style system, so <c>var()</c> is not available in them.</param>
    /// <param name="timing">The timing; null means the specification's defaults (duration auto = 0, one iteration, no fill).</param>
    /// <param name="composite">The effect's composite operation; keyframes may override it.</param>
    /// <param name="timeline">The timeline; null is the default document timeline.</param>
    /// <param name="play">False makes the animation idle, as <c>new Animation(effect)</c> does; call <see cref="PageAnimation.Play"/> to start it.</param>
    /// <returns>The animation.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="keyframes"/> is null.</exception>
    /// <exception cref="ArgumentException">The element is not of this page; keyframes or timing are invalid (offsets outside 0 to 1 or decreasing, an easing that does not parse, negative iterations or duration).</exception>
    /// <exception cref="AnimationStateException">The page already holds 65,536 script animations.</exception>
    public PageAnimation Animate(Node target, IReadOnlyList<AnimationKeyframe> keyframes, AnimationTiming? timing = null, AnimationComposite composite = AnimationComposite.Replace,
        PageTimeline? timeline = null, bool play = true)
    {
        return Animate(target, PseudoElementTarget.None, keyframes, timing, composite, timeline, play);
    }

    /// <summary>
    /// <see cref="Animate(Node, IReadOnlyList{AnimationKeyframe}, AnimationTiming?, AnimationComposite, PageTimeline?, bool)"/> for the <c>::before</c> or
    /// <c>::after</c> box of an element (<c>element.animate(keyframes, {pseudoElement: '::before'})</c>, Web Animations 1 §6.7). The animation applies
    /// while the element has that generated box, and starts over where it was when the box comes back.
    /// </summary>
    /// <param name="target">The element the generated box belongs to.</param>
    /// <param name="pseudo">The box; <see cref="PseudoElementTarget.None"/> is the element itself.</param>
    /// <param name="keyframes">The keyframes in property/value form; may be empty.</param>
    /// <param name="timing">The timing; null means the specification's defaults.</param>
    /// <param name="composite">The effect's composite operation.</param>
    /// <param name="timeline">The timeline; null is the default document timeline.</param>
    /// <param name="play">False makes the animation idle.</param>
    /// <returns>The animation.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="keyframes"/> is null.</exception>
    /// <exception cref="ArgumentException">The element is not of this page, <paramref name="pseudo"/> is not the element, <c>::before</c> or <c>::after</c>, or keyframes or timing are invalid.</exception>
    /// <exception cref="AnimationStateException">The page already holds 65,536 script animations.</exception>
    public PageAnimation Animate(Node target, PseudoElementTarget pseudo, IReadOnlyList<AnimationKeyframe> keyframes, AnimationTiming? timing = null, AnimationComposite composite = AnimationComposite.Replace,
        PageTimeline? timeline = null, bool play = true)
    {
        ArgumentNullException.ThrowIfNull(keyframes);
        if (target.IsNull || !ReferenceEquals(target.Document, _page.Document) || !target.IsElement)
        {
            throw new ArgumentException("The target must be an element of this page.", nameof(target));
        }

        // A mutable document numbers its nodes again when it is shown: the element is kept by its own node until then.
        return _mutable is null
            ? AddAnimation(default, KeyOfTarget(target, pseudo), pseudo, keyframes, timing, composite, timeline, play)
            : AddAnimation(_snap!.ToMutable(target), -1, pseudo, keyframes, timing, composite, timeline, play);
    }

    private PageAnimation AddAnimation(MutableNode node, int key, PseudoElementTarget pseudo, IReadOnlyList<AnimationKeyframe> keyframes, AnimationTiming? timing, AnimationComposite composite,
        PageTimeline? timeline, bool play)
    {
        CheckPseudo(pseudo);
        AnimationController motion = _page.Motion ?? throw new AnimationStateException("The page does not animate.");
        motion.AdvanceClock(_motionNow);
        if (motion.ScriptAnimationCount + _waiting.Count >= AnimationController.MaxScriptAnimations)
        {
            throw new AnimationStateException("The page holds the most script animations it takes.");
        }

        ScriptKeyframe[] frames = ScriptEffects.Prepare(keyframes, out AnimationKeyframe[] clones);
        var inst = new AnimationInstance
        {
            IsScript = true,
            Owner = motion,
            Key = key,
            Waiting = true,
            WaitingNode = node,
            WaitingPseudo = pseudo,
            Order = motion.NextOrder(),
            ListIndex = AnimationController.ScriptListIndex,
            Composite = composite,
            ScriptFrames = frames,
            Keyframes = clones,
            Easing = EasingFunction.Linear,
            TimelineObject = timeline is not null && !ReferenceEquals(timeline, DocumentTimeline) ? timeline : null,
            TimelineOrigin = timeline?.OriginTime ?? 0,
        };
        ScriptEffects.ApplyTiming(inst, timing ?? new AnimationTiming());
        inst.Handle = new PageAnimation(this, inst);
        if (play)
        {
            inst.Play(true);
        }

        _waiting.Add(inst);
        return inst.Handle;
    }

    // Gives the animations made since the last update to their elements, now that these have their styles and boxes, and those whose element
    // was not in the document to the elements that have arrived since.
    private void StartWaitingAnimations()
    {
        bool look = _anyUnplaced && _placedVersion != _seenVersion;
        if ((_waiting.Count == 0 && !look) || _flushing || _disposed || HasPendingChanges || _page.Motion is not { } motion)
        {
            return;
        }

        motion.AdvanceClock(_motionNow);
        _placedVersion = _seenVersion;
        bool changed = _waiting.Count > 0;
        if (look)
        {
            _anyUnplaced = false;
            motion.CollectUnplaced(_unplaced);
            foreach (AnimationInstance a in _unplaced)
            {
                if (PlaceAnimation(a))
                {
                    motion.Reconcile(a);
                    changed = true;
                }
            }

            _unplaced.Clear();
        }

        foreach (AnimationInstance a in _waiting)
        {
            a.Waiting = false;
            PlaceAnimation(a);
            motion.Reconcile(a);
        }

        _waiting.Clear();
        if (changed)
        {
            ShowMotion(motion);
        }
    }

    // An animation kept with its element's node takes the element's place in the page once the element is in the document. Web Animations 1
    // §4.5: the target stays the element whether it is connected or not; only a node that was released is gone.
    private bool PlaceAnimation(AnimationInstance a)
    {
        if (a.WaitingNode.IsNull)
        {
            return false;
        }

        if (a.WaitingNode.IsStale)
        {
            a.WaitingNode = default;
            return false;
        }

        Node node = _snap!.ToNode(a.WaitingNode);
        if (node.IsNull)
        {
            _anyUnplaced = true;
            return false;
        }

        a.Key = KeyOfTarget(node, a.WaitingPseudo);
        a.WaitingNode = default;
        return true;
    }

    /// <summary>The same as <see cref="Animate(Node, IReadOnlyList{AnimationKeyframe}, AnimationTiming?, AnimationComposite, PageTimeline?, bool)"/> for an element of the mutable document.</summary>
    /// <remarks>
    /// The element may have been made or inserted since the last update, or not be in the document at all. The animation then runs on the
    /// clock all the same and applies from when the element is inserted, at its time then. An element that is taken out after the animation
    /// reached it loses it.
    /// </remarks>
    /// <param name="target">An element of the page's mutable document.</param>
    /// <param name="keyframes">The keyframes.</param>
    /// <param name="timing">The timing.</param>
    /// <param name="composite">The effect's composite operation.</param>
    /// <param name="timeline">The timeline.</param>
    /// <param name="play">False makes the animation idle.</param>
    /// <returns>The animation.</returns>
    public PageAnimation Animate(MutableNode target, IReadOnlyList<AnimationKeyframe> keyframes, AnimationTiming? timing = null, AnimationComposite composite = AnimationComposite.Replace,
        PageTimeline? timeline = null, bool play = true) => Animate(target, PseudoElementTarget.None, keyframes, timing, composite, timeline, play);

    /// <summary><see cref="Animate(MutableNode, IReadOnlyList{AnimationKeyframe}, AnimationTiming?, AnimationComposite, PageTimeline?, bool)"/> for the <c>::before</c> or <c>::after</c> box of an element.</summary>
    /// <param name="target">An element of the page's mutable document.</param>
    /// <param name="pseudo">The box; <see cref="PseudoElementTarget.None"/> is the element itself.</param>
    /// <param name="keyframes">The keyframes.</param>
    /// <param name="timing">The timing.</param>
    /// <param name="composite">The effect's composite operation.</param>
    /// <param name="timeline">The timeline.</param>
    /// <param name="play">False makes the animation idle.</param>
    /// <returns>The animation.</returns>
    /// <exception cref="ArgumentNullException"><paramref name="keyframes"/> is null.</exception>
    /// <exception cref="ArgumentException">The node is not an element of the page's mutable document, <paramref name="pseudo"/> is not the element, <c>::before</c> or <c>::after</c>, or keyframes or timing are invalid.</exception>
    /// <exception cref="InvalidOperationException">The page follows no mutable document.</exception>
    /// <exception cref="AnimationStateException">The page already holds 65,536 script animations.</exception>
    public PageAnimation Animate(MutableNode target, PseudoElementTarget pseudo, IReadOnlyList<AnimationKeyframe> keyframes, AnimationTiming? timing = null, AnimationComposite composite = AnimationComposite.Replace,
        PageTimeline? timeline = null, bool play = true)
    {
        ArgumentNullException.ThrowIfNull(keyframes);
        CheckMutableNode(target);
        if (target.IsNull || target.Kind != NodeKind.Element)
        {
            throw new ArgumentException("The target must be an element of this page.", nameof(target));
        }

        return AddAnimation(target, -1, pseudo, keyframes, timing, composite, timeline, play);
    }

    /// <summary>
    /// Every relevant animation of the page (<c>document.getAnimations()</c>, Web Animations 1 §6.? ): animations whose effect is current or in
    /// effect and that were not replaced, in composite order: CSS transitions, CSS animations, then script animations in creation order.
    /// </summary>
    /// <returns>A new list.</returns>
    public IReadOnlyList<PageAnimation> GetAnimations() => CollectAnimations(null);

    /// <summary>The relevant animations whose effect targets <paramref name="target"/>, or with <paramref name="subtree"/> any of its descendants too (<c>element.getAnimations({subtree})</c>).</summary>
    /// <param name="target">An element.</param>
    /// <param name="subtree">True to include the descendants' animations.</param>
    /// <returns>A new list in composite order; empty for a node that is not of this page.</returns>
    public IReadOnlyList<PageAnimation> GetAnimations(Node target, bool subtree = false)
    {
        if (target.IsNull || !ReferenceEquals(target.Document, _page.Document))
        {
            return [];
        }

        var keys = new HashSet<int> { target.Index };
        if (subtree)
        {
            // The generated boxes of the element and of its descendants belong to its subtree (Web Animations 1 section 6.14).
            keys.Add(AnimationKeys.PseudoKey(target.Index, false));
            keys.Add(AnimationKeys.PseudoKey(target.Index, true));
            foreach (Node d in target.Descendants)
            {
                keys.Add(d.Index);
                keys.Add(AnimationKeys.PseudoKey(d.Index, false));
                keys.Add(AnimationKeys.PseudoKey(d.Index, true));
            }
        }

        return CollectAnimations(keys);
    }

    /// <summary>The same as <see cref="GetAnimations(Node, bool)"/> for an element of the mutable document.</summary>
    /// <param name="target">An element.</param>
    /// <param name="subtree">True to include the descendants' animations.</param>
    /// <returns>A new list in composite order.</returns>
    public IReadOnlyList<PageAnimation> GetAnimations(MutableNode target, bool subtree = false) => GetAnimations(NodeOf(target), subtree);

    private List<PageAnimation> CollectAnimations(HashSet<int>? keys)
    {
        var result = new List<PageAnimation>();
        if (_page.Motion is not { } motion)
        {
            return result;
        }

        PrepareAnimationOperation();
        var cores = new List<TimedAnimation>();
        motion.CollectAnimations(keys, cores);
        foreach (TimedAnimation core in cores)
        {
            result.Add(HandleOf(core));
        }

        return result;
    }

    private PageAnimation HandleOf(TimedAnimation core)
    {
        if (core.Handle is { } h)
        {
            return h;
        }

        // A CSS animation or transition gets its object the first time script asks; its finished state starts from what it is now, so a
        // finished one does not announce itself later.
        h = new PageAnimation(this, core);
        core.Handle = h;
        core.FinishNotified = core.PlayState == PlayStateKind.Finished;
        core.PreviousCurrentTime = core.CurrentTime;
        _page.Motion!.Register(core);
        return h;
    }

    /// <summary>The number of animation notifications waiting for <see cref="TryDequeueAnimationEvent"/>.</summary>
    public int PendingAnimationEventCount => _page.Motion?.NotificationCount ?? 0;

    /// <summary>
    /// Takes the next animation playback notification (Web Animations 1 §4.4.18): <c>finish</c>, <c>cancel</c> and <c>remove</c> events, and
    /// the settling of <c>ready</c> promises, ordered by the time they were scheduled for. Call it in a loop as a task after
    /// <see cref="Advance"/>; it runs the microtask checkpoint that finish notifications wait for first. Animations whose handle script never
    /// asked for (CSS animations and transitions nobody enumerated) queue nothing; their DOM events go through <see cref="Events"/> as before.
    /// </summary>
    /// <param name="animationEvent">The notification.</param>
    /// <returns>False when none is waiting.</returns>
    public bool TryDequeueAnimationEvent(out AnimationPlaybackEvent animationEvent)
    {
        if (_page.Motion is { } motion)
        {
            while (motion.TryDequeueNotification(out PlaybackNotification n))
            {
                if (n.Animation.Handle is { } h)
                {
                    animationEvent = new AnimationPlaybackEvent((AnimationPlaybackEventKind)(byte)n.Kind, h, n.CurrentTime, n.TimelineTime, n.ScheduledTime);
                    return true;
                }
            }
        }

        animationEvent = default;
        return false;
    }

    // ------------------------------------------------------------------ what the handle needs

    internal void PrepareAnimationOperation()
    {
        FlushPending();
        _page.Motion?.AdvanceClock(_motionNow);
    }

    // An operation on an animation that has not reached its element yet touches nothing of the page.
    internal void PrepareAnimationOperation(TimedAnimation core)
    {
        if (core is AnimationInstance { Waiting: true })
        {
            _page.Motion?.AdvanceClock(_motionNow);
        }
        else
        {
            PrepareAnimationOperation();
        }
    }

    // A script animation's play state and times follow from the clock alone; CSS decides whether a CSS animation or transition still runs.
    internal void PrepareTimingRead(TimedAnimation core)
    {
        if (core is AnimationInstance { IsScript: true })
        {
            _page.Motion?.AdvanceClock(_motionNow);
        }
        else
        {
            PrepareAnimationOperation();
        }
    }

    // The page's reaction to a change of an animation: attach or detach it, sample the element again and bring the page up to date, as
    // a frame would. The patch boxes and outcome wait for the next Advance or Repaint, so the host paints them.
    internal void AnimationChanged(TimedAnimation core)
    {
        if (_page.Motion is not { } motion || core is AnimationInstance { Waiting: true })
        {
            return;
        }

        if (core is AnimationInstance a && !_flushing)
        {
            PlaceAnimation(a);
        }

        motion.Reconcile(core);
        ShowMotion(motion);
    }

    private void ShowMotion(AnimationController motion)
    {
        MotionLevel level = motion.Tick(_motionNow, false);
        InputOutcome outcome = ApplyMotionLevel(motion, level, default);
        motion.ClearChanges();
        if (outcome != InputOutcome.None)
        {
            _carryOutcome |= outcome;
            _carryPatch = true;
        }
    }

    internal void CancelAnimation(TimedAnimation core)
    {
        if (_page.Motion is not { } motion)
        {
            return;
        }

        motion.ScriptCancel(core);
        AnimationChanged(core);
    }

    // Only the element and its ::before and ::after boxes animate; another pseudo-element must not quietly land on ::before.
    private static int KeyOfTarget(Node target, PseudoElementTarget pseudo)
    {
        CheckPseudo(pseudo);
        return target.IsNull ? -1 : pseudo == PseudoElementTarget.None ? target.Index : AnimationKeys.PseudoKey(target.Index, pseudo == PseudoElementTarget.After);
    }

    private static void CheckPseudo(PseudoElementTarget pseudo)
    {
        if (pseudo is not (PseudoElementTarget.None or PseudoElementTarget.Before or PseudoElementTarget.After))
        {
            throw new ArgumentException("Only the element itself, ::before and ::after can be animated.", nameof(pseudo));
        }
    }

    internal void SetAnimationTarget(TimedAnimation core, Node target, PseudoElementTarget pseudo)
    {
        if (core is not AnimationInstance { IsScript: true } a)
        {
            throw new ArgumentException("Only the effect of a script animation can change its target.", nameof(target));
        }

        if (!target.IsNull && (!ReferenceEquals(target.Document, _page.Document) || !target.IsElement))
        {
            throw new ArgumentException("The target must be an element of this page.", nameof(target));
        }

        // It takes its first element before it moves to another.
        if (a.Waiting)
        {
            MutableNode node = _mutable is null || target.IsNull ? default : _snap!.ToMutable(target);
            FlushPending();
            target = node.IsNull ? target : _snap!.ToNode(node);
        }

        int key = KeyOfTarget(target, pseudo);
        a.WaitingNode = default;
        if (key == a.Key)
        {
            return;
        }

        PrepareAnimationOperation();
        if (_page.Motion is { } motion)
        {
            // Off the old element first, so its style goes back to the cascade, then onto the new one at the animation's current time.
            motion.DetachScript(a);
            a.Key = key;
            a.Resolved = false;
            AnimationChanged(a);
        }
        else
        {
            a.Key = key;
        }
    }

    internal MutableNode TargetElementOf(TimedAnimation core)
    {
        if (_mutable is null)
        {
            return default;
        }

        if (core is AnimationInstance { WaitingNode.IsNull: false } a)
        {
            return a.WaitingNode.IsStale ? default : a.WaitingNode;
        }

        Node node = TargetOfAnimation(core);
        return node.IsNull ? default : MutableNodeOf(node);
    }

    internal void SetAnimationTargetElement(TimedAnimation core, MutableNode target, PseudoElementTarget pseudo)
    {
        CheckMutableNode(target);
        CheckPseudo(pseudo);
        if (core is not AnimationInstance { IsScript: true } a)
        {
            throw new ArgumentException("Only the effect of a script animation can change its target.", nameof(target));
        }

        if (!target.IsNull && target.Kind != NodeKind.Element)
        {
            throw new ArgumentException("The target must be an element of this page.", nameof(target));
        }

        FlushPending();
        Node node = target.IsNull ? default : _snap!.ToNode(target);
        if (target.IsNull || !node.IsNull)
        {
            SetAnimationTarget(core, node, pseudo);
            return;
        }

        // Off the old element; the new one is not in the document and takes the animation when it arrives.
        _page.Motion?.DetachScript(a);
        a.Key = -1;
        a.WaitingNode = target;
        a.WaitingPseudo = pseudo;
        a.Resolved = false;
        AnimationChanged(a);
    }

    internal void SetAnimationTimeline(TimedAnimation core, PageTimeline timeline)
    {
        ArgumentNullException.ThrowIfNull(timeline);
        if (core is not AnimationInstance { IsScript: true } a)
        {
            throw new ArgumentException("Only a script animation can change its timeline.", nameof(timeline));
        }

        if (!ReferenceEquals(timeline.Page, this))
        {
            throw new ArgumentException("The timeline belongs to another page.", nameof(timeline));
        }

        if (ReferenceEquals(timeline, TimelineOf(core)))
        {
            return;
        }

        PrepareAnimationOperation(a);
        a.TimelineObject = ReferenceEquals(timeline, DocumentTimeline) ? null : timeline;
        a.TimelineOrigin = timeline.OriginTime;
        // §4.4.3: a resolved start time stays and the hold time goes, then the finished state is brought up to date.
        if (!double.IsNaN(a.StartTime))
        {
            a.HoldTime = double.NaN;
        }

        a.UpdateFinishedState(false, false);
        AnimationChanged(a);
    }

    internal IReadOnlyList<KeyValuePair<string, string>> CommitStylesOf(TimedAnimation core)
    {
        var result = new List<KeyValuePair<string, string>>();
        if (core is AnimationInstance { Waiting: true })
        {
            FlushPending();
        }

        if (core is AnimationInstance { WaitingNode.IsNull: false })
        {
            throw new AnimationStateException("The target of the animation is not being rendered.");
        }

        if ((core.Key < 0 && !AnimationKeys.IsPseudo(core.Key)) || _page.Motion is not { } motion)
        {
            return result;
        }

        PrepareAnimationOperation();
        int node = motion.NodeOf(core.Key);
        StyledNode s = node < 0 ? default : _page.Styled.Make(node);
        if (s.IsNull || s.Values.Display.IsNone)
        {
            throw new AnimationStateException("The target of the animation is not being rendered.");
        }

        motion.CommitValues(core, result);
        return result;
    }

    internal Node TargetOfAnimation(TimedAnimation core)
    {
        if (core is AnimationInstance { } a && (a.Waiting || !a.WaitingNode.IsNull))
        {
            FlushPending();
            if (!_flushing)
            {
                PlaceAnimation(a);
            }
        }

        return core.Key >= 0 ? _page.Document.GetNode(core.Key) : AnimationKeys.IsPseudo(core.Key) ? _page.Document.GetNode(AnimationKeys.ElementOf(core.Key)) : default;
    }

    internal static PseudoElementTarget PseudoOf(TimedAnimation core) =>
        core is AnimationInstance w && (w.Waiting || !w.WaitingNode.IsNull) ? w.WaitingPseudo :
        !AnimationKeys.IsPseudo(core.Key) ? PseudoElementTarget.None : AnimationKeys.IsAfter(core.Key) ? PseudoElementTarget.After : PseudoElementTarget.Before;

    internal PageTimeline TimelineOf(TimedAnimation core) => core.TimelineObject ?? DocumentTimeline;

    internal static AnimationTiming TimingOf(TimedAnimation core)
    {
        switch (core)
        {
            case AnimationInstance a:
                return new AnimationTiming
                {
                    Delay = a.Delay,
                    EndDelay = a.EndDelay,
                    Fill = a.IsScript && a.FillAuto ? AnimationFill.Auto : a.Fill switch
                    {
                        AnimationFillKind.Forwards => AnimationFill.Forwards,
                        AnimationFillKind.Backwards => AnimationFill.Backwards,
                        AnimationFillKind.Both => AnimationFill.Both,
                        _ => AnimationFill.None,
                    },
                    IterationStart = a.IterationStart,
                    Iterations = a.Iterations,
                    Duration = a.DurationAuto ? double.NaN : a.Duration,
                    Direction = (AnimationPlaybackDirection)(byte)a.Direction,
                    Easing = a.EffectEasingText,
                };
            case TransitionInstance t:
                return new AnimationTiming { Delay = t.Delay, Fill = AnimationFill.Backwards, Duration = t.Duration, Easing = t.Easing.Text };
            default:
                return new AnimationTiming();
        }
    }

    internal void SetAnimationTiming(TimedAnimation core, AnimationTiming timing)
    {
        switch (core)
        {
            case AnimationInstance a:
                ScriptEffects.ApplyTiming(a, timing);
                a.TimingOverridden = !a.IsScript;
                break;
            case TransitionInstance t:
                if (!double.IsFinite(timing.Delay) || (!double.IsNaN(timing.Duration) && timing.Duration < 0))
                {
                    throw new ArgumentException("The delay must be finite and the duration 0 or more.", nameof(timing));
                }

                EasingFunction easing = StyleComputer.ParseEasing(timing.Easing ?? string.Empty) ?? throw new ArgumentException("The easing does not parse.", nameof(timing));
                t.Delay = EffectTiming.ClampTime(timing.Delay);
                t.Duration = double.IsNaN(timing.Duration) ? 0 : EffectTiming.ClampTime(timing.Duration);
                t.Easing = easing;
                break;
        }

        core.UpdateFinishedState(false, false);
        AnimationChanged(core);
    }

    internal static ComputedAnimationTiming ComputedTimingOf(TimedAnimation core)
    {
        double local = core.CurrentTime;
        switch (core)
        {
            case AnimationInstance a:
            {
                EffectSample s = EffectTiming.Sample(local, a.Delay, a.Duration, a.Iterations, a.Direction, a.Fill, a.EndDelay, a.IterationStart, a.Rate < 0);
                double progress = s.InEffect ? (a.EffectEasing is { } ee ? ee.Evaluate(s.Progress, s.BeforeFlag) : s.Progress) : double.NaN;
                AnimationTiming t = TimingOf(a);
                return new ComputedAnimationTiming(a.Delay, a.EndDelay, t.Fill == AnimationFill.Auto ? AnimationFill.None : t.Fill, a.IterationStart, a.Iterations, a.Duration,
                    t.Direction, a.EffectEasingText, a.EffectEnd, EffectTiming.ActiveDuration(a.Duration, a.Iterations), local, progress, s.InEffect ? s.Iteration : double.NaN, PhaseOf(s.Phase));
            }

            case TransitionInstance tr:
            {
                EffectSample s = EffectTiming.Sample(local, tr.Delay, tr.Duration, 1, AnimationDirectionKind.Normal, AnimationFillKind.Both, 0, 0, tr.Rate < 0);
                double progress = s.InEffect ? tr.Easing.Evaluate(s.Progress, s.BeforeFlag) : double.NaN;
                return new ComputedAnimationTiming(tr.Delay, 0, AnimationFill.Backwards, 0, 1, tr.Duration, AnimationPlaybackDirection.Normal, tr.Easing.Text, tr.EffectEnd,
                    tr.Duration, local, progress, s.InEffect ? s.Iteration : double.NaN, PhaseOf(s.Phase));
            }

            default:
                return default;
        }
    }

    private static AnimationPhase PhaseOf(EffectPhase p) => p switch
    {
        EffectPhase.Before => AnimationPhase.Before,
        EffectPhase.Active => AnimationPhase.Active,
        EffectPhase.After => AnimationPhase.After,
        _ => AnimationPhase.Idle,
    };

    internal static IReadOnlyList<AnimationKeyframe> KeyframesOf(TimedAnimation core)
    {
        var result = new List<AnimationKeyframe>();
        switch (core)
        {
            case AnimationInstance { IsScript: true } a:
                foreach (AnimationKeyframe k in a.Keyframes)
                {
                    result.Add(k.Clone());
                }

                break;
            case AnimationInstance { CssKeyframes: { } css }:
                foreach (ResolvedKeyframe frame in css.Keyframes)
                {
                    if (frame.IsImplicit)
                    {
                        continue;
                    }

                    // CSS Animations 2 section 4: the easing in its serialized form, and the composite operation the keyframe runs with.
                    var k = new AnimationKeyframe
                    {
                        Offset = frame.Offset,
                        ComputedOffset = frame.Offset,
                        Easing = StyleComputer.ParseEasing(frame.TimingFunction)?.Text ?? frame.TimingFunction,
                        Composite = AnimationController.ParseComposite(frame.Composition ?? css.Composition),
                    };
                    foreach (KeyframeValue v in frame.Values)
                    {
                        k.Set(v.Property, v.Value);
                    }

                    result.Add(k);
                }

                break;
            case TransitionInstance t:
            {
                if (t.CustomName is not null)
                {
                    result.Add(new AnimationKeyframe { Offset = 0, ComputedOffset = 0, Easing = "linear" }.Set(t.CustomName, t.CustomFrom));
                    result.Add(new AnimationKeyframe { Offset = 1, ComputedOffset = 1, Easing = "linear" }.Set(t.CustomName, t.CustomTo));
                    break;
                }

                string name = Properties.NameOf(t.Property);
                result.Add(new AnimationKeyframe { Offset = 0, ComputedOffset = 0, Easing = "linear" }.Set(name, ComputedValueText.Get(name, in t.From) ?? string.Empty));
                result.Add(new AnimationKeyframe { Offset = 1, ComputedOffset = 1, Easing = "linear" }.Set(name, ComputedValueText.Get(name, in t.To) ?? string.Empty));
                break;
            }
        }

        return result;
    }

    internal void SetScriptKeyframes(AnimationInstance a, IReadOnlyList<AnimationKeyframe> keyframes)
    {
        ScriptKeyframe[] frames = ScriptEffects.Prepare(keyframes, out AnimationKeyframe[] clones);
        a.ScriptFrames = frames;
        a.Keyframes = clones;
        RebuildScriptEffect(a);
    }

    internal void RebuildScriptEffect(AnimationInstance a)
    {
        if (_page.Motion is { } motion)
        {
            motion.RebuildScript(a);
            AnimationChanged(a);
        }
    }
}
