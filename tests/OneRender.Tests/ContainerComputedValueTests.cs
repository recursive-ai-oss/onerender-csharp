using OneRender.Image;
using OneRender.Interaction;
using OneRender.Style;
using RecursiveAI.OneHtml;
using Xunit;

namespace OneRender.Tests;

/// <summary>Container queries and container query units (CSS Conditional 5 §6, CSS Containment 3 §6): layout measures the containers and the cascade is restyled under their sizes.</summary>
public class ContainerComputedValueTests
{
    private static string Value(string body, string css, string id, string property)
    {
        InteractivePage p = Ix.Page(body, 400, 300, css);
        return p.GetResolvedValue(Ix.Id(p, id), property)!;
    }

    [Fact]
    public void ASizeQueryReadsTheContentBoxOfItsContainer()
    {
        const string Css = ".c{container-type:inline-size;width:200px;padding:20px}@container (min-width:150px){.x{text-indent:5px}}@container (min-width:250px){.x{text-indent:9px}}";
        const string Body = "<div class=c><p class=x id=t>a</p></div>";
        Assert.Equal("5px", Value(Body, Css, "t", "text-indent"));
    }

    [Fact]
    public void ContainerUnitsResolveAgainstTheContainerNotTheViewport()
    {
        const string Css = ".c{container-type:size;width:200px;height:100px}.x{text-indent:10cqw;margin-left:50cqh}";
        const string Body = "<div class=c><p class=x id=t>a</p></div>";
        Assert.Equal("20px", Value(Body, Css, "t", "text-indent"));
        Assert.Equal("50px", Value(Body, Css, "t", "margin-left"));
    }

    [Fact]
    public void ContainerTypeDoesNotChangeTheComputedContain()
    {
        // CSS Containment 3 §3.1: the containment container-type implies applies to the used box, not to the computed value of `contain`.
        Assert.Equal("none", Value("<div id=t></div>", "#t{container-type:size}", "t", "contain"));
        Assert.Equal("paint", Value("<div id=t></div>", "#t{container-type:inline-size;contain:paint}", "t", "contain"));
    }

    [Fact]
    public void ContainerUnitsOfAnInnerContainerAnswerTheirOwnAxisAndTheOuterOneTheOther()
    {
        // An inline-size container has no block size to offer, so cqh goes to the next container out, here the size container.
        const string Css = ".o{container-type:size;width:300px;height:200px}.i{container-type:inline-size;width:100px}.x{text-indent:10cqw;margin-left:10cqh}";
        const string Body = "<div class=o><div class=i><p class=x id=t>a</p></div></div>";
        Assert.Equal("10px", Value(Body, Css, "t", "text-indent"));
        Assert.Equal("20px", Value(Body, Css, "t", "margin-left"));
    }

    [Fact]
    public void PrintMediaAnswersAPrinterResolution()
    {
        // Media Queries 5: print media reports the device's resolution (300 dpi), not the screen's 1dppx.
        const string Html = "<style>.t{text-indent:0}@media (min-resolution:2dppx){.a{text-indent:1px}}@media (resolution:1dppx){.b{text-indent:1px}}</style><p class='t a' id=a>x</p><p class='t b' id=b>x</p>";
        HtmlPage page = HtmlPage.Create(Html, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 300, PrintMedia = true });
        Assert.True(Properties.TryGet("text-indent", out PropertyId id));
        Assert.Equal("1px", ComputedValueText.Get(id, in page.Styled.FindBySource(page.Document.GetElementById("a").Index).Values));
        Assert.Equal("0px", ComputedValueText.Get(id, in page.Styled.FindBySource(page.Document.GetElementById("b").Index).Values));
    }
}
