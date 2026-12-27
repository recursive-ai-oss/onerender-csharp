using System.Linq;
using System.Text;
using OneRender.Image;
using OneRender.Interaction;
using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace OneRender.Tests;

/// <summary>What has to hold once container queries have settled: scrollbars, deep nesting, container units and containment.</summary>
public class ContainerSettlingTests
{
    private static (InteractivePage Page, MutableDocument Document) Open(string html)
    {
        var md = MutableDocument.Parse("<!DOCTYPE html><style>body{margin:0}</style>" + html);
        InteractivePage page = InteractivePage.Create(md, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 800, ViewportHeight = 600 });
        page.Flush();
        page.Advance(0);
        return (page, md);
    }

    private static double Width(InteractivePage page, MutableDocument md, string id) => page.GetBoundingClientRect(md.GetElementById(id)!).Width;

    [Fact]
    public void AScrollbarWhoseQueryHidesWhatMadeItStays()
    {
        (InteractivePage page, MutableDocument md) = Open("<style>#s{width:100px;height:100px;overflow-y:auto}#c{container-type:inline-size}"
            + "#i{height:101px}@container (max-width:99px){#i{height:50px}}</style><div id=s><div id=c><div id=i></div></div></div>");
        Assert.Equal(85, Width(page, md, "c"));
        Assert.Equal(50, page.GetBoundingClientRect(md.GetElementById("i")!).Height);
    }

    [Fact]
    public void FiftyNestedContainersSettle()
    {
        var html = new StringBuilder("<style>.c{container-type:inline-size}#o{width:200px}");
        for (int w = 200; w > 150; w--)
        {
            html.Append($"@container (width = {w}px){{.c{{max-width:{w - 1}px}}}}");
        }

        html.Append("</style><div id=o class=c>");
        for (int i = 0; i < 50; i++)
        {
            html.Append($"<div class=c id=c{i}>");
        }

        (InteractivePage page, MutableDocument md) = Open(html.ToString());
        Assert.All(Enumerable.Range(0, 50), i => Assert.Equal(199 - i, Width(page, md, $"c{i}")));
    }

    [Fact]
    public void ContainerUnitsInKeyframesFollowTheContainer()
    {
        (InteractivePage page, MutableDocument md) = Open("<style>#c{container-type:size;width:200px;height:200px}"
            + "@keyframes a{from{top:20cqw}to{top:40cqw}}#t{position:relative;animation:a 10s linear -5s paused}</style><div id=c><div id=t></div></div>");
        Assert.Equal("60px", page.GetResolvedValue(md.GetElementById("t")!, "top"));
        page.SetAttribute(page.FlushStyles().Document.GetElementById("c"), "style", "width:300px");
        page.Flush();
        page.Advance(16);
        Assert.Equal("90px", page.GetResolvedValue(md.GetElementById("t")!, "top"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("writing-mode:vertical-rl")]
    public void LogicalContainerUnitsFollowTheElementsOwnWritingMode(string parent)
    {
        (InteractivePage page, MutableDocument md) = Open("<style>#c{container-type:size;width:300px;height:400px}#p{" + parent + "}"
            + "#t{writing-mode:horizontal-tb;width:10cqb;height:10px}</style><div id=c><div id=p><div id=t></div></div></div>");
        // The element is horizontal, so its block axis is the height of the container whatever its parent is.
        Assert.Equal(40, Width(page, md, "t"));
    }

    [Fact]
    public void ASizeContainerScopesItsCounters()
    {
        (InteractivePage page, MutableDocument md) = Open("<style>div::before{content:counter(n)}#a,#b{float:left;clear:left}</style>"
            + "<section style='counter-set:n 5'><div id=a></div><p style='container-type:inline-size'><span style='counter-increment:n 1000'></span></p><div id=b></div></section>");
        Assert.Equal(Width(page, md, "a"), Width(page, md, "b"));
    }
}
