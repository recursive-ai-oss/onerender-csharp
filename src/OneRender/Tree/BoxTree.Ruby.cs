using OneRender.Style;

namespace OneRender.Tree;

// CSS Ruby Layout 1 section 2.2 (anonymous box generation), 2.3 (annotation pairing) and 3.1 (interlinear layout).
//
// A ruby container is built as an inline box whose children are the pieces of the markup. When the container is finished, its
// children are regrouped into ruby segments, each segment is paired into columns, and every column (or, where an annotation spans
// several bases, every group of columns) becomes an anonymous inline-table: one row for the bases, a row above or below it for each
// annotation level. The table gives the column sizing the specification describes (each column as wide as its widest member, spanning
// annotations widening the columns they cover) and each base and annotation is a cell. Line layout then treats the table as an atomic
// inline whose baseline is the base row's and whose annotation rows do not count towards the height of the line (section 3.6).
public sealed partial class BoxTree
{
    private enum RubyRole : byte
    {
        Base,
        Text,
        BaseContainer,
        TextContainer,
        Content,
        Space,
        OutOfFlow,
    }

    private enum RubyEntryType : byte
    {
        Base,
        Annotation,
        BaseContainer,
        AnnotationContainer,
        Space,
        OutOfFlow,
        Gone,
    }

    private struct RubyEntry
    {
        public RubyEntryType Type;
        public int Box;    // the box, or the first box of a run of white space
        public int Tail;   // the last box of a run of white space
        public bool Anon;  // an anonymous base or annotation wrapped around content
        public bool Space; // a base or annotation that holds only white space
    }

    private sealed class RubyLevel
    {
        public readonly List<RubyEntry> Units = [];
        public bool Span;
        public int Index;
        public int Container = -1;
    }

    private sealed class RubySegment
    {
        public readonly List<RubyEntry> Bases = [];
        public readonly List<RubyLevel> Levels = [];
        public bool Explicit;
    }

    private struct RubyCol
    {
        public RubyEntry? Base;
        public RubyEntry?[] Notes;
    }

    private int _rubyBoxes;
    private readonly Dictionary<int, int> _rubyHome = [];

    /// <summary>The positioned ruby base container a column table's bases came from, or -1.</summary>
    internal int RubyPositionedContainerOf(int table)
    {
        if (_rubyHome.Count == 0)
        {
            return -1;
        }

        for (int row = _first[table]; row >= 0; row = _next[row])
        {
            for (int cell = _first[row]; cell >= 0; cell = _next[cell])
            {
                if (_rubyHome.TryGetValue(cell, out int home))
                {
                    return home;
                }
            }
        }

        return -1;
    }

    /// <summary>True when the tree holds a box built by ruby layout; edits to such boxes generate the tree again.</summary>
    private bool HasRuby => _rubyBoxes > 0;

    // CSS Ruby 1 section 3.3: margin, padding and border do not apply to base containers and annotation containers.
    private void StripBoxModel(int box)
    {
        ComputedValues cv = Styled.Styles[new StyleId(_style[box])];
        cv.MarginTop = cv.MarginRight = cv.MarginBottom = cv.MarginLeft = Length.Zero;
        cv.PaddingTop = cv.PaddingRight = cv.PaddingBottom = cv.PaddingLeft = Length.Zero;
        cv.BorderTopWidth = cv.BorderRightWidth = cv.BorderBottomWidth = cv.BorderLeftWidth = 0;
        cv.BorderTopStyle = cv.BorderRightStyle = cv.BorderBottomStyle = cv.BorderLeftStyle = BorderStyleKind.None;
        _style[box] = Styled.Styles.Derive(new StyleId(_style[box]), in cv).Index;
        _flags[box] |= (ushort)BoxTraits.RubyPart;
    }

    private bool InRubyContext(int box)
    {
        DisplayType d = Styled.Styles[new StyleId(_style[box])].Display;
        return d.IsRubyInternal || d is { Outside: OuterDisplay.Inline, Inside: InnerDisplay.Ruby };
    }

