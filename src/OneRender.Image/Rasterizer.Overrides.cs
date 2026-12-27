using System.Numerics;
using OneRender.Painting;

namespace OneRender.Image;

// Transforms replaced for one drawing. The list's recorded bounds belong to its own matrices, so for the items under a replaced transform they
// are carried to where the new matrix puts them; nothing in the list is written.
internal sealed class TransformOverrides
{
    // The items after Push up to its pop. Fix carries the recorded bounds to the new position; it has no value where the recorded transform
    // cannot be inverted, and then the bounds say nothing.
    private readonly record struct Scope(int Push, int End, int Outer, Matrix3x2? Fix);

    private readonly Dictionary<int, Matrix3x2> _matrices = [];
    private readonly List<Scope> _scopes = [];

    public TransformOverrides(DisplayList list, ReadOnlySpan<TransformOverride> changes)
    {
        foreach (TransformOverride change in changes)
        {
            _matrices[list.FindOverride(in change)] = change.Matrix;
        }

        List<int> pushes = [.. _matrices.Keys];
        if (list.ReadsAroundRegion)
        {
            // What is inside a projection is recorded in its own plane, which a transform outside it does not move.
            for (int i = 0; i < list.Count; i++)
            {
                if (list[i].Kind == ItemKind.PushTransform3D)
                {
                    pushes.Add(i);
                }
            }
        }

        pushes.Sort();
        int open = -1;
        foreach (int push in pushes)
        {
            while (open >= 0 && _scopes[open].End < push)
            {
                open = _scopes[open].Outer;
            }

            Matrix3x2? fix = Matrix3x2.Identity;
            if (_matrices.TryGetValue(push, out Matrix3x2 matrix))
            {
                // old = own * parent, new = matrix * parent * outerFix; recorded points are carried over by old^-1 * new.
                Matrix3x2? outer = open < 0 ? Matrix3x2.Identity : _scopes[open].Fix;
                fix = outer is Matrix3x2 o && Matrix3x2.Invert(list.RootMatrixOf(push), out Matrix3x2 inverse)
                    ? inverse * (matrix * list.RootMatrixOf(list.ParentPushOf(push)) * o)
                    : null;
            }

            _scopes.Add(new Scope(push, list[push].MatchIndex, open, fix));
            open = _scopes.Count - 1;
        }
    }

    public Matrix3x2 MatrixOf(in DisplayItem push) => _matrices.TryGetValue(push.Index, out Matrix3x2 m) ? m : push.Matrix;

    // The innermost scope is the same from _from up to _to; items are asked about in order, so most questions stop at this.
    private int _from = 1;
    private int _to;
    private int _current = -1;

    // True when the item is under a replaced transform (or a projection); `moved` is then where its bounds are, everywhere when unknown.
    public bool TryMove(int index, in RectF bounds, out RectF moved)
    {
        if (index < _from || index >= _to)
        {
            Seek(index);
        }

        if (_current < 0)
        {
            moved = bounds;
            return false;
        }

        if (_scopes[_current].Fix is not Matrix3x2 fix)
        {
            moved = new RectF(-1e9f, -1e9f, 2e9f, 2e9f);
        }
        else if (bounds.IsEmpty)
        {
            moved = bounds;
        }
        else if (fix.M11 == 1f && fix.M22 == 1f && fix.M12 == 0f && fix.M21 == 0f)
        {
            moved = new RectF(bounds.X + fix.M31, bounds.Y + fix.M32, bounds.Width, bounds.Height);
        }
        else
        {
            moved = bounds.Transform(fix);
        }

        return true;
    }

    private void Seek(int index)
    {
        int lo = 0, hi = _scopes.Count;
        while (lo < hi)
        {
            int mid = (lo + hi) >>> 1;
            if (_scopes[mid].Push < index)
            {
                lo = mid + 1;
            }
            else
            {
                hi = mid;
            }
        }

        int scope = lo - 1;
        while (scope >= 0 && _scopes[scope].End < index)
        {
            scope = _scopes[scope].Outer;
        }

        _current = scope;
        _from = index;
        _to = lo < _scopes.Count ? _scopes[lo].Push + 1 : int.MaxValue;
        if (scope >= 0)
        {
            _to = Math.Min(_to, _scopes[scope].End + 1);
        }
    }
}
