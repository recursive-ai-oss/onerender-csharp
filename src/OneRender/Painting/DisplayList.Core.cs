using System.Numerics;

namespace OneRender.Painting;

public sealed partial class DisplayList
{
    private const ulong HashSeed = 0x6f72646cUL;

    internal string? StringAt(int oneBased) => oneBased <= 0 ? null : _strings[oneBased - 1];

    // The pictures of the SvgImage items: of each, rec.E entries from rec.D.
    private const int NoPicture = int.MinValue;
    private int[] _handles = new int[4];
    private int _handleCount;

    internal ImageHandle? SvgImageAt(int k) => _handles[k] == NoPicture ? null : new ImageHandle(_handles[k]);

    // Whether the item at i shows a picture of the host's: an image, or an inline svg that names one.
    internal bool NamesImage(int i) => _items[i].Kind == ItemKind.Image || (_items[i].Kind == ItemKind.SvgImage && _items[i].E > 0)
        || FilterPictures(i, null, 0);

    internal static ImageHandle? PictureOf(float high, float low)
    {
        int value = ((int)high << 16) | (int)low;
        return value == NoPicture ? null : new ImageHandle(value);
    }

    // Whether a url step of the filter chain at i carries a picture entry (the one of handle wanted when that is given); into takes the
    // handles.
    private bool FilterPictures(int i, List<int>? into, int wanted, bool any = true)
    {
        if (_items[i].Kind is not (ItemKind.PushFilter or ItemKind.BackdropFilter))
        {
            return false;
        }

        var item = new DisplayItem(this, i);
        bool found = false;
        for (int op = 0; op < item.FilterOpCount; op++)
        {
            int count = item.GetFilterImageCount(op);
            for (int k = 0; k < count; k++)
            {
                if (item.GetFilterImage(op, k) is { } handle && (any || handle.Value == wanted))
                {
                    found = true;
                    into?.Add(handle.Value);
                }
            }
        }

        return found;
    }

    private bool Draws(int i, int image)
    {
        ref ItemRecord r = ref _items[i];
        return r.Kind == ItemKind.Image ? r.A == image
            : r.Kind == ItemKind.SvgImage ? r.E > 0 && _handles.AsSpan(r.D, r.E).Contains(image)
            : FilterPictures(i, null, image, any: false);
    }

    // ---------------------------------------------------------------- adding items

    private static bool IsPush(ItemKind k) =>
        k is ItemKind.PushClipRect or ItemKind.PushClipRoundedRect or ItemKind.PushClipPath or ItemKind.PushTransform or ItemKind.PushGroup or ItemKind.BeginTag
            or ItemKind.PushTransform3D or ItemKind.PushFilter or ItemKind.PushMask or ItemKind.PushMaskLayer or ItemKind.PushHostScope;

    private static bool IsPop(ItemKind k) =>
        k is ItemKind.PopClip or ItemKind.PopTransform or ItemKind.PopGroup or ItemKind.EndTag
            or ItemKind.PopFilter or ItemKind.PopMask or ItemKind.PopMaskLayer or ItemKind.PopHostScope;

    private static int FamilyOf(ItemKind push) => push switch
    {
        ItemKind.PushClipRect or ItemKind.PushClipRoundedRect or ItemKind.PushClipPath => 0,
        ItemKind.PushTransform or ItemKind.PushTransform3D => 1,
        ItemKind.PushGroup => 2,
        ItemKind.PushFilter => 4,
        ItemKind.PushMask => 5,
        ItemKind.PushMaskLayer => 6,
        ItemKind.PushHostScope => 7,
        _ => 3,
    };

    private void Begin(ItemKind kind, ItemId id, in RectF local, int flags, int numReserve)
    {
        if (!id.IsValid)
        {
            throw new DisplayListException("Item id 0 is reserved.");
        }

        if (_ow >= 0)
        {
            BeginStaged(kind, id, in local, flags, numReserve);
            return;
        }

        if (IdSalt != 0)
        {
            // A nested document's ids are mixed with its frame's salt; the rare clash with another id steps to the next free one.
            id = new ItemId(id.Value ^ IdSalt);
            while (Find(id.Value) >= 0)
            {
                id = new ItemId(id.Value + (1UL << 32));
            }

            if (!id.IsValid)
            {
                id = new ItemId(1UL << 32);
            }
        }

        if (_count >= DisplayListLimits.MaxItems)
        {
            throw new DisplayListLimitException("A list holds at most " + DisplayListLimits.MaxItems + " items.");
        }

        if (IsPush(kind) && _depth >= DisplayListLimits.MaxNestingDepth)
        {
            throw new DisplayListLimitException("Clips, transforms, groups and tags nest at most " + DisplayListLimits.MaxNestingDepth + " deep.");
        }

        if (Find(id.Value) >= 0)
        {
            if (!RemapClashes)
            {
                throw new DisplayListException("Item id " + id.Value + " is used twice in one list.");
            }

            id = Unclashed(id);
        }

        ReadsAroundRegion |= kind is ItemKind.PushTransform3D or ItemKind.BackdropFilter;
        _spreads |= kind is ItemKind.PushFilter or ItemKind.BackdropFilter;
        _items.Grow(_count + 1);
        Grow(ref _num, _numCount + numReserve);
        Insert(id.Value, _count);
        _hash = Mix(HashSeed, (ulong)kind);
        _items[_count] = new ItemRecord
        {
            Kind = kind,
            Flags = flags,
            Id = id.Value,
            Local = local,
            Num = _numCount,
            Parent = _top,
            Match = -1,
            State = -1,
        };
        _count++;
    }

