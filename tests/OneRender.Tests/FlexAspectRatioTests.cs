using OneRender.Image;
using OneRender.Interaction;
using OneRender.TestSupport;
using RecursiveAI.OneHtml;
using RecursiveAI.OneHtml.Mutation;
using Xunit;

namespace OneRender.Tests;

/// <summary>CSS Box Sizing 4 section 4.1: a box with a definite width and a preferred aspect ratio gets its height from the ratio, flex containers included.</summary>
public class FlexAspectRatioTests
{
    private static double HeightOf(string css, string inner = "<div style='flex:1'></div>", string outerStyle = "")
    {
        InteractivePage p = Ix.Page("<div id=o style='width:400px;" + outerStyle + "'><div id=c style='" + css + "'>" + inner + "</div></div>", 600, 600);
        return p.Layout.GetBoundingClientRect(Ix.Id(p, "c")).Height;
    }

    [Fact]
    public void ARowFlexContainerWithAWidthGetsTheRatiosHeight() =>
        Assert.Equal(150, HeightOf("display:flex;width:300px;aspect-ratio:2"));

    [Fact]
    public void ARowFlexContainerFillingItsParentGetsTheRatiosHeight() =>
        Assert.Equal(225, HeightOf("display:flex;aspect-ratio:16/9"));

    [Fact]
    public void AColumnFlexContainerGetsTheRatiosHeight() =>
        Assert.Equal(200, HeightOf("display:flex;flex-direction:column;aspect-ratio:2"));

    [Fact]
    public void AnInlineFlexContainerWithAWidthGetsTheRatiosHeight() =>
        Assert.Equal(100, HeightOf("display:inline-flex;width:200px;aspect-ratio:2"));

    [Fact]
    public void ContentThatIsTallerThanTheRatioStretchesTheContainer() =>
        Assert.Equal(260, HeightOf("display:flex;width:300px;aspect-ratio:2", "<div style='height:260px'></div>"));

    [Theory]
    [InlineData("", "<div id=i></div>", 225)]
    [InlineData("", "<div id=i><div style='height:400px'></div></div>", 225)]
    [InlineData("align-items:flex-start;", "<div id=i><div style='height:400px'></div></div>", 400)]
    public void AStretchedItemTakesTheRatiosHeightAndWhatItHoldsDoesNotAddToIt(string extra, string inner, double expected)
    {
        InteractivePage p = Ix.Page("<div style='width:400px'><div id=c style='display:flex;" + extra + "aspect-ratio:16/9'>" + inner + "</div></div>", 600, 600);
        Assert.Equal(expected, p.Layout.GetBoundingClientRect(Ix.Id(p, "c")).Height);
        Assert.Equal(expected, p.Layout.GetBoundingClientRect(Ix.Id(p, "i")).Height);
    }

    [Theory]
    [InlineData("<div id=i style='height:100%'><div style='height:100%'></div></div>")]
    [InlineData("<figure style='margin:0;width:100%;height:100%'><div id=i style='height:100%'><div style='height:300px;max-height:100%'></div></div></figure>")]
    public void APercentHeightInAColumnResolvesAgainstTheRatiosHeight(string inner)
    {
        InteractivePage p = Ix.Page("<div style='width:600px'><div id=c style='display:flex;flex-direction:column;align-items:center;aspect-ratio:5'>" + inner + "</div></div>", 600, 600);
        Assert.Equal(120, p.Layout.GetBoundingClientRect(Ix.Id(p, "c")).Height);
        Assert.Equal(120, p.Layout.GetBoundingClientRect(Ix.Id(p, "i")).Height);
    }

    [Fact]
    public void APaddedBorderBoxContainerKeepsTheRatioOfItsBorderBox() =>
        Assert.Equal(100, HeightOf("display:flex;box-sizing:border-box;width:200px;padding:10px;aspect-ratio:2"));

    [Fact]
    public void AFlexContainerThatIsAnItemOfAColumnFlexGetsTheRatiosHeight() =>
        Assert.Equal(200, HeightOf("display:flex;aspect-ratio:2", outerStyle: "display:flex;flex-direction:column"));

