using System.Buffers.Binary;
using System.Linq;
using OneRender.TestSupport;
using OneRender.Style;
using OneRender.Text;

namespace OneRender.Tests.Text;

/// <summary>Installed fonts that live in collections, language-aware fallback and generic names that map to installed families.</summary>
public sealed class SystemFontCollectionTests
{
    // A .ttc holding the given single fonts: header, then each font with its table offsets moved to file offsets.
    private static byte[] Collection(params byte[][] fonts)
    {
        int headerSize = 12 + (4 * fonts.Length);
        int total = headerSize;
        foreach (byte[] f in fonts)
        {
            total += (f.Length + 3) & ~3;
        }

        byte[] ttc = new byte[total];
        "ttcf"u8.CopyTo(ttc);
        BinaryPrimitives.WriteUInt32BigEndian(ttc.AsSpan(4), 0x00010000);
        BinaryPrimitives.WriteUInt32BigEndian(ttc.AsSpan(8), (uint)fonts.Length);
        int pos = headerSize;
        for (int i = 0; i < fonts.Length; i++)
        {
            byte[] f = fonts[i];
            BinaryPrimitives.WriteUInt32BigEndian(ttc.AsSpan(12 + (4 * i)), (uint)pos);
            f.CopyTo(ttc, pos);
            int tables = BinaryPrimitives.ReadUInt16BigEndian(f.AsSpan(4));
            for (int t = 0; t < tables; t++)
            {
                Span<byte> rec = ttc.AsSpan(pos + 12 + (16 * t), 16);
                uint off = BinaryPrimitives.ReadUInt32BigEndian(rec[8..]);
                BinaryPrimitives.WriteUInt32BigEndian(rec[8..], off + (uint)pos);
            }

            pos += (f.Length + 3) & ~3;
        }

        return ttc;
    }

    private static byte[] Sans => TestFonts.Liberation("LiberationSans-Regular.ttf");

    private static byte[] Serif => TestFonts.Liberation("LiberationSerif-Regular.ttf");

    private sealed class LangFonts : ISystemFontProvider
    {
        public List<SystemFontFace> Faces { get; } = [];

        public List<string?> Asked { get; } = [];

        public IReadOnlyList<SystemFontFace> GetFaces(string family) => Faces.FindAll(f => string.Equals(f.Family, family, StringComparison.OrdinalIgnoreCase));

        public SystemFontFace? FindByName(string name) => Faces.Find(f => string.Equals(f.FullName, name, StringComparison.OrdinalIgnoreCase));

        public SystemFontFace? FindFallback(int codePoint) => throw new InvalidOperationException("the language overload is the one asked");

        public SystemFontFace? FindFallback(int codePoint, string? language)
        {
            Asked.Add(language);
            return Faces.Find(f => f.Family == (language is not null && language.StartsWith("zh", StringComparison.OrdinalIgnoreCase) ? "Fallback B" : "Fallback A"));
        }
    }

    private sealed class WeightedFonts(SystemFontFace regular, SystemFontFace bold) : ISystemFontProvider
    {
        public IReadOnlyList<SystemFontFace> GetFaces(string family) => [];

        public SystemFontFace? FindByName(string name) => null;

        public SystemFontFace? FindFallback(int codePoint) => throw new InvalidOperationException("the weighted overload is the one asked");

        public SystemFontFace? FindFallback(int codePoint, string? language, float weight, FontStyleKind style) => weight >= 600 ? bold : regular;
    }

    // The only registered font has no lower-case letters, so the host is asked for one.
    private static ResolvedFace Fallback(FontCatalog c, float weight, FontStyleKind style = FontStyleKind.Normal) =>
        new TextShaper(c).Shape("x", TestFonts.Request("Only", weight: weight, style: style)).Segments[0].Face;

