namespace OneRender.Painting;

public sealed partial class DisplayList
{
    // ---------------------------------------------------------------- moving items without painting them again
    //
    // A layout that moved a block of the page along the block axis (the boxes after a field that grew a line) leaves every item of that block as it was,
    // only somewhere else. Translating the items gives the list a paint of the new layout would write, bit for bit: the numbers, the bounds and the hashes
    // are those the builders produce for the moved rectangle, so a later in-place rewrite or a damage comparison finds nothing different from a fresh list.
    // Only kinds whose payload is plain rectangles and glyph origins are moved; anything else (paths, gradients, tiled images, transforms, effects) makes
    // the caller paint the part again.

    /// <summary>True when every item in the range can be moved by <see cref="TranslateRange"/>.</summary>
    internal bool CanTranslate(int start, int count, bool scrollTransforms = false)
    {
        if (start < 0 || count < 0 || start + count > _count)
        {
            return false;
        }

        for (int i = start; i < start + count; i++)
        {
            ref ItemRecord r = ref _items[i];
            switch (r.Kind)
            {
                case ItemKind.FillRect:
                case ItemKind.FillRoundedRect:
                    if (r.A != (int)PaintKind.Solid)
                    {
                        return false;
                    }

                    break;
                case ItemKind.Image:
                    if ((r.Flags & FlagTiled) != 0)
                    {
                        return false;
                    }

                    break;
                case ItemKind.Border:
                case ItemKind.BoxShadow:
                case ItemKind.GlyphRun:
                case ItemKind.PushClipRect:
                case ItemKind.PushClipRoundedRect:
                case ItemKind.PopClip:
                    break;
                case ItemKind.PushTransform:
                case ItemKind.PopTransform:
                    // Only the translation a scroll container applies to its content (or a bar thumb's travel along its track) is the same wherever the container
                    // stands; any other transform holds the position of what it moves.
                    if (!scrollTransforms)
                    {
                        return false;
                    }

                    break;
                default:
                    return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Moves the items <paramref name="start"/> to <paramref name="start"/> + <paramref name="count"/> - 1 by (<paramref name="dx"/>, <paramref name="dy"/>), writing
    /// the numbers, bounds, context hashes and content hashes the builders would write for the moved items, and adds the old and new bounds of every item that
    /// came out different to <paramref name="damage"/>. The range must pass <see cref="CanTranslate"/>; pushes in it move before the items they hold, which are
    /// then bounded against the moved push (items of other ranges inside such a push are moved by their own call, in list order).
    /// </summary>
    internal void TranslateRange(int start, int count, float dx, float dy, DamageRegion damage, bool scrollTransforms = false)
    {
        for (int i = start; i < start + count; i++)
        {
            ref ItemRecord r = ref _items[i];
            if (r.Kind is ItemKind.PopClip or ItemKind.PopTransform)
            {
                continue;
            }

            RectF oldDevice = r.Device;
            ulong oldCtx = r.CtxHash;
            ulong oldContent = r.ContentHash;
            int n = r.Num;
            _hash = Mix(HashSeed, (ulong)r.Kind);
            switch (r.Kind)
            {
                case ItemKind.FillRect:
                    Move(n, dx, dy);
                    HashNums(n, 4);
                    H((ulong)r.A);
                    HashNums(n + 4, 4);
                    break;
                case ItemKind.FillRoundedRect:
                    Move(n, dx, dy);
                    HashNums(n, 12);
                    H((ulong)r.A);
                    HashNums(n + 12, 4);
                    break;
                case ItemKind.Border:
                    Move(n, dx, dy);
                    HashNums(n, 32);
                    H((ulong)(uint)r.A);
                    break;
                case ItemKind.BoxShadow:
                    Move(n, dx, dy);
                    HashNums(n, 20);
                    H((r.Flags & FlagInset) != 0 ? 1UL : 0UL);
                    break;
                case ItemKind.Image:
                    // The source rectangle is in the image's pixels and stays; the destination moves.
                    Move(n + 4, dx, dy);
                    HashNums(n, 8);
                    H((ulong)(uint)r.A);
                    H((ulong)r.Flags);
                    break;
                case ItemKind.PushClipRect:
                    Move(n, dx, dy);
                    HashNums(n, 4);
                    break;
                case ItemKind.PushClipRoundedRect:
                    Move(n, dx, dy);
                    HashNums(n, 12);
                    break;
                case ItemKind.GlyphRun:
                    MoveGlyphRun(ref r, dx, dy);
                    break;
                case ItemKind.PushTransform:
                    // The matrix stays; what it holds is recomputed against the moved clip around it below.
                    _hash = oldContent;
                    break;
            }

            r.ContentHash = _hash;
            if (r.Kind != ItemKind.GlyphRun && r.Kind != ItemKind.PushTransform && !(r.Kind == ItemKind.BoxShadow && r.Local.IsEmpty))
            {
                r.Local = new RectF(r.Local.X + dx, r.Local.Y + dy, r.Local.Width, r.Local.Height);
            }

            ref readonly PushState ps = ref StateOf(r.Parent);
            r.CtxHash = ps.Ctx;
            if (IsPush(r.Kind))
            {
                _states[r.State] = ComputePush(i, ps);
            }
            else
            {
                SetBounds(ref r, in ps);
            }

            if (oldDevice != r.Device || oldCtx != r.CtxHash || oldContent != r.ContentHash)
            {
                damage.Add(oldDevice);
                damage.Add(r.Device);
            }
        }
    }

    private void Move(int n, float dx, float dy)
    {
        _num[n] += dx;
        _num[n + 1] += dy;
    }

    private void HashNums(int from, int count)
    {
        for (int k = 0; k < count; k++)
        {
            H(Bits(_num[from + k]));
        }
    }

    // The run's origin moves; its bounds are those of the builder for the new origin, and the hash is the builder's chain over the same fields.
    private void MoveGlyphRun(ref ItemRecord r, float dx, float dy)
    {
        int n = r.Num;
        Move(n, dx, dy);
        float ox = _num[n], oy = _num[n + 1], size = _num[n + 2], blur = _num[n + 7];
        bool bold = (r.Flags & FlagSyntheticBold) != 0;
        var ids = new ReadOnlySpan<int>(_glyphIds, r.B, r.C);
        var xs = new ReadOnlySpan<float>(_glyphX, r.B, r.C);
        var ys = new ReadOnlySpan<float>(_glyphY, r.B, r.C);
        RectF bounds = GlyphBounds(_faces[r.A], size, ox, oy, ids, xs, ys);
        if (blur > 0f)
        {
            bounds = bounds.Inflate((1.5f * blur) + 1f);
        }

        if (bold)
        {
            bounds = bounds.Inflate(size / 24f);
        }

        r.Local = bounds;
        HashNums(n, 8);
        H(Bits(blur));
        H(_faceHashes[r.A]);
        H((r.Flags & FlagRtl) != 0 ? 1UL : 0UL);
        if (bold)
        {
            H(0x5B01DUL);
        }

        H((ulong)r.C);
        var clusters = new ReadOnlySpan<int>(_glyphClusters, r.B, r.C);
        ulong hash = _hash;
        for (int i = 0; i < ids.Length; i++)
        {
            ulong a = ((ulong)(uint)ids[i] << 32) | (uint)clusters[i];
            ulong b = (Bits(xs[i]) << 32) | Bits(ys[i]);
            hash = Mix(hash, (a * 0x9E3779B97F4A7C15UL) ^ System.Numerics.BitOperations.RotateLeft(b * 0xC2B2AE3D27D4EB4FUL, 29));
        }

        _hash = hash;
        var text = new ReadOnlySpan<char>(_text, r.D, r.E);
        H((ulong)text.Length);
        int t = 0;
        ulong th = _hash;
        for (; t + 4 <= text.Length; t += 4)
        {
            th = Mix(th, text[t] | ((ulong)text[t + 1] << 16) | ((ulong)text[t + 2] << 32) | ((ulong)text[t + 3] << 48));
        }

        for (; t < text.Length; t++)
        {
            th = Mix(th, text[t]);
        }

        _hash = th;
    }
}
