using System.Text;
using OnePdf;
using OneRender.Image;
using OneRender.Paged;
using OneRender.Painting;
using Xunit;

namespace OneRender.Pdf.Tests;

/// <summary>A fixed box that is itself a picture or a control is printed on every page, like any other fixed box (CSS2 §9.6.1).</summary>
public class FixedReplacedBoxTests
{
    private const string Svg = "<svg xmlns='http://www.w3.org/2000/svg' width='40' height='20'><rect width='40' height='20' fill='red'/></svg>";

    private const string Style = "style='position:fixed;top:0;left:0;width:40px;height:20px;margin:0;padding:0;border:0;appearance:none;background:#f00'";

    private const string Picture = "style='position:fixed;top:0;left:0;width:40px;height:20px'";

    private static string Element(string kind) => kind switch
    {
        "img" => "<img " + Picture + " src=\"data:image/svg+xml," + Svg + "\">",
        "svg" => "<svg " + Picture + "><rect width='40' height='20' fill='red'/></svg>",
        "object" => "<object " + Picture + " type='image/svg+xml' data=\"data:image/svg+xml," + Svg + "\"></object>",
        "input" => "<input " + Style + ">",
        _ => "<" + kind + " " + Style + "></" + kind + ">",
    };

    public static TheoryData<string, int> Cases()
    {
        var data = new TheoryData<string, int>();
        foreach (string kind in new[] { "img", "svg", "object", "canvas", "video", "iframe", "input", "textarea", "button", "select" })
        {
            foreach (int pages in new[] { 1, 3, 4, 50 })
            {
                data.Add(kind, pages);
            }
        }

        return data;
    }

    private static string Html(string kind, int pages) => "<!DOCTYPE html><body style='margin:0'>" + Element(kind)
        + string.Concat(Enumerable.Repeat("<div style='break-after:page;height:100px'></div>", pages - 1)) + "<div style='height:100px'></div>";

    [Theory]
    [MemberData(nameof(Cases))]
    public void IsOnEveryPageOfAPdf(string kind, int pages)
    {
        byte[] pdf = HtmlPdf.ToPdf(Html(kind, pages), new HtmlPdfOptions { Output = new PdfOutputOptions { Compress = false, Tagged = false } });

        using PdfDocument doc = PdfDocument.Open(pdf);
        bool[] drawn = [.. doc.Pages.Select(p => p.ContentStreams.Select(c => Encoding.Latin1.GetString(c.GetDecodedBytes().Span))
            .Any(t => t.Contains("1 0 0 rg", StringComparison.Ordinal) || t.Contains(" Do", StringComparison.Ordinal)))];
        Assert.Equal(Enumerable.Repeat(true, pages), drawn);
    }

    [Theory]
    [MemberData(nameof(Cases))]
    public void IsOnEveryPageOfAPicture(string kind, int pages)
    {
        var images = new ImageStore(static _ => null);
        var options = new PagedOptions(FontProviders.ForCurrentThread())
        {
            DefaultPage = new PageGeometry(200, 200, 0, 0, 0, 0),
            Images = images,
            Replaced = images,
        };
        PagedDocument doc = PagedDocument.Create(Html(kind, pages), options);
        var list = new DisplayList();
        doc.PaintContent(list);

        Assert.Equal(pages, doc.PageCount);
        var window = new RgbaImage(40, 20, new byte[40 * 20 * 4]);
        for (int i = 0; i < pages; i++)
        {
            DisplayListRasterizer.RenderWindow(list, window, (int)Math.Round(i * doc.Stride), 0, options: new RasterOptions { Images = images });
            int middle = ((10 * 40) + 20) * 4;
            Assert.True(window.Pixels[middle] > 200 && window.Pixels[middle + 1] < 60 && window.Pixels[middle + 3] > 200, "page " + (i + 1));
        }
    }
}
