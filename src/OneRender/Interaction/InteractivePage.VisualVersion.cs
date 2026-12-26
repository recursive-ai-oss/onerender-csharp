using OneRender.Animation;
using OneRender.Forms;
using OneRender.Painting;

namespace OneRender.Interaction;

// Whether a repaint could give another picture, answered without painting, styling or laying out.
//
// The number is a count of the times the state a paint reads was seen to differ. That state is the trees (the counters their changes
// move), the scroll positions, the state of the controls, the edited text's view, what animations and pictures have done since the host
// advanced them, and the same again for the documents shown in frames.
public sealed partial class InteractivePage
{
    private readonly record struct VisualStamp(
        HtmlPage? Page, int Generation, int Fragments, int Boxes, int Scroll, int Form, int Events, ulong Views);

    private long _visualVersion;
    private VisualStamp _visualSeen;

    // What is not told by a counter elsewhere: animations applied, pictures that arrived or moved on, media controls, the spelling and find view.
    private int _visualEvents;

    // The record of the last repaint, for giving the list back as it is when nothing it shows can have changed.
    private long _paintedVersion;
    private PaintOptions _paintedOptions;
    private int _paintedCommits;

    /// <summary>
    /// A number that changes with every change of what <see cref="Repaint(Painter, RetainedDisplayList, in PaintOptions)"/> would paint, so that
    /// a host can tell whether to repaint. Reading it does no styling, layout or painting and allocates nothing.
    /// </summary>
    /// <remarks>
    /// <para>Keep the value read after a repaint; while a later read gives the same value, a repaint would give the same picture. The number may
    /// change when the picture does not (a script changed something with no visible effect), and it changes at each read while the document has
    /// changes that are not applied yet. It never stays the same when the picture changed.</para>
    /// <para>It covers edits of the document, styles and layout, scrolling, hover and focus, the caret and selection, animations and animated
    /// pictures as last advanced (call <see cref="Advance"/> with the current time first), pictures and fonts that arrived, and the documents in
    /// frames. It does not cover what the host changes itself: the pixels behind an image handle (a canvas or video frame), the
    /// <see cref="PaintOptions"/> it passes, and another page a frame host supplies without <see cref="InvalidateFrame"/>.</para>
    /// </remarks>
    public long VisualVersion => CurrentVisualVersion(0);

    // Which elements cannot show as things stand, asked before a tick moves them: what is on screen now has their present values.
    private void LookBeforeTick(AnimationController motion, long version)
    {
        BeginSight(motion);
        List<ElementEffects> live = motion.LiveEffects;
        for (int i = 0; i < live.Count; i++)
        {
            ElementEffects e = live[i];
            if (e.LookedAt != version)
            {
                e.LookedAt = version;
                e.Unseen = ((IEffectSight)this).CannotShow(e);
            }
        }

        EndSight();
    }

    // A tick that changed only what could not show before it and cannot after leaves the number as it is.
    private void KeepNumberForUnseen(AnimationController motion, MotionLevel level, long before)
    {
        // A find or a spelling view is taken again at the next repaint after any change of style, which moves the number then; a page with
        // one moves it now.
        bool all = level is MotionLevel.Compositor or MotionLevel.Paint && !motion.ChangedBesideEffects && _find is null && _spellHost is null;
        BeginSight(motion);
        List<ElementEffects> changed = motion.ChangedEffects;
        for (int i = 0; i < changed.Count; i++)
        {
            ElementEffects e = changed[i];
            bool was = e.LookedAt == before && e.Unseen;
            e.Unseen = level != MotionLevel.Layout && ((IEffectSight)this).CannotShow(e);
            e.LookedAt = -1;
            all &= was && e.Unseen;
            if (!was || !e.Unseen)
            {
                e.ShownAtPaint = _paintCount;
            }
            else if (e.ShownAtPaint != _paintCount)
            {
                // Not if it showed a change since the last paint: the list still has it where it was seen.
                NoteQuiet(e);
            }
        }

        EndSight();
        if (all && changed.Count > 0)
        {
            // The painted list is behind by these elements; the next repaint brings them up to date.
            _visualSeen = Stamp(0);
            _unpainted = true;
        }

        long after = CurrentVisualVersion(0);
        _quietVersion = after;
        for (int i = 0; i < changed.Count; i++)
        {
            changed[i].LookedAt = after;
        }

        // Where nothing showed a change, the answers for the elements that stood still hold as well.
        if (after == before)
        {
            return;
        }

        List<ElementEffects> live = motion.LiveEffects;
        for (int i = 0; i < live.Count; i++)
        {
            if (live[i].LookedAt != after)
            {
                live[i].LookedAt = -1;
            }
        }
    }

    private long CurrentVisualVersion(int depth)
    {
        if (_disposed)
        {
            return _visualVersion;
        }

        VisualStamp now = Stamp(depth);
        if (HasPendingChanges || !now.Equals(_visualSeen))
        {
            _visualSeen = now;
            _visualVersion++;
        }

        return _visualVersion;
    }

