using System.Linq;
using OneFont;
using OneRender.Style;
using OneRender.Text;
using Xunit;

namespace OneRender.Tests.Text;

/// <summary>
/// Variable fonts (CSS Fonts 4 §2.2 to §2.4, §5, §7.1, §7.2): a face with axes is drawn and measured at the instance the used font
/// properties choose.
/// </summary>
public class VariableFontTests
{
    private const string Sans = "variable/schibsted-grotesk/schibsted-grotesk-latin-arrows-wght.woff2";
    private const string Serif = "variable/newsreader/newsreader-latin-opsz-normal.woff2";
    private const string Text = "Hamburgefonstiv";

    private static (FontCatalog Catalog, TextShaper Shaper) Make(string family, string file, params (string Name, string Value)[] descriptors)
    {
        var resolver = new MapResolver().Add(file, TestFonts.Data(file));
        var catalog = new FontCatalog(resolver, new DefaultFontAliases());
        var all = new List<(string, string)>(descriptors);
        catalog.AddFontFace(TestFonts.Rule(family, "url(" + file + ") format(woff2)", [.. all]));
        return (catalog, new TextShaper(catalog));
    }

    private static FontRequest Request(string family, float size, float weight = 400, FontStyleKind style = FontStyleKind.Normal, FontVariationSettings? variations = null, bool opticalAuto = true)
    {
        Assert.True(FontCss.TryParseFamilyList(family, out FontFamilyName[] list));
        return new FontRequest(list, size, weight, style, 14, 100, FontSynthesis.All, null, null, variations, opticalAuto);
    }

    private static ShapedTextSegment Segment(TextShaper shaper, FontRequest r) => shaper.Shape(Text, r).Segments[0];

    private static float Axis(FontFace face, string tag)
    {
        foreach (FontVariation v in face.Variations)
        {
            if (v.Tag == tag)
            {
                return v.Value;
            }
        }

        throw new InvalidOperationException("no axis " + tag);
    }

    [Fact]
    public void AWeightRangeServesEveryWeightFromOneFaceWithoutFakingBold()
    {
        (_, TextShaper shaper) = Make("V", Sans, ("font-weight", "400 900"));
        ShapedText w400 = shaper.Shape(Text, Request("V", 30, 400));
        ShapedText w700 = shaper.Shape(Text, Request("V", 30, 700));
        ShapedText w900 = shaper.Shape(Text, Request("V", 30, 900));

        Assert.Equal(400, Axis(w400.Segments[0].Face.Face, "wght"));
        Assert.Equal(700, Axis(w700.Segments[0].Face.Face, "wght"));
        Assert.Equal(900, Axis(w900.Segments[0].Face.Face, "wght"));
        Assert.True(w700.Width > w400.Width + 1, "700 is wider than 400");
        Assert.True(w900.Width > w700.Width + 1, "900 is wider than 700");
        Assert.False(w900.Segments[0].Face.SyntheticBold);
        Assert.True(w900.Segments[0].Face.Face.IsBold);
    }

    [Fact]
    public void TheInstanceHasHeavierOutlinesThanTheRegularOne()
    {
        (_, TextShaper shaper) = Make("V", Sans, ("font-weight", "400 900"));
        FontFace regular = Segment(shaper, Request("V", 30, 400)).Face.Face;
        FontFace bold = Segment(shaper, Request("V", 30, 700)).Face.Face;
        int g = regular.GetGlyphIndex('l');
        (float minX, _, float maxX, _) = regular.GetOutline(g).TightBox();
        (float bMinX, _, float bMaxX, _) = bold.GetOutline(g).TightBox();
        Assert.True(bMaxX - bMinX > maxX - minX, "the stem of l is thicker at 700");
        Assert.True(bold.GetAdvance(g) > regular.GetAdvance(g));
    }

    [Fact]
    public void TheWeightIsClampedToTheDescriptorRange()
    {
        (_, TextShaper shaper) = Make("N", Serif, ("font-weight", "300 500"));
        ResolvedFace heavy = Segment(shaper, Request("N", 30, 900)).Face;
        Assert.Equal(500, Axis(heavy.Face, "wght"));
        Assert.True(heavy.SyntheticBold, "a rule that stops at 500 still gets synthetic bold for 900");
        Assert.Equal(300, Axis(Segment(shaper, Request("N", 30, 100)).Face.Face, "wght"));
    }

