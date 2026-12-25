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

    [Fact]
    public void ShapingItAgainAllocatesNothing()
    {
        var shaper = new TextShaper(FontProviders.CreateDefault().Catalog);
        FontRequest request = TestFonts.Request("Liberation Sans");
        var run = new ShapedText();
        for (int i = 0; i < 3; i++)
        {
            shaper.ShapeInto(run, "USB\u2011C", request);
        }

        long before = GC.GetAllocatedBytesForCurrentThread();
        shaper.ShapeInto(run, "USB\u2011C", request);
        Assert.Equal(0, GC.GetAllocatedBytesForCurrentThread() - before);
    }
}