    // CSS Ruby 1 section 2.2: a run of ruby parts (and the white space between them) outside any ruby container is wrapped in an anonymous one.
    private void WrapOrphanRuby(int parent)
    {
        _flags[parent] &= unchecked((ushort)~(ushort)BoxTraits.RubyOrphans);
        var kids = new List<int>();
        for (int c = _first[parent]; c >= 0; c = _next[c])
        {
            kids.Add(c);
        }

        int i = 0;
        while (i < kids.Count)
        {
            if (RoleOf(kids[i], 0) is not (RubyRole.Base or RubyRole.Text or RubyRole.BaseContainer or RubyRole.TextContainer))
            {
                i++;
                continue;
            }

            int last = i;
            int j = i + 1;
            while (j < kids.Count && (RoleOf(kids[j], 0) is RubyRole.Base or RubyRole.Text or RubyRole.BaseContainer or RubyRole.TextContainer or RubyRole.Space || IsWhiteSpaceOnlyText(kids[j])))
            {
                if (RoleOf(kids[j], 0) != RubyRole.Space && !IsWhiteSpaceOnlyText(kids[j]))
                {
                    last = j;
                }

                j++;
            }

            int anon = WrapRunAs(parent, kids[i], kids[last], BoxKind.Inline, BoxLevel.Inline, FormattingContext.None, new DisplayType(OuterDisplay.Inline, InnerDisplay.Ruby));
            if (anon >= 0)
            {
                FixupRuby(anon);
            }

            i = last + 1;
        }
    }

    // Whether a box's block children are inlinized: it is a ruby box, or an inline box inside one.
    private bool InlinizedByRuby(int box)
    {
        for (int b = box; b >= 0 && (BoxKind)_kind[b] == BoxKind.Inline; b = _parent[b])
        {
            if (InRubyContext(b))
            {
                return true;
            }
        }

        return false;
    }

    private bool InRuby(int box)
    {
        for (int b = box; b >= 0; b = _parent[b])
        {
            if (((BoxTraits)_flags[b] & BoxTraits.RubyPart) != 0)
            {
                return true;
            }
        }

        return false;
    }

    private RubyRole RoleOf(int c, int context)
    {
        if (((BoxTraits)_flags[c] & BoxTraits.OutOfFlow) != 0)
        {
            return RubyRole.OutOfFlow;
        }

        var kind = (BoxKind)_kind[c];
        if (kind == BoxKind.Text)
        {
            return IsCollapsibleWhiteSpace(c) ? RubyRole.Space : RubyRole.Content;
        }

        if (kind != BoxKind.Inline)
        {
            return RubyRole.Content;
        }

        DisplayType d = Styled.Styles[new StyleId(_style[c])].Display;
        RubyRole role = d.Inside switch
        {
            InnerDisplay.RubyBase => RubyRole.Base,
            InnerDisplay.RubyText => RubyRole.Text,
            InnerDisplay.RubyBaseContainer => RubyRole.BaseContainer,
            InnerDisplay.RubyTextContainer => RubyRole.TextContainer,
            _ => RubyRole.Content,
        };
        if (context == 1 && role is RubyRole.Text or RubyRole.BaseContainer or RubyRole.TextContainer)
        {
            return RubyRole.Content; // not a base level box inside a base container
        }

        if (context == 2 && role is RubyRole.Base or RubyRole.BaseContainer or RubyRole.TextContainer)
        {
            return RubyRole.Content;
        }

        return role;
    }

    // Whether a base or annotation holds nothing but one space, bare or inside a chain of single inline boxes.
    private bool IsLoneSpace(int box)
    {
        int c = box;
        for (int depth = 0; depth < 8; depth++)
        {
            int kid = _first[c];
            if (kid < 0 || _next[kid] >= 0)
            {
                return false;
            }

            if ((BoxKind)_kind[kid] == BoxKind.Text)
            {
                ReadOnlySpan<char> t = Styled.TextOf(_node[kid]);
                return t.Length == 1 && t[0] == ' ';
            }

            if ((BoxKind)_kind[kid] != BoxKind.Inline)
            {
                return false;
            }

            c = kid;
        }

        return false;
    }

