using System.Linq;
using OneFont;
using OneRender.TestSupport;
using OneRender.Text;

namespace OneRender.Tests.Text;

// AAT morx (Apple Color Emoji forms flags, keycaps, skin tones and families with it): the subtype machines on generated fonts, and the lookup
// table formats they read. The tables are written from the Apple TrueType Reference Manual's description.
public class MorxTests
{
    private sealed class Ids
    {
        public int A, B, C, D, E, Di, Ei, Flag, Man, Woman, Girl, Zwj, Family, Fe0F, Mark, One, Keycap, Thumb, Tone, ThumbTone, Flag2;
    }

    // Glyph ids follow the order of AddGlyph calls (1-based).
    private static byte[] Font(out Ids g, Func<Ids, byte[][]> subtables, int version = 2)
    {
        var fb = new FontBuilder(1000) { FamilyName = "MorxTest" };
        int Add(int adv) => fb.AddGlyph(ColorFontMaker.Box(0, 0, Math.Max(adv - 100, 100), 700), adv);
        var ids = new Ids
        {
            A = Add(500),
            B = Add(600),
            C = Add(700),
            D = Add(550),
            E = Add(650),
            Di = Add(800),
            Ei = Add(800),
            Flag = Add(1200),
            Man = Add(900),
            Woman = Add(900),
            Girl = Add(900),
            Zwj = fb.AddGlyph(null, 0),
            Family = Add(1300),
            Fe0F = fb.AddGlyph(null, 0),
            Mark = fb.AddGlyph(null, 0),
            One = Add(600),
            Keycap = Add(1000),
            Thumb = Add(1000),
            Tone = Add(400),
            ThumbTone = Add(1000),
            Flag2 = Add(1250),
        };
        fb.Map('A', ids.A);
        fb.Map('B', ids.B);
        fb.Map('C', ids.C);
        fb.Map('D', ids.D);
        fb.Map('E', ids.E);
        fb.Map(0x1F1E9, ids.Di);
        fb.Map(0x1F1EA, ids.Ei);
        fb.Map(0x1F468, ids.Man);
        fb.Map(0x1F469, ids.Woman);
        fb.Map(0x1F467, ids.Girl);
        fb.Map(0x200D, ids.Zwj);
        fb.Map(0xFE0F, ids.Fe0F);
        fb.Map(0x20E3, ids.Mark);
        fb.Map('1', ids.One);
        fb.Map(0x1F44D, ids.Thumb);
        fb.Map(0x1F3FD, ids.Tone);
        g = ids;
        byte[] font = fb.Build();
        return MorxFontMaker.WithMorx(font, MorxFontMaker.Morx(version, subtables(ids)));
    }

    private static byte[][] Sequences(Ids g, bool lastOnly = false) =>
    [
        MorxFontMaker.LigatureSubtable(
            [[g.Di, g.Ei], [g.Man, g.Zwj, g.Woman, g.Zwj, g.Girl], [g.One, g.Fe0F, g.Mark], [g.One, g.Mark], [g.Thumb, g.Tone]],
            [g.Flag, g.Family, g.Keycap, g.Keycap, g.ThumbTone],
            lastOnly),
    ];

    private static ShapedText Shape(byte[] font, string text, float size = 100)
    {
        var catalog = new FontCatalog();
        Assert.True(catalog.AddFont(font, "MorxTest"));
        return new TextShaper(catalog).Shape(text, TestFonts.Request("MorxTest", size));
    }

    private static int[] Glyphs(ShapedText run) => run.GlyphIds.ToArray();

    private static void CoversTheText(ShapedText run, string text)
    {
        int at = 0;
        foreach (GlyphCluster c in run.Clusters)
        {
            Assert.Equal(at, c.TextStart);
            at += c.TextLength;
        }

        Assert.Equal(text.Length, at);
    }

    // ---- ligatures ---------------------------------------------------------------------------------------------------------

