using OneRender.Layout;
using OneRender.Style;
using OneRender.Tree;

namespace OneRender.Painting;

// A block of plain flow (an editing host, a paragraph) that came out of layout with other fragments than it had, say because it gained a line, is painted again
// without painting the page. Its items are not one range of the list: its box and the blocks inside it paint with the backgrounds of the stacking context, its
// text and inline boxes with the foreground. Each of the two stretches is a run of the fragments' own spans in tree order, so each is replaced by the items
// painted for the fragments the block has now. The boxes above it that changed size are painted again over their own items, and the siblings after it
// that moved are shifted (Painter.Shift.cs), so the work is the size of the block and of what it moved.
public sealed partial class Painter
{
    private readonly int[] _rgStart = new int[2], _rgEnd = new int[2], _rgSum = new int[2];
    private int[] _rsMark = new int[64];
    private int _rsStamp;
    private int _rsRoot = -1;

    /// <summary>How many repaints replaced the items of one reshaped block of plain flow (a diagnostic for tests and benchmarks).</summary>
    internal int ReshapedPaints { get; private set; }

    // 0: the stretch of the backgrounds (CSS2 Appendix E step 4), 1: the foreground (step 7), -1: the fragment holds no items. A fragment the layout removed no
    // longer has a kind, so what it was is read from how the last paint classified it.
    private int StretchOf(int f, bool old)
    {
        if (old)
        {
            if ((_flags[f] & FlagIsText) != 0)
            {
                return 1;
            }

            long phase = _phaseOf[f] >> 40;
            return phase == 4 ? 0 : phase == 3 ? 1 : -1;
        }

        FragmentKind kind = (FragmentKind)_tree.KindOf(f);
        if (kind == FragmentKind.Text)
        {
            return (_flags[f] & FlagIsText) != 0 ? 1 : -1;
        }

        if (kind != FragmentKind.Box)
        {
            return -1;
        }

        return (_phaseOf[f] >> 40) == 4 ? 0 : 1;
    }

    /// <summary>Which fragments hold item <paramref name="item"/> in their span or outline (a diagnostic for tests).</summary>
    internal string DebugOwnerOf(int item)
    {
        var sb = new System.Text.StringBuilder();
        for (int f = 0; f < _n; f++)
        {
            if (_spanStart[f] >= 0 && item >= _spanStart[f] && item < _spanStart[f] + _spanCount[f])
            {
                sb.Append("span of ").Append(f).Append(" kind ").Append(_lastTree!.KindOf(f)).Append(" jflags ").Append(_jflags[f]).Append("; ");
            }

            if (_olStart[f] >= 0 && item >= _olStart[f] && item < _olStart[f] + _olCount[f])
            {
                sb.Append("outline of ").Append(f).Append(" kind ").Append(_lastTree!.KindOf(f)).Append(" absY ").Append(_absY[f]).Append(" bb ").Append(_lastTree.BorderBoxOf(f)).Append("; ");
            }
        }

        return sb.ToString();
    }

    private bool InsideFragmentQuiet(int f, int root)
    {
        for (int a = f, guard = 0; a >= 0 && guard < 4096; a = _tree.ParentOf(a), guard++)
        {
            if (a == root)
            {
                return true;
            }
        }

        return false;
    }

    // A box an edit removed (the paragraph merged into the one before it) has no fragments left to paint.
    private bool LeftTheBoxTree(int box)
    {
        int top = box;
        for (int guard = 0; _boxes.ParentOf(top) >= 0 && guard < 100000; guard++)
        {
            top = _boxes.ParentOf(top);
        }

        return top != 0;
    }

    private bool InsideBoxQuiet(int box, int root)
    {
        for (int a = box, guard = 0; a >= 0 && guard < 4096; a = _boxes.ParentOf(a), guard++)
        {
            if (a == root)
            {
                return true;
            }
        }

        return false;
    }

    // The next fragment in tree order inside the subtree of root, or -1.
    private int NextWithin(int f, int root)
    {
        int c = _tree.FirstChildOf(f);
        if (c >= 0)
        {
            return c;
        }

        while (f != root && f >= 0)
        {
            int next = _tree.NextSiblingOf(f);
            if (next >= 0)
            {
                return next;
            }

            f = _tree.ParentOf(f);
        }

        return -1;
    }

