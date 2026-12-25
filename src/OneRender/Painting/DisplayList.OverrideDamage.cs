using System.Buffers;
using System.Numerics;

namespace OneRender.Painting;

// Damage and image invalidation for a list drawn with replaced transforms. Nothing here writes to a list, so other threads may draw it
// and compare it meanwhile; the working memory comes from a pool.
public sealed partial class DisplayList
{
    // What damage compares of an item.
    private struct Shown
    {
        public ulong Content;
        public ulong Ctx;
        public RectF Device;
        public PushState Outside; // set for a filter scope only: the state around it
    }

    // Set on a push whose state is not the recorded one.
    private const int Moved = 1 << 30;

    /// <summary>
    /// Adds to <paramref name="damage"/> the area where <paramref name="next"/> drawn with <paramref name="nextTransforms"/> differs from
    /// <paramref name="previous"/> drawn with <paramref name="previousTransforms"/>. The rectangles are the ones
    /// <see cref="ComputeDamage(DisplayList, DisplayList, DamageRegion)"/> gives after <see cref="PatchTransform"/> of a copy of each list with its
    /// matrices. Neither list is written, so other threads may draw and compare both meanwhile; painting into or patching one is excluded.
    /// Allocates nothing once the pooled working memory has grown to the lists' size. The cost is one pass over each list.
    /// </summary>
    /// <param name="previous">The version the viewer currently shows.</param>
    /// <param name="previousTransforms">Matrices in place of those of some transform items of <paramref name="previous"/>; of two for one id the later counts.</param>
    /// <param name="next">The new version.</param>
    /// <param name="nextTransforms">Matrices in place of those of some transform items of <paramref name="next"/>.</param>
    /// <param name="damage">Receives the changed areas in root space (CSS pixels); it is not cleared first.</param>
    /// <exception cref="ArgumentNullException"><paramref name="previous"/>, <paramref name="next"/> or <paramref name="damage"/> is null.</exception>
    /// <exception cref="ArgumentException">An override names no closed transform item of its list, or its matrix is out of range.</exception>
    public static void ComputeDamage(DisplayList previous, ReadOnlySpan<TransformOverride> previousTransforms, DisplayList next, ReadOnlySpan<TransformOverride> nextTransforms, DamageRegion damage)
    {
        ArgumentNullException.ThrowIfNull(previous);
        ArgumentNullException.ThrowIfNull(next);
        ArgumentNullException.ThrowIfNull(damage);
        Shown[] before = ArrayPool<Shown>.Shared.Rent(previous._count);
        Shown[] after = ArrayPool<Shown>.Shared.Rent(next._count);
        bool[] seen = ArrayPool<bool>.Shared.Rent(previous._count);
        try
        {
            previous.ShownWith(previousTransforms, before);
            next.ShownWith(nextTransforms, after);
            DamageRegion into = next._spreads ? SpreadScratch : damage;
            Array.Clear(seen, 0, previous._count);
            int maxOld = -1;
            for (int i = 0; i < next._count; i++)
            {
                ref ItemRecord n = ref next._items[i];
                if (n.Id == 0)
                {
                    continue;
                }

                int j = previous.Find(n.Id);
                if (j < 0)
                {
                    into.Add(after[i].Device);
                    continue;
                }

                seen[j] = true;
                bool same = previous._items[j].Kind == n.Kind && before[j].Content == after[i].Content && before[j].Ctx == after[i].Ctx && before[j].Device == after[i].Device;
                bool inOrder = j > maxOld;
                if (inOrder)
                {
                    maxOld = j;
                }

                if (!same || !inOrder)
                {
                    into.Add(before[j].Device);
                    into.Add(after[i].Device);
                }
            }

            for (int j = 0; j < previous._count; j++)
            {
                if (!seen[j] && previous._items[j].Id != 0)
                {
                    into.Add(before[j].Device);
                }
            }

            if (into != damage)
            {
                next.SpreadDamage(into, after);
                damage.Add(into);
            }
        }
        finally
        {
            ArrayPool<Shown>.Shared.Return(before);
            ArrayPool<Shown>.Shared.Return(after);
            ArrayPool<bool>.Shared.Return(seen);
        }
    }

