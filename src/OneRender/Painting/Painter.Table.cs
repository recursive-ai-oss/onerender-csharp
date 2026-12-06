using OneRender.Layout;
using OneRender.Style;
using OneRender.Tree;

namespace OneRender.Painting;

public sealed partial class Painter
{
    // CSS2 §17.6.2: a cell or table in the collapsing border model draws the borders that won the conflict on its sides, in the widths
    // layout gave it (half of each shared border). Returns false when the box has no such borders.
    private bool PaintTableBorders(int f, RectF rect, bool deferred = false)
    {
        if (!_tree.TryGetTableBorders(f, out TableBorderPaint p))
        {
            return false;
        }

        if (!deferred && BorderTableOf(f) is int table && _bordersLater[table] && _ownerFor[f] == _ownerFor[table])
        {
            // Drawn with the table's other collapsed borders, after the blocks inside it.
            return true;
        }

        Insets b = _tree.BorderOf(f);
        PaintColor cur = PaintColor.Black;
        BorderSide top = TableSide(b.Top, p.StyleTop, p.ColorTop, cur);
        BorderSide right = TableSide(b.Right, p.StyleRight, p.ColorRight, cur);
        BorderSide bottom = TableSide(b.Bottom, p.StyleBottom, p.ColorBottom, cur);
        BorderSide left = TableSide(b.Left, p.StyleLeft, p.ColorLeft, cur);
        if (p.Segmented != 0)
        {
            // The outer cells draw these sides (see TableBorderPaint.Segmented); the table keeps their width but paints nothing there.
            if ((p.Segmented & 1) != 0) { top = new BorderSide(top.Width, BorderStyle.None, top.Color); }
            if ((p.Segmented & 2) != 0) { right = new BorderSide(right.Width, BorderStyle.None, right.Color); }
            if ((p.Segmented & 4) != 0) { bottom = new BorderSide(bottom.Width, BorderStyle.None, bottom.Color); }
            if ((p.Segmented & 8) != 0) { left = new BorderSide(left.Width, BorderStyle.None, left.Color); }
        }

        if (top.Width > 0 || right.Width > 0 || bottom.Width > 0 || left.Width > 0)
        {
            _list.DrawBorder(Id(f, 1), rect, default, top, right, bottom, left);
            PaintEmptyRowReach(f, rect, in top, in bottom);
        }

        if (p.OuterTop > 0 || p.OuterRight > 0 || p.OuterBottom > 0 || p.OuterLeft > 0)
        {
            // This cell lies on a side of the table where the outer border changes along the side: it draws its own outer half (CSS2 §17.6.2).
            var none = new BorderSide(0, BorderStyle.None, PaintColor.Black);
            // The outer half of a border ends where the neighbouring cell's border half begins: its end reaches over that half too, so the corner
            // where a border between two cells meets the table's edge is filled even when the neighbour draws nothing along the edge.
            float el = (float)b.Left, er = (float)b.Right, et = (float)b.Top, eb = (float)b.Bottom;
            if (p.OuterTop > 0) { PaintOuterHalf(f, 0, new RectF(rect.X - el, rect.Y - p.OuterTop, rect.Width + el + er, p.OuterTop), TableSide(p.OuterTop, p.StyleTop, p.ColorTop, cur), none, none, none); }
            if (p.OuterBottom > 0) { PaintOuterHalf(f, 1, new RectF(rect.X - el, rect.Bottom, rect.Width + el + er, p.OuterBottom), none, none, TableSide(p.OuterBottom, p.StyleBottom, p.ColorBottom, cur), none); }
            if (p.OuterLeft > 0) { PaintOuterHalf(f, 2, new RectF(rect.X - p.OuterLeft, rect.Y - et, p.OuterLeft, rect.Height + et + eb), none, none, none, TableSide(p.OuterLeft, p.StyleLeft, p.ColorLeft, cur)); }
            if (p.OuterRight > 0) { PaintOuterHalf(f, 3, new RectF(rect.Right, rect.Y - et, p.OuterRight, rect.Height + et + eb), none, TableSide(p.OuterRight, p.StyleRight, p.ColorRight, cur), none, none); }
        }

        return true;
    }

    private void PaintOuterHalf(int cell, int k, RectF area, BorderSide top, BorderSide right, BorderSide bottom, BorderSide left)
    {
        if (top.Width > 0 || right.Width > 0 || bottom.Width > 0 || left.Width > 0)
        {
            _list.DrawBorder(Id2(cell, 47, k), area, default, top, right, bottom, left);
        }
    }

