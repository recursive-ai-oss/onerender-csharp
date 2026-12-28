using OneRender.Interaction;
using RecursiveAI.OneHtml;
using OneRender.Style;
using RecursiveAI.OneHtml.Css;
using RecursiveAI.OneHtml.Mutation;

namespace OneRender.Animation;

/// <summary>The events CSS Transitions 1 §6 and CSS Animations 1 §4.? define, as the controller queues them for dispatch.</summary>
internal enum MotionEventKind : byte
{
    /// <summary><c>transitionrun</c>.</summary>
    TransitionRun,

    /// <summary><c>transitionstart</c>.</summary>
    TransitionStart,

    /// <summary><c>transitionend</c>.</summary>
    TransitionEnd,

    /// <summary><c>transitioncancel</c>.</summary>
    TransitionCancel,

    /// <summary><c>animationstart</c>.</summary>
    AnimationStart,

    /// <summary><c>animationiteration</c>.</summary>
    AnimationIteration,

    /// <summary><c>animationend</c>.</summary>
    AnimationEnd,

    /// <summary><c>animationcancel</c>.</summary>
    AnimationCancel,
}

/// <summary>An event waiting to be dispatched. <see cref="Name"/> is the property name or the animation name.</summary>
internal struct PendingMotionEvent
{
    public MotionEventKind Kind;
    public int Key;
    public string Name;
    public double ElapsedSeconds;
    public double ScheduledTime;
    public int Order;

    /// <summary>Set when the element has left the document: the node the event is for, which its key no longer names.</summary>
    public Node Target;
}

/// <summary>A running or delayed CSS transition on one property of one element (CSS Transitions 1 §3).</summary>
internal sealed class TransitionInstance : TimedAnimation
{
    public PropertyId Property;
    public ComputedValues From;
    public ComputedValues To;
    public ComputedValues ReversingAdjustedStart;
    public double ReversingShorteningFactor = 1;
    public double Duration; // ms
    public double Delay; // ms
    public EasingFunction Easing = EasingFunction.Ease;
    public bool AllowDiscrete;
    public bool Interpolable;
    public bool RunSent;
    public bool StartSent;
    public bool EndSent;
    public double LastProgress = double.NaN;
    public EffectPhase LastPhase = EffectPhase.Before;
    public int Order;
    public InterpolationScratch Scratch = new();

    /// <summary>The custom property this transition drives (CSS Properties and Values API 1 §5), or null for a standard property. <see cref="Property"/> means nothing then.</summary>
    public string? CustomName;

    /// <summary>The registered syntax of a custom transition; null when the property is unregistered (its values only switch).</summary>
    public CustomSyntax? CustomSyntax;

    /// <summary>Start, end and reversing-adjusted start values of a custom transition, as computed text ("" for unset).</summary>
    public string CustomFrom = string.Empty;
    public string CustomTo = string.Empty;
    public string CustomReverseStart = string.Empty;

    /// <summary>The typed start and end values, and whether the pair interpolates; set only for a custom transition.</summary>
    public CustomValue? CustomFromValue;
    public CustomValue? CustomToValue;
    public bool CustomInterpolable;

    /// <summary>The name the transition goes by in events and script: the custom property or the standard one.</summary>
    public string Name => CustomName ?? Properties.NameOf(Property);

    /// <inheritdoc />
    public override double EffectEnd => Math.Max(Delay + Duration, 0);

    /// <summary>The time since the transition's start time; 0 for a transition that was cancelled.</summary>
    public double LocalTime(double now)
    {
        double t = CurrentTimeAt(now);
        return double.IsNaN(t) ? 0 : t;
    }
}

/// <summary>One property of an animation: its keyframes in offset order (CSS Animations 1 §4.2, with the implicit 0% and 100% filled in).</summary>
internal sealed class PropertyTrack
{
    public PropertyId Property;
    public double[] Offsets = [];
    public int[] Values = []; // index into the animation's keyframe values, or -1 for the element's underlying value
    public EasingFunction?[] Easings = [];

    /// <summary>The composite operation of each keyframe of the track; null when every one replaces.</summary>
    public Interaction.AnimationComposite[]? Composites;
}

/// <summary>One custom property of an animation: its keyframes in offset order with the implicit 0% and 100% filled in.</summary>
internal sealed class CustomTrack
{
    public string Name = string.Empty;
    public double[] Offsets = [];

