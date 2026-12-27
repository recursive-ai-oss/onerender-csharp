using OneRender.Forms;
using OneRender.Layout;
using OneRender.Tree;

namespace OneRender.Painting;

// A text field or text area that painted differently in ways that change how many items it has (a line more, an IME underline, spelling marks, a selection of
// many lines) is painted again as a unit and its range of the retained list replaced by the new items. Everything else stands as painted: the items outside
// the range keep their order, and only their indices move. The work is the size of the control, not the page.
public sealed partial class Painter
{
    private int[] _unitEnd = new int[64];

    /// <summary>How many repaints replaced the items of one control (a diagnostic for tests and benchmarks).</summary>
    internal int UnitRepaints { get; private set; }

    private bool SameOptionsForUnit(in PaintOptions o, bool hostEditing = false) =>
        o.ViewportWidth == _journalOptions.ViewportWidth && o.ViewportHeight == _journalOptions.ViewportHeight
        && ReferenceEquals(o.Scroll, _journalOptions.Scroll) && ReferenceEquals(o.Images, _journalOptions.Images)
        && ReferenceEquals(o.Fonts, _journalOptions.Fonts) && o.DevicePixelRatio == _journalOptions.DevicePixelRatio && o.FormTheme == _journalOptions.FormTheme
        && !o.Tags && (hostEditing || (o.HostEditing is null && _journalOptions.HostEditing is null)) && string.Equals(o.BaseUrl, _journalOptions.BaseUrl, StringComparison.Ordinal);

    /// <summary>
    /// Brings the retained list up to date when everything that changed lies inside one text control (the one laid out again with other fragments, or the
    /// one named by the editing view) by painting that control again over its old items. The damage of the old and new items is added to
    /// <see cref="RetainedDisplayList.Damage"/>.
    /// </summary>
    /// <returns>False, with the list as it was or with the painter's record of it dropped, when something else may differ; the caller paints in full.</returns>
    internal bool TryRepaintUnit(FragmentTree fragments, RetainedDisplayList retained, in PaintOptions options, LayoutDelta? delta, bool layoutRan)
    {
        if (_has3D || _scrollingPerspective || !(_journalValid || _journalRecoverable) || !ReferenceEquals(_journalTree, fragments) || !ReferenceEquals(_journalRetained, retained) || Observer is not null
            || fragments.Count != _journalCount || fragments.Version != _journalVersion + (layoutRan ? 1 : 0))
        {
            return false;
        }

        bool reshaped = layoutRan && delta is not null && delta.ReshapeRoot >= 0;
        // A block of plain flow that was reshaped may be an editing host, whose caret and selection come from the host's view.
        bool plain = reshaped && delta!.ReshapeRoot < _n && !fragments.IsDead(delta.ReshapeRoot) && (_flags[delta.ReshapeRoot] & (FlagAtomic | FlagClips | FlagStackingContext)) == 0;
        if (!SameOptionsForUnit(in options, plain))
        {
            return false;
        }

        // A repaint of one unit does not measure sticky boxes again.
        if (_hasWhole || _hasSticky || (layoutRan && (_journalGaps || fragments.HasGapRules)) || (layoutRan && (delta is null || (!delta.Aligned && !reshaped))))
        {
            return false;
        }

        BoxTree boxes = fragments.Boxes;
        DisplayList list = retained.Current;
        if ((boxes.TouchedOverflow && !boxes.TouchedOverflowOnlyByRegeneration) || list.Count != _journalItems || list.PayloadSize > (2 * _journalPayload) + 4096 || list.Rewriting)
        {
            LastUnitDecline = (boxes.TouchedOverflow && !boxes.TouchedOverflowOnlyByRegeneration ? 1 : 0) + (list.Count != _journalItems ? 10 : 0) + (list.PayloadSize > (2 * _journalPayload) + 4096 ? 100 : 0) + (list.Rewriting ? 1000 : 0) + 4700;
            return false;
        }

        _tree = fragments;
        _boxes = boxes;
        _list = list;
        _list.RemapClashes = true;
        try
        {
            bool ok = RepaintUnit(retained, in options, delta, layoutRan, reshaped) && list.Clashes == 0;
            _journalRecoverable = false;
            if (!ok)
            {
                _journalValid = false;
                _caretValid = false;
                return false;
            }

            _journalValid = true;
            UnitRepaints++;
            return RepaintFrames(fragments, retained);
        }
        finally
        {
            _tree = null!;
            _boxes = null!;
            list.RemapClashes = false;
            _list = null!;
        }
    }

    /// <summary>The line of <c>Painter.Unit.cs</c> that last declined to repaint a unit (a diagnostic for tests).</summary>
    internal int LastUnitDecline { get; private set; }

