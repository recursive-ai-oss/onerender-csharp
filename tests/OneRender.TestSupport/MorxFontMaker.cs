using System;
using System.Collections.Generic;
using System.Linq;
using OneFont;

namespace OneRender.TestSupport;

/// <summary>
/// Builds <c>morx</c> tables (Apple's extended glyph metamorphosis) and small fonts that carry them in place of GSUB, the way Apple Color Emoji
/// forms flags, keycaps, skin tones and families. The subtables are written from the Apple TrueType Reference Manual's format description.
/// </summary>
public static class MorxFontMaker
{
    private static void U16(List<byte> l, int v)
    {
        l.Add((byte)(v >> 8));
        l.Add((byte)v);
    }

    private static void U32(List<byte> l, uint v)
    {
        l.Add((byte)(v >> 24));
        l.Add((byte)(v >> 16));
        l.Add((byte)(v >> 8));
        l.Add((byte)v);
    }

    private static void Align4(List<byte> l)
    {
        while (l.Count % 4 != 0)
        {
            l.Add(0);
        }
    }

    // ---- lookup tables --------------------------------------------------------------------------------------------------

    private static void BinSearchHeader(List<byte> l, int unitSize, int count)
    {
        int pow = 1;
        int log = 0;
        while (pow * 2 <= Math.Max(count, 1))
        {
            pow *= 2;
            log++;
        }

        U16(l, unitSize);
        U16(l, count);
        U16(l, unitSize * pow);
        U16(l, log);
        U16(l, (count - pow) * unitSize);
    }

    /// <summary>Format 0: one 16-bit value per glyph from glyph 0.</summary>
    public static byte[] Lookup0(int[] values)
    {
        var l = new List<byte>();
        U16(l, 0);
        foreach (int v in values)
        {
            U16(l, v);
        }

        return [.. l];
    }

    /// <summary>Format 2: segments of glyphs with one value each, sorted.</summary>
    public static byte[] Lookup2(params (int First, int Last, int Value)[] segments)
    {
        var l = new List<byte>();
        U16(l, 2);
        BinSearchHeader(l, 6, segments.Length);
        foreach ((int first, int last, int value) in segments.OrderBy(s => s.Last))
        {
            U16(l, last);
            U16(l, first);
            U16(l, value);
        }

        U16(l, 0xFFFF);
        U16(l, 0xFFFF);
        U16(l, 0);
        return [.. l];
    }

    /// <summary>Format 4: segments with an array of values each, sorted.</summary>
    public static byte[] Lookup4(params (int First, int[] Values)[] segments)
    {
        var l = new List<byte>();
        U16(l, 4);
        var sorted = segments.OrderBy(s => s.First).ToArray();
        BinSearchHeader(l, 6, sorted.Length);
        int arrays = l.Count + (6 * (sorted.Length + 1));
        var data = new List<byte>();
        foreach ((int first, int[] values) in sorted)
        {
            U16(l, first + values.Length - 1);
            U16(l, first);
            U16(l, arrays + data.Count);
            foreach (int v in values)
            {
                U16(data, v);
            }
        }

        U16(l, 0xFFFF);
        U16(l, 0xFFFF);
        U16(l, 0);
        l.AddRange(data);
        return [.. l];
    }

    /// <summary>Format 6: sorted glyph and value pairs.</summary>
    public static byte[] Lookup6(params (int Glyph, int Value)[] pairs)
    {
        var l = new List<byte>();
        U16(l, 6);
        BinSearchHeader(l, 4, pairs.Length);
        foreach ((int g, int v) in pairs.OrderBy(p => p.Glyph))
        {
            U16(l, g);
            U16(l, v);
        }

        U16(l, 0xFFFF);
        U16(l, 0);
        return [.. l];
    }