    // Whether an old fragment's items take part in a stretch; adds them to it.
    private bool TakeOld(int f)
    {
        // A ring is painted outside the fragment's span, so a box whose only items are its ring has an empty span but still leaves the ring in the list.
        if ((_jflags[f] & JOutline) != 0 && f != _rsRoot)
        {
            return Decline(1303);
        }

        if (_spanStart[f] < 0 || _spanCount[f] <= 0)
        {
            return true;
        }

        if ((_flags[f] & (FlagAtomic | FlagScroller | FlagSticky | FlagAnchor)) != 0 || (_jflags[f] & (JUnpatchable | JSpecial | JBelow | JDecoration | (f == _rsRoot ? 0 : JOutline))) != 0
            || _contentLater[f] || _bordersLater[f] || _hid[f] != 0 || (_phaseOf[f] >> 40) is 1 or 2)
        {
            return Decline(1301);
        }

        int s = StretchOf(f, true);
        if (s < 0)
        {
            return Decline(1302);
        }

        _rgStart[s] = Math.Min(_rgStart[s], _spanStart[f]);
        _rgEnd[s] = Math.Max(_rgEnd[s], _spanStart[f] + _spanCount[f]);
        _rgSum[s] += _spanCount[f];
        return true;
    }

    private bool RepaintReshaped(RetainedDisplayList retained, in PaintOptions options, LayoutDelta delta, int r)
    {
        DamageRegion damage = retained.Damage;
        BoxTree boxes = _boxes;
        int rBox = _tree.BoxOf(r);
        if (r == 0 || r == _skipBackground || rBox < 0 || (_phaseOf[r] >> 40) != 4 || (_jflags[r] & (JUnpatchable | JSpecial | JBelow | JDecoration)) != 0
            || _hid[r] != 0 || (_flags[r] & (FlagScroller | FlagSticky | FlagAnchor)) != 0 || _contentLater[r] || _bordersLater[r]
            || _tree.HasGapRules || _tree.HasTableBorders || boxes.Styled.Styles.HasVertical || _edit is not null || options.Editing is not null || _journalEditView is not null)
        {
            return Decline(1310);
        }

        if (_n < _tree.Count || boxes.TouchedOverflow && !boxes.TouchedOverflowOnlyByRegeneration)
        {
            return Decline(1311);
        }

        for (int t = 0; t < boxes.TouchedCount; t++)
        {
            // A box above the block that changed its own style is painted over its own items like the rest of what changed above.
            if (!InsideBoxQuiet(boxes.TouchedAt(t), rBox) && !InsideBoxQuiet(rBox, boxes.TouchedAt(t)) && !LeftTheBoxTree(boxes.TouchedAt(t)))
            {
                return Decline(1312);
            }
        }

        for (int g = 0; g < boxes.RegeneratedCount; g++)
        {
            if (!InsideBoxQuiet(boxes.RegeneratedAt(g), rBox) && !LeftTheBoxTree(boxes.RegeneratedAt(g)))
            {
                return Decline(1313);
            }
        }

        if ((options.Spelling?.Count ?? 0) > 0 || _journalSpell is not null)
        {
            return Decline(1314);
        }

        ResolveSpelling(in options);

        // What the editing view touched before and touches now has to lie in the block: the rest of the page is not painted again.
        ResolveHostEditing(in options);
        if (_hostEdit is not null || _jsRange || _jhCaretFragment >= 0 || _jhSegCount > 0 || _jhEmptyBox >= 0 || _jhCompBox >= 0)
        {
            if (!HostEditingInside(r, rBox))
            {
                return Decline(1315);
            }
        }

        // Boxes above that changed size or overflow, the viewport's range and the siblings that moved.
        if (!PatchViewportState(retained))
        {
            return Decline(1316);
        }

        if (delta.ShiftCount > 0 && !ShiftItems(delta, damage))
        {
            _shiftBroken = true;
            return Decline(1317);
        }

        // Where the items of the block stood before.
        if (_rsMark.Length < _n)
        {
            _rsMark = new int[Math.Max(_n, _rsMark.Length * 2)];
            _rsStamp = 0;
        }

        if (++_rsStamp == int.MaxValue)
        {
            Array.Clear(_rsMark);
            _rsStamp = 1;
        }

        _rsRoot = r;
        for (int k = 0; k < delta.AddedCount; k++)
        {
            _rsMark[delta.AddedAt(k)] = _rsStamp;
        }

        for (int s = 0; s < 2; s++)
        {
            _rgStart[s] = int.MaxValue;
            _rgEnd[s] = -1;
            _rgSum[s] = 0;
        }

        for (int k = 0; k < delta.RemovedCount; k++)
        {
            if (!TakeOld(delta.RemovedAt(k)))
            {
                return false;
            }
        }

        for (int f = r; f >= 0; f = NextWithin(f, r))
        {
            if (_rsMark[f] != _rsStamp && !TakeOld(f))
            {
                return false;
            }
        }

        if (_rgSum[0] > 0 && _rgSum[1] > 0 && _rgEnd[0] > _rgStart[1])
        {
            return Decline(1319);
        }

        for (int s = 0; s < 2; s++)
        {
            if (_rgSum[s] > 0 && _rgEnd[s] - _rgStart[s] != _rgSum[s])
            {
                // Something else stands between the block's own items: the stretch is not one run.
                return Decline(1320 + s);
            }
        }

        for (int k = 0; k < _tree.DeadCount; k++)
        {
            int dead = _tree.DeadAt(k);
            _spanStart[dead] = -1;
            _spanCount[dead] = 0;
        }

        // The block and what it holds are classified again, numbered in tree order as the full walk does.
        if (!Reclassify(r))
        {
            return Decline(1330);
        }

        // The change may have added boxes since the last full paint sized this.
        if (_boxOrdinal.Length < _boxes.Count)
        {
            Array.Resize(ref _boxOrdinal, Math.Max(_boxes.Count, _boxOrdinal.Length * 2));
        }

        for (int q = _tree.FirstChildOf(r); q >= 0; q = NextWithin(q, r))
        {
            if (_tree.BoxOf(q) >= 0)
            {
                _boxOrdinal[_tree.BoxOf(q)] = 0;
            }
        }

        _listCount[r] = 0;
        _noPatch = false;
        int sortBefore = _sortCount;
        for (int q = _tree.FirstChildOf(r); q >= 0; q = NextWithin(q, r))
        {
            Visit(q);
            if (_noPatch || _sortCount != sortBefore || _hid[q] != 0 || (_flags[q] & (FlagAtomic | FlagScroller | FlagSticky | FlagAnchor)) != 0 || (_phaseOf[q] >> 40) is 1 or 2
                || (_jflags[q] & (JUnpatchable | JSpecial | JBelow | JDecoration | JOutline)) != 0 || _contentLater[q] || _bordersLater[q])
            {
                return Decline(1340);
            }

            if ((FragmentKind)_tree.KindOf(q) is not (FragmentKind.Box or FragmentKind.Line or FragmentKind.Text))
            {
                return Decline(1341);
            }
        }

        // After the block's own fragments are in place: a ring round an ancestor encloses what its descendants cover.
        if (!RewriteAbove(delta, r, retained))
        {
            return false;
        }

        bool cull = _cullOn;
        _cullOn = false;
        _elAny = false;
        try
        {
            // The foreground first: it stands after the backgrounds, so the indices of the backgrounds do not move under it.
            for (int s = 1; s >= 0; s--)
            {
                if (!ReplaceStretch(s, r, retained))
                {
                    return false;
                }
            }
        }
        finally
        {
            _cullOn = cull;
        }

        if (_noPatch || Diagnostics.Items.Count != 0 || Diagnostics.Dropped != 0)
        {
            return Decline(1350);
        }

        // The ring round the block follows its new size and what it holds.
        if ((_jflags[r] & JOutline) != 0 && !RewriteOutline(r, damage))
        {
            return Decline(1352);
        }

        // Typing keeps the caret in view by scrolling the page in the same step as the edit.
        if (PatchScrollCore(_list, damage) == CullExceeded)
        {
            return Decline(1351);
        }

        FinishRepaint(in options, false, retained);
        SnapshotHostEditing();
        ReshapedPaints++;
        return true;
    }

