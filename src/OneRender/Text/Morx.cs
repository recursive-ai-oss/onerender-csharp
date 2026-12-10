using System.Buffers.Binary;

namespace OneRender.Text;

/// <summary>
/// The glyph sequence an AAT <c>morx</c> table rewrites: for each glyph its id, the offset in the shaped text where the character it
/// came from starts, the code point it came from and the index of the shaper's glyph it began as (or -1 for one the table made).
/// </summary>
internal struct MorxGlyph
{
    public int Id;
    public int Start;
    public int Cp;
    public int Src;
}

/// <summary>
/// A reader for the AAT extended glyph metamorphosis table (<c>morx</c>, Apple TrueType Reference Manual, chapter "Extended Glyph
/// Metamorphosis Table" and the state table and lookup table chapters it builds on): the chains and subtables of a font, ready for
/// <see cref="MorxRunner"/>. Fonts such as Apple Color Emoji form flags, keycaps, skin tones and ZWJ families with it where OpenType fonts use
/// GSUB. Every offset and count in the table is checked before it is used; a subtable that does not hold together is skipped.
/// </summary>
internal sealed class MorxTable
{
    // Bounds on hostile tables: a real font has a handful of chains and a few dozen subtables.
    internal const int MaxChains = 16;
    internal const int MaxSubtables = 256;
    internal const int MaxClasses = 4096;

    internal readonly struct Subtable(int offset, int length, int type, uint coverage)
    {
        public readonly int Offset = offset; // of the subtable header in the table
        public readonly int Length = length; // including the 12-byte header
        public readonly int Type = type;
        public readonly uint Coverage = coverage;
    }

    private MorxTable(ReadOnlyMemory<byte> data, Subtable[] subtables)
    {
        Data = data;
        Subtables = subtables;
    }

    public ReadOnlyMemory<byte> Data { get; }

    /// <summary>The subtables to run for horizontal text with the chains' default features, in order.</summary>
    public Subtable[] Subtables { get; }

    /// <summary>Reads the chains of a <c>morx</c> table (version 2 or 3).</summary>
    /// <param name="data">The table.</param>
    /// <returns>The table, or null when it is not a usable <c>morx</c> table or has no subtable for horizontal text.</returns>
    public static MorxTable? Parse(ReadOnlyMemory<byte> data)
    {
        ReadOnlySpan<byte> d = data.Span;
        if (d.Length < 8)
        {
            return null;
        }

        int version = BinaryPrimitives.ReadUInt16BigEndian(d);
        long chainCount = BinaryPrimitives.ReadUInt32BigEndian(d[4..]);
        if (version is not (2 or 3) || chainCount == 0)
        {
            return null;
        }

        var list = new List<Subtable>();
        int at = 8;
        for (long c = 0; c < Math.Min(chainCount, MaxChains); c++)
        {
            if (at > d.Length - 16)
            {
                break;
            }

            uint defaultFlags = BinaryPrimitives.ReadUInt32BigEndian(d[at..]);
            long chainLength = BinaryPrimitives.ReadUInt32BigEndian(d[(at + 4)..]);
            long featureCount = BinaryPrimitives.ReadUInt32BigEndian(d[(at + 8)..]);
            long subtableCount = BinaryPrimitives.ReadUInt32BigEndian(d[(at + 12)..]);
            if (chainLength < 16 || at + chainLength > d.Length)
            {
                break;
            }

            long chainEnd = at + chainLength;
            long sub = at + 16 + (featureCount * 12);
            for (long s = 0; s < subtableCount && list.Count < MaxSubtables; s++)
            {
                if (sub > chainEnd - 12)
                {
                    break;
                }

                long length = BinaryPrimitives.ReadUInt32BigEndian(d[(int)sub..]);
                uint coverage = BinaryPrimitives.ReadUInt32BigEndian(d[(int)(sub + 4)..]);
                uint flags = BinaryPrimitives.ReadUInt32BigEndian(d[(int)(sub + 8)..]);
                if (length < 12 || sub + length > chainEnd)
                {
                    break;
                }

                int type = (int)(coverage & 0xFF);
                // Bit 31 marks a subtable for vertical text only, unless bit 29 says it serves both directions.
                bool horizontal = (coverage & 0x80000000) == 0 || (coverage & 0x20000000) != 0;
                if ((flags & defaultFlags) != 0 && horizontal && type is 0 or 1 or 2 or 4 or 5)
                {
                    list.Add(new Subtable((int)sub, (int)length, type, coverage));
                }

                sub += length;
            }

            at = (int)chainEnd;
        }

        return list.Count == 0 ? null : new MorxTable(data, [.. list]);
    }
}

