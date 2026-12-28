using OneRender.Animation;
using OneRender.Layout;
using OneRender.Painting;
using OneRender.Tree;
using RecursiveAI.OneHtml;

namespace OneRender.Interaction;

public sealed partial class InteractivePage
{
    private double _motionNow;
    private TransitionEvent? _transitionEvent;
    private AnimationEvent? _animationEvent;
    private int[] _patchBoxes = new int[64];
    private int _patchCount;
    private int[] _patchListed = new int[64];
    private int _patchRound;
    private bool _unpainted;

    // _patchBoxes names what the painted list may still be behind by, however many frames, flushes or inputs lie between two paints.
    // Only a paint or a patch of the list takes it; the next change after that starts the list again.
    private bool _patchTaken;
    private int _paintCount = 1;

    // Boxes the last tick changed where it cannot show, and the visual version they were found so at.
    private int[] _quietBoxes = new int[16];
    private int _quietCount;
    private long _quietVersion;

    // Set by whatever an animation changed that may have moved a box, between frames too, until the next Advance reports it.
    private bool _motionMoved;

    /// <summary>
    /// Whether the last <see cref="Advance"/> may have moved or resized any box: it laid out, scrolled, or changed a transform or a clip path
    /// by an animation, on this page or in a document it shows in a frame. False after a frame that only repainted (colors, shadows,
    /// opacity, an animated picture): what <c>getBoundingClientRect</c> and resize and intersection observers report is then as before, so a
    /// host need not ask again. False before the first call. It says nothing about changes made by other calls, which report their own outcome.
    /// </summary>
    public bool LastAdvanceMovedBoxes { get; private set; }
    private MotionLevel _lastMotion;
    private PendingMotionEvent[] _eventBatch = new PendingMotionEvent[16];

    /// <summary>
    /// The page's animation clock: the largest time passed to <see cref="Advance"/> or carried by an input, in the host's milliseconds.
    /// Starts at 0, or at <see cref="InteractionOptions.AnimationStartTime"/>.
    /// </summary>
    public double AnimationTime => _motionNow;

    /// <summary>True while a transition or animation still changes over time, or has events that the next <see cref="Advance"/> dispatches; the host should keep calling it every frame.</summary>
    public bool IsAnimating => _page.Motion is { HasLiveEffects: true } or { HasPendingWork: true } or { PendingEvents.IsEmpty: false } || _smoothCount > 0 || FramesAnimating || ImagesAnimating;

