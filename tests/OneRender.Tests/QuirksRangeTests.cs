using OneRender.Image;
using OneRender.Interaction;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// A range input in a page without a doctype: the percentage heights among its parts are not taken from the page (Quirks Mode Standard
/// §3.5 is about the page's own boxes). The expected numbers were read off Chrome's rendering of the same markup.
/// </summary>
public class QuirksRangeTests
{
    private static InteractivePage Quirks(string body) =>
        InteractivePage.Create(body, new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 800, ViewportHeight = 600, Scrollbars = OneRender.Layout.ScrollbarMode.Hidden });

    private static Layout.Rect Of(InteractivePage p, string id) => p.Layout.GetBoundingClientRect(Ix.Id(p, id));

    [Theory]
    [InlineData("<input type=range id=r>")]
    [InlineData("<div><input type=range id=r></div>")]
    [InlineData("<form><p>Volume <input type=range id=r> <input type=submit></p></form>")]
    [InlineData("<div style=height:200px><input type=range id=r></div>")]
    [InlineData("<div style=display:flex;height:200px><div><input type=range id=r></div></div>")]
    [InlineData("<span><input type=range id=r></span>")]
    [InlineData("<div style=float:left><input type=range id=r></div>")]
    [InlineData("<input type=range id=r style=-webkit-appearance:none;appearance:none>")]
    public void ARangeIsAsHighAsItsThumb(string body) => Assert.Equal(16, Of(Quirks(body), "r").Height);

    [Fact]
    public void WhatFollowsARangeStaysBesideAndBelowIt()
    {
        InteractivePage p = Quirks("<input type=range id=r><input type=date id=d><p id=after>x</p>");
        Assert.InRange(Of(p, "d").Y, 8, 14);
        Assert.True(Of(p, "after").Y < 60);
    }

    [Fact]
    public void APercentageHeightOnTheRangeItselfStillComesFromThePage()
    {
        // Half of the viewport less the body's margins.
        Assert.Equal((600 - 16) / 2.0, Of(Quirks("<input type=range id=r style=height:50%>"), "r").Height);
    }

    [Fact]
    public void APercentageThumbResolvesAgainstARangeWithAHeight()
    {
        // Chrome: the thumb is half the input's 40 px, and the track as high as its thumb.
        InteractivePage p = Quirks(
            "<style>input{-webkit-appearance:none;appearance:none;height:40px}::-webkit-slider-thumb{-webkit-appearance:none;width:10px;height:50%}</style>" +
            "<input type=range id=r>");
        Tree.StyledNode track = p.Page.Styled.FindBySource(Ix.Id(p, "r").Index).FirstChild.FirstChild;
        Assert.Equal(20, p.Layout.GetBoundingClientRect(track.FirstChild).Height);
        Assert.Equal(20, p.Layout.GetBoundingClientRect(track).Height);
    }
}