    [Fact]
    public void AFallbackFaceIsAskedForByWeightAndEmboldenedOrSlantedWhenItIsNotBoldOrItalic()
    {
        byte[] listed = ColorFontMaker.Colr(), symbols = TestFonts.Liberation("LiberationMono-Regular.ttf"), heavy = TestFonts.Liberation("LiberationMono-Bold.ttf");
        var regular = new SystemFontFace("Fallback", 400, FontStyleKind.Normal, 100, null, null, () => symbols);
        var bold = new SystemFontFace("Fallback", 700, FontStyleKind.Normal, 100, null, null, () => heavy);
        FontCatalog Make(SystemFontFace heaviest)
        {
            var c = new FontCatalog(systemFonts: new WeightedFonts(regular, heaviest));
            Assert.True(c.AddFont(listed, "Only", 400, FontStyleKind.Normal));
            return c;
        }

        FontCatalog both = Make(bold);
        Assert.Equal(700, Fallback(both, 700).WeightRange.Max);
        Assert.False(Fallback(both, 700).SyntheticBold);
        Assert.Equal(400, Fallback(both, 400).WeightRange.Max);

        FontCatalog one = Make(regular);
        Assert.False(Fallback(one, 400).SyntheticBold);
        Assert.True(Fallback(one, 700).SyntheticBold);
        Assert.False(Fallback(one, 400).SyntheticBold);
        Assert.True(Fallback(one, 400, FontStyleKind.Italic).SyntheticItalic);
    }

    [Fact]
    public void CollectionFaceIsReachableByFamilyName()
    {
        byte[] ttc = Collection(Sans, Serif);
        var system = new FakeSystemFonts();
        system.Faces.Add(new SystemFontFace("Pair Sans", 400, FontStyleKind.Normal, 100, null, null, () => ttc, 0));
        system.Faces.Add(new SystemFontFace("Pair Serif", 400, FontStyleKind.Normal, 100, null, null, () => ttc, 1));
        FontCatalog c = TestFonts.Defaults(null, system);
        Assert.Equal("Liberation Serif", new TextShaper(c).Shape("x", TestFonts.Request("Pair Serif")).Segments[0].Face.Face.FamilyName);
        Assert.Equal("Liberation Sans", new TextShaper(c).Shape("x", TestFonts.Request("Pair Sans")).Segments[0].Face.Face.FamilyName);
    }

    [Fact]
    public void LocalSourceLoadsACollectionFace()
    {
        byte[] ttc = Collection(Sans, Serif);
        var system = new FakeSystemFonts();
        system.Faces.Add(new SystemFontFace("Pair", 400, FontStyleKind.Normal, 100, "Pair Serif Regular", null, () => ttc, 1));
        FontCatalog c = TestFonts.Defaults(null, system);
        c.AddFontFace(TestFonts.Rule("L", "local(\"Pair Serif Regular\")"));
        Assert.Equal("Liberation Serif", new TextShaper(c).Shape("x", TestFonts.Request("L")).Segments[0].Face.Face.FamilyName);
    }

    [Fact]
    public void FaceIndexOutOfRangeIsADiagnosticNotACrash()
    {
        byte[] ttc = Collection(Sans);
        var system = new FakeSystemFonts();
        system.Faces.Add(new SystemFontFace("Bad Index", 400, FontStyleKind.Normal, 100, null, null, () => ttc, 5));
        FontCatalog c = TestFonts.Defaults(null, system);
        ShapedText run = new TextShaper(c).Shape("x", TestFonts.Request("Bad Index"));
        Assert.Equal("Liberation Sans", run.Segments[0].Face.Face.FamilyName); // the packaged default answers
        Assert.Contains(c.Diagnostics.Items, d => d.Kind == TextDiagnosticKind.FontLoadFailed);
    }

    [Fact]
    public void WebFontCollectionsStayRejected()
    {
        byte[] ttc = Collection(Sans, Serif);
        Assert.Equal(FontLoadStatus.UnsupportedFormat, FontLoader.Load(ttc).Status);
        var resolver = new MapResolver().Add("c.ttc", ttc);
        FontCatalog c = TestFonts.Defaults(resolver);
        c.AddFontFace(TestFonts.Rule("W", "url(c.ttc)"));
        new TextShaper(c).Shape("x", TestFonts.Request("W"));
        Assert.Contains(c.Diagnostics.Items, d => d.Kind == TextDiagnosticKind.FontLoadFailed && d.Detail!.Contains("collections", StringComparison.Ordinal));
    }