    // A lone space in a base or annotation keeps its width instead of collapsing away at the start of the cell's line (section 2.2).
    private void KeepSpace(int cell)
    {
        var stack = new Stack<int>();
        stack.Push(cell);
        while (stack.Count > 0)
        {
            int b = stack.Pop();
            ComputedValues v = Styled.Styles[new StyleId(_style[b])];
            v.WhiteSpaceCollapse = WhiteSpaceCollapseKind.BreakSpaces; // as white-space: break-spaces: the space keeps its width at the end of its line
            _style[b] = Styled.Styles.Derive(new StyleId(_style[b]), in v).Index;
            for (int t = _first[b]; t >= 0; t = _next[t])
            {
                stack.Push(t);
            }
        }
    }

    // Text of nothing but white space, collapsible or preserved: it joins the run of ruby parts around it (section 2.2).
    private bool IsWhiteSpaceOnlyText(int c)
    {
        if ((BoxKind)_kind[c] != BoxKind.Text)
        {
            return false;
        }

        foreach (char ch in Styled.TextOf(_node[c]))
        {
            if (ch is not (' ' or '\t' or '\n' or '\r' or '\f'))
            {
                return false;
            }
        }

        return true;
    }

    // Whether the box is a ruby base, annotation or container element, whatever it is made of.
    private bool IsRubyPart(int c)
    {
        if ((BoxKind)_kind[c] != BoxKind.Inline || ((BoxTraits)_flags[c] & BoxTraits.OutOfFlow) != 0)
        {
            return false;
        }

        return Styled.Styles[new StyleId(_style[c])].Display.Inside is InnerDisplay.RubyBase or InnerDisplay.RubyText or InnerDisplay.RubyBaseContainer or InnerDisplay.RubyTextContainer;
    }

    private static DisplayType CellDisplay => new(OuterDisplay.TableInternal, InnerDisplay.TableCell);

    // Wraps a run of sibling boxes in an anonymous table cell standing in for a ruby base or annotation.
    private int WrapRubyRun(int parent, int head, int tail)
    {
        int cell = WrapRunAs(parent, head, tail, FormattingContext.TableCell, CellDisplay);
        if (cell >= 0)
        {
            _childLayout[cell] = (byte)ChildLayout.Inline;
            _flags[cell] |= (ushort)BoxTraits.RubyPart;
            _rubyBoxes++;
        }

        return cell;
    }

