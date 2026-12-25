using OneRender.Style;

namespace OneRender.Layout;

/// <summary>The border styles and colors a box paints in the collapsing border model (CSS2 §17.6.2): the winners of the conflict resolution on each side.</summary>
internal struct TableBorderPaint
{
    public BorderStyleKind StyleTop, StyleRight, StyleBottom, StyleLeft;
    public ColorValue ColorTop, ColorRight, ColorBottom, ColorLeft;

    /// <summary>
    /// For a table: the sides whose outer border differs along the side (bit 0 top, 1 right, 2 bottom, 3 left). Its box draws nothing on them;
    /// the outer cells draw their own outer halves instead. Zero for other boxes.
    /// </summary>
    public byte Segmented;

    /// <summary>For a cell: how far its own border reaches outside its box on each side the table segmented, in px (CSS2 §17.6.2: half of the border centred on the grid line).</summary>
    public float OuterTop, OuterRight, OuterBottom, OuterLeft;
}

public sealed partial class FragmentTree
{
    private int[] _tbIndex = [];
    private TableBorderPaint[] _tb = new TableBorderPaint[4];
    private int _tbCount;

    private void ClearTableBorders()
    {
        if (_tbCount > 0)
        {
            Array.Fill(_tbIndex, -1);
            _tbCount = 0;
        }
    }

    // A fragment index is reused after Truncate (a discarded trial layout) and is only meaningful for the fragment written last.
    // Winners recorded for the old occupant of the slot must not be painted for the new one: they would replace the new box's own
    // borders and radii (CSS2 §17.6.2 applies to table cells and the table only).
    private void DropTableBorders(int fragment)
    {
        if (_tbCount > 0 && fragment < _tbIndex.Length)
        {
            _tbIndex[fragment] = -1;
        }
    }

    private void CopyTableBorders(FragmentTree source, int s, int d)
    {
        if (source._tbCount > 0 && s < source._tbIndex.Length && source._tbIndex[s] >= 0)
        {
            TableBorderPaint paint = source._tb[source._tbIndex[s]];
            SetTableBorders(d, in paint);
        }
    }

    /// <summary>Records the collapsed-border winners that fragment <paramref name="fragment"/> paints instead of its own style's borders.</summary>
    internal void SetTableBorders(int fragment, in TableBorderPaint paint)
    {
        if (fragment >= _tbIndex.Length)
        {
            int old = _tbIndex.Length;
            Array.Resize(ref _tbIndex, Math.Max(fragment + 1, Math.Max(64, old * 2)));
            Array.Fill(_tbIndex, -1, old, _tbIndex.Length - old);
        }

        int slot = _tbIndex[fragment];
        if (slot < 0)
        {
            if (_tbCount == _tb.Length)
            {
                Array.Resize(ref _tb, _tbCount * 2);
            }

            slot = _tbCount++;
            _tbIndex[fragment] = slot;
        }

        _tb[slot] = paint;
    }

    internal bool TryGetTableBorders(int fragment, out TableBorderPaint paint)
    {
        if (_tbCount > 0 && fragment < _tbIndex.Length && _tbIndex[fragment] >= 0)
        {
            paint = _tb[_tbIndex[fragment]];
            return true;
        }

        paint = default;
        return false;
    }
}