    /// <summary>
    /// Moves CSS transitions and animations to <paramref name="nowMs"/> and brings the page up to date. The engine reads no clock: the host
    /// passes the time of the frame it is about to draw, from any monotonic source, and uses the same source for the times of its inputs.
    /// A time earlier than the last one is treated as the last one.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Events (<c>transitionrun</c>, <c>animationstart</c>, ...) are dispatched through <see cref="Events"/> before the method returns, in the
    /// order of the times they were scheduled for; a style change made between frames only queues them. Animated values change the page like this:
    /// </para>
    /// <list type="bullet">
    /// <item><description>Only <c>transform</c>, the individual transform properties or <c>opacity</c> changed: the result has
    /// <see cref="InputOutcome.Animated"/> and not <see cref="InputOutcome.Relaid"/>. Call <see cref="PatchAnimations"/> to update the display list in place;
    /// nothing is laid out again and the call allocates nothing.</description></item>
    /// <item><description>A paint-only property changed (a color, a shadow, a filter): <see cref="InputOutcome.Animated"/> with
    /// <see cref="InputOutcome.Relaid"/>; paint the page again. Layout is not run.</description></item>
    /// <item><description>A property that affects layout changed: the boxes and fragments are rebuilt in place and the result has both flags.</description></item>
    /// </list>
    /// </remarks>
    /// <param name="nowMs">The time of the frame in milliseconds.</param>
    /// <param name="cancellationToken">Cancels a relayout.</param>
    /// <returns>What changed on the page.</returns>
    /// <exception cref="OperationCanceledException">Cancelled while laying out.</exception>
    public InputOutcome Advance(double nowMs, CancellationToken cancellationToken = default)
    {
        FragmentTree fragments = _page.Fragments;
        int laidOut = fragments.Version, scrolled = _page.Scroll.Version;
        InputOutcome hover = InputOutcome.None;
        if (_hoverPending)
        {
            _hoverPending = false;
            hover = RefreshHover(boundaryOnly: true);
        }

        InputOutcome own = hover | AdvanceSelf(nowMs, cancellationToken) | (_drag is null ? InputOutcome.None : DragTick(nowMs)) | DispatchQueuedEvents();
        if ((own & InputOutcome.Animated) != 0)
        {
            // A running animation is not idle: freeing the painter's memory under it would force a full paint every few frames.
            _trimSince = double.IsNaN(nowMs) ? _motionNow : nowMs;
        }

        TrimWhenIdle(double.IsNaN(nowMs) ? _motionNow : nowMs);
        // The documents in iframe, object and embed elements run their animations on the same clock.
        own |= SyncAnchorScroll(cancellationToken);
        _page.Scroll.PositionChoices.Record(_page.Boxes);
        _page.Scroll.RememberedScroll.Record(_page.Boxes);
        RememberSizes();
        InputOutcome frames = AdvanceFrames(nowMs, cancellationToken);
        LastAdvanceMovedBoxes = _motionMoved || !ReferenceEquals(fragments, _page.Fragments) || laidOut != _page.Fragments.Version
            || scrolled != _page.Scroll.Version || (frames != InputOutcome.None && FramesMovedBoxes());
        _motionMoved = false;
        return own | frames;
    }

    // The layout and scroll position last looked at, so a frame on which neither moved costs nothing.
    private (FragmentTree? Tree, int Version, int Scrolled) _rememberedAt;

    private void RememberSizes()
    {
        var at = (_page.Fragments, _page.Fragments.Version, _page.Scroll.Version);
        if (at != _rememberedAt)
        {
            _rememberedAt = at;
            Layout.RememberSizes(_page.Scroll.Remembered);
        }
    }

    private InputOutcome AdvanceSelf(double nowMs, CancellationToken cancellationToken)
    {
        FlushPending();
        if (double.IsNaN(nowMs))
        {
            nowMs = _motionNow;
        }

        AdvanceMedia(nowMs);

        _motionNow = Math.Max(_motionNow, EffectTiming.ClampTime(nowMs));
        _lastTime = Math.Max(_lastTime, _motionNow);
        InputOutcome imageFrames = AdvanceImages(_motionNow);
        AnimationController? motion = _page.Motion;
        ForgetTakenPatches();
        _carryPatch = false;
        _lastMotion = MotionLevel.None;
        // The frame: scroll events that a notched wheel left waiting run now, unless the host runs the update itself.
        if (!DeferScrollEvents)
        {
            DispatchPendingScrollEvents();
        }

        InputOutcome scrolled = TickSmoothScrolls(_motionNow);
        InputOutcome caret = TickCaret(_motionNow) | scrolled;
        caret |= imageFrames;
        if (motion is null)
        {
            return caret;
        }

        long before = CurrentVisualVersion(0);
        _quietCount = 0;
        LookBeforeTick(motion, before);
        MotionLevel level = motion.Tick(_motionNow);
        InputOutcome outcome = caret | ApplyMotionLevel(motion, level, cancellationToken) | _carryOutcome;
        if (level != MotionLevel.None)
        {
            KeepNumberForUnseen(motion, level, before);
        }

        _carryOutcome = InputOutcome.None;
        DispatchMotionEvents(motion);
        NoteFontFaces();
        return outcome | scrolled;
    }