    // The entries of a ruby container (context 0), a ruby base container (1) or a ruby annotation container (2): the typed children,
    // with content runs wrapped in anonymous bases or annotations, and the white space between them classified (section 2.2).
    private List<RubyEntry> RubyEntries(int parent, int context)
    {
        var kids = new List<int>();
        for (int c = _first[parent]; c >= 0; c = _next[c])
        {
            kids.Add(c);
        }

        if (context != 0)
        {
            // CSS Ruby 1 section 2.2: a ruby part that is not allowed where it stands (an annotation inside a base container, a base
            // inside an annotation container) is wrapped, with the parts next to it, in an anonymous ruby container.
            for (int k = 0; k < kids.Count; k++)
            {
                if (!IsRubyPart(kids[k]) || RoleOf(kids[k], context) != RubyRole.Content)
                {
                    continue;
                }

                int last = k;
                while (last + 1 < kids.Count && IsRubyPart(kids[last + 1]) && RoleOf(kids[last + 1], context) == RubyRole.Content)
                {
                    last++;
                }

                int anon = WrapRunAs(parent, kids[k], kids[last], BoxKind.Inline, BoxLevel.Inline, FormattingContext.None, new DisplayType(OuterDisplay.Inline, InnerDisplay.Ruby));
                if (anon >= 0)
                {
                    FixupRuby(anon);
                    kids.RemoveRange(k + 1, last - k);
                    kids[k] = anon;
                }
            }
        }

        var entries = new List<RubyEntry>();
        int i = 0;
        while (i < kids.Count)
        {
            int c = kids[i];
            RubyRole role = RoleOf(c, context);
            switch (role)
            {
                case RubyRole.OutOfFlow:
                    entries.Add(new RubyEntry { Type = RubyEntryType.OutOfFlow, Box = c });
                    i++;
                    break;
                case RubyRole.Base:
                    entries.Add(new RubyEntry { Type = RubyEntryType.Base, Box = c });
                    if (IsLoneSpace(c))
                    {
                        KeepSpace(c);
                    }

                    i++;
                    break;
                case RubyRole.Text:
                    entries.Add(new RubyEntry { Type = RubyEntryType.Annotation, Box = c });
                    if (IsLoneSpace(c))
                    {
                        KeepSpace(c);
                    }

                    i++;
                    break;
                case RubyRole.BaseContainer:
                    entries.Add(new RubyEntry { Type = RubyEntryType.BaseContainer, Box = c });
                    i++;
                    break;
                case RubyRole.TextContainer:
                    entries.Add(new RubyEntry { Type = RubyEntryType.AnnotationContainer, Box = c });
                    i++;
                    break;
                default:
                {
                    int j = i;
                    bool content = false;
                    while (j < kids.Count && RoleOf(kids[j], context) is RubyRole.Content or RubyRole.Space)
                    {
                        content |= RoleOf(kids[j], context) == RubyRole.Content;
                        j++;
                    }

                    if (content)
                    {
                        int cell = WrapRubyRun(parent, kids[i], kids[j - 1]);
                        if (cell >= 0)
                        {
                            entries.Add(new RubyEntry { Type = context == 2 ? RubyEntryType.Annotation : RubyEntryType.Base, Box = cell, Anon = true });
                        }
                    }
                    else
                    {
                        entries.Add(new RubyEntry { Type = RubyEntryType.Space, Box = kids[i], Tail = kids[j - 1] });
                    }

                    i = j;
                    break;
                }
            }
        }

        ResolveRubySpace(parent, entries);
        return entries;
    }

    private static int RubyNeighbour(List<RubyEntry> entries, int from, int step)
    {
        for (int k = from + step; k >= 0 && k < entries.Count; k += step)
        {
            if (entries[k].Type is not (RubyEntryType.OutOfFlow or RubyEntryType.Gone))
            {
                return k;
            }
        }

        return -1;
    }

    // Section 2.2: leading and trailing white space and white space between levels is dropped; white space between two bases (or two
    // annotations) is a base (or annotation) of its own; anything else stands in a segment of its own.
    private void ResolveRubySpace(int parent, List<RubyEntry> entries)
    {
        for (int k = 0; k < entries.Count; k++)
        {
            RubyEntry e = entries[k];
            if (e.Type != RubyEntryType.Space)
            {
                continue;
            }

            int p = RubyNeighbour(entries, k, -1), n = RubyNeighbour(entries, k, 1);
            bool sole = p < 0 && n < 0;
            RubyEntryType pt = p >= 0 ? entries[p].Type : RubyEntryType.Gone;
            RubyEntryType nt = n >= 0 ? entries[n].Type : RubyEntryType.Gone;
            bool remove = sole || (p < 0 || n < 0)
                || nt == RubyEntryType.AnnotationContainer
                || nt == RubyEntryType.Annotation && pt != RubyEntryType.Annotation;
            if (remove)
            {
                for (int c = e.Box; c >= 0;)
                {
                    int next = c == e.Tail ? -1 : _next[c];
                    Discard(c);
                    c = next;
                }

                e.Type = RubyEntryType.Gone;
                entries[k] = e;
                continue;
            }

            int cell = WrapRubyRun(parent, e.Box, e.Tail);
            if (cell < 0)
            {
                e.Type = RubyEntryType.Gone;
                entries[k] = e;
                continue;
            }

            e.Box = cell;
            e.Anon = true;
            e.Space = true;
            if (pt == RubyEntryType.Base && nt == RubyEntryType.Base)
            {
                e.Type = RubyEntryType.Base;
                // A single space between two bases is a base of its own and keeps its width (section 2.2); longer runs collapse away as before.
                if (IsLoneSpace(cell))
                {
                    KeepSpace(cell);
                }
            }
            else if (pt == RubyEntryType.Annotation && nt == RubyEntryType.Annotation)
            {
                e.Type = RubyEntryType.Annotation;
                if (IsLoneSpace(cell))
                {
                    KeepSpace(cell);
                }
            }
            else
            {
                e.Type = RubyEntryType.BaseContainer; // inter-segment white space: a segment of its own with one blank base
            }

            entries[k] = e;
        }
    }

