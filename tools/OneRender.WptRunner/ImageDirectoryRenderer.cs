using System.Globalization;
using OneRender.Image;
using OneRender.WptRunner.Chrome;

namespace OneRender.WptRunner;

/// <summary>
/// Judges an external renderer: it reads the images that renderer already produced from a directory and does no rendering itself.
/// The image for the document at WPT-relative path <c>a/b/c.html</c> is the PNG <c>a/b/c.html.png</c> under the directory
/// (the 800x600 viewport; transparent pixels count as white, like the canvas of a browser window).
/// The pages of a print reftest are <c>a/b/c-print.html.p1.png</c>, <c>.p2.png</c>, and so on.
/// When the renderer could not produce an image, a text file <c>a/b/c.html.err</c> beside it gives the reason, which becomes the
/// failure reason. A document with neither file fails with "no image".
/// </summary>
internal sealed class ImageDirectoryRenderer : IPagedReftestRenderer
{
    private readonly string _dir;

    public ImageDirectoryRenderer(string dir) => _dir = dir;

    public RgbaImage Render(string wptPath) => Load(Path.Combine(_dir, wptPath.Replace('/', Path.DirectorySeparatorChar)) + ".png", wptPath);

    public IReadOnlyList<RgbaImage> RenderPages(string wptPath)
    {
        string stem = Path.Combine(_dir, wptPath.Replace('/', Path.DirectorySeparatorChar));
        var pages = new List<RgbaImage>();
        for (int n = 1; File.Exists(stem + ".p" + n.ToString(CultureInfo.InvariantCulture) + ".png"); n++)
        {
            pages.Add(Load(stem + ".p" + n.ToString(CultureInfo.InvariantCulture) + ".png", wptPath));
        }

        if (pages.Count == 0)
        {
            throw new IOException(Reason(stem) ?? "no pages (the renderer does not paginate)");
        }

        return pages;
    }

    private static RgbaImage Load(string file, string wptPath)
    {
        if (!File.Exists(file))
        {
            throw new IOException(Reason(file[..^".png".Length]) ?? "no image");
        }

        Screenshot s = PngReader.Decode(File.ReadAllBytes(file));
        byte[] px = s.Rgba;
        for (int i = 0; i + 3 < px.Length; i += 4)
        {
            int a = px[i + 3];
            if (a == 255)
            {
                continue;
            }

            // Straight alpha over white.
            px[i] = (byte)((px[i] * a + 255 * (255 - a) + 127) / 255);
            px[i + 1] = (byte)((px[i + 1] * a + 255 * (255 - a) + 127) / 255);
            px[i + 2] = (byte)((px[i + 2] * a + 255 * (255 - a) + 127) / 255);
            px[i + 3] = 255;
        }

        return new RgbaImage(s.Width, s.Height, px);
    }

    private static string? Reason(string stem)
    {
        string err = stem + ".err";
        if (!File.Exists(err))
        {
            return null;
        }

        string text = File.ReadAllText(err).Trim();
        int nl = text.IndexOfAny(['\r', '\n']);
        return nl >= 0 ? text[..nl] : text;
    }
}
