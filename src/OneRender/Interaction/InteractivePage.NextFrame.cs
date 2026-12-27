using OneRender.Animation;
using OneRender.Layout;
using OneRender.Style;
using OneRender.Tree;

namespace OneRender.Interaction;

// When the host has to draw again because of animations, and which animations can show. "Cannot show" has to be proved from the boxes as they
// are: everything not covered here counts as visible.
public sealed partial class InteractivePage : IEffectSight
{
    // Boxes looked at by one question, so that many animated subtrees inside one another cannot make it quadratic. Beyond it the answer is
    // that they show.
    private const int MaxBoxesLookedAt = 50_000;

    private int _boxesLookedAt;

    /// <summary>
    /// When the next frame is needed because of animations, in the clock of <see cref="Advance"/>. A value no later than
    /// <see cref="AnimationTime"/> means now: keep drawing every frame. A later time means that nothing visible changes before it, but an
    /// animation starts, repeats, ends or sends an event then: call <see cref="Advance"/> at that time. Positive infinity means no frame is
    /// needed until the page is edited, scrolled, resized or otherwise changed; ask again after any of these.
    /// </summary>
    /// <remarks>
    /// <para>Covers CSS animations and transitions, script animations, smooth scrolls, animated pictures and the documents in frames; not the
    /// caret, media or <see cref="NextIdleTrimTime"/>. <see cref="IsAnimating"/> stays true for animations nobody can see.</para>
    /// <para>An animation cannot be seen when its element has no box, is fully transparent, is hidden with all its content, draws nothing, or
    /// stays outside the viewport and the clipping ancestors for every value it takes. Only animations of properties that need no layout are
    /// judged that way (a layout property counts as visible wherever the element has a box). In doubt the answer is now.</para>
    /// <para>After frames were left out, call <see cref="Advance"/> with the current time before passing input, editing the document, asking
    /// for styles or geometry, or painting: animations continue at the position the clock gives them.</para>
    /// <para>Reading it does no styling, layout or painting and allocates nothing once warm.</para>
    /// </remarks>
    public double NextAnimationFrameTime
    {
        get
        {
            double now = _motionNow;
            if (_disposed)
            {
                return double.PositiveInfinity;
            }

            if (HasPendingChanges || _smoothCount > 0 || _carryPatch || _carryOutcome != InputOutcome.None)
            {
                return now;
            }

            double next = NextImageFrameTime;
            if (_page.Styled.Frames is { } frames)
            {
                foreach (KeyValuePair<int, InteractivePage> live in frames.LivePages)
                {
                    if (live.Value.IsAnimating)
                    {
                        double child = live.Value.NextAnimationFrameTime;
                        next = Math.Min(next, child <= live.Value.AnimationTime ? now : child);
                    }
                }
            }

            if (_page.Motion is { } motion && next > now)
            {
                BeginSight(motion);
                next = Math.Min(next, motion.NextFrameTime(this, now));
                EndSight();
            }

            return Math.Max(next, now);
        }
    }

    // What the properties of an element's effects can do to the picture.
    [Flags]
    private enum Reach
    {
        None = 0,
        Moves = 1,
        Opacity = 2,
        Visibility = 4,
        Ink = 8,
        BackgroundPlacement = 16,
        Background = 32,
        Other = 64,
        Unknown = 128,
    }

    private static Reach ReachOf(PropertyId id) => id switch
    {
        PropertyId.Transform or PropertyId.Translate or PropertyId.Rotate or PropertyId.Scale => Reach.Moves,
        PropertyId.Opacity => Reach.Opacity,
        PropertyId.Visibility => Reach.Visibility,
        PropertyId.BoxShadow or PropertyId.TextShadow or PropertyId.OutlineWidth or PropertyId.OutlineOffset or PropertyId.Filter => Reach.Ink,
        PropertyId.BackgroundPositionX or PropertyId.BackgroundPositionY or PropertyId.BackgroundSize or PropertyId.BackgroundRepeat => Reach.BackgroundPlacement,
        PropertyId.BackgroundColor or PropertyId.BackgroundImage => Reach.Background,
        PropertyId.Color or PropertyId.BorderTopColor or PropertyId.BorderRightColor or PropertyId.BorderBottomColor or PropertyId.BorderLeftColor
            or PropertyId.OutlineColor or PropertyId.TextDecorationColor or PropertyId.ColumnRuleColor or PropertyId.RowRuleColor or PropertyId.ClipPath
            or PropertyId.BorderTopLeftRadius or PropertyId.BorderTopRightRadius or PropertyId.BorderBottomRightRadius or PropertyId.BorderBottomLeftRadius
            or PropertyId.ObjectPosition or PropertyId.MixBlendMode or PropertyId.PointerEvents => Reach.Other,
        // Layout, and what moves a box in ways not bounded here (transform-origin, offset-path).
        _ => Reach.Unknown,
    };