    // The units of an explicit ruby base or annotation container: its bases or annotations in order.
    private List<RubyEntry> RubyUnits(int container, int context)
    {
        List<RubyEntry> entries = RubyEntries(container, context);
        var units = new List<RubyEntry>();
        foreach (RubyEntry e in entries)
        {
            if (e.Type is RubyEntryType.Base or RubyEntryType.Annotation)
            {
                units.Add(e);
            }
            else if (e.Type == RubyEntryType.BaseContainer && e.Space)
            {
                units.Add(e);
            }
        }

        _childLayout[container] = (byte)ChildLayout.Empty;
        StripBoxModel(container);
        if (Styled.Styles[new StyleId(_style[container])].Position != PositionKind.Static)
        {
            // The bases leave their container for the column tables, but what is positioned inside them is still contained by it.
            foreach (RubyEntry u in units)
            {
                _rubyHome[u.Box] = container;
            }
        }

        return units;
    }

    private void FixupRuby(int ruby)
    {
        // CSS Transforms 1 section 2: a ruby container is not a transformable element.
        ComputedValues own = Styled.Styles[new StyleId(_style[ruby])];
        if (own.Display.Outside == OuterDisplay.Inline && !own.Transform.IsNone | !own.Translate.IsNone | !own.Rotate.IsNone | !own.Scale.IsNone)
        {
            own.Transform = own.Translate = own.Rotate = own.Scale = TransformSpec.None;
            _style[ruby] = Styled.Styles.Derive(new StyleId(_style[ruby]), in own).Index;
        }

        List<RubyEntry> entries = RubyEntries(ruby, 0);
        var plan = new List<object>();
        RubySegment? cur = null;
        bool openImplicitLevel = false;
        foreach (RubyEntry e in entries)
        {
            switch (e.Type)
            {
                case RubyEntryType.OutOfFlow:
                case RubyEntryType.Gone:
                    break;
                case RubyEntryType.Base:
                    if (cur is null || cur.Levels.Count > 0 || cur.Explicit)
                    {
                        cur = new RubySegment();
                        plan.Add(cur);
                    }

                    cur.Bases.Add(e);
                    openImplicitLevel = false;
                    break;
                case RubyEntryType.BaseContainer:
                {
                    cur = new RubySegment { Explicit = true };
                    plan.Add(cur);
                    if (e.Space)
                    {
                        cur.Bases.Add(e);
                    }
                    else
                    {
                        cur.Bases.AddRange(RubyUnits(e.Box, 1));
                    }

                    openImplicitLevel = false;
                    break;
                }

                case RubyEntryType.Annotation:
                {
                    if (cur is null)
                    {
                        cur = new RubySegment { Explicit = true };
                        plan.Add(cur);
                    }

                    if (!openImplicitLevel)
                    {
                        cur.Levels.Add(new RubyLevel { Index = cur.Levels.Count });
                        openImplicitLevel = true;
                    }

                    cur.Levels[^1].Units.Add(e);
                    break;
                }

                case RubyEntryType.AnnotationContainer:
                {
                    if (cur is null)
                    {
                        cur = new RubySegment { Explicit = true };
                        plan.Add(cur);
                    }

                    var level = new RubyLevel { Index = cur.Levels.Count, Container = e.Box };
                    level.Units.AddRange(RubyUnits(e.Box, 2));
                    // Section 2.3.2: a container holding one anonymous annotation pairs it with every base of the segment.
                    level.Span = level.Units.Count == 1 && level.Units[0].Anon && !level.Units[0].Space;
                    cur.Levels.Add(level);
                    openImplicitLevel = false;
                    break;
                }
            }
        }

        _flags[ruby] |= (ushort)BoxTraits.RubyPart;
        _rubyBoxes++;
        StyleId rubyStyle = new(_style[ruby]);
        foreach (object item in plan)
        {
            BuildRubySegment(ruby, rubyStyle, (RubySegment)item);
        }
    }

