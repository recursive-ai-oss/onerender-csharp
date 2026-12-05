using System.Linq;
using OneRender.Image;
using OneRender.Interaction;
using OneRender.Painting;
using OneRender.TestSupport;
using RecursiveAI.OneHtml;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// The script animation API: the timing model of Web Animations 1 §4.4 (play, pause, seek, rate, finish, cancel, reverse), the effect
/// model (§4.5, §4.8), composite order and replace state (§5.4, §5.5), and CSS animations and transitions seen as the same handles.
/// Every expectation follows the cited sections; times are the host's milliseconds.
/// </summary>
public class WebAnimationsTests
{
    private static InteractivePage Page(string css = "", string body = "<div id=a style='width:100px;height:50px'>x</div><div id=b style='width:10px;height:10px'>y</div>")
    {
        string html = Ix.Head.Replace("</style>", css + "</style>", StringComparison.Ordinal) + body + "</body></html>";
        return InteractivePage.Create(html, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 300, AnimationTime = 0 });
    }

    private static double Opacity(InteractivePage p, string id) => p.Page.Styled.FindBySource(Ix.Id(p, id).Index).Values.Opacity;

    private static List<AnimationKeyframe> Fade(double from = 0, double to = 1) =>
        [new AnimationKeyframe().Set("opacity", Fmt(from)), new AnimationKeyframe().Set("opacity", Fmt(to))];

    private static string Fmt(double v) => v.ToString(System.Globalization.CultureInfo.InvariantCulture);

    private static PageAnimation Start(InteractivePage p, string id = "a", double duration = 1000, AnimationFill fill = AnimationFill.Both, double iterations = 1, double from = 0, double to = 1) =>
        p.Animate(Ix.Id(p, id), Fade(from, to), new AnimationTiming { Duration = duration, Fill = fill, Iterations = iterations });

    private static List<AnimationPlaybackEventKind> Drain(InteractivePage p)
    {
        var kinds = new List<AnimationPlaybackEventKind>();
        while (p.TryDequeueAnimationEvent(out AnimationPlaybackEvent e))
        {
            kinds.Add(e.Kind);
        }

        return kinds;
    }

    // ------------------------------------------------------------------ play, ready, finish

    [Fact]
    public void AnimateAppliesAtTimeZeroAndStartsAtTheNextFrame()
    {
        InteractivePage p = Page();
        PageAnimation a = Start(p);
        // §4.4.8: play() leaves a pending task; the hold time is 0 so the first frame is already drawn.
        Assert.True(a.Pending);
        Assert.Equal(AnimationPlayState.Running, a.PlayState);
        Assert.Equal(0, a.CurrentTime);
        Assert.True(double.IsNaN(a.StartTime));
        Assert.Equal(0, Opacity(p, "a"), 6);
        Assert.True(p.IsAnimating);

        p.Advance(100);
        Assert.False(a.Pending);
        Assert.Equal(100, a.StartTime);
        Assert.Equal(0, a.CurrentTime, 6);
        p.Advance(600);
        Assert.Equal(500, a.CurrentTime, 6);
        Assert.Equal(0.5, Opacity(p, "a"), 6);
        Assert.Equal([AnimationPlaybackEventKind.Ready], Drain(p));
    }

    [Fact]
    public void FinishQueuesAFinishEventAtTheEffectEndAndHoldsTheFillValue()
    {
        InteractivePage p = Page();
        PageAnimation a = Start(p);
        p.Advance(100);
        p.Advance(600);
        Drain(p);
        p.Advance(1500);
        Assert.Equal(AnimationPlayState.Finished, a.PlayState);
        Assert.Equal(1000, a.CurrentTime);
        Assert.Equal(1, Opacity(p, "a"), 6);
        Assert.True(p.TryDequeueAnimationEvent(out AnimationPlaybackEvent e));
        Assert.Equal(AnimationPlaybackEventKind.Finish, e.Kind);
        Assert.Same(a, e.Animation);
        Assert.Equal(1000, e.CurrentTime);
        // §4.4.12: the scheduled time is the effect end on the timeline (start 100 + 1000), not the frame that noticed it.
        Assert.Equal(1100, e.ScheduledTime);
        Assert.Equal(1500, e.TimelineTime);
        Assert.False(p.TryDequeueAnimationEvent(out _));
        Assert.True(a.FinishedPromiseResolved);
    }

    [Fact]
    public void ANonFillingAnimationLeavesTheElementWhenItEnds()
    {
        InteractivePage p = Page();
        PageAnimation a = Start(p, fill: AnimationFill.None, from: 0.25, to: 0.25);
        p.Advance(0);
        Assert.Equal(0.25, Opacity(p, "a"), 6);
        p.Advance(1000);
        Assert.Equal(AnimationPlayState.Finished, a.PlayState);
        Assert.Equal(1, Opacity(p, "a"), 6);
        Assert.Empty(p.GetAnimations());
    }

    // ------------------------------------------------------------------ pause, seek, rate

    [Fact]
    public void PauseHoldsTheCurrentTimeAtTheNextFrameAndPlayResumesFromIt()
    {
        InteractivePage p = Page();
        PageAnimation a = Start(p);
        p.Advance(0);
        p.Advance(300);
        a.Pause();
        Assert.True(a.Pending);
        Assert.Equal(AnimationPlayState.Paused, a.PlayState);
        p.Advance(500);
        // §4.4.9: the pause task reads the time of the frame that completed it.
        Assert.False(a.Pending);
        Assert.Equal(500, a.CurrentTime, 6);
        Assert.True(double.IsNaN(a.StartTime));
        p.Advance(900);
        Assert.Equal(0.5, Opacity(p, "a"), 6);
        a.Play();
        p.Advance(1000);
        Assert.Equal(500, a.CurrentTime, 6);
        p.Advance(1200);
        Assert.Equal(0.7, Opacity(p, "a"), 6);
    }

    [Fact]
    public void SeekingAPausedAnimationShowsTheValueAtOnce()
    {
        InteractivePage p = Page();
        PageAnimation a = Start(p);
        p.Advance(0);
        a.Pause();
        p.Advance(100);
        a.CurrentTime = 250;
        Assert.Equal(0.25, Opacity(p, "a"), 6);
        Assert.Equal(AnimationPlayState.Paused, a.PlayState);
        // §4.4.4: the null current time of a paused animation cannot be set while it has one.
        Assert.Throws<ArgumentException>(() => a.CurrentTime = double.NaN);
    }

    [Fact]
    public void SeekingPastTheEndOfAPausedAnimationDoesNotFinishItUntilPlayed()
    {
        InteractivePage p = Page();
        PageAnimation a = Start(p);
        p.Advance(0);
        a.Pause();
        p.Advance(10);
        a.CurrentTime = 5000;
        // §4.4.17: paused wins over finished.
        Assert.Equal(AnimationPlayState.Paused, a.PlayState);
        Assert.Equal(1, Opacity(p, "a"), 6);
    }

    [Fact]
    public void ANegativePlaybackRateRunsBackwardsAndFinishesAtZero()
    {
        InteractivePage p = Page();
        PageAnimation a = Start(p);
        p.Advance(0);
        p.Advance(400);
        a.PlaybackRate = -1;
        // §4.4.15.1: setting the rate keeps the current time.
        Assert.Equal(400, a.CurrentTime, 6);
        p.Advance(600);
        Assert.Equal(200, a.CurrentTime, 6);
        Assert.Equal(0.2, Opacity(p, "a"), 6);
        Drain(p);
        p.Advance(900);
        Assert.Equal(AnimationPlayState.Finished, a.PlayState);
        Assert.Equal(0, a.CurrentTime);
        Assert.Contains(AnimationPlaybackEventKind.Finish, Drain(p));
    }

    [Fact]
    public void ReverseOfAFinishedAnimationPlaysItBackFromTheEnd()
    {
        InteractivePage p = Page();
        PageAnimation a = Start(p);
        p.Advance(0);
        p.Advance(1000);
        Assert.Equal(AnimationPlayState.Finished, a.PlayState);
        a.Reverse();
        Assert.Equal(-1, a.EffectivePlaybackRate);
        Assert.True(a.Pending);
        p.Advance(1100);
        Assert.Equal(-1, a.PlaybackRate);
        p.Advance(1300);
        Assert.Equal(800, a.CurrentTime, 6);
        Assert.Equal(0.8, Opacity(p, "a"), 6);
        Assert.Equal(AnimationPlayState.Running, a.PlayState);
    }

    [Fact]
    public void UpdatePlaybackRateKeepsTheCurrentTimeAndAppliesAtTheNextFrame()
    {
        InteractivePage p = Page();
        PageAnimation a = Start(p);
        p.Advance(0);
        p.Advance(200);
        a.UpdatePlaybackRate(2);
        Assert.Equal(1, a.PlaybackRate);
        Assert.Equal(2, a.EffectivePlaybackRate);
        p.Advance(300);
        Assert.Equal(2, a.PlaybackRate);
        Assert.Equal(300, a.CurrentTime, 6);
        p.Advance(400);
        Assert.Equal(500, a.CurrentTime, 6);
    }

    [Fact]
    public void ARateOfZeroHoldsTheCurrentTime()
    {
        InteractivePage p = Page();
        PageAnimation a = Start(p);
        p.Advance(0);
        p.Advance(300);
        a.PlaybackRate = 0;
        p.Advance(800);
        Assert.Equal(300, a.CurrentTime, 6);
        Assert.Throws<AnimationStateException>(a.Finish);
    }

    [Fact]
    public void StartTimeCanBeSetAndMovesTheAnimation()
    {
        InteractivePage p = Page();
        PageAnimation a = Start(p);
        p.Advance(0);
        p.Advance(100);
        a.StartTime = 50;
        Assert.Equal(50, a.CurrentTime, 6);
        Assert.False(a.Pending);
        a.StartTime = double.NaN;
        // §4.4.5: an unresolved start time holds the previous current time.
        Assert.Equal(AnimationPlayState.Paused, a.PlayState);
        Assert.Equal(50, a.CurrentTime, 6);
    }

    // ------------------------------------------------------------------ finish and cancel

    [Fact]
    public void FinishJumpsToTheEndAndNotifiesAtOnce()
    {
        InteractivePage p = Page();
        PageAnimation a = Start(p);
        p.Advance(0);
        a.Finish();
        Assert.Equal(AnimationPlayState.Finished, a.PlayState);
        Assert.Equal(1000, a.CurrentTime);
        Assert.Equal(1, Opacity(p, "a"), 6);
        Assert.Contains(AnimationPlaybackEventKind.Finish, Drain(p));
    }

    [Fact]
    public void FinishWithInfiniteIterationsThrowsAndChangesNothing()
    {
        InteractivePage p = Page();
        PageAnimation a = Start(p, iterations: double.PositiveInfinity);
        p.Advance(0);
        p.Advance(250);
        Assert.Throws<AnimationStateException>(a.Finish);
        Assert.Equal(250, a.CurrentTime, 6);
        Assert.Equal(AnimationPlayState.Running, a.PlayState);
        Assert.True(double.IsPositiveInfinity(a.GetComputedTiming().EndTime));
    }

    [Fact]
    public void ReverseOfAnIdleAnimationWithInfiniteEndThrows()
    {
        InteractivePage p = Page();
        PageAnimation a = p.Animate(Ix.Id(p, "a"), Fade(), new AnimationTiming { Duration = 1000, Iterations = double.PositiveInfinity }, play: false);
        Assert.Equal(AnimationPlayState.Idle, a.PlayState);
        a.PlaybackRate = -1;
        // §4.4.8: a negative rate has to start at the effect end, which is infinite.
        Assert.Throws<AnimationStateException>(a.Play);
    }

    [Fact]
    public void CancelMakesTheAnimationIdleRemovesItsEffectAndQueuesCancel()
    {
        InteractivePage p = Page();
        PageAnimation a = Start(p, from: 0.2, to: 0.2);
        p.Advance(0);
        Drain(p);
        Assert.Equal(0.2, Opacity(p, "a"), 6);
        a.Cancel();
        Assert.Equal(AnimationPlayState.Idle, a.PlayState);
        Assert.True(double.IsNaN(a.CurrentTime));
        Assert.Equal(1, Opacity(p, "a"), 6);
        Assert.True(p.TryDequeueAnimationEvent(out AnimationPlaybackEvent e));
        Assert.Equal(AnimationPlaybackEventKind.Cancel, e.Kind);
        Assert.True(double.IsNaN(e.CurrentTime));
        Assert.Empty(p.GetAnimations());
        // §4.4.8: play() on an idle animation starts it again from 0.
        a.Play();
        p.Advance(10);
        Assert.Equal(AnimationPlayState.Running, a.PlayState);
        Assert.Single(p.GetAnimations());
    }

    [Fact]
    public void CancelOfAnAnimationWithAPendingTaskRejectsReady()
    {
        InteractivePage p = Page();
        PageAnimation a = Start(p);
        int gen = a.ReadyGeneration;
        a.Cancel();
        List<AnimationPlaybackEventKind> kinds = Drain(p);
        Assert.Contains(AnimationPlaybackEventKind.ReadyRejected, kinds);
        Assert.Contains(AnimationPlaybackEventKind.Cancel, kinds);
        Assert.True(a.ReadyGeneration > gen);
    }

    // ------------------------------------------------------------------ the effect

    [Fact]
    public void DelayAndFillDecideWhatTheEffectDoesBeforeAndAfter()
    {
        InteractivePage p = Page();
        PageAnimation none = p.Animate(Ix.Id(p, "a"), Fade(0.5, 0.5), new AnimationTiming { Duration = 1000, Delay = 500 });
        PageAnimation back = p.Animate(Ix.Id(p, "b"), Fade(0.25, 0.25), new AnimationTiming { Duration = 1000, Delay = 500, Fill = AnimationFill.Backwards });
        p.Advance(0);
        p.Advance(100);
        Assert.Equal(AnimationPhase.Before, none.GetComputedTiming().Phase);
        Assert.True(double.IsNaN(none.GetComputedTiming().Progress));
        Assert.Equal(1, Opacity(p, "a"), 6);
        Assert.Equal(0.25, Opacity(p, "b"), 6);
        Assert.Equal(0, back.GetComputedTiming().Progress);
        p.Advance(700);
        Assert.Equal(AnimationPhase.Active, none.GetComputedTiming().Phase);
        Assert.Equal(0.5, Opacity(p, "a"), 6);
        p.Advance(1700);
        // §4.4.17: with no fill the animation ends with its active interval.
        Assert.Equal(AnimationPhase.After, none.GetComputedTiming().Phase);
        Assert.Equal(1, Opacity(p, "a"), 6);
        Assert.Equal(1, Opacity(p, "b"), 6);
    }

    [Fact]
    public void ComputedTimingResolvesDefaultsAndReportsProgress()
    {
        InteractivePage p = Page();
        PageAnimation a = p.Animate(Ix.Id(p, "a"), Fade(), new AnimationTiming { Duration = 2000, Iterations = 2.5, Direction = AnimationPlaybackDirection.Alternate, Delay = 100, EndDelay = 50, Easing = "ease-in" });
        p.Advance(0);
        p.Advance(100);
        p.Advance(100 + 3000);
        ComputedAnimationTiming c = a.GetComputedTiming();
        Assert.Equal(AnimationFill.None, c.Fill);
        Assert.Equal(5000, c.ActiveDuration);
        Assert.Equal(5150, c.EndTime);
        Assert.Equal(AnimationPhase.Active, c.Phase);
        Assert.Equal(1, c.CurrentIteration);
        Assert.Equal(3100, c.LocalTime, 6);
        // Iteration 1 of an alternating effect runs backwards: simple progress 0.5 gives directed 0.5; ease-in(0.5) is below 0.5.
        Assert.InRange(c.Progress, 0.2, 0.4);
        AnimationTiming t = a.GetTiming();
        Assert.True(double.IsNaN(t.Duration) == false && t.Duration == 2000);
        Assert.Equal("ease-in", t.Easing);
    }

    [Fact]
    public void IterationStartAndEndDelayMoveTheBoundaries()
    {
        InteractivePage p = Page();
        PageAnimation a = p.Animate(Ix.Id(p, "a"), Fade(), new AnimationTiming { Duration = 1000, IterationStart = 0.5, Fill = AnimationFill.Both });
        p.Advance(0);
        Assert.Equal(0.5, Opacity(p, "a"), 6);
        p.Advance(250);
        Assert.Equal(0.75, Opacity(p, "a"), 6);
        // §4.8.3.2: the iteration start adds to the overall progress, so the second iteration begins at active time 500.
        p.Advance(700);
        Assert.Equal(AnimationPhase.Active, a.GetComputedTiming().Phase);
        Assert.Equal(1, a.GetComputedTiming().CurrentIteration);
    }

    [Fact]
    public void InvalidTimingAndKeyframesAreRefused()
    {
        InteractivePage p = Page();
        Node a = Ix.Id(p, "a");
        Assert.Throws<ArgumentException>(() => p.Animate(a, Fade(), new AnimationTiming { Iterations = -1 }));
        Assert.Throws<ArgumentException>(() => p.Animate(a, Fade(), new AnimationTiming { Duration = -5 }));
        Assert.Throws<ArgumentException>(() => p.Animate(a, Fade(), new AnimationTiming { Easing = "bogus" }));
        Assert.Throws<ArgumentException>(() => p.Animate(a, [new AnimationKeyframe { Offset = 1.5 }.Set("opacity", "1")]));
        Assert.Throws<ArgumentException>(() => p.Animate(a, [new AnimationKeyframe { Offset = 0.8 }.Set("opacity", "1"), new AnimationKeyframe { Offset = 0.2 }.Set("opacity", "0")]));
        Assert.Throws<ArgumentException>(() => p.Animate(a, [new AnimationKeyframe { Easing = "nope" }.Set("opacity", "1")]));
        Assert.Throws<ArgumentException>(() => p.Animate(default(Node), Fade()));
        Assert.Empty(p.GetAnimations());
    }

    [Fact]
    public void KeyframeOffsetsAreFilledInAndReadBack()
    {
        InteractivePage p = Page();
        var frames = new List<AnimationKeyframe>
        {
            new AnimationKeyframe().Set("opacity", "0"),
            new AnimationKeyframe().Set("opacity", "0.5"),
            new AnimationKeyframe().Set("opacity", "0.25"),
            new AnimationKeyframe { Offset = 0.9, Easing = "ease-out" }.Set("opacity", "1"),
            new AnimationKeyframe().Set("opacity", "0"),
        };
        PageAnimation a = p.Animate(Ix.Id(p, "a"), frames, new AnimationTiming { Duration = 1000 });
        IReadOnlyList<AnimationKeyframe> read = a.GetKeyframes();
        // §6.5: the first is 0, the last 1, the others spaced evenly between their set neighbours.
        Assert.Equal([0.0, 0.3, 0.6, 0.9, 1.0], read.Select(k => Math.Round(k.ComputedOffset, 6)).ToArray());
        Assert.Null(read[0].Offset);
        Assert.Equal(0.9, read[3].Offset);
        Assert.Equal("ease-out", read[3].Easing);
        Assert.Equal("0.5", read[1].Values[0].Value);
    }

    [Fact]
    public void ShorthandsExpandAndUnknownPropertiesAreIgnored()
    {
        InteractivePage p = Page();
        PageAnimation a = p.Animate(Ix.Id(p, "a"),
            [new AnimationKeyframe().Set("margin", "0px").Set("bogus-property", "3"), new AnimationKeyframe().Set("margin", "10px")],
            new AnimationTiming { Duration = 1000, Fill = AnimationFill.Both });
        p.Advance(0);
        p.Advance(500);
        Assert.Equal(5, p.Page.Styled.FindBySource(Ix.Id(p, "a").Index).Values.MarginLeft.Value, 6);
        Assert.Equal(AnimationPlayState.Running, a.PlayState);
    }

    [Fact]
    public void LayoutPropertiesRelayoutAndTransformsPatch()
    {
        InteractivePage p = Page();
        p.Animate(Ix.Id(p, "a"), [new AnimationKeyframe().Set("width", "100px"), new AnimationKeyframe().Set("width", "200px")], new AnimationTiming { Duration = 1000, Fill = AnimationFill.Both });
        p.Advance(0);
        InputOutcome o = p.Advance(500);
        Assert.Equal(InputOutcome.Animated | InputOutcome.Relaid, o);
        Assert.Equal(150, p.Layout.GetBoundingClientRect(Ix.Id(p, "a")).Width, 3);
        p.Animate(Ix.Id(p, "b"), [new AnimationKeyframe().Set("transform", "translateX(0px)"), new AnimationKeyframe().Set("transform", "translateX(100px)")], new AnimationTiming { Duration = 1000 });
    }

    // ------------------------------------------------------------------ composite and replace

    [Fact]
    public void LaterScriptAnimationsOutrankEarlierOnesAndCssAnimations()
    {
        InteractivePage p = Page("@keyframes lo{from{opacity:.2}to{opacity:.2}}#a{animation:lo 10s linear}");
        p.Advance(0);
        Assert.Equal(0.2, Opacity(p, "a"), 6);
        PageAnimation s1 = Start(p, from: 0.4, to: 0.4, fill: AnimationFill.Both, duration: 5000);
        p.Advance(10);
        Assert.Equal(0.4, Opacity(p, "a"), 6);
        PageAnimation s2 = Start(p, from: 0.8, to: 0.8, fill: AnimationFill.Both, duration: 5000);
        p.Advance(20);
        Assert.Equal(0.8, Opacity(p, "a"), 6);
        s2.Cancel();
        Assert.Equal(0.4, Opacity(p, "a"), 6);
        s1.Cancel();
        Assert.Equal(0.2, Opacity(p, "a"), 6);
    }

    [Fact]
    public void GetAnimationsListsCssAndScriptAnimationsInCompositeOrder()
    {
        InteractivePage p = Page("@keyframes k{from{width:10px}to{width:20px}}#a{animation:k 10s linear}#b{transition:opacity 1s linear}#b:hover{opacity:.5}");
        p.HandlePointer(Ix.Move(5, 55, 0));
        p.Advance(0);
        PageAnimation script = Start(p, duration: 5000);
        p.Advance(100);
        IReadOnlyList<PageAnimation> list = p.GetAnimations();
        // Web Animations 1 §5.4.1: transitions sort below CSS animations, which sort below every other animation.
        Assert.Equal([AnimationOrigin.CssTransition, AnimationOrigin.CssAnimation, AnimationOrigin.Script], list.Select(x => x.Origin).ToArray());
        Assert.Equal("opacity", list[0].TransitionProperty);
        Assert.Equal("k", list[1].AnimationName);
        Assert.Same(script, list[2]);
        Assert.Equal(Ix.Id(p, "b").Index, list[0].Target.Index);
        // Handles are stable objects.
        Assert.Same(list[1], p.GetAnimations(Ix.Id(p, "a"))[0]);
        Assert.Equal(2, p.GetAnimations(Ix.Id(p, "a")).Count);
        Assert.Single(p.GetAnimations(Ix.Id(p, "b")));
    }

    [Fact]
    public void GetAnimationsWithSubtreeFindsDescendants()
    {
        InteractivePage p = Page(string.Empty, "<div id=outer><div id=inner style='width:10px;height:10px'>x</div></div>");
        p.Animate(Ix.Id(p, "inner"), Fade(), new AnimationTiming { Duration = 1000 });
        Assert.Empty(p.GetAnimations(Ix.Id(p, "outer")));
        Assert.Single(p.GetAnimations(Ix.Id(p, "outer"), subtree: true));
        Assert.Single(p.GetAnimations(Ix.Id(p, "inner")));
    }

    [Fact]
    public void AFinishedFillingAnimationReplacedByLaterOnesIsRemovedUnlessPersisted()
    {
        InteractivePage p = Page();
        PageAnimation first = Start(p, duration: 100, fill: AnimationFill.Forwards, from: 0.1, to: 0.1);
        PageAnimation kept = Start(p, duration: 100, fill: AnimationFill.Forwards, from: 0.2, to: 0.2);
        kept.Persist();
        PageAnimation last = Start(p, duration: 100, fill: AnimationFill.Forwards, from: 0.3, to: 0.3);
        p.Advance(0);
        p.Advance(500);
        Assert.Equal(AnimationPlayState.Finished, first.PlayState);
        // §5.5.2: `first` is replaced (the later `last` fills the same property), `kept` was persisted, `last` has nothing above it.
        Assert.Equal(AnimationReplaceState.Removed, first.ReplaceState);
        Assert.Equal(AnimationReplaceState.Persisted, kept.ReplaceState);
        Assert.Equal(AnimationReplaceState.Active, last.ReplaceState);
        Assert.Equal(0.3, Opacity(p, "a"), 6);
        var events = new List<AnimationPlaybackEvent>();
        while (p.TryDequeueAnimationEvent(out AnimationPlaybackEvent e))
        {
            events.Add(e);
        }

        Assert.Contains(events, e => e.Kind == AnimationPlaybackEventKind.Remove && ReferenceEquals(e.Animation, first));
        Assert.DoesNotContain(events, e => e.Kind == AnimationPlaybackEventKind.Remove && !ReferenceEquals(e.Animation, first));
        IReadOnlyList<PageAnimation> list = p.GetAnimations();
        Assert.DoesNotContain(first, list);
        Assert.Contains(kept, list);
        // persist() on a removed animation brings it back into the stack.
        first.Persist();
        Assert.Equal(AnimationReplaceState.Persisted, first.ReplaceState);
        Assert.Contains(first, p.GetAnimations());
    }

    [Fact]
    public void AddCompositeAddsToTheUnderlyingValue()
    {
        InteractivePage p = Page("#a{opacity:.5}");
        p.Animate(Ix.Id(p, "a"), [new AnimationKeyframe().Set("opacity", "0.25"), new AnimationKeyframe().Set("opacity", "0.25")],
            new AnimationTiming { Duration = 1000, Fill = AnimationFill.Both }, AnimationComposite.Add);
        p.Advance(0);
        Assert.Equal(0.75, Opacity(p, "a"), 6);
        // A keyframe's own composite overrides the effect's (§5.4.4): replace takes the value alone.
        p.Animate(Ix.Id(p, "b"), [new AnimationKeyframe { Composite = AnimationComposite.Replace }.Set("width", "30px"), new AnimationKeyframe { Composite = AnimationComposite.Replace }.Set("width", "30px")],
            new AnimationTiming { Duration = 1000, Fill = AnimationFill.Both }, AnimationComposite.Add);
        p.Advance(10);
        Assert.Equal(30, p.Layout.GetBoundingClientRect(Ix.Id(p, "b")).Width, 3);
    }

    [Fact]
    public void AddOnTopOfALowerAnimationStacksOnItsResult()
    {
        InteractivePage p = Page();
        Start(p, from: 0.25, to: 0.25, fill: AnimationFill.Both, duration: 5000);
        p.Animate(Ix.Id(p, "a"), [new AnimationKeyframe().Set("opacity", "0.5"), new AnimationKeyframe().Set("opacity", "0.5")], new AnimationTiming { Duration = 5000, Fill = AnimationFill.Both }, AnimationComposite.Add);
        p.Advance(0);
        Assert.Equal(0.75, Opacity(p, "a"), 6);
    }

    // ------------------------------------------------------------------ CSS animations and transitions as handles

    [Fact]
    public void ScriptPauseOfACssAnimationHoldsAcrossRestylesUntilTheStyleChangesTheState()
    {
        InteractivePage p = Page("@keyframes k{from{opacity:0}to{opacity:1}}#a{animation:k 1s linear both}#b:hover{width:20px}");
        p.Advance(0);
        p.Advance(300);
        PageAnimation css = p.GetAnimations(Ix.Id(p, "a")).Single();
        Assert.Equal("k", css.AnimationName);
        Assert.Equal(300, css.CurrentTime, 6);
        css.Pause();
        p.Advance(400);
        Assert.Equal(AnimationPlayState.Paused, css.PlayState);
        Assert.Equal(0.4, Opacity(p, "a"), 6);
        // An unrelated restyle (hover elsewhere) must not resume it: animation-play-state did not change.
        p.HandlePointer(Ix.Move(5, 55, 500));
        p.Advance(900);
        Assert.Equal(AnimationPlayState.Paused, css.PlayState);
        Assert.Equal(0.4, Opacity(p, "a"), 6);
        css.Play();
        p.Advance(1000);
        p.Advance(1200);
        Assert.Equal(0.6, Opacity(p, "a"), 6);
    }

    [Fact]
    public void AfterAScriptPauseTheStyleNoLongerPlaysOrPausesTheCssAnimation()
    {
        // CSS Animations 2 §2: a successful pause() or play() ends the style's control of animation-play-state.
        InteractivePage p = Page("@keyframes k{from{opacity:0}to{opacity:1}}#a{animation:k 10s linear both}#a:hover{animation-play-state:paused}");
        p.Advance(0);
        p.Advance(1000);
        PageAnimation css = p.GetAnimations(Ix.Id(p, "a")).Single();
        css.Pause();
        p.Advance(1100);
        Assert.Equal(AnimationPlayState.Paused, css.PlayState);
        p.HandlePointer(Ix.Move(10, 10, 1200));
        p.Advance(1300);
        p.HandlePointer(Ix.Move(300, 250, 1400));
        p.Advance(1500);
        p.Advance(3000);
        // Without the script pause, leaving the element would be "newly running" and resume the animation.
        Assert.Equal(AnimationPlayState.Paused, css.PlayState);
        Assert.Equal(1100, css.CurrentTime, 6);

        InteractivePage q = Page("@keyframes k{from{opacity:0}to{opacity:1}}#a{animation:k 10s linear both}#a:hover{animation-play-state:paused}");
        q.Advance(0);
        q.Advance(1000);
        q.HandlePointer(Ix.Move(10, 10, 1000));
        q.Advance(1100);
        q.HandlePointer(Ix.Move(300, 250, 1200));
        q.Advance(1300);
        q.Advance(2300);
        Assert.Equal(AnimationPlayState.Running, q.GetAnimations(Ix.Id(q, "a")).Single().PlayState);
        Assert.Equal(2100, q.GetAnimations(Ix.Id(q, "a")).Single().CurrentTime, 6);
    }

    [Fact]
    public void ScriptCancelOfACssAnimationFiresAnimationcancelAndStaysIdle()
    {
        InteractivePage p = Page("@keyframes k{from{opacity:0}to{opacity:0}}#a{animation:k 1s linear infinite}");
        var log = new List<string>();
        p.Events.AddEventListener(EventTarget.Of(Ix.Id(p, "a")), "animationcancel", e => log.Add(e.Type));
        p.Advance(0);
        p.Advance(100);
        PageAnimation css = p.GetAnimations(Ix.Id(p, "a")).Single();
        css.Cancel();
        p.Advance(200);
        Assert.Equal(["animationcancel"], log);
        Assert.Equal(AnimationPlayState.Idle, css.PlayState);
        Assert.Equal(1, Opacity(p, "a"), 6);
        // CSS Animations 2 §3: it stays cancelled while animation-name stays.
        p.Advance(900);
        Assert.Equal(1, Opacity(p, "a"), 6);
        Assert.Contains(AnimationPlaybackEventKind.Cancel, Drain(p));
    }

    [Fact]
    public void ACssTransitionHandleCanBeFinishedAndCancelled()
    {
        InteractivePage p = Page("#a{opacity:0;transition:opacity 1s linear}#a:hover{opacity:1}");
        var log = new List<string>();
        foreach (string t in new[] { "transitionend", "transitioncancel" })
        {
            p.Events.AddEventListener(EventTarget.Of(Ix.Id(p, "a")), t, e => log.Add(e.Type));
        }

        p.HandlePointer(Ix.Move(10, 10, 100));
        p.Advance(100);
        p.Advance(300);
        PageAnimation tr = p.GetAnimations(Ix.Id(p, "a")).Single();
        Assert.Equal("opacity", tr.TransitionProperty);
        Assert.Equal(200, tr.CurrentTime, 6);
        IReadOnlyList<AnimationKeyframe> kf = tr.GetKeyframes();
        Assert.Equal(["0", "1"], kf.Select(k => k.Values[0].Value).ToArray());
        tr.Finish();
        p.Advance(310);
        Assert.Equal(1, Opacity(p, "a"), 6);
        Assert.Equal(["transitionend"], log);
        Assert.Empty(p.GetAnimations(Ix.Id(p, "a")));

        InteractivePage q = Page("#a{opacity:0;transition:opacity 1s linear}#a:hover{opacity:1}");
        var qlog = new List<string>();
        q.Events.AddEventListener(EventTarget.Of(Ix.Id(q, "a")), "transitioncancel", e => qlog.Add(e.Type));
        q.HandlePointer(Ix.Move(10, 10, 100));
        q.Advance(100);
        q.Advance(500);
        PageAnimation t2 = q.GetAnimations(Ix.Id(q, "a")).Single();
        t2.Cancel();
        q.Advance(600);
        Assert.Equal(["transitioncancel"], qlog);
        // Cancelled: the element shows the after-change style at once.
        Assert.Equal(1, Opacity(q, "a"), 6);
    }

    // ------------------------------------------------------------------ frame path

    [Fact]
    public void ATransformAndOpacityScriptAnimationPatchesInPlaceWithoutAllocating()
    {
        InteractivePage p = Page();
        var painter = new Painter();
        var retained = new RetainedDisplayList();
        var options = new PaintOptions(400, 300) { Scroll = p.Page.Scroll };
        painter.Paint(p.Page.Fragments, retained, options);
        p.Animate(Ix.Id(p, "a"), [new AnimationKeyframe().Set("transform", "translateX(0px)").Set("opacity", "0.2"), new AnimationKeyframe().Set("transform", "translateX(100px)").Set("opacity", "1")],
            new AnimationTiming { Duration = 2000, Iterations = double.PositiveInfinity, Direction = AnimationPlaybackDirection.Alternate });
        p.Repaint(painter, retained, options);
        p.Advance(0);
        int generation = p.Generation;
        double t = 0;
        InputOutcome last = InputOutcome.None;
        int patched = 0;

        void Frame()
        {
            t += 16;
            last = p.Advance(t);
            patched = p.PatchAnimations(painter, retained);
        }

        Frame();
        Assert.Equal(InputOutcome.Animated, last);
        Assert.True(patched >= 1);
        Allocation.AssertZero(Frame, "advance and patch of a script transform animation", warmup: 20, iterations: 100);
        Assert.Equal(InputOutcome.Animated, last);
        Assert.Equal(generation, p.Generation);
    }

    [Fact]
    public void ScriptOperationsLeaveTheDisplayListEqualToAFreshPaint()
    {
        InteractivePage p = Page();
        var painter = new Painter();
        var retained = new RetainedDisplayList();
        var options = new PaintOptions(400, 300) { Scroll = p.Page.Scroll };
        painter.Paint(p.Page.Fragments, retained, options);
        PageAnimation a = p.Animate(Ix.Id(p, "a"), [new AnimationKeyframe().Set("transform", "translateX(0px)"), new AnimationKeyframe().Set("transform", "translateX(100px)")], new AnimationTiming { Duration = 1000, Fill = AnimationFill.Both });
        p.Advance(0);
        a.CurrentTime = 400;
        p.Repaint(painter, retained, options);
        p.Advance(100);
        p.Repaint(painter, retained, options);
        a.Cancel();
        p.Repaint(painter, retained, options);
        var fresh = new DisplayList();
        new Painter().Paint(p.Page.Fragments, fresh, options);
        Assert.Equal(fresh.Count, retained.Current.Count);
        Assert.Equal(fresh.ToString(), retained.Current.ToString());
    }
}