    // What a tick changed in the page: patch boxes for transform and opacity, a repaint for paint properties, a relayout for the rest.
    private InputOutcome ApplyMotionLevel(AnimationController motion, MotionLevel level, CancellationToken cancellationToken)
    {
        _lastMotion = level;
        // A frame of a drawing is its markup alone: made again here, then patched into the item or painted with the rest.
        _page.RemakeSvgs(noteChange: false);
        if (level != MotionLevel.None)
        {
            _motionMoved |= level == MotionLevel.Layout || motion.MovedBoxes;
            _visualEvents++;
        }

        if (level is MotionLevel.Paint or MotionLevel.Layout)
        {
            _hits.StylesMoved();
        }

        // A transform that moves an anchor moves or resizes what is anchored to it (CSS Anchor Positioning 1 §2.2), which only layout does.
        bool movesAnchor = level is MotionLevel.Compositor or MotionLevel.Paint
            && MovesAnchor(level == MotionLevel.Compositor ? motion.ChangedNodes : motion.CompositorNodes);
        if (movesAnchor)
        {
            if (level == MotionLevel.Paint)
            {
                _page.Boxes.ApplyAnimatedRows(motion.CompositorNodes, true);
            }

            level = MotionLevel.Layout;
            _lastMotion = level;
            _motionMoved = true;
            _hits.StylesMoved();
        }

        switch (level)
        {
            case MotionLevel.Compositor:
                CollectPatchBoxes(motion);
                return InputOutcome.Animated;
            case MotionLevel.Paint:
                // Anonymous boxes below the animated ones take the new values; nothing is laid out.
                _page.Boxes.ApplyAnimatedRows(motion.ChangedNodes, false);
                CollectPatchBoxes(motion.CompositorNodes);
                _generation++;
                return InputOutcome.Animated | InputOutcome.Relaid;
            case MotionLevel.Layout:
                RelayoutAnimated(motion, cancellationToken);
                // CSS Conditional 5 section 5: queries answer from the containers as they are laid out now, also while an animation moves them.
                SettleContainers(cancellationToken);
                CollectPatchBoxes(motion.CompositorNodes);
                return InputOutcome.Animated | InputOutcome.Relaid;
            default:
                return InputOutcome.None;
        }
    }

    private bool MovesAnchor(ReadOnlySpan<int> nodes)
    {
        BoxTree boxes = _page.Boxes;
        foreach (int node in nodes)
        {
            Box b = boxes.PrincipalBox(_page.Styled.Make(node));
            if (!b.IsNull && boxes.HoldsAnchor(b.Index) && b.Values.HasTransform)
            {
                return true;
            }
        }

        return false;
    }

    // Rows of the animated elements (and the descendants that follow them) were rewritten under their ids. Those elements' boxes are marked
    // dirty and only their subtrees and ancestors are laid out again; a page without the incremental pipeline builds the boxes again.
    private void RelayoutAnimated(AnimationController motion, CancellationToken ct)
    {
        HtmlPage page = _page;
        if (page.Updater is { } updater)
        {
            if (motion.TakeStructureStale())
            {
                updater.InvalidateBoxes();
                updater.UpdateBoxesAndLayout(ct);
                _hits.Invalidate();
            }
            else
            {
                page.Boxes.ApplyAnimatedRows(motion.ChangedNodes, true);
                updater.LayoutAll(ct);
                _hits.RebuildAfterSplice();
            }

            _generation++;
            return;
        }

        page.Boxes.Build(ct);
        ILayoutEngine engine = _options.Layout ?? new BlockLayoutEngine();
        engine.Layout(page.Boxes, new LayoutInput(_options.ViewportWidth, _options.ViewportHeight, _options.Fonts) { Scrollbars = _options.EffectiveScrollbars }, page.Fragments, ct);
        _hits.Invalidate();
        _generation++;
    }

    private void CollectPatchBoxes(AnimationController motion)
    {
        CollectPatchBoxes(motion.ChangedNodes);
    }

    private void ForgetTakenPatches()
    {
        if (_patchTaken)
        {
            _patchCount = 0;
            _patchTaken = false;
        }
    }

    // A paint or a patch brought the list up to date.
    private void TakePatches()
    {
        _patchTaken = true;
        _paintCount++;
    }

