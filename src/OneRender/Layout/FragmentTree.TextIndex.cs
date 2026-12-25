namespace OneRender.Layout;

// The text fragments of each box, in slot order, for the geometry queries: a script or an observer asks about one text node at a time, many
// times between two layouts, and a search of the whole tree for each makes a pass over a page's text cost texts times fragments. The index is
// made when first asked for and again after the tree changed, so a page that never asks pays nothing and no layout has to keep it up to date.
// It relies on what the hit tester's index relies on: every change of the tree moves Version or Count.
public sealed partial class FragmentTree
{
    private int[] _textHead = []; // by box: the first text fragment of the box, or -1
    private int[] _textNext = []; // by fragment: the next text fragment of the same box, or -1
    private int _textIndexVersion = -1;
    private int _textIndexCount;

    /// <summary>The first text fragment of a box in slot order, or -1; follow with <see cref="NextTextOf"/>.</summary>
    internal int FirstTextOf(int box)
    {
        if (_textIndexVersion != _version || _textIndexCount != _count)
        {
            IndexText();
        }

        return (uint)box < (uint)_textHead.Length ? _textHead[box] : -1;
    }

    /// <summary>The text fragment of the same box after <paramref name="fragment"/>, one that <see cref="FirstTextOf"/> or this gave, or -1.</summary>
    internal int NextTextOf(int fragment) => _textNext[fragment];

    private void IndexText()
    {
        int boxes = Boxes.Count;
        if (_textHead.Length < boxes)
        {
            _textHead = new int[Math.Max(boxes, _textHead.Length * 2)];
        }

        // As large as the tree's own columns, so that it grows only when they do.
        if (_textNext.Length < _count)
        {
            _textNext = new int[_kind.Length];
        }

        Array.Fill(_textHead, -1);
        for (int i = _count - 1; i >= 0; i--)
        {
            if (_kind[i] != (byte)FragmentKind.Text)
            {
                continue;
            }

            int box = _box[i];
            if ((uint)box < (uint)_textHead.Length)
            {
                _textNext[i] = _textHead[box];
                _textHead[box] = i;
            }
        }

        _textIndexVersion = _version;
        _textIndexCount = _count;
    }
}