    // The state around the root of the list.
    private static readonly PushState RootState = new() { Ctm = Matrix3x2.Identity, Clip = RectF.Unbounded, Ctx = 0x726f6f74UL, Outer = Matrix4x4.Identity };

    // A reference, since a state is over a hundred bytes and most callers read a field or two of it.
    private ref readonly PushState StateOf(int pushIndex) => ref pushIndex < 0 ? ref RootState : ref _states[_items[pushIndex].State];

    private void Finish(int idx)
    {
        ref ItemRecord rec = ref _items[idx];
        rec.ContentHash = _hash;
        rec.NumN = _numCount - rec.Num;
        ref readonly PushState st = ref StateOf(rec.Parent);
        rec.CtxHash = st.Ctx;
        SetBounds(ref rec, in st);
        if (_ow >= 0)
        {
            CommitStaged(idx, false);
        }
    }

    private void FinishPush(int idx)
    {
        ref ItemRecord rec = ref _items[idx];
        rec.ContentHash = _hash;
        rec.NumN = _numCount - rec.Num;
        ref readonly PushState parent = ref StateOf(rec.Parent);
        rec.CtxHash = parent.Ctx;
        if (_ow >= 0)
        {
            rec.State = _owSlot >= 0 ? _items[_owSlot].State : -1;
            PushState s = ComputePush(idx, parent);
            if (_owSlot >= 0)
            {
                _states[rec.State] = s;
            }

            CommitStaged(idx, true);
            return;
        }

        _states.Grow(_stateCount + 1);
        rec.State = _stateCount;
        _states[_stateCount++] = ComputePush(idx, parent);
        _top = idx;
        _depth++;
    }

    private PushState ComputePush(int idx, in PushState parent)
    {
        ref ItemRecord rec = ref _items[idx];
        PushState s = parent;
        switch (rec.Kind)
        {
            case ItemKind.PushClipRect:
            case ItemKind.PushClipRoundedRect:
            case ItemKind.PushClipPath:
                s.Clip = RectF.Intersect(parent.Clip, Project(rec.Local.Transform(parent.Ctm), in parent));
                s.Ctx = Mix(parent.Ctx, rec.ContentHash);
                break;
            case ItemKind.PushTransform:
                {
                    int n = rec.Num;
                    Matrix3x2 m = new(_num[n], _num[n + 1], _num[n + 2], _num[n + 3], _num[n + 4], _num[n + 5]);
                    s.Ctm = m * parent.Ctm;
                    s.Ctx = Mix(parent.Ctx, rec.ContentHash);
                    break;
                }

            case ItemKind.PushGroup:
            case ItemKind.PushMask:
            case ItemKind.PushMaskLayer:
            case ItemKind.PushHostScope:
                s.Ctx = Mix(parent.Ctx, rec.ContentHash);
                break;
            case ItemKind.PushFilter:
                {
                    // Blur and shadow spread ink beyond the items, so the clips outside the filter are widened by the same amount.
                    float outset = _num[rec.Num];
                    s.Expand = parent.Expand + outset;
                    s.Clip = Inflate(parent.Clip, outset);
                    s.Ctx = Mix(parent.Ctx, rec.ContentHash);
                    break;
                }

            case ItemKind.PushTransform3D:
                {
                    int n = rec.Num;
                    var m = new Matrix4x4(_num[n], _num[n + 1], _num[n + 2], _num[n + 3], _num[n + 4], _num[n + 5], _num[n + 6], _num[n + 7], _num[n + 8], _num[n + 9], _num[n + 10], _num[n + 11], _num[n + 12], _num[n + 13], _num[n + 14], _num[n + 15]);
                    var c = new Matrix4x4(parent.Ctm.M11, parent.Ctm.M12, 0, 0, parent.Ctm.M21, parent.Ctm.M22, 0, 0, 0, 0, 1, 0, parent.Ctm.M31, parent.Ctm.M32, 0, 1);
                    s.Outer = m * c * parent.Outer;
                    s.Has3D = true;
                    s.Ctm = Matrix3x2.Identity;
                    s.Ctx = Mix(parent.Ctx, rec.ContentHash);
                    break;
                }
            default:
                // Tags carry meaning, not pixels: they leave the context hash alone so that changing one never causes damage.
                break;
        }

        return s;
    }

    internal int TopIndex => _top;

    internal bool TopIsTag => _top >= 0 && _items[_top].Kind == ItemKind.BeginTag;