    private void CollectPatchBoxes(ReadOnlySpan<int> nodes)
    {
        ForgetTakenPatches();
        if (_patchBoxes.Length < _patchCount + nodes.Length)
        {
            Array.Resize(ref _patchBoxes, Math.Max(_patchCount + nodes.Length, _patchBoxes.Length * 2));
        }

        BoxTree boxes = _page.Boxes;
        StyledTree styled = _page.Styled;
        // Boxes kept from ticks before are not listed twice, so the list stays no longer than the page.
        if (++_patchRound == int.MaxValue || _patchCount == 0)
        {
            Array.Clear(_patchListed);
            _patchRound = 1;
        }

        for (int i = 0; i < _patchCount; i++)
        {
            Listed(_patchBoxes[i]) = _patchRound;
        }

        for (int i = 0; i < nodes.Length; i++)
        {
            Box b = boxes.PrincipalBox(styled.Make(nodes[i]));
            if (!b.IsNull && Listed(b.Index) != _patchRound)
            {
                Listed(b.Index) = _patchRound;
                _patchBoxes[_patchCount++] = b.Index;
            }
        }
    }

    /// <summary>
    /// Brings a painted display list up to date with the last <see cref="Advance"/> when it reported only transform and opacity changes:
    /// the matrices and group opacities of the animated elements are replaced in place and the damage lands in the list's damage region. It
    /// allocates nothing and does no layout. After a call to <see cref="Advance"/> that also reported <see cref="InputOutcome.Relaid"/>,
    /// paint the page again instead.
    /// </summary>
    /// <param name="painter">The painter that painted <paramref name="list"/>.</param>
    /// <param name="list">The retained list holding the last painted frame.</param>
    /// <returns>The number of items patched, or -1 when a transform changed between planar and perspective and the page must be painted again.</returns>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    public int PatchAnimations(Painter painter, RetainedDisplayList list)
    {
        ArgumentNullException.ThrowIfNull(painter);
        ArgumentNullException.ThrowIfNull(list);
        int patched = _patchCount == 0 ? 0 : painter.PatchAnimated(list, new ReadOnlySpan<int>(_patchBoxes, 0, _patchCount), QuietBoxes());
        _unpainted &= patched < 0;
        if (patched >= 0)
        {
            TakePatches();
        }

        return patched;
    }

    // Only while nothing at all has changed since they were looked at.
    private ReadOnlySpan<int> QuietBoxes() => _quietCount > 0 && CurrentVisualVersion(0) == _quietVersion ? new ReadOnlySpan<int>(_quietBoxes, 0, _quietCount) : default;

    private void NoteQuiet(ElementEffects e)
    {
        if (_page.Boxes.PrincipalBox(_page.Styled.Make(_page.Styled.BoxNodeOf(e.NodeIndex))) is { IsNull: false } box)
        {
            if (_quietCount == _quietBoxes.Length)
            {
                Array.Resize(ref _quietBoxes, _quietCount * 2);
            }

            _quietBoxes[_quietCount++] = box.Index;
        }
    }

    private ref int Listed(int box)
    {
        if (box >= _patchListed.Length)
        {
            Array.Resize(ref _patchListed, Math.Max(box + 1, _patchListed.Length * 2));
        }

        return ref _patchListed[box];
    }

    /// <summary>
    /// Frees memory the page keeps to make its next update quick: the records and the spare tree that let a layout reuse the one before it.
    /// The next layout that follows a change is a full one, which takes longer on a big page, and builds them again. A host can call it when
    /// its window is hidden or has been idle, or set <see cref="InteractionOptions.IdleTrimMs"/> to have the page do it. It also frees the working
    /// arrays of the painter and the hit-test index, and the spare list of the <see cref="RetainedDisplayList"/> last painted through
    /// <see cref="Repaint"/>; those are built again by the next paint or query. Nothing that is shown changes. Call it on the page's thread.
    /// </summary>
    public void TrimMemory()
    {
        FlushPending();
        _page.Updater?.TrimMemory();
        _hits.TrimMemory();
        _repaintPainter?.TrimMemory();
        _repaintList?.TrimMemory();
        _trimmed = true;
    }