    /// <summary>The value text of each keyframe; null is the element's own value of the property, read when sampled.</summary>
    public string?[] Values = [];
    public EasingFunction?[] Easings = [];
    public Interaction.AnimationComposite[] Composites = [];

    /// <summary>The computed value of each keyframe that reads no other property; null until first sampled.</summary>
    public string?[] Computed = [];
    public CustomSyntax? Syntax;
}

/// <summary>A CSS animation on one element: the keyframes resolved for it and the timing state (CSS Animations 1 §3).</summary>
internal sealed class AnimationInstance : TimedAnimation
{
    public string Name = string.Empty;
    public int ListIndex;

    /// <summary>A script animation made since the page was last brought up to date: its element has not been given it.</summary>
    public bool Waiting;

    /// <summary>
    /// On a mutable document, the element it is for while the page has not placed it there: while <see cref="Waiting"/>, and after that for as long as the
    /// element is not in the document. <see cref="WaitingPseudo"/> says which of its boxes.
    /// </summary>
    public MutableNode WaitingNode;

    public PseudoElementTarget WaitingPseudo;

    /// <summary>The keyframes use <c>sibling-index()</c> or <c>sibling-count()</c>, and the numbers their values were last computed with.</summary>
    public bool CountsTree;
    public int SiblingIndex;
    public int SiblingCount;
    public PropertyTrack[] Tracks = [];
    public ComputedValues[] KeyframeValues = [];

    /// <summary>The query container size the keyframe values were computed against (-1 for none): container units in them follow it.</summary>
    public double ContainerW = -1;
    public double ContainerH = -1;

    /// <summary>
    /// The keyframes hold a value that is computed from the parent or from the element's other values (<c>inherit</c>, <c>bolder</c>,
    /// <c>currentcolor</c>, ...), so they are computed again whenever the element or its parent is styled again (Web Animations 1 §5.3.3).
    /// </summary>
    public bool ContextBound;

    /// <summary>What this animation counts towards <see cref="AnimationController.MaxKeyframeBlocksHeld"/>.</summary>
    public int KeyframeBlocks;

    /// <summary>The custom properties the keyframes set (CSS Properties and Values API 1 §5), in name order; empty when none.</summary>
    public CustomTrack[] CustomTracks = [];
    public double Delay;
    public double EndDelay;
    public double IterationStart;
    public double Duration;
    public double Iterations = 1;
    public AnimationDirectionKind Direction;
    public AnimationFillKind Fill;
    public EasingFunction Easing = EasingFunction.Ease;

    /// <summary>True for an animation made through the script API; false for a CSS animation.</summary>
    public bool IsScript;

    /// <summary>True while the animation is in its element's effect list (script animations only).</summary>
    public bool Attached;

    /// <summary>The play state last applied from <c>animation-play-state</c> (true is running).</summary>
    public bool CssRunning = true;

    /// <summary>True after a script call to <c>play()</c> or <c>pause()</c> (or one that moved the animation to or from paused): the style sheet no longer plays or pauses it (CSS Animations 2 §2).</summary>
    public bool PlayStateOverridden;

    /// <summary>True after a script updated the timing of a CSS animation: later changes to the animation properties are not reflected in it (CSS Animations 2 §2).</summary>
    public bool TimingOverridden;

    /// <summary>The easing of the whole iteration (script effects); null for CSS animations, whose easing applies between keyframes.</summary>
    public EasingFunction? EffectEasing;

    /// <summary>The effect easing as text (what the script gave, in canonical form).</summary>
    public string EffectEasingText = "linear";

    /// <summary>The effect's composite operation.</summary>
    public Interaction.AnimationComposite Composite;

    /// <summary>The keyframes as the script gave them (script animations) or as the style sheet declares them (CSS animations).</summary>
    public Interaction.AnimationKeyframe[] Keyframes = [];

    /// <summary>True when the duration was <c>auto</c>.</summary>
    public bool DurationAuto;

    /// <summary>True when the fill mode was <c>auto</c> (it behaves as <c>none</c>).</summary>
    public bool FillAuto;

    /// <summary>True when the effect's tracks are built for the element this animation is attached to.</summary>
    public bool Resolved;

    /// <summary>The rule a CSS animation was started from, for reading the keyframes back.</summary>
    public ResolvedKeyframes? CssKeyframes;

    /// <summary>The keyframes of a script animation after offset processing.</summary>
    public ScriptKeyframe[] ScriptFrames = [];

