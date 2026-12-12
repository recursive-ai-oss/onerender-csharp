using System.Numerics;

namespace OneRender.Painting;

public sealed partial class DisplayList
{
    // ---------------------------------------------------------------- scrolls whose pixels can be copied
    //
    // Changing the matrix of a scroll transform moves everything inside it by the same amount. Inside the clip of the scroller, a picture of the new
    // frame is then the picture of the old one moved, wherever the two views overlap, provided nothing painted there besides the moved content looks different
    // a little further up or down. This decides that, so a host can copy the pixels and draw only the strip that came into view.
    //
    // What may lie in the area besides the moved content:
    //   - clips and transforms around the scroller that are rectangles and translations (a rounded clip costs a margin of its radius at every edge);
    //   - items painted before or after it that do not reach the area, or that are one color over all of it (a background), or whose edge stays outside it
    //     (the scroller's own border, outer shadow and rounded background);
    //   - bars along an edge of the area whose full length is covered (scroll bars of the page), which the destination then leaves out.
    // Anything else (text, images, gradients, paths, effects that read what is behind them) makes the answer no.

    // Why the last answer was no, for tests and measurements.
    internal string? LastMoveRefusal;

    // Scopes besides the scroller's own that may be listed with it, and the scratch for their indices.
    private const int MaxMoveScopes = 4096;
    private int[] _moveRoots = new int[16];

    /// <summary>
    /// Decides whether changing the scroll transform <paramref name="id"/> by (<paramref name="dx"/>, <paramref name="dy"/>) leaves a picture that is the old
    /// one moved, and gives the area where it does. Call it before the patch: it reads the list as the last frame left it.
    /// </summary>
    internal bool TryScrollMove(ItemId id, float dx, float dy, RectF viewport, out RectF destination) =>
        TryScrollMove(id, ReadOnlySpan<ItemId>.Empty, dx, dy, viewport, out destination);