    [Fact]
    public void AGridContainerWithAWidthGetsTheRatiosHeight() =>
        Assert.Equal(150, HeightOf("display:grid;width:300px;aspect-ratio:2"));

    [Fact]
    public void ABlockWithAWidthGetsTheRatiosHeight() =>
        Assert.Equal(150, HeightOf("display:block;width:300px;aspect-ratio:2"));

    [Fact]
    public void TheRatioWrittenWithSpacesOnABodyChildGivesTheHeight()
    {
        // The kit's chart repro: the container is the body's only child and the ratio is written `2 / 1`.
        InteractivePage p = Ix.Page("<div id=c style='display:flex; width:200px; aspect-ratio: 2 / 1; background:#cde'><div style='flex:1; background:#9bd'></div></div>", 600, 600);
        Layout.Rect r = p.Layout.GetBoundingClientRect(Ix.Id(p, "c"));
        Assert.Equal(200, r.Width);
        Assert.Equal(100, r.Height);
    }

    [Fact]
    public void AFlexContainerWithAPercentHeightChildStillGetsTheRatiosHeight()
    {
        InteractivePage p = Ix.Page("<div id=c style='display:flex;justify-content:center;width:300px;aspect-ratio:16/9'><div style='width:100%;height:100%'></div></div>", 600, 600);
        Assert.Equal(168.75, p.Layout.GetBoundingClientRect(Ix.Id(p, "c")).Height);
    }

    // Page edits that arrive as change sets: the container is built by script, or its ratio is set after it was laid out.
    [Theory]
    [InlineData("built")]
    [InlineData("ratio-later")]
    [InlineData("class-later")]
    [InlineData("width-later")]
    public void AFlexContainerEditedInAMutablePageGetsTheRatiosHeight(string how)
    {
        MutableDocument md = MutableDocument.Parse("<!DOCTYPE html><html><head><style>html,body{margin:0}.r{aspect-ratio:2/1}</style></head><body><div id=host></div></body></html>");
        InteractivePage p = InteractivePage.Create(md, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 600, ViewportHeight = 600 });
        MutableNode host = md.GetElementById("host");
        MutableNode c = md.CreateElement("div");
        MutableNode kid = md.CreateElement("div");
        kid.SetAttribute("style", "flex:1");
        c.AppendChild(kid);
        switch (how)
        {
            case "built":
                c.SetAttribute("style", "display:flex;width:200px;aspect-ratio:2/1");
                host.AppendChild(c);
                break;
            case "ratio-later":
                c.SetAttribute("style", "display:flex;width:200px");
                host.AppendChild(c);
                p.Flush();
                c.SetAttribute("style", "display:flex;width:200px;aspect-ratio:2/1");
                break;
            case "class-later":
                c.SetAttribute("style", "display:flex;width:200px");
                host.AppendChild(c);
                p.Flush();
                c.SetAttribute("class", "r");
                break;
            default:
                c.SetAttribute("style", "display:flex;aspect-ratio:2/1");
                host.AppendChild(c);
                p.Flush();
                c.SetAttribute("style", "display:flex;aspect-ratio:2/1;width:200px");
                break;
        }

        Layout.Rect r = p.Layout.GetBoundingClientRect(p.NodeOf(c));
        Assert.Equal(200, r.Width);
        Assert.Equal(100, r.Height);
    }

    [Fact]
    public void TheBareKitRepro()
    {
        // A whole document as written in the report, with the page's default scrollbars.
        InteractivePage p = InteractivePage.Create("<!doctype html><div id=c style=\"display:flex; width:200px; aspect-ratio: 2 / 1; background:#cde\"><div style=\"flex:1; background:#9bd\"></div></div>",
            new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 800, ViewportHeight = 600 });
        Layout.Rect r = p.Layout.GetBoundingClientRect(Ix.Id(p, "c"));
        Assert.Equal(200, r.Width);
        Assert.Equal(100, r.Height);
    }
}