    public bool Seen;
    public bool StartSent;
    public bool EndSent;
    public double LastIteration = double.NaN;
    public double LastStart;
    public bool WasInEffect;
    public double LastProgress = double.NaN;
    public EffectPhase LastPhase = EffectPhase.Idle;
    public bool Finished;
    public InterpolationScratch Scratch = new();
    public bool Compositor;
    public MotionLevel Level = MotionLevel.Layout;
    public int Order;

    /// <inheritdoc />
    public override double EffectEnd => EffectTiming.EndTime(Delay, Duration, Iterations, EndDelay);

    /// <summary>True while the animation's value can still change with time without any call from script.</summary>
    public bool Progressing => IsScript
        ? Pending != PendingKind.None || (!double.IsNaN(StartTime) && double.IsNaN(HoldTime) && Rate != 0)
        : !Finished;
}

/// <summary>Everything the animation controller tracks for one element.</summary>
/// <summary>Tells the animations how big an element's border box was in the last layout (the reference box of its transforms).</summary>
internal interface IReferenceBoxes
{
    bool TryGetSize(int node, out double width, out double height);
}

internal sealed class ElementEffects
{
    // The anchor style of the row while transitions hold some of its properties, and the cascaded one it was made from.
    public AnchorStyle? HeldFrom;
    public AnchorStyle? HeldStyle;

    public int Key;
    public int Stamp;

    // Whether what the effects do could show when they were last looked at, and the page's visual version then. The answer holds while the
    // number does: nothing else has changed.
    public long LookedAt = -1;

    public bool Unseen;

    /// <summary>The last answer to whether the effects can show, and the state of the page it was given for.</summary>
    public long SightAt;

    public bool Sight;

    /// <summary>The count of paints at the last tick whose change could show.</summary>
    public int ShownAtPaint;
    public ComputedValues Base;

    /// <summary>The element's style without any animation, its ancestors' included; <see cref="Base"/> is this with what it inherits from them.</summary>
    public ComputedValues Cascaded;

    /// <summary>What the element takes from an animated ancestor, and which of it an animation there drives.</summary>
    public readonly List<PropertyId> Fed = [], FedAnimated = [];

    /// <summary>A child takes a property that does not inherit, by saying <c>inherit</c>.</summary>
    public bool PassesUninherited;

    /// <summary>Which followers are also resolved again from their declarations when an animated custom property changes.</summary>
    public bool[] FollowerResolved = [];

    /// <summary>Nodes above the element, for following outermost first.</summary>
    public int Depth;
    public StyleId Row;
    public bool HasRow;
    public int NodeIndex;
    public List<TransitionInstance> Transitions = [];

    /// <summary>The value each running custom transition showed at the last tick, by property name; null until one runs.</summary>
    public Dictionary<string, string>? CustomNow;

    /// <summary>True while the row holds values that standard properties took from a running custom property.</summary>
    public bool CustomApplied;

    /// <summary>The custom property values the standard properties of the element and its followers were last resolved with; a tick that finds the same values skips the work.</summary>
    public Dictionary<string, string>? CustomLast;

    /// <summary>True when a running effect drives a custom property that descendants may inherit, so descendants that read it through <c>var()</c> follow.</summary>
    public bool CustomDriven;

    /// <summary>The element is one of an inline svg, or the outermost svg of a drawing that can move.</summary>
    public bool Svg;
    public string[] CustomNames = [];
    public List<AnimationInstance> Animations = [];
    public bool ChangedCompositor;
    public bool ChangedOther;
    public PropertyId[] Touched = [];

    /// <summary>Inherited properties among <see cref="Touched"/>, and the descendants whose private rows receive them.</summary>
    public PropertyId[] Inherited = [];

    /// <summary>The last <c>RefollowChanged</c> that walked this element's descendants.</summary>
    public int FollowStamp;
    public int[] FollowerNodes = [];

    // Which of Inherited each follower takes: bit i for Inherited[i]. One that declares a property itself still takes the others.
    public ulong[] FollowerMasks = [];
    public StyleId[] FollowerRows = [];

    /// <summary>The shared styles of <see cref="FollowerNodes"/> before they got private rows, so a follower can go back to its cascaded style.</summary>
    public StyleId[] FollowerOriginals = [];
    public double ReferenceWidth;
    public double ReferenceHeight;

    /// <summary>True when the element is in the list of elements whose replaced animations are to be looked for.</summary>
    public bool ReplaceDirty;

    public bool IsEmpty => Transitions.Count == 0 && Animations.Count == 0;
}
