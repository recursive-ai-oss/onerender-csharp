using OneRender.Image;
using OneRender.TestSupport;
using OneRender.Text;

namespace OneRender.Tests.Text;

// U+2011 is U+2010 that allows no line break (compatibility decomposition, UnicodeData.txt). A font with only the latter draws it.
public class StandInCharacterTests
{
    [Theory]
    [InlineData("Liberation Sans")]
    [InlineData("Liberation Serif")]
    [InlineData("Liberation Mono")]
    [InlineData("Carlito")]
    [InlineData("Caladea")]
    public void ANonBreakingHyphenIsDrawnAsTheHyphen(string family)
    {
        var shaper = new TextShaper(FontProviders.CreateDefault().Catalog);
        FontRequest request = TestFonts.Request(family);
        ShapedText plain = shaper.Shape("a\u2010b", request), joined = shaper.Shape("a\u2011b", request);

        Assert.Equal(plain.Width, joined.Width);
        Assert.Equal(plain.GlyphIds.ToArray(), joined.GlyphIds.ToArray());
        Assert.DoesNotContain(0, joined.GlyphIds.ToArray());
        Assert.Equal("a\u2011b", joined.Text.ToString());
    }

    // Widths Chrome 156 gives these characters at 100 px with the same font files: Caladea has no figure space or narrow no-break space,
    // Noto Sans Gujarati no no-break space, figure space or digits.
    [Theory]
    [InlineData("Caladea", "\u00A0", 22.0)]
    [InlineData("Caladea", "\u2007", 51.7)]
    [InlineData("Caladea", "\u202F", 11.0)]
    [InlineData("Carlito", "\u2007", 53.91)]
    [InlineData("Liberation Mono", "\u2007", 60.02)]
    public void ASpaceIsAsWideAsChromes(string family, string space, double chrome)
    {
        var shaper = new TextShaper(FontProviders.CreateDefault().Catalog);
        ShapedText run = shaper.Shape(space, TestFonts.Request(family, size: 100));

        Assert.Equal(chrome, run.Width, 0.05);
        Assert.Equal(family, run.Segments[0].Face.FamilyName);
        Assert.DoesNotContain(0, run.GlyphIds.ToArray());
    }

    [Fact]
    public void ShapingThemAgainAllocatesNothing()
    {
        var shaper = new TextShaper(FontProviders.CreateDefault().Catalog);
        FontRequest request = TestFonts.Request("Caladea");
        var run = new ShapedText();
        for (int i = 0; i < 3; i++)
        {
            shaper.ShapeInto(run, "USB\u2011C\u00A0\u2007", request);
        }

        long before = GC.GetAllocatedBytesForCurrentThread();
        shaper.ShapeInto(run, "USB\u2011C\u00A0\u2007", request);
        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
    }

    // A letter typed with a separate accent is shaped as the letter the font has composed (canonical equivalence, UAX #15), in one cluster.
    [Fact]
    public void ALetterAndItsSeparateAccentAreTheComposedLetter()
    {
        var shaper = new TextShaper(FontProviders.CreateDefault().Catalog);
        FontRequest request = TestFonts.Request("Liberation Sans");
        ShapedText one = shaper.Shape("\u00E9", request), two = shaper.Shape("e\u0301", request);

        Assert.Equal(one.GlyphIds.ToArray(), two.GlyphIds.ToArray());
        Assert.Equal(2, Assert.Single(two.Clusters.ToArray()).TextLength);
    }

    // Hebrew points reach the font in one order, whatever order they were typed in.
    [Fact]
    public void HebrewPointsGiveTheSameGlyphsInEitherTypingOrder()
    {
        var shaper = new TextShaper(FontProviders.CreateDefault().Catalog);
        FontRequest request = TestFonts.Request("Liberation Serif");
        ShapedText dotFirst = shaper.Shape("\u05E9\u05C1\u05B8", request), vowelFirst = shaper.Shape("\u05E9\u05B8\u05C1", request);

        Assert.Equal(dotFirst.GlyphIds.ToArray(), vowelFirst.GlyphIds.ToArray());
        Assert.Equal(dotFirst.Width, vowelFirst.Width);
    }
}