    private void Pop(ItemKind popKind, ItemKind pushKind)
    {
        if (_ow >= 0)
        {
            PopStaged(popKind, pushKind);
            return;
        }

        // Tags carry no pixels and nest only for the sake of structure, so closing any other scope first closes the tags opened inside
        // it: a painter that opens a tag lazily, when content needs it, never has to track which scope it is in.
        if (popKind != ItemKind.EndTag)
        {
            // A pop that will be refused leaves the list as it was: look past the tags before closing any of them.
            int scope = _top;
            while (scope >= 0 && _items[scope].Kind == ItemKind.BeginTag)
            {
                scope = _items[scope].Parent;
            }

            if (scope < 0 || FamilyOf(_items[scope].Kind) != FamilyOf(pushKind))
            {
                throw new DisplayListException(popKind + " does not match the innermost open push.");
            }

            while (_top >= 0 && _items[_top].Kind == ItemKind.BeginTag)
            {
                Pop(ItemKind.EndTag, ItemKind.BeginTag);
            }
        }

        int family = FamilyOf(pushKind);
        int top = _top;
        if (top < 0 || FamilyOf(_items[top].Kind) != family)
        {
            throw new DisplayListException(popKind + " does not match the innermost open push.");
        }

        if (_count >= DisplayListLimits.MaxItems)
        {
            throw new DisplayListLimitException("A list holds at most " + DisplayListLimits.MaxItems + " items.");
        }

        _items.Grow(_count + 1);
        int parent = _items[top].Parent;
        ref readonly PushState ps = ref StateOf(parent);
        _items[_count] = new ItemRecord
        {
            Kind = popKind,
            ContentHash = Mix(HashSeed, (ulong)popKind),
            CtxHash = ps.Ctx,
            Num = _numCount,
            Parent = parent,
            Match = top,
            State = -1,
        };
        _items[top].Match = _count;
        _count++;
        _top = parent;
        _depth--;
    }

    // ---------------------------------------------------------------- in-place rewriting
    //
    // A painter that knows which part of the list is stale can write the same items again over their old slots: the item sequence
    // (kinds, ids, nesting) must come out the same, only payloads and hashes may change. New items are built at the tail as usual (so
    // every Draw/Push method works unchanged) and are then moved into the slot of the item they replace; the damage of each moved
    // item is collected on the way. Payload tables (numbers, glyphs, text, paths) only grow while rewriting; a full rebuild
    // (Clear) reclaims the space. A mismatch marks the rewrite failed and the caller paints the whole list again.

    private int _ow = -1;
    private int _owEnd;
    private int _owSlot;
    private bool _owFail;
    private int _owSavedTop;
    private int _owStart;
    private bool _owKeep;
    private bool _owKeepBad;
    private int _owBaseTop;
    private int _owBaseDepth;
    private int _owSavedDepth;
    private DamageRegion? _owDamage;
    private int[] _owRewalk = new int[16];
    private int _owRewalkCount;

    /// <summary>Payload entries (numbers, glyphs, text, paths, gradients, states) in use; a rewriting caller compares it with the size of the last full build to decide when to rebuild.</summary>
    internal long PayloadSize => (long)_numCount + _glyphCount + _textCount + _coordCount + _stopCount + _stateCount + _gradientCount + _stringCount + _verbCount + _pathCount + _handleCount;

    /// <summary>Makes room for rewriting to append twice what the list holds, so rewriting does not allocate until a full rebuild is due.</summary>
    internal void ReserveHeadroom()
    {
        _items.Grow(_count + 8);
        Grow(ref _num, (2 * _numCount) + 256);
        Grow(ref _glyphIds, (2 * _glyphCount) + 256);
        Grow(ref _glyphX, (2 * _glyphCount) + 256);
        Grow(ref _glyphY, (2 * _glyphCount) + 256);
        Grow(ref _glyphClusters, (2 * _glyphCount) + 256);
        Grow(ref _text, (2 * _textCount) + 256);
        Grow(ref _verbs, (2 * _verbCount) + 256);
        Grow(ref _coords, (2 * _coordCount) + 256);
        Grow(ref _paths, (2 * _pathCount) + 64);
        Grow(ref _gradients, (2 * _gradientCount) + 8);
        Grow(ref _stops, (2 * _stopCount) + 64);
        Grow(ref _strings, (2 * _stringCount) + 16);
        Grow(ref _handles, (2 * _handleCount) + 4);
    }

    /// <summary>True when a rewrite since the flag was last cleared changed an image item (its handle or where it is drawn). The host's image visibility report depends only on those.</summary>
    internal bool ImagesRewritten { get; set; }

    // The end (exclusive) of the scope the push at `push` opens; -1 when it is not a closed push.
    internal int EndOfScope(int push) => IsPush(_items[push].Kind) && _items[push].Match > push ? _items[push].Match + 1 : -1;

    /// <summary>How much of each payload array is in use, to give back what items dropped again had taken.</summary>
    internal readonly record struct PayloadMark(int Num, int Glyphs, int Text, int Coords, int Stops, int States, int Gradients, int Strings, int Verbs, int Paths, int Handles);

    internal RectF DeviceBoundsOf(int i) => _items[i].Device;

    internal PayloadMark MarkPayload() => new(_numCount, _glyphCount, _textCount, _coordCount, _stopCount, _stateCount, _gradientCount, _stringCount, _verbCount, _pathCount, _handleCount);

    /// <summary>
    /// When the items built since <paramref name="newFirst"/> draw what the retired range from <paramref name="start"/> to <paramref name="end"/> draws,
    /// drops them, gives the range their ids and returns true.
    /// </summary>
    internal bool TryKeepRange(int start, int end, int newFirst, in PayloadMark mark)
    {
        int count = end - start;
        if (_count - newFirst != count)
        {
            return false;
        }

        for (int i = 0; i < count; i++)
        {
            if (!IsSameItem(ref _items[start + i], ref _items[newFirst + i]))
            {
                return false;
            }
        }

        for (int i = 0; i < count; i++)
        {
            _items[start + i].Id = _items[newFirst + i].Id;
        }

        _count = newFirst;
        (_numCount, _glyphCount, _textCount, _coordCount, _stopCount, _stateCount, _gradientCount, _stringCount, _verbCount, _pathCount, _handleCount) = mark;
        RebuildIdIndex();
        return true;
    }

