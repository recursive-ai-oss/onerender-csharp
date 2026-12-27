namespace OneRender.Layout;

// Fragmentation rewrites a laid-out subtree into fragmentainers: it moves fragments between parents and splits a box into one
// piece per fragmentainer. These operations stay internal; the fragment tree's public surface is read-only for them.
public sealed partial class FragmentTree
{
    /// <summary>Appends a fragmentainer fragment (a column) as the last child of <paramref name="parent"/>.</summary>
    internal int AddColumnFragment(int parent, Rect rect, int index)
    {
        int i = Append(FragmentKind.Column, new Fragment(this, parent), -1, rect);
        _fragmentainer[i] = index;
        return i;
    }

    /// <summary>Removes all children of <paramref name="parent"/> from its list and returns the first one (their sibling links stay, so the caller can walk them).</summary>
    internal int DetachChildren(int parent)
    {
        _copyShifted = true;
        int first = _first[parent];
        _first[parent] = -1;
        _last[parent] = -1;
        return first;
    }

    /// <summary>Cuts <paramref name="parent"/>'s children after <paramref name="child"/> off its list and returns the first of them (their sibling links stay), or -1.</summary>
    internal int TruncateAfter(int parent, int child)
    {
        _copyShifted = true;
        int tail = _next[child];
        _next[child] = -1;
        _last[parent] = child;
        return tail;
    }

    /// <summary>Unlinks <paramref name="child"/>, which must be the last child of <paramref name="parent"/>.</summary>
    internal void RemoveLastChild(int parent, int child)
    {
        _copyShifted = true;
        int prev = -1;
        for (int c = _first[parent]; c >= 0 && c != child; c = _next[c])
        {
            prev = c;
        }

        if (prev < 0)
        {
            _first[parent] = -1;
            _last[parent] = -1;
        }
        else
        {
            _next[prev] = -1;
            _last[parent] = prev;
        }

        _next[child] = -1;
    }

    /// <summary>Links the detached fragment <paramref name="child"/> into the parent of <paramref name="after"/>, right after it.</summary>
    internal void InsertAfter(int after, int child)
    {
        _copyShifted = true;
        int parent = _parent[after];
        _parent[child] = parent;
        _next[child] = _next[after];
        _next[after] = child;
        if (parent >= 0 && _last[parent] == after)
        {
            _last[parent] = child;
        }
    }

    /// <summary>Unlinks <paramref name="child"/> from <paramref name="parent"/>'s list; <paramref name="prev"/> is the sibling before it, or -1.</summary>
    internal void UnlinkChild(int parent, int prev, int child)
    {
        _copyShifted = true;
        int next = _next[child];
        if (prev < 0)
        {
            _first[parent] = next;
        }
        else
        {
            _next[prev] = next;
        }

        if (_last[parent] == child)
        {
            _last[parent] = prev;
        }
    }

    /// <summary>Appends an existing fragment (detached, or a fresh piece) as the last child of <paramref name="parent"/>.</summary>
    internal void AppendChild(int parent, int child)
    {
        _copyShifted = true;
        _parent[child] = parent;
        _next[child] = -1;
        if (_last[parent] >= 0)
        {
            _next[_last[parent]] = child;
        }
        else
        {
            _first[parent] = child;
        }

        _last[parent] = child;
    }

    /// <summary>
    /// Creates the next piece of a box fragment: a copy of <paramref name="source"/> without children, linked into the box's piece
    /// chain right after <paramref name="previous"/>. The new fragment is not yet attached to a parent.
    /// </summary>
    internal int NewPiece(int source, int previous, Rect rect)
    {
        _copyShifted = true;
        if (_count == _kind.Length)
        {
            Grow();
        }

        int i = _count++;
        DropTableBorders(i);
        if (TryGetTableBorders(source, out TableBorderPaint sourceBorders))
        {
            // CSS Tables 3 §2: every piece of a collapsed-border table or cell draws the borders that won on its sides.
            SetTableBorders(i, in sourceBorders);
        }

        DropGapRules(i);
        _kind[i] = _kind[source];
        _traits[i] = _traits[source];
        _anchorBox[i] = _anchorBox[source];
        _anchorAxes[i] = _anchorAxes[source];
        _box[i] = _box[source];
        _parent[i] = -1;
        _first[i] = -1;
        _last[i] = -1;
        _next[i] = -1;
        _textStart[i] = _textStart[source];
        _textLength[i] = _textLength[source];
        _run[i] = _run[source];
        _fragmentainer[i] = 0;
        _x[i] = rect.X;
        _y[i] = rect.Y;
        _w[i] = rect.Width;
        _h[i] = rect.Height;
        _baseline[i] = _baseline[source];
        _ex[i] = 0;
        _ox[i] = 0;
        PutBorder(i, BorderOf(source));
        PutPadding(i, PaddingOf(source));
        int b = _box[source];
        _nextOfBox[i] = _nextOfBox[previous];
        _nextOfBox[previous] = i;
        if (b >= 0 && _boxLast[b] == previous)
        {
            _boxLast[b] = i;
        }

        return i;
    }

