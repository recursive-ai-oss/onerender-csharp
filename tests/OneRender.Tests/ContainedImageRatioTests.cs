using System;
using OneRender.Interaction;
using OneRender.Layout;
using OneRender.Tests.Support;
using OneRender.Image;
using Xunit;

namespace OneRender.Tests;

/// <summary>
/// An image under size containment has no natural ratio, but keeps the ratio its width and height attributes give it, also when a width or
/// height limit changes the size (sizes observed in Chrome).
/// </summary>
public class ContainedImageRatioTests
{
    [Theory]
    [InlineData("width=1536 height=1024", "max-width:100%;height:auto", 700, 466.67)]
    [InlineData("width=300 height=100", "", 300, 100)]
    [InlineData("width=300 height=100", "width:auto;height:auto;max-width:100%", 700, 233.33)]
    [InlineData("width=300 height=100 loading=lazy sizes=auto src=a.png", "width:auto;height:auto;max-width:100%", 700, 233.33)]
    [InlineData("width=1536 height=1024 alt='' src=missing.png", "width:auto;height:auto;max-width:100%", 700, 466.67)]
    public void TheAttributesRatioHolds(string attributes, string style, double width, double height)
    {
        InteractivePage p = InteractivePage.Create(
            $"<!DOCTYPE html><body style='margin:0'><div style='width:700px'><img id=i {attributes} style='contain:size;contain-intrinsic-size:3000px 1500px;{style}'>",
            new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 800, ViewportHeight = 600 });
        Rect r = p.Layout.GetBoundingClientRect(Ix.Id(p, "i"));
        Assert.Equal(width, Math.Round(r.Width, 2));
        Assert.Equal(height, Math.Round(r.Height, 2));
    }
}
