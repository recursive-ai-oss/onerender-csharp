using OneFont;
using OneRender.Style;
using OneRender.Text;

namespace OneRender.Tests.Text;

// Font descriptors and matching rules of CSS Fonts 4/5 that the WPT font tests exercise: auto descriptors, the font-variation-settings
// descriptor, font-synthesis-style: oblique-only, optional ligatures under letter-spacing, and font-size-adjust metric stand-ins.
public class FontDescriptorTests
{
    private static readonly byte[] Sans = TestFonts.Liberation("LiberationSans-Regular.ttf");

    [Fact]
    public void AutoDescriptorsAreAutoAndExplicitOnesAreNot()
    {
        FontFaceRule bare = TestFonts.Rule("A", "url(a.ttf)");
        Assert.True(bare.WeightAuto);
        Assert.True(bare.StretchAuto);
        Assert.True(bare.StyleAuto);

        FontFaceRule explicitRule = TestFonts.Rule("A", "url(a.ttf)", ("font-weight", "100 900"), ("font-stretch", "75%"), ("font-style", "normal"));
        Assert.False(explicitRule.WeightAuto);
        Assert.False(explicitRule.StretchAuto);
        Assert.False(explicitRule.StyleAuto);

        FontFaceRule autoRule = TestFonts.Rule("A", "url(a.ttf)", ("font-weight", "auto"), ("font-stretch", "auto"), ("font-style", "auto"));
        Assert.True(autoRule.WeightAuto);
        Assert.True(autoRule.StretchAuto);
        Assert.True(autoRule.StyleAuto);
    }

    [Theory]
    [InlineData("'slnt' -20", 1, "slnt", -20f)]
    [InlineData("\"wdth\" 125, 'opsz' 144, 'wght' 600.7", 3, "wght", 600.7f)]
    public void VariationSettingsDescriptorParses(string text, int count, string lastTag, float lastValue)
    {
        FontVariationSettings? s = FontVariationSettings.Parse(text);
        Assert.NotNull(s);
        Assert.Equal(count, s.Count);
        Assert.Equal(lastTag, s.TagAt(count - 1));
        Assert.Equal(lastValue, s.ValueAt(count - 1));
    }

    [Theory]
    [InlineData("normal")]
    [InlineData("")]
    [InlineData("wght 400")]
    [InlineData("'wght'")]
    [InlineData("'wght' x")]
    [InlineData("'wgh' 400")]
    public void VariationSettingsDescriptorRejectsInvalidText(string text) => Assert.Null(FontVariationSettings.Parse(text));

    [Fact]
    public void ObliqueOnlyKeepsItalicOffObliqueFacesWhileAnUprightOneExists()
    {
        var catalog = new FontCatalog(aliases: new DefaultFontAliases());
        FontFace face = FontFace.Load(Sans);
        catalog.AddFont(face, "T", 400, FontStyleKind.Normal);
        catalog.AddFont(FontFace.Load(Sans), "T", 400, FontStyleKind.Oblique);

        ResolvedFace plain = catalog.Resolve(TestFonts.Request("T", style: FontStyleKind.Italic)).PrimaryFace!;
        Assert.Equal(FontStyleKind.Oblique, plain.Entry.Style);

        FontSynthesis oblique = FontSynthesis.All | FontSynthesis.ObliqueOnly;
        ResolvedFace only = catalog.Resolve(TestFonts.Request("T", style: FontStyleKind.Italic, synthesis: oblique)).PrimaryFace!;
        Assert.Equal(FontStyleKind.Normal, only.Entry.Style);
        Assert.False(only.SyntheticItalic);
    }

    [Fact]
    public void LetterSpacingTurnsOffOptionalLigaturesEvenWhenThePropertyAskedForThem()
    {
        FontFeatureSettings spaced = FontFeatureSet.Empty.With(FontFeatureSet.Ligatures, "common-ligatures").Resolve(kerningNone: false, spaced: true);
        Assert.True(Has(spaced, "liga", 0));

        FontFeatureSettings tight = FontFeatureSet.Empty.With(FontFeatureSet.Ligatures, "common-ligatures").Resolve(kerningNone: false, spaced: false);
        Assert.False(Has(tight, "liga", 0));
    }

    private static bool Has(FontFeatureSettings settings, string tag, int value)
    {
        foreach (FontFeature f in settings.Features)
        {
            if (f.Tag == tag && f.Value == value)
            {
                return true;
            }
        }

        return false;
    }

    [Fact]
    public void QuotedGenericNamesAreOrdinaryFamilies()
    {
        var catalog = new FontCatalog(aliases: new DefaultFontAliases());
        catalog.AddFont(FontFace.Load(Sans), "Liberation Sans", 400, FontStyleKind.Normal);
        FontFamilyName[] names = [new FontFamilyName("cursive"), FontFamilyName.OfGeneric(GenericFamily.SansSerif)];
        ResolvedFace face = catalog.Resolve(new FontRequest(names, 16)).PrimaryFace!;
        // The quoted name finds no family of that name, so the sans-serif generic that follows it answers.
        Assert.Equal("Liberation Sans", face.FamilyName);
    }
}
