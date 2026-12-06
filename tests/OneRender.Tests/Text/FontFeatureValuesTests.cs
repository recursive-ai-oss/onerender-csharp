using OneRender.Text;

namespace OneRender.Tests.Text;

// CSS Fonts 4 section 6.4: font-variant-alternates reads names through the document's @font-feature-values rules.
public class FontFeatureValuesTests
{
    private static FontFeatureValues Table()
    {
        var t = new FontFeatureValues();
        t.Add("Fancy", "styleset", "AlTw", [5]);
        t.Add("fancy", "styleset", "several", [1, 3, 5]);
        t.Add("fancy", "swash", "curl", [2]);
        t.Add("fancy", "character-variant", "cv", [7, 2]);
        return t;
    }

    [Fact]
    public void NamesMatchCaseSensitivelyAndFamiliesWithoutCase()
    {
        FontFeatureValues t = Table();
        Assert.Equal("\"ss05\" 1", FontFeatureValues.ToSettings("styleset(AlTw)", t, ["FANCY"]));
        Assert.Equal("", FontFeatureValues.ToSettings("styleset(altw)", t, ["fancy"]));
        Assert.Equal("", FontFeatureValues.ToSettings("styleset(AlTw)", t, ["other", "sans-serif"]));
    }

    [Fact]
    public void UndefinedNamesAreIgnoredAndValuesMapToFeatures()
    {
        FontFeatureValues t = Table();
        Assert.Equal("\"ss01\" 1, \"ss03\" 1, \"ss05\" 1", FontFeatureValues.ToSettings("styleset(nope, several)", t, ["fancy"]));
        Assert.Equal("\"swsh\" 2, \"cswh\" 2", FontFeatureValues.ToSettings("swash(curl)", t, ["fancy"]));
        Assert.Equal("\"cv07\" 2", FontFeatureValues.ToSettings("character-variant(cv)", t, ["fancy"]));
        Assert.Equal("\"hist\" 1", FontFeatureValues.ToSettings("historical-forms", null, ["fancy"]));
    }

    [Fact]
    public void ValueGrammarIsChecked()
    {
        Assert.True(FontFeatureValues.IsValidAlternates("normal"));
        Assert.True(FontFeatureValues.IsValidAlternates("historical-forms styleset(a, b) swash(c)"));
        Assert.False(FontFeatureValues.IsValidAlternates("swash(a, b)"));
        Assert.False(FontFeatureValues.IsValidAlternates("styleset(a) styleset(b)"));
        Assert.False(FontFeatureValues.IsValidAlternates("bogus(a)"));
    }

    [Fact]
    public void HexEscapesInNamesAreOneName()
    {
        Assert.Equal("\"ss05\" 1", FontFeatureValues.ToSettings("styleset(\\41 lTw)", Table(), ["fancy"]));
        Assert.Equal("\"ss05\" 1", FontFeatureValues.ToSettings("styleset(A\\6c Tw)", Table(), ["fancy"]));
    }

    [Fact]
    public void FamilyPreludeAcceptsStringsAndIdentifierRuns()
    {
        Assert.Equal(["Two Words", "x y"], FontFeatureValues.ParseFamilies("\"Two Words\", x y"));
        Assert.Null(FontFeatureValues.ParseFamilies("a,,b"));
    }
}
