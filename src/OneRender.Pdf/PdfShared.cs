using System.IO;
using OnePdf;
using OneRender.Image;
using OneRender.Painting;
using OneRender.Text;
using OneFont;

namespace OneRender.Pdf;

/// <summary>State shared by every page of one document: the writer, the font and image caches, the structure tree and the diagnostics.</summary>
internal sealed class PdfShared
{
    private readonly Dictionary<FontFace, PdfCreatedFont?> _fonts = new(ReferenceEqualityComparer.Instance as IEqualityComparer<FontFace>);
    private readonly Dictionary<int, (PdfCreatedImage? Image, float ScaleX, float ScaleY)> _images = [];
    private readonly Dictionary<(FontFace Face, int Glyph), PdfCreatedImage?> _glyphImages = [];
    private bool _saidReduced;
    private byte[] _rgb = [];
    private byte[] _alpha = [];

    /// <summary>The pictures of blurred box shadows already embedded, so equal shadows share one.</summary>
    internal Dictionary<PageEmitter.ShadowKey, PdfCreatedImage> ShadowImages { get; } = [];
    internal Dictionary<PdfCreatedImage, PdfFormXObject> MaskedImages { get; } = [];

    public PdfShared(PdfDocumentWriter writer, PdfOutputOptions options, IImageResolver? images, DiagnosticBag diagnostics)
    {
        Effects = new OneRender.Image.EffectBudget(options.MaxEffectWork);
        Writer = writer;
        Options = options;
        SvgWork = new SvgWork(options.MaxSvgPathWork);
        Images = images;
        Diagnostics = diagnostics;
        Tags = new TagWriter(writer, options.Tagged) { Links = options.Links };
    }

    public PdfDocumentWriter Writer { get; }

    public PdfOutputOptions Options { get; }

    // The allowance for SVG paths, renewed on every page.
    public SvgWork SvgWork { get; }

    public IImageResolver? Images { get; }

    public DiagnosticBag Diagnostics { get; }

    public TagWriter Tags { get; }

    private readonly HashSet<string> _missingPackages = new(StringComparer.Ordinal);
    private readonly HashSet<int> _missingUncovered = [];

    /// <summary>
    /// Records a character no face could draw. One diagnostic per fonts package that would cover it (naming the first such character),
    /// and one per character that no package covers, so a page of emoji is one line and not hundreds.
    /// </summary>
    public void NoteMissingGlyph(int codePoint)
    {
        string? package = FontPackages.ForCodePoint(codePoint);
        if (package is null ? !_missingUncovered.Add(codePoint) : !_missingPackages.Add(package))
        {
            return;
        }

        Diagnostics.Add(DiagnosticKind.MissingGlyph, new TextDiagnostic(TextDiagnosticKind.MissingGlyph, codePoint, package).Message);
    }

    public int Pages { get; set; }

    // Image tiles drawn one by one, over all pages.
    public int ImageTileDraws { get; set; }

    public int ContentPages { get; set; }

    // Pictures of SVG items by what they depend on, so one that stands on every page is drawn once.
    public Dictionary<(string Markup, PaintColor Color, RectF Rect, int Width, int Height), PdfCreatedImage> SvgImages { get; } = [];

    /// <summary>Total number of embedded raster-island pixels, to bound a hostile document that is all filters.</summary>
    public long IslandPixels { get; set; }

    /// <summary>The work the document may still spend on effects computed as pictures.</summary>
    public OneRender.Image.EffectBudget Effects { get; }

    public const long MaxIslandPixels = 400_000_000;

    public PdfCreatedFont? FontFor(FontFace face)
    {
        if (_fonts.TryGetValue(face, out PdfCreatedFont? font))
        {
            return font;
        }

        byte[]? file = SfntBuilder.Build(face);
        if (file is null)
        {
            Diagnostics.Add(DiagnosticKind.Unsupported, "font '" + face.FamilyName + "' has no embeddable outlines; its text is not written");
            font = null;
        }
        else
        {
            try
            {
                font = Writer.AddFont(file, new PdfEmbedFontOptions { Subset = true });
            }
            catch (PdfException e)
            {
                Diagnostics.Add(DiagnosticKind.Unsupported, "font '" + face.FamilyName + "' cannot be embedded: " + e.Message);
                font = null;
            }
        }

        _fonts[face] = font;
        return font;
    }

    /// <summary>The embedded image of one glyph of a color bitmap font, or null when the font has none for it or it cannot be decoded.</summary>
    public PdfCreatedImage? GlyphImageFor(FontFace face, int glyphId, in OneRender.Text.ColorBitmapGlyph glyph)
    {
        if (_glyphImages.TryGetValue((face, glyphId), out PdfCreatedImage? image))
        {
            return image;
        }

        RgbaImage? pixels = ColorGlyphBitmaps.Decode(glyph.Png.Span);
        image = pixels is null ? null : Embed(pixels);
        _glyphImages[(face, glyphId)] = image;
        return image;
    }

    private readonly Dictionary<(FontFace Face, int Glyph), ColorGlyphPicture?> _svgGlyphs = [];
    private readonly Dictionary<(FontFace Face, int Glyph), PdfCreatedImage?> _svgGlyphImages = [];