    private bool _trimmed;
    private int _trimGeneration = -1;
    private int _trimFragmentVersion = -1;
    private double _trimSince;

    // A change since the last look (a layout, or a first look) restarts the idle time.
    private void NoteActivityForTrim(double nowMs)
    {
        int version = _page.Fragments.Version;
        if (_trimGeneration != _generation || _trimFragmentVersion != version)
        {
            _trimGeneration = _generation;
            _trimFragmentVersion = version;
            _trimSince = nowMs;
            _trimmed = false;
        }
    }

    /// <summary>
    /// When <see cref="Advance"/> will free the memory the page keeps for quick updates, in the host's milliseconds: <see cref="InteractionOptions.IdleTrimMs"/>
    /// after the last change. Infinity when the option is off or the memory is already freed.
    /// </summary>
    /// <param name="nowMs">The host's current time in milliseconds.</param>
    /// <returns>The time to call <see cref="Advance"/> at, or <see cref="double.PositiveInfinity"/>.</returns>
    public double NextIdleTrimTime(double nowMs)
    {
        if (_io.IdleTrimMs <= 0)
        {
            return double.PositiveInfinity;
        }

        NoteActivityForTrim(nowMs);
        return _trimmed ? double.PositiveInfinity : _trimSince + _io.IdleTrimMs;
    }

    private void TrimWhenIdle(double nowMs)
    {
        if (_io.IdleTrimMs <= 0)
        {
            return;
        }

        NoteActivityForTrim(nowMs);
        if (!_trimmed && nowMs - _trimSince >= _io.IdleTrimMs)
        {
            TrimMemory();
            // The page is the same as before; the trim changes no fragment version a later look would take for a change.
            _trimGeneration = _generation;
            _trimFragmentVersion = _page.Fragments.Version;
        }
    }

    private Painter? _repaintPainter;
    private RetainedDisplayList? _repaintList;

    /// <summary>
    /// Has the next <see cref="Repaint"/> paint everything, so that every <c>paint()</c> image is asked for again: a host calls this when a
    /// paint worklet registered a name or changed what it draws. A host that paints afresh each time needs nothing.
    /// </summary>
    public void InvalidatePaintImages()
    {
        _repaintList = null;
        _generation++;
    }

    // ImageAvailable was called since the last repaint: the images the list shows are asked for again.
    private bool _imagesArrived;