    [Theory]
    [InlineData("50% 200%")]
    [InlineData(null)]
    public void AWebFontWithAWidthAxisFollowsTheRequestedStretch(string? range)
    {
        const string file = "variable/noto-sans/NotoSans-Variable-Subset.ttf";
        var catalog = new FontCatalog(new MapResolver().Add(file, TestFonts.Data(file)), new DefaultFontAliases());
        var d = new List<(string, string)>();
        if (range is not null)
        {
            d.Add(("font-stretch", range));
        }

        catalog.AddFontFace(TestFonts.Rule("W", "url(" + file + ") format(truetype)", [.. d]));
        var shaper = new TextShaper(catalog);
        double narrow = 0, wide = 0;
        foreach (float stretch in new[] { 75f, 100f })
        {
            FontRequest r = TestFonts.Request("W", 22, 400, stretch: stretch);
            ShapedText t = shaper.Shape(Text, r);
            Assert.Equal(stretch, Axis(t.Segments[0].Face.Face, "wdth"));
            if (stretch == 75f) { narrow = t.Width; } else { wide = t.Width; }
        }

        Assert.True(wide > narrow + 1, "100% is wider than 75%");
    }

    [Fact]
    public void AFaceWithAnExplicitWeightStaysAtItsOneWeight()
    {
        (_, TextShaper shaper) = Make("V", Sans, ("font-weight", "400"));
        Assert.Equal(400, Axis(Segment(shaper, Request("V", 30, 700)).Face.Face, "wght"));
    }

    [Fact]
    public void AFaceWithoutAWeightDescriptorFollowsTheFontsWeightAxis()
    {
        // CSS Fonts 4 §4.4: the descriptor's initial value, auto, lets a variable font serve every weight its axis covers.
        (_, TextShaper shaper) = Make("V", Sans);
        Assert.Equal(700, Axis(Segment(shaper, Request("V", 30, 700)).Face.Face, "wght"));
    }

    [Fact]
    public void OpticalSizeFollowsTheFontSizeUnlessTurnedOff()
    {
        (_, TextShaper shaper) = Make("N", Serif, ("font-weight", "200 800"));
        FontFace small = Segment(shaper, Request("N", 12)).Face.Face;
        FontFace large = Segment(shaper, Request("N", 40)).Face.Face;
        FontFace beyond = Segment(shaper, Request("N", 400)).Face.Face;
        Assert.Equal(12, Axis(small, "opsz"));
        Assert.Equal(40, Axis(large, "opsz"));
        Assert.Equal(Axis(beyond, "opsz"), face_opszMax(small));
        float width12 = shaper.Shape(Text, Request("N", 12)).Width / 12;
        float width40 = shaper.Shape(Text, Request("N", 40)).Width / 40;
        Assert.NotEqual(width12, width40);

        FontFace off = Segment(shaper, Request("N", 12, opticalAuto: false)).Face.Face;
        Assert.Equal(face_opszDefault(small), Axis(off, "opsz"));
    }

    private static float face_opszMax(FontFace f) => f.Axes.First(a => a.Tag == "opsz").Maximum;

    private static float face_opszDefault(FontFace f) => f.Axes.First(a => a.Tag == "opsz").Default;

    [Fact]
    public void FontVariationSettingsAreAppliedLastAndOverrideEverythingElse()
    {
        (_, TextShaper shaper) = Make("N", Serif, ("font-weight", "200 800"));
        var settings = new FontVariationSettings(["wght", "opsz", "nope"], [800, 20, 5]);
        FontFace f = Segment(shaper, Request("N", 12, 300, variations: settings)).Face.Face;
        Assert.Equal(800, Axis(f, "wght"));
        Assert.Equal(20, Axis(f, "opsz"));

        // A value beyond the axis is clamped to it, and the weight property is not what decides.
        var wild = new FontVariationSettings(["wght"], [5000]);
        Assert.Equal(f.Axes.First(a => a.Tag == "wght").Maximum, Axis(Segment(shaper, Request("N", 12, 300, variations: wild)).Face.Face, "wght"));
    }

    [Fact]
    public void AStaticFaceIsUnchanged()
    {
        FontCatalog catalog = TestFonts.Defaults();
        var shaper = new TextShaper(catalog);
        FontRequest plain = TestFonts.Request("Liberation Sans", 30);
        ShapedText a = shaper.Shape(Text, plain);
        Assert.False(a.Segments[0].Face.Face.IsVariable);
        FontRequest withSettings = Request("Liberation Sans", 30, variations: new FontVariationSettings(["wght"], [900]));
        ShapedText b = shaper.Shape(Text, withSettings);
        Assert.Same(a.Segments[0].Face.Face, b.Segments[0].Face.Face);
        Assert.Equal(a.Width, b.Width);
        Assert.Same(a.Segments[0].Face, a.Segments[0].Face.At(30));
    }