    /// <summary>The rendered picture of one glyph of an SVG font, made once per face and glyph; null when there is none.</summary>
    public ColorGlyphPicture? SvgGlyphFor(FontFace face, int glyphId, double pixelsPerEm)
    {
        if (!_svgGlyphs.TryGetValue((face, glyphId), out ColorGlyphPicture? bmp))
        {
            bmp = ColorGlyphBitmaps.RenderSvgGlyph(face, glyphId, pixelsPerEm);
            _svgGlyphs[(face, glyphId)] = bmp;
        }

        return bmp;
    }

    /// <summary>The embedded image of a rendered SVG glyph.</summary>
    public PdfCreatedImage? SvgGlyphImageFor(FontFace face, int glyphId, ColorGlyphPicture bmp)
    {
        if (!_svgGlyphImages.TryGetValue((face, glyphId), out PdfCreatedImage? image))
        {
            image = Embed(bmp.Image);
            _svgGlyphImages[(face, glyphId)] = image;
        }

        return image;
    }

    /// <summary>The embedded image of a handle, and how much smaller it is than the image in each direction.</summary>
    public (PdfCreatedImage? Image, float ScaleX, float ScaleY) ImageFor(ImageHandle handle, CancellationToken cancellationToken)
    {
        if (_images.TryGetValue(handle.Value, out (PdfCreatedImage? Image, float ScaleX, float ScaleY) known))
        {
            return known;
        }

        cancellationToken.ThrowIfCancellationRequested();
        RgbaImage? pixels;
        float scaleX = 1f, scaleY = 1f;
        bool refused = false;
        if (Images is ImageStore store)
        {
            pixels = store.Resolve(handle, out scaleX, out scaleY, cancellationToken);
            refused = pixels is null && scaleX == 0f;
        }
        else
        {
            pixels = Images?.Resolve(handle);
        }

        if (pixels is not null)
        {
            // A resolver may hand out fewer pixels than the image has.
            (scaleX, scaleY) = ((float)pixels.Width / pixels.NaturalWidth, (float)pixels.Height / pixels.NaturalHeight);
            if ((scaleX < 1f || scaleY < 1f) && !_saidReduced)
            {
                _saidReduced = true;
                Diagnostics.Add(DiagnosticKind.LimitExceeded, "an image is too large for the decoded-image limit and is embedded at a lower resolution");
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        PdfCreatedImage? image = pixels is null ? null : Embed(pixels);
        if (refused)
        {
            Diagnostics.Add(DiagnosticKind.LimitExceeded, "an image is too large to decode and is not drawn");
        }
        else if (image is null && Images is ImageStore vectors && vectors.GetSvg(handle) is not null)
        {
            Diagnostics.Add(DiagnosticKind.Unsupported, "an SVG image could not be drawn");
        }
        else if (image is null)
        {
            Diagnostics.Add(DiagnosticKind.MissingResource, "image " + handle.Value + " was not supplied; it is not drawn");
        }

        _images[handle.Value] = (image, scaleX, scaleY);
        return (image, scaleX, scaleY);
    }

    /// <summary>Embeds a picture of one colour with the given coverage as its alpha channel (a blurred shadow).</summary>
    public PdfCreatedImage EmbedShadow(byte[] alpha, int width, int height, in PaintColor color)
    {
        byte[] rgb = new byte[alpha.Length * 3];
        byte r = ToByte(color.R), g = ToByte(color.G), b = ToByte(color.B);
        for (int i = 0; i < alpha.Length; i++)
        {
            rgb[i * 3] = r;
            rgb[(i * 3) + 1] = g;
            rgb[(i * 3) + 2] = b;
        }

        return Writer.AddRawImage(width, height, PdfImageColor.Rgb, rgb, alpha);
    }

    private static byte ToByte(float v) => (byte)Math.Clamp((int)MathF.Round(v * 255f), 0, 255);

    public PdfCreatedImage Embed(RgbaImage pixels)
    {
        int count = pixels.Width * pixels.Height;

        // The writer copies what it is given, so one pair of planes serves every image and they do not pile up as garbage.
        if (_alpha.Length < count)
        {
            _rgb = new byte[count * 3];
            _alpha = new byte[count];
        }

        Span<byte> rgb = _rgb.AsSpan(0, count * 3);
        Span<byte> alpha = _alpha.AsSpan(0, count);
        bool translucent = false;
        byte[] src = pixels.Pixels;
        for (int i = 0; i < count; i++)
        {
            rgb[i * 3] = src[i * 4];
            rgb[(i * 3) + 1] = src[(i * 4) + 1];
            rgb[(i * 3) + 2] = src[(i * 4) + 2];
            byte a = src[(i * 4) + 3];
            alpha[i] = a;
            translucent |= a != 255;
        }

        return translucent
            ? Writer.AddRawImage(pixels.Width, pixels.Height, PdfImageColor.Rgb, rgb, alpha)
            : Writer.AddRawImage(pixels.Width, pixels.Height, PdfImageColor.Rgb, rgb);
    }
}