    private bool HostEditingInside(int r, int rBox)
    {
        if (_selRange || _jsRange)
        {
            // Which text of the block is selected depends on the whole range: the page is painted again.
            return false;
        }

        if (_jhCaretFragment >= 0 && !_tree.IsDead(_jhCaretFragment) && !InsideFragmentQuiet(_jhCaretFragment, r))
        {
            return false;
        }

        if (_hostEdit is not null && _hostCaretFragment >= 0 && !InsideFragmentQuiet(_hostCaretFragment, r))
        {
            return false;
        }

        if ((_jhEmptyBox >= 0 && !InsideBoxQuiet(_jhEmptyBox, rBox)) || (_jhCompBox >= 0 && !InsideBoxQuiet(_jhCompBox, rBox)))
        {
            return false;
        }

        for (int i = 0; i < _jhSegCount; i++)
        {
            if (!InsideBoxQuiet(_jhSegBox[i], rBox))
            {
                return false;
            }
        }

        if (_hostEdit is not null)
        {
            if ((_hostEmptyBox >= 0 && !InsideBoxQuiet(_hostEmptyBox, rBox)) || (_hostCompBox >= 0 && !InsideBoxQuiet(_hostCompBox, rBox)))
            {
                return false;
            }

            for (int i = 0; i < _hostEdit.SegmentCount; i++)
            {
                if (_hostSegBox[i] >= 0 && !InsideBoxQuiet(_hostSegBox[i], rBox))
                {
                    return false;
                }
            }
        }

        return true;
    }