    /// <summary>Drops the items built at the tail past <paramref name="count"/> by a rewrite that gave up.</summary>
    internal void TruncateTo(int count)
    {
        if (_count > count)
        {
            _count = count;
        }
    }

    /// <summary>True while a rewrite is open.</summary>
    internal bool Rewriting => _ow >= 0;

    /// <summary>Starts rewriting the items <paramref name="start"/> to <paramref name="start"/> + <paramref name="count"/> - 1.</summary>
    internal void BeginRewrite(int start, int count, DamageRegion damage, bool keepMismatches = false)
    {
        _owKeep = keepMismatches;
        _owKeepBad = false;
        _owSavedTop = _top;
        _owSavedDepth = _depth;
        _owFail = start < 0 || count < 0 || start + count > _count;
        _owStart = start;
        if (count > 0 && !_owFail)
        {
            _top = _items[start].Parent;
        }
        else if (count == 0 && !_owFail)
        {
            // Nothing stands there yet: items built for the range take the parent an item at that index has.
            _top = start == 0 ? -1 : IsPush(_items[start - 1].Kind) ? start - 1 : _items[start - 1].Parent;
            int depth = 0;
            for (int q = _top; q >= 0; q = _items[q].Parent)
            {
                depth++;
            }

            _depth = depth;
        }

        _owBaseTop = _top;
        _owBaseDepth = _depth;
        _ow = start;
        _owEnd = start + count;
        _owSlot = -1;
        _owDamage = damage;
        _owRewalkCount = 0;
    }

    /// <summary>Ends a rewrite. True when the items came out in the same kinds, ids and nesting and filled the range exactly.</summary>
    internal bool EndRewrite()
    {
        bool ok = !_owFail && _ow == _owEnd && _count >= 0;
        _ow = -1;
        _top = _owSavedTop;
        _depth = _owSavedDepth;
        if (ok)
        {
            for (int k = 0; k < _owRewalkCount; k++)
            {
                RewalkDamage(_owRewalk[k], _owDamage!);
            }
        }

        _owRewalkCount = 0;
        return ok;
    }

    /// <summary>
    /// Ends a rewrite whose items may have come out in another number than the range held. The items that matched their old slots stay; when more came out,
    /// the rest were built at the tail since <paramref name="tail"/> and are moved in after them; when fewer, the old items left over are removed.
    /// </summary>
    /// <param name="tail">The list's count when the rewrite began.</param>
    /// <param name="damage">Receives the damage of the items that moved in or out.</param>
    /// <param name="spliced">True when the list changed length or order (the <c>Splice</c> properties then describe how indices moved).</param>
    /// <param name="newCount">The number of items the range holds now.</param>
    /// <returns>True when the range is up to date (<see cref="SpliceDelta"/> says whether the list changed length); false when the nesting of the items did not come out as it was.</returns>
    internal bool EndRewriteSplicing(int tail, DamageRegion damage, out bool spliced, out int newCount)
    {
        spliced = false;
        int start = _owStart, oldEnd = _owEnd;
        newCount = oldEnd - start;
        bool balanced = _top == _owBaseTop && _depth == _owBaseDepth && !_owKeepBad;
        if (!balanced || _ow < start || _ow > oldEnd || start < 0)
        {
            EndRewrite();
            return false;
        }

        if (!_owFail && _ow == oldEnd)
        {
            return EndRewrite();
        }

        // The range is replaced from the first slot that did not match.
        int from = _ow;
        int newFirst = _owFail ? tail : _count;
        int rewalks = _owRewalkCount;
        _ow = -1;
        _top = _owSavedTop;
        _depth = _owSavedDepth;
        for (int k = 0; k < rewalks; k++)
        {
            RewalkDamage(_owRewalk[k], damage);
        }

        _owRewalkCount = 0;
        ReplaceRange(from, oldEnd, newFirst, damage);
        newCount = oldEnd - start + SpliceDelta;
        spliced = true;
        return true;
    }

    // ---------------------------------------------------------------- replacing a range with a different number of items
    //
    // A painter that knows which stretch of the list is stale and paints the stretch again can get another number of items (a text area that gained a
    // line, an IME underline, a longer selection). The new items are built at the tail as usual, with the parent the old stretch had, and are then moved
    // over the old ones; the items after the stretch move by the difference. Nothing is allocated once the list has warmed up.

    private PagedArray<ItemRecord, Blocks256> _spliceTmp = new(0);
    private int _stageSavedTop;
    private int _stageSavedDepth;
    private int _stageBaseTop;
    private int _stageBaseDepth;

    /// <summary>Where the last <see cref="ReplaceRange"/> began, the old end it replaced and where its new items had been built, to map item indices from before it to after.</summary>
    internal int SpliceStart { get; private set; } = -1;

    internal int SpliceOldEnd { get; private set; }

    internal int SpliceNewFirst { get; private set; }

    internal int SpliceDelta { get; private set; }

    /// <summary>Maps the index of an item before the last <see cref="ReplaceRange"/> to its index after it; -1 for an item the range replaced.</summary>
    internal int MapIndex(int j)
    {
        if (j < SpliceStart)
        {
            return j;
        }

        if (j < SpliceOldEnd)
        {
            return -1;
        }

        return j < SpliceNewFirst ? j + SpliceDelta : j - SpliceNewFirst + SpliceStart;
    }