    // Questions come in batches that only read the page: before and after a tick, and for the next frame time, which a host asks several
    // times a frame. An answer is kept for as long as nothing it rests on has changed, and within a batch the transforms and clips of
    // ancestors are worked out once for all elements.
    private readonly record struct SightState(VisualStamp Page, long Effects, Rect Area, ScrollState? Painted);

    private SightState _sightState;
    private long _sight;

    // For tests: whether each answer taken from an earlier question is also worked out afresh, how many were taken and how many differed.
    internal bool CheckKeptSight;
    internal int KeptSightUsed, KeptSightWrong;

    private void BeginSight(AnimationController motion)
    {
        var now = new SightState(Stamp(0), motion.EffectsRevision, SeenArea(), _paintedOptions.Scroll);
        // Changes not applied yet are told by no counter.
        bool pending = HasPendingChanges;
        if (pending || !now.Equals(_sightState))
        {
            // What is answered before changes are applied holds for this batch only.
            _sightState = pending ? default : now;
            _sight++;
        }

        _boxesLookedAt = 0;
        Remember(true);
    }

    private void EndSight() => Remember(false);

    private void Remember(bool on)
    {
        _hits.RememberTransforms(on);
        _queries.RememberClips(on);
    }

    bool IEffectSight.CannotShow(ElementEffects e)
    {
        if (e.SightAt == _sight)
        {
            KeptSightUsed++;
            if (CheckKeptSight)
            {
                int looked = _boxesLookedAt;
                _boxesLookedAt = 0;
                Remember(false);
                KeptSightWrong += WorkOutCannotShow(e) != e.Sight ? 1 : 0;
                Remember(true);
                _boxesLookedAt = looked;
            }

            return e.Sight;
        }

        bool cannot = WorkOutCannotShow(e);
        // An answer given only because the batch ran out of boxes to look at is not one to keep.
        if (_boxesLookedAt <= MaxBoxesLookedAt)
        {
            e.SightAt = _sight;
            e.Sight = cannot;
        }

        return cannot;
    }