/// <summary>Runs the subtables of a <see cref="MorxTable"/> over a glyph sequence. Not thread-safe; one runner serves one shaper.</summary>
internal sealed class MorxRunner
{
    private const int MaxStack = 64;
    private const int MaxGlyphs = 1 << 16;
    private int _limit = MaxGlyphs; // the most glyphs a run may grow to: a few per glyph it started with, so a table cannot multiply the text

    // Class numbers every state table fixes (State Tables, "Extended State Tables").
    private const int ClassEndOfText = 0;
    private const int ClassOutOfBounds = 1;
    private const int ClassDeleted = 2;
    private const int DeletedGlyph = 0xFFFF;

    private MorxGlyph[] _g = new MorxGlyph[32];
    private MorxGlyph[] _tmp = new MorxGlyph[32];
    private readonly int[] _stack = new int[MaxStack];
    private int _count;

    /// <summary>The glyphs, valid until the next <see cref="Begin"/>.</summary>
    public ReadOnlySpan<MorxGlyph> Glyphs => new(_g, 0, _count);

    /// <summary>Starts a new sequence.</summary>
    /// <param name="capacity">The number of glyphs about to be added.</param>
    public void Begin(int capacity)
    {
        if (_g.Length < capacity)
        {
            _g = new MorxGlyph[Math.Max(capacity, _g.Length * 2)];
        }

        _count = 0;
    }

    /// <summary>Adds a glyph to the end of the sequence.</summary>
    public void Add(int id, int start, int cp, int src)
    {
        if (_count == _g.Length)
        {
            Array.Resize(ref _g, _g.Length * 2);
        }

        _g[_count++] = new MorxGlyph { Id = id, Start = start, Cp = cp, Src = src };
    }

    /// <summary>Applies every subtable of the table, in order, to the sequence.</summary>
    /// <param name="table">The font's table.</param>
    public void Run(MorxTable table)
    {
        ReadOnlySpan<byte> data = table.Data.Span;
        _limit = (int)Math.Min(MaxGlyphs, (8L * _count) + 64);
        foreach (MorxTable.Subtable st in table.Subtables)
        {
            ReadOnlySpan<byte> sub = data.Slice(st.Offset + 12, st.Length - 12);
            bool descending = (st.Coverage & 0x40000000) != 0;
            switch (st.Type)
            {
                case 4:
                    Noncontextual(sub);
                    break;
                case 0 or 1 or 2 or 5:
                    Machine(sub, st.Type, descending);
                    break;
            }

            Compact();
        }
    }

    // ---- lookup tables (State Tables, "Lookup Tables") --------------------------------------------------------------

    private static int U16(ReadOnlySpan<byte> d, long at) => at >= 0 && at <= d.Length - 2 ? BinaryPrimitives.ReadUInt16BigEndian(d[(int)at..]) : -1;

    private static long U32(ReadOnlySpan<byte> d, long at) => at >= 0 && at <= d.Length - 4 ? BinaryPrimitives.ReadUInt32BigEndian(d[(int)at..]) : -1;

