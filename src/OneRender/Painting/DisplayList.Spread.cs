using OneRender.Style;

namespace OneRender.Painting;

// Pixels that change in one place can change others: a filter carries what is under it past its own bounds (Filter Effects 1 §5: blur and
// drop shadow), and a backdrop filter makes its whole box from what lies behind it (Filter Effects 2 §2). Damage found item by item is widened here.
public sealed partial class DisplayList
{
    // Whether the list holds anything of that kind: without it, damage is left exactly as it is.
    private bool _spreads;

    // Areas collected apart, so that damage already widened is not widened again by the next call.
    private DamageRegion? _spreadScratch;

    private DamageRegion SpreadScratch
    {
        get
        {
            _spreadScratch ??= new DamageRegion();
            _spreadScratch.Clear();
            return _spreadScratch;
        }
    }

    internal void Spread(DamageRegion damage) => SpreadDamage(damage);

    // What changed since another list, widened.
    internal void DamageSince(DisplayList previous, DamageRegion damage)
    {
        DamageRegion into = _spreads ? SpreadScratch : damage;
        ComputeDamage(previous, this, into);
        if (into != damage)
        {
            SpreadDamage(into);
            damage.Add(into);
        }
    }

    // Adds to the damage every other area whose pixels follow from it. Items are read in paint order, so what one effect adds is seen by those
    // painted after it and around it. With <paramref name="shown"/> the boxes are those under the host's own matrices, and clips are not applied.
    private void SpreadDamage(DamageRegion damage, Shown[]? shown = null)
    {
        if (!_spreads || damage.IsEmpty || damage.MoveCount != 0)
        {
            return;
        }

        Span<RectF> was = stackalloc RectF[DisplayListLimits.MaxDamageRects];
        for (int i = 0; i < _count; i++)
        {
            ref ItemRecord r = ref _items[i];
            if (r.Kind == ItemKind.BackdropFilter)
            {
                RectF box = shown is null ? r.Device : shown[i].Device;
                if (Meets(damage, box))
                {
                    Widen(damage, box);
                }

                continue;
            }

            if (r.Kind != ItemKind.PopFilter)
            {
                continue;
            }

            int push = r.Match;
            ref ItemRecord filter = ref _items[push];
            RectF content = RectF.Empty;
            for (int j = push + 1; j < i; j++)
            {
                if (!IsPush(_items[j].Kind) && !IsPop(_items[j].Kind))
                {
                    RectF d = shown is null ? _items[j].Device : shown[j].Device;
                    content = content.IsEmpty ? d : d.IsEmpty ? content : RectF.Union(content, d);
                }
            }

            PushState outside = StateOf(filter.Parent);
            float reach = _num[filter.Num] > 0f ? _num[filter.Num] + 1f : 0f;
            RectF region = FilterRegionOf(filter.Num, in outside);
            if (!region.IsEmpty)
            {
                // An SVG filter may move what it reads anywhere in its region.
                if (Meets(damage, content) || Meets(damage, region))
                {
                    Widen(damage, shown is null ? RectF.Intersect(Inflate(region, outside.Expand), outside.Clip) : region);
                }
            }

            if (reach == 0f)
            {
                continue;
            }

            int count = 0;
            for (int k = 0; k < damage.Count; k++)
            {
                was[count++] = damage[k];
            }

            for (int k = 0; k < count; k++)
            {
                if (!RectF.Intersect(was[k], content).IsEmpty)
                {
                    RectF wide = Inflate(was[k], reach);
                    Widen(damage, shown is null ? RectF.Intersect(wide, outside.Clip) : wide);
                }
            }
        }
    }

    // Where the SVG filter references of a chain may draw, in root space; empty when it has none.
    private RectF FilterRegionOf(int num, in PushState outside)
    {
        int ops = (int)_num[num + 1];
        int trailer = num + 2 + (ops * FilterStride);
        RectF all = RectF.Empty;
        for (int k = 0; k < ops; k++)
        {
            if ((FilterOpKind)_num[num + 2 + (k * FilterStride)] != FilterOpKind.Url)
            {
                continue;
            }

            var local = new RectF(_num[trailer], _num[trailer + 1], _num[trailer + 2], _num[trailer + 3]);
            trailer += UrlTrailer;
            RectF root = Project(local.Transform(outside.Ctm), in outside);
            all = all.IsEmpty ? root : RectF.Union(all, root);
        }

        return all;
    }

    private static bool Meets(DamageRegion damage, in RectF box)
    {
        for (int k = 0; k < damage.Count; k++)
        {
            if (!RectF.Intersect(damage[k], box).IsEmpty)
            {
                return true;
            }
        }

        return false;
    }

    private static void Widen(DamageRegion damage, in RectF rect)
    {
        for (int k = 0; k < damage.Count; k++)
        {
            RectF d = damage[k];
            if (rect.X >= d.X && rect.Y >= d.Y && rect.Right <= d.Right && rect.Bottom <= d.Bottom)
            {
                return;
            }
        }

        damage.Add(rect);
    }
}