    /// <summary>
    /// Paints the page into <paramref name="list"/> after <see cref="Advance"/> or an input changed it. When the layout kept the fragments
    /// where they were, only the fragments that changed and the boxes whose style or text changed are painted again, over their old items;
    /// otherwise the whole list is painted. The result equals a full <see cref="Painter.Paint(FragmentTree, RetainedDisplayList, in PaintOptions, CancellationToken)"/>.
    /// </summary>
    /// <remarks>Call it with the same <paramref name="painter"/> and <paramref name="list"/> every time; a different pair is painted in full.</remarks>
    /// <param name="painter">The painter that owns <paramref name="list"/>.</param>
    /// <param name="list">The retained list; its damage region collects what changed.</param>
    /// <param name="options">The paint options; pass the same ones every time to allow in-place updates.</param>
    /// <returns>The number of items in the list.</returns>
    /// <exception cref="ArgumentNullException">An argument is null.</exception>
    public int Repaint(Painter painter, RetainedDisplayList list, in PaintOptions options)
    {
        ArgumentNullException.ThrowIfNull(painter);
        ArgumentNullException.ThrowIfNull(list);
        // The paint half of the update: edits that are still pending are laid out first, so the list matches the tree.
        FlushPending();
        UpdateScrollControls();
        if ((_spellViewGeneration != _generation || _spellViewStale) && (_spellHost is not null || _find is not null))
        {
            RefreshSpellingView();
        }

        // Documents shown in iframe, object and embed elements are painted by the same painter; a list that holds one is painted in full each time.
        // Nothing that could show has changed: the list is given back as it is, whatever the page holds.
        // A value a paint worklet read may have changed with nothing else to show for it.
        if (painter.PaintInputsChanged())
        {
            _repaintList = null;
        }

        if (_repaintList is not null && ListIsCurrent(painter, list, in options))
        {
            return list.Current.Count;
        }

        PaintOptions framed = options with { Frames = _page.NestedFrames, Form = _page.Form, Editing = options.Editing ?? _page.Form.ActiveView, HostEditing = options.HostEditing ?? _page.Form.HostView, Spelling = _page.Form.Spelling, SmallResizeHandle = !_options.HasFinePointer || _options.FormTheme == Forms.FormTheme.Android, NoResizeHandle = !_options.HandlesResize, FormTheme = _options.FormTheme };
        FragmentTree fragments = _page.Fragments;
        PipelineUpdater? updater = _page.Updater;
        // A filter, clip path or mask that was edited changes what other boxes show, which no patch would find.
        if (_paintedSvgDefs != _page.Styled.SvgDefsVersion)
        {
            _paintedSvgDefs = _page.Styled.SvgDefsVersion;
            _repaintList = null;
        }

        bool same = ReferenceEquals(painter, _repaintPainter) && ReferenceEquals(list, _repaintList);
        // An animated image that moved on is written into the list first; what else changed is patched as usual.
        bool framesStand = !_imagePaint || (same && painter.TrySwapImageFrames(list, framed.Images));
        bool swapped = _imagePaint && framesStand;
        // A picture that arrived or moved on may be one a frame shows, which the caret's shortcut would not look at.
        bool frameImages = (_imagesArrived || _imagePaint) && painter.ShowsFrames;
        bool imagesMoved = _imagesArrived && same && painter.ImagesMoved(framed.Images);
        _imagesArrived = false;
        // A field being edited holds its caret and selection colors: styles that changed since they were read give new ones.
        if (_editColorsAt != MutationFlushCount && Active() is { } editing)
        {
            _editColorsAt = MutationFlushCount;
            ReadControlAttributes(_editElement, editing);
        }

        // A highlight is paint the styles and layout say nothing about, so a page with any, or one that just lost them, is painted in full.
        RefreshHighlightsAfterEdit();
        bool highlights = _highlightsChanged || _page.Form.Highlights is not null;
        _highlightsChanged = false;
        if (same && updater is not null && !MediaNeedsFullPaint && framesStand && !imagesMoved && !highlights)
        {
            // A caret blink alone: one item changes color. The rest of the list stands as painted.
            if (_patchCount == 0 && !frameImages && painter.TryPatchCaret(fragments, list, in framed))
            {
                // Only a caret and highlight rectangle were rewritten, and perhaps frames: the host hears of frames, as which of them it draws decides what plays.
                MediaAfterPaint(list);
                if (swapped)
                {
                    _imagePaint = false;
                    ReportImageVisibility(painter, list);
                }

                list.SpreadDamage();
                NotePainted(list, in options);
                return list.Current.Count;
            }

            bool layoutRan = fragments.Version != painter.JournalVersion;
            list.Current.ImagesRewritten = swapped;
            if ((painter.TryPatch(fragments, list, in framed, layoutRan ? updater.LayoutDelta : null, layoutRan)
                    || painter.TryRepaintUnit(fragments, list, in framed, layoutRan ? updater.LayoutDelta : null, layoutRan))
                && (_patchCount == 0 || painter.PatchAnimated(list, new ReadOnlySpan<int>(_patchBoxes, 0, _patchCount), QuietBoxes()) >= 0))
            {
                _page.Boxes.ClearTouched();
                _unpainted = false;
                _imagePaint = false;
                TakePatches();
                MediaAfterPaint(list);
                if (list.Current.ImagesRewritten || _patchCount != 0)
                {
                    // The list walk that tells the host which images are in view costs what the page holds, so it runs only when an image item may differ.
                    ReportImageVisibility(painter, list);
                }

                // The patch damaged item by item; filters and backdrop filters carry that further.
                list.SpreadDamage();
                NotePainted(list, in options);
                return list.Current.Count;
            }
        }

        painter.Paint(fragments, list, in framed);
        // A new frame may have been written into the list before it was painted again, which then finds nothing to compare.
        if (swapped)
        {
            list.SpreadDamage();
        }

        _page.Boxes.ClearTouched();
        _unpainted = false;
        TakePatches();
        _repaintPainter = painter;
        _repaintList = list;
        MediaAfterPaint(list);
        _imagePaint = false;
        ReportImageVisibility(painter, list);
        NotePainted(list, in options);
        return list.Current.Count;
    }