    /// <summary>
    /// Copies the subtree of <paramref name="src"/> as the last child of <paramref name="parent"/>, with the root of the copy at
    /// <paramref name="rect"/>. Box fragments of the copy join their box's chain of pieces; every fragment of the copy is marked
    /// <see cref="FragmentTraits.Repeated"/>. Glyph runs are shared. With <paramref name="containedBy"/> set, boxes positioned against a box outside
    /// that one are left out: they belong to the page or column their containing block puts them on.
    /// </summary>
    internal int CloneSubtree(int src, int parent, Rect rect, int containedBy = -1)
    {
        _copyShifted = true;
        int root = CopyOne(src);
        _x[root] = rect.X;
        _y[root] = rect.Y;
        PutSize(root, rect.Width, rect.Height);
        AppendChild(parent, root);
        var stack = new Stack<(int Src, int Dst, int Next)>();
        stack.Push((src, root, _first[src]));
        while (stack.Count > 0)
        {
            (int s, int d, int next) = stack.Pop();
            if (next < 0)
            {
                continue;
            }

            stack.Push((s, d, _next[next]));
            if (containedBy >= 0 && (FragmentKind)_kind[next] == FragmentKind.Box && Boxes.Make(_box[next]).IsPositionedOutside(Boxes.Make(containedBy)))
            {
                continue;
            }

            int copy = CopyOne(next);
            AppendChild(d, copy);
            stack.Push((next, copy, _first[next]));
        }

        return root;
    }

    private int CopyOne(int source)
    {
        if (_count == _kind.Length)
        {
            Grow();
        }

        int i = _count++;
        DropTableBorders(i);
        DropGapRules(i);
        _srcOf[i] = -1;
        _kind[i] = _kind[source];
        _traits[i] = (byte)(_traits[source] | (byte)FragmentTraits.Repeated);
        _anchorBox[i] = _anchorBox[source];
        _anchorAxes[i] = _anchorAxes[source];
        _box[i] = _box[source];
        _parent[i] = -1;
        _first[i] = -1;
        _last[i] = -1;
        _next[i] = -1;
        _prev[i] = -1;
        _nextOfBox[i] = -1;
        _textStart[i] = _textStart[source];
        _textLength[i] = _textLength[source];
        _run[i] = _run[source];
        _fragmentainer[i] = _fragmentainer[source];
        _x[i] = _x[source];
        _y[i] = _y[source];
        _w[i] = _w[source];
        _h[i] = _h[source];
        _baseline[i] = _baseline[source];
        CopyEdges(this, source, i);
        int b = _box[source];
        if ((FragmentKind)_kind[source] == FragmentKind.Box && b >= 0 && b < _boxLast.Length && _boxLast[b] >= 0)
        {
            _nextOfBox[_boxLast[b]] = i;
            _boxLast[b] = i;
        }

        return i;
    }

    internal void SetFragmentainer(int i, int index)
    {
        _copyShifted = true;
        _fragmentainer[i] = index;
    }

    internal void SetRaw(int i, Rect rect, Insets border, Insets padding)
    {
        _copyShifted = true;
        _x[i] = rect.X;
        _y[i] = rect.Y;
        PutSize(i, rect.Width, rect.Height);
        PutBorder(i, border);
        PutPadding(i, padding);
    }

    internal void SetOverflowRaw(int i, Rect overflow)
    {
        _copyShifted = true;
        PutOverflow(i, overflow);
    }

    internal void SetKindFlag(int i, FragmentTraits traits)
    {
        _copyShifted = true;
        _traits[i] = (byte)traits;
    }
}
