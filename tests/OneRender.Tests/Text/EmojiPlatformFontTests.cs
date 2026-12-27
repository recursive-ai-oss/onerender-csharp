using System.Linq;
using System.Collections.Generic;
using System.Threading;
using OneFont;
using OneRender.Style;
using OneRender.TestSupport;
using OneRender.Text;

namespace OneRender.Tests.Text;

// Emoji sequences in the fonts platforms ship: Segoe UI Emoji forms them with GSUB and gives U+FE0F a wide glyph of its own, Apple Color
// Emoji with morx. The fonts here are generated to behave the same way; the real ones can't be redistributed.
public class EmojiPlatformFontTests
{
    private static ShapedText Shape(byte[] font, string family, string text, float size = 100)
    {
        var catalog = new FontCatalog();
        Assert.True(catalog.AddFont(font, family));
        return new TextShaper(catalog).Shape(text, TestFonts.Request(family, size));
    }

    private static int Box(FontBuilder fb, int advance) => fb.AddGlyph(ColorFontMaker.Box(0, 0, Math.Max(advance - 100, 100), 700), advance);

    // A Segoe-like font: U+FE0F maps to a glyph 1.4 em wide, the keycap mark has no width, and the keycap is a ligature over the whole sequence.
    private static byte[] SegoeLike(bool keycapWithoutSelector = false, bool family = true)
    {
        var fb = new FontBuilder(1000) { FamilyName = "SegoeLike" };
        fb.Map('A', Box(fb, 500));
        fb.Map('B', Box(fb, 600));
        fb.Map('1', Box(fb, 600));
        fb.Map(0xFE0F, fb.AddGlyph(null, 1400));
        fb.Map(0x20E3, fb.AddGlyph(null, 0));
        fb.Map(0x200D, fb.AddGlyph(null, 700));
        int man = Box(fb, 1000), woman = Box(fb, 1000), girl = Box(fb, 1000);
        fb.Map(0x1F468, man);
        fb.Map(0x1F469, woman);
        fb.Map(0x1F467, girl);
        fb.Map(' ', fb.AddGlyph(null, 300));
        int keycap = Box(fb, 1000);
        if (keycapWithoutSelector)
        {
            fb.MapSequence([0x31, 0x20E3], keycap);
        }
        else
        {
            fb.MapSequence([0x31, 0xFE0F, 0x20E3], keycap);
        }

        if (family)
        {
            fb.MapSequence([0x1F468, 0x200D, 0x1F469, 0x200D, 0x1F467], Box(fb, 1300));
        }

        return fb.Build();
    }

    // Unicode 15 section 5.21 and CSS Text 3 section 4.1.2: a default-ignorable code point neither draws nor advances, whatever the font maps.
    [Fact]
    public void ASelectorTakesNoAdvanceEvenWhenTheFontHasAGlyphForIt()
    {
        byte[] font = SegoeLike();
        Assert.Equal(50f, Shape(font, "SegoeLike", "A").Width, 0.01f);
        ShapedText run = Shape(font, "SegoeLike", "A\uFE0F");
        Assert.Equal(50f, run.Width, 0.01f);
        Assert.Equal(0, run.MissingGlyphCount);
        // The selector's glyph is not drawn either.
        for (int i = 0; i < run.GlyphCount; i++)
        {
            if (run.Advances[i] == 0)
            {
                Assert.Equal(0, run.GlyphIds[i]);
            }
        }
    }

    [Fact]
    public void AJoinerTheFontMapsTakesNoRoomWhenNoLigatureFormsOverIt()
    {
        byte[] font = SegoeLike(family: false);
        // Man, joiner, woman without a family glyph: two figures side by side, nothing for the joiner.
        ShapedText run = Shape(font, "SegoeLike", "\U0001F468\u200D\U0001F469");
        Assert.Equal(200f, run.Width, 0.01f);
    }

    [Fact]
    public void AKeycapLigatureOverTheSelectorFormsWhenTheFontMapsTheSelector()
    {
        ShapedText run = Shape(SegoeLike(), "SegoeLike", "1\uFE0F\u20E3");
        Assert.Equal(100f, run.Width, 0.5f);
        Assert.Single(run.Clusters.ToArray());
        Assert.Equal(3, run.Clusters[0].TextLength);
    }

    [Fact]
    public void AKeycapLigatureWithoutTheSelectorFormsWhenTheTextHasIt()
    {
        // The font maps U+FE0F but forms the keycap over 1 U+20E3 only: the selector is not in the way.
        ShapedText run = Shape(SegoeLike(keycapWithoutSelector: true), "SegoeLike", "1\uFE0F\u20E3");
        Assert.Equal(100f, run.Width, 0.5f);
        Assert.Single(run.Clusters.ToArray());
        Assert.Equal(100f, Shape(SegoeLike(keycapWithoutSelector: true), "SegoeLike", "1\u20E3").Width, 0.5f);
    }