    /// <summary>Like <see cref="MapIndex"/> for the exclusive end of a range of items: an end equal to the start of the replaced range stays, one equal to its old end moves with what follows.</summary>
    internal int MapIndexEnd(int j)
    {
        if (j <= SpliceStart)
        {
            return j;
        }

        if (j < SpliceOldEnd)
        {
            return SpliceStart;
        }

        return j <= SpliceNewFirst ? j + SpliceDelta : j - SpliceNewFirst + SpliceStart;
    }

    /// <summary>Drops the items built since <paramref name="newFirst"/> and returns to the state before <see cref="BeginStage"/>.</summary>
    internal void AbortStage(int newFirst)
    {
        // The items built since were entered in the index of ids, which must not name slots past the end of the list.
        _count = newFirst;
        _top = _stageSavedTop;
        _depth = _stageSavedDepth;
        RebuildIdIndex();
    }

    private void RebuildIdIndex()
    {
        Array.Clear(_table);
        for (int i = 0; i < _count; i++)
        {
            if (_items[i].Id != 0)
            {
                Insert(_items[i].Id, i);
            }
        }
    }

    /// <summary>Gives up the ids of the items from <paramref name="start"/> to <paramref name="end"/>, which a stretch built next replaces, so the new ones may carry the same ids.</summary>
    internal void RetireRange(int start, int end)
    {
        for (int i = start; i < end; i++)
        {
            _items[i].Id = 0;
        }
    }

    /// <summary>Starts building items that will stand at index <paramref name="at"/>: they get the parent an item there would have.</summary>
    internal void BeginStage(int at)
    {
        _stageSavedTop = _top;
        _stageSavedDepth = _depth;
        _top = at == 0 ? -1 : IsPush(_items[at - 1].Kind) ? at - 1 : _items[at - 1].Parent;
        int depth = 0;
        for (int p = _top; p >= 0; p = _items[p].Parent)
        {
            depth++;
        }

        _depth = depth;
        _stageBaseTop = _top;
        _stageBaseDepth = depth;
    }

    /// <summary>Ends <see cref="BeginStage"/>; false when the staged items left a push open or closed one they did not open.</summary>
    internal bool EndStage()
    {
        bool ok = _depth == _stageBaseDepth && _top == _stageBaseTop;
        _top = _stageSavedTop;
        _depth = _stageSavedDepth;
        return ok;
    }

    private static bool IsSameItem(ref ItemRecord o, ref ItemRecord n) =>
        o.Kind == n.Kind && o.ContentHash == n.ContentHash && o.CtxHash == n.CtxHash && o.Device == n.Device;

    /// <summary>
    /// Replaces the items from <paramref name="start"/> to <paramref name="oldEnd"/> (exclusive) by the ones built at the tail since <paramref name="newFirst"/>.
    /// The damage of the old and the new items is added to <paramref name="damage"/>.
    /// </summary>
    internal void ReplaceRange(int start, int oldEnd, int newFirst, DamageRegion damage)
    {
        int newCount = _count - newFirst;
        int oldCount = oldEnd - start;
        int mid = newFirst - oldEnd;
        int d = newCount - oldCount;
        // An item that comes out as the one it replaces (same place in the range, same content, context and bounds) draws the same pixels: no damage.
        int same = Math.Min(oldCount, newCount);
        for (int i = 0; i < oldCount; i++)
        {
            if (i < same && IsSameItem(ref _items[start + i], ref _items[newFirst + i]))
            {
                continue;
            }

            damage.Add(_items[start + i].Device);
        }

        for (int i = 0; i < newCount; i++)
        {
            if (i < same && IsSameItem(ref _items[start + i], ref _items[newFirst + i]))
            {
                continue;
            }

            damage.Add(_items[newFirst + i].Device);
        }

        _spliceTmp.Grow(newCount);
        _items.CopyTo(newFirst, in _spliceTmp, 0, newCount);
        _items.CopyTo(oldEnd, in _items, start + newCount, mid);
        _spliceTmp.CopyTo(0, in _items, start, newCount);
        SpliceStart = start;
        SpliceOldEnd = oldEnd;
        SpliceNewFirst = newFirst;
        SpliceDelta = d;
        _count = newFirst + d;
        for (int i = 0; i < _count; i++)
        {
            ref ItemRecord r = ref _items[i];
            if (r.Parent >= start)
            {
                r.Parent = MapIndex(r.Parent);
            }

            if (r.Match >= start)
            {
                r.Match = MapIndex(r.Match);
            }
        }

        // The index of items by id.
        RebuildIdIndex();
    }

    private void BeginStaged(ItemKind kind, ItemId id, in RectF local, int flags, int numReserve)
    {
        ReadsAroundRegion |= kind is ItemKind.PushTransform3D or ItemKind.BackdropFilter;
        _spreads |= kind is ItemKind.PushFilter or ItemKind.BackdropFilter;
        _items.Grow(_count + 1);
        Grow(ref _num, _numCount + numReserve);
        int slot = -1;
        if (!_owFail && _ow < _owEnd)
        {
            ref ItemRecord o = ref _items[_ow];
            if (o.Id == id.Value && o.Kind == kind && o.Parent == _top)
            {
                slot = _ow++;
            }
        }

        if (slot < 0)
        {
            _owFail = true;
        }

        _owSlot = slot;
        _hash = Mix(HashSeed, (ulong)kind);
        _items[_count] = new ItemRecord
        {
            Kind = kind,
            Flags = flags,
            Id = id.Value,
            Local = local,
            Num = _numCount,
            Parent = _top,
            Match = -1,
            State = -1,
        };
        _count++;
    }

