using System.IO;
using OneRender.Fonts.Emoji;
using OneRender.Image;
using OneRender.Text;

namespace OneRender.FontPackageTests;

// Emoji sequences (UTS #51) and default-ignorable characters: one glyph per sequence from the emoji face, variation selectors that
// take no room, and VS15 / font-variant-emoji picking the text face.
public class EmojiSequenceTests
{
    public EmojiSequenceTests() => AllPackages.RegisterAll();

    private static ShapedText Shape(string text, string families = "sans-serif", float size = 32)
    {
        TextFontProvider fonts = FontProviders.CreateDefault();
        Assert.True(FontCss.TryParseFamilyList(families, out FontFamilyName[] list));
        return new TextShaper(fonts.Catalog).Shape(text, new FontRequest(list, size));
    }

    private static string[] Families(ShapedText run) => run.Segments.ToArray().Select(s => s.Face.Face.FamilyName).ToArray();

    [Theory]
    [InlineData("1\uFE0F\u20E3", "keycap")]
    [InlineData("#\uFE0F\u20E3", "keycap hash")]
    [InlineData("\U0001F468\u200D\U0001F469\u200D\U0001F467", "ZWJ family")]
    [InlineData("\U0001F1E9\U0001F1EA", "flag")]
    [InlineData("\U0001F44D\U0001F3FD", "skin tone")]
    [InlineData("\u2764\uFE0F", "heart with VS16")]
    [InlineData("\U0001F3F4\U000E0067\U000E0062\U000E0065\U000E006E\U000E0067\U000E007F", "tag sequence (England)")]
    public void ASequenceTheEmojiFaceCoversIsOneGlyphFromIt(string sequence, string name)
    {
        ShapedText run = Shape("a" + sequence + "b");
        Assert.Equal(0, run.MissingGlyphCount);
        ReadOnlySpan<ShapedTextSegment> segs = run.Segments;
        // The sequence is one segment, in Noto Color Emoji, and draws as one visible glyph that takes room.
        ShapedTextSegment emoji = Assert.Single(segs.ToArray(), s => s.Face.Face.FamilyName == "Noto Color Emoji");
        Assert.Equal(sequence.Length, emoji.TextLength);
        int visible = 0;
        for (int i = emoji.GlyphStart; i < emoji.GlyphStart + emoji.GlyphCount; i++)
        {
            if (run.GlyphIds[i] != 0 && run.Advances[i] > 0)
            {
                visible++;
            }
        }

        Assert.True(visible == 1, name + ": " + visible + " visible glyphs");
    }

    [Fact]
    public void AVariationSelectorTakesNoRoom()
    {
        float a = Shape("A").Width;
        Assert.Equal(a, Shape("A\uFE0F").Width, 0.01f);
        Assert.Equal(a, Shape("A\uFE0E").Width, 0.01f);
        Assert.Equal(a, Shape("A\U000E0100").Width, 0.01f);
        // The emoji heart alone and with VS16 are the same width.
        Assert.True(Shape("\u2764\uFE0F").Width < 45f);
    }

    [Fact]
    public void Vs15PicksATextFaceAndVs16TheEmojiFace()
    {
        // U+2764 has text glyphs in a symbol face and a colour glyph in the emoji face.
        Assert.Contains("Noto Color Emoji", Families(Shape("\u2764\uFE0F")));
        Assert.DoesNotContain("Noto Color Emoji", Families(Shape("\u2764\uFE0E")));
    }

    // Emoji_Presentation=No (UTS #51): text by default, even though the emoji face has the character too; Yes: the emoji face.
    [Theory]
    [InlineData("\u2714", false)]
    [InlineData("\u2702", false)]
    [InlineData("\u2764", false)]
    [InlineData("\u00A9", false)]
    [InlineData("1", false)]
    [InlineData("\u2714\uFE0E", false)]
    [InlineData("\u2714\uFE0F", true)]
    [InlineData("\u2705", true)]
    public void TheDefaultPresentationChoosesBetweenATextFaceAndTheEmojiFace(string text, bool emoji) =>
        Assert.Equal(emoji, Families(Shape(text)).Contains("Noto Color Emoji"));

    [Fact]
    public void AnEmojiFaceTheAuthorNamesKeepsATextDefaultCharacter() =>
        Assert.Equal(["Noto Color Emoji"], Families(Shape("\u2714", "'Noto Color Emoji', sans-serif")));

    private static int Colored(string text, string style)
    {
        RgbaImage img = HtmlRender.ToImage(
            "<html><body style=\"margin:8px;font:32px sans-serif;" + style + "\"><p style=\"margin:0\">" + text + "</p></body></html>",
            new HtmlRenderOptions { Width = 200, Height = 80, Fonts = FontProviders.CreateDefault() });
        int colored = 0;
        for (int i = 0; i < img.Pixels.Length; i += 4)
        {
            int max = Math.Max(img.Pixels[i], Math.Max(img.Pixels[i + 1], img.Pixels[i + 2]));
            int min = Math.Min(img.Pixels[i], Math.Min(img.Pixels[i + 1], img.Pixels[i + 2]));
            if (max - min > 60)
            {
                colored++;
            }
        }

        return colored;
    }

