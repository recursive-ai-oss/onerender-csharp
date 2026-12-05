using System.IO;
using OneRender.Image;
using OneRender.Interaction;
using OneRender.Layout;

namespace OneRender.Tests;

/// <summary>Raster output at a fractional device pixel ratio against a Chrome capture of the same page.</summary>
public class FractionalDprTests
{
    private const string Page = "<!DOCTYPE html><html lang=\"en\"><head><meta charset=\"utf-8\"><style>body{margin:0;font:14px \"Liberation Sans\"}\n.a{margin:5px;width:50px;height:20px;border:1px solid #000;background:#8cf}\n.b{margin:5px;width:90px}\n.c{margin:5px;width:40px;height:10px;border-bottom:3px double #c00}</style></head>\n<body>\n<div class=\"a\"></div><div class=\"b\">Text 14px</div><div class=\"c\"></div></body>\n</html>\n";

    [Fact]
    public void BoxesAndTextAtOnePointFiveMatchChrome()
    {
        RgbaImage ours = HtmlRender.ToImage(Page, new HtmlRenderOptions { Width = 160, Height = 100, DevicePixelRatio = 1.5f });
        string dump = Environment.GetEnvironmentVariable("ONERENDER_DUMP") ?? "";
        if (dump.Length > 0)
        {
            Golden.Save(Path.Combine(dump, "dpr15-ours.png"), ours);
        }

        OneImage.Image chrome = OneImage.Image.Load(Path.Combine(AppContext.BaseDirectory, "testdata", "raster", "dpr-1.5-chrome.png"));
        Assert.Equal(chrome.Width, ours.Width);
        Assert.Equal(chrome.Height, ours.Height);
        OneImage.Rgba32[] px = chrome.ToArray<OneImage.Rgba32>();
        byte[] b = new byte[px.Length * 4];
        for (int i = 0; i < px.Length; i++)
        {
            b[i * 4] = px[i].R;
            b[(i * 4) + 1] = px[i].G;
            b[(i * 4) + 2] = px[i].B;
            b[(i * 4) + 3] = px[i].A;
        }

        double ssim = Ssim(ours.Pixels, b, ours.Width, ours.Height);
        Console.Error.WriteLine("DPR15 SSIM " + ssim);
        Assert.True(ssim >= 0.95, "SSIM " + ssim);
    }

    // Wang et al. 2004 on Rec. 601 luma, uniform 8x8 windows moved 4 px (the kit's and the pixel tool's definition).
    private static double Ssim(byte[] a, byte[] b, int w, int h)
    {
        const double C1 = 0.01 * 255 * 0.01 * 255, C2 = 0.03 * 255 * 0.03 * 255;
        static double L(byte[] p, int i) => (0.299 * p[i * 4]) + (0.587 * p[(i * 4) + 1]) + (0.114 * p[(i * 4) + 2]);
        double sum = 0;
        int n = 0;
        for (int y = 0; y + 8 <= h; y += 4)
        {
            for (int x = 0; x + 8 <= w; x += 4)
            {
                double sa = 0, sb = 0, saa = 0, sbb = 0, sab = 0;
                for (int j = 0; j < 8; j++)
                {
                    for (int i = 0; i < 8; i++)
                    {
                        double p = L(a, ((y + j) * w) + x + i), q = L(b, ((y + j) * w) + x + i);
                        sa += p; sb += q; saa += p * p; sbb += q * q; sab += p * q;
                    }
                }

                double ma = sa / 64, mb = sb / 64, va = (saa / 64) - (ma * ma), vb = (sbb / 64) - (mb * mb), cov = (sab / 64) - (ma * mb);
                sum += ((2 * ma * mb) + C1) * ((2 * cov) + C2) / (((ma * ma) + (mb * mb) + C1) * (va + vb + C2));
                n++;
            }
        }

        return sum / n;
    }

    // Chrome 156's line box for one line of Liberation Sans at a device scale factor (a measurement in device pixels, kept as data).
    [Fact]
    public void LineHeightAndBaselineMatchChromeAtEveryRatioMeasured()
    {
        string file = Path.Combine(AppContext.BaseDirectory, "testdata", "raster", "chrome-line-metrics.tsv");
        var misses = new List<string>();
        int rows = 0;
        foreach (string line in File.ReadAllLines(file))
        {
            if (line.Length == 0 || line[0] == '#')
            {
                continue;
            }

            string[] f = line.Split('\t');
            var inv = System.Globalization.CultureInfo.InvariantCulture;
            double dpr = double.Parse(f[0], inv);
            int size = int.Parse(f[1], inv);
            double lineHeight = double.Parse(f[2], inv);
            double baseline = double.Parse(f[3], inv);
            string html = "<body style='margin:0;font-family:\"Liberation Sans\"'><div id=d style='font-size:" + size + "px'>Tx<i id=i style='display:inline-block;width:1px;height:0'></i></div></body>";
            InteractivePage p = InteractivePage.Create(html, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 300, DevicePixelRatio = dpr, Scrollbars = ScrollbarMode.Hidden });
            double h = p.Layout.GetBoundingClientRect(Ix.Id(p, "d")).Height * dpr;
            double b = p.Layout.GetBoundingClientRect(Ix.Id(p, "i")).Bottom * dpr;
            rows++;
            if (Math.Abs(h - lineHeight) > 0.01 || Math.Abs(b - baseline) > 0.01)
            {
                misses.Add($"dpr {dpr} size {size}: chrome {lineHeight}/{baseline}, ours {h:0.###}/{b:0.###}");
            }
        }

        Assert.True(rows > 40);
        Assert.True(misses.Count == 0, string.Join("; ", misses));
    }

    // Chrome 156: the dark and light device pixels across a `double` left border of 3 to 12 CSS px, at ratios 1 and 2.
    private static readonly string[] DoubleAtOne = ["#.#", "#..#", "##.##", "##..##", "##...##", "###..###", "###...###", "###....###", "####...####", "####....####"];

    private static readonly string[] DoubleAtTwo =
    [
        "##..##", "###..###", "###....###", "####....####", "#####....#####", "#####......#####", "######......######", "#######......#######", "#######........#######", "########........########",
    ];

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    public void DoubleBordersAreWholeDevicePixelsLikeChrome(int dpr)
    {
        var html = new System.Text.StringBuilder("<!DOCTYPE html><html><body style=\"margin:0\">");
        for (int i = 0; i < 10; i++)
        {
            html.Append("<div style=\"position:absolute;left:").Append(i * 20).Append("px;top:0;width:10px;height:20px;border-left:").Append(i + 3).Append("px double #000\"></div>");
        }

        html.Append("</body></html>");
        RgbaImage img = HtmlRender.ToImage(html.ToString(), new HtmlRenderOptions { Width = 220, Height = 30, DevicePixelRatio = dpr });
        string[] want = dpr == 1 ? DoubleAtOne : DoubleAtTwo;
        for (int i = 0; i < 10; i++)
        {
            var got = new System.Text.StringBuilder();
            for (int x = 0; x < want[i].Length; x++)
            {
                got.Append(img.Pixels[((5 * dpr * img.Width) + (i * 20 * dpr) + x) * 4] < 128 ? '#' : '.');
            }

            Assert.Equal(want[i], got.ToString());
        }
    }
}