    private bool Decline(int line)
    {
        LastUnitDecline = line;
        return false;
    }

    private bool InsideFragment(int f, int root)
    {
        for (int a = f, guard = 0; a >= 0 && guard < 4096; a = _tree.ParentOf(a), guard++)
        {
            if (a == root)
            {
                return true;
            }
        }

        return Decline(84);
    }

    private bool InsideBox(int box, int root)
    {
        for (int a = box, guard = 0; a >= 0 && guard < 4096; a = _boxes.ParentOf(a), guard++)
        {
            if (a == root)
            {
                return true;
            }
        }

        return Decline(97);
    }

    private bool RepaintUnit(RetainedDisplayList retained, in PaintOptions options, LayoutDelta? delta, bool layoutRan, bool reshaped)
    {
        _images = _journalOptions.Images;
        _form = _journalOptions.Form;
        _fonts = _journalOptions.Fonts;
        _formTheme = _journalOptions.FormTheme;
        _dpr = _journalOptions.DevicePixelRatio > 0 && double.IsFinite(_journalOptions.DevicePixelRatio) ? _journalOptions.DevicePixelRatio : 1;
        _scroll = _journalOptions.Scroll;
        _vw = _journalOptions.ViewportWidth;
        _vh = _journalOptions.ViewportHeight;
        _scopes = 0;
        ResolveEditing(in options);
        int control = _editControlBox >= 0 ? _editControlBox : _journalEditBox;
        int b;
        if (reshaped)
        {
            b = delta!.ReshapeRoot;
        }
        else
        {
            if (control < 0)
            {
                return Decline(122);
            }

            b = _tree.FirstFragmentOfBox(control);
        }

        if (b < 0 || b >= _n || _tree.IsDead(b) || (FragmentKind)_tree.KindOf(b) != FragmentKind.Box || _tree.NextOfBoxOf(b) >= 0)
        {
            return Decline(130);
        }

        int bBox = _tree.BoxOf(b);
        if (reshaped && control >= 0 && control != bBox && _editControlBox >= 0)
        {
            return Decline(136);
        }

        if (reshaped && (_flags[b] & (FlagAtomic | FlagClips | FlagStackingContext)) == 0)
        {
            return RepaintReshaped(retained, in options, delta!, b);
        }

        if ((_flags[b] & FlagAtomic) == 0 || (_flags[b] & FlagClips) == 0 || (_flags[b] & FlagStackingContext) != 0 || (_phaseOf[b] >> 40) is not (3 or 4)
            || (_jflags[b] & JBelow) != 0)
        {
            LastUnitDecline = 142000 + ((_flags[b] & FlagAtomic) == 0 ? 1 : 0) + ((_flags[b] & FlagClips) == 0 ? 2 : 0) + ((_flags[b] & FlagStackingContext) != 0 ? 4 : 0) + ((_phaseOf[b] >> 40) is not (3 or 4) ? 8 : 0) + ((_jflags[b] & JBelow) != 0 ? 16 : 0);
            return false;
        }

        int u0 = _spanStart[b], u1 = _unitEnd[b];
        if (u0 < 0 || u1 <= u0 || u1 > _list.Count || _spanCount[b] == 0)
        {
            return Decline(148);
        }

        // What changed must lie inside the control, or be a box above it that took another size because the control did.
        if (layoutRan && delta!.ShiftCount > 0)
        {
            if (!PatchViewportState(retained))
            {
                return Decline(160);
            }

            if (!ShiftItems(delta, retained.Damage))
            {
                _shiftBroken = true;
                return Decline(161);
            }

            if (!RewriteAbove(delta, b, retained))
            {
                return false;
            }

            // A box above that painted another number of items moved what stands after it.
            u0 = _spanStart[b];
            u1 = _unitEnd[b];
            if (u0 < 0 || u1 <= u0)
            {
                return Decline(149);
            }
        }
        else if (layoutRan)
        {
            for (int k = 0; k < delta!.Count; k++)
            {
                if (!InsideFragment(delta.IndexAt(k), b))
                {
                    return Decline(158);
                }
            }
        }

        BoxTree boxes = _boxes;
        for (int r = 0; r < boxes.RegeneratedCount; r++)
        {
            if (!InsideBox(boxes.RegeneratedAt(r), bBox))
            {
                return Decline(1);
            }
        }

        for (int t = 0; t < boxes.TouchedCount; t++)
        {
            // The control's own style (its focus border, say) is painted outside the range of items that is replaced.
            if (boxes.TouchedAt(t) == bBox || !InsideBox(boxes.TouchedAt(t), bBox))
            {
                return Decline(168);
            }
        }

        if (!SpellingChangesStayIn(in options, _editControlBox >= 0 ? options.Editing!.SourceElement : _journalEditSource))
        {
            return Decline(174);
        }

        ResolveSpelling(in options);
        if (options.Spelling is not null && _spelling is null && options.Spelling.Count > 0)
        {
            return Decline(180);
        }

        // The control's lists are linked again from its subtree.
        if (_n < _tree.Count)
        {
            return Decline(186);
        }

        // Whether the control can scroll now is part of how it is classified; nothing else about it may differ.
        byte oldFlags = _flags[b];
        int oldOwner = _ownerFor[b], oldContext = _contextFor[b];
        long oldPhase = _phaseOf[b];
        VisitCore(b, false);
        if ((_flags[b] & ~FlagScrollable) != (oldFlags & ~FlagScrollable) || _ownerFor[b] != oldOwner || _contextFor[b] != oldContext || _phaseOf[b] != oldPhase)
        {
            return Decline(212);
        }

        if (_listOf[b] is int own and >= 0)
        {
            Array.Fill(_head, -1, own * PhaseCount, PhaseCount);
            Array.Fill(_tail, -1, own * PhaseCount, PhaseCount);
        }
        int sortBefore = _sortCount;
        _noPatch = false;
        for (int k = 0; k < _tree.DeadCount; k++)
        {
            int dead = _tree.DeadAt(k);
            _spanStart[dead] = -1;
            _spanCount[dead] = 0;
        }

        // The change may have added boxes since the last full paint sized this.
        if (_boxOrdinal.Length < _boxes.Count)
        {
            Array.Resize(ref _boxOrdinal, Math.Max(_boxes.Count, _boxOrdinal.Length * 2));
        }

        // Fragments of one box are numbered in tree order, as the full walk numbers them, and the ids carry the number.
        for (int q = _tree.FirstChildOf(b); q >= 0;)
        {
            if (_tree.BoxOf(q) >= 0)
            {
                _boxOrdinal[_tree.BoxOf(q)] = 0;
            }

            int qc = _tree.FirstChildOf(q);
            if (qc >= 0)
            {
                q = qc;
                continue;
            }

            while (q >= 0 && q != b)
            {
                int qn = _tree.NextSiblingOf(q);
                if (qn >= 0)
                {
                    q = qn;
                    break;
                }

                q = _tree.ParentOf(q);
                if (q == b)
                {
                    q = -1;
                }
            }
        }

        int i = _tree.FirstChildOf(b);
        while (i >= 0)
        {
            _spanStart[i] = -1;
            _spanCount[i] = 0;
            Visit(i);
            if (_noPatch || _sortCount != sortBefore || _hid[i] != 0 || (_flags[i] & FlagAtomic) != 0 || (_phaseOf[i] >> 40) is 1 or 2 || (_jflags[i] & (JOutline | JDecoration | JBelow)) != 0)
            {
                return Decline(210);
            }

            int c = _tree.FirstChildOf(i);
            if (c >= 0)
            {
                i = c;
                continue;
            }

            while (true)
            {
                int next = _tree.NextSiblingOf(i);
                if (next >= 0)
                {
                    i = next;
                    break;
                }

                i = _tree.ParentOf(i);
                if (i == b || i < 0)
                {
                    i = -1;
                    break;
                }
            }
        }

        // The control is painted again at the end of the list, as the full paint walks it, then moved over its old items.
        bool editsThis = _editControlBox == bBox;
        if (editsThis)
        {
            _edCaretItem = -1;
            _edSlotFirst = -1;
            _edSlotsOk = false;
            _edEmpty = false;
            _edFirst = -1;
        }

        bool cull = _cullOn;
        _cullOn = false;
        _elAny = false;
        int patchBefore = _patchCount;
        int newFirst = _list.Count;
        _list.RetireRange(u0, u1);
        _list.BeginStage(u0);
        try
        {
            Execute(default, b);
        }
        finally
        {
            _cullOn = cull;
        }

        ref Frame fr = ref _stack[0];
        bool staged = _list.EndStage();
        LastUnitDecline = 90000 + (staged ? 0 : 1) + (fr.Group ? 2 : 0) + (fr.Host ? 4 : 0) + (fr.ClipProp ? 8 : 0) + (fr.ClampClip ? 16 : 0) + (fr.Outer ? 32 : 0) + (fr.FxOuter != 0 ? 64 : 0) + (fr.FxInner != 0 ? 128 : 0) + (fr.PreClips != 0 ? 256 : 0) + (_noPatch ? 512 : 0) + (Diagnostics.Items.Count != 0 || Diagnostics.Dropped != 0 ? 1024 : 0) + (_list.TopIsTag ? 2048 : 0);
        bool clean = staged && !(fr.Group || fr.Host || fr.ClipProp || fr.ClampClip || fr.Outer || fr.FxOuter != 0 || fr.FxInner != 0 || fr.PreClips != 0) && !_noPatch
            && Diagnostics.Items.Count == 0 && Diagnostics.Dropped == 0 && !_list.TopIsTag;
        if (clean)
        {
            int added = _patchCount - patchBefore;
            int old = _scrollEntryOf[b];
            if (added == 1 && _patch[patchBefore].Kind == PatchScrollKind && old >= 0 && old < patchBefore)
            {
                // The control scrolled before and still does: its record takes the new values.
                _patch[old] = _patch[patchBefore];
                _patchCount = patchBefore;
            }
            else if (!(added == 0 && old < 0) && !(added == 1 && _patch[patchBefore].Kind == PatchScrollKind && old == patchBefore))
            {
                LastUnitDecline = 9100 + (added * 10) + (old >= 0 ? 1 : 0);
                clean = false;
            }
        }

        if (!clean)
        {
            _list.AbortStage(newFirst);
            return Decline(286);
        }

        _list.ReplaceRange(u0, u1, newFirst, retained.Damage);
        MapSpansAfterReplace();

        FinishRepaint(in options, editsThis, retained);
        return true;
    }

