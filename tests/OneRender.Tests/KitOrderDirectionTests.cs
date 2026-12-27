using System;
using System.Collections.Generic;
using System.IO;
using OneRender.Image;
using OneRender.Interaction;
using OneRender.Layout;
using OneRender.Painting;
using RecursiveAI.OneHtml;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// A foreignObject's HTML painted and hit tested in document order among the shapes of its svg (SVG 2, rendering order), and list items
/// whose own <c>dir</c> decides where their markers and text sit (CSS Lists 3 section 3, CSS Text 3 section 6.1), against Chrome's pixels.
/// Pages and captures are in <c>testdata/kit-order-direction</c>. A page passes at the text-and-shapes profile of <c>docs/pixel-similarity.md</c>:
/// SSIM at least 0.98 on luma over 8x8 windows and at most 1.5% of pixels off by more than 32 in any channel.
/// </summary>
public class KitOrderDirectionTests
{
    private static string Dir => Path.Combine(AppContext.BaseDirectory, "testdata", "kit-order-direction");

    public static IEnumerable<object[]> Cases()
    {
        foreach (string line in File.ReadAllLines(Path.Combine(Dir, "viewports.tsv")))
        {
            string[] f = line.Split('\t');
            yield return [f[0], int.Parse(f[1]), int.Parse(f[2])];
        }
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void PageMatchesChrome(string name, int width, int height)
    {
        string html = File.ReadAllText(Path.Combine(Dir, name + ".html"));
        RgbaImage ours = HtmlRender.ToImage(html, new HtmlRenderOptions
        {
            ScriptingEnabled = false,
            Width = width,
            Height = height,
            Fonts = FontProviders.CreateDefault(),
            Scrollbars = ScrollbarMode.Hidden,
            PageColor = PaintColor.White,
        });
        OneImage.Rgba32[] want = OneImage.Image.Load(Path.Combine(Dir, name + ".png")).ToArray<OneImage.Rgba32>();
        Assert.Equal(width * height, want.Length);
        byte[] chrome = new byte[want.Length * 4];
        for (int i = 0; i < want.Length; i++)
        {
            chrome[i * 4] = want[i].R;
            chrome[(i * 4) + 1] = want[i].G;
            chrome[(i * 4) + 2] = want[i].B;
            chrome[(i * 4) + 3] = want[i].A;
        }

        double ssim = Ssim(ours.Pixels, chrome, width, height);
        int off = 0;
        for (int i = 0; i < want.Length; i++)
        {
            if (Math.Abs(chrome[i * 4] - ours.Pixels[i * 4]) > 32 || Math.Abs(chrome[(i * 4) + 1] - ours.Pixels[(i * 4) + 1]) > 32 || Math.Abs(chrome[(i * 4) + 2] - ours.Pixels[(i * 4) + 2]) > 32)
            {
                off++;
            }
        }

        double share = (double)off / want.Length;
        Assert.True(ssim >= 0.98 && share <= 0.015, $"{name}: SSIM {ssim:F4}, {off} pixels ({share:P2}) off by more than 32");
    }

    [Fact]
    public void ForeignObjectsAreHitInDocumentOrderAmongTheShapes()
    {
        string html = File.ReadAllText(Path.Combine(Dir, "foreign-object-order.html"));
        InteractivePage ip = InteractivePage.Create(html, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 240, ViewportHeight = 140, Scrollbars = ScrollbarMode.Hidden });
        (int x, int y, string path)[] want =
        [
            (30, 30, "0/1/0/0"), (70, 50, "0/1/0/1/0"), (120, 80, "0/1/0/2"), (65, 110, "0/1/0/1/0"),
            (190, 30, "0/1/0/4"), (210, 20, "0/1/0/3/0"), (200, 40, "0/1/0/4"),
        ];
        foreach ((int x, int y, string path) in want)
        {
            Assert.Equal(path, PathOf(ip.ElementFromPoint(x, y)));
        }
    }

    private static string PathOf(Node n)
    {
        var parts = new List<int>();
        for (Node a = n; !a.IsNull && a.IsElement; a = a.Parent)
        {
            int i = 0;
            for (Node s = a.PreviousElementSibling; !s.IsNull; s = s.PreviousElementSibling)
            {
                i++;
            }

            parts.Add(i);
        }

        parts.Reverse();
        return string.Join('/', parts);
    }

    private static double Ssim(byte[] a, byte[] b, int width, int height)
    {
        const double c1 = (0.01 * 255) * (0.01 * 255), c2 = (0.03 * 255) * (0.03 * 255);
        float[] la = Luma(a), lb = Luma(b);
        double sum = 0;
        int count = 0;
        for (int y = 0; y + 8 <= height; y += 4)
        {
            for (int x = 0; x + 8 <= width; x += 4)
            {
                double sa = 0, sb = 0, saa = 0, sbb = 0, sab = 0;
                for (int j = 0; j < 8; j++)
                {
                    for (int i = 0; i < 8; i++)
                    {
                        double p = la[((y + j) * width) + x + i], q = lb[((y + j) * width) + x + i];
                        sa += p;
                        sb += q;
                        saa += p * p;
                        sbb += q * q;
                        sab += p * q;
                    }
                }

                double ma = sa / 64, mb = sb / 64;
                double va = (saa / 64) - (ma * ma), vb = (sbb / 64) - (mb * mb), cov = (sab / 64) - (ma * mb);
                sum += ((2 * ma * mb) + c1) * ((2 * cov) + c2) / (((ma * ma) + (mb * mb) + c1) * (va + vb + c2));
                count++;
            }
        }

        return count == 0 ? 1 : sum / count;
    }

    private static float[] Luma(byte[] rgba)
    {
        float[] l = new float[rgba.Length / 4];
        for (int i = 0; i < l.Length; i++)
        {
            // Translucent pixels are taken over white, as the kit's method does.
            float al = rgba[(i * 4) + 3] / 255f;
            float r = (rgba[i * 4] * al) + (255 * (1 - al)), g = (rgba[(i * 4) + 1] * al) + (255 * (1 - al)), bl = (rgba[(i * 4) + 2] * al) + (255 * (1 - al));
            l[i] = (0.299f * r) + (0.587f * g) + (0.114f * bl);
        }

        return l;
    }
}
