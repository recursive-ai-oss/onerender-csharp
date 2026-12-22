using OneRender.Image;
using OneRender.Interaction;
using Xunit;

namespace OneRender.Tests;

/// <summary>Date and time inputs have one pixel of padding at the inline start, which author padding replaces.</summary>
public class TemporalPaddingTests
{
    [Theory]
    [InlineData("", 124.33)]
    [InlineData("width:200px", 205)]
    [InlineData("padding:0;border:0", 119.33)]
    public void ADateInputIsAsWideAsInChrome(string style, double width)
    {
        InteractivePage p = InteractivePage.Create(
            "<!DOCTYPE html><input id=t type=date style='" + style + "'>",
            new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 400, ViewportHeight = 300 });
        Assert.Equal(width, p.Layout.GetBoundingClientRect(p.Page.Styled.FindBySource(p.Page.Document.GetElementById("t").Index)).Width, 0.1);
    }
}