    // Moves the item built at the tail into the slot it replaces and records what changed.
    private void CommitStaged(int idx, bool push)
    {
        int slot = _owSlot;
        if (slot < 0 && _owKeep)
        {
            // The item stays at the tail, where the caller moves the tail in over the old items that did not match. A scope that opens
            // there is not followed through.
            _owKeepBad |= push;
            return;
        }

        if (slot >= 0 && !_owFail)
        {
            ref ItemRecord o = ref _items[slot];
            ref ItemRecord n = ref _items[idx];
            bool changed = o.ContentHash != n.ContentHash || o.CtxHash != n.CtxHash || o.Device != n.Device;
            if (changed)
            {
                if (n.Kind == ItemKind.Image || (n.Kind == ItemKind.SvgImage && (n.E > 0 || o.E > 0)))
                {
                    ImagesRewritten = true;
                }

                _owDamage!.Add(o.Device);
                _owDamage.Add(n.Device);
                if (push)
                {
                    if (_owRewalkCount == _owRewalk.Length)
                    {
                        Array.Resize(ref _owRewalk, _owRewalk.Length * 2);
                    }

                    _owRewalk[_owRewalkCount++] = slot;
                }
            }

            n.Match = o.Match;
            n.State = o.State;
            ReusePayload(ref o, ref n);
            o = n;
            if (push)
            {
                _top = slot;
                _depth++;
            }
        }

        _count--;
    }

    // The new item's payload sits at the tails of the tables. When it has the size of the old item's, it goes over the old payload and
    // the tails shrink back, so a rewrite that changes values but not sizes does not grow the list.
    private void ReusePayload(ref ItemRecord o, ref ItemRecord n)
    {
        if (n.NumN == o.NumN && n.Num + n.NumN == _numCount)
        {
            Array.Copy(_num, n.Num, _num, o.Num, n.NumN);
            _numCount = n.Num;
            n.Num = o.Num;
        }

        if (n.Kind == ItemKind.SvgImage && n.E > 0 && n.E == o.E && n.D + n.E == _handleCount)
        {
            Array.Copy(_handles, n.D, _handles, o.D, n.E);
            _handleCount = n.D;
            n.D = o.D;
        }

        if (n.Kind == ItemKind.GlyphRun && n.C == o.C && n.E == o.E && n.B + n.C == _glyphCount && n.D + n.E == _textCount)
        {
            Array.Copy(_glyphIds, n.B, _glyphIds, o.B, n.C);
            Array.Copy(_glyphX, n.B, _glyphX, o.B, n.C);
            Array.Copy(_glyphY, n.B, _glyphY, o.B, n.C);
            Array.Copy(_glyphClusters, n.B, _glyphClusters, o.B, n.C);
            Array.Copy(_text, n.D, _text, o.D, n.E);
            _glyphCount = n.B;
            _textCount = n.D;
            n.B = o.B;
            n.D = o.D;
        }
    }

    private void PopStaged(ItemKind popKind, ItemKind pushKind)
    {
        int top = _top;
        if (_owFail || _ow >= _owEnd || top < 0 || FamilyOf(_items[top].Kind) != FamilyOf(pushKind))
        {
            _owFail = true;
            _owKeepBad |= _owKeep;
            return;
        }

        ref ItemRecord o = ref _items[_ow];
        if (o.Kind != popKind || o.Match != top)
        {
            _owFail = true;
            _owKeepBad |= _owKeep;
            return;
        }

        int parent = _items[top].Parent;
        o.CtxHash = StateOf(parent).Ctx;
        _ow++;
        _top = parent;
        _depth--;
    }

    // Recomputes the state of a push whose payload changed and everything inside it, adding what moved to the damage.
    private void RewalkDamage(int push, DamageRegion damage)
    {
        int end = _items[push].Match;
        _states[_items[push].State] = ComputePush(push, StateOf(_items[push].Parent));
        for (int j = push + 1; j < end; j++)
        {
            ref ItemRecord rec = ref _items[j];
            ref readonly PushState ps = ref StateOf(rec.Parent);
            ulong oldCtx = rec.CtxHash;
            RectF oldDevice = rec.Device;
            rec.CtxHash = ps.Ctx;
            if (IsPush(rec.Kind))
            {
                _states[rec.State] = ComputePush(j, ps);
            }
            else if (!IsPop(rec.Kind))
            {
                SetBounds(ref rec, in ps);
                if (oldCtx != rec.CtxHash || oldDevice != rec.Device)
                {
                    damage.Add(oldDevice);
                    damage.Add(rec.Device);
                }
            }
        }
    }

    // ---------------------------------------------------------------- id table

    private static int Slot(ulong id) => (int)((id * 0x9E3779B97F4A7C15UL) >> 33);

    private int Find(ulong id)
    {
        if (id == 0)
        {
            return -1;
        }

        int mask = _table.Length - 1;
        int h = Slot(id) & mask;
        while (true)
        {
            int v = _table[h];
            if (v == 0)
            {
                return -1;
            }

            if (_items[v - 1].Id == id)
            {
                return v - 1;
            }

            h = (h + 1) & mask;
        }
    }