    private bool WorkOutCannotShow(ElementEffects e)
    {
        // A paint with scroll positions of the host's own shows other places than the ones measured here.
        if (_paintedOptions.Scroll is { } scroll && !ReferenceEquals(scroll, _page.Scroll))
        {
            return false;
        }

        // An element of a drawing shows where its svg does. The outermost svg has SVG properties too, which only its drawing reads.
        StyledTree.SvgMotionState? drawing = e.Svg ? _page.Styled.SvgStateOf(e.NodeIndex) : null;

        // A custom property can be read by any declaration of the element or below it.
        if (e.CustomDriven || e.CustomNames.Length > 0 || (drawing is null && e.CustomNow is { Count: > 0 }))
        {
            return false;
        }

        foreach (TransitionInstance t in e.Transitions)
        {
            if (t.CustomName is not null && (drawing is null || t.CustomName[0] == '-'))
            {
                return false;
            }
        }

        foreach (AnimationInstance a in e.Animations)
        {
            if (HasCustomTrack(a, drawing is not null))
            {
                return false;
            }
        }

        // Animations whose keyframes name nothing the page can animate change nothing wherever their element is.
        if (drawing is null && e.Transitions.Count == 0 && e.Touched.Length == 0 && e.Animations.Count > 0)
        {
            return true;
        }

        // What an element inside a drawing changes is the content of the svg's box.
        bool inner = drawing is not null && drawing.Owner != drawing.Node;
        Reach reach = drawing is null ? Reach.None : Reach.Other;
        foreach (PropertyId id in e.Touched)
        {
            reach |= inner ? (id == PropertyId.Visibility ? Reach.Visibility : Reach.None) : ReachOf(id);
        }

        StyledTree styled = _page.Styled;
        int node = drawing?.Owner ?? e.NodeIndex;
        if ((uint)node >= (uint)styled.Count)
        {
            return false;
        }

        Box box = _page.Boxes.PrincipalBox(styled.Make(node));
        if (box.IsNull)
        {
            // No box under display: none. Without it (display: contents, a shape inside svg) the effect may show through others.
            for (int i = node; i >= 0; i = styled.ParentOf(i))
            {
                if (styled.Styles[styled.StyleOf(i)].Display.IsNone)
                {
                    return true;
                }
            }

            return false;
        }

        if ((reach & Reach.Unknown) != 0 || !box.NextPiece.IsNull)
        {
            return false;
        }

        // The backgrounds of the root and of body cover the canvas.
        bool canvas = box.Parent.IsNull || box.Parent.Parent.IsNull;
        if (canvas && (reach & (Reach.Background | Reach.BackgroundPlacement)) != 0)
        {
            return reach == Reach.BackgroundPlacement && !HasBackgroundImage(in box.Values);
        }

        if (reach == Reach.BackgroundPlacement && !HasBackgroundImage(in box.Values))
        {
            return true;
        }

        bool transparent = false, distorted = false, topLayer = false;
        for (Box b = box; !b.IsNull; b = b.Parent)
        {
            ref readonly ComputedValues v = ref b.Values;
            bool self = b.Index == box.Index;
            transparent |= v.Opacity <= 0 && !(self && (reach & Reach.Opacity) != 0);
            distorted |= !self && (!v.Filter.IsNone || v.Perspective > 0);
            topLayer |= v.TopLayerOrder != 0;
        }

        if (topLayer)
        {
            return false;
        }

        if (transparent)
        {
            return !HasTopLayerBelow(box);
        }

        if ((reach & Reach.Visibility) == 0 && HiddenThroughout(box))
        {
            return true;
        }

        if (distorted || !TryGrowth(e, box, out double growth))
        {
            return false;
        }

        return (reach & Reach.Moves) != 0
            ? StaysOutOfView(e, box, growth, (reach & Reach.Visibility) != 0)
            : OutOfView(box, growth, (reach & Reach.Visibility) != 0);
    }

    private static bool HasCustomTrack(AnimationInstance a, bool drawing)
    {
        foreach (CustomTrack track in a.CustomTracks)
        {
            if (!drawing || track.Name[0] == '-')
            {
                return true;
            }
        }

        return false;
    }

    private static bool HasBackgroundImage(in ComputedValues v)
    {
        foreach (ImageSpec image in v.Background.Images)
        {
            if (!image.Equals(ImageSpec.None))
            {
                return true;
            }
        }

        return false;
    }

    // The box after `b` in the subtree of `root`, in document order; null at the end.
    private Box NextBelow(Box b, Box root)
    {
        if (++_boxesLookedAt > MaxBoxesLookedAt)
        {
            return default;
        }

        Box next = b.FirstChild;
        while (next.IsNull && b.Index != root.Index)
        {
            next = b.NextSibling;
            b = b.Parent;
        }

        return next;
    }

    private bool HasTopLayerBelow(Box root)
    {
        for (Box b = root; !b.IsNull; b = NextBelow(b, root))
        {
            if (b.Values.TopLayerOrder != 0)
            {
                return true;
            }
        }

        return _boxesLookedAt > MaxBoxesLookedAt;
    }

    private bool HiddenThroughout(Box root)
    {
        for (Box b = root; !b.IsNull; b = NextBelow(b, root))
        {
            ref readonly ComputedValues v = ref b.Values;
            if (v.Visibility == VisibilityKind.Visible || v.TopLayerOrder != 0)
            {
                return false;
            }
        }

        return _boxesLookedAt <= MaxBoxesLookedAt;
    }

