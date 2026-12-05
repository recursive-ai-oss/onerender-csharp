using OneRender.Interaction;

namespace OneRender.Animation;

/// <summary>A task of an animation that waits for the next frame: Web Animations 1 §4.4.8 "pending play task" and §4.4.9 "pending pause task".</summary>
internal enum PendingKind : byte
{
    /// <summary>No task is waiting.</summary>
    None,

    /// <summary>The animation waits to be ready to play.</summary>
    Play,

    /// <summary>The animation waits to be ready to pause.</summary>
    Pause,
}

/// <summary>The replace state of an animation (Web Animations 1 §5.5.1).</summary>
internal enum ReplaceStateKind : byte
{
    /// <summary>The animation takes part in its effect stacks.</summary>
    Active,

    /// <summary>A later animation replaced it; it is out of the effect stacks.</summary>
    Removed,

    /// <summary>The script asked to keep it.</summary>
    Persisted,
}

/// <summary>The play state of an animation (Web Animations 1 §4.4.17).</summary>
internal enum PlayStateKind : byte
{
    /// <summary>No current time, no start time, no pending task.</summary>
    Idle,

    /// <summary>The current time changes with the timeline.</summary>
    Running,

    /// <summary>The current time is held.</summary>
    Paused,

    /// <summary>The current time reached the end of the playback range.</summary>
    Finished,
}

/// <summary>What a notification in the page's animation queue tells the script runtime.</summary>
internal enum PlaybackNotificationKind : byte
{
    /// <summary>The current ready promise resolves.</summary>
    Ready,

    /// <summary>The current ready promise is rejected (a pending task was reset).</summary>
    ReadyRejected,

    /// <summary>A <c>finish</c> event; the current finished promise resolves.</summary>
    Finish,

    /// <summary>A <c>cancel</c> event; the current finished promise is rejected.</summary>
    Cancel,

    /// <summary>A <c>remove</c> event.</summary>
    Remove,
}

/// <summary>An entry of the page's queue of animation playback events.</summary>
internal struct PlaybackNotification
{
    public PlaybackNotificationKind Kind;
    public TimedAnimation Animation;
    public double CurrentTime;
    public double TimelineTime;
    public double ScheduledTime;
    public int Sequence;
}

/// <summary>
/// The Web Animations 1 §4.4 animation: a start time, a hold time, a playback rate and the pending tasks, the procedures that change them
/// and the finished state. CSS animations, CSS transitions and script animations all keep this state, so one set of procedures serves the
/// three. Times are milliseconds on the timeline, which reads the host's clock minus <see cref="TimelineOrigin"/>; an unresolved time is NaN.
/// </summary>
internal abstract class TimedAnimation
{
    /// <summary>The controller that owns the clock and the notification queue.</summary>
    public AnimationController Owner = null!;

    /// <summary>The timeline object script passed in, or null for the default document timeline.</summary>
    public Interaction.PageTimeline? TimelineObject;

    /// <summary>The origin of the animation's document timeline, in the host's clock.</summary>
    public double TimelineOrigin;

    /// <summary>The timeline time at which the current time is zero; NaN while unresolved (idle, paused, waiting for ready).</summary>
    public double StartTime = double.NaN;

    /// <summary>The held current time; NaN when the current time follows the timeline.</summary>
    public double HoldTime = double.NaN;

    /// <summary>The playback rate.</summary>
    public double Rate = 1;

    /// <summary>The pending playback rate (§4.4.15.2), NaN when unset.</summary>
    public double PendingRate = double.NaN;

    /// <summary>The task waiting for the next frame.</summary>
    public PendingKind Pending;

    /// <summary>The previous current time of §4.4.12, NaN when unresolved.</summary>
    public double PreviousCurrentTime = double.NaN;

    /// <summary>True once the current finished promise resolved.</summary>
    public bool FinishNotified;

    /// <summary>True while the finish notification waits for the microtask checkpoint.</summary>
    public bool FinishMicrotask;

    /// <summary>True while the animation sits in the controller's list of animations to update every frame.</summary>
    public bool Registered;

    /// <summary>True while the animation sits in the controller's list of tasks waiting for the first frame.</summary>
    public bool InPendingList;

    /// <summary>True once the replace check looked at the animation since it last finished.</summary>
    public bool ReplaceScanned;

    /// <summary>The generation of the current ready promise; it changes when a new promise replaces it.</summary>
    public int ReadyGeneration;

    /// <summary>The generation of the current finished promise.</summary>
    public int FinishedGeneration;

    /// <summary>The replace state.</summary>
    public ReplaceStateKind Replace;

    /// <summary>The handle script holds, or null while nobody asked for one.</summary>
    public Interaction.PageAnimation? Handle;