    // Finds the value a lookup table at 'at' gives for a glyph. All formats (0, 2, 4, 6, 8, 10) are read; a value wider than 16 bits keeps its
    // low 16 bits, which is all any table that uses a lookup here holds (a class number or a glyph).
    internal static bool Lookup(ReadOnlySpan<byte> d, long at, int glyph, out int value)
    {
        value = 0;
        int format = U16(d, at);
        switch (format)
        {
            case 0:
            {
                int v = U16(d, at + 2 + (2L * glyph));
                value = v;
                return v >= 0;
            }

            case 2 or 4 or 6:
            {
                int unitSize = U16(d, at + 2);
                long units = U16(d, at + 4);
                int minimum = format == 6 ? 4 : 6;
                if (unitSize < minimum || units <= 0)
                {
                    return false;
                }

                long first = at + 12;
                units = Math.Min(units, (d.Length - first) / unitSize);
                long lo = 0, hi = units - 1;
                while (lo <= hi)
                {
                    long mid = (lo + hi) / 2;
                    long u = first + (mid * unitSize);
                    int a = U16(d, u);
                    if (format == 6)
                    {
                        if (a == glyph)
                        {
                            value = U16(d, u + 2);
                            return value >= 0;
                        }

                        if (a < glyph)
                        {
                            lo = mid + 1;
                        }
                        else
                        {
                            hi = mid - 1;
                        }

                        continue;
                    }

                    // Segments: lastGlyph, firstGlyph, then a value (format 2) or an offset from the table to the segment's values (format 4).
                    int firstGlyph = U16(d, u + 2);
                    if (glyph > a)
                    {
                        lo = mid + 1;
                    }
                    else if (glyph < firstGlyph)
                    {
                        hi = mid - 1;
                    }
                    else if (format == 2)
                    {
                        value = U16(d, u + 4);
                        return value >= 0;
                    }
                    else
                    {
                        int off = U16(d, u + 4);
                        value = off < 0 ? -1 : U16(d, at + off + (2L * (glyph - firstGlyph)));
                        return value >= 0;
                    }
                }

                return false;
            }

            case 8:
            {
                int firstGlyph = U16(d, at + 2);
                int count = U16(d, at + 4);
                if (firstGlyph < 0 || count < 0 || glyph < firstGlyph || glyph >= firstGlyph + count)
                {
                    return false;
                }

                value = U16(d, at + 6 + (2L * (glyph - firstGlyph)));
                return value >= 0;
            }

            case 10:
            {
                int unit = U16(d, at + 2);
                int firstGlyph = U16(d, at + 4);
                int count = U16(d, at + 6);
                if (unit is not (1 or 2 or 4 or 8) || firstGlyph < 0 || count < 0 || glyph < firstGlyph || glyph >= firstGlyph + count)
                {
                    return false;
                }

                long p = at + 8 + ((long)unit * (glyph - firstGlyph));
                if (p < 0 || p > d.Length - unit)
                {
                    return false;
                }

                value = unit == 1 ? d[(int)p] : U16(d, p + unit - 2);
                return true;
            }

            default:
                return false;
        }
    }

    // ---- noncontextual substitution (type 4) ------------------------------------------------------------------------

    private void Noncontextual(ReadOnlySpan<byte> sub)
    {
        for (int i = 0; i < _count; i++)
        {
            if (_g[i].Id != DeletedGlyph && Lookup(sub, 0, _g[i].Id, out int v) && v != _g[i].Id)
            {
                _g[i].Id = v;
                _g[i].Src = -1;
            }
        }
    }

    // ---- state machine (types 0, 1, 2 and 5) ------------------------------------------------------------------------

