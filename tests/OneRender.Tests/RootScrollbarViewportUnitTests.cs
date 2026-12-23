using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;
using OneRender.Image;
using OneRender.Interaction;
using OneRender.Layout;
using Xunit;

namespace OneRender.Tests;

// CSS Values 4 §6.1.2: viewport-percentage lengths leave out the scrollbars the root has whatever its content, and a scroll
// container's computed content-box size leaves out its own.
public class RootScrollbarViewportUnitTests
{
    private static HtmlPageOptions Options() => new(FontProviders.CreateDefault()) { ViewportWidth = 800, ViewportHeight = 600, Scrollbars = ScrollbarMode.Classic };

    private static string Html(string css) => "<!DOCTYPE html><style>body{margin:0}#a{width:100vw;height:100vh}" + css + "</style><body><div id=a></div>";

    private static (string, string) Size(InteractivePage p, string id) => (p.GetResolvedValue(Ix.Id(p, id), "width")!, p.GetResolvedValue(Ix.Id(p, id), "height")!);

    [Theory]
    [InlineData("", "800px", "600px")]
    [InlineData("html{overflow-y:auto}", "800px", "600px")]
    [InlineData("body{overflow-y:scroll}", "800px", "600px")]
    [InlineData("html{overflow-y:scroll}", "785px", "600px")]
    [InlineData("html{overflow:scroll}", "785px", "585px")]
    [InlineData("html{scrollbar-gutter:stable both-edges}", "770px", "600px")]
    [InlineData("html{overflow-y:scroll;scrollbar-width:thin}", "790px", "600px")]
    [InlineData("html{overflow-y:scroll}::-webkit-scrollbar{width:8px}", "800px", "600px")]
    public void ViewportLengthsLeaveOutTheRootsOwnScrollbars(string css, string width, string height)
    {
        InteractivePage p = InteractivePage.Create(Html(css), Options());
        Assert.Equal((width, height), Size(p, "a"));
    }

    [Fact]
    public void AClassOnTheRootThatAddsTheScrollbarRestylesTheViewportLengths()
    {
        MutableDocument md = MutableDocument.Parse(Html(".s{overflow-y:scroll}"));
        InteractivePage p = InteractivePage.Create(md, Options());
        MutableNode root = md.Root.LastChild;
        foreach (string value in new[] { "s", "", "s" })
        {
            root.SetAttribute("class", value);
            p.Flush();
            Assert.Equal((value == "s" ? "785px" : "800px", "600px"), Size(p, "a"));
        }
    }

    [Theory]
    [InlineData("", "285px", "85px")]
    [InlineData("box-sizing:border-box", "300px", "100px")]
    public void AScrollContainersComputedSizeLeavesOutItsScrollbars(string css, string width, string height)
    {
        InteractivePage p = InteractivePage.Create(Html("#s{overflow:scroll;width:300px;height:100px;padding:5px;border:2px solid;" + css + "}") + "<div id=s></div>", Options());
        Assert.Equal((width, height), Size(p, "s"));
    }
}