    /// <summary>Format 8: a trimmed array of 16-bit values from <paramref name="first"/>.</summary>
    public static byte[] Lookup8(int first, int[] values)
    {
        var l = new List<byte>();
        U16(l, 8);
        U16(l, first);
        U16(l, values.Length);
        foreach (int v in values)
        {
            U16(l, v);
        }

        return [.. l];
    }

    /// <summary>Format 10: a trimmed array of units of 1, 2, 4 or 8 bytes.</summary>
    public static byte[] Lookup10(int first, int[] values, int unitSize)
    {
        var l = new List<byte>();
        U16(l, 10);
        U16(l, unitSize);
        U16(l, first);
        U16(l, values.Length);
        foreach (int v in values)
        {
            for (int k = unitSize - 1; k >= 0; k--)
            {
                l.Add(k >= 2 ? (byte)0 : (byte)(v >> (8 * k)));
            }
        }

        return [.. l];
    }

    // ---- state tables and subtables ---------------------------------------------------------------------------------------

    /// <summary>
    /// An extended state table: the header, the class lookup table, the state array (one row of <paramref name="nClasses"/> entry indices per state),
    /// the entry table (each entry its words as 16-bit values) and then the tables the subtable's own header words point to.
    /// </summary>
    public static byte[] Stx(int nClasses, byte[] classLookup, int[][] states, int[][] entries, params byte[][] extra)
    {
        var l = new List<byte>();
        U32(l, (uint)nClasses);
        for (int k = 0; k < 3 + extra.Length; k++)
        {
            U32(l, 0);
        }

        void Patch(int at, int value)
        {
            l[at] = (byte)(value >> 24);
            l[at + 1] = (byte)(value >> 16);
            l[at + 2] = (byte)(value >> 8);
            l[at + 3] = (byte)value;
        }

        int classAt = Section(l, classLookup);
        var sa = new List<byte>();
        foreach (int[] row in states)
        {
            foreach (int e in row)
            {
                U16(sa, e);
            }
        }

        int stateAt = Section(l, [.. sa]);
        var en = new List<byte>();
        foreach (int[] entry in entries)
        {
            foreach (int w in entry)
            {
                U16(en, w);
            }
        }

        int entryAt = Section(l, [.. en]);
        Patch(4, classAt);
        Patch(8, stateAt);
        Patch(12, entryAt);
        for (int k = 0; k < extra.Length; k++)
        {
            Patch(16 + (4 * k), Section(l, extra[k]));
        }

        Align4(l);
        return [.. l];
    }

    private static int Section(List<byte> l, byte[] data)
    {
        Align4(l);
        int at = l.Count;
        l.AddRange(data);
        return at;
    }

    /// <summary>A subtable with its 12-byte header (length, coverage with the type, the feature flags every chain enables by default).</summary>
    public static byte[] Subtable(int type, byte[] body, uint coverage = 0)
    {
        var l = new List<byte>();
        U32(l, (uint)(12 + body.Length + ((4 - (body.Length % 4)) % 4)));
        U32(l, coverage | (uint)type);
        U32(l, 1);
        l.AddRange(body);
        Align4(l);
        return [.. l];
    }

    /// <summary>A <c>morx</c> table of the given version with one chain that enables the subtables by default.</summary>
    public static byte[] Morx(int version, params byte[][] subtables)
    {
        var chain = new List<byte>();
        U32(chain, 1); // default flags
        U32(chain, 0); // length, patched below
        U32(chain, 0); // feature entries
        U32(chain, (uint)subtables.Length);
        foreach (byte[] s in subtables)
        {
            chain.AddRange(s);
        }

        int len = chain.Count;
        chain[4] = (byte)(len >> 24);
        chain[5] = (byte)(len >> 16);
        chain[6] = (byte)(len >> 8);
        chain[7] = (byte)len;
        var l = new List<byte>();
        U16(l, version);
        U16(l, 0);
        U32(l, 1);
        l.AddRange(chain);
        return [.. l];
    }