    private void Insert(ulong id, int index)
    {
        if ((index + 1) * 2 > _table.Length)
        {
            int size = _table.Length;
            while (size < (index + 2) * 2)
            {
                size *= 2;
            }

            _table = new int[size];
            for (int i = 0; i < index; i++)
            {
                if (_items[i].Id != 0)
                {
                    Place(_items[i].Id, i);
                }
            }
        }

        Place(id, index);
    }

    private void Place(ulong id, int index)
    {
        int mask = _table.Length - 1;
        int h = Slot(id) & mask;
        while (_table[h] != 0)
        {
            h = (h + 1) & mask;
        }

        _table[h] = index + 1;
    }

    // ---------------------------------------------------------------- patching

    /// <summary>
    /// Replaces the matrix of a <see cref="ItemKind.PushTransform"/> in place, without rebuilding the list. Items inside the
    /// transform get new root bounds, and the old and new areas are added to <paramref name="damage"/>. Allocates nothing.
    /// </summary>
    /// <param name="id">The id of the transform item.</param>
    /// <param name="matrix">The new matrix.</param>
    /// <param name="damage">Receives the damaged areas; may be null.</param>
    /// <exception cref="ArgumentException">The list has no such item, or it is not a transform, or it is not closed yet.</exception>
    public void PatchTransform(ItemId id, in Matrix3x2 matrix, DamageRegion? damage = null)
    {
        CheckMatrix(matrix);
        int i = FindClosed(id, ItemKind.PushTransform);
        AddRange(i, damage);
        int n = _items[i].Num;
        _num[n] = matrix.M11;
        _num[n + 1] = matrix.M12;
        _num[n + 2] = matrix.M21;
        _num[n + 3] = matrix.M22;
        _num[n + 4] = matrix.M31;
        _num[n + 5] = matrix.M32;
        _items[i].ContentHash = TransformHash(matrix);
        Rewalk(i);
        AddRange(i, damage);
    }

    /// <summary>
    /// Replaces the opacity of a <see cref="ItemKind.PushGroup"/> in place. The group's items keep their bounds; they are added to
    /// <paramref name="damage"/> because their pixels change. Allocates nothing.
    /// </summary>
    /// <param name="id">The id of the group item.</param>
    /// <param name="opacity">The new opacity, 0 to 1.</param>
    /// <param name="damage">Receives the damaged areas; may be null.</param>
    /// <exception cref="ArgumentException">The list has no such item, or it is not a group, or it is not closed yet.</exception>
    public void PatchOpacity(ItemId id, float opacity, DamageRegion? damage = null)
    {
        CheckOpacity(opacity);
        int i = FindClosed(id, ItemKind.PushGroup);
        AddRange(i, damage);
        int n = _items[i].Num;
        _num[n] = opacity;
        ulong h = Mix(HashSeed, (ulong)ItemKind.PushGroup);
        h = Mix(h, Bits(opacity));
        h = Mix(h, (ulong)_items[i].A);
        _items[i].ContentHash = h;
        Rewalk(i);
        AddRange(i, damage);
    }

    // The content hash of a transform item that holds this matrix.
    private static ulong TransformHash(in Matrix3x2 m)
    {
        ulong h = Mix(Mix(Mix(HashSeed, (ulong)ItemKind.PushTransform), Bits(m.M11)), Bits(m.M12));
        return Mix(Mix(Mix(Mix(h, Bits(m.M21)), Bits(m.M22)), Bits(m.M31)), Bits(m.M32));
    }

    private int FindClosed(ItemId id, ItemKind kind)
    {
        int i = Find(id.Value);
        if (i < 0 || _items[i].Kind != kind)
        {
            throw new ArgumentException("The list has no " + kind + " item with that id.", nameof(id));
        }

        if (_items[i].Match < 0)
        {
            throw new ArgumentException("The item is still open; close it before patching.", nameof(id));
        }

        return i;
    }

    private void AddRange(int push, DamageRegion? damage)
    {
        if (damage is null)
        {
            return;
        }

        int end = _items[push].Match;
        for (int j = push + 1; j < end; j++)
        {
            damage.Add(_items[j].Device);
        }
    }

    // Recomputes the context state of a push and of everything inside it after its payload changed.
    private void Rewalk(int push)
    {
        int end = _items[push].Match;
        _states[_items[push].State] = ComputePush(push, StateOf(_items[push].Parent));
        for (int j = push + 1; j < end; j++)
        {
            ref ItemRecord rec = ref _items[j];
            ref readonly PushState ps = ref StateOf(rec.Parent);
            rec.CtxHash = ps.Ctx;
            if (IsPush(rec.Kind))
            {
                _states[rec.State] = ComputePush(j, ps);
            }
            else if (!IsPop(rec.Kind))
            {
                SetBounds(ref rec, in ps);
            }
        }
    }

    // ---------------------------------------------------------------- damage

    /// <summary>
    /// Adds to <paramref name="damage"/> the area where <paramref name="next"/> differs from <paramref name="previous"/>.
    /// Items are matched by id. A changed item (different content, or a different enclosing transform, clip or group) adds its old
    /// and new root bounds; an added item adds its bounds; a removed item adds its old bounds; an item that kept its content but
    /// moved earlier in paint order relative to other kept items adds both bounds, because what it overlaps changed.
    /// Allocates nothing once both lists have been used at this size.
    /// </summary>
    /// <param name="previous">The version the viewer currently shows.</param>
    /// <param name="next">The new version.</param>
    /// <param name="damage">Receives the changed areas in root space (CSS pixels).</param>
    public static void ComputeDamage(DisplayList previous, DisplayList next, DamageRegion damage)
    {
        ArgumentNullException.ThrowIfNull(previous);
        ArgumentNullException.ThrowIfNull(next);
        ArgumentNullException.ThrowIfNull(damage);
        Grow(ref previous._seen, previous._count);
        Array.Clear(previous._seen, 0, previous._count);
        int maxOld = -1;
        DamageRegion into = next._spreads ? SpreadScratch : damage;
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
                into.Add(n.Device);
                continue;
            }

