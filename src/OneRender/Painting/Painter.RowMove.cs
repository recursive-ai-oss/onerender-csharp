using OneRender.Layout;

namespace OneRender.Painting;

// Rows of text that were bound to other data in place (a list that shows a window of a long one: a scroll step gives each row the text of the row after it).
// Every row's text is painted again, so every row is damage, yet most of the picture is the old one moved by a row. When the rewritten text items of one
// patch pair up as the same text, color and size at the same x, moved by one distance along y, and nothing else changed, the damage carries a move
// (DamageMove): a host that keeps the last frame copies the moved rows and draws the row that is new.
public sealed partial class Painter
{
    /// <summary>Tests and timings turn the detection of moved rows off to measure the damage without it.</summary>
    internal static bool RowMoveEnabled = true;

    /// <summary>How many repaints left a move in the damage for rows bound to other text (a diagnostic for tests and benchmarks).</summary>
    internal int RowMoves { get; private set; }

    private const int MaxRowSnapshots = 512;

    /// <summary>The line of <c>Painter.RowMove.cs</c> that last gave up on a move for rows bound to other text (a diagnostic for tests).</summary>
    internal int LastRowMoveDecline { get; private set; }

    private void RowMoveNo([System.Runtime.CompilerServices.CallerLineNumber] int line = 0) => LastRowMoveDecline = line;

    private struct TextSnap
    {
        public int Fragment;
        public int Item;
        public ulong Shape;
        public float X;
        public float Y;
        public RectF Device;
        public bool Whole;
    }

    private TextSnap[] _snapOld = new TextSnap[16];
    private TextSnap[] _snapNew = new TextSnap[16];
    private int _snapCount, _snapNewCount;
    private int[] _snapItems = new int[16];
    private bool _snapActive;

    // Before the changed fragments are painted again: what their text items look like now. False when something else would be painted (not a lone run of text),
    // when the damage already holds changes of this patch, or when there are too many to compare.
    private bool SnapshotRows(RetainedDisplayList retained)
    {
        _snapActive = false;
        if (!RowMoveEnabled || !retained.Damage.IsEmpty || _rCount < 2 || _rCount > MaxRowSnapshots || _journalEditView is not null || _hostEdit is not null || _jsRange)
        {
            return false;
        }

        if (_snapOld.Length < _rCount)
        {
            _snapOld = new TextSnap[_rCount * 2];
            _snapNew = new TextSnap[_rCount * 2];
            _snapItems = new int[_rCount * 2];
        }

        _snapCount = 0;
        for (int k = 0; k < _rCount; k++)
        {
            int f = _rList[k];
            FragmentKind kind = (FragmentKind)_tree.KindOf(f);
            if (kind == FragmentKind.Line || _spanCount[f] == 0)
            {
                continue;
            }

            if (kind != FragmentKind.Text || (_flags[f] & FlagIsText) == 0 || _spanCount[f] != 1 || _spanStart[f] < 0 || _olStart[f] >= 0 && _olCount[f] > 0 || !TakeSnap(_spanStart[f], ref _snapOld[_snapCount]))
            {
                return false;
            }

            _snapOld[_snapCount].Fragment = f;
            _snapItems[_snapCount] = _spanStart[f];
            _snapCount++;
        }

        if (_snapCount < 2)
        {
            return false;
        }

        Array.Sort(_snapItems, 0, _snapCount);
        _snapActive = true;
        return true;
    }