    // How far the shadows and the outline of a box reach beyond it.
    private static double Reaching(in ComputedValues v)
    {
        double grow = v.HasOutline ? Math.Max(0, v.OutlineWidth + v.OutlineOffset) + 4 : 0;
        foreach (ShadowSpec s in v.BoxShadow.Items)
        {
            grow = Math.Max(grow, Math.Max(Math.Abs(s.OffsetX), Math.Abs(s.OffsetY)) + (2 * s.Blur) + Math.Max(0, s.Spread));
        }

        return grow;
    }

    private static double TextReaching(in ComputedValues v)
    {
        double grow = 0;
        foreach (ShadowSpec s in v.TextShadow.Items)
        {
            grow = Math.Max(grow, Math.Max(Math.Abs(s.OffsetX), Math.Abs(s.OffsetY)) + (2 * s.Blur));
        }

        return grow;
    }

    // How far a filter carries what it is given; false for a filter of an svg, which can draw anywhere.
    private static bool TryFiltered(FilterSpec filter, out double grow)
    {
        grow = 0;
        foreach (FilterFunction f in filter.Functions)
        {
            switch (f.Kind)
            {
                case FilterKind.Blur:
                    grow += 3 * Math.Abs(f.Amount);
                    break;
                case FilterKind.DropShadow:
                    grow += Math.Max(Math.Abs(f.OffsetX), Math.Abs(f.OffsetY)) + (3 * Math.Abs(f.Amount));
                    break;
                case FilterKind.Url:
                    return false;
                default:
                    break;
            }
        }

        return true;
    }

    // How far the box and what is in it may draw beyond their boxes through its own filter and through any value its effects give its
    // shadows, outline and filter. False when the values in between are not bounded by the ends.
    private static bool TryGrowth(ElementEffects e, Box box, out double growth)
    {
        ref readonly ComputedValues now = ref box.Values;
        if (!TryFiltered(now.Filter, out double filtered))
        {
            growth = 0;
            return false;
        }

        double reaching = Reaching(in now), text = TextReaching(in now);
        bool bounded = TryReach(in e.Base, ref reaching, ref text, ref filtered);
        foreach (TransitionInstance t in e.Transitions)
        {
            if (ReachOf(t.Property) == Reach.Ink)
            {
                bounded &= t.Easing.StaysWithinEnds && TryReach(in t.From, ref reaching, ref text, ref filtered) && TryReach(in t.To, ref reaching, ref text, ref filtered);
            }
        }

        foreach (AnimationInstance a in e.Animations)
        {
            foreach (PropertyTrack track in a.Tracks)
            {
                if (ReachOf(track.Property) != Reach.Ink)
                {
                    continue;
                }

                bounded &= a.EffectEasing is not { StaysWithinEnds: false };
                for (int i = 0; i < track.Values.Length && bounded; i++)
                {
                    bounded = (track.Easings[i] ?? a.Easing).StaysWithinEnds
                        && (track.Composites is not { } composites || composites[i] == AnimationComposite.Replace)
                        && (track.Values[i] < 0 || TryReach(in a.KeyframeValues[track.Values[i]], ref reaching, ref text, ref filtered));
                }
            }
        }

        growth = reaching + text + filtered;
        return bounded;
    }

    private static bool TryReach(in ComputedValues v, ref double reaching, ref double text, ref double filtered)
    {
        reaching = Math.Max(reaching, Reaching(in v));
        text = Math.Max(text, TextReaching(in v));
        bool bounded = TryFiltered(v.Filter, out double grow);
        filtered = Math.Max(filtered, grow);
        return bounded;
    }

    // A rectangle around everything a fragment of this box draws, in layout space. False when it draws nothing.
    private bool TryInk(Box box, Fragment f, double growth, out Rect ink)
    {
        ref readonly ComputedValues v = ref box.Values;
        Rect r = _hits.AbsoluteBox(f.Index);
        double grow = Reaching(in v);
        if (f.Kind == FragmentKind.Text)
        {
            // Glyphs, decorations and emphasis marks reach past the line's box.
            grow += (2 * v.FontSize) + TextReaching(in v);
        }
        else if (grow <= 0 && growth <= 0 && (r.Width <= 0 || r.Height <= 0))
        {
            ink = default;
            return false;
        }

        grow += growth;
        ink = new Rect(r.X - grow, r.Y - grow, r.Width + (2 * grow), r.Height + (2 * grow));
        return true;
    }