    // CSS2 §17.6.2: a collapsed border is centred on its grid line, so across a row with no cells it still reaches its full width. A cell only
    // draws its own half inside its box, so where empty rows lie between it and the next row with cells the part of the border that falls in
    // them is drawn here, as far as the border reaches (half its width) and no farther than the next row.
    private void PaintEmptyRowReach(int cell, RectF rect, in BorderSide top, in BorderSide bottom)
    {
        int row = _tree.ParentOf(cell);
        if (row < 0 || (FragmentKind)_tree.KindOf(row) != FragmentKind.Box || _boxes.Make(_tree.BoxOf(row)).Context != FormattingContext.TableRow)
        {
            return;
        }

        int parent = _tree.ParentOf(row);
        if (parent < 0)
        {
            return;
        }

        double cellTop = _absY[cell], cellBottom = _absY[cell] + _tree.BorderBoxOf(cell).Height;
        double prevEdge = double.NaN, nextEdge = double.NaN;
        bool after = false;
        for (int s = _tree.FirstChildOf(parent); s >= 0; s = _tree.NextSiblingOf(s))
        {
            if (s == row)
            {
                after = true;
                continue;
            }

            if ((FragmentKind)_tree.KindOf(s) != FragmentKind.Box || _boxes.Make(_tree.BoxOf(s)).Context != FormattingContext.TableRow || _tree.FirstChildOf(s) < 0)
            {
                continue;
            }

            if (!after)
            {
                prevEdge = _absY[s] + _tree.BorderBoxOf(s).Height;
            }
            else
            {
                nextEdge = _absY[s];
                break;
            }
        }

        if (bottom.Width > 0 && bottom.Style == BorderStyle.Solid && !double.IsNaN(nextEdge) && nextEdge > cellBottom + 0.001)
        {
            double reach = Math.Min(bottom.Width, nextEdge - cellBottom);
            _list.FillRect(Id2(cell, 46, 0), new RectF(rect.X, rect.Bottom, rect.Width, (float)reach), bottom.Color);
        }

        if (top.Width > 0 && top.Style == BorderStyle.Solid && !double.IsNaN(prevEdge) && cellTop > prevEdge + 0.001)
        {
            double reach = Math.Min(top.Width, cellTop - prevEdge);
            _list.FillRect(Id2(cell, 46, 1), new RectF(rect.X, rect.Y - (float)reach, rect.Width, (float)reach), top.Color);
        }
    }

    // The nearest table fragment above a cell, row group, row or the table itself; -1 when none within the table structure.
    private int? BorderTableOf(int f)
    {
        for (int a = f, depth = 0; a >= 0 && depth < 4; a = _tree.ParentOf(a), depth++)
        {
            if ((FragmentKind)_tree.KindOf(a) == FragmentKind.Box && _tree.BoxOf(a) is int b && b >= 0 && _boxes.Make(b).Context == FormattingContext.Table)
            {
                return a;
            }
        }

        return null;
    }

    // The table's own collapsed border and its cells', in tree order, as the one entry CSS Position 4 puts in front of the table's blocks.
    private void PaintCollapsedBorders(int table)
    {
        int f = table;
        while (f >= 0)
        {
            if ((FragmentKind)_tree.KindOf(f) == FragmentKind.Box && _hid[f] == 0 && (f == table || (!IsNestedTable(f) && _ownerFor[f] == _ownerFor[table])) && _tree.TryGetTableBorders(f, out _))
            {
                int box = _tree.BoxOf(f);
                if (box >= 0)
                {
                    ref readonly ComputedValues v = ref _boxes.Make(box).Values;
                    if (v.Visibility == VisibilityKind.Visible)
                    {
                        BoxGeometry g = GeometryOf(f, in v);
                        PaintTableBorders(f, g.Border, deferred: true);
                    }
                }
            }

            // Pre-order walk of the table's subtree, not entering a nested table.
            int c = f == table || !IsNestedTable(f) ? _tree.FirstChildOf(f) : -1;
            if (c >= 0)
            {
                f = c;
                continue;
            }

            while (f >= 0 && f != table)
            {
                int next = _tree.NextSiblingOf(f);
                if (next >= 0)
                {
                    f = next;
                    break;
                }

                f = _tree.ParentOf(f);
            }

            if (f == table)
            {
                return;
            }
        }
    }

    private bool IsNestedTable(int f) => (FragmentKind)_tree.KindOf(f) == FragmentKind.Box && _tree.BoxOf(f) is int b && b >= 0 && _boxes.Make(b).Context == FormattingContext.Table;

    private BorderSide TableSide(double width, BorderStyleKind style, ColorValue color, PaintColor current) =>
        new(SnapWidth(SideWidth(width, style)), MapStyle(style), ToColor(color, current));
}