    private VisualStamp Stamp(int depth)
    {
        ulong views = ViewsHash();
        if (depth < NestedFrames.MaxHostDepth && _page.Styled.Frames is { } frames)
        {
            foreach (KeyValuePair<int, InteractivePage> live in frames.LivePages)
            {
                views = Mix(Mix(views, (ulong)live.Key), (ulong)live.Value.CurrentVisualVersion(depth + 1));
            }
        }

        return new VisualStamp(
            _page, _generation, _page.Fragments.Version, _page.Boxes.ChangeStamp, _page.Scroll.Version, _page.Form.Version, _visualEvents, views);
    }

    private static ulong Mix(ulong h, ulong v) => StateHash.Mix(h, v);

    private static ulong Mix(ulong h, double v) => Mix(h, (ulong)BitConverter.DoubleToInt64Bits(v));

    private static ulong Mix(ulong h, in PaintColor c) => Mix(Mix(Mix(Mix(h, c.R), c.G), c.B), c.A);

    // The views of the text being edited are changed in place, so they are compared by what they hold.
    private ulong ViewsHash()
    {
        ulong h = StateHash.Seed;
        if (_page.Form.ActiveView is { } e)
        {
            h = Mix(Mix(Mix(h, (ulong)e.SourceElement), (ulong)e.SelectionStart), (ulong)e.SelectionEnd);
            h = Mix(Mix(Mix(h, (ulong)e.CaretOffset), e.CaretVisible ? 2UL : 1UL), (ulong)e.CompositionStart);
            h = Mix(Mix(Mix(h, (ulong)e.CompositionEnd), (ulong)e.TargetStart), (ulong)e.TargetEnd);
            h = Mix(Mix(Mix(h, e.ScrollX), e.LineHeight), e.Multiline ? 2UL : 1UL);
            h = Mix(Mix(Mix(h, e.CaretColor), e.SelectionBackground), e.SelectionForeground);
        }

        if (_page.Form.HostView is { } v)
        {
            h = Mix(Mix(Mix(h, (ulong)v.CaretTextSource), (ulong)v.CaretOffset), (ulong)v.CaretElementSource);
            h = Mix(Mix(Mix(h, (ulong)v.CaretEdge), v.CaretUpstream ? 2UL : 1UL), v.CaretVisible ? 2UL : 1UL);
            h = Mix(Mix(Mix(h, v.CaretColor), v.LineHeight), v.SelectionBackground);
            h = Mix(Mix(Mix(h, (ulong)v.CompositionTextSource), (ulong)v.CompositionStart), (ulong)v.CompositionEnd);
            h = Mix(Mix(Mix(h, v.HasSelectionRange ? 2UL : 1UL), (ulong)v.RangeStartSource), (ulong)v.RangeStartOffset);
            h = Mix(Mix(h, (ulong)v.RangeEndSource), (ulong)v.RangeEndOffset);
            for (int i = 0; i < v.SegmentCount; i++)
            {
                h = Mix(Mix(Mix(h, (ulong)v.SegmentSource[i]), (ulong)v.SegmentFrom[i]), (ulong)v.SegmentTo[i]);
            }
        }

        return h;
    }

    // True when this list still holds what the last repaint through this painter left and nothing it shows can have changed since.
    private bool ListIsCurrent(Painter painter, RetainedDisplayList list, in PaintOptions options) =>
        ReferenceEquals(painter, _repaintPainter) && ReferenceEquals(list, _repaintList) && painter.Observer is null
        && list.Commits == _paintedCommits && SameAsPainted(in options) && CurrentVisualVersion(0) == _paintedVersion;

    private bool SameAsPainted(in PaintOptions o) =>
        // Views the host passes of its own are not followed, so such a paint always runs.
        o.Editing is null && o.HostEditing is null
        && o.ViewportWidth == _paintedOptions.ViewportWidth && o.ViewportHeight == _paintedOptions.ViewportHeight
        && o.OriginX.Equals(_paintedOptions.OriginX) && o.OriginY.Equals(_paintedOptions.OriginY)
        && o.DevicePixelRatio == _paintedOptions.DevicePixelRatio && o.Tags == _paintedOptions.Tags
        && ReferenceEquals(o.Scroll, _paintedOptions.Scroll) && ReferenceEquals(o.Images, _paintedOptions.Images)
        && ReferenceEquals(o.Fonts, _paintedOptions.Fonts) && string.Equals(o.BaseUrl, _paintedOptions.BaseUrl, StringComparison.Ordinal);

    private void NotePainted(RetainedDisplayList list, in PaintOptions options)
    {
        _paintedOptions = options;
        _paintedCommits = list.Commits;
        _paintedVersion = CurrentVisualVersion(0);
    }
}
