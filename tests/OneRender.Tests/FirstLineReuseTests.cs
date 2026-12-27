using OneRender.Image;
using OneRender.Interaction;
using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace OneRender.Tests;

/// <summary>Boxes made after others went take their numbers, and nothing the gone ones had in a first line may come with them.</summary>
public sealed class FirstLineReuseTests
{
    [Theory]
    [InlineData("p::first-line{font-size:30px}")]
    [InlineData("p::first-line{background:red}")]
    public void ContentAddedAfterAFirstLineWentEqualsAFreshPage(string rule)
    {
        MutableDocument md = MutableDocument.Parse(
            "<!DOCTYPE html><style>" + rule + "</style><body><div id=a><p><span>one <b>two</b></span> three</p></div><div id=b></div>");
        InteractivePage page = Page(md);
        MutableNode a = md.GetElementById("a"), b = md.GetElementById("b");
        a.RemoveChild(a.FirstChild);
        page.Flush();
        for (int i = 0; i < 4; i++)
        {
            MutableNode more = md.CreateElement("div");
            more.SetInnerHtml("<span>four <b>five</b></span> six");
            b.AppendChild(more);
            page.Flush();
            Assert.Equal(StructuralEditEqualityTests.Describe(Page(MutableDocument.Create(md.Snapshot().Document))), StructuralEditEqualityTests.Describe(page));
        }
    }

    private static InteractivePage Page(MutableDocument md) =>
        InteractivePage.Create(md, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 640, ViewportHeight = 300 });
}