    private void BuildRubySegment(int ruby, StyleId rubyStyle, RubySegment seg)
    {
        int levelCount = seg.Levels.Count;
        var columns = new List<RubyCol>();
        var at = new int[levelCount];
        int pb = 0;
        while (true)
        {
            bool baseLeft = pb < seg.Bases.Count;
            bool noteLeft = false;
            for (int k = 0; k < levelCount; k++)
            {
                if (!seg.Levels[k].Span && at[k] < seg.Levels[k].Units.Count)
                {
                    noteLeft = true;
                }
            }

            if (!baseLeft && !noteLeft)
            {
                break;
            }

            var col = new RubyCol { Notes = new RubyEntry?[levelCount] };
            if (baseLeft && seg.Bases[pb].Space)
            {
                col.Base = seg.Bases[pb++];
                for (int k = 0; k < levelCount; k++)
                {
                    RubyLevel lv = seg.Levels[k];
                    if (!lv.Span && at[k] < lv.Units.Count && lv.Units[at[k]].Space)
                    {
                        col.Notes[k] = lv.Units[at[k]++];
                    }
                }
            }
            else
            {
                bool noteSpace = false;
                for (int k = 0; k < levelCount; k++)
                {
                    RubyLevel lv = seg.Levels[k];
                    noteSpace |= !lv.Span && at[k] < lv.Units.Count && lv.Units[at[k]].Space;
                }

                if (noteSpace)
                {
                    for (int k = 0; k < levelCount; k++)
                    {
                        RubyLevel lv = seg.Levels[k];
                        if (!lv.Span && at[k] < lv.Units.Count && lv.Units[at[k]].Space)
                        {
                            col.Notes[k] = lv.Units[at[k]++];
                        }
                    }
                }
                else
                {
                    if (baseLeft)
                    {
                        col.Base = seg.Bases[pb++];
                    }

                    for (int k = 0; k < levelCount; k++)
                    {
                        RubyLevel lv = seg.Levels[k];
                        if (!lv.Span && at[k] < lv.Units.Count && !lv.Units[at[k]].Space)
                        {
                            col.Notes[k] = lv.Units[at[k]++];
                        }
                    }
                }
            }

            columns.Add(col);
        }

        bool anySpan = false;
        foreach (RubyLevel lv in seg.Levels)
        {
            anySpan |= lv.Span;
        }

        if (columns.Count == 0)
        {
            if (!anySpan)
            {
                return;
            }

            columns.Add(new RubyCol { Notes = new RubyEntry?[levelCount] });
        }

        if (anySpan)
        {
            BuildRubyTable(ruby, rubyStyle, seg, columns, 0, columns.Count);
        }
        else
        {
            for (int c = 0; c < columns.Count; c++)
            {
                BuildRubyTable(ruby, rubyStyle, seg, columns, c, c + 1);
            }
        }
    }

    private bool RubyUnder(RubyLevel level, StyleId fallback)
    {
        StyleId sid = fallback;
        if (level.Container >= 0)
        {
            sid = new StyleId(_style[level.Container]);
        }
        byte p = Styled.Styles[sid].Ext.RubyPosition;
        bool second = (level.Index & 1) != 0;
        return p switch
        {
            0 => second,
            1 => !second,
            3 => true,
            _ => false,
        };
    }