    [Fact]
    public void ATwoLetterFlagIsOneGlyphInOneCluster()
    {
        byte[] font = Font(out Ids g, i => Sequences(i));
        string text = "A\U0001F1E9\U0001F1EAB";
        ShapedText run = Shape(font, text);
        Assert.Equal([g.A, g.Flag, g.B], Glyphs(run));
        Assert.Equal(3, run.Clusters.Length);
        Assert.Equal(4, run.Clusters[1].TextLength);
        Assert.Equal(50f + 120f + 60f, run.Width, 0.01f);
        CoversTheText(run, text);
    }

    [Fact]
    public void AFlagLetterThatDoesNotPairStaysAlone()
    {
        byte[] font = Font(out Ids g, i => Sequences(i));
        ShapedText run = Shape(font, "\U0001F1E9A\U0001F1EA\U0001F1E9");
        Assert.Equal([g.Di, g.A, g.Ei, g.Di], Glyphs(run));
        CoversTheText(run, "\U0001F1E9A\U0001F1EA\U0001F1E9");
    }

    [Fact]
    public void AFamilyThroughJoinersIsOneGlyph()
    {
        byte[] font = Font(out Ids g, i => Sequences(i));
        string text = "\U0001F468\u200D\U0001F469\u200D\U0001F467";
        ShapedText run = Shape(font, text);
        Assert.Equal([g.Family], Glyphs(run));
        Assert.Equal(130f, run.Width, 0.01f);
        Assert.Single(run.Clusters.ToArray());
        CoversTheText(run, text);
        // A prefix of the sequence does not form it, and nothing is lost.
        ShapedText partial = Shape(font, "\U0001F468\u200D\U0001F469");
        CoversTheText(partial, "\U0001F468\u200D\U0001F469");
        Assert.DoesNotContain(g.Family, Glyphs(partial));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void AKeycapFormsWithAndWithoutTheSelectorWhateverBitsTheLastActionCarries(bool lastOnly)
    {
        byte[] font = Font(out Ids g, i => Sequences(i, lastOnly));
        Assert.Equal([g.Keycap], Glyphs(Shape(font, "1\uFE0F\u20E3")));
        Assert.Equal([g.Keycap], Glyphs(Shape(font, "1\u20E3")));
        Assert.Equal(100f, Shape(font, "1\uFE0F\u20E3").Width, 0.01f);
    }

    [Fact]
    public void ASkinToneModifierFormsWithItsBase()
    {
        byte[] font = Font(out Ids g, i => Sequences(i));
        ShapedText run = Shape(font, "\U0001F44D\U0001F3FD");
        Assert.Equal([g.ThumbTone], Glyphs(run));
        Assert.Equal(100f, run.Width, 0.01f);
    }

    [Fact]
    public void ATableOfVersionThreeIsRead()
    {
        byte[] font = Font(out Ids g, i => Sequences(i), version: 3);
        Assert.Equal([g.Flag], Glyphs(Shape(font, "\U0001F1E9\U0001F1EA")));
    }

    [Fact]
    public void AFontWithGsubIgnoresItsMorx()
    {
        var fb = new FontBuilder(1000) { FamilyName = "MorxTest" };
        int a = fb.AddGlyph(ColorFontMaker.Box(0, 0, 400, 700), 500);
        int b = fb.AddGlyph(ColorFontMaker.Box(0, 0, 400, 700), 500);
        fb.Map('A', a);
        fb.Map('B', fb.AddGlyph(ColorFontMaker.Box(0, 0, 400, 700), 500));
        fb.MapSequence([0x41, 0x42], b);
        byte[] font = MorxFontMaker.WithMorx(fb.Build(), MorxFontMaker.Morx(2, MorxFontMaker.Noncontextual(MorxFontMaker.Lookup8(b, [a]))), dropGsub: false);
        Assert.Equal([b], Glyphs(Shape(font, "AB")));
    }

    // ---- the other subtables -------------------------------------------------------------------------------------------------

    [Fact]
    public void ANoncontextualSubtableReplacesGlyphsByTable()
    {
        byte[] font = Font(out Ids g, i => [MorxFontMaker.Noncontextual(MorxFontMaker.Lookup2((i.A, i.B, i.C)))]);
        Assert.Equal([g.C, g.C, g.C], Glyphs(Shape(font, "ABC")));
    }

    [Fact]
    public void AChainRunsItsSubtablesInOrder()
    {
        byte[] font = Font(out Ids g, i => [Sequences(i)[0], MorxFontMaker.Noncontextual(MorxFontMaker.Lookup6((i.Flag, i.Flag2)))]);
        ShapedText run = Shape(font, "\U0001F1E9\U0001F1EA");
        Assert.Equal([g.Flag2], Glyphs(run));
        Assert.Equal(125f, run.Width, 0.01f);
    }

    // A contextual subtable (type 1): after an A, a following B turns the A into C and the B into D.
    [Fact]
    public void AContextualSubtableSubstitutesTheMarkedAndTheCurrentGlyph()
    {
        byte[] font = Font(out Ids g, i =>
        {
            byte[] markSub = MorxFontMaker.Lookup8(i.A, [i.C]); // A -> C
            byte[] curSub = MorxFontMaker.Lookup8(i.B, [i.D]); // B -> D
            byte[] subs = Concat(U32(8), U32(8 + Pad(markSub.Length)), Padded(markSub), Padded(curSub));
            byte[] classes = MorxFontMaker.Lookup6((i.A, 4), (i.B, 5));
            // classes: 0 end of text, 1 out of bounds, 2 deleted, 3 end of line, 4 = A, 5 = B
            int[][] entries =
            [
                [0, 0, 0xFFFF, 0xFFFF], // 0: nothing
                [2, 0x8000, 0xFFFF, 0xFFFF], // 1: A seen: mark it, go to state 2
                [0, 0, 0, 1], // 2: B after the marked A: substitute both
            ];
            int[][] states =
            [
                [0, 0, 0, 0, 1, 0], // state 0, start of text
                [0, 0, 0, 0, 1, 0], // state 1, start of line
                [0, 0, 0, 0, 1, 2], // state 2: A seen
            ];
            return [MorxFontMaker.Subtable(1, MorxFontMaker.Stx(6, classes, states, entries, subs))];
        });
        Assert.Equal([g.C, g.D], Glyphs(Shape(font, "AB")));
        Assert.Equal([g.B, g.A], Glyphs(Shape(font, "BA")));
        Assert.Equal([g.A, g.C, g.D], Glyphs(Shape(font, "AAB")));
    }

    // An insertion subtable (type 5): two glyphs are put after every A, in the A's cluster.
    [Fact]
    public void AnInsertionSubtableAddsGlyphsToTheCluster()
    {
        byte[] font = Font(out Ids g, i =>
        {
            byte[] classes = MorxFontMaker.Lookup6((i.A, 4));
            int[][] entries = [[0, 0, 0xFFFF, 0xFFFF], [0, 2 << 5, 0, 0xFFFF]]; // current insertion of 2 glyphs after the current one
            int[][] states = [[0, 0, 0, 0, 1], [0, 0, 0, 0, 1]];
            return [MorxFontMaker.Subtable(5, MorxFontMaker.Stx(5, classes, states, entries, [0, (byte)i.B, 0, (byte)i.C]))];
        });
        ShapedText run = Shape(font, "AAB");
        Assert.Equal([g.A, g.B, g.C, g.A, g.B, g.C, g.B], Glyphs(run));
        Assert.Equal(3, run.Clusters.Length);
        Assert.Equal(3, run.Clusters[0].GlyphCount);
        CoversTheText(run, "AAB");
    }

    // Rearrangement (type 0) with each verb over five letters: the first glyph is marked first, every glyph marks last, the verb runs at the end.
    [Theory]
    [InlineData(1, "BCDEA")]
    [InlineData(2, "EABCD")]
    [InlineData(3, "EBCDA")]
    [InlineData(4, "CDEAB")]
    [InlineData(5, "CDEBA")]
    [InlineData(6, "DEABC")]
    [InlineData(7, "EDABC")]
    [InlineData(8, "DEBCA")]
    [InlineData(9, "EDBCA")]
    [InlineData(10, "ECDAB")]
    [InlineData(11, "ECDBA")]
    [InlineData(12, "DECAB")]
    [InlineData(13, "DECBA")]
    [InlineData(14, "EDCAB")]
    [InlineData(15, "EDCBA")]
    public void ARearrangementVerbReordersTheMarkedRange(int verb, string expected)
    {
        byte[] font = Font(out Ids g, i =>
        {
            byte[] classes = MorxFontMaker.Lookup8(i.A, [4, 4, 4, 4, 4]);
            int[][] entries =
            [
                [0, 0], // 0: nothing
                [2, 0x8000 | 0x2000], // 1: first glyph: mark first and last
                [2, 0x2000], // 2: later glyphs: mark last
                [0, verb], // 3: end of text: rearrange
            ];
            int[][] states =
            [
                [0, 0, 0, 0, 1], // start of text
                [0, 0, 0, 0, 1],
                [3, 0, 0, 0, 2], // after the first: end of text runs the verb
            ];
            return [MorxFontMaker.Subtable(0, MorxFontMaker.Stx(5, classes, states, entries))];
        });
        var ids = new Dictionary<char, int> { ['A'] = g.A, ['B'] = g.B, ['C'] = g.C, ['D'] = g.D, ['E'] = g.E };
        ShapedText run = Shape(font, "ABCDE");
        Assert.Equal(expected.Select(c => ids[c]).ToArray(), Glyphs(run));
        CoversTheText(run, "ABCDE");
    }

    // ---- lookup tables -----------------------------------------------------------------------------------------------------

    [Fact]
    public void EveryLookupFormatAnswers()
    {
        static int? Find(byte[] table, int glyph) => MorxRunner.Lookup(table, 0, glyph, out int v) ? v : null;

        byte[] f0 = MorxFontMaker.Lookup0([7, 8, 9]);
        Assert.Equal(8, Find(f0, 1));
        Assert.Null(Find(f0, 3));

        byte[] f2 = MorxFontMaker.Lookup2((3, 5, 40), (9, 9, 50), (20, 30, 60));
        Assert.Equal(40, Find(f2, 4));
        Assert.Equal(50, Find(f2, 9));
        Assert.Equal(60, Find(f2, 30));
        Assert.Null(Find(f2, 6));
        Assert.Null(Find(f2, 31));

        byte[] f4 = MorxFontMaker.Lookup4((10, [1, 2, 3]), (50, [9]));
        Assert.Equal(3, Find(f4, 12));
        Assert.Equal(9, Find(f4, 50));
        Assert.Null(Find(f4, 13));

        byte[] f6 = MorxFontMaker.Lookup6((5, 1), (6, 2), (90, 3), (400, 4));
        Assert.Equal(3, Find(f6, 90));
        Assert.Equal(4, Find(f6, 400));
        Assert.Null(Find(f6, 7));

        byte[] f8 = MorxFontMaker.Lookup8(100, [4, 5, 6]);
        Assert.Equal(5, Find(f8, 101));
        Assert.Null(Find(f8, 99));
        Assert.Null(Find(f8, 103));

        foreach (int unit in new[] { 1, 2, 4, 8 })
        {
            byte[] f10 = MorxFontMaker.Lookup10(10, [3, 4, 5], unit);
            Assert.Equal(4, Find(f10, 11));
            Assert.Null(Find(f10, 13));
        }
    }

    // ---- hostile data -----------------------------------------------------------------------------------------------------

    [Fact]
    public void ATruncatedOrDamagedTableNeverThrowsAndTheTextStaysCovered()
    {
        byte[] good = Font(out _, i => Sequences(i));
        byte[] morx = ColorFontMaker.GetTable(good, "morx")!;
        string text = "A\U0001F1E9\U0001F1EA\U0001F468\u200D\U0001F469\u200D\U0001F467B1\uFE0F\u20E3";
        var random = new Random(7);
        for (int cut = 0; cut <= morx.Length; cut += 3)
        {
            byte[] damaged = ColorFontMaker.SetTables(good, ("morx", morx[..cut]));
            CoversTheText(Shape(damaged, text), text);
        }

        for (int round = 0; round < 300; round++)
        {
            byte[] copy = (byte[])morx.Clone();
            for (int k = 0; k < 4; k++)
            {
                copy[random.Next(copy.Length)] = (byte)random.Next(256);
            }

            CoversTheText(Shape(ColorFontMaker.SetTables(good, ("morx", copy)), text), text);
        }
    }

    [Fact]
    public void AStateMachineThatNeverAdvancesStopsAtTheBound()
    {
        // Every glyph sends the machine to the same state with dontAdvance: the step budget ends it.
        byte[] font = Font(out Ids g, i =>
        {
            byte[] classes = MorxFontMaker.Lookup8(i.A, [4]);
            int[][] entries = [[0, 0], [0, 0x4000]];
            int[][] states = [[0, 0, 0, 0, 1], [0, 0, 0, 0, 1]];
            return [MorxFontMaker.Subtable(0, MorxFontMaker.Stx(5, classes, states, entries))];
        });
        Assert.Equal([g.A, g.A], Glyphs(Shape(font, "AA")));
    }

    [Fact]
    public void AnInsertionTableThatNeverStopsCannotMultiplyTheText()
    {
        // Every A inserts 31 glyphs before itself and asks not to advance: the glyph limit (8 per glyph and 64) and the step budget end it.
        byte[] font = Font(out Ids g, i =>
        {
            byte[] classes = MorxFontMaker.Lookup6((i.A, 4));
            int[][] entries = [[0, 0, 0xFFFF, 0xFFFF], [0, 0x4000 | 0x0800 | (31 << 5), 0, 0xFFFF]];
            int[][] states = [[0, 0, 0, 0, 1], [0, 0, 0, 0, 1]];
            byte[] list = [.. Enumerable.Range(0, 31).SelectMany(_ => new byte[] { 0, (byte)i.B })];
            return [MorxFontMaker.Subtable(5, MorxFontMaker.Stx(5, classes, states, entries, list))];
        });
        ShapedText run = Shape(font, "AAAA");
        Assert.InRange(run.GlyphCount, 4, (8 * 4) + 64);
        CoversTheText(run, "AAAA");
        Assert.Contains(g.A, Glyphs(run));
    }

    private static int Pad(int n) => (n + 3) & ~3;

    private static byte[] Padded(byte[] b) => [.. b, .. new byte[Pad(b.Length) - b.Length]];

    private static byte[] U32(int v) => [(byte)(v >> 24), (byte)(v >> 16), (byte)(v >> 8), (byte)v];

    private static byte[] Concat(params byte[][] parts) => [.. parts.SelectMany(p => p)];

    [Fact]
    public void ARunOfManyClustersInAMorxFontIsShapedWithoutOverrunningTheSpareClusterBuffer()
    {
        // The shaper's cluster arrays start at 16 entries and its glyph arrays at 32: 20 to 40 clusters used to run off the spare cluster array
        // when the morx result was rebuilt (a system UI font on macOS crashed at its first paragraph).
        byte[] font = Font(out Ids g, ids => Sequences(ids));
        var catalog = new FontCatalog();
        Assert.True(catalog.AddFont(font, "MorxTest"));
        var shaper = new TextShaper(catalog);
        foreach (string text in new[]
        {
            "ABCDEABCDEABCDEABCDEABCDE",
            "ABCDEABCDEABCDEABCDEABCDEABCDEABCDEABCDE",
            "A\U0001F1E9\U0001F1EAB\U0001F468\u200D\U0001F469\u200D\U0001F467C1\uFE0F\u20E3\U0001F44D\U0001F3FDDEABCDEABCDEABCDEABCDE",
            "ABC",
            new string('A', 300),
            "ABCDEABCDEABCDEABCDEABCDE",
        })
        {
            ShapedText run = shaper.Shape(text, TestFonts.Request("MorxTest", 100));
            int at = 0;
            foreach (GlyphCluster c in run.Clusters)
            {
                Assert.Equal(at, c.TextStart);
                Assert.InRange(c.GlyphStart + c.GlyphCount, 0, run.GlyphCount);
                at += c.TextLength;
            }

            Assert.Equal(text.Length, at);
        }
    }
}