    // Paints one stretch of the block again, in tree order, and puts it where the old one stood.
    private bool ReplaceStretch(int s, int r, RetainedDisplayList retained)
    {
        int u0 = _rgSum[s] > 0 ? _rgStart[s] : -1, u1 = _rgSum[s] > 0 ? _rgEnd[s] : -1;
        if (u0 >= 0)
        {
            _list.RetireRange(u0, u1);
            _list.BeginStage(u0);
        }
        else
        {
            // No items stood there: the stretch is only allowed to stay empty, since there is nowhere to say where new ones would go.
            _list.BeginStage(_list.Count);
        }

        int newFirst = _list.Count;
        for (int f = r; f >= 0; f = NextWithin(f, r))
        {
            if (StretchOf(f, false) != s)
            {
                continue;
            }

            int start = _list.Count;
            if ((FragmentKind)_tree.KindOf(f) == FragmentKind.Text)
            {
                PaintText(f);
            }
            else
            {
                PaintBoxDecoration(f);
            }

            _spanStart[f] = start;
            _spanCount[f] = _list.Count - start;
        }

        bool staged = _list.EndStage();
        if (!staged || (u0 < 0 && _list.Count != newFirst))
        {
            _list.AbortStage(newFirst);
            return Decline(1360 + s);
        }

        if (u0 < 0)
        {
            return true;
        }

        bool rows = s == 1 && SnapshotStretch(u0, u1, newFirst, retained.Damage);
        _list.ReplaceRange(u0, u1, newFirst, retained.Damage);
        MapSpansAfterReplace();
        if (rows)
        {
            // Rows bound to other text: the new items stand where the old ones did.
            TryRowMove(retained.Damage, new ReadOnlySpan<int>(_snapItems, 0, _snapNewCount));
        }

        return true;
    }