    private void BuildRubyTable(int ruby, StyleId rubyStyle, RubySegment seg, List<RubyCol> columns, int from, int to)
    {
        StyledTree st = Styled;
        StyleId tableStyle = st.Styles.GetAnonymous(rubyStyle, new DisplayType(OuterDisplay.Inline, InnerDisplay.Table));
        int table = NewBox(BoxKind.Container, BoxLevel.Inline, FormattingContext.Table, BoxTraits.Anonymous | BoxTraits.RubyPart | BoxTraits.RubyColumn, tableStyle, -1, ruby);
        if (table < 0)
        {
            return;
        }

        _rubyBoxes++;
        _childLayout[table] = (byte)ChildLayout.Block;
        int span = to - from;
        var over = new List<RubyLevel>();
        var under = new List<RubyLevel>();
        foreach (RubyLevel lv in seg.Levels)
        {
            (RubyUnder(lv, rubyStyle) ? under : over).Add(lv);
        }

        // Outward from the base: the nearest level above sits directly over the base row, the next one over that.
        for (int i = over.Count - 1; i >= 0; i--)
        {
            NoteRow(table, rubyStyle, over[i], columns, from, to, span);
        }

        int baseRow = NewRubyRow(table, rubyStyle, BoxTraits.RubyBaseRow);
        if (baseRow >= 0)
        {
            for (int c = from; c < to; c++)
            {
                RubyEntry? b = columns[c].Base;
                if (b is { } be)
                {
                    PlaceCell(baseRow, rubyStyle, be.Box, 1);
                }
                else
                {
                    PlaceCell(baseRow, rubyStyle, -1, 1);
                }
            }
        }

        for (int i = 0; i < under.Count; i++)
        {
            NoteRow(table, rubyStyle, under[i], columns, from, to, span);
        }

        HoistFloats(ruby, table);
    }

    // A float inside a base or annotation floats in the line's block, not in the cell (a cell would make it a float of its own formatting
    // context, which a ruby does not do), so floats move out to stand before the column in the ruby container's inline content.
    private void HoistFloats(int ruby, int table)
    {
        for (int row = _first[table]; row >= 0; row = _next[row])
        {
            for (int cell = _first[row]; cell >= 0; cell = _next[cell])
            {
                int c = _first[cell];
                while (c >= 0)
                {
                    int next = _next[c];
                    if (IsFloat(c))
                    {
                        Unlink(c);
                        int before = _prev[table];
                        _parent[c] = ruby;
                        _prev[c] = before;
                        _next[c] = table;
                        _prev[table] = c;
                        if (before >= 0)
                        {
                            _next[before] = c;
                        }
                        else
                        {
                            _first[ruby] = c;
                        }
                    }

                    c = next;
                }

                _childLayout[cell] = (byte)(_first[cell] >= 0 ? ChildLayout.Inline : ChildLayout.Empty);
            }
        }
    }

    private int NewRubyRow(int table, StyleId rubyStyle, BoxTraits extra)
    {
        StyleId rowStyle = Styled.Styles.GetAnonymous(rubyStyle, new DisplayType(OuterDisplay.TableInternal, InnerDisplay.TableRow));
        int row = NewBox(BoxKind.Container, BoxLevel.Block, FormattingContext.TableRow, BoxTraits.Anonymous | BoxTraits.RubyPart | extra, rowStyle, -1, table);
        if (row >= 0)
        {
            _rubyBoxes++;
            _childLayout[row] = (byte)ChildLayout.Block;
        }

        return row;
    }

    private void NoteRow(int table, StyleId rubyStyle, RubyLevel level, List<RubyCol> columns, int from, int to, int span)
    {
        int row = NewRubyRow(table, rubyStyle, BoxTraits.None);
        if (row < 0)
        {
            return;
        }

        if (level.Span)
        {
            PlaceCell(row, rubyStyle, level.Units.Count > 0 ? level.Units[0].Box : -1, span);
            return;
        }

        for (int c = from; c < to; c++)
        {
            RubyEntry? n = columns[c].Notes[level.Index];
            if (n is { } hidden && columns[c].Base is { } own && BoxText(hidden.Box) is { Length: > 0 } t && t == BoxText(own.Box))
            {
                // CSS Ruby 1 section 2.4: an annotation with the exact text of its base is hidden, and takes no room.
                if (_parent[hidden.Box] >= 0)
                {
                    Unlink(hidden.Box);
                }

                n = null;
            }

            PlaceCell(row, rubyStyle, n is { } ne ? ne.Box : -1, 1);
        }
    }

