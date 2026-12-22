using OneRender.Image;
using OneRender.Interaction;
using Xunit;

namespace OneRender.Tests;

/// <summary>An image that did not load is still compressible: a percentage maximum width lets the flex items around it shrink.</summary>
public class BrokenImageShrinkTests
{
    [Theory]
    [InlineData("alt='some words'")]
    [InlineData("")]
    public void APercentageMaximumWidthGivesNoMinContent(string alt)
    {
        InteractivePage p = InteractivePage.Create(
            "<!doctype html><style>body{margin:0} figure{margin:0;padding:40px} img{max-width:100%;height:auto;display:block}</style>"
            + "<div style=display:flex;width:849px><figure><div><img id=i width=407 height=367 " + alt + " src=no.png></div></figure>"
            + "<figure><div><img width=407 height=367 " + alt + " src=no.png></div></figure></div>",
            new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 1280, ViewportHeight = 800 });
        OneRender.Tree.StyledNode image = p.Page.Styled.FindBySource(p.Page.Document.GetElementById("i").Index);
        Assert.Equal("344.5px", p.Layout.GetResolvedValue(image, "width"));
    }
}