    private void Machine(ReadOnlySpan<byte> sub, int type, bool descending)
    {
        // The extended state table header: nClasses, then offsets of the class lookup table, the state array and the entry table.
        long classes = U32(sub, 0);
        long classTable = U32(sub, 4);
        long stateArray = U32(sub, 8);
        long entryTable = U32(sub, 12);
        if (classes < 4 || classes > MorxTable.MaxClasses || classTable < 16 || stateArray < 16 || entryTable < 16)
        {
            return;
        }

        int entrySize = type switch { 1 => 8, 2 => 6, 5 => 8, _ => 4 };
        long substitutions = 0, ligActions = 0, components = 0, ligatures = 0, insertions = 0;
        switch (type)
        {
            case 1:
                substitutions = U32(sub, 16);
                if (substitutions < 0)
                {
                    return;
                }

                break;
            case 2:
                ligActions = U32(sub, 16);
                components = U32(sub, 20);
                ligatures = U32(sub, 24);
                if (ligActions < 0 || components < 0 || ligatures < 0)
                {
                    return;
                }

                break;
            case 5:
                insertions = U32(sub, 16);
                if (insertions < 0)
                {
                    return;
                }

                break;
        }

        int state = 0;
        int mark = -1;
        int first = -1, last = -1; // rearrangement marks
        int sp = 0;
        int step = descending ? -1 : 1;
        int i = descending ? _count - 1 : 0;
        long budget = (16L * (_count + 1)) + 256; // the most state transitions: a dontAdvance loop in a hostile table ends here
        while (budget-- > 0)
        {
            bool atEnd = descending ? i < 0 : i >= _count;
            int cls = ClassEndOfText;
            if (!atEnd)
            {
                int id = _g[i].Id;
                if (id == DeletedGlyph)
                {
                    cls = ClassDeleted;
                }
                else
                {
                    cls = Lookup(sub, classTable, id, out int v) && v >= 0 && v < classes ? v : ClassOutOfBounds;
                }
            }

            int entryIndex = U16(sub, stateArray + (2L * ((state * classes) + cls)));
            long e = entryTable + ((long)entryIndex * entrySize);
            if (entryIndex < 0 || e < 0 || e > sub.Length - entrySize)
            {
                return;
            }

            int newState = U16(sub, e);
            int flags = U16(sub, e + 2);
            bool dontAdvance = (flags & 0x4000) != 0;
            switch (type)
            {
                case 0: // rearrangement: markFirst 0x8000, markLast 0x2000, verb 0x000F
                    if (!atEnd)
                    {
                        if ((flags & 0x8000) != 0)
                        {
                            first = i;
                        }

                        if ((flags & 0x2000) != 0)
                        {
                            last = i;
                        }
                    }

                    Rearrange(flags & 0xF, first, last);
                    break;

                case 1: // contextual: setMark 0x8000; mark and current substitution tables
                {
                    int markIndex = U16(sub, e + 4);
                    int currentIndex = U16(sub, e + 6);
                    if (markIndex != 0xFFFF && mark >= 0 && mark < _count)
                    {
                        Substitute(sub, substitutions, markIndex, mark);
                    }

                    if (currentIndex != 0xFFFF && !atEnd)
                    {
                        Substitute(sub, substitutions, currentIndex, i);
                    }

                    if ((flags & 0x8000) != 0 && !atEnd)
                    {
                        mark = i;
                    }

                    break;
                }

                case 2: // ligature: setComponent 0x8000, performAction 0x2000
                {
                    if ((flags & 0x8000) != 0 && !atEnd && sp < MaxStack)
                    {
                        _stack[sp++] = i;
                    }

                    if ((flags & 0x2000) != 0)
                    {
                        sp = Ligate(sub, U16(sub, e + 4), ligActions, components, ligatures, sp);
                    }

                    // Back in a start state with nothing pushed: no match is in progress, so components of an abandoned one are dropped.
                    if (newState <= 1 && (flags & 0x8000) == 0)
                    {
                        sp = 0;
                    }

                    break;
                }

                case 5: // insertion: setMark 0x8000, current count 0x03E0, marked count 0x001F, insert-before flags 0x0800 and 0x0400
                {
                    int currentList = U16(sub, e + 4);
                    int markedList = U16(sub, e + 6);
                    int insertedAfterCurrent = 0;
                    if (markedList != 0xFFFF && mark >= 0 && mark < _count)
                    {
                        int at = (flags & 0x0400) != 0 ? mark : mark + 1;
                        int shift = Insert(sub, insertions, markedList, flags & 0x1F, at, mark);
                        if (at <= i)
                        {
                            i += shift;
                        }

                        if (at <= mark)
                        {
                            mark += shift;
                        }
                    }

                    if (currentList != 0xFFFF && !atEnd)
                    {
                        int at = (flags & 0x0800) != 0 ? i : i + 1;
                        int shift = Insert(sub, insertions, currentList, (flags >> 5) & 0x1F, at, i);
                        if (mark >= at)
                        {
                            mark += shift;
                        }

                        if (at == i)
                        {
                            i += shift; // the current glyph moved right
                        }
                        else
                        {
                            insertedAfterCurrent = shift;
                        }
                    }

                    if ((flags & 0x8000) != 0 && !atEnd)
                    {
                        mark = i;
                    }

                    // Glyphs inserted after the current one are not run through the machine unless the entry asks not to advance.
                    if (!dontAdvance && !descending)
                    {
                        i += insertedAfterCurrent;
                    }

                    break;
                }
            }

            state = newState;
            if (!dontAdvance)
            {
                if (atEnd)
                {
                    return;
                }

                i += step;
            }
        }
    }

    private void Substitute(ReadOnlySpan<byte> sub, long substitutions, int index, int glyph)
    {
        // Per-glyph substitution tables: an array of 32-bit offsets, from the start of that area, to lookup tables.
        long offset = U32(sub, substitutions + (4L * index));
        if (offset < 0 || _g[glyph].Id == DeletedGlyph)
        {
            return;
        }

        if (Lookup(sub, substitutions + offset, _g[glyph].Id, out int v) && v != _g[glyph].Id)
        {
            _g[glyph].Id = v;
            _g[glyph].Src = -1;
        }
    }