    // Indices into the list from before a replacement of a range of items become the ones after it.
    private void MapSpansAfterReplace()
    {
        for (int f = 0; f < _n; f++)
        {
            if (_spanStart[f] >= 0)
            {
                _spanStart[f] = _list.MapIndex(_spanStart[f]);
                if (_spanStart[f] < 0)
                {
                    _spanCount[f] = 0;
                }
            }

            if (_unitEnd[f] > 0)
            {
                _unitEnd[f] = _list.MapIndexEnd(_unitEnd[f]);
            }

            if (_olStart[f] >= 0)
            {
                _olStart[f] = _list.MapIndex(_olStart[f]);
                if (_olStart[f] < 0)
                {
                    _olCount[f] = 0;
                }
            }

            if (_barStart[f] >= 0)
            {
                _barStart[f] = _list.MapIndex(_barStart[f]);
                if (_barStart[f] < 0)
                {
                    _barCount[f] = 0;
                }
            }
        }

        _canvasStart = _list.MapIndex(_canvasStart);
        _vbStart = _vbStart >= 0 ? _list.MapIndex(_vbStart) : -1;
        _edCaretItem = _edCaretItem >= 0 ? _list.MapIndex(_edCaretItem) : -1;
        _edSlotFirst = _edSlotFirst >= 0 ? _list.MapIndex(_edSlotFirst) : -1;
        _edRecolorFirst = _edRecolorFirst >= 0 ? _list.MapIndex(_edRecolorFirst) : -1;
    }

