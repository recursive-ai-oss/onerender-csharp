namespace OneRender.Layout;

/// <summary>
/// The paint order of boxes that leave a clip, shared by painting and hit testing. A fixed box that a clip above its stacking context must
/// not cut is drawn beside the outermost clipped context, after it. Whatever its context draws over it has to move with it, or the box would
/// cover it (CSS2 Appendix E: the order within a stacking context is by z-index, then tree order). Those boxes get their clips back one by
/// one, as positioned boxes do.
/// </summary>
internal sealed class ClipEscapes
{
    private const int MaxSteps = 4096;

    private (int Fragment, int Target)[] _escapes = new (int, int)[4];
    private int _count;

    // By fragment, valid where _stamp holds the current generation: the sort key it was deferred with, and the context it moves beside.
    private long[] _key = [];
    private int[] _target = [];
    private int[] _stamp = [];

    // By stacking context a box leaves: entries of it with a key above this one move to the same place.
    private long[] _above = [];
    private int[] _aboveTarget = [];
    private int[] _aboveStamp = [];

    private Comparison<int>? _order;
    private int _generation;
    private int[] _moved = [];
    private uint[] _orders = [];
    private FragmentTree _tree = null!;
    private int[] _context = [];

    public void Clear()
    {
        _count = 0;
        if (++_generation == int.MaxValue)
        {
            Array.Clear(_stamp);
            Array.Clear(_aboveStamp);
            _generation = 1;
        }
    }

    /// <summary>A deferred box that a clip must not cut, and the context it goes beside.</summary>
    public void Add(int fragment, int target)
    {
        if (_count == _escapes.Length)
        {
            Array.Resize(ref _escapes, _count * 2);
        }

        _escapes[_count++] = (fragment, target);
    }

    /// <summary>The context the box is drawn beside, or -1 for one drawn in its own context. Valid after <see cref="Apply"/>.</summary>
    public int TargetOf(int fragment) => _count > 0 && (uint)fragment < (uint)_stamp.Length && _stamp[fragment] == _generation ? _target[fragment] : -1;

    /// <summary>
    /// Rewrites the sort keys of the boxes that move: each takes the z-index of the context it goes beside, and among themselves they keep
    /// the order they had. <paramref name="context"/> names by fragment the stacking context its children are in.
    /// </summary>
    public void Apply(FragmentTree tree, int[] context, long[] keys, int[] fragments, int count)
    {
        if (_count == 0)
        {
            return;
        }

        _tree = tree;
        _context = context;
        if (_stamp.Length < tree.Count)
        {
            int size = tree.Count + (tree.Count / 8) + 16;
            _key = new long[size];
            _target = new int[size];
            _stamp = new int[size];
            _above = new long[size];
            _aboveTarget = new int[size];
            _aboveStamp = new int[size];
        }

        for (int k = 0; k < count; k++)
        {
            int f = fragments[k];
            _key[f] = keys[k];
            _target[f] = -1;
            _stamp[f] = _generation;
        }

        for (int i = 0; i < _count; i++)
        {
            (int f, int target) = _escapes[i];
            _target[f] = target;
            for (int e = f, steps = 0; steps < MaxSteps && _stamp[e] == _generation; steps++)
            {
                int c = ContextOf(e);
                if (c <= 0)
                {
                    break;
                }

                // Another box left this context from no higher up: the contexts around it are marked already.
                if (_aboveStamp[c] == _generation && _key[e] >= _above[c])
                {
                    break;
                }

                _aboveStamp[c] = _generation;
                _above[c] = _key[e];
                _aboveTarget[c] = target;

                if (c == target)
                {
                    break;
                }

                e = c;
            }
        }

        if (_moved.Length < count)
        {
            _moved = new int[keys.Length];
            _orders = new uint[keys.Length];
        }

        int moved = 0;
        for (int k = 0; k < count; k++)
        {
            int f = fragments[k];
            if (_target[f] < 0)
            {
                // The top layer is above everything already.
                int c = ContextOf(f);
                if (c > 0 && _aboveStamp[c] == _generation && keys[k] > _above[c] && (int)((keys[k] >> 32) - 0x80000000L) != int.MaxValue)
                {
                    _target[f] = _aboveTarget[c];
                }
            }

            if (_target[f] >= 0 && _stamp[_target[f]] == _generation)
            {
                _moved[moved++] = k;
            }
        }

        // By target, then by paint order; the moved boxes of one target then share out the places in tree order they held.
        _fragments = fragments;
        _moved.AsSpan(0, moved).Sort(_order ??= Compare);
        for (int start = 0, end = 1; end <= moved; end++)
        {
            if (end < moved && _target[fragments[_moved[end]]] == _target[fragments[_moved[start]]])
            {
                continue;
            }

            for (int i = start; i < end; i++)
            {
                _orders[i] = (uint)_key[fragments[_moved[i]]];
            }

            Array.Sort(_orders, start, end - start);
            long z = _key[_target[fragments[_moved[start]]]] & ~0xFFFFFFFFL;
            for (int i = start; i < end; i++)
            {
                keys[_moved[i]] = z | _orders[i];
            }

            start = end;
        }
    }

    private int[] _fragments = [];

    private int ContextOf(int f)
    {
        int parent = _tree.ParentOf(f);
        return parent < 0 ? -1 : _context[parent];
    }

    private int Depth(int f, int target)
    {
        int depth = 0;
        for (int e = f; depth < MaxSteps && ContextOf(e) is var c && c > 0; e = c)
        {
            depth++;
            if (c == target)
            {
                break;
            }
        }

        return depth;
    }

    // Compares two entries of _moved: within the contexts they share, the one with the higher key is drawn later, and a context is drawn
    // before what moves out of it.
    private int Compare(int x, int y)
    {
        int a = _fragments[x], b = _fragments[y];
        int target = _target[a];
        if (target != _target[b])
        {
            return target.CompareTo(_target[b]);
        }

        int da = Depth(a, target), db = Depth(b, target);
        int ia = a, ib = b;
        for (int d = da; d > db; d--)
        {
            ia = ContextOf(ia);
        }

        for (int d = db; d > da; d--)
        {
            ib = ContextOf(ib);
        }

        if (ia == ib)
        {
            return da.CompareTo(db);
        }

        for (int steps = 0; steps < MaxSteps && ContextOf(ia) != ContextOf(ib); steps++)
        {
            ia = ContextOf(ia);
            ib = ContextOf(ib);
        }

        int byKey = _key[ia].CompareTo(_key[ib]);
        return byKey != 0 ? byKey : a.CompareTo(b);
    }
}