    // A ligature action list: glyphs pushed by setComponent are popped last first; each action adds a component index to a running total, and
    // the action that stores puts the ligature found at the total in place of the popped glyph. Every popped glyph becomes the deleted glyph
    // first, so only the stored one stays. The ligature starts where its earliest component starts.
    private int Ligate(ReadOnlySpan<byte> sub, int actionIndex, long actionTable, long componentTable, long ligatureTable, int sp)
    {
        if (actionIndex < 0)
        {
            return sp;
        }

        long total = 0;
        int earliest = int.MaxValue;
        int earliestCp = 0;
        for (long a = actionIndex; sp > 0; a++)
        {
            int glyph = _stack[--sp];
            long action = U32(sub, actionTable + (4 * a));
            if (action < 0 || glyph < 0 || glyph >= _count)
            {
                return 0;
            }

            if (_g[glyph].Start < earliest)
            {
                earliest = _g[glyph].Start;
                earliestCp = _g[glyph].Cp;
            }

            int offset = (int)(action & 0x3FFFFFFF);
            if ((offset & 0x20000000) != 0)
            {
                offset |= unchecked((int)0xC0000000); // 30-bit value, sign-extended
            }

            int original = _g[glyph].Id;
            int component = U16(sub, componentTable + (2L * (original + offset)));
            if (component < 0)
            {
                return 0;
            }

            total += component;
            _g[glyph].Id = DeletedGlyph;
            if ((action & 0xC0000000) != 0) // store (0x40000000); last (0x80000000) implies it
            {
                int ligature = U16(sub, ligatureTable + (2 * total));
                if (ligature < 0)
                {
                    return 0;
                }

                _g[glyph].Id = ligature;
                _g[glyph].Start = earliest;
                _g[glyph].Cp = earliestCp;
                _g[glyph].Src = -1;
            }

            if ((action & 0x80000000) != 0)
            {
                break;
            }
        }

        // Anything the action list did not pop stays on the stack in its place.
        return sp;
    }

    // Inserts n glyphs of the insertion list at 'index' (before the glyph that stands there) and gives them the text position of 'anchor'.
    // Returns how many were inserted: 0 when the list is out of range or the sequence is full.
    private int Insert(ReadOnlySpan<byte> sub, long table, int first, int n, int index, int anchor)
    {
        if (n <= 0 || _count + n > _limit || index < 0 || index > _count)
        {
            return 0;
        }

        for (int k = 0; k < n; k++)
        {
            if (U16(sub, table + (2L * (first + k))) < 0)
            {
                return 0;
            }
        }

        MorxGlyph a = _g[anchor];
        while (_count + n > _g.Length)
        {
            Array.Resize(ref _g, _g.Length * 2);
        }

        Array.Copy(_g, index, _g, index + n, _count - index);
        for (int k = 0; k < n; k++)
        {
            _g[index + k] = new MorxGlyph { Id = U16(sub, table + (2L * (first + k))), Start = a.Start, Cp = a.Cp, Src = -1 };
        }

        _count += n;
        return n;
    }

    // Indic-style rearrangement (type 0). A, B are the first one or two glyphs of the range, C, D the last one or two, x the rest; a reversed
    // pair is swapped. The verbs of the manual's table are columns here: how many glyphs move from each end and whether each pair reverses.
    private static ReadOnlySpan<byte> VerbFirst => [0, 1, 0, 1, 2, 2, 0, 0, 1, 1, 2, 2, 2, 2, 2, 2];

    private static ReadOnlySpan<byte> VerbLast => [0, 0, 1, 1, 0, 0, 2, 2, 2, 2, 1, 1, 2, 2, 2, 2];

    private void Rearrange(int verb, int first, int last)
    {
        if (verb == 0 || first < 0 || last < first || last >= _count)
        {
            return;
        }

        int nf = VerbFirst[verb], nl = VerbLast[verb];
        int m = last - first + 1;
        if (nf + nl > m)
        {
            return;
        }

        bool revFirst = verb is 5 or 11 or 13 or 15;
        bool revLast = verb is 7 or 9 or 14 or 15;
        if (_tmp.Length < m)
        {
            _tmp = new MorxGlyph[Math.Max(m, _tmp.Length * 2)];
        }

        int w = 0;
        for (int k = 0; k < nl; k++)
        {
            _tmp[w++] = _g[revLast ? last - nl + 1 + (nl - 1 - k) : last - nl + 1 + k];
        }

        for (int k = nf; k < m - nl; k++)
        {
            _tmp[w++] = _g[first + k];
        }

        for (int k = 0; k < nf; k++)
        {
            _tmp[w++] = _g[revFirst ? first + (nf - 1 - k) : first + k];
        }

        Array.Copy(_tmp, 0, _g, first, m);
    }

    // Removes the deleted glyphs a subtable left.
    private void Compact()
    {
        int w = 0;
        for (int r = 0; r < _count; r++)
        {
            if (_g[r].Id != DeletedGlyph)
            {
                _g[w++] = _g[r];
            }
        }

        _count = w;
    }
}