    /// <summary>
    /// A ligature subtable (type 2) that turns each glyph sequence into its ligature glyph, built as a trie: one state per prefix. A glyph that
    /// does not continue a prefix restarts the match at that glyph (dontAdvance). The sequences must not be prefixes of each other.
    /// </summary>
    /// <param name="sequences">The glyph ids of each sequence, two or more.</param>
    /// <param name="ligatures">The ligature glyph of each sequence.</param>
    /// <param name="lastOnly">Whether the final action carries only the <c>last</c> bit (which implies storing) and not <c>store</c> too.</param>
    public static byte[] LigatureSubtable(int[][] sequences, int[] ligatures, bool lastOnly = false)
    {
        int[] glyphs = sequences.SelectMany(s => s).Distinct().Order().ToArray();
        int nClasses = 4 + glyphs.Length;
        byte[] classes = Lookup6(glyphs.Select((g, i) => (g, 4 + i)).ToArray());

        // Trie nodes: node 0 is the root; children are numbered from 1 and sit in states from 2 (states 0 and 1 are both the root).
        var children = new List<Dictionary<int, int>> { new() };
        var terminal = new List<int> { -1 };
        for (int s = 0; s < sequences.Length; s++)
        {
            int node = 0;
            foreach (int g in sequences[s])
            {
                if (!children[node].TryGetValue(g, out int next))
                {
                    next = children.Count;
                    children.Add([]);
                    terminal.Add(-1);
                    children[node][g] = next;
                }

                node = next;
            }

            terminal[node] = s;
        }

        // Component table: each action looks up its own slot, so offset = slot - glyph; the first popped action carries the ligature index.
        var components = new List<int>();
        var actions = new List<uint>();
        var actionStart = new int[sequences.Length];
        for (int s = 0; s < sequences.Length; s++)
        {
            actionStart[s] = actions.Count;
            for (int k = sequences[s].Length - 1; k >= 0; k--)
            {
                int slot = components.Count;
                components.Add(k == sequences[s].Length - 1 ? s : 0);
                uint offset = (uint)(slot - sequences[s][k]) & 0x3FFFFFFFu;
                uint flags = k == 0 ? (lastOnly ? 0x80000000u : 0xC0000000u) : 0;
                actions.Add(flags | offset);
            }
        }

        var entries = new List<int[]>();
        int Entry(int newState, int flags, int action)
        {
            int[] e = [newState, flags, action];
            int at = entries.FindIndex(x => x.SequenceEqual(e));
            if (at >= 0)
            {
                return at;
            }

            entries.Add(e);
            return entries.Count - 1;
        }

        int Row(int node, int[] row)
        {
            Array.Fill(row, Entry(0, 0, 0));
            foreach ((int g, int child) in children[node])
            {
                int cls = 4 + Array.IndexOf(glyphs, g);
                row[cls] = terminal[child] >= 0 ? Entry(0, 0xA000, actionStart[terminal[child]]) : Entry(child + 1, 0x8000, 0);
            }

            if (node != 0)
            {
                for (int c = 4; c < nClasses; c++)
                {
                    if (!children[node].ContainsKey(glyphs[c - 4]))
                    {
                        row[c] = Entry(0, 0x4000, 0);
                    }
                }
            }

            return 0;
        }

        // State numbers: 0 and 1 are the root, node n (n >= 1) is state n + 1.
        var rows = new List<int[]>();
        for (int node = 0; node < children.Count; node++)
        {
            var row = new int[nClasses];
            Row(node, row);
            rows.Add(row);
            if (node == 0)
            {
                rows.Add((int[])row.Clone());
            }
        }

        var actionBytes = new List<byte>();
        foreach (uint a in actions)
        {
            U32(actionBytes, a);
        }

        var componentBytes = new List<byte>();
        foreach (int c in components)
        {
            U16(componentBytes, c);
        }

        var ligatureBytes = new List<byte>();
        foreach (int g in ligatures)
        {
            U16(ligatureBytes, g);
        }

        return Subtable(2, Stx(nClasses, classes, [.. rows], [.. entries], [.. actionBytes], [.. componentBytes], [.. ligatureBytes]));
    }

