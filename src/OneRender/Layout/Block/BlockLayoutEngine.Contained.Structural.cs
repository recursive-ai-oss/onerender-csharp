using OneRender.Style;
using OneRender.Tree;

namespace OneRender.Layout;

public sealed partial class BlockLayoutEngine
{
    // ---------------------------------------------------------------------------------------------------------------------
    // A long list that gained or lost rows.
    //
    // The box tree made or dropped the boxes of a few children of one block container where they stood (BoxTree.TryRegenerateWindow). Here the rows that are new are laid
    // out alone, each at the width the container gives its children, and written into the container's fragment tree between the rows that stay; the rows that went are
    // taken out; the rows after an edit move by the height that came or went (one run of siblings per edit, written by position, never copied). The container and the boxes
    // above it take the height they now have, as for a box that changed its size (TryLayoutShifted). Nothing is written until every figure is known, so a layout that cannot
    // say how the list came out leaves the tree as it was and the page is laid out as a whole.
    //
    // Every row that is walked has to stand flush against the one before it (no margin between rows, none collapsing through them), so the rows keep their distances
    // from each other and a run moves as a unit. The walk stops after the last edit; the rows after it move without being looked at one by one.
    // ---------------------------------------------------------------------------------------------------------------------

    /// <summary>Whether rows added to and dropped from a long block container are laid out alone and written in place.</summary>
    internal static bool StructuralLayoutEnabled { get => !t_structuralLayoutEnabledOff; set => t_structuralLayoutEnabledOff = !value; }

    [System.ThreadStatic]
    private static bool t_structuralLayoutEnabledOff;

    private const int MaxStructAdded = 8;

    /// <summary>How many layouts added or dropped rows of a container in place (a diagnostic for tests and tooling).</summary>
    internal int StructuralLayouts { get; private set; }

    private FragmentTree?[] _structMinis = new FragmentTree?[MaxStructAdded];
    private readonly double[] _stHeight = new double[MaxStructAdded];
    private readonly double[] _stX = new double[MaxStructAdded];
    private readonly double[] _stY = new double[MaxStructAdded];
    private readonly int[] _stBefore = new int[MaxStructAdded];
    private readonly int[] _stBox = new int[MaxStructAdded];
    private readonly int[] _stOrder = new int[MaxStructAdded];
    private int[] _stGoneFrag = new int[64];
    private int[] _stRunFirst = new int[16];
    private double[] _stRunDy = new double[16];

    private bool StructRefuse(string why)
    {
        ContainedRefusal = why;
        return false;
    }

    private bool MarginsAreZero(BoxTree boxes, int box)
    {
        ref readonly ComputedValues v = ref boxes.Make(box).Values;
        if (v.MarginTop.Kind != LengthKind.Px || v.MarginTop.Value != 0 || v.MarginBottom.Kind != LengthKind.Px || v.MarginBottom.Value != 0)
        {
            return false;
        }

        // A box that lays its content out on its own keeps the margins of its content inside (CSS2 §8.3.1).
        Box b = boxes.Make(box);
        if (b.Kind == BoxKind.Container && EstablishesBfc(b, in v, false))
        {
            return true;
        }

        int budget = 64;
        return BlockMarginsZero(boxes, box, ref budget);
    }

    // Whether no margin comes to an edit from one side: the row there, and past rows without height (which margins collapse through,
    // CSS2 section 8.3.1) every row up to and with the first that has one.
    private bool FlushBeside(BoxTree boxes, FragmentTree rows, int row, bool forward)
    {
        for (int f = row; f >= 0; f = forward ? rows.NextSiblingOf(f) : rows.PreviousSiblingOf(f))
        {
            if ((FragmentKind)rows.KindOf(f) != FragmentKind.Box || !MarginsAreZero(boxes, rows.BoxOf(f)))
            {
                return false;
            }

            if (rows.HeightOf(f) > 0)
            {
                return true;
            }
        }

        return true;
    }

    private bool _stMiniRan;

    private bool TryLayoutStructural(BoxTree boxes, in LayoutInput input, FragmentTree output)
    {
        _stMiniRan = false;
        bool done = TryLayoutStructuralCore(boxes, in input, output);
        if (!done && _stMiniRan)
        {
            ForgetWantedBars();
        }

        return done;
    }