    [Fact]
    public void FallbackReceivesTheRequestLanguage()
    {
        byte[] arabic = TestFonts.Data("NotoSansArabic-Subset-Regular.ttf");
        byte[] bidi = TestFonts.Data("NotoSans-Bidi-Subset.ttf");
        byte[] ttc = Collection(arabic, bidi);
        var system = new LangFonts();
        system.Faces.Add(new SystemFontFace("Fallback A", 400, FontStyleKind.Normal, 100, null, null, () => ttc, 0));
        system.Faces.Add(new SystemFontFace("Fallback B", 400, FontStyleKind.Normal, 100, null, null, () => ttc, 1));

        FontCatalog c = TestFonts.Defaults(null, system);
        Assert.True(FontCss.TryParseFamilyList("serif", out FontFamilyName[] fam));
        FontRequest ja = new(fam, 16, 400, FontStyleKind.Normal, 14, 100, FontSynthesis.All, null, "ja", null, true);
        FontRequest zh = new(fam, 16, 400, FontStyleKind.Normal, 14, 100, FontSynthesis.All, null, "zh-Hans", null, true);
        ShapedText a = new TextShaper(c).Shape("\u0627", ja);
        ShapedText b = new TextShaper(c).Shape("\u0627", zh);
        Assert.Equal(0, a.MissingGlyphCount);
        Assert.Equal(0, b.MissingGlyphCount);
        Assert.Contains("ja", system.Asked);
        Assert.Contains("zh-Hans", system.Asked);
        Assert.NotEqual(a.Segments[0].Face.Face.FamilyName, b.Segments[0].Face.Face.FamilyName);
    }

    [Fact]
    public void OneArgumentProviderStillWorks()
    {
        var system = new FakeSystemFonts();
        system.Faces.Add(new SystemFontFace("Fallback Arabic", 400, FontStyleKind.Normal, 100, null, null, () => TestFonts.Data("NotoSansArabic-Subset-Regular.ttf")));
        FontCatalog c = TestFonts.Defaults(null, system);
        Assert.True(FontCss.TryParseFamilyList("serif", out FontFamilyName[] fam));
        var req = new FontRequest(fam, 16, 400, FontStyleKind.Normal, 14, 100, FontSynthesis.All, null, "ar", null, true);
        Assert.Equal(0, new TextShaper(c).Shape("\u0627", req).MissingGlyphCount);
    }

    private sealed class SystemUiAliases : IFontFamilyAliases
    {
        public bool TryResolve(ReadOnlySpan<char> name, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out string? family)
        {
            if (name.Equals("system-ui", StringComparison.OrdinalIgnoreCase) || name.Equals("Host UI Alias", StringComparison.OrdinalIgnoreCase))
            {
                family = "Installed UI";
                return true;
            }

            return DefaultFonts_TryResolve(name, out family);
        }

        private static bool DefaultFonts_TryResolve(ReadOnlySpan<char> name, out string? family) => OneRender.Fonts.DefaultFonts.TryResolveFamily(name, out family);
    }

    [Theory]
    [InlineData("system-ui")]
    [InlineData("\"Host UI Alias\"")]
    public void AliasTargetsResolveToInstalledFamilies(string families)
    {
        var system = new FakeSystemFonts();
        system.Faces.Add(new SystemFontFace("Installed UI", 400, FontStyleKind.Normal, 100, null, null, () => Serif));
        var c = new FontCatalog(null, new SystemUiAliases(), system);
        foreach (OneRender.Fonts.FontFaceInfo info in OneRender.Fonts.DefaultFonts.Faces)
        {
            c.AddFont(info.ReadAllBytes(), info.Family, info.Weight, info.Slant == OneRender.Fonts.FontSlant.Italic ? FontStyleKind.Italic : FontStyleKind.Normal, info.Stretch);
        }

        ShapedText run = new TextShaper(c).Shape("x", TestFonts.Request(families));
        Assert.Equal("Liberation Serif", run.Segments[0].Face.Face.FamilyName);
    }
}