    private bool TakeSnap(int item, ref TextSnap snap)
    {
        if ((uint)item >= (uint)_list.Count)
        {
            return false;
        }

        DisplayItem it = _list[item];
        if (it.Kind != ItemKind.GlyphRun)
        {
            return false;
        }

        GlyphRunView run = it.GlyphRun;
        ulong h = 0xCBF29CE484222325UL;
        h = Mix(h, run.FaceKey);
        h = Mix(h, BitConverter.SingleToUInt32Bits(run.FontSize));
        PaintColor c = run.Color;
        h = Mix(h, BitConverter.SingleToUInt32Bits(c.R));
        h = Mix(h, BitConverter.SingleToUInt32Bits(c.G));
        h = Mix(h, BitConverter.SingleToUInt32Bits(c.B));
        h = Mix(h, BitConverter.SingleToUInt32Bits(c.A));
        h = Mix(h, BitConverter.SingleToUInt32Bits(run.Blur));
        h = Mix(h, (run.RightToLeft ? 1UL : 0UL) | (run.SyntheticBold ? 2UL : 0UL));
        ReadOnlySpan<int> ids = run.GlyphIds, clusters = run.Clusters;
        ReadOnlySpan<float> xs = run.X, ys = run.Y;
        h = Mix(h, (ulong)ids.Length);
        for (int i = 0; i < ids.Length; i++)
        {
            h = Mix(h, ((ulong)(uint)ids[i] << 32) | (uint)clusters[i]);
            h = Mix(h, ((ulong)BitConverter.SingleToUInt32Bits(xs[i]) << 32) | BitConverter.SingleToUInt32Bits(ys[i]));
        }

        foreach (char ch in run.Text)
        {
            h = Mix(h, ch);
        }

        snap.Item = item;
        snap.Shape = h;
        snap.X = run.OriginX;
        snap.Y = run.OriginY;
        snap.Device = it.RootBounds;
        snap.Whole = _list.IsDrawnWhole(item);
        return true;
    }

    private static ulong Mix(ulong h, ulong v)
    {
        h ^= v;
        h *= 0x100000001B3UL;
        return h ^ (h >> 29);
    }

    // A stretch of a reshaped block is about to be replaced by the items built at the tail: when both are text only, they are compared for a move once the
    // replacement has put the new items at the place of the old ones.
    private bool SnapshotStretch(int u0, int u1, int newFirst, DamageRegion damage)
    {
        int oldCount = u1 - u0, newCount = _list.Count - newFirst;
        if (!RowMoveEnabled || !damage.IsEmpty || oldCount < 2 || newCount < 2 || oldCount > MaxRowSnapshots || newCount > MaxRowSnapshots)
        {
            RowMoveNo();
            return false;
        }

        int most = Math.Max(oldCount, newCount);
        if (_snapOld.Length < most)
        {
            _snapOld = new TextSnap[most * 2];
            _snapNew = new TextSnap[most * 2];
            _snapItems = new int[most * 2];
        }

        for (int i = 0; i < oldCount; i++)
        {
            if (!TakeSnap(u0 + i, ref _snapOld[i]))
            {
                RowMoveNo();
                return false;
            }
        }

        for (int i = 0; i < newCount; i++)
        {
            if (!TakeSnap(newFirst + i, ref _snapNew[i]))
            {
                RowMoveNo();
                return false;
            }

            _snapItems[i] = u0 + i;
        }

        _snapCount = oldCount;
        _snapNewCount = newCount;
        return true;
    }

    // After the changed fragments were painted again: whether what changed is the old rows moved by one distance along y, and if so the damage says it.
    private void DetectRowMove(RetainedDisplayList retained)
    {
        if (!_snapActive)
        {
            return;
        }

        _snapActive = false;
        DamageRegion damage = retained.Damage;
        if (damage.IsEmpty || damage.MoveCount != 0)
        {
            return;
        }

        for (int i = 0; i < _snapCount; i++)
        {
            int f = _snapOld[i].Fragment;
            if (_spanCount[f] != 1 || _spanStart[f] != _snapOld[i].Item || !TakeSnap(_snapOld[i].Item, ref _snapNew[i]))
            {
                return;
            }
        }

        _snapNewCount = _snapCount;
        TryRowMove(damage, new ReadOnlySpan<int>(_snapItems, 0, _snapCount));
    }