    // What the painter keeps of the list it brought up to date.
    private void FinishRepaint(in PaintOptions options, bool editsThis, RetainedDisplayList retained)
    {
        _journalVersion = _tree.Version;
        _journalCount = _tree.Count;
        _journalItems = _list.Count;
        _journalOptions = options;
        _journalSpelling = options.Spelling is not null;
        _journalSpell = options.Spelling is { Count: > 0 } sv ? [.. sv.Entries] : null;
        _journalEditBox = _editControlBox;
        _journalEditSource = options.Editing?.SourceElement ?? -1;
        _caretValid = false;
        _journalEditView = null;
        if (editsThis)
        {
            RecordCaret(_tree, retained, in options);
            _journalEditView = _caretValid && !_caretEmpty && options.Editing is { } view && (view.Multiline || _slotFragment == _caretFrag) ? view : null;
            if (_journalEditView is not null)
            {
                _journalEditSig = PatchSignature(_journalEditView);
                _journalSelFragment = _slotFragment;
                _journalCaretFragment = _caretFrag;
            }
        }

        _list.ReserveHeadroom();
    }

    // The entries of spelling marks that differ between the paint on record and this one belong to the control being repainted.
    private bool SpellingChangesStayIn(in PaintOptions options, int controlSource)
    {
        SpellingView.Entry[] old = _journalSpell ?? [];
        List<SpellingView.Entry> now = options.Spelling?.Entries ?? [];
        foreach (SpellingView.Entry e in now)
        {
            if (Array.IndexOf(old, e) < 0 && !(e.Control && controlSource >= 0 && e.Source == controlSource))
            {
                return false;
            }
        }

        foreach (SpellingView.Entry e in old)
        {
            if (!now.Contains(e) && !(e.Control && controlSource >= 0 && e.Source == controlSource))
            {
                return false;
            }
        }

        return true;
    }
}