            previous._seen[j] = 1;
            ref ItemRecord p = ref previous._items[j];
            bool same = p.Kind == n.Kind && p.ContentHash == n.ContentHash && p.CtxHash == n.CtxHash && p.Device == n.Device;
            bool inOrder = j > maxOld;
            if (inOrder)
            {
                maxOld = j;
            }

            if (!same || !inOrder)
            {
                into.Add(p.Device);
                into.Add(n.Device);
            }
        }

        for (int j = 0; j < previous._count; j++)
        {
            if (previous._seen[j] == 0 && previous._items[j].Id != 0)
            {
                into.Add(previous._items[j].Device);
            }
        }

        if (into != damage)
        {
            next.SpreadDamage(into);
            damage.Add(into);
        }
    }
}

/// <summary>
/// Two display lists used in turn: the one on screen and the one being built. <see cref="Begin"/> hands out the cleared back
/// list, <see cref="Commit"/> diffs it against the front list, swaps them and collects the damage. Everything is pooled, so once
/// both lists have grown to the frame's size a rebuild allocates nothing.
/// </summary>
public sealed class RetainedDisplayList
{
    private DisplayList _front = new();
    private DisplayList _back = new();
    private bool _building;

    /// <summary>The committed list. Empty before the first <see cref="Commit"/>.</summary>
    public DisplayList Current => _front;

    // How many lists were committed: tells whether someone else painted into this one.
    internal int Commits { get; private set; }

    /// <summary>
    /// Everything that changed since <see cref="ClearDamage"/> was last called: the diffs of commits and the effect of patches.
    /// The first commit damages the whole list.
    /// </summary>
    public DamageRegion Damage { get; } = new();

    /// <summary>Clears the back list and returns it for the painter to fill.</summary>
    /// <returns>An empty list. Fill it, then call <see cref="Commit"/>.</returns>
    /// <exception cref="InvalidOperationException">The previous list was never committed.</exception>
    public DisplayList Begin()
    {
        if (_building)
        {
            throw new InvalidOperationException("Commit the list from the previous Begin first.");
        }

        _back.Clear();
        _building = true;
        return _back;
    }

    /// <summary>Validates the list from <see cref="Begin"/>, adds its difference from the current list to <see cref="Damage"/>, and makes it current.</summary>
    /// <exception cref="InvalidOperationException">No list was begun.</exception>
    /// <exception cref="DisplayListException">The list has unclosed pushes.</exception>
    public void Commit()
    {
        if (!_building)
        {
            throw new InvalidOperationException("Call Begin first.");
        }

        _back.Validate();
        DisplayList.ComputeDamage(_front, _back, Damage);
        (_front, _back) = (_back, _front);
        _building = false;
        Commits++;
    }

    // After a patch wrote its damage item by item.
    internal void SpreadDamage() => _front.Spread(Damage);

    /// <summary>Forgets the accumulated damage once the viewer has redrawn it.</summary>
    public void ClearDamage() => Damage.Clear();

    /// <summary>
    /// Frees the list that the next frame is built into, which holds the frame before the current one. The next <see cref="Begin"/> builds
    /// into a new list that grows to the frame's size again; the damage it reports is the same. Does nothing between <see cref="Begin"/> and
    /// <see cref="Commit"/>. Call it on the thread that paints.
    /// </summary>
    public void TrimMemory()
    {
        if (!_building)
        {
            _back = new DisplayList();
        }
    }

    /// <summary>Patches a transform of the current list in place and records the damage; see <see cref="DisplayList.PatchTransform"/>.</summary>
    /// <param name="id">The id of the transform item.</param>
    /// <param name="matrix">The new matrix.</param>
    public void PatchTransform(ItemId id, in Matrix3x2 matrix)
    {
        _front.PatchTransform(id, matrix, Damage);
        SpreadDamage();
    }

    /// <summary>Patches a group opacity of the current list in place and records the damage; see <see cref="DisplayList.PatchOpacity"/>.</summary>
    /// <param name="id">The id of the group item.</param>
    /// <param name="opacity">The new opacity, 0 to 1.</param>
    public void PatchOpacity(ItemId id, float opacity)
    {
        _front.PatchOpacity(id, opacity, Damage);
        SpreadDamage();
    }

    /// <summary>
    /// Tells the list that the host replaced the pixels behind an image handle and kept their size. Every item of the current list that
    /// draws the handle (plain, tiled, the pieces of a nine-slice) adds its bounds to <see cref="Damage"/>. Nothing is laid out or painted
    /// again, no item changes, and the call allocates nothing; the cost is one pass over the items.
    /// </summary>
    /// <param name="image">The handle whose pixels changed.</param>
    /// <returns>The number of items that draw the handle; 0 means nothing needs redrawing.</returns>
    public int InvalidateImage(ImageHandle image) => _front.InvalidateImage(image, Damage);
}