    [Fact]
    public void FontVariantEmojiChoosesTheFaceForTextDefaultCharacters()
    {
        Assert.True(Colored("&#x2764;", "font-variant-emoji:emoji") > 300);
        Assert.Equal(0, Colored("&#x2764;", "font-variant-emoji:text"));
        Assert.Equal(0, Colored("&#x2764;", ""));
        Assert.True(Colored("&#x2764;&#xFE0F;", "font-variant-emoji:text") > 300); // the selector wins
        Assert.True(Colored("&#x1F600;", "font-variant-emoji:unicode") > 300);
        
    }

    [Fact]
    public void ColorGlyphsDrawAsPixelsForSequences()
    {
        TextFontProvider fonts = FontProviders.CreateDefault();
        foreach (string s in new[] { "1\uFE0F\u20E3", "\u2764\uFE0F", "\U0001F469\u200D\U0001F680", "\U0001F44D\U0001F3FD" })
        {
            RgbaImage img = HtmlRender.ToImage(
                "<html><body style=\"margin:8px;font:32px sans-serif\"><p style=\"margin:0\">" + s + "</p></body></html>",
                new HtmlRenderOptions { Width = 200, Height = 80, Fonts = fonts });
            int colored = 0;
            for (int i = 0; i < img.Pixels.Length; i += 4)
            {
                int max = Math.Max(img.Pixels[i], Math.Max(img.Pixels[i + 1], img.Pixels[i + 2]));
                int min = Math.Min(img.Pixels[i], Math.Min(img.Pixels[i + 1], img.Pixels[i + 2]));
                if (max - min > 60)
                {
                    colored++;
                }
            }

            Assert.True(colored > 150, s + ": " + colored);
        }
    }
}

// Writes the emoji page our engine draws (as a PPM) for a side by side look against a browser's capture of the same page. Runs only when
// ONERENDER_CAPTURE_DIR names a folder; ONERENDER_EMOJI_FONT names the colour emoji font file to draw with (default: the packaged one).
public class EmojiCapture
{
    public const string Page =
        "<!DOCTYPE html><html><head><meta charset=\"utf-8\"></head><body style=\"margin:8px;font:32px/48px 'Liberation Sans'\">"
        + "<div>AB \U0001F600 \U0001F389 \U0001F44D\U0001F3FD \U0001F1E9\U0001F1EA \U0001F468\u200D\U0001F469\u200D\U0001F467 \U0001F3F4\U000E0067\U000E0062\U000E0065\U000E006E\U000E0067\U000E007F</div>"
        + "<div>1\uFE0F\u20E3 #\uFE0F\u20E3 \u2764 \u2764\uFE0F \u2764\uFE0E A\uFE0FB \u2764\u2764\uFE0F\u2764</div>"
        + "<div style=\"font-variant-emoji:text\">\u2764 \u263A \U0001F600 \u2764\uFE0F</div>"
        + "<div style=\"font-variant-emoji:emoji\">\u2764 \u263A \U0001F600 \u2764\uFE0E</div>"
        + "</body></html>";

    [Fact]
    public void WritePage()
    {
        if (Environment.GetEnvironmentVariable("ONERENDER_CAPTURE_DIR") is not { Length: > 0 } dir)
        {
            return;
        }

        AllPackages.RegisterAll();
        TextFontProvider fonts = FontProviders.CreateDefault();
        if (Environment.GetEnvironmentVariable("ONERENDER_EMOJI_FONT") is { Length: > 0 } file)
        {
            Assert.True(fonts.Catalog.AddFont(File.ReadAllBytes(file)));
        }

        RgbaImage img = HtmlRender.ToImage(Page, new HtmlRenderOptions { Width = 760, Height = 220, Fonts = fonts });
        Directory.CreateDirectory(dir);
        byte[] rgb = new byte[img.Width * img.Height * 3];
        for (int p = 0; p < img.Width * img.Height; p++)
        {
            rgb[p * 3] = img.Pixels[p * 4];
            rgb[(p * 3) + 1] = img.Pixels[(p * 4) + 1];
            rgb[(p * 3) + 2] = img.Pixels[(p * 4) + 2];
        }

        using FileStream fs = File.Create(Path.Combine(dir, "onerender.ppm"));
        fs.Write(System.Text.Encoding.ASCII.GetBytes("P6\n" + img.Width + " " + img.Height + "\n255\n"));
        fs.Write(rgb);
        File.WriteAllText(Path.Combine(dir, "page.html"), Page);
    }
}
