using System.IO;
using System.Threading;
using OneRender.Style;
using OneRender.Image;
using OneRender.TestSupport;
using OneRender.Text;

namespace OneRender.Tests.Text;

// Installed colour fonts: big files, shared reads of one file, and faces with no outline table.
public class InstalledColorFontTests
{
    private static int Reads;

    private static FontCatalog CatalogWith(byte[] file, string family, string? key, int faces = 1)
    {
        var system = new FakeSystemFonts();
        for (int i = 0; i < faces; i++)
        {
            system.Faces.Add(new SystemFontFace(family + i, 400, FontStyleKind.Normal, 100, null, null, () =>
            {
                Interlocked.Increment(ref Reads);
                return file;
            }, 0) { FileKey = key });
        }

        return TestFonts.Defaults(system: system);
    }

    private static ShapedText Shape(FontCatalog c, string family) => new TextShaper(c).Shape("A", TestFonts.Request(family, 20));

    [Fact]
    public void AnInstalledFontPastTheWebLimitLoadsAndAWebFontDoesNot()
    {
        byte[] small = ColorFontMaker.Sbix();
        byte[] big = new byte[(40 << 20) + small.Length]; // 40 MiB of padding after the tables, as collections have
        small.CopyTo(big, 0);

        FontCatalog installed = CatalogWith(big, "BigInstalled", null);
        Assert.Equal("SbixTest", Shape(installed, "BigInstalled0").Segments[0].Face.Face.FamilyName);

        FontLoadResult web = FontLoader.Load(big);
        Assert.Equal(FontLoadStatus.InputTooLarge, web.Status);
        Assert.Equal(FontLoadStatus.Ok, FontLoader.Load(big, FontLimits.Installed).Status);
    }

    [Fact]
    public void FacesOfOneFileShareOneRead()
    {
        byte[] font = ColorFontMaker.Sbix();
        Reads = 0;
        FontCatalog c = CatalogWith(font, "Shared", "/fonts/shared.ttc", 3);
        for (int i = 0; i < 3; i++)
        {
            Assert.Equal("SbixTest", Shape(c, "Shared" + i).Segments[0].Face.Face.FamilyName);
        }

        Assert.Equal(1, Reads);

        Reads = 0;
        FontCatalog d = CatalogWith(font, "Apart", null, 3);
        for (int i = 0; i < 3; i++)
        {
            Shape(d, "Apart" + i);
        }

        Assert.Equal(3, Reads);
    }

    // OneFont 1.9 loads a face with no outline table (CBDT-only, sbix-only, SVG-only fonts): every glyph's outline is empty.
    [Fact]
    public void AnSbixFontWithNoOutlineTableLoadsAndDraws()
    {
        byte[] font = ColorFontMaker.SetTables(ColorFontMaker.Sbix(), ("CFF ", null));
        OneFont.FontFace face = OneFont.FontFace.Load(font);
        Assert.False(face.HasOutlines);
        Assert.True(face.GetOutline(face.GetGlyphIndex('A')).IsEmpty);
        Assert.True(ColorBitmapGlyphs.TryGet(face, face.GetGlyphIndex('A'), 100, out ColorBitmapGlyph g));
        Assert.Equal(160, g.Ppem);

        FontCatalog catalog = TestFonts.Defaults();
        Assert.True(catalog.AddFont(font));
        RgbaImage img = HtmlRender.ToImage(
            "<!DOCTYPE html><html><body style=\"margin:0;font:100px SbixTest;line-height:100px\">A</body></html>",
            new HtmlRenderOptions { Width = 140, Height = 120, Fonts = new TextFontProvider(catalog) });
        int blue = 0;
        for (int i = 0; i < img.Pixels.Length; i += 4)
        {
            if (img.Pixels[i + 2] > 200 && img.Pixels[i] < 60)
            {
                blue++;
            }
        }

        Assert.True(blue > 5000, blue.ToString());
    }

    [Fact]
    public void ASystemNotoColorEmojiCbdtFontLoadsAndDraws()
    {
        const string path = "/usr/share/fonts/truetype/noto/NotoColorEmoji.ttf";
        Assert.SkipUnless(File.Exists(path), "the system has no CBDT-only Noto Color Emoji at " + path);
        byte[] file = File.ReadAllBytes(path);
        OneFont.FontFace face = OneFont.FontFace.Load(file);
        Assert.False(face.HasOutlines);
        FontCatalog catalog = TestFonts.Defaults();
        Assert.True(catalog.AddFont(file));
        RgbaImage img = HtmlRender.ToImage(
            "<!DOCTYPE html><html><body style=\"margin:0;font:48px 'Noto Color Emoji'\">&#x1F600;&#x1F1E9;&#x1F1EA;1&#xFE0F;&#x20E3;</body></html>",
            new HtmlRenderOptions { Width = 200, Height = 70, Fonts = new TextFontProvider(catalog) });
        int colored = 0;
        for (int i = 0; i < img.Pixels.Length; i += 4)
        {
            if (Math.Max(img.Pixels[i], Math.Max(img.Pixels[i + 1], img.Pixels[i + 2])) - Math.Min(img.Pixels[i], Math.Min(img.Pixels[i + 1], img.Pixels[i + 2])) > 60)
            {
                colored++;
            }
        }

        Assert.True(colored > 1500, colored.ToString());
    }
}
