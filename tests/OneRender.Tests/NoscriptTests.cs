using OneRender.Image;
using OneRender.Interaction;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// HTML section 15.3.1: noscript is not rendered where scripts run, whatever the author's styles say. The engine runs none, so by default it
/// is drawn: pages often keep their real image there as the fallback of a lazily loaded one.
/// </summary>
public class NoscriptTests
{
    private const string RedPixel =
        "data:image/png;base64,iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR4nGP4z8DwHwAFAAH/iZk9HQAAAABJRU5ErkJggg==";

    [Theory]
    [InlineData(false, 50)]
    [InlineData(true, 0)]
    public void NoscriptIsHiddenOnlyWhenTheHostRunsScripts(bool runsScripts, double expected)
    {
        InteractivePage p = InteractivePage.Create(
            "<!DOCTYPE html><style>body{margin:0}noscript{display:block!important}p{margin:0;height:50px}</style><body><noscript><p>x</p></noscript><div id=d style='height:1px'></div>",
            new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 300, HostRunsScripts = runsScripts });
        Assert.Equal(expected, p.Layout.GetBoundingClientRect(Ix.Id(p, "d")).Y, 0.5);
    }

    [Fact]
    public void AnImageRenderDrawsAnImageInNoscript()
    {
        var image = HtmlRender.ToImage(
            "<!DOCTYPE html><body style=margin:0><noscript><img src='" + RedPixel + "' style='width:20px;height:20px'></noscript>",
            new HtmlRenderOptions { Width = 40, Height = 40 });
        int at = ((10 * image.Width) + 10) * 4;
        Assert.Equal((255, 0, 0), ((int)image.Pixels[at], (int)image.Pixels[at + 1], (int)image.Pixels[at + 2]));
    }

    [Theory]
    [InlineData(false, 3)]
    [InlineData(true, 1)]
    public void AHostThatRunsScriptsCanPrintWithoutNoscript(bool runsScripts, int pages)
    {
        var document = OneRender.Paged.PagedDocument.Create(
            "<!DOCTYPE html><style>@page{size:200px 100px;margin:0}body{margin:0}</style><body><noscript><div style='height:250px'></div></noscript>x",
            new OneRender.Paged.PagedOptions(FontProviders.CreateDefault()) { HostRunsScripts = runsScripts });
        Assert.Equal(pages, document.PageCount);
    }

    [Fact]
    public void NoscriptStaysHiddenThroughARestyle()
    {
        var md = RecursiveAI.OneHtml.Mutation.MutableDocument.Parse(
            "<!DOCTYPE html><style>.a{color:red}p{margin:0;height:50px}</style><body style=margin:0><div><noscript><p>x</p></noscript></div><div id=d style='height:1px'></div>");
        InteractivePage p = InteractivePage.Create(md, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 300, HostRunsScripts = true });
        var body = md.Root.LastChild.LastChild;
        double Y() => p.Layout.GetBoundingClientRect(p.NodeOf(body.LastChild)).Y;
        Assert.Equal(0, Y(), 0.5);
        body.FirstChild.FirstChild.SetAttribute("class", "a");
        Assert.Equal(0, Y(), 0.5);
    }
}