    /// <summary>
    /// As above, for a scroller whose content is drawn in more than one scope: the transforms in <paramref name="also"/> carry the same scroll as
    /// <paramref name="id"/> (absolutely and relatively positioned boxes inside the scroller are painted apart from it, in the stacking context, under
    /// their own copy of the scroll transform), so everything inside them moves too.
    /// </summary>
    internal bool TryScrollMove(ItemId id, ReadOnlySpan<ItemId> also, float dx, float dy, RectF viewport, out RectF destination)
    {
        destination = RectF.Empty;
        LastMoveRefusal = "scope";
        if (also.Length > MaxMoveScopes || !float.IsFinite(dx) || !float.IsFinite(dy) || (dx == 0f && dy == 0f) || ReadsAroundRegion)
        {
            return false;
        }

        int[] roots = _moveRoots.Length >= also.Length + 1 ? _moveRoots : (_moveRoots = new int[Math.Max(also.Length + 1, _moveRoots.Length * 2)]);
        int rootCount = 0;
        for (int n = 0; n <= also.Length; n++)
        {
            int r0 = Find((n == 0 ? id : also[n - 1]).Value);
            if (r0 < 0 || _items[r0].Kind != ItemKind.PushTransform || _items[r0].Match <= r0)
            {
                return false;
            }

            roots[rootCount++] = r0;
        }

        int i = roots[0];
        Array.Sort(roots, 0, rootCount);
        int parent = _items[i].Parent;
        PushState ps = StateOf(parent);
        LastMoveRefusal = "ctm";
        if (!IsTranslation(in ps.Ctm) || ps.Has3D)
        {
            return false;
        }

        LastMoveRefusal = "clip";
        RectF c = parent < 0 ? viewport : ps.Clip;
        if (c.IsEmpty || !(c.X > -1e8f) || !(c.Y > -1e8f) || !(c.Right < 1e8f) || !(c.Bottom < 1e8f))
        {
            return false;
        }

        float radius = 0f;
        for (int n = 0; n < rootCount; n++)
        {
            int root = roots[n];
            int rparent = _items[root].Parent;
            PushState rps = StateOf(rparent);
            if (n > 0)
            {
                // The same content under another copy of the scroll: it moves alike only where nothing cuts it off differently from the first.
                LastMoveRefusal = "scope ctm";
                if (!IsTranslation(in rps.Ctm) || rps.Has3D)
                {
                    return false;
                }

                LastMoveRefusal = "scope clip";
                if (!Covers(rparent < 0 ? viewport : rps.Clip, in c))
                {
                    return false;
                }
            }

            // The ancestors: only clips to rectangles, rounded or not, and translations.
            for (int a = rparent; a >= 0; a = _items[a].Parent)
            {
                switch (_items[a].Kind)
                {
                    case ItemKind.PushClipRect:
                        break;
                    case ItemKind.PushClipRoundedRect:
                        CornerRadii r = new DisplayItem(this, a).Radii;
                        radius = Math.Max(radius, MaxRadius(r));
                        break;
                    case ItemKind.PushTransform:
                        if (!IsTranslation(new DisplayItem(this, a).Matrix))
                        {
                            LastMoveRefusal = "ancestor transform";
                            return false;
                        }

                        break;
                    default:
                        LastMoveRefusal = "ancestor " + _items[a].Kind;
                        return false;
                }
            }

            // Inside the scope: nothing that reads what is behind it.
            int rmatch = _items[root].Match;
            for (int k = root + 1; k < rmatch; k++)
            {
                ItemKind kind = _items[k].Kind;
                if (kind is ItemKind.BackdropFilter or ItemKind.PushTransform3D || (kind == ItemKind.PushGroup && new DisplayItem(this, k).Blend != BlendMode.Normal))
                {
                    LastMoveRefusal = "scope content";
                    return false;
                }
            }
        }

        LastMoveRefusal = "area";
        // Both views and the area between: where the picture can be copied.
        RectF dst = RectF.Intersect(c, new RectF(c.X + dx, c.Y + dy, c.Width, c.Height));
        float margin = radius + 0.01f;
        dst = dst.IsEmpty ? dst : dst.Inflate(-margin);
        if (dst.IsEmpty)
        {
            return false;
        }

        RectF cin = c.Inflate(-margin);
        if (cin.IsEmpty)
        {
            return false;
        }

        int nextRoot = 0;
        for (int k = 0; k < _count; k++)
        {
            // The scopes are sorted and either disjoint or nested, so one pointer follows the walk.
            while (nextRoot < rootCount && roots[nextRoot] < k)
            {
                nextRoot++;
            }

            if (nextRoot < rootCount && roots[nextRoot] == k)
            {
                k = _items[k].Match;
                continue;
            }

            ref ItemRecord r = ref _items[k];
            if (r.Kind is >= ItemKind.PushClipRect and <= ItemKind.EndTag or ItemKind.PushFilter or ItemKind.PopFilter or ItemKind.PushMask or ItemKind.PopMask or ItemKind.PushMaskLayer or ItemKind.PopMaskLayer or ItemKind.PushHostScope or ItemKind.PopHostScope)
            {
                continue;
            }

            // The pixels that are copied and the ones they are copied from.
            RectF area = RectF.Union(dst, new RectF(dst.X - dx, dst.Y - dy, dst.Width, dst.Height));
            if (r.Device.IsEmpty || !r.Device.Touches(area))
            {
                continue;
            }

            if (StaticItemKeepsLook(k, in cin))
            {
                continue;
            }

            LastMoveRefusal = "static " + r.Kind + " " + k;

            // Content that is not the same at every height is left out of the destination, as a band of the width (or height) it spans, when the move runs
            // along the other axis: a bar at the edge, an overlay in a corner.
            RectF d = r.Device;
            if (dx == 0f)
            {
                float left = d.X - dst.X, right = dst.Right - d.Right;
                dst = left >= right ? RectF.Intersect(dst, new RectF(dst.X, dst.Y, Math.Max(left, 0f), dst.Height)) : RectF.Intersect(dst, new RectF(d.Right, dst.Y, right, dst.Height));
            }
            else if (dy == 0f)
            {
                float above = d.Y - dst.Y, below = dst.Bottom - d.Bottom;
                dst = above >= below ? RectF.Intersect(dst, new RectF(dst.X, dst.Y, dst.Width, Math.Max(above, 0f))) : RectF.Intersect(dst, new RectF(dst.X, d.Bottom, dst.Width, below));
            }
            else
            {
                return false;
            }

            if (dst.IsEmpty)
            {
                return false;
            }
        }

        LastMoveRefusal = null;
        destination = dst;
        return true;
    }

    /// <summary>
    /// True when the item is drawn whole: nothing of it is cut off by the clips around it, and the transforms around it are translations. A moved copy of such an item
    /// looks like the item.
    /// </summary>
    internal bool IsDrawnWhole(int index)
    {
        ref ItemRecord r = ref _items[index];
        PushState ps = StateOf(r.Parent);
        if (!IsTranslation(in ps.Ctm) || ps.Has3D || r.Device.IsEmpty)
        {
            return false;
        }

        return Covers(in ps.Clip, Project(r.Rel, in ps));
    }