    private int _paintedSvgDefs;

    private void DispatchMotionEvents(AnimationController motion)
    {
        ReadOnlySpan<PendingMotionEvent> pending = motion.PendingEvents;
        if (pending.Length == 0)
        {
            return;
        }

        // Copy first: a listener may call back into the page, which may queue more. The copy lives in a buffer kept between frames,
        // which the loop holds as its own: a listener that makes the page dispatch again gets another.
        int count = pending.Length;
        if (_eventBatch.Length < count)
        {
            _eventBatch = new PendingMotionEvent[Math.Max(count, _eventBatch.Length * 2)];
        }

        pending.CopyTo(_eventBatch);
        motion.ClearEvents();
        int held = _eventSnapshots.Count;
        PendingMotionEvent[] batch = _eventBatch;
        _eventBatch = [];
        Document doc = _page.Document;
        for (int i = 0; i < count; i++)
        {
            PendingMotionEvent p = batch[i];
            bool pseudo = AnimationKeys.IsPseudo(p.Key);
            if (p.Key < 0 && !pseudo)
            {
                continue;
            }

            // An event of a generated box goes to the element it belongs to, with the box named in pseudoElement (CSS Animations 1 §4.2).
            Node target = p.Target.IsNull ? doc.GetNode(pseudo ? AnimationKeys.ElementOf(p.Key) : p.Key) : p.Target;
            string pseudoName = !pseudo ? string.Empty : AnimationKeys.IsAfter(p.Key) ? "::after" : "::before";
            if (target.IsNull)
            {
                continue;
            }

            bool transition = p.Kind <= MotionEventKind.TransitionCancel;
            string type = p.Kind switch
            {
                MotionEventKind.TransitionRun => "transitionrun",
                MotionEventKind.TransitionStart => "transitionstart",
                MotionEventKind.TransitionEnd => "transitionend",
                MotionEventKind.TransitionCancel => "transitioncancel",
                MotionEventKind.AnimationStart => "animationstart",
                MotionEventKind.AnimationIteration => "animationiteration",
                MotionEventKind.AnimationEnd => "animationend",
                _ => "animationcancel",
            };
            if (transition)
            {
                TransitionEvent e = _transitionEvent is { IsDispatching: false } free ? free : new TransitionEvent(type);
                _transitionEvent ??= e;
                e.Reset(type, true, false, _lastTime);
                e.PropertyName = p.Name;
                e.PseudoElement = pseudoName;
                e.ElapsedTime = p.ElapsedSeconds;
                _events.Dispatch(e, TargetOf(target));
            }
            else
            {
                AnimationEvent e = _animationEvent is { IsDispatching: false } free ? free : new AnimationEvent(type);
                _animationEvent ??= e;
                e.Reset(type, true, false, _lastTime);
                e.AnimationName = p.Name;
                e.PseudoElement = pseudoName;
                e.ElapsedTime = p.ElapsedSeconds;
                _events.Dispatch(e, TargetOf(target));
            }
        }

        _eventBatch = batch;

        // What a listener flushed meanwhile is for the next dispatch.
        _eventSnapshots.RemoveRange(0, held);
    }
}