    // The old and new text items are in _snapOld[0.._snapCount) and _snapNew[0.._snapNewCount); `items` are the indices the new ones stand at in the list now.
    private void TryRowMove(DamageRegion damage, ReadOnlySpan<int> items)
    {
        int oldCount = _snapCount, newCount = _snapNewCount;

        // The distance: a new item that is the same text as an old one at the same x.
        int bestMatched = 0;
        float bestDy = 0f;
        for (int a = 0; a < Math.Min(newCount, 3); a++)
        {
            for (int b = 0; b < oldCount; b++)
            {
                float dy = _snapNew[a].Y - _snapOld[b].Y;
                if (dy == 0f || _snapNew[a].Shape != _snapOld[b].Shape || _snapNew[a].X != _snapOld[b].X)
                {
                    continue;
                }

                int matched = 0;
                for (int i = 0; i < newCount; i++)
                {
                    matched += FindMoved(i, dy, oldCount) >= 0 ? 1 : 0;
                }

                if (matched > bestMatched)
                {
                    bestMatched = matched;
                    bestDy = dy;
                }
            }
        }

        if (bestMatched < 2 || bestMatched * 2 < newCount)
        {
            RowMoveNo();
            return;
        }

        // What moved, and what did not.
        RectF dst = RectF.Empty;
        Span<bool> oldUsed = oldCount <= 256 ? stackalloc bool[oldCount] : new bool[oldCount];
        Span<bool> newMoved = newCount <= 256 ? stackalloc bool[newCount] : new bool[newCount];
        for (int i = 0; i < newCount; i++)
        {
            int j = FindMoved(i, bestDy, oldCount);
            if (j < 0 || oldUsed[j])
            {
                continue;
            }

            oldUsed[j] = true;
            newMoved[i] = true;
            dst = RectF.Union(dst, _snapNew[i].Device);
        }

        if (dst.IsEmpty)
        {
            RowMoveNo();
            return;
        }

        // Text that is not part of the move must lie outside the area it is copied to, and the old text that went away outside the area it is copied from: the
        // area is cut above or below it, whichever leaves more. What the cut leaves out is drawn as damage like the rest.
        for (int i = 0; i < newCount && !dst.IsEmpty; i++)
        {
            if (!newMoved[i])
            {
                dst = CutAround(dst, _snapNew[i].Device);
            }
        }

        for (int j = 0; j < oldCount && !dst.IsEmpty; j++)
        {
            if (!oldUsed[j])
            {
                RectF u = _snapOld[j].Device;
                dst = CutAround(dst, new RectF(u.X, u.Y + bestDy, u.Width, u.Height));
            }
        }

        // A margin keeps what is copied clear of the anti-aliased edges of the area the backgrounds around it cover.
        dst = dst.Inflate(-2f);
        if (dst.IsEmpty || dst.Height < 2f * Math.Abs(bestDy))
        {
            RowMoveNo();
            return;
        }

        RectF src = new(dst.X, dst.Y - bestDy, dst.Width, dst.Height);
        if (!_list.AreaKeepsLookBesides(RectF.Union(dst, src), items))
        {
            RowMoveNo();
            return;
        }

        damage.SetMove(new DamageMove(dst, 0f, bestDy));
        RowMoves++;
    }

    // dst without the part that meets what: the strip above or the strip below it, whichever is taller.
    private static RectF CutAround(RectF dst, RectF what)
    {
        RectF meet = RectF.Intersect(dst, what);
        if (meet.IsEmpty)
        {
            return dst;
        }

        float above = what.Y - dst.Y, below = dst.Bottom - what.Bottom;
        return above >= below ? new RectF(dst.X, dst.Y, dst.Width, Math.Max(above, 0f)) : new RectF(dst.X, what.Bottom, dst.Width, Math.Max(below, 0f));
    }

    // The old item that, moved down by dy, is new item i; -1 when there is none.
    private int FindMoved(int i, float dy, int oldCount)
    {
        ref TextSnap n = ref _snapNew[i];
        if (!n.Whole || n.Device.IsEmpty)
        {
            return -1;
        }

        for (int j = 0; j < oldCount; j++)
        {
            ref TextSnap o = ref _snapOld[j];
            if (o.Shape == n.Shape && o.X == n.X && o.Y + dy == n.Y && o.Whole && !o.Device.IsEmpty)
            {
                return j;
            }
        }

        return -1;
    }
}