    /// <summary>
    /// Whether the picture of <paramref name="area"/> is decided by the items in <paramref name="except"/> alone: every other item that touches it paints one color
    /// over all of it (a background), so a copy of the pixels of one part of the area to another leaves those items as they are. Nothing may read what is behind it.
    /// </summary>
    /// <param name="area">The area, in root space.</param>
    /// <param name="except">The indices of the items that are moved, ascending.</param>
    internal bool AreaKeepsLookBesides(in RectF area, ReadOnlySpan<int> except)
    {
        LastMoveRefusal = "reads";
        if (ReadsAroundRegion || area.IsEmpty)
        {
            return false;
        }

        for (int k = 0; k < _count; k++)
        {
            ref ItemRecord r = ref _items[k];
            if (r.Kind is ItemKind.BackdropFilter or ItemKind.PushTransform3D or ItemKind.PushFilter or ItemKind.PushMask or ItemKind.PushMaskLayer
                || (r.Kind == ItemKind.PushGroup && new DisplayItem(this, k).Blend != BlendMode.Normal))
            {
                return false;
            }

            if (r.Kind is >= ItemKind.PushClipRect and <= ItemKind.EndTag or ItemKind.PopFilter or ItemKind.PopMask or ItemKind.PopMaskLayer or ItemKind.PushHostScope or ItemKind.PopHostScope)
            {
                continue;
            }

            if (r.Device.IsEmpty || !r.Device.Touches(area) || except.BinarySearch(k) >= 0)
            {
                continue;
            }

            if (!StaticItemKeepsLook(k, in area))
            {
                LastMoveRefusal = "static " + r.Kind + " " + k;
                return false;
            }
        }

        LastMoveRefusal = null;
        return true;
    }

    // The root-space area the content of a clip push can reach: its shape cut by the clips around it. Empty when it is clipped away entirely.
    internal RectF ClipReachOf(int index)
    {
        int state = _items[index].State;
        return state >= 0 ? _states[state].Clip : RectF.Unbounded;
    }

    private static bool IsTranslation(in Matrix3x2 m) => m.M11 == 1f && m.M22 == 1f && m.M12 == 0f && m.M21 == 0f;

    private static float MaxRadius(in CornerRadii r) =>
        Math.Max(Math.Max(Math.Max(r.TopLeftX, r.TopLeftY), Math.Max(r.TopRightX, r.TopRightY)), Math.Max(Math.Max(r.BottomRightX, r.BottomRightY), Math.Max(r.BottomLeftX, r.BottomLeftY)));

    // Whether an item outside the scroll scope that overlaps the area paints the same at any height within it: a color all over it, or an edge outside it.
    private bool StaticItemKeepsLook(int k, in RectF cin)
    {
        ref ItemRecord r = ref _items[k];
        PushState ps = StateOf(r.Parent);
        if (!IsTranslation(in ps.Ctm) || ps.Has3D)
        {
            return false;
        }

        DisplayItem it = new(this, k);
        switch (r.Kind)
        {
            case ItemKind.FillRect:
                return r.A == (int)PaintKind.Solid && Covers(r.Device, in cin);
            case ItemKind.FillRoundedRect:
                return r.A == (int)PaintKind.Solid && Covers(Inset(it.Rect, ps.Ctm, MaxRadius(it.Radii)), in cin);
            case ItemKind.Border:
                {
                    float w = Math.Max(Math.Max(it.BorderTop.Width, it.BorderRight.Width), Math.Max(it.BorderBottom.Width, it.BorderLeft.Width));
                    // The ring lies within the widest border or the largest corner of the outer edge.
                    return Covers(Inset(it.Rect, ps.Ctm, Math.Max(w, MaxRadius(it.Radii))), in cin);
                }

            case ItemKind.BoxShadow:
                return !it.ShadowInset && Covers(Inset(it.Rect, ps.Ctm, MaxRadius(it.Radii)), in cin);
            default:
                return false;
        }
    }

    private static bool Covers(in RectF outer, in RectF inner) =>
        !outer.IsEmpty && outer.X <= inner.X && outer.Y <= inner.Y && outer.Right >= inner.Right && outer.Bottom >= inner.Bottom;

    private static RectF Inset(RectF local, in Matrix3x2 ctm, float amount) =>
        local.IsEmpty ? RectF.Empty : new RectF(local.X + ctm.M31, local.Y + ctm.M32, local.Width, local.Height).Inflate(-amount);
}