    /// <summary>
    /// <see cref="InvalidateImage(ImageHandle, DamageRegion)"/> for a list drawn with other matrices for some of its transforms: adds where
    /// every item that draws <paramref name="image"/> then shows. The list is not written, so other threads may draw it meanwhile.
    /// </summary>
    /// <param name="image">The handle whose pixels changed.</param>
    /// <param name="transforms">Matrices in place of those of some transform items; of two for one id the later counts.</param>
    /// <param name="damage">Receives the areas; a null region only counts.</param>
    /// <returns>The number of items that draw the handle.</returns>
    /// <exception cref="ArgumentException">An override names no closed transform item of the list, or its matrix is out of range.</exception>
    public int InvalidateImage(ImageHandle image, ReadOnlySpan<TransformOverride> transforms, DamageRegion? damage)
    {
        Shown[] shown = ArrayPool<Shown>.Shared.Rent(_count);
        try
        {
            ShownWith(transforms, shown);
            DamageRegion? into = damage is not null && _spreads ? SpreadScratch : damage;
            int found = 0;
            for (int i = 0; i < _count; i++)
            {
                if (_items[i].Kind == ItemKind.Image && _items[i].A == image.Value)
                {
                    into?.Add(shown[i].Device);
                    found++;
                }
            }

            if (damage is not null && into != damage)
            {
                SpreadDamage(into!, shown);
                damage.Add(into!);
            }

            return found;
        }
        finally
        {
            ArrayPool<Shown>.Shared.Return(shown);
        }
    }

    // Fills in what each item would hold had the transforms been patched: Rewalk, into a copy.
    private void ShownWith(ReadOnlySpan<TransformOverride> transforms, Shown[] shown)
    {
        for (int i = 0; i < _count; i++)
        {
            ref ItemRecord rec = ref _items[i];
            shown[i] = new Shown { Content = rec.ContentHash, Ctx = rec.CtxHash, Device = rec.Device };
            if (rec.Kind == ItemKind.PushFilter)
            {
                shown[i].Outside = StateOf(rec.Parent);
            }

        }

        if (transforms.IsEmpty)
        {
            return;
        }

        int[] mark = ArrayPool<int>.Shared.Rent(_count);
        PushState[] states = ArrayPool<PushState>.Shared.Rent(_stateCount);
        try
        {
            Array.Clear(mark, 0, _count);
            for (int k = 0; k < transforms.Length; k++)
            {
                mark[FindOverride(in transforms[k])] = k + 1;
            }

            for (int i = 0; i < _count; i++)
            {
                ref ItemRecord rec = ref _items[i];
                bool under = rec.Parent >= 0 && (mark[rec.Parent] & Moved) != 0;
                int replaced = mark[i];
                if (!under && replaced == 0)
                {
                    continue;
                }

                PushState parent = under ? states[_items[rec.Parent].State] : StateOf(rec.Parent);
                shown[i].Ctx = parent.Ctx;
                if (replaced != 0)
                {
                    Matrix3x2 matrix = transforms[replaced - 1].Matrix;
                    ulong content = TransformHash(matrix);
                    PushState own = parent;
                    own.Ctm = matrix * parent.Ctm;
                    own.Ctx = Mix(parent.Ctx, content);
                    states[rec.State] = own;
                    shown[i].Content = content;
                    mark[i] |= Moved;
                }
                else if (IsPush(rec.Kind))
                {
                    states[rec.State] = ComputePush(i, parent);
                    mark[i] = Moved;
                    if (rec.Kind == ItemKind.PushFilter)
                    {
                        shown[i].Outside = parent;
                    }
                }
                else if (!IsPop(rec.Kind))
                {
                    ItemRecord copy = rec;
                    SetBounds(ref copy, in parent);
                    shown[i].Device = copy.Device;
                }
            }
        }
        finally
        {
            ArrayPool<int>.Shared.Return(mark);
            ArrayPool<PushState>.Shared.Return(states);
        }
    }
}
