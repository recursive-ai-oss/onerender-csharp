using OneRender.Image;
using OneRender.Interaction;
using OneRender.Layout;
using OneRender.TestSupport;
using Xunit;

namespace OneRender.Tests;

/// <summary><c>interactivity: inert</c> (CSS UI 4 section 6.3), on elements and on scroll markers.</summary>
public class InteractivityTests
{
    private static InteractivePage Open(string body) => InteractivePage.Create(
        "<style>body { margin: 0 }</style>" + body,
        new HtmlPageOptions(FontProviders.CreateDefault()) { ViewportWidth = 300, ViewportHeight = 200, Scrollbars = ScrollbarMode.Hidden });

    private static void Click(InteractivePage p, double x, double y)
    {
        p.HandlePointer(Ix.Move(x, y));
        p.HandlePointer(Ix.Down(x, y));
        p.HandlePointer(Ix.Up(x, y));
    }

    [Theory]
    [InlineData("", "inner")]
    [InlineData("interactivity: inert", "under")]
    [InlineData("interactivity: auto", "inner")]
    public void AnInertSubtreeIsNotHit(string style, string hit)
    {
        InteractivePage p = Open($"<div id=under style='height: 50px'></div><div style='margin-top: -50px; {style}'><div id=inner style='height: 50px'></div></div>");

        Assert.Equal(Ix.Id(p, hit), p.ElementFromPoint(10, 10));
    }

    // The markers follow the inertness of their group, not of the elements they stand for (CSS Overflow 5).
    [Theory]
    [InlineData("", "", "", 50)]
    [InlineData("interactivity: inert", "", "", 0)]
    [InlineData("", "interactivity: inert", "", 50)]
    [InlineData("", "interactivity: inert", "display: contents", 50)]
    [InlineData("", "", "interactivity: inert", 0)]
    public void AMarkerIsAsInertAsItsGroup(string group, string item, string marker, double scrolled)
    {
        InteractivePage p = Open($$"""
            <style>
              #s { scroll-marker-group: before; overflow: auto; width: 100px; height: 50px; }
              #s::scroll-marker-group { height: 50px; {{group}} }
              #s div { height: 50px; {{item}} }
              #s div::scroll-marker { content: "X"; display: block; width: 20px; height: 20px; font: 20px/20px monospace; {{marker}} }
            </style>
            <div id=s><div></div><div></div><div></div></div>
            """);

        // A marker with no box of its own is only its text, so the second is beside the first.
        bool contents = marker.Contains("contents", System.StringComparison.Ordinal);
        Click(p, contents ? 18 : 10, contents ? 10 : 30);

        Assert.Equal(scrolled, p.Layout.ScrollTop(Ix.Id(p, "s")));
    }
}