    /// <summary>The source key of the target element (see the controller's key), or -1 when there is none.</summary>
    public int Key = -1;

    /// <summary>The end of the associated effect in animation time (§4.4.12 "associated effect end").</summary>
    public abstract double EffectEnd { get; }

    /// <summary>The effective playback rate: the pending rate if set, else the rate.</summary>
    public double EffectiveRate => double.IsNaN(PendingRate) ? Rate : PendingRate;

    /// <summary>The timeline's current time.</summary>
    public double TimelineTime => Owner.Clock - TimelineOrigin;

    /// <summary>The current time (§4.4.3) when the host clock reads <paramref name="clock"/>; NaN when unresolved.</summary>
    public double CurrentTimeAt(double clock)
    {
        if (!double.IsNaN(HoldTime))
        {
            return HoldTime;
        }

        if (double.IsNaN(StartTime))
        {
            return double.NaN;
        }

        return (clock - TimelineOrigin - StartTime) * Rate;
    }

    /// <summary>The current time now.</summary>
    public double CurrentTime => CurrentTimeAt(Owner.Clock);

    /// <summary>The play state (§4.4.17).</summary>
    public PlayStateKind PlayState
    {
        get
        {
            double cur = CurrentTime;
            if (double.IsNaN(cur) && double.IsNaN(StartTime) && Pending == PendingKind.None)
            {
                return PlayStateKind.Idle;
            }

            if (Pending == PendingKind.Pause || (double.IsNaN(StartTime) && Pending != PendingKind.Play))
            {
                return PlayStateKind.Paused;
            }

            double rate = EffectiveRate;
            if (!double.IsNaN(cur) && ((rate > 0 && cur >= EffectEnd) || (rate < 0 && cur <= 0)))
            {
                return PlayStateKind.Finished;
            }

            return PlayStateKind.Running;
        }
    }

    private void ApplyPendingRate()
    {
        if (!double.IsNaN(PendingRate))
        {
            Rate = PendingRate;
            PendingRate = double.NaN;
        }
    }

    // ------------------------------------------------------------------------------------------------------------ current and start time

    // §4.4.4 "silently set the current time".
    private void SilentSetCurrentTime(double seek)
    {
        if (double.IsNaN(seek))
        {
            if (!double.IsNaN(CurrentTime))
            {
                throw new ArgumentException("The current time of an animation that has one cannot be set to null.", nameof(seek));
            }

            return;
        }

        if (!double.IsNaN(HoldTime) || double.IsNaN(StartTime) || Rate == 0)
        {
            HoldTime = seek;
        }
        else
        {
            StartTime = TimelineTime - (seek / Rate);
        }

        PreviousCurrentTime = double.NaN;
    }

    /// <summary>§4.4.4 "set the current time of an animation".</summary>
    public void SetCurrentTime(double seek)
    {
        SilentSetCurrentTime(seek);
        if (Pending == PendingKind.Pause)
        {
            HoldTime = seek;
            ApplyPendingRate();
            StartTime = double.NaN;
            Pending = PendingKind.None;
            Notify(PlaybackNotificationKind.Ready);
        }

        UpdateFinishedState(true, false);
    }

    /// <summary>§4.4.5 "set the start time of an animation".</summary>
    public void SetStartTime(double newStart)
    {
        double previous = CurrentTime;
        ApplyPendingRate();
        StartTime = newStart;
        if (!double.IsNaN(newStart))
        {
            if (Rate != 0)
            {
                HoldTime = double.NaN;
            }
        }
        else
        {
            HoldTime = previous;
        }

        if (Pending != PendingKind.None)
        {
            Pending = PendingKind.None;
            Notify(PlaybackNotificationKind.Ready);
        }

        UpdateFinishedState(true, false);
    }

    // ------------------------------------------------------------------------------------------------------------ play, pause, finish, cancel

    /// <summary>§4.4.8 "play an animation".</summary>
    /// <exception cref="AnimationStateException">The rate is negative and the effect end infinite.</exception>
    public void Play(bool autoRewind)
    {
        bool abortedPause = Pending == PendingKind.Pause;
        bool hadReady = false;
        double seek = double.NaN;
        double rate = EffectiveRate;
        double cur = CurrentTime;
        double end = EffectEnd;
        if (autoRewind)
        {
            if (rate >= 0 && (double.IsNaN(cur) || cur < 0 || cur >= end))
            {
                seek = 0;
            }
            else if (rate < 0 && (double.IsNaN(cur) || cur <= 0 || cur > end))
            {
                if (double.IsPositiveInfinity(end))
                {
                    throw new AnimationStateException("An animation with a negative playback rate and an infinite effect end cannot be played.");
                }

                seek = end;
            }
        }

        if (double.IsNaN(seek) && double.IsNaN(StartTime) && double.IsNaN(cur))
        {
            seek = 0;
        }

        if (!double.IsNaN(seek))
        {
            HoldTime = seek;
        }

        if (!double.IsNaN(HoldTime))
        {
            StartTime = double.NaN;
        }

        if (Pending != PendingKind.None)
        {
            Pending = PendingKind.None;
            hadReady = true;
        }

        if (double.IsNaN(HoldTime) && double.IsNaN(seek) && !abortedPause && double.IsNaN(PendingRate))
        {
            if (hadReady)
            {
                Notify(PlaybackNotificationKind.Ready);
            }

            return;
        }

        if (!hadReady)
        {
            ReadyGeneration++;
        }

        Pending = PendingKind.Play;
        Owner.AddPending(this);
        UpdateFinishedState(false, false);
    }

