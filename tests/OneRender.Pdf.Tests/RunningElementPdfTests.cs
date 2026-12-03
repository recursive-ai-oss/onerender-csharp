using System.Linq;
using OnePdf;
using OneRender.Pdf;

namespace OneRender.Pdf.Tests;

/// <summary>Running elements (position: running(), content: element()) through the whole path to a tagged PDF.</summary>
public class RunningElementPdfTests
{
    // A 1x1 PNG.
    private static readonly byte[] Logo = Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==");

    private const string Html = """
        <!DOCTYPE html><html lang="en"><head><meta charset="utf-8"><title>Running elements</title><style>
        @page{size:400px 300px;margin:70px 30px;
          @top-left{content:element(hdr)}
          @top-right{content:element(note, first-except)}
          @bottom-center{content:element(ftr);width:340px}}
        .hdr{position:running(hdr)} .hdr img{width:24px;height:24px;display:block}
        .note{position:running(note);font-size:10px}
        .ftr{position:running(ftr);display:flex;justify-content:space-between;font-size:10px}
        .pn::after{content:"Page " counter(page) " of " counter(pages)}
        h1{font-size:16px;margin:0;height:100px;break-inside:avoid}
        </style></head><body>
        <div class="hdr"><img src="logo.png" alt="Company logo"></div>
        <div class="ftr"><span>Left foot</span><span class="pn"></span></div>
        <h1>One</h1><div class="note">Continued</div><h1>Two</h1><h1>Three</h1>
        </body></html>
        """;

    private static byte[] Render(PdfProfile profile) =>
        HtmlPdf.ToPdf(Html, new HtmlPdfOptions
        {
            BaseUrl = "https://templates.invalid/index.html",
            Resources = url => url.EndsWith("logo.png", StringComparison.Ordinal) ? Logo : null,
            Output = new PdfOutputOptions { Profile = profile },
        });

    [Fact]
    public void EveryPageCarriesTheLogoTheTwoColumnFooterAndItsOwnPageNumber()
    {
        byte[] pdf = Render(PdfProfile.None);
        Support.Keep("running.pdf", pdf);
        using PdfDocument doc = PdfDocument.Open(pdf);
        int count = doc.Pages.Count;
        Assert.Equal(3, count);
        for (int i = 0; i < count; i++)
        {
            PdfPage page = doc.Pages[i];
            Assert.True(page.Resources?.GetDictionary("XObject")?.Count >= 1, "the logo is drawn on page " + (i + 1));
            string text = page.ExtractText().Text;
            Assert.Contains("Left foot", text);
            Assert.Contains($"Page {i + 1} of {count}", text);
        }
    }

    [Fact]
    public void FirstExceptLeavesThePageThatStartsTheElementWithoutIt()
    {
        using PdfDocument doc = PdfDocument.Open(Render(PdfProfile.None));
        string[] pages = doc.Pages.Select(p => p.ExtractText().Text).ToArray();
        // The note sits before "Two", so it starts on page 2: first-except leaves pages 1 and 2 without it and page 3 carries it.
        Assert.DoesNotContain("Continued", pages[0]);
        Assert.DoesNotContain("Continued", pages[1]);
        Assert.Contains("Continued", pages[2]);
    }

    [Fact]
    public void TaggedOutputWithHtmlHeaderAndFooterPassesPdfUaChecks()
    {
        using PdfDocument doc = PdfDocument.Open(Render(PdfProfile.PdfUA1));
        Assert.Empty(doc.CheckPdfUA());
    }
}
