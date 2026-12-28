using Xunit;

namespace OneRender.Pdf.Tests;

/// <summary>Small documents with values at the edge of what CSS allows.</summary>
public class EdgeValueTests
{
    // Content that runs over from a column or a grid lies on a later page than the box that holds it, and is drawn there.
    [Theory]
    [InlineData("<div style='padding:10px'><div style='float:left;width:100%'><div style='height:340px'></div></div></div><div style='display:grid;grid-template-columns:1fr 1fr'><div style='columns:3'><div style='width:60px'></div></div>kept1</div>", "kept1")]
    [InlineData("<div style='columns:3;height:150px'><div style='display:flex'>kept1<div style='height:630px;contain:size'>kept2</div></div><div style='height:340px;break-inside:avoid'>kept3</div></div>", "kept1 kept2 kept3")]
    [InlineData("<div style='columns:3;height:150px'><div style='height:630px'></div><div style='float:right'>kept1</div></div><div style='height:340px'></div>", "kept1")]
    [InlineData("<div style='height:200px'></div><div style='display:flex;flex-wrap:wrap'><div style='width:50%;height:40px'>kept1</div><div style='width:50%;height:200px;contain:size'>kept2</div><div style='width:50%'>kept3</div></div>", "kept1 kept2 kept3")]
    [InlineData("<div style='height:200px'></div><div style='display:flex;flex-direction:column;gap:20px'><div style='height:70px'>kept1</div><div style='margin-top:20px;height:70px'>kept2</div><div style='height:250px'>kept3</div></div>", "kept1 kept2 kept3")]
    public void TextThatRunsOverToALaterPageIsDrawn(string body, string words)
    {
        string html = "<!DOCTYPE html><style>@page{size:300px 300px;margin:0}body{margin:0;font:10px/20px Liberation Sans}</style>" + body;
        string text = Support.AllText(HtmlPdf.ToPdf(html));

        Assert.All(words.Split(' '), word => Assert.Contains(word, text, StringComparison.Ordinal));
    }

    [Fact]
    public void ManyFixedBoxesOnALongDocumentStopBeingRepeated()
    {
        string html = string.Concat(Enumerable.Repeat("<div style='position:fixed;top:0'>a</div>", 500)) + "<div style='height:300000px'></div>";
        using var output = new MemoryStream();
        HtmlPdfResult result = HtmlPdf.ToPdf(html, output);

        Assert.True(result.PageCount > 250);
        Assert.Contains(result.Diagnostics, d => d.Message.Contains("not repeated on every page", StringComparison.Ordinal));
    }

    [Fact]
    public void AHugeFontSizeIsCapped()
    {
        using var output = new MemoryStream();
        HtmlPdfResult result = HtmlPdf.ToPdf("<p style='font-size:1e9px'>hello</p>", output);

        Assert.InRange(result.PageCount, 2, 30);
    }

    [Fact]
    public void TheOverloadThatReturnsBytesKeepsScripting()
    {
        const string Html = "<canvas><p>fallback</p></canvas>";
        var off = new HtmlPdfOptions { ScriptingEnabled = false };

        Assert.Contains("fallback", Support.AllText(HtmlPdf.ToPdf(Html, off)));
        Assert.DoesNotContain("fallback", Support.AllText(HtmlPdf.ToPdf(Html)));
    }
}