    // What can be seen of the viewport, the larger of the page's and the last paint's.
    private Rect SeenArea() => new(
        0, 0, Math.Max(_options.ViewportWidth, _paintedOptions.ViewportWidth), Math.Max(_options.ViewportHeight, _paintedOptions.ViewportHeight));

    private bool InArea(Fragment f, Rect rect, Rect area)
    {
        if (!_queries.ApplyAncestorClips(f.Index, ref rect))
        {
            return false;
        }

        return rect.Width > 0 && rect.Height > 0 && rect.X < area.Right && rect.Right > area.X && rect.Y < area.Bottom && rect.Bottom > area.Y;
    }

    // Nothing that does not move is in view: every fragment of the subtree, where it is now.
    private bool OutOfView(Box root, double growth, bool evenHidden)
    {
        Rect area = SeenArea();
        for (Box b = root; !b.IsNull; b = NextBelow(b, root))
        {
            // Content of an svg that overflows it, and border images that reach out, are not measured here.
            if (b.Values.TopLayerOrder != 0 || !b.NextPiece.IsNull || (b.Index != root.Index && !b.Values.Filter.IsNone) || b.Values.BorderImage.Source.Kind != ImageSourceKind.None)
            {
                return false;
            }

            if (!evenHidden && b.Values.Visibility != VisibilityKind.Visible)
            {
                continue;
            }

            for (Fragment f = _page.Fragments.FragmentOf(b); !f.IsNull; f = f.NextOfBox)
            {
                if (TryInk(b, f, growth, out Rect ink) && InArea(f, _hits.ToViewport(f, ink), area))
                {
                    return false;
                }
            }
        }

        return _boxesLookedAt <= MaxBoxesLookedAt;
    }

    // Nothing is in view for any value of the transforms: a disc about the transform origin holds every point the subtree can reach.
    private bool StaysOutOfView(ElementEffects e, Box root, double growth, bool evenHidden)
    {
        Fragment own = _page.Fragments.FragmentOf(root);
        if (own.IsNull || !own.NextOfBox.IsNull || root.Values.HasOffsetPath)
        {
            return false;
        }

        // Where it is now comes first: an element in view shows, and needs no look at the rest.
        if (TryInk(root, own, growth, out Rect current) && InArea(own, _hits.ToViewport(own, current), SeenArea()))
        {
            return false;
        }

        Rect bounds = _hits.AbsoluteBox(own.Index);
        double ox = bounds.X + root.Values.TransformOrigin.X.Resolve(bounds.Width);
        double oy = bounds.Y + root.Values.TransformOrigin.Y.Resolve(bounds.Height);
        double scale = 1, shift = 0;
        for (int i = 0; i < 4; i++)
        {
            PropertyId id = i switch { 0 => PropertyId.Transform, 1 => PropertyId.Translate, 2 => PropertyId.Rotate, _ => PropertyId.Scale };
            if (!TryBound(e, id, bounds.Width, bounds.Height, out double s, out double t))
            {
                return false;
            }

            scale *= s;
            shift += t;
        }

        double radius = -1;
        for (Box b = root; !b.IsNull; b = NextBelow(b, root))
        {
            ref readonly ComputedValues v = ref b.Values;
            if (v.TopLayerOrder != 0 || !b.NextPiece.IsNull || (b.Index != root.Index && !v.Filter.IsNone) || v.BorderImage.Source.Kind != ImageSourceKind.None
                || (b.Index != root.Index && (v.HasTransform || v.Position == PositionKind.Sticky)))
            {
                return false;
            }

            if (!evenHidden && v.Visibility != VisibilityKind.Visible)
            {
                continue;
            }

            for (Fragment f = _page.Fragments.FragmentOf(b); !f.IsNull; f = f.NextOfBox)
            {
                if (b.Index != root.Index && _hits.IsScrolledAway(f.Index))
                {
                    return false;
                }

                if (TryInk(b, f, growth, out Rect ink))
                {
                    double dx = Math.Max(Math.Abs(ink.X - ox), Math.Abs(ink.Right - ox));
                    double dy = Math.Max(Math.Abs(ink.Y - oy), Math.Abs(ink.Bottom - oy));
                    radius = Math.Max(radius, Math.Sqrt((dx * dx) + (dy * dy)));
                }
            }
        }

        if (_boxesLookedAt > MaxBoxesLookedAt)
        {
            return false;
        }

        if (radius < 0)
        {
            return true;
        }

        double reach = (radius + shift) * scale;
        var all = new Rect(ox - reach, oy - reach, 2 * reach, 2 * reach);
        return double.IsFinite(reach) && !InArea(own, _hits.ToViewport(own, all, ownTransform: false), SeenArea());
    }