    [Fact]
    public void AFamilySequenceIsOneGlyphWhenTheFontHasTheLigature()
    {
        ShapedText run = Shape(SegoeLike(), "SegoeLike", "A\U0001F468\u200D\U0001F469\u200D\U0001F467B");
        Assert.Equal(50f + 130f + 60f, run.Width, 0.5f);
        Assert.Equal(3, run.Clusters.Length);
        Assert.Equal(8, run.Clusters[1].TextLength);
    }

    // Segoe UI Emoji forms a family by cascade: the person before a joiner becomes a left figure and the joiner with the person after it
    // becomes a ligature glyph (a right figure), so the second figure is a glyph whose first character is the joiner.
    private static byte[] JoinerLigatureFont()
    {
        var fb = new FontBuilder(1000) { FamilyName = "JoinerLig" };
        fb.Map('A', Box(fb, 500));
        fb.Map('B', Box(fb, 600));
        fb.Map(0x200D, fb.AddGlyph(null, 0));
        fb.MapSequence([0x200D, 0x42], Box(fb, 700));
        return fb.Build();
    }

    // A ligature of U+200D and the next character is a glyph of its own: only a joiner's own glyph is hidden, so A U+200D B shapes as
    // [A, ligature]. Segoe UI Emoji's families are built this way.
    [Fact]
    public void AGlyphMadeFromAJoinerAndTheCharacterAfterItIsKept()
    {
        byte[] font = JoinerLigatureFont();
        OneFont.FontFace face = OneFont.FontFace.Load(font);
        var raw = new OneFont.ShapedRun();
        OneFont.TextShaping.ShapeRun("A\u200DB", face, raw);
        string shaperSays = string.Join(",", raw.Glyphs.ToArray().Select(g => g.GlyphId));
        ShapedText run = Shape(font, "JoinerLig", "A\u200DB");
        Assert.True(run.Width > 100f, "OneFont gave glyphs [" + shaperSays + "], width " + run.Width);
    }

    // ---- font order ------------------------------------------------------------------------------------------------------

    private sealed class Emoji(Func<byte[]?> load) : ISystemFontProvider
    {
        public int Asked;

        public IReadOnlyList<SystemFontFace> GetFaces(string family) => [];

        public SystemFontFace? FindByName(string name) => null;

        public SystemFontFace? FindFallback(int codePoint) => null;

        public SystemFontFace? FindColorEmojiFace()
        {
            Asked++;
            return new SystemFontFace("Installed Emoji", 400, FontStyleKind.Normal, 100, null, null, load);
        }
    }

    // An outline font covering the thumbs up and the heart, and a colour font (an sbix table marks it) covering the same code points.
    private static byte[] Outlines(string name)
    {
        var fb = new FontBuilder(1000) { FamilyName = name };
        fb.Map(0x1F44D, Box(fb, 1000));
        fb.Map(0x2764, Box(fb, 1000));
        fb.Map(0x1F600, Box(fb, 1000));
        fb.Map(0xFE0F, fb.AddGlyph(null, 0));
        return fb.Build();
    }

    private static byte[] Colour(string name) =>
        ColorFontMaker.SetTables(Outlines(name), ("sbix", ColorFontMaker.GetTable(ColorFontMaker.Sbix(), "sbix")));

    private static byte[] Latin()
    {
        var fb = new FontBuilder(1000) { FamilyName = "Latin" };
        fb.Map('A', Box(fb, 500));
        fb.Map(' ', fb.AddGlyph(null, 300));
        return fb.Build();
    }

    private static string FaceOf(ShapedText run, int segment) => run.Segments[segment].Face.Face.FamilyName;

    private static (TextShaper Shaper, Emoji Provider, int[] Reads) Setup(bool installed = true, bool registeredColour = false)
    {
        int[] reads = [0];
        var provider = new Emoji(() =>
        {
            Interlocked.Increment(ref reads[0]);
            return Colour("Installed Emoji");
        });
        var catalog = new FontCatalog(null, null, installed ? provider : null);
        Assert.True(catalog.AddFont(Latin(), "Latin"));
        Assert.True(catalog.AddFont(Outlines("Symbols"), "Symbols")); // a registered text face that also covers the emoji
        if (registeredColour)
        {
            Assert.True(catalog.AddFont(Colour("Registered Emoji"), "Registered Emoji"));
        }

        return (new TextShaper(catalog), provider, reads);
    }

    [Fact]
    public void AnEmojiPresentationClusterTriesTheInstalledColourFaceBeforeASymbolFace()
    {
        (TextShaper shaper, _, int[] reads) = Setup();
        FontRequest request = TestFonts.Request("Latin", 40);
        Assert.Equal("Installed Emoji", FaceOf(shaper.Shape("\U0001F44D", request), 0)); // Emoji_Presentation=Yes
        Assert.Equal("Installed Emoji", FaceOf(shaper.Shape("\u2764\uFE0F", request), 0)); // a following U+FE0F
        Assert.Equal(1, reads[0]);
    }

