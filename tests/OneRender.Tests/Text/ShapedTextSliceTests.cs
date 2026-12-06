using System.Linq;
using OneRender.Style;
using OneRender.TestSupport;
using OneRender.Text;

namespace OneRender.Tests.Text;

// CSS Text 3 section 4.4: text in adjacent inline boxes with no styling change is shaped together. The piece of a joined run that one box
// lays out keeps the forms the neighbours gave it.
public class ShapedTextSliceTests
{
    private static TextShaper Shaper()
    {
        var c = new FontCatalog(aliases: new DefaultFontAliases());
        Assert.True(c.AddFont(TestFonts.Data("NotoSans-Bidi-Subset.ttf"), "Bidi", 400, FontStyleKind.Normal));
        return new TextShaper(c);
    }

    [Fact]
    public void PiecesOfAJoinedArabicRunKeepTheirJoiningForms()
    {
        TextShaper shaper = Shaper();
        const string text = "\u0633\u0644\u0633\u0644"; // four letters that join on both sides
        ShapedText whole = shaper.Shape(text, TestFonts.Request("Bidi", 24), rightToLeft: true);
        ShapedText? left = whole.Slice(0, 2, text.AsSpan(0, 2));
        ShapedText? right = whole.Slice(2, 4, text.AsSpan(2, 2));
        Assert.NotNull(left);
        Assert.NotNull(right);

        // Display order of a right to left run: the later characters come first.
        int[] expected = whole.GlyphIds.ToArray();
        int[] got = right!.GlyphIds.ToArray().Concat(left!.GlyphIds.ToArray()).ToArray();
        Assert.Equal(expected, got);
        Assert.Equal(whole.Width, left.Width + right.Width, 3);

        // Shaped apart, the same letters take other forms.
        ShapedText alone = shaper.Shape(text.Substring(0, 2), TestFonts.Request("Bidi", 24), rightToLeft: true);
        Assert.NotEqual(left.GlyphIds.ToArray(), alone.GlyphIds.ToArray());
    }

    [Fact]
    public void ASliceThroughAClusterIsRefused()
    {
        TextShaper shaper = Shaper();
        const string text = "\u0644\u0627"; // lam-alef is one glyph over two characters
        ShapedText whole = shaper.Shape(text, TestFonts.Request("Bidi", 24), rightToLeft: true);
        Assert.Null(whole.Slice(0, 1, text.AsSpan(0, 1)));
    }
}