    // The largest scale and translation a transform property takes on this element between its effects' values. False when the values are not
    // bounded by their ends: other functions, lists that do not match (they interpolate as matrices), easing past the ends, adding values up.
    private static bool TryBound(ElementEffects e, PropertyId id, double width, double height, out double scale, out double shift)
    {
        scale = 1;
        shift = 0;
        TransformSpec? shape = null;
        if (!TryAdd(SpecOf(in e.Base, id), width, height, ref shape, ref scale, ref shift))
        {
            return false;
        }

        foreach (TransitionInstance t in e.Transitions)
        {
            if (t.Property == id
                && (!t.Easing.StaysWithinEnds || !TryAdd(SpecOf(in t.From, id), width, height, ref shape, ref scale, ref shift)
                    || !TryAdd(SpecOf(in t.To, id), width, height, ref shape, ref scale, ref shift)))
            {
                return false;
            }
        }

        foreach (AnimationInstance a in e.Animations)
        {
            foreach (PropertyTrack track in a.Tracks)
            {
                if (track.Property != id)
                {
                    continue;
                }

                if (a.EffectEasing is { StaysWithinEnds: false })
                {
                    return false;
                }

                for (int i = 0; i < track.Values.Length; i++)
                {
                    if (!(track.Easings[i] ?? a.Easing).StaysWithinEnds
                        || (track.Composites is { } composites && composites[i] != AnimationComposite.Replace)
                        || (track.Values[i] >= 0 && !TryAdd(SpecOf(in a.KeyframeValues[track.Values[i]], id), width, height, ref shape, ref scale, ref shift)))
                    {
                        return false;
                    }
                }
            }
        }

        return true;
    }

    private static TransformSpec SpecOf(in ComputedValues v, PropertyId id) => id switch
    {
        PropertyId.Transform => v.Transform,
        PropertyId.Translate => v.Translate,
        PropertyId.Rotate => v.Rotate,
        _ => v.Scale,
    };

    private static bool TryAdd(TransformSpec spec, double width, double height, ref TransformSpec? shape, ref double scale, ref double shift)
    {
        if (spec.IsNone)
        {
            return true;
        }

        TransformFunction[] functions = spec.Functions;
        if (shape is not null && shape.Functions.Length != functions.Length)
        {
            return false;
        }

        double s = 1, t = 0;
        for (int i = 0; i < functions.Length; i++)
        {
            TransformFunction f = functions[i];
            if (shape is not null && shape.Functions[i].Kind != f.Kind)
            {
                return false;
            }

            switch (f.Kind)
            {
                case TransformKind.Translate:
                    double x = f.X.ResolveOr(width, 0), y = f.Y.ResolveOr(height, 0);
                    t += Math.Sqrt((x * x) + (y * y));
                    break;
                case TransformKind.Scale:
                    s *= Math.Max(1, Math.Max(Math.Abs(f.A), Math.Abs(f.B)));
                    break;
                case TransformKind.Rotate:
                    break;
                default:
                    return false;
            }
        }

        shape ??= spec;
        scale = Math.Max(scale, s);
        shift = Math.Max(shift, t);
        return true;
    }
}
