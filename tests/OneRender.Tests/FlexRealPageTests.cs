using OneRender.Image;
using OneRender.Interaction;
using Xunit;

namespace OneRender.Tests;

/// <summary>Sizes around buttons, fixed-layout tables and aspect-ratio boxes that pages lean on.</summary>
public class FlexRealPageTests
{
    private static readonly ImageStore Images = new(_ => null);

    private static string Layout(string body) =>
        InteractivePage.Create("<!DOCTYPE html><style>body{margin:0}</style>" + body, new HtmlPageOptions(FontProviders.CreateDefault()) { Images = Images, Replaced = Images, ViewportWidth = 400, ViewportHeight = 300 })
            .Page.Fragments.Dump();

    // HTML section 15.5.2: the content of a button is centred as a whole, so a percentage height inside it is a share of the button's own.
    [Fact]
    public void APercentageHeightInsideAButtonIsAShareOfTheButton()
    {
        string dump = Layout("<button style='width:200px;height:100px;border:0;padding:0'><div style='height:100%'></div></button>");
        Assert.Contains("box div [0, 0, 200 x 100]", dump);
    }

    [Fact]
    public void FixedLayoutTablesWithAPercentageWidthShareAFlexLine()
    {
        const string Item = "<div><div style='display:table;table-layout:fixed;width:100%;height:30px'></div></div>";
        string dump = Layout("<section style='display:flex'>" + Item + Item + "</section>");
        Assert.Contains("box div [200, 0, 200 x 30]", dump);
    }

    // CSS Sizing 4 section 5.1: an image stretched in a container whose height comes from aspect-ratio takes its width from that height.
    [Fact]
    public void AnImageStretchesToAHeightThatComesFromTheAspectRatio()
    {
        var store = new ImageStore(_ => "<svg xmlns='http://www.w3.org/2000/svg' width='1' height='1'/>"u8.ToArray());
        string dump = InteractivePage.Create("<!DOCTYPE html><style>body{margin:0}</style><section style='display:flex;width:400px;aspect-ratio:2/1'><img src=a.svg></section>",
            new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 300, Replaced = store }).Page.Fragments.Dump();
        Assert.Contains("200 x 200]", dump);
    }
}