    [Fact]
    public void TextPresentationKeepsTheTextFace()
    {
        (TextShaper shaper, _, _) = Setup();
        FontRequest request = TestFonts.Request("Latin", 40);
        Assert.Equal("Symbols", FaceOf(shaper.Shape("\u2764", request), 0)); // text by default
        Assert.Equal("Symbols", FaceOf(shaper.Shape("\u2764\uFE0E", request), 0)); // VS15
        FontFeatureSettings text = FontFeatureSettings.Default.WithEmoji(FontFeatureSettings.EmojiText);
        Assert.Equal("Symbols", FaceOf(shaper.Shape("\U0001F44D", TestFonts.Request("Latin", 40, features: text)), 0)); // font-variant-emoji: text
    }

    [Fact]
    public void TheInstalledFaceIsNotReadUntilAnEmojiIsShaped()
    {
        (TextShaper shaper, Emoji provider, int[] reads) = Setup();
        FontRequest request = TestFonts.Request("Latin", 40);
        shaper.Shape("AAA AA", request);
        shaper.Shape("\u2764", request);
        Assert.Equal(0, reads[0]);
        Assert.Equal(0, provider.Asked);
        shaper.Shape("\U0001F600", request);
        Assert.Equal(1, reads[0]);
        Assert.Equal(1, provider.Asked);
    }

    [Fact]
    public void ARegisteredColourFaceIsPreferredToASymbolFaceWhenNothingIsInstalled()
    {
        (TextShaper shaper, _, _) = Setup(installed: false, registeredColour: true);
        Assert.Equal("Registered Emoji", FaceOf(shaper.Shape("\U0001F44D", TestFonts.Request("Latin", 40)), 0));
    }

    [Fact]
    public void AnInstalledFaceThatLacksTheClusterLeavesTheChoiceToTheList()
    {
        // The installed colour face only has U+1F600: a thumbs up falls through to the registered faces as before.
        var catalog = new FontCatalog(null, null, new Emoji(() => ColorFontMaker.SetTables(Latin(), ("sbix", ColorFontMaker.GetTable(ColorFontMaker.Sbix(), "sbix")))));
        Assert.True(catalog.AddFont(Latin(), "Latin"));
        Assert.True(catalog.AddFont(Outlines("Symbols"), "Symbols"));
        Assert.Equal("Symbols", FaceOf(new TextShaper(catalog).Shape("\U0001F44D", TestFonts.Request("Latin", 40)), 0));
    }

    [Fact]
    public void AFontTheAuthorNamedThatHasTheEmojiKeepsIt()
    {
        (TextShaper shaper, _, _) = Setup();
        Assert.Equal("Symbols", FaceOf(shaper.Shape("\U0001F44D", TestFonts.Request("Symbols", 40)), 0)); // Emoji_Presentation only: the named font wins
    }

    // A host that has no installed-emoji answer but whose fallback query returns a colour face for emoji characters.
    private sealed class FallbackOnly(Func<byte[]?> load) : ISystemFontProvider
    {
        public IReadOnlyList<SystemFontFace> GetFaces(string family) => [];

        public SystemFontFace? FindByName(string name) => null;

        public SystemFontFace? FindFallback(int codePoint) =>
            codePoint is 0x2764 or 0x1F44D or 0x1F600 ? new SystemFontFace("Fallback Emoji", 400, FontStyleKind.Normal, 100, null, null, load) : null;
    }

    private static byte[] ColrEmoji()
    {
        var fb = new FontBuilder(1000) { FamilyName = "Fallback Emoji" };
        fb.Map(0x1F44D, Box(fb, 1000));
        fb.Map(0x1F3FD, Box(fb, 1000));
        fb.Map(0x2764, Box(fb, 1000));
        fb.Map(0xFE0F, fb.AddGlyph(null, 0));
        return ColorFontMaker.SetTables(fb.Build(), ("COLR", ColorFontMaker.GetTable(ColorFontMaker.Colr(), "COLR")), ("CPAL", ColorFontMaker.GetTable(ColorFontMaker.Colr(), "CPAL")));
    }

    // UTS #51 section 4: a colour face reached only through the fallback query draws emoji presentation clusters whole, even though a text
    // face in the list covers their base character.
    [Fact]
    public void AColourFaceFoundOnlyByTheFallbackQueryDrawsEmojiClustersWhole()
    {
        var catalog = new FontCatalog(null, null, new FallbackOnly(ColrEmoji));
        Assert.True(catalog.AddFont(Latin(), "Latin"));
        Assert.True(catalog.AddFont(Outlines("Symbols"), "Symbols"));
        var shaper = new TextShaper(catalog);
        FontRequest request = TestFonts.Request("Latin, Symbols", 40);
        ShapedText heart = shaper.Shape("\u2764\uFE0F", request);
        Assert.Equal("Fallback Emoji", FaceOf(heart, 0));
        Assert.Equal(1, heart.Segments.Length);
        ShapedText thumb = shaper.Shape("\U0001F44D\U0001F3FD", request);
        Assert.Equal(1, thumb.Segments.Length);
        Assert.Equal("Fallback Emoji", FaceOf(thumb, 0));
        Assert.Equal(1, thumb.Clusters.Length);
        // Text presentation keeps the text face.
        Assert.Equal("Symbols", FaceOf(shaper.Shape("\u2764", request), 0));
        Assert.Equal("Symbols", FaceOf(shaper.Shape("\u2764\uFE0E", request), 0));
    }
}