    /// <summary>§4.4.9 "pause an animation".</summary>
    /// <exception cref="AnimationStateException">The current time is unresolved, the rate negative and the effect end infinite.</exception>
    public void Pause()
    {
        if (Pending == PendingKind.Pause || PlayState == PlayStateKind.Paused)
        {
            return;
        }

        double seek = double.NaN;
        if (double.IsNaN(CurrentTime))
        {
            if (Rate >= 0)
            {
                seek = 0;
            }
            else
            {
                if (double.IsPositiveInfinity(EffectEnd))
                {
                    throw new AnimationStateException("An animation with a negative playback rate and an infinite effect end cannot be paused.");
                }

                seek = EffectEnd;
            }
        }

        if (!double.IsNaN(seek))
        {
            HoldTime = seek;
        }

        bool hadReady = Pending == PendingKind.Play;
        if (!hadReady)
        {
            ReadyGeneration++;
        }

        Pending = PendingKind.Pause;
        Owner.AddPending(this);
        UpdateFinishedState(false, false);
    }

    /// <summary>§4.4.13 "finish an animation".</summary>
    /// <exception cref="AnimationStateException">The rate is 0, or positive with an infinite effect end.</exception>
    public void Finish()
    {
        double rate = EffectiveRate;
        if (rate == 0 || (rate > 0 && double.IsPositiveInfinity(EffectEnd)))
        {
            throw new AnimationStateException("An animation with a playback rate of 0, or a positive rate and an infinite effect end, cannot be finished.");
        }

        ApplyPendingRate();
        double limit = Rate > 0 ? EffectEnd : 0;
        SilentSetCurrentTime(limit);
        if (double.IsNaN(StartTime))
        {
            StartTime = TimelineTime - (limit / Rate);
        }

        if (Pending == PendingKind.Pause && !double.IsNaN(StartTime))
        {
            HoldTime = double.NaN;
            Pending = PendingKind.None;
            Notify(PlaybackNotificationKind.Ready);
        }

        if (Pending == PendingKind.Play && !double.IsNaN(StartTime))
        {
            Pending = PendingKind.None;
            Notify(PlaybackNotificationKind.Ready);
        }

        UpdateFinishedState(true, true);
    }

    /// <summary>§4.4.14 "cancel an animation".</summary>
    public void Cancel()
    {
        if (PlayState != PlayStateKind.Idle)
        {
            ResetPendingTasks();
            FinishedGeneration++;
            FinishNotified = false;
            double t = TimelineTime;
            Owner.Enqueue(PlaybackNotificationKind.Cancel, this, double.NaN, t, Owner.Clock);
        }

        HoldTime = double.NaN;
        StartTime = double.NaN;
    }

    private void ResetPendingTasks()
    {
        if (Pending == PendingKind.None)
        {
            return;
        }

        Pending = PendingKind.None;
        ApplyPendingRate();
        Notify(PlaybackNotificationKind.ReadyRejected);
        ReadyGeneration++;
    }

    /// <summary>§4.4.16 "reverse an animation".</summary>
    public void Reverse()
    {
        double original = PendingRate;
        PendingRate = -EffectiveRate;
        try
        {
            Play(true);
        }
        catch (AnimationStateException)
        {
            PendingRate = original;
            throw;
        }
    }

    /// <summary>§4.4.15.1 "set the playback rate".</summary>
    public void SetPlaybackRate(double newRate)
    {
        PendingRate = double.NaN;
        double previous = CurrentTime;
        Rate = newRate;
        if (!double.IsNaN(previous))
        {
            SetCurrentTime(previous);
        }
    }