    [Fact]
    public void InstancesAreSharedAndLookingThemUpAllocatesNothing()
    {
        (_, TextShaper shaper) = Make("N", Serif, ("font-weight", "200 800"));
        FontRequest r = Request("N", 18, 600);
        ShapedText first = shaper.Shape(Text, r);
        FontFace face = first.Segments[0].Face.Face;
        ResolvedFontList list = shaper.Fonts.Resolve(r);
        Assert.Same(face, shaper.Shape("Another run", r).Segments[0].Face.Face);
        Assert.Same(face, list.PrimaryFace!.At(18).Face);

        for (int i = 0; i < 3; i++)
        {
            _ = list.GetMetrics(18);
            _ = shaper.Shape(Text, r);
        }

        TestSupport.Allocation.AssertZero(() =>
        {
            _ = list.GetMetrics(18);
            _ = shaper.Shape(Text, r);
            _ = list.PrimaryFace!.At(18);
        }, "metrics and shaping of a variable instance", warmup: 3, iterations: 100);
    }

    [Fact]
    public void TheTwoRequestsOfDifferentSettingsDoNotShareAShapedRun()
    {
        (_, TextShaper shaper) = Make("V", Sans, ("font-weight", "400 900"));
        ShapedText a = shaper.Shape(Text, Request("V", 20, 400));
        ShapedText b = shaper.Shape(Text, Request("V", 20, 400, variations: new FontVariationSettings(["wght"], [900])));
        Assert.NotSame(a, b);
        Assert.True(b.Width > a.Width);
    }

    [Fact]
    public void TheNamedInstanceOfTheItalicFaceIsStillChosenByStyle()
    {
        var resolver = new MapResolver().Add("up.woff2", TestFonts.Data(Serif)).Add("it.woff2", TestFonts.Data("variable/newsreader/newsreader-latin-opsz-italic.woff2"));
        var catalog = new FontCatalog(resolver, new DefaultFontAliases());
        catalog.AddFontFace(TestFonts.Rule("N", "url(up.woff2) format(woff2)", ("font-weight", "200 800")));
        catalog.AddFontFace(TestFonts.Rule("N", "url(it.woff2) format(woff2)", ("font-weight", "200 800"), ("font-style", "italic")));
        var shaper = new TextShaper(catalog);
        ResolvedFace italic = Segment(shaper, Request("N", 20, 700, FontStyleKind.Italic)).Face;
        Assert.True(italic.Face.IsItalic);
        Assert.False(italic.SyntheticItalic);
        Assert.Equal(700, Axis(italic.Face, "wght"));
    }
}

/// <summary>An installed variable font is reported as one face at one weight; the request's weight still reaches its weight axis.</summary>
public class InstalledVariableFontTests
{
    [Fact]
    public void AnInstalledVariableFaceFollowsTheRequestedWeightOnTheFirstShape()
    {
        byte[] data = TestFonts.Data("variable/schibsted-grotesk/schibsted-grotesk-latin-arrows-wght.woff2");
        var system = new FakeSystemFonts();
        system.Faces.Add(new SystemFontFace("Host Variable", 400, FontStyleKind.Normal, 100, "Host Variable", "HostVariable", () => data));
        FontCatalog catalog = TestFonts.Defaults(null, system);
        var shaper = new TextShaper(catalog);

        ShapedText bold = shaper.Shape("Verify", TestFonts.Request("Host Variable", 20, 700));
        FontFace face = bold.Segments[0].Face.Face;
        Assert.Equal(700, face.Variations.First(v => v.Tag == "wght").Value);
        Assert.False(bold.Segments[0].Face.SyntheticBold, "the weight axis supplies the bold, nothing is faked on top");

        ShapedText regular = shaper.Shape("Verify", TestFonts.Request("Host Variable", 20, 400));
        Assert.Equal(400, regular.Segments[0].Face.Face.Variations.First(v => v.Tag == "wght").Value);
        Assert.True(bold.Width > regular.Width, "700 is wider than 400");
    }

    [Fact]
    public void AnInstalledVariableFaceFollowsTheRequestedStretchAcrossItsWidthAxis()
    {
        byte[] data = TestFonts.Data("variable/noto-sans/NotoSans-Variable-Subset.ttf");
        var system = new FakeSystemFonts();
        system.Faces.Add(new SystemFontFace("Host Variable", 400, FontStyleKind.Normal, 100, "Host Variable", "HostVariable", () => data));
        FontCatalog catalog = TestFonts.Defaults(null, system);
        var shaper = new TextShaper(catalog);

        double previous = 0;
        foreach (float stretch in new[] { 62.5f, 75f, 87.5f, 100f })
        {
            ShapedText t = shaper.Shape("Hamburgefons", TestFonts.Request("Host Variable", 22, 400, stretch: stretch));
            FontFace face = t.Segments[0].Face.Face;
            Assert.Equal(stretch, face.Variations.First(v => v.Tag == "wdth").Value);
            Assert.True(t.Width > previous, "a wider stretch sets wider text: " + stretch);
            previous = t.Width;
        }
    }
}