    private bool TryLayoutStructuralCore(BoxTree boxes, in LayoutInput input, FragmentTree output)
    {
        if (!StructuralLayoutEnabled || boxes.StructContainer < 0 || !ShiftedLayoutEnabled)
        {
            return false;
        }

        int c = boxes.StructContainer;
        int added = boxes.StructAddedCount, gone = boxes.StructGoneCount;
        if (added > MaxStructAdded || gone > _stGoneFrag.Length || added + gone == 0)
        {
            return StructRefuse("rows: too many edits");
        }

        // Only the container itself and the rows that are new may have changed: a row that stays is copied, so one that was edited is not.
        for (int i = 0; i < boxes.OwnDirtyCount; i++)
        {
            int o = boxes.OwnDirtyAt(i);
            bool inNew = false;
            for (int q = o; q >= 0 && !inNew; q = boxes.ParentOf(q))
            {
                inNew = boxes.IsStructAdded(q);
            }

            if (o != c && !inNew && !LeftTheTree(boxes, o))
            {
                return StructRefuse("rows: a row that stays changed too");
            }
        }

        _viewportHeightForShift = input.AvailableHeight;
        Box cb = boxes.Make(c);
        _flowWhy = 0;
        // The container's own height is worked out here, without a look at a minimum height.
        if (!ShiftAncestorOk(cb, out _) || (cb.Values.Height.Kind == LengthKind.Auto && HasMinHeight(in cb.Values)))
        {
            return StructRefuse("rows: the container is not in a plain block flow");
        }

        if (!ShiftChain(boxes, output, cb, out int cf, out int depth, out string? chainWhy, out _, out _))
        {
            return StructRefuse(chainWhy ?? "rows: a box above the container is not in a plain block flow");
        }

        ref readonly ComputedValues cv = ref cb.Values;
        if (cv.Height.Kind != LengthKind.Auto || cv.IsScrollContainer || boxes.BarsOf(c) != 0 || cv.OverflowX != OverflowKind.Visible || cv.OverflowY != OverflowKind.Visible)
        {
            return StructRefuse("rows: the container has a height of its own or scrolls");
        }

        Insets cBorder = output.BorderOf(cf), cPad = output.PaddingOf(cf);
        double cw = output.WidthOf(cf), cOldH = output.HeightOf(cf);
        double contentTop = cBorder.Top + cPad.Top, padLeft = cBorder.Left + cPad.Left;
        double cbw = cw - cBorder.Left - cBorder.Right - cPad.Left - cPad.Right;
        Rect cOldOv = output.OverflowOf(cf);
        if (!cOldOv.Equals(new Rect(0, 0, cw, cOldH)))
        {
            return StructRefuse("rows: something overflows the container");
        }

        // The rows that are new, laid out alone (nothing is written to the page's tree yet).
        FragmentTree savedMini = _mini ?? new FragmentTree(boxes);
        for (int k = 0; k < added; k++)
        {
            int nbox = boxes.StructAddedAt(k);
            _stBox[k] = nbox;
            Box nb = boxes.Make(nbox);
            if (!MarginsAreZero(boxes, nbox) || !SubtreeAllowsContainment(boxes, nb))
            {
                _mini = savedMini;
                return StructRefuse("rows: a new row has margins or anchors");
            }
        }

        // Walk the container's rows in the new order against its old fragments.
        int nbx = boxes.FirstChildOf(c);
        int of = output.FirstChildOf(cf);
        double oldCur = contentTop, newCur = contentTop;
        int addSeen = 0, goneSeen = 0, runs = 0, unresolved = 0, checkedFrag = -1;
        bool afterEdit = false;
        double emitted = 0;
        int lastKept = -1;
        bool haveOldBase = false, haveNewBase = false;
        double oldFirstBase = double.NaN, newFirstBase = double.NaN;
        int goneBoxCount = gone;
        for (int k = 0; k < added; k++)
        {
            _stBefore[k] = -2;
        }

        bool ok = true;
        string? fail = null;
        FragmentTree? tmpMini = null;
        try
        {
            while (ok)
            {
                if (addSeen == added && goneSeen == gone)
                {
                    break;
                }

                if (nbx >= 0 && boxes.IsStructAdded(nbx))
                {
                    int k = 0;
                    while (k < added && _stBox[k] != nbx)
                    {
                        k++;
                    }

                    if (k == added)
                    {
                        ok = false;
                        fail = "rows: an added row is not listed";
                        break;
                    }

                    if (lastKept >= 0 && lastKept != checkedFrag)
                    {
                        checkedFrag = lastKept;
                        if (!FlushBeside(boxes, output, lastKept, forward: false))
                        {
                            ok = false;
                            fail = "rows: a row beside an edit has margins";
                            break;
                        }
                    }

                    FragmentTree mini = (_structMinis[k] ??= new FragmentTree(boxes));
                    if (!ReferenceEquals(mini.Boxes, boxes))
                    {
                        mini = _structMinis[k] = new FragmentTree(boxes);
                    }

                    _mini = mini;
                    tmpMini = mini;
                    _stMiniRan = true;
                    BeginMiniRun(boxes, in input, 0);
                    Insets margins;
                    bool laid;
                    try
                    {
                        _absForce = false;
                        Fragment r = RunIndependent(boxes.Make(nbx), default, cbw, double.NaN, out margins);
                        laid = !r.IsNull && mini.Count > 0 && _sbTouchedCount == 0 && _absCount == 0;
                    }
                    finally
                    {
                        _absForce = false;
                        _out = output;
                    }

                    if (!laid || (FragmentKind)mini.KindOf(0) != FragmentKind.Box || margins.Top != 0 || margins.Bottom != 0 || !FragmentTree.IsPlainTree(mini))
                    {
                        ForgetWantedBars();
                        ok = false;
                        fail = "rows: a new row did not lay out alone";
                        break;
                    }

                    Rect nbr = mini.BorderBoxOf(0);
                    double mh = nbr.Height;
                    if (!(mh > 0) || !mini.OverflowOf(0).Equals(new Rect(0, 0, nbr.Width, nbr.Height)) || padLeft + margins.Left + nbr.Width > cw + 1e-9)
                    {
                        ok = false;
                        fail = "rows: a new row is empty or reaches outside the container";
                        break;
                    }

                    double nbase = mini.BaselineOf(0);
                    if (!haveNewBase && !double.IsNaN(nbase))
                    {
                        haveNewBase = true;
                        newFirstBase = newCur + nbase;
                    }

                    _stHeight[k] = mh;
                    _stX[k] = padLeft + margins.Left;
                    _stY[k] = newCur;
                    _stBefore[k] = -2;
                    newCur += mh;
                    // The box tree lists the new rows in the order it made them, which two edits of one change need not share with the page.
                    _stOrder[addSeen++] = k;
                    unresolved++;
                    afterEdit = true;
                    nbx = boxes.NextSiblingOf(nbx);
                    continue;
                }

                if (of >= 0 && (nbx < 0 || output.BoxOf(of) != nbx))
                {
                    int gb = output.BoxOf(of);
                    int gi = 0;
                    while (gi < goneBoxCount && boxes.StructGoneAt(gi) != gb)
                    {
                        gi++;
                    }

                    if (gi == goneBoxCount || (FragmentKind)output.KindOf(of) != FragmentKind.Box || output.NextOfBoxOf(of) >= 0 || !output.IsPlainSubtree(of)
                        || output.YOf(of) != oldCur || !MarginsAreZero(boxes, gb))
                    {
                        ok = false;
                        fail = "rows: a dropped row is not a plain row standing flush";
                        break;
                    }

                    if (lastKept >= 0 && lastKept != checkedFrag)
                    {
                        checkedFrag = lastKept;
                        if (!FlushBeside(boxes, output, lastKept, forward: false))
                        {
                            ok = false;
                            fail = "rows: a row beside an edit has margins";
                            break;
                        }
                    }

                    afterEdit = true;
                    _stGoneFrag[goneSeen++] = of;
                    double gbase = output.BaselineOf(of);
                    if (!haveOldBase && !double.IsNaN(gbase))
                    {
                        haveOldBase = true;
                        oldFirstBase = oldCur + gbase;
                    }

                    oldCur += output.HeightOf(of);
                    of = output.NextSiblingOf(of);
                    continue;
                }

                if (of < 0 || nbx < 0 || output.YOf(of) != oldCur || (FragmentKind)output.KindOf(of) != FragmentKind.Box)
                {
                    ok = false;
                    fail = "rows: the rows are not flush or do not match their fragments";
                    break;
                }

                // A row that stays. The first one after an edit starts a run of siblings that move together.
                double dy = newCur - oldCur;
                if (afterEdit)
                {
                    afterEdit = false;
                    if (!FlushBeside(boxes, output, of, forward: true))
                    {
                        ok = false;
                        fail = "rows: a row beside an edit has margins";
                        break;
                    }
                }

                if (dy != emitted)
                {
                    if (!NoteRun(ref runs, of, dy - emitted))
                    {
                        ok = false;
                        fail = "rows: too many runs";
                        break;
                    }

                    emitted = dy;
                }

                if (unresolved > 0)
                {
                    for (int i = 0; i < addSeen; i++)
                    {
                        if (_stBefore[_stOrder[i]] == -2)
                        {
                            _stBefore[_stOrder[i]] = of;
                        }
                    }

                    unresolved = 0;
                }

                double kbase = output.BaselineOf(of);
                if (!double.IsNaN(kbase))
                {
                    if (!haveOldBase)
                    {
                        haveOldBase = true;
                        oldFirstBase = oldCur + kbase;
                    }

                    if (!haveNewBase)
                    {
                        haveNewBase = true;
                        newFirstBase = newCur + kbase;
                    }
                }

                double kh = output.HeightOf(of);
                oldCur += kh;
                newCur += kh;
                lastKept = of;
                nbx = boxes.NextSiblingOf(nbx);
                of = output.NextSiblingOf(of);
            }
        }
        finally
        {
            _mini = savedMini;
            _out = output;
        }

        if (!ok)
        {
            return StructRefuse(fail ?? "rows: the layout did not come out");
        }

        // Rows that stay after the last edit: the first starts the last run; the container's end follows from the last row.
        double oldEnd, dyEnd;
        if (of >= 0)
        {
            if (output.YOf(of) != oldCur || nbx < 0 || output.BoxOf(of) != nbx || !FlushBeside(boxes, output, of, forward: true))
            {
                return StructRefuse("rows: the row after the last edit is not a plain row standing flush");
            }

            double dy = newCur - oldCur;
            if (dy != emitted && !NoteRun(ref runs, of, dy - emitted))
            {
                return StructRefuse("rows: too many runs");
            }

            for (int k = 0; k < added; k++)
            {
                if (_stBefore[k] == -2)
                {
                    _stBefore[k] = of;
                }
            }

            int last = output.LastChildOf(cf);
            oldEnd = output.YOf(last) + output.HeightOf(last);
            dyEnd = dy;
            // A baseline that no walked row had: the first row of the rest that has one.
            for (int s = of; s >= 0 && !(haveOldBase && haveNewBase); s = output.NextSiblingOf(s))
            {
                double sb = output.BaselineOf(s);
                if (!double.IsNaN(sb))
                {
                    if (!haveOldBase)
                    {
                        haveOldBase = true;
                        oldFirstBase = output.YOf(s) + sb;
                    }

                    if (!haveNewBase)
                    {
                        haveNewBase = true;
                        newFirstBase = output.YOf(s) + dy + sb;
                    }
                }
            }
        }
        else
        {
            if (nbx >= 0)
            {
                return StructRefuse("rows: the new rows outnumber the old fragments");
            }

            oldEnd = oldCur;
            dyEnd = newCur - oldCur;
        }

        for (int k = 0; k < added; k++)
        {
            if (_stBefore[k] == -2)
            {
                _stBefore[k] = -1;
            }
        }

        if (output.HeightOf(cf) != oldEnd + cBorder.Bottom + cPad.Bottom)
        {
            return StructRefuse("rows: the container is taller than its rows");
        }

        // What the container takes: the height its rows give it, the overflow of its own box, and the baseline of its first row.
        double cNewH = cOldH + dyEnd;
        Rect cOldRect = output.BorderBoxOf(cf);
        Rect cNewRect = new(cOldRect.X, cOldRect.Y, cOldRect.Width, cNewH);
        Rect cNewOv = new(0, 0, cw, cNewH);
        double cOldBase = output.BaselineOf(cf);
        double cNewBase = cOldBase;
        if (BitsDiffer(oldFirstBase, newFirstBase))
        {
            if (!BitsDiffer(oldFirstBase, cOldBase) || (double.IsNaN(oldFirstBase) && double.IsNaN(cOldBase)))
            {
                cNewBase = newFirstBase;
            }
            else
            {
                return StructRefuse("rows: the baseline of the container does not follow its first row");
            }
        }

        // What every box above takes (the same figures as for a box that changed its height); nothing is written yet.
        if (_levels.Length < depth)
        {
            _levels = new ShiftLevel[Math.Max(depth, _levels.Length * 2)];
        }

        int levels = 0;
        Rect lcOldRect = cOldRect, lcNewRect = cNewRect, lcOldOv = cOldOv, lcNewOv = cNewOv;
        double lcOldBase = cOldBase, lcNewBase = cNewBase;
        bool changed = !lcNewRect.Equals(lcOldRect) || !lcNewOv.Equals(lcOldOv) || BitsDiffer(lcNewBase, lcOldBase);
        int chainChild = cf;
        while (changed)
        {
            int p = output.ParentOf(chainChild);
            if (p < 0)
            {
                break;
            }

            ref readonly ComputedValues pv = ref boxes.Make(output.BoxOf(p)).Values;
            double dyl = lcNewRect.Height - lcOldRect.Height;
            double pw = output.WidthOf(p), pOldH = output.HeightOf(p);
            double pNewH = dyl != 0 && pv.Height.Kind == LengthKind.Auto ? pOldH + dyl : pOldH;
            Rect pOldOv = output.OverflowOf(p);
            double pOldBase = output.BaselineOf(p);
            if (!ShiftedFigures(boxes, output, p, chainChild, in lcOldRect, in lcNewRect, in lcOldOv, in lcNewOv, lcOldBase, lcNewBase, dyl, pw, pOldH, pNewH, in pv, boxes.BarsOf(output.BoxOf(p)),
                out Rect pNewOv, out double pNewBase, out string? why))
            {
                ForgetWantedBars();
                return StructRefuse(why!);
            }

            ref ShiftLevel lv = ref _levels[levels++];
            lv.Frag = p;
            lv.Child = chainChild;
            lv.Dy = dyl;
            lv.NewH = pNewH;
            lv.NewOv = pNewOv;
            lv.NewBase = pNewBase;
            Rect pRect = output.BorderBoxOf(p);
            lcOldRect = pRect;
            lcNewRect = new Rect(pRect.X, pRect.Y, pRect.Width, pNewH);
            lcOldOv = pOldOv;
            lcNewOv = pNewOv;
            lcOldBase = pOldBase;
            lcNewBase = pNewBase;
            chainChild = p;
            changed = pNewH != pOldH || !pNewOv.Equals(pOldOv) || BitsDiffer(pNewBase, pOldBase);
        }

        // Write: rows that went, the runs that move, rows that came, then the container and the boxes above it.
        output.BeginStructural();
        Delta.Reset(false);
        for (int i = 0; i < goneSeen; i++)
        {
            output.RemoveChildSubtree(_stGoneFrag[i]);
        }

        for (int r = 0; r < runs; r++)
        {
            output.ShiftSiblingsFrom(_stRunFirst[r], _stRunDy[r]);
            Delta.AddShift(cf, _stRunFirst[r], _stRunDy[r]);
        }

        for (int i = 0; i < added; i++)
        {
            // In page order, so that rows going before the same fragment keep theirs.
            int k = _stOrder[i];
            output.InsertChildSubtree(_structMinis[k]!, cf, _stBefore[k], _stX[k], _stY[k]);
        }

        output.SetOuterResult(cf, cw, cNewH, cNewOv, cNewBase);
        if (cNewH != cOldH)
        {
            Delta.Add(cf, LayoutDelta.Changed);
        }

        for (int i = 0; i < levels; i++)
        {
            ref ShiftLevel lv = ref _levels[i];
            int first = output.NextSiblingOf(lv.Child);
            if (lv.Dy != 0 && first >= 0)
            {
                output.ShiftSiblingsFrom(first, lv.Dy);
                Delta.AddShift(lv.Frag, first, lv.Dy);
            }

            double levelOldH = output.HeightOf(lv.Frag);
            bool levelOverflowSame = lv.NewOv.Equals(output.OverflowOf(lv.Frag));
            output.SetOuterResult(lv.Frag, output.WidthOf(lv.Frag), lv.NewH, lv.NewOv, lv.NewBase);
            if (lv.NewH != levelOldH)
            {
                Delta.Add(lv.Frag, LayoutDelta.Changed);
            }
            else if (!levelOverflowSame)
            {
                Delta.Add(lv.Frag, LayoutDelta.OverflowOnly);
            }
        }

        if (runs > 0 || levels > 0)
        {
            output.MarkShifted();
        }

        output.EndStructural(Delta);

        InvalidateRecordsBelow(boxes, c);
        for (int i = 0; i < boxes.DirtyCount; i++)
        {
            _m[boxes.DirtyAt(i)].Valid = false;
        }

        _hits = 0;
        _stores = 0;
        _reuse = false;
        _recording = false;
        ContainedLayouts++;
        ShiftedLayouts++;
        StructuralLayouts++;
        ContainedRefusal = null;
        boxes.ClearDirty();
        return true;
    }

    private bool NoteRun(ref int runs, int first, double dy)
    {
        if (runs == _stRunFirst.Length)
        {
            if (runs >= 64)
            {
                return false;
            }

            Array.Resize(ref _stRunFirst, runs * 2);
            Array.Resize(ref _stRunDy, runs * 2);
        }

        _stRunFirst[runs] = first;
        _stRunDy[runs] = dy;
        runs++;
        return true;
    }
}