    // The text of a box and its descendants, up to a length no real annotation reaches (this is document-path work, run once per ruby).
    private string BoxText(int box)
    {
        if (box < 0)
        {
            return string.Empty;
        }

        var sb = new System.Text.StringBuilder();
        var stack = new Stack<int>();
        stack.Push(box);
        while (stack.Count > 0 && sb.Length < 512)
        {
            int b = stack.Pop();
            if ((BoxKind)_kind[b] == BoxKind.Text)
            {
                sb.Append(Styled.TextOf(_node[b]));
                continue;
            }

            var kids = new List<int>();
            for (int k = _first[b]; k >= 0 && kids.Count < 4096; k = _next[k])
            {
                kids.Add(k);
            }

            for (int i = kids.Count - 1; i >= 0; i--)
            {
                stack.Push(kids[i]);
            }
        }

        return sb.ToString();
    }

    // Puts a base or annotation (box -1: an empty placeholder) into a row as a table cell.
    private void PlaceCell(int row, StyleId rubyStyle, int box, int colSpan)
    {
        StyledTree st = Styled;
        int cell = box;
        if (cell < 0)
        {
            StyleId blank = st.Styles.GetAnonymous(rubyStyle, CellDisplay);
            cell = NewBox(BoxKind.Container, BoxLevel.Block, FormattingContext.TableCell, BoxTraits.Anonymous | BoxTraits.RubyPart, blank, -1, row);
            if (cell < 0)
            {
                return;
            }

            _rubyBoxes++;
        }
        else
        {
            if (_parent[cell] >= 0)
            {
                Unlink(cell);
            }

            LinkLast(row, cell);
            _kind[cell] = (byte)BoxKind.Container;
            _level[cell] = (byte)BoxLevel.Block;
            _ctx[cell] = (byte)FormattingContext.TableCell;
            _flags[cell] |= (ushort)BoxTraits.RubyPart;
            _rubyBoxes++;
        }

        _childLayout[cell] = (byte)(_first[cell] >= 0 ? ChildLayout.Inline : ChildLayout.Empty);
        ComputedValues cv = st.Styles[new StyleId(_style[cell])];
        if (cv.Display.IsRubyInternal)
        {
            // CSS Containment 2 sections 3.2 and 3.3: no containment applies to ruby internal boxes. The cell this box becomes would take it,
            // so it is dropped along with the display value that said so.
            cv.Contain = default;
            cv.ContentVisibility = ContentVisibilityKind.Visible;
        }

        cv.Display = CellDisplay;
        cv.VerticalAlign = VerticalAlignKind.Baseline;
        cv.VerticalAlignOffset = Length.Zero;
        // Section 4.2: ruby-align spreads a base or annotation that is narrower than its column. The text of a cell is centred or
        // pushed to the start, or justified from edge to edge (space-between).
        switch (cv.Ext.RubyAlign)
        {
            case 1:
                cv.TextAlign = TextAlignKind.Start;
                cv.TextAlignLast = TextAlignLastKind.Auto;
                break;
            case 3:
                cv.TextAlign = TextAlignKind.Justify;
                cv.TextAlignLast = TextAlignLastKind.Justify;
                break;
            default:
                cv.TextAlign = TextAlignKind.Center;
                cv.TextAlignLast = TextAlignLastKind.Auto;
                break;
        }

        cv.TextIndent = Length.Zero;
        // CSS Transforms 1 section 2: ruby bases and annotations are not transformable elements.
        cv.Transform = TransformSpec.None;
        cv.Translate = TransformSpec.None;
        cv.Rotate = TransformSpec.None;
        cv.Scale = TransformSpec.None;
        _style[cell] = st.Styles.Derive(new StyleId(_style[cell]), in cv).Index;
        if (colSpan > 1)
        {
            _spanOverride[cell] = colSpan;
        }
    }

    private readonly Dictionary<int, int> _spanOverride = [];

    /// <summary>The number of columns a ruby annotation cell covers, or 0 for any other box.</summary>
    internal int SpanOverrideOf(int box) => _spanOverride.Count > 0 && _spanOverride.TryGetValue(box, out int s) ? s : 0;
}
