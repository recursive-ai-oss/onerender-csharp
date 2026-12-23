using OneRender.Image;
using OneRender.Interaction;
using OneRender.TestSupport;
using Xunit;

namespace OneRender.Tests;

/// <summary>Text is measured at its font size cut down to 1/64 px, as in browsers.</summary>
public class FractionalFontSizeTests
{
    [Fact]
    public void TextAt14Point4PxIsAsWideAsAt14Point390625Px()
    {
        InteractivePage p = InteractivePage.Create("<!DOCTYPE html><style>span{white-space:nowrap}</style><span id=a style='font-size:14.4px'>the quick brown fox jumps over the lazy dog</span><br><span id=b style='font-size:14.390625px'>the quick brown fox jumps over the lazy dog</span>",
            new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 800, ViewportHeight = 300 });
        double a = p.Layout.GetBoundingClientRect(p.Page.Document.GetElementById("a")).Width;
        Assert.Equal(p.Layout.GetBoundingClientRect(p.Page.Document.GetElementById("b")).Width, a);
    }
}
