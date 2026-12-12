namespace OneRender.Layout;

public sealed partial class FragmentTree
{
    // Helpers for a layout that changed the outer size of one box and made room for it (or took room back) without laying the boxes around it out again:
    // the siblings after it move along their parent's block axis, and the ancestors get the size, overflow and baseline their children now give them.

    /// <summary>The <see cref="Version"/> of the last layout that moved siblings of a box whose size changed; meaningful while it equals <see cref="Version"/>.</summary>
    internal int ShiftVersion { get; private set; } = -1;

    /// <summary>Notes that the layout that produced the current <see cref="Version"/> moved siblings.</summary>
    internal void MarkShifted() => ShiftVersion = _version;

    /// <summary>Moves fragment <paramref name="first"/> and every sibling after it by <paramref name="dy"/> along the parent's block axis.</summary>
    internal void ShiftSiblingsFrom(int first, double dy)
    {
        for (int s = first; s >= 0; s = _next[s])
        {
            _y[s] += dy;
        }
    }

    /// <summary>Gives the fragment another size, scrollable overflow and baseline; its position, edges and children are not touched.</summary>
    internal void SetOuterResult(int i, double w, double h, Rect overflow, double baseline)
    {
        _w[i] = w;
        _h[i] = h;
        _baseline[i] = baseline;
        if (_ox[i] == 0 && overflow.Equals(new Rect(0, 0, w, h)))
        {
            return;
        }

        OverflowSlotOf(i) = overflow;
    }

    internal double XOf(int i) => _x[i];

    internal double YOf(int i) => _y[i];

    internal double WidthOf(int i) => _w[i];

    internal double HeightOf(int i) => _h[i];
}