    /// <summary>A noncontextual subtable (type 4) over a lookup table.</summary>
    public static byte[] Noncontextual(byte[] lookup) => Subtable(4, lookup);

    // ---- a sample font and tables, for the fuzz target's seeds ----------------------------------------------------------------

    /// <summary>
    /// A font with glyphs for A to E (1 to 5), two regional indicators (6, 7) and their flag (8), a man, woman and girl (9 to 11), a joiner (12) and
    /// their family (13), a selector, the keycap mark, a digit and the keycap (14 to 17), a thumb, a skin tone and the two together (18 to 20) and a
    /// second flag (21). It has no GSUB. <see cref="SampleTables"/> are tables over these glyph ids.
    /// </summary>
    /// <returns>A font file.</returns>
    public static byte[] SampleFont()
    {
        var fb = new FontBuilder(1000) { FamilyName = "MorxTest" };
        int[] advances = [500, 600, 700, 550, 650, 800, 800, 1200, 900, 900, 900, 0, 1300, 0, 0, 600, 1000, 1000, 400, 1000, 1250];
        int[] cps = ['A', 'B', 'C', 'D', 'E', 0x1F1E9, 0x1F1EA, 0, 0x1F468, 0x1F469, 0x1F467, 0x200D, 0, 0xFE0F, 0x20E3, '1', 0, 0x1F44D, 0x1F3FD, 0, 0];
        for (int i = 0; i < advances.Length; i++)
        {
            int g = advances[i] == 0 ? fb.AddGlyph(null, 0) : fb.AddGlyph(ColorFontMaker.Box(0, 0, Math.Max(advances[i] - 100, 100), 700), advances[i]);
            if (cps[i] != 0)
            {
                fb.Map(cps[i], g);
            }
        }

        return fb.Build();
    }

    /// <summary>Sample <c>morx</c> tables over <see cref="SampleFont"/>: sequence ligatures, a chain, a noncontextual table, a rearrangement and an insertion.</summary>
    /// <returns>The tables.</returns>
    public static byte[][] SampleTables()
    {
        byte[] sequences = LigatureSubtable(
            [[6, 7], [9, 12, 10, 12, 11], [16, 14, 15], [16, 15], [18, 19]],
            [8, 13, 17, 17, 20]);
        byte[] classes = Lookup8(1, [4, 4, 4, 4, 4]);
        byte[] rearrange = Subtable(0, Stx(5, classes, [[0, 0, 0, 0, 1], [0, 0, 0, 0, 1], [3, 0, 0, 0, 2]], [[0, 0], [2, 0x8000 | 0x2000], [2, 0x2000], [0, 12]]));
        byte[] insertion = Subtable(5, Stx(5, Lookup6((1, 4)), [[0, 0, 0, 0, 1], [0, 0, 0, 0, 1]], [[0, 0, 0xFFFF, 0xFFFF], [0, 2 << 5, 0, 0xFFFF]], [0, 2, 0, 3]));
        return
        [
            Morx(2, sequences),
            Morx(2, sequences, Noncontextual(Lookup6((8, 21)))),
            Morx(2, Noncontextual(Lookup2((1, 2, 3)))),
            Morx(3, rearrange),
            Morx(2, insertion),
        ];
    }

    /// <summary>Replaces a font's tables: <c>morx</c> in, GSUB (and GPOS) out when asked.</summary>
    public static byte[] WithMorx(byte[] font, byte[] morx, bool dropGsub = true) =>
        ColorFontMaker.SetTables(font, ("morx", morx), ("GSUB", dropGsub ? null : ColorFontMaker.GetTable(font, "GSUB")));
}