    // The boxes above the block (or the control) whose own size or overflow changed are painted again over their own items.
    private bool RewriteAbove(LayoutDelta delta, int below, RetainedDisplayList retained)
    {
        if (++_rStamp == int.MaxValue)
        {
            Array.Clear(_rMark);
            Array.Clear(_rDone);
            Array.Clear(_tbMark);
            _rStamp = 1;
        }

        _rCount = 0;
        for (int k = 0; k < delta.Count; k++)
        {
            int i = delta.IndexAt(k);
            if (InsideFragmentQuiet(i, below))
            {
                continue;
            }

            if (!InsideFragmentQuiet(below, i))
            {
                return Decline(1370);
            }

            byte flags = delta.FlagsAt(k);
            if ((i == 0 || i == _skipBackground) && PaintsNothingOfItsOwn(i) && (flags & LayoutDelta.Moved) == 0)
            {
                continue;
            }

            if (flags == LayoutDelta.OverflowOnly)
            {
                if ((_flags[i] & FlagScroller) != 0 && !RepaintScrollerBars(i, retained.Damage))
                {
                    return Decline(1376);
                }

                continue;
            }

            if ((flags & LayoutDelta.Moved) != 0)
            {
                return Decline(1371);
            }

            Mark(i);
        }

        if (!_canvasRect.Equals(CanvasRect(_vw, _vh)))
        {
            // The canvas background spans the root's border box and overflow and is painted outside any fragment's span.
            if (_canvasInRoot || _canvasCount > 1)
            {
                return Decline(1372);
            }

            if (_canvasCount == 0)
            {
                _canvasRect = CanvasRect(_vw, _vh);
            }
            else
            {
                _list.BeginRewrite(_canvasStart, 1, retained.Damage);
                PaintCanvas(_journalOptions);
                if (!_list.EndRewrite())
                {
                    return Decline(1373);
                }
            }
        }

        for (int k = 0; k < _rCount; k++)
        {
            int c = _rList[k];
            int sp = 0;
            while (c >= 0 && _rMark[c] == _rStamp && _rDone[c] != _rStamp)
            {
                _chain[sp++] = c;
                c = _tree.ParentOf(c);
            }

            while (sp > 0)
            {
                int x = _chain[--sp];
                _rDone[x] = _rStamp;
                if (!Reclassify(x))
                {
                    return Decline(1374);
                }
            }
        }

        for (int k = 0; k < _rCount; k++)
        {
            if (!Rewrite(_rList[k], retained.Damage))
            {
                return Decline(1375);
            }
        }

        return true;
    }

    // A scroll container whose own box stayed but whose content grew or shrank: its scroll range follows the content, and its bars (painted when it was left,
    // outside every fragment's span) take the new thumb length and place. The bars are painted again over their own items, the entries that drive the scroll
    // and the thumbs take the new range, and the container's own items stand as they were.
    internal static bool ScrollerBarsPatchEnabled = true;

    private bool RepaintScrollerBars(int i, DamageRegion damage)
    {
        if (!ScrollerBarsPatchEnabled)
        {
            return false;
        }

        int box = _tree.BoxOf(i);
        if (box < 0 || _scroll is null || (_jflags[i] & (JSpecial | JBelow | JDecoration)) != 0 || (_flags[i] & (FlagSticky | FlagAnchor)) != 0)
        {
            return false;
        }

        ref readonly ComputedValues v = ref _boxes.Make(box).Values;
        bool hasBars = _boxes.BarsOf(box) != 0;
        if (hasBars != (_barCount[i] > 0) || (hasBars && _barStart[i] < 0))
        {
            return false;
        }

        int entry = _scrollEntryOf[i];
        if (entry < 0 || entry >= _patchCount || _patch[entry].Kind != PatchScrollKind || _patch[entry].Box != box)
        {
            return false;
        }

        ScrollRange range = ScrollRange.Of(_tree, i, in v);
        _patch[entry].Range = range;
        if (!hasBars)
        {
            return true;
        }

        return RewriteBars(i, in v, damage);
    }

    // Paints the bars of a scroll container again over their own items; the thumbs' entries take the new ones.
    private bool RewriteBars(int i, in ComputedValues v, DamageRegion damage)
    {
        int box = _tree.BoxOf(i);
        int saved = _patchCount;
        _list.BeginRewrite(_barStart[i], _barCount[i], damage, false);
        PaintBoxScrollbars(i, in v);
        bool exact = _list.EndRewrite();
        bool ok = exact;
        for (int k = saved; k < _patchCount; k++)
        {
            int match = -1;
            for (int j = 0; j < saved && ok; j++)
            {
                if (_patch[j].Kind == PatchThumbKind && _patch[j].Box == box && _patch[j].Id == _patch[k].Id)
                {
                    match = j;
                    break;
                }
            }

            if (match < 0)
            {
                ok = false;
                break;
            }

            _patch[match] = _patch[k];
        }

        _patchCount = saved;
        return ok;
    }
}