    /// <summary>§4.4.15.2 "seamlessly update the playback rate".</summary>
    public void UpdatePlaybackRate(double newRate)
    {
        PlayStateKind previous = PlayState;
        PendingRate = newRate;
        if (Pending != PendingKind.None)
        {
            return;
        }

        if (previous is PlayStateKind.Idle or PlayStateKind.Paused || double.IsNaN(CurrentTime))
        {
            ApplyPendingRate();
        }
        else if (previous == PlayStateKind.Finished)
        {
            double unconstrained = double.IsNaN(StartTime) ? double.NaN : (TimelineTime - StartTime) * Rate;
            StartTime = newRate == 0 || double.IsNaN(unconstrained) ? TimelineTime : TimelineTime - (unconstrained / newRate);
            ApplyPendingRate();
            UpdateFinishedState(false, false);
        }
        else
        {
            Play(false);
        }
    }

    // ------------------------------------------------------------------------------------------------------------ frame steps

    /// <summary>
    /// Runs the task that was waiting for the animation to be ready; the animation is ready at the first frame after the call (§4.4.8, §4.4.9).
    /// </summary>
    public void RunPendingTask()
    {
        double ready = TimelineTime;
        PendingKind kind = Pending;
        if (kind == PendingKind.None)
        {
            return;
        }

        Pending = PendingKind.None;
        if (kind == PendingKind.Play)
        {
            if (!double.IsNaN(HoldTime))
            {
                ApplyPendingRate();
                StartTime = Rate == 0 ? ready : ready - (HoldTime / Rate);
                if (Rate != 0)
                {
                    HoldTime = double.NaN;
                }
            }
            else if (!double.IsNaN(StartTime) && !double.IsNaN(PendingRate))
            {
                double match = (ready - StartTime) * Rate;
                ApplyPendingRate();
                if (Rate == 0)
                {
                    HoldTime = match;
                }

                StartTime = Rate == 0 ? ready : ready - (match / Rate);
            }
        }
        else
        {
            if (!double.IsNaN(StartTime) && double.IsNaN(HoldTime))
            {
                HoldTime = (ready - StartTime) * Rate;
            }

            ApplyPendingRate();
            StartTime = double.NaN;
        }

        Notify(PlaybackNotificationKind.Ready);
        UpdateFinishedState(false, false);
    }

    /// <summary>§4.4.12 "update an animation's finished state".</summary>
    /// <param name="didSeek">True when the update follows a change of the current time.</param>
    /// <param name="synchronouslyNotify">True when the finish event and promise are due now rather than at the next microtask checkpoint.</param>
    public void UpdateFinishedState(bool didSeek, bool synchronouslyNotify)
    {
        double unconstrained = didSeek ? CurrentTime : (double.IsNaN(StartTime) ? double.NaN : (TimelineTime - StartTime) * Rate);
        if (!double.IsNaN(unconstrained) && !double.IsNaN(StartTime) && Pending == PendingKind.None)
        {
            double rate = Rate;
            double end = EffectEnd;
            if (rate > 0 && unconstrained >= end)
            {
                HoldTime = didSeek ? unconstrained : (double.IsNaN(PreviousCurrentTime) ? end : Math.Max(PreviousCurrentTime, end));
            }
            else if (rate < 0 && unconstrained <= 0)
            {
                HoldTime = didSeek ? unconstrained : (double.IsNaN(PreviousCurrentTime) ? 0 : Math.Min(PreviousCurrentTime, 0));
            }
            else if (rate != 0)
            {
                if (didSeek && !double.IsNaN(HoldTime))
                {
                    StartTime = TimelineTime - (HoldTime / rate);
                }

                HoldTime = double.NaN;
            }
        }

        PreviousCurrentTime = CurrentTime;
        bool finished = PlayState == PlayStateKind.Finished;
        if (finished && !FinishNotified)
        {
            if (synchronouslyNotify)
            {
                FinishMicrotask = false;
                RunFinishNotification();
            }
            else if (!FinishMicrotask)
            {
                FinishMicrotask = true;
                Owner.AddMicrotask(this);
            }
        }
        else if (!finished && FinishNotified)
        {
            FinishNotified = false;
            FinishedGeneration++;
            ReplaceScanned = false;
        }
    }

    /// <summary>The "finish notification steps" of §4.4.12.</summary>
    public void RunFinishNotification()
    {
        if (PlayState != PlayStateKind.Finished || FinishNotified)
        {
            return;
        }

        FinishNotified = true;
        // The scheduled event time is the effect end, as an origin-relative time (§4.4.18.1).
        double scheduled = Rate == 0 || double.IsNaN(StartTime) || double.IsInfinity(EffectEnd) ? Owner.Clock : (EffectEnd / Rate) + StartTime + TimelineOrigin;
        Owner.Enqueue(PlaybackNotificationKind.Finish, this, CurrentTime, TimelineTime, scheduled);
    }

    private void Notify(PlaybackNotificationKind kind) => Owner.Enqueue(kind, this, double.NaN, TimelineTime, Owner.Clock);
}
